using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public enum RetentionPolicyType
{
    Standard = 0,
    KeepForever = 1,
    HighReplayValue = 2,
    KeepUntilDate = 3,
    Disposable = 4,
    /// <summary>The owner chose to delete it. This only keeps the list: deleting is another button, with a question.</summary>
    Delete = 5
}

public class RetentionPolicyRecord
{
    [Key]
    public int Id { get; set; }

    /// <summary>
    /// Stable cross-rename/upgrade identity: e.g. "tmdb:12345", "tvdb:67890", "plex:13196", or "file:name.mkv".
    /// </summary>
    public string? Aliases { get; set; }
    [Required]
    public string StableKey { get; set; } = string.Empty;

    /// <summary>
    /// "movie", "series", or "file".
    /// </summary>
    [Required]
    public string MediaType { get; set; } = "movie";

    [Required]
    public string Title { get; set; } = string.Empty;

    public RetentionPolicyType Policy { get; set; } = RetentionPolicyType.Standard;

    /// <summary>
    /// Local date through which the item is protected when Policy == KeepUntilDate.
    /// </summary>
    public DateOnly? KeepUntilDate { get; set; }

    public string? Notes { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
