using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public class RadarrHistoryRecord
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

    public DateTime Date { get; set; }

    public int RadarrInstanceId { get; set; }

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
