using Xunit;
using Statsarr.Data;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;

namespace Statsarr.Tests.Storage;

public class AppPathsTests
{
    private static AppPath Torrent(int client, string path, long? size = 1) => new("qBittorrent", client, path, size);
    private static AppFolders Learn(AppPath[] files, params string[] scanned) => AppFolders.Learn(files, scanned.Select(p => (p, 1L)));

    [Fact]
    public void TheSameFolderIsAnotherOneInEachApp()
    {
        var folders = Learn([AppPath.Plex("/data/movies/Up/up.mkv", 1), AppPath.Radarr(1, "/data/media/movies/Up/up.mkv"), Torrent(1, "/data/torrents/movies/Up/a.mkv"), Torrent(2, "/data/torrents/movies/Up/b.mkv")],
            "/data/media/movies/Up/up.mkv", "/data/torrents/movies/Up/a.mkv", "/data/torrents_2/movies/Up/b.mkv");

        // Also for a file that the scan has not seen yet, and for a folder.
        Assert.Equal("/data/media/tv/Show/new.mkv", folders.Name(AppPath.Plex("/data/tv/Show/new.mkv")));
        Assert.Equal("/data/media/movies/New", folders.Name(AppPath.Radarr(1, "/data/media/movies/New/")));
        Assert.Equal("/data/torrents/tv/x.mkv", folders.Name(Torrent(1, "/data/torrents/tv/x.mkv")));
        Assert.Equal("/data/torrents_2/tv/x.mkv", folders.Name(Torrent(2, "/data/torrents//tv/x.mkv")));
        // Nothing is known about this folder, or this app.
        Assert.Empty(folders.Places(Torrent(2, "/incomplete/x.mkv")));
        Assert.Equal("/data/x.mkv", folders.Name(AppPath.Sonarr(1, "/data/x.mkv")));
    }

    [Fact]
    public void OnWindowsThePathHasItsOwnStartAndSlashes()
    {
        var folders = Learn([AppPath.Plex("/data/movies/Up/up.mkv", 1)], @"\\nas\share\media\Movies\Up\up.mkv");

        Assert.Equal(@"\\nas\share\media\movies\Heat\heat.mkv", folders.Name(AppPath.Plex("/data/movies/Heat/heat.mkv")));
    }

    [Fact]
    public void AnAppCanHaveSeveralFolders()
    {
        var folders = Learn([Torrent(1, "/movies/Up/up.mkv"), Torrent(1, "/anime/Show/one.mkv"), Torrent(1, "/data/tv/Show/two.mkv")],
            "/data/disk1/films/Up/up.mkv", "/data/disk2/Show/one.mkv", "/data/tv/Show/two.mkv");

        Assert.Equal("/data/disk1/films/New/new.mkv", folders.Name(Torrent(1, "/movies/New/new.mkv")));
        Assert.Equal("/data/disk2/New/new.mkv", folders.Name(Torrent(1, "/anime/New/new.mkv")));
        Assert.Equal("/data/tv/New/new.mkv", folders.Name(Torrent(1, "/data/tv/New/new.mkv")));

        // A small folder counts as much as a big one with another name.
        string[] movies = [.. Enumerable.Range(0, 30).Select(i => $"{i}/{i}.mkv")];
        folders = Learn([.. movies.Select(m => Torrent(1, $"/data/torrents/{m}")), Torrent(1, "/data/tv/Show/one.mkv")], [.. movies.Select(m => $"/data/torrents_2/{m}"), "/data/tv/Show/one.mkv"]);
        Assert.Equal(["/data/tv/New/new.mkv"], folders.Places(Torrent(1, "/data/tv/New/new.mkv")));
        Assert.Equal(["/data/torrents_2/New/new.mkv"], folders.Places(Torrent(1, "/data/torrents/New/new.mkv")));
    }

    [Fact]
    public void WhatMostFilesSayCounts()
    {
        // The other client has a download with the same name in the folder that this one has under another name. One file was moved.
        string[] names = [.. Enumerable.Range(0, 30).Select(i => $"movies/{i}/{i}.mkv")];
        var folders = Learn([.. names.Select(n => Torrent(2, $"/data/torrents/{n}"))],
            [.. names.Skip(1).Select(n => $"/data/torrents_2/{n}"), "/data/torrents/movies/0/0.mkv", "/data/torrents/movies/1/1.mkv"]);

        Assert.Equal(["/data/torrents_2/movies/0/0.mkv"], folders.Places(Torrent(2, "/data/torrents/movies/0/0.mkv")));
        Assert.Equal(["/data/torrents_2/movies/1/1.mkv"], folders.Places(Torrent(2, "/data/torrents/movies/1/1.mkv")));
    }

    [Fact]
    public void AFileThatCanBeTwoIsNotFound()
    {
        var file = Torrent(1, "/dl/Up/up.mkv");
        var folders = Learn([file], "/data/a/Up/up.mkv", "/data/b/Up/up.mkv");
        Dictionary<string, FileRecord> Scan(string other) => new[] { ("/data/a/Up/up.mkv", "1"), ("/data/b/Up/up.mkv", other) }
            .ToDictionary(f => f.Item1, f => new FileRecord { FilePath = f.Item1, Identity = f.Item2, Size = 1 });

        Assert.Null(folders.Find(file, Scan("2")));
        // Two names of the same file.
        Assert.NotNull(folders.Find(file, Scan("1")));
        // It was replaced since the scan.
        Assert.Null(folders.Find(file with { Size = 2 }, Scan("1")));
    }

    [Fact]
    public async Task TheFoldersAreFoundAgainAfterAScan()
    {
        using var factory = TestDbContextFactory.CreateSqlite();
        void Add(Action<AppDbContext> change)
        {
            using var db = factory.CreateDbContext();
            change(db);
            db.SaveChanges();
        }
        var paths = new AppPaths(factory);
        Add(db =>
        {
            db.QbittorrentInstances.Add(new() { Id = 1, Name = "vpn" });
            db.TorrentRecords.Add(new() { QbittorrentInstanceId = 1, Hash = "a", Name = "Up", SavePath = "/data/torrents/", Files = [new() { TorrentHash = "a", Name = "Up/up.mkv", Size = 1 }] });
        });
        var file = Torrent(1, "/data/torrents/Up/up.mkv");
        Assert.Empty((await paths.GetAsync()).Places(file));

        Add(db => db.FileRecords.Add(new() { FilePath = "/data/torrents_2/Up/up.mkv", Size = 1 }));
        var folders = await paths.GetAsync();
        Assert.Equal(["/data/torrents_2/Up/up.mkv"], folders.Places(file));
        Assert.Same(folders, await paths.GetAsync());
    }

    [Theory]
    [InlineData("/data/tv/Show/one.mkv", @"\\nas\media\TV\show\One.mkv", 3)]
    [InlineData("one.mkv", "/a//b/one.mkv/", 1)]
    [InlineData("/b/one.mkv", "b/one.mkv", 2)]
    [InlineData("/b/one.mkv", "/b/phone.mkv", 0)]
    [InlineData("", "", 0)]
    public void PathsAreComparedFromTheEnd(string a, string b, int same)
    {
        Assert.Equal(same, AppFolders.SharedEnd(a, b));
        Assert.Equal(same, AppFolders.SharedEnd(b, a));
    }
}
