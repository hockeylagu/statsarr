namespace Statsarr.Services;

public interface IFileScannerService
{
    int GetHardlinkCount(string filePath);
    Task ScanDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default);
}
