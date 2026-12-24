using Statsarr.Models;

namespace Statsarr.Services;

public interface IStorageVolumeService
{
    Task<List<VolumeSpaceInfo>> GetVolumesAsync(bool refreshLive = false, CancellationToken ct = default);
    Task<List<VolumeSpaceInfo>> CaptureDailySnapshotsAsync(CancellationToken ct = default);
}
