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

    public async Task<string?> GetDisplayNameAsync(string tautulliUser)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync();
        var user = tautulliUser.Trim().ToLower();
        return (await db.TautulliHistoryRecords.AsNoTracking().Where(h => h.User.ToLower() == user).OrderByDescending(h => h.WatchedAt).FirstOrDefaultAsync())?.Viewer;
    }

    public async Task<UserNames> GetNamesAsync()
    {
        using var db = await _dbContextFactory.CreateDbContextAsync();
        var viewers = Names(await db.TautulliHistoryRecords.Select(h => h.User).Distinct().ToListAsync());
        var requests = await db.SeerRequestRecords.Select(r => new { r.RequestedByUsername, r.PlexUsername }).Distinct().ToListAsync();
        var requesters = Names(requests.Select(r => r.RequestedByUsername));
        // The same name as the cleanup score looks for.
        var found = requests.Where(r => viewers.Contains((string.IsNullOrWhiteSpace(r.PlexUsername) ? r.RequestedByUsername : r.PlexUsername).Trim(), StringComparer.OrdinalIgnoreCase))
            .Select(r => r.RequestedByUsername.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unmatched = viewers.Count == 0 ? [] : requesters.Where(r => !found.Contains(r)).ToList();
        return new([.. requesters.OrderBy(r => unmatched.Contains(r) ? 0 : 1)], viewers, unmatched);
    }

    private static List<string> Names(IEnumerable<string> names) =>
        [.. names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)];

    public async Task<bool> AddMappingAsync(UserMapping mapping)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync();
        var linked = await db.UserMappings.Select(m => m.SeerUsername).ToListAsync();
        if (linked.Contains(mapping.SeerUsername, StringComparer.OrdinalIgnoreCase)) return false;
        db.UserMappings.Add(mapping);
        await db.SaveChangesAsync();
        if (_matchStore != null) await _matchStore.MarkStaleAsync();
        _logger.LogInformation("Added user mapping for Seer user {SeerUser} to Tautulli user {TautulliUser}.", mapping.SeerUsername, mapping.TautulliUsername);
        return true;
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
