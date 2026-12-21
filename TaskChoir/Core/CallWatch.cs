using System.Text;
using static TaskChoir.Words;

namespace TaskChoir;

// Notify is intentionally zero. Older development settings only contain
// TimeoutMinutes, so the same interval becomes a reminder after an upgrade.
internal enum WaitMode { Notify, Idle, Fixed }
internal enum CallSignal { Started, Process, Session, Submitted, Headers, Receiving, ClientActivity, Text, Result }
internal sealed record WaitPolicy(WaitMode Mode, TimeSpan Interval)
{
    public static WaitPolicy From(Settings settings) =>
        new(settings.WaitMode, TimeSpan.FromMinutes(Math.Clamp(settings.TimeoutMinutes, 1, 1440)));
}

internal sealed record WaitReport(WaitMode Mode, long IntervalMs, CallSignal LastSignal,
    DateTimeOffset LastSignalAt, int AddedMinutes, bool Unlimited, bool Expired)
{
    internal bool Valid => Enum.IsDefined(Mode) && Enum.IsDefined(LastSignal) &&
        IntervalMs is >= 0 and <= 86400000 && AddedMinutes >= 0;
}

internal sealed record WaitState(WaitReport Report, TimeSpan Elapsed, TimeSpan Silent, TimeSpan Remaining,
    bool Attention, int TextLength);

internal sealed record IncompleteReply(string CallId, string Text, bool Truncated);
internal sealed record CallCheckpoint(string CallId, WaitReport Waiting, IncompleteReply? Fragment);

// One monotonic clock per running call. Queued steps do not have a watch.
// A reminder is purely informational and never schedules cancellation.
internal sealed class CallWatch : IDisposable
{
    private readonly object sync = new();
    private readonly TimeProvider clock;
    private readonly CancellationTokenSource linked;
    private readonly WaitPolicy policy;
    private readonly ITimer? timer;
    private readonly long start;
    private readonly StringBuilder messages = new();
    private TimeSpan last, due;
    private WaitReport report;
    private bool finished, truncated;

    internal CallWatch(WaitPolicy policy, TimeProvider clock, CancellationToken stop)
    {
        if (!Enum.IsDefined(policy.Mode) || policy.Interval <= TimeSpan.Zero || policy.Interval > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(policy));
        this.clock = clock; this.policy = policy;
        start = clock.GetTimestamp();
        linked = CancellationTokenSource.CreateLinkedTokenSource(stop);
        due = policy.Interval;
        report = new(policy.Mode, (long)due.TotalMilliseconds, CallSignal.Started, clock.GetUtcNow(), 0, false, false);
        if (policy.Mode != WaitMode.Notify)
            timer = clock.CreateTimer(_ => CheckDeadline(), null, due, Timeout.InfiniteTimeSpan);
    }

    internal CancellationToken Token => linked.Token;
    internal bool Expired { get { lock (sync) return report.Expired; } }
    private TimeSpan Now => clock.GetElapsedTime(start);
    private void Arm(TimeSpan remaining) => timer?.Change(remaining < TimeSpan.FromMilliseconds(1)
        ? TimeSpan.FromMilliseconds(1) : remaining, Timeout.InfiniteTimeSpan);

    // Change() cannot retract a timer callback already queued on a worker.
    // Always compare against the newest deadline under the same lock.
    private void CheckDeadline()
    {
        lock (sync)
        {
            if (finished || report.Expired || report.Unlimited || linked.IsCancellationRequested) return;
            var remaining = due - Now;
            if (remaining > TimeSpan.Zero) { Arm(remaining); return; }
            report = report with { Expired = true };
        }
        try { linked.Cancel(); }
        catch (ObjectDisposedException) { } // The worker returned just as the deadline fired.
    }

    internal void Signal(CallSignal kind, string? text = null, bool separate = false)
    {
        lock (sync)
        {
            if (finished || report.Expired || linked.IsCancellationRequested) return;
            last = Now;
            report = report with { LastSignal = kind, LastSignalAt = clock.GetUtcNow() };
            if (policy.Mode != WaitMode.Fixed && !report.Unlimited && last + policy.Interval > due)
            {
                due = last + policy.Interval;
                Arm(policy.Interval);
            }
            if (kind != CallSignal.Text || string.IsNullOrEmpty(text)) return;
            if (separate && messages.Length > 0) messages.AppendLine().AppendLine();
            messages.Append(text);
            if (messages.Length > TextLimits.Fragment)
            {
                int offset = messages.Length - TextLimits.Fragment;
                if (char.IsLowSurrogate(messages[offset])) offset++;
                messages.Remove(0, offset);
                truncated = true;
            }
        }
    }

    internal WaitState Read()
    {
        lock (sync)
        {
            var now = Now;
            var remaining = due - now;
            var alert = policy.Mode == WaitMode.Notify ? TimeSpan.Zero :
                TimeSpan.FromTicks(Math.Min(TimeSpan.TicksPerMinute, policy.Interval.Ticks / 2));
            return new(report, now, now - last, remaining,
                !finished && !report.Unlimited && !report.Expired && !linked.IsCancellationRequested && remaining <= alert, messages.Length);
        }
    }

    internal bool Adjust(bool unlimited)
    {
        lock (sync)
        {
            if (finished || report.Expired || report.Unlimited || linked.IsCancellationRequested) return false;
            if (unlimited)
            {
                report = report with { Unlimited = true };
                timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
            else
            {
                var now = Now;
                due = (due > now ? due : now) + TimeSpan.FromMinutes(15);
                report = report with { AddedMinutes = report.AddedMinutes + 15 };
                Arm(due - now);
            }
            return true;
        }
    }

    internal IncompleteReply? ReadText(string callId)
    {
        lock (sync) return messages.Length == 0 ? null : new(callId, messages.ToString(), truncated);
    }
    internal CallCheckpoint Capture(string callId)
    {
        lock (sync) return new(callId, report, ReadText(callId));
    }

    internal WaitReport Finish()
    {
        lock (sync)
        {
            if (!finished) { finished = true; timer?.Dispose(); }
            return report;
        }
    }
    public void Dispose()
    {
        Finish();
        linked.Dispose();
    }
}

internal static class WaitLabels
{
    internal static string Caption(this WaitMode mode) => mode switch
    {
        WaitMode.Fixed => T("固定总时限", "Fixed time limit"),
        WaitMode.Idle => T("无进展时停止", "Stop if idle"),
        _ => T("仅提醒，继续等待", "Remind and keep waiting")
    };
    internal static string Caption(this CallSignal signal) => signal switch
    {
        CallSignal.Process => T("启动客户端", "Client launched"),
        CallSignal.Session => T("建立会话", "Session opened"),
        CallSignal.Submitted => T("发起请求", "Request initiated"),
        CallSignal.Headers => T("收到响应头", "Headers received"),
        CallSignal.Receiving => T("正在接收数据", "Receiving data"),
        CallSignal.ClientActivity => T("客户端有新进展", "Client activity"),
        CallSignal.Text => T("收到文本", "Text received"),
        CallSignal.Result => T("收到结果事件", "Result event"),
        _ => T("开始调用", "Call started")
    };
    internal static string Clock(TimeSpan value)
    {
        var seconds = Math.Max(0, (long)Math.Ceiling(value.TotalSeconds));
        return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" :
            $"{seconds / 60:00}:{seconds % 60:00}";
    }
}
