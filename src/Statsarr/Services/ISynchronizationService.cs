using Statsarr.Models;

namespace Statsarr.Services;

public interface ISynchronizationService
{
    Task SyncAllAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default);
}
