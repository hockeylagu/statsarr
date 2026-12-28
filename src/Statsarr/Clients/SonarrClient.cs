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

    private async Task SendPutAsync(string requestUrl, string apiKey, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, requestUrl) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Api-Key", apiKey);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task<JsonObject> GetSeriesJsonAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default) =>
        await SendGetAsync<JsonObject>($"{UrlHelper.EnsureScheme(url).TrimEnd('/')}/api/v3/series/{seriesId}", apiKey, cancellationToken)
            ?? throw new HttpRequestException($"Sonarr returned nothing for series {seriesId}.");

    public Task UpdateSeriesAsync(string url, string apiKey, int seriesId, JsonObject series, CancellationToken cancellationToken = default) =>
        SendPutAsync($"{UrlHelper.EnsureScheme(url).TrimEnd('/')}/api/v3/series/{seriesId}", apiKey, series, cancellationToken);

    public async Task<List<SonarrSeriesResource>> GetSeriesAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/series";

        try
        {
            _logger.LogInformation("Fetching series from Sonarr at {Url}", url);
            var series = await SendGetAsync<List<SonarrSeriesResource>>(requestUrl, apiKey, cancellationToken);
            return series ?? new List<SonarrSeriesResource>();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching series from Sonarr at {Url}", url);
            throw;
        }
    }

    public async Task<List<SonarrEpisodeResource>> GetEpisodesAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/episode?seriesId={seriesId}&includeEpisodeFile=true";

        try
        {
            _logger.LogInformation("Fetching episodes from Sonarr at {Url} (Series {SeriesId})", url, seriesId);
            var episodes = await SendGetAsync<List<SonarrEpisodeResource>>(requestUrl, apiKey, cancellationToken);
            return episodes ?? new List<SonarrEpisodeResource>();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching episodes for series {SeriesId} from Sonarr at {Url}", seriesId, url);
            throw;
        }
    }

    public async Task<SonarrHistoryResponse> GetHistoryAsync(string url, string apiKey, int page = 1, int pageSize = 100, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history?page={page}&pageSize={pageSize}&sortKey=date&sortDirection=descending";

        try
        {
            _logger.LogInformation("Fetching history from Sonarr at {Url} (Page {Page}, Size {PageSize})", url, page, pageSize);
            var history = await SendGetAsync<SonarrHistoryResponse>(requestUrl, apiKey, cancellationToken);
            return history ?? new SonarrHistoryResponse();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching history from Sonarr at {Url}", url);
            throw;
        }
    }

    public async Task<List<SonarrHistoryResource>> GetSeriesHistoryAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history/series?seriesId={seriesId}";

        try
        {
            _logger.LogInformation("Fetching series history from Sonarr at {Url} (Series {SeriesId})", url, seriesId);
            var history = await SendGetAsync<List<SonarrHistoryResource>>(requestUrl, apiKey, cancellationToken);
            return history ?? new List<SonarrHistoryResource>();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching history for series {SeriesId} from Sonarr at {Url}", seriesId, url);
            throw;
        }
    }

    public async Task<List<SonarrHistoryResource>> GetHistorySinceAsync(string url, string apiKey, DateTime sinceDate, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var dateStr = UrlHelper.UtcDate(sinceDate);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history/since?date={Uri.EscapeDataString(dateStr)}";

        try
        {
            _logger.LogInformation("Fetching history since {SinceDate} from Sonarr at {Url}", dateStr, url);
            var history = await SendGetAsync<List<SonarrHistoryResource>>(requestUrl, apiKey, cancellationToken);
            return history ?? new List<SonarrHistoryResource>();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching history since {SinceDate} from Sonarr at {Url}", dateStr, url);
            throw;
        }
    }

    public async Task<SonarrSystemStatus?> GetSystemStatusAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/system/status";

        try
        {
            return await SendGetAsync<SonarrSystemStatus>(requestUrl, apiKey, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching system status from Sonarr at {Url}", url);
            throw;
        }
    }

    public async Task<List<DiskSpaceResource>> GetDiskSpaceAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/diskspace";

        try
        {
            return await SendGetAsync<List<DiskSpaceResource>>(requestUrl, apiKey, cancellationToken) ?? new List<DiskSpaceResource>();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching disk space from Sonarr at {Url}", url);
            throw;
        }
    }
}
