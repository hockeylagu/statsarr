using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public class TorrentFileRecord
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string TorrentHash { get; set; } = string.Empty;

    [Required]
    public string Name { get; set; } = string.Empty;

    public long Size { get; set; }

    public int TorrentRecordId { get; set; }
    public TorrentRecord TorrentRecord { get; set; } = null!;

    public DateTime LastUpdated { get; set; }
}
