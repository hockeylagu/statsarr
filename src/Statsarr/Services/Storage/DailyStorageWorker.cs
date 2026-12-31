namespace Statsarr.Services;

// Synced and manually refreshed readings share the same per-volume UTC day.
public sealed class DailyStorageWorker(IServiceScopeFactory scopes, ILogger<DailyStorageWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IStorageVolumeService>()
                    .CaptureDailySnapshotsAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Daily capacity snapshot unavailable");
            }
            var now = DateTime.UtcNow;
            await Task.Delay(now.Date.AddDays(1) - now, stoppingToken);
        }
    }
}
