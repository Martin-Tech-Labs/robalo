using Robalo.WebApplication.Components;

namespace Robalo.WebApplication;

public sealed class RelativeTimeService : IDisposable
{
    private readonly Lock gate = new();
    private readonly Dictionary<long, Entry> entries = new();
    private Timer? timer;
    private long nextId;
    private DateTimeOffset? nextDueAt;
    private bool disposed;

    public IDisposable Subscribe(DateTimeOffset timestamp, Action<string> onChanged)
    {
        var now = DateTimeOffset.UtcNow;
        var delay = TimestampFormatter.GetNextRefreshDelay(timestamp, now);
        if (delay is null)
        {
            return NullSubscription.Instance;
        }

        lock (gate)
        {
            if (disposed)
            {
                return NullSubscription.Instance;
            }

            var id = ++nextId;
            entries[id] = new Entry(timestamp, TimestampFormatter.Format(timestamp, now), onChanged);
            ScheduleEarlierLocked(delay.Value);
            return new Subscription(this, id);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            entries.Clear();
            timer?.Dispose();
            timer = null;
            nextDueAt = null;
        }
    }

    private void ScheduleEarlierLocked(TimeSpan delay)
    {
        var dueAt = DateTimeOffset.UtcNow + delay;
        if (nextDueAt is not null && nextDueAt <= dueAt)
        {
            return;
        }

        timer ??= new Timer(OnTimer, null, Timeout.Infinite, Timeout.Infinite);
        nextDueAt = dueAt;
        timer.Change(delay > TimeSpan.Zero ? delay : TimeSpan.FromMilliseconds(50), Timeout.InfiniteTimeSpan);
    }

    private void OnTimer(object? state)
    {
        List<(Action<string> OnChanged, string Text)>? updates = null;

        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            var now = DateTimeOffset.UtcNow;
            TimeSpan? nextDelay = null;
            List<long>? expired = null;

            foreach (var (id, entry) in entries)
            {
                var text = TimestampFormatter.Format(entry.Timestamp, now);
                if (!string.Equals(text, entry.Text, StringComparison.Ordinal))
                {
                    entry.Text = text;
                    updates ??= [];
                    updates.Add((entry.OnChanged, text));
                }

                var delay = TimestampFormatter.GetNextRefreshDelay(entry.Timestamp, now);
                if (delay is null)
                {
                    expired ??= [];
                    expired.Add(id);
                }
                else if (nextDelay is null || delay < nextDelay)
                {
                    nextDelay = delay;
                }
            }

            if (expired is not null)
            {
                foreach (var id in expired)
                {
                    entries.Remove(id);
                }
            }

            if (nextDelay is not null)
            {
                nextDueAt = now + nextDelay.Value;
                timer?.Change(
                    nextDelay.Value > TimeSpan.Zero ? nextDelay.Value : TimeSpan.FromMilliseconds(50),
                    Timeout.InfiniteTimeSpan);
            }
            else
            {
                nextDueAt = null;
                timer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }

        if (updates is not null)
        {
            foreach (var (onChanged, text) in updates)
            {
                onChanged(text);
            }
        }
    }

    private void Unsubscribe(long id)
    {
        lock (gate)
        {
            entries.Remove(id);
            if (entries.Count == 0)
            {
                nextDueAt = null;
                timer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }
    }

    private sealed class Entry(DateTimeOffset timestamp, string text, Action<string> onChanged)
    {
        public DateTimeOffset Timestamp { get; } = timestamp;
        public string Text { get; set; } = text;
        public Action<string> OnChanged { get; } = onChanged;
    }

    private sealed class Subscription(RelativeTimeService owner, long id) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
            {
                return;
            }

            owner.Unsubscribe(id);
        }
    }

    private sealed class NullSubscription : IDisposable
    {
        public static readonly NullSubscription Instance = new();

        public void Dispose()
        {
        }
    }
}
