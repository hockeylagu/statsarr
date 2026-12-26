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

    public DateTime Date { get; set; }

    public int RadarrInstanceId { get; set; }

    [ForeignKey("RadarrInstanceId")]
    public RadarrInstance? RadarrInstance { get; set; }

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;

    public int? RadarrMovieRecordId { get; set; }

    [ForeignKey("RadarrMovieRecordId")]
    public RadarrMovieRecord? RadarrMovieRecord { get; set; }
}
