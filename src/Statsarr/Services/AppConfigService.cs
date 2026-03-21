using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;

namespace Statsarr.Services;

public class AppConfigService : IAppConfigService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<AppConfigService> _logger;

    public AppConfigService(IDbContextFactory<AppDbContext> dbContextFactory, ILogger<AppConfigService> logger)
    {
        _dbContextFactory = dbContextFactory;
        _logger = logger;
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
            _logger.LogInformation("Created default application configuration.");
        }
        return config;
    }

    public async Task UpdateConfigAsync(AppConfig config, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        db.AppConfigs.Update(config);
        await db.SaveChangesAsync(ct);
        _logger.LogInformation("Application configuration updated.");
    }
}
