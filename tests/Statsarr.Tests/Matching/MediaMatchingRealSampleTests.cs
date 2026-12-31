using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Moq;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Matching;

public class MediaMatchingRealSampleTests : RealSampleTestBase
{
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
}
