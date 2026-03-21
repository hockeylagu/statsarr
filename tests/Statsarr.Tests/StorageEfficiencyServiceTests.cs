using Xunit;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Data;
using System.Collections.Generic;
using System.Linq;

namespace Statsarr.Tests;

public class StorageEfficiencyServiceTests
{
    private readonly StorageEfficiencyService _service = new();

    [Fact]
    public void GetLibraryBreakdown_ShouldGroupCorrectly()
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
        var result = _service.GetLibraryBreakdown(entries);

        // Assert
        Assert.Equal("Library Breakdown", result.Name);
        Assert.Equal(4000, result.Size);

        var movies = result.Children.First(c => c.Name == "Movies");
        Assert.Equal(3000, movies.Size);
        var hdInstance = movies.Children.First(c => c.Name == "Movies-HD");
        Assert.Equal(3000, hdInstance.Size);
        Assert.Equal(1000, hdInstance.Children.First(c => c.Name == "Monitored").Size);
        Assert.Equal(2000, hdInstance.Children.First(c => c.Name == "Unmonitored").Size);

        var shows = result.Children.First(c => c.Name == "Shows");
        Assert.Equal(500, shows.Size);

        var torrents = result.Children.First(c => c.Name == "Torrents Only");
        Assert.Equal(300, torrents.Size);

        var orphans = result.Children.First(c => c.Name == "Orphans");
        Assert.Equal(200, orphans.Size);
    }
}
