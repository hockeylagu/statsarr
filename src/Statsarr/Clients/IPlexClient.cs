using Statsarr.Models;

namespace Statsarr.Clients;

public interface IPlexClient
{
    Task<(string PinId, string Code, string ClientIdentifier)> GetOAuthPinAsync(CancellationToken cancellationToken = default);
    Task<string?> CheckOAuthPinAsync(string pinId, string clientIdentifier, CancellationToken cancellationToken = default);
    Task<List<PlexLibrary>> GetLibrariesAsync(string url, string token, CancellationToken cancellationToken = default);
    Task<List<PlexMovie>> GetMoviesAsync(string url, string token, string libraryId, CancellationToken cancellationToken = default);
    Task<List<PlexShow>> GetShowsAsync(string url, string token, string libraryId, CancellationToken cancellationToken = default);
    Task<List<PlexEpisode>> GetEpisodesAsync(string url, string token, string libraryId, int start = 0, int size = 0, CancellationToken cancellationToken = default);
    Task<PlexUser?> GetPlexUserAsync(string url, string token, CancellationToken cancellationToken = default);
}
