using Microsoft.Extensions.Logging;
using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Statsarr.Models;

namespace Statsarr.Clients;

public class TautulliClient : ITautulliClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<TautulliClient> _logger;

    public TautulliClient(HttpClient httpClient, ILogger<TautulliClient> logger)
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

    public async Task<TautulliHistoryData?> GetHistoryAsync(string url, string apiKey, int start = 0, int length = 100, CancellationToken cancellationToken = default)
    {
        url = EnsureScheme(url).TrimEnd('/');
        var requestUrl = $"{url}/api/v2?apikey={apiKey}&cmd=get_history&start={start}&length={length}";

        _logger.LogInformation("Fetching Tautulli history from {Url} (start={Start}, length={Length})", url, start, length);

        try
        {
            var response = await _httpClient.GetAsync(requestUrl, cancellationToken);
            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            var result = JsonSerializer.Deserialize<TautulliResponse<TautulliHistoryData>>(content);

            if (result?.Response.Result == "success")
            {
                return result.Response.Data;
            }

            _logger.LogWarning("Tautulli API returned error: {Message}", result?.Response.Message);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch Tautulli history");
            throw;
        }
    }

    public async Task<bool> TestConnectionAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = EnsureScheme(url).TrimEnd('/');
        var requestUrl = $"{url}/api/v2?apikey={apiKey}&cmd=get_status";

        try
        {
            var response = await _httpClient.GetAsync(requestUrl, cancellationToken);
            if (!response.IsSuccessStatusCode) return false;

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(content);
            return document.RootElement.GetProperty("response").GetProperty("result").GetString() == "success";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Tautulli connection test failed");
            return false;
        }
    }
}
