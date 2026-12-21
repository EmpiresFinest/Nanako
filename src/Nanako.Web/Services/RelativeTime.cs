namespace Nanako.Web.Services;

/// <summary>"yesterday", "3 days ago": easier to take in than a date.</summary>
public static class RelativeTime
{
    public static string Describe(long? unixSeconds, DateTime? now = null)
    {
        if (unixSeconds is not long seconds)
        {
            return "at an unknown time";
        }

        DateTime then = DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime;
        DateTime today = now ?? DateTime.Now;
        int days = (today.Date - then.Date).Days;

        if (days <= 0)
        {
            int minutes = Math.Max(0, (int)(today - then).TotalMinutes);
            return minutes < 1 ? "just now" : minutes < 60 ? Ago(minutes, "minute") : Ago(minutes / 60, "hour");
        }

        return days == 1 ? "yesterday"
            : days < 14 ? Ago(days, "day")
            : days < 60 ? Ago(days / 7, "week")
            : days < 730 ? Ago(days / 30, "month")
            : Ago(days / 365, "year");
    }

    private static string Ago(int count, string unit) => $"{count} {unit}{(count == 1 ? "" : "s")} ago";
}
