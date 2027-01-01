using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Dashboard;

public class DownloadsTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly TestDbContextFactory _factory = TestDbContextFactory.CreateSqlite();
    private int _id;

    public void Dispose() => _factory.Dispose();

    private RadarrInstance Radarr(string name, params RadarrHistoryRecord[] history)
    {
        var movie = new RadarrMovieRecord { RadarrMovieId = 1, Title = "Up", Year = 2009, TmdbId = 1 };
        foreach (var h in history) h.RadarrMovieRecord = movie;
        return new() { Name = name, Url = "http://" + name, ApiKey = "key", MovieRecords = [movie], HistoryRecords = history };
    }

    private RadarrHistoryRecord Movie(string eventType, string quality, int daysAgo, int revision = 1, string? download = null, string? reason = null, int seconds = 0) => new()
    {
        RadarrHistoryId = ++_id, EventType = eventType, Quality = quality, Revision = revision, DownloadId = download, DeleteReason = reason, Date = Now.AddDays(-daysAgo).AddSeconds(seconds)
    };

    private async Task<List<Download>> LoadAsync(params object[] instances)
    {
        using var db = _factory.CreateDbContext();
        db.AddRange(instances);
        db.SaveChanges();
        return await Download.LoadAsync(db, Now.AddDays(-30));
    }

    [Theory]
    [InlineData("WEBDL-1080p", 1, "better quality")]
    [InlineData("Bluray-2160p", 1, "repack")]
    [InlineData("Bluray-2160p", 2, "better release")]
    public async Task SaysWhyAMovieWasReplaced(string oldQuality, int oldRevision, string why)
    {
        var downloads = await LoadAsync(Radarr("radarr", Movie(ArrHistory.Grabbed, "Bluray-2160p", 2, download: "A"),
            Movie("movieFileDeleted", oldQuality, 1, oldRevision, reason: ArrHistory.Upgrade, seconds: -5), Movie(ArrHistory.Imported, "Bluray-2160p", 1, 2, "A")));

        Assert.Equal(("Up", "tmdb:1", "4K", why), Assert.Single(DownloadedTitle.From(downloads)) is var t ? (t.Title, t.Key, t.What, t.Why) : default);
    }

    [Fact]
    public async Task AnotherVersionIsNewAndAMovieCountsOnce()
    {
        var downloads = await LoadAsync(
            Radarr("radarr", Movie(ArrHistory.Grabbed, "Bluray-1080p", 40, download: "A"), Movie(ArrHistory.Imported, "Bluray-1080p", 3, download: "A"), Movie(ArrHistory.Imported, "Bluray-1080p", 31, download: "A"),
                // Deleted by hand, so what came after it replaced nothing.
                Movie("movieFileDeleted", "WEBDL-1080p", 3, reason: "Manual")),
            Radarr("radarr-4k", Movie(ArrHistory.Imported, "Remux-2160p", 2)));

        Assert.Equal("1 movie", Download.Summary(downloads));
        using var db = _factory.CreateDbContext();
        Assert.Equal(new() { ["tmdb:1"] = new(Now.AddDays(-2), DownloadReason.New) }, await Download.LatestAsync(db));
        Assert.Equal([("4K REMUX", "new · added by hand"), ("1080p", "new")], DownloadedTitle.From(downloads).Select(t => (t.What, t.Why)));
    }

    [Fact]
    public async Task ASeasonPackIsOneLine()
    {
        var episodes = new[] { 1, 2, 3 }.Select(n => new SonarrEpisodeRecord { SonarrEpisodeId = n, SeasonNumber = 1, EpisodeNumber = n, Title = "x" }).ToList();
        SonarrHistoryRecord Event(int episode, string type, bool pack, int daysAgo, string? download = null, string? reason = null) => new()
        {
            SonarrHistoryId = ++_id, EpisodeRecord = episodes[episode], EventType = type, Quality = "WEBDL-1080p", Revision = 1, IsPack = pack, DownloadId = download, DeleteReason = reason, Date = Now.AddDays(-daysAgo)
        };
        var downloads = await LoadAsync(new SonarrInstance
        {
            Name = "sonarr", Url = "http://sonarr", ApiKey = "key", SeriesRecords = [new() { SonarrSeriesId = 1, Title = "Show", TvdbId = 7, EpisodeRecords = episodes }],
            HistoryRecords =
            [
                Event(0, ArrHistory.Grabbed, true, 2, "PACK"),
                Event(0, "episodeFileDeleted", false, 1, reason: ArrHistory.Upgrade), Event(0, ArrHistory.Imported, true, 1, "PACK"),
                Event(1, "episodeFileDeleted", false, 1, reason: ArrHistory.Upgrade), Event(1, ArrHistory.Imported, true, 1, "PACK"),
                // This one was not there yet.
                Event(2, ArrHistory.Imported, true, 1, "PACK")
            ]
        });

        Assert.Equal([("1 episode", "new"), ("2 episodes", "season pack")], DownloadedTitle.From(downloads).Select(t => (t.What, t.Why)).Order());
        Assert.Equal("3 episodes", Download.Summary(downloads));
        using var db = _factory.CreateDbContext();
        Assert.Equal(Now.AddDays(-1), Assert.Single(await Download.LatestAsync(db)).Value.Date);
    }

    [Theory]
    [InlineData("WEBDL-1080p", DownloadReason.Repack)]
    // From before the quality was stored.
    [InlineData(null, null)]
    public async Task TheLastDownloadSaysWhy(string? quality, DownloadReason? why)
    {
        await LoadAsync(Radarr("radarr", Movie(ArrHistory.Imported, "WEBDL-1080p", 9), Movie("movieFileDeleted", quality!, 1, reason: ArrHistory.Upgrade, seconds: -5), Movie(ArrHistory.Imported, quality!, 1, 2)));

        using var db = _factory.CreateDbContext();
        Assert.Equal(new() { ["tmdb:1"] = new(Now.AddDays(-1), why) }, await Download.LatestAsync(db));
    }
}
