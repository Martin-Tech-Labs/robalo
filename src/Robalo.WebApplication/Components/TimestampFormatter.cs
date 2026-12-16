using System.Globalization;

namespace Robalo.WebApplication.Components;

internal static class TimestampFormatter
{
    private static readonly TimeSpan RelativeWindow = TimeSpan.FromDays(7);

    public static bool IsRelative(DateTimeOffset timestamp, DateTimeOffset now)
    {
        var elapsed = now - timestamp.ToUniversalTime();
        return elapsed >= TimeSpan.Zero && elapsed < RelativeWindow;
    }

    public static string Format(DateTimeOffset timestamp, DateTimeOffset now)
    {
        var elapsed = now - timestamp.ToUniversalTime();
        if (!IsRelative(timestamp, now))
        {
            return FormatFull(timestamp);
        }

        if (elapsed.TotalDays >= 1)
        {
            return FormatAgo((int)elapsed.TotalDays, "day");
        }

        if (elapsed.TotalHours >= 1)
        {
            return FormatAgo((int)elapsed.TotalHours, "hour");
        }

        if (elapsed.TotalMinutes >= 1)
        {
            return FormatAgo((int)elapsed.TotalMinutes, "minute");
        }

        return LessThanFormatAgo(1, "minute");
    }

    public static string FormatFull(DateTimeOffset timestamp) =>
        timestamp.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public static TimeSpan? GetNextRefreshDelay(DateTimeOffset timestamp, DateTimeOffset now)
    {
        var elapsed = now - timestamp.ToUniversalTime();
        if (elapsed < TimeSpan.Zero || elapsed >= RelativeWindow)
        {
            return null;
        }

        TimeSpan delay;
        if (elapsed.TotalMinutes < 1)
        {
            delay = TimeSpan.FromSeconds(1) - TimeSpan.FromTicks(elapsed.Ticks % TimeSpan.TicksPerSecond);
        }
        else if (elapsed.TotalHours < 1)
        {
            delay = TimeSpan.FromMinutes(1) - TimeSpan.FromTicks(elapsed.Ticks % TimeSpan.TicksPerMinute);
        }
        else if (elapsed.TotalDays < 1)
        {
            delay = TimeSpan.FromHours(1) - TimeSpan.FromTicks(elapsed.Ticks % TimeSpan.TicksPerHour);
        }
        else
        {
            delay = TimeSpan.FromDays(1) - TimeSpan.FromTicks(elapsed.Ticks % TimeSpan.TicksPerDay);
        }

        return delay > TimeSpan.Zero ? delay : TimeSpan.FromMilliseconds(100);
    }

    private static string FormatAgo(int count, string unit) =>
        $"{count} {unit}{(count == 1 ? string.Empty : "s")} ago";

    private static string LessThanFormatAgo(int count, string unit) =>
       $"< {count} {unit}{(count == 1 ? string.Empty : "s")} ago";
}
