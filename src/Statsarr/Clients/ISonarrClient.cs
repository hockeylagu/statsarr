using System.Text.Json.Nodes;
using Statsarr.Models;

namespace Statsarr.Clients;

public interface ISonarrClient
{
    Task<List<SonarrSeriesResource>> GetSeriesAsync(string url, string apiKey, CancellationToken cancellationToken = default);
    /// <summary>One show with everything Sonarr says about it, because it has to go back whole to change it.</summary>
    Task<JsonObject> GetSeriesJsonAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default);
    Task UpdateSeriesAsync(string url, string apiKey, int seriesId, JsonObject series, CancellationToken cancellationToken = default);
    /// <summary>Deletes the show and its whole folder, with every file in it.</summary>
    Task DeleteSeriesAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default);
    /// <summary>Deletes these files. Their episodes stay in Sonarr.</summary>
    Task DeleteEpisodeFilesAsync(string url, string apiKey, IReadOnlyCollection<int> fileIds, CancellationToken cancellationToken = default);
    Task SetEpisodesMonitoredAsync(string url, string apiKey, IReadOnlyCollection<int> episodeIds, bool monitored, CancellationToken cancellationToken = default);
    Task<List<SonarrEpisodeResource>> GetEpisodesAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default);
    Task<SonarrHistoryResponse> GetHistoryAsync(string url, string apiKey, int page = 1, int pageSize = 100, CancellationToken cancellationToken = default);
    Task<List<SonarrHistoryResource>> GetSeriesHistoryAsync(string url, string apiKey, int seriesId, CancellationToken cancellationToken = default);
    Task<List<SonarrHistoryResource>> GetHistorySinceAsync(string url, string apiKey, DateTime sinceDate, CancellationToken cancellationToken = default);
    Task<SonarrSystemStatus?> GetSystemStatusAsync(string url, string apiKey, CancellationToken cancellationToken = default);
    Task<List<DiskSpaceResource>> GetDiskSpaceAsync(string url, string apiKey, CancellationToken cancellationToken = default);
}
