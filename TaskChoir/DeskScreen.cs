using System.Diagnostics;
using System.IO;
using System.Windows;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed class DeskScreen(IScreenCapture capture, Action<bool> hideHost, Func<ScreenArea, bool> overlaps,
    TimeSpan? settle = null, TimeSpan? refresh = null, TimeSpan? limit = null) : IDisposable
{
    private CancellationTokenSource? selecting, live;
    private bool closed;
    internal ScreenFrame? Frame { get; private set; }
    internal ScreenArea? Area { get; private set; }
    internal bool Live => live != null;
    internal bool Picking => selecting != null;
    internal bool Masked { get; private set; }
    internal bool Attached { get; private set; }
    internal ScreenPoint? Point { get; private set; }
    internal bool Pinned { get; private set; }
    internal ScreenPoint? Reference => Pinned && Attached ? Point : null;
    internal ScreenLocation? Location => !closed && !Live && !Picking && !Masked && Area != null &&
        Frame != null && Point != null ? new(Area, Frame, Point) : null;
    internal event Action? Changed;
    internal event Action<string>? Warning;

    private void Set(ScreenArea area, ScreenFrame picture)
    {
        Area = area;
        Frame = picture;
        Pinned = false;
        Point = null;
        Masked = false;
        Attached = true;
    }

    internal void Sent(ScreenFrame? picture)
    {
        if (picture == null || picture != Frame) return;
        Attached = false;
        Pinned = false;
        Point = null;
        Changed?.Invoke();
    }

    internal void PointAt(ScreenFrame? picture, ScreenPoint? point)
    {
        if (picture == null || picture != Frame || Attached || closed) return;
        Point = point;
        Pinned = false;
        Changed?.Invoke();
    }

    internal void Pin(ScreenPoint? point)
    {
        if (Picking || Live || Frame == null || closed) return;
        if (point is { X: < 0 or > 1000 } or { Y: < 0 or > 1000 }) throw new ArgumentOutOfRangeException(nameof(point));
        Point = point;
        Pinned = point != null;
        Changed?.Invoke();
    }

    // A menu and a marker do not grant permission to act. Re-read on
    // explicit request and compare again immediately before a single step.
    internal async Task Verify(ScreenLocation requested, CancellationToken token, bool markerVisible = false)
    {
        token.ThrowIfCancellationRequested();
        if (requested != Location) throw ControlCheck.Changed();
        if (overlaps(requested.Area))
            throw new InvalidDataException(T("请先把助手移到选区外。", "Move the assistant outside the selected area first."));
        var latest = await capture.Read(requested.Area, token);
        token.ThrowIfCancellationRequested();
        // Some compositors include the pointer window in the capture. This
        // exception is only for keeping the visual marker on screen. It is
        // never applied while inspecting or operating a control.
        var hidden = markerVisible ? requested.MarkerBox() : (Int32Rect?)null;
        if (requested != Location || overlaps(requested.Area) ||
            !await Task.Run(() => requested.Picture.Matches(latest, hidden), token)) throw ControlCheck.Changed();
        token.ThrowIfCancellationRequested();
        if (requested != Location) throw ControlCheck.Changed();
    }

    internal void Attach(bool yes)
    {
        if (Picking || Live || Frame == null || closed) return;
        Attached = yes;
        if (yes && !Pinned) Point = null;
        Changed?.Invoke();
    }

    internal void Hide(Int32Rect box)
    {
        if (Frame == null || Live || Picking || closed) return;
        Frame = Frame.Hide(box);
        Masked = Attached = true;
        Pinned = false;
        Point = null;
        Changed?.Invoke();
    }

    private void Warn(Exception error) => Warning?.Invoke(error is InvalidDataException ? error.Message :
        T("无法读取所选区域。请检查显示器并重新框选。", "Unable to read this area. Check the display and select again."));

    internal async Task Select(bool reuse = false)
    {
        if (closed || Picking || reuse && (Area == null || Masked)) return;
        Freeze();
        using var mine = new CancellationTokenSource();
        var token = mine.Token;
        selecting = mine;
        Changed?.Invoke();
        try
        {
            hideHost(true);
            var area = reuse ? Area : await capture.Pick(token);
            if (area == null || token.IsCancellationRequested) return;
            // Wait for the picker itself to leave the compositor.
            await Task.Delay(settle ?? TimeSpan.FromMilliseconds(140), token);
            var frame = await capture.Read(area, token);
            if (!token.IsCancellationRequested && !closed) Set(area, frame);
        }
        catch (Exception e) { if (!token.IsCancellationRequested && !closed) Warn(e); }
        finally
        {
            selecting = null;
            if (!closed) { hideHost(false); Changed?.Invoke(); }
        }
    }

    // Refresh only the fixed user-selected rectangle. No inference, persistence
    // or network send is coupled to this loop, even when its timer expires.
    internal async Task Watch()
    {
        if (closed || Picking || Live || Masked || Area is not { } area) return;
        using var timer = new CancellationTokenSource();
        var token = timer.Token;
        var clock = Stopwatch.StartNew();
        live = timer;
        Pinned = false;
        Point = null;
        Attached = true;
        Changed?.Invoke();
        try
        {
            while (clock.Elapsed < (limit ?? TimeSpan.FromMinutes(2)))
            {
                token.ThrowIfCancellationRequested();
                if (overlaps(area)) throw new InvalidDataException(T("请把助手移到选区外，或使用单次刷新。", "Move the assistant outside the selection or refresh once."));
                var next = await capture.Read(area, token);
                if (token.IsCancellationRequested || closed) break;
                if (overlaps(area)) throw new InvalidDataException(T("助手覆盖了选区，已暂停预览。", "Assistant overlaps the area. Preview paused."));
                Set(area, next);
                Changed?.Invoke();
                await Task.Delay(refresh ?? TimeSpan.FromMilliseconds(1150), token);
            }
        }
        catch (Exception e) { if (!token.IsCancellationRequested && !closed) Warn(e); }
        finally
        {
            if (live == timer) Freeze();
        }
    }

    internal void Freeze()
    {
        var state = live;
        live = null;
        state?.Cancel();
        if (state != null) Changed?.Invoke();
    }

    internal void Clear()
    {
        selecting?.Cancel();
        var timer = live;
        live = null;
        timer?.Cancel();
        Area = null;
        Frame = null;
        Point = null;
        Attached = Masked = Pinned = false;
        if (!closed) Changed?.Invoke();
    }

    public void Dispose()
    {
        closed = true;
        Changed = null;
        Warning = null;
        Clear();
    }
}
