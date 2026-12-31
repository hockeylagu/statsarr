using Xunit;
using Statsarr.Data;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;

namespace Statsarr.Tests.Storage;

public class FileAppsTests
{
    [Fact]
    public async Task EveryNameOfAFileHasTheAppsThatUseIt()
    {
        using var factory = TestDbContextFactory.CreateSqlite();
        using (var db = factory.CreateDbContext())
        {
            db.PlexMovieRecords.Add(new() { PlexKey = "1", Title = "A Movie", MediaFiles = [new() { FilePath = "/movies/A Movie (2020)/movie.mkv" }] });
            db.RadarrInstances.Add(new() { Id = 1, Name = "Radarr" });
            db.RadarrMovieRecords.Add(new() { RadarrInstanceId = 1, RadarrMovieId = 1, Title = "A Movie", Path = "/data/media/movies/A Movie (2020)", FilePath = "/data/media/movies/A Movie (2020)/movie.mkv" });
            db.QbittorrentInstances.Add(new() { Id = 1, Name = "qBittorrent" });
            db.TorrentRecords.Add(new() { QbittorrentInstanceId = 1, Hash = "a", Name = "movie.mkv", SavePath = "/data/torrents/movies", Files = [new() { TorrentHash = "a", Name = "movie.mkv" }] });
            db.TorrentRecords.Add(new() { QbittorrentInstanceId = 1, Hash = "b", Name = "Other", SavePath = "/data/torrents/movies", Files = [new() { TorrentHash = "b", Name = "Other/other.mkv" }] });
            db.FileRecords.AddRange(
                new() { Id = 1, FilePath = @"\\server\data\media\movies\A Movie (2020)\movie.mkv", Identity = "one" },
                new() { Id = 2, FilePath = @"\\server\data\torrents\movies\movie.mkv", Identity = "one" },
                new() { Id = 3, FilePath = "/data/torrents/movies/Other/other.mkv", Identity = "two" },
                // The same name in another folder is another file.
                new() { Id = 4, FilePath = "/data/backup/movie.mkv", Identity = "three" },
                new() { Id = 5, FilePath = "/data/backup/other.mkv" });
            await db.SaveChangesAsync();
        }

        var apps = await new FileApps(factory).LoadAsync();

        Assert.Equal(["Plex", "Radarr", "qBittorrent"], apps[1]);
        Assert.Equal(apps[1], apps[2]);
        Assert.Equal(["qBittorrent"], apps[3]);
        Assert.Equal([1, 2, 3], apps.Keys.Order());
    }
}
