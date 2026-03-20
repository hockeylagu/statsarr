using Microsoft.EntityFrameworkCore;
using Statsarr.Data;

namespace Statsarr.Services;

public class AppConfigService : IAppConfigService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;

    public AppConfigService(IDbContextFactory<AppDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory;
    }

    public async Task<AppConfig> GetConfigAsync(CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var config = await db.AppConfigs.FirstOrDefaultAsync(ct);
        if (config == null)
        {
            config = new AppConfig { Id = 1 };
            db.AppConfigs.Add(config);
            await db.SaveChangesAsync(ct);
        }
        return config;
    }

    public async Task UpdateConfigAsync(AppConfig config, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        db.AppConfigs.Update(config);
        await db.SaveChangesAsync(ct);
    }
}
