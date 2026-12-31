using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Matching;

/// <summary>Many choices after each other, in any order.</summary>
public sealed class GroupScoresEveryChoiceTests : GroupScoresTestBase
{
    [Fact]
    public async Task EveryChoiceGivesTheSameAsCalculatingEverything()
    {
        var policies = _library.Policies;
        var start = await CheckAsync();
        var rows = (await _library.Matching.GetMatchSummaryAsync()).Where(r => r.TotalSize > 0).ToList();
        Assert.Equal(16, rows.Count);
        var (stop, begin) = await LoadNextAsync();
        Assert.Equal(("Running", "Followed"), (Assert.Single(stop).Title, Assert.Single(begin).Title));
        // One title protects another here, or a season waits for its show.
        Assert.Contains(start, t => t.Contains("Leftover download"));

        var random = new Random(3);
        List<Func<Task>> undo = [];
        for (int i = 0; i < 40; i++)
        {
            var row = rows[random.Next(rows.Count)];
            var part = new TitleSummary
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
}
