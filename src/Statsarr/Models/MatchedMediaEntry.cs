using Statsarr.Data;

namespace Statsarr.Models;

/// <summary>A title with all of its files and plays, to match, to score and to show its details.</summary>
public class MatchedMediaEntry : TitleInfo
{
    public RadarrHistoryRecord? RadarrHistory { get; set; }
    
    public List<PlexEpisodeRecord> AdditionalPlexEpisodes { get; set; } = new();
    public SonarrEpisodeRecord? SonarrEpisode2 { get; set; }
    public List<SonarrEpisodeRecord> AdditionalSonarrEpisodes { get; set; } = new();
    public SonarrHistoryRecord? SonarrHistory { get; set; }

    public TorrentFileRecord? TorrentFile { get; set; }
    public List<TautulliHistoryRecord> TautulliHistory { get; set; } = new();
    public List<MatchReason> MatchReasons { get; set; } = new();

    public bool IsManualMatch { get; set; }
    public override string EpisodeCountText => IncompleteSeason
        ? $"{GroupedEntries.SelectMany(e => e.AdditionalSonarrEpisodes.Append(e.SonarrEpisode).Append(e.SonarrEpisode2)).OfType<SonarrEpisodeRecord>().DistinctBy(e => e.Id).Count()} of {EpisodeCount}"
        : EpisodeCount.ToString();
    public List<MatchedMediaEntry> GroupedEntries { get; set; } = new();

    /// <summary>Says which apps have it, after those were linked.</summary>
    public void SetStatus()
    {
        bool inPlex = PlexMovie != null || PlexEpisode != null;
        bool inRadarr = RadarrMovie != null;
        bool inSonarr = SonarrSeries != null || SonarrEpisode != null;
        bool inQbit = Torrent != null || TorrentFile != null;

        Status = (inPlex, inRadarr, inSonarr, inQbit) switch
        {
            (true, true, false, true) => MatchStatus.AllThreeRadarr,
            (true, false, true, true) => MatchStatus.AllThreeSonarr,
            (true, true, false, false) => MatchStatus.PlexAndRadarr,
            (true, false, true, false) => MatchStatus.PlexAndSonarr,
            (true, false, false, true) => MatchStatus.PlexAndQbit,
            (false, true, false, true) => MatchStatus.RadarrAndQbit,
            (false, false, true, true) => MatchStatus.SonarrAndQbit,
            (true, false, false, false) => MatchStatus.PlexOnly,
            (false, true, false, false) => MatchStatus.RadarrOnly,
            (false, false, true, false) => MatchStatus.SonarrOnly,
            (false, false, false, true) => MatchStatus.QbitOnly,
            _ => MatchStatus.QbitOnly
        };
    }

    public override long TotalSize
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

    public override DateTime? AddedDate
    {
        get
        {
            if ((IsSeasonGroup || IsTorrentGroup) && GroupedEntries.Count > 0)
            {
                var maxGroupedDate = GroupedEntries.Select(e => e.AddedDate).Where(d => d.HasValue).Max();
                if (maxGroupedDate.HasValue) return maxGroupedDate;
            }

            if (PlexMovie != null) return PlexMovie.AddedAt;
            if (PlexEpisode != null) return PlexEpisode.AddedAt;
            if (Torrent != null && Torrent.AddedOn > 0) return DateTimeOffset.FromUnixTimeSeconds(Torrent.AddedOn).DateTime;
            if (SonarrHistory != null) return SonarrHistory.Date;
            if (RadarrHistory != null) return RadarrHistory.Date;

            return null;
        }
    }

    public override bool IsMonitored => base.IsMonitored || GroupedEntries.Any(e => e.IsMonitored);

    public override bool IsSeeding =>
        (Torrent != null && Torrent.IsInUse) ||
        (LinkedTorrents.Count > 0 && LinkedTorrents.Any(t => t.IsInUse)) ||
        (GroupedEntries.Count > 0 && GroupedEntries.Any(e => e.IsSeeding));
    public override bool IsDownloaded => PlexFile != null || PlexEpisodeFile != null || !string.IsNullOrEmpty(RadarrMovie?.FilePath) || !string.IsNullOrEmpty(SonarrEpisode?.FilePath) || (Torrent != null && Torrent.IsFinished) || (IsSeasonGroup && GroupedEntries.Any(e => e.IsDownloaded));

    /// <summary>Radarr or Sonarr would look for this title again after a deletion. Sonarr needs both the series and the episode monitored.</summary>
    public bool MayDownloadAgain =>
        RadarrMovie?.Monitored == true ||
        ((SonarrSeries ?? SonarrEpisode?.Series)?.Monitored == true && SonarrEpisode?.Monitored == true) ||
        GroupedEntries.Any(e => e.MayDownloadAgain);

    public string? TopDeletionReason => DeletionReasons.MaxBy(r => r.ScoreDelta) is { } reason
        ? MayDownloadAgain ? $"{reason.Description} · monitored, may download again" : reason.Description
        : null;

    public override WatchProgress Watched => _watched ??= WatchProgress.For(this);
    private WatchProgress? _watched;
    /// <summary>The last file scan covered this download's folder and did not find it.</summary>
    public bool IsMissingOnDisk { get; set; }
    /// <summary>What deleting it frees, before the rules decide whether that counts.</summary>
    public long? Frees { get; set; }
    /// <summary>What deleting all of its show together frees, when that has more than one title.</summary>
    public long? ShowFrees { get; set; }
    /// <summary>A download of a title that the library has in another file.</summary>
    public bool IsInLibrary { get; set; }
    public override bool HasFile => PlexFile != null || PlexEpisodeFile != null || TorrentFile != null || GroupedEntries.Any(e => e.HasFile);
    public override IEnumerable<TorrentRecord> AllTorrents => GroupedEntries.Append(this).SelectMany(p => p.LinkedTorrents.Prepend(p.Torrent)).OfType<TorrentRecord>();
    public override IEnumerable<SonarrSeriesRecord> AllSeries => GroupedEntries.Append(this).Select(p => p.Series).OfType<SonarrSeriesRecord>();
    internal override void Join(IReadOnlyCollection<TitleInfo> parts)
    {
        var all = parts.Cast<MatchedMediaEntry>().ToList();
        GroupedEntries = IsSeasonGroup ? all.SelectMany(p => p.GroupedEntries.Count > 0 ? p.GroupedEntries : [p]).ToList() : all;
        TautulliHistory = all.SelectMany(p => p.TautulliHistory).Distinct().ToList();
        MatchReasons = all.SelectMany(p => p.MatchReasons).DistinctBy(r => (r.Link, r.Method)).ToList();
    }

    public MatchedMediaEntry CopyForScoring() => (MatchedMediaEntry)MemberwiseClone();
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
    /// <summary>What to delete, with one row for each title.</summary>
    Cleanup,
    /// <summary>How the apps line up, with one row for each season.</summary>
    Matches
}

public enum MatchConfidence
{
    None,
    Heuristic,
    High,
    Exact,
    Manual
}

public enum MatchMethod
{
    None,
    Manual,
    ExactFilename,
    HistoryBridge,
    DownloadHash,
    ExternalId,
    FolderPath,
    ExactSize,
    CrossSeed,
    MultiEpisode,
    // Stored by number, so a new one goes last.
    SharedFile
}

public record MatchReason(string Link, MatchMethod Method, string Detail);
