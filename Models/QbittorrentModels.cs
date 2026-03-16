namespace Statsarr.Models;

public class QbitTorrentItem
{
    public string Hash { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string SavePath { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public long Size { get; set; }
}
