using Microsoft.EntityFrameworkCore;
using Moq;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Matching;

public class ManualLinksTests : MatchingTestBase
{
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
}
