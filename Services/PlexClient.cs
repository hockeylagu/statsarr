using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Statsarr.Models;

namespace Statsarr.Services;

public class PlexClient : IPlexClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<PlexClient> _logger;
    private const string ClientId = "Statsarr"; 
    private const string ProductName = "Statsarr";
    private const string DeviceName = "Statsarr Web";
    
    public PlexClient(HttpClient httpClient, ILogger<PlexClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<(string PinId, string Code, string ClientIdentifier)> GetOAuthPinAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Requesting new Plex OAuth PIN");
        var clientIdentifier = Guid.NewGuid().ToString();

        try
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "https://plex.tv/api/v2/pins?strong=true");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("X-Plex-Product", ProductName);
            request.Headers.Add("X-Plex-Client-Identifier", clientIdentifier);
            request.Headers.Add("X-Plex-Device", DeviceName);

            var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(content);
            
            var id = document.RootElement.GetProperty("id").TryGetInt64(out var idVal) ? idVal.ToString() : "";
            var code = document.RootElement.GetProperty("code").GetString() ?? "";

            _logger.LogInformation("Successfully retrieved Plex OAuth PIN. ID: {PinId}, Code: {PinCode}", id, code);
            return (id, code, clientIdentifier);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get Plex OAuth PIN");
            throw;
        }
    }

    public async Task<string?> CheckOAuthPinAsync(string pinId, string clientIdentifier, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Checking status for Plex OAuth PIN ID: {PinId}", pinId);

        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, $"https://plex.tv/api/v2/pins/{pinId}");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("X-Plex-Product", ProductName);
            request.Headers.Add("X-Plex-Client-Identifier", clientIdentifier);

            var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(content);

            if (document.RootElement.TryGetProperty("authToken", out var tokenElement) && tokenElement.ValueKind != JsonValueKind.Null)
            {
                var token = tokenElement.GetString();
                if (!string.IsNullOrEmpty(token))
                {
                    _logger.LogInformation("Plex OAuth PIN ID: {PinId} has been authorized", pinId);
                    return token;
                }
            }

            _logger.LogDebug("Plex OAuth PIN ID: {PinId} is still pending authorization", pinId);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking status for Plex OAuth PIN ID: {PinId}", pinId);
            throw;
        }
    }

    public async Task<List<PlexLibrary>> GetLibrariesAsync(string url, string token, CancellationToken cancellationToken = default)
    {
        var baseUrl = url.TrimEnd('/');
        var requestUrl = $"{baseUrl}/library/sections";
        
        _logger.LogInformation("Fetching Plex libraries from {Url}", baseUrl);

        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("X-Plex-Token", token);

            var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            var result = new List<PlexLibrary>();

            using var document = JsonDocument.Parse(content);
            if (document.RootElement.TryGetProperty("MediaContainer", out var container) && 
                container.TryGetProperty("Directory", out var directoryArray) && 
                directoryArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in directoryArray.EnumerateArray())
                {
                    result.Add(new PlexLibrary
                    {
                        Id = item.GetProperty("key").GetString() ?? "",
                        Title = item.GetProperty("title").GetString() ?? "",
                        Type = item.GetProperty("type").GetString() ?? ""
                    });
                }
            }

            _logger.LogInformation("Successfully retrieved {Count} libraries from Plex", result.Count);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch Plex libraries from {Url}", baseUrl);
            throw;
        }
    }

    public async Task<List<PlexMediaItem>> GetLibraryItemsAsync(string url, string token, string libraryId, CancellationToken cancellationToken = default)
    {
        var baseUrl = url.TrimEnd('/');
        var requestUrl = $"{baseUrl}/library/sections/{libraryId}/all";

        _logger.LogInformation("Fetching items for Plex library {LibraryId} from {Url}", libraryId, baseUrl);

        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("X-Plex-Token", token);

            var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            var result = new List<PlexMediaItem>();

            using var document = JsonDocument.Parse(content);
            
            if (document.RootElement.TryGetProperty("MediaContainer", out var container) && 
                container.TryGetProperty("Metadata", out var metadataArray) && 
                metadataArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var metadata in metadataArray.EnumerateArray())
                {
                    var title = metadata.GetProperty("title").GetString() ?? "";

                    if (metadata.TryGetProperty("Media", out var mediaArray) && mediaArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var media in mediaArray.EnumerateArray())
                        {
                            if (media.TryGetProperty("Part", out var partArray) && partArray.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var part in partArray.EnumerateArray())
                                {
                                    var file = part.GetProperty("file").GetString() ?? "";
                                    var size = part.GetProperty("size").GetInt64();
                                    
                                    result.Add(new PlexMediaItem
                                    {
                                        Title = title,
                                        FilePath = file,
                                        Size = size
                                    });
                                }
                            }
                        }
                    }
                }
            }

            _logger.LogInformation("Successfully retrieved {Count} items for library {LibraryId}", result.Count, libraryId);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch items for Plex library {LibraryId} from {Url}", libraryId, baseUrl);
            throw;
        }
    }
}
