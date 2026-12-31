using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>A torrent with its files, as qBittorrent says now or said at the last sync.</summary>
/// <param name="Files">Empty when that is not known.</param>
public sealed record TorrentContent(int InstanceId, string Hash, string SavePath, string ContentPath, IReadOnlyList<(string Name, long Size)> Files)
{
    public string Key { get; } = KeyOf(InstanceId, Hash);

    /// <summary>Two qBittorrents can have the same torrent.</summary>
    public static string KeyOf(int instanceId, string hash) => $"{instanceId} {hash.ToLowerInvariant()}";

    public static TorrentContent Of(int instanceId, QbitTorrentItem torrent) =>
        new(instanceId, torrent.Hash, torrent.SavePath, torrent.ContentPath, [.. (torrent.Files ?? []).Select(f => (f.Name, f.Size))]);
}

/// <summary>
/// Which torrents use the same files, as cross-seeds do. qBittorrent deletes all files of a torrent or none, also when another one seeds them.
/// The delete dialog and the deletion both ask this, so what the first shows is what the second does.
/// </summary>
public static class SharedFiles
{
    /// <summary>Whether the files of a torrent can go: every torrent that uses one of them goes too.</summary>
    public static bool CanGo(IEnumerable<string> sharing, IReadOnlySet<string> going) => sharing.All(going.Contains);

    /// <summary>What Statsarr stored of these torrents, and of every other that can use the same files.</summary>
    public static async Task<List<TorrentContent>> StoredAsync(AppDbContext db, IReadOnlyCollection<string> hashes, CancellationToken ct)
    {
        // The same file has the same size for each of them, or the same name when two releases use one path. The other thousands stay in the database.
        var own = await db.TorrentFileRecords.Where(f => hashes.Contains(f.TorrentHash)).Select(f => new { f.Name, f.Size }).ToListAsync(ct);
        var (sizes, names) = (own.Select(f => f.Size).Distinct().ToArray(), own.Select(f => f.Name).Distinct().ToArray());
        var files = (await db.TorrentFileRecords.Where(f => EF.Parameter(sizes).Contains(f.Size) || EF.Parameter(names).Contains(f.Name)).Select(f => new { f.TorrentRecordId, f.Name, f.Size }).ToListAsync(ct)).ToLookup(f => f.TorrentRecordId, f => (f.Name, f.Size));
        var ids = files.Select(f => f.Key).ToArray();
        return [.. (await db.TorrentRecords.Where(t => EF.Parameter(ids).Contains(t.Id) || !t.Files.Any()).Select(t => new { t.Id, t.QbittorrentInstanceId, t.Hash, t.SavePath, t.ContentPath }).ToListAsync(ct))
            .Select(t => new TorrentContent(t.QbittorrentInstanceId, t.Hash, t.SavePath, t.ContentPath, [.. files[t.Id]]))];
    }

    /// <summary>The keys of the other torrents that use, or may use, the files of these.</summary>
    /// <param name="all">Every torrent of every qBittorrent that can use them.</param>
    public static async Task<Dictionary<string, List<string>>> FindAsync(AppDbContext db, AppFolders folders, IReadOnlyCollection<TorrentContent> torrents, IReadOnlyCollection<TorrentContent> all, CancellationToken ct)
    {
        // The same file has the same name for each of them.
        var names = torrents.SelectMany(t => t.Files).Select(f => Last(f.Name)).ToHashSet();
        var files = all.SelectMany(t => t.Files.Where(f => names.Contains(Last(f.Name))).Select(f => (Torrent: t, File: f, Places: folders.Places(AppPath.Torrent(t.InstanceId, t.SavePath, f.Name)).ToList()))).ToList();
        var places = files.SelectMany(f => f.Places).Distinct().ToArray();
        var scanned = (await db.FileRecords.Where(f => f.LastScanned != FileRecord.Gone && EF.Parameter(places).Contains(f.FilePath)).Select(f => f.FilePath).ToListAsync(ct)).ToHashSet();

        var known = files.Select(f => (f.Torrent, Name: (Last(f.File.Name), f.File.Size), InApp: (f.Torrent.InstanceId, PathOf(f.Torrent, f.File.Name)), OnDisk: f.Places.Where(scanned.Contains).ToList())).ToList();
        var inApp = known.ToLookup(f => f.InApp, f => f.Torrent);
        // Each qBittorrent can have the same folder under another name, or another folder under the same name.
        var onDisk = known.SelectMany(f => f.OnDisk.Select(path => (path, f.Torrent))).ToLookup(f => f.path, f => f.Torrent, StringComparer.OrdinalIgnoreCase);
        var byName = known.ToLookup(f => f.Name);
        var own = known.ToLookup(f => f.Torrent);
        var withoutFiles = all.Where(t => t.Files.Count == 0).ToList();

        return torrents.ToDictionary(t => t.Key, t =>
        {
            // Within one qBittorrent its own paths say enough.
            bool IsElsewhere(TorrentContent other) => other.InstanceId != t.InstanceId;
            // When the scan does not have one of the two, a file with the same name and size may be the same.
            var sharing = own[t].SelectMany(f => inApp[f.InApp].Concat(f.OnDisk.SelectMany(path => onDisk[path]).Where(IsElsewhere))
                .Concat(byName[f.Name].Where(o => IsElsewhere(o.Torrent) && (f.OnDisk.Count == 0 || o.OnDisk.Count == 0)).Select(o => o.Torrent)));
            // Without the lists of files, anything in the same place counts.
            var unlisted = (t.Files.Count == 0 ? all : withoutFiles).Where(o => IsElsewhere(o)
                ? Last(o.ContentPath) is var last && (last == "" || last == Last(t.ContentPath)) : Overlap(Clean(o.ContentPath), Clean(t.ContentPath)));
            return sharing.Concat(unlisted).Select(o => o.Key).Where(key => key != t.Key).Distinct().ToList();
        });
    }

    private static string PathOf(TorrentContent torrent, string name) => $"{Clean(torrent.SavePath)}/{Clean(name)}".ToLowerInvariant();

    private static bool Overlap(string a, string b) =>
        a == "" || b == "" || $"{a}/".StartsWith($"{b}/", StringComparison.OrdinalIgnoreCase) || $"{b}/".StartsWith($"{a}/", StringComparison.OrdinalIgnoreCase);

    private static string Clean(string path) => path.Replace('\\', '/').TrimEnd('/');

    private static string Last(string path) => path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault("").ToLowerInvariant();
}
