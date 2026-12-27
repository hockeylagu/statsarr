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
    public async Task VerifyAsync(List<MatchedMediaEntry> entries, CancellationToken ct)
    {
        foreach (var entry in entries) entry.VerifiedBytes = null;
        using (var db = await factory.CreateDbContextAsync(ct))
        {
            var config = await db.AppConfigs.AsNoTracking().FirstOrDefaultAsync(ct);
            if (config?.FileScannerLastSync == null || string.IsNullOrWhiteSpace(config.RootScanFolder)) return;
        }

        var scannedTask = Task.Run(async () =>
        {
            using var db = await factory.CreateDbContextAsync(ct);
            return await db.FileRecords.AsNoTracking()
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
        }, ct);

        var torrentFilesTask = Task.Run(async () =>
        {
            using var db = await factory.CreateDbContextAsync(ct);
            return await db.TorrentFileRecords.AsNoTracking()
                .Select(f => new { f.TorrentHash, f.Name, f.Size })
                .ToListAsync(ct);
        }, ct);

        await Task.WhenAll(scannedTask, torrentFilesTask);
        var scanned = await scannedTask;
        if (scanned.Count == 0) return;
        var torrentFiles = await torrentFilesTask;
        await Task.Run(() => Assign(entries, scanned,
            torrentFiles.ToLookup(f => f.TorrentHash, f => (f.Name, f.Size), StringComparer.OrdinalIgnoreCase)), ct);
    }

    private static IEnumerable<MatchedMediaEntry> Leaves(MatchedMediaEntry entry) =>
        entry.GroupedEntries.Count == 0 ? [entry] : entry.GroupedEntries.SelectMany(Leaves);

    private static IEnumerable<string> Torrents(MatchedMediaEntry entry) => Leaves(entry).Append(entry)
        .SelectMany(e => e.LinkedTorrents.Append(e.Torrent)).OfType<TorrentRecord>().Select(t => t.Hash)
        .Distinct(StringComparer.OrdinalIgnoreCase);

    public static void Assign(List<MatchedMediaEntry> entries, List<FileRecord> scanned, ILookup<string, (string Name, long Size)> torrentFiles)
    {
        var index = new ScanIndex(scanned);
        var owners = new Dictionary<string, HashSet<MatchedMediaEntry>>();
        var torrentOwners = new Dictionary<string, HashSet<MatchedMediaEntry>>(StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<MatchedMediaEntry, List<FileRecord>>();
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
            }
            if (known && files.Count > 0) found[entry] = files;
        }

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

    private static FileRecord? LocateFile(MatchedMediaEntry leaf, ScanIndex index)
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
    private sealed class ScanIndex
    {
        private readonly ILookup<string, (FileRecord File, string[] Parts)> _byName;
        private readonly Dictionary<string, List<FileRecord>> _byIdentity;

        public ScanIndex(List<FileRecord> files)
        {
            var split = files.Select(f => (File: f, Parts: Split(f.FilePath))).Where(x => x.Parts.Length > 0).ToList();
            _byName = split.ToLookup(x => x.Parts[^1], StringComparer.OrdinalIgnoreCase);
            _byIdentity = files.GroupBy(f => f.Identity!).ToDictionary(g => g.Key, g => g.ToList());
        }

        public List<FileRecord> Paths(string identity) => _byIdentity[identity];

        public FileRecord? Find(string path, long size)
        {
            var parts = Split(path);
            if (parts.Length == 0) return null;
            int bestScore = -1;
            FileRecord? winner = null;
            bool ambiguous = false;
            foreach (var candidate in _byName[parts[^1]])
            {
                if (candidate.File.Size != size) continue;
                int score = SharedEnd(parts, candidate.Parts);
                if (score > bestScore)
                {
                    bestScore = score;
                    winner = candidate.File;
                    ambiguous = false;
                }
                else if (score == bestScore && winner != null && winner.Identity != candidate.File.Identity)
                {
                    ambiguous = true;
                }
            }
            return ambiguous ? null : winner;
        }

        public static bool EndsWith(string path, string end)
        {
            var parts = Split(end);
            return parts.Length > 0 && SharedEnd(parts, Split(path)) == parts.Length;
        }

        private static string[] Split(string path) => path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);

        private static int SharedEnd(string[] a, string[] b)
        {
            int n = 0;
            while (n < a.Length && n < b.Length && string.Equals(a[^(n + 1)], b[^(n + 1)], StringComparison.OrdinalIgnoreCase)) n++;
            return n;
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
