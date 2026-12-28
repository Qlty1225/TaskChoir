using System.IO;
using System.Text;
using System.Text.Json;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    // This test binary doubles as two protocol fixtures. It receives only
    // synthetic prompts from its parent, never a live provider credential.
    private static int FixtureEntry(string[] args)
    {
        if (args is ["--simulate-interruption"]) return InterruptAfterCheckpoint();
        Console.InputEncoding = new UTF8Encoding(false);
        if (args is ["app-server"] or ["--directory"] or ["--directory-wait"])
            return DirectoryFixture(args[0]);
        if (args[0] == "-p")
        {
            if (args is not ["-p", "--output-format", "json", "--tools", "", "--no-session-persistence",
                    "--model", "fixture-sonnet", "--effort", "low"] ||
                !Console.In.ReadToEnd().Contains("synthetic brief effort-echo")) return 18;
            Console.WriteLine("""{"type":"result","result":"fixture-sonnet low","model":"resolved-sonnet"}""");
            return 0;
        }
        if (args[0] == "exec")
        {
            if (!args.Contains("--ephemeral") || !args.Contains("read-only") || args.Last() != "-") return 8;
            string request = Console.In.ReadToEnd();
            if (!request.Contains("synthetic brief", StringComparison.Ordinal)) return 7;
            Thread.Sleep(160);
            var answer = request.Contains("acp-response") ? "both: CLI and ACP" : "cli-response";
            if (request.Contains("synthetic brief effort-echo"))
            {
                if (args is not [.., "--model", "fixture-coder", "-c", "model_reasoning_effort=\"medium\"", "-"]) return 17;
                answer = "fixture-coder medium";
            }
            if (request.Contains("synthetic brief folder-echo")) answer = Environment.CurrentDirectory;
            if (request.Contains("synthetic brief image-echo"))
            {
                if (args is not [.., "--image", var path, "--skip-git-repo-check", "--sandbox", "read-only", "--json", "--color", "never", "-"] ||
                    Path.GetDirectoryName(path) == Environment.CurrentDirectory || request.Contains(path)) return 21;
                using var image = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                answer = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image)) + " " + path;
            }
            if (request.Contains("synthetic brief long-answer")) answer = "CLI " + new string('a', 73000) + " end";
            if (request.Contains(CollaborationBrief, StringComparison.Ordinal)) answer = CandidatePatch(request);
            if (request.Contains(RegressionBrief, StringComparison.Ordinal)) answer = RegressionPatch(request, args);
            if (request.Contains(BundleBrief, StringComparison.Ordinal)) answer = BundlePatch(request, args);
            Console.WriteLine(JsonSerializer.Serialize(new { type = "thread.started", thread_id = Guid.NewGuid().ToString() }));
            if (request.Contains("synthetic brief soak-sample")) Thread.Sleep(2800);
            if (request.Contains("synthetic brief real-clock-612"))
            {
                Thread.Sleep(TimeSpan.FromSeconds(149));
                Console.WriteLine("""{"type":"item.completed","item":{"type":"agent_message","text":"early fragment"}}""");
                Thread.Sleep(TimeSpan.FromSeconds(612 - 149));
            }
            if (request.Contains("pause-between-items"))
            {
                Console.WriteLine("""{"type":"item.completed","item":{"type":"reasoning","text":"exclude-this"}}""");
                Console.WriteLine("""{"type":"item.completed","item":{"type":"agent_message","text":"visible CLI fragment"}}""");
                Console.WriteLine("""{"type":"item.started","item":{"type":"command_execution","command":"exclude-command"}}""");
                Thread.Sleep(12000);
            }
            Console.WriteLine(JsonSerializer.Serialize(new { type = "item.completed", item = new { type = "agent_message", text = answer } }));
            Console.WriteLine("""{"type":"turn.completed","usage":{"input_tokens":10,"output_tokens":3}}""");
            return 0;
        }
        if (args is not (["--profile", "acp"] or ["--acp", "--stdio"] or ["--acp"] or ["acp"] or ["--acp-effort"])) return 5;
        string model = "start", effort = "low";
        string? requestFolder = null;
        while (Console.ReadLine() is { } line)
        {
            using var doc = JsonDocument.Parse(line);
            var msg = doc.RootElement;
            var id = msg.GetProperty("id").GetInt32();
            switch (msg.Text("method"))
            {
                case "initialize": Console.WriteLine(JsonSerializer.Serialize(new { id, result = new { protocolVersion = 1, agentInfo = new { name = "Test ACP", version = "0.1.2" } } })); break;
                case "session/new":
                    requestFolder = msg.GetProperty("params").Text("cwd");
                    if (args is ["--acp-effort"])
                    {
                        Console.WriteLine(SessionOptions(id, model, effort));
                        break;
                    }
                    Console.WriteLine(JsonSerializer.Serialize(new { id, result = new { sessionId = "test-session" } })); break;
                case "session/set_config_option":
                    var config = msg.GetProperty("params");
                    if (args is not ["--acp-effort"] || config.Text("sessionId") != "effort-session") return 19;
                    if (config.Text("configId") == "custom-model" && model == "start") model = config.Text("value");
                    else if (config.Text("configId") == "compute" && model == "fixture-acp") effort = config.Text("value");
                    else return 20;
                    Console.WriteLine(SessionOptions(id, model, effort));
                    break;
                case "session/set_model":
                    if (msg.GetProperty("params").Text("modelId") != "fixture-model") return 9;
                    Console.WriteLine(JsonSerializer.Serialize(new { id, result = new { } }));
                    break;
                case "session/prompt":
                    string prompt = msg.GetProperty("params").GetProperty("prompt")[0].Text("text");
                    if (!prompt.Contains("synthetic brief")) return 6;
                    if (prompt.Contains("synthetic brief soak-sample")) Thread.Sleep(2800);
                    if (prompt.Contains("synthetic brief real-clock-612")) Thread.Sleep(TimeSpan.FromSeconds(612));
                    if (prompt.Contains("please-timeout")) Thread.Sleep(20000);
                    if (prompt.Contains("pause-between-items"))
                    {
                        Console.WriteLine("""{"method":"session/update","params":{"sessionId":"other","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"exclude-this"}}}}""");
                        Console.WriteLine("""{"method":"session/update","params":{"sessionId":"test-session","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"visible ACP fragment"}}}}""");
                        Console.WriteLine("""{"method":"session/update","params":{"sessionId":"test-session","update":{"sessionUpdate":"tool_call_update","title":"exclude-tool"}}}""");
                        Thread.Sleep(12000);
                    }
                    Thread.Sleep(160);
                    string text = prompt.Contains("cli-response") ? "acp-response reviewed CLI" : "acp-response";
                    if (args is ["--acp-effort"])
                    {
                        if (model != "fixture-acp" || effort != "high" || !prompt.Contains("effort-echo")) return 21;
                        text = model + " " + effort;
                    }
                    if (prompt.Contains("synthetic brief folder-echo")) text = Environment.CurrentDirectory + "|" + requestFolder;
                    if (prompt.Contains("synthetic brief long-answer")) text = "ACP " + new string('b', 73000) + " end";
                    string sessionId = args is ["--acp-effort"] ? "effort-session" : "test-session";
                    Console.WriteLine(JsonSerializer.Serialize(new { method = "session/update", @params = new { sessionId, update = new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text } } } }));
                    Console.WriteLine(JsonSerializer.Serialize(new { id, result = new { stopReason = "end_turn" } }));
                    if (prompt.Contains("synthetic brief delayed-exit")) Thread.Sleep(1100);
                    if (prompt.Contains("synthetic brief slow-group-exit")) Thread.Sleep(3600);
                    if (prompt.Contains("synthetic brief trailing-output")) Console.WriteLine(new string('x', 512 * 1024));
                    if (prompt.Contains("synthetic brief held-exit")) Thread.Sleep(30000);
                    if (prompt.Contains("synthetic brief nonzero-exit")) return 23;
                    return 0;
            }
        }
        return 0;
    }
    private static async Task TestAcpShutdown()
    {
        var host = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe");
        var client = new Agent { Id = "closing", Name = "Closing", Kind = Adapter.Acp, Location = host, Arguments = "--acp" };
        var store = new Store(Path.Combine(sandbox, "acp-end-turn"));
        var queue = new SessionQueue(store, new AgentRunner());
        var members = Enumerable.Range(0, 3).Select(i => client with { Id = $"late-{i}", Name = $"Late {i}" }).ToList();
        var slow = Conductor.Create("synthetic brief slow-group-exit", store.Workspace, Flow.Parallel, 3,
            members.Select(a => new Seat(a.Id)).ToList(), "", members, true, HistoryMode.Encrypted);
        queue.Submit(slow, members, new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(30)));
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(38));
        var receipts = Store.ReadSession(store.History, slow.Id).Parts;
        Check(slow.Done && receipts.Count == 3 && receipts.All(p => p.Calls.Count == 1 && p.Answer == "acp-response" &&
            p.Latest is { HasReply: true, ProcessId: > 0, ExitCode: 0 }) &&
            receipts.Select(p => p.Latest!.Id).Distinct().Count() == 3,
            "three ACP clients finish once after slow shutdown, observed exit codes " +
            string.Join(",", receipts.Select(p => p.Latest?.ExitCode?.ToString() ?? "unknown")));
        foreach (var (test, code) in new (string, int?)[] {
            ("trailing-output", 0), ("delayed-exit", 0), ("nonzero-exit", 23), ("held-exit", null) })
        {
            var job = Conductor.Create("synthetic brief " + test, store.Workspace, Flow.Parallel, 1, [new Seat(client.Id)],
                "", [client], true, HistoryMode.Encrypted);
            queue.Submit(job, [client], new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(15)));
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(18));
            var saved = Store.ReadSession(store.History, job.Id).Parts.Single();
            var receipt = saved.Latest;
            Check(job.Done && !job.SaveFailed && saved.Status == Step.Done && saved.Answer == "acp-response" &&
                saved.Calls.Count == 1 && receipt is { IsAcp: true, HasReply: true, ProcessId: > 0 } &&
                receipt.ProcessId == job.Parts.Single().Latest?.ProcessId && receipt.AnswerDigest == CallFacts.Digest(saved.Answer) &&
                receipt.ExitCode == code && saved.Millis < 15000,
                $"ACP {test} preserves the completed answer and observed exit code " +
                $"(expected {code?.ToString() ?? "unknown"}, got {receipt?.ExitCode?.ToString() ?? "unknown"}, " +
                $"length {saved.Answer.Length}, PID matched {receipt?.ProcessId == job.Parts.Single().Latest?.ProcessId})");
            if (code == 0) continue;
            var shell = new Workbench(store, new Settings { Chinese = true, Agents = [client] }, new Fixture());
            var ui = new DesktopView(() => shell);
            await ui.Layout();
            await ui.Press(job.Title);
            await ui.Press("查看回执");
            Check(code == null ? ui.Text("未记录到客户端退出码") && !ui.Text("退出码 0") :
                ui.Text("退出码 23") && ui.Text("非零状态退出"), $"receipt distinguishes ACP {test} from a clean exit");
            await ui.Press("关闭");
        }
        const string prompt = "synthetic brief held-exit";
        var trace = CallTrace.Begin(client, 1, false, prompt);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var pending = ProcessAdapter.Run(new Request(client, prompt, prompt, store.Workspace, true, trace), cancel.Token);
        while (trace.Data.ResponseAt == null && !pending.IsCompleted) await Task.Delay(10);
        cancel.Cancel();
        bool stopped = false;
        try { await pending.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (OperationCanceledException) { stopped = true; }
        Check(stopped && trace.Data.ResponseAt != null && trace.Data.ProcessId > 0 && trace.Data.ExitCode != 0,
            "a local stop during ACP shutdown cancels the wait without inventing a clean exit");
    }

    private static async Task TestProcesses()
    {
        // Use a path with spaces and UTF-8 text in both directions.
        string folder = Directory.CreateDirectory(Path.Combine(sandbox, "测试 folder")).FullName;
        var executable = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe");
        var agents = new List<Agent>{
            new(){Id="fixture-cli",Name="CLI fixture",Kind=Adapter.Codex,Location=executable},
            new(){Id="fixture-acp",Name="ACP fixture",Kind=Adapter.DeepSeekHarness,Location=executable}
        };
        var session = Conductor.Create("synthetic brief 任务 42", folder, Flow.Review, 2, [new Seat(agents[0].Id), new Seat(agents[1].Id)], agents[0].Id, agents, true);
        var engine = new Conductor(new AgentRunner(), TimeSpan.FromSeconds(12));
        int max = 0;
        engine.Changed += () => max = Math.Max(max, session.Parts.Count(x => x.Status == Step.Running));
        await engine.Execute(session, agents);
        Check(session.Done && max == 2 && session.Parts.Count == 5 && session.Parts[0].Answer == "cli-response" && session.Parts[1].Answer == "acp-response",
            "two independent OS processes in parallel via CLI and ACP");
        Check(session.Parts[3].Answer.Contains("reviewed CLI") && session.Parts[4].Answer == "both: CLI and ACP", "real pipe handoff, review and synthesis across five calls");
        Check(session.Parts.All(p => p.Latest is { ProcessId: > 0, ExitCode: 0, SessionId: not null, HasReply: true, ReportedModel: null }) &&
            session.Parts.Select(p => p.Latest!.Id).Distinct().Count() == 5, "each process has its own receipt without inventing a model ID");
        Check(session.Parts[1].Latest is { AcpVersion: 1, ClientVersion: "0.1.2", ClientVersionField: "agentInfo.version", SessionId: "test-session" },
            "ACP client, protocol and session are recorded separately");
        Check(session.Parts[0].Latest is { SessionOpened: not null, FirstTextAt: not null, InputTokens: 10, OutputTokens: 3 } c &&
            c.FirstTextAt <= c.ResponseAt && c.ResponseAt <= c.Finished && !c.KeepNative, "Codex stdout milestones and usage are observable without persistence");
        var timed = Conductor.Create("synthetic brief please-timeout", folder, Flow.Parallel, 1, [new Seat(agents[1].Id)], "", agents, true);
        await new Conductor(new AgentRunner(), TimeSpan.FromMilliseconds(800)).Execute(timed, agents);
        Check(timed.Parts[0].Status == Step.Failed && timed.Parts[0].Millis < 8000, "timeout stops the local ACP child process");
        Check(timed.Parts[0].Latest is { HasReply: false, End: CallEnd.Failed, AnswerDigest: null, Issue: CallIssue.Timeout }, "timeout never creates a successful receipt");
    }
}
