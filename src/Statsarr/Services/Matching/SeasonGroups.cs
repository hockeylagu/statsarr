using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>Makes one row of the episodes of a season, and of the files of a download that nothing uses.</summary>
public static class SeasonGroups
{
    public static List<MatchedMediaEntry> Group(List<MatchedMediaEntry> entries, TitleSources sources) => GroupTorrents(GroupSeasons(entries, sources));

    private static List<MatchedMediaEntry> GroupSeasons(List<MatchedMediaEntry> entries, TitleSources sources)
    {
        var result = entries.ToList();
        var grouped = new HashSet<MatchedMediaEntry>();
        GroupSonarrSeasons(entries, sources, result, grouped);
        GroupPlexSeasons(entries, sources, result, grouped);
        result.RemoveAll(grouped.Contains);
        return result;
    }

    private static void GroupSonarrSeasons(List<MatchedMediaEntry> entries, TitleSources sources, List<MatchedMediaEntry> result, HashSet<MatchedMediaEntry> grouped)
    {
        var sonarrGroups = entries
            .Where(e => e.SonarrEpisode != null && e.SonarrSeries != null)
            .GroupBy(e => (SeriesId: e.SonarrSeries!.Id, SeasonNumber: e.SonarrEpisode!.SeasonNumber))
            .ToList();

        var sonarrEpisodesBySeason = sources.Sonarr.AllEpisodes
            .GroupBy(e => (SeriesId: e.SonarrSeriesRecordId, SeasonNumber: e.SeasonNumber))
            .ToDictionary(g => g.Key, g => g.Count());

        foreach (var seasonEntries in sonarrGroups)
        {
            if (!sonarrEpisodesBySeason.TryGetValue(seasonEntries.Key, out int totalInSeason)) continue;

            // Episodes that are not out yet, or missing, are left to Sonarr once the season has files: the row says "9 of 20".
            var missing = seasonEntries.Where(e => e.Status == MatchStatus.SonarrOnly && !e.IsDownloaded).ToList();
            var group = missing.Count < seasonEntries.Count() ? seasonEntries.Except(missing).ToList() : missing;
            var hasMissing = group.Count < seasonEntries.Count();

            // Count distinct episode IDs across SonarrEpisode, SonarrEpisode2, and AdditionalSonarrEpisodes
            var episodesInGroup = group
                .SelectMany(e => e.AdditionalSonarrEpisodes
                    .Select(a => (int?)a.Id)
                    .Append(e.SonarrEpisode?.Id)
                    .Append(e.SonarrEpisode2?.Id))
                .Where(id => id.HasValue)
                .Distinct()
                .Count();

            var groupStatuses = group.Select(e => e.Status).Distinct().ToList();
            bool isAllSonarrOnly = groupStatuses.Count == 1 && groupStatuses[0] == MatchStatus.SonarrOnly;
            bool isAllMatched = groupStatuses.All(s => s == MatchStatus.AllThreeSonarr || s == MatchStatus.PlexAndSonarr);

            bool isComplete = episodesInGroup == totalInSeason;
            bool allMatched = totalInSeason > 1 &&
                              (isAllMatched ? isComplete || hasMissing || group.Count > 1 : isAllSonarrOnly && isComplete);

            if (allMatched)
            {
                var first = group.First();
                var groupList = group;
                var seasonEntry = new MatchedMediaEntry
                {
                    FileName = $"{first.SonarrSeries?.Title} - Season {seasonEntries.Key.SeasonNumber:D2}",
                    SonarrSeries = first.SonarrSeries,
                    Status = isAllSonarrOnly ? MatchStatus.SonarrOnly : (groupList.All(e => e.Status == MatchStatus.AllThreeSonarr) ? MatchStatus.AllThreeSonarr : MatchStatus.PlexAndSonarr),
                    IsSeasonGroup = true,
                    IncompleteSeason = !isComplete,
                    IsManualMatch = groupList.Any(e => e.IsManualMatch),
                    SeasonNumber = seasonEntries.Key.SeasonNumber,
                    EpisodeCount = totalInSeason,
                    PlexEpisode = first.PlexEpisode,
                    SonarrEpisode = first.SonarrEpisode,
                    SonarrHistory = first.SonarrHistory,
                    Torrent = first.Torrent,
                    GroupedEntries = groupList,
                    MatchConfidence = ConfidenceOf(groupList),
                    MatchReasons = groupList
                        .SelectMany(e => e.MatchReasons)
                        .GroupBy(r => (r.Link, r.Method))
                        .Select(g => g.First())
                        .ToList()
                };

                result.Add(seasonEntry);
                grouped.UnionWith(seasonEntries);
            }
            else
            {
                bool isMixed = groupStatuses.Count > 1 || hasMissing;
                if (totalInSeason > 1 && isMixed)
                {
                    foreach (var entry in group)
                    {
                        entry.IncompleteSeason = true;
                    }
                }
            }
        }
    }

    /// <summary>Those that Sonarr doesn't have.</summary>
    private static void GroupPlexSeasons(List<MatchedMediaEntry> entries, TitleSources sources, List<MatchedMediaEntry> result, HashSet<MatchedMediaEntry> grouped)
    {
        var plexGroups = entries
            .Where(e => e.PlexEpisode != null && !grouped.Contains(e))
            .GroupBy(e => (ShowPlexKey: e.PlexEpisode!.ShowPlexKey, SeasonNumber: e.PlexEpisode!.SeasonNumber))
            .ToList();

        var plexEpisodesBySeason = sources.PlexEpisodes
            .GroupBy(e => (ShowPlexKey: e.ShowPlexKey, SeasonNumber: e.SeasonNumber))
            .ToDictionary(g => g.Key, g => g.Count());

        var plexShowsByKey = sources.PlexShows.ToDictionary(s => s.PlexKey, s => s.Title);

        foreach (var group in plexGroups)
        {
            if (!plexEpisodesBySeason.TryGetValue(group.Key, out int totalInSeason)) continue;

            // Count distinct Plex episodes including multi-episode AdditionalPlexEpisodes
            var plexEpCount = group
                .SelectMany(e => e.AdditionalPlexEpisodes
                    .Select(a => a.PlexKey)
                    .Append(e.PlexEpisode?.PlexKey))
                .Where(k => !string.IsNullOrEmpty(k))
                .Distinct()
                .Count();

            bool allMatched = totalInSeason > 1 &&
                             (group.Count() == totalInSeason || plexEpCount == totalInSeason) &&
                             group.All(e => e.Status == MatchStatus.PlexOnly || e.Status == MatchStatus.PlexAndQbit);

            if (allMatched)
            {
                var first = group.First();
                var groupList = group.ToList();
                plexShowsByKey.TryGetValue(group.Key.ShowPlexKey, out var showTitle);

                var seasonEntry = new MatchedMediaEntry
                {
                    FileName = $"{(showTitle ?? "Unknown Show")} - Season {group.Key.SeasonNumber:D2}",
                    Status = groupList.All(e => e.Status == MatchStatus.PlexAndQbit) ? MatchStatus.PlexAndQbit : MatchStatus.PlexOnly,
                    IsSeasonGroup = true,
                    IsManualMatch = groupList.Any(e => e.IsManualMatch),
                    SeasonNumber = group.Key.SeasonNumber,
                    EpisodeCount = totalInSeason,
                    PlexEpisode = first.PlexEpisode,
                    Torrent = first.Torrent,
                    GroupedEntries = groupList,
                    MatchConfidence = ConfidenceOf(groupList),
                    MatchReasons = groupList
                        .SelectMany(e => e.MatchReasons)
                        .GroupBy(r => (r.Link, r.Method))
                        .Select(g => g.First())
                        .ToList()
                };

                result.Add(seasonEntry);
                grouped.UnionWith(groupList);
            }
        }
    }

    private static List<MatchedMediaEntry> GroupTorrents(List<MatchedMediaEntry> entries)
    {
        var qbitOnlyGroups = entries
            .Where(e => e.Status == MatchStatus.QbitOnly && e.Torrent != null)
            .GroupBy(e => e.Torrent!.Hash)
            .ToList();

        var result = entries.ToList();
        var toRemove = new HashSet<MatchedMediaEntry>();

        foreach (var group in qbitOnlyGroups)
        {
            if (group.Count() <= 1) continue;

            var first = group.First();
            var torrentEntry = new MatchedMediaEntry
            {
                FileName = first.Torrent!.Name,
                Torrent = first.Torrent,
                Status = MatchStatus.QbitOnly,
                IsTorrentGroup = true,
                GroupedEntries = group.ToList()
            };

            result.Add(torrentEntry);
            toRemove.UnionWith(group);
        }

        if (toRemove.Count > 0)
        {
            result.RemoveAll(toRemove.Contains);
        }

        return result;
    }

    internal static MatchConfidence ConfidenceOf(List<MatchedMediaEntry> children)
    {
        if (children.Any(c => c.IsManualMatch)) return MatchConfidence.Manual;
        var nonNone = children.Where(c => c.MatchConfidence != MatchConfidence.None).Select(c => c.MatchConfidence).ToList();
        if (nonNone.Count == 0) return MatchConfidence.None;
        return nonNone.Min();
    }
}
