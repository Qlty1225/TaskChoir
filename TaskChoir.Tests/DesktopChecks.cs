using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Shell;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static void TestDevelopmentDemo()
    {
        foreach (bool chinese in new[] { true, false })
        {
            var sizes = Enumerable.Range(2, 21);
            Check(sizes.All(n =>
            {
                string input = PaginationDemo.Brief(chinese, n).Replace("\n", "\r\n");
                if (PaginationDemo.PageSize(input) != n) return false;
                string Run(Adapter kind) => Offline.Analyze(new Request(new Agent { Kind = kind }, "", input, sandbox, chinese), default).Text;
                return Run(Adapter.Risks).Contains(chinese ? $"重复 {n - 1} 条" : $"{n - 1} duplicate") &&
                    Run(Adapter.Actions).Contains($"ID {n + 1}–{2 * n}") && Run(Adapter.Metrics).Contains("4/4");
            }), chinese ? "all 21 page sizes in Chinese" : "all 21 page sizes in English");
        }
        Check(PaginationDemo.PageSize(PaginationDemo.Brief(true, 1)) == 0 &&
            PaginationDemo.PageSize(PaginationDemo.Brief(false, 23)) == 0 &&
            PaginationDemo.PageSize(PaginationDemo.Brief(false) + "\nExtra code") == 0, "only the built-in exercise selects the simulator");
        var text = new Request(new Agent { Kind = Adapter.Risks }, "", "If the test fails, check page 2.", sandbox, false);
        Check(Offline.Analyze(text, default).Text.Contains("1 potential risks"), "custom input uses text rules");
    }

    private static void TestHistoryLocation(Session first, Session second, Session active)
    {
        var home = Path.Combine(sandbox, "history-home");
        var other = Directory.CreateDirectory(Path.Combine(sandbox, "other history")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(sandbox, "自选记录")).FullName;
        var store = new Store(home);
        var settings = new Settings();
        settings.Agents[0].SealedKey = Store.Seal(Guid.NewGuid().ToString("N"));
        store.Write(settings);
        store.Write(first);
        var original = Path.Combine(store.DefaultHistory, first.Id + ".json");
        var originalData = File.ReadAllBytes(original);
        Reject(() => store.ChangeHistoryFolder(settings, folder, [active], true), "folder cannot change during an active run");
        Reject(() => store.ChangeHistoryFolder(settings, "relative", [first], false), "rejects ambiguous history paths");
        File.WriteAllText(Path.Combine(other, "other.json"), "{}");
        var empty = store.ChangeHistoryFolder(settings, other, [first], false);
        Check(empty.Count == 0 && store.Unreadable == 0 && File.Exists(original), "switch without copying ignores unrelated JSON");
        store.Write(second);
        Check(File.Exists(Path.Combine(other, second.Id + ".json")) && !File.Exists(Path.Combine(store.DefaultHistory, second.Id + ".json")), "new sessions go to selected folder only");
        var reopened = new Store(home);
        var saved = reopened.ReadSettings();
        Check(reopened.History == other && reopened.Load().Single().Id == second.Id && saved.Agents[0].SealedKey == settings.Agents[0].SealedKey, "restart restores history independently of credentials");
        var combined = reopened.ChangeHistoryFolder(saved, store.DefaultHistory, [second], true);
        Check(combined.Count == 2 && File.ReadAllBytes(original).SequenceEqual(originalData) &&
            File.Exists(Path.Combine(other, second.Id + ".json")), "copies merge without changing originals");
        var conflict = Path.Combine(folder, second.Id + ".json");
        File.WriteAllText(conflict, "different content");
        Reject(() => reopened.ChangeHistoryFolder(saved, folder, [first, second], true), "a conflicting history file prevents overwrite");
        Check(File.ReadAllText(conflict) == "different content" && !File.Exists(Path.Combine(folder, first.Id + ".json")) &&
            reopened.UsingDefaultHistory && saved.HistoryFolder == "", "conflict is detected before copying any records");
        var merged = reopened.ChangeHistoryFolder(saved, other, combined, true);
        Check(merged.Count == 2 && Directory.EnumerateFiles(other).Count() == 3 && !File.Exists(Path.Combine(other, "settings.json")), "identical records are not duplicated and settings are not copied");
        saved.HistoryFolder = Path.Combine(sandbox, "unplugged");
        reopened.Write(saved);
        var missing = new Store(home);
        var disconnected = missing.ReadSettings();
        Check(missing.Load().Count == 0 && missing.HistoryUnavailable, "unavailable removable storage does not break startup");
        Reject(() => missing.Write(first), "no silent fallback to another location");
        Check(missing.ChangeHistoryFolder(disconnected, missing.DefaultHistory, [], false).Count == 2 &&
            !missing.HistoryUnavailable && missing.UsingDefaultHistory, "restore default after drive disconnection");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr handle, out Bounds rect);
    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr handle, out Bounds rect);
    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(IntPtr window, IntPtr region);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")]
    private static extern bool PtInRegion(IntPtr region, int x, int y);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    private static bool HasRoundedFrame(IntPtr handle)
    {
        var region = CreateRectRgn(0, 0, 0, 0);
        if (region == IntPtr.Zero) return false;
        try
        {
            if (GetWindowRgn(handle, region) == 0 || !GetWindowRect(handle, out var bounds)) return false;
            int x = bounds.Right - bounds.Left - 1, y = bounds.Bottom - bounds.Top - 1;
            return !PtInRegion(region, 0, 0) && !PtInRegion(region, x, 0) &&
                !PtInRegion(region, x, y) && !PtInRegion(region, 0, y) &&
                PtInRegion(region, x / 2, 0) && PtInRegion(region, x / 2, y) &&
                PtInRegion(region, 0, y / 2) && PtInRegion(region, x, y / 2);
        }
        finally { DeleteObject(region); }
    }

    private static void TestWindowFrame()
    {
        var store = new Store(Path.Combine(sandbox, "frame"));
        var workbench = new Workbench(store, new Settings { Chinese = true });
        var win = App.CreateDesktopWindow(workbench);
        win.ShowActivated = false;
        win.ShowInTaskbar = false;
        win.WindowState = WindowState.Normal;
        try
        {
            var handle = new WindowInteropHelper(win).EnsureHandle();
            var chrome = WindowChrome.GetWindowChrome(win);
            Check(!win.IsVisible && win.WindowStyle == WindowStyle.None && chrome != null && chrome.CaptionHeight > 0 &&
                chrome.ResizeBorderThickness.Top > 0 && win.ResizeMode == ResizeMode.CanResize, "hidden native window has a draggable, resizable custom frame");
            Check(GetWindowRect(handle, out var outer) && GetClientRect(handle, out var client) &&
                outer.Bottom - outer.Top == client.Bottom && outer.Right - outer.Left == client.Right && client.Bottom > 0,
                "client area fills the entire native window without an extra title bar");
            Check(HasRoundedFrame(handle), "the native window rounds all four corners while keeping every edge intact");
            win.Width -= 40;
            win.Height -= 30;
            Check(HasRoundedFrame(handle), "the rounded native frame follows resizing");
            workbench.Measure(new Size(1100, 740));
            workbench.Arrange(new Rect(0, 0, 1100, 740));
            workbench.UpdateLayout();
            bool CaptionButton(string name) => Walk<Button>(workbench).Any(b => b.Name == name && WindowChrome.GetIsHitTestVisibleInChrome(b));
            Check(CaptionButton("CloseWindow") && CaptionButton("MaximizeWindow") && CaptionButton("MinimizeWindow"), "caption buttons accept input in the drag region");
            workbench.UpdateCaption(WindowState.Maximized);
            Check(CaptionButton("RestoreWindow") && !CaptionButton("MaximizeWindow"), "maximized window offers restore");
        }
        finally { win.Close(); }
    }
}
