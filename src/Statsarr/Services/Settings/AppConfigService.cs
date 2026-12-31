using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
using Statsarr.Helpers;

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
        var config = await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, ct);
        if (config == null)
        {
            config = new AppConfig { Id = 1 };
            db.AppConfigs.Add(config);
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("Created default application configuration.");
        }
        return config;
    }

    public async Task UpdateConfigAsync(AppConfig config, IReadOnlyCollection<string>? fields = null, CancellationToken ct = default)
    {
        bool Saves(string name) => fields == null || fields.Contains(name);

        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var stored = await db.AppConfigs.FindAsync([config.Id], ct);
        var changed = "";
        if (stored == null) db.AppConfigs.Add(config);
        else
        {
            if (Saves(nameof(AppConfig.TautulliUrl)) && stored.TautulliUrl != config.TautulliUrl) { stored.HistoryImported = false; stored.TautulliLastSync = null; }
            if (Saves(nameof(AppConfig.PlexUrl)) && stored.PlexUrl != config.PlexUrl) { stored.PlexLastSync = null; stored.PlexMachineId = null; }
            if (Saves(nameof(AppConfig.PlexToken)) && stored.PlexToken != config.PlexToken) stored.PlexLastError = null;
            if (Saves(nameof(AppConfig.SeerUrl)) && stored.SeerUrl != config.SeerUrl) stored.SeerLastSync = null;
            // Settings forms may have been open during a sync.
            foreach (var property in db.Entry(stored).Properties)
                if (Saves(property.Metadata.Name)
                    && !property.Metadata.Name.Contains("Last")
                    && !property.Metadata.Name.StartsWith("Matches", StringComparison.Ordinal)
                    && property.Metadata.Name is not ("HistoryImported" or nameof(AppConfig.PlexClientIdentifier) or nameof(AppConfig.PlexMachineId))
                    && property.Metadata.Name != "Id")
                    property.CurrentValue = db.Entry(config).Property(property.Metadata.Name).CurrentValue;
            changed = ChangedSettings.Of(db.Entry(stored));
            stored.MatchesStale = true;
            stored.MatchesRevision++;
        }
        await db.SaveChangesAsync(ct);
        if (changed.Length > 0) _logger.LogInformation("Settings changed: {Settings}", changed);
    }
}
