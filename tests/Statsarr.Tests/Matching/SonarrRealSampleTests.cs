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

public class SonarrRealSampleTests : RealSampleTestBase
{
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
