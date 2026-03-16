using System;

namespace Statsarr.Data;

public class PlexLibraryRecord
{
    public int Id { get; set; }
    public string LibraryKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
