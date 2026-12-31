using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>
/// Finds which titles can change each other's score: the seasons of a show, the files of a movie, and titles in one torrent.
/// A choice then only needs the scores of one group again, and the rules only have to see that group.
/// </summary>
public static class TitleGroups
{
    /// <returns>The number of the group of each title, in the same order.</returns>
    public static int[] Find(IReadOnlyList<MatchedMediaEntry> entries)
    {
        // Each title starts as its own group, and joins that of the first one with the same key.
        var group = Enumerable.Range(0, entries.Count).ToArray();
        int RootOf(int i)
        {
            while (group[i] != i) i = group[i] = group[group[i]];
            return i;
        }
        var first = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < entries.Count; i++)
        {
            foreach (var key in RetentionPolicyService.Identities(entries[i]).Concat(Hashes(entries[i]).Select(h => $"torrent:{h}")))
                if (!first.TryAdd(key, i)) group[RootOf(i)] = RootOf(first[key]);
        }
        return [.. group.Select((_, i) => RootOf(i) + 1)];
    }

    /// <summary>Every key by which a choice can be about this title.</summary>
    public static IEnumerable<string> KeysOf(MatchedMediaEntry entry) => RetentionPolicyService.Identities(entry)
        .Concat(RetentionPolicyService.ItemKeys(entry))
        .Concat(entry.GroupedEntries.Append(entry).Select(e => e.SonarrSeries ?? e.SonarrEpisode?.Series).OfType<Data.SonarrSeriesRecord>().Distinct()
            .Select(RetentionPolicyService.SkipKey));

    private static IEnumerable<string> Hashes(MatchedMediaEntry entry) => entry.LinkedTorrents.Append(entry.Torrent).OfType<Data.TorrentRecord>()
        .Select(t => t.Hash).Where(h => !string.IsNullOrWhiteSpace(h)).Concat(entry.GroupedEntries.SelectMany(Hashes));
}
