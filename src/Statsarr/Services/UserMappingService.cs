using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;

namespace Statsarr.Services;

public class UserMappingService : IUserMappingService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<UserMappingService> _logger;
    private readonly IMatchStore? _matchStore;

    public UserMappingService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<UserMappingService> logger,
        IMatchStore? matchStore = null)
    {
        _dbContextFactory = dbContextFactory;
        _logger = logger;
        _matchStore = matchStore;
    }

    public async Task<List<UserMapping>> GetMappingsAsync()
    {
        using var db = await _dbContextFactory.CreateDbContextAsync();
        return await db.UserMappings.AsNoTracking().OrderBy(m => m.SeerUsername).ToListAsync();
    }

    public async Task AddMappingAsync(UserMapping mapping)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync();
        db.UserMappings.Add(mapping);
        await db.SaveChangesAsync();
        if (_matchStore != null) await _matchStore.MarkStaleAsync();
        _logger.LogInformation("Added user mapping for Seer user {SeerUser} to Tautulli user {TautulliUser}.", mapping.SeerUsername, mapping.TautulliUsername);
    }

    public async Task DeleteMappingAsync(int id)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync();
        var mapping = await db.UserMappings.FindAsync(id);
        if (mapping != null)
        {
            var seerUser = mapping.SeerUsername;
            db.UserMappings.Remove(mapping);
            await db.SaveChangesAsync();
            if (_matchStore != null) await _matchStore.MarkStaleAsync();
            _logger.LogInformation("Deleted user mapping for Seer user {SeerUser}.", seerUser);
        }
    }

    public async Task<string?> GetTautulliUserAsync(string seerUsername)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync();
        var mapping = await db.UserMappings.FirstOrDefaultAsync(m => m.SeerUsername == seerUsername);
        return mapping?.TautulliUsername;
    }
}
