using Statsarr.Data;

namespace Statsarr.Models;

public enum VerdictKind { No, NotYet, Maybe, Probably, Yes, Marked }

/// <summary>The answer to "should I delete it?", in a few words, and the one thing that decides it.</summary>
public sealed record Verdict(VerdictKind Kind, string Answer, string? Why = null)
{
    public MudBlazor.Color Color => Kind switch
    {
        VerdictKind.Yes or VerdictKind.Marked => MudBlazor.Color.Error,
        VerdictKind.Probably or VerdictKind.NotYet => MudBlazor.Color.Warning,
        VerdictKind.Maybe => MudBlazor.Color.Default,
        _ => MudBlazor.Color.Success
    };

    /// <summary>The same answer, for where it is not the only question.</summary>
    public string AboutDeleting => Kind switch
    {
        VerdictKind.NotYet when Answer == "Not yet" => "Don't delete yet",
        VerdictKind.No when Answer == "No" => "Don't delete",
        VerdictKind.Maybe => "Maybe delete it",
        VerdictKind.Probably => "Probably delete it",
        _ => Answer
    };

    public static Verdict For(MatchedMediaEntry entry)
    {
        var rule = entry.DeletionRule;
        var why = Lower(rule.Replace("Protected: ", "").Replace("Review required: ", "").Replace("Paused: ", "").Replace("Not watched: ", ""));
        if (rule.StartsWith("No files on disk")) return new(VerdictKind.No, "Nothing to delete", "no files on disk");
        if (entry.RetentionPolicy == RetentionPolicyType.Delete)
            return new(VerdictKind.Marked, "Marked for deletion", entry.DeletionLevel == DeletionPriority.None ? why : null);
        if (entry.IsPolicyProtected) return new(VerdictKind.No, "Keep it", why);
        if (entry.IsDeletionPausedDueToStaleSync) return new(VerdictKind.NotYet, "Can't tell yet", why);
        if (rule.StartsWith("Review required")) return new(VerdictKind.NotYet, "Check it first", why);
        if (entry.DeletionLevel != DeletionPriority.None)
            return entry.DeletionLevel switch
            {
                DeletionPriority.Critical => new(VerdictKind.Yes, "Yes, delete it"),
                DeletionPriority.Important => new(VerdictKind.Probably, "Probably"),
                _ => new(VerdictKind.Maybe, "Maybe", "low score")
            };
        if (rule.Contains("[Score:")) return new(VerdictKind.No, "No", "low score");
        // These pass by themselves or after a change elsewhere. The others say that someone still wants it.
        if (rule is Services.DeletionRuleService.SeedingRule or Services.DeletionRuleService.UnmonitorRule
            || rule.StartsWith("Waiting for") || rule.StartsWith("Protected: Added") || rule.StartsWith("Protected: Requested"))
            return new(VerdictKind.NotYet, "Not yet", why);
        return new(VerdictKind.No, "No", why.Length > 0 ? why : "nothing speaks for it");
    }

    /// <summary>The same answer in one word, for a list.</summary>
    public static string Label(DeletionPriority level) => level switch
    {
        DeletionPriority.Critical => "Delete",
        DeletionPriority.Important => "Probably",
        _ => "Maybe"
    };

    private static string Lower(string text) => text.Length > 1 && char.IsLower(text[1]) ? char.ToLowerInvariant(text[0]) + text[1..] : text;
}
