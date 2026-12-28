using Statsarr.Data;

namespace Statsarr.Models;

/// <summary>Opens one of Statsarr's own pages on a single title. It goes by id: a name would also find other titles, and Plex can use another language.</summary>
public static class TitleLink
{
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
