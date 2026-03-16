using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Statsarr.Models;

namespace Statsarr.Services;

public class QbittorrentClient : IQbittorrentClient
{
    private readonly HttpClient _client;
    private readonly Microsoft.Extensions.Logging.ILogger<QbittorrentClient> _logger;

    public QbittorrentClient(HttpClient client, Microsoft.Extensions.Logging.ILogger<QbittorrentClient> logger)
    {
        _client = client;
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

    public async Task<string?> LoginAsync(string url, string username, string password, CancellationToken cancellationToken = default)
    {
        url = EnsureScheme(url);
        var baseUri = new Uri(url.TrimEnd('/') + "/");
        var isAnonymous = string.IsNullOrWhiteSpace(username) && string.IsNullOrWhiteSpace(password);

        try
        {
            if (isAnonymous)
            {
                _logger.LogInformation("Attempting anonymous connectivity check to qBit at {Url}", url);
                var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "api/v2/app/webapiVersion"));
                request.Headers.Add("Referer", baseUri.ToString());
                request.Headers.Add("Origin", baseUri.ToString().TrimEnd('/'));

                var versionResponse = await _client.SendAsync(request, cancellationToken);
                if (versionResponse.IsSuccessStatusCode)
                {
                    var version = await versionResponse.Content.ReadAsStringAsync(cancellationToken);
                    _logger.LogInformation("Anonymous check successful for qBit at {Url}. API Version: {Version}", url, version);
                    return "anonymous_no_auth_required";
                }
                _logger.LogWarning("Anonymous check failed for qBit at {Url} with status: {StatusCode}", url, versionResponse.StatusCode);
                return null;
            }

            var loginRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, "api/v2/auth/login"));
            loginRequest.Headers.Add("Referer", baseUri.ToString());
            loginRequest.Headers.Add("Origin", baseUri.ToString().TrimEnd('/'));
            loginRequest.Content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("username", username),
                new KeyValuePair<string, string>("password", password)
            });

            _logger.LogInformation("Attempting login to qBit at {Url}", url);
            var response = await _client.SendAsync(loginRequest, cancellationToken);
            
            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadAsStringAsync(cancellationToken);
                if (result.Contains("Ok.", StringComparison.OrdinalIgnoreCase))
                {
                    // Extract set-cookie manually from response
                    if (response.Headers.TryGetValues("Set-Cookie", out var cookieHeaders))
                    {
                        foreach (var cookieHeader in cookieHeaders)
                        {
                            if (cookieHeader.Contains("SID=", StringComparison.OrdinalIgnoreCase))
                            {
                                var sid = cookieHeader.Split(';')
                                    .FirstOrDefault(p => p.Trim().StartsWith("SID=", StringComparison.OrdinalIgnoreCase))
                                    ?.Split('=')[1];
                                
                                if (!string.IsNullOrEmpty(sid))
                                {
                                    _logger.LogInformation("Login successful for qBit at {Url}", url);
                                    return sid;
                                }
                            }
                        }
                    }
                    _logger.LogWarning("Login succeeded but SID cookie was not found in response from {Url}", url);
                }
                else
                {
                    _logger.LogWarning("Login response from {Url} did not contain 'Ok.': {Response}", url, result);
                }
            }
            else
            {
                _logger.LogWarning("Login failed for qBit at {Url} with status: {StatusCode}", url, response.StatusCode);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception during qBit login/check at {Url}", url);
        }

        return null;
    }

    public async Task<List<QbitTorrentItem>> GetTorrentsAsync(string url, string cookieStr, CancellationToken cancellationToken = default)
    {
        url = EnsureScheme(url);
        var baseUri = new Uri(url.TrimEnd('/') + "/");

        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "api/v2/torrents/info"));
            request.Headers.Add("Referer", baseUri.ToString());
            request.Headers.Add("Origin", baseUri.ToString().TrimEnd('/'));
            
            if (!string.IsNullOrEmpty(cookieStr) && cookieStr != "anonymous_no_auth_required")
            {
                request.Headers.Add("Cookie", $"SID={cookieStr}");
            }

            _logger.LogInformation("Fetching torrents from qBit at {Url}", url);
            var response = await _client.SendAsync(request, cancellationToken);
            
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Failed to fetch torrents from {Url}. Status: {StatusCode}", url, response.StatusCode);
                return new List<QbitTorrentItem>();
            }

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            var result = new List<QbitTorrentItem>();
            using var document = JsonDocument.Parse(content);
            
            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    result.Add(new QbitTorrentItem
                    {
                        Hash = item.TryGetProperty("hash", out var h) ? h.GetString() ?? "" : "",
                        Name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                        SavePath = item.TryGetProperty("save_path", out var s) ? s.GetString() ?? "" : "",
                        State = item.TryGetProperty("state", out var st) ? st.GetString() ?? "" : "",
                        Size = item.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0,
                        Ratio = item.TryGetProperty("ratio", out var ra) ? ra.GetDouble() : 0,
                        Downloaded = item.TryGetProperty("downloaded", out var dl) ? dl.GetInt64() : 0,
                        Uploaded = item.TryGetProperty("uploaded", out var ul) ? ul.GetInt64() : 0,
                        AddedOn = item.TryGetProperty("added_on", out var ao) ? ao.GetInt64() : 0,
                        CompletionOn = item.TryGetProperty("completion_on", out var co) ? co.GetInt64() : 0,
                        Category = item.TryGetProperty("category", out var cat) ? cat.GetString() ?? "" : "",
                        Tags = item.TryGetProperty("tags", out var tg) ? tg.GetString() ?? "" : "",
                        ContentPath = item.TryGetProperty("content_path", out var cp) ? cp.GetString() ?? "" : ""
                    });
                }
                _logger.LogInformation("Successfully parsed {Count} torrents from {Url}", result.Count, url);
            }
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception fetching torrents from qBit at {Url}", url);
            return new List<QbitTorrentItem>();
        }
    }

    public async Task<List<QbitFile>> GetTorrentFilesAsync(string url, string cookieStr, string hash, CancellationToken cancellationToken = default)
    {
        url = EnsureScheme(url);
        var baseUri = new Uri(url.TrimEnd('/') + "/");

        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, $"api/v2/torrents/files?hash={hash}"));
            request.Headers.Add("Referer", baseUri.ToString());
            request.Headers.Add("Origin", baseUri.ToString().TrimEnd('/'));

            if (!string.IsNullOrEmpty(cookieStr) && cookieStr != "anonymous_no_auth_required")
            {
                request.Headers.Add("Cookie", $"SID={cookieStr}");
            }

            _logger.LogInformation("Fetching files for torrent {Hash} from qBit at {Url}", hash, url);
            var response = await _client.SendAsync(request, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Failed to fetch files for torrent {Hash} from {Url}. Status: {StatusCode}", hash, url, response.StatusCode);
                return new List<QbitFile>();
            }

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            var result = new List<QbitFile>();
            using var document = JsonDocument.Parse(content);

            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    result.Add(new QbitFile
                    {
                        Name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                        Size = item.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0,
                    });
                }
                _logger.LogInformation("Successfully parsed {Count} files for torrent {Hash} from {Url}", result.Count, hash, url);
            }
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception fetching files for torrent {Hash} from qBit at {Url}", hash, url);
            return new List<QbitFile>();
        }
    }
}
