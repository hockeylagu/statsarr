using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Sync;

public class QuickSyncTests : IDisposable
{
    private readonly TestDbContextFactory _factory = TestDbContextFactory.CreateSqlite();
    private AppDbContext Db() => _factory.CreateDbContext();
    public void Dispose() => _factory.Dispose();

    private async Task<bool> ChangesAsync(Func<Task> work)
    {
        using var quick = QuickSync.Start();
        await work();
        return quick.Changed;
    }

    [Fact]
    public async Task Plex_ReadsOnlyTheLibraryThatChanged()
    {
        using (var db = Db())
        {
            var config = db.AppConfigs.Single();
            (config.PlexUrl, config.PlexToken, config.PlexLastSync) = ("http://plex", "token", DateTime.UtcNow);
            db.SaveChanges();
        }
        var client = new Mock<IPlexClient>();
        var store = new Mock<IMatchStore>();
        var keys = new Dictionary<string, string?> { ["1"] = "a", ["2"] = "b" };
        client.Setup(c => c.GetLibrariesAsync(It.IsAny<PlexServer>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => [new() { Id = "1", Title = "Movies", Type = "movie" }, new() { Id = "2", Title = "TV", Type = "show" }]);
        client.Setup(c => c.GetContentKeyAsync(It.IsAny<PlexServer>(), It.IsAny<PlexLibrary>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((PlexServer _, PlexLibrary l, CancellationToken _) => keys[l.Id]);
        client.Setup(c => c.GetMoviesAsync(It.IsAny<PlexServer>(), "1", It.IsAny<CancellationToken>())).ReturnsAsync([new() { PlexKey = "m", Title = "Movie" }]);
        client.Setup(c => c.GetShowsAsync(It.IsAny<PlexServer>(), "2", It.IsAny<CancellationToken>())).ReturnsAsync([new() { PlexKey = "s", Title = "Show" }]);
        client.Setup(c => c.GetEpisodesAsync(It.IsAny<PlexServer>(), "2", It.IsAny<CancellationToken>())).ReturnsAsync([new() { PlexKey = "e", ShowPlexKey = "s" }]);
        var service = new PlexService(client.Object, _factory, NullLogger<PlexService>.Instance, store.Object);
        void Read(int movies, int episodes)
        {
            client.Verify(c => c.GetMoviesAsync(It.IsAny<PlexServer>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(movies));
            client.Verify(c => c.GetEpisodesAsync(It.IsAny<PlexServer>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(episodes));
        }

        await service.SyncPlexDataAsync();
        Read(1, 1);
        store.Verify(s => s.MarkStale(), Times.Once);

        Assert.False(await ChangesAsync(() => service.RefreshAsync()));
        Read(1, 1);
        store.Verify(s => s.MarkStale(), Times.Once);

        keys["2"] = "c";
        Assert.True(await ChangesAsync(() => service.RefreshAsync()));
        Read(1, 2);
        store.Verify(s => s.MarkStale(), Times.Exactly(2));

        // Without an answer it can't tell, and a full sync always reads everything.
        keys["1"] = null;
        await service.RefreshAsync();
        Read(2, 2);
        await service.SyncPlexDataAsync();
        Read(3, 3);
        using var check = Db();
        Assert.Equal(("m", "e"), (check.PlexMovieRecords.Single().PlexKey, check.PlexEpisodeRecords.Single().PlexKey));
    }

    [Fact]
    public async Task Sonarr_ReadsOnlyTheShowsThatChanged()
    {
        using (var db = Db())
        {
            db.SonarrInstances.Add(new SonarrInstance { Id = 1, Name = "TV", Url = "http://s", ApiKey = "k" });
            db.SaveChanges();
        }
        var client = new Mock<ISonarrClient>();
        var read = new List<int>();
        var sizes = new Dictionary<int, long> { [1] = 10, [2] = 20, [3] = 30 };
        List<SonarrHistoryResource> history = [];
        client.Setup(c => c.GetSeriesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => [.. sizes.Select(s =>
            new SonarrSeriesResource { Id = s.Key, TvdbId = s.Key, Title = $"Show {s.Key}", Seasons = [new() { SeasonNumber = 1, Statistics = new() { EpisodeFileCount = 1, SizeOnDisk = s.Value } }] })]);
        client.Setup(c => c.GetEpisodesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string _, int id, CancellationToken _) => { lock (read) read.Add(id); return [new() { Id = id * 10, SeriesId = id, SeasonNumber = 1, EpisodeNumber = 1 }]; });
        client.Setup(c => c.GetHistorySinceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => history);
        client.SetupSequence(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SonarrHistoryResponse { TotalRecords = 1, Records = [new() { Id = 1, SeriesId = 2, EpisodeId = 20, EventType = "grabbed", DownloadId = "d" }] });
        var service = new SonarrService(client.Object, _factory, NullLogger<SonarrService>.Instance);
        async Task<List<int>> RefreshAsync(bool changes)
        {
            read.Clear();
            Assert.Equal(changes, await ChangesAsync(() => service.RefreshAllInstancesAsync()));
            return [.. read.Order()];
        }

        // The first one reads everything.
        Assert.Equal([1, 2, 3], await RefreshAsync(true));
        Assert.Empty(await RefreshAsync(false));
        sizes[2] = 25;
        Assert.Equal([2], await RefreshAsync(false));
        // A file that was only renamed is in the history.
        history = [new() { Id = 5, SeriesId = 3, EpisodeId = 30, EventType = "episodeFileRenamed", Date = DateTime.UtcNow }];
        Assert.Equal([3], await RefreshAsync(true));
        history = [];
        sizes.Remove(1);
        Assert.Empty(await RefreshAsync(true));
        using var db2 = Db();
        Assert.Equal([2, 3], db2.SonarrEpisodeRecords.Select(e => e.SeriesId).Order());
    }

    [Theory]
    // The newest plays reach a stored one, so they are enough.
    [InlineData(100, 1)]
    // More new plays than one answer has, or Tautulli was reset.
    [InlineData(-1, 2)]
    public async Task Tautulli_ReadsOnlyTheNewestPlays(int storedMinutesAgo, int calls)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using (var db = Db())
        {
            var config = db.AppConfigs.Single();
            (config.TautulliUrl, config.TautulliApiKey, config.HistoryImported, config.TautulliLastSync) = ("http://t", "k", true, DateTime.UtcNow);
            var at = storedMinutesAgo < 0 ? DateTime.UtcNow.AddDays(-9) : DateTimeOffset.FromUnixTimeSeconds(now - storedMinutesAgo * 60).UtcDateTime;
            db.TautulliHistoryRecords.AddRange(new() { DisplayName = "x", TautulliRowId = 1, PlexKey = "1", MediaType = "movie", User = "a", WatchedAt = at.AddDays(-1) },
                new() { DisplayName = "x", TautulliRowId = 2, PlexKey = "2", MediaType = "movie", User = "a", WatchedAt = at });
            db.SaveChanges();
        }
        TautulliHistoryEntry Play(long id, int minutesAgo) => new() { RowId = id, RatingKey = (int)id, Date = now - minutesAgo * 60, MediaType = "movie", User = "a" };
        var client = new Mock<ITautulliClient>();
        client.Setup(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TautulliHistoryData { Data = [Play(3, 5), Play(2, 100)], RecordsFiltered = 3 });
        var service = new TautulliService(client.Object, _factory, NullLogger<TautulliService>.Instance);

        Assert.True(await ChangesAsync(() => service.RefreshAsync()));

        client.Verify(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>()), Times.Exactly(calls));
        using var check = Db();
        // Older plays stay.
        Assert.Equal([1, 2, 3], check.TautulliHistoryRecords.Select(p => p.TautulliRowId).Order());
        Assert.False(await ChangesAsync(() => service.RefreshAsync()));
    }

    [Fact]
    public async Task ATorrentThatOnlySharesMoreChangesNoMatches()
    {
        using (var db = Db())
        {
            db.QbittorrentInstances.Add(new QbittorrentInstance { Id = 1, Name = "main", Url = "http://q" });
            db.TorrentRecords.Add(new TorrentRecord { Id = 1, Hash = "h", QbittorrentInstanceId = 1, State = "stalledUP", CompletionOn = 5, LastUpdated = DateTime.UnixEpoch });
            db.SaveChanges();
        }
        Task<bool> Save(Action<TorrentRecord> change) => ChangesAsync(async () =>
        {
            using var db = Db();
            change(await db.TorrentRecords.SingleAsync());
            await db.SaveChangesAsync();
        });
        TorrentRecord Stored() { using var db = Db(); return db.TorrentRecords.Single(); }

        Assert.False(await Save(t => t.LastUpdated = DateTime.UtcNow));
        Assert.Equal(DateTime.UnixEpoch, Stored().LastUpdated);
        Assert.False(await Save(t => (t.State, t.Ratio, t.Uploaded) = ("uploading", 2, 9)));
        Assert.Equal(("uploading", 2d), (Stored().State, Stored().Ratio));
        Assert.True(await Save(t => t.State = "stoppedUP"));
        Assert.True(await Save(t => t.Tags = "lts"));
        Assert.Null(QuickSync.Current);
    }

    [Theory]
    [InlineData(1, 1, "")]
    [InlineData(10, 10, "quick")]
    [InlineData(10, 40 * 60, "full")]
    [InlineData(null, null, "full")]
    public async Task OldDataIsRefreshedOnce(int? syncedMinutesAgo, int? fullMinutesAgo, string expected)
    {
        DateTime? Ago(int? minutes) => minutes is { } m ? DateTime.UtcNow.AddMinutes(-m) : null;
        var calls = new List<string>();
        var config = new Mock<IAppConfigService>();
        config.Setup(c => c.GetConfigAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new AppConfig { LastSyncAll = Ago(syncedMinutesAgo), LastFullSync = Ago(fullMinutesAgo) });
        var health = new Mock<IServiceHealthService>();
        health.Setup(h => h.GetHealthSummaryAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ServiceHealthSummary([new("Plex", "plex", SourceHealthState.Healthy, null, null, null)], 1, 1, false, null));
        var sync = new Mock<ISynchronizationService>();
        sync.Setup(s => s.RefreshAsync(It.IsAny<CancellationToken>())).Returns(async () => { calls.Add("quick"); await Task.Delay(50); return true; });
        sync.Setup(s => s.SyncAllAsync(false, null, false, It.IsAny<CancellationToken>())).ReturnsAsync(() => { calls.Add("full"); return new SyncResult(); });
        var services = new ServiceCollection().AddSingleton(config.Object).AddSingleton(health.Object).AddSingleton(sync.Object).BuildServiceProvider();
        var live = new LiveData(services.GetRequiredService<IServiceScopeFactory>(), new SyncMonitor(NullLogger<SyncMonitor>.Instance), NullLogger<LiveData>.Instance);

        // Two pages at once share it, and one that failed to save its date isn't repeated right away.
        var both = await Task.WhenAll(live.RefreshIfOldAsync(), live.RefreshIfOldAsync());
        await live.RefreshIfOldAsync();

        Assert.Equal(expected == "" ? [] : [expected], calls);
        Assert.Equal(expected == "quick", both.All(changed => changed));
    }

    [Fact]
    public async Task QuickSyncsAreNotShownAsRunning()
    {
        var monitor = new SyncMonitor(NullLogger<SyncMonitor>.Instance);
        var matching = new Mock<IMediaMatchingService>();
        var runs = new List<(bool Running, bool Background, bool Changes)>();
        monitor.RunsChanged += r => runs.Add((monitor.IsRunning, r.IsBackground, r.HasChanges));
        var plex = new Mock<IPlexService>();
        plex.Setup(p => p.RefreshAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("offline"));
        plex.Setup(p => p.SyncPlexDataAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("offline"));
        var sonarr = new Mock<ISonarrService>();
        var service = new SynchronizationService(plex.Object, Mock.Of<IRadarrService>(), sonarr.Object, Mock.Of<IQbittorrentService>(), Mock.Of<ITautulliService>(),
            Mock.Of<ISeerService>(), NullLogger<SynchronizationService>.Instance, matchingService: matching.Object, monitor: monitor, dbContextFactory: _factory);

        Assert.False(await service.RefreshAsync());

        Assert.Equal([(false, true, true), (false, true, false)], runs);
        // One app that is offline doesn't stop the others.
        sonarr.Verify(s => s.RefreshAllInstancesAsync(It.IsAny<CancellationToken>()), Times.Once);
        plex.Verify(p => p.SyncPlexDataAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task OnlyWhatWasReadCountsAsSynced()
    {
        var plex = new Mock<IPlexService>();
        plex.Setup(p => p.RefreshAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("offline"));
        plex.Setup(p => p.SyncPlexDataAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("offline"));
        var seer = new Mock<ISeerService>();
        // The others are not set up, so they do nothing and don't fail.
        var service = new SynchronizationService(plex.Object, Mock.Of<IRadarrService>(), Mock.Of<ISonarrService>(), Mock.Of<IQbittorrentService>(), Mock.Of<ITautulliService>(),
            seer.Object, NullLogger<SynchronizationService>.Instance, dbContextFactory: _factory);
        (bool Any, bool Full) Synced() { using var db = Db(); var c = db.AppConfigs.Single(); return (c.LastSyncAll != null, c.LastFullSync != null); }

        await service.RefreshAsync();
        await service.SyncAllAsync();
        Assert.Equal((false, false), Synced());

        seer.Setup(s => s.SyncRequestsAsync(It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>())).Returns(async () =>
        {
            using var db = Db();
            db.AppConfigs.Single().SeerLastSync = DateTime.UtcNow;
            await db.SaveChangesAsync();
        });
        await service.SyncAllAsync();
        Assert.Equal((true, false), Synced());

        plex.Setup(p => p.SyncPlexDataAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        await service.SyncAllAsync();
        Assert.Equal((true, true), Synced());
    }
}
