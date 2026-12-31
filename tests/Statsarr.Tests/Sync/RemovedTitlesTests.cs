using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Sync;

public class RemovedTitlesTests : IDisposable
{
    private static readonly DateTime LastSync = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly TestDbContextFactory _factory = TestDbContextFactory.CreateSqlite();
    private readonly Mock<ISonarrClient> _sonarr = new();
    private readonly Mock<IRadarrClient> _radarr = new();
    private readonly Mock<ISeerClient> _seer = new();
    private List<SonarrSeriesResource> _shows = [];
    private List<RadarrMovieResource> _movies = [];
    private List<SeerRequest> _requests = [];
    private int? _total;

    public RemovedTitlesTests()
    {
        using var db = Db();
        db.RadarrInstances.Add(new RadarrInstance { Id = 1, Name = "movies", Url = "http://r", ApiKey = "k", LastSync = LastSync });
        db.SonarrInstances.Add(new SonarrInstance { Id = 1, Name = "tv", Url = "http://s", ApiKey = "k", LastSync = LastSync });
        var config = db.AppConfigs.Single();
        (config.SeerUrl, config.SeerApiKey, config.SeerLastSync) = ("http://seer", "k", LastSync);
        db.SaveChanges();
        _sonarr.Setup(c => c.GetSeriesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => _shows);
        _sonarr.Setup(c => c.GetEpisodesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string _, int id, CancellationToken _) => [new() { Id = id * 10, SeriesId = id, SeasonNumber = 1, EpisodeNumber = 1 }]);
        _sonarr.Setup(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(new SonarrHistoryResponse());
        _sonarr.Setup(c => c.GetHistorySinceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _radarr.Setup(c => c.GetMoviesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => _movies);
        _radarr.Setup(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(new RadarrHistoryResponse());
        _seer.Setup(c => c.GetRequestsAsync(It.IsAny<string>(), It.IsAny<string>(), 0, 100, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new SeerRequestPage { Results = _requests, PageInfo = new SeerPageInfo { Results = _total ?? _requests.Count } });
        _seer.Setup(c => c.GetTitleAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string _, string type, int id, CancellationToken _) => id == 404 ? null : $"{type} {id} by Seer");
    }

    private AppDbContext Db() => _factory.CreateDbContext();
    public void Dispose() => _factory.Dispose();

    private Task SyncShowsAsync() => new SonarrService(_sonarr.Object, _factory, NullLogger<SonarrService>.Instance, new NoStore()).SyncInstanceAsync(1);
    private Task SyncMoviesAsync() => new RadarrService(_radarr.Object, _factory, NullLogger<RadarrService>.Instance, new NoStore()).SyncInstanceAsync(1);
    private Task SyncRequestsAsync() => new SeerService(_seer.Object, _factory, NullLogger<SeerService>.Instance, new NoStore()).SyncRequestsAsync();
    private Task<List<RemovedTitle>> ListAsync() => new DashboardInsights(_factory, Mock.Of<IServiceHealthService>()).LoadRemovedAsync();
    private List<RemovedTitleRecord> Rows() { using var db = Db(); return [.. db.RemovedTitles.OrderBy(r => r.Id)]; }
    private void Store(params object[] records) { using var db = Db(); db.AddRange(records); db.SaveChanges(); }

    private static SonarrSeriesResource Show(int id, int tvdb) => new() { Id = id, TvdbId = tvdb, Title = $"Show {tvdb}", Year = 2025 };
    private static SonarrSeriesRecord StoredShow(int id, int tvdb, string? file = null) => new()
    {
        SonarrInstanceId = 1, SonarrSeriesId = id, TvdbId = tvdb, Title = $"Show {tvdb}", Year = 2025,
        EpisodeRecords = [new() { SonarrEpisodeId = id * 10, SeriesId = id, SeasonNumber = 1, EpisodeNumber = 1, FilePath = file }]
    };
    private static SeerRequest Request(int id, int tvdb) => new()
        { Id = id, Status = 2, RequestedBy = new SeerUser { Username = "Ann" }, Media = new SeerMedia { TmdbId = tvdb + 1000, TvdbId = tvdb, MediaType = "tv", Status = 3 } };
    private static SeerRequestRecord StoredRequest(int id, int? tvdb, string title = "TV Request", int? tmdb = null) => new()
        { ExternalId = id, TvdbId = tvdb, TmdbId = tmdb ?? tvdb + 1000, MediaType = "tv", Title = title, RequestedByUsername = "Ann", RequestedSeasons = "1" };

    [Fact]
    public async Task AShowIsRecordedOnceWithWhetherItHadFiles()
    {
        Store(StoredShow(1, 71), StoredShow(2, 72, "/tv/a.mkv"), StoredShow(3, 73));
        _shows = [Show(1, 71)];

        await SyncShowsAsync();
        await SyncShowsAsync();

        Assert.Equal([("tvdb:72", "Show 72", true), ("tvdb:73", "Show 73", false)], Rows().Select(r => (r.Key!, r.Title, r.HadFiles!.Value)).Order());
        Assert.All(Rows(), r => Assert.Equal(("Sonarr", "tv", 2025, LastSync, false), (r.App, r.Instance, r.Year!.Value, r.LastSeenAt, r.IsMovie)));
    }

    [Fact]
    public async Task AMovieIsRecorded()
    {
        Store(new RadarrMovieRecord { RadarrInstanceId = 1, RadarrMovieId = 1, TmdbId = 5, Title = "Kept" },
            new RadarrMovieRecord { RadarrInstanceId = 1, RadarrMovieId = 2, TmdbId = 6, Title = "Gone", FilePath = "/m/a.mkv" },
            new RadarrMovieRecord { RadarrInstanceId = 1, RadarrMovieId = 3, Title = "No ID" });
        _movies = [new() { Id = 1, TmdbId = 5, Title = "Kept", Path = "/m" }];

        await SyncMoviesAsync();

        Assert.Equal([("Gone", "tmdb:6", true), ("No ID", null, false)], Rows().Select(r => (r.Title, r.Key, r.HadFiles!.Value)).Order());
    }

    [Fact]
    public async Task ARebuiltAppRemovedNothing()
    {
        Store(StoredShow(1, 71), StoredShow(2, 72));
        Store(new RadarrMovieRecord { RadarrInstanceId = 1, RadarrMovieId = 1, TmdbId = 5, Title = "Movie" });
        Store(StoredRequest(1, 71));
        (_shows, _movies, _requests) = ([Show(8, 71), Show(9, 72)], [new() { Id = 9, TmdbId = 5, Title = "Movie", Path = "/m" }], [Request(7, 71)]);

        await SyncShowsAsync();
        await SyncMoviesAsync();
        await SyncRequestsAsync();

        Assert.Empty(Rows());
    }

    [Fact]
    public async Task AnotherServerRemovedNothing()
    {
        Store(StoredShow(1, 71), StoredShow(2, 72));
        Store(new RadarrMovieRecord { RadarrInstanceId = 1, RadarrMovieId = 1, TmdbId = 5, Title = "Old server" });
        Store(StoredRequest(1, 71), StoredRequest(2, 72));
        // Saving another URL does this.
        using (var db = Db())
        {
            db.RadarrInstances.Single().LastSync = db.SonarrInstances.Single().LastSync = db.AppConfigs.Single().SeerLastSync = null;
            db.SaveChanges();
        }
        (_shows, _movies, _requests) = ([Show(1, 71)], [new() { Id = 1, TmdbId = 6, Title = "New server", Path = "/m" }], [Request(1, 71)]);

        await SyncShowsAsync();
        await SyncMoviesAsync();
        await SyncRequestsAsync();
        Assert.Empty(Rows());
        using (var db = Db()) Assert.Equal((1, "New server", 1), (db.SonarrSeriesRecords.Count(), db.RadarrMovieRecords.Single().Title, db.SeerRequestRecords.Count()));

        // From then on it counts again.
        (_movies, _shows) = ([new() { Id = 2, TmdbId = 7, Title = "Other", Path = "/m" }], [Show(3, 73)]);
        await SyncMoviesAsync();
        await SyncShowsAsync();
        Assert.Equal(["New server", "Show 71"], Rows().Select(r => r.Title));
    }

    [Fact]
    public async Task AnEmptyOrIncompleteListRemovedNothing()
    {
        Store(StoredShow(1, 71));
        Store(StoredRequest(1, 71), StoredRequest(2, 72), StoredRequest(1, 71));

        await Assert.ThrowsAsync<InvalidDataException>(SyncShowsAsync);
        (_requests, _total) = ([Request(1, 71)], 2);
        await SyncRequestsAsync();
        Assert.Empty(Rows());

        // The one stored twice is still there, so only the other is gone.
        Store(StoredRequest(1, 71));
        _total = 1;
        await SyncRequestsAsync();
        Assert.Equal("tvdb:72", Assert.Single(Rows()).Key);
    }

    [Fact]
    public async Task AShowDeletedTogetherWithItsRequestIsOneLineWithItsName()
    {
        Store(StoredShow(1, 71), StoredShow(2, 72));
        Store(StoredRequest(1, 71), StoredRequest(2, 72));
        (_shows, _requests) = ([Show(1, 71)], [Request(1, 71)]);

        await SyncShowsAsync();
        await SyncRequestsAsync();

        Assert.Equal(["Show 72", "Show 72"], Rows().Select(r => r.Title));
        var line = Assert.Single(await ListAsync());
        Assert.Equal(("Show 72", "tv, Seer", false, "Ann", false), (line.Title, string.Join(", ", line.From), line.HadFiles!.Value, line.RequestedBy, line.InLibrary));
        _seer.Verify(c => c.GetTitleAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ARequestIsNamedByWhoeverKnowsIt()
    {
        Store(StoredShow(1, 71));
        Store(StoredRequest(1, 71), StoredRequest(2, 72, "Stored"), StoredRequest(3, 73), StoredRequest(4, 74, tmdb: 404), StoredRequest(5, null, tmdb: 9), StoredRequest(6, 76));
        _requests = [Request(6, 76)];

        await SyncRequestsAsync();

        Assert.Equal(["Show 71", "Stored", "tv 1073 by Seer", "TV Request", "tv 9 by Seer"], Rows().Select(r => r.Title));
        Assert.All(Rows(), r => Assert.Equal(("Seer", "Ann", "1", (bool?)null), (r.App, r.RequestedBy, r.Seasons, r.HadFiles)));
    }

    [Fact]
    public async Task ATitleThatIsBackIsNotListed()
    {
        RemovedTitleRecord Gone(string key, string app, string instance, int day, string title = "x") =>
            new() { Key = key, App = app, Instance = instance, Title = title, RemovedAt = LastSync.AddDays(day), IsMovie = key.StartsWith("tmdb") };
        Store(StoredShow(1, 71));
        Store(new RadarrMovieRecord { RadarrInstanceId = 1, RadarrMovieId = 1, TmdbId = 71, Title = "Same number" });
        Store(new TitleRecord { FileName = "a", StableKey = "tmdb:71" });
        // Back in the same Sonarr; gone from another Radarr while the first has it; requested before, and not anymore.
        Store(Gone("tvdb:71", "Sonarr", "tv", 1), Gone("tmdb:71", "Radarr", "movies-4k", 2, "Movie"), Gone("tvdb:80", "Seer", "Seer", 3, "Request"));

        Assert.Equal([("Request", false), ("Movie", true)], (await ListAsync()).Select(r => (r.Title, r.InLibrary)));
    }
}
