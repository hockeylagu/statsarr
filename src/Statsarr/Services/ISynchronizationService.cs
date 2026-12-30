using Statsarr.Models;

namespace Statsarr.Services;

public interface ISynchronizationService
{
    /// <param name="scanFiles">Also scans the files first, unless their changes are followed. Left out of scheduled syncs, because it can wake sleeping disks.</param>
    Task<SyncResult> SyncAllAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, bool scanFiles = false, CancellationToken ct = default);

    /// <summary>Reads only what changed in every service, without showing its progress. Returns whether that changes the matches.</summary>
    Task<bool> RefreshAsync(CancellationToken ct = default);
}
