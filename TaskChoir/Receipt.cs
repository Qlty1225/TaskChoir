using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private void ShowCall(CallRow row, int tab = 0)
    {
        if (UserFeedback.BallotFor(row.Run)?.State == Preference.Pending)
        {
            Go(View.Run, row.Run);
            Notify(T("盲选期间隐藏署名。选择答复或退出盲选后可打开回执。",
                "Authors are hidden. Choose a reply or leave blind review to open receipts."));
            return;
        }
        var f = row.Facts;
        var detail = new Border();
        var pages = new Border();
        WaitReport? shownWait = null;
        WaitReport? CurrentWait() => row.Facts.Waiting ?? row.Trace.Watch?.Read().Report;
        void Display(int index)
        {
            tab = index;
            f = row.Facts;
            shownWait = tab == 1 ? CurrentWait() : null;
            Button Tab(string title, int page) => Btn(title, () => Display(page), style: page == index ? "soft" : "quiet", small: true);
            pages.Child = Row(Tab(T("模型与编号", "Model & IDs"), 0), X(5), Tab(T("本轮对话", "Messages"), 3), X(5), Tab(T("时间与用量", "Timing & usage"), 1),
                X(5), Tab(T("会话核对", "Session check"), 2));
            detail.Child = ReceiptContent(row, f, index, shownWait);
        }
        var info = Col(Spread(Txt(row.Part.Name + "   ·   " + Method(f.Adapter), 15, Ink, true),
            Txt(f.Started.ToLocalTime().ToString("yyyy-MM-dd  HH:mm:ss"), 12, Muted)), Space(6), Txt(row.Run.Title, 12.5, Muted));
        if (row.Part.Calls.Count > 1)
        {
            var attempts = row.Part.Calls.ToArray();
            var pick = Pick(attempts.Select(x => T($"第 {x.Data.Attempt} 次", $"Attempt {x.Data.Attempt}") +
                "   ·   " + CallOutcome(x.Data) + "   ·   " + x.Data.Started.ToLocalTime().ToString("MM-dd  HH:mm:ss")),
                Array.IndexOf(attempts, row.Trace), i => ShowCall(row with { Trace = attempts[i] }, tab), T("切换调用", "Choose attempt"));
            pick.Name = "CallAttempt";
            info.Children.Add(Space(9)); info.Children.Add(pick);
        }
        Display(tab);
        var open = Btn(T("查看任务", "View task"), () => Go(View.Run, row.Run), "\uE8F2", "quiet", true);
        var export = Btn(T("导出回执", "Export receipt"), () => PreviewReceipt(row, tab), "\uE896", "soft", true);
        export.IsEnabled = f.End != CallEnd.Running;
        refreshDetail = null;
        if (f.End == CallEnd.Running)
            refreshDetail = () =>
            {
                // A client can signal activity without changing any persisted field.
                if (row.Facts == f && (tab != 1 || CurrentWait() == shownWait)) return;
                Display(tab);
                if (f.End != CallEnd.Running) { export.IsEnabled = true; refreshDetail = null; }
            };
        var footer = Spread(open, Buttons(export, Btn(T("关闭", "Close"), CancelDialog, style: "main", small: true)));
        Modal(T("调用详情", "Call details"), Col(info, Space(14), pages, Space(13), detail), footer, 664);
    }

    private UIElement ReceiptContent(CallRow row, CallFacts f, int tab, WaitReport? waiting)
    {
        string missing = T("未提供", "Not provided");
        var first = f.End == CallEnd.Running ? T("正在记录本次调用", "Recording this attempt") :
            f.Finished is { } end ? $"{Math.Max(0, (end - f.Started).TotalSeconds):0.00} s" : T("结束时间未知", "End time unknown");
        if (f.HttpStatus != null) first += "   ·   HTTP " + f.HttpStatus;
        if (f.ProcessId != null) first += "   ·   PID " + f.ProcessId;
        if (f.ExitCode != null) first += "   ·   " + T("退出码 ", "Exit ") + f.ExitCode;
        var lines = Col(Spread(CallBadge(f), Txt(first, 12.5, Muted)), Space(12), Rule());
        void Field(string label, string? value, bool strong = false, bool copy = false, bool optional = false)
        {
            if (optional && string.IsNullOrEmpty(value)) return;
            var name = Txt(label, 12.5, Muted, false, true);
            name.Width = 132;
            string display = value is { Length: 64 } && label.Contains("SHA-256", StringComparison.Ordinal)
                ? value[..32] + "\n" + value[32..] : value ?? missing;
            var text = Txt(display, strong ? 14 : 13, value == null ? Muted : strong ? Violet : Ink, strong, true);
            UIElement right = copy && value is { Length: > 0 } ? Spread(text,
                IconBtn("\uE8C8", T("复制", "Copy ") + label, () => Copy(value))) : text;
            lines.Children.Add(Space(copy && value != null ? 5 : 10));
            lines.Children.Add(Spread(name, right, true));
        }
        void Note(string text, bool warning = false)
        {
            lines.Children.Add(Space(13));
            lines.Children.Add(Box(Txt(text, 12.5, warning ? "#905018" : Muted, false, true),
                warning ? "#FFF4E7" : Light, 9, 10, Clear));
        }
        if (f.Issue != null) Note(IssueDescription(f), true);
        if (f.IsAcp && f.HasReply && f.ExitCode != 0)
            Note(f.ExitCode == null
                ? T("已收到完整答复。未记录到客户端退出码。", "Reply received. The client exit code was unavailable.")
                : T("已收到完整答复。客户端随后以非零状态退出，请核对客户端记录。",
                    "Reply received. The client exited with a nonzero code. Check its logs."), true);
        if (row.Part.Adopted is { } accepted && accepted.CallId == f.Id)
        {
            Note(T("用户随后从匹配的 Codex 完成事件采纳了答复。以下回执保留中断前的观察。",
                "A matching Codex completion was later accepted. This receipt preserves the original interruption."));
            Field(T("采纳于", "Accepted at"), accepted.AcceptedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
            Field(T("采纳答复 SHA-256", "Accepted SHA-256"), accepted.Digest);
        }
        if (f.AnswerDigest != null && row.Part.Latest?.Id == f.Id && CallFacts.ReplyDigest(row.Part) != f.AnswerDigest)
            Note(T("当前答复与回执摘要不符，请检查原始记录。", "The current answer differs from its receipt. Check the original record."), true);
        if (tab == 0)
        {
            Field(T("请求模型", "Requested model"), f.RequestedModel ?? (f.HasModelRequest ? T("已隐藏", "Withheld") : T("客户端默认", "Client default")));
            string? Effort(string? value) => value == null ? null : ModelOptions.Label(value) + $" ({value})";
            Field(T("请求推理强度", "Requested effort"), Effort(f.RequestedEffort) ?? T("跟随默认", "Use default"));
            Field(T("会话推理强度", "Session effort"), Effort(f.SessionEffort), optional: true);
            if (f.RequestedEffort != null || f.ReportedEffort != null)
                Field(T("回报推理强度", "Reported effort"), Effort(f.ReportedEffort));
            if (f.DifferentEffort)
                Note(T("返回的推理档位与所选档位不同。请检查客户端版本与模型权限。",
                    "The returned effort differs from the selection. Check the client version and model access."), true);
            Field(f.ModelSource == ModelEvidence.Session ? T("会话模型", "Session model") : T("回报模型", "Reported model"), f.ReportedModel, true);
            Field(T("模型来源", "Source"), f.ModelSource.Caption() + (f.ModelField == null ? "" : "   ·   " + f.ModelField));
            if (f.SessionModel != null && f.ModelSource != ModelEvidence.Session)
                Field(T("会话模型", "Session model"), f.SessionModel + "   ·   " + f.SessionModelField);
            Field(T("模型版本", "Model version"), f.ModelVersion == null ? null : f.ModelVersion + "   ·   " + f.VersionField);
            if (!f.IsApi)
            {
                Field(T("客户端版本", "Client version"), f.ClientVersion == null ? null : f.ClientVersion + "   ·   " + f.ClientVersionField);
                Field(T("协议版本", "Protocol"), f.AcpVersion == null ? null : "ACP " + f.AcpVersion, optional: true);
                if (f.Adapter == Adapter.Codex && f.KeepNative && f.SessionId != null)
                    Field(T("原生记录", "Native record"), f.NativeFound ?
                        T("找到了同一线程，详见「会话核对」", "Thread found. See Session check.") :
                        T("尚未核实，可在「会话核对」中复查", "Unconfirmed. Try Session check."));
            }
            if (f.DifferentModel)
                Note(T("请求与回报的模型标识不同。可能涉及别名、版本解析或路由切换，请核对两项标识及来源。",
                    "The model IDs differ. Check the source for aliases, version resolution or routing changes."), true);
            else if (f.ModelSource is ModelEvidence.Session or ModelEvidence.Selection)
                Note(f.ModelSource == ModelEvidence.Selection
                    ? T("客户端接受了切换指令，未在结果中回报模型。", "The client accepted the switch. It did not report a model in the result.")
                    : T("这里显示客户端的会话配置。底层服务实际使用的模型快照仍未知。", "This is the client's session setting. The backend snapshot is unknown."));
            else if (f.ReportedModel == null)
                Note(T("没有可核对的模型标识。请求参数和答复正文中的模型自述均不作为回报。", "No reported ID. Requested settings and model names in answer text are excluded."));
            lines.Children.Add(Space(13)); lines.Children.Add(Rule());
            Field(f.IsApi ? T("接口主机", "API host") : T("执行程序", "Executable"), f.Target);
            Field(T("客户端名称", "Client"), f.Client, optional: true);
            Field(T("模型提供方", "Provider"), f.ModelProvider, optional: true);
            if (f.IsApi)
            {
                Field(T("请求 ID", "Request ID"), f.RequestId, copy: true);
                Field(T("响应 ID", "Response ID"), f.ResponseId, copy: true);
                Field(T("请求 ID 来源", "Request ID source"), f.RequestIdField, optional: true);
                Field(T("系统指纹", "Fingerprint"), f.Fingerprint, optional: true);
            }
            else
            {
                Field(T("会话 ID", "Session ID"), f.SessionId, copy: true);
                Field(T("轮次 ID", "Turn ID"), f.TurnId, copy: true, optional: true);
                Field(T("结果 ID", "Result ID"), f.ResponseId, copy: true, optional: true);
            }
            Field(T("本地调用 ID", "Local call ID"), f.Id, copy: true);
            Note(T("回执来自本机观察及接口或客户端返回的字段。别名、系统指纹和客户端版本都无法独立证明后端模型版本。",
                "These are local observations and reported fields. Aliases, fingerprints and client versions cannot authenticate a backend snapshot."));
        }
        else if (tab == 1)
        {
            if (waiting is { } policy)
            {
                Field(T("等待方式", "Wait mode"), policy.Mode.Caption() + "   ·   " +
                    WaitLabels.Clock(TimeSpan.FromMilliseconds(policy.IntervalMs)));
                if (policy.AddedMinutes > 0) Field(T("手动延长", "Time added"), policy.AddedMinutes + T(" 分钟", " min"));
                if (policy.Unlimited) Field(T("本项不限时", "Limit removed"), T("已启用", "Yes"));
                Field(T("最近进展", "Last activity"), policy.LastSignal.Caption() + "   ·   " +
                    policy.LastSignalAt.ToLocalTime().ToString("HH:mm:ss.fff"));
                lines.Children.Add(Space(12)); lines.Children.Add(Rule());
            }
            var events = new List<(string Name, DateTimeOffset? Time)>
            {
                (T("开始尝试", "Attempt started"), f.Started),
                (T("启动进程", "Process started"), f.ProcessStarted),
                (T("获得会话 ID", "Session observed"), f.SessionOpened),
                (f.IsApi ? T("发起请求", "Request initiated") : T("写入指令", "Prompt written"), f.Submitted),
                (f.IsApi ? T("收到响应头", "Headers received") : T("收到结果事件", "Result event"), f.ResponseAt),
                (T("解析到文本", "Text observed"), f.FirstTextAt),
                (T("结束", "Finished"), f.Finished)
            };
            foreach (var e in events.Where(e => e.Time != null).OrderBy(e => e.Time))
            {
                var at = e.Time!.Value;
                Field(e.Name, at.ToLocalTime().ToString("HH:mm:ss.fff") + $"       +{(at - f.Started).TotalMilliseconds:N0} ms");
            }
            lines.Children.Add(Space(15)); lines.Children.Add(Rule());
            Field(T("输入 tokens", "Input tokens"), f.InputTokens?.ToString("N0"));
            Field(T("输出 tokens", "Output tokens"), f.OutputTokens?.ToString("N0"));
            Field(T("回报总额 (USD)", "Reported total (USD)"), f.ReportedCostUsd?.ToString("0.##############"), optional: true);
            Field(T("缓存读取", "Cache read"), f.CachedInputTokens?.ToString("N0"), optional: true);
            Field(T("推理 tokens", "Reasoning tokens"), f.ReasoningTokens?.ToString("N0"), optional: true);
            Note(T("这是工作台观察到的本地时间。解析到文本的时间受客户端缓冲影响。用量按原字段显示，费用以服务商账单为准。",
                "Local observations include buffering. Usage is shown as reported. Check billing with the provider."));
        }
        else if (tab == 3)
        {
            string? prompt = null;
            if (f.PromptDigest != null)
            {
                try
                {
                    var candidate = Conductor.BuildPrompt(row.Run, row.Part, row.Trace.Shared);
                    if (CallFacts.Digest(candidate) == f.PromptDigest) prompt = candidate;
                }
                catch (InvalidOperationException) { }
            }
            void Message(string title, string body, string color)
            {
                lines.Children.Add(Space(10));
                lines.Children.Add(Spread(Txt(title, 13, color, true, true),
                    IconBtn("\uE8C8", T("复制", "Copy ") + title, () => Copy(body))));
                lines.Children.Add(Box(PagedText(body, 13, 220), White, 9, 11));
            }
            if (prompt == null)
                Note(T("无法重建与原摘要一致的指令。为避免混淆，已隐藏指令内容。",
                    "The original prompt could not be reconstructed with a matching digest. It has been withheld."), true);
            else
            {
                var title = f.Submitted == null ? T("已准备指令 · 无提交记录", "Prepared prompt · No submission recorded") :
                    f.IsApi ? T("请求正文中的指令", "Prompt in the request") : T("写入客户端的指令", "Prompt written to the client");
                if (row.Trace.Shared is { Length: > 0 } ranges)
                    foreach (var range in ranges)
                    {
                        var source = row.Run.Parts.Single(p => p.Id == range.PartId);
                        Note(T($"选取范围   {source.Name} · {source.Phase.Caption()} · 第 {range.Start + 1:N0}–{range.Start + range.Length:N0} 个字符",
                            $"Shared range   {source.Name} · {source.Phase.Caption()} · characters {range.Start + 1:N0}–{range.Start + range.Length:N0}"));
                    }
                Message(title, prompt, Violet);
                if (f.ReferenceDigest != null)
                {
                    var edit = row.Run.Repair;
                    if (edit?.ReferenceDigest == f.ReferenceDigest && ImageRepair.Valid(row.Run) &&
                        edit.ReferencePng is { } reference && NativeImage.Open(reference) is { } preview)
                    {
                        Note(f.Submitted == null ? T("已准备参考图 · 无提交记录", "Prepared reference · No submission recorded") :
                            T("随本次请求提交的参考图", "Reference attached to this request"));
                        lines.Children.Add(new Image { Source = preview, MaxHeight = 210, Name = "ReceiptReference" });
                    }
                    else Note(T("参考图与回执不符，已隐藏。", "Reference withheld due to a digest mismatch."), true);
                }
            }
            if (row.Part.Latest?.Id == f.Id && f.AnswerDigest != null)
            {
                if (CallFacts.ReplyDigest(row.Part) == f.AnswerDigest)
                    Message(T("收到的答复", "Reply") + "   ·   " + row.Part.Name, row.Part.Answer, Mint);
                else Note(T("记录中的答复已变化，无法还原本次答复。", "Stored answer changed. The original reply is unavailable."), true);
            }
            else
            {
                Field(T("收到的答复", "Reply"), f.End == CallEnd.Running ? T("等待完成", "Pending") : T("无完整答复", "No completed reply"));
                if (row.Part.Unfinished is { } fragment && fragment.CallId == f.Id)
                    Message(T("未完成片段 · 不参与转交", "Partial output · Not shared"), fragment.Text, "#905018");
                else if (Recoverable(f))
                {
                    lines.Children.Add(Space(10));
                    lines.Children.Add(Btn(T("查找原生片段", "Find native text"),
                        () => ReadNativeFragment(row.Part, f, () => ShowCall(row, 3)), "\uE8B7", "soft", true));
                }
            }
            Note(T("指令按该轮的任务、分工和转交内容重建，并核对 SHA-256。客户端自行添加的上下文和内部消息不会显示。",
                "The prompt is reconstructed from the brief, assignment and shared replies and checked against its SHA-256. Client-added context and hidden messages are excluded."));
        }
        else
        {
            if (row.Run.Probe)
            {
                Field(T("随机校验码", "Challenge"), row.Part.Challenge, true);
                Field(T("核对结果", "Check result"), f.ChallengeMatched == null ? T("未完成", "Incomplete") : CallOutcome(f));
            }
            if (f.Adapter is Adapter.Codex or Adapter.Claude)
            {
                Field(T("客户端保存", "Native history"), f.KeepNative ? T("已允许保留", "Allowed") : T("本次已关闭", "Disabled for this call"));
                if (f.KeepNative && f.Adapter == Adapter.Codex)
                {
                    Field(T("原生会话文件", "Session file"), f.NativeFound ? T("调用时找到了相同线程 ID", "Thread ID matched during the call") : T("调用时未能核对", "Could not verify during this call"));
                    Field(T("原生指令核对", "Native prompt"), f.NativePromptMatched switch
                    {
                        true => T("与工作台发送的指令一致", "Matches the outbound prompt"),
                        false => T("与工作台发送的指令不同", "Different from the sent prompt"),
                        _ => T("无可比对的文本", "No comparable text")
                    });
                    Field(T("原生答复核对", "Native answer"), f.NativeAnswerMatched switch
                    {
                        true => T("与客户端返回的答复一致", "Matches the client output"),
                        false => T("与客户端返回的答复不同", "Different from client output"),
                        _ => T("无可比对的文本", "No comparable text")
                    });
                    if (f.End != CallEnd.Running && Guid.TryParseExact(f.SessionId, "D", out _))
                    {
                        void FindRecord(bool reveal) => Safe(() =>
                        {
                            if (CodexRecord.Find(f) is not { } path)
                            {
                                Notify(T("此设备上未找到对应文件。", "No matching file on this device."));
                                return;
                            }
                            if (!reveal) { Copy(path); return; }
                            using var explorer = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                                Arguments = "/select,\"" + path + "\"", UseShellExecute = false
                            });
                        });
                        var reveal = Btn(T("定位原生会话文件", "Show session file"), () => FindRecord(true), "\uE8B7", "soft", true);
                        var copy = Btn(T("复制文件路径", "Copy file path"), () => FindRecord(false), "\uE8C8", "plain", true);
                        copy.IsEnabled = reveal.IsEnabled = f.NativeFound;
                        var comparison = new Border();
                        bool checking = false;
                        async void CheckFile()
                        {
                            if (checking) return;
                            checking = true;
                            comparison.Child = Txt(T("正在读取此线程…", "Reading this thread…"), 12, Muted);
                            try
                            {
                                var check = await Task.Run(() => CodexRecord.Recheck(f));
                                reveal.IsEnabled = copy.IsEnabled = check.NativeFound;
                                string Match(bool? value) => value == true ? T("一致", "matches") :
                                    value == false ? T("不同", "differs") : T("无法比对", "unavailable");
                                bool? Compare(string? left, string? right) => left == null || right == null ? null : left == right;
                                var model = Compare(f.SessionModel, check.SessionModel);
                                var version = Compare(f.ClientVersionField == "session_meta.cli_version" ? f.ClientVersion : null, check.ClientVersion);
                                var bad = !check.NativeFound || check.NativePromptMatched == false || check.NativeAnswerMatched == false || model == false || version == false;
                                string message = !check.NativeFound ? T("未找到与线程 ID 相符的本地记录。", "No local record with this thread ID was found.") :
                                    T("重新核对了同一线程", "Rechecked the same thread") + "   ·   " +
                                    T("指令 ", "Prompt ") + Match(check.NativePromptMatched) + "   ·   " +
                                    T("答复 ", "Reply ") + Match(check.NativeAnswerMatched) + "\n" +
                                    T("会话模型 ", "Session model ") + (check.SessionModel ?? missing) + " (" + Match(model) + ")   ·   " +
                                    T("客户端 ", "Client ") + (check.ClientVersion ?? missing) + " (" + Match(version) + ")";
                                comparison.Child = Box(Txt(message, 12.5, bad ? "#985116" : Ink, false, true), bad ? "#FFF4E7" : Light, 8, 10, Clear);
                            }
                            catch (Exception)
                            {
                                comparison.Child = Txt(T("无法核对此线程。原回执保留。", "Could not check this thread. The original receipt is unchanged."), 12, Red, false, true);
                            }
                            finally { checking = false; }
                        }
                        lines.Children.Add(Space(10));
                        lines.Children.Add(Row(Btn(T("重新核对文件", "Recheck file"), CheckFile, "\uE72C", "soft", true), X(6), reveal, X(6), copy));
                        lines.Children.Add(Space(6)); lines.Children.Add(comparison);
                    }
                }
            }
            if (!f.IsApi) Field(T("会话 ID", "Session ID"), f.SessionId, copy: true);
            Field(T("指令 SHA-256", "Prompt SHA-256"), f.PromptDigest, copy: true, optional: true);
            Field(T("参考图 SHA-256", "Reference SHA-256"), f.ReferenceDigest, copy: true, optional: true);
            Field(T("答复 SHA-256", "Answer SHA-256"), f.AnswerDigest, copy: true);
            if (f.AnswerDigest != null && row.Part.Latest?.Id == f.Id)
            {
                bool matches = CallFacts.ReplyDigest(row.Part) == f.AnswerDigest;
                Field(T("当前答复", "Stored answer"), matches ? T("与记录的摘要一致", "Digest matches") : T("与记录的摘要不同", "Digest mismatch"));
            }
            Note(f.IsApi
                ? T("API 请求可能不会出现在聊天应用中。可用请求 ID 和时间向接口提供方核对。经过中转时，回报来自中转接口。", "API requests may be absent from chat history. Check the request ID and time with the endpoint operator. Proxies supply their own metadata.")
                : T("外部客户端决定会话是否显示在其界面中。可凭会话 ID 对照客户端的本地历史或日志。", "The client controls its own history view. Compare the session ID with its local records or logs."));
            Note(T("随机码核对用于检查本次往返，摘要可检查答复是否变化。本地记录可编辑，不含厂商签名，无法独立验证模型身份。",
                "A matching challenge checks the round trip. The digest checks answer consistency. These editable local records have no vendor signature and cannot authenticate a model."));
        }
        return lines;
    }

    private void PreviewReceipt(CallRow row, int tab)
    {
        string data = row.Trace.Metadata();
        var preview = Readable(data, 12.5, Math.Clamp(ActualHeight - 330, 135, 430));
        preview.Name = "ReceiptJson";
        void Back() => ShowCall(row, tab);
        void Save()
        {
            var dialog = new SaveFileDialog
            {
                Filter = "JSON|*.json", DefaultExt = ".json", FileName = "TaskChoir-call-" + row.Facts.Id,
                AddExtension = true, OverwritePrompt = true
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            File.WriteAllText(dialog.FileName, data, new UTF8Encoding(false));
            Back(); Notify(T("已保存调用回执。", "Receipt saved."));
        }
        var notice = T("回执不含任务正文、答复原文或密钥。明文文件和剪贴板中可能含主机名及会话、请求编号，请谨慎分享。",
            "No prompt, answer text or keys. Plain-text files and clipboard contents may contain hostnames and session or request IDs. Share with care.");
        Modal(T("导出调用回执", "Export call receipt"), Col(Txt(notice, 13, Muted, false, true), Space(12), preview),
            Spread(Btn(T("返回详情", "Back to details"), Back, style: "quiet", small: true),
                Buttons(Btn(T("复制 JSON", "Copy JSON"), () => Copy(data), "\uE8C8", "soft", true),
                    Btn(T("另存为", "Save as"), () => Safe(Save), "\uE74E", "main", true))), 640, Back);
    }
}
