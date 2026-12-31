using Statsarr.Data;
using Statsarr.Services;

namespace Statsarr.Models;

/// <summary>How many titles a list of the Cleanup table has, and the space that they free.</summary>
public sealed record CleanupTotals(string Group, int Titles, long Bytes)
{
    /// <summary>Counted like the rows that the list shows.</summary>
    public static CleanupTotals For<T>(string group, IEnumerable<TitleRow<T>> titles) where T : TitleInfo
    {
        var listed = titles.Select(t => t.Parts.Where(p => DashboardFilter.Includes(p, group)).ToList()).Where(parts => parts.Count > 0).ToList();
        return new(group, listed.Count, listed.SelectMany(parts => parts).Sum(p => p.VerifiedBytes ?? 0));
    }

    /// <summary>Several titles can be decided on at once when they are suggested or marked. The others are looked at one by one.</summary>
    public static bool CanSelect(TitleInfo title) => title.RetentionPolicy == RetentionPolicyType.Delete || CanDecide(title);

    public static bool CanDecide(TitleInfo title) =>
        title.DeletionLevel != DeletionPriority.None && title.RetentionPolicy != RetentionPolicyType.Delete && !title.IsPolicyProtected;
}
