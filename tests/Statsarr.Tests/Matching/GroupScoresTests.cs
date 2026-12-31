using System.Text.Json;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Matching;

/// <summary>After a choice only the titles it can change are calculated again. That must give the same as calculating everything.</summary>
public sealed class GroupScoresTests : IDisposable
{
    private readonly TestLibrary _library = new();

    public void Dispose() => _library.Dispose();

    private static string Text(MatchedMediaEntry e) => JsonSerializer.Serialize(new
    {
        Key = RetentionPolicyService.Keys(e).First(), e.FileName, e.Title, e.Status, e.TotalSize, e.IsMonitored, Files = e.GroupedEntries.Select(g => g.FileName), Plays = e.TautulliHistory.Count,
        e.DeletionLevel, e.DeletionScore, e.ShownScore, e.DeletionRule, e.DeletionReasons, e.VerifiedBytes, e.RetentionPolicy, e.RetentionKeepUntil, e.RetentionSource,
        e.IsSuggestedFavorite, e.IsDeletionPausedDueToStaleSync, e.IsDropped, e.ShouldUnmonitor
    });

    private async Task<List<string>> NowAsync() => [.. (await _library.Matching.GetMatchedMediaAsync()).Select(Text).Order(StringComparer.Ordinal)];

    private async Task<List<string>> RowsAsync() => [.. (await _library.Matching.GetMatchSummaryAsync())
        .Select(r => JsonSerializer.Serialize(new { r.StableKey, r.FileName, r.Title, r.TotalSize, r.VerifiedBytes, r.DeletionScore, r.DeletionLevel, r.DeletionRule, r.TopDeletionReason, r.RetentionPolicy, r.RetentionKeepUntil, r.IsPolicyProtected, r.ShouldUnmonitor }))
        .Order(StringComparer.Ordinal)];

    /// <returns>The titles as they are now, which are the same as after a full calculation.</returns>
    private async Task<List<string>> CheckAsync()
    {
        var (now, rows) = (await NowAsync(), await RowsAsync());
        await _library.Store.MarkStaleAsync();
        Assert.Equal(await NowAsync(), now);
        Assert.Equal(await RowsAsync(), rows);
        return now;
    }

    [Fact]
    public async Task EveryChoiceGivesTheSameAsCalculatingEverything()
    {
        var policies = _library.Policies;
        var start = await CheckAsync();
        var rows = (await _library.Matching.GetMatchSummaryAsync()).Where(r => r.TotalSize > 0).ToList();
        Assert.Equal(15, rows.Count);
        // One title protects another here, or a season waits for its show.
        Assert.Contains(start, t => t.Contains("Leftover download"));

        var random = new Random(3);
        List<Func<Task>> undo = [];
        for (int i = 0; i < 40; i++)
        {
            var row = rows[random.Next(rows.Count)];
            var part = new MatchedMediaRecord
            {
                FileName = row.FileName, StableKey = row.StableKey, IsSeasonGroup = row.IsSeasonGroup, SeasonNumber = row.SeasonNumber,
                IsWholeShow = row.IsSeasonGroup && random.Next(2) == 0, IsVersion = row.Title.StartsWith("Twice")
            };
            undo.Add(await policies.ChangeTogetherAsync(async () =>
            {
                if (random.Next(3) == 0) await policies.KeepAsync(part, "test", random.Next(2) == 0 ? DateOnly.FromDateTime(DateTime.Now).AddDays(9) : null);
                else await policies.MarkForDeletionAsync(part);
            }));
            await CheckAsync();
            if (random.Next(3) != 0) continue;
            await undo[^1]();
            undo.RemoveAt(undo.Count - 1);
            await CheckAsync();
        }
        for (int i = undo.Count - 1; i >= 0; i--) await undo[i]();
        Assert.Equal(start, await CheckAsync());
    }

    [Fact]
    public async Task AKeptTitleProtectsTheOtherTitleOfItsTorrent()
    {
        var rows = await _library.Matching.GetMatchSummaryAsync();
        MatchedMediaRecord Row(IEnumerable<MatchedMediaRecord> all, string file) => all.Single(r => r.FileName == file);
        Assert.True(Row(rows, "Right.2004.mkv").DeletionScore > 0);

        await _library.Policies.KeepAsync(Row(rows, "Left.2003.mkv"), null);
        Assert.Equal("Protected: Shares torrent pack with a protected title", Row(await _library.Matching.GetMatchSummaryAsync(), "Right.2004.mkv").DeletionRule);

        await _library.Policies.UnkeepAsync([Row(rows, "Left.2003.mkv")]);
        Assert.True(Row(await _library.Matching.GetMatchSummaryAsync(), "Right.2004.mkv").DeletionScore > 0);
    }
}
