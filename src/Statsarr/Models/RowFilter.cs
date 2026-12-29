namespace Statsarr.Models;

/// <summary>The filters on what a row of Matching shows: how large it is, who watched it and when it was added.</summary>
public sealed record RowFilter(int? LargerThanGb, string? Watched, int? AddedMonthsAgo)
{
    public const string Never = "never", Started = "started", Finished = "finished", Dropped = "dropped";

    public static readonly int[] Sizes = [5, 10, 25, 50, 100];
    public static readonly int[] Months = [3, 6, 12, 24, 36];

    /// <param name="hasPlays">Tautulli has plays. Without any, nobody can say that a title was never watched.</param>
    public bool Fits(MatchedMediaEntry row, bool hasPlays, DateTime now) =>
        (LargerThanGb is not { } size || row.TotalSize > size * 1024L * 1024 * 1024)
        && (AddedMonthsAgo is not { } months || row.AddedDate < now.AddMonths(-months))
        && Watched switch
        {
            Never => hasPlays && (row.PlexMovie != null || row.PlexEpisode != null) && row.Watched.State == WatchState.NotWatched,
            Started => row.Watched.State is WatchState.Started or WatchState.Partly,
            Finished => row.Watched.State == WatchState.Watched,
            Dropped => row.IsDropped,
            _ => true
        };
}
