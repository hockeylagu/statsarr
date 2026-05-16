using Statsarr.Models;

namespace Statsarr.Services;

public class SynchronizationService : ISynchronizationService
{
    private readonly IPlexService _plexService;
    private readonly IRadarrService _radarrService;
    private readonly ISonarrService _sonarrService;
    private readonly IQbittorrentService _qbitService;
    private readonly ITautulliService _tautulliService;
    private readonly ISeerService _seerService;
    private readonly ILogger<SynchronizationService> _logger;

    public SynchronizationService(
        IPlexService plexService,
        IRadarrService radarrService,
        ISonarrService sonarrService,
        IQbittorrentService qbitService,
        ITautulliService tautulliService,
        ISeerService seerService,
        ILogger<SynchronizationService> logger)
    {
        _plexService = plexService;
        _radarrService = radarrService;
        _sonarrService = sonarrService;
        _qbitService = qbitService;
        _tautulliService = tautulliService;
        _seerService = seerService;
        _logger = logger;
    }

    public async Task SyncAllAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        _logger.LogInformation("Starting global synchronization...");

        // 1. Plex
        try {
            progress?.Report(new SyncProgress { Operation = "Syncing Plex...", Detail = "Starting..." });
            await _plexService.SyncPlexDataAsync(forceFullSync, progress, ct);
        } catch (Exception ex) { _logger.LogError(ex, "Error syncing Plex"); }

        // 2. Radarr
        try {
            progress?.Report(new SyncProgress { Operation = "Syncing Radarr...", Detail = "Starting..." });
            await _radarrService.SyncAllInstancesAsync(forceFullSync, progress, ct);
        } catch (Exception ex) { _logger.LogError(ex, "Error syncing Radarr"); }

        // 3. Sonarr
        try {
            progress?.Report(new SyncProgress { Operation = "Syncing Sonarr...", Detail = "Starting..." });
            await _sonarrService.SyncAllInstancesAsync(forceFullSync, progress, ct);
        } catch (Exception ex) { _logger.LogError(ex, "Error syncing Sonarr"); }

        // 4. qBittorrent
        try {
            progress?.Report(new SyncProgress { Operation = "Syncing qBittorrent...", Detail = "Starting..." });
            await _qbitService.SyncAllInstancesAsync(forceFullSync, progress, ct);
        } catch (Exception ex) { _logger.LogError(ex, "Error syncing qBittorrent"); }

        // 5. Tautulli
        try {
            progress?.Report(new SyncProgress { Operation = "Syncing Tautulli...", Detail = "Starting..." });
            await _tautulliService.SyncHistoryAsync(forceFullSync, progress, ct);
        } catch (Exception ex) { _logger.LogError(ex, "Error syncing Tautulli"); }

        // 6. Seer
        try {
            progress?.Report(new SyncProgress { Operation = "Syncing Seer...", Detail = "Starting..." });
            await _seerService.SyncRequestsAsync(forceFullSync, progress, ct);
        } catch (Exception ex) { _logger.LogError(ex, "Error syncing Seer"); }

        _logger.LogInformation("Global synchronization completed.");
        progress?.Report(new SyncProgress { Operation = "Sync Complete", Detail = "All services updated." });
    }
}
