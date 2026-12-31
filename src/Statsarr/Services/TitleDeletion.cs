using Microsoft.EntityFrameworkCore;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>Nothing was deleted there, because it would not do what the person saw. The message says why.</summary>
public sealed class DeletionStoppedException(string message) : InvalidOperationException(message);

public enum DeletionStage { Waiting, Comparing, Deleting, Checking, WaitingForFiles }

/// <summary>What a deletion does now.</summary>
/// <param name="Places">Those it is busy with.</param>
/// <param name="Done">How many of the <paramref name="Total"/> steps are behind it.</param>
public sealed record DeletionStep(DeletionStage Stage, IReadOnlyCollection<DeletePlace> Places, int Done, int Total);

/// <summary>
/// Deletes one title in the places someone chose and confirmed, through Radarr, Sonarr and qBittorrent. This can't be undone, so each app is
/// first asked whether it still has what the person saw, and what is not certain is not deleted. <see cref="DeletionCheck"/> then says what is gone.
/// </summary>
public class TitleDeletion(IDbContextFactory<AppDbContext> factory, IRadarrClient radarr, ISonarrClient sonarr, IQbittorrentClient qbittorrent,
    DeletionCheck check, AppPaths appPaths, DeletionRuleOptions rules, IMatchStore matchStore, ILogger<TitleDeletion> logger)
{
    /// <summary>What a torrent says whose files another one uses that is not deleted.</summary>
    public const string FilesStay = "Its files stay for another torrent";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);
    private static readonly SemaphoreSlim Lock = new(1, 1);

    /// <summary>Radarr and Sonarr answer before the folder is gone.</summary>
    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(2);

    /// <param name="places">Everywhere the title is.</param>
    /// <param name="chosen">The ones to delete.</param>
    /// <param name="isCurrent">Whether those are still what the person saw. Asked when nothing else is being deleted any more.</param>
    /// <param name="onStep">Told at the start of each step.</param>
    /// <exception cref="DeletionStoppedException">They are not, so nothing was deleted.</exception>
    /// <returns>The state of each place that was not kept, and whether something stored changed.</returns>
    public async Task<(IReadOnlyDictionary<DeletePlace, PlaceResult> Results, bool Changed)> DeleteAsync(string title, IReadOnlyCollection<DeletePlace> places, IReadOnlyCollection<DeletePlace> chosen, Func<Task<bool>> isCurrent, Action<DeletionStep>? onStep = null)
    {
        var failed = new Dictionary<DeletePlace, string>();
        var notes = new Dictionary<DeletePlace, string>();
        var library = chosen.Where(p => p.App is "Radarr" or "Sonarr").ToList();
        var torrents = chosen.Where(p => p.App == "qBittorrent").ToList();
        var clients = torrents.GroupBy(p => p.InstanceId).Select(g => g.ToList()).ToList();
        // The check is the last step.
        var (done, total) = (0, library.Count + clients.Count + 1);
        void Report(DeletionStage stage, IReadOnlyCollection<DeletePlace> busy) => onStep?.Invoke(new(stage, busy, done, total));

        if (!await Lock.WaitAsync(0))
        {
            Report(DeletionStage.Waiting, []);
            await Lock.WaitAsync();
        }
        try
        {
            Report(DeletionStage.Comparing, []);
            if (!await isCurrent()) throw new DeletionStoppedException($"Nothing was deleted: {title} changed since it was listed.");
            // Before anything goes: a torrent that has to stay by now can be the reason to keep the title.
            var stays = false;
            foreach (var group in clients)
                await TryAsync(title, group, failed, async (db, ct) =>
                {
                    var (app, cookie) = await LoginAsync(db, group[0].InstanceId, ct);
                    var live = await qbittorrent.GetTorrentsAsync(app.Url, cookie, group.Select(p => p.Key), ct);
                    stays |= await FindThatStayAsync(db, group, live, ct) != null;
                    return null;
                });
            if (stays) throw new DeletionStoppedException($"Nothing was deleted: a torrent of {title} has to stay since it was listed.");
            if (failed.Count > 0) foreach (var place in chosen) failed.TryAdd(place, "Not deleted, because qBittorrent could not be checked");
            else foreach (var place in library)
            {
                Report(DeletionStage.Deleting, [place]);
                await TryAsync(title, [place], failed, (db, ct) => place.App == "Radarr" ? DeleteMovieAsync(db, place, ct) : DeleteShowAsync(db, place, ct));
                done++;
            }

            // A torrent can be the last copy, so it stays when the library could not be deleted.
            if (failed.Count > 0) foreach (var place in torrents) failed.TryAdd(place, "Not deleted, because of the problem above");
            else
                foreach (var group in clients)
                {
                    Report(DeletionStage.Deleting, group);
                    await TryAsync(title, group, failed, (db, ct) => DeleteTorrentsAsync(db, group[0].InstanceId, group, torrents, notes, ct));
                    done++;
                }
        }
        finally
        {
            Lock.Release();
        }

        var kept = places.Where(p => p.CanDelete && !chosen.Contains(p)).ToList();
        var ask = places.Except(kept).ToList();
        done = total - 1;
        Report(DeletionStage.Checking, ask);
        var (checkedNow, changed) = await check.CheckAsync(ask);
        var results = checkedNow.ToDictionary();
        if (places.FirstOrDefault(p => p.App == DeletePlace.Files) is { } files)
        {
            for (var tries = 0; tries < 5 && failed.Count == 0 && results[files].State == PlaceState.Left && !StaysForTorrents(files, results, kept); tries++)
            {
                Report(DeletionStage.WaitingForFiles, [files]);
                await Task.Delay(Pause);
                var (again, more) = await check.CheckAsync([files], library: library.Count > 0);
                (results[files], changed) = (again[files], changed || more);
            }
        }
        foreach (var (place, note) in notes) if (results[place].State == PlaceState.Deleted) results[place] = results[place] with { Text = note };
        // An app that did not answer in time can have deleted it all the same.
        foreach (var (place, reason) in failed) if (results[place].State != PlaceState.Deleted) results[place] = new(PlaceState.Left, reason);
        return (WithKept(results, kept), changed);
    }

    /// <summary>Whether these places would still do what the person saw, or someone kept the title, or another one with the same torrent, meanwhile.</summary>
    /// <param name="now">Where the title is now.</param>
    /// <param name="partlyDeleted">An earlier try deleted some of it, and Statsarr may not know the rest as this title any more.</param>
    public static bool IsCurrent(IEnumerable<DeletePlace> seen, IReadOnlyCollection<DeletePlace> now, bool partlyDeleted)
    {
        static DeletePlace Effect(DeletePlace p) => p with { Name = "", Detail = "", Url = null, Contents = "", Folders = "", SharedWith = "", IsInUse = false, IsKept = false };
        return seen.All(p => now.FirstOrDefault(n => (n.App, n.InstanceId, n.RecordId, n.Key) == (p.App, p.InstanceId, p.RecordId, p.Key)) is { } same ? Effect(same) == Effect(p) && !same.HasToStaySince(p) : partlyDeleted);
    }

    /// <summary>Files that are only left under the name of a torrent that still uses them are not left over.</summary>
    public static IReadOnlyDictionary<DeletePlace, PlaceResult> WithKept(IReadOnlyDictionary<DeletePlace, PlaceResult> results, IReadOnlyCollection<DeletePlace> kept) =>
        results.ToDictionary(r => r.Key, r => StaysForTorrents(r.Key, results, kept) ? new PlaceResult(PlaceState.Kept, kept.Count > 0 ? "They stay for the torrents you kept" : "They stay for another torrent") : r.Value);

    /// <summary>The files on the disk that deleting these places takes away, and those that stay, as far as Statsarr knows.</summary>
    /// <param name="deleted">Where it is gone already, so the files of those places are not listed again.</param>
    public static (List<string> Going, List<string> Staying) Split(IReadOnlyCollection<DeletePlace> places, IReadOnlyCollection<DeletePlace> chosen, IReadOnlyCollection<DeletePlace> deleted)
    {
        var gone = deleted.Count == 0 ? [] : Split(places, deleted, []).Going;
        var (going, staying) = Split(places, [.. chosen, .. deleted]);
        return ([.. going.Except(gone)], staying);
    }

    private static (List<string> Going, List<string> Staying) Split(IReadOnlyCollection<DeletePlace> places, IReadOnlyCollection<DeletePlace> chosen)
    {
        var going = chosen.Where(p => p.CanDelete && !FilesStayFor(p, chosen)).SelectMany(p => Lines(p.Contents)).ToList();
        var folders = going.Where(path => path.EndsWith('/')).Select(path => path.TrimEnd('/')).ToList();
        var files = going.Where(path => !path.EndsWith('/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var onDisk = Lines(places.FirstOrDefault(p => p.App == DeletePlace.Files)?.Parts ?? "").ToLookup(path => files.Contains(path)
            || folders.Any(folder => path.Length > folder.Length && path[folder.Length] is '/' or '\\' && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)));
        // What the scan does not have, such as another season in the same torrent, goes too.
        return ([.. onDisk[true], .. files.Except(onDisk[true], StringComparer.OrdinalIgnoreCase)], [.. onDisk[false]]);
    }

    /// <summary>Deleting these places leaves the files of this one, because another torrent uses them.</summary>
    public static bool FilesStayFor(DeletePlace place, IEnumerable<DeletePlace> deleted) =>
        place.SharedWith != "" && !SharedFiles.CanGo(Lines(place.SharedWith), deleted.Where(p => p.App == "qBittorrent").Select(p => p.TorrentKey).ToHashSet());

    private static bool StaysForTorrents(DeletePlace place, IReadOnlyDictionary<DeletePlace, PlaceResult> results, IReadOnlyCollection<DeletePlace> kept)
    {
        if (place.App != DeletePlace.Files || results[place].State != PlaceState.Left || kept.Any(k => k.App != "qBittorrent")) return false;
        var deleted = results.Where(r => r.Value.State == PlaceState.Deleted).Select(r => r.Key).ToList();
        var theirs = kept.Concat(deleted.Where(p => FilesStayFor(p, deleted))).SelectMany(p => Lines(p.Contents)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return theirs.Count > 0 && Lines(results[place].Text).All(theirs.Contains);
    }

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private async Task TryAsync(string title, List<DeletePlace> places, Dictionary<DeletePlace, string> failed, Func<AppDbContext, CancellationToken, Task<string?>> delete)
    {
        var app = places[0].App;
        string? url = null;
        try
        {
            // A sync that runs now would store what it read before.
            using var turn = SyncTurn.TryTake($"{app.ToLowerInvariant()} {places[0].InstanceId}") ?? throw new DeletionStoppedException($"{app} is syncing now. Try again when it is done.");
            // Not the token of the page: closing it must not stop halfway.
            using var patience = new CancellationTokenSource(Patience);
            using var db = await factory.CreateDbContextAsync(patience.Token);
            url = app switch
            {
                "Radarr" => (await db.RadarrInstances.AsNoTracking().FirstOrDefaultAsync(i => i.Id == places[0].InstanceId, patience.Token))?.Url,
                "Sonarr" => (await db.SonarrInstances.AsNoTracking().FirstOrDefaultAsync(i => i.Id == places[0].InstanceId, patience.Token))?.Url,
                _ => (await db.QbittorrentInstances.AsNoTracking().FirstOrDefaultAsync(i => i.Id == places[0].InstanceId, patience.Token))?.Url
            };
            if (url == null) throw new DeletionStoppedException($"This {app} is not in Settings any more.");
            if (await delete(db, patience.Token) is { } done) logger.LogInformation("Deleted {Title} in {App}: {What}", title, app, done);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not delete {Title} in {App}", title, app);
            foreach (var place in places) failed[place] = ex is DeletionStoppedException ? ex.Message : SyncFailure.Describe(ex, app, url);
        }
    }

    private static HashSet<int> Numbers(string lines) => lines.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();

    private static DeletionStoppedException NewFiles(string app) => new($"Nothing was deleted: {app} has other files now than when it last synced. Sync {app} and look again.");

    private async Task<string?> DeleteMovieAsync(AppDbContext db, DeletePlace place, CancellationToken ct)
    {
        var record = await db.RadarrMovieRecords.AsNoTracking().Include(m => m.RadarrInstance).FirstOrDefaultAsync(m => m.Id == place.RecordId, ct);
        if (record?.RadarrInstance is not { } app) return null;
        var movie = await DeletionCheck.FindAsync(() => radarr.GetMovieAsync(app.Url, app.ApiKey, record.RadarrMovieId, ct),
            async () => await radarr.GetSystemStatusAsync(app.Url, app.ApiKey, ct) != null, "Radarr");
        if (movie == null) return null;
        if (movie.TmdbId != record.TmdbId) throw new DeletionStoppedException("Nothing was deleted: Radarr has another movie under this number now. Sync Radarr first.");
        if (movie.MovieFile is { } now && !Numbers(place.FileIds).Contains(now.Id)) throw NewFiles("Radarr");

        // This takes the whole folder, so only when no other version stays.
        if (place.IsWhole)
        {
            await radarr.DeleteMovieAsync(app.Url, app.ApiKey, movie.Id, ct);
            return "the movie and its folder";
        }
        if (movie.MovieFile is not { } file) return null;
        // First, or Radarr could download it again.
        if (movie.Monitored) await radarr.SetMonitoredAsync(app.Url, app.ApiKey, movie.Id, false, ct);
        await radarr.DeleteMovieFileAsync(app.Url, app.ApiKey, file.Id, ct);
        return file.Path;
    }

    private async Task<string?> DeleteShowAsync(AppDbContext db, DeletePlace place, CancellationToken ct)
    {
        var record = await db.SonarrSeriesRecords.AsNoTracking().Include(s => s.SonarrInstance).FirstOrDefaultAsync(s => s.Id == place.RecordId, ct);
        if (record?.SonarrInstance is not { } app) return null;
        var show = await DeletionCheck.FindAsync(() => sonarr.GetSeriesJsonAsync(app.Url, app.ApiKey, record.SonarrSeriesId, ct),
            async () => await sonarr.GetSystemStatusAsync(app.Url, app.ApiKey, ct) != null, "Sonarr");
        if (show == null) return null;
        if (show["tvdbId"]?.GetValue<int>() != record.TvdbId) throw new DeletionStoppedException("Nothing was deleted: Sonarr has another show under this number now. Sync Sonarr first.");

        var all = await sonarr.GetEpisodesAsync(app.Url, app.ApiKey, record.SonarrSeriesId, ct);
        var wanted = Numbers(place.Parts);
        var episodes = place.IsWhole ? all : all.Where(e => wanted.Contains(e.Id)).ToList();
        var files = episodes.Select(e => e.EpisodeFile?.Id).OfType<int>().ToHashSet();
        if (!files.IsSubsetOf(Numbers(place.FileIds))) throw NewFiles("Sonarr");
        if (place.IsWhole)
        {
            await sonarr.DeleteSeriesAsync(app.Url, app.ApiKey, record.SonarrSeriesId, ct);
            return "the show and its folder";
        }
        // One file can hold episodes of what stays.
        if (all.Any(e => !wanted.Contains(e.Id) && e.EpisodeFile is { } f && files.Contains(f.Id)))
            throw new DeletionStoppedException("Nothing was deleted: a file also has episodes that stay. Delete it in Sonarr.");
        // First, or Sonarr could download them again. The season stays as it is, so what still has to air is not stopped.
        var monitored = episodes.Where(e => e.Monitored).Select(e => e.Id).ToList();
        if (monitored.Count > 0) await sonarr.SetEpisodesMonitoredAsync(app.Url, app.ApiKey, monitored, false, ct);
        if (files.Count == 0) return null;
        await sonarr.DeleteEpisodeFilesAsync(app.Url, app.ApiKey, files, ct);
        return $"{files.Count} files";
    }

    private async Task<(QbittorrentInstance App, string Cookie)> LoginAsync(AppDbContext db, int instanceId, CancellationToken ct)
    {
        var app = await db.QbittorrentInstances.AsNoTracking().FirstAsync(i => i.Id == instanceId, ct);
        return (app, await qbittorrent.LoginAsync(app.Url, app.Username, app.Password, ct));
    }

    /// <summary>The first of these torrents that has to stay since the person saw it. Stored too, because the last sync does not know it.</summary>
    private async Task<string?> FindThatStayAsync(AppDbContext db, List<DeletePlace> places, List<QbitTorrentItem> live, CancellationToken ct)
    {
        static TorrentRecord Copy(QbitTorrentItem from, TorrentRecord to)
        {
            (to.State, to.CompletionOn, to.Tags, to.Category) = (from.State, from.CompletionOn, from.Tags, from.Category);
            return to;
        }
        bool HasToStay(DeletePlace place, TorrentRecord now) => (place with { IsInUse = now.IsInUse, IsKept = rules.KeepLabelOf(now) != null }).HasToStaySince(place);

        var found = places.Select(p => (Place: p, Now: live.FirstOrDefault(t => t.Hash.Equals(p.Key, StringComparison.OrdinalIgnoreCase))))
            .Where(t => t.Now != null && HasToStay(t.Place, Copy(t.Now, new()))).ToDictionary(t => t.Place.Key, t => t.Now!);
        if (found.Count == 0) return null;
        var (instanceId, hashes) = (places[0].InstanceId, found.Keys.ToList());
        foreach (var record in await db.TorrentRecords.Where(t => t.QbittorrentInstanceId == instanceId && hashes.Contains(t.Hash)).ToListAsync(ct)) Copy(found[record.Hash], record);
        await matchStore.SaveLinksAsync(db, ct);
        return found.Values.First().Name;
    }

    private async Task<string?> DeleteTorrentsAsync(AppDbContext db, int instanceId, List<DeletePlace> places, List<DeletePlace> chosen, Dictionary<DeletePlace, string> notes, CancellationToken ct)
    {
        var (app, cookie) = await LoginAsync(db, instanceId, ct);
        var all = await qbittorrent.GetTorrentsAsync(app.Url, cookie, ct);
        var hashes = places.Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var going = all.Where(t => hashes.Contains(t.Hash)).ToList();
        if (going.Count == 0) return null;
        // Deleting in the other apps can have taken a while.
        if (await FindThatStayAsync(db, places, going, ct) is { } name) throw new DeletionStoppedException($"Not deleted, because {name} has to stay by now.");

        // Those of the other qBittorrents may use the same files.
        var everywhere = all.Select(t => TorrentContent.Of(instanceId, t)).Concat(await LoadOthersAsync(await db.QbittorrentInstances.AsNoTracking().Where(i => i.Id != instanceId).ToListAsync(ct), ct)).ToList();
        var goingKeys = going.Select(t => TorrentContent.KeyOf(instanceId, t.Hash)).ToHashSet();
        var sharing = await SharedFiles.FindAsync(db, await appPaths.GetAsync(ct), [.. everywhere.Where(t => goingKeys.Contains(t.Key))], everywhere, ct);
        var chosenKeys = chosen.Select(p => p.TorrentKey).ToHashSet();
        var own = going.Where(t => SharedFiles.CanGo(sharing[TorrentContent.KeyOf(instanceId, t.Hash)], chosenKeys)).ToList();
        var shared = going.Except(own).ToList();
        if (shared.Count > 0) await qbittorrent.DeleteTorrentsAsync(app.Url, cookie, shared.Select(t => t.Hash), false, ct);
        foreach (var place in places.Where(p => shared.Any(t => t.Hash.Equals(p.Key, StringComparison.OrdinalIgnoreCase)))) notes[place] = FilesStay;
        if (own.Count > 0) await qbittorrent.DeleteTorrentsAsync(app.Url, cookie, own.Select(t => t.Hash), true, ct);
        return $"{going.Count} torrents, {own.Count} with their files";
    }

    private async Task<List<TorrentContent>> LoadOthersAsync(IEnumerable<QbittorrentInstance> instances, CancellationToken ct)
    {
        var others = new List<TorrentContent>();
        foreach (var other in instances)
        {
            try
            {
                var cookie = await qbittorrent.LoginAsync(other.Url, other.Username, other.Password, ct);
                others.AddRange((await qbittorrent.GetTorrentsAsync(other.Url, cookie, ct)).Select(t => TorrentContent.Of(other.Id, t)));
            }
            catch (Exception ex)
            {
                throw new DeletionStoppedException($"Nothing was deleted, because {other.Name} may use the same files. {SyncFailure.Describe(ex, "qBittorrent", other.Url)}");
            }
        }
        return others;
    }
}
