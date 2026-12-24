using System.Text.Json.Serialization;

namespace Statsarr.Models;

public class SeerRequestPage
{
    public SeerPageInfo PageInfo { get; set; } = new();
    public List<SeerRequest> Results { get; set; } = new();
}

public class SeerPageInfo
{
    public int Page { get; set; }
    public int Pages { get; set; }
    public int Results { get; set; }
}

public class SeerRequest
{
    public int Id { get; set; }
    public int Status { get; set; } // 1=PENDING, 2=APPROVED, 3=DECLINED
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public SeerUser RequestedBy { get; set; } = new();
    public SeerMedia Media { get; set; } = new();
    public List<SeerSeason>? Seasons { get; set; }
}

public class SeerUser
{
    public int Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? PlexUsername { get; set; }
}

public class SeerMedia
{
    public int Id { get; set; }
    public int? TmdbId { get; set; }
    public int? TvdbId { get; set; }
    public string MediaType { get; set; } = string.Empty; // "movie" or "tv"
    public DateTime? MediaAddedAt { get; set; }
    public int Status { get; set; } // Availability status
}

public class SeerSeason
{
    public int SeasonNumber { get; set; }
    public int Status { get; set; }
}
