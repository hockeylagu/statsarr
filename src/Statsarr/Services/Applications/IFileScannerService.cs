using Statsarr.Data;
using Statsarr.Models;
using System.Collections.Generic;

namespace Statsarr.Services;

public interface IFileScannerService
{
    int GetHardlinkCount(string filePath);
    Task ScanDirectoryAsync(string directoryPath, IProgress<SyncProgress>? progress = null, CancellationToken cancellationToken = default);
    Task ScanFromConfigAsync(IProgress<SyncProgress>? progress = null, CancellationToken cancellationToken = default);
    Task ClearScanDataAsync();
    Task<List<DirectoryRecord>> GetRootDirectoriesAsync();
    Task<List<DirectoryRecord>> GetSubdirectoriesAsync(int parentId);
    Task<List<FileRecord>> GetFilesAsync(int directoryId);
    Task<int> GetTotalFileCountAsync();
}
