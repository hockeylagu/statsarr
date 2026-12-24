using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public class PlexShowRecord
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string PlexKey { get; set; } = string.Empty;

    [Required]
    public string Title { get; set; } = string.Empty;

    public int? Year { get; set; }

    public int? TvdbId { get; set; }

    public int? TmdbId { get; set; }

    public string? ImdbId { get; set; }

    public DateTime AddedAt { get; set; }

    [Required]
    public string LibraryKey { get; set; } = string.Empty;

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
