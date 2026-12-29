using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public interface ISonarrService
{
    Task SyncAllInstancesAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default);
    /// <summary>Reads only the episodes of shows that changed.</summary>
    Task RefreshAllInstancesAsync(CancellationToken ct = default);
    Task SyncInstanceAsync(int instanceId, bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default);
    Task<List<SonarrInstance>> GetInstancesAsync(CancellationToken ct = default);
    Task<List<SonarrSeriesRecord>> GetSeriesRecordsAsync(CancellationToken ct = default);
    Task<List<SonarrEpisodeRecord>> GetEpisodeRecordsForSeriesAsync(int instanceId, int seriesId, CancellationToken ct = default);
    Task<List<SonarrHistoryRecord>> GetHistoryRecordsForEpisodeAsync(int instanceId, int episodeId, CancellationToken ct = default);
    Task<List<SonarrEpisodeRecord>> GetEpisodeRecordsAsync(CancellationToken ct = default);
    Task<SonarrLookupResult> GetEpisodeFileLookupAsync(CancellationToken ct = default);
    Task AddInstanceAsync(SonarrInstance instance, CancellationToken ct = default);
    Task UpdateInstanceAsync(SonarrInstance instance, CancellationToken ct = default);
    Task DeleteInstanceAsync(int id, CancellationToken ct = default);
    /// <summary>What is wrong with the connection, or null when it works.</summary>
    Task<string?> TestConnectionAsync(string url, string apiKey, CancellationToken ct = default);
    Task ClearAllDataAsync(CancellationToken ct = default);
}
