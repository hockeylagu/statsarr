using Statsarr.Data;
using System.Collections.Generic;

namespace Statsarr.Services;

public interface IFileScannerService
{
    int GetHardlinkCount(string filePath);
    Task ScanDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default);
    Task ScanFromConfigAsync(CancellationToken cancellationToken = default);
    Task ClearScanDataAsync();
    Task<List<DirectoryRecord>> GetRootDirectoriesAsync();
    Task<List<DirectoryRecord>> GetSubdirectoriesAsync(int parentId);
    Task<List<FileRecord>> GetFilesAsync(int directoryId);
    Task<int> GetTotalFileCountAsync();
}
