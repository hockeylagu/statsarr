using Cronos;

namespace Statsarr.Helpers;

/// <summary>Reads the cron expression that says when to sync or scan. The times are in the server's time zone.</summary>
public static class SyncSchedule
{
    /// <summary>Early enough for the morning, but after Unraid's mover (3:40) and Plex maintenance (2 to 5).</summary>
    public const string Default = "0 6 * * *";

    /// <summary>Weekly, on Sunday: reading every folder can wake all disks, while a sync only calls the services.</summary>
    public const string DefaultScan = "0 6 * * 0";

    public static string? Validate(string? cron) =>
        string.IsNullOrWhiteSpace(cron) || CronExpression.TryParse(cron, out _) ? null : "Enter a cron expression, such as " + Default;

    /// <summary>The first run after a moment, in UTC. Null when the schedule is empty, not valid, or never comes.</summary>
    public static DateTime? Next(string? cron, DateTime afterUtc, TimeZoneInfo? zone = null) =>
        !string.IsNullOrWhiteSpace(cron) && CronExpression.TryParse(cron, out var expression)
            ? expression.GetNextOccurrence(afterUtc, zone ?? TimeZoneInfo.Local) : null;
}
