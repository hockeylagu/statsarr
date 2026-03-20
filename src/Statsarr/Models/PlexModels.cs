namespace Statsarr.Models;

public class PlexMedia
{
    public string FilePath { get; set; } = string.Empty;
    public long Size { get; set; }
    public string Resolution { get; set; } = string.Empty;
    public long Duration { get; set; } // in milliseconds
    public int Bitrate { get; set; }
    public string VideoCodec { get; set; } = string.Empty;
    public string AudioCodec { get; set; } = string.Empty;
    public string Container { get; set; } = string.Empty;
}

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
    public DateTime AddedAt { get; set; }
    public List<PlexMedia> Media { get; set; } = new();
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
    public DateTime AddedAt { get; set; }
    public List<PlexMedia> Media { get; set; } = new();
}

public class PlexUser
{
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
}
