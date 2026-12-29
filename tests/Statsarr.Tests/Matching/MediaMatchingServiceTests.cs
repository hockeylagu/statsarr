using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Clients;
using Xunit;

namespace Statsarr.Tests.Matching;

public class MediaMatchingServiceTests
{
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly Mock<ILogger<PlexService>> _plexLogger = new();
    private readonly Mock<ILogger<QbittorrentService>> _qbitLogger = new();
    private readonly Mock<ILogger<RadarrService>> _radarrLogger = new();
    private readonly Mock<ILogger<SonarrService>> _sonarrLogger = new();
    private readonly Mock<ILogger<MediaMatchingService>> _matchingLogger = new();
    private readonly Mock<IPlexClient> _plexClient = new();
    private readonly Mock<IQbittorrentClient> _qbitClient = new();
    private readonly Mock<IRadarrClient> _radarrClient = new();
    private readonly Mock<ISonarrClient> _sonarrClient = new();
    private readonly Mock<ITautulliClient> _tautulliClient = new();
    private readonly Mock<ILogger<TautulliService>> _tautulliLogger = new();
    private readonly Mock<ISeerClient> _seerClient = new();
    private readonly Mock<ILogger<SeerService>> _seerLogger = new();
    private readonly Mock<IUserMappingService> _mappingService = new();
    private readonly Mock<IManualMatchService> _manualMatchService = new();

    public MediaMatchingServiceTests()
    {
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        using (var db = CreateContext())
        {
            db.RadarrInstances.Add(new RadarrInstance { Id = 1, Name = "Radarr", Url = "http://radarr", ApiKey = "key" });
            db.SonarrInstances.Add(new SonarrInstance { Id = 1, Name = "Sonarr", Url = "http://sonarr", ApiKey = "key" });
            db.SaveChanges();
        }

        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch>());
    }

    private AppDbContext CreateContext() => new AppDbContext(_options);

    [Fact]
    public async Task GetMatchedMediaAsync_RadarrAllThreeMatch_ReturnsAllThreeRadarr()
    {
        // Arrange
        using var db = CreateContext();
        var fileName = "Movie.2024.1080p.mkv";

        // 1. Radarr
        var radarrMovie = new RadarrMovieRecord { RadarrMovieId = 1, RadarrInstanceId = 1, Title = "Movie" };
        db.RadarrMovieRecords.Add(radarrMovie);
        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord
        {
            RadarrMovieRecord = radarrMovie,
            RadarrInstanceId = 1,
            MovieId = 1,
            EventType = "downloadFolderImported",
            ImportedPath = $"/movies/Movie (2024)/{fileName}",
            SourcePath = fileName,
            Date = DateTime.UtcNow
        });

        // 2. Plex
        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = "key1",
            Title = "Movie",
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = $"/data/movies/Movie (2024)/{fileName}" } }
        });

        // 3. qBit
        db.TorrentRecords.Add(new TorrentRecord { Hash = "hash1", Name = "Movie.2024.1080p", QbittorrentInstanceId = 1 });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "hash1", Name = fileName });

        await db.SaveChangesAsync();

        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var match = Assert.Single(results);
        Assert.Equal(fileName, match.FileName);
        Assert.Equal(MatchStatus.AllThreeRadarr, match.Status);
        Assert.NotNull(match.PlexMovie);
        Assert.NotNull(match.RadarrMovie);
        Assert.NotNull(match.Torrent);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_LeavesOutFilesThatAreGoneFromTheDisk()
    {
        using var db = CreateContext();
        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = "key1", Title = "Movie",
            MediaFiles = [new() { FilePath = "/data/movies/Movie/new.REPACK.mkv", Size = 10 }, new() { FilePath = "/data/movies/Movie/old.mkv", Size = 20, IsGone = true }]
        });
        // The download of the old one is still there, so it is what can be deleted.
        db.TorrentRecords.Add(new TorrentRecord { Hash = "h", Name = "old", QbittorrentInstanceId = 1 });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "h", Name = "old.mkv", Size = 20 });
        await db.SaveChangesAsync();

        var results = await CreateService().GetMatchedMediaAsync();

        Assert.Equal([("new.REPACK.mkv", MatchStatus.PlexOnly), ("old.mkv", MatchStatus.QbitOnly)], results.Select(r => (r.FileName, r.Status)).Order());
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SonarrAllThreeMatch_ReturnsAllThreeSonarr()
    {
        // Arrange
        using var db = CreateContext();
        var fileName = "Show.S01E01.mkv";

        // 1. Sonarr
        var series = new SonarrSeriesRecord { Id = 1, SonarrSeriesId = 101, SonarrInstanceId = 1, Title = "Show" };
        db.SonarrSeriesRecords.Add(series);
        var episode = new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 1001, SonarrSeriesRecordId = 1, Title = "Pilot" };
        db.SonarrEpisodeRecords.Add(episode);
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrHistoryId = 1,
            SonarrInstanceId = 1,
            EpisodeId = 1001,
            EventType = "downloadFolderImported",
            ImportedPath = $"/tv/Show/Season 01/{fileName}",
            SourcePath = fileName,
            Date = DateTime.UtcNow,
            SonarrEpisodeRecordId = 1
        });

        // 2. Plex
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord
        {
            PlexKey = "ep1",
            Title = "Pilot",
            MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = $"/data/tv/Show/Season 01/{fileName}" } }
        });

        // 3. qBit
        db.TorrentRecords.Add(new TorrentRecord { Hash = "hash-show", Name = "Show.S01E01", QbittorrentInstanceId = 1 });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "hash-show", Name = fileName });

        await db.SaveChangesAsync();

        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var match = Assert.Single(results);
        Assert.Equal(fileName, match.FileName);
        Assert.Equal(MatchStatus.AllThreeSonarr, match.Status);
        Assert.NotNull(match.PlexEpisode);
        Assert.NotNull(match.SonarrEpisode);
        Assert.NotNull(match.Torrent);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_Conflict_PrioritizesRadarr()
    {
        // Arrange
        using var db = CreateContext();
        var fileName = "Conflict.mkv";

        // Radarr match

        var radarrMovie = new RadarrMovieRecord { Id = 1, RadarrMovieId = 1, RadarrInstanceId = 1, Title = "Movie R", Path = "/R/Movie" };
        db.RadarrMovieRecords.Add(radarrMovie);
        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord
        {
            RadarrInstanceId = 1,
            MovieId = 1,
            EventType = "downloadFolderImported",
            ImportedPath = fileName,
            SourcePath = fileName,
            RadarrMovieRecord = radarrMovie
        });

        // Sonarr match

        var series = new SonarrSeriesRecord { Id = 1, SonarrSeriesId = 1, SonarrInstanceId = 1, Title = "Series S" };
        db.SonarrSeriesRecords.Add(series);
        var episode = new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 1, SonarrSeriesRecordId = 1, Title = "Episode S" };
        db.SonarrEpisodeRecords.Add(episode);
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 1,
            EventType = "downloadFolderImported",
            ImportedPath = fileName,
            SourcePath = fileName,
            SonarrEpisodeRecordId = 1,
            EpisodeRecord = episode
        });

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        // Now it should have exactly 1 match (the Radarr one) and 0 extra unmatched movies/series
        var match = Assert.Single(results);
        Assert.NotNull(match.RadarrMovie);
        Assert.Null(match.SonarrEpisode); // Prioritized Radarr
        Assert.Equal(MatchStatus.RadarrOnly, match.Status);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_AllEpisodesMatched_GroupsBySeason()
    {
        // Arrange
        using var db = CreateContext();
        var seriesId = 1;
        var seasonNum = 1;

        db.SonarrSeriesRecords.Add(new SonarrSeriesRecord { Id = seriesId, SonarrSeriesId = 1, SonarrInstanceId = 1, Title = "Show" });

        // Add 2 episodes for this season
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 101, SonarrSeriesRecordId = seriesId, SeasonNumber = seasonNum, EpisodeNumber = 1, Title = "E1" });
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 2, SonarrEpisodeId = 102, SonarrSeriesRecordId = seriesId, SeasonNumber = seasonNum, EpisodeNumber = 2, Title = "E2" });

        // Both are matched in Plex
        var file1 = "Show.S01E01.mkv";
        var file2 = "Show.S01E02.mkv";

        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, EpisodeId = 101, EventType = "downloadFolderImported", ImportedPath = file1, SourcePath = file1, SonarrEpisodeRecordId = 1 });
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, EpisodeId = 102, EventType = "downloadFolderImported", ImportedPath = file2, SourcePath = file2, SonarrEpisodeRecordId = 2 });

        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { Title = "E1", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file1 } } });
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { Title = "E2", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file2 } } });

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        // Should be grouped into ONE entry
        var match = Assert.Single(results);
        Assert.True(match.IsSeasonGroup);
        Assert.Equal(seasonNum, match.SeasonNumber);
        Assert.Equal(2, match.EpisodeCount);
        Assert.Equal(MatchStatus.PlexAndSonarr, match.Status);
        Assert.NotNull(match.SonarrHistory);
        Assert.Equal(file1, match.SonarrHistory.ImportedPath);
        Assert.Equal(2, match.GroupedEntries.Count);
        Assert.All(match.GroupedEntries, e => Assert.Equal(MatchStatus.PlexAndSonarr, e.Status));
    }

    [Fact]
    public async Task GetMatchedMediaAsync_AllEpisodesMatchedWithTorrent_GroupsBySeasonWithTorrent()
    {
        // Arrange
        using var db = CreateContext();
        var seriesId = 1;
        var seasonNum = 1;
        var torrentHash = "season-torrent";

        db.SonarrSeriesRecords.Add(new SonarrSeriesRecord { Id = seriesId, SonarrSeriesId = 1, SonarrInstanceId = 1, Title = "Show" });

        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 101, SonarrSeriesRecordId = seriesId, SeasonNumber = seasonNum, EpisodeNumber = 1, Title = "E1" });
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 2, SonarrEpisodeId = 102, SonarrSeriesRecordId = seriesId, SeasonNumber = seasonNum, EpisodeNumber = 2, Title = "E2" });

        var file1 = "Show.S01E01.mkv";
        var file2 = "Show.S01E02.mkv";

        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, EpisodeId = 101, EventType = "downloadFolderImported", ImportedPath = file1, SourcePath = "Release.Name.S01.E01", SonarrEpisodeRecordId = 1 });
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, EpisodeId = 102, EventType = "downloadFolderImported", ImportedPath = file2, SourcePath = "Release.Name.S01.E02", SonarrEpisodeRecordId = 2 });

        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { Title = "E1", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file1 } } });
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { Title = "E2", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file2 } } });

        db.TorrentRecords.Add(new TorrentRecord { Hash = torrentHash, Name = "Release.Name.S01", QbittorrentInstanceId = 1 });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = torrentHash, Name = file1 });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = torrentHash, Name = file2 });

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var match = Assert.Single(results, r => r.IsSeasonGroup);
        Assert.Equal(MatchStatus.AllThreeSonarr, match.Status);
        Assert.NotNull(match.Torrent);
        Assert.Equal("Release.Name.S01", match.Torrent.Name);
        Assert.NotNull(match.SonarrHistory);
        Assert.Equal("Release.Name.S01.E01", match.SonarrHistory.SourcePath);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_MultipleQbitOnlyFiles_GroupsByTorrent()
    {
        // Arrange
        using var db = CreateContext();
        var torrentHash = "qbit-hash-1";

        db.TorrentRecords.Add(new TorrentRecord { Hash = torrentHash, Name = "Torrent Group", QbittorrentInstanceId = 1 });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = torrentHash, Name = "File1.mkv", Size = 1000 });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = torrentHash, Name = "File2.mkv", Size = 2000 });

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        // Should be grouped into ONE entry because they are both QbitOnly and from the same torrent
        var match = Assert.Single(results, r => r.IsTorrentGroup);
        Assert.True(match.IsTorrentGroup);
        Assert.Equal("Torrent Group", match.FileName);
        Assert.Equal(2, match.GroupedEntries.Count);
        Assert.Equal(MatchStatus.QbitOnly, match.Status);
        Assert.Contains(match.GroupedEntries, e => e.FileName == "File1.mkv");
        Assert.Contains(match.GroupedEntries, e => e.FileName == "File2.mkv");
    }

    [Fact]
    public async Task GetMatchedMediaAsync_PlexOnlyEpisodes_GroupsBySeason()
    {
        // Arrange
        using var db = CreateContext();
        var showPlexKey = "plex-show-1";
        var seasonNum = 1;

        db.PlexShowRecords.Add(new PlexShowRecord { PlexKey = showPlexKey, Title = "Plex Show", LibraryKey = "lib1" });

        // Add 2 episodes for this season in Plex
        var file1 = "PlexShow.S01E01.mkv";
        var file2 = "PlexShow.S01E02.mkv";

        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord
        {
            PlexKey = "ep1",
            ShowPlexKey = showPlexKey,
            SeasonNumber = seasonNum,
            EpisodeNumber = 1,
            Title = "E1",
            LibraryKey = "lib1",
            MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file1 } }
        });
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord
        {
            PlexKey = "ep2",
            ShowPlexKey = showPlexKey,
            SeasonNumber = seasonNum,
            EpisodeNumber = 2,
            Title = "E2",
            LibraryKey = "lib1",
            MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file2 } }
        });

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        // Should be grouped into ONE entry because they are both PlexOnly and from the same season
        var match = Assert.Single(results);
        Assert.True(match.IsSeasonGroup);
        Assert.Equal(seasonNum, match.SeasonNumber);
        Assert.Equal(2, match.EpisodeCount);
        Assert.Equal(MatchStatus.PlexOnly, match.Status);
        Assert.Equal("Plex Show - Season 01", match.FileName);
        Assert.Equal(2, match.GroupedEntries.Count);
        Assert.All(match.GroupedEntries, e => Assert.Equal(MatchStatus.PlexOnly, e.Status));
    }

    [Fact]
    public async Task GetMatchedMediaAsync_CombinedPlexAndSonarr_GroupsBySeason()
    {
        // Arrange
        using var db = CreateContext();
        var showPlexKey = "plex-show-1";
        var sonarrSeriesId = 101;
        var seasonNum = 1;

        // 1. Sonarr Setup

        db.SonarrSeriesRecords.Add(new SonarrSeriesRecord { Id = 1, SonarrSeriesId = sonarrSeriesId, SonarrInstanceId = 1, Title = "Show" });
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 1001, SonarrSeriesRecordId = 1, SeasonNumber = seasonNum, EpisodeNumber = 1, Title = "E1" });
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 2, SonarrEpisodeId = 1002, SonarrSeriesRecordId = 1, SeasonNumber = seasonNum, EpisodeNumber = 2, Title = "E2" });

        var file1 = "Show.S01E01.mkv";
        var file2 = "Show.S01E02.mkv";

        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, EpisodeId = 1001, EventType = "downloadFolderImported", ImportedPath = file1, SourcePath = file1, SonarrEpisodeRecordId = 1 });
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, EpisodeId = 1002, EventType = "downloadFolderImported", ImportedPath = file2, SourcePath = file2, SonarrEpisodeRecordId = 2 });

        // 2. Plex Setup (Matched with Sonarr)
        db.PlexShowRecords.Add(new PlexShowRecord { PlexKey = showPlexKey, Title = "Show", LibraryKey = "lib1" });
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord
        {
            PlexKey = "ep1",
            ShowPlexKey = showPlexKey,
            SeasonNumber = seasonNum,
            EpisodeNumber = 1,
            Title = "E1",
            LibraryKey = "lib1",
            MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file1 } }
        });
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord
        {
            PlexKey = "ep2",
            ShowPlexKey = showPlexKey,
            SeasonNumber = seasonNum,
            EpisodeNumber = 2,
            Title = "E2",
            LibraryKey = "lib1",
            MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file2 } }
        });

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        // Should be grouped into ONE entry (PlexAndSonarr)
        var match = Assert.Single(results);
        Assert.True(match.IsSeasonGroup);
        Assert.Equal(seasonNum, match.SeasonNumber);
        Assert.Equal(2, match.EpisodeCount);
        Assert.Equal(MatchStatus.PlexAndSonarr, match.Status);
        Assert.Equal("Show - Season 01", match.FileName);
    }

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

    private MediaMatchingService CreateService()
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
        _mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());

        return new MediaMatchingService(plexService, qbitService, radarrService, sonarrService, tautulliService, seerService, deletionRuleService, _manualMatchService.Object, _matchingLogger.Object);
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
        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord { RadarrMovieRecord = radarrMovie, MovieId = 1, RadarrInstanceId = 1, EventType = "downloadFolderImported", ImportedPath = fileName, SourcePath = fileName, Date = DateTime.UtcNow.AddDays(-190) });
        db.SeerRequestRecords.Add(new SeerRequestRecord { TmdbId = tmdbId, MediaType = "movie", CreatedAt = DateTime.UtcNow.AddDays(-190), RequestedByUsername = username });
        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = plexKey,
            Title = "Old Movie",
            AddedAt = DateTime.UtcNow.AddDays(-190),
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = fileName, Size = 10L * 1024 * 1024 * 1024 } }
        });
        db.TautulliHistoryRecords.Add(new TautulliHistoryRecord { PlexKey = plexKey, User = username, WatchedAt = DateTime.UtcNow.AddDays(-100), Duration = 5400, PercentComplete = 100 });

        await db.SaveChangesAsync();
        _mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());
        var service = CreateService();

        // Act
        var allMatches = await service.GetMatchedMediaAsync();
        var results = allMatches.Where(m => m.DeletionLevel != DeletionPriority.None).ToList();

        // Assert
        var candidate = Assert.Single(results);
        Assert.Equal(DeletionPriority.Low, candidate.DeletionLevel); // ~6 (100d completed) + 10 (unmonitored) + 5 (requester completed) = 21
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
    public async Task GetMatchedMediaAsync_ManualMatch_RadarrOverride_Works()
    {
        // Arrange: Automatic match exists for Movie A, Manual match overrides to Movie B
        using var db = CreateContext();
        var fileName = "Movie.mkv";

        // 1. Automatic Radarr Match (Movie 1)
        var movie1 = new RadarrMovieRecord { Id = 1, RadarrMovieId = 1, Title = "Movie 1", RadarrInstanceId = 1 };
        db.RadarrMovieRecords.Add(movie1);
        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord { RadarrMovieRecord = movie1, MovieId = 1, EventType = "downloadFolderImported", ImportedPath = fileName, SourcePath = fileName, RadarrInstanceId = 1 });

        // 2. Target Manual Radarr Match (Movie 2)
        var movie2 = new RadarrMovieRecord { Id = 2, RadarrMovieId = 2, Title = "Movie 2", RadarrInstanceId = 1 };
        db.RadarrMovieRecords.Add(movie2);

        await db.SaveChangesAsync();

        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch> {
                new ManualMatch { FileName = fileName, RadarrMovieId = 2 }
            });

        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var match = Assert.Single(results, r => r.FileName == fileName);
        Assert.Equal("Movie 2", match.RadarrMovie?.Title);
        Assert.Equal(2, match.RadarrMovie?.RadarrMovieId);
        Assert.Equal(MatchStatus.RadarrOnly, match.Status);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_ManualMatch_SonarrOverride_Works()
    {
        // Arrange: Automatic match for Episode 1, Manual match overrides to Episode 2
        using var db = CreateContext();
        var fileName = "Show.S01E01.mkv";

        // 1. Automatic Sonarr Match
        var series = new SonarrSeriesRecord { Id = 1, SonarrSeriesId = 1, Title = "Show", SonarrInstanceId = 1 };
        var ep1 = new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 1, Title = "Ep 1", SonarrSeriesRecordId = 1 };
        db.SonarrSeriesRecords.Add(series);
        db.SonarrEpisodeRecords.Add(ep1);
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrEpisodeRecordId = 1, EpisodeId = 1, EventType = "downloadFolderImported", ImportedPath = fileName, SourcePath = fileName, SonarrInstanceId = 1 });

        // 2. Target Manual Sonarr Match
        var ep2 = new SonarrEpisodeRecord { Id = 2, SonarrEpisodeId = 2, Title = "Ep 2", SonarrSeriesRecordId = 1 };
        db.SonarrEpisodeRecords.Add(ep2);

        await db.SaveChangesAsync();

        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch> {
                new ManualMatch { FileName = fileName, SonarrSeriesId = 1, SonarrEpisodeId = 2 }
            });

        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var match = Assert.Single(results, r => r.FileName == fileName);
        Assert.Equal("Ep 2", match.SonarrEpisode?.Title);
        Assert.Equal(2, match.SonarrEpisode?.SonarrEpisodeId);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_ManualMatch_PlexOverride_Works()
    {
        // Arrange
        using var db = CreateContext();
        var fileName = "File.mkv";

        // 1. Automatic Plex Match (Key 1)
        db.PlexMovieRecords.Add(new PlexMovieRecord { PlexKey = "k1", Title = "M1", MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = fileName } } });

        // 2. Target Manual Plex Match (Key 2)
        db.PlexMovieRecords.Add(new PlexMovieRecord { PlexKey = "k2", Title = "M2", MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = "other.mkv" } } });

        await db.SaveChangesAsync();

        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch> {
                new ManualMatch { FileName = fileName, PlexKey = "k2" }
            });

        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var match = Assert.Single(results, r => r.FileName == fileName);
        Assert.Equal("M2", match.PlexMovie?.Title);
        Assert.Equal("k2", match.PlexMovie?.PlexKey);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_ManualMatch_CorrectsMisidentifiedMedia()
    {
        // Arrange: Automatic match points to Radarr Movie, Manual match overrides to Plex Episode (different type)
        using var db = CreateContext();
        var fileName = "MixedMatch.mkv";

        // 1. Automatic Radarr Match
        var movie = new RadarrMovieRecord { Id = 1, RadarrMovieId = 1, Title = "Auto Movie", RadarrInstanceId = 1 };
        db.RadarrMovieRecords.Add(movie);
        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord { RadarrMovieRecord = movie, MovieId = 1, EventType = "downloadFolderImported", ImportedPath = fileName, SourcePath = fileName, RadarrInstanceId = 1 });

        // 2. Manual Plex Episode Match
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { PlexKey = "ep1", Title = "Manual Ep", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = "foo.mkv" } } });

        await db.SaveChangesAsync();

        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch> {
                new ManualMatch { FileName = fileName, PlexKey = "ep1" }
            });

        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var match = Assert.Single(results, r => r.FileName == fileName);
        Assert.Null(match.RadarrMovie); // Manual match should clear the automatic Radarr match if not provided in manual match
        Assert.Equal("Manual Ep", match.PlexEpisode?.Title);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_ManualMatch_RadarrInstanceSpecific_Works()
    {
        // Arrange: Two instances of Radarr, both have Movie 1. Manual match specifies Instance 2.
        using var db = CreateContext();
        var fileName = "Movie.mkv";

        // Movie 1 in Instance 1

        var movie1Inst1 = new RadarrMovieRecord { RadarrMovieId = 1, Title = "Movie 1 (Inst 1)", RadarrInstanceId = 1, Monitored = true };
        db.RadarrMovieRecords.Add(movie1Inst1);
        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord { RadarrMovieRecord = movie1Inst1, MovieId = 1, RadarrInstanceId = 1, EventType = "downloadFolderImported", ImportedPath = fileName, SourcePath = fileName, Date = DateTime.UtcNow });

        // Movie 1 in Instance 2
        db.RadarrInstances.Add(new RadarrInstance { Id = 2, Name = "Radarr 2" });
        var movie1Inst2 = new RadarrMovieRecord { RadarrMovieId = 1, Title = "Movie 1 (Inst 2)", RadarrInstanceId = 2, Monitored = true };
        db.RadarrMovieRecords.Add(movie1Inst2);

        await db.SaveChangesAsync();

        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch> {
                new ManualMatch { FileName = fileName, RadarrMovieId = 1, RadarrInstanceId = 2 }
            });

        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var match = Assert.Single(results, r => r.FileName == fileName);
        Assert.Equal("Movie 1 (Inst 2)", match.RadarrMovie?.Title);
        Assert.Equal(2, match.RadarrMovie?.RadarrInstanceId);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SonarrMultiEpisodeHistory_MatchesBoth()
    {
        // Arrange
        using var db = CreateContext();
        var fileName = "Show.S02E17-E18.mkv";

        // 1. Sonarr Setup
        var series = new SonarrSeriesRecord { Id = 1, SonarrSeriesId = 101, SonarrInstanceId = 1, Title = "Show" };
        db.SonarrSeriesRecords.Add(series);

        var ep17 = new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 1017, SonarrSeriesRecordId = 1, SeasonNumber = 2, EpisodeNumber = 17, Title = "Ep 17", Monitored = true };
        var ep18 = new SonarrEpisodeRecord { Id = 2, SonarrEpisodeId = 1018, SonarrSeriesRecordId = 1, SeasonNumber = 2, EpisodeNumber = 18, Title = "Ep 18", Monitored = true };
        var ep19 = new SonarrEpisodeRecord { Id = 3, SonarrEpisodeId = 1019, SonarrSeriesRecordId = 1, SeasonNumber = 2, EpisodeNumber = 19, Title = "Ep 19", Monitored = true };
        var ep20 = new SonarrEpisodeRecord { Id = 4, SonarrEpisodeId = 1020, SonarrSeriesRecordId = 1, SeasonNumber = 2, EpisodeNumber = 20, Title = "Ep 20", Monitored = false };
        db.SonarrEpisodeRecords.AddRange(ep17, ep18, ep19, ep20);

        // History links BOTH episodes to the same file
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrHistoryId = 1,
            SonarrInstanceId = 1,
            EpisodeId = 1017,
            EventType = "downloadFolderImported",
            ImportedPath = fileName,
            SourcePath = fileName,
            SonarrEpisodeRecordId = 1
        });
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrHistoryId = 2,
            SonarrInstanceId = 1,
            EpisodeId = 1018,
            EventType = "downloadFolderImported",
            ImportedPath = fileName,
            SourcePath = fileName,
            SonarrEpisodeRecordId = 2
        });

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var match = Assert.Single(results, r => r.FileName == fileName);
        Assert.Equal(1017, match.SonarrEpisode?.SonarrEpisodeId);
        Assert.Equal(1018, match.SonarrEpisode2?.SonarrEpisodeId);
        Assert.Equal(MatchStatus.SonarrOnly, match.Status);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SonarrMultiEpisodeFilename_AutomaticallyMatchesSecond()
    {
        // Arrange
        using var db = CreateContext();
        var fileName = "Show.S02E19-E20.mkv";

        // 1. Sonarr Setup
        var series = new SonarrSeriesRecord { Id = 1, SonarrSeriesId = 101, SonarrInstanceId = 1, Title = "Show" };
        db.SonarrSeriesRecords.Add(series);

        var ep19 = new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 1019, SonarrSeriesRecordId = 1, SeasonNumber = 2, EpisodeNumber = 19, Title = "Ep 19", Monitored = true };
        var ep20 = new SonarrEpisodeRecord { Id = 2, SonarrEpisodeId = 1020, SonarrSeriesRecordId = 1, SeasonNumber = 2, EpisodeNumber = 20, Title = "Ep 20", Monitored = true };
        var ep21 = new SonarrEpisodeRecord { Id = 3, SonarrEpisodeId = 1021, SonarrSeriesRecordId = 1, SeasonNumber = 2, EpisodeNumber = 21, Title = "Ep 21", Monitored = true };
        var ep22 = new SonarrEpisodeRecord { Id = 4, SonarrEpisodeId = 1022, SonarrSeriesRecordId = 1, SeasonNumber = 2, EpisodeNumber = 22, Title = "Ep 22", Monitored = false };
        db.SonarrEpisodeRecords.AddRange(ep19, ep20, ep21, ep22);

        // History ONLY links the first episode
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrHistoryId = 1,
            SonarrInstanceId = 1,
            EpisodeId = 1019,
            EventType = "downloadFolderImported",
            ImportedPath = fileName,
            SourcePath = fileName,
            SonarrEpisodeRecordId = 1
        });

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var match = Assert.Single(results, r => r.FileName == fileName);
        Assert.Equal(1019, match.SonarrEpisode?.SonarrEpisodeId);
        Assert.NotNull(match.SonarrEpisode2);
        Assert.Equal(1020, match.SonarrEpisode2?.SonarrEpisodeId);
        Assert.Equal(MatchStatus.SonarrOnly, match.Status);
    }


    [Fact]
    public async Task GetMatchedMediaAsync_ManualMatch_SonarrInstanceSpecific_Works()
    {
        // Arrange: Two instances of Sonarr, both have Series 1. Manual match specifies Instance 2.
        using var db = CreateContext();
        var fileName = "Show.S01E01.mkv";

        // Series 1 in Instance 1

        var series1Inst1 = new SonarrSeriesRecord { Id = 1, SonarrSeriesId = 1, Title = "Show (Inst 1)", SonarrInstanceId = 1, Monitored = true, Path = "/data/show1" };
        db.SonarrSeriesRecords.Add(series1Inst1);
        var ep1Inst1 = new SonarrEpisodeRecord { SonarrEpisodeId = 1, SeriesId = 1, Title = "Ep 1", SonarrSeriesRecordId = 1 };
        db.SonarrEpisodeRecords.Add(ep1Inst1);
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { EpisodeRecord = ep1Inst1, EpisodeId = 1, SonarrInstanceId = 1, EventType = "downloadFolderImported", ImportedPath = fileName, SourcePath = fileName, Date = DateTime.UtcNow });

        // Series 1 in Instance 2
        db.SonarrInstances.Add(new SonarrInstance { Id = 2, Name = "Sonarr 2" });
        var series1Inst2 = new SonarrSeriesRecord { Id = 2, SonarrSeriesId = 1, Title = "Show (Inst 2)", SonarrInstanceId = 2, Monitored = true, Path = "/data/show2" };
        db.SonarrSeriesRecords.Add(series1Inst2);
        var ep1Inst2 = new SonarrEpisodeRecord { SonarrEpisodeId = 1, SeriesId = 1, Title = "Ep 1", SonarrSeriesRecordId = 2 };
        db.SonarrEpisodeRecords.Add(ep1Inst2);

        await db.SaveChangesAsync();

        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch> {
                new ManualMatch { FileName = fileName, SonarrSeriesId = 1, SonarrEpisodeId = 1, SonarrInstanceId = 2 }
            });

        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var match = Assert.Single(results, r => r.FileName == fileName);
        Assert.Equal("Show (Inst 2)", match.SonarrSeries?.Title);
        Assert.Equal(2, match.SonarrSeries?.SonarrInstanceId);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_ManualMatch_MultiEpisode_Works()
    {
        // Arrange
        using var db = CreateContext();
        var fileName = "Show.S01E01-E02.mkv";

        var series = new SonarrSeriesRecord { Id = 1, SonarrSeriesId = 1, Title = "Show", SonarrInstanceId = 1, Monitored = true };
        db.SonarrSeriesRecords.Add(series);
        var ep1 = new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 1, SeriesId = 1, Title = "Ep 1", SonarrSeriesRecordId = 1, SeasonNumber = 1, EpisodeNumber = 1, Monitored = true };
        var ep2 = new SonarrEpisodeRecord { Id = 2, SonarrEpisodeId = 2, SeriesId = 1, Title = "Ep 2", SonarrSeriesRecordId = 1, SeasonNumber = 1, EpisodeNumber = 2, Monitored = true };
        var ep3 = new SonarrEpisodeRecord { Id = 3, SonarrEpisodeId = 3, SeriesId = 1, Title = "Ep 3", SonarrSeriesRecordId = 1, SeasonNumber = 1, EpisodeNumber = 3, Monitored = true };
        db.SonarrEpisodeRecords.AddRange(ep1, ep2, ep3);

        // Add Plex record to prevent the season from being 100% SonarrOnly (which would trigger grouping)
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { Title = "Ep 1", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = fileName } } });

        await db.SaveChangesAsync();

        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch> {
                new ManualMatch { FileName = fileName, SonarrSeriesId = 1, SonarrEpisodeId = 1, SonarrEpisodeId2 = 2, SonarrInstanceId = 1 }
            });

        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert: Should be grouped because E1, E2 are matched and E3 is also present (as SonarrOnly)
        // making the season "Complete" for the purpose of grouping (all SonarrOnly or all Matched)
        // Wait, if E1/E2 are PlexAndSonarr and E3 is SonarrOnly, it's MIXED and NOT grouped.
        // Let's just find the entry regardless of grouping for this test.
        var match = results.FirstOrDefault(r => r.FileName == fileName)
                    ?? results.FirstOrDefault(r => r.IsSeasonGroup && r.GroupedEntries.Any(ge => ge.FileName == fileName))?.GroupedEntries.First(ge => ge.FileName == fileName);

        Assert.NotNull(match);
        Assert.Equal(1, match.SonarrEpisode?.EpisodeNumber);
        Assert.Equal(2, match.SonarrEpisode2?.EpisodeNumber);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_ManualMatch_FullSeasonMultiEpisode_GroupsCorrectly()
    {
        // Arrange: A season with 2 episodes, matched by 1 file via manual multi-episode match.
        using var db = CreateContext();
        var fileName = "Show.S01E01-E02.mkv";

        var series = new SonarrSeriesRecord { Id = 1, SonarrSeriesId = 1, Title = "Show", SonarrInstanceId = 1, Monitored = true };
        db.SonarrSeriesRecords.Add(series);
        var ep1 = new SonarrEpisodeRecord { SonarrEpisodeId = 1, SeriesId = 1, Title = "Ep 1", SonarrSeriesRecordId = 1, SeasonNumber = 1, EpisodeNumber = 1 };
        var ep2 = new SonarrEpisodeRecord { SonarrEpisodeId = 2, SeriesId = 1, Title = "Ep 2", SonarrSeriesRecordId = 1, SeasonNumber = 1, EpisodeNumber = 2 };
        db.SonarrEpisodeRecords.AddRange(ep1, ep2);

        // Plex records for both to satisfy AllThreeSonarr/PlexAndSonarr condition
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { PlexKey = "p1", Title = "Ep 1", SeasonNumber = 1, EpisodeNumber = 1, ShowPlexKey = "s1", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = fileName } } });
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { PlexKey = "p2", Title = "Ep 2", SeasonNumber = 1, EpisodeNumber = 2, ShowPlexKey = "s1", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = fileName } } });

        await db.SaveChangesAsync();

        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch> {
                new ManualMatch { FileName = fileName, SonarrSeriesId = 1, SonarrEpisodeId = 1, SonarrEpisodeId2 = 2, SonarrInstanceId = 1, PlexKey = "p1" }
            });

        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        // Expecting one entry for the season, because it covers all episodes (1 and 2)
        var match = Assert.Single(results);
        Assert.True(match.IsSeasonGroup);
        Assert.Equal(2, match.EpisodeCount);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_ManualMatch_QbitBridged_Works()
    {
        // Arrange: A torrent file with a different name than the imported name, 
        // linked via manual match and requiring bridging to show up.
        using var db = CreateContext();
        var importedName = "Show.S01E01.mkv";
        var torrentFileName = "Torrent.Release.S01E01.mkv";
        var torrentHash = "hash123";

        var series = new SonarrSeriesRecord { Id = 1, SonarrSeriesId = 1, Title = "Show", SonarrInstanceId = 1, Monitored = true };
        db.SonarrSeriesRecords.Add(series);
        var ep1 = new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 1, SeriesId = 1, Title = "Ep 1", SonarrSeriesRecordId = 1, SeasonNumber = 1, EpisodeNumber = 1 };
        db.SonarrEpisodeRecords.Add(ep1);

        // Add history to create the bridge: torrentFileName -> importedName
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            SonarrEpisodeRecordId = 1,
            EventType = "downloadFolderImported",
            SourcePath = torrentFileName,
            ImportedPath = importedName,
            Date = DateTime.UtcNow
        });

        // Add Torrent and File
        db.TorrentRecords.Add(new TorrentRecord { Hash = torrentHash, Name = "Torrent", QbittorrentInstanceId = 1 });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = torrentHash, Name = torrentFileName, Size = 100 });

        await db.SaveChangesAsync();

        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch> {
                new ManualMatch { FileName = importedName, TorrentHash = torrentHash, SonarrSeriesId = 1, SonarrEpisodeId = 1, SonarrInstanceId = 1 }
            });

        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var match = Assert.Single(results, r => r.FileName == importedName);
        Assert.NotNull(match.Torrent);
        Assert.NotNull(match.TorrentFile);
        Assert.Equal(torrentFileName, match.TorrentFile.Name);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_EpisodeThatIsNotOutYet_IsLeftOutOfTheSeason()
    {
        // Arrange: a season with 2 monitored episodes, and only the first has a file.
        using var db = CreateContext();
        var seriesId = 1;
        var seasonNum = 1;

        db.SonarrSeriesRecords.Add(new SonarrSeriesRecord { Id = seriesId, SonarrSeriesId = 1, SonarrInstanceId = 1, Title = "Show" });

        // Add 2 episodes
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 101, SonarrSeriesRecordId = seriesId, SeasonNumber = seasonNum, EpisodeNumber = 1, Title = "E1", Monitored = true });
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 2, SonarrEpisodeId = 102, SonarrSeriesRecordId = seriesId, SeasonNumber = seasonNum, EpisodeNumber = 2, Title = "E2", Monitored = true });

        // Ep 1 is matched in Plex
        var file1 = "Show.S01E01.mkv";
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, SonarrEpisodeRecordId = 1, EventType = "downloadFolderImported", ImportedPath = file1, SourcePath = file1, Date = DateTime.UtcNow });
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { Title = "E1", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file1 } } });

        // Ep 2 is Sonarr Only (no history, no file)

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var season = Assert.Single(results);
        Assert.True(season.IsSeasonGroup);
        Assert.Equal(("1 of 2", MatchStatus.PlexAndSonarr), (season.EpisodeCountText, season.Status));
        Assert.Equal(1, Assert.Single(season.GroupedEntries).SonarrEpisode?.EpisodeNumber);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SeasonMissingOneFile_IsOneRow()
    {
        using var db = CreateContext();
        db.SonarrSeriesRecords.Add(new SonarrSeriesRecord { Id = 1, SonarrSeriesId = 1, SonarrInstanceId = 1, Title = "Show" });
        for (int i = 1; i <= 3; i++)
        {
            db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = i, SonarrEpisodeId = 100 + i, SonarrSeriesRecordId = 1, SeasonNumber = 1, EpisodeNumber = i, Title = $"E{i}" });
            if (i == 3) continue; // No file, and not monitored
            var file = $"Show.S01E0{i}.mkv";
            db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, SonarrEpisodeRecordId = i, EventType = "downloadFolderImported", ImportedPath = file, SourcePath = file, Date = DateTime.UtcNow });
            db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { PlexKey = $"p{i}", Title = $"E{i}", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file, Size = 10 } } });
        }
        await db.SaveChangesAsync();

        var season = Assert.Single(await CreateService().GetMatchedMediaAsync());

        Assert.True(season.IsSeasonGroup);
        Assert.True(season.IncompleteSeason);
        Assert.Equal("2 of 3", season.EpisodeCountText);
        Assert.Equal(20, season.TotalSize);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_UnmatchedSeries_NoDuplication()
    {
        // Arrange: A series with 2 monitored episodes, NO files, NO matches.
        // We should expect:
        // 1. One grouped entry for the season (if we implement SonarrOnly grouping) 
        // 2. OR just the episode entries (if we don't).
        // BUT we should NEVER have the series-level row AND the episode-level rows.
        using var db = CreateContext();
        var seriesId = 1;

        db.SonarrSeriesRecords.Add(new SonarrSeriesRecord { Id = seriesId, SonarrSeriesId = 1, SonarrInstanceId = 1, Title = "Show", Monitored = true });

        // Add 2 episodes, both monitored
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 101, SonarrSeriesRecordId = seriesId, SeasonNumber = 1, EpisodeNumber = 1, Title = "E1", Monitored = true });
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 2, SonarrEpisodeId = 102, SonarrSeriesRecordId = seriesId, SeasonNumber = 1, EpisodeNumber = 2, Title = "E2", Monitored = true });

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        // Should have exactly 1 row: the grouped season (because both episodes are matched and complete the season as SonarrOnly)
        Assert.Single(results);
        var match = results.First();
        Assert.True(match.IsSeasonGroup);
        Assert.Equal(MatchStatus.SonarrOnly, match.Status);
        Assert.Equal(2, match.EpisodeCount);

        // Ensure no "Series Only" row if episodes are present
        Assert.DoesNotContain(results, r => r.SonarrSeries != null && r.SonarrEpisode == null && !r.IsSeasonGroup);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_ManualMatch_Orphan_DoesNotCreateRow()
    {
        // Arrange: A manual match exists for a filename that is NOT in any provider
        using var db = CreateContext();
        var fileName = "Orphan.mkv";

        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch> {
                new ManualMatch { FileName = fileName, SonarrSeriesId = 1, SonarrEpisodeId = 1, SonarrInstanceId = 1 }
            });

        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert: results should NOT contain a row for the orphan file
        Assert.DoesNotContain(results, r => r.FileName == fileName);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_IncompleteSeason_PopulatesSeasonNumber()
    {
        // Arrange
        using var db = CreateContext();
        var seriesId = 1;
        var seasonNum = 5;

        // 1. Sonarr Setup: A series with 2 episodes in Season 5
        db.SonarrSeriesRecords.Add(new SonarrSeriesRecord { Id = seriesId, SonarrSeriesId = 1, SonarrInstanceId = 1, Title = "Repro Show" });
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 101, SonarrSeriesRecordId = seriesId, SeasonNumber = seasonNum, EpisodeNumber = 1, Title = "E1", Monitored = true });
        db.SonarrEpisodeRecords.Add(new SonarrEpisodeRecord { Id = 2, SonarrEpisodeId = 102, SonarrSeriesRecordId = seriesId, SeasonNumber = seasonNum, EpisodeNumber = 2, Title = "E2", Monitored = true });

        // Only Episode 1 is matched in Plex
        var file1 = "Repro.Show.S05E01.mkv";
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord { SonarrInstanceId = 1, EpisodeId = 101, EventType = "downloadFolderImported", ImportedPath = file1, SourcePath = file1, SonarrEpisodeRecordId = 1 });
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord { Title = "E1", SeasonNumber = seasonNum, ShowPlexKey = "key1", MediaFiles = new List<PlexEpisodeFileRecord> { new() { FilePath = file1 } } });

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMediaAsync();

        // Assert
        var season = Assert.Single(results);
        Assert.Equal(seasonNum, season.SeasonNumber);
        var matchedEntry = Assert.Single(season.GroupedEntries);
        Assert.Equal(file1, matchedEntry.FileName);
        Assert.Equal(MatchStatus.PlexAndSonarr, matchedEntry.Status);

        // This is the core of the issue: SeasonNumber should be set!
        Assert.Equal(seasonNum, matchedEntry.SeasonNumber);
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
