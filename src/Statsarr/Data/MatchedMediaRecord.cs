using System.ComponentModel.DataAnnotations;
using Statsarr.Models;

namespace Statsarr.Data;

/// <summary>
/// Materialized cross-service match row persisted in SQLite.
/// Top-level rows have ParentId == null and hold flat summary columns for fast Dashboard queries;
/// nullable foreign-key and JSON columns allow full MatchedMediaEntry hydration for the Matching page.
/// </summary>
public class MatchedMediaRecord
{
    [Key]
    public int Id { get; set; }

    public int? ParentId { get; set; }
    public int SortOrder { get; set; }

    [Required]
    public string FileName { get; set; } = string.Empty;

    public MatchStatus Status { get; set; }
    public MatchConfidence MatchConfidence { get; set; }
    public bool IsSeasonGroup { get; set; }
    public bool IsTorrentGroup { get; set; }
    public bool IncompleteSeason { get; set; }
    public bool IsManualMatch { get; set; }
    public int? SeasonNumber { get; set; }
    public int EpisodeCount { get; set; }

    // Flat summary columns (read directly by Dashboard without entity hydration)
    public long TotalSize { get; set; }
    public long? VerifiedBytes { get; set; }
    public int? PlexShowTvdbId { get; set; }
    public bool IsSeeding { get; set; }
    public bool IsDownloaded { get; set; }
    public bool IsPolicyProtected { get; set; }
    public bool IsSuggestedFavorite { get; set; }
    public bool IsDeletionPausedDueToStaleSync { get; set; }
    public bool IsDropped { get; set; }
    public bool ShouldUnmonitor { get; set; }
    public DeletionPriority DeletionLevel { get; set; }
    public int DeletionScore { get; set; }
    public string DeletionRule { get; set; } = string.Empty;
    public string? TopDeletionReason { get; set; }
    public RetentionPolicyType RetentionPolicy { get; set; }
    public DateOnly? RetentionKeepUntil { get; set; }
    public string RetentionSource { get; set; } = string.Empty;
    public string StableKey { get; set; } = string.Empty;

    /// <summary>The name to show, the same as <see cref="Models.MatchedMediaEntry.Title"/>.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public string Title { get => field ?? (IsSeasonGroup || SonarrSeriesId != null || SonarrEpisodeId != null || PlexEpisodeId != null || PlexMovieId != null || RadarrMovieId != null ? FileName : Models.ReleaseName.TitleOf(FileName)); set; }

    /// <summary>Stands for every season of the show, not for a stored row.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool IsWholeShow { get; set; }

    /// <summary>The movie has other files too, so a choice made here is for this file only.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool IsVersion { get; set; }

    // Hydration foreign keys & serialized detail lists (for Matching page)
    public int? PlexMovieId { get; set; }
    public int? PlexMovieFileId { get; set; }
    public int? RadarrMovieId { get; set; }
    public int? RadarrHistoryId { get; set; }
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
    public int? SeerRequestId { get; set; }
    public string? MatchReasonsJson { get; set; }
    public string? DeletionReasonsJson { get; set; }
}
