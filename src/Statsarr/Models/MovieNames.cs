using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Statsarr.Data;

namespace Statsarr.Models;

/// <summary>Says which movies need their year. Like Sonarr does for shows, only a name that another movie or a show has too gets one.</summary>
public sealed partial class MovieNames
{
    private readonly HashSet<string> _shared;

    public MovieNames(IEnumerable<(string Title, int? Year)> movies, IEnumerable<string> shows)
    {
        var known = shows.Select(TitleSearch.Plain).ToHashSet();
        _shared = movies.Where(m => m.Year > 0).Select(m => (Name: TitleSearch.Plain(m.Title), m.Year)).Distinct().GroupBy(m => m.Name)
            .Where(g => g.Count() > 1 || known.Contains(g.Key)).Select(g => g.Key).ToHashSet();
    }

    public static async Task<MovieNames> LoadAsync(AppDbContext db, CancellationToken ct = default)
    {
        var radarr = await db.RadarrMovieRecords.Select(m => new { m.Title, m.Year, m.TmdbId }).ToListAsync(ct);
        var plex = await db.PlexMovieRecords.Select(m => new { m.Title, m.Year, m.TmdbId }).ToListAsync(ct);
        var shows = await db.SonarrSeriesRecords.Select(s => s.Title).Concat(db.PlexShowRecords.Select(s => s.Title)).ToListAsync(ct);
        var downloads = await db.Titles.Where(m => m.Status == MatchStatus.QbitOnly).Select(m => m.FileName).ToListAsync(ct);
        // Plex and Radarr can give the same movie another year.
        var known = radarr.Select(m => m.TmdbId).ToHashSet();
        return new(radarr.Select(m => (m.Title, (int?)m.Year))
            .Concat(plex.Where(m => m.TmdbId is not { } id || !known.Contains(id)).Select(m => (m.Title, m.Year)))
            .Concat(downloads.Select(ReleaseName.Read).Where(d => d.Title != null && d.Year != null).Select(d => (d.Title!, d.Year))), shows);
    }

    public bool AreShared(string title) => _shared.Contains(TitleSearch.Plain(title));

    public string Of(string title, int? year) => AreShared(title) ? MatchedMediaEntry.MovieTitle(title, year) : title;

    /// <summary>The same for a name that has its year already: "Uncharted (2022) · 4K" becomes "Uncharted · 4K".</summary>
    public string Shorten(string title) => AreShared(YearAtEnd().Split(title)[0]) ? title : WithoutYear(title);

    /// <summary>Tells each title, and the files in it, whether it shows its year.</summary>
    public void Apply(IEnumerable<MatchedMediaEntry> entries)
    {
        foreach (var entry in entries)
        {
            Apply(entry);
            Apply(entry.GroupedEntries);
        }
    }

    public void Apply(TitleInfo title) => title.ShowsYear = Shorten(title.FullTitle) == title.FullTitle;

    public static string WithoutYear(string title) => YearAtEnd().Replace(title, "", 1);

    [GeneratedRegex(@"(?<=\S) \((?:19|20)\d\d\)(?= · |$)")]
    private static partial Regex YearAtEnd();
}
