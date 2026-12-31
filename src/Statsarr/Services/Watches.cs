using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>What people watched of one title. Both what keeps it and its points look at this.</summary>
/// <param name="History">All plays of it.</param>
/// <param name="Finished">Those to the end.</param>
/// <param name="Started">Those that stopped partway, but far enough to count.</param>
/// <param name="Repeats">How often someone watched the same movie or episode again.</param>
public sealed record Watches(List<TautulliHistoryRecord> History, List<TautulliHistoryRecord> Finished, List<TautulliHistoryRecord> Started,
    (int TotalRepeatCount, bool MultipleViewersRepeated, bool IsSeasonalFavorite) Repeats)
{
    public static Watches Of(MatchedMediaEntry entry, DeletionRuleOptions options)
    {
        var history = entry.TautulliHistory.Count == 0 && (entry.IsSeasonGroup || entry.IsTorrentGroup) && entry.GroupedEntries.Count > 0
            ? entry.GroupedEntries.SelectMany(e => e.TautulliHistory).ToList()
            : entry.TautulliHistory;
        var finished = history.Where(h => h.IsFinished).ToList();
        return new(history, finished, history.Where(h => IsInProgress(h, options)).ToList(), AnalyzeReplayValue(finished, options));
    }

    public bool IsFavorite => Repeats.IsSeasonalFavorite || Repeats.MultipleViewersRepeated;

    public static bool IsInProgress(TautulliHistoryRecord play, DeletionRuleOptions options) => play.PercentComplete >= options.InProgressMinPercent && !play.IsFinished;

    /// <summary>Only what Plex has can be watched, so without it no plays say nothing.</summary>
    public static bool AreKnown(MatchedMediaEntry entry) => entry.PlexMovie != null || entry.PlexEpisode != null || entry.IsSeasonGroup && entry.GroupedEntries.Any(c => c.PlexEpisode != null);

    public static IEnumerable<IGrouping<string, TautulliHistoryRecord>> Viewers(MatchedMediaEntry season, DeletionRuleOptions options) =>
        season.GroupedEntries.SelectMany(e => e.TautulliHistory)
            .Where(h => !string.IsNullOrWhiteSpace(h.User) && (h.IsFinished || IsInProgress(h, options)))
            .GroupBy(h => h.User, StringComparer.OrdinalIgnoreCase);

    public static bool HaveAllViewersFinishedSeason(MatchedMediaEntry seasonEntry, DeletionRuleOptions options)
    {
        var keys = EpisodeKeys(seasonEntry);
        var viewers = Viewers(seasonEntry, options).ToList();
        return keys.Count >= Math.Max(2, seasonEntry.EpisodeCount) && viewers.Count > 0 &&
            viewers.All(g => keys.IsSubsetOf(g.Where(h => h.IsFinished).Select(h => h.PlexKey)));
    }

    public static bool CompletedTitle(MatchedMediaEntry entry, List<TautulliHistoryRecord> watches,
        string? user = null, DateTime since = default)
    {
        var eligible = watches.Where(w => w.WatchedAt >= since &&
            (user == null || string.Equals(user, w.User, StringComparison.OrdinalIgnoreCase)));
        if (!entry.IsSeasonGroup) return eligible.Any();
        var keys = EpisodeKeys(entry);
        return keys.Count >= Math.Max(1, entry.EpisodeCount) &&
            eligible.Where(w => !string.IsNullOrWhiteSpace(w.User)).GroupBy(w => w.User, StringComparer.OrdinalIgnoreCase)
                .Any(g => keys.IsSubsetOf(g.Select(w => w.PlexKey)));
    }

    public static HashSet<string> EpisodeKeys(MatchedMediaEntry entry) => entry.GroupedEntries
        .SelectMany(e => e.AdditionalPlexEpisodes.Select(ep => ep.PlexKey).Append(e.PlexEpisode?.PlexKey ?? ""))
        .Where(k => k.Length > 0).ToHashSet();

    private static (int TotalRepeatCount, bool MultipleViewersRepeated, bool IsSeasonalFavorite) AnalyzeReplayValue(List<TautulliHistoryRecord> completedWatches, DeletionRuleOptions options)
    {
        if (completedWatches.Count < 2)
            return (0, false, false);

        int totalRepeats = 0;
        var repeatingUsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var minGap = TimeSpan.FromHours(options.MinRepeatGapHours);

        // Group by (User, PlexKey) so watching 10 different episodes does NOT count as replaying!
        var byUserAndItem = completedWatches
            .Where(h => !string.IsNullOrWhiteSpace(h.User) && !string.IsNullOrWhiteSpace(h.PlexKey))
            .GroupBy(h => (User: h.User.ToLowerInvariant(), Key: h.PlexKey));

        foreach (var group in byUserAndItem)
        {
            var ordered = group.OrderBy(h => h.WatchedAt).ToList();
            DateTime lastCounted = ordered[0].WatchedAt;
            for (int i = 1; i < ordered.Count; i++)
            {
                if (ordered[i].WatchedAt - lastCounted >= minGap)
                {
                    totalRepeats++;
                    repeatingUsers.Add(group.Key.User);
                    lastCounted = ordered[i].WatchedAt;
                }
            }
        }

        // Seasonal viewing: completed in the same calendar month across >= 2 distinct years
        bool isSeasonal = completedWatches
            .Where(h => h.WatchedAt > DateTime.MinValue)
            .GroupBy(h => h.WatchedAt.Month)
            .Any(g => g.Select(h => h.WatchedAt.Year).Distinct().Count() >= 2);

        return (totalRepeats, repeatingUsers.Count >= 2, isSeasonal);
    }
}
