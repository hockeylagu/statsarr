using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>A file that Radarr or Sonarr replaced with a better or repaired one.</summary>
/// <param name="Item">The movie or episode, the same in each instance.</param>
/// <param name="OldFile">The name of the file that went.</param>
/// <param name="Quality">Of the file that is there now. Null when its name doesn't say, and for an episode.</param>
public record Replacement(string Title, string? Key, string Item, bool IsMovie, string OldFile, string? Quality, DateTime Date)
{
    /// <summary>Newest first.</summary>
    public static async Task<List<Replacement>> LoadAsync(AppDbContext db, DateTime since)
    {
        var movies = await db.RadarrHistoryRecords.Where(h => h.Date >= since && h.DeleteReason == ArrHistory.Upgrade && h.RadarrMovieRecord != null)
            .Select(h => new { h.SourcePath, h.Date, h.RadarrMovieRecord!.Id, h.RadarrMovieRecord.Title, h.RadarrMovieRecord.Year, h.RadarrMovieRecord.TmdbId, h.RadarrMovieRecord.FilePath }).ToListAsync();
        var episodes = await db.SonarrHistoryRecords.Where(h => h.Date >= since && h.DeleteReason == ArrHistory.Upgrade && h.EpisodeRecord != null)
            .Select(h => new { h.SourcePath, h.Date, h.EpisodeRecord!.Series!.Id, h.EpisodeRecord.Series.Title, h.EpisodeRecord.Series.TvdbId, h.EpisodeRecord.SeasonNumber, h.EpisodeRecord.EpisodeNumber }).ToListAsync();
        if (movies.Count + episodes.Count == 0) return [];
        var names = await MovieNames.LoadAsync(db);
        return movies.Select(m =>
            {
                var key = m.TmdbId > 0 ? $"tmdb:{m.TmdbId}" : null;
                return new Replacement(names.Of(m.Title, m.Year), key, key ?? $"movie:{m.Id}", true, TitlePath.NameOf(m.SourcePath), m.FilePath == null ? null : MediaQuality.InFile(m.FilePath), m.Date);
            })
            .Concat(episodes.Select(e =>
            {
                var key = e.TvdbId > 0 ? $"tvdb:{e.TvdbId}" : null;
                return new Replacement(e.Title, key, $"{key ?? $"show:{e.Id}"}:{e.SeasonNumber}:{e.EpisodeNumber}", false, TitlePath.NameOf(e.SourcePath), null, e.Date);
            }))
            .OrderByDescending(r => r.Date).ToList();
    }

    /// <summary>Such as "2 movies · 5 episodes". One that was replaced more than once counts once.</summary>
    public static string Summary(IReadOnlyCollection<Replacement> replaced)
    {
        var items = replaced.DistinctBy(r => r.Item).ToList();
        return FormattingHelper.MoviesAndEpisodes(items.Count(r => r.IsMovie), items.Count(r => !r.IsMovie));
    }
}

/// <summary>One line for all the files of a title that were replaced.</summary>
/// <param name="What">Such as "4K · 3 times" or "5 episodes".</param>
public record ReplacedTitle(string Title, string? Key, string What, DateTime Latest)
{
    public static List<ReplacedTitle> From(IEnumerable<Replacement> replaced) => replaced.GroupBy(r => (r.Key, r.Title, r.IsMovie))
        .Select(g => new ReplacedTitle(g.Key.Title, g.Key.Key, g.Key.IsMovie
            ? string.Join(" · ", new[] { string.Join(", ", g.Select(r => r.Quality).OfType<string>().Distinct()), g.Count() > 1 ? $"{g.Count()} times" : "" }.Where(t => t != ""))
            : FormattingHelper.Count(g.DistinctBy(r => r.Item).Count(), "episode"), g.Max(r => r.Date)))
        .OrderByDescending(t => t.Latest).ToList();
}
