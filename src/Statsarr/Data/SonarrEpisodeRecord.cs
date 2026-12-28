using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Statsarr.Data;

public class SonarrEpisodeRecord
{
    [Key]
    public int Id { get; set; }

    public int SonarrEpisodeId { get; set; }

    public int SeriesId { get; set; }

    public int SeasonNumber { get; set; }

    public int EpisodeNumber { get; set; }

    [Required]
    public string Title { get; set; } = string.Empty;

    public bool Monitored { get; set; }

    /// <summary>Null when the date is not known.</summary>
    public DateTime? AirDateUtc { get; set; }

    /// <summary>The file currently in the library, or null when there is none.</summary>
    public int? FileId { get; set; }

    public string? FilePath { get; set; }

    public int SonarrSeriesRecordId { get; set; }

    [ForeignKey("SonarrSeriesRecordId")]
    public SonarrSeriesRecord? Series { get; set; }

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;

    public ICollection<SonarrHistoryRecord> HistoryRecords { get; set; } = new List<SonarrHistoryRecord>();
}
