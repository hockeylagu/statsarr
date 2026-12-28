using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Statsarr.Data;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Data;

public class AppConfigServiceTests
{
    [Fact]
    public async Task UpdateConfigAsync_PreservesBackgroundSyncTimestampsWhenSavingSettingsForm()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var service = new AppConfigService(factory, NullLogger<AppConfigService>.Instance);

        var syncedAt = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Add(new AppConfig
            {
                Id = 1,
                PlexUrl = "http://plex:32400",
                PlexToken = "old-token",
                PlexLastSync = syncedAt,
                TautulliUrl = "http://tautulli:8181",
                TautulliApiKey = "old-key",
                TautulliLastSync = syncedAt,
                HistoryImported = true,
                SeerUrl = "http://seer:5055",
                SeerLastSync = syncedAt
            });
            await db.SaveChangesAsync();
        }

        // Simulate a stale form opened before sync finished (null LastSync / HistoryImported = false)
        await service.UpdateConfigAsync(new AppConfig
        {
            Id = 1,
            PlexUrl = "http://plex:32400",
            PlexToken = "new-token",
            PlexLastSync = null,
            TautulliUrl = "http://tautulli:8181",
            TautulliApiKey = "new-key",
            TautulliLastSync = null,
            HistoryImported = false,
            SeerUrl = "http://seer:5055",
            SeerLastSync = null
        });

        using var verifyDb = factory.CreateDbContext();
        var stored = await verifyDb.AppConfigs.SingleAsync();
        Assert.Equal("new-token", stored.PlexToken);
        Assert.Equal("new-key", stored.TautulliApiKey);
        Assert.Equal(syncedAt, stored.PlexLastSync);
        Assert.Equal(syncedAt, stored.TautulliLastSync);
        Assert.Equal(syncedAt, stored.SeerLastSync);
        Assert.True(stored.HistoryImported);
    }

    [Fact]
    public async Task UpdateConfigAsync_ResetsSyncStateWhenServiceUrlsChange()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var service = new AppConfigService(factory, NullLogger<AppConfigService>.Instance);

        var syncedAt = DateTime.UtcNow.AddHours(-1);
        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Add(new AppConfig
            {
                Id = 1,
                PlexUrl = "http://plex-old:32400",
                PlexLastSync = syncedAt,
                TautulliUrl = "http://tautulli-old:8181",
                TautulliLastSync = syncedAt,
                HistoryImported = true,
                SeerUrl = "http://seer-old:5055",
                SeerLastSync = syncedAt
            });
            await db.SaveChangesAsync();
        }

        await service.UpdateConfigAsync(new AppConfig
        {
            Id = 1,
            PlexUrl = "http://plex-new:32400",
            TautulliUrl = "http://tautulli-new:8181",
            SeerUrl = "http://seer-new:5055"
        });

        using var verifyDb = factory.CreateDbContext();
        var stored = await verifyDb.AppConfigs.SingleAsync();
        Assert.Null(stored.PlexLastSync);
        Assert.Null(stored.TautulliLastSync);
        Assert.False(stored.HistoryImported);
        Assert.Null(stored.SeerLastSync);
    }

    [Fact]
    public async Task TheLogNamesTheChangedSettingsButNeverAKeyOrAddress()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var log = new LogLines<AppConfigService>();
        var service = new AppConfigService(factory, log);
        await service.GetConfigAsync();
        log.Clear();

        var form = await service.GetConfigAsync();
        await service.UpdateConfigAsync(form);
        Assert.Empty(log);

        (form.PlexUrl, form.PlexToken, form.TautulliApiKey, form.SeerApiKey, form.SyncSchedule) = ("http://private", "secret1", "secret2", "secret3", null);
        form.RootScanFolder = "/data";
        await service.UpdateConfigAsync(form);

        var line = Assert.Single(log);
        foreach (var part in new[] { "plex URL", "plex token", "tautulli API key", "seer API key", "root scan folder none → /data", "→ none" }) Assert.Contains(part, line);
        Assert.DoesNotContain("secret", line);
        Assert.DoesNotContain("private", line);
    }
}
