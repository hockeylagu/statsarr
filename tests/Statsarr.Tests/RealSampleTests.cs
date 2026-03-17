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

namespace Statsarr.Tests;

public class RealSampleTests
{
    private readonly Mock<IPlexClient> _plexClient = new();
    private readonly Mock<ILogger<PlexService>> _plexLogger = new();
    private readonly Mock<IQbittorrentClient> _qbitClient = new();
    private readonly Mock<ILogger<QbittorrentService>> _qbitLogger = new();
    private readonly Mock<IRadarrClient> _radarrClient = new();
    private readonly Mock<ILogger<RadarrService>> _radarrLogger = new();
    private readonly Mock<ISonarrClient> _sonarrClient = new();
    private readonly Mock<ILogger<SonarrService>> _sonarrLogger = new();
    private readonly Mock<ILogger<MediaMatchingService>> _matchingLogger = new();


    private (MediaMatchingService Service, AppDbContext Db) CreateService()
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
        var sonarrService = new SonarrService(_sonarrClient.Object, dbFactory.Object, _sonarrLogger.Object);

        return (new MediaMatchingService(plexService, qbitService, radarrService, sonarrService, _matchingLogger.Object), db);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_ZootopiaSample_MatchesCorrectly()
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
            RadarrMovieRecord = radarrMovie,
            MovieId = 279,
            EventType = "downloadFolderImported",
            SourcePath = "/data/torrents/Zootopia.2016.BluRay.1080p.DD.5.1.x264-BHDStudio.mp4",
            ImportedPath = "/data/movies/Zootopia (2016) {imdb-tt2948356}/Zootopia.2016.BluRay.1080p.DD.5.1.x264-BHDStudio.mp4",
            RadarrInstanceId = 1,
            Date = DateTime.Now
        });

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = result.FirstOrDefault(r => r.FileName.Contains("Zootopia", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(match);
        Assert.Equal(MatchStatus.AllThreeRadarr, match.Status);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_AlvinBridgeSample_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        // This sample shows a real path from the database
        string sourcePath = "/data/torrents_2/misc/Alvin et les Chipmunks Quadrologie [1080] MULTi VF2 BluRay x264-PopHD/Alvin et les Chipmunks 4 (2015) [1080p] MULTi BluRay x264-PopHD.mkv";
        string importedPath = "/data/media/movies-french/Alvin and the Chipmunks The Road Chip (2015) {imdb-tt2974918}/Alvin et les Chipmunks 4 (2015) [1080p] MULTi BluRay x264-PopHD.mkv";

        var radarrMovie = new RadarrMovieRecord
        {
            RadarrMovieId = 275,
            Title = "Alvin and the Chipmunks: The Road Chip",
            Year = 2015,
            RadarrInstanceId = 3
        };
        db.RadarrMovieRecords.Add(radarrMovie);

        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord
        {
            RadarrMovieRecord = radarrMovie,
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
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = Assert.Single(result);
        Assert.Equal(MatchStatus.AllThreeRadarr, match.Status);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SonarrSample_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        string fileName = "The.Mandalorian.S03E01.1080p.mkv";
        string sourcePath = $"/data/torrents/{fileName}";
        string importedPath = $"/data/media/tv/The Mandalorian/Season 03/{fileName}";

        var series = new SonarrSeriesRecord { Id = 1, SonarrSeriesId = 1, SonarrInstanceId = 1, Title = "The Mandalorian" };
        db.SonarrSeriesRecords.Add(series);
        var episode = new SonarrEpisodeRecord { Id = 1, SonarrEpisodeId = 101, SonarrSeriesRecordId = 1, Title = "Chapter 17", SeasonNumber = 3, EpisodeNumber = 1 };
        db.SonarrEpisodeRecords.Add(episode);

        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 101,
            EventType = "downloadFolderImported",
            SourcePath = sourcePath,
            ImportedPath = importedPath,
            Date = DateTime.Now,
            EpisodeRecord = episode
        });

        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord
        {
            Title = "Chapter 17",
            MediaFiles = new List<PlexEpisodeFileRecord>
            {
                new PlexEpisodeFileRecord { FilePath = importedPath }
            }
        });

        db.TorrentRecords.Add(new TorrentRecord { Hash = "mando_hash", Name = fileName, ContentPath = sourcePath });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "mando_hash", Name = fileName });

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = result.FirstOrDefault(r => r.FileName == fileName);
        Assert.NotNull(match);
        Assert.Equal(MatchStatus.AllThreeSonarr, match.Status);
        Assert.NotNull(match.PlexEpisode);
        Assert.NotNull(match.SonarrEpisode);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_PlexAndRadarr_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        string filePath = "/data/movies/Interstellar (2014)/Interstellar.2014.1080p.BluRay.x264.mkv";

        var radarrMovie = new RadarrMovieRecord
        {
            RadarrMovieId = 101,
            Title = "Interstellar",
            Year = 2014,
            RadarrInstanceId = 1
        };
        db.RadarrMovieRecords.Add(radarrMovie);

        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            Title = "Interstellar",
            MediaFiles = new List<PlexMovieFileRecord>
            {
                new PlexMovieFileRecord { FilePath = filePath }
            }
        });

        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord
        {
            RadarrMovieRecord = radarrMovie,
            MovieId = 101,
            EventType = "downloadFolderImported",
            ImportedPath = filePath,
            RadarrInstanceId = 1,
            Date = DateTime.Now
        });

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = Assert.Single(result);
        Assert.Equal(MatchStatus.PlexAndRadarr, match.Status);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_PlexAndQbit_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        string fileName = "The.Matrix.1999.1080p.BrRip.x264.mkv";
        string filePath = $"/data/movies/The Matrix (1999)/{fileName}";

        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            Title = "The Matrix",
            MediaFiles = new List<PlexMovieFileRecord>
            {
                new PlexMovieFileRecord { FilePath = filePath }
            }
        });

        db.TorrentRecords.Add(new TorrentRecord
        {
            Hash = "matrix_hash",
            Name = fileName,
            ContentPath = $"/data/torrents/{fileName}"
        });
        db.TorrentFileRecords.Add(new TorrentFileRecord
        {
            TorrentHash = "matrix_hash",
            Name = fileName
        });

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = Assert.Single(result);
        Assert.Equal(MatchStatus.PlexAndQbit, match.Status);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_RadarrAndQbit_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        string sourceFileName = "Spider-Man.No.Way.Home.2021.1080p.BluRay.x264.mkv";
        string importedFileName = "Spider-Man No Way Home (2021) [1080p].mkv";
        string sourcePath = $"/data/torrents/{sourceFileName}";
        string importedPath = $"/data/movies/Spider-Man No Way Home (2021)/{importedFileName}";

        var radarrMovie = new RadarrMovieRecord
        {
            RadarrMovieId = 202,
            Title = "Spider-Man: No Way Home",
            Year = 2021,
            RadarrInstanceId = 1
        };
        db.RadarrMovieRecords.Add(radarrMovie);

        db.TorrentRecords.Add(new TorrentRecord
        {
            Hash = "spidey_hash",
            Name = sourceFileName,
            ContentPath = sourcePath
        });
        db.TorrentFileRecords.Add(new TorrentFileRecord
        {
            TorrentHash = "spidey_hash",
            Name = sourceFileName
        });

        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord
        {
            RadarrMovieRecord = radarrMovie,
            MovieId = 202,
            EventType = "downloadFolderImported",
            SourcePath = sourcePath,
            ImportedPath = importedPath,
            RadarrInstanceId = 1,
            Date = DateTime.Now
        });

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = Assert.Single(result);
        Assert.Equal(MatchStatus.RadarrAndQbit, match.Status);
        Assert.Equal(importedFileName, match.FileName);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_RadarrOnly_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        var radarrMovie = new RadarrMovieRecord
        {
            RadarrMovieId = 303,
            Title = "Oppenheimer",
            Year = 2023,
            Path = "/data/movies/Oppenheimer (2023)",
            RadarrInstanceId = 1
        };
        db.RadarrMovieRecords.Add(radarrMovie);

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = Assert.Single(result);
        Assert.Equal(MatchStatus.RadarrOnly, match.Status);
        Assert.Equal("Oppenheimer (2023)", match.FileName);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_QbitOnly_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        db.TorrentRecords.Add(new TorrentRecord
        {
            Hash = "random_hash",
            Name = "Random.Movie.2024.1080p.mkv",
            ContentPath = "/data/torrents/Random.Movie.2024.1080p.mkv"
        });
        db.TorrentFileRecords.Add(new TorrentFileRecord
        {
            TorrentHash = "random_hash",
            Name = "Random.Movie.2024.1080p.mkv"
        });

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = Assert.Single(result);
        Assert.Equal(MatchStatus.QbitOnly, match.Status);
    }
    [Fact]
    public async Task GetMatchedMediaAsync_PlexOnly_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            Title = "Citizen Kane",
            MediaFiles = new List<PlexMovieFileRecord>
            {
                new PlexMovieFileRecord { FilePath = "/data/movies/Citizen Kane (1941)/Citizen.Kane.1941.mkv" }
            }
        });

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = Assert.Single(result);
        Assert.Equal(MatchStatus.PlexOnly, match.Status);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_PlexAndSonarr_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        string fileName = "Breaking.Bad.S01E01.1080p.mkv";
        string filePath = $"/data/tv/Breaking Bad/Season 01/{fileName}";

        var series = new SonarrSeriesRecord { Id = 2, SonarrSeriesId = 2, SonarrInstanceId = 1, Title = "Breaking Bad" };
        db.SonarrSeriesRecords.Add(series);
        var episode = new SonarrEpisodeRecord { Id = 2, SonarrEpisodeId = 201, SonarrSeriesRecordId = 2, Title = "Pilot", SeasonNumber = 1, EpisodeNumber = 1 };
        db.SonarrEpisodeRecords.Add(episode);

        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord
        {
            Title = "Pilot",
            MediaFiles = new List<PlexEpisodeFileRecord>
            {
                new PlexEpisodeFileRecord { FilePath = filePath }
            }
        });

        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 201,
            EventType = "downloadFolderImported",
            ImportedPath = filePath,
            Date = DateTime.Now,
            EpisodeRecord = episode
        });

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = Assert.Single(result);
        Assert.Equal(MatchStatus.PlexAndSonarr, match.Status);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SonarrAndQbit_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        string sourceFileName = "Succession.S04E10.1080p.mkv";
        string importedFileName = "Succession - S04E10 - With Open Eyes.mkv";
        string sourcePath = $"/data/torrents/{sourceFileName}";
        string importedPath = $"/data/tv/Succession/Season 04/{importedFileName}";

        var series = new SonarrSeriesRecord { Id = 3, SonarrSeriesId = 3, SonarrInstanceId = 1, Title = "Succession" };
        db.SonarrSeriesRecords.Add(series);
        var episode = new SonarrEpisodeRecord { Id = 3, SonarrEpisodeId = 310, SonarrSeriesRecordId = 3, Title = "With Open Eyes", SeasonNumber = 4, EpisodeNumber = 10 };
        db.SonarrEpisodeRecords.Add(episode);

        db.TorrentRecords.Add(new TorrentRecord
        {
            Hash = "succession_hash",
            Name = sourceFileName,
            ContentPath = sourcePath
        });
        db.TorrentFileRecords.Add(new TorrentFileRecord
        {
            TorrentHash = "succession_hash",
            Name = sourceFileName
        });

        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 310,
            EventType = "downloadFolderImported",
            SourcePath = sourcePath,
            ImportedPath = importedPath,
            Date = DateTime.Now,
            EpisodeRecord = episode
        });

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = Assert.Single(result);
        Assert.Equal(MatchStatus.SonarrAndQbit, match.Status);
        Assert.Equal(importedFileName, match.FileName);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SonarrOnly_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        var series = new SonarrSeriesRecord { Id = 4, SonarrSeriesId = 4, SonarrInstanceId = 1, Title = "The Bear" };
        db.SonarrSeriesRecords.Add(series);

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = Assert.Single(result);
        Assert.Equal(MatchStatus.SonarrOnly, match.Status);
        Assert.Equal("The Bear", match.FileName);
    }
}
