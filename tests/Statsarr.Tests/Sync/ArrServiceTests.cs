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

public class ArrServiceTests : IDisposable
{
    private static readonly DateTime Day = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly TestDbContextFactory _factory = TestDbContextFactory.CreateSqlite();
    private readonly Mock<IRadarrClient> _radarr = new();
    private readonly Mock<ISonarrClient> _sonarr = new();
    private readonly RadarrService _movies;
    private readonly SonarrService _shows;

    public ArrServiceTests()
    {
        using var db = Db();
        db.RadarrInstances.Add(new RadarrInstance { Id = 1, Name = "Movies", Url = "http://r1", ApiKey = "k", LastSync = Day });
        db.SonarrInstances.Add(new SonarrInstance { Id = 1, Name = "TV", Url = "http://s1", ApiKey = "k", LastSync = Day });
        db.SaveChanges();
        _movies = new RadarrService(_radarr.Object, _factory, NullLogger<RadarrService>.Instance, new NoStore());
        _shows = new SonarrService(_sonarr.Object, _factory, NullLogger<SonarrService>.Instance, new NoStore());
        MovieHistory();
        EpisodeHistory();
    }

    [Fact]
    public async Task TheOtherNamesOfATitleAreStored()
    {
        var movie = System.Text.Json.JsonSerializer.Deserialize<RadarrMovieResource>("""
            {"id":1,"title":"Despicable Me","path":"/m/1","tmdbId":1,"originalTitle":"Despicable Me",
             "alternateTitles":[{"title":"Moi, moche et méchant"},{"title":" "},{"title":"moi, moche et méchant"}]}
            """)!;
        Movies(movie);
        await _movies.SyncInstanceAsync(1);
        using (var db = Db()) Assert.Equal("Moi, moche et méchant\nDespicable Me", db.RadarrMovieRecords.Single().OtherTitles);

        _sonarr.Setup(c => c.GetSeriesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SonarrSeriesResource { Id = 1, Title = "The Parisian Agency", TitleSlug = "the-parisian-agency", Status = "continuing", AlternateTitles = [new() { Title = "L’Agence" }] }]);
        _sonarr.Setup(c => c.GetEpisodesAsync(It.IsAny<string>(), It.IsAny<string>(), 1, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        await _shows.SyncInstanceAsync(1);
        using (var db = Db()) Assert.Equal(("L’Agence", "the-parisian-agency"), (db.SonarrSeriesRecords.Single().OtherTitles, db.SonarrSeriesRecords.Single().TitleSlug));
        using (var db = Db()) Assert.True(db.SonarrSeriesRecords.Single().IsContinuing);
    }

    [Theory]
    // Later seasons are added as monitored, also by versions without the setting.
    [InlineData("""{"monitored":true,"monitorNewItems":"all"}""", true)]
    [InlineData("""{"monitored":true}""", true)]
    [InlineData("""{"monitored":false,"monitorNewItems":"all"}""", false)]
    [InlineData("""{"monitored":true,"monitorNewItems":"none","seasons":[{"seasonNumber":0,"monitored":true},{"seasonNumber":1,"monitored":true,"statistics":{"episodeFileCount":8}}]}""", false)]
    // The next season is already listed, or this one still has episodes to come.
    [InlineData("""{"monitored":true,"monitorNewItems":"none","seasons":[{"seasonNumber":2,"monitored":true,"statistics":{"episodeFileCount":0}}]}""", true)]
    [InlineData("""{"monitored":true,"monitorNewItems":"none","seasons":[{"seasonNumber":2,"monitored":false,"statistics":{"episodeFileCount":0}}]}""", false)]
    [InlineData("""{"monitored":true,"monitorNewItems":"none","seasons":[{"seasonNumber":1,"monitored":true,"statistics":{"episodeFileCount":3,"nextAiring":"2030-01-01T00:00:00Z"}}]}""", true)]
    // On a break: the rest of the season has no date yet. An earlier season only misses episodes that were skipped, and an ended show gets no more.
    [InlineData("""{"status":"continuing","monitored":true,"monitorNewItems":"none","seasons":[{"seasonNumber":3,"monitored":true,"statistics":{"episodeFileCount":8,"episodeCount":8,"totalEpisodeCount":16}}]}""", true)]
    [InlineData("""{"status":"ended","monitored":true,"monitorNewItems":"none","seasons":[{"seasonNumber":3,"monitored":true,"statistics":{"episodeFileCount":8,"episodeCount":8,"totalEpisodeCount":16}}]}""", false)]
    [InlineData("""{"status":"continuing","monitored":true,"monitorNewItems":"none","seasons":[{"seasonNumber":2,"monitored":true,"statistics":{"episodeFileCount":8,"episodeCount":8,"totalEpisodeCount":10}},{"seasonNumber":3,"monitored":true,"statistics":{"episodeFileCount":8,"episodeCount":10,"totalEpisodeCount":10}}]}""", false)]
    public void Sonarr_KnowsWhetherTheNextSeasonWouldBeDownloaded(string json, bool expected) =>
        Assert.Equal(expected, System.Text.Json.JsonSerializer.Deserialize<SonarrSeriesResource>(json)!.MonitorsNext);

    [Theory]
    [InlineData("all", false, 0, null, "Unmonitor next seasons")]
    [InlineData("all", true, 0, null, "Unmonitor season 2 and later")]
    [InlineData("none", true, 5, "2030-01-01", "Season 2 still airing")]
    [InlineData("none", true, 5, null, "")]
    [InlineData(null, true, 0, null, "Unmonitor season 2")]
    public async Task Sonarr_SaysWhatToChangeToStopNewSeasons(string? newItems, bool monitored, int files, string? airing, string expected)
    {
        _sonarr.Setup(c => c.GetSeriesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([new SonarrSeriesResource
        {
            Id = 1, Title = "Show", MonitorNewItems = newItems,
            Seasons = [new() { SeasonNumber = 0, Monitored = true }, new() { SeasonNumber = 1, Monitored = true, Statistics = new() { EpisodeFileCount = 8 } },
                new() { SeasonNumber = 2, Monitored = monitored, Statistics = new() { EpisodeFileCount = files, NextAiring = airing == null ? null : DateTime.Parse(airing) } }]
        }]);
        _sonarr.Setup(c => c.GetEpisodesAsync(It.IsAny<string>(), It.IsAny<string>(), 1, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        await _shows.SyncInstanceAsync(1);
        using var db = Db();
        Assert.Equal(expected, db.SonarrSeriesRecords.Single().MonitoringSteps);
    }

    [Fact]
    public async Task MissingFilesAreOutAndMonitored()
    {
        var now = DateTime.UtcNow;
        using (var db = Db())
        {
            db.RadarrInstances.Single(i => i.Id == 1).Url = "10.0.0.1:7878";
            RadarrMovieRecord Movie(int id, string title, string status = "released", bool monitored = true, string? file = null, int days = 5) => new()
                { RadarrInstanceId = 1, RadarrMovieId = 900 + id, TmdbId = id, Title = title, Status = status, Monitored = monitored, FilePath = file, WantedSince = now.AddDays(-days) };
            db.RadarrMovieRecords.AddRange(Movie(1, "Gone"), Movie(2, "In cinemas", "inCinemas"), Movie(3, "Not wanted", monitored: false), Movie(4, "Here", file: "/a.mkv"), Movie(5, "Just out", days: 0));
            SonarrEpisodeRecord Episode(int number, double days, bool monitored = true, string? file = null) => new()
                { SonarrEpisodeId = 900 + number, SeasonNumber = 1, EpisodeNumber = number, Monitored = monitored, FilePath = file, AirDateUtc = now.AddDays(-days) };
            db.SonarrSeriesRecords.AddRange(
                new() { SonarrInstanceId = 1, SonarrSeriesId = 900, TvdbId = 70, Title = "Show", Monitored = true, EpisodeRecords = [Episode(1, 9, file: "/1.mkv"), Episode(3, 2), Episode(2, 3), Episode(4, 3, monitored: false), Episode(5, 0.2), Episode(6, -3),
                    new() { SonarrEpisodeId = 990, SeasonNumber = 1, EpisodeNumber = 7, Monitored = true }] },
                new() { SonarrInstanceId = 1, SonarrSeriesId = 901, TvdbId = 71, Title = "Not monitored", Monitored = false, EpisodeRecords = [Episode(11, 5)] });
            db.SaveChanges();
        }
        var missing = await new MissingFiles(_factory).LoadMissingAsync();
        Assert.Equal([("Show", "S01E02, S01E03"), ("Gone", "")], missing.Select(m => (m.Title, m.What)));
        Assert.Equal("http://10.0.0.1:7878/movie/1", missing[1].Url);
        Assert.Equal("1 movie · 2 episodes", MissingFile.Summary(missing));
    }

    [Fact]
    public void ReleaseDatesAreRead()
    {
        var movie = System.Text.Json.JsonSerializer.Deserialize<RadarrMovieResource>("""{"status":"released","digitalRelease":"2026-01-02T00:00:00Z","added":"2026-03-04T05:06:07Z"}""")!;
        Assert.Equal(("released", new DateTime(2026, 1, 2), (DateTime?)null, new DateTime(2026, 3, 4, 5, 6, 7)), (movie.Status, movie.DigitalRelease!.Value, movie.PhysicalRelease, movie.Added!.Value));
        Assert.Equal(new DateTime(2026, 12, 28, 2, 0, 0), System.Text.Json.JsonSerializer.Deserialize<SonarrEpisodeResource>("""{"airDateUtc":"2026-12-28T02:00:00Z"}""")!.AirDateUtc);
    }

    [Fact]
    public async Task ARequestThatWaitsOpensWhatIsThereAlready()
    {
        using (var db = Db())
        {
            SeerRequestRecord Request(int id, bool available = false) =>
                new() { ExternalId = id, TvdbId = id, MediaType = "tv", Title = $"Show {id}", Status = 2, Available = available, CreatedAt = DateTime.UtcNow.AddDays(-1) };
            db.SeerRequestRecords.AddRange(Request(1), Request(2), Request(3, true));
            db.Titles.Add(new() { FileName = "Show 1 - Season 01", StableKey = "tvdb:1" });
            await db.SaveChangesAsync();
        }
        var details = await Parts.Insights(_factory).LoadDetailsAsync(30);
        Assert.Equal([("Show 1", true), ("Show 2", false), ("Show 3", true)], details.Requests.Select(r => (r.Title, r.InLibrary)).Order());
    }

    [Fact]
    public async Task ShowsThatBlockRequestsAreThoseOfTheSonarrThatSeerUses()
    {
        using (var db = Db())
        {
            db.SonarrInstances.Add(new() { Id = 2, Name = "other", Url = "http://other", ApiKey = "key" });
            db.SeerRequestRecords.Add(new() { TvdbId = 1, MediaType = "tv" });
            SonarrSeriesRecord Show(int id, int instance, bool monitored, string empty) =>
                new() { SonarrSeriesId = id, TvdbId = id, Title = $"Show {id}", SonarrInstanceId = instance, Monitored = monitored, EmptySeasons = empty };
            db.SonarrSeriesRecords.AddRange(Show(1, 1, true, "2"), Show(2, 1, false, "3"), Show(3, 1, false, ""), Show(4, 2, false, "2"));
            await db.SaveChangesAsync();
        }
        var insights = new NextSeasons(_factory);
        var blocked = Assert.Single(await insights.LoadBlockedShowsAsync());
        Assert.Equal("Show 2", blocked.Title);

        // The row of the show says so too, and only of that show.
        var next = await insights.LoadNextSeasonAsync([new() { SonarrSeries = blocked }]);
        Assert.Equal((true, "Can't be requested in Seer", "season 3 still monitored", true), (next!.Unblock, next.Answer, next.Why, next.Monitors(3)));
        Assert.Null(await insights.LoadNextSeasonAsync([new() { SonarrSeries = new() { Id = 99, TvdbId = 4, EmptySeasons = "2" } }]));
    }

    [Fact]
    public async Task AnEndedShowIsFinishedWhenEveryMonitoredEpisodeHasAFile()
    {
        using (var db = Db())
        {
            db.SonarrInstances.Add(new() { Id = 2, Name = "other", Url = "http://other", ApiKey = "key" });
            void Add(string title, int tvdb, string status = "ended", bool monitored = true, int instance = 1, params (bool Monitored, bool File)[] episodes) =>
                db.SonarrSeriesRecords.Add(new()
                {
                    SonarrSeriesId = tvdb, TvdbId = tvdb, Title = title, Status = status, SonarrInstanceId = instance, Monitored = monitored, MonitorsNewSeasons = true,
                    EpisodeRecords = [.. episodes.Select((e, i) => new SonarrEpisodeRecord { SonarrEpisodeId = tvdb * 10 + i, SeasonNumber = 1, EpisodeNumber = i, Title = "e", Monitored = e.Monitored, FilePath = e.File ? "/f" : null })]
                });
            Add("Done", 1, episodes: [(true, true), (true, true)]);
            // The rest was never wanted.
            Add("Part", 2, episodes: [(true, true), (false, false)]);
            Add("Missing", 3, episodes: [(true, true), (true, false)]);
            Add("Continuing", 4, "continuing", episodes: [(true, true)]);
            Add("Stopped", 5, monitored: false, episodes: [(true, true)]);
            Add("Nothing to replace", 6, episodes: [(false, true)]);
            // The other Sonarr still waits for an episode.
            Add("Both", 7, episodes: [(true, true)]);
            Add("Both", 7, instance: 2, episodes: [(true, false)]);
            Add("Twice", 8, episodes: [(true, true)]);
            Add("Twice", 8, instance: 2, episodes: [(true, true)]);
            await db.SaveChangesAsync();
        }
        var insights = new NextSeasons(_factory);
        var finished = await insights.LoadFinishedShowsAsync();
        Assert.Equal(["Done", "Part", "Twice"], finished.Select(s => s.Title));

        // The details of the show say so too, without a later season that would download.
        var next = await insights.LoadNextSeasonAsync([new() { SonarrSeries = finished[0] }]);
        Assert.Equal((true, "Unmonitor show", "ended, all downloaded", false), (next!.Finished, next.Answer, next.Why, next.MonitorsLater));
        using var stored = Db();
        Assert.Null(await insights.LoadNextSeasonAsync([new() { SonarrSeries = stored.SonarrSeriesRecords.Single(s => s.Title == "Missing") }]));
    }

    [Fact]
    public async Task Sonarr_SavesOnlyTheEpisodesThatChanged()
    {
        SonarrEpisodeResource Episode(int series, string title = "Same") => new() { Id = series * 10, SeriesId = series, SeasonNumber = 1, EpisodeNumber = 1, Title = title };
        // More than one batch.
        _sonarr.Setup(c => c.GetSeriesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => [.. Enumerable.Range(1, 45).Select(i => new SonarrSeriesResource { Id = i, Title = $"Show {i}" })]);
        _sonarr.Setup(c => c.GetEpisodesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string _, int series, CancellationToken _) => [Episode(series)]);
        await _shows.SyncInstanceAsync(1);
        Dictionary<int, DateTime> before;
        using (var db = Db()) before = db.SonarrEpisodeRecords.ToDictionary(e => e.SeriesId, e => e.LastUpdated);
        Assert.Equal(45, before.Count);

        _sonarr.Setup(c => c.GetEpisodesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string _, int series, CancellationToken _) => series == 45 ? [] : [Episode(series, series == 2 ? "New" : "Same")]);
        await Task.Delay(20);
        await _shows.SyncInstanceAsync(1);

        using var after = Db();
        var episodes = after.SonarrEpisodeRecords.ToList();
        Assert.Equal(44, episodes.Count);
        Assert.Equal([2], episodes.Where(e => e.LastUpdated != before[e.SeriesId]).Select(e => e.SeriesId));
        Assert.Equal("New", episodes.Single(e => e.SeriesId == 2).Title);
    }

    private AppDbContext Db() => _factory.CreateDbContext();
    public void Dispose() => _factory.Dispose();

    private void Movies(params RadarrMovieResource[] movies) =>
        _radarr.Setup(c => c.GetMoviesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([.. movies]);

    private void MovieHistory(params RadarrHistoryResource[] history)
    {
        _radarr.Setup(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string _, int page, int _, CancellationToken _) =>
                new RadarrHistoryResponse { TotalRecords = history.Length, Records = page == 1 ? [.. history] : [] });
        _radarr.Setup(c => c.GetHistorySinceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. history]);
    }

    private void EpisodeHistory(params SonarrHistoryResource[] history)
    {
        _sonarr.Setup(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string _, int page, int _, CancellationToken _) =>
                new SonarrHistoryResponse { TotalRecords = history.Length, Records = page == 1 ? [.. history] : [] });
        _sonarr.Setup(c => c.GetHistorySinceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. history]);
    }

    private static RadarrMovieResource Movie(int id, int? fileId = null, string? file = null) => new()
    {
        Id = id, Title = $"Movie {id}", Path = $"/movies/{id}", TmdbId = id,
        MovieFile = file == null ? null : new ArrFileResource { Id = fileId ?? 0, Path = $"/movies/{id}/{file}" }
    };

    private static RadarrHistoryResource Import(int id, int movieId, int fileId, string download, string source, string target, int day) => new()
    {
        Id = id, MovieId = movieId, EventType = ArrHistory.Imported, DownloadId = download, Date = Day.AddDays(day), Quality = Quality("Bluray-1080p"),
        Data = new() { ["fileId"] = $"{fileId}", ["droppedPath"] = $"/downloads/{source}", ["importedPath"] = $"/movies/{movieId}/{target}" }
    };

    [Fact]
    public async Task Radarr_LinksTheCurrentFileToItsOwnDownload()
    {
        // The upgrade and the first import carry the same date, so their order cannot be trusted.
        Movies(Movie(1, fileId: 20, file: "New renamed.mkv"));
        MovieHistory(
            Import(2, 1, 20, "HASH-NEW", "new.release.mkv", "New.mkv", day: 1),
            Import(1, 1, 10, "HASH-OLD", "old.release.mkv", "Old.mkv", day: 1),
            new RadarrHistoryResource
            {
                Id = 3, MovieId = 1, EventType = ArrHistory.MovieRenamed, Date = Day.AddDays(2),
                Data = new() { ["sourcePath"] = "/movies/1/New.mkv", ["path"] = "/movies/1/New renamed.mkv" }
            });

        await _movies.SyncInstanceAsync(1);
        var lookup = await _movies.GetMovieFileLookupAsync();

        Assert.Equal("New renamed.mkv", Assert.Single(lookup.MovieByImportedFile).Key);
        Assert.Equal("HASH-NEW", Assert.Single(lookup.DownloadIdToImportedFile).Key);
        Assert.Equal("New renamed.mkv", lookup.SourceToImportedMap["new.release.mkv"]);
        Assert.Equal("New renamed.mkv", lookup.SourceToImportedMap["New.mkv"]);
    }

    [Fact]
    public async Task Radarr_AFileReplacedByHandKeepsItsOwnNameWhenTheOldDownloadHadTheSame()
    {
        const string current = "Lilo & Stitch (2002) MULTi VF2 [1080p] BluRay x264-PopHD.mkv";
        Movies(Movie(1, 18, current));
        MovieHistory(Import(1, 1, 17, "HASH", current, "Lilo & Stitch (2002).mkv", day: 1));

        await _movies.SyncInstanceAsync(1);
        var lookup = await _movies.GetMovieFileLookupAsync();

        Assert.Equal(current, Assert.Single(lookup.MovieByImportedFile).Key);
        Assert.False(lookup.SourceToImportedMap.ContainsKey(current)); // Plex would look for the old name
    }

    [Fact]
    public async Task Radarr_LinksFilesThatWereNeverImportedOrWereReplacedByHand()
    {
        Movies(Movie(1, 5, "Existing.mkv"), Movie(2, 99, "By hand.mkv"));
        MovieHistory(Import(1, 2, 6, "HASH", "release.mkv", "Imported.mkv", day: 1));

        await _movies.SyncInstanceAsync(1);
        var lookup = await _movies.GetMovieFileLookupAsync();

        Assert.Equal(["By hand.mkv", "Existing.mkv"], lookup.MovieByImportedFile.Keys.Order());
        Assert.All(lookup.MovieByImportedFile.Values, v => Assert.Null(v.History));
        Assert.Empty(lookup.DownloadIdToImportedFile);
    }

    private static ArrQualityResource Quality(string name, int version = 1) => new() { Quality = new() { Name = name }, Revision = new() { Version = version } };

    [Fact]
    public async Task KeepsWhyAFileWasDeleted()
    {
        Movies(Movie(1));
        MovieHistory(Import(1, 1, 5, "HASH", "a.mkv", "A.mkv", day: 1),
            new RadarrHistoryResource { Id = 2, MovieId = 1, EventType = "movieFileDeleted", SourceTitle = "/movies/1/old.mkv", Date = Day, Quality = Quality("WEBDL-1080p", 2), Data = new() { ["reason"] = ArrHistory.Upgrade } });

        await _movies.SyncInstanceAsync(1);

        using var db = Db();
        Assert.Equal([(null, "Bluray-1080p", 1), (ArrHistory.Upgrade, "WEBDL-1080p", 2)], db.RadarrHistoryRecords.OrderBy(h => h.RadarrHistoryId).AsEnumerable().Select(h => (h.DeleteReason, h.Quality, h.Revision)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadsAllHistoryAgainAfterItWasInterrupted(bool isMovie)
    {
        // The newest event was read again before the app stopped answering.
        using (var db = Db())
        {
            foreach (var (id, quality) in new[] { (1, null), (2, "Bluray-1080p") })
                if (isMovie) db.RadarrHistoryRecords.Add(new() { RadarrHistoryId = id, RadarrInstanceId = 1, EventType = "grabbed", Quality = quality, Date = Day.AddDays(id), LastUpdated = Day });
                else db.SonarrHistoryRecords.Add(new() { SonarrHistoryId = id, SonarrInstanceId = 1, EventType = "grabbed", Quality = quality, Date = Day.AddDays(id), LastUpdated = Day });
            db.SaveChanges();
        }
        Movies(Movie(1));
        MovieHistory([.. new[] { 2, 1 }.Select(id => new RadarrHistoryResource { Id = id, MovieId = 1, EventType = "grabbed", Date = Day.AddDays(id), Quality = Quality("Bluray-1080p") })]);
        _sonarr.Setup(c => c.GetSeriesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        EpisodeHistory([.. new[] { 2, 1 }.Select(id => new SonarrHistoryResource { Id = id, SeriesId = 1, EventType = "grabbed", Date = Day.AddDays(id), Quality = Quality("Bluray-1080p") })]);

        for (var i = 0; i < 2; i++) await (isMovie ? _movies.SyncInstanceAsync(1) : _shows.SyncInstanceAsync(1));

        using var check = Db();
        Assert.Equal(["Bluray-1080p", "Bluray-1080p"], isMovie ? check.RadarrHistoryRecords.Select(h => h.Quality) : check.SonarrHistoryRecords.Select(h => h.Quality));
        // Once is enough.
        if (isMovie) _radarr.Verify(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), 1, It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
        else _sonarr.Verify(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), 1, It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Radarr_RereadsAllHistoryOnceWhenQualitiesAreMissing()
    {
        using (var db = Db())
        {
            db.RadarrHistoryRecords.Add(new RadarrHistoryRecord { RadarrHistoryId = 1, MovieId = 1, RadarrInstanceId = 1, EventType = ArrHistory.Imported, LastUpdated = Day });
            db.RadarrHistoryRecords.Add(new RadarrHistoryRecord { RadarrHistoryId = 50, MovieId = 9, RadarrInstanceId = 1, EventType = "grabbed", LastUpdated = Day });
            db.SaveChanges();
        }
        Movies(Movie(1));
        MovieHistory(Import(1, 1, 5, "HASH", "a.mkv", "A.mkv", day: 1));

        await _movies.SyncInstanceAsync(1);
        await _movies.SyncInstanceAsync(1);

        using var check = Db();
        // Event 50 no longer exists in Radarr.
        Assert.Equal("HASH", Assert.Single(check.RadarrHistoryRecords).DownloadId);
        _radarr.Verify(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), 1, It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
        _radarr.Verify(c => c.GetHistorySinceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task EmptyListsKeepExistingData()
    {
        using (var db = Db())
        {
            db.RadarrMovieRecords.Add(new RadarrMovieRecord { RadarrMovieId = 1, Title = "M", RadarrInstanceId = 1 });
            db.SonarrSeriesRecords.Add(new SonarrSeriesRecord { SonarrSeriesId = 1, Title = "S", SonarrInstanceId = 1 });
            db.SaveChanges();
        }
        Movies();
        _sonarr.Setup(c => c.GetSeriesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);

        await Assert.ThrowsAsync<InvalidDataException>(() => _movies.SyncInstanceAsync(1, forceFullSync: true));
        await Assert.ThrowsAsync<InvalidDataException>(() => _shows.SyncInstanceAsync(1, forceFullSync: true));

        using var check = Db();
        Assert.Single(check.RadarrMovieRecords);
        Assert.Single(check.SonarrSeriesRecords);
    }

    [Fact]
    public async Task OneFailingInstanceDoesNotStopTheOthers()
    {
        using (var db = Db())
        {
            db.RadarrInstances.Add(new RadarrInstance { Id = 2, Name = "4K", Url = "http://r2", ApiKey = "k" });
            db.SaveChanges();
        }
        Movies(Movie(1));
        _radarr.Setup(c => c.GetMoviesAsync("http://r1", It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("down"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _movies.SyncAllInstancesAsync());

        Assert.Contains("Movies: Can't reach Radarr at r1", ex.Message);
        using var check = Db();
        Assert.Equal(2, check.RadarrMovieRecords.Single().RadarrInstanceId);
        Assert.StartsWith("Can't reach Radarr at r1", check.RadarrInstances.Single(i => i.Id == 1).LastSyncError);
        Assert.Null(check.RadarrInstances.Single(i => i.Id == 2).LastSyncError);
    }

    [Fact]
    public async Task ChangingTheAddressForcesAFullSyncAndOtherEditsDoNot()
    {
        await _movies.UpdateInstanceAsync(new RadarrInstance { Id = 1, Name = "Renamed", Url = "http://r1", ApiKey = "k" });
        using (var db = Db()) Assert.Equal(Day, db.RadarrInstances.Single().LastSync);

        await _movies.UpdateInstanceAsync(new RadarrInstance { Id = 1, Name = "Renamed", Url = "http://new", ApiKey = "k", LastSync = Day });
        using (var db = Db()) Assert.Null(db.RadarrInstances.Single().LastSync);
    }

    [Fact]
    public async Task Sonarr_SurvivesHistoryOfDeletedSeriesAndRefreshesEpisodesWithoutHistory()
    {
        using (var db = Db())
        {
            db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrHistoryId = 1, SonarrInstanceId = 1, EventType = "grabbed", Quality = "Bluray-1080p" });
            db.SaveChanges();
        }
        _sonarr.Setup(c => c.GetSeriesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new SonarrSeriesResource { Id = 1, Title = "Show", Path = "/tv/Show" }]);
        SonarrEpisodeResource Episode(int number) => new()
        {
            Id = number, SeriesId = 1, SeasonNumber = 1, EpisodeNumber = number, Title = $"E{number}",
            EpisodeFile = new ArrFileResource { Id = 7, Path = "/tv/Show/S01E01-E02.mkv" }
        };
        _sonarr.Setup(c => c.GetEpisodesAsync(It.IsAny<string>(), It.IsAny<string>(), 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync([Episode(1), Episode(2)]);
        EpisodeHistory(
            new SonarrHistoryResource { Id = 5, SeriesId = 404, EpisodeId = 404, EventType = "grabbed", Date = Day },
            new SonarrHistoryResource
            {
                Id = 6, SeriesId = 1, EpisodeId = 1, EventType = ArrHistory.Imported, DownloadId = "PACK", Date = Day,
                Data = new() { ["releaseType"] = "SeasonPack", ["fileId"] = "7", ["droppedPath"] = "/dl/show.s01e01e02.mkv", ["importedPath"] = "/tv/Show/S01E01-E02.mkv" }
            });

        await _shows.SyncInstanceAsync(1);
        var lookup = await _shows.GetEpisodeFileLookupAsync();

        var (file, episodes) = Assert.Single(lookup.EpisodeByImportedFile);
        Assert.Equal("S01E01-E02.mkv", file);
        Assert.Equal([1, 2], episodes.Select(e => e.Episode!.EpisodeNumber));
        Assert.Equal([file], lookup.DownloadIdToImportedFiles["PACK"]);
        Assert.Equal(file, lookup.SourceToImportedMap["show.s01e01e02.mkv"]);
        using (var db = Db()) Assert.True(db.SonarrHistoryRecords.Single(h => h.DownloadId == "PACK").IsPack);
        _sonarr.Verify(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Clients_ReadTheCurrentFileAndHistoryData()
    {
        var movies = await new RadarrClient(new HttpClient(StubHttpMessageHandler.Json(
                """[{"id":1,"title":"A","path":"/m/A","tmdbId":5,"hasFile":true,"movieFile":{"id":9,"path":"/m/A/a.mkv","size":4}},{"id":2,"title":null,"hasFile":false}]""")),
            NullLogger<RadarrClient>.Instance).GetMoviesAsync("r", "k");
        Assert.Equal("/m/A/a.mkv", movies[0].MovieFile!.Path);
        Assert.Null(movies[1].MovieFile);

        var handler = StubHttpMessageHandler.Json("""[{"id":1,"seriesId":2,"episodeFileId":3,"episodeFile":{"id":3,"path":"/tv/a.mkv"}}]""");
        var episodes = await new SonarrClient(new HttpClient(handler), NullLogger<SonarrClient>.Instance).GetEpisodesAsync("s", "k", 2);
        Assert.Equal((3, "/tv/a.mkv"), (episodes[0].EpisodeFile!.Id, episodes[0].EpisodeFile!.Path));
        Assert.Contains("includeEpisodeFile=true", handler.LastRequest!.RequestUri!.Query);
    }

    [Fact]
    public async Task SyncingOneServiceMarksSavedMatchesStaleEvenWhenItFails()
    {
        var store = new SqliteMatchStore(_factory);
        var service = new RadarrService(_radarr.Object, _factory, NullLogger<RadarrService>.Instance, store);

        Movies(Movie(1));
        await store.SaveAsync([], "state-1");
        Assert.True(await store.IsFreshAsync("state-1"));
        await service.SyncInstanceAsync(1);
        Assert.False(await store.IsFreshAsync("state-1"));

        Movies();
        await store.SaveAsync([], "state-1");
        await Assert.ThrowsAsync<InvalidDataException>(() => service.SyncInstanceAsync(1));
        Assert.False(await store.IsFreshAsync("state-1"));
    }

    [Fact]
    public async Task AChangeWhileMatchesAreCalculatedIsNotForgotten()
    {
        var store = new SqliteMatchStore(_factory);
        var before = await store.GetStateAsync();
        await store.MarkStaleAsync();

        await store.SaveAsync([], before with { LinksKey = "state-1", ScoresKey = "state-1" });

        Assert.False(await store.IsFreshAsync("state-1"));
    }

    [Fact]
    public async Task TheLogSaysWhichConnectionChangedWithoutItsKey()
    {
        var log = new LogLines<RadarrService>();
        var service = new RadarrService(_radarr.Object, _factory, log, new NoStore());
        var added = new RadarrInstance { Name = "4K", Url = "http://r2", ApiKey = "secret1" };
        await service.AddInstanceAsync(added);
        await service.UpdateInstanceAsync(added);
        await service.UpdateInstanceAsync(new RadarrInstance { Id = added.Id, Name = "UHD", Url = "http://r3", ApiKey = "secret2" });
        await service.DeleteInstanceAsync(added.Id);

        Assert.Equal(3, log.Count);
        Assert.Equal("Added Radarr 4K", log[0]);
        foreach (var part in new[] { "Changed Radarr UHD: ", "name 4K → UHD", "URL", "API key" }) Assert.Contains(part, log[1]);
        Assert.Equal("Removed Radarr UHD", log[2]);
        Assert.DoesNotContain(log, l => l.Contains("secret"));
    }
}
