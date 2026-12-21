using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestStorageRecovery()
    {
        var store = new Store(Path.Combine(sandbox, "summaries"));
        var run = SimulatedHistory(store, 100, 25);
        run.Parts.Single().Status = Step.Failed;
        run.Parts[0].Error = "never-log-raw-error";
        var original = run.Parts[0].Calls.Single();
        original.Data = original.Data with { End = CallEnd.Failed, Issue = CallIssue.Timeout };
        var journal = new FailureJournal(store, 900);
        run.Storage = HistoryMode.Temporary;
        journal.Record(run);
        Check(!Directory.EnumerateFileSystemEntries(store.History).Any() && journal.Recent().Count == 0,
            "reading diagnostics and failing a temporary job leave an empty folder untouched");
        run.Storage = HistoryMode.Encrypted;
        store.Write(run);
        var source = Path.Combine(store.History, run.Id + ".json");
        var before = File.ReadAllBytes(source);
        for (int n = 0; n < 20; n++)
        {
            journal.Record(run);
            await Task.Delay(3);
        }
        var files = Directory.GetFiles(store.History, "*.log", SearchOption.AllDirectories);
        var summaries = journal.Recent();
        Check(files.Length == 3 && files.All(f => new FileInfo(f).Length <= 900) && summaries.Count is >= 3 and < 20 &&
            summaries.All(e => e is { Failed: 1, TimedOut: 1, ClientExits: 0 }) &&
            before.SequenceEqual(File.ReadAllBytes(source)), "diagnostic slots rotate without changing a single byte of history");
        Check(files.All(f =>
        {
            var text = File.ReadAllText(f);
            return !text.Contains(run.Id) && !text.Contains(run.Title) && !text.Contains("never-log-raw-error") &&
                !text.Contains("TimedOut") && !text.Contains("response-00100");
        }), "the diagnostic journal protects counts and excludes IDs, private text and error details");
        var other = new Store(Path.Combine(sandbox, "other-file"));
        var unsafeJournal = new FailureJournal(other);
        Directory.CreateDirectory(Path.GetDirectoryName(unsafeJournal.FileAt(0))!);
        File.WriteAllText(unsafeJournal.FileAt(0), "unrelated user data should remain unchanged");
        unsafeJournal.Record(run);
        Check(File.ReadAllText(unsafeJournal.FileAt(0)) == "unrelated user data should remain unchanged" &&
            unsafeJournal.Recent().Count == 0, "unrecognized files at a diagnostic path are never overwritten");

        var settings = new Settings { Chinese = false, Agents = [A("protected")] };
        var failing = new SessionQueue(store, new Fixture((_, _) => Task.FromException<Output>(new InvalidDataException("synthetic failure"))));
        var test = Conductor.Create("synthetic failure", store.Workspace, Flow.Parallel, 1, [new("protected")], "",
            settings.Agents, true, HistoryMode.Encrypted);
        failing.Submit(test, settings.Agents, WaitPolicy.From(settings));
        await failing.Completion;
        var shell = new Workbench(store, settings, failing);
        var ui = new DesktopView(() => shell);
        await ui.Layout(); await ui.Press("Settings"); await ui.Press("Local diagnostics");
        Check(ui.Text("1 failed") && ui.Text("0 timed out") && !ui.Text("never-log-raw-error"),
            "a failed persisted job adds counts to the native diagnostics view");

        var local = new Store(Path.Combine(sandbox, "save-as"));
        var sourceFolder = Directory.CreateDirectory(Path.Combine(sandbox, "original folder")).FullName;
        local.SwitchFolder(settings, sourceFolder, [], false);
        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixture = new Fixture(async (_, ct) => { await end.Task.WaitAsync(ct); return new Output("private reply"); });
        var queue = new SessionQueue(local, fixture);
        var records = new HistoryCatalog(local);
        shell = new Workbench(local, settings, queue, records);
        var window = App.CreateDesktopWindow(shell);
        window.WindowState = WindowState.Normal;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = window.Top = -25000;
        window.Opacity = 0;
        window.ShowInTaskbar = window.ShowActivated = false;
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.Background);
            var job = Conductor.Create("source removed", local.Workspace, Flow.Parallel, 1, [new("protected")], "",
                settings.Agents, true, HistoryMode.Encrypted);
            queue.Submit(job, settings.Agents, WaitPolicy.From(settings));
            await ui.Until(() => fixture.Calls.Count == 1);
            Directory.Move(sourceFolder, sourceFolder + "-detached");
            end.SetResult();
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(6));
            window.Close();
            await ui.Layout(880, 570);
            Check(job.SaveFailed && records.HasUnsaved && window.IsVisible && ui.Text("Unsaved results") && ui.Text("Discard and exit"),
                "window close cannot silently discard a finished session when its folder was disconnected");
            await ui.Press("Cancel");
            Check(ui.Text("private reply") && records.Open(job.Id) == job, "cancelling exit keeps the final in-memory result accessible");
            window.Close(); await ui.Layout(); await ui.Press("Save to new folder");
            var input = Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "History folder" && !t.IsReadOnly);
            var target = Directory.CreateDirectory(Path.Combine(sandbox, "saved elsewhere")).FullName;
            input.Text = target;
            var path = Path.Combine(target, job.Id + ".json");
            File.WriteAllText(path, "unrelated data");
            await ui.Press("Save and switch");
            Check(File.ReadAllText(path) == "unrelated data" && local.History == sourceFolder && job.SaveFailed &&
                ui.Text("same name"), "rescue rejects a target collision and retains unsaved work in its original context");
            File.Delete(path);
            await ui.Press("Save and switch");
            var reopened = new Store(local.Root);
            reopened.ReadSettings();
            Check(!job.SaveFailed && reopened.History == target && !File.ReadAllText(path).Contains("private reply") &&
                reopened.Load().Single().Parts[0].Answer == "private reply" && fixture.Calls.Count == 1 &&
                !Directory.EnumerateFileSystemEntries(local.DefaultHistory).Any(), "explicit save-as preserves encryption without replay or a silent default copy");
            window.Close();
            Check(new WindowInteropHelper(window).Handle == IntPtr.Zero, "a rescued session no longer blocks a normal exit");
        }
        finally
        {
            end.TrySetResult(); queue.StopAll();
            if (window.IsVisible) window.Hide();
        }
    }
}
