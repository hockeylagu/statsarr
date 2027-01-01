using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;
using static Statsarr.Tests.Retention.RuleSamples;

namespace Statsarr.Tests.Retention;

public class DeletionRuleServiceTests
{
    [Fact]
    public async Task SpecCheck_Unmonitored10GiBUnwatched730Days_Scores65Important()
    {
        var service = CreateService();
        var entry = CreateMovieEntry(sizeBytes: 10 * GiB, addedAt: DateTime.UtcNow.AddDays(-730), monitored: false);

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { entry });

        // 55 (730d unwatched) + 10 (unmonitored) + 0 (10 GiB < 12 GiB) = 65
        Assert.Equal(65, entry.DeletionScore);
        Assert.Equal(DeletionPriority.Important, entry.DeletionLevel);
    }

    [Fact]
    public async Task UnwatchedDaysStartWithTheRecordedHistory()
    {
        var watched = CreateMovieEntry("Watched.mkv", tmdbId: 1);
        watched.TautulliHistory.Add(HistoryStart(365));
        var older = CreateMovieEntry("Older.mkv", addedAt: DateTime.UtcNow.AddDays(-1400), tmdbId: 2);
        var newer = CreateMovieEntry("Newer.mkv", addedAt: DateTime.UtcNow.AddDays(-180), tmdbId: 3);

        await CreateService().PopulateDeletionPrioritiesAsync([watched, older, newer]);

        Assert.Contains(older.DeletionReasons, r => r.Code == "AGE_UNWATCHED" && r.ScoreDelta == 40);
        Assert.Contains(newer.DeletionReasons, r => r.Code == "AGE_UNWATCHED" && r.ScoreDelta == 25);
    }

    [Fact]
    public async Task SpecCheck_15ViewersAndTwoRepeats730DaysAgo_Scores15Keep()
    {
        var service = CreateService();
        var entry = CreateMovieEntry(sizeBytes: 10 * GiB, addedAt: DateTime.UtcNow.AddDays(-900), monitored: false);

        var baseWatch = DateTime.UtcNow.AddDays(-730);
        for (int i = 1; i <= 15; i++)
        {
            entry.TautulliHistory.Add(new TautulliHistoryRecord
            {
                PlexKey = entry.PlexMovie!.PlexKey,
                User = $"Viewer{i}",
                WatchedAt = baseWatch.AddDays(-i),
                Duration = 7200,
                PercentComplete = 100
            });
        }
        // Two repeats by Viewer1 (> 24h apart)
        entry.TautulliHistory.Add(new TautulliHistoryRecord
        {
            PlexKey = entry.PlexMovie!.PlexKey,
            User = "Viewer1",
            WatchedAt = baseWatch,
            Duration = 7200,
            PercentComplete = 100
        });
        entry.TautulliHistory.Add(new TautulliHistoryRecord
        {
            PlexKey = entry.PlexMovie!.PlexKey,
            User = "Viewer1",
            WatchedAt = baseWatch.AddDays(-4),
            Duration = 7200,
            PercentComplete = 100
        });

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { entry });

        // 45 (730d completed) + 10 (unmonitored) - 40 (capped viewer + replay) = 15 (< 20 => None/Keep)
        Assert.Equal(15, entry.DeletionScore);
        Assert.Equal(DeletionPriority.None, entry.DeletionLevel);
    }

    [Fact]
    public async Task RetentionPolicies_KeepForever_HighReplay_KeepUntil_And_Disposable_WorkAsSpecified()
    {
        string dbName = Guid.NewGuid().ToString();
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options;
        var dbFactory = new Mock<IDbContextFactory<AppDbContext>>();
        dbFactory.Setup(f => f.CreateDbContext()).Returns(() => new AppDbContext(dbOptions));
        dbFactory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => new AppDbContext(dbOptions));

        var retentionService = Parts.Policies(dbFactory.Object);

        var keepForever = CreateMovieEntry("Forever.mkv", tmdbId: 101);
        keepForever.TautulliHistory.Add(HistoryStart(1000));
        var highReplay = CreateMovieEntry("Replay.mkv", tmdbId: 102);
        var keepUntilFuture = CreateMovieEntry("UntilFuture.mkv", tmdbId: 103);
        var keepUntilExpired = CreateMovieEntry("UntilExpired.mkv", tmdbId: 104);
        var disposable = CreateMovieEntry("Disposable.mkv", tmdbId: 105);
        disposable.TautulliHistory.Add(new TautulliHistoryRecord { PlexKey = disposable.PlexMovie!.PlexKey, User = "Alice", WatchedAt = DateTime.UtcNow.AddDays(-365), Duration = 6000, PercentComplete = 100 });

        await retentionService.SetPolicyAsync(keepForever, RetentionPolicyType.KeepForever);
        await retentionService.SetPolicyAsync(highReplay, RetentionPolicyType.HighReplayValue);
        await retentionService.SetPolicyAsync(keepUntilFuture, RetentionPolicyType.KeepUntilDate, DateOnly.FromDateTime(DateTime.Now.AddDays(30)));
        await retentionService.SetPolicyAsync(keepUntilExpired, RetentionPolicyType.KeepUntilDate, DateOnly.FromDateTime(DateTime.Now.AddDays(-1)));
        await retentionService.SetPolicyAsync(disposable, RetentionPolicyType.Disposable);

        var service = CreateService(retentionPolicyService: retentionService);
        var entries = new List<MatchedMediaEntry> { keepForever, highReplay, keepUntilFuture, keepUntilExpired, disposable };
        await service.PopulateDeletionPrioritiesAsync(entries);

        Assert.Equal(DeletionPriority.None, keepForever.DeletionLevel);
        Assert.Contains("Keep forever", keepForever.DeletionRule);

        Assert.Equal(DeletionPriority.None, highReplay.DeletionLevel);
        Assert.Contains("High replay value", highReplay.DeletionRule);

        Assert.Equal(DeletionPriority.None, keepUntilFuture.DeletionLevel);
        Assert.Contains("Keep until", keepUntilFuture.DeletionRule);

        // Expired KeepUntilDate returns to Standard scoring (55 + 10 = 65)
        Assert.Equal(DeletionPriority.Important, keepUntilExpired.DeletionLevel);

        // Disposable completed 365d ago: 30 (age) + 10 (unmonitored) + 10 (disposable) = 50 (Normal)
        Assert.Equal(50, disposable.DeletionScore);
        Assert.Equal(DeletionPriority.Normal, disposable.DeletionLevel);
        Assert.Contains(disposable.DeletionReasons, r => r.Code == "DISPOSABLE" && r.ScoreDelta == 10);
    }

    [Fact]
    public async Task SharedTorrentPack_ProtectsSiblingWhenOneTitleIsKeepForever()
    {
        string dbName = Guid.NewGuid().ToString();
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options;
        var dbFactory = new Mock<IDbContextFactory<AppDbContext>>();
        dbFactory.Setup(f => f.CreateDbContext()).Returns(() => new AppDbContext(dbOptions));
        dbFactory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => new AppDbContext(dbOptions));
        var retentionService = Parts.Policies(dbFactory.Object);

        var sharedTorrent = new TorrentRecord { Hash = "pack-hash-1", Name = "Trilogy.Pack", State = "pausedUP" };
        var movie1 = CreateMovieEntry("Part1.mkv", tmdbId: 201);
        movie1.Torrent = sharedTorrent;
        var movie2 = CreateMovieEntry("Part2.mkv", tmdbId: 202);
        movie2.Torrent = sharedTorrent;

        await retentionService.SetPolicyAsync(movie1, RetentionPolicyType.KeepForever);

        var service = CreateService(retentionPolicyService: retentionService);
        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { movie1, movie2 });

        Assert.Equal(DeletionPriority.None, movie1.DeletionLevel);
        Assert.Equal(DeletionPriority.None, movie2.DeletionLevel);
        Assert.Contains("Shares torrent pack", movie2.DeletionRule);
    }

    [Fact]
    public async Task SyncFreshnessGate_PausesPlexScoringWhenTautulliIsStale_ButKeepsQbitOrphans()
    {
        var configMock = new Mock<IAppConfigService>();
        configMock.Setup(c => c.GetConfigAsync()).ReturnsAsync(new AppConfig
        {
            Id = 1,
            TautulliUrl = "http://tautulli",
            TautulliApiKey = "key",
            TautulliLastSync = DateTime.UtcNow.AddDays(-30) // Stale (> 7d)
        });

        var service = CreateService(appConfigService: configMock.Object);
        var plexMovie = CreateMovieEntry("OldMovie.mkv", addedAt: DateTime.UtcNow.AddDays(-730));
        var qbitOrphan = new MatchedMediaEntry
        {
            FileName = "Orphan.mkv",
            Status = MatchStatus.QbitOnly,
            Torrent = new TorrentRecord { Hash = "h1", Name = "Orphan", State = "pausedUP" },
            TorrentFile = new TorrentFileRecord { TorrentHash = "h1", Name = "Orphan.mkv", Size = 5 * GiB }
        };

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { plexMovie, qbitOrphan });

        Assert.True(plexMovie.IsDeletionPausedDueToStaleSync);
        Assert.Equal(DeletionPriority.None, plexMovie.DeletionLevel);
        Assert.Equal(HoldReason.Paused, plexMovie.Hold);

        Assert.False(qbitOrphan.IsDeletionPausedDueToStaleSync);
        Assert.Equal(45, qbitOrphan.DeletionScore); // Stopped, but perhaps the only copy: a candidate
    }

    [Fact]
    public async Task Protections_Seeding_Added45d_Requested90d_Watched60d_InProgress30d_AllProtect()
    {
        var service = CreateService();

        var seeding = CreateMovieEntry("Seeding.mkv");
        seeding.TautulliHistory.Add(HistoryStart(1000));
        seeding.Torrent = new TorrentRecord { Hash = "h", Name = "Seeding", State = "uploading" };

        var recentAdd = CreateMovieEntry("RecentAdd.mkv", addedAt: DateTime.UtcNow.AddDays(-35)); // < 45d

        var recentReq = CreateMovieEntry("RecentReq.mkv", addedAt: DateTime.UtcNow.AddDays(-120));
        recentReq.SeerRequest = new SeerRequestRecord { CreatedAt = DateTime.UtcNow.AddDays(-40), RequestedByUsername = "Bob" };

        var recentWatch = CreateMovieEntry("RecentWatch.mkv");
        recentWatch.TautulliHistory.Add(new TautulliHistoryRecord { PlexKey = "k", User = "Alice", WatchedAt = DateTime.UtcNow.AddDays(-30), Duration = 5000, PercentComplete = 95 });

        var inProgress = CreateMovieEntry("InProgress.mkv");
        inProgress.TautulliHistory.Add(new TautulliHistoryRecord { PlexKey = "k", User = "Alice", WatchedAt = DateTime.UtcNow.AddDays(-15), Duration = 2400, PercentComplete = 45 });

        var accidentalPreview = CreateMovieEntry("Preview.mkv", addedAt: DateTime.UtcNow.AddDays(-730));
        accidentalPreview.TautulliHistory.Add(new TautulliHistoryRecord { PlexKey = "k", User = "Alice", WatchedAt = DateTime.UtcNow.AddDays(-5), Duration = 120, PercentComplete = 5 });

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { seeding, recentAdd, recentReq, recentWatch, inProgress, accidentalPreview });

        Assert.Equal(DeletionPriority.None, seeding.DeletionLevel);
        Assert.Equal(DeletionPriority.None, recentAdd.DeletionLevel);
        Assert.Equal(DeletionPriority.None, recentReq.DeletionLevel);
        Assert.Equal(DeletionPriority.None, recentWatch.DeletionLevel);
        Assert.Equal(DeletionPriority.None, inProgress.DeletionLevel);
        Assert.Contains("Playback in progress", inProgress.DeletionRule);

        // 5% preview does NOT protect and does NOT count as a watch
        Assert.Equal(DeletionPriority.Important, accidentalPreview.DeletionLevel);
        Assert.Equal(65, accidentalPreview.DeletionScore);
    }

    [Fact]
    public async Task SeasonalViewingAcrossTwoYears_FlagsSuggestedFavorite_WithoutAutoLocking()
    {
        var service = CreateService();
        var entry = CreateMovieEntry("HomeAlone.mkv", addedAt: DateTime.UtcNow.AddDays(-1200));
        entry.TautulliHistory.Add(new TautulliHistoryRecord { PlexKey = entry.PlexMovie!.PlexKey, User = "Alice", WatchedAt = new DateTime(2024, 12, 20, 0, 0, 0, DateTimeKind.Utc), Duration = 6000, PercentComplete = 100 });
        entry.TautulliHistory.Add(new TautulliHistoryRecord { PlexKey = entry.PlexMovie!.PlexKey, User = "Alice", WatchedAt = new DateTime(2025, 12, 22, 0, 0, 0, DateTimeKind.Utc), Duration = 6000, PercentComplete = 100 });

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { entry });

        Assert.True(entry.IsSuggestedFavorite);
        Assert.Equal(RetentionPolicyType.Standard, entry.RetentionPolicy); // Never auto-locks permanently
    }

    [Theory]
    [InlineData("forcedUP")]
    [InlineData("forcedDL")]
    public async Task ForcedCrossSeedProtectsTitle(string state)
    {
        var movie = CreateMovieEntry("CrossSeed.mkv");
        movie.LinkedTorrents.Add(new TorrentRecord { State = state });

        await CreateService().PopulateDeletionPrioritiesAsync([movie]);

        Assert.Equal(0, movie.DeletionScore);
    }

    [Theory]
    [InlineData("lts", "movies")]
    [InlineData("cross-seed, LTS", "movies")]
    [InlineData("", "upload.cross-seed")]
    [InlineData("noHL", "to-reupload")]
    public async Task KeptTorrentsAreProtectedWhenStopped(string tags, string category)
    {
        var movie = CreateMovieEntry();
        movie.LinkedTorrents.Add(new TorrentRecord { State = "stoppedUP", Tags = tags, Category = category });
        var other = CreateMovieEntry(tmdbId: 2);
        other.LinkedTorrents.Add(new TorrentRecord { State = "stoppedUP", Tags = "issue", Category = "movies" });

        await CreateService().PopulateDeletionPrioritiesAsync([movie, other]);

        Assert.Equal(0, movie.DeletionScore);
        Assert.StartsWith("Torrent marked", movie.DeletionRule);
        Assert.Equal(65, other.DeletionScore);
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(5, true)]
    public async Task AMovieStoredTwiceIsDroppedOnlyWhenNobodyGotFarInEither(int percentOfOther, bool dropped)
    {
        MatchedMediaEntry File(string key, int percent) => new()
        {
            FileName = $"{key}.mkv", PlexMovie = new() { Title = "Dune", TmdbId = 1, PlexKey = key }, PlexFile = new() { Size = 10 },
            TautulliHistory = [new() { User = "Alice", PlexKey = key, PercentComplete = percent, Duration = 60, WatchedAt = DateTime.UtcNow.AddDays(-120) }]
        };
        List<MatchedMediaEntry> files = [File("hd", percentOfOther), File("4k", 10)];

        await CreateService().PopulateDeletionPrioritiesAsync(files);

        Assert.All(files, f => Assert.Equal(dropped, f.IsDropped));
        Assert.All(TitleRow.Group(files), t => Assert.Equal(dropped, t.Entry.IsDropped));
    }

    [Theory]
    [InlineData(11, 0)]
    [InlineData(12, 5)]
    [InlineData(25, 10)]
    [InlineData(49, 10)]
    [InlineData(50, 15)]
    [InlineData(300, 15)]
    public void MoreSpaceGivesMorePoints(long size, int points) => Assert.Equal(points, DeletionPoints.SpacePoints(size * GiB));

    [Fact]
    public void RowsAreRankedByScoreThenSpace()
    {
        MatchedMediaEntry Movie(string name, int score, long frees) => new() { FileName = name, PlexMovie = new() { PlexKey = name, Title = name }, DeletionScore = score, VerifiedBytes = frees };
        MatchedMediaEntry Season(int number)
        {
            var season = CreateSeason(number);
            (season.DeletionScore, season.VerifiedBytes, season.SonarrSeries) = (80, 30, new() { TvdbId = 5 });
            return season;
        }
        // The show frees 60 in total, so it comes before a movie that frees 50.
        List<MatchedMediaEntry> rows = [Movie("a", 60, 900), Season(2), Movie("b", 80, 50), Movie("c", 100, 1), Season(1), Movie("d", 80, 70)];

        CleanupItem.Rank(rows);

        Assert.Equal(["c", "d", "Show - Season 1", "Show - Season 2", "b", "a"], rows.OrderBy(r => r.CleanupRank).Select(r => r.FileName));
    }

    [Fact]
    public void SeedingRowsAreRankedByTheScoreThatShows()
    {
        MatchedMediaEntry Seeding(string name, int score, long? frees, long size) => new()
        {
            FileName = name, PlexMovie = new() { PlexKey = name, Title = name }, Hold = HoldReason.Seeding,
            DeletionReasons = [new("X", "Never watched", score)], VerifiedBytes = frees, PlexFile = new() { FilePath = name, Size = size }
        };
        MatchedMediaEntry suggested = new() { FileName = "suggested", PlexMovie = new() { PlexKey = "s", Title = "s" }, DeletionScore = 60, DeletionLevel = DeletionPriority.Important };
        List<MatchedMediaEntry> rows = [Seeding("low", 10, 900, 900), Seeding("small", 80, null, 100), Seeding("large", 80, null, 600), Seeding("frees", 80, 50, 50), suggested];

        CleanupItem.Rank(rows);

        Assert.Equal(["suggested", "frees", "large", "small", "low"], rows.OrderBy(r => r.CleanupRank).Select(r => r.FileName));
    }

    [Fact]
    public void WatchProgressShowsWhereEachPersonStopped()
    {
        var seasons = Enumerable.Range(1, 5).Select(CreateSeason).ToList(); // 10 episodes
        Assert.Equal(WatchState.NotWatched, WatchProgress.For(seasons).State);

        Watch(seasons[0].GroupedEntries[0], "Alice", 200);
        Watch(seasons[0].GroupedEntries[1], "Alice", 199);
        seasons[0].GroupedEntries[1].TautulliHistory[^1].PercentComplete = 12;
        var progress = WatchProgress.For(seasons);
        Assert.Equal((WatchState.Started, "1 of 10", "stopped at S01E02, 12%"), (progress.State, progress.Best!.Text, progress.Best.Position));
        Assert.True(progress.IsDropped(DateTime.UtcNow, 90));
        Assert.False(progress.IsDropped(DateTime.UtcNow, 365));

        foreach (var episode in seasons.SelectMany(s => s.GroupedEntries)) Watch(episode, "Bob", 50);
        progress = WatchProgress.For(seasons);
        Assert.Equal(["Bob", "Alice"], progress.Viewers.Select(v => v.User));
        Assert.Equal((WatchState.Watched, "All 10", (string?)null), (progress.State, progress.Best!.Text, progress.Best.Position));

        // One whole season is more than a try, even in a long show.
        Watch(seasons[0].GroupedEntries[1], "Alice", 199);
        Assert.Equal(WatchState.Partly, WatchProgress.For(seasons).Viewers[1].State);

        // Two versions of a movie are one movie.
        var movie = new MatchedMediaEntry { PlexMovie = new() { PlexKey = "1" }, TautulliHistory = [new() { PlexKey = "1", User = "Alice", PercentComplete = 5 }, new() { PlexKey = "2", User = "Alice", PercentComplete = 40 }] };
        Assert.Equal((WatchState.Started, "Stopped at 40%", (string?)null), (movie.Watched.State, movie.Watched.Best!.Text, movie.Watched.Best.Position));
    }

    [Theory]
    [InlineData("stalledUP", "", true)]
    [InlineData("stalledUP", "cross-seed, issue", false)]
    [InlineData("stalledUP", "no-issues", true)]     // Another tag
    [InlineData("downloading", "issue", true)]       // Not finished yet
    public async Task ATrackerErrorDoesNotCountAsSeeding(string state, string tags, bool isProtected)
    {
        var movie = CreateMovieEntry();
        movie.Torrent = new() { Hash = "h1", State = state, Tags = tags };

        await CreateService().PopulateDeletionPrioritiesAsync([movie]);

        Assert.Equal(isProtected, movie.Hold == HoldReason.Seeding);
    }

    [Fact]
    public async Task ASeedingTitleIsScoredButNeverSuggested()
    {
        var movie = CreateMovieEntry();
        movie.Torrent = new() { Hash = "h1", State = "stalledUP" };
        var stopped = CreateMovieEntry();
        stopped.Torrent = new() { Hash = "h1", State = "stoppedUP" };

        await CreateService().PopulateDeletionPrioritiesAsync([movie]);
        await CreateService().PopulateDeletionPrioritiesAsync([stopped]);

        Assert.True(movie.IsScoredOnly);
        Assert.True(movie.ShownScore > 0);
        Assert.Equal(stopped.DeletionReasons.Where(r => !r.Code.StartsWith("SIZE")), movie.DeletionReasons);
        Assert.Equal((0, DeletionPriority.None, HoldReason.Seeding, "Actively seeding"), (movie.DeletionScore, movie.DeletionLevel, movie.Hold, movie.DeletionRule));
        Assert.Null(movie.VerifiedBytes);
        Assert.DoesNotContain(movie.DeletionReasons, r => r.Code.StartsWith("SIZE"));
        Assert.Equal(VerdictKind.NotYet, Verdict.For(movie).Kind);
        Assert.False(DashboardFilter.Includes(movie, "recommended") || DashboardFilter.Includes(movie, "weaker") || DashboardFilter.Includes(movie, "favorites"));
    }

    [Theory]
    [InlineData(79, false)]
    [InlineData(80, true)]
    public async Task APlayCountsAsWatchedFromTheSamePointEverywhere(int percent, bool watched)
    {
        var now = DateTime.UtcNow;
        var movie = CreateMovieEntry();
        TautulliHistoryRecord play = new() { User = "Alice", PlexKey = "1", PercentComplete = percent, Duration = 100, WatchedAt = now.AddDays(-5) };
        movie.TautulliHistory = [play];

        await CreateService().PopulateDeletionPrioritiesAsync([movie]);
        var usage = DashboardInsights.Summarize([new("1", now.AddYears(-1), 1, null, 0, 0)], new[] { play }.ToLookup(h => h.PlexKey), now, 30, true);

        Assert.Equal(watched, play.IsFinished);
        Assert.Equal(watched, WatchProgress.For(movie).State == WatchState.Watched);
        Assert.Equal(watched, new WatchedPlay(null, null, play.WatchedAt, percent).IsFinished);
        Assert.Equal(watched ? 1 : 0, usage.Watched);
        Assert.Equal(!watched, movie.DeletionRule.Contains("Playback in progress"));
    }

    [Fact]
    public async Task ASeedingTitleWatchedLatelyScoresNothingAndSaysWhy()
    {
        var movie = CreateMovieEntry();
        movie.Torrent = new() { Hash = "h1", State = "stalledUP" };
        movie.TautulliHistory = [new() { User = "Alice", PlexKey = "1", PercentComplete = 95, Duration = 100, WatchedAt = DateTime.UtcNow.AddDays(-5) }];

        await CreateService().PopulateDeletionPrioritiesAsync([movie]);

        Assert.Equal(new("WANTED", "Watched within 2 months", 0, HoldReason.Watched), Assert.Single(movie.DeletionReasons));
        Assert.Equal(0, movie.ShownScore);
        Assert.Equal(HoldReason.Seeding, movie.Hold);
    }

    [Fact]
    public async Task ATrackerErrorKeepsTheTitleWhileAnotherTorrentSeeds()
    {
        var movie = CreateMovieEntry();
        movie.Torrent = new() { Hash = "h1", State = "stalledUP", Tags = "issue" };
        movie.LinkedTorrents.Add(new() { Hash = "h2", State = "stalledUP" });

        await CreateService().PopulateDeletionPrioritiesAsync([movie]);

        Assert.Equal(HoldReason.Seeding, movie.Hold);
    }

    [Fact]
    public async Task UnlinkedDownloadIsRecommendedOnlyOnceItStopsSeeding()
    {
        MatchedMediaEntry Download(string state) => new()
        {
            FileName = "Movie.mkv",
            Status = MatchStatus.QbitOnly,
            Torrent = new() { Hash = state, State = state, Size = GiB, AddedOn = DateTimeOffset.UtcNow.AddDays(-100).ToUnixTimeSeconds() }
        };
        var stopped = Download("stoppedUP");
        var seeding = Download("stalledUP");

        await CreateService().PopulateDeletionPrioritiesAsync([stopped, seeding, CreateMovieEntry("Movie")]);

        Assert.True(DashboardFilter.Includes(stopped, "recommended"));
        Assert.Equal(HoldReason.Seeding, seeding.Hold);
    }

    [Theory]
    [InlineData(1, "Movie.mkv", 100)] // Only the download itself
    [InlineData(2, "Movie.mkv", 60)]  // Another link that the scan did not find
    [InlineData(1, "Course.mkv", 55)] // Perhaps the only copy: not recommended, whatever its size
    public async Task AStoppedDownloadNothingElseUsesScores100(int links, string name, int score)
    {
        var download = await ScoreDownloadAsync("stoppedUP", links, name, "", CreateMovieEntry("Movie"));

        Assert.Equal(score, download.DeletionScore);
        Assert.Equal(score >= 60, DashboardFilter.Includes(download, "recommended"));
    }

    [Theory]
    [InlineData(1, "Movie.mkv", "", 100)]
    [InlineData(2, "Movie.mkv", "", 45)]    // A hardlink of something else, so it frees nothing
    [InlineData(1, "Course.mkv", "", 45)]   // Perhaps the only copy
    [InlineData(1, "Movie.mkv", "lts", 45)] // Meant to seed
    public async Task ASecondCopyThatOnlySeedsGoesFirstButIsNotSuggested(int links, string name, string tags, int score)
    {
        // Years unwatched, which is the most that age can give.
        var library = CreateMovieEntry("Movie", addedAt: DateTime.UtcNow.AddDays(-2000));
        library.TautulliHistory.Add(HistoryStart(2000));
        library.Torrent = new() { Hash = "h2", State = "stalledUP" };

        var download = await ScoreDownloadAsync("stalledUP", links, name, tags, library);
        CleanupItem.Rank([library, download]);

        Assert.Equal((HoldReason.Seeding, 0, score), (download.Hold, download.DeletionScore, download.ShownScore));
        Assert.Equal(score == 100 ? 30 * GiB : null, download.VerifiedBytes);
        Assert.Equal(score == 100, download.CleanupRank < library.CleanupRank);
    }

    /// <summary>Scores a download that the scan found, next to a title of the library.</summary>
    private static async Task<MatchedMediaEntry> ScoreDownloadAsync(string state, int links, string name, string tags, MatchedMediaEntry library)
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Add(new AppConfig { Id = 1, RootScanFolder = "/data", FileScannerLastSync = DateTime.UtcNow });
            db.FileRecords.Add(new FileRecord { FilePath = "/data/torrents/a.mkv", Size = 30 * GiB, Allocated = 30 * GiB, Identity = "1", HardlinkCount = links });
            db.TorrentRecords.Add(new() { Hash = "h1", SavePath = "/data/torrents", Files = [new() { TorrentHash = "h1", Name = "a.mkv", Size = 30 * GiB }] });
            await db.SaveChangesAsync();
        }
        var mappings = new Mock<IUserMappingService>();
        mappings.Setup(m => m.GetMappingsAsync()).ReturnsAsync([]);
        var download = new MatchedMediaEntry
        {
            FileName = name,
            Status = MatchStatus.QbitOnly,
            Torrent = new() { Hash = "h1", State = state, Tags = tags, SavePath = "/data/torrents", AddedOn = DateTimeOffset.UtcNow.AddDays(-100).ToUnixTimeSeconds() },
            TorrentFile = new() { TorrentHash = "h1", Name = "a.mkv", Size = 30 * GiB }
        };
        await Parts.Rules(mappings.Object, factory: factory).PopulateDeletionPrioritiesAsync([download, library]);
        return download;
    }

    [Fact]
    public async Task PartlyWatchedMonitoredTitleSaysSo()
    {
        var movie = CreateMovieEntry(monitored: true, addedAt: DateTime.UtcNow.AddDays(-1000));
        movie.TautulliHistory.Add(new() { PlexKey = "plex-1001", User = "Alice", WatchedAt = DateTime.UtcNow.AddDays(-365), Duration = 3000, PercentComplete = 60 });

        await CreateService().PopulateDeletionPrioritiesAsync([movie]);

        Assert.Equal("Started but not finished, last played 12 months ago · monitored, may download again", movie.TopDeletionReason);
        Assert.Equal(30, movie.DeletionScore); // 40 (365 days) - 10 (monitored)
    }

    [Theory]
    [InlineData(SourceHealthState.Healthy, true)]
    [InlineData(SourceHealthState.Overdue, false)]
    public async Task AnOldScanProvesNoFreedSpace(SourceHealthState files, bool frees)
    {
        var health = new Mock<IServiceHealthService>();
        health.Setup(h => h.GetHealthSummaryAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ServiceHealthSummary([new("Files", "general", files, null, null, null)], 0, 1, false, null));
        var mappings = new Mock<IUserMappingService>();
        mappings.Setup(m => m.GetMappingsAsync()).ReturnsAsync([]);
        var movie = CreateMovieEntry(sizeBytes: 60 * GiB);
        using var factory = TestDbContextFactory.CreateInMemory();
        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Add(new AppConfig { Id = 1, RootScanFolder = "/movies", FileScannerLastSync = DateTime.UtcNow });
            db.PlexMovieRecords.Add(new() { PlexKey = "1", MediaFiles = [new() { FilePath = movie.PlexFile!.FilePath, Size = 60 * GiB }] });
            db.FileRecords.Add(new FileRecord { FilePath = movie.PlexFile!.FilePath, Size = 60 * GiB, Allocated = 60 * GiB, Identity = "1", HardlinkCount = 1 });
            await db.SaveChangesAsync();
        }

        await Parts.Rules(mappings.Object, health: health.Object, factory: factory)
            .PopulateDeletionPrioritiesAsync([movie]);

        Assert.False(movie.IsDeletionPausedDueToStaleSync);
        Assert.Equal(frees, movie.HasVerifiedSavings);
        Assert.Equal(frees, movie.DeletionReasons.Any(r => r.Code == "SIZE"));
    }

    [Theory]
    [InlineData("alice", "Requested by alice and not finished")]
    [InlineData("bob", "Requested by alice and unwatched")]
    public async Task ARequestSaysWhetherTheRequesterStarted(string viewer, string expected)
    {
        var movie = CreateMovieEntry();
        movie.SeerRequest = new SeerRequestRecord { RequestedByUsername = "alice", CreatedAt = DateTime.UtcNow.AddYears(-2) };
        movie.TautulliHistory = [new() { PlexKey = "plex-1001", User = viewer, WatchedAt = DateTime.UtcNow.AddYears(-1), PercentComplete = 10, Duration = 600 }];

        await CreateService().PopulateDeletionPrioritiesAsync([movie]);

        Assert.Contains(expected, movie.DeletionReasons.Select(r => r.Description));
    }
}
