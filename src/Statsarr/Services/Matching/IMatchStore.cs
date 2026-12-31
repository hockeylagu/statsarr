using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>What the stored titles and scores were calculated from.</summary>
/// <param name="AreLinksStale">Something was synced, scanned or matched by hand since.</param>
/// <param name="LinksKey">The build of Statsarr that decided what belongs together.</param>
/// <param name="ScoresKey">What the scores depend on besides the titles and the choices, such as the day. Null when they all have to be calculated again.</param>
/// <param name="FirstPlay">The first known play.</param>
/// <param name="Revision">Goes up with each change of the links.</param>
/// <param name="Choices">Goes up with each choice.</param>
/// <param name="ChangedGroups">The groups of titles with a choice that their scores don't have yet.</param>
public sealed record MatchState(bool AreLinksStale, string? LinksKey, string? ScoresKey, DateTime? FirstPlay, long Revision, long Choices, int[] ChangedGroups)
{
    public bool HasLinks(string key) => !AreLinksStale && LinksKey == key;
    public bool IsCurrent(string linksKey, string scoresKey) => HasLinks(linksKey) && ScoresKey == scoresKey && ChangedGroups.Length == 0;
}

public interface IMatchStore
{
    /// <summary>What belongs together can be different now, so the next page that needs it finds that out again.</summary>
    void MarkStale();
    Task MarkStaleAsync(CancellationToken ct = default);
    /// <summary>Saves what changed in <paramref name="db"/>, and notes in the same transaction whose scores that changes.</summary>
    /// <remarks>In the transaction of <paramref name="db"/> when it has one, which the caller then commits.</remarks>
    /// <param name="keys">The keys of the titles (<see cref="RetentionPolicyService"/>), or null for all of them.</param>
    Task SaveChoiceAsync(AppDbContext db, IReadOnlyCollection<string>? keys, CancellationToken ct = default);
    /// <summary>Saves what changed in <paramref name="db"/>, and notes in the same transaction that other titles can belong together now.</summary>
    Task SaveLinksAsync(AppDbContext db, CancellationToken ct = default);
    /// <summary>Read this before what is calculated, so a change made meanwhile is seen afterwards.</summary>
    Task<MatchState> GetStateAsync(CancellationToken ct = default);
    /// <summary>Replaces every title and score.</summary>
    /// <param name="state">What they were calculated from: the state before that, with the new keys and first play.</param>
    Task SaveAsync(List<MatchedMediaEntry> entries, MatchState state, CancellationToken ct = default);
    /// <summary>Replaces the scores of these titles.</summary>
    /// <param name="all">These are all of the titles, so <see cref="MatchState.ScoresKey"/> counts for them too.</param>
    Task SaveScoresAsync(List<MatchedMediaEntry> entries, MatchState state, bool all, CancellationToken ct = default);
    /// <summary>The groups with a title that has one of these keys.</summary>
    Task<int[]> FindGroupsAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default);
    Task<List<TitleSummary>> LoadTopLevelAsync(CancellationToken ct = default);
    /// <summary>Every title for the list of the Library, without its files.</summary>
    Task<List<LibraryTitle>> LoadLibraryAsync(CancellationToken ct = default);
    /// <param name="groups">Only the titles of these groups (<see cref="TitleRecord.GroupId"/>), or null for all of them.</param>
    Task<List<MatchedMediaEntry>> LoadHydratedAsync(int[]? groups = null, CancellationToken ct = default);
}

public static class MatchStoreExtensions
{
    /// <summary>Marks materialized matches stale when the returned scope ends, even after a partial failure.</summary>
    /// <remarks>A quick sync that found nothing new leaves them as they are.</remarks>
    public static IDisposable MarkStaleWhenDone(this IMatchStore store) => new Scope(store, QuickSync.Current);

    private sealed class Scope(IMatchStore store, QuickSync? quick) : IDisposable
    {
        public void Dispose()
        {
            if (quick is not { Changed: false }) store.MarkStale();
        }
    }
}
