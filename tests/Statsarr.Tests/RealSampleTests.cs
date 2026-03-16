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
using Xunit;

namespace Statsarr.Tests;

public class RealSampleTests
{
    private readonly Mock<IPlexClient> _plexClient = new();
    private readonly Mock<ILogger<PlexService>> _plexLogger = new();
    private readonly Mock<IQbittorrentClient> _qbitClient = new();
    private readonly Mock<ILogger<QbittorrentService>> _qbitLogger = new();
    private readonly Mock<IRadarrClient> _radarrClient = new();
    private readonly Mock<ILogger<RadarrService>> _radarrLogger = new();
    private readonly Mock<ILogger<MovieMatchingService>> _matchingLogger = new();


    private (MovieMatchingService Service, AppDbContext Db) CreateService()
    {
        string dbName = Guid.NewGuid().ToString();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options);

        var dbFactory = new Mock<IDbContextFactory<AppDbContext>>();
        dbFactory.Setup(f => f.CreateDbContext()).Returns(() => 
            new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(databaseName: dbName)
                .Options));

        var plexService = new PlexService(_plexClient.Object, dbFactory.Object, _plexLogger.Object);
        var qbitService = new QbittorrentService(_qbitClient.Object, dbFactory.Object, _qbitLogger.Object);
        var radarrService = new RadarrService(_radarrClient.Object, dbFactory.Object, _radarrLogger.Object);

        return (new MovieMatchingService(plexService, qbitService, radarrService, _matchingLogger.Object), db);
    }

    [Fact]
    public async Task GetMatchedMoviesAsync_ZootopiaSample_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        var plexMovie = new PlexMovieRecord
        {
            PlexKey = "13196",
            Title = "Zootopia",
            Year = 2016,
            MediaFiles = new List<PlexMovieFileRecord>
            {
                new PlexMovieFileRecord 
                { 
                    FilePath = "/data/movies/Zootopia (2016) {imdb-tt2948356}/Zootopia.2016.BluRay.1080p.DD.5.1.x264-BHDStudio.mp4",
                    Resolution = "1080p",
                    VideoCodec = "h264",
                    AudioCodec = "ac3",
                    Container = "mp4"
                }
            }
        };
        db.PlexMovieRecords.Add(plexMovie);

        var torrent = new TorrentRecord
        {
            Hash = "zootopia_hash",
            Name = "Zootopia.2016.BluRay.1080p.DD.5.1.x264-BHDStudio.mp4",
            ContentPath = "/data/torrents/Zootopia.2016.BluRay.1080p.DD.5.1.x264-BHDStudio.mp4"
        };
        db.TorrentRecords.Add(torrent);
        db.TorrentFileRecords.Add(new TorrentFileRecord 
        { 
            TorrentHash = "zootopia_hash", 
            Name = "Zootopia.2016.BluRay.1080p.DD.5.1.x264-BHDStudio.mp4" 
        });

        var radarrMovie = new RadarrMovieRecord
        {
            RadarrMovieId = 279,
            Title = "Zootopia",
            Year = 2016,
            Path = "/data/media/movies/Zootopia (2016) {imdb-tt2948356}",
            RadarrInstanceId = 1
        };
        db.RadarrMovieRecords.Add(radarrMovie);

        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord
        {
            MovieId = 279,
            EventType = "downloadFolderImported",
            SourcePath = "/data/torrents/Zootopia.2016.BluRay.1080p.DD.5.1.x264-BHDStudio.mp4",
            ImportedPath = "/data/movies/Zootopia (2016) {imdb-tt2948356}/Zootopia.2016.BluRay.1080p.DD.5.1.x264-BHDStudio.mp4",
            RadarrInstanceId = 1,
            Date = DateTime.Now
        });

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMoviesAsync(CancellationToken.None);

        // Assert
        var match = result.FirstOrDefault(r => r.FileName.Contains("Zootopia", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(match);
        Assert.Equal(MatchStatus.AllThree, match.Status);
    }

    [Fact]
    public async Task GetMatchedMoviesAsync_AlvinBridgeSample_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        // This sample shows a real path from the database
        string sourcePath = "/data/torrents_2/misc/Alvin et les Chipmunks Quadrologie [1080] MULTi VF2 BluRay x264-PopHD/Alvin et les Chipmunks 4 (2015) [1080p] MULTi BluRay x264-PopHD.mkv";
        string importedPath = "/data/media/movies-french/Alvin and the Chipmunks The Road Chip (2015) {imdb-tt2974918}/Alvin et les Chipmunks 4 (2015) [1080p] MULTi BluRay x264-PopHD.mkv";

        db.RadarrMovieRecords.Add(new RadarrMovieRecord
        {
            RadarrMovieId = 275,
            Title = "Alvin and the Chipmunks: The Road Chip",
            Year = 2015,
            RadarrInstanceId = 3
        });

        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord
        {
            MovieId = 275,
            EventType = "downloadFolderImported",
            SourcePath = sourcePath,
            ImportedPath = importedPath,
            RadarrInstanceId = 3,
            Date = DateTime.Now
        });

        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            Title = "Alvin and the Chipmunks: The Road Chip",
            MediaFiles = new List<PlexMovieFileRecord> 
            { 
                new PlexMovieFileRecord { 
                    FilePath = importedPath,
                    Resolution = "1080p",
                    VideoCodec = "h264",
                    AudioCodec = "ac3",
                    Container = "mkv"
                } 
            }
        });

        db.TorrentRecords.Add(new TorrentRecord
        {
            Hash = "alvin_hash",
            ContentPath = sourcePath,
            Name = "Alvin et les Chipmunks 4 (2015) [1080p] MULTi BluRay x264-PopHD.mkv"
        });
        db.TorrentFileRecords.Add(new TorrentFileRecord
        {
            TorrentHash = "alvin_hash",
            Name = "Alvin et les Chipmunks 4 (2015) [1080p] MULTi BluRay x264-PopHD.mkv"
        });

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMoviesAsync(CancellationToken.None);

        // Assert
        var match = Assert.Single(result);
        Assert.Equal(MatchStatus.AllThree, match.Status);
    }
}
