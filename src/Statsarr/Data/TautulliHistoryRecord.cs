using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public class TautulliHistoryRecord
{
    [Key]
    public int Id { get; set; }

    [Required]
    public long TautulliRowId { get; set; }

    [Required]
    public string PlexKey { get; set; } = string.Empty;

    public string User { get; set; } = string.Empty;
    public int UserId { get; set; }

    public DateTime WatchedAt { get; set; }
    public int Duration { get; set; } // in seconds
    public int PercentComplete { get; set; }
    public string MediaType { get; set; } = string.Empty; // movie, episode
    public string LibraryKey { get; set; } = string.Empty;
}
