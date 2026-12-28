using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>Nothing was changed, because it would not do what the person saw on the page. The message says why.</summary>
public sealed class MonitoringStoppedException(string message) : InvalidOperationException(message);

/// <summary>
/// Changes what Radarr and Sonarr monitor, only when someone asks for it. Nothing is searched, downloaded or deleted by it.
/// Statsarr only knows the last sync, so each change first compares what the person saw with what the app says now, and stops
/// when that is something else. Every change returns what undoes it.
/// </summary>
public class MonitoringService(IDbContextFactory<AppDbContext> factory, ISonarrClient sonarr, IRadarrClient radarr, ISeerClient seer, ILogger<MonitoringService> logger, IMatchStore? matchStore = null)
{
    public delegate Task Undo();

    // Takes the change back. The word says in the log who did: the person, or Statsarr because another one failed.
    private delegate Task Revert(string word);

    private static Undo UndoOf(Revert revert) => () => revert("Undo");

    // One change at a time: two of the same show would each send back the other's old values.
    private static readonly SemaphoreSlim Lock = new(1, 1);

    /// <summary>Stops the next seasons of a show, in every Sonarr that would download them: the ones without files and the ones announced later.</summary>
    /// <param name="show">As it was shown.</param>
    /// <param name="wholeShow">Also the show itself, so that nothing of it is downloaded again.</param>
    public async Task<Undo> UnmonitorAsync(SonarrSeriesRecord show, bool wholeShow = false, CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        var same = show.TvdbId > 0 ? await db.SonarrSeriesRecords.AsNoTracking().Where(s => s.TvdbId == show.TvdbId && s.Id != show.Id).ToListAsync(ct) : [];
        var all = same.Where(s => s.WillDownloadMore || wholeShow && s.Monitored).Prepend(show).ToList();
        var seasons = all.SelectMany(s => (s.EmptySeasons ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)).Select(int.Parse).ToHashSet();
        if (seasons.Count > 0)
            await StopIfRequestedAsync(r => r.Media.MediaType == "tv" && r.Media.TvdbId == show.TvdbId && r.Seasons?.Where(s => IsOpen(s.Status) && seasons.Contains(s.SeasonNumber)).Select(s => s.SeasonNumber).Order().ToList() is { Count: > 0 } asked
                ? SonarrSeriesRecord.SeasonNames(string.Join(",", asked)) : null, show.Title, ct);
        return UndoOf(await AllAsync(all, series => ChangeAsync(series, json =>
        {
            if (wholeShow) json["monitored"] = false;
            // Older versions of Sonarr don't have it.
            if (json.ContainsKey("monitorNewItems")) json["monitorNewItems"] = "none";
            foreach (var season in Seasons(json).Where(s => !HasFiles(s))) season["monitored"] = false;
        }, null, ct)));
    }

    /// <summary>Monitors a show with its next seasons, including one that is announced already.</summary>
    public async Task<Undo> MonitorAsync(SonarrSeriesRecord show, CancellationToken ct = default) => UndoOf(await ChangeAsync(show, json =>
    {
        json["monitored"] = true;
        if (json.ContainsKey("monitorNewItems")) json["monitorNewItems"] = "all";
        var last = Seasons(json).Where(HasFiles).Select(Number).DefaultIfEmpty(0).Max();
        foreach (var season in Seasons(json).Where(s => Number(s) > last)) season["monitored"] = true;
    }, null, ct));

    /// <summary>Unmonitors a movie in each Radarr that has it, such as one for 4K and one for the rest.</summary>
    /// <param name="movies">As they were shown.</param>
    public async Task<Undo> UnmonitorAsync(IReadOnlyCollection<RadarrMovieRecord> movies, CancellationToken ct = default)
    {
        // One with a file has what was asked for.
        var missing = movies.Where(m => m.FileId == null && m.TmdbId > 0).Select(m => m.TmdbId).ToHashSet();
        if (missing.Count > 0)
            await StopIfRequestedAsync(r => r.Media.MediaType == "movie" && missing.Contains(r.Media.TmdbId ?? 0) ? "It" : null, movies.First().Title, ct);
        return UndoOf(await AllAsync(movies, movie => SetMonitoredAsync(movie, false, null, ct)));
    }

    private static bool IsOpen(int status) => status is 1 or 2;

    // A request made after the last sync is not on the page. Unmonitoring would leave whoever asked waiting for nothing.
    private async Task StopIfRequestedAsync(Func<SeerRequest, string?> asksFor, string title, CancellationToken ct)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        var config = await db.AppConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == 1, ct);
        if (string.IsNullOrEmpty(config?.SeerUrl) || string.IsNullOrEmpty(config.SeerApiKey)) return;
        List<SeerRequest> open;
        try
        {
            open = await seer.GetOpenRequestsAsync(config.SeerUrl, config.SeerApiKey, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not check the requests for {Title}", title);
            throw new MonitoringStoppedException("Nothing was changed: Seer can't be reached to check whether someone requested it.");
        }
        foreach (var request in open.Where(r => IsOpen(r.Status)))
            if (asksFor(request) is { } what)
            {
                var by = new[] { request.RequestedBy.DisplayName, request.RequestedBy.Username, request.RequestedBy.PlexUsername }.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "someone";
                throw new MonitoringStoppedException($"Nothing was changed: {by} requested {(what == "It" ? title : $"{what} of {title}")} in Seer.");
            }
    }

    // When one fails, the ones before it go back.
    private static async Task<Revert> AllAsync<T>(IEnumerable<T> items, Func<T, Task<Revert>> change)
    {
        var undo = new List<Revert>();
        Revert all = async word =>
        {
            foreach (var one in undo) await one(word);
        };
        try
        {
            foreach (var item in items) undo.Add(await change(item));
        }
        catch when (undo.Count > 0)
        {
            await all("Put back");
            throw;
        }
        return all;
    }

    // During a sync the old values would be stored over the new ones. An undo waits, because it can't be asked again.
    private static async Task<IDisposable> TurnAsync(string app, int instanceId, bool wait, CancellationToken ct)
    {
        var source = $"{app.ToLowerInvariant()} {instanceId}";
        return wait ? await SyncTurn.TakeAsync(source, null, ct)
            : SyncTurn.TryTake(source) ?? throw new MonitoringStoppedException($"Nothing was changed: {app} is syncing now. Try again when it is done.");
    }

    private static async Task<T> GetAsync<T>(Func<Task<T>> get, string title, string app)
    {
        try
        {
            return await get();
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            throw new MonitoringStoppedException($"{title} is not in {app} any more. Sync {app} to update Statsarr.");
        }
    }

    private static MonitoringStoppedException Changed(string title, string app) =>
        new($"Nothing was changed: {title} was changed in {app} after the last sync. It is up to date here now, so check it again.");

    private static InvalidOperationException NotKept(string title, string app) =>
        new($"{app} did not keep the change for {title}. Check it in {app}.");

    private async Task<Revert> SetMonitoredAsync(RadarrMovieRecord seen, bool monitored, string? undo, CancellationToken ct)
    {
        const string app = "Radarr";
        await Lock.WaitAsync(ct);
        try
        {
            using var turn = await TurnAsync(app, seen.RadarrInstanceId, undo != null, ct);
            using var db = await factory.CreateDbContextAsync(ct);
            var record = await db.RadarrMovieRecords.Include(m => m.RadarrInstance).SingleOrDefaultAsync(m => m.Id == seen.Id, ct)
                ?? throw new MonitoringStoppedException($"{seen.Title} is not in {app} any more.");
            var (url, key) = (record.RadarrInstance!.Url, record.RadarrInstance.ApiKey);
            Task<RadarrMovieResource> Read() => GetAsync(() => radarr.GetMovieAsync(url, key, record.RadarrMovieId, ct), record.Title, app);
            async Task StoreAsync(bool value)
            {
                record.Monitored = value;
                await db.SaveChangesAsync(ct);
                if (matchStore != null) await matchStore.MarkStaleAsync(ct);
            }

            var now = await Read();
            if (now.TmdbId != seen.TmdbId) throw new MonitoringStoppedException($"Nothing was changed: {app} has another movie under this number now. Sync {app} first.");
            if (now.Monitored != seen.Monitored || (now.MovieFile == null) != (seen.FileId == null))
            {
                await StoreAsync(now.Monitored);
                throw Changed(record.Title, app);
            }

            await radarr.SetMonitoredAsync(url, key, record.RadarrMovieId, monitored, ct);
            var after = await Read();
            await StoreAsync(after.Monitored);
            if (after.Monitored != monitored) throw NotKept(record.Title, app);
            Log(undo, app, record.RadarrInstance.Name, record.Title, now.Monitored == after.Monitored ? "" : $"{Word(now.Monitored)} → {Word(after.Monitored)}");
            return word => SetMonitoredAsync(record, now.Monitored, word, CancellationToken.None);
        }
        finally
        {
            Lock.Release();
        }
    }

    // Sonarr wants the whole show back, so everything but the change goes back as it came, also what Statsarr does not know.
    private async Task<Revert> ChangeAsync(SonarrSeriesRecord seen, Action<JsonObject> change, string? undo, CancellationToken ct)
    {
        const string app = "Sonarr";
        await Lock.WaitAsync(ct);
        try
        {
            using var turn = await TurnAsync(app, seen.SonarrInstanceId, undo != null, ct);
            using var db = await factory.CreateDbContextAsync(ct);
            var record = await db.SonarrSeriesRecords.Include(s => s.SonarrInstance).SingleOrDefaultAsync(s => s.Id == seen.Id, ct)
                ?? throw new MonitoringStoppedException($"{seen.Title} is not in {app} any more.");
            var (url, key) = (record.SonarrInstance!.Url, record.SonarrInstance.ApiKey);
            Task<JsonObject> Read() => GetAsync(() => sonarr.GetSeriesJsonAsync(url, key, record.SonarrSeriesId, ct), record.Title, app);
            async Task StoreAsync(JsonObject json)
            {
                record.SetMonitoring(json.Deserialize<SonarrSeriesResource>()!);
                await db.SaveChangesAsync(ct);
                if (matchStore != null) await matchStore.MarkStaleAsync(ct);
            }

            var json = await Read();
            if (json["tvdbId"]?.GetValue<int>() != seen.TvdbId) throw new MonitoringStoppedException($"Nothing was changed: {app} has another show under this number now. Sync {app} first.");
            if (!seen.HasMonitoring(json.Deserialize<SonarrSeriesResource>()!))
            {
                await StoreAsync(json);
                throw Changed(record.Title, app);
            }

            var before = json.DeepClone().AsObject();
            change(json);
            if (!JsonNode.DeepEquals(before, json)) await sonarr.UpdateSeriesAsync(url, key, record.SonarrSeriesId, json, ct);

            var changed = Seasons(json).Zip(Seasons(before)).Where(s => IsMonitored(s.First) != IsMonitored(s.Second)).ToDictionary(s => Number(s.First), s => IsMonitored(s.Second));
            var after = await Read();
            // Sonarr changes the episodes with their season.
            foreach (var season in Seasons(after).Where(s => changed.ContainsKey(Number(s))))
            {
                var (number, monitored) = (Number(season), IsMonitored(season));
                foreach (var episode in await db.SonarrEpisodeRecords.Where(e => e.SonarrSeriesRecordId == record.Id && e.SeasonNumber == number).ToListAsync(ct)) episode.Monitored = monitored;
            }
            await StoreAsync(after);
            if (Monitoring(after) != Monitoring(json)) throw NotKept(record.Title, app);
            Log(undo, app, record.SonarrInstance.Name, record.Title, Difference(before, after));

            return word => ChangeAsync(record, now =>
            {
                now["monitored"] = before["monitored"]?.DeepClone();
                if (before.ContainsKey("monitorNewItems")) now["monitorNewItems"] = before["monitorNewItems"]?.DeepClone();
                foreach (var season in Seasons(now))
                    if (changed.TryGetValue(Number(season), out var was)) season["monitored"] = was;
            }, word, CancellationToken.None);
        }
        finally
        {
            Lock.Release();
        }
    }

    // The only thing Statsarr changes in another app, so the log says exactly what, and what it was before.
    private void Log(string? undo, string app, string instance, string title, string difference)
    {
        if (difference.Length == 0) logger.LogInformation("{App} ({Instance}): {Title}, already set, nothing changed", app, instance, title);
        else logger.LogInformation("{Change}{App} ({Instance}): {Title}, {Difference}", undo == null ? "" : $"{undo} in ", app, instance, title, difference);
    }

    private static string Word(bool monitored) => monitored ? "monitored" : "unmonitored";

    private static string Difference(JsonObject before, JsonObject after)
    {
        List<string> changes = [];
        void Add(string name, string was, string now)
        {
            if (was != now) changes.Add($"{name} {was} → {now}");
        }
        Add("show", Word(IsMonitored(before)), Word(IsMonitored(after)));
        Add("new seasons", $"{before["monitorNewItems"]}", $"{after["monitorNewItems"]}");
        var seasons = Seasons(before).ToDictionary(Number, IsMonitored);
        foreach (var season in Seasons(after).OrderBy(Number))
            if (seasons.TryGetValue(Number(season), out var was)) Add($"season {Number(season)}", Word(was), Word(IsMonitored(season)));
        return string.Join(", ", changes);
    }

    private static string Monitoring(JsonObject series) => $"{series["monitored"]} {series["monitorNewItems"]} {string.Join(",", Seasons(series).Where(IsMonitored).Select(Number).Order())}";

    // Without the specials.
    private static IEnumerable<JsonObject> Seasons(JsonObject series) => (series["seasons"] as JsonArray ?? []).OfType<JsonObject>().Where(s => Number(s) > 0);

    private static int Number(JsonObject season) => season["seasonNumber"]!.GetValue<int>();

    private static bool IsMonitored(JsonObject season) => season["monitored"]?.GetValue<bool>() == true;

    private static bool HasFiles(JsonObject season) => season["statistics"]?["episodeFileCount"]?.GetValue<int>() > 0;
}
