using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestWaitingViews()
    {
        var store = new Store(Path.Combine(sandbox, "wait-views"));
        var agent = new Agent { Name = "模拟开发", Kind = Adapter.Codex, Location = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe") };
        var old = new { Chinese = true, TimeoutMinutes = 17, Agents = new[] { agent } };
        File.WriteAllText(Path.Combine(store.Root, "settings.json"), JsonSerializer.Serialize(old, Store.Compact));
        var clock = new TestClock();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixture = new Fixture(async (req, token) =>
        {
            var trace = req.Trace!;
            trace.Data = trace.Data with { Submitted = DateTimeOffset.UtcNow };
            trace.TextReceived();
            trace.Progress(CallSignal.Text, "已复现第 2 页重复。");
            await hold.Task.WaitAsync(token);
            return new Output("已完成回归检查。");
        });
        var shell = new Workbench(store, store.ReadSettings(), fixture, clock);
        var ui = new DesktopView(() => shell);
        ComboBox Pick(string id) => Walk<ComboBox>(shell).Single(c => c.Name == id);
        Button[] Named(string label) => ui.Buttons().Where(b => AutomationProperties.GetName(b) == label).ToArray();
        bool Fits(FrameworkElement control)
        {
            var corner = control.TranslatePoint(new Point(), shell);
            var bottom = corner.Y + control.ActualHeight;
            var right = corner.X + control.ActualWidth;
            if (control.ActualHeight <= 0 || control.ActualWidth <= 0 || corner.X < 0 || corner.Y < 0 ||
                right > shell.ActualWidth + 1 || bottom > shell.ActualHeight + 1) return false;
            for (var node = VisualTreeHelper.GetParent(control); node != null; node = VisualTreeHelper.GetParent(node))
            {
                if (node is not ScrollContentPresenter presenter) continue;
                var origin = presenter.TranslatePoint(new Point(), shell);
                if (corner.X < origin.X - 1 || right > origin.X + presenter.ActualWidth + 1 ||
                    corner.Y < origin.Y - 1 || bottom > origin.Y + presenter.ActualHeight + 1) return false;
            }
            return true;
        }
        await ui.Layout();
        await ui.Press("偏好设置");
        await ui.Layout(880, 570);
        var jump = Named("运行").Single();
        Check(Fits(jump), "the minimum settings window offers one click to waiting controls");
        jump.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await ui.Shot("wait-settings-zh", 880, 570);
        Check(Pick("DefaultWaitMode").SelectedIndex == (int)WaitMode.Notify && (string)Pick("DefaultWaitMinutes").SelectedItem == "17 分钟" &&
            ui.Text("不会自动停止或重发") && Fits(Pick("DefaultWaitMinutes")), "legacy settings retain a custom interval as a reminder on a small desktop");
        Pick("DefaultWaitMode").SelectedIndex = (int)WaitMode.Idle;
        Pick("DefaultWaitMinutes").SelectedItem = "90 分钟";
        await ui.Layout();
        Check(store.ReadSettings() is { WaitMode: WaitMode.Idle, TimeoutMinutes: 90 } && ui.Text("活动信号会重新计时"),
            "default mode and interval are saved via native controls");
        Pick("DefaultWaitMode").SelectedIndex = (int)WaitMode.Fixed;
        await ui.Press("协作台");
        Walk<TextBox>(shell).First(b => b.AcceptsReturn).Text = "【模拟任务】检查分页回归";
        await ui.Press("开始协作");
        Check(Pick("RunWaitMode").SelectedIndex == (int)WaitMode.Fixed && ui.Text("90 分钟停止"), "a new confirmation shows the current defaults");
        Pick("RunWaitMode").SelectedIndex = (int)WaitMode.Notify;
        Pick("RunWaitMinutes").SelectedItem = "10 分钟";
        await ui.Press("取消");
        await ui.Press("开始协作");
        Check(fixture.Calls.IsEmpty && Pick("RunWaitMode").SelectedIndex == (int)WaitMode.Fixed &&
            (string)Pick("RunWaitMinutes").SelectedItem == "90 分钟", "cancel discards the per-run override without a request");
        Pick("RunWaitMode").SelectedIndex = (int)WaitMode.Notify;
        Pick("RunWaitMinutes").SelectedItem = "10 分钟";
        await ui.Shot("wait-confirm-zh", 880, 570);
        Check(Fits(Pick("RunWaitMode")) && Fits(Pick("RunWaitMinutes")) && Fits(Named("确认发送").Single()),
            "wait controls and send button fit the minimum window with native history controls");
        await ui.Press("确认发送");
        await ui.Until(() => Named("查看片段").Length == 1);
        Check(fixture.Calls.Count == 1 && ui.Text("仅提醒 · 不自动停止") && store.ReadSettings().WaitMode == WaitMode.Fixed,
            "a per-run reminder leaves the fixed default unchanged");
        clock.Advance(TimeSpan.FromMinutes(10));
        await ui.Until(() => ui.Text("暂无新进展，仍在等待"));
        Check(ui.Text("暂无新进展，仍在等待") && ui.Text("暂时没有新进展，已继续等待") &&
            Named("只重试此项").Length == 0 && fixture.Calls.Count == 1, "an overdue reminder keeps the original call alive");
        await ui.Shot("wait-reminder-zh", 1160, 830);
        await ui.Layout(880, 570);
        Named("停止此项").Single().BringIntoView();
        await ui.Shot("wait-small-zh", 880, 570);
        var toast = Walk<Border>(shell).Single(b => b.Name == "StatusMessage");
        Rect BoundsOf(FrameworkElement item) => new(item.TranslatePoint(new Point(), shell), item.RenderSize);
        Check(!toast.IsHitTestVisible && new[] { "延长 15 分钟", "本项不限时", "查看片段", "停止此项" }.All(name =>
            Fits(Named(name).Single()) && !BoundsOf(toast).IntersectsWith(BoundsOf(Named(name).Single()))),
            "the running card can scroll all waiting actions into view at 880 by 570");
        await ui.Press("延长 15 分钟");
        Check(ui.Text("已延长 15 分钟") && !ui.Text("暂无新进展，仍在等待") && fixture.Calls.Count == 1,
            "extending a reminder clears the warning without a retry");
        clock.Advance(TimeSpan.FromMinutes(14));
        await ui.Press("本项不限时");
        clock.Advance(TimeSpan.FromDays(2));
        await ui.Press("查看回执"); await ui.Press("时间与用量");
        Check(ui.Text("手动延长") && ui.Text("15 分钟") && ui.Text("已启用") && ui.Text("最近进展"), "the live timing tab includes both manual adjustments");
        var live = fixture.Calls.Single().Trace!;
        live.Progress(CallSignal.ClientActivity);
        bool TimingShowsActivity() => Walk<TextBlock>(shell).Any(b => b.IsEnabled && b.Text.StartsWith("客户端有新进展"));
        await ui.Until(TimingShowsActivity);
        Check(TimingShowsActivity(), "a signal alone updates the live receipt without a change to model or usage");
        await ui.Press("关闭");
        Check(Named("延长 15 分钟").Length == 0 && Named("本项不限时").Length == 0 && Named("停止此项").Length == 1 &&
            ui.Text("持续等待 · 可手动停止"), "unlimited removes limit controls but preserves manual stop");
        await ui.Press("查看片段");
        TextBox Partial() => Walk<TextBox>(shell).Single(t => t.Name == "IncompleteText");
        Check(Partial().IsReadOnly && Partial().Text == "已复现第 2 页重复。" && ui.Text("不会用于自动转交"), "a visible fragment opens read-only");
        live.Progress(CallSignal.Text, "正在检查末页。");
        await ui.Until(() => Partial().Text.Contains("正在检查末页"));
        await ui.Shot("wait-preview-zh", 880, 570);
        Check(Partial().Text.EndsWith("正在检查末页。") && Fits(Partial()) && Fits(Named("复制片段").Single()),
            "live fragment follows only the current attempt and fits a small window");
        hold.SetResult();
        await ui.Until(() => ui.Text("本次调用已完成"));
        Check(ui.Text("本次调用已完成") && !ui.Text("实时更新") && fixture.Calls.Count == 1,
            "a completed call ends live preview without another request");
        await ui.Press("关闭");
        var saved = store.Load().Single().Parts.Single();
        Check(saved is { Status: Step.Done, Answer: "已完成回归检查。", Unfinished: null } &&
            saved.Latest?.Waiting is { Unlimited: true, AddedMinutes: 15, Mode: WaitMode.Notify, Expired: false } &&
            !File.ReadAllText(Directory.GetFiles(store.History).Single()).Contains("已复现第 2 页"), "the final history contains the answer and adjustments but no transient text");

        var two = new Store(Path.Combine(sandbox, "sibling-views"));
        var pair = new Settings { Chinese = false, WaitMode = WaitMode.Fixed, TimeoutMinutes = 2, Agents = [A("first"), A("second")] };
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var twins = new Fixture(async (req, token) =>
        {
            var trace = req.Trace!;
            trace.Data = trace.Data with { Submitted = DateTimeOffset.UtcNow };
            trace.TextReceived();
            if (trace.Data.Attempt == 1)
            {
                trace.Progress(CallSignal.Text, "unfinished-" + req.Agent.Id);
                await finish.Task.WaitAsync(token);
            }
            return new Output("complete-" + req.Agent.Id);
        });
        shell = new Workbench(two, pair, twins, clock);
        await ui.Layout();
        await ui.Press("Manual roles");
        Walk<TextBox>(shell).First(b => b.AcceptsReturn).Text = "Review pagination";
        await ui.Press("Start session");
        await ui.Shot("wait-confirm-en", 880, 570);
        Check(Fits(Pick("RunWaitMode")) && Fits(Pick("RunWaitMinutes")) && Fits(Named("Send").Single()),
            "the English wait picker and send button fit the smallest window");
        await ui.Press("Send");
        await ui.Until(() => Named("View partial").Length == 2);
        clock.Advance(TimeSpan.FromMinutes(1));
        await ui.Until(() => ui.Text("Time limit approaching"));
        await ui.Shot("wait-warning-en");
        Check(ui.Text("2 agents  ·  Time limit approaching") && Named("Add 15 min").Length == 2, "simultaneous warnings include both members with separate controls");
        await ui.Press("Add 15 min");
        Check(ui.Text("16:00 left") && ui.Text("01:00 left") && twins.Calls.Count == 2, "adding fifteen minutes affects only the chosen member");
        await ui.Press("No time limit");
        clock.Advance(TimeSpan.FromMinutes(5));
        await ui.Until(() => Named("View partial reply").Length == 1);
        Check(ui.Text("No limit") && ui.Text("Stopped at the configured time limit") && Named("Retry step").Length == 0 &&
            twins.Calls.Count == 2, "one expiry leaves an unlimited sibling running and disables retries until it finishes");
        finish.SetResult();
        await ui.Until(() => Named("Retry step").Length == 1);
        await ui.Press("View partial reply");
        Check(Partial().Text == "unfinished-second" && !ui.Text("Live updates"), "a stopped member keeps its own incomplete output");
        await ui.Press("Close");
        await ui.Press("Retry step");
        await ui.Shot("wait-retry-en", 880, 570);
        Check(Pick("RunWaitMode").SelectedIndex == (int)WaitMode.Notify && ui.Text("avoid duplicate charges") && Fits(Named("Retry").Single()) &&
            !ui.Text("unfinished-second") && twins.Calls.Count == 2, "timeout retry asks for confirmation and defaults to reminders only");
        await ui.Press("Cancel");
        Check(twins.Calls.Count == 2 && two.Load().Single().Parts[1].Calls.Count == 1, "cancelling a retry preserves the existing attempt");
        await ui.Press("Retry step"); await ui.Press("Retry");
        await ui.Until(() => ui.Text("2 / 2"));
        var result = two.Load().Single();
        Check(result.Done && result.Parts[0].Calls.Count == 1 && result.Parts[1].Calls.Count == 2 &&
            result.Parts[1].Latest?.Waiting?.Mode == WaitMode.Notify && twins.Calls.Count == 3 &&
            twins.Calls.Last().Agent.Id == "second" && twins.Calls.All(r => !r.Prompt.Contains("unfinished-")),
            "manual confirmation resends only the failed call and never its fragment");
        await ui.Press("Session calls"); await ui.Press("Call details · SECOND"); await ui.Press("Messages");
        Check(ui.Text("complete-second") && !ui.Text("unfinished-second"), "a successful retry shows only its completed answer");
        Pick("CallAttempt").SelectedIndex = 0; await ui.Layout();
        Check(ui.Text("Partial output") && ui.Text("unfinished-second") && !ui.Text("complete-second"),
            "the first receipt keeps its partial output separate from a later reply");
        await ui.Press("Close");
        await TestLegacyFragmentView(agent);
    }

    private static async Task TestLegacyFragmentView(Agent agent)
    {
        var store = new Store(Path.Combine(sandbox, "legacy-ui"));
        var task = Conductor.Create("旧版超时记录", store.Workspace, Flow.Parallel, 1, [new(agent.Id)], "", [agent], true);
        var part = task.Parts.Single();
        string prompt = Conductor.BuildPrompt(task, part);
        string thread = Guid.NewGuid().ToString("D");
        var call = CallTrace.Begin(agent, 1, true, prompt);
        call.Data = call.Data with { AppVersion = "1.1.0", SessionId = thread, TurnId = "old-turn", Submitted = call.Data.Started,
            End = CallEnd.Failed, Issue = CallIssue.Timeout, Finished = DateTimeOffset.UtcNow };
        part.Status = Step.Failed; part.Calls.Add(call); store.Write(task);
        var bytes = File.ReadAllBytes(Directory.GetFiles(store.History).Single());
        var home = Path.Combine(sandbox, "legacy-home");
        var folder = Directory.CreateDirectory(Path.Combine(home, "sessions", call.Data.Started.LocalDateTime
            .ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture)));
        string file = Path.Combine(folder.FullName, "rollout-legacy-" + thread + ".jsonl");
        void WriteTranscript(string input) => File.WriteAllLines(file, [
            JsonSerializer.Serialize(new { type = "session_meta", payload = new { id = thread } }),
            """{"type":"turn_context","payload":{"turn_id":"old-turn"}}""",
            JsonSerializer.Serialize(new { type = "event_msg", payload = new { type = "user_message", message = input } }),
            """{"type":"event_msg","payload":{"type":"reasoning","message":"private-event"}}""",
            """{"type":"event_msg","payload":{"type":"agent_message","message":"visible in old turn"}}""",
            """{"type":"event_msg","payload":{"type":"turn_aborted"}}""",
            """{"type":"event_msg","payload":{"type":"agent_message","message":"later-turn"}}"""
        ]);
        var before = Environment.GetEnvironmentVariable("CODEX_HOME");
        try
        {
            Environment.SetEnvironmentVariable("CODEX_HOME", home);
            var fixture = new Fixture();
            var shell = new Workbench(store, new Settings { Chinese = true, Agents = [agent], WaitMode = WaitMode.Idle }, fixture);
            var ui = new DesktopView(() => shell);
            await ui.Layout(); await ui.Press("旧版超时记录");
            WriteTranscript("other prompt");
            await ui.Press("查找原生片段"); await ui.Until(() => ui.Text("没找到与原指令匹配"));
            Check(ui.Text("没找到与原指令匹配") && !ui.Text("visible in old turn"), "legacy preview rejects a different prompt");
            WriteTranscript(prompt + "\r\n");
            await ui.Press("调用详情"); await ui.Press("本轮对话"); await ui.Press("查找原生片段");
            await ui.Until(() => ui.Text("visible in old turn"));
            Check(ui.Text("visible in old turn") && !ui.Text("private-event") && !ui.Text("later-turn") && fixture.Calls.IsEmpty,
                "explicit legacy lookup reads only the matched visible text without starting a client");
            await ui.Press("关闭");
            Check(ui.Text("无完整答复") && ui.Text("查找原生片段") && !ui.Text("visible in old turn"),
                "closing a legacy fragment restores the original receipt tab");
            await ui.Press("关闭"); await ui.Press("只重试此项");
            Check(ui.Text("避免重复计费") && Walk<ComboBox>(shell).Single(c => c.Name == "RunWaitMode").SelectedIndex == (int)WaitMode.Notify,
                "a pre-upgrade timeout also defaults to reminder-only retry");
            await ui.Press("取消");
            Check(fixture.Calls.IsEmpty && File.ReadAllBytes(Directory.GetFiles(store.History).Single()).SequenceEqual(bytes),
                "reading a native fragment and cancelling retry never rewrites the old history file");
            part.Status = Step.Running;
            call.Data = call.Data with { End = CallEnd.Running, Finished = null, Issue = null };
            store.Write(task);
            shell = new Workbench(store, new Settings { Chinese = true, Agents = [agent] }, fixture);
            await ui.Layout(); await ui.Press("旧版超时记录"); await ui.Press("只重试此项");
            Check(ui.Text("可能已在远端执行") && fixture.Calls.IsEmpty, "interrupted work requires review before a possible duplicate send");
            await ui.Press("取消");
        }
        finally { Environment.SetEnvironmentVariable("CODEX_HOME", before); }
    }
}
