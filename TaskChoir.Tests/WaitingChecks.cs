using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    // Optional wall-clock regression. The two child processes are this test
    // executable, including when live CLI clients are installed on the PC.
    private static async Task TestLongWait()
    {
        string host = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe");
        Agent[] agents = [
            new() { Name = "Early", Kind = Adapter.Codex, Location = host },
            new() { Name = "Silent", Kind = Adapter.Acp, Location = host, Arguments = "--acp" }
        ];
        var run = Conductor.Create("synthetic brief real-clock-612", sandbox, Flow.Parallel, 2,
            agents.Select(a => new Seat(a.Id)).ToList(), "", agents, true, HistoryMode.Temporary);
        var owner = new Conductor(new AgentRunner(), WaitPolicy.From(new Settings { Agents = [] }));
        var task = owner.Execute(run, agents);
        try
        {
            var early = run.Parts[0];
            var silent = run.Parts[1];
            Console.WriteLine($"Start {DateTimeOffset.Now:O} · TaskChoir {App.ProductVersion}");
            await Task.Delay(TimeSpan.FromSeconds(160));
            Check(early.Latest?.FirstTextAt != null && owner.Preview(early)?.Text == "early fragment" &&
                silent.Latest is { Submitted: not null, FirstTextAt: null }, "visible first fragment and one silent child");
            await Task.Delay(TimeSpan.FromSeconds(445));
            Check(owner.Waiting(early.Id) is { Attention: false } && owner.Waiting(silent.Id) is { Attention: true } &&
                run.Parts.All(p => p.Status == Step.Running), "both calls still running at 605 seconds, only silent member needs attention");
            await task.WaitAsync(TimeSpan.FromSeconds(45));
            foreach (var part in run.Parts)
            {
                var call = part.Calls.Single().Data;
                Console.WriteLine($"{part.Name} · first text {(call.FirstTextAt - call.Started)?.TotalSeconds:F1} s · total {part.Millis / 1000d:F1} s");
                Check(part.Status == Step.Done && part.Millis >= 612_000 && call is
                    { End: CallEnd.Completed, HasReply: true, ExitCode: 0, Waiting: { Mode: WaitMode.Notify, Expired: false } },
                    $"{part.Name} completed once without an automatic stop or retry");
            }
            Check(early.Answer == "cli-response" && silent.Answer == "acp-response",
                "only complete final messages become answers");
        }
        finally
        {
            owner.StopAll();
            await task.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    // Controlled monotonic time. Fire the actual cancellation callback without
    // making the regression suite wait ten minutes for every condition.
    private sealed class TestClock : TimeProvider
    {
        private long ticks;
        private readonly List<Alarm> alarms = [];
        private readonly DateTimeOffset origin = DateTimeOffset.UtcNow;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref ticks);
        public override DateTimeOffset GetUtcNow() => origin.AddTicks(GetTimestamp());
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var item = new Alarm(this, callback, state);
            lock (alarms) { alarms.Add(item); item.Change(dueTime, period); }
            return item;
        }
        internal void Advance(TimeSpan step)
        {
            Interlocked.Add(ref ticks, step.Ticks);
            Alarm[] ready;
            lock (alarms)
            {
                ready = alarms.Where(x => x.Due <= GetTimestamp()).ToArray();
                foreach (var alarm in ready) alarm.Due = long.MaxValue;
            }
            foreach (var alarm in ready) alarm.Fire();
        }
        private sealed class Alarm(TestClock parent, TimerCallback callback, object? state) : ITimer
        {
            internal long Due { get; set; }
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (parent.alarms)
                    Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : parent.GetTimestamp() + dueTime.Ticks;
                return true;
            }
            public void Dispose() { lock (parent.alarms) parent.alarms.Remove(this); }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
            internal void Fire() => callback(state);
        }
    }

    private static async Task TestWaiting()
    {
        var store = new Store(Path.Combine(sandbox, "wait"));
        File.WriteAllText(Path.Combine(store.Root, "settings.json"), """{"TimeoutMinutes":10,"Agents":[]}""");
        var old = store.ReadSettings();
        Check(old.WaitMode == WaitMode.Notify && old.TimeoutMinutes == 10, "pre-upgrade ten-minute limit becomes a non-cancelling reminder");
        var configured = new Settings { WaitMode = WaitMode.Fixed, TimeoutMinutes = 720, Agents = [] };
        store.Write(configured);
        var reread = store.ReadSettings();
        Check(reread.WaitMode == WaitMode.Fixed && reread.TimeoutMinutes == 720, "long explicit limits survive a settings reload");
        var clock = new TestClock();
        using (var soft = new CallWatch(WaitPolicy.From(old), clock, default))
        {
            clock.Advance(TimeSpan.FromSeconds(149));
            soft.Signal(CallSignal.Text, "partial");
            clock.Advance(TimeSpan.FromSeconds(451));
            Check(!soft.Token.IsCancellationRequested && !soft.Read().Attention && soft.Read().Silent.TotalSeconds == 451,
                "first text at 149 seconds keeps the live call past the former 600 second cutoff");
            clock.Advance(TimeSpan.FromHours(40));
            Check(!soft.Token.IsCancellationRequested && soft.Read().Attention, "long silence prompts a reminder with no forced stop");
            Check(soft.Adjust(false) && soft.Read().Remaining.TotalMinutes == 15 && !soft.Read().Attention, "postponing an overdue reminder counts from now");
            clock.Advance(TimeSpan.FromMinutes(16));
            soft.Signal(CallSignal.ClientActivity);
            Check(!soft.Read().Attention && soft.Read().Remaining.TotalMinutes == 10, "new activity clears the outstanding reminder");
        }
        var idle = new WaitPolicy(WaitMode.Idle, TimeSpan.FromMinutes(10));
        using (var quiet = new CallWatch(idle, clock, default))
        {
            clock.Advance(TimeSpan.FromMinutes(9));
            Check(quiet.Read().Attention && !quiet.Token.IsCancellationRequested, "one-minute warning before an idle cutoff");
            quiet.Signal(CallSignal.Headers);
            clock.Advance(TimeSpan.FromMinutes(9));
            quiet.Signal(CallSignal.Receiving);
            clock.Advance(TimeSpan.FromMinutes(9));
            Check(!quiet.Token.IsCancellationRequested && quiet.Read().Elapsed.TotalMinutes == 27,
                "HTTP headers and body progress refresh the idle interval independently of total time");
            clock.Advance(TimeSpan.FromMinutes(1));
            Check(quiet.Read().Report.Expired && quiet.Token.IsCancellationRequested && !quiet.Adjust(true),
                "idle mode cancels after a full silent interval and cannot revive the cancelled request");
        }
        var fixedLimit = new WaitPolicy(WaitMode.Fixed, TimeSpan.FromMinutes(10));
        using (var limit = new CallWatch(fixedLimit, clock, default))
        {
            clock.Advance(TimeSpan.FromMinutes(8));
            limit.Signal(CallSignal.Text, "some progress");
            Check(limit.Read().Remaining.TotalMinutes == 2, "explicit fixed limit is independent of activity");
            Check(limit.Adjust(false) && limit.Read().Remaining.TotalMinutes == 17, "adding time preserves the unused interval");
            clock.Advance(TimeSpan.FromMinutes(16));
            Check(limit.Read().Attention && limit.Adjust(true), "the pending fixed deadline can be disabled in flight");
            clock.Advance(TimeSpan.FromDays(3));
            Check(!limit.Token.IsCancellationRequested && !limit.Read().Attention && limit.Read().Report.Unlimited,
                "unlimited mode disarms an existing timer");
        }
        using (var finished = new CallWatch(idle, clock, default))
        {
            finished.Finish();
            clock.Advance(TimeSpan.FromHours(1));
            Check(!finished.Token.IsCancellationRequested && !finished.Adjust(false), "late UI processing cannot invalidate a completed reply");
        }
        using (var bounded = new CallWatch(idle, clock, default))
        {
            bounded.Signal(CallSignal.Text, "😀" + new string('x', 59_999));
            var piece = bounded.ReadText("id")!;
            Check(piece.Truncated && piece.Text.Length == 59_999 && !char.IsSurrogate(piece.Text[0]), "partial buffer is bounded and handles Unicode at its cutoff");
        }
        Agent[] users = [A("first"), A("second")];
        Session Two(int limit = 2, HistoryMode storage = HistoryMode.Plain) =>
            Conductor.Create("synthetic wait", sandbox, Flow.Parallel, limit, [new("first"), new("second")], "", users, true, storage);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var counter = 0;
        var slow = new Fixture(async (req, token) =>
        {
            req.Trace!.Data = req.Trace.Data with { Submitted = DateTimeOffset.UtcNow };
            req.Trace.Progress(CallSignal.Text, "only a partial message");
            req.Trace.TextReceived();
            if (Interlocked.Increment(ref counter) == 2) arrived.TrySetResult();
            await gate.Task.WaitAsync(token);
            return new Output("final reply");
        });
        var run = Two(2, HistoryMode.Encrypted);
        var conductor = new Conductor(slow, fixedLimit, clock);
        var pending = conductor.Execute(run, users);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Check(conductor.AdjustWait(run.Parts[0].Id, false) && conductor.Preview(run.Parts[0])?.Text == "only a partial message",
            "inspect already-received text and extend just one member");
        clock.Advance(TimeSpan.FromMinutes(11));
        gate.SetResult();
        await pending.WaitAsync(TimeSpan.FromSeconds(8));
        Check(run.Parts[0] is { Status: Step.Done, Unfinished: null, Answer: "final reply" } &&
            run.Parts[0].Latest?.Waiting is { AddedMinutes: 15, Expired: false } &&
            run.Parts[1] is { Status: Step.Failed, Answer.Length: 0, Unfinished.Text: "only a partial message" } &&
            run.Parts[1].Latest is { Issue: CallIssue.Timeout, HasReply: false } && slow.Calls.Count == 2,
            "only unextended sibling expires, preserving its incomplete output and never resending");
        store.Write(run);
        var saved = store.Load().Single();
        Check(saved.Parts[1].Unfinished?.Text == "only a partial message" &&
            !File.ReadAllText(Directory.GetFiles(store.History).Single()).Contains("only a partial message") &&
            !saved.Parts[1].Calls.Single().Metadata().Contains("only a partial message") &&
            !Store.Report(saved).Contains("only a partial message"), "partial text stays encrypted and out of receipts and final reports");
        var retry = new Fixture();
        await new Conductor(retry, WaitPolicy.From(old), clock).Execute(saved, users, saved.Parts[1]);
        Check(saved.Done && retry.Calls.Count == 1 && saved.Parts[1].Calls.Count == 2 &&
            saved.Parts[1].Unfinished?.CallId == saved.Parts[1].Calls[0].Data.Id &&
            !retry.Calls.Single().Prompt.Contains("only a partial message"), "manual retry leaves the earlier fragment attached only to the failed attempt");
        store.Delete(saved);

        var external = Two();
        await new Conductor(new Fixture((_, _) => throw new OperationCanceledException()), WaitPolicy.From(old), clock).Execute(external, users);
        Check(external.Parts.All(p => p.Latest?.Issue == CallIssue.ExternalCancellation), "upstream cancellation is not labeled as a local timeout");
        var queue = Two(1);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new Fixture(async (req, token) =>
        {
            if (req.Agent.Id == "first") await first.Task.WaitAsync(token);
            else second.TrySetResult();
            return new Output("complete");
        });
        var owner = new Conductor(calls, fixedLimit, clock);
        var queued = owner.Execute(queue, users);
        Check(owner.AdjustWait(queue.Parts[0].Id, true) && owner.Waiting(queue.Parts[1].Id) == null,
            "a queued member has no deadline and no active clock");
        clock.Advance(TimeSpan.FromHours(3));
        first.SetResult();
        await second.Task.WaitAsync(TimeSpan.FromSeconds(8));
        await queued.WaitAsync(TimeSpan.FromSeconds(8));
        Check(queue.Done && queue.Parts.All(p => p.Latest?.Waiting?.Expired == false), "a fresh timer starts when the queued member actually runs");
        await TestTimedTransports();
        await TestTimedHttp();
    }

    private sealed class PausedBody : MemoryStream
    {
        private readonly Channel<string> chunks = Channel.CreateUnbounded<string>();
        public void Send(string chunk) => chunks.Writer.TryWrite(chunk);
        private int reads;
        public int Reads => Volatile.Read(ref reads);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref reads);
            var text = await chunks.Reader.ReadAsync(cancellationToken);
            return Encoding.UTF8.GetBytes(text, buffer.Span);
        }
    }

    private static async Task TestTimedHttp()
    {
        foreach (var mode in Enum.GetValues<WaitMode>())
        {
            using var content = new PausedBody();
            var clock = new TestClock();
            var sent = 0;
            using var http = new HttpClient(new MockHttp(request =>
            {
                Interlocked.Increment(ref sent);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(content) });
            }));
            var agent = A("mock-body");
            var job = Conductor.Create("slow response", sandbox, Flow.Parallel, 1, [new(agent.Id)], "", [agent], true);
            var part = job.Parts.Single();
            var engine = new Conductor(new Fixture((r, ct) => ApiAdapter.Run(r, ct, http)), new WaitPolicy(mode, TimeSpan.FromMinutes(10)), clock);
            async Task ReadStarted(int reads)
            {
                for (int i = 0; i < 250 && content.Reads < reads; i++) await Task.Delay(10);
                if (content.Reads != reads) throw new TimeoutException("Body read not started");
            }
            var pending = engine.Execute(job, [agent]);
            try
            {
                await ReadStarted(1);
                clock.Advance(TimeSpan.FromMinutes(9));
                content.Send("{\"choices\":[{\"message\":{\"content\":\"partial");
                await ReadStarted(2);
                clock.Advance(TimeSpan.FromMinutes(2));
                if (mode != WaitMode.Fixed)
                {
                    Check(engine.Waiting(part.Id) is { Attention: false, Report.LastSignal: CallSignal.Receiving } &&
                        engine.Preview(part) == null && part.Latest?.FirstTextAt == null,
                        $"{mode} resets silence on a body chunk without displaying raw HTTP bytes");
                    clock.Advance(TimeSpan.FromMinutes(9));
                    if (mode == WaitMode.Notify)
                    {
                        Check(engine.Waiting(part.Id)?.Attention == true && !pending.IsCompleted,
                            "a long HTTP pause triggers a reminder and leaves the response stream open");
                        content.Send(" answer\"},\"finish_reason\":\"stop\"}]}");
                        content.Send("");
                    }
                }
                await pending.WaitAsync(TimeSpan.FromSeconds(5));
                Check(sent == 1 && part.Unfinished == null && (mode == WaitMode.Notify
                    ? part is { Status: Step.Done, Answer: "partial answer", Latest.HasReply: true }
                    : part is { Status: Step.Failed, Answer.Length: 0, Latest.Issue: CallIssue.Timeout }),
                    $"{mode} handles a real pending response read once, with no raw body in partial text");
            }
            finally { engine.StopAll(); }
        }
    }

    private static async Task TestTimedTransports()
    {
        var clock = new TestClock();
        var host = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe");
        var cli = new Agent { Name = "Synthetic CLI", Kind = Adapter.Codex, Location = host };
        var acp = new Agent { Name = "Synthetic ACP", Kind = Adapter.Acp, Location = host, Arguments = "--acp" };
        var job = Conductor.Create("synthetic brief pause-between-items", sandbox, Flow.Parallel, 2,
            [new(cli.Id), new(acp.Id)], "", [cli, acp], true, HistoryMode.Temporary);
        var owner = new Conductor(new AgentRunner(), new WaitPolicy(WaitMode.Idle, TimeSpan.FromMinutes(2)), clock);
        var task = owner.Execute(job, [cli, acp]);
        try
        {
            for (int i = 0; i < 350 && job.Parts.Any(p => owner.Waiting(p.Id)?.Report.LastSignal != CallSignal.ClientActivity); i++)
                await Task.Delay(15);
            Check(job.Parts.All(p => owner.Waiting(p.Id)?.Report.LastSignal == CallSignal.ClientActivity) &&
                owner.Preview(job.Parts[0])?.Text == "visible CLI fragment" && owner.Preview(job.Parts[1])?.Text == "visible ACP fragment",
                "real process pipes report tool activity while exposing only visible text in the matching session");
            owner.Stop(job.Parts[0].Id);
            clock.Advance(TimeSpan.FromMinutes(3));
            await task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(job.Parts[0] is { Status: Step.Cancelled, Unfinished.Text: "visible CLI fragment" } &&
                job.Parts[1] is { Status: Step.Failed, Unfinished.Text: "visible ACP fragment" } &&
                job.Parts[0].Latest?.Issue == CallIssue.LocalStop && job.Parts[1].Latest?.Issue == CallIssue.Timeout &&
                job.Parts.All(p => p.Answer.Length == 0 && p.Latest?.HasReply == false), "manual stop and timeout preserve fragments without marking either as successful");
            var store = new Store(Path.Combine(sandbox, "partial-temp"));
            store.Write(job);
            Check(!Directory.EnumerateFiles(store.History).Any(), "temporary mode never writes partial replies");
        }
        finally { owner.StopAll(); }

        var home = Path.Combine(sandbox, "old-session");
        var trace = CallTrace.Begin(cli, 1, true, "original prompt");
        var thread = Guid.NewGuid().ToString();
        var when = trace.Data.Started.ToLocalTime().ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture);
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(home, "sessions", when)).FullName, "rollout-wait-" + thread + ".jsonl");
        var old = trace.Data with { End = CallEnd.Failed, Issue = CallIssue.Timeout, SessionId = thread, TurnId = "turn1" };
        File.WriteAllLines(path, [
            JsonSerializer.Serialize(new { type = "session_meta", payload = new { id = thread } }),
            """{"type":"event_msg","payload":{"type":"task_started"}}""",
            """{"type":"turn_context","payload":{"turn_id":"turn1"}}""",
            """{"type":"event_msg","payload":{"type":"user_message","message":"original prompt\r\n"}}""",
            """{"type":"event_msg","payload":{"type":"reasoning","message":"private"}}""",
            """{"type":"event_msg","payload":{"type":"agent_message","message":"old visible text"}}""",
            """{"type":"event_msg","payload":{"type":"turn_aborted"}}""",
            """{"type":"event_msg","payload":{"type":"agent_message","message":"different turn"}}"""
        ]);
        Check(CodexRecord.ReadFragment(old, home)?.Text == "old visible text" &&
            CodexRecord.ReadFragment(old with { PromptDigest = CallFacts.Digest("different") }, home) == null &&
            CodexRecord.ReadFragment(old with { TurnId = "turn2" }, home) == null &&
            CodexRecord.ReadFragment(old with { KeepNative = false }, home) == null,
            "old Codex recovery requires matching prompt and thread, checks turn and excludes hidden and later messages");
    }
}
