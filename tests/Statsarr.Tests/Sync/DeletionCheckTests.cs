using System.Net;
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

/// <summary>Against stand-ins that answer what is in <see cref="_answers"/>, and "not found" to the rest.</summary>
[Collection(nameof(MonitoringServiceTests))]
public sealed class DeletionCheckTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("statsarr-check").FullName;
    private readonly string _data = Directory.CreateTempSubdirectory("statsarr-check-data").FullName;
    private readonly TestDbContextFactory _factory;
    private readonly Dictionary<string, string> _answers = new()
    {
        ["http://r1/api/v3/system/status"] = """{"version":"5"}""", ["http://s1/api/v3/system/status"] = """{"version":"4"}""",
        ["http://q1/api/v2/app/webapiVersion"] = "2.11", ["http://plex/identity"] = """{"MediaContainer":{"machineIdentifier":"m"}}"""
    };
    private readonly List<string> _asked = [];
    private readonly HashSet<string> _down = [];
    private readonly DeletionCheck _check;

    public DeletionCheckTests()
    {
        // The apps are asked at the same time.
        _factory = TestDbContextFactory.CreateSqliteFile(Path.Combine(_data, "test.db"));
        var http = new HttpClient(new StubHttpMessageHandler((request, _) =>
        {
            var url = Uri.UnescapeDataString(request.RequestUri!.ToString());
            lock (_asked) _asked.Add(url);
            if (_down.Any(url.StartsWith)) throw new HttpRequestException(HttpRequestError.ConnectionError);
            return Task.FromResult(_answers.TryGetValue(url, out var answer) ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer) } : new(HttpStatusCode.NotFound));
        }));
        _check = new(_factory, new RadarrClient(http, NullLogger<RadarrClient>.Instance), new SonarrClient(http, NullLogger<SonarrClient>.Instance),
            new QbittorrentClient(http, NullLogger<QbittorrentClient>.Instance), new PlexClient(http, NullLogger<PlexClient>.Instance), NullLogger<DeletionCheck>.Instance, new NoStore(), Mock.Of<IFileScannerService>());
        using var db = Db();
        var config = db.AppConfigs.Single();
        (config.PlexUrl, config.PlexToken, config.RootScanFolder, config.FileScannerLastSync) = ("http://plex", "t", _root, DateTime.UtcNow);
        db.RadarrInstances.Add(new() { Id = 1, Name = "Movies", Url = "http://r1", ApiKey = "k", LastSync = DateTime.UtcNow });
        db.SonarrInstances.Add(new() { Id = 1, Name = "TV", Url = "http://s1", ApiKey = "k", LastSync = DateTime.UtcNow });
        db.QbittorrentInstances.Add(new() { Id = 1, Name = "main", Url = "http://q1" });
        db.RadarrMovieRecords.AddRange(new() { Id = 1, RadarrInstanceId = 1, RadarrMovieId = 5, TmdbId = 50, Title = "Up", FileId = 9, FilePath = "/up.mkv", Monitored = true },
            new() { Id = 2, RadarrInstanceId = 1, RadarrMovieId = 6, TmdbId = 60, Title = "Heat" });
        db.SonarrSeriesRecords.Add(new() { Id = 1, SonarrInstanceId = 1, SonarrSeriesId = 7, TvdbId = 70, Title = "Show" });
        db.SonarrEpisodeRecords.AddRange(Enumerable.Range(1, 3).Select(n => new SonarrEpisodeRecord { SonarrSeriesRecordId = 1, SonarrEpisodeId = n, SeasonNumber = n == 3 ? 2 : 1, EpisodeNumber = n, FileId = n, FilePath = $"/{n}.mkv" }));
        db.TorrentRecords.AddRange(new() { QbittorrentInstanceId = 1, Hash = "aa", Name = "A", Files = [new() { TorrentHash = "aa", Name = "a.mkv" }] }, new() { QbittorrentInstanceId = 1, Hash = "bb", Name = "B" });
        db.SaveChanges();
    }

    private AppDbContext Db() => _factory.CreateDbContext();

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_root, true);
        Directory.Delete(_data, true);
    }

    private static readonly DeletePlace Movie = new("Radarr", "Movies", "", null) { InstanceId = 1, RecordId = 1 };
    private static readonly DeletePlace Show = new("Sonarr", "TV", "", null) { InstanceId = 1, RecordId = 1, IsWhole = true };
    private static readonly DeletePlace FirstSeason = new("Sonarr", "TV", "", null) { InstanceId = 1, RecordId = 1, Episodes = [1, 2] };
    private static DeletePlace Torrent(string hash) => new("qBittorrent", hash, "", null) { InstanceId = 1, Key = hash };

    private async Task<PlaceResult> CheckAsync(DeletePlace place) => (await _check.CheckAsync([place])).Results[place];

    [Fact]
    public async Task ADeletedMovieLeavesStatsarrToo_AndNothingElseIsAsked()
    {
        var (results, changed) = await _check.CheckAsync([Movie]);

        Assert.True(changed);
        Assert.Equal(PlaceState.Deleted, results[Movie].State);
        Assert.Equal(["http://r1/api/v3/movie/5", "http://r1/api/v3/system/status"], _asked);
        using var db = Db();
        Assert.Equal("Heat", db.RadarrMovieRecords.Single().Title);
        var removed = db.RemovedTitles.Single();
        Assert.Equal(("tmdb:50", "Up", "Movies", true), (removed.Key, removed.Title, removed.Instance, removed.HadFiles));
        // Checked again, it is still gone and not removed twice.
        Assert.Equal(PlaceState.Deleted, (await CheckAsync(Movie)).State);
        Assert.Single(Db().RemovedTitles);
    }

    [Fact]
    public async Task AWrongAddressIsNotADeletedMovie()
    {
        _answers.Remove("http://r1/api/v3/system/status");
        Assert.Equal(PlaceState.Unknown, (await CheckAsync(Movie)).State);
        Assert.Equal(2, Db().RadarrMovieRecords.Count());
        Assert.Empty(Db().RemovedTitles);
    }

    [Theory]
    [InlineData(true, """,{"id":9,"path":"/up.mkv"}""", PlaceState.Left, "1 file left")]
    [InlineData(true, "", PlaceState.Left, "No files, but still monitored")]
    [InlineData(false, "", PlaceState.Deleted, "Still listed, without files")]
    public async Task AMovieThatIsStillListed(bool monitored, string file, PlaceState state, string text)
    {
        _answers["http://r1/api/v3/movie/5"] = $$"""{"id":5,"tmdbId":50,"title":"Up","monitored":{{(monitored ? "true" : "false")}}{{(file == "" ? "" : ",\"movieFile\":" + file[1..])}}}""";
        Assert.Equal(new PlaceResult(state, text), await CheckAsync(Movie));
        var stored = Db().RadarrMovieRecords.Single(m => m.Id == 1);
        Assert.Equal((monitored, file == "" ? null : "/up.mkv"), (stored.Monitored, stored.FilePath));
    }

    [Fact]
    public async Task OnlyTheEpisodesThatGoCount()
    {
        _answers["http://s1/api/v3/series/7"] = """{"id":7,"tvdbId":70,"monitored":true}""";
        string Episode(int n, bool file) => $$"""{"id":{{n}},"seasonNumber":1,"episodeNumber":{{n}},"monitored":{{(n == 3 ? "true" : "false")}}{{(file ? $",\"episodeFile\":{{\"id\":{n},\"path\":\"/{n}.mkv\"}}" : "")}}}""";
        const string url = "http://s1/api/v3/episode?seriesId=7&includeEpisodeFile=true";

        _answers[url] = $"[{Episode(1, false)},{Episode(2, true)},{Episode(3, true)}]";
        Assert.Equal(new PlaceResult(PlaceState.Left, "1 file left"), await CheckAsync(FirstSeason));
        Assert.Equal(new PlaceResult(PlaceState.Left, "2 files left"), await CheckAsync(Show));

        // The season that stays has a file and is monitored, which says nothing about this one.
        _answers[url] = $"[{Episode(1, false)},{Episode(2, false)},{Episode(3, true)}]";
        Assert.Equal(PlaceState.Deleted, (await CheckAsync(FirstSeason)).State);
        Assert.Equal("/3.mkv", Db().SonarrEpisodeRecords.Single(e => e.FilePath != null).FilePath);
    }

    [Fact]
    public async Task ADeletedShowLeavesWithItsEpisodes()
    {
        Assert.Equal(PlaceState.Deleted, (await CheckAsync(Show)).State);
        Assert.Empty(Db().SonarrSeriesRecords);
        Assert.Empty(Db().SonarrEpisodeRecords);
        Assert.True(Db().RemovedTitles.Single().HadFiles);
    }

    [Fact]
    public async Task EachTorrentIsToldApart_AndAnAppThatIsDownDoesNotHoldUpTheOthers()
    {
        _down.Add("http://r1");
        _answers["http://q1/api/v2/torrents/info?hashes=aa|bb"] = """[{"hash":"BB","name":"B"}]""";
        var (results, _) = await _check.CheckAsync([Movie, Torrent("aa"), Torrent("bb")]);

        Assert.Equal([PlaceState.Unknown, PlaceState.Deleted, PlaceState.Left], new[] { Movie, Torrent("aa"), Torrent("bb") }.Select(p => results[p].State));
        Assert.StartsWith("Can't reach Radarr", results[Movie].Text);
        Assert.Equal("bb", Db().TorrentRecords.Single().Hash);
        Assert.Empty(Db().TorrentFileRecords);
        Assert.Equal(2, Db().RadarrMovieRecords.Count());
    }

    [Fact]
    public async Task ASyncThatRunsKeepsItsOwnRecords()
    {
        using (SyncTurn.TryTake("radarr 1"))
        {
            var (results, changed) = await _check.CheckAsync([Movie]);
            Assert.Equal((PlaceState.Deleted, false), (results[Movie].State, changed));
        }
        Assert.Equal(2, Db().RadarrMovieRecords.Count());
    }

    [Fact]
    public async Task PlexSaysWhichFilesOfATitleItStillHas()
    {
        using (var db = Db())
        {
            db.PlexMovieRecords.Add(new() { PlexKey = "4", Title = "Up", LibraryKey = "1", MediaFiles = [new() { FilePath = "/a.mkv" }, new() { FilePath = "/b.mkv" }] });
            db.SaveChanges();
        }
        var place = new DeletePlace("Plex", "Plex", "", null) { Key = "4", InPlex = ["/a.mkv"] };
        string Answer(params string[] files) => """{"MediaContainer":{"Metadata":[{"ratingKey":"4","Media":[FILES]}]}}""".Replace("FILES",
            string.Join(",", files.Select(f => """{"Part":[{"file":"PATH"}]}""".Replace("PATH", f))));
        _answers["http://plex/library/metadata/4"] = Answer("/a.mkv", "/b.mkv");
        Assert.Equal(new PlaceResult(PlaceState.Left, "1 file left"), await CheckAsync(place));
        _answers["http://plex/library/metadata/4"] = Answer("/b.mkv");
        Assert.Equal(PlaceState.Deleted, (await CheckAsync(place)).State);
        Assert.Equal("/b.mkv", Db().PlexMovieFileRecords.Single().FilePath);
    }

    [Fact]
    public async Task TheDiskSaysWhichFilesAreLeft_AndAScanStillHasToConfirmTheSpace()
    {
        var (here, gone) = (Path.Combine(_root, "here.mkv"), Path.Combine(_root, "gone.mkv"));
        File.WriteAllText(here, "x");
        using (var db = Db())
        {
            db.FileRecords.AddRange(new() { FilePath = here, LastScanned = DateTime.UtcNow }, new() { FilePath = gone, LastScanned = DateTime.UtcNow });
            db.SaveChanges();
        }
        var place = new DeletePlace(DeletePlace.Files, "Files", "", null) { OnDisk = [gone, here] };
        var left = await CheckAsync(place);
        Assert.Equal(PlaceState.Left, left.State);
        Assert.Equal([here], left.Files);
        Assert.Equal([gone], Db().FileRecords.AsNoTracking().Where(f => f.LastScanned == FileRecord.Gone).Select(f => f.FilePath));

        // A drive that is not connected looks empty.
        File.Delete(here);
        Assert.Equal(PlaceState.Unknown, (await CheckAsync(place)).State);

        // Plex still lists what is gone.
        File.WriteAllText(Path.Combine(_root, "other.mkv"), "x");
        using (var db = Db())
        {
            db.PlexMovieRecords.Add(new() { PlexKey = "4", Title = "Up", LibraryKey = "1", MediaFiles = [new() { FilePath = "/data/gone.mkv" }, new() { FilePath = "/data/other.mkv" }] });
            db.SaveChanges();
        }
        Assert.Equal(PlaceState.Deleted, (await CheckAsync(place with { InPlex = ["/data/gone.mkv"] })).State);
        Assert.Equal(["/data/gone.mkv"], Db().PlexMovieFileRecords.Where(f => f.IsGone).Select(f => f.FilePath));
    }

    [Fact]
    public async Task ThePlacesKnowWhatToAsk()
    {
        using (var db = Db())
        {
            db.PlexEpisodeRecords.Add(new() { PlexKey = "1", MediaFiles = [new() { FilePath = "/tv/one.mkv", Size = 1 }] });
            db.FileRecords.AddRange(new() { FilePath = "/data/tv/one.mkv", Size = 1, Identity = "1" }, new() { FilePath = "/data/torrents/one.mkv", Size = 1, Identity = "1" }, new() { FilePath = "/data/tv/three.mkv", Size = 3, Identity = "3" });
            db.SaveChanges();
        }
        var show = Db().SonarrSeriesRecords.Single();
        MatchedMediaEntry Season(int number, int episode, string file, int size) => new()
        {
            IsSeasonGroup = true, SeasonNumber = number, SonarrSeries = show, LinkedTorrents = [new() { QbittorrentInstanceId = 1, Hash = "aa", Name = "A" }],
            GroupedEntries = [new() { SonarrEpisode = Db().SonarrEpisodeRecords.Single(e => e.SonarrEpisodeId == episode), PlexEpisodeFile = new() { FilePath = $"/tv/{file}", Size = size } }]
        };
        var (first, second) = (Season(1, 1, "one.mkv", 1), Season(2, 3, "three.mkv", 3));

        var places = await new AppLinkService(_factory, new(_factory), new()).WhereToDeleteAsync([first], [second], whole: false, []);
        Assert.Equal(["Sonarr", "qBittorrent", "Files"], places.Select(p => p.App));
        Assert.Equal((1, 1, false), (places[0].InstanceId, places[0].RecordId, places[0].IsWhole));
        Assert.Equal([1], places[0].Episodes);
        Assert.Equal((1, "aa"), (places[1].InstanceId, places[1].Key));
        // Also under its name in the downloads, and not the file of the season that stays.
        Assert.Equal(["/data/torrents/one.mkv", "/data/tv/one.mkv"], places[2].OnDisk);
        Assert.Equal(["/tv/one.mkv"], places[2].InPlex);
    }
}
