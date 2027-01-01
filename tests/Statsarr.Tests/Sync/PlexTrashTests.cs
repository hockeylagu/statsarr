using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Sync;

public class PlexTrashTests : IDisposable
{
    private readonly TestDbContextFactory _factory = TestDbContextFactory.CreateSqlite();
    private readonly string _root = Directory.CreateTempSubdirectory("statsarr-trash").FullName;
    private readonly Mock<IPlexClient> _client = new();
    private readonly Mock<IPlexService> _plex = new();
    private readonly GoneFiles _gone;

    public PlexTrashTests()
    {
        _gone = new GoneFiles(_factory);
        using var db = Db();
        var config = db.AppConfigs.Single();
        (config.PlexUrl, config.PlexToken) = ("http://plex", "token");
        db.PlexLibraryRecords.AddRange(
            new() { LibraryKey = "1", Title = "Movies", Type = "movie", Folders = "/data/movies\n/data/movies-4k" },
            new() { LibraryKey = "2", Title = "TV", Type = "show", Folders = "/data/tv" });
        db.PlexShowRecords.Add(new() { PlexKey = "s", Title = "Show", LibraryKey = "2", TvdbId = 7 });
        db.SaveChanges();
        // Statsarr sees /data of Plex as media.
        Movie("Up", "movies/Up (2009)/up.mkv", 10);
        Movie("Heat", "movies-4k/Heat (1995)/heat.2160p.REPACK.mkv", 20);
        Episode(1, "tv/Show/Season 1/one.mkv", 30);
    }

    private AppDbContext Db() => _factory.CreateDbContext();
    private string Disk(string path) => Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_root, true);
    }

    private void OnDisk(string path, long size, bool scanned = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Disk(path))!);
        File.WriteAllBytes(Disk(path), new byte[size]);
        if (scanned) Scanned(path, size);
    }

    private void Scanned(string path, long size)
    {
        using var db = Db();
        db.FileRecords.Add(new() { FilePath = Disk(path), Size = size, Identity = path, HardlinkCount = 1, Allocated = 4096 });
        db.SaveChanges();
    }

    private void Movie(string title, string path, long size, bool onDisk = true, bool scanned = true)
    {
        if (onDisk) OnDisk("media/" + path, size, scanned);
        using var db = Db();
        var movie = db.PlexMovieRecords.SingleOrDefault(m => m.Title == title)
            ?? db.PlexMovieRecords.Add(new() { PlexKey = title, Title = title, Year = 2000, LibraryKey = "1" }).Entity;
        movie.MediaFiles.Add(new() { FilePath = "/data/" + path, Size = size });
        db.SaveChanges();
    }

    private void Episode(int number, string path, long size, bool onDisk = true)
    {
        if (onDisk) OnDisk("media/" + path, size);
        using var db = Db();
        db.PlexEpisodeRecords.Add(new() { PlexKey = $"e{number}", ShowPlexKey = "s", Title = "x", SeasonNumber = 1, EpisodeNumber = number, LibraryKey = "2", MediaFiles = [new() { FilePath = "/data/" + path, Size = size }] });
        db.SaveChanges();
    }

    private Task<List<GoneFile>> ListAsync() => new MissingFiles(_factory).LoadGoneAsync();

    private async Task<List<GoneFile>> CheckAsync()
    {
        await _gone.CheckAsync();
        return await ListAsync();
    }

    [Fact]
    public async Task OnlyFilesThatLeftTheDiskAreGone()
    {
        Movie("Heat", "movies-4k/Heat (1995)/heat.2160p.mkv", 21, onDisk: false);
        Movie("New", "movies/New (2026)/new.mkv", 22, scanned: false);
        // Two episodes in one file, and the folder went with it.
        Episode(2, "tv/Show/Season 2/two.mkv", 31, onDisk: false);
        Episode(3, "tv/Show/Season 2/two.mkv", 31, onDisk: false);

        var gone = await CheckAsync();

        Assert.Equal([("Heat", "4K"), ("Show", "S01E02E03")], gone.Select(g => (g.Title, g.What)));
        Assert.Equal("1 movie · 2 episodes", GoneFile.Summary(gone));

        // It came back.
        OnDisk("media/movies-4k/Heat (1995)/heat.2160p.mkv", 21, scanned: false);
        Assert.Equal("Show", Assert.Single(await CheckAsync()).Title);
    }

    [Fact]
    public async Task AGoneFileSaysWhenItWasReplaced()
    {
        const string old = "heat.2160p.mkv";
        Movie("Heat", "movies-4k/Heat (1995)/" + old, 21, onDisk: false);
        var day = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        using (var db = Db())
        {
            db.PlexMovieRecords.Single(m => m.Title == "Heat").TmdbId = 1;
            var movie = new RadarrMovieRecord { RadarrMovieId = 1, Title = "Heat", TmdbId = 1 };
            // Another movie can have a file with the same name.
            var other = new RadarrMovieRecord { RadarrMovieId = 2, Title = "Other", TmdbId = 2 };
            db.RadarrInstances.Add(new() { Name = "radarr", Url = "http://radarr", ApiKey = "key", MovieRecords = [movie, other], HistoryRecords =
            [
                new() { RadarrHistoryId = 1, RadarrMovieRecord = movie, EventType = "movieFileDeleted", DeleteReason = ArrHistory.Upgrade, SourcePath = "/movies/Heat (1995)/" + old, Date = day },
                new() { RadarrHistoryId = 2, RadarrMovieRecord = other, EventType = "movieFileDeleted", DeleteReason = ArrHistory.Upgrade, SourcePath = "/movies/Other/" + old, Date = day.AddDays(1) }
            ] });
            db.SaveChanges();
        }

        Assert.Equal(day, Assert.Single(await CheckAsync()).ReplacedAt);
    }

    [Fact]
    public async Task ComparingWithTheScanKeepsWhatTheDiskSaid()
    {
        Movie("Heat", "movies-4k/Heat (1995)/heat.2160p.mkv", 21, onDisk: false);
        await _gone.CompareAsync();
        // It is missing from the scan, but only the disk can tell that it is not just new.
        Assert.Empty(await ListAsync());

        Assert.Single(await CheckAsync());
        OnDisk("media/movies-4k/Heat (1995)/heat.2160p.mkv", 21, scanned: false);
        await _gone.CompareAsync();
        // Still listed, so the disk was not read.
        Assert.Single(await ListAsync());

        Scanned("media/movies-4k/Heat (1995)/heat.2160p.mkv", 21);
        await _gone.CompareAsync();
        Assert.Empty(await ListAsync());
    }

    [Fact]
    public async Task MatchingComparesAgainOnlyAfterTheFilesChanged()
    {
        Movie("Heat", "movies-4k/Heat (1995)/heat.2160p.mkv", 21, onDisk: false);
        Assert.Single(await CheckAsync());
        await _gone.CompareChangesAsync();
        Assert.Single(await ListAsync());

        // A new file of the scan.
        Scanned("media/movies-4k/Heat (1995)/heat.2160p.mkv", 21);
        await _gone.CompareChangesAsync();
        Assert.Empty(await ListAsync());
        await _gone.CompareChangesAsync();

        // The scan lost all files, so nothing is known about this one.
        Movie("Alien", "movies/Alien (1979)/alien.mkv", 23, onDisk: false);
        Assert.Single(await CheckAsync());
        using (var db = Db())
        {
            db.FileRecords.RemoveRange(db.FileRecords);
            db.SaveChanges();
        }
        await _gone.CompareChangesAsync();
        Assert.Empty(await ListAsync());
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task SyncAllLooksOnTheDiskOnlyWithAScan(bool scanFiles, int found)
    {
        Movie("Heat", "movies-4k/Heat (1995)/heat.2160p.mkv", 21, onDisk: false);
        await Parts.Sync(_plex.Object, gone: _gone).SyncAllAsync(scanFiles: scanFiles);
        Assert.Equal(found, (await ListAsync()).Count);
    }

    [Fact]
    public async Task AFileScanLooksOnTheDisk()
    {
        Movie("Heat", "movies-4k/Heat (1995)/heat.2160p.mkv", 21, onDisk: false);
        using (var db = Db())
        {
            db.AppConfigs.Single().RootScanFolder = _root;
            db.SaveChanges();
        }
        using var provider = new ServiceCollection().AddScoped(_ => Db()).AddSingleton(_gone).BuildServiceProvider();
        await Parts.Scanner(provider).ScanFromConfigAsync();
        Assert.Equal("Heat", Assert.Single(await ListAsync()).Title);
    }

    [Fact]
    public async Task ACopyInTheDownloadsDoesNotCountAsTheFile()
    {
        Movie("Heat", "movies-4k/Heat (1995)/heat.2160p.mkv", 21, onDisk: false);
        OnDisk("torrents/movies-4k/heat.2160p.mkv", 21);

        var file = Assert.Single(await CheckAsync());
        Assert.Equal((Disk("torrents/movies-4k/heat.2160p.mkv"), 4096L, false), (file.Copy, file.CopyBytes, file.CopySeeds));
        Assert.Equal("torrents/movies-4k", file.CopyFolder);

        using (var db = Db())
        {
            db.QbittorrentInstances.Add(new() { Id = 1, Name = "q", Url = "http://q" });
            db.TorrentRecords.Add(new() { Id = 1, QbittorrentInstanceId = 1, Hash = "h", Name = "heat", State = "stalledUP" });
            db.TorrentFileRecords.Add(new() { TorrentRecordId = 1, TorrentHash = "h", Name = "heat.2160p.mkv", Size = 21 });
            db.SaveChanges();
        }
        file = Assert.Single(await ListAsync());
        Assert.Equal((0L, true), (file.CopyBytes, file.CopySeeds));

        // The copy was deleted since the last scan.
        using (var db = Db())
        {
            foreach (var copy in db.FileRecords) copy.LastScanned = FileRecord.Gone;
            db.SaveChanges();
        }
        Assert.Null(Assert.Single(await ListAsync()).Copy);
    }

    [Fact]
    public async Task AFolderThatIsNotInViewSaysNothingAboutItsFiles()
    {
        Movie("Heat", "movies-4k/Heat (1995)/heat.2160p.mkv", 21, onDisk: false);
        Directory.Delete(Disk("media/movies-4k"), true);
        Directory.CreateDirectory(Disk("media/movies-4k"));

        Assert.Equal(["2"], await _gone.CheckAsync());
        Assert.Empty(await ListAsync());
    }

    [Fact]
    public async Task NothingIsGoneWithoutAScanOrTheFoldersOfPlex()
    {
        Movie("Heat", "movies-4k/Heat (1995)/heat.2160p.mkv", 21, onDisk: false);
        using (var db = Db())
        {
            foreach (var library in db.PlexLibraryRecords) library.Folders = null;
            db.SaveChanges();
        }
        Assert.Empty(await _gone.CheckAsync());
        Assert.Empty(await ListAsync());

        using (var db = Db())
        {
            db.PlexMovieFileRecords.First().IsGone = true;
            db.FileRecords.RemoveRange(db.FileRecords);
            db.SaveChanges();
        }
        Assert.Empty(await CheckAsync());
    }

    private Task<int> EmptyAsync() => new PlexTrash(_factory, _client.Object, _plex.Object, _gone, Mock.Of<IMediaMatchingService>(),
        new SyncMonitor(NullLogger<SyncMonitor>.Instance), NullLogger<PlexTrash>.Instance).EmptyAsync();

    [Fact]
    public async Task EmptiesOnlyTheLibrariesWithGoneFilesAndReadsPlexAgain()
    {
        Movie("Heat", "movies-4k/Heat (1995)/heat.2160p.mkv", 21, onDisk: false);

        Assert.Equal(1, await EmptyAsync());

        _client.Verify(c => c.EmptyTrashAsync(It.Is<PlexServer>(s => s.Token == "token"), "1", It.IsAny<CancellationToken>()), Times.Once);
        _client.VerifyNoOtherCalls();
        _plex.Verify(p => p.SyncPlexDataAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task EmptiesNothingWhenADriveIsNotConnected()
    {
        Movie("Heat", "movies-4k/Heat (1995)/heat.2160p.mkv", 21, onDisk: false);
        Assert.Single(await CheckAsync());
        // The other folder of the same library.
        Directory.Delete(Disk("media/movies"), true);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(EmptyAsync);

        Assert.Contains("Movies", error.Message);
        _client.VerifyNoOtherCalls();
    }
}
