using System;

namespace Statsarr.Data;

public class PlexEpisodeRecord
{
    public int Id { get; set; }
    public string PlexKey { get; set; } = string.Empty;
    public string ShowPlexKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int SeasonNumber { get; set; }
    public int EpisodeNumber { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public long Size { get; set; }
    public DateTime AddedAt { get; set; }
    public string Resolution { get; set; } = string.Empty;
    public long Duration { get; set; }
    public int Bitrate { get; set; }
    public string VideoCodec { get; set; } = string.Empty;
    public string AudioCodec { get; set; } = string.Empty;
    public string Container { get; set; } = string.Empty;
    public string LibraryKey { get; set; } = string.Empty;
    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
