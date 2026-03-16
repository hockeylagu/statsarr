using System;

namespace Statsarr.Data;

public class PlexShowRecord
{
    public int Id { get; set; }
    public string PlexKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int? Year { get; set; }
    public DateTime AddedAt { get; set; }
    public string LibraryKey { get; set; } = string.Empty;
    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
