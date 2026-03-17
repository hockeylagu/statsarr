using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Clients;
using Xunit;

namespace Statsarr.Tests;

public class MovieMatchingServiceTests
{
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly Mock<ILogger<PlexService>> _plexLogger = new();
    private readonly Mock<ILogger<QbittorrentService>> _qbitLogger = new();
    private readonly Mock<ILogger<RadarrService>> _radarrLogger = new();
    private readonly Mock<ILogger<MovieMatchingService>> _matchingLogger = new();
    private readonly Mock<IPlexClient> _plexClient = new();
    private readonly Mock<IQbittorrentClient> _qbitClient = new();
    private readonly Mock<IRadarrClient> _radarrClient = new();

    public MovieMatchingServiceTests()
    {
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
    }

    private AppDbContext CreateContext() => new AppDbContext(_options);

    [Fact]
    public async Task GetMatchedMoviesAsync_AllThreeMatch_ReturnsAllThree()
    {
        // Arrange
        using var db = CreateContext();
        var fileName = "Movie.2024.1080p.mkv";
        
        // 1. Radarr
        var instance = new RadarrInstance { Id = 1, Name = "Radarr" };
        db.RadarrInstances.Add(instance);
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
        var results = await service.GetMatchedMoviesAsync();

        // Assert
        var match = Assert.Single(results);
        Assert.Equal(fileName, match.FileName);
        Assert.Equal(MatchStatus.AllThree, match.Status);
        Assert.NotNull(match.PlexMovie);
        Assert.NotNull(match.RadarrMovie);
        Assert.NotNull(match.Torrent);
    }

    [Fact]
    public async Task GetMatchedMoviesAsync_PathMapping_MatchesCorrectly()
    {
        // Arrange
        using var db = CreateContext();
        var fileName = "mapped.mkv";
        var remotePath = "/remote/downloads/mapped.mkv";
        var localPath = "C:\\downloads\\mapped.mkv";

        // Radarr instance with path mapping
        var instance = new RadarrInstance { Id = 1, Name = "Radarr", RemotePath = "/remote/downloads", LocalPath = "C:\\downloads" };
        db.RadarrInstances.Add(instance);
        var radarrMovie = new RadarrMovieRecord { RadarrMovieId = 1, RadarrInstanceId = 1, Title = "Mapped Movie" };
        db.RadarrMovieRecords.Add(radarrMovie);
        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord 
        { 
            RadarrMovieRecord = radarrMovie,
            RadarrInstanceId = 1, 
            MovieId = 1, 
            EventType = "downloadFolderImported", 
            ImportedPath = $"/movies/Mapped/{fileName}",
            SourcePath = remotePath, // History has remote path
            Date = DateTime.UtcNow
        });

        // Plex has the file
        db.PlexMovieRecords.Add(new PlexMovieRecord 
        { 
            PlexKey = "plex1", 
            MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = localPath } } 
        });

        // qBit has the file at remote path
        db.TorrentRecords.Add(new TorrentRecord { Hash = "qbit1", QbittorrentInstanceId = 1 });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "qbit1", Name = remotePath });

        await db.SaveChangesAsync();

        var service = CreateService();

        // Act
        var results = await service.GetMatchedMoviesAsync();

        // Assert
        var match = Assert.Single(results);
        Assert.Equal(fileName, match.FileName);
        // Note: MovieMatchingService currently uses Path.GetFileName which handles both / and \
        // The matching logic relies on RadarrService's GetMovieFileLookupAsync which applies path mapping to the SourcePath
        Assert.NotNull(match.PlexMovie);
        Assert.NotNull(match.RadarrMovie);
    }

    private MovieMatchingService CreateService()
    {
        var dbFactory = new Mock<IDbContextFactory<AppDbContext>>();
        dbFactory.Setup(f => f.CreateDbContext()).Returns(() => CreateContext());

        var plexService = new PlexService(_plexClient.Object, dbFactory.Object, _plexLogger.Object);
        var qbitService = new QbittorrentService(_qbitClient.Object, dbFactory.Object, _qbitLogger.Object);
        var radarrService = new RadarrService(_radarrClient.Object, dbFactory.Object, _radarrLogger.Object);

        return new MovieMatchingService(plexService, qbitService, radarrService, _matchingLogger.Object);
    }

    [Theory]
    [InlineData(true, true, false, MatchStatus.PlexAndRadarr)]
    [InlineData(true, false, true, MatchStatus.PlexAndQbit)]
    [InlineData(false, true, true, MatchStatus.RadarrAndQbit)]
    [InlineData(true, false, false, MatchStatus.PlexOnly)]
    [InlineData(false, true, false, MatchStatus.RadarrOnly)]
    [InlineData(false, false, true, MatchStatus.QbitOnly)]
    public async Task GetMatchedMoviesAsync_MatchStatuses_ReturnsCorrectStatus(bool inPlex, bool inRadarr, bool inQbit, MatchStatus expectedStatus)
    {
        // Arrange
        using var db = CreateContext();
        var fileName = "StatusTest.mkv";

        if (inRadarr)
        {
            db.RadarrInstances.Add(new RadarrInstance { Id = 1, Name = "R" });
            var radarrMovie = new RadarrMovieRecord { RadarrMovieId = 1, RadarrInstanceId = 1 };
            db.RadarrMovieRecords.Add(radarrMovie);
            db.RadarrHistoryRecords.Add(new RadarrHistoryRecord 
            { 
                RadarrMovieRecord = radarrMovie,
                RadarrInstanceId = 1, 
                MovieId = 1, 
                EventType = "downloadFolderImported", 
                ImportedPath = fileName,
                SourcePath = fileName,
                Date = DateTime.UtcNow
            });
        }

        if (inPlex)
        {
            db.PlexMovieRecords.Add(new PlexMovieRecord 
            { 
                PlexKey = "p", 
                MediaFiles = new List<PlexMovieFileRecord> { new() { FilePath = fileName } } 
            });
        }

        if (inQbit)
        {
            db.TorrentRecords.Add(new TorrentRecord { Hash = "q", QbittorrentInstanceId = 1 });
            db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "q", Name = fileName });
        }

        await db.SaveChangesAsync();
        var service = CreateService();

        // Act
        var results = await service.GetMatchedMoviesAsync();

        // Assert
        var match = Assert.Single(results);
        Assert.Equal(expectedStatus, match.Status);
    }
}
