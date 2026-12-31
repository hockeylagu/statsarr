using Statsarr.Data;
using Statsarr.Helpers;

namespace Statsarr.Models;

public enum VerdictKind { No, NotYet, Check, Maybe, Probably, Yes, Marked }

/// <summary>The answer to "should I delete it?", in a few words, and the one thing that decides it.</summary>
public sealed record Verdict(VerdictKind Kind, string Answer, string? Why = null)
{
    /// <summary>The same answer, for where it is not the only question.</summary>
    public string AboutDeleting => Kind switch
    {
        VerdictKind.NotYet when Answer == "Not yet" => "Don't delete yet",
        VerdictKind.No when Answer == "No" => "Don't delete",
        VerdictKind.Maybe => "Maybe delete it",
        VerdictKind.Probably => "Probably delete it",
        _ => Answer
    };

    /// <param name="size">Of the whole title, when the entry is only a part of it.</param>
    public static Verdict For(TitleInfo entry, long? size = null)
    {
        var rule = entry.DeletionRule;
        var why = Lower(Services.DeletionRuleService.WithoutProtected(rule).Replace("Review required: ", "").Replace("Paused: ", "").Replace("Not watched: ", ""));
        if (entry.Hold == HoldReason.NoFiles) return new(VerdictKind.No, "Nothing to delete", "no files on disk");
        if (entry.RetentionPolicy == RetentionPolicyType.Delete)
            return new(VerdictKind.Marked, "Marked for deletion", entry.DeletionLevel == DeletionPriority.None ? why : null);
        if (entry.IsPolicyProtected) return new(VerdictKind.No, "Keep it", why);
        if (entry.IsDeletionPausedDueToStaleSync) return new(VerdictKind.Check, "Can't tell yet", rule.Replace("Paused: ", ""));
        if (entry.Hold == HoldReason.Uncertain) return new(VerdictKind.Check, "Check it first", why);
        if (entry.DeletionLevel != DeletionPriority.None)
            return entry.DeletionLevel switch
            {
                DeletionPriority.Critical => new(VerdictKind.Yes, "Yes, delete it"),
                DeletionPriority.Important => new(VerdictKind.Probably, "Probably"),
                _ => new(VerdictKind.Maybe, "Maybe", "low score")
            };
        if (entry.Hold == HoldReason.None && entry.DeletionReasons.Count > 0) return new(VerdictKind.No, "No", "low score");
        // It would not be suggested after the wait either, also with the points for the space that it can free by then.
        if (entry.IsScoredOnly && entry.ShownScore + (entry.ShownScore > 0 ? Services.DeletionRuleService.SpacePoints(size ?? entry.TotalSize) : 0) < Services.DeletionRuleService.LowestScore)
        {
            if (entry.DeletionReasons is not [{ ScoreDelta: 0 } only]) return new(VerdictKind.No, "No", "low score");
            return IsNew(only.Hold) ? new(VerdictKind.NotYet, "Not yet", Lower(only.Description)) : new(VerdictKind.No, "No", Lower(only.Description));
        }
        // These pass by themselves or after a change elsewhere. The others say that someone still wants it.
        if (entry.Hold is HoldReason.Seeding or HoldReason.UnmonitorFirst or HoldReason.RestOfShow || IsNew(entry.Hold))
            return new(VerdictKind.NotYet, "Not yet", why);
        return new(VerdictKind.No, "No", why.Length > 0 ? why : "nothing speaks for it");
    }

    /// <summary>The same answer in one word, for a list.</summary>
    public static string Label(DeletionPriority level) => level switch
    {
        DeletionPriority.Critical => "Yes",
        DeletionPriority.Important => "Probably",
        _ => "Maybe"
    };

    /// <summary>What speaks most for deleting it, and the space that frees.</summary>
    public static string MainReason(TitleInfo entry)
    {
        var frees = entry.HasVerifiedSavings ? $"Frees {FormattingHelper.FormatSize(entry.VerifiedBytes!.Value)}" : null;
        var reason = entry.DeletionReasons.Where(r => r.Code != "SIZE" && r.ScoreDelta > 0).MaxBy(r => r.ScoreDelta)?.Description;
        return string.Join(" · ", new[] { reason, reason != null && frees != null ? Lower(frees) : frees }.OfType<string>());
    }

    /// <summary>The answer for the "Delete it?" column. Null when there is nothing to say.</summary>
    public static string? InList(TitleInfo entry)
    {
        if (entry.RetentionPolicy == RetentionPolicyType.Delete) return "Marked";
        if (entry.IsPolicyProtected) return "Kept";
        if (entry.DeletionLevel != DeletionPriority.None) return $"{Label(entry.DeletionLevel)} · {entry.DeletionScore}";
        return entry.IsScoredOnly ? $"{(entry.IsSeeding ? "Seeding" : For(entry).Answer)} · {entry.ShownScore}" : null;
    }

    private static bool IsNew(HoldReason hold) => hold is HoldReason.Added or HoldReason.Requested;

    private static string Lower(string text) => text.Length > 1 && char.IsLower(text[1]) ? char.ToLowerInvariant(text[0]) + text[1..] : text;
}
