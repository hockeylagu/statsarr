using Statsarr.Data;
using Statsarr.Models;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Statsarr.Services;

public interface ITautulliService
{
    Task SyncHistoryAsync(IProgress<SyncProgress>? progress = null, CancellationToken cancellationToken = default);
    /// <summary>Reads only the newest plays, unless there are more new ones than that.</summary>
    Task RefreshAsync(CancellationToken cancellationToken = default);
    Task<List<TautulliHistoryRecord>> GetHistoryRecordsAsync(CancellationToken cancellationToken = default);
    /// <summary>What is wrong with the connection, or null when it works.</summary>
    Task<string?> TestConnectionAsync(string url, string apiKey, CancellationToken ct = default);
    Task ClearAllHistoryAsync(CancellationToken cancellationToken = default);
}
