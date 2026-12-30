using System.Net;
using Microsoft.EntityFrameworkCore;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <remarks><see cref="Kept"/> is for files that stay for a torrent someone chose to keep.</remarks>
public enum PlaceState { Deleted, Left, Unknown, Kept }

/// <param name="Text">What is left, or why it could not be checked.</param>
public sealed record PlaceResult(PlaceState State, string Text = "");

/// <summary>
/// Asks each app whether one title is deleted, and nothing about the others. What is gone also leaves Statsarr, the way a sync would do it.
/// </summary>
public class DeletionCheck(IDbContextFactory<AppDbContext> factory, IRadarrClient radarr, ISonarrClient sonarr, IQbittorrentClient qbittorrent, IPlexClient plex,
    ILogger<DeletionCheck> logger, IMatchStore? matchStore = null)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    /// <returns>The state of each place, and whether something stored changed.</returns>
    public async Task<(IReadOnlyDictionary<DeletePlace, PlaceResult> Results, bool Changed)> CheckAsync(IReadOnlyCollection<DeletePlace> places, CancellationToken ct = default)
    {
        // SQLite reads block, which would freeze the page. An app that does not answer must not hold up the others.
        var groups = await Task.WhenAll(places.GroupBy(p => (p.App, p.InstanceId)).Select(g => Task.Run(() => CheckGroupAsync(g.Key.App, g.Key.InstanceId, [.. g], ct), ct)));
        var changed = groups.Any(g => g.Changed);
        if (changed && matchStore != null) await matchStore.MarkStaleAsync(ct);
        return (groups.SelectMany(g => g.Results).ToDictionary(), changed);
    }

    private async Task<(Dictionary<DeletePlace, PlaceResult> Results, bool Changed)> CheckGroupAsync(string app, int instanceId, List<DeletePlace> places, CancellationToken ct)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(Patience);
        // A sync that runs now stores what it reads itself, so then nothing is stored here.
        using var turn = app == DeletePlace.Files ? null : SyncTurn.TryTake(app == "Plex" ? "plex" : $"{app.ToLowerInvariant()} {instanceId}");
        using var db = await factory.CreateDbContextAsync(ct);
        var results = new Dictionary<DeletePlace, PlaceResult>();
        string? url = null;
        try
        {
            switch (app)
            {
                case "Radarr":
                    var movies = await db.RadarrInstances.AsNoTracking().FirstOrDefaultAsync(i => i.Id == instanceId, ct);
                    url = movies?.Url;
                    foreach (var place in places) results[place] = movies == null ? Gone : await CheckMovieAsync(db, movies, place, patience.Token);
                    break;
                case "Sonarr":
                    var shows = await db.SonarrInstances.AsNoTracking().FirstOrDefaultAsync(i => i.Id == instanceId, ct);
                    url = shows?.Url;
                    foreach (var place in places) results[place] = shows == null ? Gone : await CheckShowAsync(db, shows, place, patience.Token);
                    break;
                case "qBittorrent":
                    var torrents = await db.QbittorrentInstances.AsNoTracking().FirstOrDefaultAsync(i => i.Id == instanceId, ct);
                    url = torrents?.Url;
                    var listed = torrents == null ? [] : await ListedAsync(torrents, places, patience.Token);
                    foreach (var place in places) results[place] = listed.Contains(place.Key) ? new(PlaceState.Left, "Still there") : Gone;
                    var hashes = places.Where(p => results[p] == Gone).Select(p => p.Key).ToList();
                    db.TorrentRecords.RemoveRange(await db.TorrentRecords.Include(t => t.Files).Where(t => t.QbittorrentInstanceId == instanceId && hashes.Contains(t.Hash)).ToListAsync(ct));
                    break;
                case "Plex":
                    var config = await db.AppConfigs.AsNoTracking().FirstAsync(c => c.Id == 1, ct);
                    url = config.PlexUrl;
                    foreach (var place in places) results[place] = await CheckPlexAsync(db, config, place, patience.Token);
                    break;
                case DeletePlace.Files:
                    foreach (var place in places) results[place] = await CheckFilesAsync(db, place, ct);
                    break;
            }
            var changed = db.ChangeTracker.HasChanges() && (turn != null || app == DeletePlace.Files);
            if (changed) await db.SaveChangesAsync(ct);
            foreach (var place in results.Where(r => r.Value.State == PlaceState.Deleted && app != DeletePlace.Files).Select(r => r.Key))
                logger.LogInformation("Checked {App}: {Title} is deleted", app, place.Name);
            return (results, changed);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not check {App} for a deleted title", app);
            var failure = new PlaceResult(PlaceState.Unknown, SyncFailure.Describe(ex, app, url));
            // Nothing was stored, so what was found before it failed is asked again too.
            return (places.ToDictionary(p => p, _ => failure), false);
        }
    }

    private static readonly PlaceResult Gone = new(PlaceState.Deleted);

    private async Task<PlaceResult> CheckMovieAsync(AppDbContext db, RadarrInstance instance, DeletePlace place, CancellationToken ct)
    {
        var record = await db.RadarrMovieRecords.FirstOrDefaultAsync(m => m.Id == place.RecordId, ct);
        // A sync noticed before.
        if (record == null) return Gone;
        var movie = await FindAsync(() => radarr.GetMovieAsync(instance.Url, instance.ApiKey, record.RadarrMovieId, ct),
            async () => await radarr.GetSystemStatusAsync(instance.Url, instance.ApiKey, ct) != null, "Radarr");
        if (movie == null || movie.TmdbId != record.TmdbId)
        {
            db.RemovedTitles.Add(RemovedTitleRecord.Of(record, instance, DateTime.UtcNow));
            db.RadarrMovieRecords.Remove(record);
            return Gone;
        }
        record.Monitored = movie.Monitored;
        (record.FileId, record.FilePath) = (movie.MovieFile?.Id, movie.MovieFile?.Path);
        return Listed(movie.MovieFile == null ? 0 : 1, movie.Monitored);
    }

    private async Task<PlaceResult> CheckShowAsync(AppDbContext db, SonarrInstance instance, DeletePlace place, CancellationToken ct)
    {
        var record = await db.SonarrSeriesRecords.FirstOrDefaultAsync(s => s.Id == place.RecordId, ct);
        if (record == null) return Gone;
        var show = await FindAsync(() => sonarr.GetSeriesJsonAsync(instance.Url, instance.ApiKey, record.SonarrSeriesId, ct),
            async () => await sonarr.GetSystemStatusAsync(instance.Url, instance.ApiKey, ct) != null, "Sonarr");
        var stored = await db.SonarrEpisodeRecords.Where(e => e.SonarrSeriesRecordId == record.Id).ToListAsync(ct);
        if (show == null || show["tvdbId"]?.GetValue<int>() != record.TvdbId)
        {
            db.RemovedTitles.Add(RemovedTitleRecord.Of(record, instance, stored.Any(e => e.FilePath != null), DateTime.UtcNow));
            db.SonarrSeriesRecords.Remove(record);
            return Gone;
        }

        var wanted = place.Parts.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
        var episodes = (await sonarr.GetEpisodesAsync(instance.Url, instance.ApiKey, record.SonarrSeriesId, ct)).Where(e => place.IsWhole || wanted.Contains(e.Id)).ToDictionary(e => e.Id);
        foreach (var episode in stored)
            if (episodes.TryGetValue(episode.SonarrEpisodeId, out var now))
                (episode.FileId, episode.FilePath, episode.Monitored) = (now.EpisodeFile?.Id, now.EpisodeFile?.Path, now.Monitored);
        var monitored = show["monitored"]?.GetValue<bool>() == true && (place.IsWhole || episodes.Values.Any(e => e.Monitored));
        return Listed(episodes.Values.Select(e => e.EpisodeFile?.Id).OfType<int>().Distinct().Count(), monitored);
    }

    // Without files nothing takes space, but what is monitored comes back.
    private static PlaceResult Listed(int files, bool monitored) => files > 0 ? new(PlaceState.Left, files == 1 ? "1 file left" : $"{files} files left")
        : monitored ? new(PlaceState.Left, "No files, but still monitored") : new(PlaceState.Deleted, "Still listed, without files");

    private async Task<HashSet<string>> ListedAsync(QbittorrentInstance instance, List<DeletePlace> places, CancellationToken ct)
    {
        var cookie = await qbittorrent.LoginAsync(instance.Url, instance.Username, instance.Password, ct);
        return (await qbittorrent.GetTorrentsAsync(instance.Url, cookie, places.Select(p => p.Key), ct)).Select(t => t.Hash).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private async Task<PlaceResult> CheckPlexAsync(AppDbContext db, AppConfig config, DeletePlace place, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(config.PlexUrl) || string.IsNullOrEmpty(config.PlexToken)) return new(PlaceState.Unknown, "Sign in with Plex in Settings first.");
        var server = new PlexServer(config.PlexUrl, config.PlexToken, config.PlexClientIdentifier ?? "");
        var listed = await FindAsync(() => plex.GetFilePathsAsync(server, place.Key, ct), async () => await plex.GetMachineIdAsync(server, ct) != null, "Plex");
        var paths = place.Parts.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var left = listed == null ? [] : paths.Intersect(listed).ToHashSet();
        var gone = paths.Except(left).ToList();

        // A title without files is not listed by a sync either.
        db.PlexMovieFileRecords.RemoveRange(await db.PlexMovieFileRecords.Where(f => f.Movie!.PlexKey == place.Key && gone.Contains(f.FilePath)).ToListAsync(ct));
        db.PlexEpisodeFileRecords.RemoveRange(await db.PlexEpisodeFileRecords.Where(f => f.Episode!.ShowPlexKey == place.Key && gone.Contains(f.FilePath)).ToListAsync(ct));
        return left.Count == 0 ? Gone : new(PlaceState.Left, left.Count == 1 ? "1 file left" : $"{left.Count} files left");
    }

    private static async Task<PlaceResult> CheckFilesAsync(AppDbContext db, DeletePlace place, CancellationToken ct)
    {
        var root = await db.AppConfigs.Where(c => c.Id == 1).Select(c => c.RootScanFolder).FirstOrDefaultAsync(ct);
        // Without the drive every file would look deleted.
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root) || !Directory.EnumerateFileSystemEntries(root).Any()) return new(PlaceState.Unknown, $"The folder {root} can't be reached.");
        var paths = place.Parts.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var states = paths.Select(path => (Path: path, OnDisk: GoneFiles.OnDisk(path))).ToList();
        var gone = states.Where(s => s.OnDisk == false).Select(s => s.Path).ToList();
        // Only a scan can tell whether the space is free, because a file can be in a recycle bin.
        foreach (var file in await db.FileRecords.Where(f => gone.Contains(f.FilePath)).ToListAsync(ct)) file.LastScanned = FileRecord.Gone;
        if (states.Any(s => s.OnDisk == null)) return new(PlaceState.Unknown, "Some files can't be reached.");
        if (gone.Count < paths.Length) return new(PlaceState.Left, string.Join("\n", states.Where(s => s.OnDisk == true).Select(s => s.Path)));

        // Plex keeps listing them until its trash is emptied.
        var inPlex = place.Key.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        foreach (var file in await db.PlexMovieFileRecords.Where(f => inPlex.Contains(f.FilePath)).ToListAsync(ct)) file.IsGone = true;
        foreach (var file in await db.PlexEpisodeFileRecords.Where(f => inPlex.Contains(f.FilePath)).ToListAsync(ct)) file.IsGone = true;
        return Gone;
    }

    // A wrong address answers "not found" too, so then the app itself has to answer.
    internal static async Task<T?> FindAsync<T>(Func<Task<T>> find, Func<Task<bool>> isApp, string app) where T : class
    {
        try
        {
            return await find();
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return await isApp() ? null : throw new InvalidDataException($"{app} did not answer as expected. Check the URL.");
        }
    }
}
