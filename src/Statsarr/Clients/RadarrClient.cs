using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Statsarr.Models;
using Statsarr.Helpers;

namespace Statsarr.Clients;

public class RadarrClient : IRadarrClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<RadarrClient> _logger;

    public RadarrClient(HttpClient httpClient, ILogger<RadarrClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }


    public async Task<List<RadarrMovieResource>> GetMoviesAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/movie?apiKey={apiKey}";

        try
        {
            _logger.LogInformation("Fetching movies from Radarr at {Url}", url);
            var movies = await _httpClient.GetFromJsonAsync<List<RadarrMovieResource>>(requestUrl, cancellationToken);
            return movies ?? new List<RadarrMovieResource>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching movies from Radarr at {Url}", url);
            return new List<RadarrMovieResource>();
        }
    }

    public async Task<RadarrHistoryResponse> GetHistoryAsync(string url, string apiKey, int page = 1, int pageSize = 100, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history?apiKey={apiKey}&page={page}&pageSize={pageSize}";

        try
        {
            _logger.LogInformation("Fetching history from Radarr at {Url} (Page {Page}, Size {PageSize})", url, page, pageSize);
            var history = await _httpClient.GetFromJsonAsync<RadarrHistoryResponse>(requestUrl, cancellationToken);
            return history ?? new RadarrHistoryResponse();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching history from Radarr at {Url}", url);
            return new RadarrHistoryResponse();
        }
    }

    public async Task<List<RadarrHistoryResource>> GetMovieHistoryAsync(string url, string apiKey, int movieId, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history/movie?apiKey={apiKey}&movieId={movieId}";

        try
        {
            _logger.LogInformation("Fetching movie history from Radarr at {Url} (Movie {MovieId})", url, movieId);
            var history = await _httpClient.GetFromJsonAsync<List<RadarrHistoryResource>>(requestUrl, cancellationToken);
            return history ?? new List<RadarrHistoryResource>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching history for movie {MovieId} from Radarr at {Url}", movieId, url);
            return new List<RadarrHistoryResource>();
        }
    }

    public async Task<List<RadarrHistoryResource>> GetHistorySinceAsync(string url, string apiKey, DateTime sinceDate, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var dateStr = sinceDate.ToString("yyyy-MM-ddTHH:mm:ssZ");
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/history/since?apiKey={apiKey}&date={Uri.EscapeDataString(dateStr)}";

        try
        {
            _logger.LogInformation("Fetching history since {SinceDate} from Radarr at {Url}", dateStr, url);
            var history = await _httpClient.GetFromJsonAsync<List<RadarrHistoryResource>>(requestUrl, cancellationToken);
            return history ?? new List<RadarrHistoryResource>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching history since {SinceDate} from Radarr at {Url}", dateStr, url);
            return new List<RadarrHistoryResource>();
        }
    }

    public async Task<RadarrMovieResource?> GetMovieByIdAsync(string url, string apiKey, int movieId, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v3/movie/{movieId}?apiKey={apiKey}";

        try
        {
            _logger.LogInformation("Fetching movie ID {MovieId} from Radarr at {Url}", movieId, url);
            return await _httpClient.GetFromJsonAsync<RadarrMovieResource>(requestUrl, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching movie {MovieId} from Radarr at {Url}", movieId, url);
            return null;
        }
    }

    public async Task<RadarrSystemStatus?> GetSystemStatusAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        return await _httpClient.GetFromJsonAsync<RadarrSystemStatus>($"{url.TrimEnd('/')}/api/v3/system/status?apikey={apiKey}", cancellationToken);
    }
}
