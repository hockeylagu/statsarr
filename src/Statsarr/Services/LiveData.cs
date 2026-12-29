using Microsoft.EntityFrameworkCore;
using Statsarr.Data;

namespace Statsarr.Services;

/// <summary>Syncs when someone looks at Statsarr and the data is old. With no page open, only the schedule does.</summary>
public sealed class LiveData(IServiceScopeFactory scopes, SyncMonitor monitor, ILogger<LiveData> logger)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);
    /// <summary>Only a full sync finds everything. Longer than a day, so that a daily schedule keeps doing it.</summary>
    public static readonly TimeSpan FullAge = TimeSpan.FromHours(36);

    /// <summary>A full sync that failed is tried again after this, with quick ones in between.</summary>
    private static readonly TimeSpan FullRetryAge = TimeSpan.FromHours(1);

    private readonly Lock _lock = new();
    private Task<bool>? _refresh;
    private DateTime _triedAt, _fullTriedAt;

    public async Task<DateTime?> GetSyncedAtAsync()
    {
        await using var scope = scopes.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IAppConfigService>().GetConfigAsync()).LastSyncAll;
    }

    /// <summary>
    /// Waits for the quick sync that runs now, or starts one when the data is old.
    /// Returns whether one changed something. Pages follow any other sync through <see cref="SyncMonitor"/>.
    /// </summary>
    public Task<bool> RefreshIfOldAsync()
    {
        lock (_lock)
        {
            if (_refresh is { IsCompleted: false }) return _refresh;
            // Not tied to the page that asked, so that it finishes when the page closes.
            return _refresh = Task.Run(RefreshAsync);
        }
    }

    private async Task<bool> RefreshAsync()
    {
        try
        {
            if (monitor.IsRunning || DateTime.UtcNow - _triedAt < MaxAge) return false;
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var config = await services.GetRequiredService<IAppConfigService>().GetConfigAsync();
            var now = DateTime.UtcNow;
            if (now - config.LastSyncAll < MaxAge) return false;
            var sources = await services.GetRequiredService<IServiceHealthService>().GetHealthSummaryAsync();
            if (!sources.Items.Any(i => i.Name != "Files" && i.State != SourceHealthState.Disconnected)) return false;

            _triedAt = now;
            var sync = services.GetRequiredService<ISynchronizationService>();
            if (now - config.LastFullSync < FullAge || now - _fullTriedAt < FullRetryAge) return await sync.RefreshAsync();
            _fullTriedAt = now;
            await sync.SyncAllAsync();
            return false;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not refresh the data");
            return false;
        }
    }
}
