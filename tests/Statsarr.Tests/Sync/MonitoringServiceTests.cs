using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Sync;

/// <summary>Against a stand-in for Radarr and Sonarr that keeps what it is sent.</summary>
// These use the same turns as the tests that sync, so they don't run next to those.
[CollectionDefinition(nameof(MonitoringServiceTests), DisableParallelization = true)]
public sealed class MonitoringServiceTestsAlone;

[Collection(nameof(MonitoringServiceTests))]
public sealed class MonitoringServiceTests : IDisposable
{
    private readonly TestDbContextFactory _factory = TestDbContextFactory.CreateSqlite();
    private readonly Dictionary<string, JsonObject> _shows = [];
    private readonly List<(string Url, JsonObject Body)> _sent = [];
    private readonly MonitoringService _service;
    private string? _failing;
    private bool _ignoresChanges, _failsAfterChange;
    private readonly Mock<ISeerClient> _seer = new();
    private readonly LogLines<MonitoringService> _log = new();

    public MonitoringServiceTests()
    {
        var http = new HttpClient(new StubHttpMessageHandler(async (request, ct) =>
        {
            var url = request.RequestUri!.ToString();
            Assert.Equal("k", request.Headers.GetValues("X-Api-Key").Single());
            if (request.Method == HttpMethod.Put)
            {
                if (_failing != null && url.StartsWith(_failing)) return new(HttpStatusCode.InternalServerError);
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
                _sent.Add((url, body));
                if (_ignoresChanges) return new(HttpStatusCode.Accepted);
                if (_shows.ContainsKey(url)) _shows[url] = body;
                else if (url.EndsWith("/movie/editor")) _shows[url.Replace("editor", body["movieIds"]![0]!.ToString())]["monitored"] = body["monitored"]!.GetValue<bool>();
                return new(HttpStatusCode.Accepted);
            }
            if (_failsAfterChange && _sent.Count > 0) return new(HttpStatusCode.ServiceUnavailable);
            if (!_shows.ContainsKey(url)) return new(HttpStatusCode.NotFound);
            return new(HttpStatusCode.OK) { Content = new StringContent(_shows[url].ToJsonString()) };
        }));
        _service = new MonitoringService(_factory, new SonarrClient(http, NullLogger<SonarrClient>.Instance), new RadarrClient(http, NullLogger<RadarrClient>.Instance), _seer.Object, _log, new NoStore());
        using var db = _factory.CreateDbContext();
        db.SonarrInstances.AddRange(new SonarrInstance { Id = 1, Name = "TV", Url = "http://s1", ApiKey = "k" }, new SonarrInstance { Id = 2, Name = "French", Url = "http://s2", ApiKey = "k" });
        db.RadarrInstances.Add(new RadarrInstance { Id = 1, Name = "Movies", Url = "http://r1", ApiKey = "k" });
        db.SaveChanges();
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task TheLogSaysWhatChangedAndWhatItWas()
    {
        var show = Show();
        await (await _service.UnmonitorAsync(show))();
        await _service.UnmonitorAsync(Stored(show.Id), wholeShow: true);
        await _service.UnmonitorAsync(Stored(show.Id), wholeShow: true);
        Assert.Equal([
            "Sonarr (TV): Show, new seasons all → none, season 3 monitored → unmonitored",
            "Undo in Sonarr (TV): Show, new seasons none → all, season 3 unmonitored → monitored",
            "Sonarr (TV): Show, show monitored → unmonitored, new seasons all → none, season 3 monitored → unmonitored",
            "Sonarr (TV): Show, already set, nothing changed"], _log);
    }

    [Fact]
    public async Task TheLogSaysWhenAChangeIsPutBackBecauseAnotherFailed()
    {
        var show = Show();
        Show(2);
        _failing = "http://s2";
        await Assert.ThrowsAnyAsync<Exception>(() => _service.UnmonitorAsync(show));
        Assert.Equal([
            "Sonarr (TV): Show, new seasons all → none, season 3 monitored → unmonitored",
            "Put back in Sonarr (TV): Show, new seasons none → all, season 3 unmonitored → monitored"], _log);
    }

    // Season 1 is complete, season 2 has some files, season 3 has none, and the specials are monitored.
    private SonarrSeriesRecord Show(int instance = 1, bool monitored = true, string newItems = "all", bool next = true, string? airing = null)
    {
        _shows[$"http://s{instance}/api/v3/series/7"] = JsonNode.Parse("""
            {"id":7,"title":"Show","tvdbId":70,"path":"/tv/Show","status":"continuing","qualityProfileId":4,"somethingNew":{"a":[1]},
             "monitored":SHOW,"monitorNewItems":"NEW","seasons":[
              {"seasonNumber":0,"monitored":true},
              {"seasonNumber":1,"monitored":true,"statistics":{"episodeFileCount":8}},
              {"seasonNumber":2,"monitored":true,"statistics":{"episodeFileCount":3AIRING}},
              {"seasonNumber":3,"monitored":NEXT,"statistics":{"episodeFileCount":0}}]}
            """.Replace("SHOW", monitored ? "true" : "false").Replace("NEXT", next ? "true" : "false").Replace("NEW", newItems)
            .Replace("AIRING", airing == null ? "" : $",\"nextAiring\":\"{airing}\""))!.AsObject();
        using var db = _factory.CreateDbContext();
        var record = new SonarrSeriesRecord { SonarrSeriesId = 7, SonarrInstanceId = instance, TvdbId = 70, Title = "Show", Path = "/tv/Show", Status = "continuing", Monitored = monitored, MonitorsNext = monitored, EmptySeasons = "3", MonitorsNewSeasons = newItems == "all" };
        record.SetMonitoring(System.Text.Json.JsonSerializer.Deserialize<SonarrSeriesResource>(_shows[$"http://s{instance}/api/v3/series/7"])!);
        record.EpisodeRecords.Add(new() { SonarrEpisodeId = 11, SeasonNumber = 1, EpisodeNumber = 1, Title = "a", Monitored = true });
        record.EpisodeRecords.Add(new() { SonarrEpisodeId = 31, SeasonNumber = 3, EpisodeNumber = 1, Title = "b", Monitored = next });
        db.SonarrSeriesRecords.Add(record);
        db.SaveChanges();
        return record;
    }

    private static string State(JsonObject show) => $"{show["monitored"]} {show["monitorNewItems"]} {string.Join(",", show["seasons"]!.AsArray().Where(s => s!["monitored"]!.GetValue<bool>()).Select(s => s!["seasonNumber"]))}";

    private SonarrSeriesRecord Stored(int id)
    {
        using var db = _factory.CreateDbContext();
        return db.SonarrSeriesRecords.Single(s => s.Id == id);
    }

    private bool EpisodeMonitored(int season)
    {
        using var db = _factory.CreateDbContext();
        return db.SonarrEpisodeRecords.Single(e => e.SeasonNumber == season).Monitored;
    }

    [Fact]
    public async Task UnmonitoringTheNextSeasonsChangesNothingElseAndCanBeUndone()
    {
        var show = Show();
        var url = _shows.Keys.Single();
        var before = _shows[url].DeepClone();

        var undo = await _service.UnmonitorAsync(show);

        Assert.Equal("true none 0,1,2", State(_shows[url]));
        var sent = _sent.Single().Body.DeepClone().AsObject();
        sent["monitorNewItems"] = "all";
        sent["seasons"]![3]!["monitored"] = true;
        Assert.True(JsonNode.DeepEquals(before, sent));
        Assert.False(Stored(show.Id).WillDownloadMore);
        Assert.True(Stored(show.Id).Monitored);
        Assert.Equal((true, false), (EpisodeMonitored(1), EpisodeMonitored(3)));

        // Undo only touches what was changed, not what someone else changed in between.
        _shows[url]["qualityProfileId"] = 9;
        await undo();
        Assert.Equal("true all 0,1,2,3", State(_shows[url]));
        Assert.Equal(9, _shows[url]["qualityProfileId"]!.GetValue<int>());
        Assert.True(Stored(show.Id).WillDownloadMore);
        Assert.True(EpisodeMonitored(3));
    }

    [Fact]
    public async Task SeveralShowsStopAtOnceAndOneThatCanNotIsLeftOut()
    {
        // The same address in two Sonarrs, but not the same show.
        var first = Show();
        var second = Show(instance: 2);
        _shows["http://s2/api/v3/series/7"]["tvdbId"] = 71;
        using (var db = _factory.CreateDbContext()) { db.SonarrSeriesRecords.Single(s => s.Id == second.Id).TvdbId = 71; db.SaveChanges(); }
        second = Stored(second.Id);

        var all = await _service.ForAllAsync([first, second], s => _service.UnmonitorAsync(s, wholeShow: true));
        Assert.Equal(2, all.Changed);
        Assert.Empty(all.Left);
        Assert.All(_shows.Values, s => Assert.Equal("false none 0,1,2", State(s)));
        await all.Undo();
        Assert.All(_shows.Values, s => Assert.Equal("true all 0,1,2,3", State(s)));

        _failing = "http://s1";
        var some = await _service.ForAllAsync([first, second], s => _service.UnmonitorAsync(s, wholeShow: true));
        Assert.Equal((1, "The app could not be reached."), (some.Changed, Assert.Single(some.Left)));
        Assert.Equal(["true all 0,1,2,3", "false none 0,1,2"], _shows.OrderBy(s => s.Key).Select(s => State(s.Value)));
        await some.Undo();

        _failing = "http://s";
        await Assert.ThrowsAsync<HttpRequestException>(() => _service.ForAllAsync([first, second], s => _service.UnmonitorAsync(s, wholeShow: true)));
        Assert.All(_shows.Values, s => Assert.Equal("true all 0,1,2,3", State(s)));
    }

    [Fact]
    public async Task ASeasonThatIsAiringStaysMonitored()
    {
        var show = Show(airing: "2030-01-01T00:00:00Z");
        await _service.UnmonitorAsync(show);
        Assert.Equal("true none 0,1,2", State(_shows.Values.Single()));
        Assert.Equal(("Season 2 still airing", false), (Stored(show.Id).MonitoringSteps, Stored(show.Id).CanUnmonitorNext));
    }

    [Fact]
    public async Task AShowInTwoSonarrsStopsInBoth()
    {
        var show = Show();
        Show(instance: 2);
        await (await _service.UnmonitorAsync(show, wholeShow: true))();
        Assert.All(_shows.Values, s => Assert.Equal("true all 0,1,2,3", State(s)));

        // Neither changes when one fails.
        _failing = "http://s2";
        await Assert.ThrowsAsync<HttpRequestException>(() => _service.UnmonitorAsync(show, wholeShow: true));
        Assert.All(_shows.Values, s => Assert.Equal("true all 0,1,2,3", State(s)));

        _failing = null;
        await _service.UnmonitorAsync(show, wholeShow: true);
        Assert.All(_shows.Values, s => Assert.Equal("false none 0,1,2", State(s)));
    }

    [Fact]
    public async Task MonitoringAShowIncludesASeasonThatIsAnnouncedAlready()
    {
        var show = Show(monitored: false, newItems: "none", next: false);
        var undo = await _service.MonitorAsync(show);
        Assert.Equal("true all 0,1,2,3", State(_shows.Values.Single()));
        Assert.True(Stored(show.Id).WillDownloadMore);
        await undo();
        Assert.Equal("false none 0,1,2", State(_shows.Values.Single()));
    }

    [Fact]
    public async Task AnotherShowUnderTheSameNumberIsLeftAlone()
    {
        var show = Show();
        _shows.Values.Single()["tvdbId"] = 71;
        await Assert.ThrowsAsync<MonitoringStoppedException>(() => _service.UnmonitorAsync(show));
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task AMovieOnlySendsWhetherItIsMonitored()
    {
        RadarrMovieRecord Movie(int instance) => new() { RadarrMovieId = 4 + instance, RadarrInstanceId = instance, Title = "Up", Path = "/m/Up", TmdbId = 1, Monitored = true, FileId = 1 };
        foreach (var i in new[] { 1, 2 }) _shows[$"http://r{i}/api/v3/movie/{4 + i}"] = JsonNode.Parse("""{"id":5,"title":"Up","tmdbId":1,"monitored":true,"movieFile":{"id":1}}""")!.AsObject();
        List<RadarrMovieRecord> movies = [Movie(1), Movie(2)];
        using (var db = _factory.CreateDbContext())
        {
            db.RadarrInstances.Add(new RadarrInstance { Id = 2, Name = "4K", Url = "http://r2", ApiKey = "k" });
            db.RadarrMovieRecords.AddRange(movies);
            db.SaveChanges();
        }

        var undo = await _service.UnmonitorAsync(movies);

        Assert.Equal([("http://r1/api/v3/movie/editor", """{"movieIds":[5],"monitored":false}"""), ("http://r2/api/v3/movie/editor", """{"movieIds":[6],"monitored":false}""")],
            _sent.Select(s => (s.Url, s.Body.ToJsonString())));
        using (var db = _factory.CreateDbContext()) Assert.All(db.RadarrMovieRecords, m => Assert.False(m.Monitored));
        await undo();
        using (var db = _factory.CreateDbContext()) Assert.All(db.RadarrMovieRecords, m => Assert.True(m.Monitored));
    }

    // What Sonarr says changed after the page was shown, and the change that was asked for no longer fits.
    [Theory]
    [InlineData("season 3 was turned off")]
    [InlineData("season 3 got files")]
    [InlineData("season 4 was announced")]
    [InlineData("new seasons were turned off")]
    [InlineData("the show was turned off")]
    public async Task AChangeInSonarrAfterTheSyncStopsItAndUpdatesWhatIsShown(string change)
    {
        var show = Show();
        var live = _shows.Values.Single();
        var seasons = live["seasons"]!.AsArray();
        if (change.StartsWith("season 3 was")) seasons[3]!["monitored"] = false;
        if (change.StartsWith("season 3 got")) seasons[3]!["statistics"]!["episodeFileCount"] = 2;
        if (change.StartsWith("season 4")) seasons.Add(JsonNode.Parse("""{"seasonNumber":4,"monitored":true}"""));
        if (change.StartsWith("new")) live["monitorNewItems"] = "none";
        if (change.StartsWith("the show")) live["monitored"] = false;

        var stopped = await Assert.ThrowsAsync<MonitoringStoppedException>(() => _service.UnmonitorAsync(show));

        Assert.Contains("changed in Sonarr after the last sync", stopped.Message);
        Assert.Empty(_sent);
        // The page shows what Sonarr has now, and from there it works.
        var stored = Stored(show.Id);
        Assert.True(stored.HasMonitoring(System.Text.Json.JsonSerializer.Deserialize<SonarrSeriesResource>(live)!));
        await _service.UnmonitorAsync(stored);
        Assert.False(Stored(show.Id).WillDownloadMore);
    }

    [Fact]
    public async Task APageThatIsOlderThanTheLastSyncStopsToo()
    {
        var seen = Show();
        _shows.Values.Single()["seasons"]![3]!["monitored"] = false;
        using (var db = _factory.CreateDbContext())
        {
            db.SonarrSeriesRecords.Single().SetMonitoring(System.Text.Json.JsonSerializer.Deserialize<SonarrSeriesResource>(_shows.Values.Single())!);
            db.SaveChanges();
        }
        await Assert.ThrowsAsync<MonitoringStoppedException>(() => _service.UnmonitorAsync(seen));
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task UndoStopsWhenSomeoneChangedItInBetween()
    {
        var undo = await _service.UnmonitorAsync(Show());
        _shows.Values.Single()["monitored"] = false;
        await Assert.ThrowsAsync<MonitoringStoppedException>(() => undo());
        Assert.Single(_sent);
    }

    [Fact]
    public async Task ARequestForTheSeasonStopsIt()
    {
        var show = Show();
        using (var db = _factory.CreateDbContext()) { var config = db.AppConfigs.Single(); (config.SeerUrl, config.SeerApiKey) = ("http://seer", "k"); db.SaveChanges(); }
        SeerRequest Request(int season, int status = 2, int tvdb = 70) => new() { Status = status, RequestedBy = new() { DisplayName = "Alex" }, Media = new() { MediaType = "tv", TvdbId = tvdb }, Seasons = [new() { SeasonNumber = season, Status = status }] };
        void Open(params SeerRequest[] requests) => _seer.Setup(s => s.GetOpenRequestsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([.. requests]);

        Open(Request(3));
        Assert.Equal("Nothing was changed: Alex requested season 3 of Show in Seer.", (await Assert.ThrowsAsync<MonitoringStoppedException>(() => _service.UnmonitorAsync(show))).Message);
        _seer.Setup(s => s.GetOpenRequestsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException());
        await Assert.ThrowsAsync<MonitoringStoppedException>(() => _service.UnmonitorAsync(show));
        // For several shows, it is only waited for once.
        _seer.Invocations.Clear();
        await Assert.ThrowsAsync<MonitoringStoppedException>(() => _service.ForAllAsync([show, show], s => _service.UnmonitorAsync(s)));
        Assert.Single(_seer.Invocations);
        Assert.Empty(_sent);

        // Another season, another show, and one that was declined.
        Open(Request(2), Request(3, tvdb: 71), Request(3, status: 3));
        await _service.UnmonitorAsync(show);
        Assert.Single(_sent);
    }

    [Fact]
    public async Task ARequestForAnAiringSeasonOnlyStopsTheWholeShow()
    {
        var show = Show(newItems: "all", next: false, airing: "2030-01-01T00:00:00Z");
        using (var db = _factory.CreateDbContext()) { var config = db.AppConfigs.Single(); (config.SeerUrl, config.SeerApiKey) = ("http://seer", "k"); db.SaveChanges(); }
        // Season 1 is complete, and Seer keeps its request approved.
        SeerRequest Request(int season) => new() { Status = 2, RequestedBy = new() { DisplayName = "Alex" }, Media = new() { MediaType = "tv", TvdbId = 70 }, Seasons = [new() { SeasonNumber = season, Status = 2 }] };
        void Open(params SeerRequest[] requests) => _seer.Setup(s => s.GetOpenRequestsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([.. requests]);

        Open(Request(1), Request(2));
        Assert.Equal("Nothing was changed: Alex requested season 2 of Show in Seer.", (await Assert.ThrowsAsync<MonitoringStoppedException>(() => _service.UnmonitorAsync(show, wholeShow: true))).Message);
        Assert.Empty(_sent);
        // The next seasons can stop, because the one that airs goes on.
        await (await _service.UnmonitorAsync(show))();
        Open(Request(1));
        await _service.UnmonitorAsync(Stored(show.Id), wholeShow: true);
        Assert.False(Stored(show.Id).Monitored);
    }

    [Fact]
    public async Task OpeningAShowForRequestsLeavesTheOtherSonarrAlone()
    {
        var show = Show(monitored: false, newItems: "none");
        Show(instance: 2);
        var undo = await _service.UnblockAsync(show);
        Assert.Equal("false none 0,1,2", State(_shows["http://s1/api/v3/series/7"]));
        Assert.Equal("true all 0,1,2,3", State(_shows["http://s2/api/v3/series/7"]));
        await undo();
        Assert.Equal("false none 0,1,2,3", State(_shows["http://s1/api/v3/series/7"]));
    }

    [Fact]
    public async Task UndoRestoresTheOthersWhenOneCanNot()
    {
        var show = Show();
        Show(instance: 2);
        var undo = await _service.UnmonitorAsync(show, wholeShow: true);
        _shows["http://s1/api/v3/series/7"]["monitored"] = true;
        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => undo());
        Assert.StartsWith("1 of 2 could not be put back: Show was changed in Sonarr", failed.Message);
        Assert.Equal("true all 0,1,2,3", State(_shows["http://s2/api/v3/series/7"]));
    }

    [Fact]
    public async Task AChangeThatCanNotBeReadBackCanStillBeUndone()
    {
        var show = Show();
        _failsAfterChange = true;
        var undo = await _service.UnmonitorAsync(show, wholeShow: true);
        Assert.False(Stored(show.Id).Monitored);
        Assert.Contains("Sonarr (TV): Show, show monitored → unmonitored, new seasons all → none, season 3 monitored → unmonitored", _log);
        _failsAfterChange = false;
        await undo();
        Assert.Equal("true all 0,1,2,3", State(_shows.Values.Single()));
        Assert.True(Stored(show.Id).Monitored);
    }

    [Fact]
    public async Task AnUndoThatWaitsForASyncDoesNotHoldUpOtherChanges()
    {
        var show = Show();
        var other = Show(instance: 2);
        using (var db = _factory.CreateDbContext()) { db.SonarrSeriesRecords.Single(s => s.Id == other.Id).TvdbId = other.TvdbId = 71; db.SaveChanges(); }
        _shows["http://s2/api/v3/series/7"]["tvdbId"] = 71;
        var undo = await _service.UnmonitorAsync(show);
        Task waiting;
        using (await SyncTurn.TakeAsync("sonarr 1", null, default))
        {
            waiting = undo();
            await _service.UnmonitorAsync(other).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(waiting.IsCompleted);
        }
        await waiting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("true all 0,1,2,3", State(_shows["http://s1/api/v3/series/7"]));
    }

    [Fact]
    public async Task NothingChangesDuringASync()
    {
        var show = Show(instance: 2);
        using (await SyncTurn.TakeAsync("sonarr 2", null, default))
            Assert.Contains("syncing", (await Assert.ThrowsAsync<MonitoringStoppedException>(() => _service.UnmonitorAsync(show))).Message);
        await _service.UnmonitorAsync(show);
        Assert.Single(_sent);
    }

    [Fact]
    public async Task AChangeThatIsNotKeptIsNotReportedAsDone()
    {
        var show = Show();
        _ignoresChanges = true;
        Assert.Contains("did not keep", (await Assert.ThrowsAsync<InvalidOperationException>(() => _service.UnmonitorAsync(show))).Message);
        Assert.True(Stored(show.Id).WillDownloadMore);
    }

    [Fact]
    public async Task AMovieThatIsGoneOrDifferentIsLeftAlone()
    {
        var movie = new RadarrMovieRecord { RadarrMovieId = 5, RadarrInstanceId = 1, Title = "Up", Path = "/m/Up", TmdbId = 1, Monitored = true, FileId = 1 };
        using (var db = _factory.CreateDbContext()) { db.RadarrMovieRecords.Add(movie); db.SaveChanges(); }
        Assert.Contains("not in Radarr any more", (await Assert.ThrowsAsync<MonitoringStoppedException>(() => _service.UnmonitorAsync([movie]))).Message);

        var live = _shows["http://r1/api/v3/movie/5"] = JsonNode.Parse("""{"id":5,"title":"Other","tmdbId":2,"monitored":true,"movieFile":{"id":1}}""")!.AsObject();
        Assert.Contains("another movie", (await Assert.ThrowsAsync<MonitoringStoppedException>(() => _service.UnmonitorAsync([movie]))).Message);

        (live["tmdbId"], live["monitored"]) = (1, false);
        Assert.Contains("changed in Radarr", (await Assert.ThrowsAsync<MonitoringStoppedException>(() => _service.UnmonitorAsync([movie]))).Message);
        using (var db = _factory.CreateDbContext()) Assert.False(db.RadarrMovieRecords.Single().Monitored);
        Assert.Empty(_sent);
    }
}
