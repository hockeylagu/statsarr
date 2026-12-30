using Statsarr.Data;
using Statsarr.Models;
using System.Collections.Generic;

namespace Statsarr.Services;

public interface IFileScannerService
{
    Task ScanDirectoryAsync(string directoryPath, IProgress<SyncProgress>? progress = null, CancellationToken cancellationToken = default);
    Task ScanFromConfigAsync(IProgress<SyncProgress>? progress = null, CancellationToken cancellationToken = default);
    /// <summary>The paths that are new or missing since the last scan. Only names are compared, so no file is read. Null when another folder was scanned, so only a scan will do.</summary>
    Task<List<string>?> FindChangesAsync(CancellationToken ct = default);
    /// <summary>Reads only these paths again. A folder counts only when it is missing.</summary>
    Task UpdateFilesAsync(IReadOnlyCollection<string> paths, CancellationToken ct = default);
    Task ClearScanDataAsync();
    Task<List<DirectoryRecord>> GetRootDirectoriesAsync();
    Task<List<DirectoryRecord>> GetSubdirectoriesAsync(int parentId);
    Task<List<FileRecord>> GetFilesAsync(int directoryId);
    Task<int> GetTotalFileCountAsync();
}
