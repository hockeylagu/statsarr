using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Statsarr.Services;

public class QbittorrentService : IQbittorrentService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly Microsoft.Extensions.Logging.ILogger<QbittorrentService> _logger;

    public QbittorrentService(IHttpClientFactory httpClientFactory, Microsoft.Extensions.Logging.ILogger<QbittorrentService> logger)
    {
        _httpClientFactory = httpClientFactory;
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
        
        Uri baseUri;
        try 
        {
            baseUri = new Uri(url.TrimEnd('/') + "/");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Invalid qBit URL format: {Url}", url);
            return null;
        }

        var isAnonymous = string.IsNullOrWhiteSpace(username) && string.IsNullOrWhiteSpace(password);

        var cookieContainer = new CookieContainer();
        using var handler = new HttpClientHandler { CookieContainer = cookieContainer };
        using var client = new HttpClient(handler) { BaseAddress = baseUri };
        client.Timeout = TimeSpan.FromSeconds(10);
        
        // Add required headers for CSRF/Security
        client.DefaultRequestHeaders.Add("Referer", baseUri.ToString());
        client.DefaultRequestHeaders.Add("Origin", baseUri.ToString().TrimEnd('/'));

        try
        {
            if (isAnonymous)
            {
                _logger.LogInformation("Attempting anonymous connectivity check to qBit at {Url} api/v2/app/webapiVersion", url);
                var versionResponse = await client.GetAsync("api/v2/app/webapiVersion", cancellationToken);
                if (versionResponse.IsSuccessStatusCode)
                {
                    var version = await versionResponse.Content.ReadAsStringAsync(cancellationToken);
                    _logger.LogInformation("Anonymous check successful for qBit at {Url}. API Version: {Version}", url, version);
                    return "anonymous_no_auth_required";
                }
                else
                {
                    _logger.LogWarning("Anonymous check failed for qBit at {Url} with status: {StatusCode}", url, versionResponse.StatusCode);
                    return null;
                }
            }

            var content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("username", username),
                new KeyValuePair<string, string>("password", password)
            });

            _logger.LogInformation("Attempting login to qBit at {Url} api/v2/auth/login", url);
            var response = await client.PostAsync("api/v2/auth/login", content, cancellationToken);
            
            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadAsStringAsync(cancellationToken);
                if (result.Contains("Ok.", StringComparison.OrdinalIgnoreCase))
                {
                    var cookies = cookieContainer.GetCookies(baseUri).Cast<Cookie>();
                    var authCookie = cookies.FirstOrDefault(c => c.Name == "SID");
                    _logger.LogInformation("Login successful for qBit at {Url}", url);
                    return authCookie?.Value;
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
        Uri baseUri;
        try 
        {
            baseUri = new Uri(url.TrimEnd('/') + "/");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Invalid qBit URL format in GetTorrentsAsync: {Url}", url);
            return new List<QbitTorrentItem>();
        }

        var cookieContainer = new CookieContainer();
        // ONLY add SID cookie if we are not in anonymous mode
        if (!string.IsNullOrEmpty(cookieStr) && cookieStr != "anonymous_no_auth_required")
        {
            cookieContainer.Add(baseUri, new Cookie("SID", cookieStr));
        }

        using var handler = new HttpClientHandler { CookieContainer = cookieContainer };
        using var client = new HttpClient(handler) { BaseAddress = baseUri };
        client.Timeout = TimeSpan.FromSeconds(10);
        
        // Add required headers for CSRF/Security
        client.DefaultRequestHeaders.Add("Referer", baseUri.ToString());
        client.DefaultRequestHeaders.Add("Origin", baseUri.ToString().TrimEnd('/'));

        try
        {
            _logger.LogInformation("Fetching torrents from qBit at {Url} api/v2/torrents/info", url);
            var response = await client.GetAsync("api/v2/torrents/info", cancellationToken);
            
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Failed to fetch torrents from {Url}. Status: {StatusCode}", url, response.StatusCode);
                return new List<QbitTorrentItem>();
            }

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogDebug("Raw API Response from {Url}: {Content}", url, content);
            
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
                        Size = item.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0
                    });
                }
                _logger.LogInformation("Successfully parsed {Count} torrents from {Url}", result.Count, url);
            }
            else
            {
                _logger.LogWarning("Unexpected response format from {Url}. Expected array, got: {Kind}", url, document.RootElement.ValueKind);
            }

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception fetching torrents from qBit at {Url}", url);
            return new List<QbitTorrentItem>();
        }
    }
}
