using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Storage;

/// <summary>On real files in a temporary folder, because this changes and deletes files.</summary>
public sealed class DiskChangesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("statsarr-disk").FullName;
    private readonly string _data = Directory.CreateTempSubdirectory("statsarr-disk-db").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, true);
        Directory.Delete(_data, true);
    }

    private string Write(string path, string text = "same content", int daysOld = 5)
    {
        var full = Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        File.SetCreationTimeUtc(full, DateTime.UtcNow.AddDays(-daysOld));
        File.SetLastWriteTimeUtc(full, DateTime.UtcNow.AddDays(-daysOld));
        return full;
    }

    private static string? Id(string path) => AllocationVerifier.Inspect(path)?.Identity;
    private int FileCount => Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Length;

    [Fact]
    public void ACopyBecomesAHardlink_AndNothingIsLeftBehind()
    {
        var (original, copy) = (Write("media/a.mkv"), Write("torrents/b.mkv"));
        Assert.NotEqual(Id(original), Id(copy));
        HardlinkMaker.Replace(original, copy);
        Assert.Equal(Id(original), Id(copy));
        Assert.Equal("same content", File.ReadAllText(copy));
        Assert.Equal(2, FileCount);
        // Again changes nothing.
        HardlinkMaker.Replace(original, copy);
        Assert.Equal(2, AllocationVerifier.Inspect(copy)!.Links);
    }

    [Fact]
    public void AFolderThatCanBeChangedIsNotReadOnly() => Assert.False(DiskChanges.IsReadOnly(_root));

    [Fact]
    public void FilesThatDifferInOneByteStay()
    {
        var (original, copy) = (Write("media/a.mkv", new string('x', 9_000_000) + "1"), Write("torrents/b.mkv", new string('x', 9_000_000) + "2"));
        Assert.Contains("not the same", Assert.Throws<IOException>(() => HardlinkMaker.Replace(original, copy)).Message);
        Assert.NotEqual(Id(original), Id(copy));
        Assert.EndsWith("2", File.ReadAllText(copy));
        Assert.Equal(2, FileCount);
    }

    [Fact]
    public void AFileThatChangesWhileItIsComparedStays()
    {
        var text = new string('x', 9_000_000);
        var (original, copy) = (Write("media/a.mkv", text), Write("torrents/b.mkv", text));
        var changed = false;
        var ex = Assert.Throws<IOException>(() => HardlinkMaker.Replace(original, copy, _ =>
        {
            if (changed) return;
            changed = true;
            File.SetLastWriteTimeUtc(copy, DateTime.UtcNow);
        }));
        Assert.Contains("changed meanwhile", ex.Message);
        Assert.NotEqual(Id(original), Id(copy));
        Assert.Equal(2, FileCount);
    }

    [Fact]
    public async Task OneThatFailsDoesNotStopTheOthers()
    {
        var (original, copy, other) = (Write("media/a.mkv"), Write("torrents/b.mkv"), Write("torrents/c.mkv", "other"));
        var scanner = new Mock<IFileScannerService>();
        var steps = new List<FileStep>();
        var (made, problems) = await new HardlinkMaker(scanner.Object, new(NullLogger<SyncMonitor>.Instance), NullLogger<HardlinkMaker>.Instance)
            .ReplaceAsync([new(original, [other, copy], 1)], steps.Add);
        Assert.Equal([("Comparing c.mkv · 1 of 2", 0), ("Comparing b.mkv · 2 of 2", 50), ("Updating the list", 100)], steps.Select(s => (s.Text, s.Percent)));
        Assert.Equal(1, made);
        Assert.StartsWith("c.mkv", Assert.Single(problems));
        Assert.Equal(Id(original), Id(copy));
        scanner.Verify(s => s.UpdateFilesAsync(It.Is<IReadOnlyCollection<string>>(p => p.Count == 3), It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task TheBarMovesWithinALargeFile_AndNeverBack()
    {
        var text = new string('x', 9_000_000);
        var (one, copy, two, other) = (Write("media/a.mkv", text), Write("torrents/a.mkv", text), Write("media/b.mkv"), Write("torrents/b.mkv"));
        var steps = new List<FileStep>();
        await new HardlinkMaker(Mock.Of<IFileScannerService>(), new(NullLogger<SyncMonitor>.Instance), NullLogger<HardlinkMaker>.Instance).ReplaceAsync([new(one, [copy], 1), new(two, [other], 1)], steps.Add);
        var parts = steps.Select(s => s.Percent).ToList();
        Assert.Contains(parts, p => p is > 40 and < 60);
        Assert.Equal(parts.Order(), parts);
        // The small one is the last bit of all the data.
        Assert.True(steps.First(s => s.Text.StartsWith("Comparing b.mkv")).Percent > 99);
    }

    [Fact]
    public void OnlyVideosThatNoAppKnowsAreListed()
    {
        var id = 0;
        FileRecord Scan(string path, string? identity = null, int links = 1, long size = 100) =>
            new() { FilePath = Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar)), Identity = identity ?? $"1:{++id}", HardlinkCount = links, Size = size, Allocated = size };
        FileRecord[] files =
        [
            Scan("media/Up (2009)/Up.mkv"), Scan("torrents/movies/Up.mkv"), Scan("torrents/tv/Pack.S01/unlisted.mkv"), Scan("torrents/movies/new.mkv.!qB"),
            Scan("torrents/movies/renamed.mkv", "1:x", 2), Scan("media/Known (2001)/Known.mkv", "1:x", 2),
            Scan("torrents/movies/outside.mkv", "1:y", 2), Scan("torrents/movies/small.mkv", size: 5), Scan("torrents/movies/notes.iso"),
            Scan("torrents/manager/.RecycleBin/old.mkv"), Scan("torrents/to-reupload/mine.mkv"), Scan("photos/holiday.mkv"), Scan("top.mkv"),
            Scan("torrents/movies/left.mkv"), Scan("torrents/tv/Show.S01/Show.S01E01.mkv"), Scan("torrents/tv/Show.S01/Show.S01E02.mkv"), Scan("torrents/movies/other.mkv")
        ];
        var found = UnknownFiles.WithAllNames(files, UnknownFiles.FindPaths(files.Select(f => f.FilePath), ["/data/Up (2009)/Up.mkv", "Pack.S01/e1.mkv", "/dl/Pack.S01", "new.mkv", @"C:\media\Known.mkv"], _root), 50);
        Assert.Equal(["left.mkv", "Show.S01E01.mkv", "Show.S01E02.mkv", "other.mkv"], found.Select(f => Path.GetFileName(f.FilePath)));
        Assert.Equal(["old.mkv"], UnknownFiles.FindRecycled(files, _root).Select(f => Path.GetFileName(f.FilePath)));
        // Files of one release are one line, those that only share a folder are not.
        Assert.Equal([("Show.S01", 2), ("left.mkv", 1), ("other.mkv", 1)], UnknownFiles.Group(found).Select(g => (g.Name, g.Paths.Count)));
        // A digit in the name of the folder does not make it a release.
        FileRecord[] more = [Scan("torrents/movies-4k/Dune.mkv"), Scan("torrents/movies-4k/Up.mkv"), Scan(".Trash/Friends/Season 1/a.mkv"), Scan(".Trash/Friends/Season 1/b.mkv")];
        Assert.Equal([("Dune.mkv", 1), ("Friends · Season 1", 2), ("Up.mkv", 1)], UnknownFiles.Group([.. more]).Select(g => (g.Name, g.Paths.Count)).OrderBy(g => g.Name, StringComparer.Ordinal));
    }

    [Fact]
    public async Task TheRecycleBinCanBeEmptiedSooner_ButNothingElseGoesThatWay()
    {
        var (recycled, note, download) = (Write("torrents/manager/.RecycleBin/tv/Show/e1.mkv"), Write("torrents/.TRASH-1000/a.nfo"), Write("torrents/tv/e2.mkv"));
        using var factory = TestDbContextFactory.CreateSqliteFile(Path.Combine(_data, "test.db"));
        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Single().RootScanFolder = _root;
            foreach (var path in new[] { recycled, note, download })
                db.FileRecords.Add(new() { FilePath = path, Identity = Id(path), HardlinkCount = 1, Size = new FileInfo(path).Length, Allocated = 1 });
            db.SaveChanges();
        }
        var service = new UnknownFiles(factory, Mock.Of<IQbittorrentClient>(), Mock.Of<IFileScannerService>(), NullLogger<UnknownFiles>.Instance);
        Assert.Equal(["a.nfo", "e1.mkv"], (await service.LoadRecycledAsync()).Select(f => f.Name).Order());

        await Assert.ThrowsAsync<DeletionStoppedException>(() => service.DeleteRecycledAsync([recycled, download]));
        Assert.Equal(3, FileCount);
        // The bin can empty itself meanwhile.
        File.Delete(note);
        var steps = new List<FileStep>();
        await service.DeleteRecycledAsync([recycled, note], steps.Add);
        Assert.Equal([("Deleting e1.mkv · 1 of 2", 0), ("Deleting a.nfo · 2 of 2", 50), ("Updating the list", 100)], steps.Select(s => (s.Text, s.Percent)));
        Assert.Equal([download], Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
        Assert.True(Directory.Exists(Path.Combine(_root, "torrents", "manager", ".RecycleBin")));
    }

    [Fact]
    public async Task AFileInARecycleBinHasItsDate_FromAScanAndFromAChange()
    {
        var (recycled, later, download) = (Write("torrents/.RecycleBin/Up/a.mkv", daysOld: 9), Write("torrents/.RecycleBin/Up/b.mkv", daysOld: 3), Write("torrents/c.mkv"));
        using var factory = TestDbContextFactory.CreateSqliteFile(Path.Combine(_data, "test.db"));
        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Single().RootScanFolder = _root;
            db.SaveChanges();
        }
        await using var provider = new ServiceCollection().AddScoped(_ => factory.CreateDbContext()).AddSingleton(new GoneFiles(factory)).BuildServiceProvider();
        var scanner = Parts.Scanner(provider);
        int?[] Days(params string[] paths)
        {
            using var db = factory.CreateDbContext();
            return [.. paths.Select(p => db.FileRecords.Single(f => f.FilePath == p).RecycledAt is { } at ? (int?)Math.Round((DateTime.UtcNow - at).TotalDays) : null)];
        }

        await scanner.ScanDirectoryAsync(_root);
        Assert.Equal([9, 3, null], Days(recycled, later, download));
        File.SetLastWriteTimeUtc(recycled, DateTime.UtcNow.AddDays(-1));
        await scanner.UpdateFilesAsync([recycled]);
        Assert.Equal([1, 3, null], Days(recycled, later, download));

        // One line for both, with the latest.
        using var read = factory.CreateDbContext();
        var line = Assert.Single(UnknownFiles.Group([.. read.FileRecords.Where(f => f.RecycledAt != null)]), g => g.Paths.Contains(recycled));
        Assert.Equal(1, Math.Round((DateTime.UtcNow - line.RecycledAt!.Value).TotalDays));
    }

    [Fact]
    public async Task ACopyThatNoAppKnowsIsOnlyListedToDelete()
    {
        using var factory = TestDbContextFactory.CreateSqliteFile(Path.Combine(_data, "test.db"));
        using (var db = factory.CreateDbContext())
        {
            db.FileRecords.Add(new() { FilePath = "/data/b", Identity = "1:1", CopyOf = "/data/a", Allocated = 5 });
            db.FileRecords.Add(new() { FilePath = "/data/c", Identity = "1:2", CopyOf = "/data/a", Allocated = 7 });
            db.FileRecords.Add(new() { FilePath = "/data/y", Identity = "1:3", CopyOf = "/data/x", Allocated = 9 });
            db.SaveChanges();
        }
        var insights = new DashboardInsights(factory, Mock.Of<IServiceHealthService>());
        Assert.Equal(2, (await insights.LoadMissingHardlinksAsync()).Count);
        var item = Assert.Single(await insights.LoadMissingHardlinksAsync(new HashSet<string> { "/data/b", "/data/x" }));
        Assert.Equal(("/data/a", "/data/c", 7L), (item.Original, Assert.Single(item.Copies), item.Size));

        // Deleted since the last scan: one copy, and the file that the other is a copy of.
        using (var db = factory.CreateDbContext())
        {
            db.FileRecords.Single(f => f.FilePath == "/data/b").LastScanned = FileRecord.Gone;
            db.FileRecords.Add(new() { FilePath = "/data/x", Identity = "1:4", LastScanned = FileRecord.Gone });
            db.SaveChanges();
        }
        item = Assert.Single(await insights.LoadMissingHardlinksAsync());
        Assert.Equal(("/data/a", "/data/c"), (item.Original, Assert.Single(item.Copies)));
    }

    [Fact]
    public async Task ExtrasAndOtherPlexLibrariesAreKnown()
    {
        using var factory = TestDbContextFactory.CreateSqliteFile(Path.Combine(_data, "test.db"));
        using (var db = factory.CreateDbContext())
        {
            var config = db.AppConfigs.Single();
            (config.RootScanFolder, config.FileScannerLastSync, config.PlexLastSync) = (_root, DateTime.UtcNow, DateTime.UtcNow);
            db.RadarrInstances.Add(new() { Id = 1, Name = "r", Url = "http://r1", ApiKey = "k" });
            db.RadarrMovieRecords.Add(new() { RadarrInstanceId = 1, RadarrMovieId = 1, TmdbId = 1, Title = "Dune", Path = "/movies/Dune (2021)", FilePath = "/movies/Dune (2021)/Dune.mkv" });
            db.PlexLibraryRecords.AddRange(new() { LibraryKey = "1", Title = "Movies", Type = "movie", Folders = "/plex/movies" }, new() { LibraryKey = "2", Title = "Home", Type = "photo", Folders = "/plex/home" });
            db.PlexMovieRecords.Add(new() { PlexKey = "a", Title = "Up", LibraryKey = "1", MediaFiles = [new() { FilePath = "/plex/movies/Up (2009)/Up.mkv" }] });
            db.TorrentRecords.Add(new() { QbittorrentInstanceId = 1, Hash = "aa", Name = "t", SavePath = "/dl", ContentPath = "/dl/t" });
            var id = 0;
            foreach (var path in new[] { "media/movies/Dune (2021)/Dune.mkv", "media/movies/Dune (2021)/Featurettes/making.mkv", "media/movies/Up (2009)/Up.mkv", "media/movies/Up (2009)/Extras/scene.mkv", "media/home/2020/party.mp4", "media/movies/Left (2001)/left.mkv" })
                db.FileRecords.Add(new() { FilePath = Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar)), Identity = $"1:{++id}", HardlinkCount = 1, Size = 60L * 1024 * 1024 });
            db.SaveChanges();
        }
        Assert.Equal(["left.mkv"], (await new UnknownFiles(factory, Mock.Of<IQbittorrentClient>(), Mock.Of<IFileScannerService>(), NullLogger<UnknownFiles>.Instance).LoadAsync()).Select(f => f.Name));

        // Kept by its name, until someone stops that or the day has passed.
        var service = new UnknownFiles(factory, Mock.Of<IQbittorrentClient>(), Mock.Of<IFileScannerService>(), NullLogger<UnknownFiles>.Instance);
        var policies = Parts.Policies(factory);
        var left = Assert.Single(await service.LoadAsync());
        Assert.Null(left.Kept);
        foreach (var row in left.KeepRows) await policies.KeepAsync([row], "Favorite");
        Assert.Equal("Favorite", Assert.Single(await service.LoadAsync()).Kept?.Notes);
        await policies.UnkeepAsync(left.KeepRows, true);
        Assert.Null(Assert.Single(await service.LoadAsync()).Kept);
        foreach (var row in left.KeepRows) await policies.KeepAsync([row], null, DateOnly.FromDateTime(DateTime.Now).AddDays(-1));
        Assert.Null(Assert.Single(await service.LoadAsync()).Kept);
        // A file right in the library has no folder of its own.
        Assert.Equal(["Up (2009)"], UnknownFiles.TitleFolders(["/plex/movies/Up (2009)/a/b.mkv", "/plex/movies/loose.mkv", "/else/x/y.mkv"], ["/plex", "/plex/movies"]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    public async Task WhatEachAppKnowsIsNeverListed(string end)
    {
        using var factory = TestDbContextFactory.CreateSqliteFile(Path.Combine(_data, "test.db"));
        using (var db = factory.CreateDbContext())
        {
            var config = db.AppConfigs.Single();
            (config.RootScanFolder, config.FileScannerLastSync, config.PlexLastSync) = (_root + end, DateTime.UtcNow, DateTime.UtcNow);
            db.SonarrInstances.Add(new() { Id = 1, Name = "s", Url = "http://s1", ApiKey = "k" });
            db.SonarrSeriesRecords.Add(new() { SonarrInstanceId = 1, SonarrSeriesId = 1, TvdbId = 1, Title = "Dark", Path = "/tv/Dark/", EpisodeRecords = [new() { SonarrEpisodeId = 1, Title = "e", FilePath = "/tv/Dark/Season 1/Dark.e1.mkv" }] });
            // One library inside of another, and paths of Windows.
            db.PlexLibraryRecords.AddRange(new() { LibraryKey = "1", Title = "All", Type = "movie", Folders = "/plex/\n/plex/kids" }, new() { LibraryKey = "2", Title = "Win", Type = "show", Folders = @"D:\Media\TV" });
            db.PlexMovieRecords.AddRange(new() { PlexKey = "a", Title = "Cars", LibraryKey = "1", MediaFiles = [new() { FilePath = "/plex/kids/Cars (2006)/Cars.mkv" }] },
                new() { PlexKey = "b", Title = "Win", LibraryKey = "1", MediaFiles = [new() { FilePath = @"d:\media\tv\Lost\Season 1\Lost.e1.mkv" }] });
            db.TorrentRecords.Add(new() { QbittorrentInstanceId = 1, Hash = "aa", Name = "Pack.S01", SavePath = "/dl", ContentPath = "/dl/Other.Name/", Files = [new() { Name = "Pack.S01/Pack.e1.mkv" }, new() { Name = "busy.mkv" }] });
            var id = 0;
            void Scan(string path, string? identity = "", int links = 1, bool gone = false, long mb = 60) => db.FileRecords.Add(new()
            {
                FilePath = Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar)), Identity = identity == "" ? $"1:{++id}" : identity, HardlinkCount = links,
                Size = mb * 1024 * 1024, Allocated = mb, LastScanned = gone ? FileRecord.Gone : DateTime.UtcNow
            });
            Scan("media/tv/dark/Extras/making.mkv"); Scan("media/kids/CARS (2006)/extra.mkv"); Scan("media/tv/Lost/extra.mkv"); Scan("media/tv/DARK.E1.MKV");
            Scan("torrents/Pack.S01/sample.mkv"); Scan("torrents/Other.Name/x.mkv"); Scan("torrents/busy.mkv.!qB"); Scan("torrents/busy.mkv");
            // A small file that is known is enough to look in a folder. In this one nothing is.
            Scan("small/Cars.mkv", mb: 1); Scan("small/listed.mkv"); Scan("photos/trip.mkv"); Scan("top.mkv");
            // The names of one file: all unknown, one known, one left alone, one outside, one gone, one that is no video, and one that is not read.
            Scan("torrents/both.mkv", "2:1", 2); Scan("media/both too.mkv", "2:1", 2);
            Scan("torrents/half.mkv", "2:2", 2); Scan("media/kids/Cars (2006)/half.mkv", "2:2", 2);
            Scan("torrents/up.mkv", "2:3", 2); Scan("torrents/uploads/up.mkv", "2:3", 2);
            Scan("torrents/out.mkv", "2:4", 2);
            Scan("torrents/gone.mkv", "2:5", 2); Scan("media/gone.mkv", "2:5", 2, gone: true);
            Scan("torrents/data.mkv", "2:6", 2); Scan("torrents/data.bin", "2:6", 2);
            Scan("torrents/unread.mkv", null); Scan("torrents/tiny.mkv", mb: 1); Scan("torrents/left.gone.mkv", gone: true);
            // Hardlinks that a share doesn't count.
            Scan("torrents/share.mkv", "2:7"); Scan("media/share.mkv", "2:7");
            // Scanned when another folder was chosen.
            db.FileRecords.Add(new() { FilePath = Path.Combine(_data, "torrents", "else.mkv"), Identity = "3:1", HardlinkCount = 1, Size = 60 << 20, LastScanned = DateTime.UtcNow });
            db.FileRecords.Add(new() { FilePath = Path.Combine(_root + "-2", "torrents", "else.mkv"), Identity = "3:2", HardlinkCount = 1, Size = 60 << 20, LastScanned = DateTime.UtcNow });
            db.SaveChanges();
        }
        var found = await new UnknownFiles(factory, Mock.Of<IQbittorrentClient>(), Mock.Of<IFileScannerService>(), NullLogger<UnknownFiles>.Instance).LoadAsync();
        Assert.Equal(["both too.mkv|both.mkv", "listed.mkv", "share.mkv|share.mkv"], found.Select(f => string.Join("|", f.Paths.Select(Path.GetFileName).Order(StringComparer.Ordinal))).Order(StringComparer.Ordinal));
        Assert.All(found, f => Assert.Equal(60, f.Size));
    }

    [Fact]
    public async Task DeletesAnUnknownFile_ButNothingWhenInDoubt()
    {
        var known = Write("torrents/movies/known.mkv");
        var (loose, episode) = (Write("torrents/movies/loose.mkv"), Write("torrents/tv/Show.S01/e1.mkv"));
        using var factory = TestDbContextFactory.CreateSqliteFile(Path.Combine(_data, "test.db"));
        void Change(Action<AppDbContext> change)
        {
            using var db = factory.CreateDbContext();
            change(db);
            db.SaveChanges();
        }
        Change(db =>
        {
            var config = db.AppConfigs.Single();
            (config.RootScanFolder, config.FileScannerLastSync, config.PlexLastSync) = (_root, DateTime.UtcNow, DateTime.UtcNow);
            db.QbittorrentInstances.Add(new() { Id = 1, Name = "main", Url = "http://q1", LastSync = DateTime.UtcNow });
            db.TorrentRecords.Add(new() { QbittorrentInstanceId = 1, Hash = "aa", Name = "known.mkv", SavePath = "/dl", ContentPath = "/dl/known.mkv" });
            foreach (var path in new[] { known, loose, episode })
                db.FileRecords.Add(new() { FilePath = path, Identity = Id(path), HardlinkCount = 1, Size = 60L * 1024 * 1024, Allocated = 1 });
        });
        var torrents = new List<QbitTorrentItem>();
        var qbit = new Mock<IQbittorrentClient>();
        qbit.Setup(q => q.GetTorrentsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => torrents);
        var scanner = new Mock<IFileScannerService>();
        var service = new UnknownFiles(factory, qbit.Object, scanner.Object, NullLogger<UnknownFiles>.Instance);
        Assert.Equal(["e1.mkv", "loose.mkv"], (await service.LoadAsync()).Select(f => f.Name).Order());

        async Task Refused(string why, params string[] paths)
        {
            Assert.Contains(why, (await Assert.ThrowsAsync<DeletionStoppedException>(() => service.DeleteAsync(paths))).Message);
            Assert.True(File.Exists(known) && File.Exists(loose) && File.Exists(episode));
        }

        // The scan has another size.
        await Refused("changed", loose);
        Change(db => { foreach (var file in db.FileRecords) file.Size = new FileInfo(file.FilePath).Length; });
        // Such small files are never listed, so make them count.
        foreach (var path in new[] { known, loose, episode })
        {
            using (var stream = File.OpenWrite(path)) stream.SetLength(51L * 1024 * 1024);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-5));
        }
        Change(db => { foreach (var file in db.FileRecords) file.Size = 51L * 1024 * 1024; });

        await Refused("uses known.mkv now", loose, known);
        torrents.Add(new() { Name = "loose.mkv" });
        await Refused("uses loose.mkv now", episode, loose);
        torrents.Clear();
        qbit.Setup(q => q.LoginAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException(HttpRequestError.ConnectionError));
        await Refused("Can't reach qBittorrent", loose);
        qbit.Setup(q => q.LoginAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("");
        Change(db => db.AppConfigs.Single().PlexLastSync = DateTime.UtcNow.AddHours(-2));
        await Refused("Plex did not sync", loose);
        Change(db => db.AppConfigs.Single().PlexLastSync = DateTime.UtcNow);
        File.SetLastWriteTimeUtc(loose, DateTime.UtcNow);
        await Refused("changed in the last day", episode, loose);
        File.SetLastWriteTimeUtc(loose, DateTime.UtcNow.AddDays(-5));

        // Someone kept it on another page.
        var row = Assert.Single((await service.LoadAsync()).Single(f => f.Name == "loose.mkv").KeepRows);
        await Parts.Policies(factory).KeepAsync([row], null);
        await Refused("loose.mkv is kept now", episode, loose);
        await Parts.Policies(factory).UnkeepAsync([row], true);

        var steps = new List<FileStep>();
        await service.DeleteAsync([loose, episode], steps.Add);
        Assert.StartsWith("Checking qBittorrent", steps[0].Text);
        Assert.Equal([known], Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
        // The empty folder of the release goes, the folder of all downloads stays.
        Assert.False(Directory.Exists(Path.GetDirectoryName(episode)));
        Assert.True(Directory.Exists(Path.Combine(_root, "torrents", "tv")));
        scanner.Verify(s => s.UpdateFilesAsync(It.Is<IReadOnlyCollection<string>>(p => p.Count == 2), It.IsAny<CancellationToken>()), Times.Once);
    }
}
