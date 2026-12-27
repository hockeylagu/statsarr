using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;

namespace Statsarr.Services;

public class ManualMatchService : IManualMatchService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<ManualMatchService> _logger;
    private readonly IMatchStore? _matchStore;

    public ManualMatchService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<ManualMatchService> logger,
        IMatchStore? matchStore = null)
    {
        _dbContextFactory = dbContextFactory;
        _logger = logger;
        _matchStore = matchStore;
    }

    public async Task<List<ManualMatch>> GetManualMatchesAsync(CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        return await db.ManualMatches.AsNoTracking().ToListAsync(ct);
    }

    public async Task SaveManualMatchAsync(ManualMatch match, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var existing = await db.ManualMatches.FirstOrDefaultAsync(m => m.FileName == match.FileName, ct);

        if (existing != null)
        {
            existing.RadarrMovieId = match.RadarrMovieId;
            existing.RadarrInstanceId = match.RadarrInstanceId;
            existing.SonarrSeriesId = match.SonarrSeriesId;
            existing.SonarrEpisodeId = match.SonarrEpisodeId;
            existing.SonarrEpisodeId2 = match.SonarrEpisodeId2;
            existing.SonarrInstanceId = match.SonarrInstanceId;
            existing.PlexKey = match.PlexKey;
            existing.TorrentHash = match.TorrentHash;
            existing.LastUpdated = DateTime.UtcNow;
            db.ManualMatches.Update(existing);
            _logger.LogInformation("Updated manual match for file {FileName}.", match.FileName);
        }
        else
        {
            match.CreatedAt = DateTime.UtcNow;
            match.LastUpdated = DateTime.UtcNow;
            db.ManualMatches.Add(match);
            _logger.LogInformation("Created manual match for file {FileName}.", match.FileName);
        }

        await db.SaveChangesAsync(ct);
        if (_matchStore != null) await _matchStore.MarkStaleAsync(ct);
    }

    public async Task DeleteManualMatchAsync(int id, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var match = await db.ManualMatches.FindAsync(new object[] { id }, ct);
        if (match != null)
        {
            var fileName = match.FileName;
            db.ManualMatches.Remove(match);
            await db.SaveChangesAsync(ct);
            if (_matchStore != null) await _matchStore.MarkStaleAsync(ct);
            _logger.LogInformation("Deleted manual match for file {FileName}.", fileName);
        }
    }
}
