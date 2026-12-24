using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public class PlexMovieRecord
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string PlexKey { get; set; } = string.Empty;

    [Required]
    public string Title { get; set; } = string.Empty;

    public int? Year { get; set; }

    public int? TmdbId { get; set; }

    public string? ImdbId { get; set; }

    public DateTime AddedAt { get; set; }

    [Required]
    public string LibraryKey { get; set; } = string.Empty;

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;

    public List<PlexMovieFileRecord> MediaFiles { get; set; } = new();
}
