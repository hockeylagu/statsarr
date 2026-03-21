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
    public SonarrEpisodeRecord? SonarrEpisode2 { get; set; }
    public SonarrHistoryRecord? SonarrHistory { get; set; }

    public TorrentRecord? Torrent { get; set; }
    public TorrentFileRecord? TorrentFile { get; set; }
    public List<TautulliHistoryRecord> TautulliHistory { get; set; } = new();
    public SeerRequestRecord? SeerRequest { get; set; }
    public MatchStatus Status { get; set; }

    public bool IsSeasonGroup { get; set; }
    public bool IsTorrentGroup { get; set; }
    public bool IncompleteSeason { get; set; }
    public bool IsManualMatch { get; set; }
    public int? SeasonNumber { get; set; }
    public int EpisodeCount { get; set; }
    public List<MatchedMediaEntry> GroupedEntries { get; set; } = new();

    public long TotalSize
    {
        get
        {
            if (IsTorrentGroup || IsSeasonGroup)
            {
                return GroupedEntries.Sum(e => e.TotalSize);
            }

            if (TorrentFile != null) return TorrentFile.Size;
            if (PlexFile != null) return PlexFile.Size;
            if (PlexEpisodeFile != null) return PlexEpisodeFile.Size;
            if (Torrent != null) return Torrent.Size;
            
            return 0;
        }
    }

    public int TotalViews => TautulliHistory.Count;
    public int DistinctUsers => TautulliHistory.Select(h => h.User).Distinct().Count();

    public DateTime? AddedDate
    {
        get
        {
            if (PlexMovie != null) return PlexMovie.AddedAt;
            if (PlexEpisode != null) return PlexEpisode.AddedAt;
            if (Torrent != null && Torrent.AddedOn > 0) return DateTimeOffset.FromUnixTimeSeconds(Torrent.AddedOn).DateTime;
            if (SonarrHistory != null) return SonarrHistory.Date;
            if (RadarrHistory != null) return RadarrHistory.Date;
            
            if (IsSeasonGroup || IsTorrentGroup)
            {
                return GroupedEntries.Select(e => e.AddedDate).Where(d => d.HasValue).Max();
            }

            return null;
        }
    }

    public string PlexTitle => PlexMovie?.Title ?? (IsSeasonGroup ? FileName : PlexEpisode?.Title ?? string.Empty);
    public string ArrTitle => RadarrMovie?.Title ?? (IsSeasonGroup && !string.IsNullOrEmpty(SonarrHistory?.SourcePath) ? Path.GetFileName(SonarrHistory.SourcePath) : SonarrSeries?.Title ?? string.Empty);
    public string QbitName => Torrent?.Name ?? string.Empty;
    public bool IsMonitored => (RadarrMovie?.Monitored ?? false) || (SonarrSeries?.Monitored ?? false) || (SonarrEpisode?.Monitored ?? false) || (GroupedEntries.Any() && GroupedEntries.Any(e => e.IsMonitored));
    
    public bool IsSeeding => Torrent != null && (
        Torrent.State == "downloading" || 
        Torrent.State == "uploading" || 
        Torrent.State.StartsWith("stalled") || 
        Torrent.State.Contains("checking") || 
        Torrent.State.Contains("queued") || 
        Torrent.State == "metaDL" || 
        Torrent.State == "allocating" || 
        Torrent.State == "moving"
    );

    public DeletionPriority DeletionLevel { get; set; } = DeletionPriority.None;
    public string DeletionRule { get; set; } = string.Empty;
}

public enum DeletionPriority
{
    None,
    Low,
    Normal,
    Important,
    Critical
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

public enum MatchViewMode
{
    Analysis,
    Status
}
