using System.Runtime.InteropServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32.SafeHandles;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public record FileAllocation(string Identity, long Size, long Allocated, long Links);

/// <summary>
/// Works out how much space deleting a title with its own torrents would free, from the last file scan.
/// </summary>
public class AllocationVerifier(IDbContextFactory<AppDbContext> factory)
{
    public Task VerifyAsync(List<MatchedMediaEntry> entries, CancellationToken ct) => VerifyAsync(entries, [], ct);

    /// <summary>Verifies each entry on its own, and each show as if all of its seasons went together.</summary>
    public async Task VerifyAsync(List<MatchedMediaEntry> entries, List<MatchedMediaEntry> shows, CancellationToken ct)
    {
        shows = shows.Except(entries).ToList();
        foreach (var entry in entries.Concat(shows))
        {
            entry.VerifiedBytes = null;
            entry.IsMissingOnDisk = false;
        }

        var scannedTask = Task.Run(() => LoadScanAsync(ct), ct);

        var torrentFilesTask = Task.Run(async () =>
        {
            using var db = await factory.CreateDbContextAsync(ct);
            return await db.TorrentFileRecords.AsNoTracking()
                .Select(f => new { f.TorrentHash, f.Name, f.Size })
                .ToListAsync(ct);
        }, ct);

        await Task.WhenAll(scannedTask, torrentFilesTask);
        var (scanned, scannedAt) = await scannedTask;
        if (scanned.Count == 0) return;
        var torrentFiles = await torrentFilesTask;
        await Task.Run(() =>
        {
            var files = torrentFiles.ToLookup(f => f.TorrentHash, f => (f.Name, f.Size), StringComparer.OrdinalIgnoreCase);
            var index = new ScanIndex(scanned);
            Assign(entries, index, files, scannedAt);
            if (shows.Count == 0) return;
            // Everything else stays in, so a file or torrent shared with another title is still seen.
            var grouped = shows.SelectMany(s => s.GroupedEntries).ToHashSet();
            var others = entries.Where(e => !grouped.Contains(e) && !e.GroupedEntries.Any(grouped.Contains)).Select(e => e.CopyForScoring());
            Assign([.. shows, .. others], index, files, scannedAt);
        }, ct);
    }

    /// <summary>The files of the last scan. Empty without one.</summary>
    private async Task<(List<FileRecord> Files, DateTime ScannedAt)> LoadScanAsync(CancellationToken ct)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        return await LoadScanAsync(db, ct);
    }

    /// <summary>Every known path of the files of these rows, also as a download, and what Plex calls them. Not those that another row uses too.</summary>
    public static async Task<(List<string> Paths, List<string> InPlex)> PathsAsync(AppDbContext db, IEnumerable<MatchedMediaEntry> rows, IEnumerable<MatchedMediaEntry> others, CancellationToken ct)
    {
        var (scanned, _) = await LoadScanAsync(db, ct);
        if (scanned.Count == 0) return ([], []);
        var index = new ScanIndex(scanned);
        List<(MatchedMediaEntry Leaf, string Identity)> Locate(IEnumerable<MatchedMediaEntry> entries) =>
            entries.SelectMany(Leaves).Select(l => (l, LocateFile(l, index)?.Identity!)).Where(x => x.Item2 != null).ToList();
        var kept = Locate(others).Select(x => x.Identity).ToHashSet();
        var own = Locate(rows).Where(x => !kept.Contains(x.Identity)).ToList();
        return (own.Select(x => x.Identity).Distinct().SelectMany(index.Paths).Select(f => f.FilePath).Order().ToList(),
            own.Select(x => x.Leaf.PlexFile?.FilePath ?? x.Leaf.PlexEpisodeFile?.FilePath).OfType<string>().Distinct().Order().ToList());
    }

    private static async Task<(List<FileRecord> Files, DateTime ScannedAt)> LoadScanAsync(AppDbContext db, CancellationToken ct)
    {
        var config = await db.AppConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == 1, ct);
        if (config?.FileScannerLastSync is not { } scannedAt || string.IsNullOrWhiteSpace(config.RootScanFolder)) return ([], default);
        var files = await db.FileRecords.AsNoTracking()
            .Where(f => f.Identity != null)
            .Select(f => new FileRecord
            {
                Id = f.Id,
                FilePath = f.FilePath,
                Size = f.Size,
                HardlinkCount = f.HardlinkCount,
                Identity = f.Identity,
                Allocated = f.Allocated
            })
            .ToListAsync(ct);
        return (files, scannedAt);
    }

    /// <summary>
    /// Entries that are the same file on disk under different names, such as a cross-seed of a renamed release.
    /// Expects one entry per file, so before seasons and torrents are grouped.
    /// </summary>
    public async Task<List<List<MatchedMediaEntry>>> FindSharedFilesAsync(List<MatchedMediaEntry> entries, CancellationToken ct)
    {
        if (entries.All(e => e.Status != MatchStatus.QbitOnly)) return [];
        var (scanned, _) = await LoadScanAsync(ct);
        return scanned.Count == 0 ? [] : await Task.Run(() => FindSharedFiles(entries, scanned), ct);
    }

    public static List<List<MatchedMediaEntry>> FindSharedFiles(List<MatchedMediaEntry> entries, List<FileRecord> scanned)
    {
        var index = new ScanIndex(scanned);
        return entries.Select(e => (Entry: e, LocateFile(e, index)?.Identity)).Where(x => x.Identity != null)
            .GroupBy(x => x.Identity, x => x.Entry).Where(g => g.Count() > 1).Select(g => g.ToList()).ToList();
    }

    internal static IEnumerable<MatchedMediaEntry> Leaves(MatchedMediaEntry entry) =>
        entry.GroupedEntries.Count == 0 ? [entry] : entry.GroupedEntries.SelectMany(Leaves);

    private static IEnumerable<string> Torrents(MatchedMediaEntry entry) => Leaves(entry).Append(entry)
        .SelectMany(e => e.LinkedTorrents.Append(e.Torrent)).OfType<TorrentRecord>().Select(t => t.Hash)
        .Distinct(StringComparer.OrdinalIgnoreCase);

    public static void Assign(List<MatchedMediaEntry> entries, List<FileRecord> scanned, ILookup<string, (string Name, long Size)> torrentFiles,
        DateTime scannedAt = default) => Assign(entries, new ScanIndex(scanned), torrentFiles, scannedAt);

    private static void Assign(List<MatchedMediaEntry> entries, ScanIndex index, ILookup<string, (string Name, long Size)> torrentFiles, DateTime scannedAt)
    {
        var owners = new Dictionary<string, HashSet<MatchedMediaEntry>>();
        var torrentOwners = new Dictionary<string, HashSet<MatchedMediaEntry>>(StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<MatchedMediaEntry, List<FileRecord>>();
        var scannedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var absent = new List<MatchedMediaEntry>();
        foreach (var entry in entries)
        {
            entry.VerifiedBytes = null;
            foreach (var hash in Torrents(entry))
            {
                if (!torrentOwners.TryGetValue(hash, out var set)) torrentOwners[hash] = set = [];
                set.Add(entry);
            }
            var files = new List<FileRecord>();
            bool known = true;
            foreach (var leaf in Leaves(entry))
            {
                var file = LocateFile(leaf, index);
                if (file == null) { known = false; continue; }
                if (!owners.TryGetValue(file.Identity!, out var set)) owners[file.Identity!] = set = [];
                set.Add(entry);
                files.Add(file);
                if (leaf is { Status: MatchStatus.QbitOnly, Torrent: { } torrent }) scannedFolders.Add(torrent.SavePath);
            }
            if (known && files.Count > 0) found[entry] = files;
            if (entry.Status == MatchStatus.QbitOnly && !entry.IsSeeding && Leaves(entry).All(l => l is { Torrent: { } t, TorrentFile: { } f } &&
                DateTimeOffset.FromUnixTimeSeconds(t.AddedOn).UtcDateTime < scannedAt && !index.Contains(f.Name, f.Size))) absent.Add(entry);
        }

        // Such as a cross-seed that never got its data. Only trusted when the scan did see other downloads of that folder.
        foreach (var entry in absent)
            entry.IsMissingOnDisk = Leaves(entry).All(l => scannedFolders.Contains(l.Torrent!.SavePath));

        foreach (var (entry, files) in found)
        {
            var own = files.Select(f => f.Id).ToHashSet();
            bool inLibrary = Leaves(entry).Any(l => l.PlexFile != null || l.PlexEpisodeFile != null);
            var torrents = Torrents(entry).Where(h => !inLibrary || torrentOwners[h].Count == 1).SelectMany(h => torrentFiles[h]).ToList();

            // Space is only freed when every path to it goes away with this title.
            bool freed = files.All(f => owners[f.Identity!].Count == 1 && index.Paths(f.Identity!) is var paths &&
                paths.Count == f.HardlinkCount && paths.All(p => own.Contains(p.Id) || torrents.Any(t => t.Size == p.Size && ScanIndex.EndsWith(p.FilePath, t.Name))));
            if (freed) entry.VerifiedBytes = files.DistinctBy(f => f.Identity).Sum(f => f.Allocated);
        }
    }

    /// <summary>The size that <see cref="LocateFile"/> looks for.</summary>
    internal static long? SizeOf(MatchedMediaEntry leaf) => leaf.PlexFile?.Size ?? leaf.PlexEpisodeFile?.Size ?? leaf.TorrentFile?.Size;

    internal static FileRecord? LocateFile(MatchedMediaEntry leaf, ScanIndex index)
    {
        var path = leaf.PlexFile?.FilePath ?? leaf.PlexEpisodeFile?.FilePath;
        if (!string.IsNullOrEmpty(path)) return index.Find(path, leaf.PlexFile?.Size ?? leaf.PlexEpisodeFile!.Size);
        return leaf is { Status: MatchStatus.QbitOnly, Torrent: { } torrent, TorrentFile: { } file }
            ? index.Find($"{torrent.SavePath}/{file.Name}", file.Size) : null;
    }

    /// <summary>
    /// Finds scanned files by the paths of the services. Each service sees the same folders under another name
    /// (/data/tv in Plex, /data/media/tv in Sonarr, a network path here), so paths are compared from the end.
    /// </summary>
    public sealed class ScanIndex(List<FileRecord> files)
    {
        // Files rarely have the same size, so the size finds the few to compare, and no path has to be cut up for it.
        private readonly ILookup<long, FileRecord> _bySize = files.ToLookup(f => f.Size);
        private readonly Dictionary<string, List<FileRecord>> _byIdentity = files.GroupBy(f => f.Identity!).ToDictionary(g => g.Key, g => g.ToList());

        public List<FileRecord> Paths(string identity) => _byIdentity[identity];

        public bool Contains(string path, long size) => _bySize[size].Any(f => SharedEnd(path, f.FilePath) > 0);

        public FileRecord? Find(string path, long size)
        {
            int bestScore = 0;
            FileRecord? winner = null;
            bool ambiguous = false;
            foreach (var candidate in _bySize[size])
            {
                int score = SharedEnd(path, candidate.FilePath);
                if (score > bestScore)
                {
                    bestScore = score;
                    winner = candidate;
                    ambiguous = false;
                }
                else if (score == bestScore && winner != null && winner.Identity != candidate.Identity)
                {
                    ambiguous = true;
                }
            }
            return ambiguous ? null : winner;
        }

        public static bool EndsWith(string path, string end)
        {
            var rest = end.AsSpan();
            int parts = 0;
            while (LastPart(ref rest).Length > 0) parts++;
            return parts > 0 && SharedEnd(end, path) == parts;
        }

        /// <summary>How many folders and names are the same, counted from the end.</summary>
        public static int SharedEnd(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
        {
            for (int n = 0; ; n++)
            {
                var part = LastPart(ref a);
                if (part.Length == 0 || !part.Equals(LastPart(ref b), StringComparison.OrdinalIgnoreCase)) return n;
            }
        }

        // Takes the last part off a path. Empty when there is none left.
        private static ReadOnlySpan<char> LastPart(ref ReadOnlySpan<char> path)
        {
            path = path.TrimEnd("/\\");
            var part = path[(path.LastIndexOfAny('/', '\\') + 1)..];
            path = path[..^part.Length];
            return part;
        }
    }

    public static FileAllocation? Inspect(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                return null;
            if (OperatingSystem.IsLinux() && statx(-100, path, 0x100, 0x7ff, out var stat) == 0
                && (stat.Mask & 0x706) == 0x706 && (stat.Mode & 0xf000) == 0x8000)
                return new($"{stat.Major}:{stat.Minor}:{stat.Inode}", stat.Size, stat.Blocks * 512, stat.Links);
            if (OperatingSystem.IsWindows())
            {
                using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (GetFileInformationByHandle(handle, out var id) &&
                    GetFileInformationByHandleEx(handle, 1, out var info, Marshal.SizeOf<StandardInfo>()))
                    return new($"{id.Volume}:{id.High}:{id.Low}", info.Length, info.Allocation, info.Links);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EntryPointNotFoundException or ArgumentException) { }
        return null;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Stat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public long Size;
        [FieldOffset(48)] public long Blocks;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct FileId
    {
        [FieldOffset(28)] public uint Volume;
        [FieldOffset(44)] public uint High;
        [FieldOffset(48)] public uint Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInfo
    {
        public long Allocation, Length;
        public uint Links;
        public byte Pending, Directory;
    }

    [DllImport("libc")]
    private static extern int statx(int dir, string path, int flags, uint mask, out Stat stat);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileId id);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out StandardInfo info, int size);
}
