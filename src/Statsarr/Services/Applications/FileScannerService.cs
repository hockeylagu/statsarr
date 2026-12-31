using System;
using System.IO;
using Microsoft.EntityFrameworkCore;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Statsarr.Data;
using Statsarr.Models;
using System.Linq;

namespace Statsarr.Services;

public class FileScannerService : IFileScannerService
{
    // Two scans at once would add the same files twice, so the second one waits.
    private static readonly SemaphoreSlim ScanLock = new(1, 1);
    private readonly ILogger<FileScannerService> _logger;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IMatchStore? _matchStore;
    private readonly SyncMonitor? _monitor;

    public FileScannerService(ILogger<FileScannerService> logger, IServiceScopeFactory scopeFactory, IMatchStore? matchStore = null, SyncMonitor? monitor = null)
    {
        _matchStore = matchStore;
        _monitor = monitor;
        _logger = logger;
        _scopeFactory = scopeFactory;
    }

    public async Task ScanDirectoryAsync(string directoryPath, IProgress<SyncProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        await ScanLock.WaitAsync(cancellationToken);
        try { await ScanCoreAsync(directoryPath, progress, cancellationToken); }
        finally { ScanLock.Release(); }
    }

    private async Task ScanCoreAsync(string directoryPath, IProgress<SyncProgress>? progress, CancellationToken cancellationToken)
    {
        using var invalidate = _matchStore.MarkStaleWhenDone();
        directoryPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryPath));
        if (!Directory.Exists(directoryPath))
            throw new DirectoryNotFoundException($"The folder {directoryPath} can't be reached.");

        _logger.LogInformation("Starting file scan for directory: {DirectoryPath}", directoryPath);

        using var scope = _scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        progress?.Report(new SyncProgress { Operation = "Scanning directory...", Detail = "Enumerating files..." });
        var files = await Task.Run(() => ReadFiles(directoryPath, progress, cancellationToken), cancellationToken);

        // Everything stored comes from the one root folder, so what is outside it is from an earlier setting.
        var stored = await dbContext.FileRecords.ToListAsync(cancellationToken);
        var underRoot = stored.Where(f => IsUnder(directoryPath, f.FilePath)).ToList();
        var found = files.Select(f => f.Path).ToHashSet(PathComparer);
        RefuseIfMostAreMissing(underRoot.Count(f => !found.Contains(f.FilePath)), underRoot.Count, files.Count);

        // Network shares report a link count of 1 for every file, so links are also counted by their shared identity.
        var paths = files.Where(f => f.Allocation != null).CountBy(f => f.Allocation!.Identity).ToDictionary();
        var storedByPath = new Dictionary<string, FileRecord>(PathComparer);
        foreach (var record in stored)
            if (!found.Contains(record.FilePath) || !storedByPath.TryAdd(record.FilePath, record)) dbContext.FileRecords.Remove(record);

        var now = DateTime.UtcNow;
        var records = new List<FileRecord>(files.Count);
        foreach (var file in files)
        {
            if (!storedByPath.TryGetValue(file.Path, out var record))
                dbContext.FileRecords.Add(record = new FileRecord { FilePath = file.Path });
            record.Size = file.Size;
            record.Identity = file.Allocation?.Identity;
            record.Allocated = file.Allocation?.Allocated ?? 0;
            record.HardlinkCount = file.Allocation is { } a ? (int)Math.Max(a.Links, paths[a.Identity]) : 1;
            record.RecycledAt = UnknownFiles.RecycledAt(directoryPath, file.Path);
            record.LastScanned = now;
            records.Add(record);
        }
        int folderCount = PlaceInFolders(dbContext, records, directoryPath);
        int fileCount = files.Count;

        progress?.Report(new SyncProgress { Operation = "Looking for copies that could be hardlinks..." });
        await Task.Run(() => UnlinkedCopies.Mark(records, directoryPath, ct: cancellationToken), cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Successfully scanned {DirectoryPath}: {Count} files in {DirCount} folders.", directoryPath, fileCount, folderCount);
    }

    // A drive that is not connected looks empty.
    private static void RefuseIfMostAreMissing(int missing, int known, int found)
    {
        if (known > 0 && found == 0 || known >= 20 && missing * 2 > known)
            throw new InvalidOperationException($"{missing} of the {known} known files are missing. If that is right, clear the scan data and scan again.");
    }

    /// <summary>Links each file to its folder, and removes the folders without files.</summary>
    private static int PlaceInFolders(AppDbContext db, IEnumerable<FileRecord> files, string root)
    {
        var folders = db.DirectoryRecords.ToDictionary(d => d.FullPath, PathComparer);
        // The scanned folder is the top of the tree. Earlier versions also stored the folders above it.
        if (!folders.TryGetValue(root, out var top))
            db.DirectoryRecords.Add(folders[root] = top = new DirectoryRecord { FullPath = root });
        top.Name = root;
        top.Parent = null;

        DirectoryRecord Folder(string path)
        {
            if (!folders.TryGetValue(path, out var record)) db.DirectoryRecords.Add(folders[path] = record = new DirectoryRecord { FullPath = path });
            // Without a folder above it, it is new, or was the top of the tree when a smaller folder was scanned.
            if (record != top && record.Parent == null)
            {
                record.Name = Path.GetFileName(path);
                record.Parent = Folder(Path.GetDirectoryName(path)!);
            }
            return record;
        }

        var used = new HashSet<DirectoryRecord>();
        foreach (var file in files)
        {
            var folder = file.Directory = Folder(Path.GetDirectoryName(file.FilePath)!);
            for (; folder != null && used.Add(folder); folder = folder.Parent) { }
        }
        db.DirectoryRecords.RemoveRange(folders.Values.Where(d => !used.Contains(d)));
        return used.Count;
    }

    // Links to other folders would list the same files twice.
    private static readonly EnumerationOptions AllFiles = new() { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };

    internal static List<string> ListFiles(string folder)
    {
        try { return Directory.EnumerateFiles(folder, "*", AllFiles).ToList(); }
        // It went away again.
        catch (DirectoryNotFoundException) { return []; }
    }

    private static async Task<string> ReadRootAsync(AppDbContext db, CancellationToken ct)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath((await db.AppConfigs.AsNoTracking().FirstAsync(c => c.Id == 1, ct)).RootScanFolder));
        return Directory.Exists(root) ? root : throw new DirectoryNotFoundException($"The folder {root} can't be reached.");
    }

    public async Task<List<string>?> FindChangesAsync(CancellationToken ct = default)
    {
        await ScanLock.WaitAsync(ct);
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var root = await ReadRootAsync(db, ct);
            var known = (await db.FileRecords.Select(f => f.FilePath).ToListAsync(ct)).ToHashSet(PathComparer);
            if (known.Any(p => !IsUnder(root, p))) return null;
            var found = Directory.EnumerateFiles(root, "*", AllFiles).ToHashSet(PathComparer);
            var missing = known.Where(p => !found.Contains(p)).ToList();
            RefuseIfMostAreMissing(missing.Count, known.Count, found.Count);
            return [.. missing, .. found.Where(p => !known.Contains(p))];
        }
        finally { ScanLock.Release(); }
    }

    public async Task UpdateFilesAsync(IReadOnlyCollection<string> paths, CancellationToken ct = default)
    {
        await ScanLock.WaitAsync(ct);
        try { await UpdateCoreAsync(paths, ct); }
        finally { ScanLock.Release(); }
    }

    private async Task UpdateCoreAsync(IReadOnlyCollection<string> paths, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var root = await ReadRootAsync(db, ct);
        // What is outside of the root folder is from an earlier setting, as in a scan.
        var (stored, outside) = (new List<FileRecord>(), new List<FileRecord>());
        foreach (var record in await db.FileRecords.ToListAsync(ct)) (IsUnder(root, record.FilePath) ? stored : outside).Add(record);
        db.FileRecords.RemoveRange(outside);
        var byPath = new Dictionary<string, FileRecord>(PathComparer);
        foreach (var record in stored) byPath.TryAdd(record.FilePath, record);

        var now = DateTime.UtcNow;
        // The number of links of each file that was read, and what else can have changed with it.
        var links = new Dictionary<string, long>();
        var identities = new HashSet<string>();
        var sizes = new HashSet<long>();
        void Touch(FileRecord record)
        {
            if (record.Identity != null) identities.Add(record.Identity);
            sizes.Add(record.Size);
        }
        void Set(FileRecord record, FileAllocation file)
        {
            Touch(record);
            (record.Size, record.Identity, record.Allocated, record.LastScanned) = (file.Size, file.Identity, file.Allocated, now);
            record.RecycledAt = UnknownFiles.RecycledAt(root, record.FilePath);
            links[file.Identity] = file.Links;
            Touch(record);
        }

        var missing = new HashSet<string>(PathComparer);
        var read = new HashSet<FileRecord>();
        foreach (var path in paths.Where(p => IsUnder(root, p)).Distinct(PathComparer))
        {
            if (GoneFiles.OnDisk(path) == false) missing.Add(path);
            else if (AllocationVerifier.Inspect(path) is { } file)
            {
                if (!byPath.TryGetValue(path, out var record)) db.FileRecords.Add(byPath[path] = record = new FileRecord { FilePath = path });
                Set(record, file);
                read.Add(record);
            }
        }

        // A folder that went took its files along.
        bool IsMissing(string? path)
        {
            for (; path != null && path.Length > root.Length; path = Path.GetDirectoryName(path)) if (missing.Contains(path)) return true;
            return false;
        }
        var gone = missing.Count == 0 ? [] : stored.Where(f => IsMissing(f.FilePath)).ToHashSet();
        if (read.Count == 0 && gone.Count == 0) return;
        RefuseIfMostAreMissing(gone.Count, stored.Count, stored.Union(byPath.Values).Count() - gone.Count);
        foreach (var record in gone) Touch(record);
        db.FileRecords.RemoveRange(gone);

        var left = stored.Union(byPath.Values).Where(f => !gone.Contains(f)).ToList();
        // The other names of a file change with it. The number of a file can change too, such as when Unraid moves it to another disk:
        // then some of its names are not found by it, but they have the same size.
        var paired = left.Where(f => f.Identity != null).CountBy(f => f.Identity!).ToDictionary();
        var apart = read.Where(f => f.Identity != null && links[f.Identity] > paired[f.Identity]).Select(f => f.Size).ToHashSet();
        foreach (var record in left.Where(f => !read.Contains(f) && (f.Identity != null && identities.Contains(f.Identity) || apart.Contains(f.Size))).ToList())
            if (AllocationVerifier.Inspect(record.FilePath) is { } file) Set(record, file);

        // A name outside of the root folder counts too, and a share doesn't count any.
        foreach (var file in left.Where(f => f.Identity != null && identities.Contains(f.Identity)).GroupBy(f => f.Identity!))
        {
            var count = (int)Math.Max(file.Count(), links.GetValueOrDefault(file.Key));
            foreach (var record in file) record.HardlinkCount = count;
        }
        UnlinkedCopies.Mark(left.Where(f => sizes.Contains(f.Size)).ToList(), root, ct: ct);
        PlaceInFolders(db, left, root);

        using (_matchStore.MarkStaleWhenDone()) await db.SaveChangesAsync(ct);
        if (gone.Count > 0 && scope.ServiceProvider.GetService<GoneFiles>() is { } goneFiles) await goneFiles.CompareAsync(gone.Select(f => f.FilePath).ToList(), ct);
        _logger.LogInformation("Files changed on the disk: {Read} read, {Gone} gone", read.Count, gone.Count);
    }

    private record ScannedFile(string Path, long Size, FileAllocation? Allocation);

    private static List<ScannedFile> ReadFiles(string root, IProgress<SyncProgress>? progress, CancellationToken cancellationToken)
    {
        if (NetworkFolders.IsNetwork(root) && NetworkFolders.Read(root, (count, folder) =>
                progress?.Report(new SyncProgress { Operation = "Scanning files...", Detail = $"{count:N0} files · {Path.GetFileName(folder)}" }), cancellationToken) is { } listed)
            return listed.Select(f => new ScannedFile(f.Path, f.Allocation.Size, f.Allocation)).ToList();

        var paths = Directory.EnumerateFiles(root, "*", AllFiles).ToList();
        var files = new ScannedFile?[paths.Count];
        int done = 0;
        // Reading details waits on the network or disk, so a few at once is much faster.
        Parallel.For(0, paths.Count, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken }, i =>
        {
            var allocation = AllocationVerifier.Inspect(paths[i]);
            if (allocation != null) files[i] = new(paths[i], allocation.Size, allocation);
            else
            {
                var info = new FileInfo(paths[i]);
                if (info.Exists) files[i] = new(paths[i], info.Length, null);
            }
            var count = Interlocked.Increment(ref done);
            if (count % 250 == 0 || count == paths.Count)
                progress?.Report(new SyncProgress { Operation = "Scanning files...", Current = count, Total = paths.Count, Detail = Path.GetFileName(paths[i]) });
        });
        return files.OfType<ScannedFile>().ToList();
    }

    /// <summary>The top of a drive, such as D:\ or /, already ends with a separator.</summary>
    public static bool IsUnder(string root, string path) =>
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, PathComparison);

    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static StringComparer PathComparer => StringComparer.FromComparison(PathComparison);

    public async Task ScanFromConfigAsync(IProgress<SyncProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var config = await dbContext.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, cancellationToken);
        if (config == null || string.IsNullOrEmpty(config.RootScanFolder))
        {
            _logger.LogWarning("No root scan folder configured.");
            return;
        }

        async Task<SyncProgress?> Scan(IProgress<SyncProgress>? run)
        {
            await ScanDirectoryAsync(config.RootScanFolder, run, cancellationToken);
            // Now, because the scan just woke the disks.
            if (scope.ServiceProvider.GetService<GoneFiles>() is { } gone)
            {
                try
                {
                    await gone.CheckAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Could not check which files of Plex are gone from the disk");
                }
            }
            config.FileScannerLastSync = DateTime.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
            return null;
        }
        if (_monitor == null) await Scan(progress);
        else await _monitor.RunAsync("File scan", progress, Scan);
    }

    public async Task ClearScanDataAsync()
    {
        using var invalidate = _matchStore.MarkStaleWhenDone();
        using var scope = _scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        _logger.LogInformation("Starting to clear all scan data...");
        
        // EF Core Delete
        await dbContext.FileRecords.ExecuteDeleteAsync();
        await dbContext.DirectoryRecords.ExecuteDeleteAsync();
        await dbContext.AppConfigs.ExecuteUpdateAsync(set => set.SetProperty(c => c.FileScannerLastSync, (DateTime?)null).SetProperty(c => c.FilesWatchedAt, (DateTime?)null));

        await dbContext.SaveChangesAsync();
        _logger.LogInformation("Successfully cleared all scan data from the database.");
    }

    public async Task<List<DirectoryRecord>> GetRootDirectoriesAsync()
    {
        using var scope = _scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        return await dbContext.DirectoryRecords
            .Where(d => d.ParentId == null)
            .OrderBy(d => d.Name)
            .ToListAsync();
    }

    public async Task<List<DirectoryRecord>> GetSubdirectoriesAsync(int parentId)
    {
        using var scope = _scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        return await dbContext.DirectoryRecords
            .Where(d => d.ParentId == parentId)
            .OrderBy(d => d.Name)
            .ToListAsync();
    }

    public async Task<List<FileRecord>> GetFilesAsync(int directoryId)
    {
        using var scope = _scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        return await dbContext.FileRecords
            .Where(f => f.DirectoryRecordId == directoryId)
            .OrderBy(f => f.FilePath)
            .ToListAsync();
    }

    public async Task<int> GetTotalFileCountAsync()
    {
        using var scope = _scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        return await dbContext.FileRecords.CountAsync();
    }
}
