using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    // A trusted standalone regression program, built only from this literal.
    // It checks its own token and argv before building a tiny C# candidate.
    private const string CheckProgram = """
        using System;
        using System.IO;
        using System.Text;
        using System.Diagnostics;
        using System.Threading;
        using System.Runtime.InteropServices;
        using System.Security.Principal;
        internal class CheckProgram {
            [DllImport("advapi32.dll", SetLastError=true)]
            static extern bool GetTokenInformation(IntPtr token, int field, out int information, int bytes, out int length);
            static int Main(string[] args) {
                int container, length;
                if (!GetTokenInformation(WindowsIdentity.GetCurrent().Token, 29, out container, 4, out length) || container != 1)
                    return 21;
                Console.WriteLine("APPCONTAINER");
                if (Environment.GetEnvironmentVariable("TASKCHOIR_TEST_UNSHARED") != null) return 22;
                var file = "Calculation.cs";
                if (!File.Exists(file)) return 23;
                if (args[0] == "timeout") { Thread.Sleep(20000); return 30; }
                if (args[0] == "mutate") { File.AppendAllText(file, "changed"); return 0; }
                if (args[0] == "log") { Console.WriteLine(new String('x', 50000)); return 1; }
                if (args[0] == "secret") { Console.WriteLine("password=synthetic-example"); return 1; }
                if (args[0] == "probe") {
                    if (args.Length != 5 || args[1] != "two words" || args[2] != "a\"b" || args[3] != @"tail\" || args[4].Length != 0) return 24;
                    File.WriteAllText("scratch.tmp", "ready");
                    Console.WriteLine("READY");
                    return 0;
                }
                if (args[0] != "test" && args[0] != "bundle") return 25;
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "probe.tmp"), "ready");
                string compiler = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
                var info = new ProcessStartInfo(compiler, "/noconfig /nologo /utf8output /target:library /out:Sample.dll Calculation.cs");
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardError = true;
                info.RedirectStandardOutput = true;
                using (var process = Process.Start(info)) {
                    string output = process.StandardOutput.ReadToEnd();
                    string error = process.StandardError.ReadToEnd();
                    process.WaitForExit();
                    if (process.ExitCode != 0) { Console.WriteLine("COMPILE FAILED " + process.ExitCode + " " + output + " " + error); return 1; }
                }
                var module = System.Reflection.Assembly.Load(File.ReadAllBytes("Sample.dll"));
                var method = module.GetType("Price").GetMethod("Total");
                int[] values = { 0, 20, 99, 100, 101, 120, 225 };
                int failures = 0;
                foreach (int n in values) {
                    int expected = n >= 100 ? n : n + 6;
                    int actual = (int)method.Invoke(null, new object[] { n });
                    if (actual != expected) failures++;
                    Console.WriteLine("CASE {0} {1} {2}", n, expected, actual);
                }
                if (args[0] == "bundle") {
                    string terms = File.ReadAllText("terms.txt");
                    bool free = terms == "Free delivery from 100";
                    int total = (int)method.Invoke(null, new object[] { 100 });
                    if (!free || total != 100) failures++;
                    Console.WriteLine("OFFER {0} TOTAL {1}", terms, total);
                }
                return failures == 0 ? 0 : 1;
            }
        }
        """;
    private static async Task<string> MakeVerifier()
    {
        string folder = Directory.CreateDirectory(Path.Combine(sandbox, "trusted-test")).FullName;
        File.WriteAllText(Path.Combine(folder, "Program.cs"), CheckProgram, new UTF8Encoding(true));
        string compiler = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
        var config = new ProcessStartInfo(compiler)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
            ArgumentList = { "/nologo", "/target:exe", "/out:Verify.exe", "Program.cs" },
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var process = Process.Start(config)!;
        var text = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidDataException(text + await process.StandardError.ReadToEndAsync());
        return Path.Combine(folder, "Verify.exe");
    }
    private const string OriginalCode = "public class Price { public static int Total(int amount) { return amount + 6; } }";
    private const string RegressionBrief = "synthetic brief · free delivery on orders of 100 or more";
    private const string RepairedCode = "amount >= 100 ? amount : amount + 6";
    private static string RegressionPatch(string request, string[] args)
    {
        if (File.ReadAllText("Calculation.cs") != OriginalCode || !request.Contains(OriginalCode) ||
            request.Contains("CASE ") || request.Contains("APPCONTAINER") || request.Contains("Verify.exe") ||
            Directory.GetFiles(".").Length != 1) throw new InvalidDataException();
        var correct = args.Contains("price-a") || request.Contains("\"issue\":\"Regression\"");
        return JsonSerializer.Serialize(new { edits = new[] { new { path = "Calculation.cs", old = "amount + 6",
            @new = correct ? RepairedCode : RepairedCode.Replace(">=", ">") } } });
    }
    private static async Task TestVerifier()
    {
        var program = await MakeVerifier();
        var files = new[] { new SourceFile("Calculation.cs", "", false, true, "").WithText(OriginalCode) };
        var work = new ProjectCopy(files);
        var tool = Directory.CreateTempSubdirectory("TaskChoir-Tool-");
        var temp = Directory.CreateTempSubdirectory("TaskChoir-Scratch-");
        try
        {
            var exe = Path.Combine(tool.FullName, "Verify.exe");
            File.Copy(program, exe);
            var result = await Task.Run(() => RestrictedProcess.Run(exe, ["probe", "two words", "a\"b", @"tail\", ""],
                new DirectoryInfo(work.Folder), tool, temp, 15, default));
            Console.WriteLine($"Token check {result.Code} {result.Log}");
            Check(result.Code == 0 && result.Log.Contains("APPCONTAINER") && result.Log.Contains("READY"), "isolated Windows validator checks its own token, quoting and working directory");
            var tested = await Task.Run(() => RestrictedProcess.Run(exe, ["test"], new DirectoryInfo(work.Folder), tool, temp, 15, default));
            Console.WriteLine($"Tester {tested.Code} {tested.Log}");
            Check(tested.Code == 1 && tested.Log.Contains("CASE 120 120 126"), "isolated compiler reproduces the original fee bug");
        }
        finally { work.Dispose(); tool.Delete(true); temp.Delete(true); }
        await TestProjectRegression(program, files);
    }

    private static async Task TestProjectRegression(string program, SourceFile[] files)
    {
        using var project = new ProjectCopy(files);
        var store = new Store(Path.Combine(sandbox, "regression-records"));
        string path = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe");
        var agents = new[] { "price-a", "price-b" }.Select(id =>
            new Agent { Id = id, Name = id, Kind = Adapter.Codex, Location = path, Model = id }).ToArray();
        VerifierSpec Spec(string test = "test", int seconds = 15) =>
            VerifierSpec.Create(project.Folder, program, [test], seconds);
        var tool = Spec();
        Session New(VerifierSpec spec) => ProjectRun.Create(RegressionBrief, project.Folder, files,
            [new FileRule("Calculation.cs", FileTest.Contains, "public class Price")], agents, 2, 20, true,
            HistoryMode.Encrypted, spec);
        var run = New(tool);
        Check(run.Baseline == null && run.Parts.All(p => p.Calls.Count == 0),
            "choosing a pinned tool does not execute it or send anything");
        var queue = new SessionQueue(store, new AgentRunner());
        ProjectRun.Authorize(run, run.Parts, true);
        string? previous = Environment.GetEnvironmentVariable("TASKCHOIR_TEST_UNSHARED");
        Environment.SetEnvironmentVariable("TASKCHOIR_TEST_UNSHARED", "example");
        try
        {
            queue.Submit(run, agents, run.Project!.Budget);
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(60));
        }
        finally { Environment.SetEnvironmentVariable("TASKCHOIR_TEST_UNSHARED", previous); }
        Console.WriteLine($"Baseline {run.Baseline?.State} {run.Baseline?.Log}");
        foreach (var p in run.Parts) Console.WriteLine($"{p.AgentId} {p.Status} {p.Error} {p.Verification?.State} {p.Verification?.Log}");
        Check(run.Baseline is { State: VerificationState.Failed, Code: 1 } && run.Baseline.Log.Contains("CASE 100 100 106"),
            "preflight compiles the unmodified project and observes the failing boundary before any worker starts");
        Check(run.Done && run.Parts.Count == 3 && ProjectRun.Valid(run) &&
            run.Parts[0].Verification is { State: VerificationState.Passed, Code: 0 } &&
            run.Parts[1] is { Proof.Passed: true, Verification.State: VerificationState.Failed } &&
            run.Parts[1].Verification!.Log.Contains("CASE 100 100 106") &&
            run.Parts[2] is { AgentId: "price-b", Phase: Phase.Refinement, Verification.State: VerificationState.Passed } &&
            run.Parts.All(p => p.Latest is { HasReply: true, ProcessId: > 0, KeepNative: false } &&
                RequirementVersion.Evidence(run, p) && p.Verification?.Contract == tool.Binding()),
            "two CLI workers pass the local text check, only the actual failing C# boundary prompts one correction, then both pass");
        var arena = ProjectArena.Read(run);
        Check(!arena.Ordered && arena.Checks == run.Project!.Rules.Length + 1 &&
            arena.Entries[0].Earned == arena.Checks && arena.Entries[1].Earned == arena.Checks - 1 &&
            arena.Entries[1].Repair?.Verification?.State == VerificationState.Passed && arena.Entries.All(e => e.Rank == null),
            "an external verifier counts once, retains the first failure and never ranks clients with unverified local permissions");
        var audited = run.Parts.Select(p => p.Verification!).Prepend(run.Baseline!).ToArray();
        Check(audited.All(e => e.Log.Contains("APPCONTAINER") && e.Log.Split("CASE ").Length == 8 && e.OutputHash.Length == 64) &&
            audited.Select(e => e.Process).Distinct().Count() == 4, "four separate restricted verifier processes execute all 28 independent checks");
        var report = new
        {
            Schema = 1, Simulated = true, ProviderCalls = 0, Application = typeof(ProjectRun).Assembly.GetName().Version!.ToString(3),
            ProgramSource = CheckProgram, ProgramDigest = tool.Digest, Contract = tool.Binding(), Original = OriginalCode,
            Attempts = audited.Select((item, i) =>
            {
                var part = i == 0 ? null : run.Parts[i-1];
                return new
                {
                    Agent = part?.AgentId, Round = i == 0 ? 0 : i == 3 ? 2 : 1, Worker = part?.Latest?.ProcessId,
                    Budget = part?.Latest?.Waiting?.IntervalMs, Prompt = part?.Latest?.PromptDigest,
                    Proposed = part?.Answer, AnswerDigest = part?.Latest?.AnswerDigest, Hash = item.Snapshot,
                    Verifier = item.Process, item.Contract, item.Millis, item.Code, item.OutputHash, item.Log
                };
            }).ToArray()
        };
        ProjectFiles.Verify(project.Folder, files);
        var loaded = Store.ReadSession(store.History, run.Id);
        Check(loaded.ProjectGrant == null && loaded.Done && loaded.Parts[2].Verification == run.Parts[2].Verification &&
            !Store.Report(loaded).Contains("CASE 100") && !Conductor.BuildPrompt(loaded, loaded.Parts[2]).Contains("APPCONTAINER"),
            "reopening preserves encrypted outcomes without granting consent or copying verifier output into prompts or reports");
        Reject(() => ProjectWrite.Preview(store, loaded, loaded.Parts[1], false), "a candidate that only passed the static test cannot be applied");
        var approved = ProjectWrite.Preview(store, loaded, loaded.Parts[2], false);
        ProjectWrite.Commit(store, loaded, approved);
        Check(File.ReadAllText(Path.Combine(project.Folder, "Calculation.cs")).Contains(RepairedCode),
            "confirmed writeback uses the compiled candidate");
        var revision = ProjectVersions.Capture(store, loaded);
        var active = revision.Select(new HashSet<string> { "Calculation.cs" });
        var updated = new FileRule("Calculation.cs", FileTest.Contains, "if (amount < 100)");
        Reject(() => ProjectRun.Create("Require explicit branches", loaded.Folder, active,
            [.. loaded.Project!.Rules, updated], [agents[1]], 1, 20, false, HistoryMode.Encrypted, revision: revision.Revision),
            "a file revision cannot silently drop the parent's independent regression");
        var v2 = ProjectRun.Create("Require explicit branches", loaded.Folder, active, [.. loaded.Project!.Rules, updated],
            [agents[1]], 1, 20, false, HistoryMode.Encrypted, tool, revision.Revision);
        var newWorker = ProjectRunner(_ => PagePatch("Calculation.cs", "return " + RepairedCode + ";",
            "if (amount < 100) { return amount + 6; } return amount;"));
        var newQueue = new SessionQueue(store, newWorker);
        ProjectRun.Authorize(v2, v2.Parts, true);
        newQueue.Submit(v2, agents, v2.Project!.Budget);
        await newQueue.Completion;
        Check(v2.Done && v2.Baseline?.State == VerificationState.Passed &&
            v2.Parts[0].Verification is { State: VerificationState.Passed } verified &&
            verified.Contract == tool.Binding() && verified.Log == loaded.Parts[2].Verification!.Log &&
            v2.Baseline.Process != verified.Process && verified.Process != loaded.Parts[2].Verification!.Process &&
            ProjectVersions.Audit(store, v2, v2.Parts[0]).Contains("原检查全部保留") && newWorker.Calls.Count == 1,
            "one selected worker revises the applied code while the baseline and result recompile against all seven original cases");
        ProjectWrite.Commit(store, loaded, ProjectWrite.Preview(store, loaded, loaded.Parts[2], true));
        ProjectFiles.Verify(project.Folder, files);
        var stamp = loaded.Parts[2].Verification!;
        loaded.Parts[2].Verification = stamp with { State = VerificationState.Failed };
        Check(!ProjectRun.Valid(loaded), "tampering with a recorded exit state invalidates the receipt");
        loaded.Parts[2].Verification = loaded.Parts[0].Verification;
        Check(!ProjectRun.Valid(loaded), "even identical candidate bytes cannot reuse another worker's verification receipt");
        loaded.Parts[2].Verification = stamp;
        var missing = Store.ReadSession(store.History, run.Id);
        missing.Change = null;
        missing.Parts[2].Verification = null;
        store.Write(missing);
        var beforeCalls = missing.Parts.Sum(p => p.Calls.Count);
        var localQueue = new SessionQueue(store, ProjectRunner(_ => throw new Exception("unexpected model call")));
        localQueue.Recheck(missing, missing.Parts[2]);
        await localQueue.Completion.WaitAsync(TimeSpan.FromSeconds(30));
        Check(missing.Parts[2].Verification is { State: VerificationState.Passed } fresh && fresh.Process != stamp.Process &&
            missing.Parts.Sum(p => p.Calls.Count) == beforeCalls && ProjectRun.Valid(missing),
            "explicit local recheck after missing evidence reuses the proposal and makes zero agent calls");
        Reject(() => localQueue.Recheck(missing, missing.Parts[2]), "a completed result cannot be silently rerolled");
        foreach (var (test, expected) in new[] { ("mutate", VerificationState.Changed), ("timeout", VerificationState.Timeout),
            ("other", VerificationState.Error), ("secret", VerificationState.Failed), ("log", VerificationState.Failed) })
        {
            var spec = Spec(test, test == "timeout" ? 1 : 15);
            var evidence = await ProjectVerifier.Execute(spec, files, run.Project.Initial, default);
            Check(evidence.State == expected && evidence.Valid(spec, run.Project.Initial) &&
                (test != "secret" || !evidence.Log.Contains("synthetic-example")) &&
                (test != "log" || evidence.Truncated && evidence.Log.Length == 8192),
                $"verifier handles {test} without silently counting a pass");
        }
        var failed = New(Spec("mutate"));
        ProjectRun.Authorize(failed, failed.Parts, true);
        queue.Submit(failed, agents, failed.Project!.Budget);
        await queue.Completion;
        Check(!failed.Done && failed.Baseline?.State == VerificationState.Changed &&
            failed.Parts.All(p => p.Calls.Count == 0 && p.Status == Step.Failed),
            "a test tool that mutates selected inputs fails before any member request");
        var stopped = New(Spec("timeout", 12));
        ProjectRun.Authorize(stopped, stopped.Parts, true);
        queue.Submit(stopped, agents, stopped.Project!.Budget);
        await Task.Delay(350);
        queue.StopAll();
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(8));
        Check(stopped.Baseline?.State == VerificationState.Stopped && stopped.Parts.All(p => p.Calls.Count == 0 && p.Status == Step.Cancelled),
            "stop during the baseline kills the job without issuing any external call");
        ProjectFiles.Verify(project.Folder, files);
        Reject(() => VerifierSpec.Create(Path.GetDirectoryName(program)!, program, ["test"], 20), "selected project cannot supply its own trusted validator");
        string compiler = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
        var installed = VerifierSpec.Create(project.Folder, compiler, ["/noconfig", "/nologo", "/target:library", "/out:Sample.dll", "Calculation.cs"], 20, false);
        var build = await ProjectVerifier.Execute(installed, files, run.Project.Initial, default);
        Check(build.State == VerificationState.Passed && build.Valid(installed, run.Project.Initial) &&
            !File.Exists(Path.Combine(project.Folder, "Sample.dll")),
            "an installed Windows compiler builds only in a disposable AppContainer copy");
        Reject(() => Spec("password=synthetic-example"), "suspected credentials are refused as test arguments");
        await TestVerifierViews(program);
        await TestLedRegression(program);
        var stale = New(tool);
        File.AppendAllText(program, "updated");
        ProjectRun.Authorize(stale, stale.Parts, true);
        Reject(() => queue.Submit(stale, agents, stale.Project!.Budget), "test executable drift after preview cancels submission");
        Console.WriteLine(JsonSerializer.Serialize(report, Store.Compact));
    }

    private static async Task TestVerifierViews(string program)
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "verifier-views"));
        File.WriteAllText(Path.Combine(store.Workspace, "Calculation.cs"), OriginalCode);
        var settings = new Settings { Agents = [A("first") with { Name = "Birch Lab" }], Chinese = true };
        var runner = ProjectRunner(_ => JsonSerializer.Serialize(new { edits = new[] {
            new { path = "Calculation.cs", old = "amount + 6", @new = RepairedCode } } }));
        var window = new Workbench(store, settings, runner);
        var ui = new DesktopView(() => window);
        bool Has(string title) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == title);
        TItem Field<TItem>(string name) where TItem : FrameworkElement => Walk<TItem>(window).Single(x => x.Name == name);
        await ui.Layout();
        Walk<TextBox>(window).First(t => t.AcceptsReturn && !t.IsReadOnly).Text = "修正邮费计算，订单金额满 100 元免邮。";
        await ui.Press("项目验收");
        await ui.Press("按路径添加");
        Field<TextBox>("ProjectPaths").Text = "Calculation.cs";
        Field<CheckBox>("AllowEdits").IsChecked = true;
        await ui.Press("读取所选文件");
        await ui.Press("设置验收条件");
        await ui.Press("独立回归程序");
        await ui.Shot("verifier-setup-zh", 950, 690);
        Field<TextBox>("VerifierPath").Text = program;
        Field<TextBox>("VerifierArguments").Text = "test";
        await ui.Press("核对并选用");
        Check(Has("核对发送范围") && ui.Text("Verify.exe") && runner.Calls.IsEmpty,
            "a standalone C# verifier can be the sole acceptance check without any pre-consent execution");
        await ui.Press("核对发送范围");
        Check(!Has("发送并验收") && ui.Text("AppContainer") && ui.Text("SHA-256") && ui.Text(program),
            "the verifier path, digest, permissions and separate approval appear before any execution");
        await ui.Press("取消");
        Check(store.Load().Count == 0 && runner.Calls.IsEmpty && Has("更改程序"), "cancelling verifier consent returns to the local draft");
        await ui.Press("核对发送范围");
        Field<CheckBox>("VerifierConsent").IsChecked = true;
        await ui.Press("发送并验收");
        for (int i = 0; i < 15 && !Has("核对方案"); i++) await ui.Until(() => Has("核对方案"));
        Check(Has("核对方案") && ui.Text("原版 0/1 项") && ui.Text("通过方案 1 份") && runner.Calls.Count == 1,
            "the real desktop queue gates submission on baseline completion then runs the identical local verifier");
        await ui.Press("核对方案");
        await ui.Shot("verifier-result-zh", 1080, 840);
        Check(ui.Text("CASE 100 100 100") && ui.Text("回归通过") && ui.Text("完整输出 SHA-256") && Has("检查写回"),
            "the verified output and digest are visible before the separate writeback approval");
        await ui.Press("返回任务"); await ui.Press("验收依据");
        Check(ui.Text("CASE 100 100 106") && ui.Text("回归未通过") && File.ReadAllText(Path.Combine(store.Workspace, "Calculation.cs")) == OriginalCode,
            "the original failure is retained and inspection changes no original project file");
    }
}
