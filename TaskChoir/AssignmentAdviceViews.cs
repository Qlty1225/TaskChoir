using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private CancellationTokenSource? adviceRead;
    private void StopAdviceRead()
    {
        adviceRead?.Cancel();
        adviceRead?.Dispose();
        adviceRead = null;
    }

    private void RestorePair()
    {
        var pair = draft.OriginalPair;
        draft.OriginalPair = null;
        if (pair == null || draft.Seats.Count != 1 || draft.Mode != Flow.Parallel || draft.Lead != "" ||
            !pair.Any(s => s.AgentId == draft.Seats[0].AgentId) || pair.Any(s => !byId.ContainsKey(s.AgentId))) return;
        // Preserve the user's edits to the remaining member and to the brief.
        var current = draft.Seats[0];
        draft.Seats = pair.Select(seat => seat.AgentId == current.AgentId ? current : seat).ToList();
    }

    private void HistorySuggestionLine(StackPanel results)
    {
        if (draft.Mode != Flow.Parallel || draft.Lead.Length != 0) { draft.OriginalPair = null; return; }
        if (draft.OriginalPair != null && draft.Seats.Count == 1)
        {
            results.Children.Add(Box(Spread(Txt(T("本次草稿只选一位成员，提交后恢复双人分工。",
                    "One member for this draft. Both return after submission."), 12.5, Ink, false, true),
                Btn(T("恢复双人", "Restore pair"), () => { RestorePair(); Draw(true); }, style: "plain", small: true)), Tint, 10, 10, Clear));
            results.Children.Add(Space(9));
        }
        else if (draft.Seats.Count == 2 && draft.Seats.All(s => byId.GetValueOrDefault(s.AgentId)?.IsApi == true))
        {
            results.Children.Add(Box(Spread(Txt(T("双人同题可参考过往盲选。", "Review earlier votes for this pair."), 12, Muted, false, true),
                Btn(T("历史建议", "History advice"), () => Safe(PreviewAdvice), style: "link", small: true)), White, 10, 9));
            results.Children.Add(Space(9));
        }
    }

    private void PreviewAdvice()
    {
        var participants = draft.Seats.Select(s => DraftAgent(byId[s.AgentId]) with { }).ToArray();
        var policy = WaitPolicy.From(prefs);
        var trial = Conductor.Create(draft.Text, draft.Folder, draft.Mode, draft.Limit,
            draft.Seats, draft.Lead, participants, true, draft.Storage);
        if (!AssignmentAdvice.Eligible(trial, participants, policy))
        {
            Modal(T("历史建议", "History advice"),
                Txt(T("两位 API 成员需用相同协议、相同分工并行作答，不汇总。按偏好设置中的固定总时限对比。当前设置不匹配，未读取历史或改动草稿。",
                    "Use two parallel API members with the same protocol, identical assignments, no synthesis and a fixed deadline in Settings. The current setup differs. History was not scanned. Your draft is unchanged."), 14, Muted, false, true),
                Buttons(Btn(T("关闭", "Close"), CancelDialog)));
            return;
        }
        StopAdviceRead();
        var token = (adviceRead = new CancellationTokenSource()).Token;
        var read = records.Profiles();
        var content = Col(Txt(T("正在本机核对历史盲选…", "Checking earlier blind votes on this PC…"), 14, Muted));
        var footer = Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"));
        var archive = records;
        var current = draft;
        Modal(T("历史建议", "History advice"), content, footer, 610);
        async void Scan()
        {
            try
            {
                var report = await Task.Run(() => read(token), token);
                if (token.IsCancellationRequested || archive != records || current != draft) return;
                var advice = report.Advise(trial, participants, policy);
                content.Children.Clear();
                string label = advice.Area is { } area ? AssignmentPlanner.Catalog()[area].Name : "";
                content.Children.Add(Txt(label + "  ·  " + string.Join(" / ", participants.Select(a => a.Label)),
                    16, Ink, true, true));
                content.Children.Add(Space(10));
                string reason = advice.Reason switch
                {
                    AdviceReason.MissingHistory => T("没有匹配的历史对照。请先保留原分工。",
                        "No matching comparisons. Keep the current assignments."),
                    AdviceReason.IdentityChanged => T("同一连接曾回报不同模型或版本，无法确认本次版本。保留原分工。",
                        "The same connection has reported different models or versions. Keep the current assignments."),
                    AdviceReason.TooFew => T("可回测的不同指令不足，暂不推荐单人。", "Too few later decisions for a single-member suggestion."),
                    AdviceReason.NoAdvantage => T("历史多数没有稳定支持改选第二位，保留原分工。",
                        "The earlier votes do not support switching to the second member. Keep the current assignments."),
                    AdviceReason.Available => T($"如只需一份答复，可考虑 {participants[1].Label}。",
                        $"If you only need one answer, consider {participants[1].Label}."),
                    _ => T("条件已变化，请重新核对。", "The assignment changed. Check it again.")
                };
                content.Children.Add(Txt(reason, 14, advice.RecommendedId == null ? Ink : Violet, true, true));
                if (advice.Sample is { } stats)
                {
                    content.Children.Add(Space(13));
                    content.Children.Add(Box(Col(
                        Txt(T($"过去 {stats.Unique} 条不同指令中，第二位获选 {stats.Unique - stats.FirstChosen} 次。",
                            $"Second member preferred on {stats.Unique - stats.FirstChosen} of {stats.Unique} distinct earlier prompts."), 13, Ink, true, true),
                        Space(6), Txt(T($"后续 {stats.Tested} 条中，固定首位命中 {stats.FixedMatches}，历史多数命中 {stats.PriorMatches}。",
                            $"In {stats.Tested} later votes, fixed first matched {stats.FixedMatches} and prior majority matched {stats.PriorMatches}."), 13, Ink, false, true),
                        Space(10), Txt(participants[0].Label + "   ·   " + VersionLabel(stats.Pair.First), 12, Muted, false, true),
                        Space(5), Txt(participants[1].Label + "   ·   " + VersionLabel(stats.Pair.Second), 12, Muted, false, true)), Light, 10, 14, Clear));
                }
                content.Children.Add(Space(13));
                content.Children.Add(Txt(T($"仅用同目录、同语言、同分工、同类任务、同接口配置和 {policy.Interval.TotalMinutes:0} 分钟固定时限的双人偏好。排除当前指令。至少 {PairHistory.MinimumPrior} 条历史和 {AssignmentAdvice.MinimumLater} 条后续投票。后者的多数预测需超过半数并优于固定首位，且总偏好倾向第二位。",
                    $"Matches folder, language, assignments, task type, API configuration and a {policy.Interval.TotalMinutes:0}-minute fixed deadline. Excludes the current prompt. Requires {PairHistory.MinimumPrior} prior and {AssignmentAdvice.MinimumLater} later decisions. Earlier majority must beat half and the fixed first member on later votes. Overall votes must favor the second member."), 12.5, Muted, false, true));
                if (advice.RecommendedId is not { } selectedId) return;
                content.Children.Add(Space(9));
                content.Children.Add(Txt(T("历史仅反映个人偏好。服务端可能已换模型。应用后只会改动本次草稿，少一份独立答复，仍需确认发送。",
                    "Personal preferences only. The provider may have changed models. Applying edits this draft and removes one independent reply. Sending still requires confirmation."), 12.5, Muted, false, true));
                var apply = Btn(T("改为单人草稿", "Use one for this draft"), () => Safe(() =>
                {
                    if (current != draft || records != archive || draft.Mode != Flow.Parallel || draft.Lead.Length > 0 ||
                        draft.Text.Trim() != trial.Text || draft.Folder != trial.Folder || policy != WaitPolicy.From(prefs) ||
                        !draft.Seats.Select(s => (s.AgentId, s.Instruction.Trim())).SequenceEqual(trial.Parts.Select(p => (p.AgentId, p.Role))) ||
                        participants.Any(a => !byId.TryGetValue(a.Id, out var currentAgent) || DraftAgent(currentAgent) != a))
                        throw new InvalidOperationException(T("草稿已变化，请重新核对。", "Draft changed. Review the suggestion again."));
                    var keep = draft.Seats.Single(s => s.AgentId == selectedId);
                    draft.OriginalPair = draft.Seats.ToArray();
                    draft.Seats = [keep];
                    CloseDialog();
                    Draw(true);
                }), style: "main");
                apply.Margin = new Thickness(8, 0, 0, 0);
                footer.Children.Add(apply);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception)
            {
                if (token.IsCancellationRequested) return;
                content.Children.Clear();
                content.Children.Add(Txt(T("历史读取未完成。草稿未变。", "Could not finish the scan. Your draft is unchanged."), 13, Red));
            }
        }
        Scan();
    }
}
