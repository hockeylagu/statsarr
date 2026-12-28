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

    /// <summary>Its name in the address of its Sonarr page.</summary>
    public string? TitleSlug { get; set; }

    public int Year { get; set; }

    [Required]
    public string Path { get; set; } = string.Empty;

    public int TvdbId { get; set; }

    public string? TagIds { get; set; }

    public bool Monitored { get; set; }

    /// <summary>"continuing", "upcoming", "ended" or "deleted".</summary>
    public string? Status { get; set; }

    /// <summary>More episodes are expected.</summary>
    public bool IsContinuing => Status is "continuing" or "upcoming";

    /// <summary>Sonarr would download the next season or episodes. Null until the first sync that reads it.</summary>
    public bool? MonitorsNext { get; set; }

    /// <summary>More episodes will be downloaded when they come out.</summary>
    public bool WillDownloadMore => IsContinuing && (MonitorsNext ?? Monitored);

    public int SonarrInstanceId { get; set; }

    [ForeignKey("SonarrInstanceId")]
    public SonarrInstance? SonarrInstance { get; set; }

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;

    public ICollection<SonarrEpisodeRecord> EpisodeRecords { get; set; } = new List<SonarrEpisodeRecord>();
}
