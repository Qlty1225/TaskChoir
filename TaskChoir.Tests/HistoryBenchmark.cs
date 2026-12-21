using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private sealed record Footprint(int StartMs, long IdlePrivate, long IdleWorking, long Managed, long Private, long Working,
        int BodiesRead, long IndexBytes, double HistoryLastMs, double CallsLastMs, int ReceiptsDecoded, long CachedKeyBytes,
        long? ProfileMs = null, long? StateFilterMs = null, long? FilterPrivate = null, long? FilterWorking = null);

    private static Session SimulatedHistory(Store store, int ordinal, int chars = 8192, string member = "Example developer")
    {
        var agent = A("benchmark");
        var run = new Session
        {
            Created = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(ordinal),
            Text = $"Project {ordinal:D5}\n" + new string('a', 240),
            Folder = store.Workspace, Flow = Flow.Parallel, Limit = 1,
            Storage = ordinal % 50 == 0 ? HistoryMode.Encrypted : HistoryMode.Plain
        };
        var part = new Part
        {
            AgentId = agent.Id, Name = member, Via = "API", Role = "Inspect pagination",
            Model = "benchmark", Phase = Phase.Work, Status = Step.Done,
            Answer = $"Result-{ordinal:D5}\n" + new string('x', chars) + " end of response."
        };
        run.Parts.Add(part);
        var trace = CallTrace.Begin(agent, 1, false, Conductor.BuildPrompt(run, part));
        var started = run.Created;
        trace.Data = trace.Data with
        {
            Started = started, Submitted = started, ResponseAt = started.AddSeconds(1),
            FirstTextAt = started.AddSeconds(1), RequestId = $"response-{ordinal:D5}",
            ReportedModel = "benchmark", ModelSource = ModelEvidence.Api, ModelField = "model", HttpStatus = 200
        };
        trace.Complete(Step.Done, part.Answer, "");
        trace.Data = trace.Data with { Finished = started.AddSeconds(1) };
        part.Calls.Add(trace);
        return run;
    }

    // Measure the same WPF workspace in separate processes. Neither includes
    // the memory used by the process that generates the historical sessions.
    private static async Task MeasureHistory()
    {
        var folder = new DirectoryInfo(Environment.CurrentDirectory);
        if (folder.Parent?.Name.StartsWith("taskchoir-tests-") != true ||
            folder.Name is not ("benchmark-empty" or "benchmark-data")) throw new InvalidOperationException();
        var store = new Store(folder.FullName);
        var settings = new Settings { Chinese = false, Agents = [A("benchmark")] };
        var timer = Stopwatch.StartNew();
        var catalog = new HistoryCatalog(store);
        var shell = new Workbench(store, settings, new SessionQueue(store, new Fixture()), catalog);
        var ui = new DesktopView(() => shell);
        await ui.Layout(1200, 800);
        timer.Stop();
        if (folder.Name == "benchmark-data" && !ui.Text("Project 09999")) throw new InvalidDataException("Latest session missing.");
        await Task.Delay(3000);
        using var self = Process.GetCurrentProcess();
        long idlePrivate = self.PrivateMemorySize64, idleWorking = self.WorkingSet64;
        var managed = GC.GetTotalMemory(forceFullCollection: true);
        await Task.Delay(500);
        self.Refresh();
        var result = new Footprint((int)timer.ElapsedMilliseconds, idlePrivate, idleWorking, managed, self.PrivateMemorySize64,
            self.WorkingSet64, catalog.RecordsRead, 0, 0, 0, 0, catalog.CachedKeyBytes);
        if (folder.Name == "benchmark-data")
        {
            if (!catalog.UsingIndex || catalog.Count != 10_000) throw new InvalidDataException("Missing indexed rows.");
            timer.Restart();
            var last = catalog.Page(9975, 25);
            double elapsed = timer.Elapsed.TotalMilliseconds;
            timer.Restart();
            var calls = catalog.AllCalls(9975, 25);
            double callTime = timer.Elapsed.TotalMilliseconds;
            using var index = new HistoryIndex(catalog.IndexPath);
            var page = index.Attempts(null, 9975, 25).ToList();
            if (last.Count != 25 || last[^1].Title != "Project 00000" || calls.Stats != new AttemptStats(10_000, 10_000, 0) ||
                !calls.Items.Select(x => x.RunId).SequenceEqual(last.Select(x => x.Id)) || !calls.Items.SequenceEqual(page) ||
                index.AttemptsRead != 25 || result.BodiesRead != catalog.RecordsRead)
                throw new InvalidDataException("Page boundary, receipt count, or disk read regression.");
            result = result with
            {
                IndexBytes = new FileInfo(catalog.IndexPath).Length, HistoryLastMs = elapsed, CallsLastMs = callTime,
                ReceiptsDecoded = index.AttemptsRead
            };
            if (result.BodiesRead == 0)
            {
                // No matches forces a complete pass over the indexed summaries.
                var search = catalog.Search("", 0, 26, HistoryFilter.Action);
                timer.Restart();
                var pending = await Task.Run(() => search(default));
                timer.Stop();
                if (pending.Count != 0 || catalog.RecordsRead != 0) throw new InvalidDataException("Unexpected pending work");
                await Task.Delay(3000);
                self.Refresh();
                result = result with { StateFilterMs = timer.ElapsedMilliseconds, FilterPrivate = self.PrivateMemorySize64,
                    FilterWorking = self.WorkingSet64 };
                timer.Restart();
                var compute = catalog.Profiles();
                var profile = await Task.Run(() => compute(default));
                if (profile is not { Sessions: 10000, Calls: 10000, Rated: 0, Votes: 0 } ||
                    profile.Rows.Sum(row => row.Unrated) != 10000)
                    throw new InvalidDataException("Profile totals changed or missing ratings were imputed.");
                result = result with { ProfileMs = timer.ElapsedMilliseconds };
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(result));
        GC.KeepAlive(shell);
    }

    private static async Task BenchmarkHistory()
    {
        async Task<Footprint> Run(Store target, string label)
        {
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe"))
            {
                Arguments = "--measure-history", WorkingDirectory = target.Root, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            })!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(4));
            if (process.ExitCode != 0) throw new Exception(await errors);
            var summary = JsonSerializer.Deserialize<Footprint>(await output)!;
            Console.WriteLine(label + " " + JsonSerializer.Serialize(summary));
            return summary;
        }
        var empty = new Store(Path.Combine(sandbox, "benchmark-empty"));
        var data = new Store(Path.Combine(sandbox, "benchmark-data"));
        for (int i = 0; i < 10_000; i++) data.Write(SimulatedHistory(data, i));
        Console.WriteLine($"TaskChoir {App.ProductVersion} · 10,000 sessions, 200 DPAPI, 8,192 filler characters per answer, 1 call per session.");
        Console.WriteLine("JSON bytes " + new DirectoryInfo(data.History).EnumerateFiles("*.json").Sum(f => f.Length));
        var baseline = await Run(empty, "empty");
        var cold = await Run(data, "cold");
        var reopened = await Run(data, "warm");
        foreach (var (name, value) in new[] { ("cold", cold), ("warm", reopened) })
            Console.WriteLine($"{name} vs empty, MiB · idle private {(value.IdlePrivate - baseline.IdlePrivate) / 1048576d:F1} · idle working set {(value.IdleWorking - baseline.IdleWorking) / 1048576d:F1} · managed after GC {(value.Managed - baseline.Managed) / 1048576d:F1} · private after GC {(value.Private - baseline.Private) / 1048576d:F1} · working set after GC {(value.Working - baseline.Working) / 1048576d:F1}");
        Check(cold.BodiesRead == 10000 && reopened.BodiesRead == 0 && cold.IndexBytes == reopened.IndexBytes,
            "initial build reads each original once, warm startup and page 400 read none");
        Check(cold.CachedKeyBytes == 0 && reopened.CachedKeyBytes == 0,
            "the indexed catalog retains no per-file ordering cache on either launch");
        Check(cold.ProfileMs == null && reopened.ProfileMs != null,
            "explicit profile scan of all 10,000 replies runs after startup measurements and leaves all ungraded");
        Check(reopened.StateFilterMs != null && reopened.FilterPrivate - baseline.IdlePrivate <= 100_000_000 &&
            reopened.FilterWorking - baseline.IdleWorking <= 100_000_000,
            "a complete state scan leaves both idle process deltas within 100 MB");
        Check(new[] { cold, reopened }.All(measurement => measurement.IdlePrivate - baseline.IdlePrivate <= 100_000_000 &&
            measurement.IdleWorking - baseline.IdleWorking <= 100_000_000), "both idle memory deltas stay within 100 MB before forcing GC");
    }
}
