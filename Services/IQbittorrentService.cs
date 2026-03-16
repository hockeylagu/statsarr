namespace Statsarr.Services;

public interface IQbittorrentService
{
    Task<string?> LoginAsync(string url, string username, string password, CancellationToken cancellationToken = default);
    Task<List<QbitTorrentItem>> GetTorrentsAsync(string url, string cookieStr, CancellationToken cancellationToken = default);
}

public class QbitTorrentItem
{
    public string Hash { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string SavePath { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public long Size { get; set; }
}
