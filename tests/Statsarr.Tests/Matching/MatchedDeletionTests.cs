using Microsoft.EntityFrameworkCore;
using Moq;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Matching;

/// <summary>The suggestions for titles that were just matched.</summary>
public class MatchedDeletionTests : MatchingTestBase
{
    [Fact]
    public async Task GetMatchedMediaAsync_NowIncludesDeletionPriorities()
    {
        // Arrange
        using var db = CreateContext();
        var plexKey = "inactive-key";

        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = plexKey,
            Title = "Inactive Movie",
            AddedAt = DateTime.UtcNow.AddDays(-500),
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "file.mkv", Size = 10L * 1024 * 1024 * 1024 } }
        });
        db.TautulliHistoryRecords.Add(new TautulliHistoryRecord { PlexKey = plexKey, User = "User1", WatchedAt = DateTime.UtcNow.AddDays(-400), Duration = 7200, PercentComplete = 100 });

        await db.SaveChangesAsync();
        _mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var entry = Assert.Single(results);
        Assert.Equal(DeletionPriority.Low, entry.DeletionLevel); // 400d completed (~31 pts)
        Assert.Contains("Last completed", entry.DeletionRule);
    }

    [Fact]
    public async Task GetDeletionCandidatesAsync_OldRequestNotWatched_ReturnsImportant()
    {
        // Arrange
        using var db = CreateContext();
        var fileName = "RequestedMovie.mkv";
        var tmdbId = 12345;
        var plexKey = "requested-key";

        // Radarr & Plex Match
        var radarrMovie = new RadarrMovieRecord { Id = 1, RadarrMovieId = 1, RadarrInstanceId = 1, Title = "Requested Movie", TmdbId = tmdbId, Monitored = false };
        db.RadarrMovieRecords.Add(radarrMovie);
        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord { RadarrInstanceId = 1, MovieId = 1, EventType = "downloadFolderImported", ImportedPath = fileName, SourcePath = fileName, Date = DateTime.UtcNow.AddDays(-400), RadarrMovieRecord = radarrMovie });
        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = plexKey,
            Title = "Requested Movie",
            AddedAt = DateTime.UtcNow.AddDays(-400),
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = fileName, Size = 10L * 1024 * 1024 * 1024 } }
        });

        // Seer Request (Old)
        db.SeerRequestRecords.Add(new SeerRequestRecord { TmdbId = tmdbId, MediaType = "movie", CreatedAt = DateTime.UtcNow.AddDays(-400), Title = "Requested Movie" });

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var allMatches = await service.GetMatchedMediaAsync();
        var results = allMatches.Where(m => m.DeletionLevel != DeletionPriority.None).ToList();

        // Assert
        var candidate = Assert.Single(results);
        Assert.Equal(DeletionPriority.Important, candidate.DeletionLevel); // ~41 (400d unwatched) + 10 (unmonitored) + 10 (unwatched request) = 61
    }

    [Fact]
    public async Task GetDeletionCandidatesAsync_ActiveTorrent_IsExcluded()
    {
        // Arrange
        using var db = CreateContext();
        var fileName = "SeedingMovie.mkv";
        var plexKey = "seeding-key";

        // Plex, Radarr & Torrent Match
        var radarrMovie = new RadarrMovieRecord { Id = 1, RadarrMovieId = 1, RadarrInstanceId = 1, Title = "Seeding Movie" };
        db.RadarrMovieRecords.Add(radarrMovie);
        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord { RadarrInstanceId = 1, MovieId = 1, EventType = "downloadFolderImported", ImportedPath = fileName, SourcePath = fileName, Date = DateTime.UtcNow.AddDays(-200), RadarrMovieRecord = radarrMovie });
        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = plexKey,
            Title = "Seeding Movie",
            AddedAt = DateTime.UtcNow.AddDays(-200),
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = fileName, Size = 10L * 1024 * 1024 * 1024 } }
        });

        // Active Torrent
        db.TorrentRecords.Add(new TorrentRecord { Hash = "seeding-hash", Name = "Seeding Movie", State = "uploading", QbittorrentInstanceId = 1 });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "seeding-hash", Name = fileName, Size = 10L * 1024 * 1024 * 1024 });

        // Tautulli History (Watched but seeding)
        db.TautulliHistoryRecords.Add(new TautulliHistoryRecord { PlexKey = plexKey, User = "User1", WatchedAt = DateTime.UtcNow.AddDays(-1) });

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var allMatches = await service.GetMatchedMediaAsync();
        var results = allMatches.Where(m => m.DeletionLevel != DeletionPriority.None).ToList();

        // Assert
        Assert.Empty(results); // Should be excluded because it's seeding
    }

    [Fact]
    public async Task GetDeletionCandidatesAsync_RequesterWatchedWithinGracePeriod_IsExcluded()
    {
        // Arrange
        using var db = CreateContext();
        var fileName = "GraceMovie.mkv";
        var plexKey = "grace-key";
        var tmdbId = 555;
        var username = "Requester1";

        var radarrMovie = new RadarrMovieRecord { RadarrMovieId = 1, TmdbId = tmdbId, RadarrInstanceId = 1, Title = "Grace Movie", Monitored = false };
        db.RadarrMovieRecords.Add(radarrMovie);
        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord { RadarrMovieRecord = radarrMovie, MovieId = 1, RadarrInstanceId = 1, EventType = "downloadFolderImported", ImportedPath = fileName, SourcePath = fileName, Date = DateTime.UtcNow.AddDays(-30) });
        db.SeerRequestRecords.Add(new SeerRequestRecord { TmdbId = tmdbId, MediaType = "movie", CreatedAt = DateTime.UtcNow.AddDays(-30), RequestedByUsername = username });
        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = plexKey,
            Title = "Grace Movie",
            AddedAt = DateTime.UtcNow.AddDays(-30),
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = fileName, Size = 10L * 1024 * 1024 * 1024 } }
        });
        db.TautulliHistoryRecords.Add(new TautulliHistoryRecord { PlexKey = plexKey, User = username, WatchedAt = DateTime.UtcNow.AddDays(-1), Duration = 5400, PercentComplete = 95 });

        await db.SaveChangesAsync();
        _mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());
        var service = CreateService();

        // Act
        var allMatches = await service.GetMatchedMediaAsync();
        var results = allMatches.Where(m => m.DeletionLevel != DeletionPriority.None).ToList();

        // Assert
        // Protected by request grace (90 days) and recent watch protection (60 days)
        Assert.Empty(results);
    }

    [Fact]
    public async Task GetDeletionCandidatesAsync_RequesterWatchedAfterGracePeriod_ReturnsNormal()
    {
        // Arrange
        using var db = CreateContext();
        var fileName = "OldMovie.mkv";
        var plexKey = "old-key";
        var tmdbId = 666;
        var username = "Requester1";

        var radarrMovie = new RadarrMovieRecord { RadarrMovieId = 1, TmdbId = tmdbId, RadarrInstanceId = 1, Title = "Old Movie", Monitored = false };
        db.RadarrMovieRecords.Add(radarrMovie);
        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord { RadarrMovieRecord = radarrMovie, MovieId = 1, RadarrInstanceId = 1, EventType = "downloadFolderImported", ImportedPath = fileName, SourcePath = fileName, Date = DateTime.UtcNow.AddDays(-300) });
        db.SeerRequestRecords.Add(new SeerRequestRecord { TmdbId = tmdbId, MediaType = "movie", CreatedAt = DateTime.UtcNow.AddDays(-300), RequestedByUsername = username });
        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = plexKey,
            Title = "Old Movie",
            AddedAt = DateTime.UtcNow.AddDays(-300),
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = fileName, Size = 10L * 1024 * 1024 * 1024 } }
        });
        db.TautulliHistoryRecords.Add(new TautulliHistoryRecord { PlexKey = plexKey, User = username, WatchedAt = DateTime.UtcNow.AddDays(-250), Duration = 5400, PercentComplete = 100 });

        await db.SaveChangesAsync();
        _mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());
        var service = CreateService();

        // Act
        var allMatches = await service.GetMatchedMediaAsync();
        var results = allMatches.Where(m => m.DeletionLevel != DeletionPriority.None).ToList();

        // Assert
        var candidate = Assert.Single(results);
        Assert.Equal(DeletionPriority.Low, candidate.DeletionLevel); // ~11 (250d completed) + 10 (unmonitored) + 5 (requester completed) = 26
    }

    [Fact]
    public async Task GetDeletionCandidatesAsync_LongInactivity_WithoutAllocationEvidence_ReturnsNormal()
    {
        // Arrange
        using var db = CreateContext();
        var fileName = "inactive-file.mkv";
        var plexKey = "inactive-key";

        var radarrMovie = new RadarrMovieRecord { RadarrMovieId = 1, RadarrInstanceId = 1, Title = "Inactive Movie", Monitored = false };
        db.RadarrMovieRecords.Add(radarrMovie);
        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord { RadarrMovieRecord = radarrMovie, MovieId = 1, RadarrInstanceId = 1, EventType = "downloadFolderImported", ImportedPath = fileName, SourcePath = fileName, Date = DateTime.UtcNow.AddDays(-900) });
        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = plexKey,
            Title = "Inactive Movie",
            AddedAt = DateTime.UtcNow.AddDays(-900),
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = fileName, Size = 30L * 1024 * 1024 * 1024 } }
        });
        db.TautulliHistoryRecords.Add(new TautulliHistoryRecord { PlexKey = plexKey, User = "User1", WatchedAt = DateTime.UtcNow.AddDays(-730), Duration = 7200, PercentComplete = 100 });

        await db.SaveChangesAsync();
        _mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());
        var service = CreateService();

        // Act
        var allMatches = await service.GetMatchedMediaAsync();
        var results = allMatches.Where(m => m.DeletionLevel != DeletionPriority.None).ToList();

        // Assert
        var candidate = Assert.Single(results);
        Assert.Equal(DeletionPriority.Normal, candidate.DeletionLevel);
        Assert.Equal(55, candidate.DeletionScore);
    }

    [Fact]
    public async Task GetDeletionCandidatesAsync_VerySmallSize_DecreasesPriority()
    {
        // Arrange
        using var db = CreateContext();
        var plexKey = "inactive-key";

        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = plexKey,
            Title = "Very Small Inactive Movie",
            AddedAt = DateTime.UtcNow.AddDays(-500),
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "file.mkv", Size = 1L * 1024 * 1024 * 1024 } } // 1 GiB (< 12 GiB => no size bonus)
        });
        db.TautulliHistoryRecords.Add(new TautulliHistoryRecord { PlexKey = plexKey, User = "User1", WatchedAt = DateTime.UtcNow.AddDays(-400), Duration = 5400, PercentComplete = 100 });

        await db.SaveChangesAsync();
        _mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());
        var service = CreateService();

        // Act
        var allMatches = await service.GetMatchedMediaAsync();
        var results = allMatches.Where(m => m.DeletionLevel != DeletionPriority.None).ToList();

        // Assert
        var candidate = Assert.Single(results);
        Assert.Equal(DeletionPriority.Low, candidate.DeletionLevel);
        Assert.DoesNotContain("Frees ", candidate.DeletionRule);
    }

    [Fact]
    public async Task GetDeletionCandidatesAsync_HugeSize_WithoutAllocationEvidence_AddsNothing()
    {
        // Arrange
        using var db = CreateContext();
        var plexKey = "inactive-key";

        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = plexKey,
            Title = "Huge Inactive Movie",
            AddedAt = DateTime.UtcNow.AddDays(-800),
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "file.mkv", Size = 60L * 1024 * 1024 * 1024 } } // 60 GiB, logical only
        });
        db.TautulliHistoryRecords.Add(new TautulliHistoryRecord { PlexKey = plexKey, User = "User1", WatchedAt = DateTime.UtcNow.AddDays(-400), Duration = 7200, PercentComplete = 100 });

        await db.SaveChangesAsync();
        _mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());
        var service = CreateService();

        // Act
        var allMatches = await service.GetMatchedMediaAsync();
        var results = allMatches.Where(m => m.DeletionLevel != DeletionPriority.None).ToList();

        // Assert
        var candidate = Assert.Single(results);
        Assert.Equal(DeletionPriority.Low, candidate.DeletionLevel);
        Assert.DoesNotContain("Frees ", candidate.DeletionRule);
    }

    [Fact]
    public async Task GetDeletionCandidatesAsync_ZeroSize_SetsPriorityToNone()
    {
        // Arrange
        using var db = CreateContext();
        var plexKey = "inactive-key";

        // An inactive movie with size = 0
        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = plexKey,
            Title = "Zero Size Inactive Movie",
            AddedAt = DateTime.UtcNow.AddDays(-500),
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "file.mkv", Size = 0 } }
        });
        db.TautulliHistoryRecords.Add(new TautulliHistoryRecord { PlexKey = plexKey, User = "User1", WatchedAt = DateTime.UtcNow.AddDays(-400) });

        await db.SaveChangesAsync();
        _mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());
        var service = CreateService();

        // Act
        var allMatches = await service.GetMatchedMediaAsync();
        var entry = Assert.Single(allMatches);

        // Assert
        Assert.Equal(DeletionPriority.None, entry.DeletionLevel);
        Assert.Equal("No files on disk (0 B)", entry.DeletionRule);
    }

    [Fact]
    public async Task GetDeletionCandidatesAsync_StoppedQbitOnlyOutsideTheLibrary_ReturnsNormal()
    {
        // Arrange
        using var db = CreateContext();
        var torrentHash = "qbit-only-hash";

        db.TorrentRecords.Add(new TorrentRecord
        {
            Hash = torrentHash,
            Name = "Torrent Only",
            QbittorrentInstanceId = 1,
            State = "paused",
            AddedOn = DateTimeOffset.UtcNow.AddDays(-50).ToUnixTimeSeconds()
        });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = torrentHash, Name = "file.mkv", Size = 5L * 1024 * 1024 * 1024 });

        await db.SaveChangesAsync();
        _mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());
        var service = CreateService();

        // Act
        var allMatches = await service.GetMatchedMediaAsync();
        var results = allMatches.Where(m => m.DeletionLevel != DeletionPriority.None).ToList();

        // Assert
        var candidate = Assert.Single(results);
        Assert.Equal(DeletionPriority.Normal, candidate.DeletionLevel); // Not in the library (+45)
        Assert.Equal(MatchStatus.QbitOnly, candidate.Status);
    }

    [Fact]
    public async Task NewestApplicableRequestProtectsMovie()
    {
        using var db = CreateContext();
        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = "recent", TmdbId = 75, AddedAt = DateTime.UtcNow.AddYears(-2),
            MediaFiles = [new() { FilePath = "recent.mkv", Size = 100 }]
        });
        foreach (int age in new[] { 500, 5 })
            db.SeerRequestRecords.Add(new() { TmdbId = 75, MediaType = "movie", ExternalId = age, CreatedAt = DateTime.UtcNow.AddDays(-age) });
        await db.SaveChangesAsync();
        _mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());
        var result = Assert.Single(await CreateService().GetMatchedMediaAsync());
        Assert.Equal(5, result.SeerRequest?.ExternalId);
        Assert.Equal(DeletionPriority.None, result.DeletionLevel);
    }
}
