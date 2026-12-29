using Microsoft.EntityFrameworkCore;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>Empties the trash of Plex when someone asks for it. That only changes what Plex lists: no file is deleted.</summary>
public class PlexTrash(IDbContextFactory<AppDbContext> factory, IPlexClient client, IPlexService plex, GoneFiles files, IMediaMatchingService matching,
    SyncMonitor monitor, ILogger<PlexTrash> logger)
{
    /// <returns>How many of the files Plex still lists afterwards.</returns>
    /// <exception cref="InvalidOperationException">It was not safe, with the reason.</exception>
    public async Task<int> EmptyAsync(CancellationToken ct = default)
    {
        var left = 0;
        await monitor.RunAsync("Plex trash", null, async run =>
        {
            run.Report(new SyncProgress { Operation = "Emptying the trash of Plex..." });
            await EmptyCoreAsync(ct);
            // Plex doesn't say what it removed, so read it again.
            await plex.SyncPlexDataAsync(progress: run, ct: ct);
            await matching.UpdateMatchesAsync(ct);
            using var db = await factory.CreateDbContextAsync(ct);
            left = await db.PlexMovieFileRecords.CountAsync(f => f.IsGone, ct)
                + await db.PlexEpisodeFileRecords.Where(f => f.IsGone).Select(f => f.FilePath).Distinct().CountAsync(ct);
            return null;
        });
        return left;
    }

    private async Task EmptyCoreAsync(CancellationToken ct)
    {
        using var turn = await SyncTurn.TakeAsync("plex", null, ct);
        // Plex also keeps what it can't reach in there, such as everything on a drive that is not connected.
        var seen = await files.CheckAsync(ct);
        using var db = await factory.CreateDbContextAsync(ct);
        var keys = await db.PlexMovieFileRecords.Where(f => f.IsGone).Select(f => f.Movie!.LibraryKey)
            .Union(db.PlexEpisodeFileRecords.Where(f => f.IsGone).Select(f => f.Episode!.LibraryKey)).ToListAsync(ct);
        var libraries = await db.PlexLibraryRecords.AsNoTracking().Where(l => keys.Contains(l.LibraryKey)).OrderBy(l => l.Title).ToListAsync(ct);
        if (libraries.Where(l => !seen.Contains(l.LibraryKey)).Select(l => l.Title).ToList() is { Count: > 0 } hidden)
            throw new InvalidOperationException($"Statsarr can't see every folder of {string.Join(" and ", hidden)} in Plex, so nothing was emptied. Check that all drives are connected.");
        var config = await db.AppConfigs.AsNoTracking().FirstAsync(c => c.Id == 1, ct);
        if (string.IsNullOrEmpty(config.PlexUrl) || string.IsNullOrEmpty(config.PlexToken)) throw new InvalidOperationException("Sign in with Plex in Settings first.");
        var server = new PlexServer(config.PlexUrl, config.PlexToken, config.PlexClientIdentifier ?? "");
        foreach (var library in libraries)
        {
            await client.EmptyTrashAsync(server, library.LibraryKey, ct);
            logger.LogInformation("Emptied the trash of the Plex library {Library}", library.Title);
        }
    }
}
