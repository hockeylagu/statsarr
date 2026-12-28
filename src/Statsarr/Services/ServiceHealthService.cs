using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public class ServiceHealthService : IServiceHealthService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly DeletionRuleOptions _options;

    public ServiceHealthService(IDbContextFactory<AppDbContext> dbContextFactory, DeletionRuleOptions? options = null)
    {
        _dbContextFactory = dbContextFactory;
        _options = options ?? new DeletionRuleOptions();
    }

    public async Task<ServiceHealthSummary> GetHealthSummaryAsync(CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var config = await db.AppConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == 1, ct);
        var radarrInstances = await db.RadarrInstances.AsNoTracking().ToListAsync(ct);
        var sonarrInstances = await db.SonarrInstances.AsNoTracking().ToListAsync(ct);
        var qbitInstances = await db.QbittorrentInstances.AsNoTracking().ToListAsync(ct);

        var now = DateTime.UtcNow;
        var items = new List<ServiceHealthItem>();

        if (config != null)
        {
            if (!string.IsNullOrWhiteSpace(config.PlexUrl) && !string.IsNullOrWhiteSpace(config.PlexToken))
            {
                items.Add(BuildItem("Plex", "plex", config.PlexLastSync, config.PlexLastAttempt, config.PlexLastError, now));
            }
            else if (!string.IsNullOrWhiteSpace(config.PlexUrl) || config.PlexLastSync.HasValue)
                items.Add(new("Plex", "plex", SourceHealthState.Disconnected, config.PlexLastSync, config.PlexLastAttempt, null));
            if (!string.IsNullOrWhiteSpace(config.TautulliUrl) && !string.IsNullOrWhiteSpace(config.TautulliApiKey))
            {
                var tautulliItem = BuildItem("Tautulli", "tautulli", config.TautulliLastSync, config.TautulliLastAttempt, config.TautulliLastError, now);
                if (!config.HistoryImported && tautulliItem.State == SourceHealthState.Healthy)
                {
                    tautulliItem = tautulliItem with { State = SourceHealthState.Overdue, LastError = "History import required" };
                }
                else if (!config.HistoryImported && string.IsNullOrWhiteSpace(tautulliItem.LastError))
                {
                    tautulliItem = tautulliItem with { LastError = "History import required" };
                }
                items.Add(tautulliItem);
            }
            else if (!string.IsNullOrWhiteSpace(config.TautulliUrl) || config.TautulliLastSync.HasValue)
                items.Add(new("Tautulli", "tautulli", SourceHealthState.Disconnected, config.TautulliLastSync, config.TautulliLastAttempt, null));
            if (!string.IsNullOrWhiteSpace(config.SeerUrl) && !string.IsNullOrWhiteSpace(config.SeerApiKey))
            {
                items.Add(BuildItem("Seer", "seer", config.SeerLastSync, config.SeerLastAttempt, config.SeerLastError, now));
            }
            else if (!string.IsNullOrWhiteSpace(config.SeerUrl) || config.SeerLastSync.HasValue)
                items.Add(new("Seer", "seer", SourceHealthState.Disconnected, config.SeerLastSync, config.SeerLastAttempt, null));
        }

        if (!string.IsNullOrWhiteSpace(config?.RootScanFolder))
            items.Add(BuildItem("Files", "general", config.FileScannerLastSync, null, null, now, ScanHours(config)));

        foreach (var r in radarrInstances)
            items.Add(BuildItem($"Radarr ({r.Name})", "radarr", r.LastSync, r.LastSyncAttempt, r.LastSyncError, now));
        foreach (var s in sonarrInstances)
            items.Add(BuildItem($"Sonarr ({s.Name})", "sonarr", s.LastSync, s.LastSyncAttempt, s.LastSyncError, now));
        foreach (var q in qbitInstances)
            items.Add(BuildItem($"qBittorrent ({q.Name})", "qbittorrent", q.LastSync, q.LastSyncAttempt, q.LastSyncError, now));

        int healthyCount = items.Count(i => i.State == SourceHealthState.Healthy);
        var tautulli = items.FirstOrDefault(i => i.Name == "Tautulli");
        bool isTautulliStale = tautulli?.State != SourceHealthState.Healthy && (tautulli != null || items.Any(i => i.Name == "Plex"));
        string? tautulliWarning = isTautulliStale
            ? tautulli == null ? "Viewing history unavailable. Watch-based recommendations are paused." : (tautulli.LastSuccessUtc.HasValue
                ? $"Tautulli last synced {tautulli.LastSuccessUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm}. Watch-based cleanup recommendations are paused."
                : "Tautulli has never synced. Watch-based cleanup recommendations are paused.")
            : null;

        return new ServiceHealthSummary(items, healthyCount, items.Count, isTautulliStale, tautulliWarning);
    }

    /// <summary>A scan stays current until a day after the next one on the schedule, or for two weeks without a schedule.</summary>
    private double? ScanHours(AppConfig config)
    {
        if (_options.FreshnessHours.ContainsKey("Files") || config.FileScannerLastSync is not { } last) return null;
        last = DateTime.SpecifyKind(last, DateTimeKind.Utc);
        return Helpers.SyncSchedule.Next(config.ScanSchedule, last) is { } next ? (next - last).TotalHours + 24 : 14 * 24;
    }

    private ServiceHealthItem BuildItem(
        string name,
        string tab,
        DateTime? lastSuccess,
        DateTime? lastAttempt,
        string? lastError,
        DateTime now,
        double? maxHours = null)
    {
        SourceHealthState state;
        if (!string.IsNullOrWhiteSpace(lastError))
        {
            state = SourceHealthState.Failed;
        }
        else if (!lastSuccess.HasValue)
        {
            state = SourceHealthState.NeverSynced;
        }
        else if ((now - lastSuccess.Value).TotalHours > (maxHours ?? _options.Hours(name)))
        {
            state = SourceHealthState.Overdue;
        }
        else
        {
            state = SourceHealthState.Healthy;
        }

        return new ServiceHealthItem(name, tab, state, lastSuccess, lastAttempt, lastError);
    }
}
