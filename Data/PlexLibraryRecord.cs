using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public class PlexLibraryRecord
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string LibraryKey { get; set; } = string.Empty;

    [Required]
    public string Title { get; set; } = string.Empty;

    [Required]
    public string Type { get; set; } = string.Empty;

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
