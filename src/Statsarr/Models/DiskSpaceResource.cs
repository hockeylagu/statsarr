using System.Text.Json.Serialization;

namespace Statsarr.Models;

public class DiskSpaceResource
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("freeSpace")]
    public long FreeSpace { get; set; }

    [JsonPropertyName("totalSpace")]
    public long TotalSpace { get; set; }
}

public record VolumeSpaceInfo(
    string VolumePath,
    string Label,
    long TotalBytes,
    long FreeBytes,
    string Source,
    DateTime CapturedAt,
    int SnapshotDaysCount = 0,
    double? DailyGrowthBytes = null,
    int? EstimatedDaysRemaining = null)
{
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedPercent => TotalBytes > 0 ? (double)UsedBytes / TotalBytes * 100.0 : 0;
}
