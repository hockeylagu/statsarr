using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Statsarr.Clients;
using Statsarr.Data;

namespace Statsarr.Services;

/// <summary>Finds when another app reads the disks anyway, so that a scan doesn't wake them one more time.</summary>
public class ScanTiming(IDbContextFactory<AppDbContext> factory, IRadarrClient radarr, IPlexClient plex, ILogger<ScanTiming> logger)
{
    /// <summary>
    /// The first time after <paramref name="dueUtc"/>, within a day: when Radarr has refreshed its movies and looked in their folders,
    /// or else during the maintenance of Plex. Without either, the scan is due right away.
    /// </summary>
    public virtual async Task<DateTime> AfterAsync(DateTime dueUtc, TimeZoneInfo? zone = null, CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        // The one with the most movies reads the most disks.
        var instances = await db.RadarrInstances.AsNoTracking()
            .OrderByDescending(i => db.RadarrMovieRecords.Count(m => m.RadarrInstanceId == i.Id)).ToListAsync(ct);
        foreach (var instance in instances)
        {
            try
            {
                if (await radarr.GetNextRescanAsync(instance.Url, instance.ApiKey, ct) is not { } next) continue;
                // It takes from seconds to minutes.
                var after = next + TimeSpan.FromMinutes(5);
                if (after < dueUtc) after += Math.Ceiling((dueUtc - after) / TimeSpan.FromDays(1)) * TimeSpan.FromDays(1);
                if (after - dueUtc <= TimeSpan.FromDays(1)) return after;
            }
            catch (Exception ex) when (IsUnavailable(ex, ct))
            {
                logger.LogDebug(ex, "Could not read the schedule of Radarr {Name}", instance.Name);
            }
        }

        var config = await db.AppConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == 1, ct);
        if (string.IsNullOrEmpty(config?.PlexUrl) || string.IsNullOrEmpty(config.PlexToken)) return dueUtc;
        try
        {
            if (await plex.GetMaintenanceHourAsync(new(config.PlexUrl, config.PlexToken, config.PlexClientIdentifier ?? ""), ct) is >= 0 and < 24 and var hour)
                return Helpers.SyncSchedule.Next($"30 {hour} * * *", dueUtc, zone) ?? dueUtc;
        }
        catch (Exception ex) when (IsUnavailable(ex, ct))
        {
            logger.LogDebug(ex, "Could not read the schedule of Plex");
        }
        return dueUtc;
    }

    private static bool IsUnavailable(Exception ex, CancellationToken ct) =>
        !ct.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException;
}
