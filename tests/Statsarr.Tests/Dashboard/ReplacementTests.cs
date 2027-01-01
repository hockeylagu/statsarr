using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Dashboard;

public class ReplacementTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task ListsEachTitleOnce()
    {
        using var factory = TestDbContextFactory.CreateSqlite();
        using (var db = factory.CreateDbContext())
        {
            Movies(db, "radarr", "up.1080p.mkv", (1, ArrHistory.Upgrade), (400, ArrHistory.Upgrade));
            Movies(db, "radarr-4k", "up.2160p.REPACK.mkv", (3, ArrHistory.Upgrade), (2, "Manual"), (2, null));
            var episodes = new[] { 1, 2 }.Select(n => new SonarrEpisodeRecord { SonarrEpisodeId = n, SeasonNumber = 1, EpisodeNumber = n, Title = "x" }).ToList();
            db.SonarrInstances.Add(new()
            {
                Name = "sonarr", Url = "http://sonarr", ApiKey = "key",
                SeriesRecords = [new() { SonarrSeriesId = 1, Title = "Show", TvdbId = 7, EpisodeRecords = episodes }],
                // The first one was replaced twice.
                HistoryRecords = [.. new[] { 0, 0, 1 }.Select((e, i) => new SonarrHistoryRecord { SonarrHistoryId = i, EpisodeRecord = episodes[e], EventType = "episodeFileDeleted", DeleteReason = ArrHistory.Upgrade, Date = Now.AddDays(-2) })]
            });
            db.SaveChanges();
        }

        using var read = factory.CreateDbContext();
        var replaced = await Replacement.LoadAsync(read, Now.AddDays(-30));

        Assert.Equal("1 movie · 2 episodes", Replacement.Summary(replaced));
        Assert.Equal([("Up", "tmdb:1", "1080p, 4K REPACK · 2 times"), ("Show", "tvdb:7", "2 episodes")], ReplacedTitle.From(replaced).Select(t => (t.Title, t.Key, t.What)));
    }

    [Fact]
    public void LeavesOutAQualityThatTheNameDoesNotSay()
    {
        Assert.Null(MediaQuality.InFile("/movies/Up (2009)/up.mkv"));
        Assert.Equal("4K", MediaQuality.InFile("/movies/Up (2009)/up.2160p.mkv"));
    }

    private static void Movies(AppDbContext db, string name, string file, params (int DaysAgo, string? Reason)[] deleted)
    {
        var movie = new RadarrMovieRecord { RadarrMovieId = 1, Title = "Up", Year = 2009, TmdbId = 1, FilePath = "/movies/Up (2009)/" + file };
        db.RadarrInstances.Add(new()
        {
            Name = name, Url = "http://" + name, ApiKey = "key", MovieRecords = [movie],
            HistoryRecords = [.. deleted.Select((d, i) => new RadarrHistoryRecord { RadarrHistoryId = i, RadarrMovieRecord = movie, EventType = "movieFileDeleted", DeleteReason = d.Reason, Date = Now.AddDays(-d.DaysAgo) })]
        });
    }
}
