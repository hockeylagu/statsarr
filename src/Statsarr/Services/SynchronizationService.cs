using System.Diagnostics;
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
        IFileScannerService? fileScanner = null)
    {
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
    }

    public async Task<SyncResult> SyncAllAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, bool scanFiles = false, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await SyncLock.WaitAsync(ct);
        try { return await SyncAllCoreAsync(forceFullSync, progress, scanFiles, ct); }
        finally { SyncLock.Release(); }
    }

    private async Task<SyncResult> SyncAllCoreAsync(bool forceFullSync, IProgress<SyncProgress>? progress, bool scanFiles, CancellationToken ct)
    {
        _logger.LogInformation("Starting global synchronization...");

        var totalSw = Stopwatch.StartNew();
        using var semaphore = new SemaphoreSlim(3, 3);

        var serviceJobs = new (string Name, Func<Task> Action)[]
        {
            ("Plex", () => _plexService.SyncPlexDataAsync(forceFullSync, progress, ct)),
            ("Radarr", () => _radarrService.SyncAllInstancesAsync(forceFullSync, progress, ct)),
            ("Sonarr", () => _sonarrService.SyncAllInstancesAsync(forceFullSync, progress, ct)),
            ("qBittorrent", () => _qbitService.SyncAllInstancesAsync(forceFullSync, progress, ct)),
            ("Tautulli", () => _tautulliService.SyncHistoryAsync(progress, ct)),
            ("Seer", () => _seerService.SyncRequestsAsync(progress, ct))
        };

        ServiceSyncResult[] results;
        try
        {
            // First, so the titles are matched with these files at the end. A failure doesn't stop the services.
            var scan = scanFiles && _fileScanner != null
                ? await RunServiceSyncAsync("Files", () => _fileScanner.ScanFromConfigAsync(progress, ct), semaphore, progress, ct) : null;
            var tasks = serviceJobs.Select(job => RunServiceSyncAsync(job.Name, job.Action, semaphore, progress, ct)).ToArray();
            results = await Task.WhenAll(tasks);
            if (scan != null) results = [scan, .. results];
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

        totalSw.Stop();

        var syncResult = new SyncResult
        {
            Services = results.ToList(),
            TotalDuration = totalSw.Elapsed
        };

        if (syncResult.AllSucceeded)
        {
            _logger.LogInformation("Global synchronization completed successfully in {Duration}.", syncResult.TotalDuration);
            progress?.Report(new SyncProgress
            {
                Operation = "Sync Complete",
                Detail = "All services updated.",
                IsCompleted = true,
                IsFailed = false
            });
        }
        else
        {
            var failedNames = string.Join(", ", syncResult.FailedServices.Select(s => s.ServiceName));
            _logger.LogWarning("Global synchronization completed with errors in {Duration}. Failed services: {FailedServices}", syncResult.TotalDuration, failedNames);
            progress?.Report(new SyncProgress
            {
                Operation = "Sync Completed with Errors",
                Detail = $"Failed services: {failedNames}",
                IsCompleted = false,
                IsFailed = true
            });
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
            _logger.LogError(ex, "Error syncing {ServiceName}", serviceName);
            return new ServiceSyncResult
            {
                ServiceName = serviceName,
                Success = false,
                ErrorMessage = ex.Message,
                Duration = sw.Elapsed
            };
        }
        finally
        {
            semaphore.Release();
        }
    }
}
