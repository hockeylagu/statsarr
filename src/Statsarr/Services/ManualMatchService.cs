using Microsoft.EntityFrameworkCore;
using Statsarr.Data;

namespace Statsarr.Services;

public class ManualMatchService : IManualMatchService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;

    public ManualMatchService(IDbContextFactory<AppDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory;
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
        }
        else
        {
            match.CreatedAt = DateTime.UtcNow;
            match.LastUpdated = DateTime.UtcNow;
            db.ManualMatches.Add(match);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteManualMatchAsync(int id, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var match = await db.ManualMatches.FindAsync(new object[] { id }, ct);
        if (match != null)
        {
            db.ManualMatches.Remove(match);
            await db.SaveChangesAsync(ct);
        }
    }
}
