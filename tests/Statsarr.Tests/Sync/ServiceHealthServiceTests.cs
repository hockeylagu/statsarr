using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Sync;

public class ServiceHealthServiceTests
{
    [Fact]
    public async Task FailedSyncRetainsLastSuccess()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var previous = DateTime.UtcNow.AddHours(-2);

        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Add(new AppConfig
            {
                Id = 1,
                TautulliUrl = "example",
                TautulliApiKey = "key",
                TautulliLastSync = previous
            });
            await db.SaveChangesAsync();
        }

        var client = new Mock<ITautulliClient>();
        client.Setup(x => x.GetHistoryAsync("example", "key", 0, It.IsAny<int>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException());

        var tautulliService = new TautulliService(client.Object, factory, NullLogger<TautulliService>.Instance, new NoStore());
        await Assert.ThrowsAsync<IOException>(() => tautulliService.SyncHistoryAsync());

        var row = Assert.Single((await new ServiceHealthService(factory, new()).GetHealthSummaryAsync()).Items);
        Assert.Equal(SourceHealthState.Failed, row.State);
        Assert.Equal(previous, row.LastSuccessUtc);
        Assert.NotNull(row.LastAttemptUtc);
    }

    [Fact]
    public async Task GetHealthSummaryAsync_ClassifiesHealthyOverdueNeverSyncedDisconnectedAndStaleTautulli()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var now = DateTime.UtcNow;

        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Add(new AppConfig
            {
                Id = 1,
                PlexUrl = "http://plex",
                PlexToken = "token",
                PlexLastSync = now.AddMinutes(-10),
                TautulliUrl = "http://tautulli",
                TautulliApiKey = "key",
                TautulliLastSync = now.AddMinutes(-10),
                HistoryImported = false, // Missing initial import should mark Failed & pause recommendations
                SeerUrl = "http://seer", // Missing API key -> Disconnected
                SeerApiKey = ""
            });
            db.RadarrInstances.Add(new RadarrInstance
            {
                Id = 1,
                Name = "Movies",
                Url = "http://radarr",
                ApiKey = "k",
                LastSync = now.AddDays(-5) // Overdue
            });
            db.SonarrInstances.Add(new SonarrInstance
            {
                Id = 1,
                Name = "TV",
                Url = "http://sonarr",
                ApiKey = "k",
                LastSync = null // NeverSynced
            });
            await db.SaveChangesAsync();
        }

        var summary = await new ServiceHealthService(factory, new()).GetHealthSummaryAsync();

        Assert.Equal(SourceHealthState.Healthy, summary.Items.Single(i => i.Name == "Plex").State);
        Assert.Equal(SourceHealthState.Overdue, summary.Items.Single(i => i.Name == "Tautulli").State);
        Assert.Equal("History import required", summary.Items.Single(i => i.Name == "Tautulli").LastError);
        Assert.Equal(SourceHealthState.Disconnected, summary.Items.Single(i => i.Name == "Seer").State);
        Assert.Equal(SourceHealthState.Overdue, summary.Items.Single(i => i.Name == "Radarr (Movies)").State);
        Assert.Equal(SourceHealthState.NeverSynced, summary.Items.Single(i => i.Name == "Sonarr (TV)").State);

        Assert.True(summary.IsTautulliStale);
        Assert.NotNull(summary.TautulliWarning);
        Assert.Equal(1, summary.HealthyCount);
        Assert.Equal(5, summary.TotalConfiguredCount);
    }

    [Fact]
    public async Task GetHealthSummaryAsync_PlexConfiguredWithoutTautulli_FlagsTautulliStale()
    {
        using var factory = TestDbContextFactory.CreateInMemory();

        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Add(new AppConfig
            {
                Id = 1,
                PlexUrl = "http://plex",
                PlexToken = "token",
                PlexLastSync = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var summary = await new ServiceHealthService(factory, new()).GetHealthSummaryAsync();

        Assert.True(summary.IsTautulliStale);
        Assert.Contains("Viewing history unavailable", summary.TautulliWarning);
    }

    [Theory]
    [InlineData("0 6 * * TODAY", 6, SourceHealthState.Healthy)]
    [InlineData("0 6 * * TODAY", 9, SourceHealthState.Overdue)]
    [InlineData("0 6 * * *", 3, SourceHealthState.Overdue)]
    [InlineData("", 10, SourceHealthState.Healthy)]
    [InlineData("", 15, SourceHealthState.Overdue)]
    public async Task AScanIsCurrentUntilTheNextOneIsMissed(string schedule, int daysAgo, SourceHealthState expected)
    {
        // The weekly scan is due today, so that the result is the same on every day of the week.
        schedule = schedule.Replace("TODAY", ((int)DateTime.Now.DayOfWeek).ToString());
        using var factory = TestDbContextFactory.CreateInMemory();
        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Add(new AppConfig { Id = 1, RootScanFolder = "/data", ScanSchedule = schedule, FileScannerLastSync = DateTime.UtcNow.AddDays(-daysAgo) });
            await db.SaveChangesAsync();
        }

        Assert.Equal(expected, Assert.Single((await new ServiceHealthService(factory, new()).GetHealthSummaryAsync()).Items).State);
    }
}
