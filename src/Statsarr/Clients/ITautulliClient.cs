using System.Threading;
using System.Threading.Tasks;
using Statsarr.Models;

namespace Statsarr.Clients;

public interface ITautulliClient
{
    Task<TautulliHistoryData?> GetHistoryAsync(string url, string apiKey, int start = 0, int length = 100, Dictionary<string, string>? extraParameters = null, CancellationToken cancellationToken = default);
    /// <summary>Throws when the app can't be used like this.</summary>
    Task TestConnectionAsync(string url, string apiKey, CancellationToken cancellationToken = default);
}
