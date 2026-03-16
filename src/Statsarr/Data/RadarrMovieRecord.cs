using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public class RadarrMovieRecord
{
    [Key]
    public int Id { get; set; }

    public int RadarrMovieId { get; set; }

    [Required]
    public string Title { get; set; } = string.Empty;

    public int Year { get; set; }

    [Required]
    public string Path { get; set; } = string.Empty;

    public int TmdbId { get; set; }

    public int RadarrInstanceId { get; set; }

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
