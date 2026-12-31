using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>Shows whose next season Sonarr should stop or start downloading.</summary>
public class NextSeasons(IDbContextFactory<AppDbContext> factory)
{
    /// <summary>
    /// Shows that are not monitored, while a season without files still is. Nothing downloads it, but Seer shows it as requested already.
    /// </summary>
    public async Task<List<SonarrSeriesRecord>> LoadBlockedShowsAsync()
    {
        using var db = await factory.CreateDbContextAsync();
        // Seer may not use every Sonarr. The ones it uses have requested shows that no other Sonarr has.
        var requested = db.SonarrSeriesRecords.Where(s => s.TvdbId > 0 && db.SeerRequestRecords.Any(r => r.TvdbId == s.TvdbId)
            && !db.SonarrSeriesRecords.Any(o => o.TvdbId == s.TvdbId && o.SonarrInstanceId != s.SonarrInstanceId));
        return await db.SonarrSeriesRecords.AsNoTracking()
            .Where(s => !s.Monitored && s.EmptySeasons != null && s.EmptySeasons != "" && requested.Any(r => r.SonarrInstanceId == s.SonarrInstanceId))
            .OrderBy(s => s.Title).ToListAsync();
    }

    /// <summary>
    /// Shows that ended, with a file for every episode that Sonarr monitors. All it can still do is replace them with better ones.
    /// One that another Sonarr still waits for is left out, because a show is unmonitored in all of them.
    /// </summary>
    public async Task<List<SonarrSeriesRecord>> LoadFinishedShowsAsync()
    {
        using var db = await factory.CreateDbContextAsync();
        var shows = await db.SonarrSeriesRecords.AsNoTracking().Where(s => s.Monitored)
            .Select(s => new
            {
                Series = s,
                Finished = s.Status == "ended" && s.EpisodeRecords.Any(e => e.Monitored) && !s.EpisodeRecords.Any(e => e.Monitored && e.FilePath == null)
            }).ToListAsync();
        return shows.GroupBy(s => RetentionPolicyService.ShowKey(s.Series)).Where(g => g.All(s => s.Finished))
            .Select(g => g.First().Series).OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>When the next season airs that Sonarr waits for, by the number of the show in Statsarr. Without a date it is left out.</summary>
    public async Task<Dictionary<int, DateTime>> LoadNextAiringAsync()
    {
        using var db = await factory.CreateDbContextAsync();
        var episodes = await db.SonarrEpisodeRecords.AsNoTracking()
            .Where(e => e.Series!.Monitored && e.Series.EmptySeasons != null && e.Series.EmptySeasons != "" && e.FilePath == null && e.AirDateUtc != null)
            .Select(e => new { e.SonarrSeriesRecordId, e.SeasonNumber, e.AirDateUtc, e.Series!.EmptySeasons }).ToListAsync();
        var now = DateTime.UtcNow;
        return episodes.Where(e => e.EmptySeasons!.Split(',').Contains(e.SeasonNumber.ToString()))
            .GroupBy(e => e.SonarrSeriesRecordId).ToDictionary(g => g.Key, g => MonitoringItem.NextOf(g.Select(e => e.AirDateUtc!.Value), now)!.Value);
    }

    /// <summary>The shows to stop and to start again, as they were calculated with the scores.</summary>
    public async Task<(List<MonitoringItem> Stop, List<MonitoringItem> Start)> LoadNextSeasonsAsync()
    {
        var airs = await LoadNextAiringAsync();
        using var db = await factory.CreateDbContextAsync();
        var rows = await db.NextSeasons.AsNoTracking().Join(db.Titles, n => n.TitleId, t => t.Id, (n, t) => new { Show = n, t.FileName, t.StableKey }).ToListAsync();
        var series = await db.SonarrSeriesRecords.AsNoTracking().Include(s => s.SonarrInstance).ToListAsync();
        var (byId, byShow, now) = (series.ToDictionary(s => s.Id), series.ToLookup(RetentionPolicyService.ShowKey), DateTime.UtcNow);
        var items = rows.Select(r =>
        {
            var show = r.Show.SonarrSeriesId is { } id ? byId.GetValueOrDefault(id) : null;
            // Each Sonarr can wait for another season of it.
            var next = MonitoringItem.NextOf(byShow[r.StableKey].Where(s => airs.ContainsKey(s.Id)).Select(s => airs[s.Id]), now);
            return (r.Show.Stop, Item: new MonitoringItem(show?.Title ?? r.FileName, show,
                r.Show.Season is { } season ? new(season, r.Show.Completed, r.Show.Total, r.Show.User, r.Show.LastWatched) : null, r.Show.RequestedBy, r.Show.SeasonSize, r.Show.Stop ? next : null) { TitleId = r.Show.TitleId });
        }).ToLookup(i => i.Stop, i => i.Item);
        return (MonitoringItem.InOrder(items[true], now), [.. items[false].OrderByDescending(i => i.Interest!.LastWatched)]);
    }

    /// <summary>What to do about the next season of a show, or about one that ended, also when the only problem is that nobody can request it.</summary>
    /// <param name="show">All rows of the show.</param>
    public async Task<NextSeason?> LoadNextSeasonAsync(IReadOnlyCollection<MatchedMediaEntry> show)
    {
        if (NextSeason.For(show, DateTime.UtcNow) is { } next) return next;
        if (MonitoringItem.SeriesOf(show).FirstOrDefault(s => s is { Monitored: true, Status: "ended" }) is { } ended
            && (await LoadFinishedShowsAsync()).FirstOrDefault(s => RetentionPolicyService.ShowKey(s) == RetentionPolicyService.ShowKey(ended)) is { } finished)
            return new(true, new(finished.Title, finished, null, null, 0), Finished: true);
        var ids = MonitoringItem.SeriesOf(show).Where(s => !s.Monitored && !string.IsNullOrEmpty(s.EmptySeasons)).Select(s => s.Id).ToHashSet();
        if (ids.Count == 0) return null;
        return (await LoadBlockedShowsAsync()).FirstOrDefault(s => ids.Contains(s.Id)) is { } blocked
            ? new(false, new(blocked.Title, blocked, null, null, 0), Unblock: true) : null;
    }

    /// <summary>Seasons that Sonarr knows and does not download, and that no row of the show has. Seasons in a row are one line.</summary>
    /// <param name="show">All rows of the show.</param>
    public async Task<List<UnmonitoredSeasons>> LoadUnmonitoredSeasonsAsync(IReadOnlyCollection<MatchedMediaEntry> show)
    {
        var series = MonitoringItem.SeriesOf(show).DistinctBy(s => s.Id).ToList();
        if (series.Count == 0) return [];
        var ids = series.Select(s => s.Id).ToList();
        using var db = await factory.CreateDbContextAsync();
        var known = await db.SonarrEpisodeRecords.AsNoTracking().Where(e => ids.Contains(e.SonarrSeriesRecordId) && e.SeasonNumber > 0)
            .GroupBy(e => e.SeasonNumber).Select(g => new { Season = g.Key, Wanted = g.Any(e => e.Monitored || e.FilePath != null) }).OrderBy(g => g.Season).ToListAsync();
        var rows = show.Select(TitleRow.SeasonOf).ToHashSet();
        var first = show.Where(r => r.TotalSize > 0).Select(TitleRow.SeasonOf).Where(n => n > 0).Min() ?? int.MaxValue;
        var next = series.Where(s => s.WillDownloadMore).ToList();
        var later = next.Any(s => s.MonitorsNewSeasons == true) ? int.MaxValue
            : next.SelectMany(s => $"{s.EmptySeasons},{s.AiringSeasons}".Split(',', StringSplitOptions.RemoveEmptyEntries)).Select(int.Parse).DefaultIfEmpty(0).Max();

        List<UnmonitoredSeasons> found = [];
        int? previous = null;
        foreach (var season in known)
        {
            if (season.Wanted || rows.Contains(season.Season)) previous = null;
            else
            {
                var skipped = season.Season > first && season.Season < later;
                if (previous != null && found[^1].Skipped == skipped) found[^1] = found[^1] with { Last = season.Season };
                else found.Add(new(season.Season, season.Season, skipped));
                previous = season.Season;
            }
        }
        return found;
    }
}
