using System.Net;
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

public class PlexServiceTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly Mock<IDbContextFactory<AppDbContext>> _factory = new();
    private readonly Mock<IPlexClient> _client = new();
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly PlexService _service;

    public PlexServiceTests()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using var db = Db();
        db.Database.EnsureCreated();
        var config = db.AppConfigs.Single();
        (config.PlexUrl, config.PlexToken, config.PlexLastSync) = ("http://plex", "token", DateTime.UtcNow.AddDays(-1));
        db.SaveChanges();
        _factory.Setup(f => f.CreateDbContext()).Returns(Db);
        _factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Db);
        _service = new PlexService(_client.Object, _factory.Object, NullLogger<PlexService>.Instance);
        _client.Setup(c => c.GetMoviesAsync(It.IsAny<PlexServer>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _client.Setup(c => c.GetShowsAsync(It.IsAny<PlexServer>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
    }

    private AppDbContext Db() => new(_options);
    public void Dispose() => _connection.Dispose();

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

        var health = await new ServiceHealthService(_factory.Object).GetHealthSummaryAsync();
        Assert.Equal(ServiceHealthItem.SignInRequired, health.Items.Single(i => i.Name == "Plex").LastError);
        Assert.Contains("Sign in", await _service.TestConnectionAsync("http://plex", "token"));

        var configs = new AppConfigService(_factory.Object, NullLogger<AppConfigService>.Instance);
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
        var configs = new AppConfigService(_factory.Object, NullLogger<AppConfigService>.Instance);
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
}
