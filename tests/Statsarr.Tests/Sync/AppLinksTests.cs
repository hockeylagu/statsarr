using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Sync;

public class AppLinksTests
{
    [Theory]
    [InlineData(null, "http://radarr:7878", true)]
    [InlineData("http://192.168.2.10:7878", "http://radarr:7878", false)]
    [InlineData(null, "192.168.2.10:7878", false)]
    [InlineData(null, "", false)]
    [InlineData(null, null, false)]
    public void AsksForAWebAddressOnlyWhenLinksNeedOne(string? webUrl, string? url, bool expected) =>
        Assert.Equal(expected, AppLinks.NeedsWebAddress(webUrl, url));

    [Theory]
    [InlineData(null, "192.168.1.10:7878", "http://192.168.1.10:7878")]
    [InlineData("", "https://radarr.example.com/base/", "https://radarr.example.com/base")]
    [InlineData(null, "http://localhost:7878", "http://localhost:7878")]
    [InlineData("192.168.1.10:7878", "http://radarr:7878", "http://192.168.1.10:7878")]
    [InlineData("http://tower:7878/", "http://radarr:7878", "http://tower:7878")]
    [InlineData(null, "http://user:secret@192.168.1.10:7878", "http://192.168.1.10:7878")]
    // Only other containers know these names.
    [InlineData(null, "http://radarr:7878", null)]
    [InlineData(null, "http://host.docker.internal:7878", null)]
    [InlineData(null, "", null)]
    [InlineData("javascript:alert(1)", "http://192.168.1.10:7878", null)]
    public void Base_IsAnAddressTheBrowserCanOpen(string? webUrl, string? url, string? expected) =>
        Assert.Equal(expected, AppLinks.Base(webUrl, url));

    [Fact]
    public void Titles_OpenInTheRightInstance()
    {
        var links = new AppLinks(
            new AppConfig { PlexUrl = "10.0.0.1:32400", PlexMachineId = "abc", TautulliUrl = "10.0.0.1:8181", SeerUrl = "10.0.0.1:5055" },
            [new() { Id = 1, Name = "HD", Url = "10.0.0.1:1" }, new() { Id = 2, Name = "4K", Url = "radarr-4k:7878", WebUrl = "10.0.0.1:2" }],
            [new() { Id = 1, Name = "TV", Url = "10.0.0.1:3" }],
            [new() { Id = 1, Name = "main", Url = "10.0.0.1:4" }, new() { Id = 2, Name = "vpn", Url = "gluetun:8080" }]);

        Assert.Equal("http://10.0.0.1:32400/web/index.html#!/server/abc/details?key=%2Flibrary%2Fmetadata%2F42", links.Plex("42"));
        Assert.Equal("http://10.0.0.1:2/movie/603", links.Radarr(new RadarrMovieRecord { RadarrInstanceId = 2, TmdbId = 603 }));
        Assert.Equal("http://10.0.0.1:3/series/the-office-us", links.Sonarr(new SonarrSeriesRecord { SonarrInstanceId = 1, TitleSlug = "the-office-us" }));
        Assert.Equal("http://10.0.0.1:4/#/torrent/ff00", links.Qbittorrent(new TorrentRecord { QbittorrentInstanceId = 1, Hash = "ff00" }));
        Assert.Equal("http://10.0.0.1:8181/info?rating_key=42", links.Tautulli("42"));
        Assert.Equal("http://10.0.0.1:5055/tv/7", links.Seer(new SeerRequestRecord { MediaType = "tv", TmdbId = 7 }));
    }

    [Fact]
    public void For_ListsEveryAppAndTorrentOfATitleOnce()
    {
        var links = new AppLinks(new AppConfig { PlexUrl = "10.0.0.1:32400", PlexMachineId = "abc" }, [],
            [new() { Id = 1, Name = "TV", Url = "10.0.0.1:3" }], [new() { Id = 1, Name = "main", Url = "10.0.0.1:4" }]);
        TorrentRecord pack = new() { QbittorrentInstanceId = 1, Hash = "aa", Name = "Pack", Category = "tv", State = "stoppedUP" }, seed = new() { QbittorrentInstanceId = 1, Hash = "bb", Name = "Pack", Category = "tv.cross-seed", State = "stalledUP" };
        MatchedMediaEntry Episode(int number) => new()
        {
            PlexEpisode = new() { PlexKey = $"{number}", ShowPlexKey = "show" }, Torrent = pack, LinkedTorrents = [pack, seed],
            SonarrEpisode = new() { Series = new() { SonarrInstanceId = 1, TitleSlug = "show" } }
        };
        var season = new MatchedMediaEntry { IsSeasonGroup = true, PlexEpisode = Episode(1).PlexEpisode, GroupedEntries = [Episode(1), Episode(2)] };

        Assert.Equal(["Plex", "Sonarr", $"qBittorrent: Pack · main · tv · {QbittorrentState.Label("stoppedUP")}", $"qBittorrent: Pack · main · tv.cross-seed · {QbittorrentState.Label("stalledUP")}"], links.For(season).Select(l => l.Name));
        Assert.EndsWith("metadata%2Fshow", links.For(season).First().Url);
        Assert.Equal([("tv", "Completed · ratio 0.00"), ("tv.cross-seed", "Seeding · ratio 0.00")], links.For(season).Select(l => l.Torrent).OfType<TorrentLink>().Select(t => (t.Label, t.Facts)));
        // A download that is in no other app.
        Assert.Equal([new AppLink("qBittorrent", "http://10.0.0.1:4/#/torrent/aa")], links.For(new MatchedMediaEntry { Torrent = pack }));
    }

    [Theory]
    [InlineData("Show.S01.1080p.WEB-A|Show.S02E10.Name.1080p.WEB-A.mkv|show.s02e02.1080p.WEB-A.mkv", "Season 01|S02E02|S02E10")]
    [InlineData("Film.2020.1080p.WEB-A|Film.2020.2160p.WEB-B", "1080p|4K")]
    [InlineData("Show.S01E01.1080p.WEB-A|Show.S01E01.1080p.WEB-B|Show.S01E02.1080p.WEB-A", "S01E01 · A|S01E01 · B|S01E02 · A")]
    [InlineData("Film.2020.1080p.WEB-A.mkv|Film.2020.1080p.WEB-A", "movies|movies")]
    [InlineData("Film 2020 1080p|Film.2020.1080p.WEB-A", "1080p|A")]
    [InlineData("Something|Film.2020.1080p.WEB-A", "1080p|Something")]
    public void TorrentLabels_SayWhatTellsThemApart(string names, string labels) =>
        Assert.Equal(labels.Split('|'), TorrentLabels.Of(names.Split('|').Select(n => new TorrentRecord { Name = n, Category = "movies" })).Select(t => t.Label));

    [Fact]
    public async Task WhereToDelete_ListsEveryPlaceOfAShow()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        SonarrSeriesRecord hd = new() { SonarrInstanceId = 1, SonarrSeriesId = 5, TvdbId = 70, Title = "Show", TitleSlug = "show" };
        using (var db = factory.CreateDbContext())
        {
            var config = db.AppConfigs.FirstOrDefault(c => c.Id == 1);
            if (config == null) db.AppConfigs.Add(config = new() { Id = 1 });
            (config.PlexUrl, config.PlexMachineId) = ("10.0.0.1:32400", "abc");
            db.SonarrInstances.AddRange(new() { Id = 1, Name = "TV", Url = "10.0.0.1:3" }, new() { Id = 2, Name = "French", Url = "sonarr-french:8989" });
            db.QbittorrentInstances.Add(new() { Id = 1, Name = "main", Url = "10.0.0.1:4" });
            db.SonarrSeriesRecords.AddRange(hd,
                new() { SonarrInstanceId = 2, SonarrSeriesId = 6, TvdbId = 70, Title = "Show", TitleSlug = "show" },
                new() { SonarrInstanceId = 1, SonarrSeriesId = 7, TvdbId = 71, Title = "Other", TitleSlug = "other" });
            db.SaveChanges();
        }
        TorrentRecord pack = new() { QbittorrentInstanceId = 1, Hash = "aa", Name = "Pack" }, single = new() { QbittorrentInstanceId = 1, Hash = "bb", Name = "Single" };
        MatchedMediaEntry Season(int number, params TorrentRecord[] torrents) => new()
        {
            IsSeasonGroup = true, SeasonNumber = number, FileName = $"Show - Season {number:D2}", SonarrSeries = hd, PlexEpisode = new() { PlexKey = $"{number}", ShowPlexKey = "9", SeasonNumber = number }, LinkedTorrents = [.. torrents]
        };
        var (first, second) = (Season(1, pack), Season(2, pack, single));
        var service = new AppLinkService(factory, new(factory), new());

        var all = await service.WhereToDeleteAsync([first, second], [], whole: true, []);
        Assert.Equal(["Sonarr TV", "Sonarr French", "qBittorrent Pack", "qBittorrent Single"], all.Select(p => $"{p.App} {p.Name}"));
        Assert.Equal("http://10.0.0.1:3/series/show", all[0].Url);
        // Listed all the same, because it has to be deleted there too.
        Assert.Null(all[1].Url);
        Assert.DoesNotContain(all, p => p.HasOthers);

        var one = await service.WhereToDeleteAsync([second], [first], whole: false, []);
        Assert.Equal(["Sonarr TV", "qBittorrent Pack", "qBittorrent Single"], one.Select(p => $"{p.App} {p.Name}"));
        Assert.Equal("Only season 2", one[0].Detail);
        Assert.Equal("Pack", Assert.Single(one, p => p.HasOthers).Name);

        // From the dashboard, where only the names and keys are known.
        TitleSummary Record(MatchedMediaEntry row) => new() { StableKey = RetentionPolicyService.Keys(row).First(), FileName = row.FileName, IsSeasonGroup = true, SeasonNumber = row.SeasonNumber };
        foreach (var season in new[] { first, second }) season.GroupedEntries = [new() { PlexEpisode = season.PlexEpisode, PlexEpisodeFile = new() { Size = 1 } }];
        MatchedMediaEntry[] matches = [first, second, new() { FileName = "Other" }];
        second.RetentionPolicy = RetentionPolicyType.Delete;
        Assert.Equal(one, await service.WhereToDeleteAsync(new CleanupItem(Record(second), [Record(second)]), matches));
        // The first one is not marked any more, so it stays.
        Assert.Equal(one, await service.WhereToDeleteAsync(new CleanupItem(Record(first), [Record(first), Record(second)]), matches));
        first.RetentionPolicy = RetentionPolicyType.Delete;
        Assert.Equal(all, await service.WhereToDeleteAsync(new CleanupItem(Record(first), [Record(first), Record(second)]), matches));
    }

    [Fact]
    public async Task WhereToDelete_ListsOneVersionOrEveryRadarrOfAMovie()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        RadarrMovieRecord hd = new() { RadarrInstanceId = 1, RadarrMovieId = 1, TmdbId = 603, Title = "Movie", FilePath = "/movies/a.mkv" };
        using (var db = factory.CreateDbContext())
        {
            db.RadarrInstances.AddRange(new() { Id = 1, Name = "HD", Url = "10.0.0.1:1" }, new() { Id = 2, Name = "4K", Url = "10.0.0.1:2" });
            db.RadarrMovieRecords.AddRange(hd, new() { RadarrInstanceId = 2, RadarrMovieId = 1, TmdbId = 603, Title = "Movie" });
            db.SaveChanges();
        }
        var service = new AppLinkService(factory, new(factory), new());
        List<MatchedMediaEntry> rows = [new() { FileName = "a.mkv", RadarrMovie = hd, PlexMovie = new() { PlexKey = "4" } }];

        Assert.Equal([("HD", "")], (await service.WhereToDeleteAsync(rows, [], whole: false, [])).Select(p => (p.Name, p.Detail)));
        Assert.Equal([("HD", ""), ("4K", "No file")], (await service.WhereToDeleteAsync(rows, [], whole: true, [])).Select(p => (p.Name, p.Detail)));
        // Another version that only Plex knows.
        rows.Add(new() { PlexMovie = new() { PlexKey = "4" } });
        Assert.Equal(["HD", "4K", "Plex"], (await service.WhereToDeleteAsync(rows, [], whole: true, [])).Select(p => p.Name));
        Assert.Equal([("Plex", "Only this version")], (await service.WhereToDeleteAsync([rows[1]], [], whole: false, [])).Select(p => (p.Name, p.Detail)));
    }

    [Fact]
    public void Titles_WithoutAKnownAddressHaveNoLink()
    {
        var links = new AppLinks(new AppConfig { PlexUrl = "10.0.0.1:32400" }, [], [new() { Id = 1, Name = "TV", Url = "10.0.0.1:3" }],
            [new() { Id = 2, Name = "vpn", Url = "gluetun:8080" }]);

        Assert.Null(links.Plex("42"));
        Assert.Null(links.Radarr(new RadarrMovieRecord { RadarrInstanceId = 1, TmdbId = 603 }));
        Assert.Null(links.Sonarr(new SonarrSeriesRecord { SonarrInstanceId = 1 }));
        Assert.Null(links.Sonarr(null));
        Assert.Null(links.Qbittorrent(new TorrentRecord { QbittorrentInstanceId = 2, Hash = "ff00" }));
        Assert.Null(links.Tautulli("42"));
        Assert.Null(links.Seer(new SeerRequestRecord { MediaType = "movie", TmdbId = 603 }));
    }
}
