using Statsarr.Models;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Statsarr.Data;

public class SonarrHistoryRecord : IArrHistory
{
    [Key]
    public int Id { get; set; }

    public int SonarrHistoryId { get; set; }

    public int EpisodeId { get; set; }

    [Required]
    public string EventType { get; set; } = string.Empty;

    public string SourcePath { get; set; } = string.Empty;

    public string ImportedPath { get; set; } = string.Empty;

    public string? DownloadId { get; set; }

    public int? FileId { get; set; }

    /// <summary>Why a file was deleted, such as <see cref="ArrHistory.Upgrade"/>. Null for other events.</summary>
    public string? DeleteReason { get; set; }

    public DateTime Date { get; set; }

    public int SonarrInstanceId { get; set; }

    [ForeignKey("SonarrInstanceId")]
    public SonarrInstance? SonarrInstance { get; set; }

    public int? SonarrEpisodeRecordId { get; set; }

    [ForeignKey("SonarrEpisodeRecordId")]
    public SonarrEpisodeRecord? EpisodeRecord { get; set; }

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
