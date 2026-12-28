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

        // Cache directory records by their full path to avoid excessive DB lookups
        var dirCache = dbContext.DirectoryRecords.ToDictionary(d => d.FullPath, PathComparer);

        // The scanned folder is the top of the tree. Earlier versions also stored the folders above it.
        if (!dirCache.TryGetValue(directoryPath, out var top))
        {
            dirCache[directoryPath] = top = new DirectoryRecord { FullPath = directoryPath };
            dbContext.DirectoryRecords.Add(top);
        }
        top.Name = directoryPath;
        top.Parent = null;

        DirectoryRecord? GetOrCreateDirectoryRecord(string? path)
        {
            if (string.IsNullOrEmpty(path)) return null;

            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

            if (dirCache.TryGetValue(path, out var record))
            {
                // It was the top of the tree when a smaller folder was scanned.
                if (record != top && record.Parent == null)
                {
                    record.Name = Path.GetFileName(path);
                    record.Parent = GetOrCreateDirectoryRecord(Path.GetDirectoryName(path));
                }
                return record;
            }

            var newRecord = new DirectoryRecord
            {
                Name = Path.GetFileName(path),
                FullPath = path,
                Parent = GetOrCreateDirectoryRecord(Path.GetDirectoryName(path))
            };

            _logger.LogDebug("Creating new directory record for {FullPath}", path);

            dbContext.DirectoryRecords.Add(newRecord);
            dirCache[path] = newRecord;
            return newRecord;
        }

        progress?.Report(new SyncProgress { Operation = "Scanning directory...", Detail = "Enumerating files..." });
        var files = await Task.Run(() => ReadFiles(directoryPath, progress, cancellationToken), cancellationToken);

        // Everything stored comes from the one root folder, so what is outside it is from an earlier setting.
        var stored = await dbContext.FileRecords.ToListAsync(cancellationToken);
        var root = directoryPath + Path.DirectorySeparatorChar;
        var underRoot = stored.Where(f => f.FilePath.StartsWith(root, PathComparison)).ToList();
        var found = files.Select(f => f.Path).ToHashSet(PathComparer);
        int gone = underRoot.Count(f => !found.Contains(f.FilePath));
        if (underRoot.Count > 0 && files.Count == 0 || underRoot.Count >= 20 && gone * 2 > underRoot.Count)
            throw new InvalidOperationException($"{gone} of the {underRoot.Count} known files are missing. If that is right, clear the scan data and scan again.");

        // Network shares report a link count of 1 for every file, so links are also counted by their shared identity.
        var paths = files.Where(f => f.Allocation != null).CountBy(f => f.Allocation!.Identity).ToDictionary();
        var storedByPath = new Dictionary<string, FileRecord>(PathComparer);
        foreach (var record in stored)
            if (!found.Contains(record.FilePath) || !storedByPath.TryAdd(record.FilePath, record)) dbContext.FileRecords.Remove(record);

        var now = DateTime.UtcNow;
        var usedDirectories = new HashSet<DirectoryRecord>();
        var records = new List<FileRecord>(files.Count);
        foreach (var file in files)
        {
            if (!storedByPath.TryGetValue(file.Path, out var record))
                dbContext.FileRecords.Add(record = new FileRecord { FilePath = file.Path });
            record.Size = file.Size;
            record.Identity = file.Allocation?.Identity;
            record.Allocated = file.Allocation?.Allocated ?? 0;
            record.HardlinkCount = file.Allocation is { } a ? (int)Math.Max(a.Links, paths[a.Identity]) : 1;
            record.LastScanned = now;
            records.Add(record);
            var directory = GetOrCreateDirectoryRecord(Path.GetDirectoryName(file.Path));
            record.Directory = directory;
            for (; directory != null && usedDirectories.Add(directory); directory = directory.Parent) { }
        }
        dbContext.DirectoryRecords.RemoveRange(dirCache.Values.Where(d => !usedDirectories.Contains(d)));
        int fileCount = files.Count;

        progress?.Report(new SyncProgress { Operation = "Looking for copies that could be hardlinks..." });
        await Task.Run(() => UnlinkedCopies.Mark(records, directoryPath, ct: cancellationToken), cancellationToken);

        _logger.LogInformation("Saving scan results to database... Total files processed: {Count}, Total Directories: {DirCount}", fileCount, usedDirectories.Count);
        await dbContext.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Successfully completed file scan for directory: {DirectoryPath}", directoryPath);
    }

    private record ScannedFile(string Path, long Size, FileAllocation? Allocation);

    private static List<ScannedFile> ReadFiles(string root, IProgress<SyncProgress>? progress, CancellationToken cancellationToken)
    {
        if (NetworkFolders.IsNetwork(root) && NetworkFolders.Read(root, (count, folder) =>
                progress?.Report(new SyncProgress { Operation = "Scanning files...", Detail = $"{count:N0} files · {Path.GetFileName(folder)}" }), cancellationToken) is { } listed)
            return listed.Select(f => new ScannedFile(f.Path, f.Allocation.Size, f.Allocation)).ToList();

        // Links to other folders would list the same files twice.
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
        var paths = Directory.EnumerateFiles(root, "*", options).ToList();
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
        await dbContext.AppConfigs.ExecuteUpdateAsync(set => set.SetProperty(c => c.FileScannerLastSync, (DateTime?)null));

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
