using Statsarr.Models;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Statsarr.Services;

public interface IQbittorrentService
{
    Task SyncInstanceTorrentsAsync(int instanceId, bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default);
    Task<List<Statsarr.Data.QbittorrentInstance>> GetInstancesAsync(CancellationToken ct = default);
    Task SyncAllInstancesAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default);
    Task AddInstanceAsync(Statsarr.Data.QbittorrentInstance instance, CancellationToken ct = default);
    Task UpdateInstanceAsync(Statsarr.Data.QbittorrentInstance instance, CancellationToken ct = default);
    Task DeleteInstanceAsync(int id, CancellationToken ct = default);
    /// <summary>What is wrong with the connection, or null when it works.</summary>
    Task<string?> TestConnectionAsync(string url, string username, string password, CancellationToken ct = default);
    Task ClearAllDataAsync(CancellationToken ct = default);
    Task<List<Statsarr.Data.TorrentRecord>> GetTorrentsAsync(CancellationToken ct = default);
    Task<List<QbitFile>> GetTorrentFilesAsync(int instanceId, string hash, CancellationToken ct = default);
    Task<List<Statsarr.Data.TorrentFileRecord>> GetTorrentFileRecordsAsync(CancellationToken ct = default);
}
