using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>Seasons in a row that Sonarr knows and does not download.</summary>
/// <param name="Skipped">Sonarr waits for a later season, so this one would be missing in between.</param>
public sealed record UnmonitoredSeasons(int First, int Last, bool Skipped)
{
    public string Name => First == Last ? $"Season {First}" : $"Seasons {First}–{Last}";
}

/// <summary>A continuing show, and how much of its latest season someone watched.</summary>
/// <param name="SeasonSize">What an average season on the disk takes, so about what the next one will.</param>
/// <param name="NextAirs">When the season that Sonarr waits for airs, when that is known. In the past when nothing is to come.</param>
public sealed record MonitoringItem(string Title, SonarrSeriesRecord? Series, SeasonInterest? Interest, string? RequestedBy, long SeasonSize, DateTime? NextAirs = null)
{
    /// <summary>The first title of the show.</summary>
    public int TitleId { get; init; }

    /// <summary>When it has to be stopped, or else when someone last played it, and what that saves.</summary>
    public string When => string.Join(" · ", new[]
    {
        NextAirs is { } airs ? FormattingHelper.FormatAirs(airs) : LastPlayed,
        SeasonSize > 0 ? $"{FormattingHelper.FormatSize(SeasonSize)} per season" : null
    }.OfType<string>());

    /// <summary>How much of the latest season was watched.</summary>
    public string Progress => Interest == null ? "Never played" : $"S{Interest.Season:00} · {Interest.Completed}/{Interest.Total} watched";
    /// <summary>When someone last played the show, unless <see cref="Progress"/> says that nobody did.</summary>
    public string? LastPlayed => Interest == null ? null : Interest.LastWatched is { } last ? $"played {FormattingHelper.FormatAgo(last)}" : "never played";

    public string Reason => string.Join(" · ", new[]
    {
        Interest == null ? null : $"Season {Interest.Season}: {Interest.Completed} of {Interest.Total} watched{(Interest.User != null ? $" by {Interest.User}" : "")}",
        Interest?.LastWatched is { } last ? $"show last played {FormattingHelper.FormatAgo(last)}" : RequestedBy != null ? $"never played, requested by {RequestedBy}" : "never played"
    }.OfType<string>());

    /// <summary>Shows to stop: nobody finished the latest season. The one that airs first is first, so it is stopped in time.
    /// Then those that wait for a season without a date to come, and then the largest.</summary>
    /// <param name="airs">From <see cref="NextSeasons.LoadNextAiringAsync"/>.</param>
    public static List<MonitoringItem> ToStop(IEnumerable<MatchedMediaEntry> entries, DateTime now, IReadOnlyDictionary<int, DateTime>? airs = null) =>
        InOrder(entries.Where(e => e.ShouldUnmonitor).GroupBy(Key).Select(show => Create([.. show], now, airs)), now);

    internal static List<MonitoringItem> InOrder(IEnumerable<MonitoringItem> toStop, DateTime now) =>
        [.. toStop.OrderBy(i => i.NextAirs >= now ? i.NextAirs : DateTime.MaxValue).ThenByDescending(i => !string.IsNullOrEmpty(i.Series?.EmptySeasons)).ThenByDescending(i => i.SeasonSize)];

    /// <summary>Shows that someone keeps up with, while their next season is not downloaded. The last watched first.</summary>
    public static List<MonitoringItem> ToStart(IEnumerable<MatchedMediaEntry> entries, DateTime now) =>
        [.. entries.GroupBy(Key).Where(show =>
            {
                var series = SeriesOf(show).ToList();
                return series.Any(s => s.IsContinuing) && !series.Any(s => s.WillDownloadMore)
                    && !show.Any(e => e.RetentionPolicy is RetentionPolicyType.Delete or RetentionPolicyType.Disposable);
            })
            .Select(show => Create([.. show], now)).Where(i => i.Interest is { IsFinished: true }).OrderByDescending(i => i.Interest!.LastWatched)];

    /// <summary>The first date to come. Without one the last that passed: an old season that was never found says nothing about the next.</summary>
    public static DateTime? NextOf(IEnumerable<DateTime> dates, DateTime now)
    {
        var all = dates.Order().Select(d => (DateTime?)d).ToList();
        return all.Find(d => d >= now) ?? all.LastOrDefault();
    }

    private static string? Key(MatchedMediaEntry entry) => RetentionPolicyService.Keys(entry).FirstOrDefault();

    public static IEnumerable<SonarrSeriesRecord> SeriesOf(IEnumerable<MatchedMediaEntry> show) =>
        show.SelectMany(e => e.GroupedEntries.Append(e)).Select(e => e.SonarrSeries ?? e.SonarrEpisode?.Series).OfType<SonarrSeriesRecord>();

    private static MonitoringItem Create(List<MatchedMediaEntry> show, DateTime now, IReadOnlyDictionary<int, DateTime>? airs = null)
    {
        // Specials are not a season to compare with.
        var seasons = show.Where(e => e.TotalSize > 0 && TitleRow.SeasonOf(e) is > 0).GroupBy(TitleRow.SeasonOf).ToList();
        DateTime? next = airs == null ? null : NextOf(SeriesOf(show).Where(s => airs.ContainsKey(s.Id)).Select(s => airs[s.Id]), now);
        var series = SeriesOf(show).OrderByDescending(s => s.WillDownloadMore && !s.OnlyAiring).ThenByDescending(s => s.WillDownloadMore).ThenByDescending(s => s.IsContinuing).FirstOrDefault();
        return new(series?.Title ?? show[0].FileName, series, SeasonInterest.For(show, now),
            show.Select(e => e.SeerRequest).OfType<SeerRequestRecord>().MaxBy(r => r.CreatedAt)?.RequestedByUsername,
            seasons.Count == 0 ? 0 : seasons.Sum(s => s.Sum(e => e.TotalSize)) / seasons.Count, next) { TitleId = show[0].Id };
    }
}
