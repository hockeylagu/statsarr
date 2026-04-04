using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public interface ISeerService
{
    Task SyncRequestsAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default);
    Task<List<SeerRequestRecord>> GetRequestRecordsAsync(CancellationToken ct = default);
    Task<bool> TestConnectionAsync(string url, string apiKey, CancellationToken ct = default);
    Task ClearAllRequestsAsync(CancellationToken ct = default);
}
