using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Retention;

public class DeletionRuleServiceTests
{
    private const long GiB = 1024L * 1024 * 1024;

    private static DeletionRuleService CreateService(
        List<UserMapping>? mappings = null,
        DeletionRuleOptions? options = null,
        IRetentionPolicyService? retentionPolicyService = null,
        IAppConfigService? appConfigService = null)
    {
        var mappingService = new Mock<IUserMappingService>();
        mappingService.Setup(m => m.GetMappingsAsync())
            .ReturnsAsync(mappings ?? new List<UserMapping>());

        return Parts.Rules(mappingService.Object, options, retentionPolicyService, appConfigService);
    }

    private static MatchedMediaEntry CreateMovieEntry(
        string fileName = "Movie.mkv",
        long sizeBytes = 10 * GiB,
        DateTime? addedAt = null,
        bool monitored = false,
        int tmdbId = 1001,
        MatchStatus status = MatchStatus.PlexAndRadarr)
    {
        return new MatchedMediaEntry
        {
            FileName = fileName,
            Status = status,
            PlexMovie = new PlexMovieRecord
            {
                PlexKey = $"plex-{tmdbId}",
                Title = fileName,
                TmdbId = tmdbId,
                AddedAt = addedAt ?? DateTime.UtcNow.AddDays(-730)
            },
            PlexFile = new PlexMovieFileRecord
            {
                FilePath = $"/movies/{fileName}",
                Size = sizeBytes
            },
            RadarrMovie = new RadarrMovieRecord
            {
                Id = 1,
                RadarrMovieId = 1,
                Title = fileName,
                TmdbId = tmdbId,
                Monitored = monitored
            }
        };
    }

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

    // An old play on another title: unwatched days are only counted from the first recorded play.
    private static TautulliHistoryRecord HistoryStart(int daysAgo) =>
        new() { PlexKey = "first", User = "Alice", WatchedAt = DateTime.UtcNow.AddDays(-daysAgo), Duration = 6000, PercentComplete = 100 };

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
        Assert.Contains("Paused", plexMovie.DeletionRule);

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
    public async Task ActiveSeasonProgression_ProtectsSeason_AndFinishedSeasonAdds10()
    {
        var service = CreateService();

        var ep1 = new MatchedMediaEntry { FileName = "S01E01.mkv", PlexEpisode = new PlexEpisodeRecord { PlexKey = "e1" }, PlexEpisodeFile = new PlexEpisodeFileRecord { Size = 2 * GiB } };
        var ep2 = new MatchedMediaEntry { FileName = "S01E02.mkv", PlexEpisode = new PlexEpisodeRecord { PlexKey = "e2" }, PlexEpisodeFile = new PlexEpisodeFileRecord { Size = 2 * GiB } };
        ep1.TautulliHistory.Add(new TautulliHistoryRecord { PlexKey = "e1", User = "Alice", WatchedAt = DateTime.UtcNow.AddDays(-70), Duration = 2500, PercentComplete = 100 });

        var progressingSeason = new MatchedMediaEntry
        {
            FileName = "Show - Season 01",
            IsSeasonGroup = true,
            EpisodeCount = 2,
            SonarrSeries = new SonarrSeriesRecord { Id = 1, Title = "Show", Monitored = false },
            GroupedEntries = new List<MatchedMediaEntry> { ep1, ep2 }
        };

        var doneEp1 = new MatchedMediaEntry { FileName = "S02E01.mkv", PlexEpisode = new PlexEpisodeRecord { PlexKey = "d1" }, PlexEpisodeFile = new PlexEpisodeFileRecord { Size = 2 * GiB } };
        var doneEp2 = new MatchedMediaEntry { FileName = "S02E02.mkv", PlexEpisode = new PlexEpisodeRecord { PlexKey = "d2" }, PlexEpisodeFile = new PlexEpisodeFileRecord { Size = 2 * GiB } };
        doneEp1.TautulliHistory.Add(new TautulliHistoryRecord { PlexKey = "d1", User = "Bob", WatchedAt = DateTime.UtcNow.AddDays(-400), Duration = 2500, PercentComplete = 100 });
        doneEp2.TautulliHistory.Add(new TautulliHistoryRecord { PlexKey = "d2", User = "Bob", WatchedAt = DateTime.UtcNow.AddDays(-365), Duration = 2500, PercentComplete = 100 });

        var finishedSeason = new MatchedMediaEntry
        {
            FileName = "Show - Season 02",
            IsSeasonGroup = true,
            EpisodeCount = 2,
            SonarrSeries = new SonarrSeriesRecord { Id = 1, Title = "Show", Monitored = false },
            GroupedEntries = new List<MatchedMediaEntry> { doneEp1, doneEp2 }
        };

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { progressingSeason, finishedSeason });

        // Alice watched E01 70d ago (< 90d progression window) and hasn't watched E02 -> protected!
        Assert.Equal(DeletionPriority.None, progressingSeason.DeletionLevel);
        Assert.Contains("progressing through season", progressingSeason.DeletionRule);

        // Bob finished both episodes 365d ago: 30 (age) + 10 (unmonitored) + 10 (season finished) = 50 (Normal)
        Assert.Equal(50, finishedSeason.DeletionScore);
        Assert.Equal(DeletionPriority.Normal, finishedSeason.DeletionLevel);
        Assert.Contains(finishedSeason.DeletionReasons, r => r.Code == "SEASON_FINISHED");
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
        Assert.StartsWith("Protected: Torrent marked", movie.DeletionRule);
        Assert.Equal(65, other.DeletionScore);
    }

    private static MatchedMediaEntry CreateEpisode(int season, int episode) => new()
    {
        FileName = $"S{season}E{episode}",
        PlexEpisode = new() { PlexKey = $"{season}-{episode}", ShowPlexKey = "show", SeasonNumber = season, EpisodeNumber = episode, AddedAt = DateTime.UtcNow.AddDays(-1000) },
        PlexEpisodeFile = new() { Size = GiB }
    };

    private static MatchedMediaEntry CreateSeason(int season) => new()
    {
        FileName = $"Show - Season {season}",
        IsSeasonGroup = true,
        SeasonNumber = season,
        EpisodeCount = 2,
        PlexEpisode = CreateEpisode(season, 1).PlexEpisode,
        GroupedEntries = [CreateEpisode(season, 1), CreateEpisode(season, 2)]
    };

    private static void Watch(MatchedMediaEntry episode, string user, int daysAgo) => episode.TautulliHistory.Add(
        new() { PlexKey = episode.PlexEpisode!.PlexKey, User = user, WatchedAt = DateTime.UtcNow.AddDays(-daysAgo), Duration = 2500, PercentComplete = 100 });

    [Theory]
    [InlineData(100, true)]
    [InlineData(200, false)]
    public async Task LaterSeasonsAreProtectedWhileAShowIsInProgress(int daysAgo, bool isProtected)
    {
        var first = CreateSeason(1);
        var second = CreateSeason(2);
        var third = CreateSeason(3);
        first.GroupedEntries.ForEach(e => Watch(e, "Alice", 900));
        second.GroupedEntries.ForEach(e => Watch(e, "Alice", daysAgo));

        await CreateService().PopulateDeletionPrioritiesAsync([first, second, third]);

        Assert.Equal(isProtected, third.DeletionRule.StartsWith("Protected: Earlier part of the show"));
        Assert.Equal(!isProtected, first.DeletionScore > 0); // The show goes as a whole, or waits.
        Assert.Equal(third.DeletionScore, first.DeletionScore);
    }

    [Fact]
    public async Task AShowWaitsUntilNoSeasonIsSeeding()
    {
        var first = CreateSeason(1);
        var second = CreateSeason(2);
        first.GroupedEntries[0].Torrent = new TorrentRecord { Hash = "h1", State = "stalledUP" };

        await CreateService().PopulateDeletionPrioritiesAsync([first, second]);
        Assert.Equal(DeletionRuleService.SeedingRule, first.DeletionRule);
        Assert.Equal("Waiting for the rest of the show: Actively seeding", second.DeletionRule);
        Assert.Equal(0, second.DeletionScore);

        first.GroupedEntries[0].Torrent!.State = "stoppedUP";
        await CreateService().PopulateDeletionPrioritiesAsync([first, second]);
        Assert.True(first.DeletionScore > 0);
        Assert.Equal(first.DeletionScore, second.DeletionScore);
    }

    [Theory]
    [InlineData(1, 391, true)]   // Tried once, long ago
    [InlineData(1, 300, false)]  // Not long enough ago
    [InlineData(4, 391, true)]   // Below a quarter of the show
    [InlineData(5, 391, false)]  // Watched more than a try
    public async Task AFewEpisodesTriedLongAgoCountAsUnwatched(int watched, int daysAgo, bool abandoned)
    {
        var seasons = Enumerable.Range(1, 10).Select(CreateSeason).ToList(); // 20 episodes
        foreach (var episode in seasons.SelectMany(s => s.GroupedEntries).Take(watched)) Watch(episode, "Alice", daysAgo);

        await CreateService().PopulateDeletionPrioritiesAsync(seasons);

        Assert.All(seasons, s => Assert.Equal(abandoned, s.DeletionReasons.Any(r => r.Description.StartsWith($"{watched} of 20 episodes watched, last played "))));
        // Below a quarter it was dropped, not watched, however long ago.
        Assert.All(seasons, s => Assert.Equal(watched == 5, s.DeletionReasons.Any(r => r.Code == "AGE_INACTIVE")));
    }

    [Theory]
    [InlineData("continuing", RetentionPolicyType.Standard, false)]
    [InlineData("upcoming", RetentionPolicyType.Standard, false)]
    [InlineData("ended", RetentionPolicyType.Standard, true)]
    // Not synced since the update.
    [InlineData(null, RetentionPolicyType.Standard, true)]
    [InlineData("continuing", RetentionPolicyType.Delete, true)]
    public async Task AContinuingShowIsOnlySuggestedWhenMarkedByHand(string? status, RetentionPolicyType policy, bool suggested)
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var season = CreateSeason(1);
        // Only the episodes know their series.
        foreach (var episode in season.GroupedEntries)
            episode.SonarrEpisode = new() { Series = new() { Title = "Show", Status = status, Monitored = true } };
        // Someone finished it, so the next season is worth waiting for.
        season.GroupedEntries.ForEach(e => Watch(e, "Alice", 900));
        if (policy != RetentionPolicyType.Standard) await policies.SetPolicyAsync(season, policy);

        await CreateService(retentionPolicyService: policies).PopulateDeletionPrioritiesAsync([season]);

        Assert.Equal(suggested, season.DeletionScore > 0);
        Assert.Equal(!suggested, season.DeletionRule == "Protected: Show is still continuing");
    }

    [Theory]
    // The latest season decides, whatever happened to the earlier ones.
    [InlineData(3, 1000, true)]
    [InlineData(2, 1000, false)]
    // It only arrived now, so the season before decides until people had time to watch it.
    [InlineData(2, 10, true)]
    [InlineData(1, 10, false)]
    public async Task AShowIsFollowedWhenSomeoneFinishedItsLatestSeason(int finished, int arrivedDaysAgo, bool followed)
    {
        List<MatchedMediaEntry> Show(bool monitorsNext)
        {
            var seasons = Enumerable.Range(1, 3).Select(CreateSeason).ToList();
            foreach (var season in seasons) season.SonarrSeries = new() { Title = "Show", Status = "continuing", Monitored = monitorsNext, MonitorsNext = monitorsNext, MonitorsNewSeasons = true };
            foreach (var episode in seasons[2].GroupedEntries.Append(seasons[2])) episode.PlexEpisode!.AddedAt = DateTime.UtcNow.AddDays(-arrivedDaysAgo);
            foreach (var episode in seasons.Take(finished).SelectMany(s => s.GroupedEntries)) Watch(episode, "Alice", 200);
            return seasons;
        }

        var monitored = Show(true);
        await CreateService().PopulateDeletionPrioritiesAsync(monitored);
        Assert.All(monitored, s => Assert.Equal(!followed, s.ShouldUnmonitor));
        Assert.Empty(MonitoringItem.ToStart(monitored, DateTime.UtcNow));

        var stopped = Show(false);
        await CreateService().PopulateDeletionPrioritiesAsync(stopped);
        Assert.All(stopped, s => Assert.False(s.ShouldUnmonitor));
        var start = MonitoringItem.ToStart(stopped, DateTime.UtcNow);
        if (followed) Assert.Equal("Monitor next seasons", NextSeason.For(stopped, DateTime.UtcNow)!.Answer);
        else Assert.Empty(start);
    }

    [Theory]
    [InlineData("ended", 3, false)]
    [InlineData("continuing", 3, true)]
    [InlineData("continuing", 2, false)]
    public async Task AnUnmonitoredShowThatReturnsIsMonitoredAgainWhenItWasWatched(string status, int finished, bool suggested)
    {
        var seasons = Enumerable.Range(1, 3).Select(CreateSeason).ToList();
        // As it is left after the show was unmonitored when it ended.
        foreach (var season in seasons) season.SonarrSeries = new() { Title = "Show", Status = status, Monitored = false, MonitorsNext = false, MonitorsNewSeasons = false };
        foreach (var episode in seasons[2].GroupedEntries.Append(seasons[2])) episode.PlexEpisode!.AddedAt = DateTime.UtcNow.AddDays(-1000);
        foreach (var episode in seasons.Take(finished).SelectMany(s => s.GroupedEntries)) Watch(episode, "Alice", 700);

        await CreateService().PopulateDeletionPrioritiesAsync(seasons);

        Assert.Equal(suggested ? "Monitor next seasons" : null, NextSeason.For(seasons, DateTime.UtcNow)?.Answer);
    }

    [Theory]
    [InlineData(false, "", false)]
    [InlineData(true, "", true)]
    [InlineData(false, "5", true)]
    // Another Sonarr that would download the next season still counts.
    [InlineData(false, "", true, true)]
    public async Task AShowWithOnlyAnAiringSeasonLeftHasNothingToStop(bool monitorsNew, string empty, bool listed, bool second = false)
    {
        SonarrSeriesRecord Series(bool later, string waiting) => new() { Title = "Show", Status = "continuing", Monitored = true, MonitorsNext = true, MonitorsNewSeasons = later, AiringSeasons = "3", EmptySeasons = waiting };
        var seasons = Enumerable.Range(1, 3).Select(CreateSeason).ToList();
        foreach (var season in seasons) season.SonarrSeries = Series(monitorsNew, empty);
        if (second) seasons[1].SonarrSeries = Series(true, "");
        Watch(seasons[0].GroupedEntries[0], "Alice", 200);

        await CreateService().PopulateDeletionPrioritiesAsync(seasons);

        Assert.All(seasons, s => Assert.Equal(listed, s.ShouldUnmonitor));
        // It still gets episodes, so it is not suggested for deletion either.
        Assert.All(seasons, s => Assert.Equal((0, listed ? DeletionRuleService.UnmonitorRule : "Protected: Show is still continuing"), (s.DeletionScore, s.DeletionRule)));
        var item = MonitoringItem.ToStop(seasons, DateTime.UtcNow).SingleOrDefault();
        Assert.Equal((listed, listed), (item != null, item?.Series?.CanUnmonitorNext == true));
    }

    [Fact]
    public async Task TheShowThatAirsFirstIsStoppedFirst()
    {
        var all = new List<MatchedMediaEntry>();
        foreach (var (id, empty, size) in new[] { (1, "", 900), (2, "4", 10), (3, "4", 20), (4, "4", 5), (5, "", 1000), (6, "2", 15) })
        {
            var seasons = Enumerable.Range(1, 3).Select(CreateSeason).ToList();
            foreach (var season in seasons)
            {
                foreach (var part in season.GroupedEntries) part.PlexEpisodeFile!.Size = size;
                season.SonarrSeries = new() { Id = id, TvdbId = 100 + id, Title = $"Show {id}", Status = "continuing", Monitored = true, MonitorsNext = true, MonitorsNewSeasons = true, EmptySeasons = empty };
                foreach (var part in season.GroupedEntries.Append(season)) if (part.PlexEpisode != null) part.PlexEpisode.ShowPlexKey = $"show{id}";
            }
            Watch(seasons[0].GroupedEntries[0], "Alice", 200);
            await CreateService().PopulateDeletionPrioritiesAsync(seasons);
            all.AddRange(seasons);
        }

        var now = DateTime.UtcNow;
        var items = MonitoringItem.ToStop(all, now, new Dictionary<int, DateTime> { [2] = now.AddDays(48.5), [4] = now.AddDays(3.5), [6] = now.AddDays(-900) });
        // By date to come, then those that wait for a season without one, then by size.
        Assert.Equal(["Show 4", "Show 2", "Show 3", "Show 6", "Show 5", "Show 1"], items.Select(i => i.Title));
        Assert.Equal($"airs in 3 days · {Statsarr.Helpers.FormattingHelper.FormatSize(10)} per season", items[0].When);
        Assert.StartsWith("played ", items[2].When);
        Assert.EndsWith($" ago · {Statsarr.Helpers.FormattingHelper.FormatSize(40)} per season", items[2].When);
    }

    [Fact]
    public async Task OnlyASeasonThatSonarrWaitsForHasADateToStopIt()
    {
        using var factory = TestDbContextFactory.CreateSqlite();
        var (now, later) = (DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(40));
        using (var db = factory.CreateDbContext())
        {
            db.SonarrInstances.Add(new() { Id = 1, Name = "TV" });
            db.SonarrSeriesRecords.AddRange(
                new() { Id = 1, SonarrInstanceId = 1, SonarrSeriesId = 1, Title = "Waits", Monitored = true, EmptySeasons = "2,5,6", AiringSeasons = "4" },
                new() { Id = 2, SonarrInstanceId = 1, SonarrSeriesId = 2, Title = "No date", Monitored = true, EmptySeasons = "2" },
                new() { Id = 3, SonarrInstanceId = 1, SonarrSeriesId = 3, Title = "Off", Monitored = false, EmptySeasons = "2" },
                new() { Id = 4, SonarrInstanceId = 1, SonarrSeriesId = 4, Title = "Only old", Monitored = true, EmptySeasons = "1,2" });
            void Add(int show, int season, int number, DateTime? airs) => db.SonarrEpisodeRecords.Add(new() { SonarrEpisodeId = show * 100 + season * 10 + number, SonarrSeriesRecordId = show, SeasonNumber = season, EpisodeNumber = number, AirDateUtc = airs });
            Add(1, 2, 1, now.AddDays(-1500));
            Add(1, 4, 9, now.AddDays(1));
            Add(1, 5, 1, later);
            Add(1, 5, 2, later.AddDays(7));
            Add(1, 6, 1, null);
            Add(2, 2, 1, null);
            Add(3, 2, 1, later);
            Add(4, 1, 1, now.AddDays(-900));
            Add(4, 2, 1, now.AddDays(-500));
            db.SaveChanges();
        }
        var airs = await new DashboardInsights(factory, null!).LoadNextAiringAsync();
        // An old season that was never found does not hide the one to come.
        Assert.Equal([(1, later), (4, now.AddDays(-500))], airs.OrderBy(a => a.Key).Select(a => (a.Key, a.Value)));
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
    // Played in the last 30 days, in the last 90 days, dropped, and never played.
    [InlineData(20, true, false, "Protected: Show is still continuing")]
    [InlineData(80, true, true, "Protected: Show is still continuing")]
    [InlineData(200, true, true, DeletionRuleService.UnmonitorRule)]
    [InlineData(200, false, false, null)]
    [InlineData(0, true, true, DeletionRuleService.UnmonitorRule)]
    [InlineData(0, false, false, null)]
    public async Task AContinuingShowNobodyWatchesIsUnmonitoredBeforeItIsSuggested(int daysAgo, bool monitorsNext, bool unmonitor, string? rule)
    {
        var seasons = Enumerable.Range(1, 3).Select(CreateSeason).ToList();
        foreach (var season in seasons) season.SonarrSeries = new() { Title = "Show", Status = "continuing", Monitored = true, MonitorsNext = monitorsNext };
        if (daysAgo > 0) Watch(seasons[0].GroupedEntries[0], "Alice", daysAgo);

        await CreateService().PopulateDeletionPrioritiesAsync(seasons);

        Assert.All(seasons, s => Assert.Equal(unmonitor, s.ShouldUnmonitor));
        Assert.All(seasons, s => Assert.Equal(daysAgo == 200, s.IsDropped));
        var items = MonitoringItem.ToStop(seasons, DateTime.UtcNow);
        if (!unmonitor) Assert.Empty(items);
        else
        {
            var item = Assert.Single(items); // One line for the whole show.
            Assert.Equal(("Show", seasons.Sum(s => s.TotalSize) / 3), (item.Title, item.SeasonSize));
            Assert.Equal("S03 · 0/2 watched", item.Progress);
            Assert.EndsWith(daysAgo == 0 ? "never played" : " ago", item.LastPlayed);
            Assert.StartsWith(daysAgo == 0 ? "Season 3: 0 of 2 watched · never played" : "Season 3: 0 of 2 watched · show last played ", item.Reason);
        }
        if (rule != null) Assert.All(seasons, s => Assert.Equal(rule, s.DeletionRule));
        else Assert.All(seasons, s => Assert.DoesNotContain("continuing", s.DeletionRule));
    }

    [Theory]
    [InlineData(11, 0)]
    [InlineData(12, 5)]
    [InlineData(25, 10)]
    [InlineData(49, 10)]
    [InlineData(50, 15)]
    [InlineData(300, 15)]
    public void MoreSpaceGivesMorePoints(long size, int points) => Assert.Equal(points, DeletionRuleService.SpacePoints(size * GiB));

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
            FileName = name, PlexMovie = new() { PlexKey = name, Title = name }, DeletionRule = DeletionRuleService.SeedingRule,
            DeletionReasons = [new("X", "Never watched", score)], VerifiedBytes = frees, PlexFile = new() { FilePath = name, Size = size }
        };
        MatchedMediaEntry suggested = new() { FileName = "suggested", PlexMovie = new() { PlexKey = "s", Title = "s" }, DeletionScore = 60, DeletionLevel = DeletionPriority.Important };
        List<MatchedMediaEntry> rows = [Seeding("low", 10, 900, 900), Seeding("small", 80, null, 100), Seeding("large", 80, null, 600), Seeding("frees", 80, 50, 50), suggested];

        CleanupItem.Rank(rows);

        Assert.Equal(["suggested", "frees", "large", "small", "low"], rows.OrderBy(r => r.CleanupRank).Select(r => r.FileName));
    }

    [Fact]
    public void WatchHistoryListsEveryPlayByPersonAndSeason()
    {
        var seasons = Enumerable.Range(1, 2).Select(CreateSeason).ToList(); // 2 episodes each
        foreach (var episode in seasons.SelectMany(s => s.GroupedEntries)) Watch(episode, "Bob", 300);
        Watch(seasons[0].GroupedEntries[0], "Alice", 200);
        Watch(seasons[0].GroupedEntries[0], "Alice", 20); // Again.
        Watch(seasons[1].GroupedEntries[1], "alice", 100);
        seasons[1].GroupedEntries[1].TautulliHistory[^1].PercentComplete = 12;

        var people = WatchHistory.For(seasons);

        // The last one who played comes first, and so does the season they played last.
        Assert.Equal(["Alice", "Bob"], people.Select(p => p.Viewer.User));
        Assert.Equal([(1, 1, 2, 2), (2, 0, 2, 1)], people[0].Seasons.Select(s => (s.Season!.Value, s.Completed, s.Total, s.Plays.Count)));
        Assert.True(people[0].Seasons[0].First < people[0].Seasons[0].Last);
        Assert.Equal((2, 12, false), (people[0].Seasons[1].Plays[0].Episode!.Value, people[0].Seasons[1].Plays[0].Percent, people[0].Seasons[1].Plays[0].IsFinished));

        var movie = new MatchedMediaEntry { PlexMovie = new() { PlexKey = "1" }, TautulliHistory = [new() { PlexKey = "1", User = "Alice", PercentComplete = 95 }] };
        var only = Assert.Single(Assert.Single(WatchHistory.For([movie])).Seasons);
        Assert.Equal((null, 1, 1), (only.Season, only.Completed, only.Total));
        Assert.Null(WatchHistory.For([movie])[0].Summary);
        movie.TautulliHistory.Add(new() { PlexKey = "1", User = "Alice", PercentComplete = 90, WatchedAt = DateTime.UtcNow });
        Assert.Equal(("2 times", 90), (WatchHistory.For([movie])[0].Summary, WatchHistory.For([movie])[0].Seasons[0].Plays[0].Percent));
        Assert.Equal("Watched 2 times", movie.Watched.Best!.TextWithRepeats);
        Assert.Equal(("1 of 4 · 1 rewatched", people[0].Seasons[0].First), (people[0].Viewer.TextWithRepeats, people[0].Viewer.FirstWatched));
        Assert.StartsWith("1 of 2 · ", people[0].Seasons[0].Summary);
        Assert.Equal("1 of 4", people[0].Summary); // The one they watched twice counts once.
        Assert.Empty(WatchHistory.For([new()]));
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
    [InlineData(true, "MONITORED")]
    [InlineData(false, "UNMONITORED")]
    public async Task AShowIsMonitoredOnlyWhenTheSeriesIs(bool series, string code)
    {
        var season = CreateSeason(1);
        season.SonarrSeries = new() { Title = "Show", Monitored = series };
        foreach (var episode in season.GroupedEntries)
        {
            episode.SonarrSeries = season.SonarrSeries;
            episode.SonarrEpisode = new() { Monitored = true, Series = season.SonarrSeries };
        }

        await CreateService().PopulateDeletionPrioritiesAsync([season]);

        Assert.Contains(season.DeletionReasons, r => r.Code == code);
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

        Assert.Equal(isProtected, movie.DeletionRule == DeletionRuleService.SeedingRule);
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
        Assert.Equal((0, DeletionPriority.None, DeletionRuleService.SeedingRule), (movie.DeletionScore, movie.DeletionLevel, movie.DeletionRule));
        Assert.Null(movie.VerifiedBytes);
        Assert.DoesNotContain(movie.DeletionReasons, r => r.Code.StartsWith("SIZE"));
        Assert.Equal(VerdictKind.NotYet, Verdict.For(movie).Kind);
        Assert.False(DashboardFilter.Includes(movie, "recommended") || DashboardFilter.Includes(movie, "weaker") || DashboardFilter.Includes(movie, "favorites"));
    }

    [Fact]
    public async Task ASeedingTitleWatchedLatelyScoresNothingAndSaysWhy()
    {
        var movie = CreateMovieEntry();
        movie.Torrent = new() { Hash = "h1", State = "stalledUP" };
        movie.TautulliHistory = [new() { User = "Alice", PlexKey = "1", PercentComplete = 95, Duration = 100, WatchedAt = DateTime.UtcNow.AddDays(-5) }];

        await CreateService().PopulateDeletionPrioritiesAsync([movie]);

        Assert.Equal("Watched within 2 months", Assert.Single(movie.DeletionReasons).Description);
        Assert.Equal(0, movie.ShownScore);
        Assert.Equal(DeletionRuleService.SeedingRule, movie.DeletionRule);
    }

    [Fact]
    public async Task ASeedingShowIsScoredAsAWhole()
    {
        var first = CreateSeason(1);
        var second = CreateSeason(2);
        first.GroupedEntries[0].Torrent = new() { Hash = "h1", State = "stalledUP" };

        await CreateService().PopulateDeletionPrioritiesAsync([first, second]);

        Assert.NotEmpty(first.DeletionReasons);
        Assert.Equal(first.DeletionReasons, second.DeletionReasons);
        Assert.All(new[] { first, second }, s => Assert.Equal((0, DeletionPriority.None), (s.DeletionScore, s.DeletionLevel)));
        Assert.Equal(first.ShownScore, Assert.Single(TitleRow.Group([first, second])).Entry.ShownScore);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]   // One season still seeds
    [InlineData(false, false)] // Only the first season is marked
    public async Task AMarkedShowKeepsTheScoreOfTheWholeShow(bool wholeShow, bool seeds)
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);
        var seasons = Enumerable.Range(1, 10).Select(CreateSeason).ToList(); // 20 episodes
        Watch(seasons[0].GroupedEntries[0], "Alice", 391);
        if (seeds) seasons[0].GroupedEntries[0].Torrent = new() { Hash = "h1", State = "stalledUP" };
        var service = CreateService(retentionPolicyService: policies);

        await service.PopulateDeletionPrioritiesAsync(seasons);
        var before = Assert.Single(TitleRow.Group(seasons)).Entry;
        Assert.Contains(before.DeletionReasons, r => r.Description.StartsWith("1 of 20 episodes watched"));

        foreach (var row in Decisions.MarkRows(wholeShow ? before : seasons[0], wholeShow ? seasons : [seasons[0]], onlyThis: !wholeShow)) await policies.MarkForDeletionAsync(row);
        await service.PopulateDeletionPrioritiesAsync(seasons);

        var rows = TitleRow.Group(seasons);
        Assert.Equal(wholeShow ? 1 : 2, rows.Count);
        var marked = Assert.Single(rows, r => r.Entry.RetentionPolicy == RetentionPolicyType.Delete).Entry;
        Assert.Equal(wholeShow, marked.DeletionReasons.Any(r => r.Description.StartsWith("1 of 20 episodes watched")));
        if (wholeShow) Assert.Equal((before.ShownScore, before.DeletionScore), (marked.ShownScore, marked.DeletionScore));
    }

    [Fact]
    public async Task AShowDroppedPartwayScoresAsUnwatched()
    {
        var seasons = Enumerable.Range(1, 10).Select(CreateSeason).ToList();
        Watch(seasons[0].GroupedEntries[0], "Alice", 200);

        await CreateService().PopulateDeletionPrioritiesAsync(seasons);

        Assert.All(seasons, s => Assert.Contains(s.DeletionReasons, r => r is { Code: "AGE_UNWATCHED", Description: "Tried, then dropped 6 months ago", ScoreDelta: 27 }));
    }

    [Fact]
    public async Task ATrackerErrorKeepsTheTitleWhileAnotherTorrentSeeds()
    {
        var movie = CreateMovieEntry();
        movie.Torrent = new() { Hash = "h1", State = "stalledUP", Tags = "issue" };
        movie.LinkedTorrents.Add(new() { Hash = "h2", State = "stalledUP" });

        await CreateService().PopulateDeletionPrioritiesAsync([movie]);

        Assert.Equal(DeletionRuleService.SeedingRule, movie.DeletionRule);
    }

    [Fact]
    public async Task ASeasonTheViewerFinishedAfterwardsIsNotNext()
    {
        var first = CreateSeason(1);
        var second = CreateSeason(2);
        first.GroupedEntries.ForEach(e => Watch(e, "Alice", 150));
        second.GroupedEntries.ForEach(e => Watch(e, "Alice", 120));

        await CreateService().PopulateDeletionPrioritiesAsync([first, second]);

        Assert.DoesNotContain("Protected", second.DeletionRule);
    }

    [Fact]
    public async Task ASingleEpisodeAfterTheLastWatchedOneIsProtected()
    {
        var watched = CreateEpisode(1, 3);
        Watch(watched, "Alice", 100);
        var next = CreateEpisode(1, 4);
        var previous = CreateEpisode(1, 2);

        await CreateService().PopulateDeletionPrioritiesAsync([watched, next, previous]);

        Assert.StartsWith("Protected: Earlier part of the show", next.DeletionRule);
        Assert.DoesNotContain("Protected", previous.DeletionRule);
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
        Assert.Equal(DeletionRuleService.SeedingRule, seeding.DeletionRule);
    }

    [Theory]
    [InlineData(1, "Movie.mkv", 100)] // Only the download itself
    [InlineData(2, "Movie.mkv", 60)]  // Another link that the scan did not find
    [InlineData(1, "Course.mkv", 55)] // Perhaps the only copy: not recommended, whatever its size
    public async Task AStoppedDownloadNothingElseUsesScores100(int links, string name, int score)
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Add(new AppConfig { Id = 1, RootScanFolder = "/data", FileScannerLastSync = DateTime.UtcNow });
            db.FileRecords.Add(new FileRecord { FilePath = "/data/torrents/a.mkv", Size = 30 * GiB, Allocated = 30 * GiB, Identity = "1", HardlinkCount = links });
            db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "h1", Name = "a.mkv", Size = 30 * GiB });
            await db.SaveChangesAsync();
        }
        var mappings = new Mock<IUserMappingService>();
        mappings.Setup(m => m.GetMappingsAsync()).ReturnsAsync([]);
        var download = new MatchedMediaEntry
        {
            FileName = name,
            Status = MatchStatus.QbitOnly,
            Torrent = new() { Hash = "h1", State = "stoppedUP", SavePath = "/data/torrents", AddedOn = DateTimeOffset.UtcNow.AddDays(-100).ToUnixTimeSeconds() },
            TorrentFile = new() { TorrentHash = "h1", Name = "a.mkv", Size = 30 * GiB }
        };

        await Parts.Rules(mappings.Object, factory: factory)
            .PopulateDeletionPrioritiesAsync([download, CreateMovieEntry("Movie")]);

        Assert.Equal(score, download.DeletionScore);
        Assert.Equal(score >= 60, DashboardFilter.Includes(download, "recommended"));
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

    [Fact]
    public async Task OneEpisodeCannotCompleteSeasonOrRequest()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var policies = Parts.Policies(factory);

        var first = new MatchedMediaEntry { PlexEpisode = new() { PlexKey = "1", ShowPlexKey = "s" }, PlexEpisodeFile = new() { Size = 100 } };
        first.TautulliHistory.Add(new() { PlexKey = "1", User = "viewer", PercentComplete = 100, WatchedAt = DateTime.UtcNow.AddYears(-1) });
        var second = new MatchedMediaEntry { PlexEpisode = new() { PlexKey = "2", ShowPlexKey = "s" }, PlexEpisodeFile = new() { Size = 100 } };
        var season = new MatchedMediaEntry
        {
            IsSeasonGroup = true,
            EpisodeCount = 2,
            GroupedEntries = [first, second],
            PlexEpisode = first.PlexEpisode,
            SeerRequest = new() { RequestedByUsername = "viewer", CreatedAt = DateTime.UtcNow.AddYears(-2) }
        };

        await policies.SetPolicyAsync(season, RetentionPolicyType.Disposable);
        await CreateService(retentionPolicyService: policies).PopulateDeletionPrioritiesAsync([season]);

        Assert.DoesNotContain(season.DeletionReasons, r => r.Code.Contains("DISPOSABLE") || r.Code is "REQUESTER_COMPLETED" or "SEASON_FINISHED");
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
