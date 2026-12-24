using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Statsarr.Clients;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Clients;

public class PlexClientTests
{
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

        var movies = await client.GetMoviesAsync("localhost:32400", "plex-secret-token", "1");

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

        var shows = await client.GetShowsAsync("http://localhost:32400", "token", "2");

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

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetLibrariesAsync("http://localhost:32400", "bad-token"));
    }
}
