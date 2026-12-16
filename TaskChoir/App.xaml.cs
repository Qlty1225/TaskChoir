using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Shell;
using static TaskChoir.Words;

[assembly: InternalsVisibleTo("TaskChoir.Tests")]

namespace TaskChoir;

public partial class App : Application
{
    internal static string ProductVersion { get; } = typeof(App).Assembly.GetName().Version!.ToString(3);

    private Mutex? instance;
    private EventWaitHandle? activate;
    private RegisteredWaitHandle? waiter;
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--verify"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code;
            try { code = await VerifyPackage() ? 0 : 2; }
            catch { code = 3; }
            Shutdown(code); return;
        }
        try
        {
            instance = new Mutex(true, @"Local\TaskChoir.Desktop.1", out bool first);
            activate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\TaskChoir.Raise.1");
            if (!first) { activate.Set(); Shutdown(); return; }
            var store = new Store(Store.DefaultRoot);
            var prefs = store.ReadSettings();
            Zh = prefs.Chinese;
            var shell = new Workbench(store, prefs);
            var win = CreateDesktopWindow(shell);
            MainWindow = win;
            waiter = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => Dispatcher.BeginInvoke(() =>
            {
                if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
                win.Activate();
            }), null, Timeout.Infinite, false);
            win.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(T("工作台启动失败。请检查本机数据目录及 settings.json。", "Could not open the workspace. Check the data folder and settings.json.") +
                "\n\n" + Store.DefaultRoot + "\n" + ex.GetType().Name, "TaskChoir", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
    internal static Window CreateDesktopWindow(Workbench shell)
    {
        var screen = SystemParameters.WorkArea;
        var win = new Window
        {
            Title = "TaskChoir",
            Content = shell,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.CanResize,
            BorderThickness = new Thickness(0),
            Background = Ui.Paint(Ui.CanvasColor),
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Width = Math.Min(screen.Width, 1320),
            Height = Math.Min(screen.Height, 884),
            MinWidth = Math.Min(screen.Width, 880),
            MinHeight = Math.Min(screen.Height, 570),
            WindowState = screen.Width < 1260 || screen.Height < 825 ? WindowState.Maximized : WindowState.Normal,
            Icon = Ui.Logo(32).Source
        };
        // Windows keeps its drag, double-click, snap and resize hit testing.
        WindowChrome.SetWindowChrome(win, new WindowChrome
        {
            CaptionHeight = 50,
            ResizeBorderThickness = new Thickness(6),
            CornerRadius = new CornerRadius(0),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });
        win.StateChanged += (_, _) => shell.UpdateCaption(win.WindowState);
        win.Closing += (_, a) => shell.OnClosing(win, a);
        win.PreviewKeyDown += (_, k) => shell.Shortcut(k);
        shell.UpdateCaption(win.WindowState);
        return win;
    }
    // Release checks run through the actual bundled Windows app, with the
    // resources it will use at launch. There is no visible window or real job.
    private static async Task<bool> VerifyPackage()
    {
        var temp = Directory.CreateTempSubdirectory("TaskChoir-verify-");
        try
        {
            var store = new Store(temp.FullName);
            var prefs = new Settings();
            prefs.Agents = prefs.Agents.Where(a => a.Local).ToList();
            var run = Conductor.Create(Offline.Sample, store.Workspace, Flow.Parallel, 3,
                prefs.Agents.Select(a => new Seat(a.Id)).ToList(), "", prefs.Agents, false);
            await new Conductor(new AgentRunner(), TimeSpan.FromSeconds(10)).Execute(run, prefs.Agents);
            store.Write(run);
            var control = new Workbench(store, prefs);
            var host = CreateDesktopWindow(control);
            host.ShowInTaskbar = false;
            host.ShowActivated = false;
            host.WindowState = WindowState.Normal;
            new System.Windows.Interop.WindowInteropHelper(host).EnsureHandle();
            var area = new Size(1220, 780);
            control.Measure(area); control.Arrange(new Rect(area)); control.UpdateLayout();
            var frame = new System.Windows.Media.Imaging.RenderTargetBitmap(1220, 780, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            frame.Render(control);
            bool ok = store.Load().Single().Done && run.Parts.Count == 3 &&
                run.Parts[2].Answer.Contains("4/4") && !host.IsVisible && WindowChrome.GetWindowChrome(host) != null &&
                control.ActualWidth > 1000 && Ui.Logo(32).Source != null;
            host.Close();
            return ok;
        }
        finally { temp.Delete(recursive: true); }
    }
    protected override void OnExit(ExitEventArgs e)
    {
        waiter?.Unregister(null);
        activate?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
