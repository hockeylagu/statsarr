using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Clients;

// Reference: https://developer.plex.tv/pms/
public class PlexClient : IPlexClient
{
    public const int PageSize = 500;
    private const string ProductName = "Statsarr";
    private const string PlexTv = "https://plex.tv/api/v2";
    // Names are case-sensitive: Plex sends both "guid" (its own ID) and "Guid" (the list of external IDs).
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly HttpClient _httpClient;
    private readonly ILogger<PlexClient> _logger;

    public PlexClient(HttpClient httpClient, ILogger<PlexClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<(string PinId, string Code)> GetOAuthPinAsync(string clientIdentifier, CancellationToken cancellationToken = default)
    {
        var pin = await SendAsync<PlexPinDto>(HttpMethod.Post, $"{PlexTv}/pins?strong=true", clientIdentifier, null, cancellationToken);
        if (pin is not { Id: > 0 } || string.IsNullOrEmpty(pin.Code))
            throw new InvalidDataException("Plex did not return a sign-in code.");
        _logger.LogDebug("Requested Plex sign-in PIN {PinId}", pin.Id);
        return (pin.Id.ToString(), pin.Code);
    }

    public async Task<string?> CheckOAuthPinAsync(string pinId, string clientIdentifier, CancellationToken cancellationToken = default)
    {
        var pin = await SendAsync<PlexPinDto>(HttpMethod.Get, $"{PlexTv}/pins/{pinId}", clientIdentifier, null, cancellationToken);
        return string.IsNullOrEmpty(pin?.AuthToken) ? null : pin.AuthToken;
    }

    public async Task<string?> GetServerTokenAsync(string url, string accountToken, string clientIdentifier, CancellationToken cancellationToken = default)
    {
        var identity = await SendAsync<PlexRootResponse>(HttpMethod.Get, $"{BaseUrl(url)}/identity", clientIdentifier, null, cancellationToken);
        var machine = identity?.MediaContainer?.MachineIdentifier;
        if (string.IsNullOrEmpty(machine)) return null;
        var resources = await SendAsync<List<PlexResourceDto>>(HttpMethod.Get,
            "https://clients.plex.tv/api/v2/resources?includeHttps=1&includeRelay=1&includeIPv6=1", clientIdentifier, accountToken, cancellationToken);
        var token = resources?.FirstOrDefault(r => r.ClientIdentifier == machine)?.AccessToken;
        return string.IsNullOrEmpty(token) ? null : token;
    }

    public async Task<string?> GetMachineIdAsync(PlexServer server, CancellationToken cancellationToken = default) =>
        (await SendAsync<PlexRootResponse>(HttpMethod.Get, $"{BaseUrl(server.Url)}/identity", server.ClientIdentifier, server.Token, cancellationToken))
            ?.MediaContainer?.MachineIdentifier;

    public async Task<List<PlexLibrary>> GetLibrariesAsync(PlexServer server, CancellationToken cancellationToken = default)
    {
        var response = await SendAsync<PlexRootResponse>(HttpMethod.Get, $"{BaseUrl(server.Url)}/library/sections",
            server.ClientIdentifier, server.Token, cancellationToken);
        return (response?.MediaContainer?.Directory ?? [])
            .Select(d => new PlexLibrary { Id = d.Key ?? "", Title = d.Title ?? "", Type = d.Type ?? "", ChangedAt = $"{d.ContentChangedAt}|{d.ScannedAt}|{d.UpdatedAt}",
                Folders = (d.Location ?? []).Select(l => l.Path).OfType<string>().ToList() }).ToList();
    }

    public async Task<int?> GetMaintenanceHourAsync(PlexServer server, CancellationToken cancellationToken = default)
    {
        using var response = await RequestAsync(HttpMethod.Get, $"{BaseUrl(server.Url)}/:/prefs", server.ClientIdentifier, server.Token, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return json.RootElement.GetProperty("MediaContainer").GetProperty("Setting").EnumerateArray()
            .Where(s => s.GetProperty("id").GetString() == "ButlerStartHour").Select(s => (int?)s.GetProperty("value").GetInt32()).FirstOrDefault();
    }

    public async Task<List<string>> GetFilePathsAsync(PlexServer server, string key, CancellationToken cancellationToken = default)
    {
        async Task<List<PlexMetadataDto>> ReadAsync(string path) => (await SendAsync<PlexRootResponse>(HttpMethod.Get,
            $"{BaseUrl(server.Url)}/library/metadata/{Uri.EscapeDataString(key)}{path}", server.ClientIdentifier, server.Token, cancellationToken))?.MediaContainer?.Metadata ?? [];
        var items = await ReadAsync("");
        // A show has no files itself.
        if (items.All(i => i.Media == null)) items = await ReadAsync("/allLeaves");
        return items.SelectMany(i => ToMedia(i.Media)).Select(m => m.FilePath).Where(p => p.Length > 0).ToList();
    }

    public async Task EmptyTrashAsync(PlexServer server, string libraryId, CancellationToken cancellationToken = default)
    {
        using var response = await RequestAsync(HttpMethod.Put, $"{BaseUrl(server.Url)}/library/sections/{Uri.EscapeDataString(libraryId)}/emptyTrash",
            server.ClientIdentifier, server.Token, cancellationToken);
    }

    public async Task<string?> GetContentKeyAsync(PlexServer server, PlexLibrary library, CancellationToken cancellationToken = default)
    {
        // The number of items and the newest change are read too, because Plex doesn't document what moves the dates of a library.
        var type = library.Type.Equals("movie", StringComparison.OrdinalIgnoreCase) ? 1 : 4;
        var newest = (await SendAsync<PlexRootResponse>(HttpMethod.Get,
            $"{BaseUrl(server.Url)}/library/sections/{Uri.EscapeDataString(library.Id)}/all?type={type}&sort=updatedAt:desc",
            server.ClientIdentifier, server.Token, cancellationToken, start: 0, size: 1))?.MediaContainer;
        return newest?.TotalSize is { } total ? $"{library.ChangedAt}|{total}|{newest.Metadata?.FirstOrDefault()?.UpdatedAt}" : null;
    }

    public async Task<List<PlexMovie>> GetMoviesAsync(PlexServer server, string libraryId, CancellationToken cancellationToken = default) =>
        (await GetAllAsync(server, libraryId, "type=1&includeGuids=1", cancellationToken)).Select(m =>
        {
            var (tmdbId, _, imdbId) = ParsePlexGuids(m.Guid);
            return new PlexMovie
            {
                PlexKey = m.RatingKey!, Title = m.Title ?? "", Year = m.Year, TmdbId = tmdbId, ImdbId = imdbId,
                AddedAt = ToUtc(m.AddedAt), Media = ToMedia(m.Media)
            };
        }).ToList();

    public async Task<List<PlexShow>> GetShowsAsync(PlexServer server, string libraryId, CancellationToken cancellationToken = default) =>
        (await GetAllAsync(server, libraryId, "type=2&includeGuids=1", cancellationToken)).Select(m =>
        {
            var (tmdbId, tvdbId, imdbId) = ParsePlexGuids(m.Guid);
            return new PlexShow
            {
                PlexKey = m.RatingKey!, Title = m.Title ?? "", Year = m.Year, TvdbId = tvdbId, TmdbId = tmdbId, ImdbId = imdbId,
                AddedAt = ToUtc(m.AddedAt)
            };
        }).ToList();

    public async Task<List<PlexEpisode>> GetEpisodesAsync(PlexServer server, string libraryId, CancellationToken cancellationToken = default) =>
        (await GetAllAsync(server, libraryId, "type=4", cancellationToken)).Select(m => new PlexEpisode
        {
            PlexKey = m.RatingKey!, ShowPlexKey = m.GrandparentRatingKey ?? "", Title = m.Title ?? "",
            SeasonNumber = m.ParentIndex ?? 0, EpisodeNumber = m.Index ?? 0,
            AddedAt = ToUtc(m.AddedAt), Media = ToMedia(m.Media)
        }).ToList();

    /// <summary>
    /// Reads every item. A server may return fewer items than requested, so completeness comes from totalSize.
    /// Callers delete what is missing from the result, so an incomplete list is an error.
    /// </summary>
    private async Task<List<PlexMetadataDto>> GetAllAsync(PlexServer server, string libraryId, string query, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var items = new Dictionary<string, PlexMetadataDto>();
            int start = 0;
            int? total = null;
            while (true)
            {
                var response = await SendAsync<PlexRootResponse>(HttpMethod.Get,
                    $"{BaseUrl(server.Url)}/library/sections/{Uri.EscapeDataString(libraryId)}/all?{query}&sort=addedAt:desc",
                    server.ClientIdentifier, server.Token, ct, start);
                var container = response?.MediaContainer ?? throw new InvalidDataException("Plex returned an unexpected response.");
                var page = container.Metadata ?? [];
                total = container.TotalSize ?? total;
                var before = items.Count;
                foreach (var item in page.Where(i => !string.IsNullOrEmpty(i.RatingKey))) items[item.RatingKey!] = item;
                start += page.Count;

                if (page.Count == 0 || start >= total) break;
                // Without a total, a page of another size or a repeated page means the server does not paginate.
                if (total == null && (page.Count != PageSize || items.Count == before)) break;
            }

            if (total == null || items.Count >= total)
            {
                _logger.LogDebug("Read {Count} items from Plex library {LibraryId}", items.Count, libraryId);
                return items.Values.ToList();
            }
            // The library can change while it is being read, so try once more before giving up.
            if (attempt == 2)
                throw new InvalidDataException($"Plex returned {items.Count} of {total} items for library {libraryId}. Existing data was kept.");
        }
    }

    private async Task<T?> SendAsync<T>(HttpMethod method, string url, string clientIdentifier, string? token, CancellationToken ct, int? start = null, int size = PageSize)
    {
        using var response = await RequestAsync(method, url, clientIdentifier, token, ct, start, size);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, ct);
    }

    /// <summary>Sends it, and fails when Plex refuses.</summary>
    private async Task<HttpResponseMessage> RequestAsync(HttpMethod method, string url, string clientIdentifier, string? token, CancellationToken ct, int? start = null, int size = PageSize)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("X-Plex-Product", ProductName);
        request.Headers.Add("X-Plex-Client-Identifier", clientIdentifier);
        if (!string.IsNullOrEmpty(token)) request.Headers.Add("X-Plex-Token", token);
        if (start != null)
        {
            request.Headers.Add("X-Plex-Container-Start", start.Value.ToString());
            request.Headers.Add("X-Plex-Container-Size", size.ToString());
        }

        var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized || (int)response.StatusCode == 498)
                throw new PlexAuthenticationException(response.StatusCode);
            response.EnsureSuccessStatusCode();
            return response;
        }
    }

    private static string BaseUrl(string url) => UrlHelper.EnsureScheme(url).TrimEnd('/');
    private static DateTime ToUtc(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;

    private static List<PlexMedia> ToMedia(List<PlexMediaDto>? media) =>
        (media ?? []).SelectMany(m => (m.Part is { Count: > 0 } parts ? parts : [new PlexPartDto()]).Select(part => new PlexMedia
        {
            Duration = m.Duration ?? 0, Bitrate = m.Bitrate ?? 0, VideoCodec = m.VideoCodec ?? "", AudioCodec = m.AudioCodec ?? "",
            Container = m.Container ?? "", Resolution = m.VideoResolution ?? "", FilePath = part.File ?? "", Size = part.Size ?? 0
        })).ToList();

    private static (int? TmdbId, int? TvdbId, string? ImdbId) ParsePlexGuids(List<PlexGuidDto>? guids)
    {
        int? tmdbId = null, tvdbId = null;
        string? imdbId = null;
        foreach (var id in (guids ?? []).Select(g => g.Id ?? ""))
        {
            if (id.StartsWith("tmdb://", StringComparison.OrdinalIgnoreCase) && int.TryParse(id.AsSpan(7), out var tmdb)) tmdbId = tmdb;
            else if (id.StartsWith("tvdb://", StringComparison.OrdinalIgnoreCase) && int.TryParse(id.AsSpan(7), out var tvdb)) tvdbId = tvdb;
            else if (id.StartsWith("imdb://", StringComparison.OrdinalIgnoreCase)) imdbId = id[7..];
        }
        return (tmdbId, tvdbId, imdbId);
    }
}
