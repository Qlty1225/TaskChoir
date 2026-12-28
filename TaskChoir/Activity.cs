using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private sealed record CallRow(Session Run, Part Part, CallTrace Trace)
    {
        public CallFacts Facts => Trace.Data;
    }
    private string? activityAgent, activityRun;
    private string callFilter = "";
    private int callOffset, callState;

    private void InspectAttempt(AttemptEntry entry) => Safe(() =>
    {
        var run = records.Open(entry.RunId);
        var part = run.Parts.FirstOrDefault(p => p.Id == entry.PartId);
        var trace = part?.Calls.FirstOrDefault(c => c.Data.Id == entry.Facts.Id);
        if (part == null || trace == null)
            throw new InvalidOperationException(T("原调用记录已改变，请重新打开记录。", "The original attempt changed. Reopen history."));
        ShowCall(new(run, part, trace));
    });

    private void CheckConnection(Agent agent, HistoryMode? storage = null) =>
        CheckConnections([agent], storage ?? prefs.DefaultHistoryMode, 1);
    private void CheckConnections(IReadOnlyList<Agent> agents, HistoryMode storage, int limit) => Safe(() =>
    {
        if (queue.Busy) throw new InvalidOperationException(T("请先完成队列或撤回排队任务。", "Finish the queue or withdraw pending sessions first."));
        var test = Conductor.ConnectionCheck(agents, store.Workspace, storage, limit);
        var action = agents.Count == 1 ? T("发送验证", "Send test") : T($"发送 {agents.Count} 次验证", $"Send {agents.Count} tests");
        ConfirmSend(test, test.Parts, T("验证调用", "Test call"), action, () => Start(test));
    });

    private void OpenActivity(string? agentId = null, string? sessionId = null)
    {
        activityAgent = agentId; activityRun = sessionId;
        callFilter = ""; callState = 0; callOffset = 0;
        Go(View.Activity);
    }

    private static string CallOutcome(CallFacts f) => f.End switch
    {
        CallEnd.Failed when f.Issue == CallIssue.Timeout => T("调用超时", "Timed out"),
        CallEnd.Failed when f.Issue == CallIssue.EffortSelection => T("推理档位未确认", "Effort not confirmed"),
        CallEnd.Failed when f.Issue == CallIssue.ModelSwitch => T("模型切换不符", "Switch mismatch"),
        CallEnd.Failed => f.HttpStatus is >= 400 ? $"HTTP {f.HttpStatus}" : T("调用失败", "Failed"),
        CallEnd.Cancelled => T("已停止", "Stopped"),
        CallEnd.Interrupted => T("已中断", "Interrupted"),
        CallEnd.Completed when !f.HasReply => T("回执不完整", "Incomplete record"),
        CallEnd.Completed when f.ChallengeMatched == true => T("校验码一致", "Code matched"),
        CallEnd.Completed when f.ChallengeMatched == false => T("校验码不符", "Code mismatch"),
        CallEnd.Completed => T("收到答复", "Reply received"),
        _ when f.FirstTextAt != null => T("已收到文本，等待完成", "Receiving text"),
        _ when f.ResponseAt != null => T("收到响应，正在解析", "Reading response"),
        _ when f.Submitted != null => f.IsApi ? T("等待接口响应", "Waiting for API") : T("指令已写入，等待答复", "Waiting for client"),
        _ when f.SessionOpened != null => T("会话已建立", "Session opened"),
        _ when f.ProcessStarted != null => T("已启动进程", "Process started"),
        _ => T("正在准备调用", "Starting call")
    };

    private static string IssueDescription(CallFacts f) => f.Issue switch
    {
        CallIssue.Timeout when f.Waiting?.Mode == WaitMode.Idle => T("连续未收到进展，已按设置停止。重试前请核查上游记录。", "The idle limit elapsed. Check upstream activity before retrying."),
        CallIssue.Timeout => T("本机达到总时限，已停止本次调用。重试前请核查上游记录。", "The fixed time limit elapsed. Check upstream activity before retrying."),
        CallIssue.ExternalCancellation => T("请求在本机时限以外被取消。请检查客户端、代理和服务状态。", "The request was cancelled independently of the local limit. Check client, proxy and provider status."),
        CallIssue.LocalStop => T("你停止了本次执行。已发出的请求可能仍在远端处理。", "Stopped locally. A submitted request may still be running remotely."),
        CallIssue.Restarted => T("上次运行意外中断，已保留最后一次写入的进度。没有自动重发。", "Interrupted before completion. Last recorded progress retained. No automatic retry."),
        CallIssue.ApiRejected => f.HttpStatus switch
        {
            401 or 403 => T("接口拒绝访问，请检查凭据、区域和模型权限。", "Access denied. Check credentials, region and model permissions."),
            429 => T("接口限制了请求。检查配额和并发上限后再试。", "Rate limited. Check quota and concurrency before retrying."),
            404 => T("接口没有找到目标，请检查请求地址和模型标识。", "Endpoint or model not found. Check the URL and model ID."),
            _ => T("接口未接受请求，可凭状态码和请求 ID 核对。", "The endpoint rejected this request. Check the status and request ID.")
        },
        CallIssue.Network => T("请求未正常返回。请检查网络、代理及接口地址。", "Request did not return normally. Check the network, proxy and endpoint."),
        CallIssue.Start => T("没有启动进程的记录。请检查本机程序和工作目录。", "No process start was recorded. Check the executable and working folder."),
        CallIssue.ClientExit => T("客户端异常退出。请在客户端检查登录状态和运行权限。", "Client exited with an error. Check sign-in and permissions."),
        CallIssue.Session => T("客户端未完成会话准备。请检查 ACP 版本和模型设置。", "Session setup failed. Check the ACP version and model settings."),
        CallIssue.EffortSelection => T("ACP 未确认请求的推理档位，任务未发送。请读取客户端型号，改选支持的档位或跟随默认。",
            "ACP did not confirm the requested effort. No brief sent. List client models and choose an available level or the default."),
        CallIssue.ModelSwitch => T("客户端选择了其他模型，工作台没有发送任务。", "The selected model differed. The brief was withheld."),
        CallIssue.InvalidReply or CallIssue.MissingReply => T("未解析到完整有效的答复。请核对接口协议和输出限制。", "No complete valid answer. Check the protocol and output limits."),
        _ => T("本次调用未完成。", "The attempt did not complete.")
    };

    private static Border CallBadge(CallFacts f) =>
        f.HasReply && f.ChallengeMatched != false ? Pill(CallOutcome(f), "#E5F8F2", Mint) :
        f.End == CallEnd.Running ? Pill(CallOutcome(f)) :
        f.End == CallEnd.Failed ? Pill(CallOutcome(f), "#FFEBF1", Red) : Pill(CallOutcome(f), "#FFF1E5", "#965611");

    private static string ModelLine(CallFacts f) => (f.ReportedModel is { Length: > 0 } reported
        ? f.ModelSource.Caption() + " · " + reported
        : f.ModelSource == ModelEvidence.Selection ? T("已接受切换，未回报模型", "Switch accepted, no model reported")
        : T("未回报模型", "Model not reported")) +
        (f.RequestedEffort == null ? "" : T("   ·   请求推理 ", "   ·   Effort requested ") + ModelOptions.Label(f.RequestedEffort));

    private UIElement ActivityPage()
    {
        var rows = Col();
        var query = Input(callFilter, T("搜索调用", "Find calls"), 224);
        pageQuery = query;
        query.Name = "CallFilter";
        var scope = Col();
        bool scoped = activityAgent != null || activityRun != null;
        if (scoped)
        {
            string? name = activityAgent != null ? byId.GetValueOrDefault(activityAgent)?.Label :
                selected?.Id == activityRun ? selected?.Title : null;
            scope.Children.Add(Box(Spread(Txt((activityAgent == null ? T("当前任务", "Session") : T("当前成员", "Agent")) + "   ·   " + name, 13, Violet, true),
                Btn(T("全部调用", "All calls"), () => OpenActivity(), "\uE711", "link", true)), Tint, 10, 9, Clear));
            scope.Children.Add(Space(12));
        }
        Border Metric(string title, int value, string color) =>
            Box(Spread(Txt(title, 13, Muted, true), Txt(value.ToString("N0"), 22, color, true)), White, 12, 15);
        async void Render()
        {
            CancelHistorySearch();
            var criteria = new AttemptFilter(activityRun, activityAgent, callState, callFilter);
            var token = (historySearch = new CancellationTokenSource()).Token;
            AttemptPage result;
            try
            {
                // Snapshot mutable jobs here. Page reads, decryption and
                // filtering of large catalogs stay off the UI thread.
                bool immediate = records.Count <= 100 && callOffset == 0;
                var search = records.FindCalls(criteria, callOffset, PageSize, interactive: immediate);
                if (immediate) result = search(token);
                else
                {
                    rows.Children.Clear();
                    rows.Children.Add(Txt(T("正在查找调用…", "Searching calls…"), 13, Muted));
                    if (criteria.Text.Length > 0) await Task.Delay(180, token);
                    result = await Task.Run(() => search(token), token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception e) when (e is HistoryBusyException or HistoryChangedException)
            {
                if (token.IsCancellationRequested) return;
                rows.Children.Clear();
                rows.Children.Add(Btn(T("索引正忙，重新加载调用", "Index busy. Reload calls"), Render, style: "soft"));
                return;
            }
            catch (Exception)
            {
                if (token.IsCancellationRequested) return;
                rows.Children.Clear();
                rows.Children.Add(Txt(T("调用记录暂时不可用，请检查记录目录。", "Call log unavailable. Check the history folder."), 13, Red));
                return;
            }
            if (token.IsCancellationRequested) return;
            var (list, (total, replies, missing)) = result;
            rows.Children.Clear();
            rows.Children.Add(Columns([
                Metric(T("调用尝试", "Attempts"), total, Ink),
                Metric(T("收到答复", "Replies"), replies, Mint),
                Metric(T("未回报模型", "Unreported model"), missing, "#986015")]));
            rows.Children.Add(Space(16));
            if (total > PageSize || callOffset > 0)
            {
                void Page(int delta) { callOffset = Math.Max(0, callOffset + delta); Render(); currentScroll?.ScrollToTop(); }
                var back = Btn(T("上一页", "Previous"), () => Page(-PageSize), style: "plain", small: true);
                var next = Btn(T("下一页", "Next"), () => Page(PageSize), style: "plain", small: true);
                back.IsEnabled = callOffset > 0; next.IsEnabled = callOffset + PageSize < total;
                rows.Children.Add(Spread(Txt($"{callOffset / PageSize + 1} / {Math.Max(1, (total + PageSize - 1) / PageSize)}", 13, Muted), Buttons(back, next)));
                rows.Children.Add(Space(12));
            }
            foreach (var row in list)
            {
                var f = row.Facts;
                var agent = new Agent { Name = row.Name, Kind = f.Adapter };
                var meta = f.Started.ToLocalTime().ToString("MM-dd  HH:mm:ss") + "   ·   " +
                    (row.Probe ? T("连接验证", "Test call") : row.Phase.Caption()) + "   ·   " +
                    T($"第 {f.Attempt} 次", $"Attempt {f.Attempt}");
                string target = f.Target ?? Method(f.Adapter);
                var who = Spread(Row(Avatar(agent, 37), X(12)), Col(Txt(row.Name + "   ·   " + target, 14, Ink, true), Space(3), Txt(meta, 12, Muted)), true);
                var summary = Col(Spread(who, Row(X(9), CallBadge(f), X(13), Symbol("\uE76C", 13, Muted))), Space(10),
                    Txt(ModelLine(f) + (f.DifferentModel ? T("    ·    与请求标识不同", "    ·    Different from request") : ""),
                        13, f.DifferentModel ? "#985116" : f.ReportedModel == null ? Muted : Violet, true),
                    Space(3), Txt(row.Title, 12.5, Muted));
                var b = Click(summary, () => InspectAttempt(row), px: 17, py: 14);
                AutomationProperties.SetName(b, T("调用详情", "Call details") + " · " + row.Name);
                rows.Children.Add(b); rows.Children.Add(Space(9));
            }
            if (list.Count == 0)
            {
                bool empty = !scoped && callState == 0 && callFilter.Length == 0;
                var go = empty ? Btn(T("前往成员与连接", "Open connections"), () => Go(View.Agents), "\uE72A", "soft", true)
                    : Btn(T("清空筛选", "Clear filters"), () => OpenActivity(), style: "soft", small: true);
                var help = empty ? T("还没有调用记录。选择已配置的成员，点击「验证调用」即可试一次。", "No calls yet. Select a configured agent and choose Test call.")
                    : T("没有符合条件的记录。", "No matching calls.");
                rows.Children.Add(Box(Spread(Txt(help, 13, Muted, false, true), go)));
            }
        }
        var state = Pick([T("全部状态", "All calls"), T("收到答复", "Replies"), T("失败或异常", "Failures & issues"),
            T("未回报模型", "Model missing"), T("模型标识不同", "Different model ID"), T("连接验证", "Test calls")],
            callState, i => { callState = i; callOffset = 0; Render(); }, T("筛选调用", "Filter calls"));
        state.Width = 162; state.Name = "CallStatus";
        query.TextChanged += (_, _) => { callFilter = query.Text.Trim(); callOffset = 0; Render(); };
        CallFacts?[] Current() => active?.Parts.Select(x => x.Latest).ToArray() ?? [];
        var live = Current();
        refreshCalls = force =>
        {
            var next = Current();
            if (force || !next.SequenceEqual(live)) { live = next; Render(); }
        };
        Render();
        return Col(Spread(Txt(T("逐次核对调用", "Inspect each attempt"), 22, Ink, true),
                Buttons(Btn(T("能力档案", "Member profiles"), () => Go(View.Profiles), "\uE9D9", "soft", true),
                    Btn(T("验证连接", "Test a connection"), () => Go(View.Agents), "\uE768", "soft", true))),
            Space(6), Txt(T("记录每一次尝试和重试。离线示例与旧版无回执的任务不计入，临时会话仅在任务内查看。",
                "Includes retries. Offline examples and older sessions without receipts are excluded. Temporary calls stay within their session."), 13, Muted, false, true),
            Space(16), scope, Spread(Hint(query, T("搜索成员、模型、请求 ID 或会话 ID", "Search agents, models, request or session IDs")), Row(X(10), state)), Space(14), rows);
    }
}
