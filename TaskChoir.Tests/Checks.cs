using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static readonly string sandbox = Path.Combine(Path.GetTempPath(), "taskchoir-tests-" + Guid.NewGuid().ToString("N"));
    private static string ExampleFolder(string name) => Path.Combine(sandbox, "Projects", name);
    private static int passed;
    // Creating a WPF Application queues Startup even if no window is shown.
    // Suppress the production entry point and use only the test sandbox.
    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        bool resilience = args is ["--check-resilience"];
        bool longWait = args is ["--check-long-wait"];
        bool benchmark = args is ["--bench-history"] or ["--measure-history"];
        bool capacity = args is ["--bench-cache"];
        bool collaboration = args is ["--check-collaboration"];
        bool versions = args is ["--check-versions"];
        bool director = args is ["--check-director"];
        bool project = args is ["--check-project"];
        bool verifier = args is ["--check-verifier"];
        bool projectVersions = args is ["--check-project-versions"];
        bool memory = args is ["--check-memory"];
        bool arena = args is ["--check-arena"];
        bool teams = args is ["--check-teams"];
        bool leader = args is ["--check-leader"];
        bool exercise = args is ["--check-exercise"];
        bool history = args is ["--check-history"];
        bool models = args is ["--check-models"];
        bool workspace = args is ["--check-workspace"];
        bool members = args is ["--check-members"];
        bool reader = args is ["--check-reader"];
        bool organize = args is ["--check-organizer"];
        bool preferences = args is ["--check-preferences"];
        bool preview = args is ["--check-preview"];
        bool recovery = args is ["--check-recovery"];
        bool background = args is ["--check-background"];
        bool held = args is ["--check-held"];
        bool office = args is ["--check-office"];
        bool report = args is ["--check-export"];
        bool voice = args is ["--check-voice"];
        bool screen = args is ["--check-screen"];
        bool spoken = args is ["--check-conversation"];
        bool guide = args is ["--check-navigation"];
        bool quick = args is ["--check-direct"];
        bool steer = args is ["--check-takeover"];
        bool layout = args is ["--check-layout"] or ["--check-layout", _];
        bool artwork = args is ["--check-artwork"] or ["--check-artwork", _] or ["--check-artwork", _, _];
        bool nativeGuide = args is ["--check-navigation-native"];
        bool speechFiles = args is ["--check-speech-files"];
        bool directory = args is ["--check-directory"];
        bool folders = args is ["--check-folders"] or ["--check-folders", _];
        int soakMinutes = 0;
        if (args is ["--soak-minutes", var length] && (!int.TryParse(length, out soakMinutes) || soakMinutes is < 1 or > 1440)) return 2;
        if (args.Length > 0 && !resilience && !layout && !artwork && !longWait && !benchmark && !capacity && !collaboration && !versions && !director &&
            !project && !verifier && !projectVersions && !memory && !arena && !teams && !leader && !exercise && !history &&
            !models && !workspace && !members && !reader && !organize && !preferences && !preview && !recovery && !background && !held && !office && !report && !voice && !screen && !spoken && !guide && !quick && !steer && !nativeGuide && !speechFiles && !directory && !folders && soakMinutes == 0) return FixtureEntry(args);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources = new ResourceDictionary { Source = new Uri("pack://application:,,,/TaskChoir;component/Theme.xaml") };
        int exit = 1;
        var ui = Dispatcher.CurrentDispatcher;
        ui.BeginInvoke(async () =>
        {
            try
            {
                Directory.CreateDirectory(sandbox);
                if (resilience)
                {
                    await TestResilience();
                    Console.WriteLine($"PASS   {passed} resilience checks");
                    exit = 0;
                    return;
                }
                if (layout)
                {
                    await TestLayout(args.Length == 2 ? args[1] : null);
                    await TestReading();
                    await TestFormattedReport();
                    Console.WriteLine($"PASS   {passed} layout checks");
                    exit = 0;
                    return;
                }
                if (artwork)
                {
                    await TestArtwork(args.Length == 2 ? args[1] : null);
                    await TestArtworkRevisions(args.Length == 3 ? args[1] : null, args.Length == 3 ? args[2] : null);
                    Console.WriteLine($"PASS   {passed} agent artwork checks");
                    exit = 0;
                    return;
                }
                if (speechFiles)
                {
                    await TestSpeechFiles();
                    Console.WriteLine($"PASS   {passed} Windows speech file checks");
                    exit = 0;
                    return;
                }
                if (nativeGuide)
                {
                    await TestNativeNavigation();
                    Console.WriteLine($"PASS   {passed} isolated local UI automation checks");
                    exit = 0;
                    return;
                }
                if (steer)
                {
                    await TestAmendment();
                    await TestQuickDirector();
                    Console.WriteLine($"PASS   {passed} takeover checks");
                    exit = 0;
                    return;
                }
                if (quick)
                {
                    await TestQuickDirector();
                    await TestDirectorViews();
                    Console.WriteLine($"PASS   {passed} quick director checks");
                    exit = 0;
                    return;
                }
                if (guide)
                {
                    await TestDeskNavigation();
                    await TestVoiceConversation();
                    Console.WriteLine($"PASS   {passed} screen guide and navigation checks");
                    exit = 0;
                    return;
                }
                if (spoken)
                {
                    await TestVoiceConversation();
                    await TestScreenViews();
                    Console.WriteLine($"PASS   {passed} voice conversation checks");
                    exit = 0;
                    return;
                }
                if (screen)
                {
                    await TestScreenViews();
                    Console.WriteLine($"PASS   {passed} screen assistance checks");
                    exit = 0;
                    return;
                }
                if (voice)
                {
                    await TestSpeechViews();
                    await TestHoldingQueue();
                    Console.WriteLine($"PASS   {passed} voice and queue interruption checks");
                    exit = 0;
                    return;
                }
                if (report)
                {
                    await TestFormattedReport();
                    await TestReading();
                    Console.WriteLine($"PASS   {passed} export and reading checks");
                    exit = 0;
                    return;
                }
                if (office)
                {
                    await TestOfficePreview();
                    await TestWorkspace();
                    Console.WriteLine($"PASS   {passed} office and brief checks");
                    exit = 0;
                    return;
                }
                if (held)
                {
                    await TestHoldingQueue();
                    await TestBackgroundViews();
                    Console.WriteLine($"PASS   {passed} queue hold and background checks");
                    exit = 0;
                    return;
                }
                if (background)
                {
                    await TestBackgroundViews();
                    await TestQueueDesktop();
                    Console.WriteLine($"PASS   {passed} background and queue checks");
                    exit = 0;
                    return;
                }
                if (recovery)
                {
                    await TestRecoveryViews();
                    await TestWaitingViews();
                    Console.WriteLine($"PASS   {passed} recovery and waiting checks");
                    exit = 0;
                    return;
                }
                if (preview)
                {
                    await TestTaskPreview();
                    Console.WriteLine($"PASS   {passed} preflight checks");
                    exit = 0;
                    return;
                }
                if (preferences)
                {
                    await TestPreferences();
                    await TestWorkingFolders();
                    await TestWaitingViews();
                    Console.WriteLine($"PASS   {passed} settings and folder checks");
                    exit = 0;
                    return;
                }
                if (organize)
                {
                    await TestOrganizer();
                    Console.WriteLine($"PASS   {passed} organizer checks");
                    exit = 0;
                    return;
                }
                if (reader)
                {
                    await TestReading();
                    Console.WriteLine($"PASS   {passed} reading and progress checks");
                    exit = 0;
                    return;
                }
                if (members)
                {
                    await TestMembers();
                    Console.WriteLine($"PASS   {passed} member checks");
                    exit = 0;
                    return;
                }
                if (workspace)
                {
                    await TestWorkspace();
                    Console.WriteLine($"PASS   {passed} workspace checks");
                    exit = 0;
                    return;
                }
                if (directory)
                {
                    await TestModelDirectory();
                    await TestDirectoryLimit();
                    Console.WriteLine($"PASS   {passed} directory checks");
                    exit = 0;
                    return;
                }
                if (models)
                {
                    await TestModelChoices();
                    Console.WriteLine($"PASS   {passed} model checks");
                    exit = 0;
                    return;
                }
                if (folders)
                {
                    await TestWorkingFolders(args.Length == 2 ? args[1] : null);
                    Console.WriteLine($"PASS   {passed} working folder checks");
                    exit = 0;
                    return;
                }
                if (history)
                {
                    await TestHistoryIndex();
                    await TestHistoryOutcomes();
                    Console.WriteLine($"PASS   {passed} history checks");
                    exit = 0;
                    return;
                }
                if (exercise)
                {
                    await TestFileExercise();
                    Console.WriteLine($"PASS   {passed} offline file exercise checks");
                    exit = 0;
                    return;
                }
                if (leader)
                {
                    await TestProjectLeader();
                    await TestLeaderViews();
                    Console.WriteLine($"PASS   {passed} led project checks");
                    exit = 0;
                    return;
                }
                if (teams)
                {
                    await TestProjectSelection(emitReport: true);
                    Console.WriteLine($"PASS   {passed} team checks");
                    exit = 0;
                    return;
                }
                if (arena)
                {
                    await TestArena();
                    Console.WriteLine($"PASS   {passed} arena checks");
                    exit = 0;
                    return;
                }
                if (memory)
                {
                    await TestCorrectionRules();
                    await TestRuleRecall();
                    Console.WriteLine($"PASS   {passed} memory checks");
                    exit = 0;
                    return;
                }
                if (projectVersions)
                {
                    await TestProjectVersions();
                    await TestProjectVersionViews();
                    Console.WriteLine($"PASS   {passed} project version checks");
                    exit = 0;
                    return;
                }
                if (verifier)
                {
                    await TestVerifier();
                    Console.WriteLine($"PASS   {passed} verifier checks");
                    exit = 0;
                    return;
                }
                if (project)
                {
                    await TestProjects();
                    await TestProjectViews();
                    Console.WriteLine($"PASS   {passed} project checks");
                    exit = 0;
                    return;
                }
                if (director)
                {
                    await TestDirector();
                    await TestDirectorViews();
                    Console.WriteLine($"PASS   {passed} coordinator checks");
                    exit = 0;
                    return;
                }
                if (versions)
                {
                    await TestRequirementVersions(emitReport: true);
                    await TestVersionViews();
                    Console.WriteLine($"PASS   {passed} version checks");
                    exit = 0;
                    return;
                }
                if (capacity)
                {
                    TestOrderCapacity(fullSize: true);
                    exit = 0;
                    return;
                }
                if (collaboration)
                {
                    await CheckCollaboration();
                    exit = 0;
                    return;
                }
                if (soakMinutes != 0)
                {
                    await SoakQueue(soakMinutes);
                    exit = 0;
                    return;
                }
                if (benchmark)
                {
                    if (args[0] == "--bench-history") await BenchmarkHistory();
                    else await MeasureHistory();
                    exit = 0;
                    return;
                }
                if (longWait)
                {
                    await TestLongWait();
                    exit = 0;
                    return;
                }
                await TestResilience();
                await TestLayout();
                await TestArtwork();
                await TestArtworkRevisions();
                await TestEngine();
                await TestCollaborationControls();
                await TestAdapters();
                await TestProviders();
                await TestProcesses();
                await TestCallRecords();
                await TestWaiting();
                await TestSessionQueue();
                TestDevelopmentDemo();
                TestWindowFrame();
                await TestViews();
                await TestWaitingViews();
                await TestQueueDesktop();
                await TestNativeRecovery();
                await TestHistoryIndex();
                await TestHistoryOutcomes();
                TestOrderCapacity(fullSize: false);
                await TestWorkingFolders();
                await TestModelChoices();
                await TestStorageRecovery();
                await TestWorkspace();
                await TestMembers();
                await TestReading();
                await TestOrganizer();
                await TestPreferences();
                await TestTaskPreview();
                await TestRecoveryViews();
                await TestBackgroundViews();
                await TestHoldingQueue();
                await TestOfficePreview();
                await TestFormattedReport();
                await TestSpeechViews();
                await TestScreenViews();
                await TestVoiceConversation();
                await TestDeskNavigation();
                await TestQuickDirector();
                await TestAmendment();
                await TestModelDirectory();
                await TestAcceptance();
                await TestLongAnswers();
                await TestUserFeedback();
                await TestProfiles();
                await TestHistoryAdvice();
                await TestCorrectionRules();
                await TestRuleRecall();
                await TestRequirementVersions();
                await TestVersionViews();
                await TestDirector();
                await TestDirectorViews();
                await TestProjects();
                await TestProjectViews();
                await TestArena();
                await TestProjectSelection();
                await TestFileExercise();
                await TestProjectLeader();
                await TestLeaderViews();
                await TestProjectVersions();
                await TestProjectVersionViews();
                Console.WriteLine($"PASS   {passed} checks");
                exit = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { ui.InvokeShutdown(); }
        });
        Dispatcher.Run();
        try { Directory.Delete(sandbox, true); } catch (IOException) { }
        return exit;
    }
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
        Console.WriteLine("PASS   " + message); passed++;
    }
    private static void Reject(Action fn, string message)
    {
        try { fn(); } catch (Exception e) when (e is InvalidOperationException or ArgumentException or InvalidDataException or DirectoryNotFoundException) { Check(true, message); return; }
        throw new Exception("Accepted " + message);
    }
    private static Agent A(string id) => new() { Id = id, Name = id.ToUpperInvariant(), Kind = Adapter.Compatible, Location = "http://127.0.0.1:1/v1/chat/completions", Model = "test" };
    private sealed class Fixture(Func<Request, CancellationToken, Task<Output>>? handler = null) : IRunner
    {
        public readonly ConcurrentQueue<Request> Calls = new();
        public int Peak;
        private int busy;
        public async Task<Output> Run(Request r, CancellationToken t)
        {
            Calls.Enqueue(r);
            int now = Interlocked.Increment(ref busy);
            lock (Calls) Peak = Math.Max(Peak, now);
            try
            {
                if (handler != null) return await handler(r, t);
                await Task.Delay(40, t);
                return new Output("reply-" + r.Agent.Id);
            }
            finally { Interlocked.Decrement(ref busy); }
        }
    }
    private static async Task TestEngine()
    {
        Zh = false;
        var all = new List<Agent> { A("alpha"), A("beta"), A("gamma") };
        List<Seat> roles = [new("alpha", "Review feasibility"), new("beta", "Estimate cost"), new("gamma", "Draft release notes")];
        Session Create(Flow mode = Flow.Parallel, string lead = "", int n = 2) =>
            Conductor.Create("Review a pagination fix", sandbox, mode, n, roles, lead, all, true);
        Reject(() => Conductor.Create("", sandbox, Flow.Parallel, 1, roles, "", all, true), "empty brief rejected");
        Reject(() => Conductor.Create("a", sandbox, Flow.Parallel, 1, roles, "", all, false), "explicit consent is required");
        Reject(() => Conductor.Create("a", sandbox, Flow.Parallel, 1, [roles[0], roles[0]], "", all, true), "duplicate participant rejected");
        Reject(() => Conductor.Create("a", sandbox, Flow.Relay, 1, [roles[0]], "", all, true), "one-person relay rejected");
        Reject(() => Create(Flow.Review, "missing"), "unknown synthesizer rejected");
        Reject(() => Create(Flow.Parallel, "", 0), "invalid concurrency rejected");
        var run = Create(Flow.Review, "beta");
        var fake = new Fixture();
        await new Conductor(fake, TimeSpan.FromSeconds(3)).Execute(run, all);
        var calls = fake.Calls.ToList();
        Check(run.Done && calls.Count == 7 && fake.Peak == 2, "3 agents, 2 concurrent, peer review and a selected synthesizer");
        Check(calls.Take(3).All(x => !x.Prompt.Contains("reply-")) && calls.Skip(3).All(x => x.Prompt.Contains("reply-alpha") && x.Prompt.Contains("reply-gamma")), "first round isolated, full peer context in later rounds");
        Check(calls[6].Agent.Id == "beta" && calls[6].Prompt.Contains("Review"), "chosen agent synthesizes work and review");
        var relay = Create(Flow.Relay); fake = new Fixture();
        await new Conductor(fake, TimeSpan.FromSeconds(3)).Execute(relay, all);
        calls = fake.Calls.ToList();
        Check(fake.Peak == 1 && calls[1].Prompt.Contains("reply-alpha") && calls[2].Prompt.Contains("reply-beta") && !calls[0].Prompt.Contains("reply-gamma"), "relay preserves order");
        int failed = 0;
        var partial = Create(Flow.Parallel, "gamma");
        fake = new Fixture((r, ct) =>
        {
            if (r.Agent.Id == "beta" && Interlocked.Increment(ref failed) == 1) throw new InvalidDataException("fixture");
            return Task.FromResult(new Output("ok"));
        });
        var manager = new Conductor(fake, TimeSpan.FromSeconds(2));
        await manager.Execute(partial, all);
        Check(!partial.Done && partial.Parts[1].Status == Step.Failed && partial.Parts.Last().Status == Step.Skipped && fake.Calls.Count == 3, "partial failure prevents synthesis");
        await manager.Execute(partial, all, partial.Parts[1]);
        Check(partial.Done && fake.Calls.Count == 5 && fake.Calls.Count(x => x.Agent.Id == "alpha") == 1, "retry runs only the failed step and its pending dependent");
        var stop = Create();
        fake = new Fixture(async (r, t) => { await Task.Delay(r.Agent.Id == "alpha" ? 2000 : 60, t); return new Output("ok"); });
        manager = new Conductor(fake, TimeSpan.FromSeconds(5));
        var task = manager.Execute(stop, all);
        manager.Stop(stop.Parts[0].Id); await task;
        Check(stop.Parts[0].Status == Step.Cancelled && stop.Count == 2, "stop one agent without stopping siblings");
        var cancel = Create(Flow.Review, "gamma");
        task = manager.Execute(cancel, all); manager.StopAll(); await task;
        Check(cancel.Parts.All(p => p.Status == Step.Cancelled), "stop all covers waiting members too");
        var timeout = Create();
        await new Conductor(fake, TimeSpan.FromMilliseconds(8)).Execute(timeout, all);
        Check(timeout.Parts.All(p => p.Status == Step.Failed), "timeout cannot report success");
        var store = new Store(Path.Combine(sandbox, "store"));
        TestHistoryLocation(run, relay, Create());
        store.Write(run); store.Write(Create());
        var after = store.Load();
        Check(after.Count == 2 && after.All(r => !r.Active) && after.Any(r => r.Done) && after.Any(r => r.Parts.All(x => x.Status == Step.Cancelled)), "recover interruption without resending");
        var settings = new Settings(); settings.Teams.Add(new Recipe("Crew", Flow.Review, roles, "gamma"));
        store.Write(settings);
        Check(store.ReadSettings().Teams[0].Seats.Count == 3, "team preset round trip");
        var plan = TeamFile.FromRecipe(settings.Teams[0]);
        var encoded = plan.Encode();
        var bound = TeamFile.Parse(encoded).Bind([A("one"), A("two"), A("three")]);
        Check(!encoded.Contains("alpha") && !encoded.Contains("gamma") && bound.Lead == "three" && bound.Seats[1].Instruction == roles[1].Instruction, "portable template excludes local IDs and rebinds roles");
        Reject(() => TeamFile.Parse(encoded.Insert(1, "\"Executable\":\"unexpected\",")), "unknown executable field in template rejected");
        Reject(() => TeamFile.Parse((plan with { Synthesis = 7 }).Encode()), "out-of-range template synthesizer rejected");
        Reject(() => plan.Bind([A("one"), A("one"), A("two")]), "duplicate bindings rejected");
        foreach (var example in new[] { "code-audit", "feature-relay", "bug-fix", "bug-fix.zh" })
        {
            var template = TeamFile.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", example + ".choir.json")));
            var members = template.Roles.Select((_, i) => A($"member-{i}")).ToList();
            var recipe = template.Bind(members);
            Check(TeamFile.FromRecipe(recipe).Encode() == template.Encode(), $"bundled template imports and preserves roles: {example}");
        }
        var testValue = Guid.NewGuid().ToString("N");
        var keyAgent = A("protected"); keyAgent.SealedKey = Store.Seal(testValue);
        Check(!keyAgent.SealedKey.Contains(testValue) && Store.Key(keyAgent) == testValue, "Windows per-user key protection round trip");
        Check(!Store.Report(run).Contains(sandbox) && !Store.Report(run).Contains("SealedKey"), "export excludes working path and connection settings");
        store.Delete(run); Check(store.Load().Count == 1, "delete a single session");
    }

    sealed class MockHttp(Func<HttpRequestMessage, Task<HttpResponseMessage>> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => response(request);
    }
    private static async Task TestAdapters()
    {
        var testValue = Guid.NewGuid().ToString("N");
        var withUserInfo = new UriBuilder("https://example.invalid") { UserName = "test", Password = testValue };
        Check(ApiAdapter.ValidEndpoint("http://127.0.0.1:11434/v1/chat/completions") && ApiAdapter.ValidEndpoint("https://example.invalid/api") &&
            !ApiAdapter.ValidEndpoint("http://example.invalid") && !ApiAdapter.ValidEndpoint(withUserInfo.Uri.AbsoluteUri) && !ApiAdapter.ValidEndpoint("https://example.invalid/?key=value"), "transport URL validation");
        var a = A("mock"); a.SealedKey = Store.Seal(testValue);
        var request = new Request(a, "brief", "raw", sandbox, false);
        using var http = new HttpClient(new MockHttp(async req =>
        {
            string sent = await req.Content!.ReadAsStringAsync();
            Check(req.Headers.Authorization?.Parameter == testValue && sent.Contains("brief") && !sent.Contains(testValue), "API key stays in authorization header");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"choices":[{"message":{"content":"OK"},"finish_reason":"stop"}],"usage":{"prompt_tokens":5,"completion_tokens":2}}""") };
        }));
        var api = await ApiAdapter.Run(request, default, http);
        Check(api.Text == "OK" && api.Input == 5 && api.OutputTokens == 2, "Chat Completions response and usage decoding");
        var codex = ProcessAdapter.ParseCli(Adapter.Codex, """
            {"type":"item.completed","item":{"type":"reasoning","text":"not for display"}}
            {"type":"item.completed","item":{"type":"agent_message","text":"final"}}
            {"type":"turn.completed","usage":{"input_tokens":120,"output_tokens":6}}
            """);
        Check(codex.Text == "final" && codex.OutputTokens == 6, "CLI parses final Codex answer only");
        Reject(() => ProcessAdapter.ParseCli(Adapter.Codex, """{"type":"turn.failed"}"""), "incomplete CLI result rejected");
        var claude = ProcessAdapter.ParseCli(Adapter.Claude, """{"subtype":"success","result":"answer","is_error":false}""");
        Check(claude.Text == "answer", "Claude Code JSON result");
        var dsh = new Agent { Kind = Adapter.DeepSeekHarness, Location = Path.Combine(sandbox, "folder with spaces", "dsh.cmd") };
        var launch = ProcessAdapter.LaunchInfo(request with { Agent = dsh, Prompt = "this-is-never-an-argument" });
        Check(launch.CreateNoWindow && !launch.UseShellExecute && !launch.Arguments.Contains("never") && launch.Arguments.Contains("--profile acp"), "fixed Harness batch entry, hidden process and stdin-only prompts");
        Check(!ProcessAdapter.Allowed(dsh with { Location = Path.Combine(sandbox, "other.cmd") }), "unsupported batch rejected");
        var frames = """
            {"id":1,"result":{"protocolVersion":1}}
            {"id":2,"result":{"sessionId":"one","models":{"currentModelId":"test"}}}
            {"id":77,"method":"session/request_permission","params":{}}
            {"method":"session/update","params":{"sessionId":"other","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"not ours"}}}}
            {"method":"session/update","params":{"sessionId":"one","update":{"sessionUpdate":"agent_thought_chunk","content":{"type":"text","text":"not output"}}}}
            {"method":"session/update","params":{"sessionId":"one","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"processed"}}}}
            {"id":4,"result":{"stopReason":"end_turn"}}
            """;
        using var output = new StringWriter();
        var reply = await ProcessAdapter.SpeakAcp(new StringReader(frames), output, request, default);
        Check(reply.Text == "processed" && output.ToString().Contains("cancelled") && output.ToString().Contains("session/prompt"), "ACP session separation, permission refusal and final answer");
        try
        {
            await ProcessAdapter.SpeakAcp(new StringReader(frames.Replace("end_turn", "max_tokens")), new StringWriter(), request, default);
            throw new Exception("truncated answer accepted");
        }
        catch (InvalidDataException) { Check(true, "truncated ACP response rejected"); }
    }
}
