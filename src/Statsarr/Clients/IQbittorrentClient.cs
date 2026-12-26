using Statsarr.Models;

namespace Statsarr.Clients;

public interface IQbittorrentClient
{
    /// <summary>Returns the session cookie ("name=value"), or an empty string when none is needed. Throws with the reason when refused.</summary>
    Task<string> LoginAsync(string url, string username, string password, CancellationToken cancellationToken = default);
    Task<List<QbitTorrentItem>> GetTorrentsAsync(string url, string cookie, CancellationToken cancellationToken = default);
    Task<List<QbitFile>> GetTorrentFilesAsync(string url, string cookie, string hash, CancellationToken cancellationToken = default);
}
