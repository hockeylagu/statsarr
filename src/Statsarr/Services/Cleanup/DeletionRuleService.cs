using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>Loads what the rules need, and lets <see cref="DeletionDecisions"/> decide.</summary>
public class DeletionRuleService(IUserMappingService users, DeletionRuleOptions options, IRetentionPolicyService choices, IAppConfigService settings,
    IServiceHealthService health, AllocationVerifier verifier) : IDeletionRuleService
{
    /// <summary>Raise this when the rules or the season grouping change, so stored suggestions are calculated again.</summary>
    public const int RulesVersion = 26;

    public async Task<DateTime?> FindFactsAsync(List<MatchedMediaEntry> entries, CancellationToken ct = default)
    {
        var shows = DeletionDecisions.GroupShows(entries);
        await verifier.VerifyAsync(entries, shows.Select(s => s.Show).ToList(), ct);
        var library = new LibraryTitles(entries);
        foreach (var entry in entries)
        {
            (entry.Frees, entry.ShowFrees) = (entry.VerifiedBytes, null);
            entry.IsInLibrary = entry.Status == MatchStatus.QbitOnly && library.Has(entry);
        }
        foreach (var (show, parts) in shows.Where(s => s.Parts.Count > 1))
            foreach (var part in parts) part.ShowFrees = show.VerifiedBytes;
        var plays = entries.SelectMany(e => e.TautulliHistory).Select(h => h.WatchedAt).Where(d => d > DateTime.MinValue);
        return plays.Any() ? plays.Min() : null;
    }

    public async Task ScoreAsync(List<MatchedMediaEntry> entries, DateTime? firstPlay, CancellationToken ct = default)
    {
        var (usersTask, choicesTask, healthTask, settingsTask) = (users.GetMappingsAsync(), LoadChoicesAsync(entries, ct), health.GetHealthSummaryAsync(ct), settings.GetConfigAsync(ct));
        await Task.WhenAll(usersTask, choicesTask, healthTask, settingsTask);

        var (now, config) = (DateTime.UtcNow, await settingsTask);
        var tautulliStale = options.EnableSyncFreshnessGate && (string.IsNullOrWhiteSpace(config.TautulliUrl) || string.IsNullOrWhiteSpace(config.TautulliApiKey)
            || !config.HistoryImported || config.TautulliLastError != null || !config.TautulliLastSync.HasValue
            || (now - config.TautulliLastSync.Value).TotalHours > options.Hours("Tautulli"));
        var names = (await usersTask).Where(m => !string.IsNullOrWhiteSpace(m.SeerUsername)).GroupBy(m => m.SeerUsername, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().TautulliUsername, StringComparer.OrdinalIgnoreCase);
        var facts = new RuleFacts(now, DateOnly.FromDateTime(now.ToLocalTime()), firstPlay ?? DateTime.MinValue,
            [.. (await healthTask).Items.Where(i => i.State != SourceHealthState.Healthy)], tautulliStale, await choicesTask, names);
        new DeletionDecisions(options, facts).DecideAll(entries, ct);
    }

    private async Task<List<RetentionPolicyRecord>> LoadChoicesAsync(List<MatchedMediaEntry> entries, CancellationToken ct)
    {
        await choices.RememberAliasesAsync(entries, ct);
        return await choices.GetPoliciesAsync(ct);
    }
}
