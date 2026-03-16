using System;

namespace Statsarr.Data;

public class TorrentRecord
{
    public int Id { get; set; }
    public string Hash { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string SavePath { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public long Size { get; set; }
    public int QbittorrentInstanceId { get; set; }
    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
