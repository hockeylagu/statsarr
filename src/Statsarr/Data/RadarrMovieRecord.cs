using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Statsarr.Data;

public class RadarrMovieRecord
{
    [Key]
    public int Id { get; set; }

    public int RadarrMovieId { get; set; }

    [Required]
    public string Title { get; set; } = string.Empty;

    /// <summary>Its names in other languages, one per line.</summary>
    public string? OtherTitles { get; set; }

    public int Year { get; set; }

    [Required]
    public string Path { get; set; } = string.Empty;

    public int TmdbId { get; set; }

    public string? TagIds { get; set; }

    public bool Monitored { get; set; }

    /// <summary>"tba", "announced", "inCinemas", "released" or "deleted". Null until the first sync that reads it.</summary>
    public string? Status { get; set; }

    /// <summary>Since when there should be a file: its release at home, or when it was added to Radarr after that.</summary>
    public DateTime? WantedSince { get; set; }

    /// <summary>The file currently in the library, or null when there is none.</summary>
    public int? FileId { get; set; }

    public string? FilePath { get; set; }

    public int RadarrInstanceId { get; set; }

    [ForeignKey("RadarrInstanceId")]
    public RadarrInstance? RadarrInstance { get; set; }

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;

    public ICollection<RadarrHistoryRecord> HistoryRecords { get; set; } = new List<RadarrHistoryRecord>();
}
