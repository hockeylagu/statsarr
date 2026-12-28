using System.Threading;
using System.Threading.Tasks;
using Statsarr.Models;
using Statsarr.Data;

namespace Statsarr.Services;

/// <summary>A pending Plex sign-in: the PIN to poll and the page the user opens to approve it.</summary>
public record PlexSignIn(string PinId, string AuthUrl);

public interface IPlexService
{
    Task SyncPlexDataAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default);
    /// <summary>Reads only the libraries that changed since they were last read.</summary>
    Task RefreshAsync(CancellationToken ct = default);
    Task<List<PlexLibraryRecord>> GetLibraryRecordsAsync(CancellationToken ct = default);
    Task<List<PlexMovieRecord>> GetMovieRecordsAsync(CancellationToken ct = default);
    Task<List<PlexShowRecord>> GetShowRecordsAsync(CancellationToken ct = default);
    Task<List<PlexEpisodeRecord>> GetEpisodeRecordsAsync(string? showPlexKey = null, CancellationToken ct = default);
    Task<PlexSignIn> StartSignInAsync(CancellationToken ct = default);
    /// <summary>Returns the token once the user has approved the sign-in, otherwise null.</summary>
    Task<string?> CheckSignInAsync(string pinId, string serverUrl, CancellationToken ct = default);
    /// <summary>Returns null when the server accepts the token, otherwise the reason it failed.</summary>
    Task<string?> TestConnectionAsync(string url, string token, CancellationToken ct = default);
    Task ClearAllPlexDataAsync(CancellationToken ct = default);
}
