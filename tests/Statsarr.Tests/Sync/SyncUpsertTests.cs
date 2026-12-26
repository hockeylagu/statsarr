using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Clients;
using Xunit;
using Microsoft.Data.Sqlite;

namespace Statsarr.Tests.Sync;

public class SyncUpsertTests : IDisposable
{
    private readonly Mock<IDbContextFactory<AppDbContext>> _dbFactory = new();
    private SqliteConnection? _connection;

    private (AppDbContext Db, string DbName) CreateDb()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        var db = new AppDbContext(options);
        db.Database.EnsureCreated();

        _dbFactory.Setup(f => f.CreateDbContext()).Returns(() => new AppDbContext(options));
        _dbFactory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => new AppDbContext(options));

        return (db, "sqlite");
    }

    public void Dispose()
    {
        _connection?.Close();
        _connection?.Dispose();
    }

    [Fact]
    public async Task PlexService_SyncPlexDataAsync_UpdatesExistingRatherThanRecreating()
    {
        // Arrange
        var (db, _) = CreateDb();
        var clientMock = new Mock<IPlexClient>();
        var loggerMock = new Mock<ILogger<PlexService>>();
        var service = new PlexService(clientMock.Object, _dbFactory.Object, loggerMock.Object);

        var config = await db.AppConfigs.FirstAsync();
        config.PlexUrl = "http://plex";
        config.PlexToken = "token";
        await db.SaveChangesAsync();

        // Initial state: One movie
        var initialMovie = new PlexMovieRecord { PlexKey = "1", Title = "Old Title", LastUpdated = DateTime.MinValue, LibraryKey = "1" };
        db.PlexMovieRecords.Add(initialMovie);
        await db.SaveChangesAsync();
        var originalId = initialMovie.Id;

        clientMock.Setup(c => c.GetLibrariesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PlexLibrary> { new PlexLibrary { Id = "1", Title = "Movies", Type = "movie" } });

        clientMock.Setup(c => c.GetMoviesAsync(It.IsAny<string>(), It.IsAny<string>(), "1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PlexMovie> { new PlexMovie { PlexKey = "1", Title = "New Title", Media = new List<PlexMedia>() } });

        // Act
        await service.SyncPlexDataAsync();

        // Assert
        db.ChangeTracker.Clear();
        var movie = await db.PlexMovieRecords.SingleAsync(m => m.PlexKey == "1");
        Assert.Equal("New Title", movie.Title);
        Assert.Equal(originalId, movie.Id); // ID should be stable
        Assert.True(movie.LastUpdated > DateTime.MinValue);
    }

    [Fact]
    public async Task TautulliService_SyncHistoryAsync_HandlesDuplicatesEfficiently()
    {
        // Arrange
        var (db, _) = CreateDb();
        var clientMock = new Mock<ITautulliClient>();
        var loggerMock = new Mock<ILogger<TautulliService>>();
        var service = new TautulliService(clientMock.Object, _dbFactory.Object, loggerMock.Object);

        var config = await db.AppConfigs.FirstAsync();
        config.TautulliUrl = "http://tautulli";
        config.TautulliApiKey = "key";
        await db.SaveChangesAsync();

        db.TautulliHistoryRecords.Add(new TautulliHistoryRecord { TautulliRowId = 123, PlexKey = "1" });
        await db.SaveChangesAsync();

        clientMock.Setup(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TautulliHistoryData
            {
                Data = new List<TautulliHistoryEntry>
                {
                    new TautulliHistoryEntry { RowId = 123, RatingKey = 1, User = "user", Date = 1234567890 },
                    new TautulliHistoryEntry { RowId = 456, RatingKey = 2, User = "user", Date = 1234567890 }
                }
            });

        // Act
        await service.SyncHistoryAsync();

        // Assert
        Assert.Equal(2, await db.TautulliHistoryRecords.CountAsync());
        Assert.Contains(await db.TautulliHistoryRecords.ToListAsync(), r => r.TautulliRowId == 456);
    }

    [Fact]
    public async Task TautulliService_SyncHistoryAsync_PaginatesAllPagesAndMarksHistoryImported()
    {
        var (db, _) = CreateDb();
        var clientMock = new Mock<ITautulliClient>();
        var service = new TautulliService(clientMock.Object, _dbFactory.Object, Mock.Of<ILogger<TautulliService>>());

        var config = await db.AppConfigs.FirstAsync();
        config.TautulliUrl = "http://tautulli";
        config.TautulliApiKey = "key";
        config.HistoryImported = false;
        await db.SaveChangesAsync();

        var page1 = Enumerable.Range(1, 500)
            .Select(i => new TautulliHistoryEntry { RowId = i, RatingKey = i, User = "alice", Date = 1700000000 + i })
            .ToList();
        var page2 = new List<TautulliHistoryEntry>
        {
            new() { RowId = 501, RatingKey = 501, User = "bob", Date = 1700000600 }
        };

        clientMock.Setup(c => c.GetHistoryAsync("http://tautulli", "key", 0, 500, It.Is<Dictionary<string, string>>(d => !d.ContainsKey("after") && d.GetValueOrDefault("grouping") == "0"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TautulliHistoryData { Data = page1 });
        clientMock.Setup(c => c.GetHistoryAsync("http://tautulli", "key", 500, 500, It.Is<Dictionary<string, string>>(d => !d.ContainsKey("after") && d.GetValueOrDefault("grouping") == "0"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TautulliHistoryData { Data = page2 });

        await service.SyncHistoryAsync();

        db.ChangeTracker.Clear();
        Assert.Equal(501, await db.TautulliHistoryRecords.CountAsync());
        var updatedConfig = await db.AppConfigs.SingleAsync();
        Assert.True(updatedConfig.HistoryImported);
        Assert.NotNull(updatedConfig.TautulliLastSync);
        Assert.Null(updatedConfig.TautulliLastError);
    }

    [Fact]
    public async Task TautulliService_SyncHistoryAsync_DeltaUsesAfterFilterOnlyWhenImportedAndNotFullSync()
    {
        var (db, _) = CreateDb();
        var clientMock = new Mock<ITautulliClient>();
        var service = new TautulliService(clientMock.Object, _dbFactory.Object, Mock.Of<ILogger<TautulliService>>());

        var lastSync = new DateTime(2026, 6, 15, 8, 0, 0, DateTimeKind.Utc);
        var config = await db.AppConfigs.FirstAsync();
        config.TautulliUrl = "http://tautulli";
        config.TautulliApiKey = "key";
        config.HistoryImported = true;
        config.TautulliLastSync = lastSync;
        await db.SaveChangesAsync();

        var capturedParams = new List<Dictionary<string, string>>();
        clientMock.Setup(c => c.GetHistoryAsync("http://tautulli", "key", 0, 500, It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, int, int, Dictionary<string, string>?, CancellationToken>((_, _, _, _, p, _) =>
                capturedParams.Add(new Dictionary<string, string>(p ?? [])))
            .ReturnsAsync(new TautulliHistoryData { Data = [] });

        // Delta sync -> sends grouping=0 and after=2026-06-14 (LastSync - 1 day for timezone safety)
        await service.SyncHistoryAsync(fullSync: false);
        Assert.Equal("0", capturedParams[0]["grouping"]);
        Assert.Equal("2026-06-14", capturedParams[0]["after"]);

        // Full sync -> omits after filter
        await service.SyncHistoryAsync(fullSync: true);
        Assert.DoesNotContain("after", capturedParams[1].Keys);
    }

    [Fact]
    public async Task SeerService_SyncRequestsAsync_RemovesDeletedRequests()
    {
        // Arrange
        var (db, _) = CreateDb();
        var clientMock = new Mock<ISeerClient>();
        var loggerMock = new Mock<ILogger<SeerService>>();
        var service = new SeerService(clientMock.Object, _dbFactory.Object, loggerMock.Object);

        var config = await db.AppConfigs.FirstAsync();
        config.SeerUrl = "http://seer";
        config.SeerApiKey = "key";
        await db.SaveChangesAsync();

        // Existing requests: 1 and 2
        db.SeerRequestRecords.Add(new SeerRequestRecord { ExternalId = 1, Title = "Req 1" });
        db.SeerRequestRecords.Add(new SeerRequestRecord { ExternalId = 2, Title = "Req 2" });
        await db.SaveChangesAsync();

        // API only returns 1
        clientMock.Setup(c => c.GetRequestsAsync(It.IsAny<string>(), It.IsAny<string>(), 0, 100, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeerRequestPage
            {
                Results = new List<SeerRequest>
                {
                    new SeerRequest { Id = 1, RequestedBy = new SeerUser { Username = "u" }, Media = new SeerMedia { TmdbId = 1, MediaType = "movie" } }
                }
            });

        // Act
        await service.SyncRequestsAsync(forceFullSync: true);

        // Assert
        db.ChangeTracker.Clear();
        Assert.Single(await db.SeerRequestRecords.ToListAsync());
        Assert.Equal(1, db.SeerRequestRecords.First().ExternalId);
    }

    [Fact]
    public async Task SeerService_SyncRequestsAsync_DeltaSync_ExitsEarlyIfNewestItemMatches()
    {
        // Arrange
        var (db, _) = CreateDb();
        var clientMock = new Mock<ISeerClient>();
        var loggerMock = new Mock<ILogger<SeerService>>();
        var service = new SeerService(clientMock.Object, _dbFactory.Object, loggerMock.Object);

        var config = await db.AppConfigs.FirstAsync();
        config.SeerUrl = "http://seer";
        config.SeerApiKey = "key";
        await db.SaveChangesAsync();

        var updatedAt = DateTime.UtcNow.AddMinutes(-10);

        // 1. Seed two requests in the database. Max ExternalId is 10.
        db.SeerRequestRecords.Add(new SeerRequestRecord { ExternalId = 5, Title = "Req 5", UpdatedAt = updatedAt });
        db.SeerRequestRecords.Add(new SeerRequestRecord { ExternalId = 10, Title = "Req 10", UpdatedAt = updatedAt });
        await db.SaveChangesAsync();

        // 2. Mock the Seer API to return the same Max ExternalId as the newest request
        clientMock.Setup(c => c.GetRequestsAsync(It.IsAny<string>(), It.IsAny<string>(), 0, 100, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SeerRequestPage
            {
                Results = new List<SeerRequest>
                {
                    // The newest request (first item) has ExternalId = 10, and the same UpdatedAt.
                    new SeerRequest 
                    { 
                        Id = 10, 
                        UpdatedAt = updatedAt,
                        RequestedBy = new SeerUser { Username = "u" }, 
                        Media = new SeerMedia { TmdbId = 1, MediaType = "movie" } 
                    },
                    // This mock returned request with ID 5 has an updated updatedAt,
                    // but since the sync should exit early at ID 10, this should NOT be processed or updated!
                    new SeerRequest 
                    { 
                        Id = 5, 
                        UpdatedAt = updatedAt.AddMinutes(5),
                        RequestedBy = new SeerUser { Username = "u" }, 
                        Media = new SeerMedia { TmdbId = 1, MediaType = "movie" } 
                    }
                }
            });

        // Act
        // Run with forceFullSync = false (default)
        await service.SyncRequestsAsync();

        // Assert
        db.ChangeTracker.Clear();
        var requests = await db.SeerRequestRecords.ToListAsync();
        Assert.Equal(2, requests.Count);

        // The request with ExternalId = 5 should NOT have been updated (since the delta sync exited early)
        var req5 = requests.Single(r => r.ExternalId == 5);
        Assert.Equal("Req 5", req5.Title); // Title remains original "Req 5", not updated!
    }

    [Fact]
    public async Task RadarrService_SyncInstanceAsync_UpdatesExistingAndRemovesStale()
    {
        // Arrange
        var (db, _) = CreateDb();
        var clientMock = new Mock<IRadarrClient>();
        var loggerMock = new Mock<ILogger<RadarrService>>();
        var service = new RadarrService(clientMock.Object, _dbFactory.Object, loggerMock.Object);

        var instance = new RadarrInstance { Id = 1, Name = "R1", Url = "u", ApiKey = "k" };
        db.RadarrInstances.Add(instance);

        // Setup: Movie 1 (exists, should update), Movie 2 (stale, should be removed)
        var m1 = new RadarrMovieRecord { RadarrMovieId = 1, Title = "Old 1", RadarrInstanceId = 1 };
        var m2 = new RadarrMovieRecord { RadarrMovieId = 2, Title = "Stale", RadarrInstanceId = 1 };
        db.RadarrMovieRecords.AddRange(m1, m2);
        await db.SaveChangesAsync();
        var m1Id = m1.Id;

        clientMock.Setup(c => c.GetMoviesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<RadarrMovieResource>
            {
                new RadarrMovieResource { Id = 1, Title = "New 1", Path = "/p", Year = 2024, TmdbId = 123, Monitored = true }
            });

        clientMock.Setup(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RadarrHistoryResponse { Records = new List<RadarrHistoryResource>() });

        // Act
        await service.SyncInstanceAsync(1);

        // Assert
        db.ChangeTracker.Clear();
        var remaining = await db.RadarrMovieRecords.ToListAsync();
        Assert.Single(remaining);
        Assert.Equal("New 1", remaining[0].Title);
        Assert.Equal(m1Id, remaining[0].Id); // ID stability
        Assert.True(remaining[0].Monitored);
        Assert.DoesNotContain(remaining, m => m.RadarrMovieId == 2);
    }

    [Fact]
    public async Task SonarrService_SyncInstanceAsync_UpdatesExistingAndRemovesStale()
    {
        // Arrange
        var (db, _) = CreateDb();
        var clientMock = new Mock<ISonarrClient>();
        var loggerMock = new Mock<ILogger<SonarrService>>();
        var service = new SonarrService(clientMock.Object, _dbFactory.Object, loggerMock.Object);

        var instance = new SonarrInstance { Id = 1, Name = "S1", Url = "u", ApiKey = "k" };
        db.SonarrInstances.Add(instance);

        // Setup: Series 1 (exists, should update), Series 2 (stale, should be removed)
        var s1 = new SonarrSeriesRecord { SonarrSeriesId = 1, Title = "Old S1", SonarrInstanceId = 1 };
        var s2 = new SonarrSeriesRecord { SonarrSeriesId = 2, Title = "Stale", SonarrInstanceId = 1 };
        db.SonarrSeriesRecords.AddRange(s1, s2);
        await db.SaveChangesAsync();
        var s1Id = s1.Id;

        clientMock.Setup(c => c.GetSeriesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<SonarrSeriesResource>
            {
                new SonarrSeriesResource { Id = 1, Title = "New S1", Path = "/p", Year = 2024, TvdbId = 456, Monitored = true }
            });

        clientMock.Setup(c => c.GetEpisodesAsync(It.IsAny<string>(), It.IsAny<string>(), 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<SonarrEpisodeResource>());

        clientMock.Setup(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SonarrHistoryResponse { Records = new List<SonarrHistoryResource>() });

        // Act
        await service.SyncInstanceAsync(1);

        // Assert
        db.ChangeTracker.Clear();
        var remainingSeries = await db.SonarrSeriesRecords.ToListAsync();
        Assert.Single(remainingSeries);
        Assert.Equal("New S1", remainingSeries[0].Title);
        Assert.Equal(s1Id, remainingSeries[0].Id); // ID stability
        Assert.True(remainingSeries[0].Monitored);
        Assert.DoesNotContain(remainingSeries, s => s.SonarrSeriesId == 2);
    }

    [Fact]
    public async Task SonarrService_SyncInstanceAsync_DeltaSyncOnlyFetchesRelevantItems()
    {
        // Arrange
        var (db, _) = CreateDb();
        var clientMock = new Mock<ISonarrClient>();
        var loggerMock = new Mock<ILogger<SonarrService>>();
        var service = new SonarrService(clientMock.Object, _dbFactory.Object, loggerMock.Object);

        // We set LastSync so Delta Sync is triggered!
        var instance = new SonarrInstance { Id = 1, Name = "S1", Url = "u", ApiKey = "k", LastSync = DateTime.UtcNow.AddHours(-2) };
        db.SonarrInstances.Add(instance);

        var s1 = new SonarrSeriesRecord { SonarrSeriesId = 1, Title = "Series 1", SonarrInstanceId = 1 };
        db.SonarrSeriesRecords.Add(s1);
        await db.SaveChangesAsync();

        // 1. History returns events referencing Series ID 1
        var historyEvent = new SonarrHistoryResource
        {
            Id = 100,
            SeriesId = 1,
            EpisodeId = 10,
            EventType = "downloadFolderImported",
            Date = DateTime.UtcNow,
            Data = new Dictionary<string, string>()
        };
        clientMock.Setup(c => c.GetHistorySinceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<SonarrHistoryResource> { historyEvent });

        // 2. Mock GetSeriesByIdAsync for ID 1
        clientMock.Setup(c => c.GetSeriesByIdAsync(It.IsAny<string>(), It.IsAny<string>(), 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SonarrSeriesResource { Id = 1, Title = "Series 1 Updated", Path = "/p1", Year = 2024, TvdbId = 123, Monitored = true });

        // 3. Mock GetEpisodesAsync for ID 1
        clientMock.Setup(c => c.GetEpisodesAsync(It.IsAny<string>(), It.IsAny<string>(), 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<SonarrEpisodeResource>
            {
                new SonarrEpisodeResource { Id = 10, SeriesId = 1, SeasonNumber = 1, EpisodeNumber = 1, Title = "Ep 1", Monitored = true }
            });

        // Act
        await service.SyncInstanceAsync(1);

        // Assert
        db.ChangeTracker.Clear();
        // Verify full history pagination was NEVER called (delta sync uses GetHistorySinceAsync)
        clientMock.Verify(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        // Verify GetSeriesAsync catalog refresh + GetSeriesByIdAsync fallback (when catalog mock is empty)
        clientMock.Verify(c => c.GetSeriesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        clientMock.Verify(c => c.GetSeriesByIdAsync(It.IsAny<string>(), It.IsAny<string>(), 1, It.IsAny<CancellationToken>()), Times.Once);

        var series = await db.SonarrSeriesRecords.SingleAsync(s => s.SonarrSeriesId == 1);
        Assert.Equal("Series 1 Updated", series.Title);

        var episode = await db.SonarrEpisodeRecords.SingleAsync(e => e.SonarrEpisodeId == 10);
        Assert.Equal("Ep 1", episode.Title);

        var history = await db.SonarrHistoryRecords.SingleAsync(h => h.SonarrHistoryId == 100);
        Assert.Equal(10, history.EpisodeId);
        Assert.Equal(episode.Id, history.SonarrEpisodeRecordId);
    }

    [Fact]
    public async Task RadarrService_SyncInstanceAsync_DeltaSyncOnlyFetchesRelevantItems()
    {
        // Arrange
        var (db, _) = CreateDb();
        var clientMock = new Mock<IRadarrClient>();
        var loggerMock = new Mock<ILogger<RadarrService>>();
        var service = new RadarrService(clientMock.Object, _dbFactory.Object, loggerMock.Object);

        // We set LastSync so Delta Sync is triggered!
        var instance = new RadarrInstance { Id = 1, Name = "R1", Url = "u", ApiKey = "k", LastSync = DateTime.UtcNow.AddHours(-2) };
        db.RadarrInstances.Add(instance);

        var m1 = new RadarrMovieRecord { RadarrMovieId = 1, Title = "Movie 1", RadarrInstanceId = 1 };
        db.RadarrMovieRecords.Add(m1);
        await db.SaveChangesAsync();

        // 1. History returns events referencing Movie ID 1
        var historyEvent = new RadarrHistoryResource
        {
            Id = 200,
            MovieId = 1,
            EventType = "downloadFolderImported",
            Date = DateTime.UtcNow,
            Data = new Dictionary<string, string>()
        };
        clientMock.Setup(c => c.GetHistorySinceAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<RadarrHistoryResource> { historyEvent });

        // 2. Mock GetMovieByIdAsync for ID 1
        clientMock.Setup(c => c.GetMovieByIdAsync(It.IsAny<string>(), It.IsAny<string>(), 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RadarrMovieResource { Id = 1, Title = "Movie 1 Updated", Path = "/p2", Year = 2024, TmdbId = 456, Monitored = true });

        // Act
        await service.SyncInstanceAsync(1);

        // Assert
        db.ChangeTracker.Clear();
        // Verify full history pagination was NEVER called (delta sync uses GetHistorySinceAsync)
        clientMock.Verify(c => c.GetHistoryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        // Verify GetMoviesAsync catalog refresh + GetMovieByIdAsync fallback (when catalog mock is empty)
        clientMock.Verify(c => c.GetMoviesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        clientMock.Verify(c => c.GetMovieByIdAsync(It.IsAny<string>(), It.IsAny<string>(), 1, It.IsAny<CancellationToken>()), Times.Once);

        var movie = await db.RadarrMovieRecords.SingleAsync(m => m.RadarrMovieId == 1);
        Assert.Equal("Movie 1 Updated", movie.Title);

        var history = await db.RadarrHistoryRecords.SingleAsync(h => h.RadarrHistoryId == 200);
        Assert.Equal(movie.Id, history.RadarrMovieRecordId);
    }

    [Fact]
    public async Task QbittorrentService_SyncInstanceAsync_UpdatesExistingAndRemovesStale()
    {
        // Arrange
        var (db, _) = CreateDb();
        var clientMock = new Mock<IQbittorrentClient>();
        var loggerMock = new Mock<ILogger<QbittorrentService>>();
        var service = new QbittorrentService(clientMock.Object, _dbFactory.Object, loggerMock.Object);

        var instance = new QbittorrentInstance { Id = 1, Name = "Qbit", Url = "u", Username = "user", Password = "pass" };
        db.QbittorrentInstances.Add(instance);

        // Setup existing torrents
        var t1 = new TorrentRecord { Id = 1, Hash = "hash1", Name = "Existing", QbittorrentInstanceId = 1, State = QbittorrentState.Downloading };
        var t2 = new TorrentRecord { Id = 2, Hash = "hash2", Name = "Stale", QbittorrentInstanceId = 1, State = QbittorrentState.Downloading };
        db.TorrentRecords.AddRange(t1, t2);

        var t3 = new TorrentRecord { Id = 3, Hash = "hash3", Name = "FinishedWithFiles", QbittorrentInstanceId = 1, State = QbittorrentState.PausedUpload };
        db.TorrentRecords.Add(t3);
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentRecordId = 3, Name = "file1", Size = 100, TorrentHash = "hash3" });

        await db.SaveChangesAsync();

        clientMock.Setup(c => c.LoginAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("cookie");

        clientMock.Setup(c => c.GetTorrentsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<QbitTorrentItem>
            {
                new QbitTorrentItem { Hash = "hash1", Name = "Existing Updated", State = QbittorrentState.PausedUpload },
                new QbitTorrentItem { Hash = "hash3", Name = "FinishedWithFiles", State = QbittorrentState.PausedUpload },
                new QbitTorrentItem { Hash = "hash4", Name = "New Finished", State = QbittorrentState.Uploading }
            });

        clientMock.Setup(c => c.GetTorrentFilesAsync(It.IsAny<string>(), It.IsAny<string>(), "hash1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<QbitFile> { new QbitFile { Name = "f11", Size = 10 } });

        clientMock.Setup(c => c.GetTorrentFilesAsync(It.IsAny<string>(), It.IsAny<string>(), "hash4", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<QbitFile> { new QbitFile { Name = "f41", Size = 40 } });

        // Act
        await service.SyncInstanceTorrentsAsync(1);

        // Assert
        db.ChangeTracker.Clear();
        var torrents = await db.TorrentRecords.ToListAsync();

        Assert.Equal(3, torrents.Count);
        var updatedT1 = torrents.Single(t => t.Hash == "hash1");
        Assert.Equal("Existing Updated", updatedT1.Name);
        Assert.Equal(QbittorrentState.PausedUpload, updatedT1.State);
        Assert.Contains(torrents, t => t.Hash == "hash4");
        Assert.DoesNotContain(torrents, t => t.Hash == "hash2");

        var files = await db.TorrentFileRecords.ToListAsync();
        Assert.Contains(files, f => f.TorrentHash == "hash1" && f.Name == "f11");
        Assert.Contains(files, f => f.TorrentHash == "hash3" && f.Name == "file1");
        Assert.Contains(files, f => f.TorrentHash == "hash4" && f.Name == "f41");

        clientMock.Verify(c => c.GetTorrentFilesAsync(It.IsAny<string>(), It.IsAny<string>(), "hash3", It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task QbittorrentService_SyncInstanceAsync_SkipsUpdatingFinishedTorrentsAddedBeforeLastSync()
    {
        // Arrange
        var (db, _) = CreateDb();
        var clientMock = new Mock<IQbittorrentClient>();
        var loggerMock = new Mock<ILogger<QbittorrentService>>();
        var service = new QbittorrentService(clientMock.Object, _dbFactory.Object, loggerMock.Object);

        // We set LastSync to 1 hour ago
        var lastSync = DateTime.UtcNow.AddHours(-1);
        var instance = new QbittorrentInstance 
        { 
            Id = 1, 
            Name = "Qbit", 
            Url = "u", 
            Username = "user", 
            Password = "pass",
            LastSync = lastSync
        };
        db.QbittorrentInstances.Add(instance);
        
        var lastSyncUnix = new DateTimeOffset(lastSync).ToUnixTimeSeconds();

        // 1. Torrent 1: Added before LastSync, already finished (should be skipped)
        var t1 = new TorrentRecord 
        { 
            Id = 1, 
            Hash = "hash1", 
            Name = "Old Finished", 
            QbittorrentInstanceId = 1, 
            State = QbittorrentState.PausedUpload, // Finished
            AddedOn = lastSyncUnix - 300, // Added 5 minutes before last sync
            LastUpdated = lastSync
        };

        // 2. Torrent 2: Added before LastSync, but currently downloading (should be updated)
        var t2 = new TorrentRecord 
        { 
            Id = 2, 
            Hash = "hash2", 
            Name = "Old Downloading", 
            QbittorrentInstanceId = 1, 
            State = QbittorrentState.Downloading, // Not Finished
            AddedOn = lastSyncUnix - 300,
            LastUpdated = lastSync
        };

        // 3. Torrent 3: Added after LastSync, finished (should be updated)
        var t3 = new TorrentRecord 
        { 
            Id = 3, 
            Hash = "hash3", 
            Name = "New Finished", 
            QbittorrentInstanceId = 1, 
            State = QbittorrentState.PausedUpload,
            AddedOn = lastSyncUnix + 300, // Added 5 minutes after last sync
            LastUpdated = lastSync
        };

        db.TorrentRecords.AddRange(t1, t2, t3);
        await db.SaveChangesAsync();

        clientMock.Setup(c => c.LoginAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("cookie");

        // Mock qBittorrent API response with updated properties
        clientMock.Setup(c => c.GetTorrentsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<QbitTorrentItem> 
            { 
                new QbitTorrentItem 
                { 
                    Hash = "hash1", 
                    Name = "Old Finished Updated Name", // Changed name
                    State = QbittorrentState.PausedUpload, 
                    AddedOn = lastSyncUnix - 300,
                    Ratio = 2.5
                },
                new QbitTorrentItem 
                { 
                    Hash = "hash2", 
                    Name = "Old Downloading Now Finished", 
                    State = QbittorrentState.PausedUpload, // Now finished
                    AddedOn = lastSyncUnix - 300,
                    Ratio = 1.0
                },
                new QbitTorrentItem 
                { 
                    Hash = "hash3", 
                    Name = "New Finished Updated Name", 
                    State = QbittorrentState.PausedUpload, 
                    AddedOn = lastSyncUnix + 300,
                    Ratio = 1.5
                }
            });

        // Act
        await service.SyncInstanceTorrentsAsync(1);

        // Assert
        db.ChangeTracker.Clear();
        var updatedT1 = await db.TorrentRecords.SingleAsync(t => t.Hash == "hash1");
        var updatedT2 = await db.TorrentRecords.SingleAsync(t => t.Hash == "hash2");
        var updatedT3 = await db.TorrentRecords.SingleAsync(t => t.Hash == "hash3");

        // Torrent 1 should have skipped updates (kept old name, old ratio, and old LastUpdated timestamp)
        Assert.Equal("Old Finished", updatedT1.Name);
        Assert.Equal(0.0, updatedT1.Ratio);
        Assert.Equal(lastSync, updatedT1.LastUpdated);

        // Torrent 2 should have been updated because it was not finished during last sync
        Assert.Equal("Old Downloading Now Finished", updatedT2.Name);
        Assert.Equal(QbittorrentState.PausedUpload, updatedT2.State);
        Assert.Equal(1.0, updatedT2.Ratio);
        Assert.True(updatedT2.LastUpdated > lastSync);

        // Torrent 3 should have been updated because it was added after LastSync
        Assert.Equal("New Finished Updated Name", updatedT3.Name);
        Assert.Equal(1.5, updatedT3.Ratio);
        Assert.True(updatedT3.LastUpdated > lastSync);
    }
}
