using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Clients;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

public class SeerService : ISeerService
{
    private readonly ISeerClient _client;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<SeerService> _logger;
    private readonly IMatchStore? _matchStore;

    public SeerService(
        ISeerClient client,
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<SeerService> logger, IMatchStore? matchStore = null)
    {
        _client = client;
        _dbContextFactory = dbContextFactory;
        _logger = logger;
        _matchStore = matchStore;
    }

    public async Task SyncRequestsAsync(IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        using var turn = await SyncTurn.TakeAsync("seer", progress, ct);
        using var invalidate = _matchStore.MarkStaleWhenDone();
        using var db = _dbContextFactory.CreateDbContext();
        var config = await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, ct);

        if (config == null || string.IsNullOrEmpty(config.SeerUrl) || string.IsNullOrEmpty(config.SeerApiKey))
        {
            _logger.LogWarning("Seer configuration is missing or incomplete.");
            return;
        }

        try
        {
            _logger.Log(QuickSync.LogLevel, "Starting synchronization for Seer...");

            var now = DateTime.UtcNow;
            var (requests, complete) = await FetchRequestsAsync(config.SeerUrl, config.SeerApiKey, progress, ct);
            var stored = await db.SeerRequestRecords.ToListAsync(ct);
            if (requests.Count == 0 && stored.Count > 0)
                throw new InvalidOperationException($"Seer returned no requests, but {stored.Count} are stored. If that is right, clear the request data and sync again.");

            var library = await RequestLibrary.LoadAsync(db, ct);
            var storedById = new Dictionary<int, SeerRequestRecord>();
            var gone = new List<SeerRequestRecord>();
            foreach (var record in stored)
            {
                // Requests that a changing list made us miss are kept until the next sync.
                var duplicate = !storedById.TryAdd(record.ExternalId, record);
                if (!duplicate && (!complete || requests.ContainsKey(record.ExternalId))) continue;
                db.SeerRequestRecords.Remove(record);
                if (!duplicate) gone.Add(record);
            }
            // One that is requested again under a new number is not gone.
            var again = requests.Values.Where(r => !storedById.ContainsKey(r.Id))
                .Select(r => KeyOf(r.Media?.MediaType, r.Media?.TmdbId, r.Media?.TvdbId)).OfType<string>().ToHashSet();
            // Without a last sync, what is stored can come from another server. Nothing was removed then.
            var removed = gone.Where(r => config.SeerLastSync != null).Where(r => KeyOf(r.MediaType, r.TmdbId, r.TvdbId) is not { } key || !again.Contains(key)).Select(r => (Request: r, Title: new RemovedTitleRecord
            {
                Key = KeyOf(r.MediaType, r.TmdbId, r.TvdbId), Title = r.Title, IsMovie = r.MediaType == "movie",
                App = RemovedTitleRecord.Seer, Instance = RemovedTitleRecord.Seer, RequestedBy = r.RequestedByUsername, Seasons = r.RequestedSeasons,
                LastSeenAt = config.SeerLastSync ?? r.LastUpdated, RemovedAt = now
            })).ToList();
            await NameRemovedAsync(db, config, removed, ct);
            db.RemovedTitles.AddRange(removed.Select(r => r.Title));

            foreach (var (id, request) in requests)
            {
                if (!storedById.TryGetValue(id, out var record))
                    db.SeerRequestRecords.Add(record = new SeerRequestRecord { ExternalId = id });
                var user = request.RequestedBy;
                record.Status = request.Status;
                record.CreatedAt = request.CreatedAt;
                record.UpdatedAt = request.UpdatedAt;
                record.RequestedByUsername = (NotBlank(user?.Username) ?? NotBlank(user?.PlexUsername) ?? NotBlank(user?.DisplayName) ?? "Unknown").Trim();
                record.PlexUsername = NotBlank(user?.PlexUsername);
                var sameTitle = record.TmdbId == request.Media?.TmdbId && !string.IsNullOrEmpty(record.Title);
                record.TmdbId = request.Media?.TmdbId;
                record.TvdbId = request.Media?.TvdbId;
                record.MediaType = request.Media?.MediaType ?? string.Empty;
                if (!sameTitle) record.Title = record.MediaType == "movie" ? MovieWithoutName : ShowWithoutName;
                record.RequestedSeasons = request.Seasons == null ? null : string.Join(",", request.Seasons.Select(x => x.SeasonNumber));
                record.Available = IsAvailable(request, library);
                record.FulfilledAt = record.Available ? record.FulfilledAt ?? library.Find(record) : null;
                record.LastUpdated = now;
            }

            await NameRequestsAsync(db, config, ct);

            config.SeerLastAttempt = DateTime.UtcNow;
            config.SeerLastError = null;
            config.SeerLastSync = now;
            await db.SaveChangesAsync(ct);

            foreach (var (_, title) in removed) _logger.LogInformation("No longer requested in Seer: {Title}, by {User}", title.Title, title.RequestedBy);
            _logger.Log(QuickSync.LogLevel, "Successfully synced Seer: {RequestCount} requests.", requests.Count);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Error during Seer synchronization.");
            if (!ct.IsCancellationRequested)
            {
                // Persist failure independently of any uncommitted, partially imported data.
                using var failedDb = _dbContextFactory.CreateDbContext();
                var failed = await failedDb.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1);
                if (failed != null)
                {
                    failed.SeerLastAttempt = DateTime.UtcNow;
                    failed.SeerLastError = SyncFailure.Describe(ex, "Seer", failed.SeerUrl);
                    await failedDb.SaveChangesAsync();
                }
            }
            throw;
        }
    }

    private const string MovieWithoutName = "Movie Request", ShowWithoutName = "TV Request";

    /// <summary>The list of requests has no names. The library has most of them, so Seer is asked once for each of the others.</summary>
    private async Task NameRequestsAsync(AppDbContext db, AppConfig config, CancellationToken ct)
    {
        var movies = (await db.RadarrMovieRecords.Select(m => m.TmdbId).ToListAsync(ct)).ToHashSet();
        var shows = (await db.SonarrSeriesRecords.Select(s => s.TvdbId).ToListAsync(ct)).ToHashSet();
        var unnamed = db.SeerRequestRecords.Local.Where(r => r.TmdbId > 0 && (r.Title is MovieWithoutName or ShowWithoutName)
            && !(r.MediaType == "movie" ? movies.Contains(r.TmdbId.Value) : shows.Contains(r.TvdbId ?? 0))).ToList();
        foreach (var group in unnamed.GroupBy(r => (r.MediaType, r.TmdbId)).Chunk(5))
            await Task.WhenAll(group.Select(async same =>
            {
                if (NotBlank(await _client.GetTitleAsync(config.SeerUrl!, config.SeerApiKey!, same.Key.MediaType, same.Key.TmdbId!.Value, ct)) is { } title)
                    foreach (var record in same) record.Title = title;
            }));
    }

    private static string? KeyOf(string? mediaType, int? tmdbId, int? tvdbId) =>
        RemovedTitleRecord.KeyOf(mediaType == "movie", mediaType == "movie" ? tmdbId : tvdbId);

    /// <summary>A request for a title in the library was stored without its name. When both were deleted, the library no longer has it either.</summary>
    private async Task NameRemovedAsync(AppDbContext db, AppConfig config, List<(SeerRequestRecord Request, RemovedTitleRecord Title)> removed, CancellationToken ct)
    {
        foreach (var (request, title) in removed.Where(r => r.Title.Title is MovieWithoutName or ShowWithoutName))
        {
            string? name = null;
            if (title.Key != null)
            {
                name = title.IsMovie
                    ? await db.RadarrMovieRecords.Where(m => m.TmdbId == request.TmdbId).Select(m => m.Title).FirstOrDefaultAsync(ct)
                    : await db.SonarrSeriesRecords.Where(s => s.TvdbId == request.TvdbId).Select(s => s.Title).FirstOrDefaultAsync(ct);
                name ??= await db.RemovedTitles.Where(r => r.Key == title.Key && r.App != RemovedTitleRecord.Seer)
                    .OrderByDescending(r => r.RemovedAt).Select(r => r.Title).FirstOrDefaultAsync(ct);
            }
            if (NotBlank(name) == null && request.TmdbId > 0)
                name = await _client.GetTitleAsync(config.SeerUrl!, config.SeerApiKey!, request.MediaType, request.TmdbId.Value, ct);
            title.Title = NotBlank(name) ?? title.Title;
        }
    }

    // All requests are read each time: a title that becomes available, or is removed from the library,
    // changes the media and not always the request, so asking only for changed requests misses it.
    private async Task<(Dictionary<int, SeerRequest> Requests, bool Complete)> FetchRequestsAsync(
        string url, string apiKey, IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        const int take = 100;
        var requests = new Dictionary<int, SeerRequest>();
        for (int skip = 0; ; skip += take)
        {
            progress?.Report(new SyncProgress { Operation = "Fetching Seer requests...", Detail = $"{requests.Count} requests" });
            var page = await _client.GetRequestsAsync(url, apiKey, skip, take, ct);
            foreach (var request in page.Results) requests[request.Id] = request;
            if (page.Results.Count < take) return (requests, requests.Count >= page.PageInfo.Results);
        }
    }

    private static bool IsAvailable(SeerRequest request, RequestLibrary library)
    {
        const int partiallyAvailable = 4, available = 5, completed = 5;
        var media = request.Is4k ? request.Media?.Status4k : request.Media?.Status;
        if (media == available) return true;
        if (media is 6 or 7 || request.Seasons is not { Count: > 0 }) return false;

        // A show is only partially available while other seasons are missing, so look at the requested ones.
        // Seer doesn't complete every request, so a season also counts when Plex has all its episodes.
        return request.Seasons.All(s => s.Status == completed ||
            media == partiallyAvailable && !request.Is4k && library.HasSeason(request.Media?.TvdbId, s.SeasonNumber));
    }

    private static string? NotBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    public async Task<List<SeerRequestRecord>> GetRequestRecordsAsync(CancellationToken ct = default)
    {
        using var db = _dbContextFactory.CreateDbContext();
        return await db.SeerRequestRecords.AsNoTracking().ToListAsync(ct);
    }

    public async Task<string?> TestConnectionAsync(string url, string apiKey, CancellationToken ct = default)
    {
        try
        {
            await _client.TestConnectionAsync(url, apiKey, ct);
            return null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Error testing Seer connection for URL: {Url}", url);
            return SyncFailure.Describe(ex, "Seer", url);
        }
    }

    public async Task ClearAllRequestsAsync(CancellationToken ct = default)
    {
        using var invalidate = _matchStore.MarkStaleWhenDone();
        using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        await db.SeerRequestRecords.ExecuteDeleteAsync(ct);
        _logger.LogInformation("Successfully cleared all Seer requests from the database.");
    }
}

/// <summary>
/// What is in the library, and when it arrived, by Plex. Seer's own mediaAddedAt can be the moment of the request, and for a show
/// it is the date of the show, not of the requested season.
/// </summary>
internal sealed class RequestLibrary
{
    private readonly Dictionary<int, DateTime> _movies = [];
    private readonly Dictionary<(int Show, int Season), DateTime> _seasons = [];
    private readonly HashSet<(int Show, int Season)> _complete = [];

    public static async Task<RequestLibrary> LoadAsync(AppDbContext db, CancellationToken ct)
    {
        var library = new RequestLibrary();
        foreach (var m in await db.PlexMovieRecords.Where(m => m.TmdbId > 0).Select(m => new { Id = m.TmdbId!.Value, m.AddedAt }).ToListAsync(ct))
            if (!library._movies.TryGetValue(m.Id, out var first) || m.AddedAt < first) library._movies[m.Id] = m.AddedAt;

        var episodes = await (from e in db.PlexEpisodeRecords
            join show in db.PlexShowRecords on e.ShowPlexKey equals show.PlexKey
            where show.TvdbId > 0
            select new { Show = show.TvdbId!.Value, e.SeasonNumber, e.EpisodeNumber, e.AddedAt }).ToListAsync(ct);
        foreach (var e in episodes)
        {
            var key = (e.Show, e.SeasonNumber);
            if (!library._seasons.TryGetValue(key, out var last) || e.AddedAt > last) library._seasons[key] = e.AddedAt;
        }

        var inPlex = episodes.Select(e => (e.Show, e.SeasonNumber, e.EpisodeNumber)).ToHashSet();
        var known = await (from e in db.SonarrEpisodeRecords
            join series in db.SonarrSeriesRecords on e.SonarrSeriesRecordId equals series.Id
            select new { Show = series.TvdbId, e.SeasonNumber, e.EpisodeNumber }).ToListAsync(ct);
        foreach (var season in known.GroupBy(e => (e.Show, e.SeasonNumber)))
            if (season.All(e => inPlex.Contains((e.Show, e.SeasonNumber, e.EpisodeNumber)))) library._complete.Add(season.Key);
        return library;
    }

    /// <summary>True when Plex has every episode of the season that Sonarr lists.</summary>
    public bool HasSeason(int? tvdbId, int season) => tvdbId is { } show && _complete.Contains((show, season));

    /// <summary>A season has arrived with its last episode. Null when unknown, or when the title was there before the request.</summary>
    public DateTime? Find(SeerRequestRecord request)
    {
        DateTime? arrived = null;
        if (request.MediaType == "movie")
        {
            if (request.TmdbId is { } tmdb && _movies.TryGetValue(tmdb, out var added)) arrived = added;
        }
        else if (request.TvdbId is { } tvdb && !string.IsNullOrEmpty(request.RequestedSeasons))
        {
            foreach (var part in request.RequestedSeasons.Split(','))
            {
                if (!int.TryParse(part, out var season) || !_seasons.TryGetValue((tvdb, season), out var added)) return null;
                if (arrived == null || added > arrived) arrived = added;
            }
        }
        return arrived >= request.CreatedAt ? arrived : null;
    }
}
