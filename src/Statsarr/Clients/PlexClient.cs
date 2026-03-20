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

namespace Statsarr.Clients;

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
        url = EnsureScheme(url);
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

    public async Task<List<PlexMovie>> GetMoviesAsync(string url, string token, string libraryId, CancellationToken cancellationToken = default)
    {
        url = EnsureScheme(url);
        var baseUrl = url.TrimEnd('/');
        var requestUrl = $"{baseUrl}/library/sections/{libraryId}/all";

        _logger.LogInformation("Fetching movies for Plex library {LibraryId} from {Url}", libraryId, baseUrl);

        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("X-Plex-Token", token);

            var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            var result = new List<PlexMovie>();

            using var document = JsonDocument.Parse(content);
            if (document.RootElement.TryGetProperty("MediaContainer", out var container) &&
                container.TryGetProperty("Metadata", out var metadataArray) &&
                metadataArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var metadata in metadataArray.EnumerateArray())
                {
                    var movie = new PlexMovie
                    {
                        PlexKey = metadata.GetProperty("ratingKey").GetString() ?? "",
                        Title = metadata.GetProperty("title").GetString() ?? "",
                        Year = metadata.TryGetProperty("year", out var yearEl) ? yearEl.GetInt32() : null,
                        AddedAt = DateTimeOffset.FromUnixTimeSeconds(metadata.GetProperty("addedAt").GetInt64()).UtcDateTime
                    };

                    if (metadata.TryGetProperty("Media", out var mediaArray) && mediaArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var mediaEl in mediaArray.EnumerateArray())
                        {
                            var media = new PlexMedia
                            {
                                Duration = mediaEl.TryGetProperty("duration", out var durEl) ? durEl.GetInt64() : 0,
                                Bitrate = mediaEl.TryGetProperty("bitrate", out var bitEl) ? bitEl.GetInt32() : 0,
                                VideoCodec = mediaEl.TryGetProperty("videoCodec", out var vcEl) ? vcEl.GetString() ?? "" : "",
                                AudioCodec = mediaEl.TryGetProperty("audioCodec", out var acEl) ? acEl.GetString() ?? "" : "",
                                Container = mediaEl.TryGetProperty("container", out var conEl) ? conEl.GetString() ?? "" : "",
                                Resolution = mediaEl.TryGetProperty("videoResolution", out var resEl) ? resEl.GetString() ?? "" : ""
                            };

                            if (mediaEl.TryGetProperty("Part", out var partArray) && partArray.ValueKind == JsonValueKind.Array && partArray.GetArrayLength() > 0)
                            {
                                var part = partArray[0];
                                media.FilePath = part.GetProperty("file").GetString() ?? "";
                                media.Size = part.TryGetProperty("size", out var sizeEl) ? sizeEl.GetInt64() : 0;
                            }
                            movie.Media.Add(media);
                        }
                    }
                    result.Add(movie);
                }
            }

            _logger.LogInformation("Successfully retrieved {Count} movies for library {LibraryId}", result.Count, libraryId);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch movies for Plex library {LibraryId} from {Url}", libraryId, baseUrl);
            throw;
        }
    }

    public async Task<List<PlexShow>> GetShowsAsync(string url, string token, string libraryId, CancellationToken cancellationToken = default)
    {
        url = EnsureScheme(url);
        var baseUrl = url.TrimEnd('/');
        var requestUrl = $"{baseUrl}/library/sections/{libraryId}/all";

        _logger.LogInformation("Fetching shows for Plex library {LibraryId} from {Url}", libraryId, baseUrl);

        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("X-Plex-Token", token);

            var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            var result = new List<PlexShow>();

            using var document = JsonDocument.Parse(content);
            if (document.RootElement.TryGetProperty("MediaContainer", out var container) &&
                container.TryGetProperty("Metadata", out var metadataArray) &&
                metadataArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var metadata in metadataArray.EnumerateArray())
                {
                    result.Add(new PlexShow
                    {
                        PlexKey = metadata.GetProperty("ratingKey").GetString() ?? "",
                        Title = metadata.GetProperty("title").GetString() ?? "",
                        Year = metadata.TryGetProperty("year", out var yearEl) ? yearEl.GetInt32() : null,
                        AddedAt = DateTimeOffset.FromUnixTimeSeconds(metadata.GetProperty("addedAt").GetInt64()).UtcDateTime
                    });
                }
            }

            _logger.LogInformation("Successfully retrieved {Count} shows for library {LibraryId}", result.Count, libraryId);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch shows for Plex library {LibraryId} from {Url}", libraryId, baseUrl);
            throw;
        }
    }

    public async Task<List<PlexEpisode>> GetEpisodesAsync(string url, string token, string libraryId, CancellationToken cancellationToken = default)
    {
        url = EnsureScheme(url);
        var baseUrl = url.TrimEnd('/');
        // type=4 is for episodes
        var requestUrl = $"{baseUrl}/library/sections/{libraryId}/all?type=4";

        _logger.LogInformation("Fetching episodes for Plex library {LibraryId} from {Url}", libraryId, baseUrl);

        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("X-Plex-Token", token);

            var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            var result = new List<PlexEpisode>();

            using var document = JsonDocument.Parse(content);
            if (document.RootElement.TryGetProperty("MediaContainer", out var container) &&
                container.TryGetProperty("Metadata", out var metadataArray) &&
                metadataArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var metadata in metadataArray.EnumerateArray())
                {
                    var episode = new PlexEpisode
                    {
                        PlexKey = metadata.GetProperty("ratingKey").GetString() ?? "",
                        ShowPlexKey = metadata.TryGetProperty("grandparentRatingKey", out var gprkEl) ? gprkEl.GetString() ?? "" : "",
                        Title = metadata.GetProperty("title").GetString() ?? "",
                        SeasonNumber = metadata.TryGetProperty("parentIndex", out var piEl) ? piEl.GetInt32() : 0,
                        EpisodeNumber = metadata.TryGetProperty("index", out var idxEl) ? idxEl.GetInt32() : 0,
                        AddedAt = DateTimeOffset.FromUnixTimeSeconds(metadata.GetProperty("addedAt").GetInt64()).UtcDateTime
                    };

                    if (metadata.TryGetProperty("Media", out var mediaArray) && mediaArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var mediaEl in mediaArray.EnumerateArray())
                        {
                            var media = new PlexMedia
                            {
                                Duration = mediaEl.TryGetProperty("duration", out var durEl) ? durEl.GetInt64() : 0,
                                Bitrate = mediaEl.TryGetProperty("bitrate", out var bitEl) ? bitEl.GetInt32() : 0,
                                VideoCodec = mediaEl.TryGetProperty("videoCodec", out var vcEl) ? vcEl.GetString() ?? "" : "",
                                AudioCodec = mediaEl.TryGetProperty("audioCodec", out var acEl) ? acEl.GetString() ?? "" : "",
                                Container = mediaEl.TryGetProperty("container", out var conEl) ? conEl.GetString() ?? "" : "",
                                Resolution = mediaEl.TryGetProperty("videoResolution", out var resEl) ? resEl.GetString() ?? "" : ""
                            };

                            if (mediaEl.TryGetProperty("Part", out var partArray) && partArray.ValueKind == JsonValueKind.Array && partArray.GetArrayLength() > 0)
                            {
                                var part = partArray[0];
                                media.FilePath = part.GetProperty("file").GetString() ?? "";
                                media.Size = part.TryGetProperty("size", out var sizeEl) ? sizeEl.GetInt64() : 0;
                            }
                            episode.Media.Add(media);
                        }
                    }
                    result.Add(episode);
                }
            }

            _logger.LogInformation("Successfully retrieved {Count} episodes for library {LibraryId}", result.Count, libraryId);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch episodes for Plex library {LibraryId} from {Url}", libraryId, baseUrl);
            throw;
        }
    }
    public async Task<PlexUser?> GetPlexUserAsync(string url, string token, CancellationToken cancellationToken = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"{url.TrimEnd('/')}/user?X-Plex-Token={token}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var response = await _httpClient.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            var result = JsonSerializer.Deserialize<PlexUserResponse>(content);
            return result?.User;
        }

        return null;
    }

    private class PlexUserResponse
    {
        [JsonPropertyName("user")]
        public PlexUser? User { get; set; }
    }
}
