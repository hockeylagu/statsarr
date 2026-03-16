using Statsarr.Data;

namespace Statsarr.Services;

public interface IRadarrService
{
    Task SyncAllInstancesAsync(CancellationToken ct = default);
    Task SyncInstanceAsync(int instanceId, CancellationToken ct = default);
    Task<List<RadarrInstance>> GetInstancesAsync(CancellationToken ct = default);
    Task<List<RadarrMovieRecord>> GetMovieRecordsAsync(CancellationToken ct = default);
    Task<List<RadarrHistoryRecord>> GetHistoryRecordsForMovieAsync(int instanceId, int movieId, CancellationToken ct = default);
    Task ClearAllMoviesAsync(CancellationToken ct = default);
}
