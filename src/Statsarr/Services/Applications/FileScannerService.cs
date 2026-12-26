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
    private readonly ILogger<FileScannerService> _logger;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IMediaMatchCache? _matchCache;

    public FileScannerService(ILogger<FileScannerService> logger, IServiceScopeFactory scopeFactory, IMediaMatchCache? matchCache = null)
    {
        _matchCache = matchCache;
        _logger = logger;
        _scopeFactory = scopeFactory;
    }

    public async Task ScanDirectoryAsync(string directoryPath, IProgress<SyncProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var invalidate = _matchCache.InvalidateWhenDone();
        directoryPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryPath));
        if (!Directory.Exists(directoryPath))
            throw new DirectoryNotFoundException($"The folder {directoryPath} can't be reached.");

        _logger.LogInformation("Starting file scan for directory: {DirectoryPath}", directoryPath);

        using var scope = _scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Cache directory records by their full path to avoid excessive DB lookups
        var dirCache = dbContext.DirectoryRecords.ToDictionary(d => d.FullPath, PathComparer);

        DirectoryRecord? GetOrCreateDirectoryRecord(string? path)
        {
            if (string.IsNullOrEmpty(path)) return null;

            path = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (dirCache.TryGetValue(path, out var record))
                return record;

            var parentPath = Path.GetDirectoryName(path);
            DirectoryRecord? parentRecord = null;

            // prevent infinite loop on root, root's parent is null
            if (!string.IsNullOrEmpty(parentPath) && !string.Equals(parentPath, path, StringComparison.OrdinalIgnoreCase))
            {
                parentRecord = GetOrCreateDirectoryRecord(parentPath);
            }

            var newRecord = new DirectoryRecord
            {
                Name = Path.GetFileName(path),
                FullPath = path,
                Parent = parentRecord
            };

            // If it's a root directory, name might be empty, so use full path
            if (string.IsNullOrEmpty(newRecord.Name))
            {
                newRecord.Name = path;
            }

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
        foreach (var file in files)
        {
            if (!storedByPath.TryGetValue(file.Path, out var record))
                dbContext.FileRecords.Add(record = new FileRecord { FilePath = file.Path });
            record.Size = file.Size;
            record.Identity = file.Allocation?.Identity;
            record.Allocated = file.Allocation?.Allocated ?? 0;
            record.HardlinkCount = file.Allocation is { } a ? (int)Math.Max(a.Links, paths[a.Identity]) : 1;
            record.LastScanned = now;
            var directory = GetOrCreateDirectoryRecord(Path.GetDirectoryName(file.Path));
            record.Directory = directory;
            for (; directory != null && usedDirectories.Add(directory); directory = directory.Parent) { }
        }
        dbContext.DirectoryRecords.RemoveRange(dirCache.Values.Where(d => !usedDirectories.Contains(d)));
        int fileCount = files.Count;

        _logger.LogInformation("Saving scan results to database... Total files processed: {Count}, Total Directories: {DirCount}", fileCount, usedDirectories.Count);
        await dbContext.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Successfully completed file scan for directory: {DirectoryPath}", directoryPath);
    }

    private record ScannedFile(string Path, long Size, FileAllocation? Allocation);

    private static List<ScannedFile> ReadFiles(string root, IProgress<SyncProgress>? progress, CancellationToken cancellationToken)
    {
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

        var config = await dbContext.AppConfigs.FirstOrDefaultAsync(cancellationToken);
        if (config == null || string.IsNullOrEmpty(config.RootScanFolder))
        {
            _logger.LogWarning("No root scan folder configured.");
            return;
        }

        await ScanDirectoryAsync(config.RootScanFolder, progress, cancellationToken);

        config.FileScannerLastSync = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task ClearScanDataAsync()
    {
        using var invalidate = _matchCache.InvalidateWhenDone();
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
