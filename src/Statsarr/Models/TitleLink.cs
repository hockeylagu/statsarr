using Statsarr.Data;

namespace Statsarr.Models;

/// <summary>Opens one of Statsarr's own pages on a single title. It goes by id: a name would also find other titles, and Plex can use another language.</summary>
public static class TitleLink
{
    /// <summary>The title in Cleanup, with its row open. That is where to decide on it.</summary>
    /// <param name="key">What <see cref="Services.RetentionPolicyService.Keys"/> gives, when one is known. Otherwise the title has to be the same.</param>
    public static string Cleanup(string title, string? key = null) => $"matching?q={Uri.EscapeDataString(title)}&open={Uri.EscapeDataString(key ?? title)}";

    /// <summary>The rows that a link to Cleanup is about, or none when they are not there any more.</summary>
    public static List<MatchedMediaEntry> Opened(IReadOnlyCollection<MatchedMediaEntry> rows, Func<MatchedMediaEntry, List<MatchedMediaEntry>> partsOf, string? open, string? title)
    {
        if (string.IsNullOrEmpty(open)) return [];
        bool Same(string? a, string? b) => !string.IsNullOrEmpty(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        var found = rows.Where(r => partsOf(r).Append(r).Any(p => Services.RetentionPolicyService.Keys(p).Contains(open))).ToList();
        // A movie and a download left over from it can have the same key.
        if (found.Where(r => partsOf(r).Any(p => Same(p.FileName, title))).ToList() is { Count: > 0 } exact) return exact;
        return found.Count > 0 ? found : rows.Where(r => Same(r.Title, title) || Same(r.RadarrMovie?.Title ?? r.PlexMovie?.Title, title)
            || Same((r.SonarrSeries ?? r.SonarrEpisode?.Series)?.Title, title)).ToList();
    }

    public static string? Radarr(RadarrMovieRecord? movie) => movie == null ? null : Href("radarr", movie.Title, [movie.TmdbId.ToString()]);

    public static string? Sonarr(SonarrSeriesRecord? series) => series == null ? null : Href("sonarr", series.Title, [series.TvdbId.ToString()]);

    /// <summary>The movie or show of these rows. A movie can be in Plex more than once.</summary>
    public static string? Plex(string title, IEnumerable<MatchedMediaEntry> rows) => Href("media", title,
        rows.SelectMany(r => r.GroupedEntries.Append(r)).Select(r => r.PlexMovie?.PlexKey ?? r.PlexEpisode?.ShowPlexKey).OfType<string>());

    /// <summary>The ids in the address, or null when it names none.</summary>
    public static HashSet<string>? Parse(string? only) =>
        string.IsNullOrWhiteSpace(only) ? null : only.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();

    private static string? Href(string page, string title, IEnumerable<string> ids) => string.Join(",", ids.Where(id => id.Length > 0).Distinct()) is { Length: > 0 } only
        ? $"{page}?title={Uri.EscapeDataString(title)}&only={Uri.EscapeDataString(only)}" : null;
}
