using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
using Statsarr.Clients;
using Statsarr.Models;

namespace Statsarr.Services;

public class PlexService : IPlexService
{
    private readonly IPlexClient _client;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<PlexService> _logger;

    public PlexService(
        IPlexClient client,
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<PlexService> logger)
    {
        _client = client;
        _dbContextFactory = dbContextFactory;
        _logger = logger;
    }

    public async Task<(string PinId, string Code, string ClientIdentifier)> GetOAuthPinAsync(CancellationToken ct = default)
    {
        return await _client.GetOAuthPinAsync(ct);
    }

    public async Task<string?> CheckOAuthPinAsync(string pinId, string clientIdentifier, CancellationToken ct = default)
    {
        return await _client.CheckOAuthPinAsync(pinId, clientIdentifier, ct);
    }

    public async Task SyncPlexDataAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        _logger.LogInformation("Starting synchronization for Plex...");

        using var db = _dbContextFactory.CreateDbContext();
        var config = await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, ct);

        if (config == null || string.IsNullOrEmpty(config.PlexUrl) || string.IsNullOrEmpty(config.PlexToken))
        {
            _logger.LogWarning("Plex configuration is missing or incomplete.");
            return;
        }

        try
        {
            progress?.Report(new SyncProgress { Operation = "Fetching libraries..." });
            var libraries = await _client.GetLibrariesAsync(config.PlexUrl, config.PlexToken, ct);
            var now = DateTime.UtcNow;

            // 1. Sync Libraries
            progress?.Report(new SyncProgress { Operation = "Syncing libraries...", Total = libraries.Count });
            var existingLibraries = await db.PlexLibraryRecords.ToDictionaryAsync(l => l.LibraryKey, ct);
            for (int i = 0; i < libraries.Count; i++)
            {
                var l = libraries[i];
                progress?.Report(new SyncProgress { Operation = "Syncing libraries...", Current = i + 1, Total = libraries.Count, Detail = l.Title });
                if (existingLibraries.TryGetValue(l.Id, out var existing))
                {
                    existing.Title = l.Title;
                    existing.Type = l.Type;
                    existing.LastUpdated = now;
                    existingLibraries.Remove(l.Id);
                }
                else
                {
                    db.PlexLibraryRecords.Add(new PlexLibraryRecord 
                    { 
                        LibraryKey = l.Id, 
                        Title = l.Title, 
                        Type = l.Type, 
                        LastUpdated = now 
                    });
                }
            }
            if (existingLibraries.Any()) db.PlexLibraryRecords.RemoveRange(existingLibraries.Values);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();

            // 2. Sync Movies
            int movieCount = 0;
            var movieLibraries = libraries.Where(l => l.Type.Equals("movie", StringComparison.OrdinalIgnoreCase)).ToList();
            for (int libIdx = 0; libIdx < movieLibraries.Count; libIdx++)
            {
                var lib = movieLibraries[libIdx];
                progress?.Report(new SyncProgress { Operation = $"Fetching movies from {lib.Title}...", Detail = lib.Title });
                var movies = await _client.GetMoviesAsync(config.PlexUrl, config.PlexToken, lib.Id, ct);
                movieCount += movies.Count;

                progress?.Report(new SyncProgress { Operation = $"Syncing movies from {lib.Title}...", Total = movies.Count, Detail = lib.Title });

                var movieKeys = movies.Select(m => m.PlexKey).ToHashSet();

                // Delete removed movies
                await db.PlexMovieRecords
                    .Where(m => m.LibraryKey == lib.Id && !movieKeys.Contains(m.PlexKey))
                    .ExecuteDeleteAsync(ct);

                // Find existing keys to determine insert vs update
                var existingKeys = await db.PlexMovieRecords
                    .Where(m => m.LibraryKey == lib.Id)
                    .Select(m => m.PlexKey)
                    .ToHashSetAsync(ct);

                var toInsert = movies.Where(m => !existingKeys.Contains(m.PlexKey)).ToList();
                var toUpdate = movies.Where(m => existingKeys.Contains(m.PlexKey)).ToList();

                // Insert in batches
                int processedInLib = 0;
                foreach (var chunk in toInsert.Chunk(1000))
                {
                    processedInLib += chunk.Length;
                    progress?.Report(new SyncProgress { Operation = $"Syncing movies from {lib.Title}...", Current = processedInLib, Total = movies.Count, Detail = $"Inserting {lib.Title}" });
                    var newRecords = chunk.Select(m => new PlexMovieRecord
                    {
                        PlexKey = m.PlexKey, Title = m.Title, Year = m.Year, TmdbId = m.TmdbId, ImdbId = m.ImdbId, AddedAt = m.AddedAt,
                        LibraryKey = lib.Id, LastUpdated = now,
                        MediaFiles = m.Media.Select(media => new PlexMovieFileRecord
                        {
                            FilePath = media.FilePath, Size = media.Size, Resolution = media.Resolution,
                            Duration = media.Duration, Bitrate = media.Bitrate, VideoCodec = media.VideoCodec,
                            AudioCodec = media.AudioCodec, Container = media.Container
                        }).ToList()
                    });
                    db.PlexMovieRecords.AddRange(newRecords);
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                }

                // Update in batches
                foreach (var chunk in toUpdate.Chunk(500))
                {
                    processedInLib += chunk.Length;
                    progress?.Report(new SyncProgress { Operation = $"Syncing movies from {lib.Title}...", Current = processedInLib, Total = movies.Count, Detail = $"Updating {lib.Title}" });
                    var chunkKeys = chunk.Select(m => m.PlexKey).ToHashSet();
                    var existingRecords = await db.PlexMovieRecords
                        .Include(m => m.MediaFiles)
                        .Where(m => m.LibraryKey == lib.Id && chunkKeys.Contains(m.PlexKey))
                        .ToListAsync(ct);

                    var lookup = chunk.ToDictionary(m => m.PlexKey);
                    foreach (var existing in existingRecords)
                    {
                        var m = lookup[existing.PlexKey];
                        existing.Title = m.Title;
                        existing.Year = m.Year;
                        existing.TmdbId = m.TmdbId;
                        existing.ImdbId = m.ImdbId;
                        existing.AddedAt = m.AddedAt;
                        existing.LastUpdated = now;

                        db.PlexMovieFileRecords.RemoveRange(existing.MediaFiles);
                        existing.MediaFiles = m.Media.Select(media => new PlexMovieFileRecord
                        {
                            FilePath = media.FilePath, Size = media.Size, Resolution = media.Resolution,
                            Duration = media.Duration, Bitrate = media.Bitrate, VideoCodec = media.VideoCodec,
                            AudioCodec = media.AudioCodec, Container = media.Container
                        }).ToList();
                    }
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                }
            }

            // 3. Sync Shows and Episodes
            int showCount = 0;
            var showLibraries = libraries.Where(l => l.Type.Equals("show", StringComparison.OrdinalIgnoreCase)).ToList();
            for (int libIdx = 0; libIdx < showLibraries.Count; libIdx++)
            {
                var lib = showLibraries[libIdx];
                progress?.Report(new SyncProgress { Operation = $"Fetching shows from {lib.Title}...", Detail = lib.Title });
                var shows = await _client.GetShowsAsync(config.PlexUrl, config.PlexToken, lib.Id, ct);
                showCount += shows.Count;
                var showKeys = shows.Select(s => s.PlexKey).ToHashSet();

                progress?.Report(new SyncProgress { Operation = $"Syncing shows from {lib.Title}...", Total = shows.Count, Detail = lib.Title });

                await db.PlexShowRecords
                    .Where(s => s.LibraryKey == lib.Id && !showKeys.Contains(s.PlexKey))
                    .ExecuteDeleteAsync(ct);

                var existingShowKeys = await db.PlexShowRecords
                    .Where(s => s.LibraryKey == lib.Id)
                    .Select(s => s.PlexKey)
                    .ToHashSetAsync(ct);
                
                var showsToInsert = shows.Where(s => !existingShowKeys.Contains(s.PlexKey)).ToList();
                var showsToUpdate = shows.Where(s => existingShowKeys.Contains(s.PlexKey)).ToList();

                foreach (var chunk in showsToInsert.Chunk(1000))
                {
                    db.PlexShowRecords.AddRange(chunk.Select(s => new PlexShowRecord
                    {
                        PlexKey = s.PlexKey, Title = s.Title, Year = s.Year, TvdbId = s.TvdbId, TmdbId = s.TmdbId, ImdbId = s.ImdbId, AddedAt = s.AddedAt,
                        LibraryKey = lib.Id, LastUpdated = now
                    }));
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                }

                foreach (var chunk in showsToUpdate.Chunk(1000))
                {
                    var chunkKeys = chunk.Select(s => s.PlexKey).ToHashSet();
                    var existingRecords = await db.PlexShowRecords
                        .Where(s => s.LibraryKey == lib.Id && chunkKeys.Contains(s.PlexKey))
                        .ToListAsync(ct);
                    
                    var lookup = chunk.ToDictionary(s => s.PlexKey);
                    int processedInLib = 0;
                    foreach (var existing in existingRecords)
                    {
                        processedInLib++;
                        if (processedInLib % 100 == 0) progress?.Report(new SyncProgress { Operation = $"Syncing shows from {lib.Title}...", Current = processedInLib, Total = shows.Count, Detail = existing.Title });
                        var s = lookup[existing.PlexKey];
                        existing.Title = s.Title;
                        existing.Year = s.Year;
                        existing.TvdbId = s.TvdbId;
                        existing.TmdbId = s.TmdbId;
                        existing.ImdbId = s.ImdbId;
                        existing.AddedAt = s.AddedAt;
                        existing.LastUpdated = now;
                    }
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                }

                // Sync Episodes for the library
                progress?.Report(new SyncProgress { Operation = $"Syncing episodes from {lib.Title}...", Detail = "Fetching..." });
                
                var thresholdDate = (forceFullSync ? DateTime.MinValue : config.PlexLastSync?.AddHours(-1)) ?? DateTime.MinValue;
                var allFetchedEpisodes = new List<PlexEpisode>();
                int start = 0;
                const int pageSize = 500;
                bool hasMoreEpisodes = true;
                bool fullEpisodesScan = false;

                while (hasMoreEpisodes)
                {
                    progress?.Report(new SyncProgress { Operation = $"Fetching episodes from {lib.Title}...", Detail = $"Offset: {start}" });
                    var chunk = await _client.GetEpisodesAsync(config.PlexUrl, config.PlexToken, lib.Id, start, pageSize, ct);
                    if (chunk == null || !chunk.Any())
                    {
                        fullEpisodesScan = true;
                        break;
                    }

                    allFetchedEpisodes.AddRange(chunk);
                    
                    if (chunk.Any(e => e.AddedAt < thresholdDate))
                    {
                        // We found old items, we can stop fetching since it's sorted by AddedAt DESC
                        hasMoreEpisodes = false;
                        fullEpisodesScan = false; 
                    }
                    else if (chunk.Count < pageSize)
                    {
                        hasMoreEpisodes = false;
                        fullEpisodesScan = true;
                    }
                    else
                    {
                        start += pageSize;
                    }
                }

                var episodeKeys = allFetchedEpisodes.Select(e => e.PlexKey).ToHashSet();

                if (fullEpisodesScan)
                {
                    progress?.Report(new SyncProgress { Operation = $"Cleaning up deleted episodes from {lib.Title}..." });
                    await db.PlexEpisodeRecords
                        .Where(e => e.LibraryKey == lib.Id && !episodeKeys.Contains(e.PlexKey))
                        .ExecuteDeleteAsync(ct);
                }

                var existingEpisodeKeys = await db.PlexEpisodeRecords
                    .Where(e => e.LibraryKey == lib.Id && episodeKeys.Contains(e.PlexKey))
                    .Select(e => e.PlexKey)
                    .ToHashSetAsync(ct);

                var epsToInsert = allFetchedEpisodes.Where(e => !existingEpisodeKeys.Contains(e.PlexKey)).ToList();
                var epsToUpdate = allFetchedEpisodes.Where(e => existingEpisodeKeys.Contains(e.PlexKey)).ToList();

                int epsProcessed = 0;
                foreach (var chunk in epsToInsert.Chunk(1000))
                {
                    epsProcessed += chunk.Length;
                    progress?.Report(new SyncProgress { Operation = $"Syncing episodes from {lib.Title}...", Current = epsProcessed, Total = allFetchedEpisodes.Count, Detail = $"Inserting {lib.Title}" });
                    var newRecords = chunk.Select(e => new PlexEpisodeRecord
                    {
                        PlexKey = e.PlexKey, ShowPlexKey = e.ShowPlexKey, Title = e.Title,
                        SeasonNumber = e.SeasonNumber, EpisodeNumber = e.EpisodeNumber,
                        AddedAt = e.AddedAt, LibraryKey = lib.Id, LastUpdated = now,
                        MediaFiles = e.Media.Select(media => new PlexEpisodeFileRecord
                        {
                            FilePath = media.FilePath, Size = media.Size, Resolution = media.Resolution,
                            Duration = media.Duration, Bitrate = media.Bitrate, VideoCodec = media.VideoCodec,
                            AudioCodec = media.AudioCodec, Container = media.Container
                        }).ToList()
                    });
                    db.PlexEpisodeRecords.AddRange(newRecords);
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                }

                foreach (var chunk in epsToUpdate.Chunk(500))
                {
                    epsProcessed += chunk.Length;
                    progress?.Report(new SyncProgress { Operation = $"Syncing episodes from {lib.Title}...", Current = epsProcessed, Total = allFetchedEpisodes.Count, Detail = $"Updating {lib.Title}" });
                    var chunkKeys = chunk.Select(e => e.PlexKey).ToHashSet();
                    var existingRecords = await db.PlexEpisodeRecords
                        .Include(e => e.MediaFiles)
                        .Where(e => e.LibraryKey == lib.Id && chunkKeys.Contains(e.PlexKey))
                        .ToListAsync(ct);

                    var lookup = chunk.ToDictionary(e => e.PlexKey);
                    foreach (var existing in existingRecords)
                    {
                        var e = lookup[existing.PlexKey];
                        existing.Title = e.Title;
                        existing.SeasonNumber = e.SeasonNumber;
                        existing.EpisodeNumber = e.EpisodeNumber;
                        existing.AddedAt = e.AddedAt;
                        existing.ShowPlexKey = e.ShowPlexKey;
                        existing.LastUpdated = now;

                        db.PlexEpisodeFileRecords.RemoveRange(existing.MediaFiles);
                        existing.MediaFiles = e.Media.Select(media => new PlexEpisodeFileRecord
                        {
                            FilePath = media.FilePath, Size = media.Size, Resolution = media.Resolution,
                            Duration = media.Duration, Bitrate = media.Bitrate, VideoCodec = media.VideoCodec,
                            AudioCodec = media.AudioCodec, Container = media.Container
                        }).ToList();
                    }
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                }
            }

            var currentConfig = await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, ct);
            if (currentConfig != null)
            {
                currentConfig.PlexLastAttempt = DateTime.UtcNow;
                currentConfig.PlexLastError = null;
                currentConfig.PlexLastSync = now;
                await db.SaveChangesAsync(ct);
            }
            
            _logger.LogInformation("Successfully synced Plex: {LibraryCount} libraries, {MovieCount} movies, {ShowCount} shows.",
                libraries.Count, movieCount, showCount);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Error during Plex synchronization.");
            if (!ct.IsCancellationRequested)
            {
                // Persist failure independently of any uncommitted, partially imported data.
                using var failedDb = _dbContextFactory.CreateDbContext();
                var failed = await failedDb.AppConfigs.FirstOrDefaultAsync();
                if (failed != null)
                {
                    failed.PlexLastAttempt = DateTime.UtcNow;
                    failed.PlexLastError = ex.GetType().Name;
                    await failedDb.SaveChangesAsync();
                }
            }
            throw;
        }
    }

    public async Task<List<PlexLibraryRecord>> GetLibraryRecordsAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.PlexLibraryRecords.AsNoTracking().ToListAsync(ct);
    }

    public async Task<List<PlexMovieRecord>> GetMovieRecordsAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.PlexMovieRecords
            .Include(m => m.MediaFiles)
            .AsNoTracking()
            .ToListAsync(ct);
    }

    public async Task<List<PlexShowRecord>> GetShowRecordsAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.PlexShowRecords.AsNoTracking().ToListAsync(ct);
    }

    public async Task<List<PlexEpisodeRecord>> GetEpisodeRecordsAsync(string? showPlexKey = null, CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        var query = db.PlexEpisodeRecords
            .Include(e => e.MediaFiles)
            .AsNoTracking();

        if (!string.IsNullOrEmpty(showPlexKey))
        {
            query = query.Where(e => e.ShowPlexKey == showPlexKey);
        }

        return await query
            .OrderBy(e => e.SeasonNumber)
            .ThenBy(e => e.EpisodeNumber)
            .ToListAsync(ct);
    }

    public async Task<bool> TestConnectionAsync(string url, string token, CancellationToken ct = default)
    {
        try
        {
            var user = await _client.GetPlexUserAsync(url, token, ct);
            return user != null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error testing Plex connection for URL: {Url}", url);
            return false;
        }
    }

    public async Task ClearAllPlexDataAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        await db.PlexLibraryRecords.ExecuteDeleteAsync(ct);
        await db.PlexMovieFileRecords.ExecuteDeleteAsync(ct);
        await db.PlexMovieRecords.ExecuteDeleteAsync(ct);
        await db.PlexShowRecords.ExecuteDeleteAsync(ct);
        await db.PlexEpisodeFileRecords.ExecuteDeleteAsync(ct);
        await db.PlexEpisodeRecords.ExecuteDeleteAsync(ct);
        _logger.LogInformation("Successfully cleared all Plex data from the database.");
    }
}
