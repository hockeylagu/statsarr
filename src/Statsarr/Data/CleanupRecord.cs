using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

/// <summary>A movie, a season or a download that was marked for deletion, kept after it is gone to show what the cleanup freed.</summary>
public class CleanupRecord
{
    [Key]
    public int Id { get; set; }

    /// <summary>Identity of the title, as in <see cref="RetentionPolicyRecord.StableKey"/>. The seasons of a show share it.</summary>
    [Required]
    public string StableKey { get; set; } = string.Empty;

    public int? Season { get; set; }

    [Required]
    public string FileName { get; set; } = string.Empty;

    /// <summary>The name of the movie or show, because nothing else knows it once the title is gone.</summary>
    [Required]
    public string Title { get; set; } = string.Empty;

    /// <summary>Why it was suggested, if it was.</summary>
    public string? Reason { get; set; }

    /// <summary>It was in Plex, Radarr or Sonarr, and not only a download.</summary>
    public bool InLibrary { get; set; }

    /// <summary>Its files at the time, as JSON.</summary>
    [Required]
    public string Files { get; set; } = "[]";

    public DateTime MarkedAt { get; set; }

    /// <summary>When a sync no longer found it. Null while it is only marked.</summary>
    public DateTime? GoneAt { get; set; }

    /// <summary>The file scan that no longer found any of its files. Only then is the space free.</summary>
    public DateTime? FreedAt { get; set; }

    public long FreedBytes { get; set; }
}
