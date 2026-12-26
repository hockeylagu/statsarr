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
using Statsarr.Helpers;

namespace Statsarr.Clients;

public class PlexClient : IPlexClient
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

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
        _logger.LogInformation("Requesting Plex OAuth PIN");
        var clientIdentifier = Guid.NewGuid().ToString();

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://plex.tv/api/v2/pins?strong=true");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("X-Plex-Product", ProductName);
            request.Headers.Add("X-Plex-Client-Identifier", clientIdentifier);
            request.Headers.Add("X-Plex-Device", DeviceName);

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(content);

            var id = document.RootElement.GetProperty("id").TryGetInt64(out var idVal) ? idVal.ToString() : "";
            var code = document.RootElement.GetProperty("code").GetString() ?? "";

            _logger.LogInformation("Successfully retrieved Plex OAuth PIN. ID: {PinId}, Code: {PinCode}", id, code);
            return (id, code, clientIdentifier);
        }
        catch (OperationCanceledException)
        {
            throw;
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
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://plex.tv/api/v2/pins/{pinId}");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("X-Plex-Product", ProductName);
            request.Headers.Add("X-Plex-Client-Identifier", clientIdentifier);

            using var response = await _httpClient.SendAsync(request, cancellationToken);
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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking status for Plex OAuth PIN ID: {PinId}", pinId);
            throw;
        }
    }

    public async Task<List<PlexLibrary>> GetLibrariesAsync(string url, string token, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var baseUrl = url.TrimEnd('/');
        var requestUrl = $"{baseUrl}/library/sections";

        _logger.LogInformation("Fetching libraries from Plex at {Url}", baseUrl);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("X-Plex-Token", token);

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var container = await JsonSerializer.DeserializeAsync<PlexRootResponse>(stream, JsonOptions, cancellationToken);

            var result = new List<PlexLibrary>();
            if (container?.MediaContainer?.Directory != null)
            {
                foreach (var item in container.MediaContainer.Directory)
                {
                    result.Add(new PlexLibrary
                    {
                        Id = item.Key ?? "",
                        Title = item.Title ?? "",
                        Type = item.Type ?? ""
                    });
                }
            }

            _logger.LogInformation("Successfully retrieved {Count} libraries from Plex", result.Count);
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch Plex libraries from {Url}", baseUrl);
            throw;
        }
    }

    public async Task<List<PlexMovie>> GetMoviesAsync(string url, string token, string libraryId, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var baseUrl = url.TrimEnd('/');
        var requestUrl = $"{baseUrl}/library/sections/{libraryId}/all?sort=addedAt:desc&includeGuids=1";

        _logger.LogInformation("Fetching movies from Plex at {Url} (Library {LibraryId})", baseUrl, libraryId);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("X-Plex-Token", token);

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var container = await JsonSerializer.DeserializeAsync<PlexRootResponse>(stream, JsonOptions, cancellationToken);

            var result = new List<PlexMovie>();
            if (container?.MediaContainer?.Metadata != null)
            {
                foreach (var metadata in container.MediaContainer.Metadata)
                {
                    var (tmdbId, _, imdbId) = ParsePlexGuids(metadata.Guid);
                    var movie = new PlexMovie
                    {
                        PlexKey = metadata.RatingKey ?? "",
                        Title = metadata.Title ?? "",
                        Year = metadata.Year,
                        TmdbId = tmdbId,
                        ImdbId = imdbId,
                        AddedAt = DateTimeOffset.FromUnixTimeSeconds(metadata.AddedAt).UtcDateTime
                    };

                    if (metadata.Media != null)
                    {
                        foreach (var mediaEl in metadata.Media)
                        {
                            if (mediaEl.Part != null && mediaEl.Part.Count > 0)
                            {
                                foreach (var part in mediaEl.Part)
                                {
                                    movie.Media.Add(new PlexMedia
                                    {
                                        Duration = mediaEl.Duration ?? 0,
                                        Bitrate = mediaEl.Bitrate ?? 0,
                                        VideoCodec = mediaEl.VideoCodec ?? "",
                                        AudioCodec = mediaEl.AudioCodec ?? "",
                                        Container = mediaEl.Container ?? "",
                                        Resolution = mediaEl.VideoResolution ?? "",
                                        FilePath = part.File ?? "",
                                        Size = part.Size ?? 0
                                    });
                                }
                            }
                            else
                            {
                                movie.Media.Add(new PlexMedia
                                {
                                    Duration = mediaEl.Duration ?? 0,
                                    Bitrate = mediaEl.Bitrate ?? 0,
                                    VideoCodec = mediaEl.VideoCodec ?? "",
                                    AudioCodec = mediaEl.AudioCodec ?? "",
                                    Container = mediaEl.Container ?? "",
                                    Resolution = mediaEl.VideoResolution ?? ""
                                });
                            }
                        }
                    }
                    result.Add(movie);
                }
            }

            _logger.LogInformation("Successfully retrieved {Count} movies for library {LibraryId}", result.Count, libraryId);
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch movies for Plex library {LibraryId} from {Url}", libraryId, baseUrl);
            throw;
        }
    }

    public async Task<List<PlexShow>> GetShowsAsync(string url, string token, string libraryId, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var baseUrl = url.TrimEnd('/');
        var requestUrl = $"{baseUrl}/library/sections/{libraryId}/all?sort=addedAt:desc&includeGuids=1";

        _logger.LogInformation("Fetching shows from Plex at {Url} (Library {LibraryId})", baseUrl, libraryId);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("X-Plex-Token", token);

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var container = await JsonSerializer.DeserializeAsync<PlexRootResponse>(stream, JsonOptions, cancellationToken);

            var result = new List<PlexShow>();
            if (container?.MediaContainer?.Metadata != null)
            {
                foreach (var metadata in container.MediaContainer.Metadata)
                {
                    var (tmdbId, tvdbId, imdbId) = ParsePlexGuids(metadata.Guid);
                    result.Add(new PlexShow
                    {
                        PlexKey = metadata.RatingKey ?? "",
                        Title = metadata.Title ?? "",
                        Year = metadata.Year,
                        TvdbId = tvdbId,
                        TmdbId = tmdbId,
                        ImdbId = imdbId,
                        AddedAt = DateTimeOffset.FromUnixTimeSeconds(metadata.AddedAt).UtcDateTime
                    });
                }
            }

            _logger.LogInformation("Successfully retrieved {Count} shows for library {LibraryId}", result.Count, libraryId);
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch shows for Plex library {LibraryId} from {Url}", libraryId, baseUrl);
            throw;
        }
    }

    private static (int? TmdbId, int? TvdbId, string? ImdbId) ParsePlexGuids(List<PlexGuidDto>? guids)
    {
        if (guids == null || guids.Count == 0)
            return (null, null, null);

        int? tmdbId = null;
        int? tvdbId = null;
        string? imdbId = null;

        foreach (var g in guids)
        {
            if (string.IsNullOrWhiteSpace(g.Id)) continue;

            if (g.Id.StartsWith("tmdb://", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(g.Id.AsSpan(7), out var parsedTmdb))
            {
                tmdbId = parsedTmdb;
            }
            else if (g.Id.StartsWith("tvdb://", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(g.Id.AsSpan(7), out var parsedTvdb))
            {
                tvdbId = parsedTvdb;
            }
            else if (g.Id.StartsWith("imdb://", StringComparison.OrdinalIgnoreCase))
            {
                imdbId = g.Id.Substring(7);
            }
        }

        return (tmdbId, tvdbId, imdbId);
    }

    public async Task<List<PlexEpisode>> GetEpisodesAsync(string url, string token, string libraryId, int start = 0, int size = 0, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var baseUrl = url.TrimEnd('/');
        // type=4 is for episodes
        var requestUrl = $"{baseUrl}/library/sections/{libraryId}/all?type=4&sort=addedAt:desc";
        if (size > 0)
        {
            requestUrl += $"&X-Plex-Container-Start={start}&X-Plex-Container-Size={size}";
        }

        _logger.LogInformation("Fetching episodes from Plex at {Url} (Library {LibraryId})", baseUrl, libraryId);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("X-Plex-Token", token);

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var container = await JsonSerializer.DeserializeAsync<PlexRootResponse>(stream, JsonOptions, cancellationToken);

            var result = new List<PlexEpisode>();
            if (container?.MediaContainer?.Metadata != null)
            {
                foreach (var metadata in container.MediaContainer.Metadata)
                {
                    var episode = new PlexEpisode
                    {
                        PlexKey = metadata.RatingKey ?? "",
                        ShowPlexKey = metadata.GrandparentRatingKey ?? "",
                        Title = metadata.Title ?? "",
                        SeasonNumber = metadata.ParentIndex ?? 0,
                        EpisodeNumber = metadata.Index ?? 0,
                        AddedAt = DateTimeOffset.FromUnixTimeSeconds(metadata.AddedAt).UtcDateTime
                    };

                    if (metadata.Media != null)
                    {
                        foreach (var mediaEl in metadata.Media)
                        {
                            if (mediaEl.Part != null && mediaEl.Part.Count > 0)
                            {
                                foreach (var part in mediaEl.Part)
                                {
                                    episode.Media.Add(new PlexMedia
                                    {
                                        Duration = mediaEl.Duration ?? 0,
                                        Bitrate = mediaEl.Bitrate ?? 0,
                                        VideoCodec = mediaEl.VideoCodec ?? "",
                                        AudioCodec = mediaEl.AudioCodec ?? "",
                                        Container = mediaEl.Container ?? "",
                                        Resolution = mediaEl.VideoResolution ?? "",
                                        FilePath = part.File ?? "",
                                        Size = part.Size ?? 0
                                    });
                                }
                            }
                            else
                            {
                                episode.Media.Add(new PlexMedia
                                {
                                    Duration = mediaEl.Duration ?? 0,
                                    Bitrate = mediaEl.Bitrate ?? 0,
                                    VideoCodec = mediaEl.VideoCodec ?? "",
                                    AudioCodec = mediaEl.AudioCodec ?? "",
                                    Container = mediaEl.Container ?? "",
                                    Resolution = mediaEl.VideoResolution ?? ""
                                });
                            }
                        }
                    }
                    result.Add(episode);
                }
            }

            _logger.LogInformation("Successfully retrieved {Count} episodes for library {LibraryId}", result.Count, libraryId);
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch episodes for Plex library {LibraryId} from {Url}", libraryId, baseUrl);
            throw;
        }
    }

    public async Task<PlexUser?> GetPlexUserAsync(string url, string token, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{url.TrimEnd('/')}/user");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("X-Plex-Token", token);

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var result = await JsonSerializer.DeserializeAsync<PlexUserResponse>(stream, JsonOptions, cancellationToken);
            return result?.User;
        }

        return null;
    }
}
