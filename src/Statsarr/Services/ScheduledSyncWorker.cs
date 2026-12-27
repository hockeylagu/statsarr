using Statsarr.Helpers;

namespace Statsarr.Services;

/// <summary>Scans the files and syncs every service at the times set in the settings.</summary>
public sealed class ScheduledSyncWorker(IServiceScopeFactory scopes, ILogger<ScheduledSyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Looking every minute picks up a changed schedule, and runs once after the computer slept through one.
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        var checkedAt = DateTime.UtcNow;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await RunIfDueAsync(checkedAt, DateTime.UtcNow, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Scheduled sync failed");
            }
            // Runs that came due while one was busy are skipped.
            checkedAt = DateTime.UtcNow;
        }
    }

    public async Task<bool> RunIfDueAsync(DateTime afterUtc, DateTime nowUtc, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var config = await scope.ServiceProvider.GetRequiredService<IAppConfigService>().GetConfigAsync(ct);
        bool Due(string? schedule) => SyncSchedule.Next(schedule, afterUtc) is { } due && due <= nowUtc;
        bool scan = Due(config.ScanSchedule) && !string.IsNullOrWhiteSpace(config.RootScanFolder), sync = Due(config.SyncSchedule);

        if (scan)
        {
            try
            {
                logger.LogInformation("Scheduled file scan started");
                // Before the sync, which matches the titles with these files when it ends.
                await scope.ServiceProvider.GetRequiredService<IFileScannerService>().ScanFromConfigAsync(cancellationToken: ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Scheduled file scan failed");
            }
        }
        if (sync)
        {
            logger.LogInformation("Scheduled sync started");
            await scope.ServiceProvider.GetRequiredService<ISynchronizationService>().SyncAllAsync(ct: ct);
        }
        return scan || sync;
    }
}
