using System.Text.Json;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Matching;

/// <summary>After a choice only the titles it can change are calculated again. That must give the same as calculating everything.
/// The tests are in several classes, because those of one class wait for each other.</summary>
public abstract class GroupScoresTestBase : IDisposable
{
    private protected readonly TestLibrary _library = new();

    public void Dispose() => _library.Dispose();

    private static string Text(MatchedMediaEntry e) => JsonSerializer.Serialize(new
    {
        Key = RetentionPolicyService.Keys(e).First(), e.FileName, e.Title, e.Status, e.TotalSize, e.IsMonitored, Files = e.GroupedEntries.Select(g => g.FileName), Plays = e.TautulliHistory.Count,
        e.DeletionLevel, e.DeletionScore, e.ShownScore, e.Hold, e.DeletionRule, e.DeletionReasons, e.VerifiedBytes, e.RetentionPolicy, e.RetentionKeepUntil, e.ChosenBy, e.RetentionSource,
        e.IsSuggestedFavorite, e.IsDeletionPausedDueToStaleSync, e.IsDropped, e.ShouldUnmonitor
    });

    protected async Task<List<string>> NowAsync() => Texts(await _library.Matching.GetMatchedMediaAsync());

    private static List<string> Texts(IEnumerable<MatchedMediaEntry> titles) => [.. titles.Select(Text).Order(StringComparer.Ordinal)];

    protected async Task<List<string>> RowsAsync() => [.. (await _library.Matching.GetMatchSummaryAsync())
        .Select(r => JsonSerializer.Serialize(new { r.StableKey, r.FileName, r.Title, r.TotalSize, r.VerifiedBytes, r.DeletionScore, r.DeletionLevel, r.DeletionRule, r.TopDeletionReason, r.RetentionPolicy, r.RetentionKeepUntil, r.IsPolicyProtected, r.ShouldUnmonitor }))
        .Order(StringComparer.Ordinal)];

    // What the rows of the Library show, sort and search: shows as one row, and each season by itself.
    private static List<string> Listed<T>(List<T> titles) where T : TitleInfo, new()
    {
        CleanupItem.Rank(titles);
        return [.. TitleRow.Group(titles).Select(r => (TitleInfo)r.Entry).Concat(titles).Select(t => string.Join("|", TitleRow.NameOf(t), t.FullTitle, t.StableKey, t.Status, t.PlexTitle, t.ArrTitle, t.HasFile, t.IsMonitored, t.IsSeeding,
            t.IsDownloaded, t.TotalSize, t.AddedDate, t.Watched.Best, t.WatchedPercent, t.Watched.LastWatched, t.CleanupRank, Verdict.InList(t), Verdict.MainReason(t), t.SeerRequest?.Id,
            string.Join(",", AppLinks.Torrents([t]).Select(x => x.Name)), string.Join(",", RetentionPolicyService.Keys(t))))];
    }

    protected Task<(List<MonitoringItem> Stop, List<MonitoringItem> Start)> LoadNextAsync() => new DashboardInsights(_library.Factory, _library.Health.Object).LoadNextSeasonsAsync();

    private static string Texts(List<MonitoringItem> stop, List<MonitoringItem> start)
    {
        static string Text(MonitoringItem i) => $"{i.Title}|{i.Series?.Id}|{i.When}|{i.Progress}|{i.Reason}|{i.NextAirs}";
        return string.Join("\n", stop.Select(Text).Append("start").Concat(start.Select(Text)));
    }

    /// <returns>The titles as they are now, which are the same as after a full calculation.</returns>
    protected async Task<List<string>> CheckAsync()
    {
        var (now, rows, before) = (await NowAsync(), await RowsAsync(), await LoadNextAsync());
        await _library.Store.MarkStaleAsync();
        var all = await _library.Matching.GetMatchedMediaAsync();
        var (stop, start) = await LoadNextAsync();
        Assert.Equal(Texts(all), now);
        Assert.Equal(Texts(stop, start), Texts(before.Stop, before.Start));
        Assert.Equal(await RowsAsync(), rows);
        // The same as from the titles themselves.
        Assert.Equal(Listed(all), Listed(await _library.Matching.GetLibraryAsync()));
        Assert.Equal(MonitoringItem.ToStop(all, DateTime.UtcNow).Select(i => (i.Title, i.Progress, i.SeasonSize)), stop.Select(i => (i.Title, i.Progress, i.SeasonSize)));
        Assert.Equal(MonitoringItem.ToStart(all, DateTime.UtcNow).Select(i => (i.Title, i.Reason, i.SeasonSize)), start.Select(i => (i.Title, i.Reason, i.SeasonSize)));
        return now;
    }

    protected async Task<TitleSummary> RowAsync(string file) => (await _library.Matching.GetMatchSummaryAsync()).Single(r => r.FileName == file);
}
