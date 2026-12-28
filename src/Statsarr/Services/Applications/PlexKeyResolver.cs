using Microsoft.EntityFrameworkCore;
using Statsarr.Data;

namespace Statsarr.Services;

/// <summary>
/// Plex gives a title a new id when it is removed and added again, while Tautulli keeps the old id on earlier plays.
/// This finds the current id by movie title and year, or by show title, season and episode. Radarr knows the names of a
/// movie in other languages, for when the one in Plex was changed since.
/// </summary>
internal sealed class PlexKeyResolver
{
    private readonly HashSet<string> _known = [];
    private readonly Dictionary<(string, int), string?> _movies = [];
    private readonly Dictionary<(string, int), string?> _otherMovieNames = [];
    private readonly Dictionary<(string, int, int), string?> _episodes = [];

    public static async Task<PlexKeyResolver> LoadAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var resolver = new PlexKeyResolver();
        var plexIds = new Dictionary<int, string?>();
        foreach (var m in await db.PlexMovieRecords.Select(m => new { m.PlexKey, m.Title, m.Year, m.TmdbId }).ToListAsync(cancellationToken))
        {
            resolver._known.Add(m.PlexKey);
            if (m.Year is { } year) AddUnique(resolver._movies, (Normalize(m.Title), year), m.PlexKey);
            if (m.TmdbId is > 0 and var tmdbId) AddUnique(plexIds, tmdbId, m.PlexKey);
        }
        foreach (var m in await db.RadarrMovieRecords.Select(m => new { m.Title, m.OtherTitles, m.Year, m.TmdbId }).ToListAsync(cancellationToken))
            if (plexIds.GetValueOrDefault(m.TmdbId) is { } plexKey)
                foreach (var name in $"{m.Title}\n{m.OtherTitles}".Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    AddUnique(resolver._otherMovieNames, (Normalize(name), m.Year), plexKey);

        var shows = (await db.PlexShowRecords.Select(s => new { s.PlexKey, s.Title }).ToListAsync(cancellationToken))
            .GroupBy(s => s.PlexKey).ToDictionary(g => g.Key, g => g.First().Title);
        foreach (var e in await db.PlexEpisodeRecords
                     .Select(e => new { e.PlexKey, e.ShowPlexKey, e.SeasonNumber, e.EpisodeNumber }).ToListAsync(cancellationToken))
        {
            resolver._known.Add(e.PlexKey);
            if (shows.TryGetValue(e.ShowPlexKey, out var show))
                AddUnique(resolver._episodes, (Normalize(show), e.SeasonNumber, e.EpisodeNumber), e.PlexKey);
        }
        return resolver;
    }

    public string Resolve(TautulliHistoryRecord play)
    {
        if (_known.Contains(play.PlexKey)) return play.PlexKey;

        string? current = null;
        if (play.MediaType == "movie" && play.Year is { } year)
        {
            var name = (Normalize(play.Title), year);
            if (!_movies.TryGetValue(name, out current)) _otherMovieNames.TryGetValue(name, out current);
        }
        else if (play.MediaType == "episode" && play.SeasonNumber is { } season && play.EpisodeNumber is { } episode)
            _episodes.TryGetValue((Normalize(play.Title), season, episode), out current);
        return current ?? play.PlexKey;
    }

    // Two titles with the same name can't be told apart, so neither is used.
    private static void AddUnique<TKey>(Dictionary<TKey, string?> map, TKey name, string key) where TKey : notnull
    {
        if (!map.TryAdd(name, key) && map[name] != key) map[name] = null;
    }

    private static string Normalize(string? title) => (title ?? string.Empty).Trim().ToLowerInvariant();
}
