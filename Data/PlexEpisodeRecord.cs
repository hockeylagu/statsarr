using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public class PlexEpisodeRecord
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string PlexKey { get; set; } = string.Empty;

    [Required]
    public string ShowPlexKey { get; set; } = string.Empty;

    [Required]
    public string Title { get; set; } = string.Empty;

    public int SeasonNumber { get; set; }
    public int EpisodeNumber { get; set; }

    [Required]
    public string FilePath { get; set; } = string.Empty;

    public long Size { get; set; }
    public DateTime AddedAt { get; set; }

    [Required]
    public string Resolution { get; set; } = string.Empty;

    public long Duration { get; set; }
    public int Bitrate { get; set; }

    [Required]
    public string VideoCodec { get; set; } = string.Empty;

    [Required]
    public string AudioCodec { get; set; } = string.Empty;

    [Required]
    public string Container { get; set; } = string.Empty;

    [Required]
    public string LibraryKey { get; set; } = string.Empty;

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
