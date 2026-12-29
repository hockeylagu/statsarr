using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public interface ISeerService
{
    Task SyncRequestsAsync(IProgress<SyncProgress>? progress = null, CancellationToken ct = default);
    Task<List<SeerRequestRecord>> GetRequestRecordsAsync(CancellationToken ct = default);
    /// <summary>What is wrong with the connection, or null when it works.</summary>
    Task<string?> TestConnectionAsync(string url, string apiKey, CancellationToken ct = default);
    Task ClearAllRequestsAsync(CancellationToken ct = default);
}
