using System.Threading;
using System.Threading.Tasks;

namespace Statsarr.Services;

public interface IQbittorrentService
{
    Task SyncInstanceTorrentsAsync(int instanceId, CancellationToken ct = default);
    Task<List<Statsarr.Data.QbittorrentInstance>> GetInstancesAsync(CancellationToken ct = default);
    Task<List<Statsarr.Data.TorrentRecord>> GetTorrentsAsync(CancellationToken ct = default);
}
