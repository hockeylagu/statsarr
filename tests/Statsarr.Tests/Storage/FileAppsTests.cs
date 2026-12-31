using Xunit;
using Statsarr.Data;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;

namespace Statsarr.Tests.Storage;

public class FileAppsTests
{
    [Fact]
    public async Task EveryNameOfAFileHasTheAppsThatUseItAndItsTitle()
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
                new() { Id = 5, FilePath = "/data/backup/other.mkv" },
                new() { Id = 6, FilePath = "/data/torrents/movies/Pack/cover.jpg" },
                new() { Id = 7, FilePath = "/data/torrents/movies/Pack/first.mkv" });
            db.TorrentRecords.Add(new() { QbittorrentInstanceId = 1, Hash = "c", Name = "Pack", SavePath = "/data/torrents/movies", Files = [new() { TorrentHash = "c", Name = "Pack/cover.jpg" }, new() { TorrentHash = "c", Name = "Pack/first.mkv" }] });
            await db.SaveChangesAsync();

            int Torrent(string hash) => db.TorrentRecords.Single(t => t.Hash == hash).Id;
            db.Titles.AddRange(
                new() { FileName = "movie.mkv", StableKey = "tmdb:1", PlexMovieFileId = db.PlexMovieFileRecords.Single().Id },
                new() { FileName = "Other", StableKey = "torrent:b", TorrentId = Torrent("b") },
                new() { FileName = "First", StableKey = "tmdb:2", LinkedTorrentIdsJson = $"[{Torrent("c")}]", TorrentFileId = db.TorrentFileRecords.Single(f => f.Name == "Pack/first.mkv").Id },
                new() { FileName = "Second", StableKey = "tmdb:3", LinkedTorrentIdsJson = $"[{Torrent("c")}]" });
            await db.SaveChangesAsync();
        }

        var apps = await new FileApps(factory, new(factory)).LoadAsync();

        Assert.Equal(["Plex", "Radarr", "qBittorrent"], apps[1].Apps);
        Assert.Equal("matching?q=movie.mkv&open=tmdb%3A1", apps[1].Link);
        Assert.Equal(apps[1], apps[2]);
        Assert.Equal(["qBittorrent"], apps[3].Apps);
        Assert.Equal("matching?q=Other&open=torrent%3Ab", apps[3].Link);
        // The cover of a pack is not for one of its titles.
        Assert.Null(apps[6].Link);
        Assert.Equal("matching?q=First&open=tmdb%3A2", apps[7].Link);
        Assert.Equal([1, 2, 3, 6, 7], apps.Keys.Order());
    }

    [Fact]
    public async Task FilesWithTheSameNameInEachDownloadAreToldApartByTheirFolders()
    {
        using var factory = TestDbContextFactory.CreateSqlite();
        using (var db = factory.CreateDbContext())
        {
            db.QbittorrentInstances.Add(new() { Id = 1, Name = "qBittorrent" });
            void Torrent(string name, string path = "/data/torrents/movies") =>
                db.TorrentRecords.Add(new() { QbittorrentInstanceId = 1, Hash = name, Name = name, SavePath = path, Files = [new() { TorrentHash = name, Name = $"{name}/BDMV/STREAM/1.m2ts" }] });
            Torrent("First");
            Torrent("Second");
            // These two fit an unknown disc equally well.
            Torrent("Third", "/one");
            Torrent("Third 2", "/two");
            db.FileRecords.AddRange(
                new() { Id = 1, FilePath = "/data/torrents/movies/First/BDMV/STREAM/1.m2ts" },
                new() { Id = 2, FilePath = "/data/torrents/movies/Second/BDMV/STREAM/1.m2ts" },
                new() { Id = 3, FilePath = "/data/torrents/movies/Unknown/BDMV/STREAM/1.m2ts" });
            await db.SaveChangesAsync();
            db.Titles.AddRange(db.TorrentRecords.ToList().Select(t => new TitleRecord { FileName = t.Name, StableKey = $"torrent:{t.Name}", TorrentId = t.Id }));
            await db.SaveChangesAsync();
        }

        var apps = await new FileApps(factory, new(factory)).LoadAsync();

        Assert.Equal("matching?q=First&open=torrent%3AFirst", apps[1].Link);
        Assert.Equal("matching?q=Second&open=torrent%3ASecond", apps[2].Link);
        Assert.Null(apps.GetValueOrDefault(3)?.Link);
    }

    [Fact]
    public async Task ASavePathCanEndWithASlash()
    {
        using var factory = TestDbContextFactory.CreateSqlite();
        using (var db = factory.CreateDbContext())
        {
            db.QbittorrentInstances.Add(new() { Id = 1, Name = "qBittorrent" });
            db.TorrentRecords.Add(new() { QbittorrentInstanceId = 1, Hash = "a", Name = "movie.mkv", SavePath = "/data/torrents/movies/", Files = [new() { TorrentHash = "a", Name = "movie.mkv" }] });
            db.FileRecords.Add(new() { Id = 1, FilePath = "/data/torrents/movies/movie.mkv" });
            await db.SaveChangesAsync();
        }

        Assert.Equal(["qBittorrent"], (await new FileApps(factory, new(factory)).LoadAsync())[1].Apps);
    }
}
