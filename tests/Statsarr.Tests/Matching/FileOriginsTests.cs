using Moq;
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

    private Task<List<FileOrigin>> LoadAsync(params MatchedMediaEntry[] rows)
    {
        var users = new Mock<IUserMappingService>();
        users.Setup(u => u.GetMappingsAsync()).ReturnsAsync([]);
        users.Setup(u => u.GetDisplayNameAsync("alice")).ReturnsAsync("Alice");
        return new FileOrigins(_factory, users.Object).LoadAsync(rows);
    }

    [Theory]
    [InlineData("Rss", 0, "Requested by Alice")]
    // Someone who asked for it later is not why it is here.
    [InlineData("Search", 9, "Automatic")]
    [InlineData("UserInvokedSearch", 9, "Searched by hand")]
    [InlineData("InteractiveSearch", 0, "Requested by Alice, picked by hand")]
    [InlineData(null, 9, null)]
    public async Task SaysWhereAMovieCameFromAndWhoWantedIt(string? source, int requested, string? who)
    {
        var movie = new RadarrMovieRecord { RadarrMovieId = 1, Title = "Up", TmdbId = 1, FileId = 5 };
        Save(new RadarrInstance { Name = "radarr", Url = "http://radarr", ApiKey = "key", MovieRecords = [movie], HistoryRecords =
            [
                new() { RadarrHistoryId = 1, RadarrMovieRecord = movie, EventType = ArrHistory.Grabbed, Quality = "Bluray-2160p", DownloadId = "A", Indexer = "Indexer (Prowlarr)", ReleaseSource = source, Date = Day.AddDays(1) },
                new() { RadarrHistoryId = 2, RadarrMovieRecord = movie, EventType = ArrHistory.Imported, Quality = "Bluray-2160p", DownloadId = "A", FileId = 5, Date = Day.AddDays(2) },
                // The file before it is gone.
                new() { RadarrHistoryId = 3, RadarrMovieRecord = movie, EventType = ArrHistory.Imported, Quality = "WEBDL-1080p", FileId = 4, Date = Day }
            ] },
            new SeerRequestRecord { ExternalId = 1, MediaType = "movie", TmdbId = 1, RequestedByUsername = "alice", CreatedAt = Day.AddDays(requested) });

        var origin = Assert.Single(await LoadAsync(new MatchedMediaEntry { RadarrMovie = movie }));

        Assert.Equal(("4K", DownloadReason.New, who, "Indexer"), (origin.What, origin.Reason, origin.Who, origin.Where));
    }

    [Fact]
    public async Task AFileWithoutAGrabNamesOnlyItsQbittorrent()
    {
        var movie = new RadarrMovieRecord { RadarrMovieId = 1, Title = "Up", TmdbId = 1, FileId = 5 };
        Save(new QbittorrentInstance { Id = 2, Name = "vpn", Url = "http://qbit" },
            new RadarrInstance { Name = "radarr", Url = "http://radarr", ApiKey = "key", MovieRecords = [movie], HistoryRecords =
                [new() { RadarrHistoryId = 1, RadarrMovieRecord = movie, EventType = ArrHistory.Imported, Quality = "Bluray-1080p", SourcePath = "/torrents/up.mkv", FileId = 5, Date = Day }] });

        var origin = Assert.Single(await LoadAsync(new MatchedMediaEntry { RadarrMovie = movie, TorrentFile = new() { Name = "Up/up.mkv" }, Torrent = new() { Hash = "H", QbittorrentInstanceId = 2 } }));

        Assert.Equal((null, "qBittorrent vpn"), (origin.Who, origin.Where));
    }

    [Fact]
    public async Task ASeasonIsOneLineForEachAnswer()
    {
        var episodes = new[] { (1, 1), (1, 2), (2, 1) }.Select((e, i) => new SonarrEpisodeRecord { SonarrEpisodeId = i, SeasonNumber = e.Item1, EpisodeNumber = e.Item2, Title = "x", FileId = i + 1 }).ToList();
        var series = new SonarrSeriesRecord { SonarrSeriesId = 1, Title = "Show", TvdbId = 7, EpisodeRecords = episodes };
        Save(new SonarrInstance { Name = "sonarr", Url = "http://sonarr", ApiKey = "key", SeriesRecords = [series], HistoryRecords =
            [.. episodes.Select((e, i) => new SonarrHistoryRecord { SonarrHistoryId = i, EpisodeRecord = e, EventType = ArrHistory.Imported, Quality = "WEBDL-1080p", FileId = e.FileId, Date = Day.AddDays(9 - e.SeasonNumber) })] },
            new SeerRequestRecord { ExternalId = 1, MediaType = "tv", TvdbId = 7, RequestedSeasons = "2", RequestedByUsername = "bob", CreatedAt = Day });

        var origins = await LoadAsync([.. episodes.Select(e => new MatchedMediaEntry { SonarrSeries = series, SonarrEpisode = e })]);

        // Without a name in Tautulli it is the one of Seer, and only for the season that was asked for.
        Assert.Equal([("Season 2 · Episode 1", "Requested by bob"), ("Season 1 · Episodes 1–2", null)], origins.Select(o => (o.What, o.Who)));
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
