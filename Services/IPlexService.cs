using System.Threading;
using System.Threading.Tasks;
using Statsarr.Models;
using Statsarr.Data;

namespace Statsarr.Services;

public interface IPlexService
{
    Task SyncPlexDataAsync(CancellationToken ct = default);
    Task<List<PlexLibraryRecord>> GetLibraryRecordsAsync(CancellationToken ct = default);
    Task<List<PlexMovieRecord>> GetMovieRecordsAsync(CancellationToken ct = default);
    Task<List<PlexShowRecord>> GetShowRecordsAsync(CancellationToken ct = default);
    Task<List<PlexEpisodeRecord>> GetEpisodeRecordsAsync(string? showPlexKey = null, CancellationToken ct = default);
    Task ClearAllPlexDataAsync(CancellationToken ct = default);
}
