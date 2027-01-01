using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Matching;

public class FileOriginsTests : IDisposable
{
    private static readonly DateTime Day = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly TestDbContextFactory _factory = TestDbContextFactory.CreateSqlite();

    public void Dispose() => _factory.Dispose();

    private void Save(params object[] records)
    {
        using var db = _factory.CreateDbContext();
        db.AddRange(records);
        db.SaveChanges();
    }

    private Task<List<FileOrigin>> LoadAsync(params MatchedMediaEntry[] rows) => new FileOrigins(_factory).LoadAsync(rows);

    [Theory]
    [InlineData("Rss", "Automatic")]
    [InlineData("Search", "Automatic")]
    // Seer can have asked for it, so it isn't always a person.
    [InlineData("UserInvokedSearch", "Searched")]
    [InlineData("InteractiveSearch", "Picked by hand")]
    [InlineData(null, null)]
    public async Task SaysWhereAMovieCameFromAndHowItWasChosen(string? source, string? how)
    {
        var movie = new RadarrMovieRecord { RadarrMovieId = 1, Title = "Up", TmdbId = 1, FileId = 5 };
        Save(new RadarrInstance { Name = "radarr", Url = "http://radarr", ApiKey = "key", MovieRecords = [movie], HistoryRecords =
            [
                new() { RadarrHistoryId = 1, RadarrMovieRecord = movie, EventType = ArrHistory.Grabbed, Quality = "Bluray-2160p", DownloadId = "A", SourcePath = "Up 2160p", Indexer = "Indexer (Prowlarr)", ReleaseSource = source, Date = Day.AddDays(1) },
                new() { RadarrHistoryId = 2, RadarrMovieRecord = movie, EventType = ArrHistory.Imported, Quality = "Bluray-2160p", DownloadId = "A", FileId = 5, Date = Day.AddDays(2) },
                // The file before it is gone.
                new() { RadarrHistoryId = 3, RadarrMovieRecord = movie, EventType = ArrHistory.Imported, Quality = "WEBDL-1080p", FileId = 4, Date = Day }
            ] });

        var origin = Assert.Single(await LoadAsync(new MatchedMediaEntry { RadarrMovie = movie }));

        Assert.Equal(("4K", DownloadReason.New, how, "Indexer"), (origin.What, origin.Reason, origin.How, origin.Where));
        Assert.Equal(["Up 2160p"], origin.Releases);
    }

    [Fact]
    public async Task ASeasonNamesEachReleaseOnce()
    {
        var episodes = new[] { 1, 2, 3 }.Select(n => new SonarrEpisodeRecord { SonarrEpisodeId = n, SeasonNumber = 1, EpisodeNumber = n, Title = "x", FileId = n }).ToList();
        var series = new SonarrSeriesRecord { SonarrSeriesId = 1, Title = "Show", TvdbId = 7, EpisodeRecords = episodes };
        static string Release(int n) => n < 3 ? "Show S01E01-E02" : "Show S01E03";
        Save(new SonarrInstance { Name = "sonarr", Url = "http://sonarr", ApiKey = "key", SeriesRecords = [series], HistoryRecords =
            [
                .. episodes.Select(e => new SonarrHistoryRecord { SonarrHistoryId = e.EpisodeNumber, EpisodeRecord = e, EventType = ArrHistory.Grabbed, Quality = "WEBDL-1080p", SourcePath = Release(e.EpisodeNumber), DownloadId = Release(e.EpisodeNumber), Date = Day }),
                .. episodes.Select(e => new SonarrHistoryRecord { SonarrHistoryId = 10 + e.EpisodeNumber, EpisodeRecord = e, EventType = ArrHistory.Imported, Quality = "WEBDL-1080p", DownloadId = Release(e.EpisodeNumber), FileId = e.FileId, Date = Day.AddHours(1) })
            ] });

        var origin = Assert.Single(await LoadAsync([.. episodes.Select(e => new MatchedMediaEntry { SonarrSeries = series, SonarrEpisode = e })]));

        Assert.Equal(["Show S01E01-E02", "Show S01E03"], origin.Releases);
    }

    [Fact]
    public async Task AFileWithoutAGrabNamesOnlyItsQbittorrent()
    {
        var movie = new RadarrMovieRecord { RadarrMovieId = 1, Title = "Up", TmdbId = 1, FileId = 5 };
        Save(new QbittorrentInstance { Id = 2, Name = "vpn", Url = "http://qbit" },
            new RadarrInstance { Name = "radarr", Url = "http://radarr", ApiKey = "key", MovieRecords = [movie], HistoryRecords =
                [new() { RadarrHistoryId = 1, RadarrMovieRecord = movie, EventType = ArrHistory.Imported, Quality = "Bluray-1080p", SourcePath = "/torrents/up.mkv", FileId = 5, Date = Day }] });

        var origin = Assert.Single(await LoadAsync(new MatchedMediaEntry { RadarrMovie = movie, TorrentFile = new() { Name = "Up/up.mkv" }, Torrent = new() { Hash = "H", QbittorrentInstanceId = 2 } }));

        Assert.Equal((null, "qBittorrent vpn"), (origin.How, origin.Where));
    }

    [Fact]
    public async Task ASeasonIsOneLineForEachAnswer()
    {
        var episodes = new[] { (1, 1), (1, 2), (2, 1) }.Select((e, i) => new SonarrEpisodeRecord { SonarrEpisodeId = i, SeasonNumber = e.Item1, EpisodeNumber = e.Item2, Title = "x", FileId = i + 1 }).ToList();
        var series = new SonarrSeriesRecord { SonarrSeriesId = 1, Title = "Show", TvdbId = 7, EpisodeRecords = episodes };
        Save(new SonarrInstance { Name = "sonarr", Url = "http://sonarr", ApiKey = "key", SeriesRecords = [series], HistoryRecords =
            [.. episodes.Select((e, i) => new SonarrHistoryRecord { SonarrHistoryId = i, EpisodeRecord = e, EventType = ArrHistory.Imported, Quality = "WEBDL-1080p", FileId = e.FileId, Date = Day.AddDays(9 - e.SeasonNumber) })] });

        var origins = await LoadAsync([.. episodes.Select(e => new MatchedMediaEntry { SonarrSeries = series, SonarrEpisode = e })]);

        Assert.Equal([("Season 2 · Episode 1", Day.AddDays(7)), ("Season 1 · Episodes 1–2", Day.AddDays(8))], origins.Select(o => (o.What, o.Latest)));
    }

    [Fact]
    public async Task SeasonsThatCameTogetherAreOneLine()
    {
        // Season 3 came on another day, and only a part of season 4 came with the others.
        var episodes = new[] { (0, 1, 0), (1, 1, 0), (1, 2, 0), (2, 1, 0), (3, 1, 5), (4, 1, 0), (4, 2, -1), (5, 1, 0) }
            .Select((e, i) => (Days: e.Item3, Record: new SonarrEpisodeRecord { SonarrEpisodeId = i, SeasonNumber = e.Item1, EpisodeNumber = e.Item2, Title = "x", FileId = i + 1 })).ToList();
        var series = new SonarrSeriesRecord { SonarrSeriesId = 1, Title = "Show", TvdbId = 7, EpisodeRecords = [.. episodes.Select(e => e.Record)] };
        Save(new SonarrInstance { Name = "sonarr", Url = "http://sonarr", ApiKey = "key", SeriesRecords = [series], HistoryRecords =
            [.. episodes.Where(e => e.Days >= 0).Select((e, i) => new SonarrHistoryRecord { SonarrHistoryId = i, EpisodeRecord = e.Record, EventType = ArrHistory.Imported, Quality = "WEBDL-1080p", FileId = e.Record.FileId, Date = Day.AddDays(e.Days) })] });

        var origins = await LoadAsync([.. episodes.Select(e => new MatchedMediaEntry { SonarrSeries = series, SonarrEpisode = e.Record })]);

        Assert.Equal(["Seasons 1–2, 5", "Season 4 · Episode 1", "Season 4 · Episode 2", "Season 3 · Episode 1", "Specials · Episode 1"], origins.Select(o => o.What));
    }

    [Fact]
    public async Task WithoutADownloadItSaysWhenItWasAdded()
    {
        var movie = new RadarrMovieRecord { RadarrMovieId = 1, Title = "Up", TmdbId = 1, FileId = 5 };
        var series = new SonarrSeriesRecord { SonarrSeriesId = 1, Title = "Show", TvdbId = 7, EpisodeRecords = [.. new[] { 1, 2 }.Select(n => new SonarrEpisodeRecord { SonarrEpisodeId = n, SeasonNumber = 1, EpisodeNumber = n, Title = "x", FileId = n })] };
        Save(new RadarrInstance { Name = "radarr", Url = "http://radarr", ApiKey = "key", MovieRecords = [movie] }, new SonarrInstance { Name = "sonarr", Url = "http://sonarr", ApiKey = "key", SeriesRecords = [series] });
        var up = new MatchedMediaEntry { FileName = "up.1080p.mkv", RadarrMovie = movie, PlexMovie = new() { AddedAt = Day }, PlexFile = new() { FilePath = "/m/up.1080p.mkv" } };
        var season = series.EpisodeRecords.Select(e => new MatchedMediaEntry { SonarrSeries = series, SonarrEpisode = e, PlexEpisode = new() { AddedAt = Day.AddDays(e.EpisodeNumber) } });

        Assert.Equal(("1080p", null, Day), (await LoadAsync(up)).Select(o => (o.What, o.Reason, o.Latest)).Single());
        Assert.Equal(("Episodes 1–2", null, Day.AddDays(2)), (await LoadAsync([.. season])).Select(o => (o.What, o.Reason, o.Latest)).Single());
        // Nothing says when it came.
        Assert.Empty(await LoadAsync(new MatchedMediaEntry { RadarrMovie = movie }));
    }

    [Fact]
    public async Task AnEpisodeWithoutADownloadIsListedToo()
    {
        var episodes = new[] { 1, 2, 3 }.Select(n => new SonarrEpisodeRecord { SonarrEpisodeId = n, SeasonNumber = 1, EpisodeNumber = n, Title = "x", FileId = n }).ToList();
        var series = new SonarrSeriesRecord { SonarrSeriesId = 1, Title = "Show", TvdbId = 7, EpisodeRecords = episodes };
        Save(new SonarrInstance { Name = "sonarr", Url = "http://sonarr", ApiKey = "key", SeriesRecords = [series], HistoryRecords =
            [new() { SonarrHistoryId = 1, EpisodeRecord = episodes[1], EventType = ArrHistory.Imported, Quality = "WEBDL-1080p", FileId = 2, Date = Day }] });

        var origins = await LoadAsync([.. episodes.Select(e => new MatchedMediaEntry { SonarrSeries = series, SonarrEpisode = e })]);

        Assert.Equal([("Episodes 1, 3", null, null), ("Episode 2", DownloadReason.New, Day)], origins.Select(o => (o.What, o.Reason, o.Latest)));
    }
}
