using Statsarr.Data;
using Statsarr.Services;

namespace Statsarr.Models;

/// <summary>What to do about the next season of a show, apart from whether to delete the ones on disk.</summary>
/// <param name="Stop">Nobody finished the latest season, so the next one is not worth downloading. Otherwise someone did, and it won't download.</param>
public sealed record NextSeason(bool Stop, MonitoringItem Show)
{
    /// <summary>Null when nothing has to change. Needs all rows of the show, because the latest season decides.</summary>
    public static NextSeason? For(IReadOnlyCollection<MatchedMediaEntry> show, DateTime now) =>
        MonitoringItem.ToStop(show, now).FirstOrDefault() is { } stop ? new(true, stop)
        : MonitoringItem.ToStart(show, now).FirstOrDefault() is { } start ? new(false, start) : null;

    public SonarrSeriesRecord? Series => Show.Series;

    public string Answer => !Stop ? "Monitor next seasons" : Series?.MonitoringSteps is { Length: > 0 } steps ? steps : "Unmonitor next seasons";

    public string? Why => Show.Interest is not { } interest ? null
        : Stop ? $"nobody finished season {interest.Season} ({interest.Completed} of {interest.Total})" : $"season {interest.Season} finished{(interest.User != null ? $" by {interest.User}" : "")}";

    /// <summary>Whether Sonarr waits for this season, which has no files yet.</summary>
    public bool Monitors(int? season) => Stop && season != null && (Series?.EmptySeasons ?? "").Split(',').Contains(season.ToString());
}
