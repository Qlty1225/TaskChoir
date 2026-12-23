using System.IO;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestArtworkZoom()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "artwork-zoom"));
        var team = CoordinatorTeam();
        var run = Conductor.Create("画一张图", store.Workspace, Flow.Parallel, 1, [new("lead")], "", team, true);
        const string art = """
            <svg viewBox="0 0 1600 1200">
              <rect width="1600" height="1200" fill="#19344F"/>
              <circle cx="800" cy="600" r="250" fill="#29BFA8"/>
            </svg>
            """;
        var source = new Fixture((_, _) => Task.FromResult(new Output(art)));
        await new Conductor(source, TimeSpan.FromSeconds(10)).Execute(run, team);
        store.Write(run);
        var local = new Fixture();
        var file = Path.Combine(store.Workspace, "zoom.png");
        var shell = new Workbench(store, new Settings { Chinese = true, Agents = team }, local)
            { SelectArtworkPath = _ => file };
        var ui = new DesktopView(() => shell);
        bool Active(string label) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == label);
        await ui.Layout();
        await ui.Press(run.Title);
        await ui.Press("放大");
        var viewport = Walk<ScrollViewer>(shell).Single(v => v.Name == "ArtworkViewport");
        var image = Walk<Image>(shell).Single(i => i.Name == "ZoomedArtwork");
        var initial = image.Width;
        bool Fits() => image.Width > 0 && image.Width <= viewport.ViewportWidth && image.Height <= viewport.ViewportHeight &&
            viewport.ScrollableWidth == 0 && viewport.ScrollableHeight == 0;
        await ui.Layout(880, 570);
        Check(Fits() && image.Width < initial, "fit mode keeps the whole drawing visible when the window shrinks");
        await ui.Press("原始大小");
        Check(Math.Abs(image.Width * VisualTreeHelper.GetDpi(image).DpiScaleX - 1600) < 1 && ui.Text("100%"),
            "actual size matches the bitmap in device pixels");
        for (int i = 0; i < 20 && Active("放大图片"); i++) await ui.Press("放大图片");
        Check(!Active("放大图片") && ui.Text("400%") && viewport.ScrollableHeight > 0 && viewport.ScrollableWidth > 0,
            "zoom is bounded and exposes both scroll axes");
        viewport.ScrollToHorizontalOffset(140);
        viewport.ScrollToVerticalOffset(90);
        await ui.Layout();
        Check(viewport.HorizontalOffset > 0 && viewport.VerticalOffset > 0, "pan the zoomed view in both directions");
        await ui.Press("保存 PNG");
        Check(NativeImage.Open(File.ReadAllBytes(file)) is { PixelWidth: 1600, PixelHeight: 1200 } && local.Calls.IsEmpty,
            "save exports the original drawing without cropping or calling the agent");
        for (int i = 0; i < 20 && Active("缩小图片"); i++) await ui.Press("缩小图片");
        Check(!Active("缩小图片") && ui.Text("5%") && Fits(), "zooming out stops at five percent");
        await ui.Press("适合窗口");
        Check(Fits() && Math.Abs(image.Width - initial) < 1, "reset zoom returns to the original fit");
        await ui.Press("关闭");
        shell = new Workbench(store, new Settings { Chinese = false, Agents = team }, local);
        await ui.Layout();
        await ui.Press(run.Title);
        await ui.Press("Enlarge");
        await ui.Shot("artwork-zoom-compact-en", 880, 570);
        Check(Active("Zoom in") && Active("Zoom out") && Active("Actual size") && Active("Fit to window") &&
            Active("Save PNG") && local.Calls.IsEmpty, "compact English preview offers local zoom, fit and save");
        await ui.Press("Close");
        Zh = true;
    }
}
