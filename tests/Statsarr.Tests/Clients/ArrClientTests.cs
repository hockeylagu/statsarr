using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Statsarr.Clients;
using Statsarr.Models;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Clients;

public class ArrClientTests
{
    [Fact]
    public async Task RadarrClient_SendsApiKeyInHeader_NotQueryString()
    {
        var handler = StubHttpMessageHandler.Json("[]");
        var client = new RadarrClient(new HttpClient(handler), NullLogger<RadarrClient>.Instance);

        var result = await client.GetMoviesAsync("http://localhost:7878", "secret-radarr-key");

        Assert.NotNull(result);
        Assert.NotNull(handler.LastRequest);
        Assert.True(handler.LastRequest!.Headers.TryGetValues("X-Api-Key", out var headerValues));
        Assert.Equal("secret-radarr-key", Assert.Single(headerValues));
        Assert.DoesNotContain("apiKey", handler.LastRequest.RequestUri!.Query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RadarrClient_GetHistorySinceAsync_FormatsDateInUtc()
    {
        var handler = StubHttpMessageHandler.Json("[]");
        var client = new RadarrClient(new HttpClient(handler), NullLogger<RadarrClient>.Instance);
        var localDate = new DateTime(2025, 6, 15, 10, 30, 0, DateTimeKind.Local);
        var expectedUtc = localDate.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ");

        await client.GetHistorySinceAsync("http://localhost:7878", "secret-radarr-key", localDate);

        Assert.NotNull(handler.LastRequest);
        Assert.Contains($"date={Uri.EscapeDataString(expectedUtc)}", handler.LastRequest!.RequestUri!.Query);
        Assert.DoesNotContain("apiKey", handler.LastRequest.RequestUri.Query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RadarrClient_ThrowsOnHttp500_InsteadOfReturningEmptyList()
    {
        var handler = StubHttpMessageHandler.Status(HttpStatusCode.InternalServerError);
        var client = new RadarrClient(new HttpClient(handler), NullLogger<RadarrClient>.Instance);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetMoviesAsync("http://localhost:7878", "secret-radarr-key"));
    }

    [Fact]
    public async Task SonarrClient_SendsApiKeyInHeader_NotQueryString()
    {
        var handler = StubHttpMessageHandler.Json("[]");
        var client = new SonarrClient(new HttpClient(handler), NullLogger<SonarrClient>.Instance);

        var result = await client.GetSeriesAsync("http://localhost:8989", "secret-sonarr-key");

        Assert.NotNull(result);
        Assert.NotNull(handler.LastRequest);
        Assert.True(handler.LastRequest!.Headers.TryGetValues("X-Api-Key", out var headerValues));
        Assert.Equal("secret-sonarr-key", Assert.Single(headerValues));
        Assert.DoesNotContain("apiKey", handler.LastRequest.RequestUri!.Query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SonarrClient_GetHistorySinceAsync_FormatsDateInUtc()
    {
        var handler = StubHttpMessageHandler.Json("[]");
        var client = new SonarrClient(new HttpClient(handler), NullLogger<SonarrClient>.Instance);
        var localDate = new DateTime(2025, 6, 15, 10, 30, 0, DateTimeKind.Local);
        var expectedUtc = localDate.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ");

        await client.GetHistorySinceAsync("http://localhost:8989", "secret-sonarr-key", localDate);

        Assert.NotNull(handler.LastRequest);
        Assert.Contains($"date={Uri.EscapeDataString(expectedUtc)}", handler.LastRequest!.RequestUri!.Query);
        Assert.DoesNotContain("apiKey", handler.LastRequest.RequestUri.Query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SonarrClient_ThrowsOnHttp500_InsteadOfReturningEmptyList()
    {
        var handler = StubHttpMessageHandler.Status(HttpStatusCode.InternalServerError);
        var client = new SonarrClient(new HttpClient(handler), NullLogger<SonarrClient>.Instance);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetSeriesAsync("http://localhost:8989", "secret-sonarr-key"));
    }

    [Fact]
    public void SafeStringDictionaryConverter_DeserializesMixedJsonTypes_WithoutThrowing()
    {
        const string json = """
        {
            "id": 42,
            "movieId": 7,
            "sourceTitle": "Example.Movie.2025.1080p",
            "eventType": "downloadFolderImported",
            "date": "2025-06-15T12:00:00Z",
            "data": {
                "droppedPath": "/downloads/movie.mkv",
                "nullableField": null,
                "sizeBytes": 1234567890,
                "ratio": 1.5,
                "isUpgrade": true,
                "isCustom": false,
                "tags": [1, "hd"],
                "nested": { "k": "v" }
            }
        }
        """;

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        var radarr = JsonSerializer.Deserialize<RadarrHistoryResource>(json, options);
        var sonarr = JsonSerializer.Deserialize<SonarrHistoryResource>(json, options);

        Assert.NotNull(radarr);
        Assert.Equal("/downloads/movie.mkv", radarr!.Data["droppedPath"]);
        Assert.Equal(string.Empty, radarr.Data["nullableField"]);
        Assert.Equal("1234567890", radarr.Data["sizeBytes"]);
        Assert.Equal("1.5", radarr.Data["ratio"]);
        Assert.Equal("true", radarr.Data["isUpgrade"]);
        Assert.Equal("false", radarr.Data["isCustom"]);
        Assert.Equal("[1, \"hd\"]", radarr.Data["tags"]);
        Assert.Equal("{ \"k\": \"v\" }", radarr.Data["nested"]);

        Assert.NotNull(sonarr);
        Assert.Equal("/downloads/movie.mkv", sonarr!.Data["droppedPath"]);
        Assert.Equal(string.Empty, sonarr.Data["nullableField"]);
        Assert.Equal("1234567890", sonarr.Data["sizeBytes"]);
        Assert.Equal("true", sonarr.Data["isUpgrade"]);
    }
}
