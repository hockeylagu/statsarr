using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>Adds who watched a title and who asked for it.</summary>
public static class TitleActivity
{
    public static void Add(List<MatchedMediaEntry> titles, TitleSources sources)
    {
        var tautulliByPlexKey = sources.Plays
            .GroupBy(t => t.PlexKey)
            .ToDictionary(g => g.Key, g => g.ToList());
        var seerRequests = sources.Requests
            .Where(r => r.Status != 3).OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.ExternalId);
        var requestsByTmdbId = seerRequests
            .Where(r => r.TmdbId.HasValue && r.MediaType == "movie")
            .GroupBy(r => r.TmdbId!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        var requestsByTvdbId = seerRequests
            .Where(r => r.TvdbId.HasValue && r.MediaType == "tv")
            .GroupBy(r => r.TvdbId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());
        var showIds = sources.PlexShows.GroupBy(show => show.PlexKey).ToDictionary(g => g.Key, g => g.First().TvdbId);

        foreach (var entry in titles)
        {
            if (entry.GroupedEntries.Count > 0)
            {
                foreach (var child in entry.GroupedEntries)
                {
                    child.TautulliHistory = PlaysOf(child, tautulliByPlexKey);
                }
            }

            if (entry.IsSeasonGroup && entry.GroupedEntries.Count > 0)
            {
                entry.TautulliHistory = entry.GroupedEntries
                    .SelectMany(e => e.TautulliHistory)
                    .ToList();
            }
            else
            {
                entry.TautulliHistory = PlaysOf(entry, tautulliByPlexKey);
            }

            if (entry.PlexEpisode != null)
                entry.PlexShowTvdbId = showIds.GetValueOrDefault(entry.PlexEpisode.ShowPlexKey);
            // Match Seer Request (prefer Radarr/Sonarr IDs, fallback to Plex external IDs)
            int? movieTmdbId = entry.RadarrMovie?.TmdbId ?? entry.PlexMovie?.TmdbId;
            if (movieTmdbId.HasValue && movieTmdbId > 0 && requestsByTmdbId.TryGetValue(movieTmdbId.Value, out var movieRequest))
            {
                entry.SeerRequest = movieRequest;
            }
            else if ((entry.SonarrSeries?.TvdbId ?? entry.PlexShowTvdbId) is int tvdb && requestsByTvdbId.TryGetValue(tvdb, out var tvRequest))
            {
                var season = entry.SeasonNumber ?? entry.PlexEpisode?.SeasonNumber ?? entry.SonarrEpisode?.SeasonNumber;
                entry.SeerRequest = tvRequest.FirstOrDefault(r => !season.HasValue || string.IsNullOrEmpty(r.RequestedSeasons)
                    || r.RequestedSeasons.Split(',').Contains(season.Value.ToString()));
            }
        }
    }

    private static List<TautulliHistoryRecord> PlaysOf(
        MatchedMediaEntry entry,
        Dictionary<string, List<TautulliHistoryRecord>> tautulliByPlexKey)
    {
        string? primaryKey = entry.PlexMovie?.PlexKey ?? entry.PlexEpisode?.PlexKey;
        if (entry.AdditionalPlexEpisodes.Count == 0)
        {
            return primaryKey != null && tautulliByPlexKey.TryGetValue(primaryKey, out var singleHistory)
                ? singleHistory
                : new List<TautulliHistoryRecord>();
        }

        var combined = new List<TautulliHistoryRecord>();
        var seenRowIds = new HashSet<long>();

        void AddForKey(string? key)
        {
            if (key == null || !tautulliByPlexKey.TryGetValue(key, out var list)) return;
            foreach (var h in list)
            {
                long dedupKey = h.TautulliRowId != 0 ? h.TautulliRowId : h.Id;
                if (dedupKey == 0 || seenRowIds.Add(dedupKey))
                {
                    combined.Add(h);
                }
            }
        }

        AddForKey(primaryKey);
        foreach (var extra in entry.AdditionalPlexEpisodes)
        {
            AddForKey(extra.PlexKey);
        }

        return combined;
    }
}
