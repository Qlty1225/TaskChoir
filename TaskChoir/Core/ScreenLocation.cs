using System.IO;
using System.Windows;
using Drawing = System.Drawing;
using static TaskChoir.Words;

namespace TaskChoir;

// A model can only suggest a point on a reviewed image. Available controls
// and navigation actions are resolved locally after a separate user gesture.
internal enum NavigationStep { Focus, PageUp, PageDown, Expand, Collapse, SelectTab }

internal sealed record ScreenLocation(ScreenArea Area, ScreenFrame Picture, ScreenPoint Point)
{
    internal Drawing.Point Pixel => new(Area.Region.Left + Offset(Point.X, Area.Region.Width),
        Area.Region.Top + Offset(Point.Y, Area.Region.Height));

    internal Int32Rect MarkerBox()
    {
        var p = Pixel;
        double sx = (double)Picture.Width / Area.Region.Width, sy = (double)Picture.Height / Area.Region.Height;
        return new((int)Math.Floor((p.X - Area.Region.Left - 44) * sx), (int)Math.Floor((p.Y - Area.Region.Top - 44) * sy),
            (int)Math.Ceiling(88 * sx) + 1, (int)Math.Ceiling(88 * sy) + 1);
    }

    internal static ScreenPoint Relative(Point p, int width, int height)
    {
        if (width < 1 || height < 1 || !double.IsFinite(p.X) || !double.IsFinite(p.Y)) throw new ArgumentOutOfRangeException(nameof(p));
        return new((int)Math.Round(1000 * Math.Clamp(p.X / width, 0, 1)), (int)Math.Round(1000 * Math.Clamp(p.Y / height, 0, 1)));
    }

    private static int Offset(int pos, int size)
    {
        if (pos is < 0 or > 1000 || size <= 0) throw new ArgumentOutOfRangeException(nameof(pos));
        return Math.Clamp((int)Math.Round((size - 1) * pos / 1000d), 0, size - 1);
    }
}

internal sealed record ControlIdentity(int Pid, string Runtime, Rect Bounds, int Type, string Label);
internal sealed record DeskTarget(ScreenLocation Location, ControlIdentity Control, ControlIdentity? Viewport,
    NavigationStep[] Choices)
{
    internal bool Allows(NavigationStep step, DeskTarget current) => Location == current.Location &&
        Control == current.Control && Choices.Contains(step) && current.Choices.Contains(step) &&
        (step is not (NavigationStep.PageUp or NavigationStep.PageDown) || Viewport == current.Viewport);
}

internal interface IScreenGuide
{
    IDisposable Mark(ScreenLocation location);
    Task<DeskTarget> Find(ScreenLocation location, CancellationToken token);
    Task Apply(DeskTarget target, NavigationStep step, CancellationToken token);
}

internal static class ControlCheck
{
    internal static InvalidDataException Changed() => new(T("屏幕或控件已变化。请重新框选，未继续操作。",
        "The screen or control changed. Select the area again."));
    internal static string Label(NavigationStep step) => step switch
    {
        NavigationStep.Focus => T("移入焦点", "Focus"),
        NavigationStep.PageDown => T("向下翻一页", "Page down"),
        NavigationStep.PageUp => T("向上翻一页", "Page up"),
        NavigationStep.Expand => T("展开列表", "Expand"),
        NavigationStep.Collapse => T("收起列表", "Collapse"),
        NavigationStep.SelectTab => T("选中页签", "Select tab"),
        _ => throw new ArgumentOutOfRangeException(nameof(step))
    };
}
