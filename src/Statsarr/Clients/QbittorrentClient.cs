using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Statsarr.Models;
using Statsarr.Helpers;

namespace Statsarr.Clients;

public class QbittorrentClient : IQbittorrentClient
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly HttpClient _client;
    private readonly Microsoft.Extensions.Logging.ILogger<QbittorrentClient> _logger;

    public QbittorrentClient(HttpClient client, Microsoft.Extensions.Logging.ILogger<QbittorrentClient> logger)
    {
        _client = client;
        _logger = logger;
    }

    public async Task<string?> LoginAsync(string url, string username, string password, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var baseUri = new Uri(url.TrimEnd('/') + "/");
        var isAnonymous = string.IsNullOrWhiteSpace(username) && string.IsNullOrWhiteSpace(password);

        try
        {
            if (isAnonymous)
            {
                _logger.LogInformation("Attempting anonymous connectivity check to qBit at {Url}", url);
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "api/v2/app/webapiVersion"));
                request.Headers.Add("Referer", baseUri.ToString());
                request.Headers.Add("Origin", baseUri.ToString().TrimEnd('/'));

                using var versionResponse = await _client.SendAsync(request, cancellationToken);
                if (versionResponse.IsSuccessStatusCode)
                {
                    var version = await versionResponse.Content.ReadAsStringAsync(cancellationToken);
                    _logger.LogInformation("Anonymous check successful for qBit at {Url}. API Version: {Version}", url, version);
                    return "anonymous_no_auth_required";
                }
                _logger.LogWarning("Anonymous check failed for qBit at {Url} with status: {StatusCode}", url, versionResponse.StatusCode);
                return null;
            }

            using var loginRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, "api/v2/auth/login"));
            loginRequest.Headers.Add("Referer", baseUri.ToString());
            loginRequest.Headers.Add("Origin", baseUri.ToString().TrimEnd('/'));
            loginRequest.Content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("username", username),
                new KeyValuePair<string, string>("password", password)
            });

            _logger.LogInformation("Attempting login to qBit at {Url}", url);
            using var response = await _client.SendAsync(loginRequest, cancellationToken);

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
                            var sidPart = cookieHeader.Split(';')
                                .Select(p => p.Trim())
                                .FirstOrDefault(p => p.StartsWith("SID=", StringComparison.OrdinalIgnoreCase));

                            if (sidPart != null)
                            {
                                var eqIdx = sidPart.IndexOf('=');
                                var sid = eqIdx >= 0 ? sidPart.Substring(eqIdx + 1).Trim() : null;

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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception during qBit login/check at {Url}", url);
        }

        return null;
    }

    public async Task<List<QbitTorrentItem>> GetTorrentsAsync(string url, string cookieStr, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var baseUri = new Uri(url.TrimEnd('/') + "/");

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "api/v2/torrents/info"));
            request.Headers.Add("Referer", baseUri.ToString());
            request.Headers.Add("Origin", baseUri.ToString().TrimEnd('/'));

            if (!string.IsNullOrEmpty(cookieStr) && cookieStr != "anonymous_no_auth_required")
            {
                request.Headers.Add("Cookie", $"SID={cookieStr}");
            }

            _logger.LogInformation("Fetching torrents from qBit at {Url}", url);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var result = await JsonSerializer.DeserializeAsync<List<QbitTorrentItem>>(stream, JsonOptions, cancellationToken);

            if (result != null)
            {
                _logger.LogInformation("Successfully retrieved {Count} torrents from {Url}", result.Count, url);
                return result;
            }
            return new List<QbitTorrentItem>();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception fetching torrents from qBit at {Url}", url);
            throw;
        }
    }

    public async Task<List<QbitFile>> GetTorrentFilesAsync(string url, string cookieStr, string hash, CancellationToken cancellationToken = default)
    {
        url = UrlHelper.EnsureScheme(url);
        var baseUri = new Uri(url.TrimEnd('/') + "/");

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, $"api/v2/torrents/files?hash={hash}"));
            request.Headers.Add("Referer", baseUri.ToString());
            request.Headers.Add("Origin", baseUri.ToString().TrimEnd('/'));

            if (!string.IsNullOrEmpty(cookieStr) && cookieStr != "anonymous_no_auth_required")
            {
                request.Headers.Add("Cookie", $"SID={cookieStr}");
            }

            _logger.LogInformation("Fetching files from qBit at {Url} (Hash {Hash})", url, hash);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var result = await JsonSerializer.DeserializeAsync<List<QbitFile>>(stream, JsonOptions, cancellationToken);

            if (result != null)
            {
                _logger.LogInformation("Successfully retrieved {Count} files from {Url} (Hash {Hash})", result.Count, url, hash);
                return result;
            }
            return new List<QbitFile>();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception fetching files for torrent {Hash} from qBit at {Url}", hash, url);
            throw;
        }
    }
}
