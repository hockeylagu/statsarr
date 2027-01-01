using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>How much speaks for deleting a title that nothing keeps.</summary>
public static class DeletionPoints
{
    /// <summary>Titles that score less are not suggested.</summary>
    public const int LowestScore = 20;

    /// <summary>Size only gives a push: whether anyone still wants the title counts for more.</summary>
    public static int SpacePoints(long bytes) => (bytes / (1024.0 * 1024 * 1024)) switch { >= 50 => 15, >= 25 => 10, >= 12 => 5, _ => 0 };

    private static readonly (double Days, double Score)[] UnwatchedCurve =
    {
        (0, 0), (90, 10), (180, 25), (365, 40), (730, 55), (1095, 60)
    };

    // That it was watched in the last six months is no reason to delete it.
    private static readonly (double Days, double Score)[] CompletedCurve =
    {
        (0, 0), (180, 0), (365, 30), (730, 45), (1095, 55)
    };

    public static DeletionPriority LevelOf(int score) => score switch
    {
        < LowestScore => DeletionPriority.None,
        < 40 => DeletionPriority.Low,
        < 60 => DeletionPriority.Normal,
        < 80 => DeletionPriority.Important,
        _ => DeletionPriority.Critical
    };

    /// <summary>It only seeds, the library has the title in another file, and nothing else uses its space or asks to keep it.</summary>
    public static bool IsSecondCopy(MatchedMediaEntry entry, RuleFacts facts, DeletionRuleOptions options) =>
        entry.Status == MatchStatus.QbitOnly && entry.IsSeeding && entry.IsInLibrary && facts.ScanCurrent && entry.Frees > 0
        && entry.AllTorrents.All(t => options.KeepLabelOf(t) == null);

    /// <summary>Each reason with its points. Needs the space it frees in the title.</summary>
    public static List<DeletionReason> Of(MatchedMediaEntry entry, Watches watches, RuleFacts facts, DeletionRuleOptions options)
    {
        var (historySource, completedWatches, inProgressWatches, replayStats) = watches;
        var now = facts.Now;
        // A few episodes tried long ago, and nothing since: the show counts as unwatched.
        string? abandoned = null;
        if (entry.IsSeasonGroup && completedWatches.Count + inProgressWatches.Count > 0)
        {
            var plays = completedWatches.Concat(inProgressWatches).ToList();
            int tried = plays.Select(h => h.PlexKey).Distinct().Count(), episodes = Watches.EpisodeKeys(entry).Count;
            double idleDays = (now - plays.Max(h => h.WatchedAt)).TotalDays;
            if (tried * 100 < episodes * options.AbandonedMaxPercent && idleDays > options.AbandonedAfterDays)
            {
                // Counted like in the list, where an episode that was only started is not watched.
                var watched = completedWatches.Select(h => h.PlexKey).Distinct().Count();
                abandoned = $"{watched} of {episodes} episodes watched{(tried > watched ? $", {tried - watched} started" : "")}, last played {FormattingHelper.FormatDays(idleDays)} ago";
            }
        }

        if (abandoned != null)
        {
            completedWatches = [];
            inProgressWatches = [];
        }
        // Tried and never picked up again is not the same as watched to the end.
        DateTime? dropped = abandoned == null && entry.IsDropped && historySource.Count > 0 ? historySource.Max(h => h.WatchedAt) : null;
        var droppedPartway = dropped != null && completedWatches.Count > 0;
        if (droppedPartway)
        {
            completedWatches = [];
            inProgressWatches = [];
        }
        var reasons = new List<DeletionReason>();

        // 2A. Structural orphans (reviewed separately from Plex inactivity)
        if (entry.Status == MatchStatus.QbitOnly)
        {
            // Verified space means the scan found every hardlink, and all of them belong to this stopped download:
            // nothing else uses the files. Without that proof it is only likely. One that still seeds has a use,
            // and one that is not in the library can be the only copy, so neither is recommended.
            // A second copy that only seeds still scores like a leftover: it is not suggested, but it comes before what people can watch.
            var stopped = entry.Torrent?.IsActive == true ? ", tracker error" : "";
            var (points, reason) = IsSecondCopy(entry, facts, options) ? (100, "Only seeds, another copy is in your library")
                : entry.IsSeeding ? (45, "Not in Plex, Radarr or Sonarr")
                : !entry.IsInLibrary ? (45, "Stopped seeding, not found in your library")
                : entry.HasVerifiedSavings ? (100, "Leftover download" + stopped)
                : (60, "Stopped seeding, not in Plex, Radarr or Sonarr");
            reasons.Add(new DeletionReason("ORPHAN_QBIT", reason, points));
        }
        else if (entry.Status == MatchStatus.RadarrAndQbit || entry.Status == MatchStatus.SonarrAndQbit)
        {
            reasons.Add(new DeletionReason("ORPHAN_ARR_QBIT", "Download missing from Plex library", 25));
        }

        // 2B. Smooth age / inactivity curve (ONLY when Plex identity is present!)
        if (Watches.AreKnown(entry))
        {
            if (completedWatches.Count == 0)
            {
                if (entry.AddedDate.HasValue && entry.AddedDate.Value > DateTime.MinValue)
                {
                    var unwatchedSince = entry.AddedDate.Value > facts.HistoryStart ? entry.AddedDate.Value : facts.HistoryStart;
                    var lastPartial = inProgressWatches.Select(h => h.WatchedAt).DefaultIfEmpty(DateTime.MinValue).Max();
                    if (lastPartial > unwatchedSince) unwatchedSince = lastPartial;
                    if (droppedPartway && dropped > unwatchedSince) unwatchedSince = dropped.Value;
                    double daysUnwatched = Math.Max(0, (now - unwatchedSince).TotalDays);
                    int agePoints = (int)Math.Round(InterpolateCurve(daysUnwatched, UnwatchedCurve));
                    if (agePoints > 0)
                    {
                        reasons.Add(new DeletionReason("AGE_UNWATCHED", abandoned ?? (dropped != null && inProgressWatches.Count == 0
                            ? $"Tried, then dropped {FormattingHelper.FormatDays((now - dropped.Value).TotalDays)} ago"
                            : inProgressWatches.Count > 0
                            ? $"Started but not finished, last played {FormattingHelper.FormatDays((now - lastPartial).TotalDays)} ago"
                            : entry.AddedDate.Value < facts.HistoryStart
                            // Nobody can say if it was watched before that.
                            ? $"Not watched in {FormattingHelper.FormatDays(daysUnwatched)}, added before that"
                            : $"Never watched, added {FormattingHelper.FormatDays(daysUnwatched)} ago"), agePoints));
                    }
                }
            }
            else
            {
                var lastWatched = completedWatches.Max(h => h.WatchedAt);
                double daysSinceWatch = Math.Max(0, (now - lastWatched).TotalDays);
                int agePoints = (int)Math.Round(InterpolateCurve(daysSinceWatch, CompletedCurve));
                if (agePoints > 0)
                {
                    reasons.Add(new DeletionReason("AGE_INACTIVE", $"Last completed {FormattingHelper.FormatDays(daysSinceWatch)} ago", agePoints));
                }
            }
        }

        // 2C. Viewer breadth & replay value deductions (combined cap = -40)
        if (completedWatches.Count > 0)
        {
            int uniqueViewers = completedWatches
                .Where(h => !string.IsNullOrWhiteSpace(h.User))
                .Select(h => h.User)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();

            int viewerCredit = uniqueViewers switch
            {
                >= 10 => 30,
                >= 5 => 20,
                >= 3 => 12,
                2 => 5,
                _ => 0
            };

            int replayCredit = 0;
            string replayLabel = string.Empty;
            if (replayStats.MultipleViewersRepeated)
            {
                replayCredit = 40;
                replayLabel = "Rewatched by multiple viewers";
            }
            else if (replayStats.TotalRepeatCount >= 2)
            {
                replayCredit = 30;
                replayLabel = $"Rewatched {replayStats.TotalRepeatCount} times";
            }
            else if (replayStats.TotalRepeatCount == 1)
            {
                replayCredit = 15;
                replayLabel = "Rewatched once";
            }

            int totalPopularityCredit = Math.Min(40, viewerCredit + replayCredit);
            if (totalPopularityCredit > 0)
            {
                if (viewerCredit > 0 && replayCredit > 0)
                {
                    reasons.Add(new DeletionReason("VIEWERS_AND_REPLAY", $"{uniqueViewers} viewers & {replayLabel.ToLowerInvariant()} (capped)", -totalPopularityCredit));
                }
                else if (replayCredit > 0)
                {
                    reasons.Add(new DeletionReason("REPLAY_VALUE", replayLabel, -totalPopularityCredit));
                }
                else
                {
                    reasons.Add(new DeletionReason("VIEWER_BREADTH", $"Watched by {uniqueViewers} unique viewers", -totalPopularityCredit));
                }
            }
        }

        // 2D. Monitoring adjustment (+10 unmonitored, -10 monitored)
        bool hasArr = entry.RadarrMovie != null || entry.SonarrSeries != null || entry.SonarrEpisode != null;
        if (hasArr)
        {
            var arr = entry.RadarrMovie != null ? "Radarr" : "Sonarr";
            if (entry.IsMonitored)
            {
                reasons.Add(new DeletionReason("MONITORED", entry.MayDownloadAgain ? "Monitored, may download again" : $"Monitored in {arr}", -10));
            }
            else
            {
                reasons.Add(new DeletionReason("UNMONITORED", $"Not monitored in {arr}", 10));
            }
        }

        // 2E. Request adjustment (apply at most one)
        if (entry.SeerRequest != null)
        {
            var request = entry.SeerRequest;
            var user = facts.TautulliNames.GetValueOrDefault(request.RequestedByUsername);
            if (string.IsNullOrWhiteSpace(user)) user = string.IsNullOrWhiteSpace(request.PlexUsername) ? request.RequestedByUsername : request.PlexUsername;
            var since = request.FulfilledAt ?? request.CreatedAt;
            bool requesterCompleted = !string.IsNullOrWhiteSpace(user) && Watches.CompletedTitle(entry, completedWatches, user, since);
            if (requesterCompleted)
            {
                reasons.Add(new DeletionReason("REQUESTER_COMPLETED", $"Requester ({entry.SeerRequest.RequestedByUsername}) completed", 5));
            }
            else if (completedWatches.Count == 0 &&
                     entry.SeerRequest.CreatedAt > DateTime.MinValue &&
                     entry.SeerRequest.CreatedAt < now.AddDays(-options.RequestGraceDays))
            {
                var started = historySource.Any(h => string.Equals(h.User, user, StringComparison.OrdinalIgnoreCase));
                reasons.Add(new DeletionReason("REQUEST_UNWATCHED", $"Requested by {entry.SeerRequest.RequestedByUsername} and {(started ? "not finished" : "unwatched")}", 10));
            }
        }

        // 2F. Season completion / incomplete season adjustment (apply at most one)
        if (entry.IsSeasonGroup && entry.GroupedEntries.Count > 1)
        {
            if (Watches.HaveAllViewersFinishedSeason(entry, options))
            {
                reasons.Add(new DeletionReason("SEASON_FINISHED", "All viewers finished season", 10));
            }
        }
        else if (entry.IncompleteSeason)
        {
            reasons.Add(new DeletionReason("SEASON_INCOMPLETE", "Part of incomplete season", -10));
        }

        // 2G. Disposable policy bonus (+10 after completion)
        if (entry.RetentionPolicy == RetentionPolicyType.Disposable && Watches.CompletedTitle(entry, completedWatches))
        {
            reasons.Add(new DeletionReason("DISPOSABLE", "Marked Disposable & completed", 10));
        }

        // 2H. Space bonus (only when something else speaks for deletion, and the scan confirmed the space)
        if (reasons.Sum(r => r.ScoreDelta) is > 0 and < 100 && entry.HasVerifiedSavings && SpacePoints(entry.VerifiedBytes!.Value) is > 0 and var spacePoints)
        {
            reasons.Add(new DeletionReason("SIZE", $"Frees {FormattingHelper.FormatSize(entry.VerifiedBytes.Value)}", spacePoints));
        }

        return reasons;
    }

    private static double InterpolateCurve(double days, (double Days, double Score)[] curve)
    {
        if (days <= curve[0].Days) return curve[0].Score;
        if (days >= curve[^1].Days) return curve[^1].Score;

        for (int i = 0; i < curve.Length - 1; i++)
        {
            var (d0, s0) = curve[i];
            var (d1, s1) = curve[i + 1];
            if (days >= d0 && days <= d1)
            {
                double t = (days - d0) / (d1 - d0);
                return s0 + t * (s1 - s0);
            }
        }

        return curve[^1].Score;
    }
}
