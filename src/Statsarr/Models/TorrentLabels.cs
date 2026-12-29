using Statsarr.Data;

namespace Statsarr.Models;

/// <summary>Short names for the torrents of one title, for a menu: only what tells them apart.</summary>
public static class TorrentLabels
{
    /// <summary>"S02E04" for the episodes of a season, "4K" and "1080p" for versions, and the category for cross-seeds of one release.</summary>
    public static List<(TorrentRecord Torrent, string Label)> Of(IEnumerable<TorrentRecord> torrents)
    {
        var all = torrents.Select(t => (Torrent: t, Parts: new[] { ReleaseName.PartOf(t.Name), Quality(t.Name), ReleaseName.GroupOf(t.Name) }))
            .OrderBy(t => ReleaseName.Read(t.Torrent.Name).Season).ThenBy(t => ReleaseName.Read(t.Torrent.Name).Episode)
            .ThenBy(t => t.Torrent.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Torrent.Category).ToList();
        // Each part is only added when it tells more of them apart than the parts before it.
        var telling = new List<int>();
        foreach (var part in Enumerable.Range(0, 3))
            if (Different([.. telling, part]) > Different(telling)) telling.Add(part);
        return all.Select(t =>
        {
            var label = string.Join(" · ", telling.Select(i => t.Parts[i]).Where(p => p != null));
            if (label.Length == 0) label = telling.Count == 0 ? t.Torrent.Category : t.Parts[0] ?? t.Parts[1] ?? "";
            return (t.Torrent, label.Length > 0 ? label : t.Torrent.Name);
        }).ToList();

        int Different(List<int> parts) => all.Select(t => string.Join('|', parts.Select(i => t.Parts[i])).ToUpperInvariant()).Distinct().Count();
    }

    private static string? Quality(string name) => MediaQuality.OfFile(name) is var quality && quality != name ? quality : null;
}
