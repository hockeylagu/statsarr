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

    public async Task SyncPlexDataAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Starting Plex data synchronization...");

        using var db = _dbContextFactory.CreateDbContext();
        var config = await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, ct);

        if (config == null || string.IsNullOrEmpty(config.PlexUrl) || string.IsNullOrEmpty(config.PlexToken))
        {
            _logger.LogWarning("Plex configuration is missing or incomplete in AppConfig.");
            return;
        }

        try
        {
            var libraries = await _client.GetLibrariesAsync(config.PlexUrl, config.PlexToken, ct);
            var now = DateTime.UtcNow;

            var libraryRecords = libraries.Select(l => new PlexLibraryRecord
            {
                LibraryKey = l.Id,
                Title = l.Title,
                Type = l.Type,
                LastUpdated = now
            }).ToList();

            var movieRecords = new List<PlexMovieRecord>();
            var showRecords = new List<PlexShowRecord>();
            var episodeRecords = new List<PlexEpisodeRecord>();

            foreach (var lib in libraries)
            {
                if (lib.Type.Equals("movie", StringComparison.OrdinalIgnoreCase))
                {
                    var movies = await _client.GetMoviesAsync(config.PlexUrl, config.PlexToken, lib.Id, ct);
                    movieRecords.AddRange(movies.Select(m => new PlexMovieRecord
                    {
                        PlexKey = m.PlexKey,
                        Title = m.Title,
                        Year = m.Year,
                        AddedAt = m.AddedAt,
                        LibraryKey = lib.Id,
                        LastUpdated = now,
                        MediaFiles = m.Media.Select(media => new PlexMovieFileRecord
                        {
                            FilePath = media.FilePath,
                            Size = media.Size,
                            Resolution = media.Resolution,
                            Duration = media.Duration,
                            Bitrate = media.Bitrate,
                            VideoCodec = media.VideoCodec,
                            AudioCodec = media.AudioCodec,
                            Container = media.Container
                        }).ToList()
                    }));
                }
                else if (lib.Type.Equals("show", StringComparison.OrdinalIgnoreCase))
                {
                    var shows = await _client.GetShowsAsync(config.PlexUrl, config.PlexToken, lib.Id, ct);
                    showRecords.AddRange(shows.Select(s => new PlexShowRecord
                    {
                        PlexKey = s.PlexKey,
                        Title = s.Title,
                        Year = s.Year,
                        AddedAt = s.AddedAt,
                        LibraryKey = lib.Id,
                        LastUpdated = now
                    }));

                    var episodes = await _client.GetEpisodesAsync(config.PlexUrl, config.PlexToken, lib.Id, ct);
                    episodeRecords.AddRange(episodes.Select(e => new PlexEpisodeRecord
                    {
                        PlexKey = e.PlexKey,
                        ShowPlexKey = e.ShowPlexKey,
                        Title = e.Title,
                        SeasonNumber = e.SeasonNumber,
                        EpisodeNumber = e.EpisodeNumber,
                        AddedAt = e.AddedAt,
                        LibraryKey = lib.Id,
                        LastUpdated = now,
                        MediaFiles = e.Media.Select(media => new PlexEpisodeFileRecord
                        {
                            FilePath = media.FilePath,
                            Size = media.Size,
                            Resolution = media.Resolution,
                            Duration = media.Duration,
                            Bitrate = media.Bitrate,
                            VideoCodec = media.VideoCodec,
                            AudioCodec = media.AudioCodec,
                            Container = media.Container
                        }).ToList()
                    }));
                }
            }

            using var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                // Clear existing records
                await db.PlexLibraryRecords.ExecuteDeleteAsync(ct);
                await db.PlexMovieFileRecords.ExecuteDeleteAsync(ct);
                await db.PlexMovieRecords.ExecuteDeleteAsync(ct);
                await db.PlexShowRecords.ExecuteDeleteAsync(ct);
                await db.PlexEpisodeFileRecords.ExecuteDeleteAsync(ct);
                await db.PlexEpisodeRecords.ExecuteDeleteAsync(ct);

                // Add new records
                db.PlexLibraryRecords.AddRange(libraryRecords);
                db.PlexMovieRecords.AddRange(movieRecords);
                db.PlexShowRecords.AddRange(showRecords);
                db.PlexEpisodeRecords.AddRange(episodeRecords);

                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);

                _logger.LogInformation("Successfully synced {LibraryCount} libraries, {MovieCount} movies, {ShowCount} shows, and {EpisodeCount} episodes from Plex.",
                    libraryRecords.Count, movieRecords.Count, showRecords.Count, episodeRecords.Count);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(ct);
                _logger.LogError(ex, "Error updating database during Plex sync.");
                throw;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error during Plex data synchronization.");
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

    public async Task ClearAllPlexDataAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        await db.PlexLibraryRecords.ExecuteDeleteAsync(ct);
        await db.PlexMovieFileRecords.ExecuteDeleteAsync(ct);
        await db.PlexMovieRecords.ExecuteDeleteAsync(ct);
        await db.PlexShowRecords.ExecuteDeleteAsync(ct);
        await db.PlexEpisodeFileRecords.ExecuteDeleteAsync(ct);
        await db.PlexEpisodeRecords.ExecuteDeleteAsync(ct);
        _logger.LogInformation("All Plex data cleared from database.");
    }

}

