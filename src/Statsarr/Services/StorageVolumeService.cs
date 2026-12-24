using Microsoft.EntityFrameworkCore;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public class StorageVolumeService : IStorageVolumeService
{
    private static readonly SemaphoreSlim CaptureLock = new(1, 1);
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IRadarrClient _radarrClient;
    private readonly ISonarrClient _sonarrClient;
    private readonly ILogger<StorageVolumeService> _logger;

    public StorageVolumeService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IRadarrClient radarrClient,
        ISonarrClient sonarrClient,
        ILogger<StorageVolumeService> logger)
    {
        _dbContextFactory = dbContextFactory;
        _radarrClient = radarrClient;
        _sonarrClient = sonarrClient;
        _logger = logger;
    }

    public async Task<List<VolumeSpaceInfo>> GetVolumesAsync(bool refreshLive = false, CancellationToken ct = default)
    {
        if (refreshLive)
        {
            return await CaptureDailySnapshotsAsync(ct);
        }

        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var snapshots = await db.StorageSnapshots
            .AsNoTracking()
            .OrderByDescending(s => s.CapturedAt)
            .ToListAsync(ct);

        if (snapshots.Count == 0)
        {
            // Fall back to local drive info without hitting external APIs on initial load
            return ReadLocalDrives(await db.AppConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == 1, ct));
        }

        return BuildVolumeSummaries(snapshots);
    }

    public async Task<List<VolumeSpaceInfo>> CaptureDailySnapshotsAsync(CancellationToken ct = default)
    {
        await CaptureLock.WaitAsync(ct);
        try { return await CaptureCoreAsync(ct); }
        finally { CaptureLock.Release(); }
    }

    private async Task<List<VolumeSpaceInfo>> CaptureCoreAsync(CancellationToken ct)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var config = await db.AppConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == 1, ct);
        var radarrInstances = await db.RadarrInstances.AsNoTracking().ToListAsync(ct);
        var sonarrInstances = await db.SonarrInstances.AsNoTracking().ToListAsync(ct);

        var failed = false;
        var collected = new List<(string Path, string Label, long Total, long Free, string Source)>();

        // 1. Prefer Radarr /api/v3/diskspace
        foreach (var instance in radarrInstances)
        {
            try
            {
                var disks = await _radarrClient.GetDiskSpaceAsync(instance.Url, instance.ApiKey, ct);
                foreach (var d in disks.Where(d => d.TotalSpace > 0))
                {
                    collected.Add((d.Path, string.IsNullOrWhiteSpace(d.Label) ? d.Path : d.Label, d.TotalSpace, d.FreeSpace, $"Radarr #{instance.Id}"));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed = true;
                _logger.LogWarning(ex, "Could not fetch diskspace from Radarr instance {Name}", instance.Name);
            }
        }

        // 2. Sonarr /api/v3/diskspace
        foreach (var instance in sonarrInstances)
        {
            try
            {
                var disks = await _sonarrClient.GetDiskSpaceAsync(instance.Url, instance.ApiKey, ct);
                foreach (var d in disks.Where(d => d.TotalSpace > 0))
                {
                    collected.Add((d.Path, string.IsNullOrWhiteSpace(d.Label) ? d.Path : d.Label, d.TotalSpace, d.FreeSpace, $"Sonarr #{instance.Id}"));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed = true;
                _logger.LogWarning(ex, "Could not fetch diskspace from Sonarr instance {Name}", instance.Name);
            }
        }

        // 3. Local DriveInfo fallback (especially useful on local Unraid/Linux/Windows deployment)
        foreach (var local in ReadLocalDrives(config))
        {
            collected.Add((local.VolumePath, local.Label, local.TotalBytes, local.FreeBytes, local.Source));
        }

        // A path is local to its source. Similar capacities are not evidence of shared storage.
        var deduped = collected.Where(v => !string.IsNullOrWhiteSpace(v.Path) && v.Free >= 0 && v.Free <= v.Total)
            .DistinctBy(v => (v.Source, v.Path)).ToList();

        var now = DateTime.UtcNow;
        var todayStart = now.Date;

        foreach (var vol in deduped)
        {
            var existingToday = await db.StorageSnapshots
                .FirstOrDefaultAsync(s => s.Source == vol.Source && s.VolumePath == vol.Path && s.CapturedAt >= todayStart, ct);

            if (existingToday != null)
            {
                existingToday.TotalBytes = vol.Total;
                existingToday.FreeBytes = vol.Free;
                existingToday.Label = vol.Label;
                existingToday.Source = vol.Source;
                existingToday.CapturedAt = now;
            }
            else
            {
                db.StorageSnapshots.Add(new StorageSnapshotRecord
                {
                    VolumePath = vol.Path,
                    Label = vol.Label,
                    TotalBytes = vol.Total,
                    FreeBytes = vol.Free,
                    Source = vol.Source,
                    CapturedAt = now
                });
            }
        }

        if (deduped.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        if (failed) throw new IOException("One or more volume readings failed. Previous readings retained.");
        var allSnapshots = await db.StorageSnapshots.AsNoTracking().OrderByDescending(s => s.CapturedAt).ToListAsync(ct);
        return BuildVolumeSummaries(allSnapshots);
    }

    public static List<VolumeSpaceInfo> BuildVolumeSummaries(List<StorageSnapshotRecord> snapshots)
    {
        var result = new List<VolumeSpaceInfo>();

        foreach (var group in snapshots.GroupBy(s => (s.Source, s.VolumePath)))
        {
            var ordered = group.GroupBy(s => s.CapturedAt.Date).Select(day => day.MaxBy(s => s.CapturedAt)!)
                .OrderBy(s => s.CapturedAt).ToList();
            var latest = ordered[^1];

            // Count distinct days since last capacity change
            var baselineStart = ordered.Count - 1;
            for (int i = ordered.Count - 2; i >= 0; i--)
            {
                if (ordered[i].TotalBytes != latest.TotalBytes ||
                    ordered[i].CapturedAt.Date.AddDays(1) != ordered[i + 1].CapturedAt.Date) break;
                baselineStart = i;
            }

            var baseline = ordered.Skip(baselineStart).ToList();
            int distinctDays = baseline.Select(s => s.CapturedAt.Date).Distinct().Count();

            double? dailyGrowth = null;
            int? daysRemaining = null;
            if (distinctDays >= 30 && DateTime.UtcNow - latest.CapturedAt <= TimeSpan.FromHours(48))
            {
                var first = baseline[^30];
                double spanDays = Math.Max(1.0, (latest.CapturedAt - first.CapturedAt).TotalDays);
                long usedFirst = first.TotalBytes - first.FreeBytes;
                long usedLatest = latest.TotalBytes - latest.FreeBytes;
                double growth = (usedLatest - usedFirst) / spanDays;
                if (growth > 0)
                {
                    dailyGrowth = growth;
                    daysRemaining = (int)Math.Min(int.MaxValue, Math.Floor(latest.FreeBytes / growth));
                }
            }

            result.Add(new VolumeSpaceInfo(
                latest.VolumePath,
                string.IsNullOrWhiteSpace(latest.Label) ? latest.VolumePath : latest.Label,
                latest.TotalBytes,
                latest.FreeBytes,
                latest.Source,
                latest.CapturedAt,
                distinctDays,
                dailyGrowth,
                daysRemaining)
            {
                History = ordered.TakeLast(365).ToDictionary(s => s.CapturedAt.Date, s => s.TotalBytes - s.FreeBytes)
            });
        }

        return result.OrderByDescending(v => v.TotalBytes).ToList();
    }

    private static List<VolumeSpaceInfo> ReadLocalDrives(AppConfig? config)
    {
        var result = new List<VolumeSpaceInfo>();
        try
        {
            if (config != null && !string.IsNullOrWhiteSpace(config.RootScanFolder) && Directory.Exists(config.RootScanFolder))
            {
                var root = DriveInfo.GetDrives().Where(d => Path.GetFullPath(config.RootScanFolder)
                        .StartsWith(d.Name, StringComparison.Ordinal)).MaxBy(d => d.Name.Length)?.Name
                    ?? Path.GetPathRoot(config.RootScanFolder);
                if (!string.IsNullOrEmpty(root))
                {
                    var drive = new DriveInfo(root);
                    if (drive.IsReady && drive.TotalSize > 0)
                    {
                        result.Add(new VolumeSpaceInfo(
                            drive.Name,
                            string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.Name : drive.VolumeLabel,
                            drive.TotalSize,
                            drive.AvailableFreeSpace,
                            "LocalDrive",
                            DateTime.UtcNow));
                        return result;
                    }
                }
            }

            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady || drive.TotalSize <= 0) continue;
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Network)) continue;
                result.Add(new VolumeSpaceInfo(
                    drive.Name,
                    string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.Name : drive.VolumeLabel,
                    drive.TotalSize,
                    drive.AvailableFreeSpace,
                    "LocalDrive",
                    DateTime.UtcNow));
            }
        }
        catch
        {
            // Ignore drive enumeration failures in restricted environments
        }

        return result;
    }
}
