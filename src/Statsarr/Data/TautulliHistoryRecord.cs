using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Statsarr.Data;

public class TautulliHistoryRecord
{
    [Key]
    public int Id { get; set; }

    [Required]
    public long TautulliRowId { get; set; } // reference_id: the first part of the play

    [Required]
    public string PlexKey { get; set; } = string.Empty;

    /// <summary>The account name, which matches people to their Seer requests.</summary>
    public string User { get; set; } = string.Empty;
    /// <summary>The name that Tautulli shows. Null until it was read.</summary>
    public string? DisplayName { get; set; }
    /// <summary>The name to show.</summary>
    [NotMapped] public string Viewer => !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName : string.IsNullOrWhiteSpace(User) ? "Unknown" : User;
    public int UserId { get; set; }

    public DateTime WatchedAt { get; set; }
    public int Duration { get; set; } // in seconds
    public int PercentComplete { get; set; }
    /// <summary>They saw enough of it to count it as watched, everywhere in the app.</summary>
    [NotMapped] public bool IsFinished => PercentComplete >= Models.WatchProgress.CompletedPercent;
    public string MediaType { get; set; } = string.Empty; // movie, episode

    /// <summary>The movie or show, which still says what was played when its Plex id is gone.</summary>
    public string Title { get; set; } = string.Empty;
    public int? Year { get; set; } // of a movie
    public int? SeasonNumber { get; set; }
    public int? EpisodeNumber { get; set; }
}
