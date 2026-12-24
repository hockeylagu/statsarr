using Xunit;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Data;
using System.Collections.Generic;
using System.Linq;

namespace Statsarr.Tests.Storage;

public class StorageEfficiencyServiceTests
{
    private readonly StorageEfficiencyService _service = new();

    [Fact]
    public void GetTotalLibraryBreakdown_ShouldGroupCorrectly()
    {
        // Arrange
        var radarrInstance = new RadarrInstance { Name = "Movies-HD" };
        var sonarrInstance = new SonarrInstance { Name = "Shows-SD" };

        var entries = new List<MatchedMediaEntry>
        {
            new() {
                FileName = "Movie1.mkv",
                RadarrMovie = new RadarrMovieRecord { Title = "Movie 1", Monitored = true, RadarrInstance = radarrInstance },
                TorrentFile = new TorrentFileRecord { Size = 1000 },
                Status = MatchStatus.AllThreeRadarr
            },
            new() {
                FileName = "Movie2.mkv",
                RadarrMovie = new RadarrMovieRecord { Title = "Movie 2", Monitored = false, RadarrInstance = radarrInstance },
                PlexFile = new PlexMovieFileRecord { Size = 2000 },
                Status = MatchStatus.PlexAndRadarr
            },
            new() {
                FileName = "Show1.S01E01.mkv",
                SonarrSeries = new SonarrSeriesRecord { Title = "Show 1", Monitored = true, SonarrInstance = sonarrInstance },
                PlexEpisodeFile = new PlexEpisodeFileRecord { Size = 500 },
                Status = MatchStatus.AllThreeSonarr
            },
            new() {
                FileName = "TorrentOnly.mkv",
                Status = MatchStatus.QbitOnly,
                TorrentFile = new TorrentFileRecord { Size = 300 }
            },
            new() {
                FileName = "Orphan.mkv",
                Status = MatchStatus.PlexOnly,
                PlexFile = new PlexMovieFileRecord { Size = 200 }
            }
        };

        // Act
        var result = _service.GetTotalLibraryBreakdown(entries);

        // Assert
        Assert.Equal("Total Library Breakdown", result.Title);
        Assert.Equal(4000, result.TotalSize);

        var servicesNode = result.DataPoints.First(c => c.Label == "Services");
        Assert.Equal(3500, servicesNode.Size);

        var radarrNode = servicesNode.Children.First(c => c.Label == "Movies-HD");
        Assert.Equal(3000, radarrNode.Size);
    }

    [Fact]
    public void GetPotentialSavingsDonut_ShouldGroupByPriority()
    {
        // Arrange
        var entries = new List<MatchedMediaEntry>
        {
            new() {
                FileName = "OldMovie.mkv",
                DeletionLevel = DeletionPriority.Low,
                TorrentFile = new TorrentFileRecord { Size = 1000 }
            },
            new() {
                FileName = "WatchedShow.mkv",
                DeletionLevel = DeletionPriority.Normal,
                PlexEpisodeFile = new PlexEpisodeFileRecord { Size = 2000 }
            },
            new() {
                FileName = "ExpiredRequest.mkv",
                DeletionLevel = DeletionPriority.Critical,
                PlexFile = new PlexMovieFileRecord { Size = 5000 }
            },
            new() {
                FileName = "KeepMe.mkv",
                DeletionLevel = DeletionPriority.None,
                PlexFile = new PlexMovieFileRecord { Size = 10000 }
            }
        };

        // Act
        var result = _service.GetPotentialSavingsDonut(entries);

        // Assert
        Assert.Equal("Candidate size", result.Title);
        Assert.Equal(8000, result.TotalSize);
        Assert.Equal(3, result.DataPoints.Count);

        // Verify order: Critical > Normal > Low
        Assert.Equal("Critical", result.DataPoints[0].Label);
        Assert.Equal("Normal", result.DataPoints[1].Label);
        Assert.Equal("Low", result.DataPoints[2].Label);
    }

    [Fact]
    public void GetTotalLibraryBreakdown_ShouldIncludeShowAndSeasonForSonarr()
    {
        // Arrange
        var sonarrInstance = new SonarrInstance { Name = "Shows-SD" };
        var series = new SonarrSeriesRecord { Title = "Show 1", SonarrInstance = sonarrInstance };

        var entries = new List<MatchedMediaEntry>
        {
            new() {
                FileName = "Show1.S01E01.mkv",
                SonarrSeries = series,
                SeasonNumber = 1,
                PlexEpisodeFile = new PlexEpisodeFileRecord { Size = 500 },
                Status = MatchStatus.AllThreeSonarr
            }
        };

        // Act
        var result = _service.GetTotalLibraryBreakdown(entries);

        // Assert
        var servicesNode = result.DataPoints.First(c => c.Label == "Services");
        var instanceNode = servicesNode.Children.First(c => c.Label == "Shows-SD");
        var showNode = instanceNode.Children.First(c => c.Label == "Show 1");
        var seasonNode = showNode.Children.First(c => c.Label == "Season 1");
        var fileNode = seasonNode.Children.First(c => c.Label == "Show1.S01E01.mkv");

        Assert.Equal(500, fileNode.Size);
        Assert.Equal(500, seasonNode.Size);
        Assert.Equal(500, showNode.Size);
        Assert.Equal(500, instanceNode.Size);
    }
}
