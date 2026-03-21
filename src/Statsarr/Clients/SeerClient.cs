using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Statsarr.Models;
using Statsarr.Helpers;

namespace Statsarr.Clients;

public class SeerClient : ISeerClient
{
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
        var requestUrl = $"{url.TrimEnd('/')}/api/v1/request?skip={skip}&take={take}";

        using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
        request.Headers.Add("X-Api-Key", apiKey);

        try
        {
            _logger.LogInformation("Fetching requests from Seer at {Url} (Skip {Skip}, Take {Take})", url, skip, take);
            var response = await _httpClient.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<SeerRequestPage>(cancellationToken: ct) ?? new SeerRequestPage();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch requests from Seer at {Url}", url);
            return new SeerRequestPage();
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
            var response = await _httpClient.SendAsync(request, ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to test connection to Seer at {Url}", url);
            return false;
        }
    }
}
