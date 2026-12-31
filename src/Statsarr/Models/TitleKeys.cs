using Statsarr.Data;

namespace Statsarr.Models;

/// <summary>What a title is called in every app and in the choices someone made, whatever its files are named.</summary>
public static class TitleKeys
{
    public static IEnumerable<string> Of(TitleInfo entry)
    {
        var series = entry.SonarrSeries ?? entry.SonarrEpisode?.Series;
        if (series?.TvdbId > 0) yield return $"tvdb:{series.TvdbId}";
        if (entry.PlexShowTvdbId > 0) yield return $"tvdb:{entry.PlexShowTvdbId}";
        if (!string.IsNullOrWhiteSpace(entry.PlexEpisode?.ShowPlexKey))
            yield return $"plex-show:{entry.PlexEpisode.ShowPlexKey}";
        if (entry.RadarrMovie?.TmdbId > 0) yield return $"tmdb:{entry.RadarrMovie.TmdbId}";
        if (entry.PlexMovie?.TmdbId > 0) yield return $"tmdb:{entry.PlexMovie.TmdbId}";
        if (!string.IsNullOrWhiteSpace(entry.PlexMovie?.PlexKey))
            yield return $"plex-movie:{entry.PlexMovie.PlexKey}";
        if (series?.SonarrSeriesId > 0) yield return $"sonarr:{series.SonarrInstanceId}:{series.SonarrSeriesId}";
        if (entry.RadarrMovie is { RadarrMovieId: > 0 } movie && movie.TmdbId <= 0) yield return $"radarr:{movie.RadarrInstanceId}:{movie.RadarrMovieId}";
        if (series == null && entry.RadarrMovie == null && entry.PlexMovie == null && entry.PlexEpisode == null
            && !string.IsNullOrWhiteSpace(entry.Torrent?.Hash))
            yield return $"torrent:{entry.Torrent.Hash.ToLowerInvariant()}";
        yield return $"file:{entry.FileName.ToLowerInvariant()}";
    }

    public static string[] Identities(MatchedMediaEntry entry)
    {
        var keys = Of(entry).Distinct().ToArray();
        return keys.Length == 1 ? keys : keys[..^1];
    }

    public static bool IsShowKey(string key) => key.StartsWith("tvdb:") || key.StartsWith("plex-show:") || key.StartsWith("sonarr:");

    public static bool IsMovieKey(string key) => key.StartsWith("tmdb:") || key.StartsWith("plex-movie:") || key.StartsWith("radarr:");

    // One file of a movie that has several.
    private static string VersionKey(string key, string fileName) => $"item:{key}:file:{fileName.ToLowerInvariant()}";

    // Show keys cover every season, so one season or episode needs a key of its own.
    public static string ItemKey(string key, int? season, string fileName) => !IsShowKey(key) ? $"item:{key}"
        : season.HasValue ? $"item:{key}:s{season}"
        : $"item:file:{fileName.ToLowerInvariant()}";

    public static IEnumerable<string> ItemKeys(MatchedMediaEntry entry) => Identities(entry)
        .SelectMany(k => IsMovieKey(k) ? [ItemKey(k, null, entry.FileName), VersionKey(k, entry.FileName)]
            : new[] { ItemKey(k, entry.IsSeasonGroup ? entry.SeasonNumber : null, entry.FileName) }).Distinct();

    public static IEnumerable<string> PolicyKeys(RetentionPolicyRecord p) =>
        (p.Aliases ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Prepend(p.StableKey);

    public static bool IsAmbiguous(MatchedMediaEntry e) =>
        e.MatchConfidence == MatchConfidence.Heuristic ||
        (e.RadarrMovie?.TmdbId > 0 && e.PlexMovie?.TmdbId > 0 && e.RadarrMovie.TmdbId != e.PlexMovie.TmdbId) ||
        (e.SonarrSeries?.TvdbId > 0 && e.PlexShowTvdbId > 0 && e.SonarrSeries.TvdbId != e.PlexShowTvdbId) ||
        e.GroupedEntries.Any(IsAmbiguous);

    /// <summary>The key of the choice made for this row alone, or for all of its show.</summary>
    public static string ItemKey(TitleSummary row) => row.IsWholeShow ? row.StableKey
        : row.IsVersion && IsMovieKey(row.StableKey) ? VersionKey(row.StableKey, row.FileName) : ItemKey(row.StableKey, row.IsSeasonGroup ? row.SeasonNumber : null, row.FileName);

    // The prefix keeps this choice apart from the ones about deleting the show.
    public const string SkipPrefix = "next:";

    public static string SkipKey(SonarrSeriesRecord series) => SkipKey(ShowKey(series));

    public static string ShowKey(SonarrSeriesRecord series) => series.TvdbId > 0 ? $"tvdb:{series.TvdbId}" : $"sonarr:{series.SonarrInstanceId}:{series.SonarrSeriesId}";

    public static string MovieKey(RadarrMovieRecord movie) => movie.TmdbId > 0 ? $"tmdb:{movie.TmdbId}" : $"radarr:{movie.RadarrInstanceId}:{movie.RadarrMovieId}";

    public static string SkipKey(string stableKey) => SkipPrefix + stableKey;

    /// <summary>The shows that are left out of the advice on next seasons on a day, by <see cref="SkipKey(SonarrSeriesRecord)"/>.</summary>
    public static Dictionary<string, RetentionPolicyRecord> SkippedShows(IEnumerable<RetentionPolicyRecord> policies, DateOnly today) => policies
        .Where(p => p.StableKey.StartsWith(SkipPrefix) && (p.KeepUntilDate == null || p.KeepUntilDate >= today))
        .ToDictionary(p => p.StableKey);
}
