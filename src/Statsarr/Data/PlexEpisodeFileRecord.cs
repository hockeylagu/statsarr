using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Statsarr.Data;

public class PlexEpisodeFileRecord
{
    [Key]
    public int Id { get; set; }

    [Required]
    public int PlexEpisodeRecordId { get; set; }

    [ForeignKey(nameof(PlexEpisodeRecordId))]
    public PlexEpisodeRecord? Episode { get; set; }

    [Required]
    public string FilePath { get; set; } = string.Empty;

    public long Size { get; set; }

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

    /// <summary>Plex still lists it, but it is not on the disk any more. Set by <see cref="Statsarr.Services.GoneFiles"/>.</summary>
    public bool IsGone { get; set; }
}
