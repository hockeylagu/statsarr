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

    /// <summary>Sonarr monitors a season as soon as it is announced. Null when unknown.</summary>
    public bool? MonitorsNewSeasons { get; set; }

    /// <summary>Monitored seasons without files, such as "3,4".</summary>
    public string? EmptySeasons { get; set; }

    /// <summary>Monitored seasons that have files and get more episodes.</summary>
    public string? AiringSeasons { get; set; }

    /// <summary>The steps when no season is waiting yet, which is what the button to unmonitor says too.</summary>
    public const string OnlyNextSeasons = "Unmonitor next seasons";

    /// <summary>What to unmonitor so that a new season is only downloaded after someone requests it.</summary>
    public string MonitoringSteps
    {
        get
        {
            var later = MonitorsNewSeasons == true;
            var stop = string.IsNullOrEmpty(EmptySeasons) ? later ? "next seasons" : "" : SeasonNames(EmptySeasons) + (later ? " and later" : "");
            return string.Join(" · ", new[]
            {
                stop.Length == 0 ? null : $"Unmonitor {stop}",
                string.IsNullOrEmpty(AiringSeasons) ? null : $"{char.ToUpperInvariant(SeasonNames(AiringSeasons)[0])}{SeasonNames(AiringSeasons)[1..]} still airing"
            }.OfType<string>());
        }
    }

    /// <summary>A season that is still airing is left alone, so then there can be nothing to unmonitor.</summary>
    public bool CanUnmonitorNext => MonitorsNewSeasons == true || !string.IsNullOrEmpty(EmptySeasons);

    /// <summary>All that Sonarr still gets is a season that is airing, which is never stopped halfway.</summary>
    public bool OnlyAiring => !CanUnmonitorNext && !string.IsNullOrEmpty(AiringSeasons);

    /// <summary>Whether Sonarr still monitors the same as this record says.</summary>
    public bool HasMonitoring(Models.SonarrSeriesResource series)
    {
        var now = new SonarrSeriesRecord();
        now.SetMonitoring(series);
        return (Monitored, MonitorsNext, MonitorsNewSeasons, EmptySeasons ?? "", AiringSeasons ?? "") == (now.Monitored, now.MonitorsNext, now.MonitorsNewSeasons, now.EmptySeasons, now.AiringSeasons);
    }

    public void SetMonitoring(Models.SonarrSeriesResource series)
    {
        Monitored = series.Monitored;
        MonitorsNext = series.MonitorsNext;
        MonitorsNewSeasons = series.MonitorNewItems == null ? null : series.MonitorNewItems != "none";
        EmptySeasons = string.Join(",", series.EmptySeasons.Order());
        AiringSeasons = string.Join(",", series.AiringSeasons.Order());
    }

    /// <summary>Such as "season 3" or "seasons 3, 4".</summary>
    public static string SeasonNames(string seasons) => $"season{(seasons.Contains(',') ? "s" : "")} {seasons.Replace(",", ", ")}";

    /// <summary><see cref="Models.SonarrSeriesResource.EpisodesKey"/> when its episodes were last read.</summary>
    public string? EpisodesKey { get; set; }

    /// <summary>More episodes will be downloaded when they come out.</summary>
    public bool WillDownloadMore => IsContinuing && (MonitorsNext ?? Monitored);

    public int SonarrInstanceId { get; set; }

    [ForeignKey("SonarrInstanceId")]
    public SonarrInstance? SonarrInstance { get; set; }

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;

    public ICollection<SonarrEpisodeRecord> EpisodeRecords { get; set; } = new List<SonarrEpisodeRecord>();
}
