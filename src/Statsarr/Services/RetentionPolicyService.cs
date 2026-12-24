using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public class RetentionPolicyService : IRetentionPolicyService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IMediaMatchCache? _matchCache;

    public RetentionPolicyService(IDbContextFactory<AppDbContext> dbContextFactory, IMediaMatchCache? matchCache = null)
    {
        _dbContextFactory = dbContextFactory;
        _matchCache = matchCache;
    }

    public async Task<List<RetentionPolicyRecord>> GetPoliciesAsync(CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        return await db.RetentionPolicies.AsNoTracking().OrderBy(p => p.Title).ToListAsync(ct);
    }

    public async Task SetPolicyAsync(
        MatchedMediaEntry entry,
        RetentionPolicyType policy,
        DateOnly? keepUntilDate = null,
        string? notes = null,
        CancellationToken ct = default)
    {
        var stableKey = ResolveStableKey(entry);
        var mediaType = ResolveMediaType(entry);
        var title = ResolveDisplayTitle(entry);

        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var existing = await db.RetentionPolicies.FirstOrDefaultAsync(p => p.StableKey == stableKey, ct);

        if (policy == RetentionPolicyType.Standard && string.IsNullOrWhiteSpace(notes))
        {
            if (existing != null)
            {
                db.RetentionPolicies.Remove(existing);
                await db.SaveChangesAsync(ct);
                _matchCache?.Invalidate();
            }
            return;
        }

        if (existing != null)
        {
            existing.Policy = policy;
            existing.KeepUntilDate = policy == RetentionPolicyType.KeepUntilDate ? keepUntilDate : null;
            existing.Notes = notes;
            existing.Title = title;
            existing.MediaType = mediaType;
            existing.UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            db.RetentionPolicies.Add(new RetentionPolicyRecord
            {
                StableKey = stableKey,
                MediaType = mediaType,
                Title = title,
                Policy = policy,
                KeepUntilDate = policy == RetentionPolicyType.KeepUntilDate ? keepUntilDate : null,
                Notes = notes,
                UpdatedAt = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync(ct);
        _matchCache?.Invalidate();
    }

    public async Task DeletePolicyAsync(string stableKey, CancellationToken ct = default)
    {
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var existing = await db.RetentionPolicies.FirstOrDefaultAsync(p => p.StableKey == stableKey, ct);
        if (existing != null)
        {
            db.RetentionPolicies.Remove(existing);
            await db.SaveChangesAsync(ct);
            _matchCache?.Invalidate();
        }
    }

    public string ResolveStableKey(MatchedMediaEntry entry)
    {
        // Series-level identity covers all existing & future seasons and specials
        var series = entry.SonarrSeries ?? entry.SonarrEpisode?.Series;
        if (series != null && series.TvdbId > 0)
            return $"tvdb:{series.TvdbId}";

        if (entry.PlexEpisode != null && !string.IsNullOrWhiteSpace(entry.PlexEpisode.ShowPlexKey))
            return $"plex-show:{entry.PlexEpisode.ShowPlexKey}";

        if (entry.RadarrMovie != null && entry.RadarrMovie.TmdbId > 0)
            return $"tmdb:{entry.RadarrMovie.TmdbId}";

        if (entry.PlexMovie != null && entry.PlexMovie.TmdbId.HasValue && entry.PlexMovie.TmdbId.Value > 0)
            return $"tmdb:{entry.PlexMovie.TmdbId.Value}";

        if (entry.PlexMovie != null && !string.IsNullOrWhiteSpace(entry.PlexMovie.PlexKey))
            return $"plex-movie:{entry.PlexMovie.PlexKey}";

        if (entry.Torrent != null && !string.IsNullOrWhiteSpace(entry.Torrent.Hash))
            return $"torrent:{entry.Torrent.Hash.ToLowerInvariant()}";

        return $"file:{entry.FileName.ToLowerInvariant()}";
    }

    public string ResolveMediaType(MatchedMediaEntry entry)
    {
        if (entry.SonarrSeries != null || entry.SonarrEpisode != null || entry.PlexEpisode != null || entry.IsSeasonGroup)
            return "series";

        if (entry.RadarrMovie != null || entry.PlexMovie != null)
            return "movie";

        return "file";
    }

    private static string ResolveDisplayTitle(MatchedMediaEntry entry)
    {
        var series = entry.SonarrSeries ?? entry.SonarrEpisode?.Series;
        if (series != null && !string.IsNullOrWhiteSpace(series.Title))
            return series.Title;
        if (entry.RadarrMovie != null && !string.IsNullOrWhiteSpace(entry.RadarrMovie.Title))
            return entry.RadarrMovie.Title;
        if (entry.PlexMovie != null && !string.IsNullOrWhiteSpace(entry.PlexMovie.Title))
            return entry.PlexMovie.Title;
        return entry.FileName;
    }
}
