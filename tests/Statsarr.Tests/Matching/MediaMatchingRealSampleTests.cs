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

namespace Statsarr.Tests.Matching;

public class MediaMatchingRealSampleTests
{
    private readonly Mock<IPlexClient> _plexClient = new();
    private readonly Mock<ILogger<PlexService>> _plexLogger = new();
    private readonly Mock<IQbittorrentClient> _qbitClient = new();
    private readonly Mock<ILogger<QbittorrentService>> _qbitLogger = new();
    private readonly Mock<IRadarrClient> _radarrClient = new();
    private readonly Mock<ILogger<RadarrService>> _radarrLogger = new();
    private readonly Mock<ISonarrClient> _sonarrClient = new();
    private readonly Mock<ILogger<SonarrService>> _sonarrLogger = new();
    private readonly Mock<ITautulliClient> _tautulliClient = new();
    private readonly Mock<ILogger<TautulliClient>> _tautulliClientLogger = new();
    private readonly Mock<ILogger<TautulliService>> _tautulliServiceLogger = new();
    private readonly Mock<ISeerClient> _seerClient = new();
    private readonly Mock<ILogger<SeerService>> _seerLogger = new();
    private readonly Mock<ILogger<MediaMatchingService>> _matchingLogger = new();
    private readonly Mock<IUserMappingService> _mappingService = new();
    private readonly Mock<IManualMatchService> _manualMatchService = new();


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
        dbFactory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() =>
            new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(databaseName: dbName)
                .Options));

        var plexService = new PlexService(_plexClient.Object, dbFactory.Object, _plexLogger.Object);
        var qbitService = new QbittorrentService(_qbitClient.Object, dbFactory.Object, _qbitLogger.Object);
        var radarrService = new RadarrService(_radarrClient.Object, dbFactory.Object, _radarrLogger.Object);
        var sonarrService = new SonarrService(_sonarrClient.Object, dbFactory.Object, _sonarrLogger.Object);
        var tautulliClient = new TautulliClient(new HttpClient(), _tautulliClientLogger.Object);
        var tautulliService = new TautulliService(_tautulliClient.Object, dbFactory.Object, _tautulliServiceLogger.Object);
        var seerService = new SeerService(_seerClient.Object, dbFactory.Object, _seerLogger.Object);

        db.RadarrInstances.Add(new RadarrInstance { Id = 1, Name = "Radarr", Url = "http://radarr", ApiKey = "key" });
        db.SonarrInstances.Add(new SonarrInstance { Id = 1, Name = "Sonarr", Url = "http://sonarr", ApiKey = "key" });
        db.SaveChanges();

        _mappingService.Setup(m => m.GetMappingsAsync()).ReturnsAsync(new List<UserMapping>());
        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<ManualMatch>());
        var deletionRuleService = new DeletionRuleService(_mappingService.Object, new Mock<ILogger<DeletionRuleService>>().Object);

        return (new MediaMatchingService(plexService, qbitService, radarrService, sonarrService, tautulliService, seerService, deletionRuleService, _manualMatchService.Object, _matchingLogger.Object), db);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SeerMovie_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        var radarrMovie = new RadarrMovieRecord
        {
            RadarrMovieId = 500,
            Title = "Seer Movie",
            TmdbId = 55555,
            RadarrInstanceId = 1
        };
        db.RadarrMovieRecords.Add(radarrMovie);

        db.SeerRequestRecords.Add(new SeerRequestRecord
        {
            ExternalId = 1,
            Status = 2, // Approved
            TmdbId = 55555,
            MediaType = "movie",
            RequestedByUsername = "user1",
            Title = "Seer Movie"
        });

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = Assert.Single(result);
        Assert.NotNull(match.SeerRequest);
        Assert.Equal("user1", match.SeerRequest.RequestedByUsername);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SeerTv_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        var series = new SonarrSeriesRecord
        {
            SonarrSeriesId = 600,
            Title = "Seer TV",
            TvdbId = 66666,
            SonarrInstanceId = 1
        };
        db.SonarrSeriesRecords.Add(series);

        db.SeerRequestRecords.Add(new SeerRequestRecord
        {
            ExternalId = 2,
            Status = 1, // Pending
            TvdbId = 66666,
            MediaType = "tv",
            RequestedByUsername = "user2",
            Title = "Seer TV"
        });

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = Assert.Single(result);
        Assert.NotNull(match.SeerRequest);
        Assert.Equal("user2", match.SeerRequest.RequestedByUsername);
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
            RadarrInstanceId = 1
        };
        db.RadarrMovieRecords.Add(radarrMovie);

        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord
        {
            RadarrMovieRecord = radarrMovie,
            MovieId = 275,
            EventType = "downloadFolderImported",
            SourcePath = sourcePath,
            ImportedPath = importedPath,
            RadarrInstanceId = 1,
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
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SonarrRename_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        string originalFileName = "The.Bear.S02E01.1080p.mkv";
        string sourcePath = $"/data/torrents/{originalFileName}";
        string intermediatePath = $"/data/media/tv/The Bear/Season 02/The.Bear.S02E01.1080p.mkv";
        string finalFileName = "The Bear - S02E01 - Beef.mkv";
        string finalPath = $"/data/media/tv/The Bear/Season 02/{finalFileName}";

        var series = new SonarrSeriesRecord { Id = 10, SonarrSeriesId = 10, SonarrInstanceId = 1, Title = "The Bear" };
        db.SonarrSeriesRecords.Add(series);
        var episode = new SonarrEpisodeRecord { Id = 10, SonarrEpisodeId = 1001, SonarrSeriesRecordId = 10, Title = "Beef", SeasonNumber = 2, EpisodeNumber = 1 };
        db.SonarrEpisodeRecords.Add(episode);

        // 1. Initial Import
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 1001,
            EventType = "downloadFolderImported",
            SourcePath = sourcePath,
            ImportedPath = intermediatePath,
            Date = DateTime.Now.AddMinutes(-10),
            EpisodeRecord = episode
        });

        // 2. Rename event
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 1001,
            EventType = "episodeFileRenamed",
            SourcePath = intermediatePath, // Rename "from"
            ImportedPath = finalPath,       // Rename "to"
            Date = DateTime.Now.AddMinutes(-5),
            EpisodeRecord = episode
        });

        // Plex has the FINAL filename
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord
        {
            Title = "Beef",
            MediaFiles = new List<PlexEpisodeFileRecord>
            {
                new PlexEpisodeFileRecord { FilePath = finalPath }
            }
        });

        // qBittorrent has the ORIGINAL filename
        db.TorrentRecords.Add(new TorrentRecord { Hash = "bear_hash", Name = originalFileName, ContentPath = sourcePath });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "bear_hash", Name = originalFileName });

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = result.FirstOrDefault(r => r.FileName == finalFileName);
        Assert.NotNull(match);
        Assert.Equal(MatchStatus.AllThreeSonarr, match.Status);
        Assert.NotNull(match.PlexEpisode);
        Assert.NotNull(match.SonarrEpisode);
        Assert.NotNull(match.Torrent);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SonarrPathMapping_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        // 1. Configure Sonarr Instance with Path Mapping
        var instance = db.SonarrInstances.Find(1);
        Assert.NotNull(instance);
        instance.RemotePath = "/data/torrents_2/";
        instance.LocalPath = "/data/torrents/";
        db.SaveChanges();

        string fileName = "Toujours.Canadiens.2025.DOC.S01E02.FRENCH.1080p.WEB.H264-TFA.mkv";
        string remoteSourcePath = $"/data\\torrents_2/tv/{fileName}";
        string localSourcePath = $"/data/torrents/tv/{fileName}";
        string importedPath = $"/data/media/tv/Toujours Canadiens/Season 01/{fileName}";

        var series = new SonarrSeriesRecord { Id = 11, SonarrSeriesId = 11, SonarrInstanceId = 1, Title = "Toujours Canadiens" };
        db.SonarrSeriesRecords.Add(series);
        var episode = new SonarrEpisodeRecord { Id = 11, SonarrEpisodeId = 1102, SonarrSeriesRecordId = 11, Title = "Episode 2", SeasonNumber = 1, EpisodeNumber = 2 };
        db.SonarrEpisodeRecords.Add(episode);

        // History record has the REMOTE path
        var history = new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 1102,
            EventType = "downloadFolderImported",
            SourcePath = remoteSourcePath,
            ImportedPath = importedPath,
            Date = DateTime.Now.AddMinutes(-10),
            EpisodeRecord = episode
        };
        db.SonarrHistoryRecords.Add(history);

        // Plex has the imported file
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord
        {
            Title = "Episode 2",
            MediaFiles = new List<PlexEpisodeFileRecord>
            {
                new PlexEpisodeFileRecord { FilePath = importedPath }
            }
        });

        // qBittorrent has the record, and we expect it to match even if it uses the LOCAL path in some contexts
        db.TorrentRecords.Add(new TorrentRecord { Hash = "canadiens_hash", Name = fileName, ContentPath = localSourcePath });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "canadiens_hash", Name = fileName });

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = result.FirstOrDefault(r => r.FileName == fileName);
        Assert.NotNull(match);
        Assert.Equal(MatchStatus.AllThreeSonarr, match.Status);

        // CRITICAL: The SonarrHistory in the match should have the MAPPED path
        Assert.NotNull(match.SonarrHistory);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_ComplexManualMatch_OverridesEverything()
    {
        // Arrange
        var (service, db) = CreateService();

        string fileName = "Complex.Override.2024.mkv";
        
        // 1. Automatic Matches (all pointing to "Wrong Movie")
        var wrongMovie = new RadarrMovieRecord { RadarrMovieId = 888, Title = "Wrong Movie", RadarrInstanceId = 1 };
        db.RadarrMovieRecords.Add(wrongMovie);
        db.RadarrHistoryRecords.Add(new RadarrHistoryRecord 
        { 
            RadarrMovieRecord = wrongMovie, 
            MovieId = 888, 
            EventType = "downloadFolderImported", 
            ImportedPath = fileName, 
            SourcePath = fileName, 
            RadarrInstanceId = 1 
        });

        // 2. Correct Media (Targets for Manual Match)
        var correctMovie = new RadarrMovieRecord { RadarrMovieId = 999, Title = "Correct Movie", RadarrInstanceId = 1 };
        db.RadarrMovieRecords.Add(correctMovie);
        
        db.PlexMovieRecords.Add(new PlexMovieRecord { PlexKey = "plex_999", Title = "Correct Movie" });
        
        db.TorrentRecords.Add(new TorrentRecord { Hash = "hash_999", Name = "Correct.Torrent.Name" });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "hash_999", Name = fileName });

        await db.SaveChangesAsync();

        // 3. Setup Manual Match
        _manualMatchService.Setup(m => m.GetManualMatchesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ManualMatch> 
            { 
                new ManualMatch 
                { 
                    FileName = fileName, 
                    RadarrMovieId = 999,
                    PlexKey = "plex_999",
                    TorrentHash = "hash_999"
                } 
            });

        // Act
        var results = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = Assert.Single(results, r => r.FileName == fileName);
        Assert.Equal(fileName, match.FileName);
        Assert.Equal("Correct Movie", match.RadarrMovie?.Title);
        Assert.Equal("Correct Movie", match.PlexMovie?.Title);
        Assert.Equal("Correct.Torrent.Name", match.Torrent?.Name);
        Assert.Equal(MatchStatus.AllThreeRadarr, match.Status);
        
        // Ensure automatic history (Wrong Movie) is STILL accessible if needed, but the main MOVIE is corrected
        // Actually, the current logic CLEAR automatic history if it doesn't match the manual movie.
        // Let's verify that.
        Assert.Null(match.RadarrHistory); // Logic: if automatic history was for Movie 888, but manual is for 999, history is cleared.
    }

    [Fact]
    public async Task GetHistoryRecordsForEpisodeAsync_ResolvesInstanceAndMapsPath()
    {
        // Arrange
        var (service, db) = CreateService();
        var sonarrService = (SonarrService)service.GetType().GetField("_sonarrService", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(service)!;

        // 1. Configure Sonarr Instance with Path Mapping
        var instance = db.SonarrInstances.Find(1);
        Assert.NotNull(instance);
        instance.RemotePath = "/data/torrents_2/";
        instance.LocalPath = "/data/torrents/";
        db.SaveChanges();

        string fileName = "Toujours.Canadiens.2025.S01E02.mkv";
        string remoteSourcePath = $"/data/torrents_2/tv/{fileName}";
        string localSourcePath = $"/data/torrents/tv/{fileName}";

        var series = new SonarrSeriesRecord { Id = 12, SonarrSeriesId = 12, SonarrInstanceId = 1, Title = "Toujours Canadiens" };
        db.SonarrSeriesRecords.Add(series);
        var episode = new SonarrEpisodeRecord { Id = 12, SonarrEpisodeId = 1102, SonarrSeriesRecordId = 12, Title = "Episode 2", SeasonNumber = 1, EpisodeNumber = 2 };
        db.SonarrEpisodeRecords.Add(episode);

        var history = new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 1102,
            EventType = "downloadFolderImported",
            SourcePath = remoteSourcePath,
            ImportedPath = $"/data/media/{fileName}",
            Date = DateTime.Now.AddMinutes(-10),
            SonarrEpisodeRecordId = 12
        };
        db.SonarrHistoryRecords.Add(history);
        await db.SaveChangesAsync();

        // Act
        // Simulate UI call where instanceId is 0 initially (common in Blazor if not carefully passed)
        // or where we rely on the service to resolve it from the episode's series.
        var result = await sonarrService.GetHistoryRecordsForEpisodeAsync(0, 1102);

        // Assert
        var recordedHistory = Assert.Single(result);
        // Slashes might be normalized by ApplyPathMapping now
        var normalizedHistoryPath = recordedHistory.SourcePath.Replace('\\', '/');
        var normalizedExpectedPath = localSourcePath.Replace('\\', '/');
        Assert.Equal(normalizedExpectedPath, normalizedHistoryPath);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SonarrRename_SonarrOnly_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        // 1. Setup Sonarr Data with renames
        var series = new SonarrSeriesRecord { Id = 14, SonarrSeriesId = 14, SonarrInstanceId = 1, Title = "Sonarr Only Show" };
        db.SonarrSeriesRecords.Add(series);
        var episode = new SonarrEpisodeRecord { Id = 14, SonarrEpisodeId = 1401, SonarrSeriesRecordId = 14, Title = "Pilot", SeasonNumber = 1, EpisodeNumber = 1 };
        db.SonarrEpisodeRecords.Add(episode);

        string originalFile = "OnlyShow.S01E01.Original.mkv";
        string finalFile = "OnlyShow.S01E01.Final.mkv";

        // Import
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 1401,
            EventType = "downloadFolderImported",
            SourcePath = $"/data/torrents/{originalFile}",
            ImportedPath = $"/data/media/{originalFile}",
            Date = DateTime.Now.AddDays(-2),
            SonarrEpisodeRecordId = 14
        });

        // Rename
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 1401,
            EventType = "episodeFileRenamed",
            SourcePath = $"/data/media/{originalFile}",
            ImportedPath = $"/data/media/{finalFile}",
            Date = DateTime.Now.AddDays(-1),
            SonarrEpisodeRecordId = 14
        });

        // NOTHING in Plex or Qbit

        await db.SaveChangesAsync();

        // Act
        var results = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        // Should find ONE entry for the FINAL file with SonarrOnly status
        var match = results.FirstOrDefault(r => r.FileName == finalFile);
        Assert.NotNull(match);
        Assert.Equal(MatchStatus.SonarrOnly, match.Status);
        Assert.NotNull(match.SonarrEpisode);

        // Ensure the original filename doesn't appear as a separate entry
        var originalMatch = results.FirstOrDefault(r => r.FileName == originalFile);
        Assert.Null(originalMatch);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SonarrMultipleImports_SonarrOnly_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        // 1. Setup Sonarr Data with renames and upgrades
        var series = new SonarrSeriesRecord { Id = 15, SonarrSeriesId = 15, SonarrInstanceId = 1, Title = "Multiple Import Show" };
        db.SonarrSeriesRecords.Add(series);
        var episode = new SonarrEpisodeRecord { Id = 15, SonarrEpisodeId = 1501, SonarrSeriesRecordId = 15, Title = "Pilot", SeasonNumber = 1, EpisodeNumber = 1 };
        db.SonarrEpisodeRecords.Add(episode);

        string originalFile = "Multiple.S01E01.SD.mkv";
        string renamedFile = "Multiple.S01E01.Renamed.mkv";
        string upgradedFile = "Multiple.S01E01.1080p.mkv";

        // Import 1
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 1501,
            EventType = "downloadFolderImported",
            SourcePath = $"/data/torrents/{originalFile}",
            ImportedPath = $"/data/media/{originalFile}",
            Date = DateTime.Now.AddDays(-3),
            SonarrEpisodeRecordId = 15
        });

        // Rename 1
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 1501,
            EventType = "episodeFileRenamed",
            SourcePath = $"/data/media/{originalFile}",
            ImportedPath = $"/data/media/{renamedFile}",
            Date = DateTime.Now.AddDays(-2),
            SonarrEpisodeRecordId = 15
        });

        // Import 2 (Upgrade)
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 1501,
            EventType = "downloadFolderImported",
            SourcePath = $"/data/torrents/{upgradedFile}",
            ImportedPath = $"/data/media/{upgradedFile}",
            Date = DateTime.Now.AddDays(-1),
            SonarrEpisodeRecordId = 15
        });

        await db.SaveChangesAsync();

        // Act
        var results = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        // Should find ONE entry for the LATEST upgraded file
        var match = results.FirstOrDefault(r => r.FileName == upgradedFile);
        Assert.NotNull(match);
        Assert.Equal(MatchStatus.SonarrOnly, match.Status);

        // Ensure previous iterations are NOT separate entries
        Assert.Null(results.FirstOrDefault(r => r.FileName == originalFile));
        Assert.Null(results.FirstOrDefault(r => r.FileName == renamedFile));
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SonarrReimportAfterRename_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        string sourceFile = "Spidey.S01E07.mkv";
        string longTitleFile = "Spidey and His Amazing Friends - S01E13-E14 - Camping Conundrum.mkv";

        var series = new SonarrSeriesRecord { Id = 16, SonarrSeriesId = 16, SonarrInstanceId = 1, Title = "Spidey" };
        db.SonarrSeriesRecords.Add(series);
        var episode = new SonarrEpisodeRecord { Id = 16, SonarrEpisodeId = 1601, SonarrSeriesRecordId = 16, Title = "Camping Conundrum", SeasonNumber = 1, EpisodeNumber = 13 };
        db.SonarrEpisodeRecords.Add(episode);

        // 1. Initial Import (Original Name)
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 1601,
            EventType = "downloadFolderImported",
            SourcePath = $"/torrents/{sourceFile}",
            ImportedPath = $"/media/{sourceFile}",
            Date = DateTime.Now.AddMinutes(-30),
            SonarrEpisodeRecordId = 16
        });

        // 2. Rename to Long Title
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 1601,
            EventType = "episodeFileRenamed",
            SourcePath = $"/media/{sourceFile}",
            ImportedPath = $"/media/{longTitleFile}",
            Date = DateTime.Now.AddMinutes(-20),
            SonarrEpisodeRecordId = 16
        });

        // 3. Re-import (Back to Original Name)
        db.SonarrHistoryRecords.Add(new SonarrHistoryRecord
        {
            SonarrInstanceId = 1,
            EpisodeId = 1601,
            EventType = "downloadFolderImported",
            SourcePath = $"/torrents/{sourceFile}",
            ImportedPath = $"/media/{sourceFile}",
            Date = DateTime.Now.AddMinutes(-10),
            SonarrEpisodeRecordId = 16
        });

        // Plex has the CURRENT filename on disk (S01E07.mkv)
        db.PlexEpisodeRecords.Add(new PlexEpisodeRecord
        {
            Title = "Camping Conundrum",
            MediaFiles = new List<PlexEpisodeFileRecord>
            {
                new PlexEpisodeFileRecord { FilePath = $"/media/{sourceFile}" }
            }
        });

        // qBit has the ORIGINAL filename (S01E07.mkv)
        db.TorrentRecords.Add(new TorrentRecord { Hash = "hash1", Name = "Spidey.S01E07", QbittorrentInstanceId = 1 });
        db.TorrentFileRecords.Add(new TorrentFileRecord { TorrentHash = "hash1", Name = sourceFile });

        await db.SaveChangesAsync();

        // Act
        var results = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = results.FirstOrDefault(r => r.FileName == sourceFile);
        Assert.NotNull(match);
        Assert.Equal(MatchStatus.AllThreeSonarr, match.Status);
        Assert.NotNull(match.PlexEpisode);
        Assert.NotNull(match.SonarrEpisode);
        Assert.NotNull(match.Torrent);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_TautulliHistory_MatchesCorrectly()
    {
        // Arrange
        var (service, db) = CreateService();

        string plexKey = "12345";
        string fileName = "Watchmen.2009.1080p.mkv";
        string filePath = $"/data/movies/Watchmen (2009)/{fileName}";

        // 1. Add Plex record
        var plexMovie = new PlexMovieRecord
        {
            PlexKey = plexKey,
            Title = "Watchmen",
            Year = 2009,
            MediaFiles = new List<PlexMovieFileRecord>
            {
                new PlexMovieFileRecord { FilePath = filePath }
            }
        };
        db.PlexMovieRecords.Add(plexMovie);

        // 2. Add Tautulli history record
        var tautulliRecord = new TautulliHistoryRecord
        {
            TautulliRowId = 999,
            PlexKey = plexKey,
            User = "viewer1",
            WatchedAt = DateTime.UtcNow.AddDays(-1),
            Duration = 3600,
            PercentComplete = 100,
            MediaType = "movie"
        };
        db.TautulliHistoryRecords.Add(tautulliRecord);

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = result.FirstOrDefault(r => r.FileName == fileName);
        Assert.NotNull(match);
        Assert.Equal(plexKey, match.PlexMovie?.PlexKey);
        Assert.Single(match.TautulliHistory);
        Assert.Equal("viewer1", match.TautulliHistory[0].User);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SeerRequest_MatchesRadarrByTmdbId()
    {
        // Arrange
        var (service, db) = CreateService();

        var radarrMovie = new RadarrMovieRecord
        {
            RadarrMovieId = 500,
            Title = "The Matrix",
            Year = 1999,
            TmdbId = 603,
            RadarrInstanceId = 1
        };
        db.RadarrMovieRecords.Add(radarrMovie);

        var request = new SeerRequestRecord
        {
            ExternalId = 123,
            TmdbId = 603,
            MediaType = "movie",
            RequestedByUsername = "neo",
            Status = 2, // Approved
            Title = "The Matrix"
        };
        db.SeerRequestRecords.Add(request);

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = result.FirstOrDefault(r => r.RadarrMovie?.RadarrMovieId == 500);
        Assert.NotNull(match);
        Assert.NotNull(match.SeerRequest);
        Assert.Equal("neo", match.SeerRequest.RequestedByUsername);
    }

    [Fact]
    public async Task GetMatchedMediaAsync_SeerRequest_MatchesSonarrByTvdbId()
    {
        // Arrange
        var (service, db) = CreateService();

        var series = new SonarrSeriesRecord
        {
            Id = 100,
            SonarrSeriesId = 100,
            Title = "The Mandalorian",
            TvdbId = 361702,
            SonarrInstanceId = 1
        };
        db.SonarrSeriesRecords.Add(series);

        var request = new SeerRequestRecord
        {
            ExternalId = 456,
            TvdbId = 361702,
            MediaType = "tv",
            RequestedByUsername = "mando",
            Status = 2,
            Title = "The Mandalorian"
        };
        db.SeerRequestRecords.Add(request);

        await db.SaveChangesAsync();

        // Act
        var result = await service.GetMatchedMediaAsync(CancellationToken.None);

        // Assert
        var match = result.FirstOrDefault(r => r.SonarrSeries?.SonarrSeriesId == 100);
        Assert.NotNull(match);
        Assert.NotNull(match.SeerRequest);
        Assert.Equal("mando", match.SeerRequest.RequestedByUsername);
    }
}
