using Statsarr.Data;

namespace Statsarr.Services;

public interface IManualMatchService
{
    Task<List<ManualMatch>> GetManualMatchesAsync(CancellationToken ct = default);
    Task SaveManualMatchAsync(ManualMatch match, CancellationToken ct = default);
    Task DeleteManualMatchAsync(int id, CancellationToken ct = default);
}
