using Statsarr.Models;
using Statsarr.Services;

namespace Statsarr.Tests.TestSupport;

internal static class MatchingExtensions
{
    public static async Task PopulateDeletionPrioritiesAsync(this DeletionRuleService rules, List<MatchedMediaEntry> entries) =>
        await rules.ScoreAsync(entries, await rules.FindFactsAsync(entries));

    public static async Task SaveAsync(this SqliteMatchStore store, List<MatchedMediaEntry> entries, string key) =>
        await store.SaveAsync(entries, await store.GetStateAsync() with { LinksKey = key, ScoresKey = key });

    public static async Task<bool> IsFreshAsync(this SqliteMatchStore store, string key) => (await store.GetStateAsync()).IsCurrent(key, key);
}
