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
    Task<List<PlexEpisodeRecord>> GetEpisodeRecordsAsync(CancellationToken ct = default);
    Task<List<EnrichedPlexMovie>> GetEnrichedMoviesAsync(CancellationToken ct = default);
    Task<List<EnrichedPlexEpisode>> GetEnrichedEpisodesForShowAsync(string showPlexKey, CancellationToken ct = default);
}
