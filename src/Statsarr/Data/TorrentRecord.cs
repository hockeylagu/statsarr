using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public class TorrentRecord
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string Hash { get; set; } = string.Empty;

    [Required]
    public string Name { get; set; } = string.Empty;

    [Required]
    public string SavePath { get; set; } = string.Empty;

    [Required]
    public string State { get; set; } = string.Empty;

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool IsFinished => Models.QbittorrentState.IsFinished(State, CompletionOn);

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool IsActive => Models.QbittorrentState.IsActive(State);

    /// <summary>qbit_manage gives the tag "issue" to torrents whose tracker reports an error.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool HasTrackerError => Tags.Split(',', StringSplitOptions.TrimEntries).Contains("issue", StringComparer.OrdinalIgnoreCase);

    /// <summary>Downloads or seeds. A finished torrent whose tracker reports an error no longer seeds to anyone.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool IsInUse => IsActive && !(IsFinished && HasTrackerError);

    public long Size { get; set; }
    public double Ratio { get; set; }
    public long Downloaded { get; set; }
    public long Uploaded { get; set; }
    public long AddedOn { get; set; }
    public long CompletionOn { get; set; }

    [Required]
    public string Category { get; set; } = string.Empty;

    [Required]
    public string Tags { get; set; } = string.Empty;

    [Required]
    public string ContentPath { get; set; } = string.Empty;

    /// <summary>The site of its tracker, never the address: that can hold a passkey.</summary>
    public string? Tracker { get; set; }

    public int QbittorrentInstanceId { get; set; }
    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;

    public List<TorrentFileRecord> Files { get; set; } = new();
}
