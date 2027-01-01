using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Storage;

/// <summary>On real files in a temporary folder, because this deletes files.</summary>
public sealed class LeftoverCopiesTests : IDisposable
{
    private const long Size = 51L * 1024 * 1024;
    private readonly string _root = Directory.CreateTempSubdirectory("statsarr-copies").FullName;
    private readonly string _data = Directory.CreateTempSubdirectory("statsarr-copies-db").FullName;
    private readonly TestDbContextFactory _factory;
    private readonly List<QbitTorrentItem> _torrents = [];
    private readonly UnknownFiles _service;

    public LeftoverCopiesTests()
    {
        _factory = TestDbContextFactory.CreateSqliteFile(Path.Combine(_data, "test.db"));
        Change(db =>
        {
            var config = db.AppConfigs.Single();
            (config.RootScanFolder, config.FileScannerLastSync, config.PlexLastSync) = (_root, DateTime.UtcNow, DateTime.UtcNow);
            db.QbittorrentInstances.Add(new() { Id = 1, Name = "main", Url = "http://q1", LastSync = DateTime.UtcNow });
            db.SonarrInstances.Add(new() { Id = 1, Name = "s", Url = "http://s1", ApiKey = "k", LastSync = DateTime.UtcNow });
            db.SonarrSeriesRecords.Add(new() { SonarrInstanceId = 1, SonarrSeriesId = 1, TvdbId = 1, Title = "Show", Path = "/tv/Show", EpisodeRecords = [new() { SonarrEpisodeId = 1, Title = "e", FilePath = "/tv/Show/Season 1/Show.S01E01-NEW.mkv" }] });
            db.TorrentRecords.Add(new() { QbittorrentInstanceId = 1, Hash = "aa", Name = "Show.S01", SavePath = "/dl", ContentPath = "/dl/Show.S01", Files = [new() { Name = "Show.S01/Show.S01E01-NEW.mkv" }] });
            db.PlexMovieRecords.Add(new() { Id = 1, PlexKey = "a", Title = "Show", LibraryKey = "1" });
        });
        var qbit = new Mock<IQbittorrentClient>();
        qbit.Setup(q => q.GetTorrentsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => _torrents);
        _service = new(_factory, qbit.Object, Mock.Of<IFileScannerService>(), NullLogger<UnknownFiles>.Instance);
    }

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_root, true);
        Directory.Delete(_data, true);
    }

    private void Change(Action<AppDbContext> change)
    {
        using var db = _factory.CreateDbContext();
        change(db);
        db.SaveChanges();
    }

    /// <summary>A file on the disk, in the scan and in Plex.</summary>
    private string Add(string name, string resolution = "1080", int links = 1, int title = 1, string folder = "tv/Show/Season 1")
    {
        var path = Path.Combine([_root, .. folder.Split('/'), name]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path))
        {
            using (var stream = File.Create(path)) stream.SetLength(Size);
            File.SetCreationTimeUtc(path, DateTime.UtcNow.AddDays(-5));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-5));
            Change(db => db.FileRecords.Add(new() { FilePath = path, Identity = AllocationVerifier.Inspect(path)!.Identity, HardlinkCount = links, Size = Size, Allocated = Size, LastScanned = DateTime.UtcNow }));
        }
        Change(db => db.PlexMovieFileRecords.Add(new() { PlexMovieRecordId = title, FilePath = $"/plex/{folder}/{name}", Size = Size, Resolution = resolution }));
        return path;
    }

    private async Task<List<string>> Listed() => [.. (await _service.LoadAsync()).Select(f => f.Name)];

    [Fact]
    public async Task ASecondCopyThatOnlyPlexKnows_IsListedAndDeleted()
    {
        var (old, stays) = (Add("Show.S01E01-OLD.mkv"), Add("Show.S01E01-NEW.mkv", links: 2));
        var line = Assert.Single(await _service.LoadAsync());
        Assert.Equal(("Show.S01E01-OLD.mkv", "Show.S01E01-NEW.mkv", Size), (line.Name, line.CopyOf, line.Size));

        // Someone keeps it.
        await Parts.Policies(_factory).KeepAsync(line.KeepRows, null);
        Assert.NotNull(Assert.Single(await _service.LoadAsync()).Kept);
        await Parts.Policies(_factory).UnkeepAsync(line.KeepRows, true);

        await _service.DeleteAsync([old]);
        Assert.Equal([stays], Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task NothingIsDeletedWhenTheOtherCopyIsGone_OrATorrentHasThisOne()
    {
        var (old, stays) = (Add("Show.S01E01-OLD.mkv"), Add("Show.S01E01-NEW.mkv"));
        async Task Refused(string why, string path)
        {
            Assert.Contains(why, (await Assert.ThrowsAsync<DeletionStoppedException>(() => _service.DeleteAsync([path]))).Message);
            Assert.True(File.Exists(old));
        }
        _torrents.Add(new() { Name = "Show.S01E01-OLD.mkv" });
        await Refused("uses Show.S01E01-OLD.mkv now", old);
        _torrents.Clear();
        await Refused("uses Show.S01E01-NEW.mkv now", stays);
        File.Delete(stays);
        await Refused("the other copy of", old);
    }

    [Fact]
    public async Task CopiesThatSomeoneCanWantAreNotListed()
    {
        Add("Show.S01E01-NEW.mkv");
        // Another quality, a hardlink, a torrent, the next part, and a folder to leave alone.
        Add("Show.S01E01-4K.mkv", "4k");
        Add("Show.S01E01-LINKED.mkv", links: 2);
        Add("Show.S01E01-SEEDS.mkv");
        Change(db => db.TorrentFileRecords.Add(new() { TorrentRecordId = db.TorrentRecords.Single().Id, Name = "x/Show.S01E01-SEEDS.mkv" }));
        Add("Show.S01E02-NEW.mkv");
        Add("Show.S01E01-MINE.mkv", folder: "tv/uploads");
        // Also another episode, which has no other copy.
        Change(db => db.PlexMovieRecords.Add(new() { Id = 2, PlexKey = "b", Title = "Next", LibraryKey = "1" }));
        Add("Show.S01E01E02-BOTH.mkv");
        Add("Show.S01E01E02-BOTH.mkv", title: 2);
        Assert.Empty(await Listed());

        Add("Show.S01E01-OLD.mkv");
        Assert.Equal(["Show.S01E01-OLD.mkv"], await Listed());
        // Nothing that Sonarr manages is left, so each can be the one to keep.
        Change(db => db.SonarrEpisodeRecords.Single().FilePath = null);
        Assert.DoesNotContain("Show.S01E01-OLD.mkv", await Listed());
    }

    [Fact]
    public async Task AnUnknownQualityIsNotTheSameQuality()
    {
        Add("Show.S01E01-OLD.mkv", "");
        Add("Show.S01E01-NEW.mkv", "");
        Assert.Empty(await Listed());
    }

    [Fact]
    public async Task AFileThatPlexListsInTwoFoldersIsListedOnce()
    {
        var old = Add("Show.S01E01-OLD.mkv");
        Add("Show.S01E01-NEW.mkv");
        // The folder was renamed, and Plex still has the earlier one too.
        Change(db => db.PlexMovieFileRecords.Add(new() { PlexMovieRecordId = 1, FilePath = "/plex/tv/Show (2001)/Season 1/Show.S01E01-OLD.mkv", Size = Size, Resolution = "1080" }));
        Assert.Equal(["Show.S01E01-OLD.mkv"], await Listed());
        await _service.DeleteAsync([old]);
        Assert.False(File.Exists(old));
    }

    [Fact]
    public async Task EachEpisodeOfAFileNeedsItsOtherCopyOnTheDisk()
    {
        Change(db =>
        {
            db.PlexMovieRecords.Add(new() { Id = 2, PlexKey = "b", Title = "Next", LibraryKey = "1" });
            db.SonarrSeriesRecords.Single().EpisodeRecords.Add(new() { SonarrEpisodeId = 2, Title = "f", FilePath = "/tv/Show/Season 1/Show.S01E02-NEW.mkv" });
        });
        var both = Add("Show.S01E01E02-BOTH.mkv");
        Add("Show.S01E01E02-BOTH.mkv", title: 2);
        Add("Show.S01E01-NEW.mkv");
        var second = Add("Show.S01E02-NEW.mkv", title: 2);
        Assert.Equal("Show.S01E01-NEW.mkv, Show.S01E02-NEW.mkv", Assert.Single(await _service.LoadAsync()).CopyOf);

        File.Delete(second);
        await Assert.ThrowsAsync<DeletionStoppedException>(() => _service.DeleteAsync([both]));
        Assert.True(File.Exists(both));
    }

    [Fact]
    public async Task TheOtherCopyHasToBeOnTheDisk()
    {
        Add("Show.S01E01-OLD.mkv");
        var stays = Add("Show.S01E01-NEW.mkv");
        Assert.Single(await Listed());
        Change(db => db.FileRecords.Single(f => f.FilePath == stays).LastScanned = FileRecord.Gone);
        Assert.Empty(await Listed());
    }
}
