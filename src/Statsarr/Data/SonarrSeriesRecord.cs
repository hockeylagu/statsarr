using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Statsarr.Data;

public class SonarrSeriesRecord
{
    [Key]
    public int Id { get; set; }

    public int SonarrSeriesId { get; set; }

    [Required]
    public string Title { get; set; } = string.Empty;

    /// <summary>Its names in other languages, one per line.</summary>
    public string? OtherTitles { get; set; }

    public int Year { get; set; }

    [Required]
    public string Path { get; set; } = string.Empty;

    public int TvdbId { get; set; }

    public string? TagIds { get; set; }

    public bool Monitored { get; set; }

    public int SonarrInstanceId { get; set; }

    [ForeignKey("SonarrInstanceId")]
    public SonarrInstance? SonarrInstance { get; set; }

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;

    public ICollection<SonarrEpisodeRecord> EpisodeRecords { get; set; } = new List<SonarrEpisodeRecord>();
}
