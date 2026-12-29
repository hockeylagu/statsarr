using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Statsarr.Clients;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Clients;

public class PlexClientTests
{
    [Fact]
    public async Task EmptyTrashAsync_AsksForOneLibraryAndNeedsNoAnswer()
    {
        var handler = StubHttpMessageHandler.Status(HttpStatusCode.OK);
        await new PlexClient(new HttpClient(handler), NullLogger<PlexClient>.Instance).EmptyTrashAsync(new PlexServer("plex:32400", "token", "id"), "3");
        Assert.Equal((HttpMethod.Put, "http://plex:32400/library/sections/3/emptyTrash"), (handler.LastRequest!.Method, handler.LastRequest.RequestUri!.ToString()));

        var refused = new PlexClient(new HttpClient(StubHttpMessageHandler.Status(HttpStatusCode.Forbidden)), NullLogger<PlexClient>.Instance);
        await Assert.ThrowsAsync<HttpRequestException>(() => refused.EmptyTrashAsync(new PlexServer("plex:32400", "token", "id"), "3"));
    }

    [Fact]
    public async Task GetLibrariesAsync_ReadsTheFolders()
    {
        var handler = StubHttpMessageHandler.Json("""{"MediaContainer":{"Directory":[{"key":"1","title":"Movies","type":"movie","Location":[{"id":1,"path":"/data/movies"},{"id":2,"path":"/data/movies-4k"}]},{"key":"2","title":"TV","type":"show"}]}}""");
        var libraries = await new PlexClient(new HttpClient(handler), NullLogger<PlexClient>.Instance).GetLibrariesAsync(new PlexServer("plex:32400", "token", "id"));
        Assert.Equal(["/data/movies", "/data/movies-4k"], libraries[0].Folders);
        Assert.Empty(libraries[1].Folders);
    }

    [Fact]
    public async Task GetMoviesAsync_SendsTokenInHeaderAndParsesExternalGuids()
    {
        const string payload = """
        {
            "MediaContainer": {
                "Metadata": [
                    {
                        "ratingKey": "42",
                        "title": "Dune",
                        "year": 2021,
                        "addedAt": 1700000000,
                        "Guid": [
                            { "id": "tmdb://438631" },
                            { "id": "imdb://tt1160419" }
                        ],
                        "Media": [
                            {
                                "duration": 9300000,
                                "bitrate": 12000,
                                "videoCodec": "hevc",
                                "audioCodec": "eac3",
                                "container": "mkv",
                                "videoResolution": "4k",
                                "Part": [
                                    { "file": "/movies/Dune (2021)/Dune.mkv", "size": 123456789 }
                                ]
                            }
                        ]
                    }
                ]
            }
        }
        """;

        var handler = StubHttpMessageHandler.Json(payload);
        var client = new PlexClient(new HttpClient(handler), NullLogger<PlexClient>.Instance);

        var movies = await client.GetMoviesAsync(new PlexServer("localhost:32400", "plex-secret-token", "client-1"), "1");

        var movie = Assert.Single(movies);
        Assert.Equal("42", movie.PlexKey);
        Assert.Equal(438631, movie.TmdbId);
        Assert.Equal("tt1160419", movie.ImdbId);
        Assert.Equal("/movies/Dune (2021)/Dune.mkv", Assert.Single(movie.Media).FilePath);

        Assert.NotNull(handler.LastRequest);
        Assert.True(handler.LastRequest!.Headers.TryGetValues("X-Plex-Token", out var tokens));
        Assert.Equal("plex-secret-token", Assert.Single(tokens));
        Assert.DoesNotContain("X-Plex-Token", handler.LastRequest.RequestUri!.Query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetShowsAsync_ParsesTvdbAndTmdbGuids()
    {
        const string payload = """
        {
            "MediaContainer": {
                "Metadata": [
                    {
                        "ratingKey": "99",
                        "title": "Severance",
                        "year": 2022,
                        "addedAt": 1700000000,
                        "Guid": [
                            { "id": "tvdb://371980" },
                            { "id": "tmdb://95396" },
                            { "id": "imdb://tt11280740" }
                        ]
                    }
                ]
            }
        }
        """;

        var handler = StubHttpMessageHandler.Json(payload);
        var client = new PlexClient(new HttpClient(handler), NullLogger<PlexClient>.Instance);

        var shows = await client.GetShowsAsync(Server, "2");

        var show = Assert.Single(shows);
        Assert.Equal(371980, show.TvdbId);
        Assert.Equal(95396, show.TmdbId);
        Assert.Equal("tt11280740", show.ImdbId);
    }

    [Fact]
    public async Task GetLibrariesAsync_ThrowsOnUnauthorized()
    {
        var handler = StubHttpMessageHandler.Status(HttpStatusCode.Unauthorized);
        var client = new PlexClient(new HttpClient(handler), NullLogger<PlexClient>.Instance);

        await Assert.ThrowsAsync<PlexAuthenticationException>(() => client.GetLibrariesAsync(Server));
    }

    [Theory]
    [InlineData(498, true)]
    [InlineData(500, false)]
    public async Task GetLibrariesAsync_OnlyReportsRejectedTokensAsSignInProblems(int status, bool rejected)
    {
        var client = Client(StubHttpMessageHandler.Status((HttpStatusCode)status));

        var ex = await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetLibrariesAsync(Server));

        Assert.Equal(rejected, ex is PlexAuthenticationException);
    }

    [Fact]
    public async Task GetMoviesAsync_AcceptsBothGuidFieldsPlexSends()
    {
        var client = Client(StubHttpMessageHandler.Json("""
            {"MediaContainer":{"size":2,"totalSize":2,"Metadata":[
              {"ratingKey":"1","guid":"plex://movie/abc","Guid":[{"id":"tmdb://7"}],"title":"A"},
              {"ratingKey":"2","Guid":[{"id":"tmdb://8"}],"guid":"plex://movie/def","title":"B"}]}}
            """));

        var movies = await client.GetMoviesAsync(Server, "1");

        Assert.Equal([7, 8], movies.Select(m => m.TmdbId!.Value));
    }

    [Fact]
    public async Task GetEpisodesAsync_ReadsEveryPageWhenTheServerReturnsFewerThanRequested()
    {
        var handler = Paged(total: 5, perPage: 2);

        var episodes = await Client(handler).GetEpisodesAsync(Server, "2");

        Assert.Equal(["0", "1", "2", "3", "4"], episodes.Select(e => e.PlexKey));
        Assert.Equal(["0", "2", "4"], handler.Requests.Select(r => r.Headers.GetValues("X-Plex-Container-Start").Single()));
        Assert.All(handler.Requests, r => Assert.True(r.Headers.Contains("X-Plex-Container-Size")));
    }

    [Fact]
    public async Task GetMoviesAsync_ThrowsRatherThanReturningAnIncompleteList()
    {
        // The server says there are 5 items but only ever gives 3.
        var handler = Paged(total: 5, perPage: 3, available: 3);

        await Assert.ThrowsAsync<InvalidDataException>(() => Client(handler).GetMoviesAsync(Server, "1"));
    }

    [Fact]
    public async Task GetMoviesAsync_StopsWhenTheServerIgnoresPaging()
    {
        var handler = StubHttpMessageHandler.Json("""{"MediaContainer":{"size":1,"Metadata":[{"ratingKey":"1","title":"A"}]}}""");

        Assert.Single(await Client(handler).GetMoviesAsync(Server, "1"));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task GetServerTokenAsync_ReturnsTheTokenOfTheConfiguredServer()
    {
        var handler = new StubHttpMessageHandler((request, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(request.RequestUri!.AbsolutePath == "/identity"
                ? """{"MediaContainer":{"size":0,"machineIdentifier":"mine"}}"""
                : """[{"clientIdentifier":"other","accessToken":"wrong"},{"clientIdentifier":"mine","accessToken":"right"}]""")
        }));

        Assert.Equal("right", await Client(handler).GetServerTokenAsync("http://plex:32400", "account", "client-1"));
        // The account token only goes to Plex itself.
        Assert.False(handler.Requests[0].Headers.Contains("X-Plex-Token"));
        Assert.Equal("clients.plex.tv", handler.Requests[1].RequestUri!.Host);
        Assert.All(handler.Requests, r => Assert.Equal("client-1", r.Headers.GetValues("X-Plex-Client-Identifier").Single()));
    }

    private static readonly PlexServer Server = new("http://localhost:32400", "token", "client-1");

    private static PlexClient Client(HttpMessageHandler handler) => new(new HttpClient(handler), NullLogger<PlexClient>.Instance);

    private static StubHttpMessageHandler Paged(int total, int perPage, int? available = null) => new((request, _) =>
    {
        var start = int.Parse(request.Headers.GetValues("X-Plex-Container-Start").Single());
        var items = Enumerable.Range(start, Math.Max(0, Math.Min(perPage, (available ?? total) - start)))
            .Select(i => $$"""{"ratingKey":"{{i}}","title":"T{{i}}"}""");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$$"""{"MediaContainer":{"totalSize":{{{total}}},"offset":{{{start}}},"Metadata":[{{{string.Join(",", items)}}}]}}""")
        });
    });
}
