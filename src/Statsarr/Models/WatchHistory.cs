using Statsarr.Data;

namespace Statsarr.Models;

/// <summary>One play of a movie or an episode.</summary>
/// <param name="Episode">Null for a movie.</param>
/// <param name="Seconds">How long they played it. 0 when unknown.</param>
public sealed record WatchedPlay(int? Episode, string? Title, DateTime At, int Percent, int Seconds = 0)
{
    public bool IsFinished => Percent >= WatchProgress.CompletedPercent;
}

/// <summary>What one person played of a season, or of a movie.</summary>
/// <param name="Season">Null for a movie.</param>
/// <param name="Completed">Episodes they finished, each counted once.</param>
/// <param name="Plays">By episode, then the last play first.</param>
public sealed record WatchedSeason(int? Season, int Completed, int Total, IReadOnlyList<WatchedPlay> Plays)
{
    public DateTime First => Plays.Min(p => p.At);
    public DateTime Last => Plays.Max(p => p.At);
    /// <summary>How much of it, and when, such as "8 of 8 · Jan – Mar 2026".</summary>
    public string Summary => $"{Completed} of {Total} · {Helpers.FormattingHelper.FormatPeriod(First, Last)}";
    public string Name => Season is { } number ? number == 0 ? "Specials" : $"Season {number}" : "Movie";
}

public sealed record WatchedByPerson(ViewerProgress Viewer, IReadOnlyList<WatchedSeason> Seasons)
{
    /// <summary>How much of a show they watched, or how often a movie. Null when the only play says it.</summary>
    public string? Summary => Seasons is not [{ Season: null }] ? Viewer.Text
        : Viewer.Repeats > 1 ? $"{Viewer.Repeats} times" : null;
}

/// <summary>Every play of a movie or a whole show, by person and season. The last played comes first.</summary>
public static class WatchHistory
{
    /// <param name="rows">All rows of the title.</param>
    public static List<WatchedByPerson> For(IEnumerable<MatchedMediaEntry> rows)
    {
        var all = rows.SelectMany(e => e.GroupedEntries.Append(e)).ToList();
        var episodes = all.SelectMany(e => e.AdditionalPlexEpisodes.Append(e.PlexEpisode)).OfType<PlexEpisodeRecord>().DistinctBy(e => e.PlexKey).ToDictionary(e => e.PlexKey);
        var isShow = episodes.Count > 0;
        var totals = episodes.Values.GroupBy(e => e.SeasonNumber).ToDictionary(s => s.Key, s => s.Select(e => e.EpisodeNumber).Distinct().Count());
        var plays = all.SelectMany(e => e.TautulliHistory).Distinct().Where(h => !isShow || episodes.ContainsKey(h.PlexKey))
            .ToLookup(h => WatchProgress.NameOf(h.User), StringComparer.OrdinalIgnoreCase);

        return WatchProgress.For(all).Viewers.OrderByDescending(v => v.LastWatched).Select(viewer => new WatchedByPerson(viewer,
            plays[viewer.User].GroupBy(h => isShow ? episodes[h.PlexKey].SeasonNumber : (int?)null).Select(season =>
            {
                var played = season.Select(h => isShow ? new WatchedPlay(episodes[h.PlexKey].EpisodeNumber, episodes[h.PlexKey].Title, h.WatchedAt, h.PercentComplete, h.Duration)
                    : new WatchedPlay(null, null, h.WatchedAt, h.PercentComplete, h.Duration)).OrderBy(p => p.Episode).ThenByDescending(p => p.At).ToList();
                return new WatchedSeason(season.Key, played.Where(p => p.IsFinished).Select(p => p.Episode).Distinct().Count(), season.Key is { } number ? totals[number] : 1, played);
            }).OrderByDescending(s => s.Last).ToList())).ToList();
    }
}
