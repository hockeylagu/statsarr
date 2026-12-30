using System.Runtime.InteropServices;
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

public sealed class FileWatcherTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("statsarr-watch").FullName;
    private readonly string _data = Directory.CreateTempSubdirectory("statsarr-watch-db").FullName;
    private readonly TestDbContextFactory _factory;
    private readonly ServiceProvider _provider;
    private readonly FileScannerService _scanner;
    private FileWatcher _watcher;

    public FileWatcherTests()
    {
        _factory = TestDbContextFactory.CreateSqliteFile(Path.Combine(_data, "test.db"));
        using (var db = _factory.CreateDbContext())
        {
            db.AppConfigs.Single().RootScanFolder = _root;
            db.SaveChanges();
        }
        var config = new Mock<IAppConfigService>();
        config.Setup(c => c.GetConfigAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Config);
        _provider = new ServiceCollection().AddScoped(_ => _factory.CreateDbContext()).AddSingleton(new GoneFiles(_factory))
            .AddSingleton<IFileScannerService>(p => new FileScannerService(NullLogger<FileScannerService>.Instance, p.GetRequiredService<IServiceScopeFactory>()))
            .AddSingleton(config.Object).BuildServiceProvider();
        _scanner = (FileScannerService)_provider.GetRequiredService<IFileScannerService>();
        _watcher = NewWatcher();
    }

    public void Dispose()
    {
        _watcher.Dispose();
        _provider.Dispose();
        _factory.Dispose();
        Directory.Delete(_root, true);
        Directory.Delete(_data, true);
    }

    private FileWatcher NewWatcher() => new(_provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<FileWatcher>.Instance) { Quiet = TimeSpan.Zero, Settled = TimeSpan.Zero };

    private AppConfig Config()
    {
        using var db = _factory.CreateDbContext();
        return db.AppConfigs.Single();
    }

    private string At(string path) => Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string path, int size = 10)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(path))!);
        File.WriteAllBytes(At(path), new byte[size]);
    }

    private void Link(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(to))!);
        Assert.True(OperatingSystem.IsWindows() ? CreateHardLink(At(to), At(from), 0) : link(At(from), At(to)) == 0);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool CreateHardLink(string name, string existing, nint security);
    [DllImport("libc")] private static extern int link(string existing, string name);

    private List<string> Stored()
    {
        using var db = _factory.CreateDbContext();
        return db.FileRecords.ToList().Select(f => $"{Path.GetRelativePath(_root, f.FilePath).Replace('\\', '/')} {f.Size} x{f.HardlinkCount}").Order(StringComparer.Ordinal).ToList();
    }

    private List<string> Folders()
    {
        using var db = _factory.CreateDbContext();
        return db.DirectoryRecords.ToList().Select(d => Path.GetRelativePath(_root, d.FullPath).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();
    }

    // The system tells about a change a moment later.
    private async Task UntilAsync(params string[] expected)
    {
        for (var i = 0; i < 100 && !Stored().SequenceEqual(expected); i++)
        {
            await Task.Delay(50);
            await _watcher.LookAsync(DateTime.UtcNow, default);
        }
        Assert.Equal(expected, Stored());
    }

    private async Task StartAsync()
    {
        await _scanner.ScanFromConfigAsync();
        await _watcher.LookAsync(DateTime.UtcNow, default);
        Assert.True(_watcher.IsCurrent);
    }

    [Fact]
    public async Task FollowsWhatIsAddedLinkedMovedAndDeleted()
    {
        Write("downloads/a.mkv");
        await StartAsync();

        Write("downloads/b.mkv", 20);
        await UntilAsync("downloads/a.mkv 10 x1", "downloads/b.mkv 20 x1");
        Link("downloads/a.mkv", "tv/Show/a.mkv");
        await UntilAsync("downloads/a.mkv 10 x2", "downloads/b.mkv 20 x1", "tv/Show/a.mkv 10 x2");
        Directory.Move(At("tv/Show"), At("tv/Show (2020)"));
        await UntilAsync("downloads/a.mkv 10 x2", "downloads/b.mkv 20 x1", "tv/Show (2020)/a.mkv 10 x2");
        Assert.Equal([".", "downloads", "tv", "tv/Show (2020)"], Folders());
        File.Delete(At("downloads/a.mkv"));
        await UntilAsync("downloads/b.mkv 20 x1", "tv/Show (2020)/a.mkv 10 x1");
        Directory.Delete(At("tv"), true);
        await UntilAsync("downloads/b.mkv 20 x1");
        Assert.Equal([".", "downloads"], Folders());
    }

    [Fact]
    public async Task AfterARestartFindsOnlyWhatChanged()
    {
        Write("a.mkv");
        Write("b.mkv");
        await StartAsync();
        _watcher.Dispose();
        var scannedAt = Config().FileScannerLastSync;

        Link("a.mkv", "tv/a.mkv");
        File.Delete(At("b.mkv"));
        _watcher = NewWatcher();
        await UntilAsync("a.mkv 10 x2", "tv/a.mkv 10 x2");

        Assert.True(_watcher.IsCurrent);
        Assert.Equal(scannedAt, Config().FileScannerLastSync);
        Assert.True(Config().FilesAsOf > scannedAt);
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(7, true)]
    public async Task ScansAgainOnlyAfterALongTimeOff(int hours, bool scans)
    {
        Write("a.mkv");
        await _scanner.ScanFromConfigAsync();
        var now = DateTime.UtcNow;
        using (var db = _factory.CreateDbContext())
        {
            var config = db.AppConfigs.Single();
            (config.FileScannerLastSync, config.FilesWatchedAt) = (now.AddDays(-3), now.AddHours(-hours));
            db.SaveChanges();
        }
        await _watcher.LookAsync(now, default);
        Assert.True(_watcher.IsCurrent);
        Assert.Equal(scans, Config().FileScannerLastSync > now.AddDays(-1));
    }

    [Fact]
    public async Task ADriveThatIsNotConnectedChangesNothing()
    {
        Write("a.mkv");
        await _scanner.ScanFromConfigAsync();
        File.Delete(At("a.mkv"));
        await _watcher.LookAsync(DateTime.UtcNow, default);
        Assert.False(_watcher.IsCurrent);
        Assert.Equal(["a.mkv 10 x1"], Stored());
    }

    [Fact]
    public async Task WaitsForTheFirstScan()
    {
        Write("a.mkv");
        await _watcher.LookAsync(DateTime.UtcNow, default);
        Assert.False(_watcher.IsCurrent);
        await StartAsync();
        Assert.Single(Stored());
    }

    [Fact]
    public async Task FindsWhatWasNotTold_AlsoAfterAScan()
    {
        Write("a.mkv");
        await StartAsync();
        await _scanner.ScanFromConfigAsync();

        // As when too much happens at once.
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        ((FileSystemWatcher)typeof(FileWatcher).GetField("_watcher", hidden)!.GetValue(_watcher)!).EnableRaisingEvents = false;
        Write("b.mkv", 20);
        typeof(FileWatcher).GetField("_compare", hidden)!.SetValue(_watcher, true);
        await UntilAsync("a.mkv 10 x1", "b.mkv 20 x1");
    }

    [Fact]
    public void TheTopOfADriveHoldsItsFiles()
    {
        var top = Path.GetPathRoot(_root)!;
        Assert.True(FileScannerService.IsUnder(top, _root));
        Assert.True(FileScannerService.IsUnder(_root, At("a.mkv")));
        Assert.False(FileScannerService.IsUnder(_root, _root + "-2"));
    }

    [Fact]
    public async Task ASmallerRootFolderIsScannedAgain()
    {
        foreach (var name in new[] { "a", "b", "c" }) Write($"media/{name}.mkv");
        Write("torrents/d.mkv");
        await StartAsync();
        void SetRoot(string root)
        {
            using var db = _factory.CreateDbContext();
            db.AppConfigs.Single().RootScanFolder = root;
            db.SaveChanges();
        }
        SetRoot(At("media"));

        // A change that comes before that scan leaves the old files out too.
        Write("media/e.mkv");
        await _scanner.UpdateFilesAsync([At("media/e.mkv")]);
        Assert.Equal(["media/a.mkv 10 x1", "media/b.mkv 10 x1", "media/c.mkv 10 x1", "media/e.mkv 10 x1"], Stored());

        SetRoot(_root);
        await _scanner.ScanFromConfigAsync();
        SetRoot(At("media"));
        var before = Config().FileScannerLastSync;
        await _watcher.LookAsync(DateTime.UtcNow, default);
        Assert.True(_watcher.IsCurrent);
        Assert.True(Config().FileScannerLastSync > before);
        Assert.Equal(["media"], Folders());
        Write("media/f.mkv");
        await UntilAsync("media/a.mkv 10 x1", "media/b.mkv 10 x1", "media/c.mkv 10 x1", "media/e.mkv 10 x1", "media/f.mkv 10 x1");
    }

    [Fact]
    public async Task ADownloadIsReadOnceItStopsGrowing()
    {
        Write("a.mkv");
        await StartAsync();
        Write("b.mkv", 20);
        await Task.Delay(300);
        await _watcher.LookAsync(DateTime.UtcNow, default);
        Write("b.mkv", 30);
        await _watcher.LookAsync(DateTime.UtcNow, default);
        Assert.Single(Stored());
        await UntilAsync("a.mkv 10 x1", "b.mkv 30 x1");
    }

    [Fact]
    public async Task ADeletedFileThatPlexStillListsIsGoneWithoutAScan()
    {
        Write("movies/A/a.mkv");
        Write("movies/B/b.mkv", 20);
        using (var db = _factory.CreateDbContext())
        {
            db.PlexLibraryRecords.Add(new() { LibraryKey = "1", Title = "Movies", Type = "movie", Folders = "/plex/movies" });
            db.PlexMovieRecords.AddRange(
                new() { PlexKey = "a", Title = "A", LibraryKey = "1", MediaFiles = [new() { FilePath = "/plex/movies/A/a.mkv", Size = 10 }] },
                new() { PlexKey = "b", Title = "B", LibraryKey = "1", MediaFiles = [new() { FilePath = "/plex/movies/B/b.mkv", Size = 20 }] });
            db.SaveChanges();
        }
        await StartAsync();
        File.Delete(At("movies/B/b.mkv"));
        await UntilAsync("movies/A/a.mkv 10 x1");
        using var check = _factory.CreateDbContext();
        Assert.Equal("/plex/movies/B/b.mkv", Assert.Single(check.PlexMovieFileRecords.Where(f => f.IsGone).ToList()).FilePath);
    }

    [Fact]
    public async Task SyncAllScansOnlyWhenTheChangesAreNotFollowed()
    {
        Write("a.mkv");
        var scanner = new Mock<IFileScannerService>();
        Task SyncAsync() => new SynchronizationService(Mock.Of<IPlexService>(), Mock.Of<IRadarrService>(), Mock.Of<ISonarrService>(), Mock.Of<IQbittorrentService>(),
            Mock.Of<ITautulliService>(), Mock.Of<ISeerService>(), NullLogger<SynchronizationService>.Instance, fileScanner: scanner.Object, fileWatcher: _watcher).SyncAllAsync(scanFiles: true);
        await SyncAsync();
        scanner.Verify(s => s.ScanFromConfigAsync(It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()), Times.Once);
        await StartAsync();
        await SyncAsync();
        scanner.Verify(s => s.ScanFromConfigAsync(It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    // The scan is due at 11:00. Radarr looks in its folders at 10:05 every day, and Plex starts its maintenance at 2:00.
    [InlineData(true, 2, "2026-12-31 10:10")]
    [InlineData(false, 2, "2026-12-31 02:30")]
    [InlineData(false, null, "2026-12-30 11:00")]
    public async Task TheWeeklyScanWaitsForAnotherApp(bool rescans, int? plexHour, string expected)
    {
        using (var db = _factory.CreateDbContext())
        {
            var config = db.AppConfigs.Single();
            (config.PlexUrl, config.PlexToken) = ("http://plex", "token");
            db.RadarrInstances.Add(new() { Name = "r", Url = "http://r", ApiKey = "k" });
            db.SaveChanges();
        }
        var radarr = new Mock<IRadarrClient>();
        radarr.Setup(r => r.GetNextRescanAsync("http://r", "k", It.IsAny<CancellationToken>())).ReturnsAsync(rescans ? new DateTime(2026, 12, 30, 10, 5, 0, DateTimeKind.Utc) : null);
        var plex = new Mock<IPlexClient>();
        plex.Setup(p => p.GetMaintenanceHourAsync(It.IsAny<PlexServer>(), It.IsAny<CancellationToken>())).ReturnsAsync(plexHour);
        var at = await new ScanTiming(_factory, radarr.Object, plex.Object, NullLogger<ScanTiming>.Instance)
            .AfterAsync(new DateTime(2026, 12, 30, 11, 0, 0, DateTimeKind.Utc), TimeZoneInfo.Utc);
        Assert.Equal(expected, at.ToString("yyyy-MM-dd HH:mm"));
    }

    [Fact]
    public async Task AMovedFileNeverLooksFreed()
    {
        Write("movies/Up/up.mkv");
        Write("movies/other.mkv");
        await _scanner.ScanFromConfigAsync();
        _watcher.Dispose();
        _watcher = new(_provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<FileWatcher>.Instance) { Quiet = TimeSpan.Zero, Settled = TimeSpan.FromMinutes(1) };
        var now = DateTime.UtcNow;
        await _watcher.LookAsync(now, default);

        Directory.CreateDirectory(At(".RecycleBin"));
        Directory.Move(At("movies/Up"), At(".RecycleBin/Up"));
        await Task.Delay(500);
        for (var step = 1; step <= 12; step++)
        {
            await _watcher.LookAsync(now.AddSeconds(step * 20), default);
            Assert.Contains(Stored(), p => p.Contains("up.mkv"));
        }
        Assert.Equal([".RecycleBin/Up/up.mkv 10 x1", "movies/other.mkv 10 x1"], Stored());
    }
}
