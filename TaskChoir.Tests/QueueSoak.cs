using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private sealed record SoakPoint(int Cycle, double Seconds, long Working, long Private, int Handles,
        long Managed, long? CliWorking, long? AcpWorking, long? CliPrivate, long? AcpPrivate, int Sessions, int Receipts);

    // Optional wall-clock run. The WPF host uses the real queue, process pipes,
    // checkpointing and index. Its only clients are this test binary.
    private static async Task SoakQueue(int minutes)
    {
        string host = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe");
        var store = new Store(Path.Combine(sandbox, "soak"));
        var settings = new Settings
        {
            Chinese = false,
            Agents = [
                new() { Id = "cli", Name = "CLI fixture", Kind = Adapter.Codex, Location = host },
                new() { Id = "acp", Name = "ACP fixture", Kind = Adapter.Acp, Location = host, Arguments = "--acp" }
            ]
        };
        var queue = new SessionQueue(store, new AgentRunner());
        var archive = new HistoryCatalog(store);
        var shell = new Workbench(store, settings, queue, archive) { HideInTray = () => true };
        var ui = new DesktopView(() => shell);
        var window = new Window();
        await ui.Layout(1120, 700);
        using var self = Process.GetCurrentProcess();
        var points = new List<SoakPoint>();
        var duration = TimeSpan.FromMinutes(minutes);
        var clock = Stopwatch.StartNew();
        Console.WriteLine($"Start {DateTimeOffset.Now:O} · TaskChoir {App.ProductVersion} · {minutes} minutes · bytes per process · no forced GC");
        var policy = new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(30));
        try
        {
            while (clock.Elapsed < duration)
            {
                int cycle = points.Count + 1;
                var start = clock.Elapsed;
                // Exercise the queue frequently while warming up. For overnight
                // coverage, avoid launching thousands of extra client processes.
                var cadence = start.TotalHours < 1 ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(3);
                // Alternate explicit model/effort requests and client defaults.
                // The queued job always starts with no override, including
                // immediately after a customized session.
                bool explicitModel = cycle % 2 == 1;
                List<Agent> saved = explicitModel
                    ? [settings.Agents[0], settings.Agents[1] with { Arguments = "--acp-effort" }] : settings.Agents;
                List<Agent> selected = explicitModel
                    ? [saved[0] with { Model = "fixture-coder", Effort = "medium", ForTask = true },
                        saved[1] with { Model = "fixture-acp", Effort = "high", ForTask = true }] : saved;
                var text = "synthetic brief soak-sample " + cycle + (explicitModel ? " synthetic brief effort-echo" : "");
                var job = Conductor.Create(text, store.Workspace, Flow.Parallel, 2,
                    [new("cli"), new("acp")], "", selected, true, HistoryMode.Encrypted);
                var next = Conductor.Create("synthetic brief queued " + cycle, store.Workspace, Flow.Parallel, 1,
                    [new("cli")], "", settings.Agents, true);
                queue.Submit(job, saved, policy);
                queue.Submit(next, settings.Agents, policy);
                var closing = new CancelEventArgs();
                shell.OnClosing(window, closing);
                if (!closing.Cancel || queue.Count != 1) throw new Exception("Expected a background queue.");
                for (int i = 0; i < 200 && job.Parts.Any(p => p.Latest?.Submitted == null); i++) await Task.Delay(20);
                await Task.Delay(250);
                (long? Working, long? Private) Client(int n)
                {
                    if (job.Parts[n].Latest?.ProcessId is not { } id) return (null, null);
                    try
                    {
                        using var client = Process.GetProcessById(id);
                        if (client.HasExited || !string.Equals(client.MainModule?.FileName, host, StringComparison.OrdinalIgnoreCase))
                            return (null, null);
                        return (client.WorkingSet64, client.PrivateMemorySize64);
                    }
                    catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
                    { return (null, null); }
                }
                var cli = Client(0);
                var acp = Client(1);
                await queue.Completion.WaitAsync(TimeSpan.FromSeconds(45));
                shell.ReturnFromTray();
                await ui.Layout(1120, 700);
                var stats = archive.AllCalls(0, 25).Stats;
                if (next.Choices != null || next.Parts[0].Latest is not { RequestedEffort: null, RequestedModel: null } ||
                    (explicitModel ? job.Parts[0].Latest is not { RequestedModel: "fixture-coder", RequestedEffort: "medium" } ||
                            job.Parts[1].Latest is not { RequestedModel: "fixture-acp", RequestedEffort: "high", SessionEffort: "high" } :
                        job.Choices != null || job.Parts.Any(p => p.Latest?.RequestedEffort != null)))
                    throw new Exception($"Unexpected model state on cycle {cycle}.");
                if (queue.Busy || !job.Done || !next.Done || job.SaveFailed || next.SaveFailed ||
                    !archive.UsingIndex || archive.Count != cycle * 2 || stats.Count != cycle * 3 || stats.Replies != stats.Count ||
                    job.Parts.Concat(next.Parts).Any(p => p.Calls.Count != 1 || p.Latest?.ExitCode != 0))
                    throw new Exception($"Delivery or receipt count mismatch on cycle {cycle}. " +
                        string.Join(", ", job.Parts.Concat(next.Parts).Select(p => $"{p.Status}/{p.Latest?.Issue}/{p.Latest?.ExitCode}")));
                await Task.Delay(2500);
                self.Refresh();
                var point = new SoakPoint(cycle, clock.Elapsed.TotalSeconds, self.WorkingSet64, self.PrivateMemorySize64,
                    self.HandleCount, GC.GetTotalMemory(false), cli.Working, acp.Working, cli.Private, acp.Private, archive.Count, stats.Count);
                Console.WriteLine(JsonSerializer.Serialize(point));
                points.Add(point);
                var delay = TimeSpan.FromTicks(Math.Min((start + cadence).Ticks, duration.Ticks)) - clock.Elapsed;
                if (delay > TimeSpan.Zero) await Task.Delay(delay);
            }
        }
        finally { queue.StopAll(); await queue.Completion.WaitAsync(TimeSpan.FromSeconds(15)); }
        var reopened = new HistoryCatalog(new Store(store.Root));
        Check(reopened.RecordsRead == 0 && reopened.Count == points.Count * 2 && reopened.AllCalls(0, 25).Stats.Count == points.Count * 3,
            "all sessions reopened from metadata, exactly one receipt per intended submission");
        Console.WriteLine($"End {DateTimeOffset.Now:O} · {points.Count} cycles · {clock.Elapsed.TotalSeconds:F1} seconds");
        Console.WriteLine($"Client samples unavailable · CLI {points.Count(p => p.CliWorking == null)} · ACP {points.Count(p => p.AcpWorking == null)}");
        Check(points.Any(p => p.CliWorking != null && p.AcpWorking != null),
            "measured the local host and both client processes separately");
        if (points.Count >= 24)
        {
            double Median(IEnumerable<SoakPoint> group, Func<SoakPoint, long> metric)
            {
                long[] values = group.Select(metric).Order().ToArray();
                return (values[(values.Length - 1) / 2] + values[values.Length / 2]) / 2d;
            }
            int size = points.Count / 4;
            double Delta(Func<SoakPoint, long> metric) => Median(points.TakeLast(size), metric) - Median(points.Skip(size).Take(size), metric);
            Console.WriteLine($"Last vs second quarter medians · working set {Delta(p => p.Working) / 1048576d:F2} MiB · private {Delta(p => p.Private) / 1048576d:F2} MiB · managed {Delta(p => p.Managed) / 1048576d:F2} MiB · handles {Delta(p => p.Handles):F0}");
        }
        Console.WriteLine("PASS   completed requested wall-clock coverage");
        GC.KeepAlive(shell);
    }
}
