using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public class QbittorrentInstance
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string Name { get; set; } = string.Empty;

    [Required]
    public string Url { get; set; } = string.Empty;

    [Required]
    public string Username { get; set; } = string.Empty;

    [Required]
    public string Password { get; set; } = string.Empty;

    public DateTime? LastSync { get; set; }
    public DateTime? LastSyncAttempt { get; set; }
    public string? LastSyncError { get; set; }
}
