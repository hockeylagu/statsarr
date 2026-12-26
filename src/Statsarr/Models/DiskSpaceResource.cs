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
    public Dictionary<DateTime, long> History { get; init; } = [];
    public bool IsStale => DateTime.UtcNow - CapturedAt > TimeSpan.FromHours(48);
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedPercent => TotalBytes > 0 ? (double)UsedBytes / TotalBytes * 100.0 : 0;
}

/// <summary>One disk as shown to the owner, with every mount that appears to report it.</summary>
public record DiskInfo(VolumeSpaceInfo Volume, IReadOnlyList<VolumeSpaceInfo> Mounts);

public record MediaFile(string Path, long Size, bool IsMovie);

public record StorageBreakdown(long Movies, long Shows, long? Unlinked, long Other, long Free, long Total)
{
    /// <summary>Known sizes are larger than the used space, so a split would be misleading.</summary>
    public bool ExceedsUsed => Movies + Shows + (Unlinked ?? 0) > Total - Free;

    public static StorageBreakdown Create(long total, long free, long movies, long shows, long? unlinked) =>
        new(movies, shows, unlinked, Math.Max(0, total - free - movies - shows - (unlinked ?? 0)), free, total);
}
