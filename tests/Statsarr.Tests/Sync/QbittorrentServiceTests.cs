using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Sync;

public class QbittorrentServiceTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly Mock<IQbittorrentClient> _client = new();
    private readonly QbittorrentService _service;

    public QbittorrentServiceTests()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using var db = Db();
        db.Database.EnsureCreated();
        db.QbittorrentInstances.AddRange(
            new QbittorrentInstance { Id = 1, Name = "main", Url = "http://q1", Username = "u", Password = "p", LastSync = DateTime.UtcNow },
            new QbittorrentInstance { Id = 2, Name = "vpn", Url = "http://q2", Username = "u", Password = "p", LastSync = DateTime.UtcNow });
        db.SaveChanges();
        var factory = new Mock<IDbContextFactory<AppDbContext>>();
        factory.Setup(f => f.CreateDbContext()).Returns(Db);
        factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Db);
        _service = new QbittorrentService(_client.Object, factory.Object, NullLogger<QbittorrentService>.Instance);
        _client.Setup(c => c.LoginAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("");
    }

    private AppDbContext Db() => new(_options);
    public void Dispose() => _connection.Dispose();

    private void Torrents(string url, params QbitTorrentItem[] torrents) =>
        _client.Setup(c => c.GetTorrentsAsync(url, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([.. torrents]);

    private static QbitTorrentItem Torrent(string hash, string state = "stalledUP", long size = 10, List<QbitFile>? files = null) =>
        new() { Hash = hash, Name = hash, State = state, Size = size, CompletionOn = 1, Files = files };

    private List<string> StoredFiles()
    {
        using var db = Db();
        return db.TorrentFileRecords.OrderBy(f => f.Name).Select(f => f.Name + ":" + f.Size).ToList();
    }

    [Fact]
    public async Task FilesInTheTorrentList_ReplaceStoredOnesAndSkipUnselected()
    {
        Torrents("http://q1", Torrent("a", files: [new() { Name = "old.mkv", Size = 5 }, new() { Name = "same.mkv", Size = 5 }]));
        await _service.SyncInstanceTorrentsAsync(1);
        int kept;
        using (var db = Db()) kept = db.TorrentFileRecords.Single(f => f.Name == "same.mkv").Id;

        Torrents("http://q1", Torrent("a", files:
            [new() { Name = "new.mkv", Size = 6 }, new() { Name = "same.mkv", Size = 5 }, new() { Name = "skipped.mkv", Size = 9, Priority = 0 }]));
        await _service.SyncInstanceTorrentsAsync(1);

        Assert.Equal(["new.mkv:6", "same.mkv:5"], StoredFiles());
        using (var db = Db()) Assert.Equal(kept, db.TorrentFileRecords.Single(f => f.Name == "same.mkv").Id);
        _client.Verify(c => c.GetTorrentFilesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task OlderVersion_ReadsFilesAgainOnlyWhenTheyChange_AndKeepsThemWhenThatFails()
    {
        var files = _client.SetupSequence(c => c.GetTorrentFilesAsync("http://q1", It.IsAny<string>(), "a", It.IsAny<CancellationToken>()));
        files.ReturnsAsync([new() { Name = "a.mkv", Size = 10 }]).ReturnsAsync([new() { Name = "a.mkv", Size = 12 }]).ThrowsAsync(new HttpRequestException());

        Torrents("http://q1", Torrent("a"));
        await _service.SyncInstanceTorrentsAsync(1);
        await _service.SyncInstanceTorrentsAsync(1);
        Assert.Equal(["a.mkv:10"], StoredFiles());

        Torrents("http://q1", Torrent("a", size: 12));
        await _service.SyncInstanceTorrentsAsync(1);
        Assert.Equal(["a.mkv:12"], StoredFiles());

        await _service.SyncInstanceTorrentsAsync(1, forceFullSync: true);
        Assert.Equal(["a.mkv:12"], StoredFiles());
        _client.Verify(c => c.GetTorrentFilesAsync(It.IsAny<string>(), It.IsAny<string>(), "a", It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task EmptyList_KeepsStoredTorrentsAndReportsAnError()
    {
        Torrents("http://q1", Torrent("a", files: []));
        await _service.SyncInstanceTorrentsAsync(1);
        Torrents("http://q1");

        await Assert.ThrowsAsync<InvalidDataException>(() => _service.SyncInstanceTorrentsAsync(1));

        using var db = Db();
        Assert.Single(db.TorrentRecords);
        Assert.NotNull(db.QbittorrentInstances.Single(i => i.Id == 1).LastSyncError);
    }

    [Fact]
    public async Task OneFailingInstance_DoesNotStopTheOther()
    {
        _client.Setup(c => c.LoginAsync("http://q1", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("refused"));
        Torrents("http://q2", Torrent("b", files: []));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.SyncAllInstancesAsync());

        Assert.Contains("main: refused", error.Message);
        using var db = Db();
        Assert.Equal(2, db.TorrentRecords.Single().QbittorrentInstanceId);
    }

    [Fact]
    public async Task DeletingAnInstance_RemovesOnlyItsTorrentsAndFiles()
    {
        // The same torrent on both instances.
        Torrents("http://q1", Torrent("a", files: [new() { Name = "a.mkv", Size = 1 }]));
        Torrents("http://q2", Torrent("a", files: [new() { Name = "a.mkv", Size = 2 }]));
        await _service.SyncAllInstancesAsync();

        await _service.DeleteInstanceAsync(1);

        using var db = Db();
        Assert.Equal(2, db.TorrentRecords.Single().QbittorrentInstanceId);
        Assert.Equal(["a.mkv:2"], StoredFiles());
    }

    [Fact]
    public async Task EditingAnInstance_KeepsItsSyncResultsUnlessTheAddressChanges()
    {
        await _service.UpdateInstanceAsync(new QbittorrentInstance { Id = 1, Name = "renamed", Url = "http://q1", Username = "u", Password = "p" });
        using (var db = Db()) Assert.NotNull(db.QbittorrentInstances.Single(i => i.Name == "renamed").LastSync);

        await _service.UpdateInstanceAsync(new QbittorrentInstance { Id = 1, Name = "renamed", Url = "http://other", Username = "u", Password = "p" });
        using (var db = Db()) Assert.Null(db.QbittorrentInstances.Single(i => i.Name == "renamed").LastSync);
    }

    [Theory]
    [InlineData("moving", 100, true)]
    [InlineData("moving", -1, false)]
    [InlineData("error", 100, true)]
    [InlineData("missingFiles", 100, false)]
    [InlineData("stoppedUP", 100, true)]
    [InlineData("stoppedDL", 100, false)]
    public void FinishedUsesTheCompletionDateWhenTheStateDoesNotSay(string state, long completedOn, bool finished) =>
        Assert.Equal(finished, new TorrentRecord { State = state, CompletionOn = completedOn }.IsFinished);
}
