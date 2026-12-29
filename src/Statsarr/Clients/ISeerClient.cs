using Statsarr.Models;

namespace Statsarr.Clients;

public interface ISeerClient
{
    Task<SeerRequestPage> GetRequestsAsync(string url, string apiKey, int skip = 0, int take = 100, CancellationToken ct = default);
    /// <summary>The requests that wait for approval or for their files.</summary>
    Task<List<SeerRequest>> GetOpenRequestsAsync(string url, string apiKey, CancellationToken ct = default);
    /// <summary>The name of a movie or show, or null when Seer cannot give it.</summary>
    Task<string?> GetTitleAsync(string url, string apiKey, string mediaType, int tmdbId, CancellationToken ct = default);
    /// <summary>Throws when the app can't be used like this.</summary>
    Task TestConnectionAsync(string url, string apiKey, CancellationToken ct = default);
}
