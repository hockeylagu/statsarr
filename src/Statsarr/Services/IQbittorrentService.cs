using Statsarr.Models;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Statsarr.Services;

public interface IQbittorrentService
{
    Task SyncInstanceTorrentsAsync(int instanceId, CancellationToken ct = default);
    Task<List<Statsarr.Data.QbittorrentInstance>> GetInstancesAsync(CancellationToken ct = default);
    Task<List<Statsarr.Data.TorrentRecord>> GetTorrentsAsync(CancellationToken ct = default);
    Task<List<QbitFile>> GetTorrentFilesAsync(int instanceId, string hash, CancellationToken ct = default);
    Task<List<Statsarr.Data.TorrentFileRecord>> GetTorrentFileRecordsAsync(CancellationToken ct = default);
}
