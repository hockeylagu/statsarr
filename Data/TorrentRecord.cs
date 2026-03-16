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
    public double Ratio { get; set; }
    public long Downloaded { get; set; }
    public long Uploaded { get; set; }
    public long AddedOn { get; set; }
    public long CompletionOn { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Tags { get; set; } = string.Empty;
    public string ContentPath { get; set; } = string.Empty;
    public int QbittorrentInstanceId { get; set; }
    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
