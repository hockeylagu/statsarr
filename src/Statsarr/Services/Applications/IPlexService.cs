using System.Threading;
using System.Threading.Tasks;
using Statsarr.Models;
using Statsarr.Data;

namespace Statsarr.Services;

public interface IPlexService
{
    Task SyncPlexDataAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default);
    Task<List<PlexLibraryRecord>> GetLibraryRecordsAsync(CancellationToken ct = default);
    Task<List<PlexMovieRecord>> GetMovieRecordsAsync(CancellationToken ct = default);
    Task<List<PlexShowRecord>> GetShowRecordsAsync(CancellationToken ct = default);
    Task<List<PlexEpisodeRecord>> GetEpisodeRecordsAsync(string? showPlexKey = null, CancellationToken ct = default);
    Task<(string PinId, string Code, string ClientIdentifier)> GetOAuthPinAsync(CancellationToken ct = default);
    Task<string?> CheckOAuthPinAsync(string pinId, string clientIdentifier, CancellationToken ct = default);
    Task<bool> TestConnectionAsync(string url, string token, CancellationToken ct = default);
    Task ClearAllPlexDataAsync(CancellationToken ct = default);
}
