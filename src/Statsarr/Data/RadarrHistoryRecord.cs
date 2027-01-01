using Statsarr.Models;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Statsarr.Data;

public class RadarrHistoryRecord : IArrHistory
{
    [Key]
    public int Id { get; set; }

    public int RadarrHistoryId { get; set; }

    public int MovieId { get; set; }

    [Required]
    public string EventType { get; set; } = string.Empty;

    [Required]
    public string SourcePath { get; set; } = string.Empty;

    [Required]
    public string ImportedPath { get; set; } = string.Empty;

    public string? DownloadId { get; set; }

    public int? FileId { get; set; }

    /// <summary>Why a file was deleted, such as <see cref="ArrHistory.Upgrade"/>. Null for other events.</summary>
    public string? DeleteReason { get; set; }

    /// <summary>As the app names it, such as "Bluray-2160p".</summary>
    public string? Quality { get; set; }

    /// <summary>Above 1 for a repaired release.</summary>
    public int Revision { get; set; }

    /// <summary>Where the release was found. Only grabs have one.</summary>
    public string? Indexer { get; set; }

    /// <summary>How the release was found, such as "Rss" or "InteractiveSearch". Only grabs have one.</summary>
    public string? ReleaseSource { get; set; }

    public bool IsPack => false;

    public DateTime Date { get; set; }

    public int RadarrInstanceId { get; set; }

    [ForeignKey("RadarrInstanceId")]
    public RadarrInstance? RadarrInstance { get; set; }

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;

    public int? RadarrMovieRecordId { get; set; }

    [ForeignKey("RadarrMovieRecordId")]
    public RadarrMovieRecord? RadarrMovieRecord { get; set; }
}
