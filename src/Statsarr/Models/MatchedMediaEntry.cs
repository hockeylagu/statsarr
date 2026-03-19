using Statsarr.Data;

namespace Statsarr.Models;

public class MatchedMediaEntry
{
    public string FileName { get; set; } = string.Empty;
    public PlexMovieRecord? PlexMovie { get; set; }
    public PlexMovieFileRecord? PlexFile { get; set; }
    public RadarrMovieRecord? RadarrMovie { get; set; }
    public RadarrHistoryRecord? RadarrHistory { get; set; }
    
    public PlexEpisodeRecord? PlexEpisode { get; set; }
    public PlexEpisodeFileRecord? PlexEpisodeFile { get; set; }
    public SonarrSeriesRecord? SonarrSeries { get; set; }
    public SonarrEpisodeRecord? SonarrEpisode { get; set; }
    public SonarrHistoryRecord? SonarrHistory { get; set; }

    public TorrentRecord? Torrent { get; set; }
    public TorrentFileRecord? TorrentFile { get; set; }
    public List<TautulliHistoryRecord> TautulliHistory { get; set; } = new();
    public SeerRequestRecord? SeerRequest { get; set; }
    public MatchStatus Status { get; set; }

    public bool IsSeasonGroup { get; set; }
    public bool IsTorrentGroup { get; set; }
    public int? SeasonNumber { get; set; }
    public int EpisodeCount { get; set; }
    public List<MatchedMediaEntry> GroupedEntries { get; set; } = new();
}

public enum MatchStatus
{
    AllThreeRadarr,
    PlexAndRadarr,
    PlexAndQbit,
    RadarrAndQbit,
    RadarrOnly,
    
    AllThreeSonarr,
    PlexAndSonarr,
    SonarrAndQbit,
    SonarrOnly,
    
    PlexOnly,
    QbitOnly
}
