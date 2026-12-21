using System.IO;
using System.Text.Json;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed record PriorFile(string Path, string Digest, bool MayEdit);
internal sealed record ProjectRevision(int Version, int Number, string ParentId, string ParentDigest, string? AppliedPart,
    string OldBrief, PriorFile[] Prior, FileRule[] Tests, string? ToolDigest, int Participants);

internal sealed record ProjectSource(Session Parent, SourceFile[] Before, SourceFile[] Current, ProjectRevision Revision)
{
    internal bool Changed(int index) => Before[index].Digest != Current[index].Digest;
    internal SourceFile[] Select(IReadOnlySet<string> targets)
    {
        if (targets.Count == 0 || targets.Any(path => !Revision.Prior.Any(f => f.MayEdit && f.Path == path)))
            throw new InvalidOperationException(T("请从原项目允许修改的文件中选择本次范围。", "Choose at least one originally editable file."));
        return Current.Select(f => f with { Editable = targets.Contains(f.Path) }).ToArray();
    }
}

internal static class ProjectVersions
{
    internal static bool CanRevise(Session run) => run.Project != null && run.Storage == HistoryMode.Encrypted &&
        !run.InQueue && !run.Active && !run.SaveFailed && run.Change?.Stage is not (ChangeStage.Writing or ChangeStage.Restoring) &&
        run.Parts.Any(p => p.Proof != null) && run.Parts.All(p => p.Status != Step.Waiting);
    internal static int Number(Session run) => run.Project?.Revision?.Number ?? 1;
    private static string Digest<TValue>(TValue item) =>
        CallFacts.Digest(JsonSerializer.Serialize(item, Store.Compact));
    private static InvalidOperationException Invalid() => new(T(
        "项目来源或验收范围已变化，请重新打开来源记录并检查当前文件。", "Project source or check scope changed. Reopen the source session and inspect current files."));

    internal static SourceFile[] Saved(Session parent)
    {
        var plan = parent.Project!;
        if (parent.Change is not { Stage: ChangeStage.Applied } applied) return plan.Files;
        var part = parent.Parts.Single(p => p.Id == applied.PartId);
        var result = ProjectJudge.Patch(plan.Files, part.Answer);
        if (!ProjectRun.Passed(parent, part) || result.Issue != ProjectIssue.None ||
            ProjectFiles.Key(result.Files) != applied.Snapshot) throw Invalid();
        return result.Files;
    }

    private static ProjectRevision Describe(Session parent, SourceFile[] before)
    {
        var plan = parent.Project!;
        string key = Digest(new
        {
            parent.Id, plan.Binding, parent.Change, Baseline = parent.Baseline?.Binding,
            Parts = parent.Parts.Select(p => new { p.Id, p.AgentId, p.Phase, p.Status, p.Proof,
                Answer = CallFacts.Digest(p.Answer), Regression = p.Verification?.Binding })
        });
        var files = before.Select((f, i) => new PriorFile(f.Path, f.Digest, plan.Revision?.Prior[i].MayEdit ?? f.Editable)).ToArray();
        return new(1, checked(Number(parent) + 1), parent.Id, key,
            parent.Change?.Stage == ChangeStage.Applied ? parent.Change.PartId : null,
            parent.Text, files, plan.Rules.ToArray(), plan.Verifier?.Binding(), plan.Team.Length);
    }

    // Read only the explicit previous manifest, never newly added neighbors.
    // An unapplied proposal is not substituted for the actual project.
    internal static ProjectSource Capture(Store store, Session parent)
    {
        if (!CanRevise(parent)) throw Invalid();
        ProjectRun.CheckCurrent(store, parent);
        if (parent.Project!.Revision != null) Parent(store, parent);
        string root = ProjectFiles.Root(parent.Folder);
        var previous = Saved(parent);
        var live = previous.Select(f => ProjectFiles.Read(root, f.Path, f.Editable)).ToArray();
        if (!ProjectFiles.Shape(live)) throw ProjectFiles.Invalid();
        return new(parent, previous, live, Describe(parent, previous));
    }

    internal static bool Valid(Session run)
    {
        if (run.Project?.Revision is not { } version) return true;
        var plan = run.Project;
        return run.Storage == HistoryMode.Encrypted && version.Version == 1 && version.Number is >= 2 and < int.MaxValue &&
            version.Participants is >= 1 and <= 6 && Guid.TryParseExact(version.ParentId, "N", out _) && version.ParentId != run.Id &&
            version.ParentDigest is { Length: 64 } && (version.AppliedPart == null || Guid.TryParseExact(version.AppliedPart, "N", out _)) &&
            version.OldBrief is { Length: > 0 and <= TextLimits.Brief } &&
            version.Prior?.Length == plan.Files.Length && version.Prior.Select((f, i) => f != null && f.Path == plan.Files[i].Path &&
                f.Digest is { Length: 64 } && (f.MayEdit || !plan.Files[i].Editable)).All(x => x) &&
            version.Tests is { Length: <= 24 } && version.Tests.All(t => t != null && t.Valid(plan.Files) &&
                (plan.Files.Any(f => f.Editable && f.Path == t.Path) || plan.Rules.Contains(t))) &&
            (version.ToolDigest == null || version.ToolDigest.Length == 64 && plan.Verifier != null);
    }

    internal static Session Parent(Store store, Session run)
    {
        Session? direct = null;
        while (run.Project?.Revision is { } version)
        {
            Session parent;
            try { parent = Store.ReadSession(store.History, version.ParentId); }
            catch (Exception e) when (Store.UnreadableRecord(e)) { throw Invalid(); }
            if (!CanRevise(parent) || Number(parent) != version.Number - 1 || run.Folder != parent.Folder ||
                Digest(Describe(parent, Saved(parent))) != Digest(version)) throw Invalid();
            direct ??= parent;
            run = parent;
        }
        return direct ?? throw Invalid();
    }

    internal static void Guard(Store store, Session run)
    {
        if (run.Project?.Revision == null) return;
        Parent(store, run);
        ProjectFiles.Verify(run.Folder, run.Project.Files);
    }

    internal static string Summary(Session run)
    {
        var plan = run.Project!;
        var version = plan.Revision!;
        int changed = plan.Files.Where((f, i) => f.Digest != version.Prior[i].Digest).Count();
        int readOnly = plan.Files.Count(f => !f.Editable);
        int kept = version.Tests.Intersect(plan.Rules).Count();
        bool sameTool = version.ToolDigest == plan.Verifier?.Binding();
        string changes = version.OldBrief == run.Text ? T("原需求", "Same brief") : T("需求已修改", "Brief changed");
        string external = sameTool ? "" : T("  ·  回归程序或参数有变化", "  ·  Verifier or arguments changed");
        return $"v{version.Number - 1} → v{version.Number}  ·  " + changes + "\n" +
            T($"磁盘变化 {changed} 个文件  ·  可改 {plan.Files.Length - readOnly} 个  ·  锁定 {readOnly} 个",
              $"Changed files {changed}  ·  {plan.Files.Length - readOnly} editable  ·  {readOnly} locked") + "\n" +
            T($"原检查保留 {kept}/{version.Tests.Length} 项  ·  新增 {plan.Rules.Length - kept} 项  ·  参评成员 {version.Participants} → {plan.Team.Length} 人",
              $"Previous checks kept {kept}/{version.Tests.Length}  ·  Added {plan.Rules.Length - kept}  ·  Participants {version.Participants} → {plan.Team.Length}") + external;
    }

    internal static string Audit(Store store, Session run, Part candidate)
    {
        Parent(store, run);
        var plan = run.Project!;
        if (!run.Parts.Contains(candidate) || !ProjectRun.Audit(run, candidate) || !ProjectRun.Valid(run)) throw Invalid();
        var patch = ProjectJudge.Patch(plan.Files, candidate.Answer);
        if (patch.Issue != ProjectIssue.None) return ProjectProof.Reason(patch.Issue);
        int count = plan.Files.Count(f => !f.Editable);
        int kept = patch.Files.Where((f, i) => !plan.Files[i].Editable && f.Digest == plan.Files[i].Digest).Count();
        if (count != kept) throw Invalid();
        bool sameScope = plan.Revision!.Tests.All(t => plan.Rules.Contains(t)) &&
            (plan.Revision.ToolDigest == null || plan.Revision.ToolDigest == plan.Verifier?.Binding());
        var result = ProjectRun.Passed(run, candidate)
            ? sameScope ? T("原检查全部保留，本版检查均通过。", "All previous checks retained. All current checks passed.")
                : T("本版检查通过，原检查范围有变化。", "Current checks passed. Previous checks changed.")
            : T("本版尚未通过全部检查。", "Current checks have not all passed.");
        return (count == 0 ? T("来源一致，本版未锁定文件。", "Source verified. No locked files. ") :
            T($"来源一致，锁定文件 {kept}/{count} 个与本次输入逐字节一致。", $"Source verified. {kept}/{count} locked files match the current input byte for byte. ")) + result;
    }
}
