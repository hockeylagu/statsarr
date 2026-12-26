using Microsoft.Extensions.Logging;
using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json.Serialization;
using Statsarr.Models;
using Statsarr.Helpers;

namespace Statsarr.Clients;

public class TautulliClient : ITautulliClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    private readonly HttpClient _httpClient;
    private readonly ILogger<TautulliClient> _logger;

    public TautulliClient(HttpClient httpClient, ILogger<TautulliClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<TautulliHistoryData?> GetHistoryAsync(string url, string apiKey, int start = 0, int length = 100, Dictionary<string, string>? extraParameters = null, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url).TrimEnd('/');
        var requestUrl = $"{url}/api/v2?apikey={Uri.EscapeDataString(apiKey)}&cmd=get_history&start={start}&length={length}";

        if (extraParameters != null)
        {
            foreach (var param in extraParameters)
            {
                requestUrl += $"&{param.Key}={Uri.EscapeDataString(param.Value)}";
            }
        }

        _logger.LogInformation("Fetching history from Tautulli at {Url} (Start {Start}, Length {Length})", url, start, length);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            // Refusals (wrong key, API turned off) come as 4xx with the reason in the usual JSON.
            if (!response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType != "application/json")
                response.EnsureSuccessStatusCode();

            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var result = await JsonSerializer.DeserializeAsync<TautulliResponse<TautulliHistoryData>>(stream, JsonOptions, cancellationToken);

            if (result?.Response.Result == "success")
            {
                return result.Response.Data;
            }

            var errorMessage = result?.Response.Message ?? "Unknown Tautulli API error";
            _logger.LogWarning("Tautulli API returned error: {Message}", errorMessage);
            throw new InvalidOperationException($"Tautulli API returned error: {errorMessage}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch Tautulli history");
            throw;
        }
    }

    public async Task<bool> TestConnectionAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url).TrimEnd('/');
        var requestUrl = $"{url}/api/v2?apikey={Uri.EscapeDataString(apiKey)}&cmd=server_status";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode) return false;

            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, default, cancellationToken);
            return document.RootElement.GetProperty("response").GetProperty("result").GetString() == "success";
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Tautulli connection test failed");
            return false;
        }
    }
}
