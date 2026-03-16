using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public class AppConfig
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string PlexUrl { get; set; } = string.Empty;

    [Required]
    public string PlexToken { get; set; } = string.Empty;

    [Required]
    public string RootScanFolder { get; set; } = string.Empty;
}
