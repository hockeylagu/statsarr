using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Statsarr.Models;
using Statsarr.Helpers;

namespace Statsarr.Clients;

public class RadarrClient : IRadarrClient
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly HttpClient _httpClient;
    private readonly ILogger<RadarrClient> _logger;

    public RadarrClient(HttpClient httpClient, ILogger<RadarrClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    private async Task<T?> SendGetAsync<T>(string requestUrl, string apiKey, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
        request.Headers.Add("X-Api-Key", apiKey);

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken);
    }

    private Task SendPutAsync(string requestUrl, string apiKey, object body, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Put, requestUrl, apiKey, body, cancellationToken);

    private async Task SendAsync(HttpMethod method, string requestUrl, string apiKey, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, requestUrl) { Content = body == null ? null : JsonContent.Create(body) };
        request.Headers.Add("X-Api-Key", apiKey);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task<RadarrMovieResource> GetMovieAsync(string url, string apiKey, int movieId, CancellationToken cancellationToken = default) =>
        await SendGetAsync<RadarrMovieResource>($"{UrlHelper.EnsureScheme(url).TrimEnd('/')}/api/v3/movie/{movieId}", apiKey, cancellationToken)
            ?? throw new HttpRequestException($"Radarr returned nothing for movie {movieId}.");

    // Radarr leaves everything that is not sent as it is.
    public Task SetMonitoredAsync(string url, string apiKey, int movieId, bool monitored, CancellationToken cancellationToken = default) =>
        SendPutAsync($"{UrlHelper.EnsureScheme(url).TrimEnd('/')}/api/v3/movie/editor", apiKey, new { movieIds = new[] { movieId }, monitored }, cancellationToken);

    public Task DeleteMovieAsync(string url, string apiKey, int movieId, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"{UrlHelper.EnsureScheme(url).TrimEnd('/')}/api/v3/movie/{movieId}?deleteFiles=true&addImportExclusion=false", apiKey, null, cancellationToken);

    public Task DeleteMovieFileAsync(string url, string apiKey, int fileId, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"{UrlHelper.EnsureScheme(url).TrimEnd('/')}/api/v3/moviefile/{fileId}", apiKey, null, cancellationToken);

    public async Task<List<RadarrMovieResource>> GetMoviesAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/movie";

        _logger.LogDebug("Fetching movies from Radarr at {Url}", url);
        var movies = await SendGetAsync<List<RadarrMovieResource>>(requestUrl, apiKey, cancellationToken);
        return movies ?? new List<RadarrMovieResource>();
    }

    public async Task<RadarrHistoryResponse> GetHistoryAsync(string url, string apiKey, int page = 1, int pageSize = 100, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history?page={page}&pageSize={pageSize}&sortKey=date&sortDirection=descending";

        _logger.LogDebug("Fetching history from Radarr at {Url} (Page {Page}, Size {PageSize})", url, page, pageSize);
        var history = await SendGetAsync<RadarrHistoryResponse>(requestUrl, apiKey, cancellationToken);
        return history ?? new RadarrHistoryResponse();
    }

    public async Task<List<RadarrHistoryResource>> GetHistorySinceAsync(string url, string apiKey, DateTime sinceDate, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var dateStr = UrlHelper.UtcDate(sinceDate);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history/since?date={Uri.EscapeDataString(dateStr)}";

        _logger.LogDebug("Fetching history since {SinceDate} from Radarr at {Url}", dateStr, url);
        var history = await SendGetAsync<List<RadarrHistoryResource>>(requestUrl, apiKey, cancellationToken);
        return history ?? new List<RadarrHistoryResource>();
    }

    public async Task<RadarrSystemStatus?> GetSystemStatusAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/system/status";

        return await SendGetAsync<RadarrSystemStatus>(requestUrl, apiKey, cancellationToken);
    }

    public async Task<DateTime?> GetNextRescanAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        var api = $"{UrlHelper.EnsureScheme(url).TrimEnd('/')}/api/v3";
        var settings = await SendGetAsync<RadarrMediaManagement>($"{api}/config/mediamanagement", apiKey, cancellationToken);
        if (!string.Equals(settings?.RescanAfterRefresh, "always", StringComparison.OrdinalIgnoreCase)) return null;
        var tasks = await SendGetAsync<List<RadarrTask>>($"{api}/system/task", apiKey, cancellationToken);
        return tasks?.FirstOrDefault(t => t.TaskName == "RefreshMovie")?.NextExecution?.ToUniversalTime();
    }

    private sealed record RadarrMediaManagement(string? RescanAfterRefresh);
    private sealed record RadarrTask(string? TaskName, DateTime? NextExecution);

    public async Task<List<DiskSpaceResource>> GetDiskSpaceAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/diskspace";

        return await SendGetAsync<List<DiskSpaceResource>>(requestUrl, apiKey, cancellationToken) ?? new List<DiskSpaceResource>();
    }
}
