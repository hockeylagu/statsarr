using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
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
                        FilePath = m.FilePath,
                        Size = m.Size,
                        AddedAt = m.AddedAt,
                        Resolution = m.Resolution,
                        Duration = m.Duration,
                        Bitrate = m.Bitrate,
                        VideoCodec = m.VideoCodec,
                        AudioCodec = m.AudioCodec,
                        Container = m.Container,
                        LibraryKey = lib.Id,
                        LastUpdated = now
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
                        FilePath = e.FilePath,
                        Size = e.Size,
                        AddedAt = e.AddedAt,
                        Resolution = e.Resolution,
                        Duration = e.Duration,
                        Bitrate = e.Bitrate,
                        VideoCodec = e.VideoCodec,
                        AudioCodec = e.AudioCodec,
                        Container = e.Container,
                        LibraryKey = lib.Id,
                        LastUpdated = now
                    }));
                }
            }

            using var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                // Clear existing records
                await db.PlexLibraryRecords.ExecuteDeleteAsync(ct);
                await db.PlexMovieRecords.ExecuteDeleteAsync(ct);
                await db.PlexShowRecords.ExecuteDeleteAsync(ct);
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
        return await db.PlexMovieRecords.AsNoTracking().ToListAsync(ct);
    }

    public async Task<List<PlexShowRecord>> GetShowRecordsAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.PlexShowRecords.AsNoTracking().ToListAsync(ct);
    }

    public async Task<List<PlexEpisodeRecord>> GetEpisodeRecordsAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.PlexEpisodeRecords.AsNoTracking().ToListAsync(ct);
    }

    public async Task<List<EnrichedPlexMovie>> GetEnrichedMoviesAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        var movies   = await db.PlexMovieRecords.AsNoTracking().ToListAsync(ct);
        var scans    = await db.FileRecords.AsNoTracking().ToListAsync(ct);
        var torrents = await db.TorrentRecords.AsNoTracking().ToListAsync(ct);
        var files    = await db.TorrentFileRecords.AsNoTracking().ToListAsync(ct);

        var qbitFileNames = BuildQbitFileNameSet(torrents, files);

        return movies.Select(m => {
            var scanMatch = scans.FirstOrDefault(s => s.FilePath.Equals(m.FilePath, StringComparison.OrdinalIgnoreCase));
            var inQbit = qbitFileNames.Contains(Path.GetFileName(m.FilePath));

            return new EnrichedPlexMovie
            {
                PlexKey = m.PlexKey,
                Title = m.Title,
                Year = m.Year,
                FilePath = m.FilePath,
                Size = m.Size,
                AddedAt = m.AddedAt,
                Resolution = m.Resolution,
                Duration = m.Duration,
                Bitrate = m.Bitrate,
                VideoCodec = m.VideoCodec,
                AudioCodec = m.AudioCodec,
                Container = m.Container,
                LibraryKey = m.LibraryKey,
                IsHardlinked = scanMatch?.HardlinkCount > 1,
                InQbit = inQbit
            };
        }).ToList();
    }

    public async Task<List<EnrichedPlexEpisode>> GetEnrichedEpisodesForShowAsync(string showPlexKey, CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        var episodes = await db.PlexEpisodeRecords
            .AsNoTracking()
            .Where(e => e.ShowPlexKey == showPlexKey)
            .OrderBy(e => e.SeasonNumber)
            .ThenBy(e => e.EpisodeNumber)
            .ToListAsync(ct);

        var scans    = await db.FileRecords.AsNoTracking().ToListAsync(ct);
        var torrents = await db.TorrentRecords.AsNoTracking().ToListAsync(ct);
        var files    = await db.TorrentFileRecords.AsNoTracking().ToListAsync(ct);

        var qbitFileNames = BuildQbitFileNameSet(torrents, files);

        return episodes.Select(e => {
            var scanMatch = scans.FirstOrDefault(s => s.FilePath.Equals(e.FilePath, StringComparison.OrdinalIgnoreCase));
            var inQbit = qbitFileNames.Contains(Path.GetFileName(e.FilePath));

            return new EnrichedPlexEpisode
            {
                PlexKey = e.PlexKey,
                ShowPlexKey = e.ShowPlexKey,
                Title = e.Title,
                SeasonNumber = e.SeasonNumber,
                EpisodeNumber = e.EpisodeNumber,
                FilePath = e.FilePath,
                Size = e.Size,
                AddedAt = e.AddedAt,
                Resolution = e.Resolution,
                Duration = e.Duration,
                Bitrate = e.Bitrate,
                VideoCodec = e.VideoCodec,
                AudioCodec = e.AudioCodec,
                Container = e.Container,
                LibraryKey = e.LibraryKey,
                IsHardlinked = scanMatch?.HardlinkCount > 1,
                InQbit = inQbit
            };
        }).ToList();
    }

    // ──────────────────────────────────────────────────────────────
    // Path matching helpers
    // ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Builds a HashSet of all qBit file names ignoring folder paths.
    /// </summary>
    private static HashSet<string> BuildQbitFileNameSet(
        IEnumerable<TorrentRecord> torrents,
        IEnumerable<TorrentFileRecord> files)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            result.Add(Path.GetFileName(file.Name));
        }

        foreach (var torrent in torrents)
        {
            if (!string.IsNullOrEmpty(torrent.ContentPath))
            {
                result.Add(Path.GetFileName(torrent.ContentPath));
            }
            else if (!string.IsNullOrEmpty(torrent.Name))
            {
                result.Add(torrent.Name);
            }
        }

        return result;
    }
}
