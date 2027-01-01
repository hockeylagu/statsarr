using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Storage;

public class AllocationVerifierTests
{
    private const string Root = @"\\SERVER\data";

    private static MatchedMediaEntry Movie(string path, long size = 100, TorrentRecord? torrent = null) => new()
    {
        FileName = path,
        Status = MatchStatus.PlexOnly,
        PlexMovie = new PlexMovieRecord { PlexKey = path, AddedAt = DateTime.UtcNow.AddYears(-3) },
        PlexFile = new PlexMovieFileRecord { FilePath = path, Size = size },
        Torrent = torrent
    };

    private static TorrentRecord Torrent(string hash) => new() { Hash = hash, Name = hash, SavePath = "/data/torrents/movies" };

    private static int _id;
    private static FileRecord File(string path, string identity, int links = 1, long size = 100, long allocated = 4096) =>
        new() { Id = ++_id, FilePath = Root + path.Replace('/', '\\'), Identity = identity, HardlinkCount = links, Size = size, Allocated = allocated };

    private static void Assign(List<MatchedMediaEntry> entries, List<FileRecord> scanned, params (string Hash, string Name)[] torrentFiles) =>
        AllocationVerifier.Assign(entries, Index(entries, scanned, torrentFiles.Select(t => AppPath.Torrent(Torrent(t.Hash), t.Name, 100))), torrentFiles.ToLookup(t => (0, t.Hash), t => AppPath.Torrent(Torrent(t.Hash), t.Name, 100)));

    private static AllocationVerifier.ScanIndex Index(List<MatchedMediaEntry> entries, List<FileRecord> scanned, IEnumerable<AppPath>? torrentFiles = null)
    {
        var files = entries.SelectMany(e => e.GroupedEntries.DefaultIfEmpty(e)).Select(l => l.PlexFile is { } file ? AppPath.Plex(file.FilePath, file.Size) : AppPath.Torrent(l.Torrent!, l.TorrentFile!.Name, l.TorrentFile.Size));
        return new(scanned, AppFolders.Learn(files.Concat(torrentFiles ?? []), scanned.Select(f => (f.FilePath, f.Size))));
    }

    [Fact]
    public void FindsTheFileUnderAnotherRoot()
    {
        var movie = Movie("/data/movies/Up (2009)/up.mkv");
        Assign([movie], [File("/media/movies/Up (2009)/up.mkv", "1"), File("/media/movies-4k/Other/up.mkv", "2")]);
        Assert.Equal(4096L, movie.VerifiedBytes);

        // The file was replaced since the scan.
        var replaced = Movie("/data/movies/Up (2009)/up.mkv", size: 200);
        Assign([replaced], [File("/media/movies/Up (2009)/up.mkv", "1")]);
        Assert.Null(replaced.VerifiedBytes);
    }

    [Fact]
    public void CountsAFileSharedWithItsOwnTorrent()
    {
        var movie = Movie("/data/movies/Up/up.mkv", torrent: Torrent("h1"));
        List<FileRecord> files = [File("/media/movies/Up/up.mkv", "1", 2), File("/torrents/movies/Up.Release/Up.Release.mkv", "1", 2)];

        Assign([movie], files, ("h1", "Up.Release/Up.Release.mkv"));
        Assert.Equal(4096L, movie.VerifiedBytes);

        // Without that torrent, deleting the movie frees nothing.
        Assign([movie], files, ("h1", "Something.Else.mkv"));
        Assert.Null(movie.VerifiedBytes);
    }

    [Fact]
    public void NeedsEveryLinkToBeKnown()
    {
        var movie = Movie("/data/movies/Up/up.mkv");
        Assign([movie], [File("/media/movies/Up/up.mkv", "1", links: 2)]);
        Assert.Null(movie.VerifiedBytes);
    }

    [Fact]
    public void ExcludesFilesAndTorrentsOfOtherTitles()
    {
        var a = Movie("/data/movies/A/a.mkv");
        var b = Movie("/data/movies-french/A/a.mkv");
        Assign([a, b], [File("/media/movies/A/a.mkv", "1", 2), File("/media/movies-french/A/a.mkv", "1", 2)]);
        Assert.Null(a.VerifiedBytes);
        Assert.Null(b.VerifiedBytes);

        var pack = Torrent("pack");
        var one = Movie("/data/movies/One/one.mkv", torrent: pack);
        var two = Movie("/data/movies/Two/two.mkv", torrent: pack);
        List<FileRecord> files = [File("/media/movies/One/one.mkv", "1", 2), File("/torrents/movies/Pack/1.mkv", "1", 2),
            File("/media/movies/Two/two.mkv", "2", 2), File("/torrents/movies/Pack/2.mkv", "2", 2)];
        Assign([one, two], files, ("pack", "Pack/1.mkv"), ("pack", "Pack/2.mkv"));
        Assert.Null(one.VerifiedBytes);

        var group = new MatchedMediaEntry { IsSeasonGroup = true, GroupedEntries = [one, two] };
        Assign([group], files, ("pack", "Pack/1.mkv"), ("pack", "Pack/2.mkv"));
        Assert.Equal(8192L, group.VerifiedBytes);
    }

    [Fact]
    public void ChecksUnlinkedDownloads()
    {
        MatchedMediaEntry Download(string hash) => new()
        {
            FileName = hash, Status = MatchStatus.QbitOnly, Torrent = Torrent(hash), TorrentFile = new TorrentFileRecord { TorrentHash = hash, Name = "Old/old.mkv", Size = 100 }
        };
        var alone = Download("h1");
        Assign([alone], [File("/torrents/movies/Old/old.mkv", "1")], ("h1", "Old/old.mkv"));
        Assert.Equal(4096L, alone.VerifiedBytes);

        var shared = Download("h1");
        Assign([shared], [File("/torrents/movies/Old/old.mkv", "1", 2), File("/media/movies/Old/kept.mkv", "1", 2)], ("h1", "Old/old.mkv"));
        Assert.Null(shared.VerifiedBytes);
    }

    [Fact]
    public void PlatformAllocationReadsRealFile()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;

        var path = typeof(AllocationVerifierTests).Assembly.Location;
        var allocation = AllocationVerifier.Inspect(path);

        Assert.NotNull(allocation);
        Assert.Equal(new FileInfo(path).Length, allocation.Size);
        Assert.True(allocation.Links > 0);
    }

    private static MatchedMediaEntry Download(string hash, string name, string state = "stoppedUP") => new()
    {
        FileName = name,
        Status = MatchStatus.QbitOnly,
        Torrent = new TorrentRecord { Hash = hash, Name = name, SavePath = "/data/torrents/movies", State = state, AddedOn = 1_600_000_000 },
        TorrentFile = new TorrentFileRecord { TorrentHash = hash, Name = name, Size = 100 }
    };

    [Fact]
    public void ACrossSeedUnderAnotherNameKeepsItsTitleSeeding()
    {
        var movie = Movie("/data/movies/Up/up.mkv", torrent: Torrent("h1"));
        var crossSeed = Download("h2", "Up.Other.Name.mkv", "stalledUP");
        var copy = Download("h3", "Up.Copy.mkv");
        List<MatchedMediaEntry> entries = [movie, crossSeed, copy];
        List<FileRecord> files =
        [
            File("/media/movies/Up/up.mkv", "1", 3), File("/torrents/movies/Up.Release.mkv", "1", 3),
            File("/torrents/movies/Up.Other.Name.mkv", "1", 3), File("/torrents/movies/Up.Copy.mkv", "2")
        ];

        TitleLinker.LinkSharedFiles(entries, AllocationVerifier.FindSharedFiles(entries, Index(entries, files)));

        Assert.Equal([movie, copy], entries);
        Assert.True(movie.IsSeeding);
        Assert.Equal(["h2"], movie.LinkedTorrents.Select(t => t.Hash));

        // Deleting the title with both of its torrents frees the file once.
        Assign([movie], files, ("h1", "Up.Release.mkv"), ("h2", "Up.Other.Name.mkv"));
        Assert.Equal(4096L, movie.VerifiedBytes);
    }

    [Fact]
    public void TwoUnlinkedDownloadsOfOneFileAreOneEntry()
    {
        var stopped = Download("h1", "Départ.mkv");
        var seeding = Download("h2", "Depart.mkv", "stalledUP");
        List<MatchedMediaEntry> entries = [stopped, seeding];
        TitleLinker.LinkSharedFiles(entries, AllocationVerifier.FindSharedFiles(entries,
            Index(entries, [File("/torrents/movies/Départ.mkv", "1", 2), File("/torrents/movies/Depart.mkv", "1", 2)])));

        Assert.Same(seeding, Assert.Single(entries));
        Assert.Contains(seeding.LinkedTorrents, t => t.Hash == "h1");
    }

    [Fact]
    public void ADownloadWithoutItsFileIsMissing()
    {
        var present = Download("h1", "A.mkv");
        var missing = Download("h2", "B.mkv");
        List<FileRecord> files = [File("/torrents/movies/A.mkv", "1")];
        void Run(List<MatchedMediaEntry> entries, DateTime scannedAt)
        {
            foreach (var e in entries) e.IsMissingOnDisk = false;
            AllocationVerifier.Assign(entries, Index(entries, files), Array.Empty<AppPath>().ToLookup(f => (0, "")), scannedAt);
        }

        Run([present, missing], DateTime.UtcNow);
        Assert.False(present.IsMissingOnDisk);
        Assert.True(missing.IsMissingOnDisk);

        // Added after the scan, or in a folder the scan did not cover.
        Run([present, missing], DateTime.UnixEpoch);
        Assert.False(missing.IsMissingOnDisk);
        Run([missing], DateTime.UtcNow);
        Assert.False(missing.IsMissingOnDisk);
    }

    [Fact]
    public async Task ATorrentWithSeveralSeasonsIsFreedWithTheWholeShow()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var pack = Torrent("pack");
        MatchedMediaEntry Season(int n) => new()
        {
            FileName = $"Show - Season {n:D2}", IsSeasonGroup = true, SeasonNumber = n, Status = MatchStatus.PlexAndSonarr,
            GroupedEntries = [new() { PlexEpisodeFile = new() { FilePath = $"/data/tv/Show/s{n}.mkv", Size = 100 }, Torrent = pack }]
        };
        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Add(new AppConfig { Id = 1, RootScanFolder = Root, FileScannerLastSync = DateTime.UtcNow });
            var stored = db.TorrentRecords.Add(Torrent("pack")).Entity;
            foreach (var n in new[] { 1, 2 })
            {
                db.PlexEpisodeRecords.Add(new() { PlexKey = $"{n}", MediaFiles = [new() { FilePath = $"/data/tv/Show/s{n}.mkv", Size = 100 }] });
                db.FileRecords.AddRange(File($"/media/tv/Show/s{n}.mkv", $"{n}", 2), File($"/torrents/tv/Pack/s{n}.mkv", $"{n}", 2));
                stored.Files.Add(new() { TorrentHash = "pack", Name = $"Pack/s{n}.mkv", Size = 100 });
            }
            await db.SaveChangesAsync();
        }
        List<MatchedMediaEntry> seasons = [Season(1), Season(2)];
        var show = new MatchedMediaEntry { IsSeasonGroup = true, GroupedEntries = seasons.SelectMany(s => s.GroupedEntries).ToList() };

        await new AllocationVerifier(factory, new(factory)).VerifyAsync(seasons, [show], CancellationToken.None);

        Assert.All(seasons, s => Assert.Null(s.VerifiedBytes));
        Assert.Equal(8192L, show.VerifiedBytes);
    }

    [Theory]
    [InlineData("2 links each", 2, 2)]
    [InlineData("All hardlinked", 2, 3)]
    [InlineData("1 of 2 hardlinked", 2, 1)]
    [InlineData("Not hardlinked", 1, 1)]
    [InlineData(null, 1, 1, false)]
    [InlineData("2 links each", 2, 2, false)]
    [InlineData("2 links", 2, null)]
    [InlineData(null, null, null)]
    public async Task SaysWhetherTheFilesAreHardlinked(string? expected, int? first, int? second, bool downloaded = true)
    {
        using var factory = TestDbContextFactory.CreateSqlite();
        using (var db = factory.CreateDbContext())
        {
            var config = db.AppConfigs.Single();
            (config.RootScanFolder, config.FileScannerLastSync) = (Root, DateTime.UtcNow);
            foreach (var (n, links) in new[] { (1, first), (2, second) })
            {
                db.PlexEpisodeRecords.Add(new() { PlexKey = $"{n}", ShowPlexKey = "s", Title = "x", LibraryKey = "2", EpisodeNumber = n, MediaFiles = [new() { FilePath = $"/data/tv/Show/e{n}.mkv", Size = 100 }] });
                if (links is { } count) db.FileRecords.Add(File($"/media/tv/Show/e{n}.mkv", $"{n}", count));
            }
            await db.SaveChangesAsync();
        }
        var season = new MatchedMediaEntry
        {
            IsSeasonGroup = true,
            GroupedEntries = [.. new[] { 1, 2 }.Select(n => new MatchedMediaEntry { FileName = $"e{n}.mkv", PlexEpisodeFile = new() { FilePath = $"/data/tv/Show/e{n}.mkv", Size = 100 }, Torrent = downloaded ? Torrent("pack") : null })]
        };

        var found = await new AllocationVerifier(factory, new(factory)).LinksAsync(season);

        Assert.Equal(expected, found?.Text);
        if (found is { Some: true }) Assert.Equal(["e2.mkv"], found.Alone);
    }

    [Fact]
    public async Task VerifyAsync_NeedsAScan()
    {
        using var factory = TestDbContextFactory.CreateInMemory();
        var verifier = new AllocationVerifier(factory, new(factory));
        var movie = Movie("/data/movies/Up/up.mkv");
        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Add(new AppConfig { Id = 1, RootScanFolder = Root });
            db.PlexMovieRecords.Add(new() { PlexKey = "1", MediaFiles = [new() { FilePath = "/data/movies/Up/up.mkv", Size = 100 }] });
            db.FileRecords.Add(File("/media/movies/Up/up.mkv", "1"));
            await db.SaveChangesAsync();
        }
        await verifier.VerifyAsync([movie], CancellationToken.None);
        Assert.Null(movie.VerifiedBytes);

        using (var db = factory.CreateDbContext())
        {
            db.AppConfigs.Single().FileScannerLastSync = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        await verifier.VerifyAsync([movie], CancellationToken.None);
        Assert.Equal(4096L, movie.VerifiedBytes);
    }
}
