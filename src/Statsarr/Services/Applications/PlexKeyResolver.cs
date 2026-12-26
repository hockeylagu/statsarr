using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>
/// Plex gives a title a new id when it is removed and added again, while Tautulli keeps the old id on earlier plays.
/// This finds the current id by movie title and year, or by show title, season and episode.
/// </summary>
internal sealed class PlexKeyResolver
{
    private readonly HashSet<string> _known = [];
    private readonly Dictionary<(string, int), string?> _movies = [];
    private readonly Dictionary<(string, int, int), string?> _episodes = [];

    public static async Task<PlexKeyResolver> LoadAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var resolver = new PlexKeyResolver();
        foreach (var m in await db.PlexMovieRecords.Select(m => new { m.PlexKey, m.Title, m.Year }).ToListAsync(cancellationToken))
        {
            resolver._known.Add(m.PlexKey);
            if (m.Year is { } year) AddUnique(resolver._movies, (Normalize(m.Title), year), m.PlexKey);
        }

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

    public string Resolve(TautulliHistoryEntry entry)
    {
        var key = entry.RatingKey.GetValueOrDefault().ToString();
        if (_known.Contains(key)) return key;

        string? current = null;
        if (entry.MediaType == "movie" && entry.Year is { } year)
            _movies.TryGetValue((Normalize(entry.Title), year), out current);
        else if (entry.MediaType == "episode" && entry.ParentMediaIndex is { } season && entry.MediaIndex is { } episode)
            _episodes.TryGetValue((Normalize(entry.GrandparentTitle), season, episode), out current);
        return current ?? key;
    }

    // Two titles with the same name can't be told apart, so neither is used.
    private static void AddUnique<TKey>(Dictionary<TKey, string?> map, TKey name, string key) where TKey : notnull
    {
        if (!map.TryAdd(name, key) && map[name] != key) map[name] = null;
    }

    private static string Normalize(string? title) => (title ?? string.Empty).Trim().ToLowerInvariant();
}
