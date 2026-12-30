using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Statsarr.Models;
using Statsarr.Helpers;

namespace Statsarr.Clients;

public class SonarrClient : ISonarrClient
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly HttpClient _httpClient;
    private readonly ILogger<SonarrClient> _logger;

    public SonarrClient(HttpClient httpClient, ILogger<SonarrClient> logger)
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

    public async Task<JsonObject> GetSeriesJsonAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default) =>
        await SendGetAsync<JsonObject>($"{UrlHelper.EnsureScheme(url).TrimEnd('/')}/api/v3/series/{seriesId}", apiKey, cancellationToken)
            ?? throw new HttpRequestException($"Sonarr returned nothing for series {seriesId}.");

    public Task UpdateSeriesAsync(string url, string apiKey, int seriesId, JsonObject series, CancellationToken cancellationToken = default) =>
        SendPutAsync($"{UrlHelper.EnsureScheme(url).TrimEnd('/')}/api/v3/series/{seriesId}", apiKey, series, cancellationToken);

    public Task DeleteSeriesAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"{UrlHelper.EnsureScheme(url).TrimEnd('/')}/api/v3/series/{seriesId}?deleteFiles=true&addImportListExclusion=false", apiKey, null, cancellationToken);

    public Task DeleteEpisodeFilesAsync(string url, string apiKey, IReadOnlyCollection<int> fileIds, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"{UrlHelper.EnsureScheme(url).TrimEnd('/')}/api/v3/episodefile/bulk", apiKey, new { episodeFileIds = fileIds }, cancellationToken);

    public Task SetEpisodesMonitoredAsync(string url, string apiKey, IReadOnlyCollection<int> episodeIds, bool monitored, CancellationToken cancellationToken = default) =>
        SendPutAsync($"{UrlHelper.EnsureScheme(url).TrimEnd('/')}/api/v3/episode/monitor", apiKey, new { episodeIds, monitored }, cancellationToken);

    public async Task<List<SonarrSeriesResource>> GetSeriesAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/series";

        _logger.LogDebug("Fetching series from Sonarr at {Url}", url);
        var series = await SendGetAsync<List<SonarrSeriesResource>>(requestUrl, apiKey, cancellationToken);
        return series ?? new List<SonarrSeriesResource>();
    }

    public async Task<List<SonarrEpisodeResource>> GetEpisodesAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/episode?seriesId={seriesId}&includeEpisodeFile=true";

        _logger.LogDebug("Fetching episodes from Sonarr at {Url} (Series {SeriesId})", url, seriesId);
        var episodes = await SendGetAsync<List<SonarrEpisodeResource>>(requestUrl, apiKey, cancellationToken);
        return episodes ?? new List<SonarrEpisodeResource>();
    }

    public async Task<SonarrHistoryResponse> GetHistoryAsync(string url, string apiKey, int page = 1, int pageSize = 100, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history?page={page}&pageSize={pageSize}&sortKey=date&sortDirection=descending";

        _logger.LogDebug("Fetching history from Sonarr at {Url} (Page {Page}, Size {PageSize})", url, page, pageSize);
        var history = await SendGetAsync<SonarrHistoryResponse>(requestUrl, apiKey, cancellationToken);
        return history ?? new SonarrHistoryResponse();
    }

    public async Task<List<SonarrHistoryResource>> GetSeriesHistoryAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history/series?seriesId={seriesId}";

        _logger.LogDebug("Fetching series history from Sonarr at {Url} (Series {SeriesId})", url, seriesId);
        var history = await SendGetAsync<List<SonarrHistoryResource>>(requestUrl, apiKey, cancellationToken);
        return history ?? new List<SonarrHistoryResource>();
    }

    public async Task<List<SonarrHistoryResource>> GetHistorySinceAsync(string url, string apiKey, DateTime sinceDate, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var dateStr = UrlHelper.UtcDate(sinceDate);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history/since?date={Uri.EscapeDataString(dateStr)}";

        _logger.LogDebug("Fetching history since {SinceDate} from Sonarr at {Url}", dateStr, url);
        var history = await SendGetAsync<List<SonarrHistoryResource>>(requestUrl, apiKey, cancellationToken);
        return history ?? new List<SonarrHistoryResource>();
    }

    public async Task<SonarrSystemStatus?> GetSystemStatusAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/system/status";

        return await SendGetAsync<SonarrSystemStatus>(requestUrl, apiKey, cancellationToken);
    }

    public async Task<List<DiskSpaceResource>> GetDiskSpaceAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/diskspace";

        return await SendGetAsync<List<DiskSpaceResource>>(requestUrl, apiKey, cancellationToken) ?? new List<DiskSpaceResource>();
    }
}
