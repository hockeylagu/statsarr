using Statsarr.Models;

namespace Statsarr.Clients;

public interface ISeerClient
{
    Task<SeerRequestPage> GetRequestsAsync(string url, string apiKey, int skip = 0, int take = 100, CancellationToken ct = default);
}
