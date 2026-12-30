using System.Net;
using System.Text.Json;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Clients;

/// <summary>Needs an HttpClient that does not keep cookies: they are shared by every port of a host, so two instances would mix them up.</summary>
public class QbittorrentClient(HttpClient client, ILogger<QbittorrentClient> logger) : IQbittorrentClient
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task<string> LoginAsync(string url, string username, string password, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(username) && string.IsNullOrWhiteSpace(password))
        {
            // qBittorrent can let trusted addresses in without a login.
            using var check = await SendAsync(HttpMethod.Get, url, "api/v2/app/webapiVersion", null, null, cancellationToken);
            if (check.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new InvalidOperationException("qBittorrent asks for a username and password.");
            check.EnsureSuccessStatusCode();
            return string.Empty;
        }

        using var form = new FormUrlEncodedContent([new("username", username), new("password", password)]);
        using var response = await SendAsync(HttpMethod.Post, url, "api/v2/auth/login", null, form, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new InvalidOperationException("qBittorrent blocked this address after too many failed logins.");

        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("qBittorrent refused the username or password.");
        response.EnsureSuccessStatusCode();
        // Versions before 5.2 answer 200, also when they refuse the login.
        if (response.StatusCode != HttpStatusCode.NoContent)
            throw new InvalidOperationException("Logging in needs qBittorrent 5.2 or later.");

        // The cookie is called QBT_SID_<port>. Without one, this address needs no login.
        var cookies = response.Headers.TryGetValues("Set-Cookie", out var headers) ? headers : [];
        return cookies.Select(c => c.Split(';')[0].Trim())
            .FirstOrDefault(c => c.StartsWith("QBT_SID_", StringComparison.Ordinal)) ?? string.Empty;
    }

    // includeFiles needs qBittorrent 5.1 or later. Older versions ignore it, and Files stays null.
    public Task<List<QbitTorrentItem>> GetTorrentsAsync(string url, string cookie, CancellationToken cancellationToken = default) =>
        GetListAsync<QbitTorrentItem>(url, "api/v2/torrents/info?includeFiles=true", cookie, cancellationToken);

    public Task<List<QbitTorrentItem>> GetTorrentsAsync(string url, string cookie, IEnumerable<string> hashes, CancellationToken cancellationToken = default) =>
        GetListAsync<QbitTorrentItem>(url, $"api/v2/torrents/info?hashes={Uri.EscapeDataString(string.Join('|', hashes))}", cookie, cancellationToken);

    public Task<List<QbitFile>> GetTorrentFilesAsync(string url, string cookie, string hash, CancellationToken cancellationToken = default) =>
        GetListAsync<QbitFile>(url, $"api/v2/torrents/files?hash={Uri.EscapeDataString(hash)}", cookie, cancellationToken);

    public async Task DeleteTorrentsAsync(string url, string cookie, IEnumerable<string> hashes, bool deleteFiles, CancellationToken cancellationToken = default)
    {
        using var form = new FormUrlEncodedContent([new("hashes", string.Join('|', hashes)), new("deleteFiles", deleteFiles ? "true" : "false")]);
        using var response = await SendAsync(HttpMethod.Post, url, "api/v2/torrents/delete", cookie, form, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private async Task<List<T>> GetListAsync<T>(string url, string path, string cookie, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, url, path, cookie, null, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var items = await JsonSerializer.DeserializeAsync<List<T>>(stream, JsonOptions, ct)
            ?? throw new InvalidDataException("qBittorrent returned no list.");
        logger.LogDebug("Read {Count} items from qBittorrent: {Path}", items.Count, path);
        return items;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string path, string? cookie, HttpContent? content, CancellationToken ct)
    {
        var baseUri = new Uri(UrlHelper.EnsureScheme(url).TrimEnd('/') + "/");
        using var request = new HttpRequestMessage(method, new Uri(baseUri, path)) { Content = content };
        // qBittorrent refuses requests that seem to come from another site.
        request.Headers.Add("Referer", baseUri.ToString());
        request.Headers.Add("Origin", baseUri.GetLeftPart(UriPartial.Authority));
        if (!string.IsNullOrEmpty(cookie)) request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }
}
