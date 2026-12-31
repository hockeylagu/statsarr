using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Sync;

public class PlexServiceTests : IDisposable
{
    private readonly TestDbContextFactory _factory = TestDbContextFactory.CreateSqlite();
    private readonly Mock<IPlexClient> _client = new();
    private readonly PlexService _service;

    public PlexServiceTests()
    {
        using var db = Db();
        var config = db.AppConfigs.Single();
        (config.PlexUrl, config.PlexToken, config.PlexLastSync) = ("http://plex", "token", DateTime.UtcNow.AddDays(-1));
        db.SaveChanges();
        _service = new PlexService(_client.Object, _factory, NullLogger<PlexService>.Instance, new NoStore());
        _client.Setup(c => c.GetMoviesAsync(It.IsAny<PlexServer>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _client.Setup(c => c.GetShowsAsync(It.IsAny<PlexServer>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
    }

    private AppDbContext Db() => _factory.CreateDbContext();
    public void Dispose() => _factory.Dispose();

    private void Libraries(params PlexLibrary[] libraries) =>
        _client.Setup(c => c.GetLibrariesAsync(It.IsAny<PlexServer>(), It.IsAny<CancellationToken>())).ReturnsAsync([.. libraries]);

    [Fact]
    public async Task Sync_ReplacesChangedEpisodeFilesAndRemovesDeletedEpisodes()
    {
        var old = DateTime.UtcNow.AddYears(-1);
        using (var db = Db())
        {
            db.PlexShowRecords.Add(new PlexShowRecord { PlexKey = "s", Title = "Show", LibraryKey = "2" });
            foreach (var key in new[] { "changed", "same", "deleted" })
                db.PlexEpisodeRecords.Add(new PlexEpisodeRecord
                {
                    PlexKey = key, ShowPlexKey = "s", Title = key, LibraryKey = "2", AddedAt = old,
                    MediaFiles = [new PlexEpisodeFileRecord { FilePath = $"/tv/{key}.mkv", Size = 1 }]
                });
            db.SaveChanges();
        }
        int SameFileId() { using var db = Db(); return db.PlexEpisodeFileRecords.Single(f => f.FilePath == "/tv/same.mkv").Id; }
        var sameFileId = SameFileId();
        PlexEpisode Episode(string key, string file, long size) => new()
        {
            PlexKey = key, ShowPlexKey = "s", Title = key, AddedAt = old, Media = [new PlexMedia { FilePath = file, Size = size }]
        };
        Libraries(new PlexLibrary { Id = "2", Title = "TV", Type = "show" });
        _client.Setup(c => c.GetShowsAsync(It.IsAny<PlexServer>(), "2", It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PlexShow { PlexKey = "s", Title = "Show" }]);
        _client.Setup(c => c.GetEpisodesAsync(It.IsAny<PlexServer>(), "2", It.IsAny<CancellationToken>()))
            .ReturnsAsync([Episode("changed", "/tv/better.mkv", 9), Episode("same", "/tv/same.mkv", 1)]);

        await _service.SyncPlexDataAsync();

        using var check = Db();
        Assert.Equal(["/tv/better.mkv", "/tv/same.mkv"],
            check.PlexEpisodeFileRecords.Select(f => f.FilePath).ToList().Order());
        Assert.Equal(["changed", "same"], check.PlexEpisodeRecords.Select(e => e.PlexKey).ToList().Order());
        Assert.Equal(sameFileId, SameFileId());
    }

    [Fact]
    public async Task Sync_ReplacesTheFileOfAnUpgradedMovie()
    {
        var added = DateTime.UtcNow.AddYears(-1);
        using (var db = Db())
        {
            foreach (var key in new[] { "changed", "same" })
                db.PlexMovieRecords.Add(new PlexMovieRecord
                {
                    PlexKey = key, Title = key, LibraryKey = "1", AddedAt = added,
                    MediaFiles = [new PlexMovieFileRecord { FilePath = $"/movies/{key}.mkv", Size = 1 }]
                });
            db.SaveChanges();
        }
        int SameFileId() { using var db = Db(); return db.PlexMovieFileRecords.Single(f => f.FilePath == "/movies/same.mkv").Id; }
        var sameFileId = SameFileId();
        PlexMovie Movie(string key, string file, long size) => new() { PlexKey = key, Title = key, AddedAt = added, Media = [new PlexMedia { FilePath = file, Size = size }] };
        Libraries(new PlexLibrary { Id = "1", Title = "Movies", Type = "movie" });
        _client.Setup(c => c.GetMoviesAsync(It.IsAny<PlexServer>(), "1", It.IsAny<CancellationToken>()))
            .ReturnsAsync([Movie("changed", "/movies/better.mkv", 9), Movie("same", "/movies/same.mkv", 1)]);

        await _service.SyncPlexDataAsync();

        using var check = Db();
        Assert.Equal([("changed", "/movies/better.mkv", 9L), ("same", "/movies/same.mkv", 1L)],
            check.PlexMovieFileRecords.Select(f => new { f.Movie!.PlexKey, f.FilePath, f.Size }).ToList().Select(f => (f.PlexKey, f.FilePath, f.Size)).Order());
        Assert.Equal(sameFileId, SameFileId());
    }

    [Fact]
    public async Task Sync_StoresTheServerIdForLinksUntilTheAddressChanges()
    {
        Libraries(new PlexLibrary { Id = "1", Title = "Movies", Type = "movie" });
        _client.Setup(c => c.GetMachineIdAsync(It.IsAny<PlexServer>(), It.IsAny<CancellationToken>())).ReturnsAsync("abc");
        var settings = new AppConfigService(_factory, NullLogger<AppConfigService>.Instance);
        // Settings opened before the sync don't know the id yet.
        var open = await settings.GetConfigAsync();
        await _service.SyncPlexDataAsync();

        open.PlexWebUrl = "http://tower:32400";
        await settings.UpdateConfigAsync(open);
        var saved = await settings.GetConfigAsync();
        Assert.Equal(("abc", "http://tower:32400"), (saved.PlexMachineId, saved.PlexWebUrl));

        saved.PlexUrl = "http://other";
        await settings.UpdateConfigAsync(saved);
        Assert.Null((await settings.GetConfigAsync()).PlexMachineId);
    }

    [Fact]
    public async Task Sync_RemovesTitlesOfLibrariesDeletedInPlex()
    {
        AddMovie(library: "gone");
        Libraries(new PlexLibrary { Id = "1", Title = "Movies", Type = "movie" });

        await _service.SyncPlexDataAsync();

        using var check = Db();
        Assert.Empty(check.PlexMovieRecords);
        Assert.Empty(check.PlexMovieFileRecords);
    }

    [Fact]
    public async Task Sync_KeepsDataWhenPlexReturnsNoLibraries()
    {
        AddMovie(library: "1");
        Libraries();

        await Assert.ThrowsAsync<InvalidDataException>(() => _service.SyncPlexDataAsync());

        using var check = Db();
        Assert.Single(check.PlexMovieRecords);
        Assert.Single(check.PlexLibraryRecords);
    }

    [Fact]
    public async Task RejectedToken_AsksForSignInUntilANewTokenIsSaved()
    {
        _client.Setup(c => c.GetLibrariesAsync(It.IsAny<PlexServer>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new PlexAuthenticationException(HttpStatusCode.Unauthorized));

        await Assert.ThrowsAsync<PlexAuthenticationException>(() => _service.SyncPlexDataAsync());

        var health = await new ServiceHealthService(_factory, new()).GetHealthSummaryAsync();
        Assert.Equal(ServiceHealthItem.SignInRequired, health.Items.Single(i => i.Name == "Plex").LastError);
        Assert.Contains("Sign in", await _service.TestConnectionAsync("http://plex", "token"));

        var configs = new AppConfigService(_factory, NullLogger<AppConfigService>.Instance);
        var config = await configs.GetConfigAsync();
        config.PlexToken = "new-token";
        await configs.UpdateConfigAsync(config);
        Assert.Null((await configs.GetConfigAsync()).PlexLastError);
    }

    [Fact]
    public async Task SignIn_ReusesOneClientIdentifierAndKeepsItWhenSettingsAreSaved()
    {
        var used = new List<string>();
        _client.Setup(c => c.GetOAuthPinAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((id, _) => used.Add(id)).ReturnsAsync(("1", "a b"));
        var configs = new AppConfigService(_factory, NullLogger<AppConfigService>.Instance);
        var openForm = await configs.GetConfigAsync();

        var first = await _service.StartSignInAsync();
        await configs.UpdateConfigAsync(openForm);
        await _service.StartSignInAsync();

        Assert.Equal(used[0], used[1]);
        Assert.StartsWith("https://app.plex.tv/auth#?clientID=", first.AuthUrl);
        Assert.Contains("&code=a%20b&", first.AuthUrl);
    }

    [Fact]
    public async Task CheckSignIn_PrefersTheServerTokenAndFallsBackToTheAccountToken()
    {
        Assert.Null(await _service.CheckSignInAsync("1", "http://plex"));

        _client.Setup(c => c.CheckOAuthPinAsync("1", It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("account");
        Assert.Equal("account", await _service.CheckSignInAsync("1", "http://plex"));

        _client.Setup(c => c.GetServerTokenAsync("http://plex", "account", It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("server");
        Assert.Equal("server", await _service.CheckSignInAsync("1", "http://plex"));
    }

    private void AddMovie(string library)
    {
        using var db = Db();
        db.PlexLibraryRecords.Add(new PlexLibraryRecord { LibraryKey = library, Title = library, Type = "movie" });
        db.PlexMovieRecords.Add(new PlexMovieRecord
        {
            PlexKey = "m", Title = "Movie", LibraryKey = library,
            MediaFiles = [new PlexMovieFileRecord { FilePath = "/m.mkv", Size = 1 }]
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task Sync_KeepsWhichFilesAreGoneWhenATitleGetsAnotherVersion()
    {
        AddMovie(library: "1");
        using (var db = Db())
        {
            db.PlexMovieFileRecords.Single().IsGone = true;
            db.SaveChanges();
        }
        Libraries(new PlexLibrary { Id = "1", Title = "Movies", Type = "movie" });
        _client.Setup(c => c.GetMoviesAsync(It.IsAny<PlexServer>(), "1", It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PlexMovie { PlexKey = "m", Title = "Movie", Media = [new PlexMedia { FilePath = "/m.mkv", Size = 1 }, new PlexMedia { FilePath = "/m.4k.mkv", Size = 2 }] }]);

        await _service.SyncPlexDataAsync();

        using var check = Db();
        Assert.Equal([("/m.4k.mkv", false), ("/m.mkv", true)], check.PlexMovieFileRecords.ToList().Select(f => (f.FilePath, f.IsGone)).Order());
    }

    [Fact]
    public async Task Sync_KeepsTheTitlesOfALibraryThatIsSuddenlyEmpty()
    {
        AddMovie(library: "1");
        Libraries(new PlexLibrary { Id = "1", Title = "Movies", Type = "movie" });

        await Assert.ThrowsAsync<InvalidDataException>(() => _service.SyncPlexDataAsync());

        using var check = Db();
        Assert.Single(check.PlexMovieRecords);
        Assert.NotNull(check.AppConfigs.Single().PlexLastError);
    }

    [Theory]
    // The same file is in the other library now, under another name and id. A different one says nothing about the old title.
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task Sync_GoesOnPastAnEmptyLibraryAndDropsWhatMovedOutOfIt(long size, bool moved)
    {
        AddMovie(library: "1");
        Libraries(new PlexLibrary { Id = "1", Title = "Small", Type = "movie" }, new PlexLibrary { Id = "2", Title = "Main", Type = "movie" });
        _client.Setup(c => c.GetMoviesAsync(It.IsAny<PlexServer>(), "2", It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PlexMovie { PlexKey = "new", Title = "Movie", Media = [new PlexMedia { FilePath = "/main/movie.mkv", Size = size }] }]);

        if (moved) await _service.SyncPlexDataAsync();
        else Assert.Contains("Small", (await Assert.ThrowsAsync<InvalidDataException>(() => _service.SyncPlexDataAsync())).Message);

        using var check = Db();
        Assert.Equal(moved ? ["new"] : ["m", "new"], check.PlexMovieRecords.Select(m => m.PlexKey).ToList().Order());
        Assert.Equal(moved, check.AppConfigs.Single().PlexLastError == null);
    }

    [Fact]
    public async Task Sync_LinksEarlierPlaysToATitleThatWasAddedAgain()
    {
        using (var db = Db())
        {
            db.TautulliHistoryRecords.Add(new TautulliHistoryRecord { TautulliRowId = 1, PlexKey = "10", MediaType = "movie", Title = "Dune", Year = 2021 });
            db.SaveChanges();
        }
        Libraries(new PlexLibrary { Id = "1", Title = "Movies", Type = "movie" });
        _client.Setup(c => c.GetMoviesAsync(It.IsAny<PlexServer>(), "1", It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PlexMovie { PlexKey = "100", Title = "Dune", Year = 2021 }]);

        await _service.SyncPlexDataAsync();

        using var check = Db();
        Assert.Equal("100", check.TautulliHistoryRecords.Single().PlexKey);
    }

    [Fact]
    public async Task Sync_RunsOneAtATimeAndAcceptsATitleInAnotherLibrary()
    {
        AddMovie(library: "2");
        string key;
        using (var db = Db()) key = db.PlexMovieRecords.Single().PlexKey;
        Libraries(new PlexLibrary { Id = "1", Title = "Movies", Type = "movie" }, new PlexLibrary { Id = "2", Title = "4K", Type = "movie" });
        int running = 0, most = 0;
        _client.Setup(c => c.GetMoviesAsync(It.IsAny<PlexServer>(), "1", It.IsAny<CancellationToken>())).Returns(async () =>
        {
            most = Math.Max(most, Interlocked.Increment(ref running));
            await Task.Delay(50);
            Interlocked.Decrement(ref running);
            return [new PlexMovie { PlexKey = key, Title = "Moved" }];
        });

        await Task.WhenAll(_service.SyncPlexDataAsync(), _service.SyncPlexDataAsync());

        using var check = Db();
        Assert.Equal((1, "1"), (most, check.PlexMovieRecords.Single().LibraryKey));
    }
}
