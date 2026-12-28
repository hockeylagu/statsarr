using Statsarr.Data;
using Statsarr.Services;

namespace Statsarr.Models;

/// <summary>What was decided for a whole title, and for the one season or version of it that is open.</summary>
/// <param name="Title">The row that stands for the title: what holds it back, or else its highest score.</param>
/// <param name="Rows">Its seasons or versions.</param>
/// <param name="Choice">A mark or a choice to keep that covers all of it. Otherwise Standard.</param>
/// <param name="Part">The open season or version, when there are others.</param>
/// <param name="PartChoice">A mark or a choice to keep for this part alone. Otherwise Standard.</param>
public sealed record DecisionScope(MatchedMediaEntry Title, List<MatchedMediaEntry> Rows, RetentionPolicyType Choice, MatchedMediaEntry? Part, RetentionPolicyType PartChoice)
{
    /// <summary>The part has no choice of its own, but the title or a tag decides for it.</summary>
    public bool PartFollows => Part != null && PartChoice == RetentionPolicyType.Standard && IsDecided(Part);

    /// <param name="rows">All rows of the same show or movie, with the open one.</param>
    public static DecisionScope For(MatchedMediaEntry open, IReadOnlyCollection<MatchedMediaEntry> rows, IReadOnlyCollection<RetentionPolicyRecord> policies)
    {
        var onDisk = rows.Where(r => r.TotalSize > 0).ToList();
        if (onDisk.Count == 0) onDisk = [open];
        var parts = onDisk.Select(r => (Row: r, Choices: Choices(r, policies))).ToList();
        var title = parts.Where(p => p.Choices.Title).Select(p => p.Row.RetentionPolicy).FirstOrDefault(RetentionPolicyType.Standard);
        // Each one decided by itself comes to the same as the whole.
        if (title == RetentionPolicyType.Standard && onDisk.All(IsDecided) && onDisk.Select(r => r.IsPolicyProtected).Distinct().Count() == 1) title = onDisk[0].RetentionPolicy;

        var others = parts.Where(p => !p.Choices.Own).Select(p => p.Row).ToList();
        var stands = TitleRow.Decides(title != RetentionPolicyType.Standard && parts.Where(p => p.Row.RetentionPolicy == title).Select(p => p.Row).ToList() is { Count: > 0 } same ? same
            : others.Count > 0 ? others : onDisk);
        var part = onDisk.Count > 1 && onDisk.Contains(open) ? open : null;
        return new(stands, onDisk, title, part, part != null && parts.First(p => p.Row == part).Choices.Own ? part.RetentionPolicy : RetentionPolicyType.Standard);
    }

    private static bool IsDecided(MatchedMediaEntry row) => row.IsPolicyProtected || row.RetentionPolicy == RetentionPolicyType.Delete;

    // Only the choice that counts for the row: an older or weaker one can be stored too.
    private static (bool Title, bool Own) Choices(MatchedMediaEntry row, IReadOnlyCollection<RetentionPolicyRecord> policies)
    {
        if (!IsDecided(row) || row.IsKeptByTag) return default;
        var isShow = RetentionPolicyService.IsShowKey(RetentionPolicyService.Keys(row).First());
        var own = RetentionPolicyService.ItemKeys(row).Where(k => isShow || k.Contains(":file:")).ToHashSet();
        var title = RetentionPolicyService.Identities(row).Concat(RetentionPolicyService.ItemKeys(row)).Where(k => !own.Contains(k)).ToHashSet();
        var same = policies.Where(p => p.Policy == row.RetentionPolicy).ToList();
        var byTitle = same.Any(p => RetentionPolicyService.PolicyKeys(p).Any(title.Contains));
        return (byTitle, !byTitle && same.Any(p => RetentionPolicyService.PolicyKeys(p).Any(own.Contains)));
    }
}
