using System.IO;
using static TaskChoir.Words;

namespace TaskChoir;

// A disposable view over the normal execution plan. Never build a prompt with
// empty stand-ins for upstream answers. Show dependencies until they are ready.
internal sealed record PromptStep(Part Part, int Number, int[] Inputs, bool Ready)
{
    internal static PromptStep[] Describe(Session session, IReadOnlyList<Part> targets) =>
        targets.Select(step =>
        {
            var inputs = Conductor.Sources(session, step);
            return new PromptStep(step, session.Parts.IndexOf(step) + 1,
                inputs.Select(p => session.Parts.IndexOf(p) + 1).ToArray(), inputs.All(p => p.Status == Step.Done));
        }).ToArray();

    internal string Text(Session session, AnswerSlice[]? selection)
    {
        if (!Ready || Number < 1 || !ReferenceEquals(session.Parts[Number - 1], Part))
            throw new InvalidOperationException(T("上游答复尚未完成。", "Upstream replies are not ready."));
        return Conductor.BuildPrompt(session, Part, selection);
    }

    internal string Name => $"{Number}.  {Part.Name}   ·   {Part.Phase.Caption()}";
}

internal sealed record TaskPreview(Session Run, Agent[] Recipients)
{
    internal int Calls => Run.Coordinator?.Maximum ?? Run.Parts.Count;
    internal int FirstSteps => Run.Parts.Count(p => Conductor.Sources(Run, p).Count == 0);
    internal int Parallelism => Run.Coordinator is { } plan ? Math.Min(Run.Limit, plan.Team.Length - 1) : Run.Limit;
    internal bool HandsOff => Run.Coordinator != null || Run.Parts.Any(p => Conductor.Sources(Run, p).Count > 0);

    internal static TaskPreview For(Session run, IReadOnlyList<Agent> roster)
    {
        var members = run.Coordinator != null ? run.Coordinator.Team.Select(m => m.Id) : run.Parts.Select(part => part.AgentId);
        var recipients = members.Distinct().Select(id => run.ModelFor(roster.Single(agent => agent.Id == id))).ToArray();
        return new(run, recipients);
    }

    internal static bool IncludesHistory(string workspace, string history)
    {
        if (!Path.IsPathFullyQualified(workspace) || !Path.IsPathFullyQualified(history)) return false;
        string relative = Path.GetRelativePath(workspace, history);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(@"..\", StringComparison.Ordinal);
    }

    internal static bool WarnAboutContent(Session r, IEnumerable<Part> steps,
        List<(Part Part, string Text)> inputs, bool filePlanning = false) =>
        SensitiveText.Detected(r.Text) || steps.Any(p => SensitiveText.Detected(p.Role)) ||
        r.Repair is { } fix && SensitiveText.Detected(fix.Previous) ||
        filePlanning && r.Project!.Team.Skip(1).Any(m => SensitiveText.Detected(m.Name)) ||
        r.Project?.Led == true && inputs.Any(p => SensitiveText.Detected(p.Part.Role)) ||
        r.Project is { } project && project.Files.Any(f => SensitiveText.Detected(f.Text) || SensitiveText.Detected(f.Path)) ||
        r.Coordinator is { } directed && (directed.Team.Any(m => SensitiveText.Detected(m.Brief) || SensitiveText.Detected(m.Name)) ||
            inputs.Any(p => SensitiveText.Detected(p.Part.Role))) ||
        inputs.Any(p => SensitiveText.Detected(p.Text));
}
