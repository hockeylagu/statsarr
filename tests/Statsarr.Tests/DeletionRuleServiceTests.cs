using Microsoft.Extensions.Logging;
using Moq;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests;

public class DeletionRuleServiceTests
{
    private const long Gb = 1024L * 1024 * 1024;

    private readonly Mock<IUserMappingService> _mappingService = new();
    private readonly Mock<ILogger<DeletionRuleService>> _logger = new();

    private DeletionRuleService CreateService(DeletionRuleOptions? options = null, List<UserMapping>? mappings = null)
    {
        _mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(mappings ?? new List<UserMapping>());
        return new DeletionRuleService(_mappingService.Object, _logger.Object, options);
    }

    private static MatchedMediaEntry CreateMovieEntry(
        MatchStatus status = MatchStatus.PlexAndRadarr,
        long sizeBytes = 10L * Gb,
        int addedDaysAgo = 200,
        bool monitored = true)
    {
        return new MatchedMediaEntry
        {
            FileName = "Movie.mkv",
            Status = status,
            PlexMovie = new PlexMovieRecord
            {
                PlexKey = "movie-1",
                Title = "Test Movie",
                AddedAt = DateTime.UtcNow.AddDays(-addedDaysAgo)
            },
            PlexFile = new PlexMovieFileRecord
            {
                FilePath = "Movie.mkv",
                Size = sizeBytes
            },
            RadarrMovie = status is MatchStatus.PlexAndRadarr or MatchStatus.AllThreeRadarr or MatchStatus.RadarrAndQbit or MatchStatus.RadarrOnly
                ? new RadarrMovieRecord { Title = "Test Movie", Monitored = monitored }
                : null
        };
    }

    [Fact]
    public async Task PopulateDeletionPrioritiesAsync_ZeroSize_ReturnsNone()
    {
        var entry = CreateMovieEntry(status: MatchStatus.PlexOnly, sizeBytes: 0, addedDaysAgo: 400);
        var service = CreateService();

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { entry });

        Assert.Equal(DeletionPriority.None, entry.DeletionLevel);
        Assert.Equal(0, entry.DeletionScore);
        Assert.Equal("No files on disk (0 B)", entry.DeletionRule);
        Assert.Empty(entry.DeletionReasons);
    }

    [Fact]
    public async Task PopulateDeletionPrioritiesAsync_ActivelySeeding_IsProtected()
    {
        var entry = CreateMovieEntry(status: MatchStatus.AllThreeRadarr, sizeBytes: 15L * Gb, addedDaysAgo: 400, monitored: false);
        entry.Torrent = new TorrentRecord { Hash = "h1", Name = "Movie", State = "uploading" };
        var service = CreateService();

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { entry });

        Assert.Equal(DeletionPriority.None, entry.DeletionLevel);
        Assert.Equal(0, entry.DeletionScore);
        Assert.Equal("Protected: actively seeding", entry.DeletionRule);
    }

    [Fact]
    public async Task PopulateDeletionPrioritiesAsync_RecentlyAdded_IsProtected()
    {
        var entry = CreateMovieEntry(status: MatchStatus.PlexAndRadarr, sizeBytes: 15L * Gb, addedDaysAgo: 10, monitored: false);
        var service = CreateService();

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { entry });

        Assert.Equal(DeletionPriority.None, entry.DeletionLevel);
        Assert.Equal(0, entry.DeletionScore);
        Assert.Equal("Protected: added within 30 days", entry.DeletionRule);
    }

    [Fact]
    public async Task PopulateDeletionPrioritiesAsync_RecentlyRequested_IsProtected()
    {
        var entry = CreateMovieEntry(status: MatchStatus.PlexAndRadarr, sizeBytes: 15L * Gb, addedDaysAgo: 45, monitored: false);
        entry.SeerRequest = new SeerRequestRecord
        {
            Title = "Test Movie",
            MediaType = "movie",
            RequestedByUsername = "alice",
            CreatedAt = DateTime.UtcNow.AddDays(-45)
        };
        var service = CreateService();

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { entry });

        Assert.Equal(DeletionPriority.None, entry.DeletionLevel);
        Assert.Equal(0, entry.DeletionScore);
        Assert.Equal("Protected: requested within 90 days", entry.DeletionRule);
    }

    [Fact]
    public async Task PopulateDeletionPrioritiesAsync_RecentlyWatched_IsProtected()
    {
        var entry = CreateMovieEntry(status: MatchStatus.PlexOnly, sizeBytes: 15L * Gb, addedDaysAgo: 400);
        entry.TautulliHistory.Add(new TautulliHistoryRecord
        {
            PlexKey = "movie-1",
            User = "bob",
            WatchedAt = DateTime.UtcNow.AddDays(-20),
            Duration = 5400,
            PercentComplete = 92
        });
        var service = CreateService();

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { entry });

        Assert.Equal(DeletionPriority.None, entry.DeletionLevel);
        Assert.Equal(0, entry.DeletionScore);
        Assert.Equal("Protected: watched within 60 days", entry.DeletionRule);
    }

    [Fact]
    public async Task PopulateDeletionPrioritiesAsync_ProtectMonitoredOption_ProtectsMonitoredItems()
    {
        var entry = CreateMovieEntry(status: MatchStatus.PlexAndRadarr, sizeBytes: 15L * Gb, addedDaysAgo: 400, monitored: true);
        var service = CreateService(new DeletionRuleOptions { ProtectMonitored = true });

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { entry });

        Assert.Equal(DeletionPriority.None, entry.DeletionLevel);
        Assert.Equal(0, entry.DeletionScore);
        Assert.Equal("Protected: monitored in Radarr/Sonarr", entry.DeletionRule);
    }

    [Fact]
    public async Task PopulateDeletionPrioritiesAsync_AccidentalShortPlay_DoesNotProtectOrCountAsValidWatch()
    {
        var entry = CreateMovieEntry(status: MatchStatus.PlexAndRadarr, sizeBytes: 10L * Gb, addedDaysAgo: 200, monitored: true);
        entry.TautulliHistory.Add(new TautulliHistoryRecord
        {
            PlexKey = "movie-1",
            User = "bob",
            WatchedAt = DateTime.UtcNow.AddDays(-5),
            Duration = 120,
            PercentComplete = 5
        });
        var service = CreateService();

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { entry });

        // Short play ignored -> treated as unwatched (added > 180d -> +40)
        Assert.Equal(DeletionPriority.Normal, entry.DeletionLevel);
        Assert.Equal(40, entry.DeletionScore);
        Assert.Contains(entry.DeletionReasons, r => r.Code == "UNWATCHED_VERY_STALE");
    }

    [Fact]
    public async Task PopulateDeletionPrioritiesAsync_NormalPlexAndRadarr_NotFlaggedAsOrphan()
    {
        var recentEntry = CreateMovieEntry(status: MatchStatus.PlexAndRadarr, sizeBytes: 10L * Gb, addedDaysAgo: 5, monitored: true);
        var staleEntry = CreateMovieEntry(status: MatchStatus.PlexAndRadarr, sizeBytes: 10L * Gb, addedDaysAgo: 120, monitored: true);
        var service = CreateService();

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { recentEntry, staleEntry });

        Assert.Equal(DeletionPriority.None, recentEntry.DeletionLevel);

        Assert.Equal(DeletionPriority.Low, staleEntry.DeletionLevel); // Unwatched stale (+25) only, NOT Critical orphan
        Assert.Equal(25, staleEntry.DeletionScore);
        Assert.DoesNotContain(staleEntry.DeletionReasons, r => r.Code.StartsWith("ORPHAN_"));
    }

    [Fact]
    public async Task PopulateDeletionPrioritiesAsync_SmallQbitOnlyOrphan_IsNotErasedToNone()
    {
        var entry = new MatchedMediaEntry
        {
            FileName = "tiny-orphan.mkv",
            Status = MatchStatus.QbitOnly,
            Torrent = new TorrentRecord
            {
                Hash = "h-small",
                Name = "Tiny Orphan",
                State = "paused",
                AddedOn = DateTimeOffset.UtcNow.AddDays(-50).ToUnixTimeSeconds()
            },
            TorrentFile = new TorrentFileRecord
            {
                TorrentHash = "h-small",
                Name = "tiny-orphan.mkv",
                Size = 500L * 1024 * 1024 // 500 MB (< 2 GB)
            }
        };
        var service = CreateService();

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { entry });

        // QbitOnly (+45) + Small (-5) = 40 -> Normal
        Assert.Equal(DeletionPriority.Normal, entry.DeletionLevel);
        Assert.Equal(40, entry.DeletionScore);
        Assert.Contains(entry.DeletionReasons, r => r.Code == "ORPHAN_QBIT");
        Assert.Contains(entry.DeletionReasons, r => r.Code == "SIZE_SMALL");
    }

    [Fact]
    public async Task PopulateDeletionPrioritiesAsync_SmallLowScoreCandidate_ClampsToAtLeastOne()
    {
        // Unmonitored (+15) only, watched 100 days ago (not protected, not >180d inactive), small size (-5) => 10
        // Even if only a tiny positive signal existed, score never drops below 1.
        var entry = CreateMovieEntry(status: MatchStatus.PlexAndRadarr, sizeBytes: 500L * 1024 * 1024, addedDaysAgo: 200, monitored: false);
        entry.TautulliHistory.Add(new TautulliHistoryRecord
        {
            PlexKey = "movie-1",
            User = "bob",
            WatchedAt = DateTime.UtcNow.AddDays(-100),
            Duration = 5400,
            PercentComplete = 100
        });
        var service = CreateService();

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { entry });

        Assert.Equal(DeletionPriority.Low, entry.DeletionLevel);
        Assert.Equal(10, entry.DeletionScore); // +15 - 5 = 10
    }

    [Fact]
    public async Task PopulateDeletionPrioritiesAsync_InactivityThresholds_ScoreCorrectly()
    {
        var inactive180 = CreateMovieEntry(status: MatchStatus.PlexAndRadarr, sizeBytes: 10L * Gb, addedDaysAgo: 300, monitored: true);
        inactive180.TautulliHistory.Add(new TautulliHistoryRecord
        {
            PlexKey = "movie-1",
            User = "bob",
            WatchedAt = DateTime.UtcNow.AddDays(-200),
            Duration = 5400,
            PercentComplete = 95
        });

        var inactive360 = CreateMovieEntry(status: MatchStatus.PlexAndRadarr, sizeBytes: 10L * Gb, addedDaysAgo: 500, monitored: true);
        inactive360.TautulliHistory.Add(new TautulliHistoryRecord
        {
            PlexKey = "movie-1",
            User = "bob",
            WatchedAt = DateTime.UtcNow.AddDays(-400),
            Duration = 5400,
            PercentComplete = 95
        });

        var service = CreateService();
        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { inactive180, inactive360 });

        Assert.Equal(DeletionPriority.Normal, inactive180.DeletionLevel);
        Assert.Equal(30, inactive180.DeletionScore);

        Assert.Equal(DeletionPriority.Normal, inactive360.DeletionLevel);
        Assert.Equal(50, inactive360.DeletionScore);
    }

    [Fact]
    public async Task PopulateDeletionPrioritiesAsync_RequesterWatchedAfterProtection_AddsBonusUsingMappingAndFallbacks()
    {
        var entry = CreateMovieEntry(status: MatchStatus.PlexAndRadarr, sizeBytes: 10L * Gb, addedDaysAgo: 200, monitored: true);
        entry.SeerRequest = new SeerRequestRecord
        {
            Title = "Test Movie",
            MediaType = "movie",
            RequestedByUsername = "SeerAlice",
            PlexUsername = "PlexAlice",
            CreatedAt = DateTime.UtcNow.AddDays(-200)
        };
        entry.TautulliHistory.Add(new TautulliHistoryRecord
        {
            PlexKey = "movie-1",
            User = "tautulli_alice",
            WatchedAt = DateTime.UtcNow.AddDays(-100),
            Duration = 5400,
            PercentComplete = 95
        });

        var mappings = new List<UserMapping>
        {
            new() { SeerUsername = "seeralice", TautulliUsername = "Tautulli_Alice" }
        };
        var service = CreateService(mappings: mappings);

        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { entry });

        Assert.Equal(DeletionPriority.Low, entry.DeletionLevel);
        Assert.Equal(20, entry.DeletionScore);
        Assert.Contains(entry.DeletionReasons, r => r.Code == "REQUESTER_WATCHED");
    }

    [Fact]
    public async Task PopulateDeletionPrioritiesAsync_SeasonCompletionAcrossGroupedEntries_AddsBonusAndIgnoresShortPlays()
    {
        var ep1 = new MatchedMediaEntry
        {
            FileName = "S01E01.mkv",
            PlexEpisode = new PlexEpisodeRecord { PlexKey = "ep-1", AddedAt = DateTime.UtcNow.AddDays(-200) },
            PlexEpisodeFile = new PlexEpisodeFileRecord { FilePath = "S01E01.mkv", Size = 2L * Gb },
            TautulliHistory = new List<TautulliHistoryRecord>
            {
                new() { PlexKey = "ep-1", User = "alice", WatchedAt = DateTime.UtcNow.AddDays(-100), Duration = 2400, PercentComplete = 95 }
            }
        };
        var ep2 = new MatchedMediaEntry
        {
            FileName = "S01E02.mkv",
            PlexEpisode = new PlexEpisodeRecord { PlexKey = "ep-2", AddedAt = DateTime.UtcNow.AddDays(-200) },
            PlexEpisodeFile = new PlexEpisodeFileRecord { FilePath = "S01E02.mkv", Size = 2L * Gb },
            TautulliHistory = new List<TautulliHistoryRecord>
            {
                new() { PlexKey = "ep-2", User = "ALICE", WatchedAt = DateTime.UtcNow.AddDays(-99), Duration = 2400, PercentComplete = 90 }
            }
        };

        var season = new MatchedMediaEntry
        {
            FileName = "Show - Season 01",
            Status = MatchStatus.PlexAndSonarr,
            IsSeasonGroup = true,
            EpisodeCount = 2,
            SonarrSeries = new SonarrSeriesRecord { Title = "Show", Monitored = false },
            GroupedEntries = new List<MatchedMediaEntry> { ep1, ep2 }
        };

        var service = CreateService();
        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { season });

        // Season completed (+20) + unmonitored (+15) = 35 -> Normal
        Assert.Equal(DeletionPriority.Normal, season.DeletionLevel);
        Assert.Equal(35, season.DeletionScore);
        Assert.Contains(season.DeletionReasons, r => r.Code == "SEASON_COMPLETED");
        Assert.Contains(season.DeletionReasons, r => r.Code == "UNMONITORED");

        // Now verify short play on ep2 does NOT count as season completed
        ep2.TautulliHistory[0].PercentComplete = 10;
        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { season });

        Assert.DoesNotContain(season.DeletionReasons, r => r.Code == "SEASON_COMPLETED");
        Assert.Equal(15, season.DeletionScore);
        Assert.Equal(DeletionPriority.Low, season.DeletionLevel);
    }

    [Fact]
    public async Task PopulateDeletionPrioritiesAsync_SizeNormalization_HugeMovieVsSeasonPack()
    {
        // Single movie: 30 GB => perItemGb = 30 (>= 25) => Huge (+20)
        var hugeMovie = CreateMovieEntry(status: MatchStatus.PlexAndRadarr, sizeBytes: 30L * Gb, addedDaysAgo: 200, monitored: true);

        // Season pack: 10 episodes * 3 GB = 30 GB total, perItemGb = 3 GB => totalGb >= 25 => Large (+10), not Huge (+20)
        var seasonEpisodes = Enumerable.Range(1, 10).Select(i => new MatchedMediaEntry
        {
            FileName = $"S01E{i:00}.mkv",
            PlexEpisode = new PlexEpisodeRecord { PlexKey = $"ep-{i}", AddedAt = DateTime.UtcNow.AddDays(-200) },
            PlexEpisodeFile = new PlexEpisodeFileRecord { FilePath = $"S01E{i:00}.mkv", Size = 3L * Gb }
        }).ToList();

        var seasonPack = new MatchedMediaEntry
        {
            FileName = "Show - Season 01",
            Status = MatchStatus.PlexAndSonarr,
            IsSeasonGroup = true,
            EpisodeCount = 10,
            SonarrSeries = new SonarrSeriesRecord { Title = "Show", Monitored = true },
            GroupedEntries = seasonEpisodes
        };

        var service = CreateService();
        await service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { hugeMovie, seasonPack });

        // Both have UNWATCHED_VERY_STALE (+40)
        Assert.Equal(60, hugeMovie.DeletionScore); // +40 + 20 (Huge because perItemGb >= 25)
        Assert.Contains(hugeMovie.DeletionReasons, r => r.Code == "SIZE_HUGE");

        Assert.Equal(50, seasonPack.DeletionScore); // +40 + 10 (Large because totalGb >= 25, perItemGb = 3)
        Assert.Contains(seasonPack.DeletionReasons, r => r.Code == "SIZE_LARGE");
    }

    [Fact]
    public async Task PopulateDeletionPrioritiesAsync_DuplicateSeerUsernameMappings_DoesNotThrow()
    {
        var mappings = new List<UserMapping>
        {
            new() { SeerUsername = "Alice", TautulliUsername = "alice_plex" },
            new() { SeerUsername = "alice", TautulliUsername = "alice_duplicate" }
        };
        var entry = CreateMovieEntry(status: MatchStatus.PlexAndRadarr, sizeBytes: 10L * Gb, addedDaysAgo: 200, monitored: true);
        entry.SeerRequest = new SeerRequestRecord
        {
            Title = "Test Movie",
            MediaType = "movie",
            RequestedByUsername = "ALICE",
            CreatedAt = DateTime.UtcNow.AddDays(-200)
        };
        entry.TautulliHistory.Add(new TautulliHistoryRecord
        {
            PlexKey = "movie-1",
            User = "alice_plex",
            WatchedAt = DateTime.UtcNow.AddDays(-100),
            Duration = 5400,
            PercentComplete = 100
        });

        var service = CreateService(mappings: mappings);

        var ex = await Record.ExceptionAsync(() => service.PopulateDeletionPrioritiesAsync(new List<MatchedMediaEntry> { entry }));

        Assert.Null(ex);
        Assert.Contains(entry.DeletionReasons, r => r.Code == "REQUESTER_WATCHED");
    }
}
