using Statsarr.Data;

namespace Statsarr.Models;

public class MatchedMovieEntry
{
    public string FileName { get; set; } = string.Empty;
    public PlexMovieRecord? PlexMovie { get; set; }
    public PlexMovieFileRecord? PlexFile { get; set; }
    public RadarrMovieRecord? RadarrMovie { get; set; }
    public RadarrHistoryRecord? RadarrHistory { get; set; }
    public TorrentRecord? Torrent { get; set; }
    public TorrentFileRecord? TorrentFile { get; set; }
    public MatchStatus Status { get; set; }
}

public enum MatchStatus
{
    AllThree,
    PlexAndRadarr,
    PlexAndQbit,
    RadarrAndQbit,
    PlexOnly,
    RadarrOnly,
    QbitOnly
}
