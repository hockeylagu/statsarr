using Statsarr.Helpers;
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
        }
        else
        {
            match.CreatedAt = DateTime.UtcNow;
            match.LastUpdated = DateTime.UtcNow;
            db.ManualMatches.Add(match);
        }

        await db.SaveChangesAsync(ct);
        _logger.LogInformation("Matched by hand: {FileName} with {Match}", match.FileName, await DescribeAsync(db, match, ct));
        if (_matchStore != null) await _matchStore.MarkStaleAsync(ct);
    }

    private static async Task<string> DescribeAsync(AppDbContext db, ManualMatch match, CancellationToken ct)
    {
        var parts = new List<string>();
        if (match.RadarrMovieId is { } movie)
            parts.Add("Radarr " + (await db.RadarrMovieRecords.Where(m => m.RadarrMovieId == movie && m.RadarrInstanceId == match.RadarrInstanceId).Select(m => m.Title).FirstOrDefaultAsync(ct) ?? $"movie {movie}"));
        if (match.SonarrSeriesId is { } series)
        {
            var title = await db.SonarrSeriesRecords.Where(s => s.SonarrSeriesId == series && s.SonarrInstanceId == match.SonarrInstanceId).Select(s => s.Title).FirstOrDefaultAsync(ct) ?? $"series {series}";
            var episodes = await db.SonarrEpisodeRecords.Where(e => e.Series!.SonarrInstanceId == match.SonarrInstanceId && e.Series.SonarrSeriesId == series
                    && (e.SonarrEpisodeId == match.SonarrEpisodeId || e.SonarrEpisodeId == match.SonarrEpisodeId2))
                .OrderBy(e => e.EpisodeNumber).Select(e => new { e.SeasonNumber, e.EpisodeNumber }).ToListAsync(ct);
            parts.Add(string.Join(" ", episodes.Select(e => FormattingHelper.Episode(e.SeasonNumber, e.EpisodeNumber)).Prepend("Sonarr " + title)));
        }
        if (!string.IsNullOrEmpty(match.PlexKey))
            parts.Add("Plex " + (await db.PlexMovieRecords.Where(m => m.PlexKey == match.PlexKey).Select(m => m.Title).FirstOrDefaultAsync(ct)
                ?? await db.PlexEpisodeRecords.Where(e => e.PlexKey == match.PlexKey).Select(e => e.Title).FirstOrDefaultAsync(ct) ?? match.PlexKey));
        if (!string.IsNullOrEmpty(match.TorrentHash))
            parts.Add("qBittorrent " + (await db.TorrentRecords.Where(t => t.Hash == match.TorrentHash).Select(t => t.Name).FirstOrDefaultAsync(ct) ?? match.TorrentHash));
        return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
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
            _logger.LogInformation("Removed the match by hand of {FileName}", fileName);
        }
    }
}
