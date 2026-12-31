using Statsarr.Data;

namespace Statsarr.Models;

/// <summary>A title as the Library lists it: what the apps know about it, its size and its score. <see cref="LibraryTitle"/> has no files, <see cref="MatchedMediaEntry"/> does.</summary>
public abstract class TitleInfo
{
    /// <summary>The id of its <see cref="TitleRecord"/>. 0 when it is not stored.</summary>
    public int Id { get; set; }
    public string FileName { get; set; } = string.Empty;
    public PlexMovieRecord? PlexMovie { get; set; }
    public PlexMovieFileRecord? PlexFile { get; set; }
    public RadarrMovieRecord? RadarrMovie { get; set; }
    public PlexEpisodeRecord? PlexEpisode { get; set; }
    public PlexEpisodeFileRecord? PlexEpisodeFile { get; set; }
    public SonarrSeriesRecord? SonarrSeries { get; set; }
    public SonarrEpisodeRecord? SonarrEpisode { get; set; }
    public TorrentRecord? Torrent { get; set; }
    public List<TorrentRecord> LinkedTorrents { get; set; } = new();
    public SeerRequestRecord? SeerRequest { get; set; }
    public MatchStatus Status { get; set; }
    public MatchConfidence MatchConfidence { get; set; } = MatchConfidence.None;
    public int? PlexShowTvdbId { get; set; }

    public bool IsSeasonGroup { get; set; }
    public bool IsTorrentGroup { get; set; }
    public bool IncompleteSeason { get; set; }
    public int? SeasonNumber { get; set; }
    /// <summary>For a whole show, how many seasons it has. 0 for anything else.</summary>
    public int Seasons { get; set; }
    /// <summary>For a movie with several files in one row, how many it stands for. 0 for anything else.</summary>
    public int Versions { get; set; }
    /// <summary>How many files the movie has on disk. Set by <see cref="TitleRow.Group"/>.</summary>
    public int VersionCount { get; set; }
    public bool IsVersion => VersionCount > 1;
    public int EpisodeCount { get; set; }

    // What its files add up to.
    public abstract string EpisodeCountText { get; }
    public abstract long TotalSize { get; }
    public abstract DateTime? AddedDate { get; }
    public abstract bool IsSeeding { get; }
    public abstract bool IsDownloaded { get; }
    public abstract bool HasFile { get; }
    public abstract WatchProgress Watched { get; }
    /// <summary>Also those of its files. The same one can be in it more than once.</summary>
    public abstract IEnumerable<TorrentRecord> AllTorrents { get; }
    /// <summary>Also those of its files.</summary>
    public abstract IEnumerable<SonarrSeriesRecord> AllSeries { get; }
    /// <summary>Makes this the title that all of <paramref name="parts"/> belong to.</summary>
    internal abstract void Join(IReadOnlyCollection<TitleInfo> parts);

    /// <summary>The first of its <see cref="Services.RetentionPolicyService.Keys"/>.</summary>
    public virtual string StableKey => Services.RetentionPolicyService.Keys(this).First();

    public SonarrSeriesRecord? Series => SonarrSeries ?? SonarrEpisode?.Series;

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
    public string ArrTitle => RadarrMovie?.Title ?? (Series?.Title is { } show ? show + (IsSeasonGroup && SeasonNumber is { } season ? $" - Season {season:D2}" : "") : string.Empty);
    public string QbitName => Torrent?.Name ?? string.Empty;
    /// <summary>Episodes keep their own setting when Sonarr stops monitoring the series, but only the series decides.</summary>
    public virtual bool IsMonitored => RadarrMovie?.Monitored == true || (Series?.Monitored ?? SonarrEpisode?.Monitored) == true;

    public DeletionPriority DeletionLevel { get; set; } = DeletionPriority.None;
    public int DeletionScore { get; set; }
    /// <summary>What keeps it from being suggested, if anything does.</summary>
    public HoldReason Hold { get; set; }
    /// <summary>The same as a sentence, or else its score. Only to show.</summary>
    public string DeletionRule { get; set; } = string.Empty;
    public List<DeletionReason> DeletionReasons { get; set; } = new();
    /// <summary>It is scored, but something else, such as seeding, keeps it from being suggested.</summary>
    public bool IsScoredOnly => DeletionReasons.Count > 0 && Hold != HoldReason.None;
    /// <summary>The score to show. <see cref="DeletionScore"/> stays 0 for a title that is only scored, so no list suggests it.</summary>
    public int ShownScore => IsScoredOnly ? Math.Clamp(DeletionReasons.Sum(r => r.ScoreDelta), 0, 100) : DeletionScore;

    public RetentionPolicyType RetentionPolicy { get; set; } = RetentionPolicyType.Standard;
    public DateOnly? RetentionKeepUntil { get; set; }
    /// <summary>Who made the choice in <see cref="RetentionPolicy"/>.</summary>
    public ChoiceOrigin ChosenBy { get; set; }
    /// <summary>The reason someone gave, or which tag it is. Only to show.</summary>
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
    /// <summary>For sorting: the share of episodes that the furthest viewer finished.</summary>
    public int WatchedPercent => Watched.Best is { } best ? Math.Max(1, best.Total > 1 ? best.Completed * 100 / best.Total : best.Percent) : 0;
    public bool HasVerifiedSavings => VerifiedBytes > 0;
    /// <summary>A tag in Radarr or Sonarr keeps it, so it can only be released there.</summary>
    public bool IsKeptByTag => IsPolicyProtected && ChosenBy == ChoiceOrigin.Tag;

    public bool IsPolicyProtected => RetentionPolicy is RetentionPolicyType.KeepForever or RetentionPolicyType.HighReplayValue or RetentionPolicyType.KeepUntilDate;
}
