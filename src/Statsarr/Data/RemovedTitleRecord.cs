using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

/// <summary>A title that a sync no longer found in Radarr or Sonarr, or a request that was gone from Seer.</summary>
public class RemovedTitleRecord
{
    public const string Radarr = "Radarr", Sonarr = "Sonarr", Seer = "Seer";

    [Key]
    public int Id { get; set; }

    /// <summary>Such as "tvdb:123" or "tmdb:123". Null when its ID is unknown.</summary>
    public string? Key { get; set; }

    [Required]
    public string Title { get; set; } = string.Empty;

    public int? Year { get; set; }
    public bool IsMovie { get; set; }

    [Required]
    public string App { get; set; } = string.Empty;

    /// <summary>A name and not a link, so this stays when the instance is removed from the settings.</summary>
    [Required]
    public string Instance { get; set; } = string.Empty;

    /// <summary>Null for a request.</summary>
    public bool? HadFiles { get; set; }

    public string? RequestedBy { get; set; }
    public string? Seasons { get; set; }

    /// <summary>The last sync that still found it.</summary>
    public DateTime LastSeenAt { get; set; }

    /// <summary>The sync that noticed. The apps don't tell when it was deleted.</summary>
    public DateTime RemovedAt { get; set; }

    public static RemovedTitleRecord Of(RadarrMovieRecord movie, RadarrInstance instance, DateTime now) => new()
    {
        Key = KeyOf(true, movie.TmdbId), Title = movie.Title, Year = movie.Year > 0 ? movie.Year : null, IsMovie = true,
        App = Radarr, Instance = instance.Name, HadFiles = movie.FilePath != null, LastSeenAt = instance.LastSync ?? movie.LastUpdated, RemovedAt = now
    };

    public static RemovedTitleRecord Of(SonarrSeriesRecord show, SonarrInstance instance, bool hadFiles, DateTime now) => new()
    {
        Key = KeyOf(false, show.TvdbId), Title = show.Title, Year = show.Year > 0 ? show.Year : null,
        App = Sonarr, Instance = instance.Name, HadFiles = hadFiles, LastSeenAt = instance.LastSync ?? show.LastUpdated, RemovedAt = now
    };

    public static string? KeyOf(bool isMovie, int? id) => id > 0 ? $"{(isMovie ? "tmdb" : "tvdb")}:{id}" : null;
}
