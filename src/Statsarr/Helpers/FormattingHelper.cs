namespace Statsarr.Helpers;

public static class FormattingHelper
{
    /// <summary>Lines only break after the last dot, not inside what follows it, such as "10 seasons".</summary>
    public static string KeepLastTogether(string text)
    {
        var dot = text.LastIndexOf(" · ", StringComparison.Ordinal);
        return dot < 0 ? text : $"{text[..dot]}\u00a0· {text[(dot + 3)..].Replace(' ', '\u00a0')}";
    }

    /// <summary>Binary units (1 TiB = 1024^4 bytes), as in qBittorrent, Radarr and Sonarr.</summary>
    public static string FormatSize(long bytes)
    {
        string[] units = { "B", "KiB", "MiB", "GiB", "TiB" };
        double size = bytes;
        int unitIndex = 0;
        while (size >= 1024 && unitIndex < units.Length - 1)
        {
            size /= 1024;
            unitIndex++;
        }
        return $"{size:N2}\u00A0{units[unitIndex]}";
    }

    /// <summary>Such as "43 min" or "1 h 19 min".</summary>
    public static string FormatLength(long milliseconds)
    {
        var minutes = Math.Max(1, (long)Math.Round(milliseconds / 60_000d));
        return minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";
    }

    /// <summary>Stored times are UTC; every page shows local time in this format.</summary>
    public static string FormatDate(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    /// <summary>The local day alone, where the time says nothing more.</summary>
    public static string FormatDay(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd");

    /// <summary>The local months from the first to the last, such as "Dec 2024 – Apr 2025".</summary>
    public static string FormatPeriod(DateTime firstUtc, DateTime lastUtc)
    {
        var (first, last) = (Month(firstUtc), Month(lastUtc));
        return first == last ? last : first[^4..] == last[^4..] ? $"{first[..^5]} – {last}" : $"{first} – {last}";

        static string Month(DateTime utc) => utc.ToLocalTime().ToString("MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Such as "1 file", "1,200 files" or, with its own plural, "2 copies".</summary>
    public static string Count(int n, string one, string? many = null) => $"{n:N0} {(n == 1 ? one : many ?? $"{one}s")}";

    /// <summary>Such as "2 movies · 1 episode". Leaves out what there is none of.</summary>
    public static string MoviesAndEpisodes(int movies, int episodes) =>
        string.Join(" · ", new[] { movies > 0 ? Count(movies, "movie") : null, episodes > 0 ? Count(episodes, "episode") : null }.OfType<string>());

    /// <summary>Such as S01E02.</summary>
    public static string Episode(int season, int episode) => $"S{season:00}E{episode:00}";

    /// <summary>Such as "Episodes 1–3, 5".</summary>
    public static string Episodes(IEnumerable<int> numbers) => Numbered("Episode", numbers);

    /// <summary>Such as "Season 2" or "Seasons 1–3, 5".</summary>
    public static string Numbered(string what, IEnumerable<int> numbers)
    {
        // Numbers in a row keep the same distance to their place in the list.
        var sorted = numbers.Distinct().Order().ToList();
        var runs = sorted.Index().GroupBy(n => n.Item - n.Index, n => n.Item).Select(r => r.Count() > 1 ? $"{r.First()}–{r.Last()}" : $"{r.First()}");
        return $"{what}{(sorted.Count == 1 ? "" : "s")} {string.Join(", ", runs)}";
    }

    /// <summary>Days up to two months, then months up to two years, then years. Rounded down.</summary>
    public static string FormatDays(double days) => (int)days switch
    {
        >= 730 and var n => $"{n / 365} years",
        >= 60 and var n => $"{n / 30} months",
        1 => "1 day",
        var n => $"{n} days"
    };

    public static string FormatAgo(DateTime utc) => (DateTime.UtcNow - utc).TotalDays is var days and >= 1 ? $"{FormatDays(days)} ago" : "today";

    /// <summary>When a season starts, such as "airs in 48 days". One without files can have started already.</summary>
    public static string FormatAirs(DateTime utc) => (utc - DateTime.UtcNow).TotalDays switch
    {
        >= 1 and var days => $"airs in {FormatDays(days)}",
        <= -1 and var days => $"aired {FormatDays(-days)} ago",
        _ => "airs today"
    };

    /// <summary>For something that just happened, such as a sync.</summary>
    public static string FormatSince(DateTime utc) => (DateTime.UtcNow - utc) switch
    {
        { TotalMinutes: < 1 } => "just now",
        { TotalMinutes: < 2 } => "1 minute ago",
        { TotalHours: < 1 } and var t => $"{(int)t.TotalMinutes} minutes ago",
        { TotalHours: < 2 } => "1 hour ago",
        { TotalDays: < 1 } and var t => $"{(int)t.TotalHours} hours ago",
        var t => $"{FormatDays(t.TotalDays)} ago"
    };

    public static string? DescribeForecast(Statsarr.Models.VolumeSpaceInfo volume) => volume switch
    {
        { IsStale: true } => "Reading overdue, forecast paused",
        { EstimatedDaysRemaining: int days, DailyGrowthBytes: double growth } =>
            $"Full in about {FormatDays(days)} at {FormatSize((long)growth)} per day",
        { SnapshotDaysCount: < 30 } => null, // too early to tell
        _ => "No growth over the last 30 readings"
    };
}
