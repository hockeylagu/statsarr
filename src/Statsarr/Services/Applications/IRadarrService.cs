using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public interface IRadarrService
{
    Task SyncAllInstancesAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default);
    Task SyncInstanceAsync(int instanceId, bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default);
    Task<List<RadarrInstance>> GetInstancesAsync(CancellationToken ct = default);
    Task<List<RadarrMovieRecord>> GetMovieRecordsAsync(CancellationToken ct = default);
    Task<List<RadarrHistoryRecord>> GetHistoryRecordsForMovieAsync(int instanceId, int movieId, CancellationToken ct = default);
    Task AddInstanceAsync(RadarrInstance instance, CancellationToken ct = default);
    Task UpdateInstanceAsync(RadarrInstance instance, CancellationToken ct = default);
    Task DeleteInstanceAsync(int id, CancellationToken ct = default);
    /// <summary>What is wrong with the connection, or null when it works.</summary>
    Task<string?> TestConnectionAsync(string url, string apiKey, CancellationToken ct = default);
    Task<RadarrLookupResult> GetMovieFileLookupAsync(CancellationToken ct = default);
    Task ClearAllMoviesAsync(CancellationToken ct = default);
}
