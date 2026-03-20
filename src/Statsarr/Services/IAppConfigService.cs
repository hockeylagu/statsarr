using Statsarr.Data;

namespace Statsarr.Services;

public interface IAppConfigService
{
    Task<AppConfig> GetConfigAsync(CancellationToken ct = default);
    Task UpdateConfigAsync(AppConfig config, CancellationToken ct = default);
}
