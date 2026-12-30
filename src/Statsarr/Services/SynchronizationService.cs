using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public class SynchronizationService : ISynchronizationService
{
    // A scheduled sync and one started by hand would write the same rows, so the second one waits.
    private static readonly SemaphoreSlim SyncLock = new(1, 1);
    private readonly IPlexService _plexService;
    private readonly IRadarrService _radarrService;
    private readonly ISonarrService _sonarrService;
    private readonly IQbittorrentService _qbitService;
    private readonly ITautulliService _tautulliService;
    private readonly ISeerService _seerService;
    private readonly ILogger<SynchronizationService> _logger;
    private readonly IMatchStore? _matchStore;
    private readonly IStorageVolumeService? _storageVolumeService;
    private readonly IMediaMatchingService? _matchingService;
    private readonly IFileScannerService? _fileScanner;
    private readonly SyncMonitor? _monitor;
    private readonly IDbContextFactory<AppDbContext>? _dbContextFactory;
    private readonly GoneFiles? _goneFiles;
    private readonly FileWatcher? _fileWatcher;

    public SynchronizationService(
        IPlexService plexService,
        IRadarrService radarrService,
        ISonarrService sonarrService,
        IQbittorrentService qbitService,
        ITautulliService tautulliService,
        ISeerService seerService,
        ILogger<SynchronizationService> logger,
        IMatchStore? matchStore = null,
        IStorageVolumeService? storageVolumeService = null,
        IMediaMatchingService? matchingService = null,
        IFileScannerService? fileScanner = null,
        SyncMonitor? monitor = null,
        IDbContextFactory<AppDbContext>? dbContextFactory = null,
        GoneFiles? goneFiles = null,
        FileWatcher? fileWatcher = null)
    {
        _fileWatcher = fileWatcher;
        _goneFiles = goneFiles;
        _plexService = plexService;
        _radarrService = radarrService;
        _sonarrService = sonarrService;
        _qbitService = qbitService;
        _tautulliService = tautulliService;
        _seerService = seerService;
        _logger = logger;
        _matchStore = matchStore;
        _storageVolumeService = storageVolumeService;
        _matchingService = matchingService;
        _fileScanner = fileScanner;
        _monitor = monitor;
        _dbContextFactory = dbContextFactory;
    }

    public async Task<SyncResult> SyncAllAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, bool scanFiles = false, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await SyncLock.WaitAsync(ct);
        try
        {
            if (_monitor == null) return await SyncAllCoreAsync(forceFullSync, progress, scanFiles, ct);
            SyncResult result = null!;
            await _monitor.RunAsync("Sync all", progress, async run =>
            {
                result = await SyncAllCoreAsync(forceFullSync, run, scanFiles, ct);
                return result.AllSucceeded ? null : new SyncProgress
                {
                    Operation = "Sync all finished with errors",
                    Detail = string.Join("; ", result.FailedServices.Select(s => $"{s.ServiceName}: {s.ErrorMessage}")),
                    IsFailed = true
                };
            });
            return result;
        }
        finally { SyncLock.Release(); }
    }

    public async Task<bool> RefreshAsync(CancellationToken ct = default)
    {
        await SyncLock.WaitAsync(ct);
        try
        {
            if (_monitor == null) return await RefreshCoreAsync(ct);
            var changed = false;
            await _monitor.RunAsync("Quick sync", null, async run =>
            {
                run.HasChanges = changed = await RefreshCoreAsync(ct);
                return null;
            }, background: true);
            return changed;
        }
        finally { SyncLock.Release(); }
    }

    private async Task<bool> RefreshCoreAsync(CancellationToken ct)
    {
        using var quick = QuickSync.Start();
        var startedAt = DateTime.UtcNow;
        // Someone is waiting to see it, and it asks each app for little.
        using var semaphore = new SemaphoreSlim(4, 4);
        Task<ServiceSyncResult[]> RunAsync(params (string Name, Func<Task> Action)[] jobs) =>
            Task.WhenAll(jobs.Select(job => RunServiceSyncAsync(job.Name, job.Action, semaphore, null, ct)));

        // Radarr, qBittorrent and Seer give everything in a few quick answers.
        ServiceSyncResult[] results =
        [
            .. await RunAsync(("Plex", () => _plexService.RefreshAsync(ct)), ("Radarr", () => _radarrService.SyncAllInstancesAsync(ct: ct)),
                ("Sonarr", () => _sonarrService.RefreshAllInstancesAsync(ct)), ("qBittorrent", () => _qbitService.SyncAllInstancesAsync(ct: ct))),
            // They look up their titles in what Plex and Sonarr just gave.
            .. await RunAsync(("Tautulli", () => _tautulliService.RefreshAsync(ct)), ("Seer", () => _seerService.SyncRequestsAsync(ct: ct)))
        ];
        var changed = quick.Changed;
        try
        {
            if (_matchingService != null) changed |= await _matchingService.UpdateMatchesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to update the matches after a quick sync.");
        }
        await SaveDatesAsync(startedAt, results, full: false, ct);

        var failed = results.Where(r => !r.Success).Select(r => r.ServiceName).ToList();
        _logger.Log(failed.Count > 0 ? LogLevel.Warning : changed ? LogLevel.Information : LogLevel.Debug,
            "Quick sync finished in {Duration}: {Result}", DateTime.UtcNow - startedAt,
            failed.Count > 0 ? $"{string.Join(", ", failed)} failed" : changed ? "found changes" : "nothing changed");
        return changed;
    }

    /// <summary>Data that was not read must not look new, and a full sync that missed an app has to be done again.</summary>
    private async Task SaveDatesAsync(DateTime startedAt, ServiceSyncResult[] results, bool full, CancellationToken ct)
    {
        if (_dbContextFactory == null) return;
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        if (await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, ct) is not { } config) return;
        var complete = results.All(r => r.Success || r.ServiceName == Files);
        // An app that is not set up doesn't fail either, so only the dates say whether one was read.
        if (!complete && !new[] { config.PlexLastSync, config.TautulliLastSync, config.SeerLastSync }.Any(date => date >= startedAt)
            && !await db.RadarrInstances.AnyAsync(i => i.LastSync >= startedAt, ct) && !await db.SonarrInstances.AnyAsync(i => i.LastSync >= startedAt, ct)
            && !await db.QbittorrentInstances.AnyAsync(i => i.LastSync >= startedAt, ct)) return;
        config.LastSyncAll = startedAt;
        if (full && complete) config.LastFullSync = startedAt;
        await db.SaveChangesAsync(ct);
    }

    private const string Files = "Files";

    private async Task<SyncResult> SyncAllCoreAsync(bool forceFullSync, IProgress<SyncProgress>? progress, bool scanFiles, CancellationToken ct)
    {
        _logger.LogInformation("Starting global synchronization...");

        var startedAt = DateTime.UtcNow;
        var totalSw = Stopwatch.StartNew();
        using var semaphore = new SemaphoreSlim(3, 3);

        var serviceJobs = new (string Name, Func<Task> Action)[]
        {
            ("Plex", () => _plexService.SyncPlexDataAsync(forceFullSync, progress, ct)),
            ("Radarr", () => _radarrService.SyncAllInstancesAsync(forceFullSync, progress, ct)),
            ("Sonarr", () => _sonarrService.SyncAllInstancesAsync(forceFullSync, progress, ct)),
            ("qBittorrent", () => _qbitService.SyncAllInstancesAsync(forceFullSync, progress, ct))
        };
        // They look up their titles in what Plex and Sonarr just gave.
        var lookupJobs = new (string Name, Func<Task> Action)[]
        {
            ("Tautulli", () => _tautulliService.SyncHistoryAsync(progress, ct)),
            ("Seer", () => _seerService.SyncRequestsAsync(progress, ct))
        };

        ServiceSyncResult[] results;
        try
        {
            // First, so the titles are matched with these files at the end. A failure doesn't stop the services.
            var scan = scanFiles && _fileScanner != null && _fileWatcher is not { IsCurrent: true }
                ? await RunServiceSyncAsync(Files, () => _fileScanner.ScanFromConfigAsync(progress, ct), semaphore, progress, ct) : null;
            Task<ServiceSyncResult[]> RunAsync((string Name, Func<Task> Action)[] jobs) =>
                Task.WhenAll(jobs.Select(job => RunServiceSyncAsync(job.Name, job.Action, semaphore, progress, ct)));
            results = [.. await RunAsync(serviceJobs), .. await RunAsync(lookupJobs)];
            if (scan != null) results = [scan, .. results];
            if (scan is { Success: true } && _goneFiles != null)
            {
                try
                {
                    // The scan checked what Plex listed before this sync. The disks are still awake.
                    await _goneFiles.CheckAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Could not check which files of Plex are gone from the disk");
                }
            }
        }
        finally
        {
            _matchStore?.MarkStale();
        }

        if (_storageVolumeService != null)
        {
            try
            {
                await _storageVolumeService.CaptureDailySnapshotsAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Failed to capture daily storage snapshots after sync.");
            }
        }

        if (_matchingService != null)
        {
            try
            {
                progress?.Report(new SyncProgress { Operation = "Updating matches..." });
                await _matchingService.RebuildMatchesAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Failed to rebuild materialized matches after sync.");
            }
        }

        await SaveDatesAsync(startedAt, results, full: true, ct);
        totalSw.Stop();

        var syncResult = new SyncResult
        {
            Services = results.ToList(),
            TotalDuration = totalSw.Elapsed
        };

        if (syncResult.AllSucceeded)
        {
            _logger.LogInformation("Global synchronization completed successfully in {Duration}.", syncResult.TotalDuration);
        }
        else
        {
            var failedNames = string.Join("; ", syncResult.FailedServices.Select(s => $"{s.ServiceName}: {s.ErrorMessage}"));
            _logger.LogWarning("Global synchronization completed with errors in {Duration}. Failed services: {FailedServices}", syncResult.TotalDuration, failedNames);
        }

        return syncResult;
    }

    private async Task<ServiceSyncResult> RunServiceSyncAsync(
        string serviceName,
        Func<Task> action,
        SemaphoreSlim semaphore,
        IProgress<SyncProgress>? progress,
        CancellationToken ct)
    {
        await semaphore.WaitAsync(ct);
        var sw = Stopwatch.StartNew();
        try
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new SyncProgress { Operation = $"Syncing {serviceName}...", Detail = "Starting..." });
            await action();
            sw.Stop();

            return new ServiceSyncResult
            {
                ServiceName = serviceName,
                Success = true,
                Duration = sw.Elapsed
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            // The services log their own failures, with the instance.
            if (serviceName == Files) _logger.LogError(ex, "File scan failed");
            return new ServiceSyncResult
            {
                ServiceName = serviceName,
                Success = false,
                ErrorMessage = Helpers.SyncFailure.Describe(ex, serviceName),
                Duration = sw.Elapsed
            };
        }
        finally
        {
            semaphore.Release();
        }
    }
}
