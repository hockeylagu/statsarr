using Statsarr.Models;

namespace Statsarr.Services;

public interface ISynchronizationService
{
    /// <param name="scanFiles">Also scans the files first. Left out of scheduled syncs, because it can wake sleeping disks.</param>
    Task<SyncResult> SyncAllAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, bool scanFiles = false, CancellationToken ct = default);
}
