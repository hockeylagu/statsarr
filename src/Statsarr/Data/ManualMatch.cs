using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Statsarr.Data;

public class ManualMatch
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string FileName { get; set; } = string.Empty;

    public int? RadarrMovieId { get; set; }
    public int? RadarrInstanceId { get; set; }
    
    public int? SonarrSeriesId { get; set; }
    public int? SonarrEpisodeId { get; set; }
    public int? SonarrEpisodeId2 { get; set; }
    public int? SonarrInstanceId { get; set; }
    
    public string? PlexKey { get; set; }
    
    public string? TorrentHash { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    
    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
