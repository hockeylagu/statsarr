using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public class StorageSnapshotRecord
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string VolumePath { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public long TotalBytes { get; set; }

    public long FreeBytes { get; set; }

    /// <summary>
    /// Origin of the reading: "Radarr", "Sonarr", or "LocalDrive".
    /// </summary>
    [Required]
    public string Source { get; set; } = string.Empty;

    public DateTime CapturedAt { get; set; } = DateTime.UtcNow;
}
