using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Statsarr.Models;
using Statsarr.Helpers;

namespace Statsarr.Clients;

public class SonarrClient : ISonarrClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<SonarrClient> _logger;

    public SonarrClient(HttpClient httpClient, ILogger<SonarrClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }


    public async Task<List<SonarrSeriesResource>> GetSeriesAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/series?apiKey={apiKey}";

        try
        {
            _logger.LogInformation("Fetching series from Sonarr at {Url}", url);
            var series = await _httpClient.GetFromJsonAsync<List<SonarrSeriesResource>>(requestUrl, cancellationToken);
            return series ?? new List<SonarrSeriesResource>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching series from Sonarr at {Url}", url);
            return new List<SonarrSeriesResource>();
        }
    }

    public async Task<List<SonarrEpisodeResource>> GetEpisodesAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/episode?apiKey={apiKey}&seriesId={seriesId}";

        try
        {
            _logger.LogInformation("Fetching episodes from Sonarr at {Url} (Series {SeriesId})", url, seriesId);
            var episodes = await _httpClient.GetFromJsonAsync<List<SonarrEpisodeResource>>(requestUrl, cancellationToken);
            return episodes ?? new List<SonarrEpisodeResource>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching episodes for series {SeriesId} from Sonarr at {Url}", seriesId, url);
            return new List<SonarrEpisodeResource>();
        }
    }

    public async Task<SonarrHistoryResponse> GetHistoryAsync(string url, string apiKey, int page = 1, int pageSize = 100, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history?apiKey={apiKey}&page={page}&pageSize={pageSize}";

        try
        {
            _logger.LogInformation("Fetching history from Sonarr at {Url} (Page {Page}, Size {PageSize})", url, page, pageSize);
            var history = await _httpClient.GetFromJsonAsync<SonarrHistoryResponse>(requestUrl, cancellationToken);
            return history ?? new SonarrHistoryResponse();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching history from Sonarr at {Url}", url);
            return new SonarrHistoryResponse();
        }
    }

    public async Task<List<SonarrHistoryResource>> GetSeriesHistoryAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history/series?apiKey={apiKey}&seriesId={seriesId}";

        try
        {
            _logger.LogInformation("Fetching series history from Sonarr at {Url} (Series {SeriesId})", url, seriesId);
            var history = await _httpClient.GetFromJsonAsync<List<SonarrHistoryResource>>(requestUrl, cancellationToken);
            return history ?? new List<SonarrHistoryResource>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching history for series {SeriesId} from Sonarr at {Url}", seriesId, url);
            return new List<SonarrHistoryResource>();
        }
    }

    public async Task<List<SonarrHistoryResource>> GetHistorySinceAsync(string url, string apiKey, DateTime sinceDate, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var dateStr = sinceDate.ToString("yyyy-MM-ddTHH:mm:ssZ");
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history/since?apiKey={apiKey}&date={Uri.EscapeDataString(dateStr)}";

        try
        {
            _logger.LogInformation("Fetching history since {SinceDate} from Sonarr at {Url}", dateStr, url);
            var history = await _httpClient.GetFromJsonAsync<List<SonarrHistoryResource>>(requestUrl, cancellationToken);
            return history ?? new List<SonarrHistoryResource>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching history since {SinceDate} from Sonarr at {Url}", dateStr, url);
            return new List<SonarrHistoryResource>();
        }
    }

    public async Task<SonarrSeriesResource?> GetSeriesByIdAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/series/{seriesId}?apiKey={apiKey}";

        try
        {
            _logger.LogInformation("Fetching series ID {SeriesId} from Sonarr at {Url}", seriesId, url);
            return await _httpClient.GetFromJsonAsync<SonarrSeriesResource>(requestUrl, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching series {SeriesId} from Sonarr at {Url}", seriesId, url);
            return null;
        }
    }

    public async Task<SonarrSystemStatus?> GetSystemStatusAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        return await _httpClient.GetFromJsonAsync<SonarrSystemStatus>($"{url.TrimEnd('/')}/api/v3/system/status?apikey={apiKey}", cancellationToken);
    }
}
