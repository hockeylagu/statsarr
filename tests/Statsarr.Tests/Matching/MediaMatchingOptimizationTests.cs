using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Matching;

public class MediaMatchingOptimizationTests
{
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly Mock<ILogger<PlexService>> _plexLogger = new();
    private readonly Mock<ILogger<QbittorrentService>> _qbitLogger = new();
    private readonly Mock<ILogger<RadarrService>> _radarrLogger = new();
    private readonly Mock<ILogger<SonarrService>> _sonarrLogger = new();
    private readonly Mock<ILogger<TautulliService>> _tautulliLogger = new();
    private readonly Mock<ILogger<SeerService>> _seerLogger = new();
    private readonly Mock<ILogger<MediaMatchingService>> _matchingLogger = new();
    private readonly Mock<IPlexClient> _plexClient = new();
    private readonly Mock<IQbittorrentClient> _qbitClient = new();
    private readonly Mock<IRadarrClient> _radarrClient = new();
    private readonly Mock<ISonarrClient> _sonarrClient = new();
    private readonly Mock<ITautulliClient> _tautulliClient = new();
    private readonly Mock<ISeerClient> _seerClient = new();
    private readonly Mock<IUserMappingService> _mappingService = new();
    private readonly Mock<IManualMatchService> _manualMatchService = new();

    public MediaMatchingOptimizationTests()
    {
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        using var db = CreateContext();
        db.RadarrInstances.Add(new RadarrInstance { Id = 1, Name = "Radarr", Url = "http://radarr", ApiKey = "key" });
        db.SonarrInstances.Add(new SonarrInstance { Id = 1, Name = "Sonarr", Url = "http://sonarr", ApiKey = "key" });
        db.SaveChanges();

        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch>());
        _mappingService.Setup(m => m.GetMappingsAsync())
            .ReturnsAsync(new List<UserMapping>());
    }

    private AppDbContext CreateContext() => new(_options);

    private MediaMatchingService CreateService(IMediaMatchCache? matchCache = null)
    {
        var dbFactory = new Mock<IDbContextFactory<AppDbContext>>();
        dbFactory.Setup(f => f.CreateDbContext()).Returns(() => CreateContext());
        dbFactory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => CreateContext());

        var plexService = new PlexService(_plexClient.Object, dbFactory.Object, _plexLogger.Object);
        var qbitService = new QbittorrentService(_qbitClient.Object, dbFactory.Object, _qbitLogger.Object);
        var radarrService = new RadarrService(_radarrClient.Object, dbFactory.Object, _radarrLogger.Object);
        var sonarrService = new SonarrService(_sonarrClient.Object, dbFactory.Object, _sonarrLogger.Object);
        var tautulliService = new TautulliService(_tautulliClient.Object, dbFactory.Object, _tautulliLogger.Object);
        var seerService = new SeerService(_seerClient.Object, dbFactory.Object, _seerLogger.Object);
        var deletionRuleService = new DeletionRuleService(_mappingService.Object, new Mock<ILogger<DeletionRuleService>>().Object);

        return new MediaMatchingService(
            plexService,
            qbitService,
            radarrService,
            sonarrService,
            tautulliService,
            seerService,
            deletionRuleService,
            _manualMatchService.Object,
            _matchingLogger.Object,
            matchCache);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SeasonGroup_AggregatesTautulliHistoryAcrossAllEpisodesAndPopulatesChildren()
    {
        // Arrange
        using var db = CreateContext();
        const int seriesId = 1;
        const int seasonNum = 1;
        const string file1 = "Show.S01E01.mkv";
        const string file2 = "Show.S01E02.mkv";

        db.SonarrSeriesRecords.Add(new SonarrSeriesRecord { Id = seriesId, SonarrSeriesId = 10, SonarrInstanceId = 1, Title = "Show" });
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 101, SonarrSeriesRecordId = seriesId, SeasonNumber = seasonNum, EpisodeNumber = 1, Title = "E1" });
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 2, SonarrEpisodeId = 102, SonarrSeriesRecordId = seriesId, SeasonNumber = seasonNum, EpisodeNumber = 2, Title = "E2" });
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, EpisodeId = 101, EventType = "downloadFolderImported", ImportedPath = file1, SourcePath = file1, SonarrEpisodeRecordId = 1 });
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, EpisodeId = 102, EventType = "downloadFolderImported", ImportedPath = file2, SourcePath = file2, SonarrEpisodeRecordId = 2 });

        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { PlexKey = "ep-key-1", SeasonNumber = seasonNum, EpisodeNumber = 1, Title = "E1", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file1 } } });
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { PlexKey = "ep-key-2", SeasonNumber = seasonNum, EpisodeNumber = 2, Title = "E2", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file2 } } });

        // Episode 1 watched by Alice; Episode 2 watched by Alice and Bob
        db.TautulliHistoryRecords.Add(new TautulliHistoryRecord { PlexKey = "ep-key-1", User = "Alice", WatchedAt = DateTime.UtcNow.AddDays(-10) });
        db.TautulliHistoryRecords.Add(new TautulliHistoryRecord { PlexKey = "ep-key-2", User = "Alice", WatchedAt = DateTime.UtcNow.AddDays(-5) });
        db.TautulliHistoryRecords.Add(new TautulliHistoryRecord { PlexKey = "ep-key-2", User = "Bob", WatchedAt = DateTime.UtcNow.AddDays(-2) });

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var season = Assert.Single(results);
        Assert.True(season.IsSeasonGroup);
        Assert.Equal(3, season.TotalViews);
        Assert.Equal(2, season.DistinctUsers);
        Assert.Equal(3, season.TautulliHistory.Count);

        var ep1Entry = Assert.Single(season.GroupedEntries, e => e.PlexEpisode?.PlexKey == "ep-key-1");
        var ep2Entry = Assert.Single(season.GroupedEntries, e => e.PlexEpisode?.PlexKey == "ep-key-2");
        Assert.Single(ep1Entry.TautulliHistory);
        Assert.Equal(2, ep2Entry.TautulliHistory.Count);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SeasonGroup_IsSeedingTrueWhenOnlySecondEpisodeIsSeeding()
    {
        // Arrange
        using var db = CreateContext();
        const int seriesId = 1;
        const int seasonNum = 1;
        const string file1 = "Show.S01E01.mkv";
        const string file2 = "Show.S01E02.mkv";

        db.SonarrSeriesRecords.Add(new SonarrSeriesRecord { Id = seriesId, SonarrSeriesId = 10, SonarrInstanceId = 1, Title = "Show" });
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 101, SonarrSeriesRecordId = seriesId, SeasonNumber = seasonNum, EpisodeNumber = 1, Title = "E1" });
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 2, SonarrEpisodeId = 102, SonarrSeriesRecordId = seriesId, SeasonNumber = seasonNum, EpisodeNumber = 2, Title = "E2" });
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, EpisodeId = 101, EventType = "downloadFolderImported", ImportedPath = file1, SourcePath = file1, SonarrEpisodeRecordId = 1 });
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, EpisodeId = 102, EventType = "downloadFolderImported", ImportedPath = file2, SourcePath = file2, SonarrEpisodeRecordId = 2 });

        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { PlexKey = "ep-1", SeasonNumber = seasonNum, EpisodeNumber = 1, Title = "E1", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file1 } } });
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { PlexKey = "ep-2", SeasonNumber = seasonNum, EpisodeNumber = 2, Title = "E2", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file2 } } });

        // Episode 1 torrent is paused (not seeding), Episode 2 torrent is actively seeding
        db.TorrentRecords.Add(new TorrentRecord { Hash = "hash-ep1", Name = "Show.S01E01", State = "paused", QbittorrentInstanceId = 1 });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "hash-ep1", Name = file1 });
        db.TorrentRecords.Add(new TorrentRecord { Hash = "hash-ep2", Name = "Show.S01E02", State = "uploading", QbittorrentInstanceId = 1 });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "hash-ep2", Name = file2 });

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var season = Assert.Single(results);
        Assert.True(season.IsSeasonGroup);
        Assert.True(season.IsSeeding);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SeasonGroup_AddedDateReturnsLatestEpisodeAddedAt()
    {
        // Arrange
        using var db = CreateContext();
        const int seriesId = 1;
        const int seasonNum = 1;
        const string file1 = "Show.S01E01.mkv";
        const string file2 = "Show.S01E02.mkv";
        var olderDate = new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var newerDate = new DateTime(2025, 3, 25, 0, 0, 0, DateTimeKind.Utc);

        db.SonarrSeriesRecords.Add(new SonarrSeriesRecord { Id = seriesId, SonarrSeriesId = 10, SonarrInstanceId = 1, Title = "Show" });
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 101, SonarrSeriesRecordId = seriesId, SeasonNumber = seasonNum, EpisodeNumber = 1, Title = "E1" });
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 2, SonarrEpisodeId = 102, SonarrSeriesRecordId = seriesId, SeasonNumber = seasonNum, EpisodeNumber = 2, Title = "E2" });
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, EpisodeId = 101, EventType = "downloadFolderImported", ImportedPath = file1, SourcePath = file1, SonarrEpisodeRecordId = 1 });
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, EpisodeId = 102, EventType = "downloadFolderImported", ImportedPath = file2, SourcePath = file2, SonarrEpisodeRecordId = 2 });

        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { PlexKey = "ep-1", SeasonNumber = seasonNum, EpisodeNumber = 1, Title = "E1", AddedAt = olderDate, MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file1 } } });
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { PlexKey = "ep-2", SeasonNumber = seasonNum, EpisodeNumber = 2, Title = "E2", AddedAt = newerDate, MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file2 } } });

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var season = Assert.Single(results);
        Assert.True(season.IsSeasonGroup);
        Assert.Equal(newerDate, season.AddedDate);
    }

    [Fact]
    public async Task MediaMatchCache_ReturnsCachedResultsOnRepeatCalls_AndRecomputesAfterInvalidate()
    {
        // Arrange
        using (var db = CreateContext())
        {
            db.PlexMovieRecords.Add(new PlexMovieRecord
            {
                PlexKey = "movie-1",
                Title = "First Movie",
                MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "First.Movie.mkv" } }
            });
            await db.SaveChangesAsync();
        }

        var cache = new MediaMatchCache();
        var service = CreateService(cache);

        // Act 1: Cold cache computes from DB
        var firstCall = await service.GetMatchedMediaAsync();
        Assert.Single(firstCall);

        // Add a second movie directly to DB without invalidating cache
        using (var db = CreateContext())
        {
            db.PlexMovieRecords.Add(new PlexMovieRecord
            {
                PlexKey = "movie-2",
                Title = "Second Movie",
                MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "Second.Movie.mkv" } }
            });
            await db.SaveChangesAsync();
        }

        // Act 2: Warm cache returns cached snapshot (still 1 item) and isolates caller mutations
        var secondCall = await service.GetMatchedMediaAsync();
        Assert.Single(secondCall);
        secondCall.Clear(); // Mutating caller's copy must not affect cached list

        var thirdCall = await service.GetMatchedMediaAsync();
        Assert.Single(thirdCall);

        // Act 3: After Invalidate(), service recomputes and picks up the second movie
        cache.Invalidate();
        var afterInvalidate = await service.GetMatchedMediaAsync();
        Assert.Equal(2, afterInvalidate.Count);
    }

    [Fact]
    public async Task CachedScoreRechecksTimeAndFailure()
    {
        var app = new Mock<IAppConfigService>();
        var config = new AppConfig
        {
            TautulliUrl = "url",
            TautulliApiKey = "key",
            HistoryImported = true,
            TautulliLastSync = DateTime.UtcNow
        };
        app.Setup(x => x.GetConfigAsync(It.IsAny<CancellationToken>())).ReturnsAsync(config);

        var deletionService = new DeletionRuleService(
            _mappingService.Object,
            NullLogger<DeletionRuleService>.Instance,
            appConfigService: app.Object);

        var cache = new MediaMatchCache();
        cache.Set([new MatchedMediaEntry
        {
            FileName = "a",
            Status = MatchStatus.PlexOnly,
            PlexMovie = new PlexMovieRecord { PlexKey = "a", AddedAt = DateTime.UtcNow.AddYears(-3) },
            PlexFile = new PlexMovieFileRecord { FilePath = "a", Size = 100 }
        }]);

        var service = new MediaMatchingService(
            null!, null!, null!, null!, null!, null!,
            deletionService,
            null!,
            NullLogger<MediaMatchingService>.Instance,
            cache);

        Assert.True((await service.GetMatchedMediaAsync()).Single().DeletionScore > 0);

        config.TautulliLastSync = DateTime.UtcNow.AddHours(-49);
        Assert.True((await service.GetMatchedMediaAsync()).Single().IsDeletionPausedDueToStaleSync);

        config.TautulliLastSync = DateTime.UtcNow;
        config.TautulliLastError = "Failed";
        Assert.True((await service.GetMatchedMediaAsync()).Single().IsDeletionPausedDueToStaleSync);
    }
}
