using Statsarr.Data;

namespace Statsarr.Services;

public interface ISonarrService
{
    Task SyncAllInstancesAsync(CancellationToken ct = default);
    Task SyncInstanceAsync(int instanceId, CancellationToken ct = default);
    Task<List<SonarrInstance>> GetInstancesAsync(CancellationToken ct = default);
    Task<List<SonarrSeriesRecord>> GetSeriesRecordsAsync(CancellationToken ct = default);
    Task<List<SonarrEpisodeRecord>> GetEpisodeRecordsForSeriesAsync(int instanceId, int seriesId, CancellationToken ct = default);
    Task<List<SonarrHistoryRecord>> GetHistoryRecordsForEpisodeAsync(int instanceId, int episodeId, CancellationToken ct = default);
    Task ClearAllSonarrDataAsync(CancellationToken ct = default);
}
