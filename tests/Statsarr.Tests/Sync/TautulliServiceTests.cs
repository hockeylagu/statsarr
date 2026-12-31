using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Sync;

public class TautulliServiceTests
{
    private const long Start = 1700000000;
    private static readonly DateTime StartedAt = DateTimeOffset.FromUnixTimeSeconds(Start).UtcDateTime;

    private static TautulliHistoryEntry Play(long id, int key = 1, string type = "movie") => new()
    {
        RowId = id, RatingKey = key, Date = Start, MediaType = type, User = "alice", UserId = 5, Duration = 600, PercentComplete = 90
    };

    private static async Task<(TautulliService Service, Mock<ITautulliClient> Client)> SetUpAsync(
        TestDbContextFactory factory, IEnumerable<object> stored, List<TautulliHistoryEntry> plays, int? total = null)
    {
        using var db = factory.CreateDbContext();
        db.AppConfigs.Add(new AppConfig { Id = 1, TautulliUrl = "http://t", TautulliApiKey = "key", HistoryImported = true, TautulliLastSync = DateTime.UtcNow });
        db.AddRange(stored);
        await db.SaveChangesAsync();

        var client = new Mock<ITautulliClient>();
        client.Setup(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TautulliHistoryData { Data = plays, RecordsFiltered = total ?? plays.Count });
        return (new TautulliService(client.Object, factory, NullLogger<TautulliService>.Instance, new NoStore()), client);
    }

    private static TautulliHistoryRecord Stored(long id, string key = "1") =>
        new() { TautulliRowId = id, PlexKey = key, WatchedAt = StartedAt, MediaType = "movie", User = "alice" };

    private static async Task<List<TautulliHistoryRecord>> RowsAsync(TestDbContextFactory factory)
    {
        using var db = factory.CreateDbContext();
        return await db.TautulliHistoryRecords.OrderBy(r => r.TautulliRowId).ToListAsync();
    }

    [Fact]
    public async Task FollowsCorrectedPlexIdsAndDeletedPlays()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var (service, _) = await SetUpAsync(factory, [Stored(1), Stored(2)], [Play(1, key: 77)]);

        await service.SyncHistoryAsync();

        var row = Assert.Single(await RowsAsync(factory));
        Assert.Equal("77", row.PlexKey);
        Assert.Equal(90, row.PercentComplete);
    }

    [Fact]
    public async Task EveryPlayGetsTheNameThatTautulliShowsNow()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        TautulliHistoryEntry Named(long id, string user, string name, int later = 0) { var play = Play(id); (play.User, play.FriendlyName, play.Date) = (user, name, Start + later); return play; }
        List<TautulliHistoryEntry> plays = [Named(1, "alice", "Mom", 5), Named(2, "alice", "Old name"), Named(3, "bob", "")];
        var (service, client) = await SetUpAsync(factory, [Stored(1), Stored(2)], plays);

        // No name was read yet, so a quick sync reads the whole history.
        await service.RefreshAsync();
        Assert.Equal(["Mom", "Mom", "bob"], (await RowsAsync(factory)).Select(r => r.Viewer));
        client.Verify(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), 0, 1000, It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>()), Times.Once);

        // A new name also changes the plays that this sync does not read.
        plays.RemoveAll(p => p.RowId == 2);
        plays[0].FriendlyName = "Mother";
        await service.RefreshAsync();
        Assert.Equal(["Mother", "Mother", "bob"], (await RowsAsync(factory)).Select(r => r.Viewer));
        client.Verify(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), 0, 1000, It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(["alice", "alice", "bob"], (await RowsAsync(factory)).Select(r => r.User));
    }

    [Fact]
    public async Task WaitsWhileAPlexSyncChangesThePlays()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var (service, _) = await SetUpAsync(factory, [Stored(1)], [Play(1, key: 77)]);

        Task sync;
        using (await SyncTurn.TakeAsync(SyncTurn.Plays, null, default))
        {
            sync = service.SyncHistoryAsync();
            await Task.Delay(100);
            Assert.Equal("1", Assert.Single(await RowsAsync(factory)).PlexKey);
        }
        await sync;
        Assert.Equal("77", Assert.Single(await RowsAsync(factory)).PlexKey);
    }

    [Fact]
    public async Task ReplacesTheStoredPartsOfAResumedPlay()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        // 30 plays, each stored in two parts: ids 1 and 2 are the first play, and so on.
        var stored = Enumerable.Range(1, 60).Select(i => Stored(i)).ToList();
        stored.Where(r => r.TautulliRowId % 2 == 0).ToList().ForEach(r => r.WatchedAt = StartedAt.AddHours(1));
        var plays = Enumerable.Range(0, 30).Select(i =>
        {
            var play = Play(i * 2 + 2);
            (play.ReferenceId, play.GroupIds, play.Started, play.Date) = (i * 2 + 1, $"{i * 2 + 1},{i * 2 + 2}", Start, Start + 3600);
            return play;
        }).ToList();
        var (service, _) = await SetUpAsync(factory, stored, plays);

        await service.SyncHistoryAsync();

        var rows = await RowsAsync(factory);
        Assert.Equal(30, rows.Count);
        Assert.All(rows, r => Assert.Equal((1, StartedAt.AddHours(1), 600), (r.TautulliRowId % 2, r.WatchedAt, r.Duration)));
    }

    [Fact]
    public async Task KeepsStoredPlaysWhenTheHistoryChangedWhileReading()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var (service, _) = await SetUpAsync(factory, [Stored(1), Stored(2)], [Play(1)], total: 2);

        await service.SyncHistoryAsync();

        Assert.Equal(2, (await RowsAsync(factory)).Count);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(30, 10)]
    public async Task RefusesToDropMostOfTheHistory(int stored, int left)
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var (service, _) = await SetUpAsync(factory, Enumerable.Range(1, stored).Select(i => Stored(i)),
            Enumerable.Range(1, left).Select(i => Play(i)).ToList());

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SyncHistoryAsync());

        Assert.Equal(stored, (await RowsAsync(factory)).Count);
        using var db = factory.CreateDbContext();
        Assert.NotNull((await db.AppConfigs.SingleAsync()).TautulliLastError);
    }

    [Fact]
    public async Task RefusesReusedIdsOfAResetTautulli()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var plays = Enumerable.Range(1, 30).Select(i => Play(i)).ToList();
        plays.ForEach(p => p.Date += 86400);
        var (service, _) = await SetUpAsync(factory, Enumerable.Range(1, 30).Select(i => Stored(i)), plays);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SyncHistoryAsync());

        Assert.All(await RowsAsync(factory), r => Assert.Equal(StartedAt, r.WatchedAt));
    }

    [Fact]
    public async Task SkipsPlaysInProgressMusicAndLiveTv()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var active = Play(0);
        active.RowId = null;
        var live = Play(3, type: "episode");
        live.Live = 1;
        var (service, client) = await SetUpAsync(factory, [], [Play(1), Play(2, type: "track"), live, active]);

        await service.SyncHistoryAsync();

        Assert.Equal(1, Assert.Single(await RowsAsync(factory)).TautulliRowId);
        client.Verify(c => c.GetHistoryAsync("http://t", "key", 0, 1000, It.Is<Dictionary<string, string>>(p =>
            p["include_activity"] == "0" && p["include_archived"] == "1" && p["grouping"] == "1" && p["order_dir"] == "asc" && !p.ContainsKey("after")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task LinksEarlierPlaysToATitleThatWasAddedAgain()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var movie = Play(1, key: 10);
        (movie.Title, movie.Year) = ("Dune", 2021);
        var otherYear = Play(2, key: 11);
        (otherYear.Title, otherYear.Year) = ("Dune", 1984);
        var twice = Play(3, key: 12);
        (twice.Title, twice.Year) = ("Heat", 1995);
        var episode = Play(4, key: 13, type: "episode");
        (episode.GrandparentTitle, episode.ParentMediaIndex, episode.MediaIndex) = ("Dark", 1, 2);
        var (service, _) = await SetUpAsync(factory,
        [
            new PlexMovieRecord { PlexKey = "100", Title = "Dune", Year = 2021 },
            new PlexMovieRecord { PlexKey = "101", Title = "Heat", Year = 1995 },
            new PlexMovieRecord { PlexKey = "102", Title = "Heat", Year = 1995 },
            new PlexShowRecord { PlexKey = "200", Title = "Dark" },
            new PlexEpisodeRecord { PlexKey = "201", ShowPlexKey = "200", SeasonNumber = 1, EpisodeNumber = 2, Title = "Lies" }
        ], [movie, otherYear, twice, episode]);

        await service.SyncHistoryAsync();

        Assert.Equal(["100", "11", "12", "201"], (await RowsAsync(factory)).Select(r => r.PlexKey));
    }

    [Fact]
    public async Task LinksEarlierPlaysToAMovieThatHasAnotherNameInPlexNow()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var english = Play(1, key: 10);
        (english.Title, english.Year) = ("Inside Out", 2015);
        var otherYear = Play(2, key: 11);
        (otherYear.Title, otherYear.Year) = ("Inside Out", 2011);
        var (service, _) = await SetUpAsync(factory,
        [
            new PlexMovieRecord { PlexKey = "100", Title = "Vice-versa", Year = 2015, TmdbId = 150540 },
            new RadarrMovieRecord { RadarrMovieId = 1, Title = "Inside Out", Year = 2015, TmdbId = 150540, Path = "/m" }
        ], [english, otherYear]);

        await service.SyncHistoryAsync();

        Assert.Equal(["100", "11"], (await RowsAsync(factory)).Select(r => r.PlexKey));
    }

    [Fact]
    public async Task KeepsTheNameOfPlays()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var movie = Play(1, key: 10);
        (movie.Title, movie.Year) = ("Dune", 2021);
        var episode = Play(2, key: 13, type: "episode");
        (episode.Title, episode.GrandparentTitle, episode.Year, episode.ParentMediaIndex, episode.MediaIndex) = ("Lies", "Dark", 2017, 1, 2);
        var (service, _) = await SetUpAsync(factory, [], [movie, episode]);

        await service.SyncHistoryAsync();

        Assert.Equal([("Dune", 2021, null, null), ("Dark", null, 1, 2)],
            (await RowsAsync(factory)).Select(r => (r.Title, r.Year, r.SeasonNumber, r.EpisodeNumber)));
    }
}
