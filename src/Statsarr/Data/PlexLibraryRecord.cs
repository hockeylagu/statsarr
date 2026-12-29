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

    /// <summary>What Plex said about its content when its titles were last read. Different now means that something changed.</summary>
    public string? ContentKey { get; set; }

    /// <summary>Where Plex looks for its files, one folder on each line.</summary>
    public string? Folders { get; set; }

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
