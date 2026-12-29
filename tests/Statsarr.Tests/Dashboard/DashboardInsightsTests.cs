using Moq;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Dashboard;

public class DashboardInsightsTests
{
    [Fact]
    public async Task FailedPanelCanRetryWhileOtherPanelsStayReady()
    {
        int attempts = 0;
        var failed = new DashboardPanel("test", () => ++attempts == 1 ? throw new IOException() : Task.CompletedTask);
        var healthy = new DashboardPanel("other", () => Task.CompletedTask);

        await Task.WhenAll(failed.RefreshAsync(), healthy.RefreshAsync());
        Assert.True(healthy.Ready);
        Assert.NotNull(failed.Error);

        await failed.RefreshAsync();
        Assert.True(failed.Ready);
    }

    [Fact]
    public void RequestAndActivityDenominatorsExcludeUnknowns()
    {
        var now = DateTime.UtcNow;
        var plays = new[]
        {
            new TautulliHistoryRecord { PlexKey = "one", User = "alice", WatchedAt = now, PercentComplete = 90 }
        }.ToLookup(h => h.PlexKey);

        var movie = new LibraryItem("one", now.AddYears(-1), 1, null, 0, 0);
        var usage = DashboardInsights.Summarize([movie, new LibraryItem("", now, 2, null, 0, 0)], plays, now, 30, true);
        Assert.Equal(new Usage(1, 1, 0, 1, 1, 1), usage);

        var request = new SeerRequestRecord
        {
            Available = true,
            MediaType = "movie",
            TmdbId = 1,
            PlexUsername = "alice",
            FulfilledAt = now.AddHours(-2),
            CreatedAt = now.AddDays(-1)
        };
        var stats = DashboardInsights.SummarizeRequests(
            [request, new SeerRequestRecord { Available = true }],
            [],
            [movie],
            [],
            plays,
            Array.Empty<int>().ToLookup(i => (i, i)),
            true,
            true);

        Assert.Equal((1, 1, 1), (stats.Known, stats.Completed, stats.Unmapped));
    }

    [Fact]
    public void ARequestThatIsNotOutYetIsOnItsWay()
    {
        var now = DateTime.UtcNow;
        SeerRequestRecord Request(int show, string seasons, int status = 2, bool available = false) =>
            new() { MediaType = "tv", TvdbId = show, RequestedSeasons = seasons, Status = status, Available = available, Title = $"{show}: {seasons}", CreatedAt = now };
        SonarrSeriesRecord Show(int id, string airing, string empty = "", bool monitored = true) => new() { TvdbId = id, Monitored = monitored, AiringSeasons = airing, EmptySeasons = empty };
        List<SeerRequestRecord> requests = [Request(1, "2"), Request(1, "1,2"), Request(1, "1"), Request(1, "2", status: 1), Request(1, "2", available: true), Request(2, "3,4"), Request(3, "1"), Request(4, "1")];
        SonarrSeriesRecord[] shows = [Show(1, "2"), Show(2, "3", empty: "4"), Show(3, "1", monitored: false)];
        var airing = DashboardInsights.WaitingFor(requests, shows, [], []);
        Assert.Equal([("1: 2", "Airing"), ("1: 1,2", "Airing")], airing.Select(r => (r.Key.Title, r.Value)));
        // An episode of season 1 came out, but was not downloaded.
        Assert.Equal([("1: 2", "Airing"), ("1: 1,2", "Missing"), ("1: 1", "Missing")],
            DashboardInsights.WaitingFor(requests, shows, [], [new("Show", 1, [(1, 3)], "sonarr", now, null)]).Select(r => (r.Key.Title, r.Value)));

        SeerRequestRecord Movie(int id) => new() { MediaType = "movie", TmdbId = id, Status = 2, Title = $"{id}", CreatedAt = now };
        RadarrMovieRecord Film(int id, string status) => new() { TmdbId = id, Monitored = true, Status = status };
        List<SeerRequestRecord> films = [Movie(1), Movie(2), Movie(3)];
        var movies = DashboardInsights.WaitingFor(films, [], [Film(1, "inCinemas"), Film(2, "released")], [new("2", 2, [], "radarr", now, null)]);
        Assert.Equal([("1", "Not released"), ("2", "Missing")], movies.Select(r => (r.Key.Title, r.Value)));
        Assert.Equal("0 of 3 fulfilled · 1 not released", DashboardInsights.SummarizeRequests(films, [], [], [], Array.Empty<TautulliHistoryRecord>().ToLookup(h => h.PlexKey),
            Array.Empty<int>().ToLookup(_ => (0, 0)), canMeasure: false, tvCurrent: true, movies).Summary);

        Requests Count(List<SeerRequestRecord> made) => DashboardInsights.SummarizeRequests(made, [], [], [], Array.Empty<TautulliHistoryRecord>().ToLookup(h => h.PlexKey),
            Array.Empty<int>().ToLookup(_ => (0, 0)), canMeasure: false, tvCurrent: true, airing);
        Assert.Equal("1 fulfilled · 1 airing", Count([requests[0], requests[4]]).Summary);
        Assert.Equal("1 of 3 fulfilled · 1 airing", Count([requests[0], requests[4], requests[7]]).Summary);
        Assert.Equal("1 of 2 fulfilled", Count([requests[4], requests[7]]).Summary);

        var listed = DashboardInsights.BuildDetails([], [], [requests[4], requests[0], requests[7]], now.AddDays(-1), now, airing).Requests;
        Assert.Equal(["Waiting", "Airing", "Fulfilled"], listed.Select(r => r.State));
    }

    [Theory]
    // The next seasons are monitored, or only season 7, or nothing.
    [InlineData(true, "", "Season 1:False, Season 3:True, Seasons 5–6:True, Season 8:True")]
    [InlineData(false, "7", "Season 1:False, Season 3:True, Seasons 5–6:True, Season 8:False")]
    [InlineData(false, "", "Season 1:False, Season 3:False, Seasons 5–6:False, Season 8:False")]
    public async Task SeasonsThatSonarrDoesNotDownloadAreListed(bool monitorsNew, string empty, string expected)
    {
        using var factory = TestSupport.TestDbContextFactory.CreateSqlite();
        SonarrSeriesRecord series;
        using (var db = factory.CreateDbContext())
        {
            series = new() { Title = "Show", Path = "/tv/Show", TvdbId = 7, Status = "continuing", Monitored = true, MonitorsNext = monitorsNew || empty != "", MonitorsNewSeasons = monitorsNew, EmptySeasons = empty,
                SonarrInstance = new() { Name = "Sonarr", Url = "http://sonarr", ApiKey = "k" } };
            foreach (var season in Enumerable.Range(0, 9))
                foreach (var episode in new[] { 1, 2 })
                    series.EpisodeRecords.Add(new() { SonarrEpisodeId = season * 10 + episode, SeasonNumber = season, EpisodeNumber = episode, Title = "x", Monitored = season == 7, FilePath = season is 2 or 4 ? $"/tv/{season}{episode}.mkv" : null });
            db.Add(series);
            db.SaveChanges();
        }
        MatchedMediaEntry Row(int season, long size) => new() { FileName = "Show", SeasonNumber = season, SonarrSeries = series, PlexFile = size > 0 ? new() { Size = size } : null };

        var found = await new DashboardInsights(factory, Mock.Of<IServiceHealthService>()).LoadUnmonitoredSeasonsAsync([Row(2, 10), Row(4, 10), Row(7, 0)]);

        Assert.Equal(expected, string.Join(", ", found.Select(s => $"{s.Name}:{s.Skipped}")));
    }

    [Fact]
    public async Task ARequestThatNeedsSomeoneIsListedOnItsOwnUntilItIsHandled()
    {
        var now = DateTime.UtcNow;
        using var factory = TestSupport.TestDbContextFactory.CreateSqlite();
        SeerRequestRecord Request(int id, int status, int daysAgo, bool available = false) => new()
            { ExternalId = id, TmdbId = id, MediaType = "movie", Title = $"Movie {id}", Status = status, Available = available, RequestedByUsername = "Ann", CreatedAt = now.AddDays(-daysAgo) };
        List<SeerRequestRecord> requests = [Request(1, 1, 5), Request(2, 4, 3), Request(3, 2, 2), Request(4, 3, 2), Request(5, 1, 1, available: true), Request(6, 1, 400)];
        using (var db = factory.CreateDbContext())
        {
            db.SeerRequestRecords.AddRange(requests);
            db.SaveChanges();
        }
        var insights = new DashboardInsights(factory, Mock.Of<IServiceHealthService>());
        Assert.Empty(await insights.LoadWaitingAsync()); // Seer is not set up.
        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Single().SeerUrl = "http://seer.local:5055";
            db.SaveChanges();
        }

        var waiting = await insights.LoadWaitingAsync();

        // One from long ago still waits.
        Assert.Equal([("Movie 6", false), ("Movie 1", false), ("Movie 2", true)], waiting.Select(r => (r.Title, r.Failed)));
        Assert.EndsWith("/movie/6", waiting[0].Url);
        Assert.Equal("2 to approve · 1 failed", WaitingRequest.Summary(waiting));
        Assert.Equal(["Movie 3", "Movie 4", "Movie 5"], DashboardInsights.BuildDetails([], [], requests, now.AddDays(-30), now).Requests.Select(r => r.Title).Order());
        string Count(params SeerRequestRecord[] made) => DashboardInsights.SummarizeRequests([.. made], [], [], [], Array.Empty<TautulliHistoryRecord>().ToLookup(h => h.PlexKey),
            Array.Empty<int>().ToLookup(_ => (0, 0)), canMeasure: false, tvCurrent: true).Summary;
        Assert.Equal("1 fulfilled", Count(requests[0], requests[1], requests[4]));
        Assert.Equal("1 of 3 fulfilled", Count(requests[0], requests[2], requests[4]));
    }

    [Fact]
    public void SummarizeRequests_TvSeasonRequiresFullCoverageAndMappedUserCompletion()
    {
        var now = DateTime.UtcNow;
        var fulfilledAt = now.AddDays(-2);

        var episodes = new List<LibraryItem>
        {
            new("ep1", now.AddDays(-3), null, 500, 1, 1),
            new("ep2", now.AddDays(-3), null, 500, 1, 2)
        };

        var coverage = new[] { (500, 1, 1), (500, 1, 2) }
            .ToLookup(x => (x.Item1, x.Item2), x => x.Item3);

        var mappings = new List<UserMapping>
        {
            new() { SeerUsername = "seer_bob", TautulliUsername = "plex_bob" }
        };

        var request = new SeerRequestRecord
        {
            Available = true,
            Status = 2,
            MediaType = "tv",
            TvdbId = 500,
            RequestedSeasons = "1",
            RequestedByUsername = "seer_bob",
            CreatedAt = now.AddDays(-5),
            FulfilledAt = fulfilledAt
        };

        // Only 1 of 2 episodes watched -> Known = 1, Completed = 0
        var partialPlays = new[]
        {
            new TautulliHistoryRecord { PlexKey = "ep1", User = "plex_bob", WatchedAt = now.AddDays(-1), PercentComplete = 95, Duration = 2400 }
        }.ToLookup(h => h.PlexKey);

        var partial = DashboardInsights.SummarizeRequests([request], mappings, [], episodes, partialPlays, coverage, canMeasure: true, tvCurrent: true);
        Assert.Equal(1, partial.Known);
        Assert.Equal(0, partial.Completed);

        // Both episodes watched >= 80% after FulfilledAt -> Completed = 1
        var completePlays = new[]
        {
            new TautulliHistoryRecord { PlexKey = "ep1", User = "plex_bob", WatchedAt = now.AddDays(-1), PercentComplete = 95, Duration = 2400 },
            new TautulliHistoryRecord { PlexKey = "ep2", User = "plex_bob", WatchedAt = now.AddHours(-6), PercentComplete = 85, Duration = 2400 }
        }.ToLookup(h => h.PlexKey);

        var complete = DashboardInsights.SummarizeRequests([request], mappings, [], episodes, completePlays, coverage, canMeasure: true, tvCurrent: true);
        Assert.Equal(1, complete.Known);
        Assert.Equal(1, complete.Completed);
    }

    [Fact]
    public void MatchingCategoriesPartitionRecordsAndAcceptEitherManager()
    {
        var rows = Enumerable.Repeat(MatchStatus.PlexAndRadarr, 7)
            .Concat(Enumerable.Repeat(MatchStatus.PlexAndSonarr, 69))
            .Concat(new[]
            {
                MatchStatus.AllThreeRadarr, MatchStatus.AllThreeSonarr, MatchStatus.PlexAndQbit,
                MatchStatus.RadarrOnly, MatchStatus.SonarrOnly, MatchStatus.QbitOnly, MatchStatus.PlexOnly,
                MatchStatus.RadarrAndQbit, MatchStatus.SonarrAndQbit
            })
            .Select((s, i) => new MatchedMediaEntry { Status = s, FileName = i.ToString(), RadarrMovie = new() { FilePath = "/movies/a.mkv" } })
            .ToList();

        string[] groups = ["matched", "missing-plex", "missing-arr", "missing-torrent", "plex-only", "arr-only", "torrent-only"];

        Assert.All(rows, row => Assert.Single(groups, g => DashboardFilter.Includes(row, g)));
        Assert.Equal(rows.Take(76), rows.Where(r => DashboardFilter.Includes(r, "missing-torrent")));
        Assert.Equal(rows.Skip(76).Take(2), rows.Where(r => DashboardFilter.Includes(r, "matched")));
        // Wanted or not released yet: nothing to match.
        Assert.False(DashboardFilter.Includes(new MatchedMediaEntry { Status = MatchStatus.RadarrOnly, RadarrMovie = new() }, "arr-only"));
    }

    [Fact]
    public void RequestsFollowTheSelectedPeriod()
    {
        var now = DateTime.UtcNow;
        List<SeerRequestRecord> records = [new() { CreatedAt = now.AddDays(-3) }, new() { CreatedAt = now.AddDays(-60) }];
        Assert.Equal([1, 1, 2, 2], DashboardInsights.Periods.Select(d => DashboardInsights.RequestedWithin(records, now, d).Count));
    }

    [Fact]
    public async Task StaleSourcesAreReportedAsNotCurrentAndSharedFilesCountOnce()
    {
        using var factory = TestSupport.TestDbContextFactory.CreateInMemory();
        using (var db = factory.CreateDbContext())
        {
            var show = new PlexEpisodeRecord { PlexKey = "e1", Title = "One" };
            var second = new PlexEpisodeRecord { PlexKey = "e2", Title = "Two" };
            db.PlexEpisodeRecords.AddRange(show, second);
            db.PlexEpisodeFileRecords.AddRange(
                new PlexEpisodeFileRecord { Episode = show, FilePath = "/data/tv/e1e2.mkv", Size = 10 },
                new PlexEpisodeFileRecord { Episode = second, FilePath = "/data/tv/e1e2.mkv", Size = 10 });
            await db.SaveChangesAsync();
        }
        var health = new Mock<IServiceHealthService>();
        health.Setup(h => h.GetHealthSummaryAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new ServiceHealthSummary(
            [new("Plex", "plex", SourceHealthState.Overdue, DateTime.UtcNow.AddDays(-90), null, null)], 0, 1, true, null));
        var insights = new DashboardInsights(factory, health.Object);

        var activity = await insights.LoadAsync(30);
        Assert.False(activity.PlexCurrent);
        Assert.Null(activity.Requests);
        Assert.Equal(10, Assert.Single((await insights.LoadLibraryCountsAsync()).Files).Size);
    }

    [Theory]
    [InlineData("stalledUP", true)]
    [InlineData("forcedMetaDL", true)]
    [InlineData("stoppedUP", false)]
    [InlineData("pausedUP", false)]
    public void TorrentStatesFollowQbittorrent(string state, bool active) =>
        Assert.Equal(active, QbittorrentState.IsActive(state));

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("2", "Season 2")]
    [InlineData("0", "Specials")]
    [InlineData("3,1,2", "Seasons 1-3")]
    [InlineData("1,4", "Seasons 1, 4")]
    public void ARequestNamesItsSeasons(string? requested, string? expected) => Assert.Equal(expected, ActivityRequest.SeasonsText(requested));

    [Fact]
    public void DetailsGroupEpisodesByShowAndKeepToThePeriod()
    {
        var now = new DateTime(2026, 6, 30, 0, 0, 0, DateTimeKind.Utc);
        DateTime Ago(int days) => now.AddDays(-days);
        TautulliHistoryRecord Play(string key, string user, int percent = 100) =>
            new() { PlexKey = key, User = user, WatchedAt = Ago(2), PercentComplete = percent, Duration = 1800 };
        SeerRequestRecord Request(string title, bool available, int status = 2) =>
            new() { Title = title, RequestedByUsername = "Alice", Available = available, Status = status, CreatedAt = Ago(3) };

        var details = DashboardInsights.BuildDetails(
            [new("m1", "Movie", Ago(1), false), new("e1", "Show", Ago(5), true), new("e2", "Show", Ago(4), true), new("old", "Old", Ago(90), false)],
            [Play("e1", "Alice"), Play("e2", "Alice"), Play("e1", "Bob"), Play("m1", "Bob", 30), Play("gone", "Bob")],
            [Request("Waiting", false), Request("Done", true), Request("Refused", false, 3), Request("Deleted", false, 5)], Ago(30), now);

        Assert.Equal([("Movie", 0), ("Show", 2)], details.Added.Select(t => (t.Title, t.Items)));
        Assert.Equal([("Show", 3, 2)], details.Watched.Select(t => (t.Title, t.Items, t.Viewers))); // A partial play is not watched
        Assert.Equal([("Bob", 2, 1.5), ("Alice", 2, 1.0)], details.Viewers.Select(v => (v.User, v.Plays, v.Time.TotalHours)));
        Assert.Equal([("Waiting", "Waiting"), ("Refused", "Declined"), ("Deleted", "Removed since"), ("Done", "Fulfilled")], details.Requests.Select(r => (r.Title, r.State)));
    }
}
