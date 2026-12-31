using Statsarr.Helpers;
using Statsarr.Data;

namespace Statsarr.Models;

public enum WatchState
{
    NotWatched,
    /// <summary>Only the first minutes or episodes: less than a quarter of a show and no whole season, or an unfinished movie.</summary>
    Started,
    Partly,
    Watched
}

/// <summary>How far one person got. <paramref name="StoppedAt"/> is the last episode they played, or null for a movie.</summary>
public sealed record ViewerProgress(string User, int Completed, int Total, string? StoppedAt, int Percent, DateTime LastWatched, bool FinishedASeason = false)
{
    public WatchState State => Completed >= Total ? WatchState.Watched
        : Total > 1 && (FinishedASeason || Completed * 4 >= Total) ? WatchState.Partly
        : WatchState.Started;

    public string Text => State == WatchState.Watched ? Total > 1 ? $"All {Total}" : "Watched"
        : Total > 1 ? $"{Completed} of {Total}" : $"Stopped at {Percent}%";

    /// <summary>Their name in Tautulli.</summary>
    public string Name { get; init; } = User;

    public DateTime FirstWatched { get; init; }

    /// <summary>How often they finished a movie, or how many episodes they finished more than once.</summary>
    public int Repeats { get; init; }

    /// <summary>How far they got, and what they watched again.</summary>
    public string TextWithRepeats => StoppedAt == null ? Repeats > 1 ? $"{Text} {Repeats} times" : Text
        : Repeats > 0 ? $"{Text} · {Repeats} rewatched" : Text;

    /// <summary>Where they are in a show they have not finished.</summary>
    public string? Position => StoppedAt == null || State == WatchState.Watched ? null
        : Percent >= WatchProgress.CompletedPercent ? $"up to {StoppedAt}" : $"stopped at {StoppedAt}, {Percent}%";
}

/// <summary>Who watched a movie, a season or a whole show, and how far they got.</summary>
public sealed class WatchProgress
{
    /// <summary>How much of a movie or an episode counts as watched.</summary>
    public const int CompletedPercent = 80;

    public int Total { get; private init; }
    /// <summary>The person who got the furthest comes first.</summary>
    public IReadOnlyList<ViewerProgress> Viewers { get; private init; } = [];
    public ViewerProgress? Best => Viewers.Count > 0 ? Viewers[0] : null;
    public WatchState State => Best?.State ?? WatchState.NotWatched;
    public DateTime? LastWatched => Viewers.Count > 0 ? Viewers.Max(v => v.LastWatched) : null;

    /// <summary>Whoever stopped a movie later than this saw enough of it to not only have tried it.</summary>
    private const int TriedPercent = 30;

    internal static string NameOf(string user) => string.IsNullOrWhiteSpace(user) ? "Unknown" : user;

    /// <summary>Someone tried it, nobody got far, and nobody came back to it.</summary>
    public bool IsDropped(DateTime now, int afterDays) => State == WatchState.Started && (Total > 1 || Viewers.All(v => v.Percent < TriedPercent)) && LastWatched < now.AddDays(-afterDays);

    public static WatchProgress For(params IEnumerable<MatchedMediaEntry> entries)
    {
        var all = entries.SelectMany(e => e.GroupedEntries.Append(e)).ToList();
        return For(EpisodesOf(all), all.SelectMany(e => e.TautulliHistory).Distinct());
    }

    public static IEnumerable<EpisodeKey> EpisodesOf(IEnumerable<MatchedMediaEntry> files) =>
        files.SelectMany(e => e.AdditionalPlexEpisodes.Append(e.PlexEpisode)).OfType<PlexEpisodeRecord>().Select(e => new EpisodeKey(e.PlexKey, e.SeasonNumber, e.EpisodeNumber));

    /// <param name="known">The episodes of a show, or none for a movie.</param>
    public static WatchProgress For(IEnumerable<EpisodeKey> known, IEnumerable<TautulliHistoryRecord> plays)
    {
        var episodes = new Dictionary<string, (int Season, int Episode)>();
        foreach (var episode in known) episodes[episode.PlexKey] = (episode.Season, episode.Episode);
        var isShow = episodes.Count > 0;
        var total = Math.Max(1, episodes.Values.Distinct().Count());

        var seasons = episodes.Values.Distinct().GroupBy(e => e.Season).Where(s => s.Key > 0 && s.Count() > 1).ToDictionary(s => s.Key, s => s.Count());

        var viewers = plays.Where(h => !isShow || episodes.ContainsKey(h.PlexKey))
            .GroupBy(h => NameOf(h.User), StringComparer.OrdinalIgnoreCase)
            .Select(theirs =>
            {
                // A movie can have several versions, each with its own key.
                var parts = theirs.GroupBy(h => isShow ? episodes[h.PlexKey] : default)
                    .Select(g => (Episode: g.Key, Percent: g.Max(h => h.PercentComplete))).OrderBy(p => p.Episode).ToList();
                var (at, percent) = parts[^1];
                return new ViewerProgress(theirs.Key, parts.Count(p => p.Percent >= CompletedPercent), total,
                    isShow ? FormattingHelper.Episode(at.Season, at.Episode) : null, percent, theirs.Max(h => h.WatchedAt),
                    parts.Where(p => p.Percent >= CompletedPercent).GroupBy(p => p.Episode.Season).Any(s => seasons.TryGetValue(s.Key, out var count) && s.Count() == count))
                {
                    Name = theirs.MaxBy(h => h.WatchedAt)!.Viewer,
                    FirstWatched = theirs.Min(h => h.WatchedAt),
                    Repeats = isShow ? theirs.Where(h => h.IsFinished).GroupBy(h => episodes[h.PlexKey]).Count(e => e.Count() > 1)
                        : theirs.Count(h => h.IsFinished)
                };
            })
            .OrderByDescending(v => v.Completed).ThenByDescending(v => v.LastWatched).ToList();
        return new() { Total = total, Viewers = viewers };
    }
}
