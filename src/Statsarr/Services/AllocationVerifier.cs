using System.Runtime.InteropServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32.SafeHandles;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public record FileAllocation(string Identity, long Size, long Allocated, long Links);

public class AllocationVerifier(IDbContextFactory<AppDbContext> factory)
{
    public async Task VerifyAsync(List<MatchedMediaEntry> entries, CancellationToken ct)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        var config = await db.AppConfigs.AsNoTracking().FirstOrDefaultAsync(ct);
        if (config?.FileScannerLastSync == null || string.IsNullOrWhiteSpace(config.RootScanFolder)) return;
        var scanned = (await db.FileRecords.AsNoTracking().Select(f => f.FilePath).ToListAsync(ct))
            .ToHashSet(PathComparer);
        // Never open arbitrary paths supplied by a remote service.
        await Task.Run(() => Assign(entries, path =>
        {
            ct.ThrowIfCancellationRequested();
            return scanned.Contains(path) ? Inspect(path) : null;
        }), ct);
    }

    private static StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static IEnumerable<MatchedMediaEntry> Leaves(MatchedMediaEntry entry) =>
        entry.GroupedEntries.Count == 0 ? [entry] : entry.GroupedEntries.SelectMany(Leaves);

    public static void Assign(List<MatchedMediaEntry> entries, Func<string, FileAllocation?> inspect)
    {
        var cache = new Dictionary<string, FileAllocation?>(PathComparer);
        var owners = new Dictionary<string, HashSet<MatchedMediaEntry>>();
        var groups = new Dictionary<MatchedMediaEntry, List<FileAllocation>>();
        foreach (var entry in entries)
        {
            entry.VerifiedBytes = null;
            var paths = new HashSet<string>(PathComparer);
            var files = new List<FileAllocation>();
            bool known = true;
            foreach (var leaf in Leaves(entry))
            {
                var path = leaf.PlexFile?.FilePath ?? leaf.PlexEpisodeFile?.FilePath;
                if (string.IsNullOrEmpty(path)) { known = false; continue; }
                if (!paths.Add(path)) continue;
                if (!cache.TryGetValue(path, out var file)) cache[path] = file = inspect(path);
                if (file == null || file.Size != (leaf.PlexFile?.Size ?? leaf.PlexEpisodeFile?.Size))
                { known = false; continue; }
                if (!owners.TryGetValue(file.Identity, out var set)) owners[file.Identity] = set = [];
                set.Add(entry);
                files.Add(file);
            }
            if (known && files.Count > 0) groups[entry] = files;
        }
        foreach (var (entry, files) in groups)
        {
            var distinct = files.GroupBy(f => f.Identity).ToList();
            if (distinct.All(g => owners[g.Key].Count == 1 && g.All(f => f.Links == g.Count() && f == g.First())))
                entry.VerifiedBytes = distinct.Sum(g => g.First().Allocated);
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
