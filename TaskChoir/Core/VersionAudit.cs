using static TaskChoir.Words;

namespace TaskChoir;

internal sealed record VersionAudit(int Reused, int Receipts, int Recovered, int Pending, int Invalid, int Passed, int Failed, int Unchecked,
    int NoTest)
{
    public bool EvidenceComplete => Invalid == 0 && Pending == 0;
    internal string Summary()
    {
        string evidence = T($"沿用原文 {Reused}  ·  新回执匹配 {Receipts}  ·  未完成 {Pending}  ·  不匹配 {Invalid}",
            $"Reused {Reused}  ·  Matching new receipts {Receipts}  ·  Incomplete {Pending}  ·  Mismatch {Invalid}");
        if (Recovered > 0) evidence += T($"  ·  手动采纳 {Recovered}", $"  ·  Recovered manually {Recovered}");
        string checks = Passed + Failed + Unchecked == 0
            ? T("没有预设文字检查。", "No text checks set.")
            : T($"文字检查通过 {Passed}  ·  未通过 {Failed}  ·  待核对 {Unchecked}  ·  未设置 {NoTest}",
                $"Text checks passed {Passed}  ·  Failed {Failed}  ·  Pending {Unchecked}  ·  Unset {NoTest}");
        return evidence + "\n" + checks;
    }
}

internal static partial class RequirementVersion
{
    internal static string Caption(this ChangeCause cause) => cause switch
    {
        ChangeCause.Brief => T("共同任务变更", "Brief changed"),
        ChangeCause.Role => T("分工变更", "Role changed"),
        ChangeCause.Requested => T("手动重跑", "Selected to rerun"),
        ChangeCause.Dependency => T("依赖有变", "Input affected"),
        _ => T("沿用原答复", "Reuse original")
    };

    internal static string Inputs(int[] used) => used.Length == 0 ? T("无", "None") :
        string.Join(", ", used.Select(n => "#" + (n + 1)));

    internal static Session Parent(Store store, Session run, VersionPlan plan)
    {
        Session parent;
        try { parent = Store.ReadSession(store.History, plan.ParentId); }
        catch (Exception e) when (Store.UnreadableRecord(e))
        {
            throw new InvalidOperationException(T("当前记录目录找不到可读的上一版。", "The previous version is unavailable in this history folder."), e);
        }
        var previous = VerifySource(parent);
        if (plan.ParentDigest != Fingerprint(parent, previous) || plan.Number != Number(parent) + 1 ||
            parent.Id == run.Id || parent.Storage != run.Storage || parent.Chinese != run.Chinese ||
            parent.Flow != run.Flow || parent.Folder != run.Folder || parent.Limit != run.Limit ||
            parent.Parts.Count != plan.Steps.Length || plan.OldBrief != CallFacts.Digest(parent.Text)) throw Invalid();
        for (int i = 0; i < plan.Steps.Length; i++)
        {
            var before = parent.Parts[i];
            var after = run.Parts[i];
            var step = plan.Steps[i];
            if (step.ParentPart != before.Id || before.Id == after.Id || before.AgentId != after.AgentId || before.Phase != after.Phase ||
                step.OldRole != CallFacts.Digest(before.Role) || step.OldAnswer != CallFacts.ReplyDigest(before) ||
                step.Origin != Origin(parent, i, previous) || !step.Used.SequenceEqual(SourcesUsed(parent, i, previous)) ||
                step.Cause == ChangeCause.Reuse && (before.Answer != after.Answer || before.Name != after.Name || before.Via != after.Via ||
                    !before.ImagePng.AsSpan().SequenceEqual(after.ImagePng)))
                throw Invalid();
        }
        return parent;
    }

    // Validate against the authoritative saved parent before creating the new
    // record. Later approvals rely on its frozen local copy even if the parent
    // has since been removed. The directory cannot silently change protection.
    internal static void Guard(Store store, Session run, IReadOnlyList<Agent> agents, bool fresh)
    {
        var plan = Read(run) ?? throw Invalid();
        if (fresh) _ = Parent(store, run, plan);
        else
        {
            // The confirmation dialog may have changed the time budget and
            // native-history preference. The actual steps must still match.
            Session saved;
            try { saved = Store.ReadSession(store.History, run.Id); }
            catch (Exception e) when (Store.UnreadableRecord(e)) { throw Invalid(); }
            if (run.SaveFailed || Read(saved)?.Binding != plan.Binding || Hash(saved.Parts) != Hash(run.Parts)) throw Invalid();
        }
        for (int i = 0; i < plan.Steps.Length; i++)
        {
            var p = run.Parts[i];
            if (plan.Steps[i].Cause == ChangeCause.Reuse) continue;
            if (!fresh)
            {
                if (p.Status == Step.Done && !Evidence(run, p) && !Recovered(run, p)) throw Invalid();
                continue;
            }
            var member = Recipient(run, p, agents);
            if (p.Name != member.Label || p.Via != member.Transport || p.Status != Step.Queued || p.Answer != "" ||
                p.Calls.Count != 0 || p.Adopted != null || p.Attempt != 1 || p.Checkpoint != null ||
                p.Unfinished != null || p.Evaluation != null || p.RuleChecks != null || p.Began != null || p.Error != "" ||
                p.Millis != 0 || p.Model != "" || p.InputTokens != 0 || p.OutputTokens != 0 || p.QueuedAtExit)
                throw Invalid();
        }
    }

    // A manually reconciled native completion can be handed off, but never
    // becomes a successful receipt or a reusable baseline.
    internal static bool Recovered(Session run, Part p)
    {
        if (p.Adopted is not { } accepted || run.Storage != HistoryMode.Plain || p.Status != Step.Done ||
            p.Latest is not { Adapter: Adapter.Codex, KeepNative: true, Submitted: not null,
                End: CallEnd.Interrupted or CallEnd.Cancelled or CallEnd.Failed } call ||
            accepted.AcceptedAt == default || !Guid.TryParseExact(call.SessionId, "D", out _) ||
            accepted.CallId != call.Id || string.IsNullOrWhiteSpace(accepted.TurnId) ||
            call.TurnId != null && call.TurnId != accepted.TurnId ||
            string.IsNullOrWhiteSpace(p.Answer) || p.Answer.Length > TextLimits.Answer ||
            accepted.Digest != CallFacts.Digest(p.Answer)) return false;
        try { return call.PromptDigest == CallFacts.Digest(Conductor.BuildPrompt(run, p, p.Calls[^1].Shared)); }
        catch (InvalidOperationException) { return false; }
    }

    internal static VersionAudit Audit(Session run, VersionPlan plan)
    {
        int receipts = 0, recovered = 0, invalid = 0, pending = 0, passed = 0, failed = 0, uncheckedCount = 0, noTest = 0;
        for (int i = 0; i < plan.Steps.Length; i++)
        {
            var part = run.Parts[i];
            var step = plan.Steps[i];
            bool ready = step.Cause == ChangeCause.Reuse;
            if (!ready)
            {
                if (part.Status != Step.Done) pending++;
                else if (Evidence(run, part)) { receipts++; ready = true; }
                else if (Recovered(run, part)) { recovered++; ready = true; }
                else invalid++;
            }
            if (step.Test == RuleTest.Review) noTest++;
            else if (!ready) uncheckedCount++;
            else if (step.Check(part) == true) passed++;
            else failed++;
        }
        return new(plan.Reused, receipts, recovered, pending, invalid, passed, failed, uncheckedCount, noTest);
    }

    internal static string Report(Session run)
    {
        if (Read(run) is not { } plan)
            return T("版本证据不匹配。", "Version evidence unavailable.");
        var audit = Audit(run, plan);
        var lines = new List<string>
        {
            $"v{plan.Number}   ·   " + T("上一版 ", "Parent ") + plan.ParentId,
            T("上一版任务摘要 ", "Parent brief SHA-256 ") + plan.OldBrief,
            T("本版任务摘要 ", "Brief SHA-256 ") + CallFacts.Digest(run.Text),
            audit.Summary(),
            T("仅核对答复、回执及预设文字，未运行项目测试。", "Checks cover replies, receipts and exact text. Project tests have not been run.")
        };
        for (int i = 0; i < plan.Steps.Length; i++)
        {
            var step = plan.Steps[i];
            var part = run.Parts[i];
            lines.Add($"#{i+1}  " + part.Name + "  ·  " + part.Phase.Caption() + "  ·  " + step.Cause.Caption() +
                "  ·  " + T("原依赖 ", "Prior inputs ") + Inputs(step.Used));
            if (step.Cause == ChangeCause.Reuse)
                lines.Add(T("原调用 ", "Original call ") + step.Origin.CallId + "  ·  SHA-256 " + step.OldAnswer);
            else if (Evidence(run, part) || Recovered(run, part))
                lines.Add(T("本版依赖 ", "Current inputs ") + Inputs(SourcesUsed(run, i, plan)));
            if (step.Test != RuleTest.Review)
            {
                bool? status = step.Cause == ChangeCause.Reuse || Evidence(run, part) || Recovered(run, part) ? step.Check(part) : null;
                lines.Add((status == null ? T("待核对", "Pending") : status.Value ? T("通过", "Passed") : T("未通过", "Failed")) +
                    "  ·  " + step.Test.Caption() + "  ·  " + step.Literal);
            }
        }
        return string.Join("\n", lines);
    }
}
