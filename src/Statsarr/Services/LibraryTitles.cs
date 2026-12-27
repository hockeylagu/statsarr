using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>
/// Tells whether a download is a title that Plex already has in another version, by any name Plex, Radarr or Sonarr
/// knows for it. When in doubt the answer is no.
/// </summary>
public sealed partial class LibraryTitles
{
    private readonly HashSet<(string Name, int Year)> _movies = [];
    private readonly HashSet<string> _movieNames = [];
    private readonly HashSet<(string Name, int Season)> _seasons = [];
    private readonly HashSet<(string Name, int Season, int Episode)> _episodes = [];

    public LibraryTitles(IEnumerable<MatchedMediaEntry> entries)
    {
        foreach (var entry in entries)
        {
            if (entry.PlexMovie is { } movie)
            {
                foreach (var name in Names(entry.RadarrMovie?.OtherTitles, movie.Title, entry.RadarrMovie?.Title))
                {
                    _movieNames.Add(name);
                    _movies.Add((name, movie.Year ?? 0));
                    if (entry.RadarrMovie != null) _movies.Add((name, entry.RadarrMovie.Year));
                }
            }

            var parts = entry.GroupedEntries.Count > 0 ? entry.GroupedEntries : [entry];
            var episodes = parts.SelectMany(p => p.AdditionalPlexEpisodes.Append(p.PlexEpisode)).OfType<PlexEpisodeRecord>().ToList();
            if (episodes.Count == 0) continue;
            var series = entry.SonarrSeries ?? entry.SonarrEpisode?.Series;
            var title = entry.IsSeasonGroup ? SeasonSuffix().Replace(entry.FileName, "") : null;
            foreach (var name in Names(series?.OtherTitles, series?.Title, title))
            {
                foreach (var episode in episodes)
                {
                    _seasons.Add((name, episode.SeasonNumber));
                    _episodes.Add((name, episode.SeasonNumber, episode.EpisodeNumber));
                }
            }
        }
    }

    public bool Has(MatchedMediaEntry download)
    {
        // Samples and extras do not count.
        var files = download.GroupedEntries.Count > 0 ? download.GroupedEntries : [download];
        var largest = files.Max(f => f.TotalSize);
        files = files.Where(f => f.TotalSize * 5 >= largest).ToList();

        string[] shared = [download.FileName, download.Torrent?.Name ?? ""];
        var seasons = shared.Concat(files.Select(f => f.FileName)).SelectMany(Seasons).ToHashSet();
        if (seasons.Count > 0)
        {
            var episodes = files.Select(f => MediaMatchingService.ExtractSeasonEpisodes(f.FileName)).Where(e => e.HasValue)
                .SelectMany(e => e!.Value.Episodes.Select(n => (e.Value.Season, Episode: n))).ToList();
            return shared.Concat(files.Select(f => f.FileName)).SelectMany(Titles).Distinct().Any(name =>
                seasons.All(s => _seasons.Contains((name, s))) && episodes.All(e => _episodes.Contains((name, e.Season, e.Episode))));
        }

        // A pack of movies needs each of them. The name of the download only describes a single one.
        return files.Count == 1 ? shared.Append(files[0].FileName).Any(HasMovie) : files.All(f => HasMovie(f.FileName));
    }

    private bool HasMovie(string name)
    {
        var years = Year().Matches(name).Select(m => int.Parse(m.Value)).ToList();
        return Titles(name).Any(t => years.Count == 0 ? _movieNames.Contains(t) : years.Any(y => _movies.Contains((t, y))));
    }

    /// <summary>The title comes first, up to a year, season, resolution or bracket. A title can hold a year itself, so each end is tried.</summary>
    private static IEnumerable<string> Titles(string name) => TitleEnd().Matches(name).Select(m => m.Index).Where(i => i > 0)
        .Select(i => name[..i]).Append(Path.GetFileNameWithoutExtension(name)).Select(Simplify).Where(t => t.Length > 0);

    private static IEnumerable<int> Seasons(string name) => Season().Matches(name).SelectMany(m =>
    {
        int first = int.Parse(m.Groups["from"].Value);
        int last = m.Groups["to"].Success ? int.Parse(m.Groups["to"].Value) : first;
        return Enumerable.Range(first, Math.Max(1, last - first + 1));
    });

    private static IEnumerable<string> Names(string? others, params string?[] titles) =>
        (others ?? "").Split('\n').Concat(titles).Select(t => Simplify(t ?? "")).Where(t => t.Length > 0).Distinct();

    /// <summary>Only letters and digits, without accents.</summary>
    internal static string Simplify(string title)
    {
        var text = new StringBuilder();
        foreach (var c in title.ToLowerInvariant().Replace("&", "and").Replace("œ", "oe").Replace("æ", "ae").Normalize(NormalizationForm.FormD))
            if (char.IsLetterOrDigit(c) || (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpacingCombiningMark)) text.Append(c);
        return text.ToString();
    }

    private const string YearPattern = @"(?<!\d)(?:19|20)\d\d(?![\dp])";
    private const string SeasonPattern = @"(?:(?<![a-z0-9])S|(?:Season|Saison)[\s._-]*)(?<from>\d{1,2})(?:-S?(?<to>\d{1,2}))?(?![\da-df-z])";

    [GeneratedRegex(YearPattern)]
    private static partial Regex Year();
    [GeneratedRegex(SeasonPattern, RegexOptions.IgnoreCase)]
    private static partial Regex Season();
    [GeneratedRegex(YearPattern + "|" + SeasonPattern + @"|(?<!\d)\d{3,4}p|[\[\(]", RegexOptions.IgnoreCase)]
    private static partial Regex TitleEnd();
    [GeneratedRegex(@" - Season \d+$")]
    private static partial Regex SeasonSuffix();
}
