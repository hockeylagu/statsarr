using Statsarr.Models;

namespace Statsarr.Services;

public interface IPlexClient
{
    Task<(string PinId, string Code, string ClientIdentifier)> GetOAuthPinAsync(CancellationToken cancellationToken = default);
    Task<string?> CheckOAuthPinAsync(string pinId, string clientIdentifier, CancellationToken cancellationToken = default);
    Task<List<PlexLibrary>> GetLibrariesAsync(string url, string token, CancellationToken cancellationToken = default);
    Task<List<PlexMediaItem>> GetLibraryItemsAsync(string url, string token, string libraryId, CancellationToken cancellationToken = default);
}
