using Statsarr.Data;

namespace Statsarr.Models;

/// <summary>Opens the qBittorrent page on the torrents of one title, over all instances. A name search would miss some and find others.</summary>
public static class TorrentSelection
{
    // The start of a hash is enough to tell torrents apart, and keeps the address short for a show with many of them.
    private const int Length = 12;

    public static string Href(string title, IEnumerable<TorrentRecord> torrents) =>
        $"qbit?title={Uri.EscapeDataString(title)}&torrents={string.Join(",", torrents.Select(t => Short(t.Hash)).Distinct())}";

    /// <summary>The hashes in the address, or null when it names none.</summary>
    public static HashSet<string>? Parse(string? torrents) =>
        string.IsNullOrWhiteSpace(torrents) ? null : torrents.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool Includes(HashSet<string>? selection, TorrentRecord torrent) => selection == null || selection.Contains(Short(torrent.Hash));

    private static string Short(string hash) => hash.Length > Length ? hash[..Length] : hash;
}
