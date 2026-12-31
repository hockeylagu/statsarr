using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Storage;

public sealed class CleanupHistoryTests : IDisposable
{
    private readonly TestDbContextFactory _factory = TestDbContextFactory.CreateInMemory();
    private readonly CleanupHistory _history;

    public CleanupHistoryTests()
    {
        _history = new CleanupHistory(_factory, new(_factory), NullLogger<CleanupHistory>.Instance);
        // What Plex calls /data is /data/media.
        using var db = _factory.CreateDbContext();
        db.PlexMovieRecords.Add(new() { Title = "Up", PlexKey = "1", MediaFiles = [Movie().PlexFile!, Movie(file: "up.4k.mkv").PlexFile!] });
        db.PlexEpisodeRecords.AddRange(new[] { 1, 2 }.SelectMany(n => Season(n).GroupedEntries).Select(e => new PlexEpisodeRecord { PlexKey = e.FileName, MediaFiles = [e.PlexEpisodeFile!] }));
        db.SaveChanges();
    }

    public void Dispose() => _factory.Dispose();

    private const string Library = "/data/media/movies/Up/up.mkv", Download = "/data/torrents/Up.Release.mkv", Other = "/data/media/other.mkv";

    private static MatchedMediaEntry Movie(bool marked = true, string file = "up.mkv", int addedDaysAgo = 900) => new()
    {
        FileName = file, Status = MatchStatus.PlexOnly,
        PlexMovie = new() { Title = "Up", Year = 2009, TmdbId = 5, PlexKey = "1", AddedAt = DateTime.UtcNow.AddDays(-addedDaysAgo) },
        PlexFile = new() { FilePath = $"/data/movies/Up/{file}", Size = 100 },
        RetentionPolicy = marked ? RetentionPolicyType.Delete : RetentionPolicyType.Standard,
        DeletionReasons = [new("unwatched", "Unwatched for 900 days", 50)]
    };

    private static MatchedMediaEntry Leftover(bool marked = false) => new()
    {
        FileName = "Up.Release.mkv", Status = MatchStatus.QbitOnly,
        Torrent = new() { Hash = "h1", Name = "Up.Release", SavePath = "/data/torrents", State = "stoppedUP", CompletionOn = 1 }, TorrentFile = new() { Name = "Up.Release.mkv", Size = 100 },
        RetentionPolicy = marked ? RetentionPolicyType.Delete : RetentionPolicyType.Standard
    };

    private static MatchedMediaEntry Season(int season, bool marked = true, int episodes = 2) => new()
    {
        FileName = $"Friends - Season {season:D2}", IsSeasonGroup = true, SeasonNumber = season, SonarrSeries = new() { Title = "Friends", TvdbId = 7 },
        RetentionPolicy = marked ? RetentionPolicyType.Delete : RetentionPolicyType.Standard,
        GroupedEntries = [.. Enumerable.Range(1, episodes).Select(n => new MatchedMediaEntry
        {
            FileName = $"s{season}e{n}.mkv", PlexEpisode = new() { SeasonNumber = season, EpisodeNumber = n, AddedAt = DateTime.UtcNow.AddYears(-3) },
            PlexEpisodeFile = new() { FilePath = $"/data/tv/s{season}e{n}.mkv", Size = 100 }
        })]
    };

    // The same id for paths that are hardlinks of each other.
    private async Task ScanAsync(params (string Path, string Id)[] files)
    {
        using var db = _factory.CreateDbContext();
        db.FileRecords.RemoveRange(db.FileRecords);
        db.FileRecords.AddRange(files.Append((Path: Other, Id: "other")).Select(f => new FileRecord
        {
            FilePath = f.Path, Identity = f.Id, Size = 100, Allocated = 4096, HardlinkCount = Math.Max(1, files.Count(o => o.Id == f.Id))
        }));
        var config = await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1);
        if (config == null) db.AppConfigs.Add(config = new AppConfig { Id = 1 });
        config.FileScannerLastSync = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    private async Task<CleanedTitle> SingleAsync() => Assert.Single(await _history.GetAsync());

    [Fact]
    public async Task CountsATitleOnceNoFileIsLeft()
    {
        await ScanAsync((Library, "1"), (Download, "1"));
        await _history.UpdateAsync([Movie()]);
        Assert.Empty(await _history.GetAsync()); // Only marked.

        await _history.UpdateAsync([Leftover()]);
        Assert.Equal(CleanedState.WaitingForScan, (await SingleAsync()).State);

        // The torrent still holds the space.
        await ScanAsync((Download, "1"));
        await _history.UpdateAsync([Leftover()]);
        Assert.Equal(CleanedState.StillOnDisk, (await SingleAsync()).State);

        // Marking what is left does not count it twice.
        await _history.UpdateAsync([Leftover(marked: true)]);
        await ScanAsync();
        await _history.UpdateAsync([]);
        var title = await SingleAsync();
        Assert.Equal(("Up", CleanedState.Freed, 4096L, "Unwatched for 900 days"), (title.Title, title.State, title.Bytes, title.Reason));

        // It stays when the movie comes back later.
        await ScanAsync((Library, "9"));
        await _history.UpdateAsync([Movie(marked: false, addedDaysAgo: 0)]);
        Assert.Equal(CleanedState.Freed, (await SingleAsync()).State);
    }

    [Fact]
    public async Task ATitleThatIsStillInAnAppOrWasUnmarkedDoesNotCount()
    {
        await ScanAsync((Library, "1"));
        await _history.UpdateAsync([Movie()]);
        // A disk that is offline: the scan misses the file, but Plex still has the movie.
        await ScanAsync();
        await _history.UpdateAsync([Movie()]);
        Assert.Empty(await _history.GetAsync());

        await _history.UpdateAsync([Movie(marked: false)]);
        await _history.UpdateAsync([]);
        Assert.Empty(await _history.GetAsync());
    }

    [Fact]
    public async Task ABetterFileIsNotACleanup()
    {
        await ScanAsync((Library, "1"));
        await _history.UpdateAsync([Movie()]);
        await ScanAsync(("/data/media/movies/Up/up.4k.mkv", "2"));
        await _history.UpdateAsync([Movie(marked: false, file: "up.4k.mkv", addedDaysAgo: -1)]);
        Assert.Empty(await _history.GetAsync());
    }

    [Fact]
    public async Task OneOfTwoVersionsCounts()
    {
        await ScanAsync((Library, "1"), ("/data/media/movies/Up/up.4k.mkv", "2"));
        await _history.UpdateAsync([Movie(), Movie(marked: false, file: "up.4k.mkv")]);
        await ScanAsync(("/data/media/movies/Up/up.4k.mkv", "2"));
        await _history.UpdateAsync([Movie(marked: false, file: "up.4k.mkv")]);
        Assert.Equal((CleanedState.Freed, 4096L), ((await SingleAsync()).State, (await SingleAsync()).Bytes));
    }

    [Theory]
    // A new place on disk, such as from the cache to the array, and the recycle bin.
    [InlineData("/data/media/movies/Up/up.mkv", "moved")]
    [InlineData("/data/.recycle/Up/up.mkv", "1")]
    public async Task AMovedFileIsStillOnDisk(string path, string id)
    {
        await ScanAsync((Library, "1"));
        await _history.UpdateAsync([Movie()]);
        await ScanAsync((path, id));
        await _history.UpdateAsync([]);
        Assert.NotEqual(CleanedState.Freed, (await SingleAsync()).State);
    }

    [Fact]
    public async Task AShowIsOneTitleAndCountsEpisodesThatWentFirst()
    {
        (string, string)[] all = [("/data/media/tv/s1e1.mkv", "1"), ("/data/media/tv/s1e2.mkv", "2"), ("/data/media/tv/s2e1.mkv", "3"), ("/data/media/tv/s2e2.mkv", "4")];
        await ScanAsync(all);
        await _history.UpdateAsync([Season(1), Season(2)]);
        await ScanAsync(all[0], all[2], all[3]);
        await _history.UpdateAsync([Season(1, episodes: 1), Season(2)]);
        await ScanAsync();
        await _history.UpdateAsync([]);

        var show = await SingleAsync();
        Assert.Equal(("Friends", 2, 4 * 4096L), (show.Title, show.Seasons, show.Bytes));
    }

    [Fact]
    public async Task AFileLinkedOutsideTheScannedFolderFreesNothing()
    {
        await ScanAsync((Library, "1"));
        using (var db = _factory.CreateDbContext())
        {
            db.FileRecords.Single(f => f.FilePath == Library).HardlinkCount = 2;
            db.SaveChanges();
        }
        await _history.UpdateAsync([Movie()]);
        await ScanAsync();
        await _history.UpdateAsync([]);
        Assert.Equal(0, (await SingleAsync()).Bytes);
    }

    [Fact]
    public async Task TheLogSaysOnceWhatWasCleanedUp()
    {
        var log = new LogLines<CleanupHistory>();
        var history = new CleanupHistory(_factory, new(_factory), log);
        await ScanAsync((Library, "1"));
        await history.UpdateAsync([Movie()]);
        await history.UpdateAsync([]);
        await history.UpdateAsync([]);
        await ScanAsync();
        await history.UpdateAsync([]);
        await history.UpdateAsync([]);
        Assert.Equal(2, log.Count);
        Assert.Equal("Cleaned up: Up (2009), its space is not free yet", log[0]);
        Assert.Matches("^Cleaned up: Up \\(2009\\), 4.* freed$", log[1]);
    }

    [Fact]
    public async Task ACleanupIsKeptForGood_AndShownInItsPeriod()
    {
        using (var db = _factory.CreateDbContext())
        {
            CleanupRecord Gone(string title, int days, bool freed) => new()
            {
                StableKey = $"tmdb:{title}", Title = title, FileName = $"{title}.mkv", MarkedAt = DateTime.UtcNow.AddDays(-days), GoneAt = DateTime.UtcNow.AddDays(-days),
                FreedAt = freed ? DateTime.UtcNow.AddDays(-days) : null, FreedBytes = freed ? 1024 : 0,
                // Another name for a file that is still there.
                Files = freed ? "[]" : """[{"Id":"other","Size":100,"Allocated":4096,"Names":["other.mkv"]}]"""
            };
            db.CleanupRecords.AddRange(Gone("Old", 2000, true), Gone("New", 3, true), Gone("Stuck", 400, false));
            await db.SaveChangesAsync();
        }
        await ScanAsync();
        await _history.UpdateAsync([]);

        var all = await _history.GetAsync();
        Assert.Equal(["New", "Old", "Stuck"], all.Select(t => t.Title).Order());
        var month = CleanedTitle.Since(all, DateTime.UtcNow.AddDays(-30));
        Assert.Equal(["Stuck", "New"], month.Select(t => t.Title));
        Assert.Equal($"1 title · {Statsarr.Helpers.FormattingHelper.FormatSize(1024)}", CleanedTitle.Summary(month));
        Assert.Equal("1 waiting", CleanedTitle.Summary(CleanedTitle.Since(all, DateTime.UtcNow)));
    }
}
