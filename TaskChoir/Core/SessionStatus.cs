using static TaskChoir.Words;

namespace TaskChoir;

// Keep a step status for older indexes and store the extra reason as an enum.
// Localized strings, paths, expectations and answers stay out of this field.
internal enum SessionOutcome
{
    General, Assign, Continue, Unchecked, Accepted, Rejected, TakeOver, Recovery, Interrupted, NotSent, Applied, Restored,
    ImageReady, ImageMissing, ImagePartial, Uncertain
}

internal enum HistoryFilter { All, Action, Rejected, Passed, Applied, Restored }

internal readonly record struct SessionStatus(Step? StepStatus, SessionOutcome Outcome = SessionOutcome.General)
{
    internal bool Included(HistoryFilter filter) => filter switch
    {
        HistoryFilter.All => true,
        HistoryFilter.Action => StepStatus == Step.Waiting || Outcome is SessionOutcome.Assign or SessionOutcome.Continue or
            SessionOutcome.Unchecked or SessionOutcome.TakeOver or SessionOutcome.Recovery or SessionOutcome.Interrupted or
            SessionOutcome.NotSent or SessionOutcome.Uncertain or SessionOutcome.ImageMissing or SessionOutcome.ImagePartial,
        HistoryFilter.Rejected => Outcome == SessionOutcome.Rejected,
        HistoryFilter.Passed => Outcome is SessionOutcome.Accepted or SessionOutcome.Applied or SessionOutcome.Restored,
        HistoryFilter.Applied => Outcome == SessionOutcome.Applied,
        HistoryFilter.Restored => Outcome == SessionOutcome.Restored,
        _ => false
    };
    internal static SessionStatus From(Session run)
    {
        if (run.InQueue) return new(Step.Queued);
        if (run.Active) return new(Step.Running);
        if (run.Parts.Any(p => p.SubmissionUncertain && p.Status is Step.Cancelled or Step.Failed))
            return new(Step.Cancelled, SessionOutcome.Uncertain);
        if (run.Change?.Stage is ChangeStage.Writing or ChangeStage.Restoring) return new(null, SessionOutcome.Recovery);
        if (run.Change?.Stage == ChangeStage.Applied) return new(Step.Done, SessionOutcome.Applied);
        if (run.Change?.Stage == ChangeStage.Restored) return new(Step.Done, SessionOutcome.Restored);
        if (run.Project?.Led == true && run.Routing == null && run.Parts[0].Status == Step.Done)
            return new(null, SessionOutcome.Assign);
        if (ProjectLeader.CanPrepare(run)) return new(null, SessionOutcome.Continue);
        if (run.Project != null && run.Parts.All(p => p.Status == Step.Done))
        {
            if (run.Parts.Any(p => ProjectRun.NeedsCheck(run, p))) return new(null, SessionOutcome.Unchecked);
            return run.Done ? new(Step.Done, SessionOutcome.Accepted) : new(null, SessionOutcome.Rejected);
        }
        if (run.Done && run.ImageRequested && !run.Probe &&
            (run.Comparison == null || UserFeedback.BallotFor(run) is { State: not Preference.Pending }))
        {
            var (ready, expected) = AgentArtwork.CountImages(run);
            if (ready == 0) return new(null, SessionOutcome.ImageMissing);
            if (ready < expected) return new(null, SessionOutcome.ImagePartial);
            return new(Step.Done, SessionOutcome.ImageReady);
        }
        if (run.Done) return new(Step.Done);
        if (run.Coordinator != null && run.Parts.All(p => p.Status == Step.Done))
            return new(null, SessionOutcome.TakeOver);
        if (Conductor.ReadyHandoffs(run).Count != 0) return new(Step.Waiting);
        if (run.Parts.Any(p => p.Status == Step.Cancelled && p.Latest?.End == CallEnd.Interrupted))
            return new(Step.Cancelled, SessionOutcome.Interrupted);
        if (run.Parts.All(p => p.QueuedAtExit && p.Status == Step.Cancelled && p.Calls.Count == 0))
            return new(Step.Cancelled, SessionOutcome.NotSent);
        if (run.Count > 0) return new(null);
        return new(run.Parts.Any(p => p.Status == Step.Failed) ? Step.Failed : Step.Cancelled);
    }

    internal string Caption => Outcome switch
    {
        SessionOutcome.Assign => T("待分工", "Needs assignments"),
        SessionOutcome.ImageMissing => T("未收到可用图片", "Image missing"),
        SessionOutcome.ImageReady => T("图片可预览", "Image ready"),
        SessionOutcome.ImagePartial => T("部分图片待补", "Some images missing"),
        SessionOutcome.Continue => T("待继续", "Ready to continue"),
        SessionOutcome.Unchecked => T("待验收", "Not verified"),
        SessionOutcome.Accepted => T("有通过方案", "Pass available"),
        SessionOutcome.Rejected => T("未通过", "No pass"),
        SessionOutcome.TakeOver => T("待接管", "Needs input"),
        SessionOutcome.Recovery => T("待核对恢复", "Check recovery"),
        SessionOutcome.Interrupted => T("调用中断", "Interrupted"),
        SessionOutcome.Uncertain => T("提交状态待核查", "Submission uncertain"),
        SessionOutcome.NotSent => T("排队未发送", "Queued at exit"),
        SessionOutcome.Applied => T("已写回", "Applied"),
        SessionOutcome.Restored => T("已恢复原件", "Restored"),
        _ => StepStatus?.Caption() ?? T("部分完成", "Partial")
    };
}
