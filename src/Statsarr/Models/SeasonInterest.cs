using Statsarr.Data;

namespace Statsarr.Models;

/// <summary>
/// Whether people keep up with a show, which tells if its next season is worth downloading: someone finished the latest season.
/// </summary>
/// <param name="Season">The latest season that people had time to start.</param>
/// <param name="Completed">Its episodes watched by whoever watched the most of them.</param>
/// <param name="LastWatched">The last play of any season, by anyone.</param>
public sealed record SeasonInterest(int Season, int Completed, int Total, string? User, DateTime? LastWatched)
{
    /// <summary>A season does not count before its last episode is this old, and a play this recent means that someone still watches.</summary>
    public const int RecentDays = 30;

    /// <summary>How many of the episodes make a finished season.</summary>
    private const int FinishedPercent = 80;

    public bool IsFinished => Completed * 100 >= Total * FinishedPercent;

    public bool IsWatchedNow(DateTime now) => LastWatched > now.AddDays(-RecentDays);

    /// <summary>Null when Plex has no season of it that is old enough, and nobody finished a newer one.</summary>
    public static SeasonInterest? For(IEnumerable<MatchedMediaEntry> parts, DateTime now)
    {
        var all = parts.SelectMany(e => e.GroupedEntries.Append(e)).ToList();
        var episodes = all.SelectMany(e => e.AdditionalPlexEpisodes.Append(e.PlexEpisode)).OfType<PlexEpisodeRecord>()
            .Where(e => e.SeasonNumber > 0).DistinctBy(e => e.PlexKey).ToDictionary(e => e.PlexKey);
        var plays = all.SelectMany(e => e.TautulliHistory).Where(h => episodes.ContainsKey(h.PlexKey)).ToList();
        DateTime? lastWatched = plays.Count > 0 ? plays.Max(h => h.WatchedAt) : null;

        foreach (var season in episodes.Values.GroupBy(e => e.SeasonNumber).OrderByDescending(s => s.Key))
        {
            var best = plays.Where(h => h.IsFinished && episodes[h.PlexKey].SeasonNumber == season.Key)
                .GroupBy(h => string.IsNullOrWhiteSpace(h.User) ? "Unknown" : h.User, StringComparer.OrdinalIgnoreCase)
                .Select(p => (User: p.First().Viewer, Count: p.Select(h => episodes[h.PlexKey].EpisodeNumber).Distinct().Count()))
                .OrderByDescending(p => p.Count).FirstOrDefault();
            var interest = new SeasonInterest(season.Key, best.Count, season.Select(e => e.EpisodeNumber).Distinct().Count(), best.User, lastWatched);
            if (interest.IsFinished || season.Max(e => e.AddedAt) < now.AddDays(-RecentDays)) return interest;
        }
        return null;
    }
}
