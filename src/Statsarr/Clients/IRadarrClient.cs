using Statsarr.Models;

namespace Statsarr.Clients;

public interface IRadarrClient
{
    Task<List<RadarrMovieResource>> GetMoviesAsync(string url, string apiKey, CancellationToken cancellationToken = default);
    Task<RadarrMovieResource> GetMovieAsync(string url, string apiKey, int movieId, CancellationToken cancellationToken = default);
    Task SetMonitoredAsync(string url, string apiKey, int movieId, bool monitored, CancellationToken cancellationToken = default);
    Task<RadarrHistoryResponse> GetHistoryAsync(string url, string apiKey, int page = 1, int pageSize = 100, CancellationToken cancellationToken = default);
    Task<List<RadarrHistoryResource>> GetHistorySinceAsync(string url, string apiKey, DateTime sinceDate, CancellationToken cancellationToken = default);
    Task<RadarrSystemStatus?> GetSystemStatusAsync(string url, string apiKey, CancellationToken cancellationToken = default);
    /// <summary>When Radarr next looks in the folders of all movies. Null when it is set not to.</summary>
    Task<DateTime?> GetNextRescanAsync(string url, string apiKey, CancellationToken cancellationToken = default);
    Task<List<DiskSpaceResource>> GetDiskSpaceAsync(string url, string apiKey, CancellationToken cancellationToken = default);
}
