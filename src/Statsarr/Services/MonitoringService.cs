using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>Nothing was changed, because it would not do what the person saw on the page. The message says why.</summary>
public sealed class MonitoringStoppedException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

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

    private const string NothingChanged = "Nothing was changed: ";

    /// <summary>Stops the next seasons of a show, in every Sonarr that would download them: the ones without files and the ones announced later.</summary>
    /// <param name="show">As it was shown.</param>
    /// <param name="wholeShow">Also the show itself, so that nothing of it is downloaded again.</param>
    public async Task<Undo> UnmonitorAsync(SonarrSeriesRecord show, bool wholeShow = false, CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        var same = show.TvdbId > 0 ? await db.SonarrSeriesRecords.AsNoTracking().Where(s => s.TvdbId == show.TvdbId && s.Id != show.Id).ToListAsync(ct) : [];
        var all = same.Where(s => s.WillDownloadMore || wholeShow && s.Monitored).Prepend(show).ToList();
        await StopIfSeasonRequestedAsync(show, all, airing: wholeShow, ct);
        return UndoOf(await AllAsync(all, series => ChangeAsync(series, json =>
        {
            if (wholeShow) json["monitored"] = false;
            StopNextSeasons(json);
        }, null, ct)));
    }

    /// <param name="Changed">How many shows were changed.</param>
    /// <param name="Left">Why the others were not.</param>
    public sealed record Changes(Undo Undo, int Changed, List<string> Left);

    /// <summary>Changes several shows. One that can't be is left as it was, and does not keep the others from it. Fails when none could.</summary>
    public async Task<Changes> ForAllAsync(IEnumerable<SonarrSeriesRecord> shows, Func<SonarrSeriesRecord, Task<Undo>> change)
    {
        var undo = new List<Revert>();
        var failed = new List<Exception>();
        foreach (var show in shows)
        {
            try
            {
                var one = await change(show);
                undo.Add(_ => one());
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not change {Title}", show.Title);
                failed.Add(ex);
                // An app that does not answer would take as long for each of the others.
                if (ex is OperationCanceledException or MonitoringStoppedException { InnerException: not null }) break;
            }
        }
        if (undo.Count == 0 && failed.Count > 0) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failed[0]);
        return new(UndoOf(RevertAll(undo)), undo.Count, [.. failed.Select(Reason)]);
    }

    /// <summary>
    /// Makes a show that is not monitored requestable in Seer again, by unmonitoring its seasons without files.
    /// Another Sonarr that follows the show keeps doing so.
    /// </summary>
    /// <param name="show">As it was shown.</param>
    public async Task<Undo> UnblockAsync(SonarrSeriesRecord show, CancellationToken ct = default)
    {
        await StopIfSeasonRequestedAsync(show, [show], airing: false, ct);
        return UndoOf(await ChangeAsync(show, StopNextSeasons, null, ct));
    }

    private static void StopNextSeasons(JsonObject json)
    {
        // Older versions of Sonarr don't have it.
        if (json.ContainsKey("monitorNewItems")) json["monitorNewItems"] = "none";
        foreach (var season in Seasons(json).Where(s => !HasFiles(s))) season["monitored"] = false;
    }

    // Seer keeps a request approved after its season is complete, so only the seasons that still wait for episodes count.
    private async Task StopIfSeasonRequestedAsync(SonarrSeriesRecord show, List<SonarrSeriesRecord> all, bool airing, CancellationToken ct)
    {
        var seasons = all.SelectMany(s => $"{s.EmptySeasons},{(airing ? s.AiringSeasons : "")}".Split(',', StringSplitOptions.RemoveEmptyEntries)).Select(int.Parse).ToHashSet();
        if (seasons.Count > 0)
            await StopIfRequestedAsync(r => r.Media.MediaType == "tv" && r.Media.TvdbId == show.TvdbId && r.Seasons?.Where(s => IsOpen(s.Status) && seasons.Contains(s.SeasonNumber)).Select(s => s.SeasonNumber).Order().ToList() is { Count: > 0 } asked
                ? SonarrSeriesRecord.SeasonNames(string.Join(",", asked)) : null, show.Title, ct);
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
            throw new MonitoringStoppedException(NothingChanged + "Seer can't be reached to check whether someone requested it.", ex);
        }
        foreach (var request in open.Where(r => IsOpen(r.Status)))
            if (asksFor(request) is { } what)
            {
                var by = new[] { request.RequestedBy.DisplayName, request.RequestedBy.Username, request.RequestedBy.PlexUsername }.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "someone";
                throw new MonitoringStoppedException($"{NothingChanged}{by} requested {(what == "It" ? title : $"{what} of {title}")} in Seer.");
            }
    }

    // When one fails, the ones before it go back.
    private static async Task<Revert> AllAsync<T>(IEnumerable<T> items, Func<T, Task<Revert>> change)
    {
        var undo = new List<Revert>();
        var all = RevertAll(undo);
        try
        {
            foreach (var item in items) undo.Add(await change(item));
        }
        catch (Exception ex) when (undo.Count > 0)
        {
            try { await all("Put back"); }
            catch (Exception left) { throw new InvalidOperationException($"{Reason(ex)} What was changed before that is not all put back: {Reason(left)}", ex); }
            throw;
        }
        return all;
    }

    private static Revert RevertAll(List<Revert> undo) => async word =>
    {
        // One that can't go back does not keep the others from it.
        var failed = new List<Exception>();
        foreach (var one in undo)
            try { await one(word); }
            catch (Exception ex) { failed.Add(ex); }
        if (failed.Count == 1 && undo.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failed[0]);
        if (failed.Count > 0) throw new InvalidOperationException($"{failed.Count} of {undo.Count} could not be put back: {string.Join(" ", failed.Select(Reason).Distinct())}", failed[0]);
    };

    private static string Reason(Exception ex) => ex is InvalidOperationException ? ex.Message.Replace(NothingChanged, "") : "The app could not be reached.";

    // During a sync the old values would be stored over the new ones. An undo waits, because it can't be asked again,
    // but not with the lock, so that other changes can go on.
    private static async Task<IDisposable> StartAsync(string app, int instanceId, bool wait, CancellationToken ct)
    {
        var source = $"{app.ToLowerInvariant()} {instanceId}";
        while (true)
        {
            await Lock.WaitAsync(ct);
            if (SyncTurn.TryTake(source) is { } turn) return new Started(turn);
            Lock.Release();
            if (!wait) throw new MonitoringStoppedException($"{NothingChanged}{app} is syncing now. Try again when it is done.");
            (await SyncTurn.TakeAsync(source, null, ct)).Dispose();
        }
    }

    private sealed class Started(IDisposable turn) : IDisposable
    {
        public void Dispose()
        {
            turn.Dispose();
            Lock.Release();
        }
    }

    // The app accepted the change, so when it can't be read back, the change still counts and can be undone.
    private async Task<T> ReadBackAsync<T>(Func<Task<T>> read, T sent, string title, string app)
    {
        try
        {
            return await read();
        }
        catch (Exception ex) when (ex is not MonitoringStoppedException)
        {
            logger.LogWarning(ex, "{App} accepted the change for {Title}, but it could not be checked", app, title);
            return sent;
        }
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
        new($"{NothingChanged}{title} was changed in {app} after the last sync. It is up to date here now, so check it again.");

    private static InvalidOperationException NotKept(string title, string app) =>
        new($"{app} did not keep the change for {title}. Check it in {app}.");

    private async Task<Revert> SetMonitoredAsync(RadarrMovieRecord seen, bool monitored, string? undo, CancellationToken ct)
    {
        const string app = "Radarr";
        using var turn = await StartAsync(app, seen.RadarrInstanceId, undo != null, ct);
        using var db = await factory.CreateDbContextAsync(ct);
        var record = await db.RadarrMovieRecords.Include(m => m.RadarrInstance).SingleOrDefaultAsync(m => m.Id == seen.Id, ct)
            ?? throw new MonitoringStoppedException($"{seen.Title} is not in {app} any more.");
        var (url, key) = (record.RadarrInstance!.Url, record.RadarrInstance.ApiKey);
        Task<RadarrMovieResource> Read() => GetAsync(() => radarr.GetMovieAsync(url, key, record.RadarrMovieId, ct), record.Title, app);
        async Task StoreAsync(bool value)
        {
            record.Monitored = value;
            await matchStore.SaveAsync(db, [RetentionPolicyService.MovieKey(record)], ct);
        }

        var now = await Read();
        if (now.TmdbId != seen.TmdbId) throw new MonitoringStoppedException($"{NothingChanged}{app} has another movie under this number now. Sync {app} first.");
        if (now.Monitored != seen.Monitored || (now.MovieFile == null) != (seen.FileId == null))
        {
            await StoreAsync(now.Monitored);
            throw Changed(record.Title, app);
        }

        await radarr.SetMonitoredAsync(url, key, record.RadarrMovieId, monitored, ct);
        var after = await ReadBackAsync(async () => (await Read()).Monitored, monitored, record.Title, app);
        await StoreAsync(after);
        if (after != monitored) throw NotKept(record.Title, app);
        Log(undo, app, record.RadarrInstance.Name, record.Title, now.Monitored == after ? "" : $"{Word(now.Monitored)} → {Word(after)}");
        return word => SetMonitoredAsync(record, now.Monitored, word, CancellationToken.None);
    }

    // Sonarr wants the whole show back, so everything but the change goes back as it came, also what Statsarr does not know.
    private async Task<Revert> ChangeAsync(SonarrSeriesRecord seen, Action<JsonObject> change, string? undo, CancellationToken ct)
    {
        const string app = "Sonarr";
        using var turn = await StartAsync(app, seen.SonarrInstanceId, undo != null, ct);
        using var db = await factory.CreateDbContextAsync(ct);
        var record = await db.SonarrSeriesRecords.Include(s => s.SonarrInstance).SingleOrDefaultAsync(s => s.Id == seen.Id, ct)
            ?? throw new MonitoringStoppedException($"{seen.Title} is not in {app} any more.");
        var (url, key) = (record.SonarrInstance!.Url, record.SonarrInstance.ApiKey);
        Task<JsonObject> Read() => GetAsync(() => sonarr.GetSeriesJsonAsync(url, key, record.SonarrSeriesId, ct), record.Title, app);
        async Task StoreAsync(JsonObject json)
        {
            record.SetMonitoring(json.Deserialize<SonarrSeriesResource>()!);
            db.ChangeTracker.DetectChanges();
            // A monitored episode without a file is a title of its own, so that can add or remove some.
            var changesTitles = db.ChangeTracker.Entries<SonarrEpisodeRecord>().Any(e => e.State == EntityState.Modified);
            await matchStore.SaveAsync(db, [RetentionPolicyService.ShowKey(record)], ct);
            if (changesTitles && matchStore != null) await matchStore.MarkStaleAsync(ct);
        }

        var json = await Read();
        if (json["tvdbId"]?.GetValue<int>() != seen.TvdbId) throw new MonitoringStoppedException($"{NothingChanged}{app} has another show under this number now. Sync {app} first.");
        if (!seen.HasMonitoring(json.Deserialize<SonarrSeriesResource>()!))
        {
            await StoreAsync(json);
            throw Changed(record.Title, app);
        }

        var before = json.DeepClone().AsObject();
        change(json);
        if (!JsonNode.DeepEquals(before, json)) await sonarr.UpdateSeriesAsync(url, key, record.SonarrSeriesId, json, ct);

        var changed = Seasons(json).Zip(Seasons(before)).Where(s => IsMonitored(s.First) != IsMonitored(s.Second)).ToDictionary(s => Number(s.First), s => IsMonitored(s.Second));
        var after = await ReadBackAsync(Read, json, record.Title, app);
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
