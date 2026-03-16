namespace Statsarr.Models;

public class PlexLibrary
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
}

public class PlexMovie
{
    public string PlexKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int? Year { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public long Size { get; set; }
    public DateTime AddedAt { get; set; }
    public string Resolution { get; set; } = string.Empty;
    public long Duration { get; set; } // in milliseconds
    public int Bitrate { get; set; }
    public string VideoCodec { get; set; } = string.Empty;
    public string AudioCodec { get; set; } = string.Empty;
    public string Container { get; set; } = string.Empty;
}

public class PlexShow
{
    public string PlexKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int? Year { get; set; }
    public DateTime AddedAt { get; set; }
}

public class PlexEpisode
{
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
}

public class EnrichedPlexMovie : PlexMovie
{
    public string LibraryKey { get; set; } = string.Empty;
    public bool IsHardlinked { get; set; }
    public bool InQbit { get; set; }
}

public class EnrichedPlexEpisode : PlexEpisode
{
    public string LibraryKey { get; set; } = string.Empty;
    public bool IsHardlinked { get; set; }
    public bool InQbit { get; set; }
}
