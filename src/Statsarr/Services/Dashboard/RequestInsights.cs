using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public record Requests(int Total, int Available, double? AverageDays, int Timed, int Completed, int Known, int Unmapped, int Airing = 0, int NotReleased = 0, int Waiting = 0)
{
    /// <summary>What is still airing or not released is on its way, and what waits for someone has its own number, so only other requests make this "18 of 19".</summary>
    public string Summary => $"{Available:N0}{(Available + Airing + NotReleased + Waiting < Total || Airing + NotReleased + Waiting == 0 ? $" of {Total:N0}" : "")} fulfilled"
        + (Airing > 0 ? $" · {Airing:N0} airing" : "") + (NotReleased > 0 ? $" · {NotReleased:N0} not released" : "");
}

/// <summary>A request that goes nowhere until someone opens Seer: to approve it, or because Seer could not send it on.</summary>
/// <param name="Url">Its page in Seer, when the browser can open it.</param>
public record WaitingRequest(string Title, string? Seasons, string User, DateTime CreatedAt, bool Failed, string? Url)
{
    public static string Summary(IReadOnlyCollection<WaitingRequest> waiting)
    {
        var failed = waiting.Count(r => r.Failed);
        return string.Join(" · ", new[] { waiting.Count > failed ? $"{waiting.Count - failed:N0} to approve" : null, failed > 0 ? $"{failed:N0} failed" : null }.OfType<string>());
    }
}

public record ActivityRequest(string Title, string State, string User, DateTime CreatedAt, bool Fulfilled, string? Seasons = null, string? Key = null)
{
    /// <summary>It has something to open: a show that waits for its last episodes does, one that has not started does not.</summary>
    public bool InLibrary { get; init; }

    /// <summary>"Season 2", "Seasons 1-3" or "Seasons 1, 4", from the numbers Seer gives.</summary>
    public static string? SeasonsText(string? requested)
    {
        var numbers = (requested ?? "").Split(',').Select(s => int.TryParse(s, out var n) ? n : -1).Where(n => n >= 0).Distinct().Order().ToList();
        if (numbers.Count == 0) return null;
        if (numbers.Count == 1) return numbers[0] == 0 ? "Specials" : $"Season {numbers[0]}";
        return "Seasons " + (numbers[^1] - numbers[0] == numbers.Count - 1 ? $"{numbers[0]}-{numbers[^1]}" : string.Join(", ", numbers));
    }

    /// <summary>When it was requested, which seasons, and what stands in its way, such as "Requested 2026-01-02 · seasons 1-3 · declined".</summary>
    public static string TextOf(SeerRequestRecord request) => string.Join(" · ", new[]
    {
        $"Requested {Helpers.FormattingHelper.FormatDay(request.CreatedAt)}", SeasonsText(request.RequestedSeasons)?.ToLowerInvariant(),
        request.Status is 1 or 3 or 4 ? SeerRequestRecord.StatusText(request.Status).ToLowerInvariant() : null
    }.OfType<string>());
}

/// <summary>How the requests from Seer went, and which ones wait for someone.</summary>
public class RequestInsights(IDbContextFactory<AppDbContext> factory)
{
    public const string Airing = "Airing", NotReleased = "Not released", Missing = "Missing";

    public static bool IsFulfilled(SeerRequestRecord request) => request.Available && request.Status != 3;
    public static bool IsWaiting(SeerRequestRecord request) => request.Status is 1 or 4 && !IsFulfilled(request);

    /// <summary>
    /// What approved requests wait for, when that is known. One is airing when a season of it gets more episodes, none that is out is
    /// missing, and none is still without files.
    /// </summary>
    public static Dictionary<SeerRequestRecord, string> WaitingFor(IEnumerable<SeerRequestRecord> requests, IEnumerable<SonarrSeriesRecord> series,
        IEnumerable<RadarrMovieRecord> movies, IReadOnlyCollection<MissingFile> missing)
    {
        static HashSet<int> Seasons(string? numbers) => [.. (numbers ?? "").Split(',').Select(n => int.TryParse(n, out var season) ? season : -1).Where(n => n >= 0)];
        var shows = series.Where(s => s.TvdbId > 0 && s.Monitored).ToLookup(s => s.TvdbId);
        var films = movies.Where(m => m.TmdbId > 0 && m.Monitored).ToLookup(m => m.TmdbId);
        var missingMovies = missing.Where(m => m.Episodes.Count == 0).Select(m => m.Id).ToHashSet();
        var missingSeasons = missing.SelectMany(m => m.Episodes.Select(e => (m.Id, e.Season))).ToHashSet();

        string? Reason(SeerRequestRecord r)
        {
            if (r.MediaType == "movie")
            {
                var found = films[r.TmdbId ?? 0].ToList();
                return found.Count == 0 ? null : missingMovies.Contains(r.TmdbId!.Value) ? Missing
                    : found.All(m => m.FilePath == null && m.Status is "tba" or "announced" or "inCinemas") ? NotReleased : null;
            }
            var asked = Seasons(r.RequestedSeasons);
            if (asked.Any(season => missingSeasons.Contains((r.TvdbId ?? 0, season)))) return Missing;
            return shows[r.TvdbId ?? 0].Any(s => asked.Overlaps(Seasons(s.AiringSeasons)) && !asked.Overlaps(Seasons(s.EmptySeasons))) ? Airing : null;
        }
        return requests.Where(r => r.Status == 2 && !IsFulfilled(r)).Select(r => (Request: r, Reason: Reason(r)))
            .Where(x => x.Reason != null).ToDictionary(x => x.Request, x => x.Reason!);
    }

    public static Requests Summarize(List<SeerRequestRecord> records, List<UserMapping> mappings,
        List<LibraryItem> movies, List<LibraryItem> episodes, ILookup<string, TautulliHistoryRecord> plays,
        ILookup<(int, int), int> coverage, bool canMeasure, bool tvCurrent, Dictionary<SeerRequestRecord, string>? states = null)
    {
        var available = records.Where(IsFulfilled).ToList();
        var times = available.Where(r => r.FulfilledAt >= r.CreatedAt)
            .Select(r => (r.FulfilledAt!.Value - r.CreatedAt).TotalDays).ToList();

        // O(1) indexed lookups instead of O(R x E) linear scans
        var mappingBySeer = mappings
            .Where(m => !string.IsNullOrWhiteSpace(m.SeerUsername))
            .GroupBy(m => m.SeerUsername, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().TautulliUsername, StringComparer.OrdinalIgnoreCase);

        var moviesByTmdb = movies
            .Where(m => m.Movie.HasValue && m.Movie.Value > 0)
            .ToLookup(m => m.Movie!.Value);

        var episodesByShowSeason = episodes
            .Where(e => e.Show.HasValue && e.Show.Value > 0)
            .ToLookup(e => (e.Show!.Value, e.Season));

        int completed = 0, known = 0, unmapped = 0;
        foreach (var r in available)
        {
            mappingBySeer.TryGetValue(r.RequestedByUsername ?? string.Empty, out var user);
            if (string.IsNullOrWhiteSpace(user)) user = r.PlexUsername;
            if (string.IsNullOrWhiteSpace(user)) { unmapped++; continue; }
            if (!canMeasure || r.FulfilledAt == null || r.FulfilledAt < r.CreatedAt) continue;
            List<LibraryItem> required;
            if (r.MediaType == "movie" && r.TmdbId > 0)
            {
                required = moviesByTmdb[r.TmdbId.Value].ToList();
                if (required.Count != 1) continue;
            }
            else if (r.MediaType == "tv" && r.TvdbId is > 0 && tvCurrent && !string.IsNullOrEmpty(r.RequestedSeasons))
            {
                var seasons = r.RequestedSeasons.Split(',').Select(x => int.TryParse(x, out var n) ? n : -1).ToHashSet();
                var show = r.TvdbId.Value;
                required = [];
                bool allCovered = true;
                foreach (var s in seasons)
                {
                    if (!coverage.Contains((show, s))) { allCovered = false; break; }
                    var seasonEps = episodesByShowSeason[(show, s)].ToList();
                    if (!coverage[(show, s)].ToHashSet().SetEquals(seasonEps.Select(e => e.Episode)))
                    {
                        allCovered = false;
                        break;
                    }
                    required.AddRange(seasonEps);
                }
                if (!allCovered) continue;
            }
            else continue;
            if (required.Count == 0 || required.Any(i => !i.IsKnown(plays))) continue;
            known++;
            if (required.All(i => plays[i.Key].Any(w => w.IsFinished && w.WatchedAt >= r.FulfilledAt &&
                string.Equals(user, w.User, StringComparison.OrdinalIgnoreCase)))) completed++;
        }
        return new(records.Count, available.Count, times.Count == 0 ? null : times.Average(), times.Count, completed, known, unmapped, records.Count(r => states?.GetValueOrDefault(r) == Airing), records.Count(r => states?.GetValueOrDefault(r) == NotReleased), records.Count(IsWaiting));
    }

    /// <summary>The requests that wait for someone in Seer, whenever they were made. The oldest waits longest, so it is first.</summary>
    public async Task<List<WaitingRequest>> LoadWaitingAsync()
    {
        var links = await AppLinkService.LoadAsync(factory);
        using var db = await factory.CreateDbContextAsync();
        if (string.IsNullOrEmpty(await db.AppConfigs.Where(c => c.Id == 1).Select(c => c.SeerUrl).FirstOrDefaultAsync())) return [];
        return (await db.SeerRequestRecords.AsNoTracking().Where(r => r.Status == 1 || r.Status == 4).ToListAsync()).Where(IsWaiting).OrderBy(r => r.CreatedAt)
            .Select(r => new WaitingRequest(r.Title, ActivityRequest.SeasonsText(r.RequestedSeasons), r.RequestedByUsername, r.CreatedAt, r.Status == 4, links.Seer(r))).ToList();
    }
}
