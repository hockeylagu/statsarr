using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Statsarr.Data;

public class SeerRequestRecord
{
    [Key]
    public int Id { get; set; }

    public bool Available { get; set; }
    public DateTime? FulfilledAt { get; set; }
    public string? RequestedSeasons { get; set; }

    public int ExternalId { get; set; }

    public int Status { get; set; }

    public static string StatusText(int status) => status switch { 1 => "Pending", 2 => "Approved", 3 => "Declined", 4 => "Failed", 5 => "Completed", _ => "Unknown" };

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public string RequestedByUsername { get; set; } = string.Empty;

    public string? PlexUsername { get; set; }

    public int? TmdbId { get; set; }

    public int? TvdbId { get; set; }

    [Required]
    public string MediaType { get; set; } = string.Empty;

    [Required]
    public string Title { get; set; } = string.Empty;

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
