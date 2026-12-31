using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public static class DashboardFilter
{
    public static bool Includes(TitleInfo m, string? filter) =>
        Includes(m.Status, m.IsDownloaded, m.DeletionScore, m.IsPolicyProtected, m.IsSuggestedFavorite, m.IsDeletionPausedDueToStaleSync, m.RetentionPolicy == RetentionPolicyType.Delete, m.ShouldUnmonitor, m.DeletionLevel, m.Hold, filter);

    public static bool Includes(TitleSummary m, string? filter) =>
        Includes(m.Status, m.IsDownloaded, m.DeletionScore, m.IsPolicyProtected, m.IsSuggestedFavorite, m.IsDeletionPausedDueToStaleSync, m.RetentionPolicy == RetentionPolicyType.Delete, m.ShouldUnmonitor, m.DeletionLevel, m.Hold, filter);

    /// <summary>The list with every title of one status, such as "plex-only".</summary>
    public static string ListOf(MatchStatus status) => status switch
    {
        MatchStatus.AllThreeRadarr => "plex-radarr-qbit",
        MatchStatus.AllThreeSonarr => "plex-sonarr-qbit",
        MatchStatus.PlexAndRadarr => "plex-radarr",
        MatchStatus.PlexAndSonarr => "plex-sonarr",
        MatchStatus.PlexAndQbit => "missing-arr",
        MatchStatus.RadarrAndQbit => "radarr-qbit",
        MatchStatus.SonarrAndQbit => "sonarr-qbit",
        MatchStatus.PlexOnly => "plex-only",
        MatchStatus.RadarrOnly => "radarr-only",
        MatchStatus.SonarrOnly => "sonarr-only",
        MatchStatus.QbitOnly => "torrent-only",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    private static bool Includes(MatchStatus status, bool isDownloaded, int deletionScore, bool isPolicyProtected, bool isSuggestedFavorite, bool isDeletionPaused, bool isMarked, bool shouldUnmonitor, DeletionPriority level, HoldReason hold, string? filter) => filter switch
    {
        "matched" => status is MatchStatus.AllThreeRadarr or MatchStatus.AllThreeSonarr,
        "missing-plex" => status is MatchStatus.RadarrAndQbit or MatchStatus.SonarrAndQbit,
        "downloads" => status is MatchStatus.RadarrAndQbit or MatchStatus.SonarrAndQbit && isDownloaded,
        "missing-arr" => status == MatchStatus.PlexAndQbit,
        "missing-torrent" => status is MatchStatus.PlexAndRadarr or MatchStatus.PlexAndSonarr,
        "plex-only" => status == MatchStatus.PlexOnly,
        "unmanaged" => status is MatchStatus.PlexAndQbit or MatchStatus.PlexOnly,
        // Without a file it is only wanted or not released yet, which is for Radarr and Sonarr to follow.
        "arr-only" => status is (MatchStatus.RadarrOnly or MatchStatus.SonarrOnly) && isDownloaded,
        "torrent-only" => status == MatchStatus.QbitOnly,
        "plex-radarr-qbit" => status == MatchStatus.AllThreeRadarr,
        "plex-sonarr-qbit" => status == MatchStatus.AllThreeSonarr,
        "plex-radarr" => status == MatchStatus.PlexAndRadarr,
        "plex-sonarr" => status == MatchStatus.PlexAndSonarr,
        "radarr-qbit" => status == MatchStatus.RadarrAndQbit,
        "sonarr-qbit" => status == MatchStatus.SonarrAndQbit,
        "radarr-only" => status == MatchStatus.RadarrOnly,
        "sonarr-only" => status == MatchStatus.SonarrOnly,
        "recommended" => deletionScore >= 60 && !isMarked,
        "weaker" => level != DeletionPriority.None && deletionScore < 60 && !isMarked,
        "marked" => isMarked,
        "unmonitor" => shouldUnmonitor,
        "seeding" => hold == HoldReason.Seeding,
        "protected" => isPolicyProtected,
        "favorites" => isSuggestedFavorite && !isPolicyProtected && !isDeletionPaused,
        _ => true
    };
}
