using Statsarr.Models;

namespace Statsarr.Services;

public interface IQbittorrentClient
{
    Task<string?> LoginAsync(string url, string username, string password, CancellationToken cancellationToken = default);
    Task<List<QbitTorrentItem>> GetTorrentsAsync(string url, string cookieStr, CancellationToken cancellationToken = default);
    Task<List<QbitFile>> GetTorrentFilesAsync(string url, string cookieStr, string hash, CancellationToken cancellationToken = default);
}
