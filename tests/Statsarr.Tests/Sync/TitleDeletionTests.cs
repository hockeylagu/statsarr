using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using Moq;
using MudBlazor.Services;
using Statsarr.Clients;
using Statsarr.Components.Shared;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Sync;

/// <summary>Against a stand-in that keeps what it was told to change. Nothing here reaches a real app.</summary>
[Collection(nameof(MonitoringServiceTests))]
public sealed class TitleDeletionTests : IDisposable
{
    private const string Episodes = "http://s1/api/v3/episode?seriesId=7&includeEpisodeFile=true", AllTorrents = "http://q1/api/v2/torrents/info?includeFiles=true",
        SecondTorrents = "http://q2/api/v2/torrents/info?includeFiles=true";
    private readonly string _root = Directory.CreateTempSubdirectory("statsarr-delete").FullName;
    private readonly string _data = Directory.CreateTempSubdirectory("statsarr-delete-data").FullName;
    private readonly TestDbContextFactory _factory;
    private readonly Dictionary<string, string> _answers = new()
    {
        ["http://r1/api/v3/system/status"] = """{"version":"5"}""", ["http://s1/api/v3/system/status"] = """{"version":"4"}""", ["http://q1/api/v2/app/webapiVersion"] = "2.11",
        ["http://r1/api/v3/movie/5"] = """{"id":5,"tmdbId":50,"title":"Up","monitored":true,"movieFile":{"id":9,"path":"/movies/Up/up.mkv"}}""",
        ["http://s1/api/v3/series/7"] = """{"id":7,"tvdbId":70,"monitored":true}""",
        [Episodes] = $"[{Episode(1, 1, 1)},{Episode(2, 1, 2)},{Episode(3, 2, 3)}]",
        [AllTorrents] = $"[{TorrentJson("aa", "a.mkv")},{TorrentJson("bb", "b.mkv")},{TorrentJson("cc", "b.mkv")}]"
    };
    /// <summary>Every request that changes something, with what was sent.</summary>
    private readonly List<string> _changes = [];
    private readonly TitleDeletion _deletion;
    private Action<string> _onChange = _ => { };
    private static Task<bool> Current() => Task.FromResult(true);

    private static string Episode(int id, int season, int file) =>
        $$"""{"id":{{id}},"seasonNumber":{{season}},"episodeNumber":{{id}},"monitored":true,"episodeFile":{"id":{{file}},"path":"/tv/{{file}}.mkv"} }""";
    private static string TorrentJson(string hash, string file) => $$"""{"hash":"{{hash}}","name":"{{hash}}","save_path":"/dl","content_path":"/dl/{{file}}","files":[{"name":"{{file}}"}]}""";

    public TitleDeletionTests()
    {
        _factory = TestDbContextFactory.CreateSqliteFile(Path.Combine(_data, "test.db"));
        var http = new HttpClient(new StubHttpMessageHandler(async (request, ct) =>
        {
            var url = Uri.UnescapeDataString(request.RequestUri!.ToString());
            if (request.Method != HttpMethod.Get)
            {
                var change = $"{request.Method} {url} {(request.Content == null ? "" : Uri.UnescapeDataString(await request.Content.ReadAsStringAsync(ct)))}".Trim();
                lock (_changes) { _changes.Add(change); _onChange(change); }
                return new(HttpStatusCode.OK);
            }
            lock (_changes)
            {
                if (url.Contains("/api/v2/torrents/info?hashes=")) return new(HttpStatusCode.OK) { Content = new StringContent(_answers.GetValueOrDefault("still there", "[]")) };
                return _answers.TryGetValue(url, out var answer) ? new(HttpStatusCode.OK) { Content = new StringContent(answer) } : new(HttpStatusCode.NotFound);
            }
        }));
        var (radarr, sonarr, qbit) = (new RadarrClient(http, NullLogger<RadarrClient>.Instance), new SonarrClient(http, NullLogger<SonarrClient>.Instance), new QbittorrentClient(http, NullLogger<QbittorrentClient>.Instance));
        _deletion = new(_factory, radarr, sonarr, qbit, new(_factory, radarr, sonarr, qbit, new PlexClient(http, NullLogger<PlexClient>.Instance), NullLogger<DeletionCheck>.Instance, new NoStore(), Mock.Of<IFileScannerService>()),
            new(_factory), new(), new NoStore(), NullLogger<TitleDeletion>.Instance) { Pause = TimeSpan.Zero };
        using var db = Db();
        db.AppConfigs.Single().RootScanFolder = _root;
        db.RadarrInstances.Add(new() { Id = 1, Name = "Movies", Url = "http://r1", ApiKey = "k" });
        db.SonarrInstances.Add(new() { Id = 1, Name = "TV", Url = "http://s1", ApiKey = "k" });
        db.QbittorrentInstances.Add(new() { Id = 1, Name = "main", Url = "http://q1" });
        db.RadarrMovieRecords.Add(new() { Id = 1, RadarrInstanceId = 1, RadarrMovieId = 5, TmdbId = 50, Title = "Up", FileId = 9, FilePath = "/movies/Up/up.mkv", Monitored = true });
        db.SonarrSeriesRecords.Add(new() { Id = 1, SonarrInstanceId = 1, SonarrSeriesId = 7, TvdbId = 70, Title = "Show" });
        db.SaveChanges();
    }

    private AppDbContext Db() => _factory.CreateDbContext();

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_root, true);
        Directory.Delete(_data, true);
    }

    private static readonly DeletePlace Movie = new("Radarr", "Movies", "", null) { InstanceId = 1, RecordId = 1, IsWhole = true, FileIds = [9] };
    private static readonly DeletePlace Show = new("Sonarr", "TV", "", null) { InstanceId = 1, RecordId = 1, IsWhole = true, FileIds = [1, 2, 3] };
    private static readonly DeletePlace FirstSeason = Show with { IsWhole = false, Episodes = [1, 2], FileIds = [1, 2] };
    private static DeletePlace Torrent(string hash) => new("qBittorrent", hash, "", null) { InstanceId = 1, Key = hash };

    private async Task<IReadOnlyDictionary<DeletePlace, PlaceResult>> DeleteAsync(DeletePlace[] chosen, params DeletePlace[] kept) =>
        (await _deletion.DeleteAsync("Title", [.. chosen, .. kept], chosen, Current)).Results;

    [Fact]
    public async Task AWholeMovieGoesWithItsFolder_AndLeavesStatsarr()
    {
        _onChange = _ => _answers.Remove("http://r1/api/v3/movie/5");
        Assert.Equal(PlaceState.Deleted, (await DeleteAsync([Movie]))[Movie].State);
        Assert.Equal(["DELETE http://r1/api/v3/movie/5?deleteFiles=true&addImportExclusion=false"], _changes);
        Assert.Empty(Db().RadarrMovieRecords);
    }

    [Fact]
    public async Task EachStepIsReportedBeforeItStarts_AndTheCheckIsTheLast()
    {
        _onChange = change => { if (change.Contains("/movie/5")) _answers.Remove("http://r1/api/v3/movie/5"); };
        var steps = new List<(string Text, int Done, int Total, int Changes)>();
        DeletePlace[] places = [Movie, Torrent("aa")];
        await _deletion.DeleteAsync("Up", places, places, Current, s => steps.Add((DeleteDialog.Describe(s), s.Done, s.Total, _changes.Count)));
        Assert.Equal([("Checking that nothing changed", 0, 3, 0), ("Deleting in Radarr (Movies)", 0, 3, 0), ("Deleting 1 torrent in qBittorrent", 1, 3, 1), ("Checking what is gone", 2, 3, 2)], steps);
    }

    [Fact]
    public async Task NothingIsDeletedWhenItIsNotWhatThePersonSawAnyMore()
    {
        DeletePlace[] places = [Movie, Torrent("aa")];
        await Assert.ThrowsAsync<DeletionStoppedException>(() => _deletion.DeleteAsync("Up", places, places, () => Task.FromResult(false)));
        Assert.Empty(_changes);
        // It does not hold up the next one.
        Assert.NotEmpty((await _deletion.DeleteAsync("Up", places, places, Current)).Results);
    }

    [Fact]
    public void OnlyWhatADeletionDoesIsCompared()
    {
        var torrent = Torrent("aa");
        DeletePlace[] seen = [Movie, torrent];
        Assert.True(TitleDeletion.IsCurrent(seen, [Movie, torrent with { Detail = "Stalled" }, Torrent("bb")], false));
        // A new reason to keep it stops it. One that was shown when it was chosen does not, nor does one that is gone.
        Assert.False(TitleDeletion.IsCurrent(seen, [Movie, torrent with { IsInUse = true }], false));
        Assert.False(TitleDeletion.IsCurrent([torrent with { IsInUse = true }], [torrent with { IsInUse = true, IsKept = true }], false));
        Assert.True(TitleDeletion.IsCurrent([torrent with { IsInUse = true, IsKept = true }], [torrent with { IsInUse = true }], false));
        Assert.False(TitleDeletion.IsCurrent(seen, [Movie, torrent with { HasOthers = true }], false));
        Assert.False(TitleDeletion.IsCurrent(seen, [Movie with { IsWhole = !Movie.IsWhole }, torrent], false));
        Assert.False(TitleDeletion.IsCurrent(seen, [], false));
        // After a try that deleted the movie, its torrent can be a title of its own. One that got another owner still stays.
        Assert.True(TitleDeletion.IsCurrent([torrent], [], true));
        Assert.False(TitleDeletion.IsCurrent([torrent], [torrent with { HasOthers = true }], true));
    }

    [Fact]
    public void ItIsStillTheSameDeletion_InAnyOrder_ButNotWithAnotherEpisodeOrFile()
    {
        bool IsSame(DeletePlace now) => TitleDeletion.IsCurrent([FirstSeason], [now], false);
        Assert.True(IsSame(FirstSeason with { Episodes = [2, 1], FileIds = [2, 1] }));
        // How it is shown and what the files are called say nothing about what goes.
        Assert.True(IsSame(FirstSeason with { Name = "Shows", Url = "http://tower.local", Contents = ["/tv/a.mkv"], FolderNames = [("/tv", "/data/tv")] }));
        Assert.False(IsSame(FirstSeason with { Episodes = [1, 2, 3] }));
        Assert.False(IsSame(FirstSeason with { Episodes = [1] }));
        Assert.False(IsSame(FirstSeason with { FileIds = [1, 4] }));
        Assert.False(IsSame(FirstSeason with { RecordId = 2 }));
        // The same title in the same app, so the state of one is the state of the other.
        Assert.Equal(FirstSeason, FirstSeason with { Episodes = [1, 2, 3] });
    }

    [Fact]
    public async Task OneVersionTakesOnlyItsFile_SoTheOthersInTheFolderStay()
    {
        var version = Movie with { IsWhole = false };
        _onChange = _ => _answers["http://r1/api/v3/movie/5"] = """{"id":5,"tmdbId":50,"monitored":false}""";
        Assert.Equal(PlaceState.Deleted, (await DeleteAsync([version]))[version].State);
        Assert.Equal(["PUT http://r1/api/v3/movie/editor {\"movieIds\":[5],\"monitored\":false}", "DELETE http://r1/api/v3/moviefile/9"], _changes);
    }

    [Theory]
    [InlineData("""{"id":5,"tmdbId":50,"monitored":true,"movieFile":{"id":10,"path":"/movies/Up/better.mkv"}}""", "other files")]
    [InlineData("""{"id":5,"tmdbId":51,"monitored":true,"movieFile":{"id":9,"path":"/movies/Up/up.mkv"}}""", "another movie")]
    public async Task WhatIsNotWhatThePersonSawStays_AndSoDoTheTorrents(string now, string why)
    {
        _answers["http://r1/api/v3/movie/5"] = now;
        var results = await DeleteAsync([Movie, Torrent("aa")]);
        Assert.Empty(_changes);
        if (why == "other files") Assert.Contains(why, results[Movie].Text);
    }

    [Theory]
    [InlineData("stoppedUP", "cross-seed, lts", "movies", true)]
    [InlineData("stoppedUP", "", "upload.cross-seed", true)]
    [InlineData("stalledUP", "", "movies", true)]
    // Its tracker has an error, so it seeds to nobody.
    [InlineData("stalledUP", "issue", "movies", false)]
    [InlineData("stoppedUP", "cross-seed", "movies", false)]
    public async Task ATorrentThatHasToStaySinceTheLastSyncKeepsTheTitle(string state, string tags, string category, bool stays)
    {
        using (var db = Db())
        {
            db.TorrentRecords.Add(new() { QbittorrentInstanceId = 1, Hash = "aa", Name = "aa", State = "stoppedUP", Category = "movies" });
            db.SaveChanges();
        }
        var now = TorrentJson("aa", "a.mkv").Replace("{\"hash\"", $"{{\"state\":\"{state}\",\"tags\":\"{tags}\",\"category\":\"{category}\",\"hash\"");
        (_answers["still there"], _answers[AllTorrents]) = ($"[{now}]", $"[{now}]");
        DeletePlace[] places = [Movie, Torrent("aa")];

        if (!stays)
        {
            await DeleteAsync(places);
            Assert.Equal(2, _changes.Count);
            return;
        }
        await Assert.ThrowsAsync<DeletionStoppedException>(() => DeleteAsync(places));
        Assert.Empty(_changes);
        // The list then shows why, before the next sync.
        var record = Db().TorrentRecords.Single();
        var listed = Assert.Single(await new AppLinkService(_factory, new(_factory), new()).WhereToDeleteAsync([new() { FileName = "Up", LinkedTorrents = [record] }], [], whole: true, []));
        Assert.False(listed.IsSuggested);

        // Who chooses it all the same saw that.
        await DeleteAsync([Movie, listed]);
        Assert.Equal(2, _changes.Count);
    }

    [Fact]
    public async Task ATorrentThatHasToStayWhileTheMovieGoesIsStillThere()
    {
        _onChange = _ => _answers["still there"] = _answers[AllTorrents] = $"[{TorrentJson("aa", "a.mkv").Replace("{\"hash\"", "{\"tags\":\"lts\",\"hash\"")},{TorrentJson("bb", "b.mkv")}]";
        var results = await DeleteAsync([Movie, Torrent("aa"), Torrent("bb")]);
        Assert.Contains("/movie/5", Assert.Single(_changes));
        Assert.Equal("Not deleted, because aa has to stay by now.", results[Torrent("aa")].Text);
    }

    [Theory]
    [InlineData("aa")]
    [InlineData("zz")]
    [InlineData("")]
    public async Task ATorrentThatHasToStayMeanwhileKeepsTheFilesItSharesWithAnotherQbittorrent(string stays)
    {
        string Json(string hash) => $"[{(hash == stays ? TorrentJson(hash, "a.mkv").Replace("{\"hash\"", "{\"tags\":\"lts\",\"hash\"") : TorrentJson(hash, "a.mkv"))}]";
        AddSecond("[]");
        _onChange = change =>
        {
            if (change.Contains("/movie/5")) (_answers[AllTorrents], _answers[SecondTorrents]) = (Json("aa"), Json("zz"));
            if (change.Contains("hashes=aa")) _answers[AllTorrents] = "[]";
        };
        await DeleteAsync([Movie, Torrent("aa"), Torrent("zz") with { InstanceId = 2 }]);
        Assert.Contains("/movie/5", _changes[0]);
        Assert.Equal(stays != "" ? [] : ["POST http://q1/api/v2/torrents/delete hashes=aa&deleteFiles=true", "POST http://q2/api/v2/torrents/delete hashes=zz&deleteFiles=true"], _changes.Skip(1));
    }

    [Fact]
    public async Task ATorrentThatCouldNotBeDeletedKeepsTheOneInAnotherQbittorrent()
    {
        AddSecond($"[{TorrentJson("zz", "a.mkv")}]");
        _onChange = _ => throw new HttpRequestException("down");
        var other = Torrent("zz") with { InstanceId = 2 };
        // Both are still there afterwards.
        _answers["still there"] = $"[{TorrentJson("aa", "a.mkv")},{TorrentJson("zz", "a.mkv")}]";
        var results = await DeleteAsync([Torrent("aa"), other]);
        Assert.Contains("hashes=aa", Assert.Single(_changes));
        Assert.Equal("Not deleted, because of the problem above", results[other].Text);
    }

    [Fact]
    public async Task NothingGoesWhenQbittorrentCannotBeChecked()
    {
        using (SyncTurn.TryTake("qbittorrent 1"))
        {
            var results = await DeleteAsync([Movie, Torrent("aa")]);
            Assert.Equal("Not deleted, because qBittorrent could not be checked", results[Movie].Text);
        }
        _answers.Remove("http://q1/api/v2/app/webapiVersion");
        await DeleteAsync([Movie, Torrent("aa")]);
        Assert.Empty(_changes);
    }

    [Fact]
    public async Task ASyncThatRunsStopsIt()
    {
        using (SyncTurn.TryTake("radarr 1")) Assert.Contains("syncing now", (await DeleteAsync([Movie, Torrent("aa")]))[Movie].Text);
        Assert.Empty(_changes);
    }

    [Fact]
    public async Task AnAppThatFailsKeepsTheTorrents()
    {
        _onChange = _ => throw new HttpRequestException(HttpRequestError.ConnectionError);
        var results = await DeleteAsync([Movie, Torrent("aa")]);
        Assert.Equal(PlaceState.Left, results[Movie].State);
        Assert.StartsWith("Can't reach Radarr", results[Movie].Text);
        Assert.DoesNotContain(_changes, c => c.Contains("torrents/delete"));
    }

    [Fact]
    public async Task AWrongAddressIsNotADeletedTitle_SoTheTorrentsStay()
    {
        foreach (var url in new[] { "http://r1/api/v3/movie/5", "http://r1/api/v3/system/status", "http://s1/api/v3/series/7", "http://s1/api/v3/system/status" }) _answers.Remove(url);
        Assert.Contains("not Radarr", (await DeleteAsync([Movie, Torrent("aa")]))[Movie].Text);
        Assert.Contains("not Sonarr", (await DeleteAsync([Show, Torrent("aa")]))[Show].Text);
        Assert.Empty(_changes);

        // Radarr itself says that it is gone.
        _answers["http://r1/api/v3/system/status"] = """{"version":"5"}""";
        await DeleteAsync([Movie, Torrent("aa")]);
        Assert.Equal(["POST http://q1/api/v2/torrents/delete hashes=aa&deleteFiles=true"], _changes);
    }

    [Fact]
    public async Task ASeasonGoesWithoutTheRestOfTheShow()
    {
        await DeleteAsync([FirstSeason]);
        Assert.Equal(["PUT http://s1/api/v3/episode/monitor {\"episodeIds\":[1,2],\"monitored\":false}", "DELETE http://s1/api/v3/episodefile/bulk {\"episodeFileIds\":[1,2]}"], _changes);
    }

    [Fact]
    public async Task AFileThatAlsoHasAnEpisodeThatStaysIsLeftAlone()
    {
        _answers[Episodes] = $"[{Episode(1, 1, 1)},{Episode(2, 1, 2)},{Episode(3, 2, 2)}]";
        Assert.Contains("episodes that stay", (await DeleteAsync([FirstSeason]))[FirstSeason].Text);
        Assert.Empty(_changes);
    }

    [Fact]
    public async Task AWholeShowGoesOnce_ButNotWithANewEpisode()
    {
        await DeleteAsync([Show]);
        Assert.Equal(["DELETE http://s1/api/v3/series/7?deleteFiles=true&addImportListExclusion=false"], _changes);

        _changes.Clear();
        _answers[Episodes] = $"[{Episode(1, 1, 1)},{Episode(4, 2, 4)}]";
        Assert.Contains("other files", (await DeleteAsync([Show]))[Show].Text);
        Assert.Empty(_changes);
    }

    [Fact]
    public async Task FilesThatAnotherTorrentSeedsStay()
    {
        var results = await DeleteAsync([Torrent("AA"), Torrent("bb")]);
        Assert.Equal(["POST http://q1/api/v2/torrents/delete hashes=bb&deleteFiles=false", "POST http://q1/api/v2/torrents/delete hashes=aa&deleteFiles=true"], _changes);
        Assert.Equal("Its files stay for another torrent", results[Torrent("bb")].Text);

        // Both go, so nobody needs the files.
        _changes.Clear();
        await DeleteAsync([Torrent("bb"), Torrent("cc")]);
        Assert.Equal(["POST http://q1/api/v2/torrents/delete hashes=bb|cc&deleteFiles=true"], _changes);
    }

    [Theory]
    // Both call it the same, and it is.
    [InlineData("/dl/movies", "Up/a.mkv", new[] { "/x/dl/movies/Up/a.mkv" }, false)]
    // The same folder under another name.
    [InlineData("/downloads", "Up/a.mkv", new[] { "/x/dl/movies/Up/a.mkv" }, false)]
    // Another folder under the same name.
    [InlineData("/dl/movies", "Up/a.mkv", new[] { "/x/dl/movies/Up/a.mkv", "/x/dl_2/movies/Up/a.mkv" }, true)]
    // A cross-seed has a path of its own.
    [InlineData("/dl/cross", "Up/a.mkv", new[] { "/x/dl/movies/Up/a.mkv", "/x/dl/cross/Up/a.mkv" }, true)]
    // Without the file in the scan nobody can tell.
    [InlineData("/dl/cross", "Up/a.mkv", new[] { "/x/dl/movies/Up/a.mkv" }, false)]
    [InlineData("/dl/cross", "Up/a.mkv", new string[0], false)]
    [InlineData("/dl/movies", "Up/other.mkv", new[] { "/x/dl/movies/Up/a.mkv" }, true)]
    public async Task FilesThatAnotherQbittorrentMaySeedStay(string folder, string file, string[] scanned, bool deletes)
    {
        static string Json(string hash, string folder, string file) => $$"""[{"hash":"{{hash}}","name":"{{hash}}","save_path":"{{folder}}","content_path":"{{folder}}/Up","files":[{"name":"{{file}}"}]}]""";
        AddSecond(Json("zz", folder, file));
        _answers[AllTorrents] = Json("aa", "/dl/movies", "Up/a.mkv");
        using (var db = Db())
        {
            db.FileRecords.AddRange(scanned.Select(path => new FileRecord { FilePath = path }));
            // Other files say what each one calls its folders.
            var other = scanned.Contains("/x/dl_2/movies/Up/a.mkv") ? "dl_2" : "dl";
            foreach (var (instance, disk) in new[] { (1, "dl"), (2, other) })
                foreach (var kind in new[] { "movies", "cross" })
                {
                    var names = Enumerable.Range(0, 20).Select(n => $"{instance}{kind}{n}/{n}.mkv").ToList();
                    db.TorrentRecords.Add(new() { QbittorrentInstanceId = instance, Hash = $"{instance}{kind}", SavePath = $"/dl/{kind}", Files = [.. names.Select(n => new TorrentFileRecord { TorrentHash = $"{instance}{kind}", Name = n })] });
                    db.FileRecords.AddRange(names.Select(n => new FileRecord { FilePath = $"/x/{disk}/{kind}/{n}" }));
                }
            db.TorrentRecords.AddRange(new() { QbittorrentInstanceId = 1, Hash = "aa", SavePath = "/dl/movies", Files = [new() { TorrentHash = "aa", Name = "Up/a.mkv" }] },
                new() { QbittorrentInstanceId = 2, Hash = "zz", SavePath = folder, Files = [new() { TorrentHash = "zz", Name = file }] });
            db.SaveChanges();
        }
        var results = await DeleteAsync([Torrent("aa")]);
        Assert.Equal([$"POST http://q1/api/v2/torrents/delete hashes=aa&deleteFiles={(deletes ? "true" : "false")}"], _changes);
        Assert.Equal(deletes ? "" : "Its files stay for another torrent", results[Torrent("aa")].Text);
    }

    [Fact]
    public async Task TorrentsOfTwoQbittorrentsGoWithTheirFiles_AndOneThatDoesNotAnswerStopsIt()
    {
        AddSecond(null);
        _answers["still there"] = _answers[AllTorrents];
        Assert.Contains("second may use the same files", (await DeleteAsync([Torrent("aa")]))[Torrent("aa")].Text);
        Assert.Empty(_changes);

        _answers.Remove("still there");
        _answers[SecondTorrents] = $"[{TorrentJson("zz", "a.mkv")}]";
        _onChange = change => { if (change.Contains("hashes=aa")) _answers[AllTorrents] = "[]"; };
        var other = Torrent("zz") with { InstanceId = 2 };
        var results = await DeleteAsync([Torrent("aa"), other]);
        Assert.Equal(["POST http://q1/api/v2/torrents/delete hashes=aa&deleteFiles=true", "POST http://q2/api/v2/torrents/delete hashes=zz&deleteFiles=true"], _changes);
        Assert.Equal(("", ""), (results[Torrent("aa")].Text, results[other].Text));
    }

    [Fact]
    public async Task TheDialogShowsWhatTheDeletionDoes()
    {
        // A pack and one of its files in one qBittorrent, the same file in the other, one that nothing shares, and two releases with the same path but another size.
        (int Instance, string Hash, int Size, string[] Files)[] torrents = [(1, "pack", 1, ["Show/1.mkv", "Show/2.mkv"]), (1, "one", 1, ["Show/1.mkv"]), (2, "two", 1, ["Show/2.mkv"]), (2, "alone", 2, ["Other/4.mkv"]), (1, "old", 3, ["Other/3.mkv"]), (1, "new", 4, ["Other/3.mkv"])];
        string Json(int instance) => $"[{string.Join(",", torrents.Where(t => t.Instance == instance).Select(t => $$"""{"hash":"{{t.Hash}}","save_path":"/dl","content_path":"/dl/{{t.Files[0]}}","files":[{{string.Join(",", t.Files.Select(f => $$"""{"name":"{{f}}","size":{{t.Size}}}"""))}}]}"""))}]";
        AddSecond(Json(2));
        _answers[AllTorrents] = Json(1);
        List<TorrentRecord> records = [.. torrents.Select(t => new TorrentRecord { QbittorrentInstanceId = t.Instance, Hash = t.Hash, Name = t.Hash, SavePath = "/dl", ContentPath = $"/dl/{t.Files[0]}", Files = [.. t.Files.Select(f => new TorrentFileRecord { TorrentHash = t.Hash, Name = f, Size = t.Size })] })];
        using (var db = Db())
        {
            db.TorrentRecords.AddRange(records);
            db.FileRecords.AddRange(torrents.SelectMany(t => t.Files.Select(f => new FileRecord { FilePath = $"/x/dl/{f}", Size = t.Size })).DistinctBy(f => f.FilePath));
            db.SaveChanges();
        }

        // Every choice, also when the title does not have the torrent that shares its files.
        for (var choice = 1; choice < 1 << torrents.Length; choice++)
        {
            var picked = records.Where((_, i) => (choice >> i & 1) == 1).ToList();
            var places = await new AppLinkService(_factory, new(_factory), new()).WhereToDeleteAsync([new() { FileName = "Show", LinkedTorrents = picked }], [], whole: true, []);
            var shown = TitleDeletion.Split(places, places, []).Going;
            _changes.Clear();
            await DeleteAsync([.. places]);
            var gone = _changes.Where(c => c.EndsWith("deleteFiles=true")).SelectMany(c => c.Split("hashes=")[1].Split('&')[0].Split('|')).SelectMany(hash => torrents.Single(t => t.Hash == hash).Files).Distinct();
            Assert.Equal(gone.Select(f => $"/x/dl/{f}").Order(StringComparer.Ordinal), shown.Order(StringComparer.Ordinal));
            // Nobody loses a file they still seed.
            Assert.Empty(gone.Intersect(torrents.Where(t => picked.All(p => p.Hash != t.Hash)).SelectMany(t => t.Files)));
            using var db = Db();
            db.TorrentRecords.RemoveRange(db.TorrentRecords);
            db.SaveChanges();
            db.TorrentRecords.AddRange(records.Select(r => new TorrentRecord { QbittorrentInstanceId = r.QbittorrentInstanceId, Hash = r.Hash, Name = r.Name, SavePath = r.SavePath, ContentPath = r.ContentPath, Files = [.. r.Files.Select(f => new TorrentFileRecord { TorrentHash = r.Hash, Name = f.Name, Size = f.Size })] }));
            db.SaveChanges();
        }
    }

    private void AddSecond(string? torrents)
    {
        using var db = Db();
        db.QbittorrentInstances.Add(new() { Id = 2, Name = "second", Url = "http://q2" });
        db.SaveChanges();
        _answers["http://q2/api/v2/app/webapiVersion"] = "2.11";
        if (torrents != null) _answers[SecondTorrents] = torrents;
    }

    [Fact]
    public async Task WithoutListsOfFiles_TheSameFolderCountsAsShared()
    {
        _answers[AllTorrents] = """[{"hash":"aa","save_path":"/dl","content_path":"/dl/Pack"},{"hash":"bb","save_path":"/dl","content_path":"/dl/Pack/one.mkv"},{"hash":"cc","save_path":"/dl","content_path":"/dl/Pack 2"}]""";
        await DeleteAsync([Torrent("aa")]);
        await DeleteAsync([Torrent("cc")]);
        Assert.Equal(["POST http://q1/api/v2/torrents/delete hashes=aa&deleteFiles=false", "POST http://q1/api/v2/torrents/delete hashes=cc&deleteFiles=true"], _changes);
    }

    [Fact]
    public async Task FilesOfAKeptTorrentAreNotLeftOver()
    {
        string Put(string folder)
        {
            Directory.CreateDirectory(Path.Combine(_root, folder));
            File.WriteAllText(Path.Combine(_root, folder, "up.mkv"), "x");
            return Path.Combine(_root, folder, "up.mkv");
        }
        var (library, download) = (Put("Up"), Put("dl"));
        var files = new DeletePlace(DeletePlace.Files, "Files", "", null) { OnDisk = [download, library], InPlex = ["/data/movies/Up/up.mkv"] };
        var kept = Torrent("aa") with { Contents = [download] };
        var results = (await _deletion.DeleteAsync("Up", [Movie, kept, files], [Movie], Current)).Results;
        Assert.Equal(PlaceState.Left, results[files].State);
        Assert.DoesNotContain(kept, results.Keys);

        File.Delete(library);
        results = (await _deletion.DeleteAsync("Up", [Movie, kept, files], [Movie], Current)).Results;
        Assert.Equal(PlaceState.Kept, results[files].State);
        // Without a kept torrent the same file is left over.
        results = (await _deletion.DeleteAsync("Up", [Movie, files], [Movie], Current)).Results;
        Assert.Equal(PlaceState.Left, results[files].State);
        Assert.True(File.Exists(download));

        // Nor when a torrent of another title still uses it.
        var shared = kept with { SharedWith = ["1 zz"] };
        Dictionary<DeletePlace, PlaceResult> after = new() { [shared] = new(PlaceState.Deleted, ""), [files] = new(PlaceState.Left) { Files = [download] } };
        Assert.Equal(new(PlaceState.Kept, "They stay for another torrent"), TitleDeletion.WithKept(after, [])[files]);
        after[files] = new(PlaceState.Left) { Files = [download, library] };
        Assert.Equal(PlaceState.Left, TitleDeletion.WithKept(after, [])[files].State);
    }

    [Fact]
    public void TheQuestionListsOnlyTheFilesThatGo()
    {
        var movie = Movie with { Folder = @"D:\movies\Up (2009)", Contents = [@"D:\movies\Up (2009)\up.mkv"] };
        var (own, one, two) = (Torrent("aa") with { Contents = [@"D:\dl\own\up.mkv"] }, Torrent("bb") with { Contents = [@"D:\dl\both\up.mkv"], SharedWith = ["1 cc"] }, Torrent("cc") with { Contents = [@"D:\dl\both\up.mkv"], SharedWith = ["1 bb"] });
        var files = new DeletePlace(DeletePlace.Files, "Files", "", null)
        {
            OnDisk = [@"D:\movies\Up (2009)\up.mkv", @"D:\movies\Up (2009)\extra.mkv", @"D:\movies-4k\Up (2009)\4k.mkv", @"D:\dl\own\up.mkv", @"D:\dl\both\up.mkv"]
        };
        DeletePlace[] places = [movie, own, one, two, files];

        // The torrent that stays has the same file as the one that goes.
        var (going, staying) = TitleDeletion.Split(places, [movie, own, one], []);
        Assert.Equal([@"D:\movies\Up (2009)\up.mkv", @"D:\movies\Up (2009)\extra.mkv", @"D:\dl\own\up.mkv"], going);
        Assert.Equal([@"D:\movies-4k\Up (2009)\4k.mkv", @"D:\dl\both\up.mkv"], staying);
        Assert.Equal([@"D:\movies-4k\Up (2009)\4k.mkv"], TitleDeletion.Split(places, [movie, own, one, two], []).Staying);
        // Afterwards the last torrent only takes what is still there.
        Assert.Equal([@"D:\dl\both\up.mkv"], TitleDeletion.Split(places, [two], [movie, own, one]).Going);
        Assert.Empty(TitleDeletion.Split(places, [], []).Going);

        // A pack also takes what the scan does not have for this title.
        var pack = Torrent("dd") with { Contents = [@"D:\dl\own\up.mkv", @"D:\dl\pack\other.mkv"] };
        Assert.Equal([@"D:\dl\own\up.mkv", @"D:\dl\pack\other.mkv"], TitleDeletion.Split([pack, files], [pack], []).Going);
        Assert.Equal([@"D:\dl\own\up.mkv", @"D:\dl\pack\other.mkv"], TitleDeletion.Split([pack], [pack], []).Going);
    }

    [Fact]
    public async Task AVersionThatRadarrDoesNotHaveIsNotDeletedThere_AndASeedingTorrentIsNotChosen()
    {
        var movie = Db().RadarrMovieRecords.Single();
        MatchedMediaEntry Version(string file, string state) => new()
        {
            FileName = file, RadarrMovie = movie, PlexMovie = new() { PlexKey = "4", Title = "Up" }, PlexFile = new() { FilePath = $"/movies/Up/{file}" },
            LinkedTorrents = [new() { QbittorrentInstanceId = 1, Hash = file, Name = file, State = state }]
        };
        var (own, extra) = (Version("up.mkv", "stalledUP"), Version("extra.mkv", "stoppedUP"));
        var links = new AppLinkService(_factory, new(_factory), new());

        var places = await links.WhereToDeleteAsync([extra], [own], whole: false, []);
        Assert.Equal(["qBittorrent", "Plex"], places.Select(p => p.App));
        Assert.True(places[0].IsSuggested);

        places = await links.WhereToDeleteAsync([own], [extra], whole: false, []);
        Assert.Equal(["Radarr", "qBittorrent"], places.Select(p => p.App));
        Assert.Equal((false, true), (places[0].IsWhole, places[0].IsSuggested));
        Assert.Equal([9], places[0].FileIds);
        Assert.False(places[1].IsSuggested);

        places = await links.WhereToDeleteAsync([own, extra], [], whole: true, []);
        Assert.Equal(["Radarr", "qBittorrent", "qBittorrent"], places.Select(p => p.App));
        Assert.True(places[0].IsWhole);
    }

    [Fact]
    public async Task TheFilesOfATorrentHaveTheFolderOfTheScan()
    {
        TorrentRecord torrent = new()
        {
            QbittorrentInstanceId = 1, Hash = "two", Name = "Up", SavePath = "/data/torrents/movies", State = "stoppedUP",
            Files = [new() { TorrentHash = "two", Name = "Up/up.mkv", Size = 90 }, new() { TorrentHash = "two", Name = "Up/up.nfo", Size = 5 }, new() { TorrentHash = "two", Name = "Up/new.srt", Size = 6 }]
        };
        using (var db = _factory.CreateDbContext())
        {
            db.TorrentRecords.Add(torrent);
            db.FileRecords.AddRange(
                new() { FilePath = @"D:\torrents_2\movies\Up\up.mkv", Size = 90, Identity = "a" },
                new() { FilePath = @"D:\torrents_2\movies\Up\up.nfo", Size = 5, Identity = "b" },
                // The same small file of another torrent.
                new() { FilePath = @"D:\torrents_2\movies\Other\new.srt", Size = 6, Identity = "c" });
            await db.SaveChangesAsync();
        }

        var places = await new AppLinkService(_factory, new(_factory), new()).WhereToDeleteAsync([new() { FileName = "Up", LinkedTorrents = [torrent] }], [], whole: true, []);

        // The scan has not seen the new one yet.
        Assert.Equal([@"D:\torrents_2\movies\Up\new.srt", @"D:\torrents_2\movies\Up\up.mkv", @"D:\torrents_2\movies\Up\up.nfo"], TitleDeletion.Split(places, places, []).Going.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("", "movies", true, "main · movies · Completed")]
    [InlineData("cross-seed, LTS", "movies", false, "main · movies · Completed · LTS")]
    [InlineData("", "upload", false, "main · upload · Completed")]
    [InlineData("", "upload.cross-seed", false, "main · upload.cross-seed · Completed")]
    [InlineData("mine", "movies", false, "main · movies · Completed · mine")]
    public async Task ATorrentToKeepIsNotChosen_AlsoWhenItIsStopped(string tags, string category, bool chosen, string detail)
    {
        TorrentRecord torrent = new() { QbittorrentInstanceId = 1, Hash = "aa", Name = "Up", State = "stoppedUP", Tags = tags, Category = category };
        DeletionRuleOptions rules = new();
        rules.KeepTorrentLabels.Add("mine");
        var place = Assert.Single(await new AppLinkService(_factory, new(_factory), rules).WhereToDeleteAsync([new() { FileName = "Up", LinkedTorrents = [torrent] }], [], whole: true, []));
        Assert.Equal((chosen, true, detail), (place.IsSuggested, place.CanDelete, place.Detail));
    }

    [Fact]
    public async Task APackWithAnotherTitleIsNotChosen_UnlessThatIsMarkedToo()
    {
        TorrentRecord Pack() => new() { QbittorrentInstanceId = 1, Hash = "pack", Name = "Trilogy", State = "stoppedUP" };
        MatchedMediaEntry Title(int tmdb) => new() { FileName = $"{tmdb}.mkv", RadarrMovie = new() { Id = tmdb, TmdbId = tmdb }, LinkedTorrents = [Pack()] };
        var (first, second) = (Title(50), Title(51));
        async Task<DeletePlace> PackAsync() => (await new AppLinkService(_factory, new(_factory), new()).WhereToDeleteAsync([first], [], whole: true, [first, second])).Single(p => p.App == "qBittorrent");

        Assert.Equal((true, false), ((await PackAsync()).HasOthers, (await PackAsync()).IsSuggested));
        second.RetentionPolicy = RetentionPolicyType.Delete;
        Assert.Equal((false, true), ((await PackAsync()).HasOthers, (await PackAsync()).IsSuggested));
    }

    [Theory]
    [InlineData(false, null, false)] // A torrent leaves nothing behind.
    [InlineData(true, ".RecycleBin", false)]
    [InlineData(true, "manager/.RecycleBin", false)] // Somewhere else, but the last scan found files in it.
    [InlineData(true, "bin", true)] // Not known as a recycle bin, so a scan has to find out.
    public async Task TheDeletedFilesAreReadRightAway(bool library, string? bin, bool waits)
    {
        string At(params string[] parts) => Path.Combine([_root, .. parts.SelectMany(p => p.Split('/'))]);
        var elsewhere = bin?.Contains('/') == true;
        var place = elsewhere ? At("torrents", bin!) : At("media", bin ?? "");
        Directory.CreateDirectory(At("media", "Up"));
        if (elsewhere) Directory.CreateDirectory(place);
        var (file, other) = (At("media", "Up", "up.mkv"), elsewhere ? Path.Combine(place, "other.mkv") : At("media", "other.mkv"));
        File.WriteAllText(file, "x");
        File.WriteAllText(other, "y");
        using (var db = Db())
        {
            db.FileRecords.AddRange(new FileRecord { FilePath = file, Size = 1, Identity = "1" }, new FileRecord { FilePath = other, Size = 1, Identity = "2" });
            db.SaveChanges();
        }
        using var provider = new ServiceCollection().AddScoped(_ => Db()).AddSingleton(new GoneFiles(_factory)).BuildServiceProvider();
        var scanner = Parts.Scanner(provider);
        var http = new HttpClient(new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))));
        var check = new DeletionCheck(_factory, new RadarrClient(http, NullLogger<RadarrClient>.Instance), new SonarrClient(http, NullLogger<SonarrClient>.Instance),
            new QbittorrentClient(http, NullLogger<QbittorrentClient>.Instance), new PlexClient(http, NullLogger<PlexClient>.Instance), NullLogger<DeletionCheck>.Instance, new NoStore(), scanner);

        if (bin == null) File.Delete(file);
        else
        {
            Directory.CreateDirectory(place);
            Directory.Move(At("media", "Up"), Path.Combine(place, "Up"));
        }
        var files = new DeletePlace(DeletePlace.Files, "Files", "", null) { OnDisk = [file] };
        Assert.Equal(PlaceState.Deleted, (await check.CheckAsync([files], library: library)).Results[files].State);

        string[] expected = waits ? [file] : bin == null ? [] : [Path.Combine(place, "Up", "up.mkv")];
        Assert.Equal(expected.Append(other).Order(), Db().FileRecords.Select(f => f.FilePath).ToList().Order());
    }

    [Theory]
    [InlineData("sonarr", "Sonarr")]
    [InlineData("Sonarr 4K", "Sonarr 4K")]
    [InlineData("TV", "Sonarr (TV)")]
    public void TheAppIsNamedOnce(string instance, string expected) => Assert.Equal(expected, DeleteDialog.NameOf(Show with { Name = instance }));

    [Fact]
    public void EachPlaceSaysWhatGoesThere()
    {
        Assert.Equal("Whole movie, with its folder", DeleteDialog.SummaryOf(Movie));
        Assert.Equal("Only this file. The movie stays, unmonitored.", DeleteDialog.SummaryOf(Movie with { IsWhole = false }));
        Assert.Equal("Whole show, with its folder", DeleteDialog.SummaryOf(Show with { Detail = "Whole show" }));
        Assert.Equal("Only season 1, no longer monitored after", DeleteDialog.SummaryOf(FirstSeason with { Detail = "Only season 1" }));
        Assert.Equal("Only these episodes, no longer monitored after", DeleteDialog.SummaryOf(FirstSeason));
    }

    [Fact]
    public async Task FilesAreListedBelowTheirFolder_WithoutTheRoot()
    {
        var config = new Mock<IAppConfigService>();
        config.Setup(c => c.GetConfigAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new AppConfig { RootScanFolder = "/data" });
        await using var services = new ServiceCollection().AddLogging().AddMudServices().AddSingleton(Mock.Of<IJSRuntime>()).AddSingleton(config.Object).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        Task<string> DrawAsync(bool collapse) => renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<FilePaths>(ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(FilePaths.Paths)] = new[] { "/data/tv/Up/1.mkv", "/data/tv/Up/2.mkv", "/data2/tv/3.mkv" }, [nameof(FilePaths.Collapse)] = collapse,
            [nameof(FilePaths.Apps)] = new[] { (App: "Plex", Path: "/tv/Up") }.ToLookup(_ => "/data/tv/Up")
        }))).ToHtmlString());
        string[] texts = [.. System.Text.RegularExpressions.Regex.Matches(await DrawAsync(false), ">([^<>]+)<").Select(m => m.Groups[1].Value.Trim()).Where(t => t != "")];
        Assert.Equal(["tv/Up", "1.mkv", "2.mkv", "/data2/tv", "3.mkv"], texts);

        // Only a folder with several files closes.
        var closed = await DrawAsync(true);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(closed, "aria-expanded=\"false\""));
        Assert.Contains("2 files", closed);
        // What the apps call it is in what opens, not in a tooltip that a phone can't show.
        Assert.Matches("(?s)mud-collapse.*Plex: /tv/Up.*1\\.mkv", closed);
    }
}
