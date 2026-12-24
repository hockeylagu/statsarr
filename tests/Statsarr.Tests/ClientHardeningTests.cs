using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Moq;
using Statsarr.Clients;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests;

public class ClientHardeningTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public HttpRequestMessage? LastRequest { get; private set; }

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return _handler(request, cancellationToken);
        }
    }

    [Fact]
    public async Task RadarrClient_SendsApiKeyInHeader_NotQueryString()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("[]", Encoding.UTF8, "application/json")
        }));

        var client = new RadarrClient(new HttpClient(handler), Mock.Of<ILogger<RadarrClient>>());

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
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("[]", Encoding.UTF8, "application/json")
        }));

        var client = new RadarrClient(new HttpClient(handler), Mock.Of<ILogger<RadarrClient>>());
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
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        var client = new RadarrClient(new HttpClient(handler), Mock.Of<ILogger<RadarrClient>>());

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetMoviesAsync("http://localhost:7878", "secret-radarr-key"));
    }

    [Fact]
    public async Task SonarrClient_SendsApiKeyInHeader_NotQueryString()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("[]", Encoding.UTF8, "application/json")
        }));

        var client = new SonarrClient(new HttpClient(handler), Mock.Of<ILogger<SonarrClient>>());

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
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("[]", Encoding.UTF8, "application/json")
        }));

        var client = new SonarrClient(new HttpClient(handler), Mock.Of<ILogger<SonarrClient>>());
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
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        var client = new SonarrClient(new HttpClient(handler), Mock.Of<ILogger<SonarrClient>>());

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
    public void TautulliModels_DeserializesEmptyStringsInNumericFields_WithoutThrowing()
    {
        const string json = """
        {
            "row_id": "100",
            "rating_key": "",
            "play_duration": "",
            "started": "",
            "stopped": "",
            "watched_status": "",
            "user": "alice"
        }
        """;

        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString
        };

        var entry = JsonSerializer.Deserialize<TautulliHistoryEntry>(json, options);

        Assert.NotNull(entry);
        Assert.Equal(100L, entry!.RowId);
        Assert.Null(entry.RatingKey);
        Assert.Null(entry.PlayDuration);
        Assert.Null(entry.Started);
        Assert.Null(entry.Stopped);
        Assert.Null(entry.WatchedStatus);
        Assert.Equal("alice", entry.User);
    }

    [Fact]
    public void TautulliModels_DeserializesNumericAndStringValuesInNumericFields()
    {
        const string json = """
        {
            "play_duration": "3600",
            "started": 1700000000,
            "stopped": "1700003600",
            "watched_status": "0.5"
        }
        """;

        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString
        };

        var entry = JsonSerializer.Deserialize<TautulliHistoryEntry>(json, options);

        Assert.NotNull(entry);
        Assert.Equal(3600, entry!.PlayDuration);
        Assert.Equal(1700000000L, entry.Started);
        Assert.Equal(1700003600L, entry.Stopped);
        Assert.Equal(0.5f, entry.WatchedStatus);
    }

    [Fact]
    public async Task SynchronizationService_PropagatesOperationCanceledException()
    {
        var plexMock = new Mock<IPlexService>();
        var radarrMock = new Mock<IRadarrService>();
        var sonarrMock = new Mock<ISonarrService>();
        var qbitMock = new Mock<IQbittorrentService>();
        var tautulliMock = new Mock<ITautulliService>();
        var seerMock = new Mock<ISeerService>();

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var service = new SynchronizationService(
            plexMock.Object,
            radarrMock.Object,
            sonarrMock.Object,
            qbitMock.Object,
            tautulliMock.Object,
            seerMock.Object,
            Mock.Of<ILogger<SynchronizationService>>());

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            service.SyncAllAsync(false, null, cts.Token));
    }

    [Fact]
    public async Task SynchronizationService_ReturnsPartialFailureResult_WhenOneServiceThrows()
    {
        var plexMock = new Mock<IPlexService>();
        var radarrMock = new Mock<IRadarrService>();
        var sonarrMock = new Mock<ISonarrService>();
        var qbitMock = new Mock<IQbittorrentService>();
        var tautulliMock = new Mock<ITautulliService>();
        var seerMock = new Mock<ISeerService>();

        plexMock.Setup(s => s.SyncPlexDataAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        radarrMock.Setup(s => s.SyncAllInstancesAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Radarr 500"));
        sonarrMock.Setup(s => s.SyncAllInstancesAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        qbitMock.Setup(s => s.SyncAllInstancesAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        tautulliMock.Setup(s => s.SyncHistoryAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        seerMock.Setup(s => s.SyncRequestsAsync(It.IsAny<bool>(), It.IsAny<IProgress<SyncProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var service = new SynchronizationService(
            plexMock.Object,
            radarrMock.Object,
            sonarrMock.Object,
            qbitMock.Object,
            tautulliMock.Object,
            seerMock.Object,
            Mock.Of<ILogger<SynchronizationService>>());

        var result = await service.SyncAllAsync();

        Assert.False(result.AllSucceeded);
        Assert.True(result.AnyFailed);
        Assert.Equal(6, result.Services.Count);

        var failed = Assert.Single(result.FailedServices);
        Assert.Equal("Radarr", failed.ServiceName);
        Assert.Contains("Radarr 500", failed.ErrorMessage);
        Assert.Equal(5, result.Services.Count(s => s.Success));
    }
}
