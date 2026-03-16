using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Statsarr.Services;

public class PlexService : IPlexService
{
    private readonly HttpClient _httpClient;
    private const string ClientId = "Statsarr"; 
    private const string ProductName = "Statsarr";
    private const string DeviceName = "Statsarr Web";

    public PlexService(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<(string PinId, string Code, string ClientIdentifier)> GetOAuthPinAsync(CancellationToken cancellationToken = default)
    {
        var clientIdentifier = Guid.NewGuid().ToString();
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

        return (id, code, clientIdentifier);
    }

    public async Task<string?> CheckOAuthPinAsync(string pinId, string clientIdentifier, CancellationToken cancellationToken = default)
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
            return tokenElement.GetString();
        }

        return null;
    }

    public async Task<List<PlexLibrary>> GetLibrariesAsync(string url, string token, CancellationToken cancellationToken = default)
    {
        var baseUrl = url.TrimEnd('/');
        var requestUrl = $"{baseUrl}/library/sections";
        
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

        return result;
    }

    public async Task<List<PlexMediaItem>> GetLibraryItemsAsync(string url, string token, string libraryId, CancellationToken cancellationToken = default)
    {
        var baseUrl = url.TrimEnd('/');
        var requestUrl = $"{baseUrl}/library/sections/{libraryId}/all";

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

        return result;
    }
}
