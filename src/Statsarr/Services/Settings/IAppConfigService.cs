using Statsarr.Data;

namespace Statsarr.Services;

public interface IAppConfigService
{
    Task<AppConfig> GetConfigAsync(CancellationToken ct = default);
    /// <summary>Saves the settings, or only those in <paramref name="fields"/>.</summary>
    Task UpdateConfigAsync(AppConfig config, IReadOnlyCollection<string>? fields = null, CancellationToken ct = default);
}
