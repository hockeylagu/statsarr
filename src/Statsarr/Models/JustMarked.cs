using Statsarr.Data;
using Statsarr.Services;

namespace Statsarr.Models;

/// <summary>
/// The rows that were marked for deletion while a page listed them. They stay in their place, so that they can be deleted
/// right away, although a filter such as "Suggested to delete" leaves them out now.
/// </summary>
public sealed class JustMarked
{
    private readonly Dictionary<(string, string), int> _ranks = [];

    private static (string, string) KeyOf(MatchedMediaEntry row) => (RetentionPolicyService.Keys(row).First(), row.FileName);

    public bool Contains(MatchedMediaEntry row) => _ranks.Count > 0 && _ranks.ContainsKey(KeyOf(row));

    public void Clear() => _ranks.Clear();

    /// <summary>The listed rows that were not marked when they were loaded, with their place. Take it before the rows are loaded again.</summary>
    public static Dictionary<(string, string), int> Unmarked(IEnumerable<MatchedMediaEntry> listed) =>
        listed.Where(r => r.RetentionPolicy != RetentionPolicyType.Delete || r.JustDecided).DistinctBy(KeyOf).ToDictionary(KeyOf, r => r.CleanupRank);

    /// <summary>Remembers which of the listed rows are marked now, and gives them their earlier place.</summary>
    public void Update(Dictionary<(string, string), int> unmarked, IEnumerable<MatchedMediaEntry> rows)
    {
        var marked = rows.Where(r => r.RetentionPolicy == RetentionPolicyType.Delete).ToLookup(KeyOf);
        foreach (var key in _ranks.Keys.Where(k => !marked.Contains(k)).ToList()) _ranks.Remove(key);
        foreach (var group in marked)
        {
            if (unmarked.TryGetValue(group.Key, out var rank)) _ranks[group.Key] = rank;
            if (_ranks.TryGetValue(group.Key, out rank))
                foreach (var row in group) row.CleanupRank = rank;
        }
    }
}
