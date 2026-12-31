using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Matching;

public sealed class MediaMatchingOptimizationTests : IDisposable
{
    private readonly string _file = Path.GetTempFileName();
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
            .UseSqlite($"DataSource={_file};Pooling=False")
            .Options;

        TestDbContextFactory.CreateSqliteFile(_file).Dispose();
        using var db = CreateContext();
        db.RadarrInstances.Add(new RadarrInstance { Id = 1, Name = "Radarr", Url = "http://radarr", ApiKey = "key" });
        db.SonarrInstances.Add(new SonarrInstance { Id = 1, Name = "Sonarr", Url = "http://sonarr", ApiKey = "key" });
        db.SaveChanges();

        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch>());
        _mappingService.Setup(m => m.GetMappingsAsync())
            .ReturnsAsync(new List<UserMapping>());
    }

    public void Dispose() => File.Delete(_file);

    private AppDbContext CreateContext() => new(_options);

    private MediaMatchingService CreateService(IMatchStore? matchStore = null, IServiceHealthService? healthService = null, IDeletionRuleService? deletionOverride = null, IRetentionPolicyService? policies = null)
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
        var deletionRuleService = deletionOverride ?? new DeletionRuleService(_mappingService.Object, new Mock<ILogger<DeletionRuleService>>().Object);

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
            matchStore,
            healthService,
            policies);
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
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, SonarrHistoryId = 2, EpisodeId = 102, EventType = "downloadFolderImported", ImportedPath = file2, SourcePath = file2, SonarrEpisodeRecordId = 2 });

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
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, SonarrHistoryId = 2, EpisodeId = 102, EventType = "downloadFolderImported", ImportedPath = file2, SourcePath = file2, SonarrEpisodeRecordId = 2 });

        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { PlexKey = "ep-1", SeasonNumber = seasonNum, EpisodeNumber = 1, Title = "E1", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file1 } } });
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { PlexKey = "ep-2", SeasonNumber = seasonNum, EpisodeNumber = 2, Title = "E2", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file2 } } });

        // Episode 1 torrent is paused (not seeding), Episode 2 torrent is actively seeding
        db.TorrentRecords.Add(new TorrentRecord { Hash = "hash-ep1", Name = "Show.S01E01", State = "paused", QbittorrentInstanceId = 1, Files = [new TorrentFileRecord { TorrentHash = "hash-ep1", Name = file1 }] });
        db.TorrentRecords.Add(new TorrentRecord { Hash = "hash-ep2", Name = "Show.S01E02", State = "uploading", QbittorrentInstanceId = 1, Files = [new TorrentFileRecord { TorrentHash = "hash-ep2", Name = file2 }] });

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
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, SonarrHistoryId = 2, EpisodeId = 102, EventType = "downloadFolderImported", ImportedPath = file2, SourcePath = file2, SonarrEpisodeRecordId = 2 });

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
    public async Task SqliteMatchStore_PersistsAndHydratesMatches_AndRecomputesAfterMarkStale()
    {
        // Arrange
        using (var db = CreateContext())
        {
            db.PlexMovieRecords.Add(new PlexMovieRecord
            {
                PlexKey = "movie-1",
                Title = "First Movie",
                MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "First.Movie.mkv", Size = 100 } }
            });
            await db.SaveChangesAsync();
        }

        var dbFactory = new Mock<IDbContextFactory<AppDbContext>>();
        dbFactory.Setup(f => f.CreateDbContext()).Returns(() => CreateContext());
        dbFactory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => CreateContext());

        var store = new SqliteMatchStore(dbFactory.Object);
        var service = CreateService(store);

        // Act 1: Cold store computes and persists to SQLite
        var firstCall = await service.GetMatchedMediaAsync();
        Assert.Single(firstCall);

        // Add a second movie directly to DB without marking stale
        using (var db = CreateContext())
        {
            db.PlexMovieRecords.Add(new PlexMovieRecord
            {
                PlexKey = "movie-2",
                Title = "Second Movie",
                MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "Second.Movie.mkv", Size = 200 } }
            });
            await db.SaveChangesAsync();
        }

        // Act 2: Fresh store returns materialized rows from SQLite (still 1 item)
        var secondCall = await service.GetMatchedMediaAsync();
        Assert.Single(secondCall);
        Assert.Equal("First.Movie.mkv", secondCall[0].FileName);
        Assert.Equal("First Movie", secondCall[0].PlexMovie?.Title);
        Assert.Single(await service.GetMatchSummaryAsync());

        // Act 3: After MarkStale(), service recomputes and persists both movies
        await store.MarkStaleAsync();
        var afterStale = await service.GetMatchedMediaAsync();
        Assert.Equal(2, afterStale.Count);
        Assert.Equal(2, (await service.GetMatchSummaryAsync()).Count);
    }

    [Fact]
    public async Task ANewCalculationShowsTheSameNamesAsTheStoredOne()
    {
        using (var db = CreateContext())
        {
            foreach (var (title, year) in new[] { ("Slap Shot", 1977), ("Solo", 2018), ("Solo", 2023) })
                db.PlexMovieRecords.Add(new PlexMovieRecord
                {
                    PlexKey = title + year, Title = title, Year = year,
                    MediaFiles = [new() { FilePath = $"{title}.{year}.mkv", Size = year }]
                });
            await db.SaveChangesAsync();
        }
        var dbFactory = new Mock<IDbContextFactory<AppDbContext>>();
        dbFactory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => CreateContext());
        var service = CreateService(new SqliteMatchStore(dbFactory.Object));

        string[] expected = ["Slap Shot", "Solo (2018)", "Solo (2023)"];
        Assert.Equal(expected, (await service.GetMatchedMediaAsync()).Select(m => m.Title).Order());
        Assert.Equal(expected, (await service.GetMatchedMediaAsync()).Select(m => m.Title).Order());
    }

    [Fact]
    public async Task DeletingUsesTheChoicesOfNowWithoutNewScores()
    {
        using (var db = CreateContext())
        {
            foreach (var name in new[] { "a", "b" })
                db.PlexMovieRecords.Add(new() { PlexKey = name, Title = name, TmdbId = name[0], AddedAt = DateTime.UtcNow.AddYears(-3), MediaFiles = [new() { FilePath = $"{name}.mkv", Size = 100 }] });
            await db.SaveChangesAsync();
        }
        var dbFactory = new Mock<IDbContextFactory<AppDbContext>>();
        dbFactory.Setup(f => f.CreateDbContext()).Returns(() => CreateContext());
        dbFactory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => CreateContext());
        var store = new SqliteMatchStore(dbFactory.Object);
        var policies = new RetentionPolicyService(dbFactory.Object, store);
        var service = CreateService(store, policies: policies,
            deletionOverride: new DeletionRuleService(_mappingService.Object, NullLogger<DeletionRuleService>.Instance, retentionPolicyService: policies));
        async Task<List<RetentionPolicyType>> ChoicesAsync() => (await service.GetLinkedMediaAsync()).OrderBy(m => m.FileName).Select(m => m.RetentionPolicy).ToList();
        TitleSummary Record(string name) => new() { FileName = $"{name}.mkv", StableKey = $"tmdb:{(int)name[0]}" };

        await policies.MarkForDeletionAsync(Record("a"));
        Assert.Equal([RetentionPolicyType.Delete, RetentionPolicyType.Standard], await ChoicesAsync());
        Assert.True(await store.AreLinksFreshAsync());

        // The stored titles still say that a is marked. It must not lose a torrent that it shares with b.
        await policies.UnmarkAsync([Record("a")]);
        await policies.MarkForDeletionAsync(Record("b"));
        Assert.True(await store.AreLinksFreshAsync());
        Assert.Equal([RetentionPolicyType.Standard, RetentionPolicyType.Delete], await ChoicesAsync());
        Assert.Equal(RetentionPolicyType.Delete, (await store.LoadHydratedAsync()).Single(m => m.FileName == "a.mkv").RetentionPolicy);
        // The scores are still calculated again.
        Assert.True(await service.UpdateMatchesAsync());
        Assert.False(await service.UpdateMatchesAsync());

        // A mark during a calculation that had not seen it.
        var revision = await store.GetRevisionAsync();
        await policies.UnmarkAsync([Record("b")]);
        await store.SaveAsync(await store.LoadHydratedAsync(), "before the mark", revision);
        Assert.True(await service.UpdateMatchesAsync());

        // A sync can change the links, so they are read again.
        await store.MarkStaleAsync();
        await policies.MarkForDeletionAsync(Record("a"));
        Assert.False(await store.AreLinksFreshAsync());
        Assert.Equal([RetentionPolicyType.Delete, RetentionPolicyType.Standard], await ChoicesAsync());
        Assert.True(await store.AreLinksFreshAsync());
    }

    [Fact]
    public async Task MaterializedScoreRechecksTimeAndFailure()
    {
        using (var db = CreateContext())
        {
            foreach (var r in db.RadarrInstances) r.LastSync = DateTime.UtcNow;
            foreach (var s in db.SonarrInstances) s.LastSync = DateTime.UtcNow;
            var config = await db.AppConfigs.SingleAsync();
            config.TautulliUrl = "url";
            config.TautulliApiKey = "key";
            config.HistoryImported = true;
            config.TautulliLastSync = DateTime.UtcNow;
            db.PlexMovieRecords.Add(new PlexMovieRecord
            {
                PlexKey = "a",
                Title = "Old Movie",
                AddedAt = DateTime.UtcNow.AddYears(-3),
                MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "a.mkv", Size = 100 } }
            });
            await db.SaveChangesAsync();
        }

        var dbFactory = new Mock<IDbContextFactory<AppDbContext>>();
        dbFactory.Setup(f => f.CreateDbContext()).Returns(() => CreateContext());
        dbFactory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => CreateContext());

        var appConfig = new AppConfigService(dbFactory.Object, NullLogger<AppConfigService>.Instance);
        var health = new ServiceHealthService(dbFactory.Object);
        var store = new SqliteMatchStore(dbFactory.Object);
        var deletionService = new DeletionRuleService(
            _mappingService.Object,
            NullLogger<DeletionRuleService>.Instance,
            appConfigService: appConfig,
            health: health);

        var service = CreateService(store, health, deletionService);

        Assert.True((await service.GetMatchedMediaAsync()).Single().DeletionScore > 0);

        using (var db = CreateContext())
        {
            var cfg = await db.AppConfigs.SingleAsync();
            cfg.TautulliLastSync = DateTime.UtcNow.AddHours(-49);
            await db.SaveChangesAsync();
        }
        Assert.True((await service.GetMatchedMediaAsync()).Single().IsDeletionPausedDueToStaleSync);

        using (var db = CreateContext())
        {
            var cfg = await db.AppConfigs.SingleAsync();
            cfg.TautulliLastSync = DateTime.UtcNow;
            cfg.TautulliLastError = "Failed";
            await db.SaveChangesAsync();
        }
        Assert.True((await service.GetMatchedMediaAsync()).Single().IsDeletionPausedDueToStaleSync);
    }
}
