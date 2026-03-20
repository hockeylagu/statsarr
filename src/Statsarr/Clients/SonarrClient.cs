using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Statsarr.Models;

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

    private string EnsureScheme(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return "http://" + url;
        }
        return url;
    }

    public async Task<List<SonarrSeriesResource>> GetSeriesAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = EnsureScheme(url);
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
        url = EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/episode?apiKey={apiKey}&seriesId={seriesId}";

        try
        {
            _logger.LogInformation("Fetching episodes for series {SeriesId} from Sonarr at {Url}", seriesId, url);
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
        url = EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history?apiKey={apiKey}&page={page}&pageSize={pageSize}";

        try
        {
            _logger.LogInformation("Fetching history from Sonarr at {Url} (Page {Page}, PageSize {PageSize})", url, page, pageSize);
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
        url = EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history/series?apiKey={apiKey}&seriesId={seriesId}";

        try
        {
            _logger.LogInformation("Fetching history for series {SeriesId} from Sonarr at {Url}", seriesId, url);
            var history = await _httpClient.GetFromJsonAsync<List<SonarrHistoryResource>>(requestUrl, cancellationToken);
            return history ?? new List<SonarrHistoryResource>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching history for series {SeriesId} from Sonarr at {Url}", seriesId, url);
            return new List<SonarrHistoryResource>();
        }
    }
    public async Task<SonarrSystemStatus?> GetSystemStatusAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        return await _httpClient.GetFromJsonAsync<SonarrSystemStatus>($"{url.TrimEnd('/')}/api/v3/system/status?apikey={apiKey}", cancellationToken);
    }
}
