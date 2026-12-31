using Statsarr.Data;

namespace Statsarr.Models;

public class MatchedMediaEntry
{
    /// <summary>The id of its <see cref="TitleRecord"/>. 0 when it is not stored.</summary>
    public int Id { get; set; }
    public string FileName { get; set; } = string.Empty;
    public PlexMovieRecord? PlexMovie { get; set; }
    public PlexMovieFileRecord? PlexFile { get; set; }
    public RadarrMovieRecord? RadarrMovie { get; set; }
    public RadarrHistoryRecord? RadarrHistory { get; set; }
    
    public PlexEpisodeRecord? PlexEpisode { get; set; }
    public PlexEpisodeFileRecord? PlexEpisodeFile { get; set; }
    public List<PlexEpisodeRecord> AdditionalPlexEpisodes { get; set; } = new();
    public SonarrSeriesRecord? SonarrSeries { get; set; }
    public SonarrEpisodeRecord? SonarrEpisode { get; set; }
    public SonarrEpisodeRecord? SonarrEpisode2 { get; set; }
    public List<SonarrEpisodeRecord> AdditionalSonarrEpisodes { get; set; } = new();
    public SonarrHistoryRecord? SonarrHistory { get; set; }

    public TorrentRecord? Torrent { get; set; }
    public TorrentFileRecord? TorrentFile { get; set; }
    public List<TorrentRecord> LinkedTorrents { get; set; } = new();
    public List<TautulliHistoryRecord> TautulliHistory { get; set; } = new();
    public SeerRequestRecord? SeerRequest { get; set; }
    public MatchStatus Status { get; set; }
    public MatchConfidence MatchConfidence { get; set; } = MatchConfidence.None;
    public List<MatchReason> MatchReasons { get; set; } = new();

    public bool IsSeasonGroup { get; set; }
    public bool IsTorrentGroup { get; set; }
    public bool IncompleteSeason { get; set; }
    public bool IsManualMatch { get; set; }
    public int? SeasonNumber { get; set; }
    /// <summary>For a whole show, how many seasons it has. 0 for anything else.</summary>
    public int Seasons { get; set; }
    /// <summary>For a movie with several files in one row, how many it stands for. 0 for anything else.</summary>
    public int Versions { get; set; }
    /// <summary>How many files the movie has on disk. Set by <see cref="TitleRow.Group"/>.</summary>
    public int VersionCount { get; set; }
    public bool IsVersion => VersionCount > 1;
    public int EpisodeCount { get; set; }
    public string EpisodeCountText => IncompleteSeason
        ? $"{GroupedEntries.SelectMany(e => e.AdditionalSonarrEpisodes.Append(e.SonarrEpisode).Append(e.SonarrEpisode2)).OfType<SonarrEpisodeRecord>().DistinctBy(e => e.Id).Count()} of {EpisodeCount}"
        : EpisodeCount.ToString();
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

    /// <summary>The name to show. Movies are named by Radarr, or else Plex, like shows are by Sonarr. A download that no service knows is named from its file name.</summary>
    public string Title => ShowsYear || IsShow ? FullTitle : MovieNames.WithoutYear(FullTitle);
    /// <summary>Another movie or a show has the same name. <see cref="MovieNames"/> finds out.</summary>
    public bool ShowsYear { get; set; } = true;
    private bool IsShow => RadarrMovie == null && PlexMovie == null && (IsSeasonGroup || SonarrSeries != null || SonarrEpisode != null || PlexEpisode != null);
    /// <summary>The title of a movie always with its year, to search for.</summary>
    public string FullTitle => RadarrMovie is { } radarr ? MovieTitle(radarr.Title, radarr.Year) : PlexMovie is { } plex ? MovieTitle(plex.Title, plex.Year)
        : IsShow ? FileName : ReleaseName.TitleOf(FileName);
    public static string MovieTitle(string title, int? year) => year > 0 && !title.EndsWith($"({year})") ? $"{title} ({year})" : title;

    public string PlexTitle => PlexMovie?.Title ?? (IsSeasonGroup ? FileName : PlexEpisode?.Title ?? string.Empty);
    public string ArrTitle => RadarrMovie?.Title ?? ((SonarrSeries ?? SonarrEpisode?.Series)?.Title is { } show ? show + (IsSeasonGroup && SeasonNumber is { } season ? $" - Season {season:D2}" : "") : string.Empty);
    public string QbitName => Torrent?.Name ?? string.Empty;
    /// <summary>Episodes keep their own setting when Sonarr stops monitoring the series, but only the series decides.</summary>
    public bool IsMonitored => RadarrMovie?.Monitored == true ||
        ((SonarrSeries ?? SonarrEpisode?.Series)?.Monitored ?? SonarrEpisode?.Monitored) == true ||
        GroupedEntries.Any(e => e.IsMonitored);
    
    public bool IsSeeding =>
        (Torrent != null && Torrent.IsInUse) ||
        (LinkedTorrents.Count > 0 && LinkedTorrents.Any(t => t.IsInUse)) ||
        (GroupedEntries.Count > 0 && GroupedEntries.Any(e => e.IsSeeding));
    public bool IsDownloaded => PlexFile != null || PlexEpisodeFile != null || !string.IsNullOrEmpty(RadarrMovie?.FilePath) || !string.IsNullOrEmpty(SonarrEpisode?.FilePath) || (Torrent != null && Torrent.IsFinished) || (IsSeasonGroup && GroupedEntries.Any(e => e.IsDownloaded));

    /// <summary>Radarr or Sonarr would look for this title again after a deletion. Sonarr needs both the series and the episode monitored.</summary>
    public bool MayDownloadAgain =>
        RadarrMovie?.Monitored == true ||
        ((SonarrSeries ?? SonarrEpisode?.Series)?.Monitored == true && SonarrEpisode?.Monitored == true) ||
        GroupedEntries.Any(e => e.MayDownloadAgain);

    public string? TopDeletionReason => DeletionReasons.MaxBy(r => r.ScoreDelta) is { } reason
        ? MayDownloadAgain ? $"{reason.Description} · monitored, may download again" : reason.Description
        : null;

    public DeletionPriority DeletionLevel { get; set; } = DeletionPriority.None;
    public int DeletionScore { get; set; }
    public string DeletionRule { get; set; } = string.Empty;
    public List<DeletionReason> DeletionReasons { get; set; } = new();
    /// <summary>It is scored, but something else, such as seeding, keeps it from being suggested.</summary>
    public bool IsScoredOnly => DeletionReasons.Count > 0 && DeletionLevel == DeletionPriority.None && !DeletionRule.Contains("[Score:");
    /// <summary>The score to show. <see cref="DeletionScore"/> stays 0 for a title that is only scored, so no list suggests it.</summary>
    public int ShownScore => IsScoredOnly ? Math.Clamp(DeletionReasons.Sum(r => r.ScoreDelta), 0, 100) : DeletionScore;

    public RetentionPolicyType RetentionPolicy { get; set; } = RetentionPolicyType.Standard;
    public DateOnly? RetentionKeepUntil { get; set; }
    /// <summary>It shows a choice that was just made, and the rest is not calculated again yet.</summary>
    public bool JustDecided { get; private set; }
    /// <summary>Shows a choice at once, until the title is loaded again.</summary>
    public void Decide(RetentionPolicyType policy, DateOnly? until = null)
    {
        if (policy == RetentionPolicy) return;
        (RetentionPolicy, RetentionKeepUntil, JustDecided) = (policy, until, true);
    }
    public string RetentionSource { get; set; } = string.Empty;
    public bool IsSuggestedFavorite { get; set; }
    public bool IsDeletionPausedDueToStaleSync { get; set; }
    public long? VerifiedBytes { get; set; }
    /// <summary>Someone started the movie or show, did not get far, and nobody came back to it.</summary>
    public bool IsDropped { get; set; }
    /// <summary>Nobody watches the show, but Sonarr would still download its next season.</summary>
    public bool ShouldUnmonitor { get; set; }
    /// <summary>Its place in the cleanup order, 0 first. Set by <see cref="Statsarr.Services.CleanupItem.Rank"/>.</summary>
    public int CleanupRank { get; set; }
    public WatchProgress Watched => _watched ??= WatchProgress.For(this);
    private WatchProgress? _watched;
    /// <summary>For sorting: the share of episodes that the furthest viewer finished.</summary>
    public int WatchedPercent => Watched.Best is { } best ? Math.Max(1, best.Total > 1 ? best.Completed * 100 / best.Total : best.Percent) : 0;
    /// <summary>The last file scan covered this download's folder and did not find it.</summary>
    public bool IsMissingOnDisk { get; set; }
    /// <summary>What deleting it frees, before the rules decide whether that counts.</summary>
    public long? Frees { get; set; }
    /// <summary>What deleting all of its show together frees, when that has more than one title.</summary>
    public long? ShowFrees { get; set; }
    /// <summary>A download of a title that the library has in another file.</summary>
    public bool IsInLibrary { get; set; }
    public bool HasVerifiedSavings => VerifiedBytes > 0;
    public int? PlexShowTvdbId { get; set; }
    /// <summary>A tag in Radarr or Sonarr keeps it, so it can only be released there.</summary>
    public bool IsKeptByTag => IsPolicyProtected && System.Text.RegularExpressions.Regex.IsMatch(RetentionSource, @"^(Radarr|Sonarr)-\d+ tag \d+$");

    public bool IsPolicyProtected => RetentionPolicy is RetentionPolicyType.KeepForever or RetentionPolicyType.HighReplayValue or RetentionPolicyType.KeepUntilDate;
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
    MultiEpisode
}

public record MatchReason(string Link, MatchMethod Method, string Detail);
