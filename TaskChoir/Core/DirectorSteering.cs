using static TaskChoir.Words;

namespace TaskChoir;

internal static partial class Director
{
    // Keep the original brief, routed team and receipts intact. An amendment
    // may replace the text of an unsent, held step only. Dependencies use
    // positions, so replacing a waiting Part cannot renumber other steps.
    internal static Part[] HeldAssignments(Session run) =>
        run.Coordinator == null || run.InQueue || run.Active || run.SaveFailed || run.AutoDispatch ? [] :
        run.Parts.Where(p => p.Status == Step.Waiting && p.Phase != Phase.Planning &&
            p.Calls.Count == 0 && p.Dispatch != null).ToArray();

    internal static string WithNote(Session run, Part item, string note) => item.Role +
        (run.Chinese ? "\n\n用户补充要求\n" : "\n\nAdditional user requirement\n") + note.Trim();

    internal static void Amend(Store store, Session run, IReadOnlyList<Part> chosen, string note)
    {
        CheckCurrent(store, run);
        var held = HeldAssignments(run);
        if (chosen.Count == 0 || chosen.Distinct().Count() != chosen.Count || chosen.Any(p => !held.Contains(p)))
            throw new InvalidOperationException(T("步骤已变化，请重新选择尚未发送的步骤。",
                "The steps changed. Select unsent steps again."));
        if (string.IsNullOrWhiteSpace(note) || note.Length > 2000 || SensitiveText.Detected(note))
            throw new InvalidOperationException(T("请检查补充文字、长度和可能的凭据。",
                "Check the note, its length and any possible credentials."));
        var replacements = chosen.Select(p =>
        {
            var text = WithNote(run, p, note);
            if (text.Length > 2000)
                throw new InvalidOperationException(T("每项分工和补充要求合计最多 2,000 个字符。",
                    "Each assignment including additions is limited to 2,000 characters."));
            return (Index: run.Parts.IndexOf(p), Item: Make(run.Coordinator!.Team, p.Dispatch!.Slot, p.Phase,
                text, p.Dispatch.Inputs.ToArray(), true));
        }).ToArray();
        foreach (var change in replacements) run.Parts[change.Index] = change.Item;
    }
}
