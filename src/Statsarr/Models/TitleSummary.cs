using Statsarr.Data;

namespace Statsarr.Models;

/// <summary>A title with its score and without its files, for the dashboard. Also says which title a choice is about.</summary>
public class TitleSummary
{
    public int Id { get; set; }
    public string FileName { get; set; } = string.Empty;
    public MatchStatus Status { get; set; }
    public MatchConfidence MatchConfidence { get; set; }
    public bool IsSeasonGroup { get; set; }
    public bool IsTorrentGroup { get; set; }
    public bool IncompleteSeason { get; set; }
    public bool IsManualMatch { get; set; }
    public int? SeasonNumber { get; set; }
    public int EpisodeCount { get; set; }
    public long TotalSize { get; set; }
    public int? PlexShowTvdbId { get; set; }
    public bool IsSeeding { get; set; }
    public bool IsDownloaded { get; set; }
    public string StableKey { get; set; } = string.Empty;

    public long? VerifiedBytes { get; set; }
    public bool IsPolicyProtected => RetentionPolicy is RetentionPolicyType.KeepForever or RetentionPolicyType.HighReplayValue or RetentionPolicyType.KeepUntilDate;
    public bool IsSuggestedFavorite { get; set; }
    public bool IsDeletionPausedDueToStaleSync { get; set; }
    public bool IsDropped { get; set; }
    public bool ShouldUnmonitor { get; set; }
    public DeletionPriority DeletionLevel { get; set; }
    public int DeletionScore { get; set; }
    public HoldReason Hold { get; set; }
    public string DeletionRule { get; set; } = string.Empty;
    public string? TopDeletionReason { get; set; }
    public RetentionPolicyType RetentionPolicy { get; set; }
    public DateOnly? RetentionKeepUntil { get; set; }
    public string RetentionSource { get; set; } = string.Empty;

    /// <summary>The name to show, the same as <see cref="MatchedMediaEntry.Title"/>.</summary>
    public string Title { get => field ?? (IsSeasonGroup ? FileName : ReleaseName.TitleOf(FileName)); set; }
    /// <summary>Stands for every season of the show, not for a stored title.</summary>
    public bool IsWholeShow { get; set; }
    /// <summary>The movie has other files too, so a choice made here is for this file only.</summary>
    public bool IsVersion { get; set; }

    public static TitleSummary Of(MatchedMediaEntry e) => new()
    {
        FileName = e.FileName, Title = e.Title, Status = e.Status, MatchConfidence = e.MatchConfidence, IsSeasonGroup = e.IsSeasonGroup,
        IsTorrentGroup = e.IsTorrentGroup, IncompleteSeason = e.IncompleteSeason, IsManualMatch = e.IsManualMatch, SeasonNumber = e.SeasonNumber,
        EpisodeCount = e.EpisodeCount, TotalSize = e.TotalSize, VerifiedBytes = e.VerifiedBytes, PlexShowTvdbId = e.PlexShowTvdbId, IsSeeding = e.IsSeeding,
        IsDownloaded = e.IsDownloaded, IsSuggestedFavorite = e.IsSuggestedFavorite, IsDeletionPausedDueToStaleSync = e.IsDeletionPausedDueToStaleSync,
        IsDropped = e.IsDropped, ShouldUnmonitor = e.ShouldUnmonitor, DeletionLevel = e.DeletionLevel, DeletionScore = e.DeletionScore,
        Hold = e.Hold, DeletionRule = e.DeletionRule, TopDeletionReason = e.TopDeletionReason, RetentionPolicy = e.RetentionPolicy, RetentionKeepUntil = e.RetentionKeepUntil,
        RetentionSource = e.RetentionSource, StableKey = Services.RetentionPolicyService.Keys(e).First()
    };
}
