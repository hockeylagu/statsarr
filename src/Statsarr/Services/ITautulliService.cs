using Statsarr.Data;
using Statsarr.Models;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Statsarr.Services;

public interface ITautulliService
{
    Task SyncHistoryAsync(bool fullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<List<TautulliHistoryRecord>> GetHistoryRecordsAsync(CancellationToken cancellationToken = default);
    Task<bool> TestConnectionAsync(string url, string apiKey, CancellationToken ct = default);
    Task ClearAllHistoryAsync(CancellationToken cancellationToken = default);
}
