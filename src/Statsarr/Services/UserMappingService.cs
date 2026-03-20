using Microsoft.EntityFrameworkCore;
using Statsarr.Data;

namespace Statsarr.Services;

public class UserMappingService : IUserMappingService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;

    public UserMappingService(IDbContextFactory<AppDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory;
    }

    public async Task<List<UserMapping>> GetMappingsAsync()
    {
        using var db = await _dbContextFactory.CreateDbContextAsync();
        return await db.UserMappings.OrderBy(m => m.SeerUsername).ToListAsync();
    }

    public async Task AddMappingAsync(UserMapping mapping)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync();
        db.UserMappings.Add(mapping);
        await db.SaveChangesAsync();
    }

    public async Task DeleteMappingAsync(int id)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync();
        var mapping = await db.UserMappings.FindAsync(id);
        if (mapping != null)
        {
            db.UserMappings.Remove(mapping);
            await db.SaveChangesAsync();
        }
    }

    public async Task<string?> GetTautulliUserAsync(string seerUsername)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync();
        var mapping = await db.UserMappings.FirstOrDefaultAsync(m => m.SeerUsername == seerUsername);
        return mapping?.TautulliUsername;
    }
}
