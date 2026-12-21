using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestRecoveryViews()
    {
        Zh = true;
        var members = new List<Agent> { A("writer") with { Name = "资料整理" }, A("review") with { Name = "核对数据" }, A("editor") with { Name = "汇总报告" } };
        var prefs = new Settings { Chinese = true, Agents = members };
        var policy = new WaitPolicy(WaitMode.Notify, TimeSpan.FromMinutes(10));
        var store = new Store(Path.Combine(sandbox, "recovery-ui"));
        Session New(bool confirm = false) => Conductor.Create("核对本季度销量变化和各项数据来源", store.Workspace, Flow.Relay, 1,
            members.Select(a => new Seat(a.Id)).ToList(), "", members, true, HistoryMode.Encrypted, confirm);
        int attempts = 0;
        string response = "已经确认，数字与原表一致。";
        var fixture = new Fixture(async (request, token) =>
        {
            var trace = request.Trace!;
            bool reject = request.Agent.Id == "review" && attempts++ == 0;
            trace.Update(f => f with { Submitted = DateTimeOffset.UtcNow, HttpStatus = reject ? 429 : 200 });
            await Task.Delay(12, token);
            if (reject) throw new HttpRequestException("simulated rate limit");
            trace.TextReceived();
            return new Output(request.Agent.Id == "review" ? response : "已整理三张报表。");
        });
        var queue = new SessionQueue(store, fixture);
        var shell = new Workbench(store, prefs, queue);
        var ui = new DesktopView(() => shell);
        CheckBox Follow() => Walk<CheckBox>(shell).Single(c => c.Name == "ResumeAfterRetry" && c.IsEnabled);
        bool Has(string label) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == label);
        async Task End()
        {
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(6));
            await ui.Layout();
        }
        async Task<Session> Fail(bool confirm = false)
        {
            attempts = 0;
            var job = New(confirm);
            queue.Submit(job, members, policy);
            await End();
            return job;
        }
        await ui.Layout();
        var run = await Fail();
        var first = run.Parts[0]; var second = run.Parts[1]; var third = run.Parts[2];
        var original = first.Latest?.Id;
        Check(fixture.Calls.Count == 2 && first.Status == Step.Done && second.Status == Step.Failed &&
            third.Status == Step.Skipped && Has("查看处理建议") && Has("选择重试范围"), "the interrupted relay surfaces recovery and keeps the unsent step");
        Check(Conductor.RetrySteps(run, second).SequenceEqual([second, third]), "retry scope contains only the failure and its never-sent successor");
        await ui.Press("查看处理建议");
        Check(ui.Text("检查配额") && ui.Text("有提交记录") && ui.Text("先处理步骤 2") && Has("核对回执") &&
            Has("阅读已有答复") && ui.Buttons().Count(b => AutomationProperties.GetName(b) == "检查重试") == 1,
            "recovery explains a rate limit, prior submission and blocked inputs without offering a retry for an ineligible step");
        await ui.Shot("recovery-zh", 1180, 840);
        await ui.Press("核对回执");
        Check(ui.Text("429") && fixture.Calls.Count == 2, "the original receipt opens without sending anything");
        await ui.Press("关闭");
        await ui.Press("查看处理建议"); await ui.Press("检查重试");
        Check(Follow().IsChecked == false && ui.Text("本次只调用 1 次") && ui.Text("汇总报告"), "retry scope defaults to a single, named call");
        await ui.Press("取消");
        Check(fixture.Calls.Count == 2 && second.Calls.Count == 1 && third.Status == Step.Skipped, "cancelling scope selection leaves execution untouched");
        Zh = false;
        await ui.Press("选择重试范围");
        await ui.Shot("retry-scope-small-en", 880, 570);
        Check(ui.Text("One call only") && Follow().IsChecked == false, "compact English scope selection explains its conservative default");
        await ui.Press("Review retry");
        Check(Has("Retry") && ui.Text("Retry only this step"), "the send confirmation discloses that follow-up handoffs wait");
        await ui.Press("Cancel");
        Zh = true;
        Check(fixture.Calls.Count == 2 && second.Status == Step.Failed && third.Calls.Count == 0, "cancelling the final review preserves prior receipts without retrying");
        await ui.Press("选择重试范围"); await ui.Press("核对重试"); await ui.Press("确认重试");
        await End();
        Check(first.Latest?.Id == original && first.Calls.Count == 1 && second.Calls.Count == 2 && second.Status == Step.Done &&
            third.Status == Step.Waiting && fixture.Calls.Count == 3 && Has("检查并转交") && !Has("查看处理建议"),
            "retry-only sends exactly one request and pauses the dependent step");
        var restored = store.Load().Single();
        Check(restored.Parts[0].Latest?.Id == original && restored.Parts[1].Calls.Count == 2 &&
            restored.Parts[2].Status == Step.Waiting && Conductor.ReadyHandoffs(restored).Single().AgentId == "editor",
            "encrypted history keeps both attempts and the pending approval across reload");
        await ui.Press("检查并转交"); await ui.Press("确认转交"); await End();
        Check(fixture.Calls.Count == 4 && fixture.Calls.Last().Agent.Id == "editor" && run.Done, "manual approval releases only the pending relay step");

        async Task OptIn()
        {
            await ui.Press("选择重试范围");
            var follow = Follow();
            follow.IsChecked = true;
            follow.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(ui.Text("最多调用 2 次"), "the opt-in budget includes the originally unsent step");
            await ui.Press("核对重试");
            Check(ui.Text("使用当前连接重试") && ui.Text("汇总报告"), "resumption is visible in the final send review");
            await ui.Press("确认重试"); await End();
        }
        var resume = await Fail();
        await OptIn();
        Check(fixture.Calls.Count == 8 && resume.Done && resume.Parts[2].Calls.Count == 1, "explicit continuation runs the never-sent dependent once");
        response = new string('x', 61000);
        var longReply = await Fail();
        await OptIn();
        Check(fixture.Calls.Count == 11 && longReply.Parts[2].Status == Step.Waiting, "automatic continuation pauses at the length guard");
        response = "API_KEY=" + Guid.NewGuid().ToString("N");
        var sensitive = await Fail();
        await OptIn();
        Check(fixture.Calls.Count == 14 && sensitive.Parts[2].Status == Step.Waiting, "automatic continuation still checks credentials");
        response = "ok";
        var gated = New(true);
        queue.Submit(gated, members, policy); await End();
        attempts = 0;
        await ui.Press("检查并转交"); await ui.Press("确认转交"); await End();
        Check(gated.Parts[1].Status == Step.Failed && !Has("选择重试范围") && Has("只重试此项"),
            "per-handoff approval cannot be weakened by retry controls");

        var parallel = Conductor.Create("Parallel with two different failures", store.Workspace, Flow.Parallel, 2,
            members.Take(2).Select(a => new Seat(a.Id)).ToList(), "editor", members, true);
        var lead = parallel.Parts[0]; var other = parallel.Parts[1]; var summary = parallel.Parts[2];
        lead.Status = other.Status = Step.Failed; summary.Status = Step.Skipped;
        Check(Conductor.RetrySteps(parallel, lead).SequenceEqual([lead]), "another failed input keeps synthesis blocked");
        lead.Status = Step.Done;
        Check(Conductor.RetrySteps(parallel, other).SequenceEqual([other, summary]), "retrying the last missing input can unblock synthesis");
        summary.Status = Step.Cancelled;
        Check(Conductor.RetrySteps(parallel, other).Count == 1, "an explicit stop remains outside retry scope");
        summary.Status = Step.Skipped;
        summary.Calls.Add(first.Calls[0]);
        Check(Conductor.RetrySteps(parallel, other).Count == 1, "retry scope never resends a successor with a receipt");
        int tested = 0;
        var probes = new Fixture(async (request, token) =>
        {
            request.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, HttpStatus = 200 });
            await Task.Delay(12, token);
            request.Trace.TextReceived();
            return new Output(request.Agent.Id == "review" && tested++ == 0 ? "wrong code" : request.Prompt.Split('\n')[^1]);
        });
        queue = new SessionQueue(store, probes);
        shell = new Workbench(store, prefs, queue);
        await ui.Layout();
        var group = Conductor.ConnectionCheck(members, store.Workspace, HistoryMode.Encrypted, 2);
        queue.Submit(group, members, policy); await End();
        Check(group.Matched == 2 && probes.Calls.Count == 3 && Has("查看处理建议"), "mismatched verification codes surface the same recovery path");
        await ui.Press("查看处理建议");
        Check(Has("单独验证") && !Has("检查重试") && ui.Text("校验码不一致"), "a mismatch offers an independent probe instead of reusing the old challenge");
        await ui.Press("单独验证"); await ui.Press("取消");
        Check(probes.Calls.Count == 3, "cancelled verification sends nothing");
        await ui.Press("查看处理建议"); await ui.Press("单独验证"); await ui.Press("发送验证"); await End();
        var again = probes.Calls.Last();
        Check(group.Matched == 2 && probes.Calls.Count == 4 && again.Agent.Id == "review" &&
            !again.Prompt.Contains(group.Parts[1].Challenge!) && !again.Prompt.Contains(run.Text) &&
            store.Load().Any(r => r.Probe && r.Matched == 1 && r.Parts.Count == 1 && r.Storage == HistoryMode.Encrypted),
            "a fresh single-agent probe retains privacy settings without sending the original task or changing the old result");
    }
}
