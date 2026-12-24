using Statsarr.Models;

namespace Statsarr.Clients;

public interface ISonarrClient
{
    Task<List<SonarrSeriesResource>> GetSeriesAsync(string url, string apiKey, CancellationToken cancellationToken = default);
    Task<List<SonarrEpisodeResource>> GetEpisodesAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default);
    Task<SonarrHistoryResponse> GetHistoryAsync(string url, string apiKey, int page = 1, int pageSize = 100, CancellationToken cancellationToken = default);
    Task<List<SonarrHistoryResource>> GetSeriesHistoryAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default);
    Task<List<SonarrHistoryResource>> GetHistorySinceAsync(string url, string apiKey, DateTime sinceDate, CancellationToken cancellationToken = default);
    Task<SonarrSeriesResource?> GetSeriesByIdAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default);
    Task<SonarrSystemStatus?> GetSystemStatusAsync(string url, string apiKey, CancellationToken cancellationToken = default);
    Task<List<DiskSpaceResource>> GetDiskSpaceAsync(string url, string apiKey, CancellationToken cancellationToken = default);
}
