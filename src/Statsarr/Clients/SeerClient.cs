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

    public Task<SeerRequestPage> GetRequestsAsync(string url, string apiKey, int skip = 0, int take = 100, CancellationToken ct = default) =>
        GetRequestsAsync(url, apiKey, "all", skip, take, ct);

    public async Task<List<SeerRequest>> GetOpenRequestsAsync(string url, string apiKey, CancellationToken ct = default)
    {
        // Seer's own "unavailable" leaves out a new season of a show that it has as available.
        var open = new List<SeerRequest>();
        foreach (var filter in new[] { "pending", "approved" })
            for (var skip = 0; ;)
            {
                var page = await GetRequestsAsync(url, apiKey, filter, skip, 100, ct);
                open.AddRange(page.Results);
                skip += page.Results.Count;
                if (page.Results.Count == 0 || skip >= page.PageInfo.Results) break;
            }
        return open;
    }

    private async Task<SeerRequestPage> GetRequestsAsync(string url, string apiKey, string filter, int skip, int take, CancellationToken ct)
    {
        url = UrlHelper.EnsureScheme(url);
        var requestUrl = $"{url.TrimEnd('/')}/api/v1/request?skip={skip}&take={take}&filter={filter}&sort=added&sortDirection=asc";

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

    public async Task<string?> GetTitleAsync(string url, string apiKey, string mediaType, int tmdbId, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{UrlHelper.EnsureScheme(url).TrimEnd('/')}/api/v1/{(mediaType == "movie" ? "movie" : "tv")}/{tmdbId}");
        request.Headers.Add("X-Api-Key", apiKey);
        try
        {
            using var response = await _httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return null;
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return json.RootElement.TryGetProperty(mediaType == "movie" ? "title" : "name", out var title) ? title.GetString() : null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Only a name to show, so the sync goes on without it.
            _logger.LogInformation("Seer did not give the name of {MediaType} {TmdbId}: {Reason}", mediaType, tmdbId, ex.Message);
            return null;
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
