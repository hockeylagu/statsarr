using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public class TautulliHistoryRecord
{
    [Key]
    public int Id { get; set; }

    [Required]
    public long TautulliRowId { get; set; } // reference_id: the first part of the play

    [Required]
    public string PlexKey { get; set; } = string.Empty;

    public string User { get; set; } = string.Empty;
    public int UserId { get; set; }

    public DateTime WatchedAt { get; set; }
    public int Duration { get; set; } // in seconds
    public int PercentComplete { get; set; }
    public string MediaType { get; set; } = string.Empty; // movie, episode

    /// <summary>The movie or show, which still says what was played when its Plex id is gone.</summary>
    public string Title { get; set; } = string.Empty;
    public int? Year { get; set; } // of a movie
    public int? SeasonNumber { get; set; }
    public int? EpisodeNumber { get; set; }
}
