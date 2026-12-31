using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Statsarr.Models;

namespace Statsarr.Data;

// These tables are calculated from what the syncs stored, so nothing is lost with them.

/// <summary>What the apps know about a title or one of its files, as the ids of their own rows.</summary>
public abstract class LinkedRecord
{
    [Key]
    public int Id { get; set; }
    public int SortOrder { get; set; }

    [Required]
    public string FileName { get; set; } = string.Empty;

    public MatchStatus Status { get; set; }
    public MatchConfidence MatchConfidence { get; set; }
    public bool IsManualMatch { get; set; }
    public int? SeasonNumber { get; set; }

    public int? PlexEpisodeId { get; set; }
    public int? PlexEpisodeFileId { get; set; }
    public string? AdditionalPlexEpisodeIdsJson { get; set; }
    public int? SonarrSeriesId { get; set; }
    public int? SonarrEpisodeId { get; set; }
    public int? SonarrEpisode2Id { get; set; }
    public string? AdditionalSonarrEpisodeIdsJson { get; set; }
    public int? SonarrHistoryId { get; set; }
    public int? TorrentId { get; set; }
    public int? TorrentFileId { get; set; }
    public string? LinkedTorrentIdsJson { get; set; }
    public string? TautulliHistoryIdsJson { get; set; }
    public string? MatchReasonsJson { get; set; }
}

/// <summary>A movie file, a season, a loose episode or a download. Only written when a sync, a scan or a match by hand changed what belongs together.</summary>
[Index(nameof(GroupId))]
[Index(nameof(StableKey))]
public class TitleRecord : LinkedRecord
{
    public bool IsSeasonGroup { get; set; }
    public bool IsTorrentGroup { get; set; }
    public bool IncompleteSeason { get; set; }
    public int EpisodeCount { get; set; }
    public int? PlexShowTvdbId { get; set; }

    public int? PlexMovieId { get; set; }
    public int? PlexMovieFileId { get; set; }
    public int? RadarrMovieId { get; set; }
    public int? RadarrHistoryId { get; set; }
    public int? SeerRequestId { get; set; }

    public long TotalSize { get; set; }
    public bool IsSeeding { get; set; }
    public bool IsDownloaded { get; set; }
    public bool HasFile { get; set; }
    public int FileCount { get; set; }
    public DateTime? AddedDate { get; set; }
    public string EpisodeCountText { get; set; } = string.Empty;
    /// <summary>The episodes in Plex, see <see cref="EpisodeKey"/>.</summary>
    public string? PlexEpisodes { get; set; }
    // What its files have besides what the title has itself.
    public string? FileTorrentIdsJson { get; set; }
    public string? FileSeriesIdsJson { get; set; }
    public string StableKey { get; set; } = string.Empty;

    /// <summary>The same for titles that can change each other's score: they share an identity or a torrent, directly or through others.</summary>
    public int GroupId { get; set; }

    // What the score needs to know from outside of its group.
    /// <summary>What deleting it with its own torrents frees, by the last scan. Null when that is not sure.</summary>
    public long? Frees { get; set; }
    /// <summary>The same for all of its show together, when that has more than one title.</summary>
    public long? ShowFrees { get; set; }
    public bool IsMissingOnDisk { get; set; }
    /// <summary>A download of a title that the library has in another file.</summary>
    public bool IsInLibrary { get; set; }

    /// <summary>The value of <see cref="AppConfig.MatchesChoices"/> when a choice last changed something for its group.</summary>
    public long ChangedAt { get; set; }

    public TitleScoreRecord? Score { get; set; }
    public List<TitleFileRecord> Files { get; set; } = [];
}

/// <summary>An episode of a season, or a file of a download with several.</summary>
public class TitleFileRecord : LinkedRecord
{
    public int TitleId { get; set; }
}

/// <summary>A key by which a choice can be about a title of the group, so that a choice finds what it changes.</summary>
[PrimaryKey(nameof(Key), nameof(GroupId))]
public class TitleKeyRecord
{
    public string Key { get; set; } = string.Empty;
    public int GroupId { get; set; }
}

/// <summary>What the rules and the choices say about a title.</summary>
public class TitleScoreRecord
{
    [Key]
    public int TitleId { get; set; }
    /// <summary>The value of <see cref="AppConfig.MatchesChoices"/> it was calculated with. Out of date when lower than <see cref="TitleRecord.ChangedAt"/>.</summary>
    public long Choices { get; set; }

    public long? VerifiedBytes { get; set; }
    public bool IsSuggestedFavorite { get; set; }
    public bool IsDeletionPausedDueToStaleSync { get; set; }
    public bool IsDropped { get; set; }
    public bool ShouldUnmonitor { get; set; }
    public DeletionPriority DeletionLevel { get; set; }
    public int DeletionScore { get; set; }
    public HoldReason Hold { get; set; }
    public string DeletionRule { get; set; } = string.Empty;
    public string? TopDeletionReason { get; set; }
    public string? DeletionReasonsJson { get; set; }
    public RetentionPolicyType RetentionPolicy { get; set; }
    public DateOnly? RetentionKeepUntil { get; set; }
    public ChoiceOrigin ChosenBy { get; set; }
    public string RetentionSource { get; set; } = string.Empty;
}

/// <summary>A show to decide about before its next season comes. Calculated with the scores, for <see cref="MonitoringItem"/>.</summary>
public class NextSeasonRecord
{
    /// <summary>One of the titles of the show.</summary>
    [Key]
    public int TitleId { get; set; }
    /// <summary>Nobody finished the latest season, so the next one is not worth downloading. Otherwise someone did, and it won't download.</summary>
    public bool Stop { get; set; }
    public int? SonarrSeriesId { get; set; }

    // SeasonInterest, when there is any.
    public int? Season { get; set; }
    public int Completed { get; set; }
    public int Total { get; set; }
    public string? User { get; set; }
    public DateTime? LastWatched { get; set; }

    public string? RequestedBy { get; set; }
    public long SeasonSize { get; set; }
}
