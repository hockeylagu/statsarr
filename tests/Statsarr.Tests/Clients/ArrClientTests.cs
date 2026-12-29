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

    // Seer leaves a new season out of its "unavailable" requests while it has the show itself as available.
    [Fact]
    public async Task SeerClient_AsksForPendingAndApprovedRequests()
    {
        var asked = new List<string>();
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            asked.Add(System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query)["filter"]!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"pageInfo":{"results":1},"results":[{"id":{{asked.Count}},"status":{{asked.Count}}}]}""") });
        });

        var open = await new SeerClient(new HttpClient(handler), NullLogger<SeerClient>.Instance).GetOpenRequestsAsync("http://seer", "k");

        Assert.Equal(["pending", "approved"], asked);
        Assert.Equal([1, 2], open.Select(r => r.Id));
    }

    [Fact]
    public async Task HistorySince_TakesAStoredDateAsUtc()
    {
        var handler = StubHttpMessageHandler.Json("[]");
        var stored = new DateTime(2026, 12, 27, 4, 9, 23, DateTimeKind.Unspecified); // As read from SQLite

        await new RadarrClient(new HttpClient(handler), NullLogger<RadarrClient>.Instance).GetHistorySinceAsync("http://r1", "k", stored);
        Assert.EndsWith("date=2026-12-27T04%3A09%3A23Z", handler.LastRequest!.RequestUri!.AbsoluteUri);
        await new SonarrClient(new HttpClient(handler), NullLogger<SonarrClient>.Instance).GetHistorySinceAsync("http://s1", "k", stored);
        Assert.EndsWith("date=2026-12-27T04%3A09%3A23Z", handler.LastRequest!.RequestUri!.AbsoluteUri);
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

    [Fact]
    public async Task RadarrClient_EndpointsBuildExpectedUrlsAndDeserialize()
    {
        var historyHandler = StubHttpMessageHandler.Json("""{"page":2,"pageSize":50,"totalRecords":1,"records":[{"id":9,"movieId":7,"eventType":"grabbed"}]}""");
        var radarr = new RadarrClient(new HttpClient(historyHandler), NullLogger<RadarrClient>.Instance);
        var page = await radarr.GetHistoryAsync("192.168.2.10:7878/", "rk", page: 2, pageSize: 50);
        Assert.Single(page.Records);
        Assert.Equal("http://192.168.2.10:7878/api/v3/history?page=2&pageSize=50&sortKey=date&sortDirection=descending", historyHandler.LastRequest!.RequestUri!.ToString());

        var movieHistoryHandler = StubHttpMessageHandler.Json("""[{"id":11,"movieId":7,"eventType":"downloadFolderImported"}]""");
        radarr = new RadarrClient(new HttpClient(movieHistoryHandler), NullLogger<RadarrClient>.Instance);
        var movieHistory = await radarr.GetMovieHistoryAsync("http://r1", "rk", 7);
        Assert.Single(movieHistory);
        Assert.Equal("http://r1/api/v3/history/movie?movieId=7", movieHistoryHandler.LastRequest!.RequestUri!.ToString());

        var statusHandler = StubHttpMessageHandler.Json("""{"appName":"Radarr","version":"5.10.0"}""");
        radarr = new RadarrClient(new HttpClient(statusHandler), NullLogger<RadarrClient>.Instance);
        var status = await radarr.GetSystemStatusAsync("http://r1", "rk");
        Assert.Equal("5.10.0", status?.Version);
        Assert.Equal("http://r1/api/v3/system/status", statusHandler.LastRequest!.RequestUri!.ToString());

        var diskHandler = StubHttpMessageHandler.Json("""[{"path":"/movies","label":"Movies","freeSpace":100,"totalSpace":200}]""");
        radarr = new RadarrClient(new HttpClient(diskHandler), NullLogger<RadarrClient>.Instance);
        var disks = await radarr.GetDiskSpaceAsync("http://r1", "rk");
        Assert.Equal("/movies", Assert.Single(disks).Path);
        Assert.Equal("http://r1/api/v3/diskspace", diskHandler.LastRequest!.RequestUri!.ToString());
    }

    [Fact]
    public async Task RadarrClient_PropagatesErrorsAndCancellation()
    {
        var radarr = new RadarrClient(new HttpClient(StubHttpMessageHandler.Status(HttpStatusCode.BadGateway)), NullLogger<RadarrClient>.Instance);
        await Assert.ThrowsAsync<HttpRequestException>(() => radarr.GetHistoryAsync("http://r1", "rk"));
        await Assert.ThrowsAsync<HttpRequestException>(() => radarr.GetMovieHistoryAsync("http://r1", "rk", 1));
        await Assert.ThrowsAsync<HttpRequestException>(() => radarr.GetHistorySinceAsync("http://r1", "rk", DateTime.UtcNow));
        await Assert.ThrowsAsync<HttpRequestException>(() => radarr.GetSystemStatusAsync("http://r1", "rk"));
        await Assert.ThrowsAsync<HttpRequestException>(() => radarr.GetDiskSpaceAsync("http://r1", "rk"));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelClient = new RadarrClient(new HttpClient(new StubHttpMessageHandler((_, ct) => Task.FromCanceled<HttpResponseMessage>(ct))), NullLogger<RadarrClient>.Instance);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelClient.GetMoviesAsync("http://r1", "rk", cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelClient.GetDiskSpaceAsync("http://r1", "rk", cts.Token));
    }

    [Fact]
    public async Task SonarrClient_EndpointsBuildExpectedUrlsAndDeserialize()
    {
        var episodesHandler = StubHttpMessageHandler.Json("""[{"id":100,"seriesId":4,"seasonNumber":1,"episodeNumber":2,"title":"Pilot"}]""");
        var sonarr = new SonarrClient(new HttpClient(episodesHandler), NullLogger<SonarrClient>.Instance);
        var episodes = await sonarr.GetEpisodesAsync("192.168.2.10:8989/", "sk", 4);
        Assert.Single(episodes);
        Assert.Equal("http://192.168.2.10:8989/api/v3/episode?seriesId=4&includeEpisodeFile=true", episodesHandler.LastRequest!.RequestUri!.ToString());

        var historyHandler = StubHttpMessageHandler.Json("""{"page":3,"pageSize":25,"totalRecords":1,"records":[{"id":5,"seriesId":4,"episodeId":100,"eventType":"grabbed"}]}""");
        sonarr = new SonarrClient(new HttpClient(historyHandler), NullLogger<SonarrClient>.Instance);
        var page = await sonarr.GetHistoryAsync("http://s1", "sk", page: 3, pageSize: 25);
        Assert.Single(page.Records);
        Assert.Equal("http://s1/api/v3/history?page=3&pageSize=25&sortKey=date&sortDirection=descending", historyHandler.LastRequest!.RequestUri!.ToString());

        var seriesHistoryHandler = StubHttpMessageHandler.Json("""[{"id":6,"seriesId":4,"episodeId":100,"eventType":"downloadFolderImported"}]""");
        sonarr = new SonarrClient(new HttpClient(seriesHistoryHandler), NullLogger<SonarrClient>.Instance);
        var seriesHistory = await sonarr.GetSeriesHistoryAsync("http://s1", "sk", 4);
        Assert.Single(seriesHistory);
        Assert.Equal("http://s1/api/v3/history/series?seriesId=4", seriesHistoryHandler.LastRequest!.RequestUri!.ToString());

        var statusHandler = StubHttpMessageHandler.Json("""{"appName":"Sonarr","version":"4.0.9"}""");
        sonarr = new SonarrClient(new HttpClient(statusHandler), NullLogger<SonarrClient>.Instance);
        var status = await sonarr.GetSystemStatusAsync("http://s1", "sk");
        Assert.Equal("4.0.9", status?.Version);

        var diskHandler = StubHttpMessageHandler.Json("""[{"path":"/tv","label":"TV","freeSpace":50,"totalSpace":100}]""");
        sonarr = new SonarrClient(new HttpClient(diskHandler), NullLogger<SonarrClient>.Instance);
        var disks = await sonarr.GetDiskSpaceAsync("http://s1", "sk");
        Assert.Equal("/tv", Assert.Single(disks).Path);
    }

    [Fact]
    public async Task SonarrClient_PropagatesErrorsAndCancellation()
    {
        var sonarr = new SonarrClient(new HttpClient(StubHttpMessageHandler.Status(HttpStatusCode.ServiceUnavailable)), NullLogger<SonarrClient>.Instance);
        await Assert.ThrowsAsync<HttpRequestException>(() => sonarr.GetEpisodesAsync("http://s1", "sk", 1));
        await Assert.ThrowsAsync<HttpRequestException>(() => sonarr.GetHistoryAsync("http://s1", "sk"));
        await Assert.ThrowsAsync<HttpRequestException>(() => sonarr.GetSeriesHistoryAsync("http://s1", "sk", 1));
        await Assert.ThrowsAsync<HttpRequestException>(() => sonarr.GetHistorySinceAsync("http://s1", "sk", DateTime.UtcNow));
        await Assert.ThrowsAsync<HttpRequestException>(() => sonarr.GetSystemStatusAsync("http://s1", "sk"));
        await Assert.ThrowsAsync<HttpRequestException>(() => sonarr.GetDiskSpaceAsync("http://s1", "sk"));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelClient = new SonarrClient(new HttpClient(new StubHttpMessageHandler((_, ct) => Task.FromCanceled<HttpResponseMessage>(ct))), NullLogger<SonarrClient>.Instance);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelClient.GetSeriesAsync("http://s1", "sk", cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelClient.GetEpisodesAsync("http://s1", "sk", 1, cts.Token));
    }

    [Fact]
    public async Task SeerClient_GetsRequestsHandlesAuthErrorsAndTestsConnection()
    {
        var handler = StubHttpMessageHandler.Json("""{"pageInfo":{"results":1},"results":[{"id":12,"status":2}]}""");
        var client = new SeerClient(new HttpClient(handler), NullLogger<SeerClient>.Instance);

        var page = await client.GetRequestsAsync("192.168.2.10:5055/", "seer-key", skip: 20, take: 50);

        Assert.Single(page.Results);
        Assert.Equal("http://192.168.2.10:5055/api/v1/request?skip=20&take=50&filter=all&sort=added&sortDirection=asc", handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal("seer-key", Assert.Single(handler.LastRequest.Headers.GetValues("X-Api-Key")));

        var unauth = new SeerClient(new HttpClient(StubHttpMessageHandler.Status(HttpStatusCode.Unauthorized)), NullLogger<SeerClient>.Instance);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => unauth.GetRequestsAsync("http://seer", "bad"));
        Assert.Contains("refused the API key", ex.Message);

        var forbidden = new SeerClient(new HttpClient(StubHttpMessageHandler.Status(HttpStatusCode.Forbidden)), NullLogger<SeerClient>.Instance);
        await Assert.ThrowsAsync<InvalidOperationException>(() => forbidden.GetRequestsAsync("http://seer", "bad"));

        var serverError = new SeerClient(new HttpClient(StubHttpMessageHandler.Status(HttpStatusCode.InternalServerError)), NullLogger<SeerClient>.Instance);
        await Assert.ThrowsAsync<HttpRequestException>(() => serverError.GetRequestsAsync("http://seer", "key"));

        var okHandler = StubHttpMessageHandler.Json("""{"version":"2.0.0"}""");
        await new SeerClient(new HttpClient(okHandler), NullLogger<SeerClient>.Instance).TestConnectionAsync("http://seer", "key");
        Assert.Equal("http://seer/api/v1/settings/about", okHandler.LastRequest!.RequestUri!.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Assert.ThrowsAsync<HttpRequestException>(() => unauth.TestConnectionAsync("http://seer", "bad"))).StatusCode);
        // Another app that answers everything with its own page.
        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => new SeerClient(new HttpClient(StubHttpMessageHandler.Json("<html></html>")), NullLogger<SeerClient>.Instance).TestConnectionAsync("http://seer", "key"));
        await Assert.ThrowsAsync<HttpRequestException>(() => new SeerClient(new HttpClient(new StubHttpMessageHandler((_, _) => throw new HttpRequestException("offline"))), NullLogger<SeerClient>.Instance).TestConnectionAsync("http://seer", "key"));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelClient = new SeerClient(new HttpClient(new StubHttpMessageHandler((_, ct) => Task.FromCanceled<HttpResponseMessage>(ct))), NullLogger<SeerClient>.Instance);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelClient.GetRequestsAsync("http://seer", "key", ct: cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelClient.TestConnectionAsync("http://seer", "key", cts.Token));
    }
}
