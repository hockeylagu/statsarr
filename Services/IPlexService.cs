namespace Statsarr.Services;

public interface IPlexService
{
    Task<(string PinId, string Code, string ClientIdentifier)> GetOAuthPinAsync(CancellationToken cancellationToken = default);
    Task<string?> CheckOAuthPinAsync(string pinId, string clientIdentifier, CancellationToken cancellationToken = default);
    Task<List<PlexLibrary>> GetLibrariesAsync(string url, string token, CancellationToken cancellationToken = default);
    Task<List<PlexMediaItem>> GetLibraryItemsAsync(string url, string token, string libraryId, CancellationToken cancellationToken = default);
}

public class PlexLibrary
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
}

public class PlexMediaItem
{
    public string Title { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public long Size { get; set; }
}
