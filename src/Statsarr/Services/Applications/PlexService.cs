using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Clients;
using Statsarr.Models;

namespace Statsarr.Services;

public class PlexService : IPlexService
{
    private readonly IPlexClient _client;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<PlexService> _logger;
    private readonly IMatchStore _matchStore;

    public PlexService(
        IPlexClient client,
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<PlexService> logger, IMatchStore matchStore)
    {
        _client = client;
        _dbContextFactory = dbContextFactory;
        _logger = logger;
        _matchStore = matchStore;
    }

    public async Task<PlexSignIn> StartSignInAsync(CancellationToken ct = default)
    {
        var clientIdentifier = await GetClientIdentifierAsync(ct);
        var (pinId, code) = await _client.GetOAuthPinAsync(clientIdentifier, ct);
        var url = $"https://app.plex.tv/auth#?clientID={Uri.EscapeDataString(clientIdentifier)}&code={Uri.EscapeDataString(code)}" +
                  "&context%5Bdevice%5D%5Bproduct%5D=Statsarr";
        return new PlexSignIn(pinId, url);
    }

    public async Task<string?> CheckSignInAsync(string pinId, string serverUrl, CancellationToken ct = default)
    {
        var clientIdentifier = await GetClientIdentifierAsync(ct);
        var accountToken = await _client.CheckOAuthPinAsync(pinId, clientIdentifier, ct);
        if (accountToken == null) return null;
        try
        {
            // Plex issues a separate token for talking to each server.
            var serverToken = await _client.GetServerTokenAsync(serverUrl, accountToken, clientIdentifier, ct);
            if (serverToken != null) return serverToken;
            _logger.LogWarning("The Plex account does not list the configured server. Using the account token.");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not get a Plex server token. Using the account token.");
        }
        return accountToken;
    }

    private async Task<string> GetClientIdentifierAsync(CancellationToken ct)
    {
        using var db = _dbContextFactory.CreateDbContext();
        var config = await db.AppConfigs.FirstAsync(c => c.Id == 1, ct);
        if (string.IsNullOrEmpty(config.PlexClientIdentifier))
        {
            config.PlexClientIdentifier = Guid.NewGuid().ToString();
            await db.SaveChangesAsync(ct);
        }
        return config.PlexClientIdentifier;
    }

    public Task SyncPlexDataAsync(bool forceFullSync = false, IProgress<SyncProgress>? progress = null, CancellationToken ct = default) =>
        SyncAsync(false, progress, ct);

    public Task RefreshAsync(CancellationToken ct = default) => SyncAsync(true, null, ct);

    private async Task SyncAsync(bool quick, IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        using var turn = await SyncTurn.TakeAsync("plex", progress, ct);
        using var invalidate = _matchStore.MarkStaleWhenDone();
        _logger.Log(QuickSync.LogLevel, "Starting synchronization for Plex...");

        using var db = _dbContextFactory.CreateDbContext();
        var config = await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, ct);

        if (config == null || string.IsNullOrEmpty(config.PlexUrl) || string.IsNullOrEmpty(config.PlexToken))
        {
            _logger.LogWarning("Plex configuration is missing or incomplete.");
            return;
        }

        try
        {
            var server = new PlexServer(config.PlexUrl, config.PlexToken, await GetClientIdentifierAsync(ct));
            progress?.Report(new SyncProgress { Operation = "Fetching libraries..." });
            var libraries = await _client.GetLibrariesAsync(server, ct);
            var machineId = await _client.GetMachineIdAsync(server, ct);
            var now = DateTime.UtcNow;
            // An account without access gets an empty list. Never treat that as an emptied server.
            if (libraries.Count == 0 && await db.PlexLibraryRecords.AnyAsync(ct))
                throw new InvalidDataException("Plex returned no libraries. Existing data was kept.");

            // 1. Sync Libraries
            progress?.Report(new SyncProgress { Operation = "Syncing libraries...", Total = libraries.Count });
            var existingLibraries = await db.PlexLibraryRecords.ToDictionaryAsync(l => l.LibraryKey, ct);
            // Read before the titles, so that a change during the sync is found by the next one.
            var contentKeys = new Dictionary<string, string?>();
            foreach (var l in libraries.Where(l => l.Type.ToLowerInvariant() is "movie" or "show"))
                contentKeys[l.Id] = await _client.GetContentKeyAsync(server, l, ct);
            var unchanged = quick && config.PlexLastSync != null
                ? contentKeys.Where(k => k.Value != null && existingLibraries.GetValueOrDefault(k.Key)?.ContentKey == k.Value).Select(k => k.Key).ToHashSet() : [];
            // Titles are also deleted without being loaded first.
            if (contentKeys.Count > unchanged.Count) QuickSync.Current?.MarkChanged();
            for (int i = 0; i < libraries.Count; i++)
            {
                var l = libraries[i];
                progress?.Report(new SyncProgress { Operation = "Syncing libraries...", Current = i + 1, Total = libraries.Count, Detail = l.Title });
                if (existingLibraries.TryGetValue(l.Id, out var existing))
                {
                    existing.Title = l.Title;
                    existing.Type = l.Type;
                    existing.Folders = string.Join('\n', l.Folders);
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
                        Folders = string.Join('\n', l.Folders),
                        LastUpdated = now 
                    });
                }
            }
            if (existingLibraries.Any()) db.PlexLibraryRecords.RemoveRange(existingLibraries.Values);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();

            // Remove titles from libraries that no longer exist in Plex.
            var libraryKeys = libraries.Select(l => l.Id).ToList();
            await db.PlexMovieRecords.Where(m => !libraryKeys.Contains(m.LibraryKey)).ExecuteDeleteAsync(ct);
            await db.PlexEpisodeRecords.Where(e => !libraryKeys.Contains(e.LibraryKey)).ExecuteDeleteAsync(ct);
            await db.PlexShowRecords.Where(x => !libraryKeys.Contains(x.LibraryKey)).ExecuteDeleteAsync(ct);

            // 2. Sync Movies
            var emptied = new List<PlexLibrary>();
            int movieCount = 0;
            var movieLibraries = libraries.Where(l => l.Type.Equals("movie", StringComparison.OrdinalIgnoreCase) && !unchanged.Contains(l.Id)).ToList();
            for (int libIdx = 0; libIdx < movieLibraries.Count; libIdx++)
            {
                var lib = movieLibraries[libIdx];
                progress?.Report(new SyncProgress { Operation = $"Fetching movies from {lib.Title}...", Detail = lib.Title });
                var movies = await _client.GetMoviesAsync(server, lib.Id, ct);
                if (movies.Count == 0 && await db.PlexMovieRecords.AnyAsync(m => m.LibraryKey == lib.Id, ct)) { emptied.Add(lib); continue; }
                movieCount += movies.Count;

                progress?.Report(new SyncProgress { Operation = $"Syncing movies from {lib.Title}...", Total = movies.Count, Detail = lib.Title });

                var movieKeys = movies.Select(m => m.PlexKey).ToHashSet();

                // Delete removed movies. An id is only in one library, also after Plex was set up again.
                await db.PlexMovieRecords
                    .Where(m => m.LibraryKey == lib.Id ? !movieKeys.Contains(m.PlexKey) : movieKeys.Contains(m.PlexKey))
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

                        if (existing.MediaFiles.Select(f => (f.FilePath, f.Size, f.Resolution, f.Duration, f.Bitrate, f.VideoCodec, f.AudioCodec, f.Container))
                            .SequenceEqual(m.Media.Select(f => (f.FilePath, f.Size, f.Resolution, f.Duration, f.Bitrate, f.VideoCodec, f.AudioCodec, f.Container))))
                            continue;
                        // Only a file scan finds these, so another version of the title must not lose them.
                        var goneMovie = existing.MediaFiles.Where(f => f.IsGone).Select(f => (f.FilePath, f.Size)).ToHashSet();
                        db.PlexMovieFileRecords.RemoveRange(existing.MediaFiles);
                        existing.MediaFiles = m.Media.Select(media => new PlexMovieFileRecord
                        {
                            IsGone = goneMovie.Contains((media.FilePath, media.Size)),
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
            var showLibraries = libraries.Where(l => l.Type.Equals("show", StringComparison.OrdinalIgnoreCase) && !unchanged.Contains(l.Id)).ToList();
            for (int libIdx = 0; libIdx < showLibraries.Count; libIdx++)
            {
                var lib = showLibraries[libIdx];
                progress?.Report(new SyncProgress { Operation = $"Fetching shows from {lib.Title}...", Detail = lib.Title });
                var shows = await _client.GetShowsAsync(server, lib.Id, ct);
                if (shows.Count == 0 && await db.PlexShowRecords.AnyAsync(s => s.LibraryKey == lib.Id, ct)) { emptied.Add(lib); continue; }
                showCount += shows.Count;
                var showKeys = shows.Select(s => s.PlexKey).ToHashSet();

                progress?.Report(new SyncProgress { Operation = $"Syncing shows from {lib.Title}...", Total = shows.Count, Detail = lib.Title });

                await db.PlexShowRecords
                    .Where(s => s.LibraryKey == lib.Id ? !showKeys.Contains(s.PlexKey) : showKeys.Contains(s.PlexKey))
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
                
                // Always read every episode: replaced files keep their addedAt date, and deletions leave no trace.
                var allFetchedEpisodes = await _client.GetEpisodesAsync(server, lib.Id, ct);
                if (allFetchedEpisodes.Count == 0 && await db.PlexEpisodeRecords.AnyAsync(e => e.LibraryKey == lib.Id, ct)) { emptied.Add(lib); continue; }
                var episodeKeys = allFetchedEpisodes.Select(e => e.PlexKey).ToHashSet();
                await db.PlexEpisodeRecords
                    .Where(e => e.LibraryKey == lib.Id ? !episodeKeys.Contains(e.PlexKey) : episodeKeys.Contains(e.PlexKey))
                    .ExecuteDeleteAsync(ct);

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

                        if (existing.MediaFiles.Select(f => (f.FilePath, f.Size, f.Resolution, f.Duration, f.Bitrate, f.VideoCodec, f.AudioCodec, f.Container))
                            .SequenceEqual(e.Media.Select(f => (f.FilePath, f.Size, f.Resolution, f.Duration, f.Bitrate, f.VideoCodec, f.AudioCodec, f.Container))))
                            continue;
                        // Only a file scan finds these, so another version of the title must not lose them.
                        var goneEpisode = existing.MediaFiles.Where(f => f.IsGone).Select(f => (f.FilePath, f.Size)).ToHashSet();
                        db.PlexEpisodeFileRecords.RemoveRange(existing.MediaFiles);
                        existing.MediaFiles = e.Media.Select(media => new PlexEpisodeFileRecord
                        {
                            IsGone = goneEpisode.Contains((media.FilePath, media.Size)),
                            FilePath = media.FilePath, Size = media.Size, Resolution = media.Resolution,
                            Duration = media.Duration, Bitrate = media.Bitrate, VideoCodec = media.VideoCodec,
                            AudioCodec = media.AudioCodec, Container = media.Container
                        }).ToList();
                    }
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                }
            }

            if (emptied.Count > 0) emptied = await RemoveMovedAsync(db, emptied, ct);

            // Plays of a title that was added again belong to its new id.
            if (contentKeys.Count > unchanged.Count)
            {
                using var plays = await SyncTurn.TakeAsync(SyncTurn.Plays, progress, ct);
                var plexKeys = await PlexKeyResolver.LoadAsync(db, ct);
                foreach (var play in await db.TautulliHistoryRecords.Where(p => p.Title != "").ToListAsync(ct))
                    play.PlexKey = plexKeys.Resolve(play);
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }

            // Only now, so that the other libraries are up to date.
            if (emptied.Count > 0) throw Emptied(emptied);

            foreach (var library in await db.PlexLibraryRecords.ToListAsync(ct))
                library.ContentKey = contentKeys.GetValueOrDefault(library.LibraryKey);

            var currentConfig = await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, ct);
            if (currentConfig != null)
            {
                currentConfig.PlexLastAttempt = DateTime.UtcNow;
                currentConfig.PlexLastError = null;
                currentConfig.PlexLastSync = now;
                currentConfig.PlexMachineId = machineId ?? currentConfig.PlexMachineId;
                await db.SaveChangesAsync(ct);
            }
            
            _logger.Log(QuickSync.LogLevel, "Successfully synced Plex: {LibraryCount} libraries, {MovieCount} movies, {ShowCount} shows.",
                libraries.Count, movieCount, showCount);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Error during Plex synchronization.");
            if (!ct.IsCancellationRequested)
            {
                // Persist failure independently of any uncommitted, partially imported data.
                using var failedDb = _dbContextFactory.CreateDbContext();
                var failed = await failedDb.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1);
                if (failed != null)
                {
                    failed.PlexLastAttempt = DateTime.UtcNow;
                    failed.PlexLastError = ex is PlexAuthenticationException ? ServiceHealthItem.SignInRequired : SyncFailure.Describe(ex, "Plex", failed.PlexUrl);
                    await failedDb.SaveChangesAsync();
                }
            }
            throw;
        }
    }

    /// <summary>Removes the titles of empty libraries whose files are in another library now, and returns the libraries that still have others.</summary>
    private static async Task<List<PlexLibrary>> RemoveMovedAsync(AppDbContext db, List<PlexLibrary> emptied, CancellationToken ct)
    {
        // A moved file can get another name and Plex gives it another id, but its exact size stays.
        var ids = emptied.Select(l => l.Id).ToHashSet();
        var movies = await db.PlexMovieRecords.Select(m => new { m.Id, m.LibraryKey, Sizes = m.MediaFiles.Select(f => f.Size).ToList() }).ToListAsync(ct);
        var episodes = await db.PlexEpisodeRecords.Select(e => new { e.Id, e.LibraryKey, Sizes = e.MediaFiles.Select(f => f.Size).ToList() }).ToListAsync(ct);
        var elsewhere = movies.Concat(episodes).Where(t => !ids.Contains(t.LibraryKey)).SelectMany(t => t.Sizes).Where(s => s > 0).ToHashSet();

        var movedMovies = movies.Where(t => ids.Contains(t.LibraryKey) && t.Sizes.Count > 0 && t.Sizes.All(elsewhere.Contains)).Select(t => t.Id).ToList();
        var movedEpisodes = episodes.Where(t => ids.Contains(t.LibraryKey) && t.Sizes.Count > 0 && t.Sizes.All(elsewhere.Contains)).Select(t => t.Id).ToList();
        await db.PlexMovieRecords.Where(m => movedMovies.Contains(m.Id)).ExecuteDeleteAsync(ct);
        await db.PlexEpisodeRecords.Where(e => movedEpisodes.Contains(e.Id)).ExecuteDeleteAsync(ct);

        var left = new List<PlexLibrary>();
        foreach (var library in emptied)
        {
            if (await db.PlexMovieRecords.AnyAsync(m => m.LibraryKey == library.Id, ct) || await db.PlexEpisodeRecords.AnyAsync(e => e.LibraryKey == library.Id, ct)) left.Add(library);
            else await db.PlexShowRecords.Where(s => s.LibraryKey == library.Id).ExecuteDeleteAsync(ct);
        }
        return left;
    }

    // Deleting a library in Plex removes its titles here. An empty one is more likely a disk that is offline.
    private static InvalidDataException Emptied(List<PlexLibrary> libraries) =>
        new($"Plex returned no titles for {string.Join(", ", libraries.Select(l => l.Title))}. Existing data was kept. If it is really empty, delete the library in Plex or clear the Plex data here.");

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

    public async Task<PlexShowRecord?> GetShowAsync(string plexKey, CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.PlexShowRecords.AsNoTracking().FirstOrDefaultAsync(s => s.PlexKey == plexKey, ct);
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

    public async Task<string?> TestConnectionAsync(string url, string token, CancellationToken ct = default)
    {
        try
        {
            // Reads something that needs a valid token, unlike /identity.
            await _client.GetLibrariesAsync(new PlexServer(url, token, await GetClientIdentifierAsync(ct)), ct);
            return null;
        }
        catch (PlexAuthenticationException ex)
        {
            _logger.LogWarning("Plex connection test failed for {Url}: {Reason}", url, ex.Message);
            return ex.Message;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Plex connection test failed for {Url}", url);
            return SyncFailure.Describe(ex, "Plex", url);
        }
    }

    public async Task ClearAllPlexDataAsync(CancellationToken ct = default)
    {
        using var invalidate = _matchStore.MarkStaleWhenDone();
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
