using System.Text.Json;
using Microsoft.Extensions.Logging;
using Statsarr.Models;
using Statsarr.Helpers;

namespace Statsarr.Clients;

public class SeerClient : ISeerClient
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly HttpClient _httpClient;
    private readonly ILogger<SeerClient> _logger;

    public SeerClient(HttpClient httpClient, ILogger<SeerClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<SeerRequestPage> GetRequestsAsync(string url, string apiKey, int skip = 0, int take = 100, CancellationToken ct = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v1/request?skip={skip}&take={take}&filter=all&sort=added&sortDirection=asc";

        using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
        request.Headers.Add("X-Api-Key", apiKey);

        try
        {
            _logger.LogInformation("Fetching requests from Seer at {Url} (Skip {Skip}, Take {Take})", url, skip, take);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                throw new InvalidOperationException("Seer refused the API key.");
            response.EnsureSuccessStatusCode();

            using var stream = await response.Content.ReadAsStreamAsync(ct);
            return await JsonSerializer.DeserializeAsync<SeerRequestPage>(stream, JsonOptions, ct) ?? new SeerRequestPage();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch requests from Seer at {Url}", url);
            throw;
        }
    }

    public async Task<bool> TestConnectionAsync(string url, string apiKey, CancellationToken ct = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v1/settings/about";

        using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
        request.Headers.Add("X-Api-Key", apiKey);

        try
        {
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to test connection to Seer at {Url}", url);
            return false;
        }
    }
}
