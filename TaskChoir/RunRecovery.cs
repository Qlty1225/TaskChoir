using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    // The receipt supplies the status. For ACP the adapter also emits a small
    // set of localised hints. Never reflect a server message into this banner.
    private static (string Message, bool Inspect) NextRecoveryAction(Session run, Part step)
    {
        if (step.SubmissionUncertain) return (RecoveryReason(run, step), false);
        if (step.Status == Step.Cancelled && step.Latest?.Issue == CallIssue.LocalStop)
            return (T("本机已停止。请先核对回执和上游记录，避免重复提交仍在处理的请求。",
                "Stopped locally. Check the receipt and provider history before resending a request that may still be running."), false);
        if (step.Status == Step.Cancelled && step.Calls.Count == 0 && !step.QueuedAtExit)
            return (T("本步骤已取消，没有调用回执。请先核对步骤详情和客户端记录。",
                "Cancelled without a receipt. Check the step details and client history first."), false);
        if (step.Latest is not { } call || step.Status != Step.Failed ||
            Conductor.Sources(run, step).Any(p => p.Status != Step.Done))
            return (RecoveryReason(run, step), run.Probe);
        if (call.IsAcp && call.Submitted == null && (call.Issue == CallIssue.EffortSelection ||
            step.Error.StartsWith("ACP 未提供或未确认推理强度", StringComparison.Ordinal) ||
            step.Error.StartsWith("ACP did not offer or confirm", StringComparison.Ordinal)))
            return (run.Probe ? T("验证未发送。请在成员连接中读取型号并改选支持的档位。", "Test withheld. List client models in Connections and select a supported effort level.") :
                T("本步未发送。客户端未确认所选推理强度。请核对成员的模型与档位，修正后用「重新编辑」按当前连接发起新任务。",
                "This step was not sent. The client did not confirm the effort level. Check the member’s model and effort, then edit the task to use the current connection."), true);
        if (call.IsAcp && (step.Error.StartsWith("ACP 在", StringComparison.Ordinal) ||
                          step.Error.StartsWith("ACP rejected ", StringComparison.Ordinal)))
        {
            if (step.Error.Contains("账户登录或 API 密钥") || step.Error.Contains("account or API key"))
                return (call.Adapter == Adapter.DeepSeekHarness
                    ? T("请在 DeepSeek Harness 核对认证方式。登录账户请选 deepseek-account，API 密钥请核对 deepseek-official。读取型号成功仍需实际请求验证。",
                        "Check DeepSeek Harness authentication. Look for deepseek-account for sign-in or deepseek-official for API keys. Listing models alone cannot verify a request.")
                    : T("请在 ACP 客户端核对该模型的登录账户或 API 密钥。", "Check the account or API key for this model in the ACP client."), true);
            if (step.Error.Contains("重新读取型号") || step.Error.Contains("Refresh the model list"))
                return (T("请重新读取客户端的模型列表，核对模型 ID 和推理档位。", "Refresh the client’s model list and check the model ID and effort."), true);
            return (T("请核对 ACP 客户端的登录状态、模型配置和错误记录。", "Check sign-in, model settings and the error log in the ACP client."), true);
        }
        if (call.Issue == CallIssue.ApiRejected && call.HttpStatus is int status && status >= 400)
        {
            string reason = status switch
            {
                401 => T("请核对当前服务的 API 密钥和账户登录状态。", "Check the API key and account for this provider."),
                403 => T("请检查账户是否有权使用所选模型及服务区域。", "Check account permissions for the model and service region."),
                408 or 504 => T("请求超时。请先核查上游是否已经处理，再决定是否重试。", "Request timed out. Check whether the provider already processed it before retrying."),
                >= 500 => T("上游服务发生错误。请核对回执中的请求 ID 和服务状态。", "Check the request ID on the receipt and the upstream service status."),
                _ => IssueDescription(call)
            };
            return ($"HTTP {status}  ·  " + reason, status is 401 or 403 or 404);
        }
        if (call.Issue == CallIssue.InvalidReply &&
            (step.Error.Contains("已阻止传递截断") || step.Error.Contains("Incomplete output was not forwarded")))
            return (T("答复未正常结束，未继续转交。请核对输出限制，或重新编辑任务并缩小范围。",
                "The incomplete reply was withheld. Check the output limit or narrow the brief before trying again."), false);
        return (RecoveryReason(run, step), call.Issue is CallIssue.Network or CallIssue.Start or
            CallIssue.ClientExit or CallIssue.Session or CallIssue.ModelSwitch);
    }

    private void ShowRunRecovery(StackPanel page, Session run)
    {
        if (run.Offline || run.Active || run.InQueue ||
            run.Comparison != null && UserFeedback.BallotFor(run) is not { State: not Preference.Pending }) return;
        var issues = run.Parts.Where(p => NeedsRecovery(run, p))
            .OrderBy(p => p.Status == Step.Skipped ? 2 : p.Status == Step.Cancelled ? 1 : 0).ToArray();
        if (issues.Length == 0) return;

        var details = Col();
        var options = Btn(T("查看处理建议", "See options"), () => Safe(() => ShowRecovery(run)), style: "plain", small: true);
        options.Name = "RecoveryOptions";
        void Display(int index)
        {
            var step = issues[index];
            var (message, inspect) = NextRecoveryAction(run, step);
            details.Children.Clear();
            details.Children.Add(Txt(message, 13.5, Ink, false, true));
            var actions = new WrapPanel();
            void Add(string label, string key, Action action)
            {
                var button = Btn(label, () => Safe(action), style: "plain", small: true);
                AutomationProperties.SetAutomationId(button, "RecoverySummary." + key + "." + step.Id);
                AutomationProperties.SetHelpText(button, StepName(run, step));
                button.Margin = new Thickness(0, 8, 8, 0);
                actions.Children.Add(button);
            }
            bool connected = byId.TryGetValue(step.AgentId, out var member) && !member.Local;
            bool ready = connected && member!.Ready;
            if (run.Coordinator != null && step is { Status: Step.Failed, Latest.IsAcp: true })
                Add(T("按当前连接重新编辑", "Edit with current connections"), "Edit", () => Continue(run, false));
            if (inspect || !ready)
                Add(T("查看成员连接", "Open connections"), "Inspect", () =>
                {
                    connectionFilter.Reset();
                    if (connected) connectionFilter.Query = member!.Label;
                    Go(View.Agents);
                });
            if (step.Latest != null)
                Add(T("查看本次回执", "View step receipt"), "Receipt", () => ShowCall(new(run, step, step.Calls[^1])));
            Add(T("定位此步骤", "Locate step"), "Locate", () => GoToStep(run, step));
            if (ready && !queue.Busy && CanRetry(run, step))
                Add(T("核对重试请求", "Review retry request"), "Retry", () => Retry(run, step));
            if (ReplacementAgents(run, step, true).Any())
                Add(T("换模型重做", "Try another model"), "Model", () => PreviewReplacement(run, step, true));
            if (ReplacementAgents(run, step).Any())
                Add(T("换成员重做", "Try another agent"), "Replace", () => PreviewReplacement(run, step));
            details.Children.Add(actions);
        }

        string Label(Part step) => StepName(run, step) + "  ·  " +
            (run.Probe && step.Latest?.ChallengeMatched == false ? T("校验码不匹配", "Code mismatch") : step.Status.Caption());
        UIElement header = issues.Length == 1 ? Txt(Label(issues[0]), 14, "#884A12", true, true) :
            Pick(issues.Select(Label), 0, Display, T("待处理的步骤", "Steps to resolve"));
        Display(0);
        var card = Box(Col(Spread(header, Row(X(8), options)), Space(7), details), "#FFF5E8", 11, 13, "#F2DFC5");
        card.Name = "RecoverySummary";
        page.Children.Add(card);
        page.Children.Add(Space(12));
    }

    private IEnumerable<Agent> ReplacementAgents(Session run, Part step, bool same = false)
    {
        if (run.Offline || run.Probe || run.Active || run.InQueue || run.Project != null || run.Repair != null ||
            run.Revision != null || run.Change != null || run.Coordinator != null ||
            run.Comparison != null && UserFeedback.BallotFor(run) is not { State: not Preference.Pending } ||
            step.Status is not (Step.Failed or Step.Cancelled) || !run.Parts.Contains(step) ||
            string.IsNullOrWhiteSpace(run.Text) || run.Text.Length > TextLimits.Brief) return [];
        return prefs.Agents.Where(a => (a.Id == step.AgentId) == same && !a.Local && a.Ready);
    }

    private void PreviewReplacement(Session run, Part step, bool same = false)
    {
        var agents = ReplacementAgents(run, step, same).ToArray();
        if (agents.Length == 0) { Notify(T("请先检查成员连接。", "Check the available connections first.")); return; }
        var storage = run.Temporary || prefs.DefaultHistoryMode == HistoryMode.Temporary ? HistoryMode.Temporary :
            run.Storage == HistoryMode.Encrypted || prefs.DefaultHistoryMode == HistoryMode.Encrypted ? HistoryMode.Encrypted : HistoryMode.Plain;
        var model = Txt("", 13, Ink, true, true);
        var access = Txt("", 12.5, Muted, false, true);
        void Show(int index)
        {
            var agent = agents[index];
            model.Text = agent.Label + "  ·  " + RequestLabel(agent);
            access.Text = agent.IsApi
                ? T("API 不使用本地工作目录。", "API calls do not use a local working folder.")
                : T("本机客户端可按自身权限访问文件，请核对目录。", "This client can access files with its own permissions. Check the folder.");
        }
        var picker = Pick(agents.Select(a => a.Label + "  ·  " + a.Transport), 0, Show, T("新成员", "New agent"));
        picker.Name = "ReplacementAgent";
        Show(0);
        var content = Col(
            Txt(same ? T("仅带入原任务。创建单人草稿后可更改本次模型与推理强度，原任务的其他步骤不会继续。",
                "Create a single-agent draft from the brief, then choose the model and effort. The original steps stay stopped.") :
                T("仅将原始任务交给一位新成员。不会带入分工、答复或错误记录，也不会继续原流程。",
                "Start a single-agent draft with just the original brief. Previous roles, replies and errors stay out. The original workflow stays stopped."), 13.5, Ink, false, true),
            Space(13), Labeled(same ? T("当前成员", "Current agent") : T("新成员", "New agent"), picker), Space(6), model, Space(12),
            Txt(T("工作目录", "Working folder"), 13, Ink, true), Space(4),
            Txt(run.Folder.Length > 0 ? run.Folder : T("未设置", "Not set"), 13, Ink, false, true), Space(4), access, Space(12),
            Txt(T("原始任务", "Original brief") + "  ·  " + storage.Caption(), 13, Ink, true),
            Space(6), Box(Readable(run.Text, 13.5, 160), Light, 10, 12, Clear), Space(10),
            Txt(T("仅创建草稿，检查并确认发送后才会调用。", "No call is made until you review the draft and confirm sending."), 13, Mint, true, true));
        content.Name = "ReplacementPreview";
        void Create()
        {
            if (picker.SelectedIndex < 0) return;
            var member = agents[picker.SelectedIndex];
            CloseDialog();
            AskDiscard(() =>
            {
                if (!ReplacementAgents(run, step, same).Contains(member))
                {
                    Notify(T("任务或连接已变化，请重新核对。", "The task or connection changed. Check it again."));
                    return;
                }
                ResetDraft();
                draft.Seats = [new Seat(member.Id)];
                draft.Coordinate = false;
                draft.Controller = draft.Lead = "";
                draft.Mode = Flow.Parallel;
                draft.Limit = 1;
                draft.Storage = storage;
                draft.ConfirmHandoffs |= run.ConfirmHandoffs;
                draft.Folder = run.Folder;
                draft.CustomFolder = true;
                draft.Text = run.Text;
                Go(View.Compose);
                if (same) TuneModel(member); else composer?.Focus();
            });
        }
        Modal(same ? T("换模型重做", "Try another model") : T("换成员重做", "Try another agent"), content,
            Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"),
                Btn(T("创建单人草稿", "Create single-agent draft"), () => Safe(Create), style: "main")), 600, focus: picker);
    }
}
