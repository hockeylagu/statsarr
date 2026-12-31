using Statsarr.Data;
using Statsarr.Helpers;

namespace Statsarr.Models;

public enum VerdictKind { NoFiles, Kept, No, NotYet, Unknown, Check, Maybe, Probably, Yes, Marked }

/// <summary>The answer to "should I delete it?", in a few words, and the one thing that decides it.</summary>
public sealed record Verdict(VerdictKind Kind, string? Why = null)
{
    public string Answer => Kind switch
    {
        VerdictKind.NoFiles => "Nothing to delete",
        VerdictKind.Kept => "Keep it",
        VerdictKind.No => "No",
        VerdictKind.NotYet => "Not yet",
        VerdictKind.Unknown => "Can't tell yet",
        VerdictKind.Check => "Check it first",
        VerdictKind.Maybe => "Maybe",
        VerdictKind.Probably => "Probably",
        VerdictKind.Yes => "Yes, delete it",
        VerdictKind.Marked => "Marked for deletion",
        _ => throw new ArgumentOutOfRangeException(nameof(Kind))
    };

    /// <summary>The same answer, for where it is not the only question.</summary>
    public string AboutDeleting => Kind switch
    {
        VerdictKind.NotYet => "Don't delete yet",
        VerdictKind.No => "Don't delete",
        VerdictKind.Maybe => "Maybe delete it",
        VerdictKind.Probably => "Probably delete it",
        _ => Answer
    };

    /// <param name="size">Of the whole title, when the entry is only a part of it.</param>
    public static Verdict For(TitleInfo entry, long? size = null)
    {
        var why = Lower(entry.DeletionRule);
        if (entry.Hold == HoldReason.NoFiles) return new(VerdictKind.NoFiles, "no files on disk");
        if (entry.RetentionPolicy == RetentionPolicyType.Delete)
            return new(VerdictKind.Marked, entry.DeletionLevel == DeletionPriority.None ? why : null);
        if (entry.IsPolicyProtected) return new(VerdictKind.Kept, why);
        if (entry.IsDeletionPausedDueToStaleSync) return new(VerdictKind.Unknown, entry.DeletionRule);
        if (entry.Hold == HoldReason.Uncertain) return new(VerdictKind.Check, why);
        if (entry.DeletionLevel != DeletionPriority.None)
            return entry.DeletionLevel switch
            {
                DeletionPriority.Critical => new(VerdictKind.Yes),
                DeletionPriority.Important => new(VerdictKind.Probably),
                _ => new(VerdictKind.Maybe, "low score")
            };
        if (entry.Hold == HoldReason.None && entry.DeletionReasons.Count > 0) return new(VerdictKind.No, "low score");
        // It would not be suggested after the wait either, also with the points for the space that it can free by then.
        if (entry.IsScoredOnly && entry.ShownScore + (entry.ShownScore > 0 ? Services.DeletionPoints.SpacePoints(size ?? entry.TotalSize) : 0) < Services.DeletionPoints.LowestScore)
        {
            if (entry.DeletionReasons is not [{ ScoreDelta: 0 } only]) return new(VerdictKind.No, "low score");
            return IsNew(only.Hold) ? new(VerdictKind.NotYet, Lower(only.Description)) : new(VerdictKind.No, Lower(only.Description));
        }
        // These pass by themselves or after a change elsewhere. The others say that someone still wants it.
        if (entry.Hold is HoldReason.Seeding or HoldReason.UnmonitorFirst or HoldReason.RestOfShow || IsNew(entry.Hold))
            return new(VerdictKind.NotYet, why);
        return new(VerdictKind.No, why.Length > 0 ? why : "nothing speaks for it");
    }

    /// <summary>What keeps a title that is marked for deletion, and what kind of reason that is.</summary>
    public static string HeldBy(HoldReason hold, string sentence) => hold switch
    {
        HoldReason.None or HoldReason.NoFiles or HoldReason.RestOfShow => sentence,
        HoldReason.Paused => $"Paused: {sentence}",
        HoldReason.Uncertain => $"Review required: {Lower(sentence)}",
        _ => $"Protected: {sentence}"
    };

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
