using Statsarr.Helpers;

namespace Statsarr.Services;

/// <summary>
/// Scans the files and syncs every service at the times set in the settings. A scan can wait up to a day for another app
/// that reads the disks: see <see cref="ScanTiming"/>.
/// </summary>
public sealed class ScheduledSyncWorker(IServiceScopeFactory scopes, ILogger<ScheduledSyncWorker> logger) : BackgroundService
{
    private DateTime? _scanAt;
    private bool _started;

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
        bool sync = Due(config.SyncSchedule), hasRoot = !string.IsNullOrWhiteSpace(config.RootScanFolder);

        // One that waited when Statsarr was restarted is still due.
        var scanAfter = !_started && config.FileScannerLastSync is { } last && last < afterUtc ? new[] { last, afterUtc.AddDays(-1) }.Max() : afterUtc;
        _started = true;
        if (_scanAt == null && hasRoot && SyncSchedule.Next(config.ScanSchedule, DateTime.SpecifyKind(scanAfter, DateTimeKind.Utc)) is { } scanDue && scanDue <= nowUtc)
        {
            _scanAt = scope.ServiceProvider.GetService<ScanTiming>() is { } timing ? await timing.AfterAsync(scanDue, ct: ct) : scanDue;
            if (_scanAt > nowUtc) logger.LogInformation("The scheduled file scan waits until {Time:u}, when another app reads the disks", _scanAt);
        }
        // Turned off, or someone scanned while it waited.
        if (!hasRoot || string.IsNullOrWhiteSpace(config.ScanSchedule) || _scanAt > nowUtc && config.FileScannerLastSync > nowUtc.AddMinutes(-2)) _scanAt = null;
        bool scan = _scanAt <= nowUtc;
        if (scan) _scanAt = null;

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
