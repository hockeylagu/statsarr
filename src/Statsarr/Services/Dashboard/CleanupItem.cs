using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>One line of the cleanup list: a movie, a download, a whole show, or a season that was marked on its own.</summary>
public sealed record CleanupItem(TitleSummary Row, List<TitleSummary> Parts)
{
    public long Size => Parts.Sum(p => p.VerifiedBytes ?? 0);
    public int Score => Parts.Max(p => p.DeletionScore);
    /// <summary>How sure the suggestion is.</summary>
    public DeletionPriority Level => Parts.MaxBy(p => p.DeletionScore)!.DeletionLevel;
    /// <summary>What to mark: files that come later are not part of it, unlike the seasons of a show.</summary>
    public List<TitleSummary> MarkRows => Row.IsWholeShow ? [Row] : Parts;
    /// <summary>What to keep: the title when all of it is here, so that a better file later is kept too.</summary>
    public List<TitleSummary> KeepRows => Row.IsVersion ? Parts : [Row];
    /// <summary>A file of a movie that has others too also says which one it is.</summary>
    public string Name => Parts.Count == 1 && Row.IsVersion ? $"{Row.Title} · {MediaQuality.OfFile(Row.FileName)}" : Row.Title;
    public int Versions => Row.IsWholeShow ? 0 : Parts.Count;
    public int Seasons => Row.IsWholeShow ? Parts.Where(p => p.IsSeasonGroup).Select(p => p.SeasonNumber).Distinct().Count() : 0;
    /// <summary>The longest one also warns that the title may be downloaded again.</summary>
    public string? Reason => Parts.Select(p => p.TopDeletionReason).MaxBy(r => r?.Length ?? 0);
    /// <summary>The reason without its asides. It always keeps when it was, without saying that this is the last play.</summary>
    public string? ShortReason => Reason is { } reason
        ? System.Text.RegularExpressions.Regex.Replace(reason.Split(" · ", 2)[0], @", (?:\d+ started|added before that)(?=,|$)", "").Replace(", last played ", ", ") : null;
    /// <summary>What protects it now, if anything does.</summary>
    public string? HeldBy => Parts.FirstOrDefault(p => p.DeletionScore == 0 && p.DeletionRule != "") is { } part ? Verdict.HeldBy(part.Hold, part.DeletionRule) : null;

    /// <summary>Joins the seasons of a show when all of them are in <paramref name="rows"/>.</summary>
    public static List<CleanupItem> Group(IEnumerable<TitleSummary> rows, IEnumerable<TitleSummary> all)
    {
        var parts = all.Where(m => m.TotalSize > 0 && TitleKeys.IsShowKey(m.StableKey))
            .GroupBy(m => m.StableKey).ToDictionary(g => g.Key, g => g.Count());
        var files = all.Where(m => m.TotalSize > 0 && TitleKeys.IsMovieKey(m.StableKey))
            .GroupBy(m => m.StableKey).Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.Count());
        return rows.GroupBy(m => m.StableKey).SelectMany(g => parts.TryGetValue(g.Key, out var count) && count == g.Count()
                ? [Show(g.ToList())]
                : files.TryGetValue(g.Key, out var versions) ? [Movie(g.ToList(), versions)]
                : g.Select(m => new CleanupItem(m, [m])))
            .OrderByDescending(i => i.Score).ThenByDescending(i => i.Size).ToList();
    }

    /// <summary>Ranks rows for the Cleanup table: suggested titles first, then by the score that shows, then by the space the whole title frees. The rows of a title stay together.</summary>
    public static void Rank(IEnumerable<TitleInfo> entries)
    {
        var rank = 0;
        foreach (var entry in entries
            .GroupBy(e => TitleRow.KeyOf(e.StableKey, e.RetentionPolicy, e.IsPolicyProtected, e.DeletionLevel, e.TotalSize, e))
            .OrderByDescending(g => g.Max(e => e.DeletionScore)).ThenByDescending(g => g.Max(e => e.ShownScore))
            .ThenByDescending(g => g.Sum(e => e.VerifiedBytes ?? 0)).ThenByDescending(g => g.Sum(e => e.TotalSize))
            .SelectMany(g => g.OrderBy(e => e.SeasonNumber ?? e.PlexEpisode?.SeasonNumber)))
            entry.CleanupRank = rank++;
    }

    private static CleanupItem Movie(List<TitleSummary> parts, int versions)
    {
        foreach (var part in parts) part.IsVersion = true;
        return parts.Count == 1 ? new(parts[0], parts) : new(new TitleSummary
        {
            Id = parts[0].Id, FileName = parts[0].FileName, Title = parts[0].Title, StableKey = parts[0].StableKey, IsVersion = parts.Count < versions
        }, parts);
    }

    private static CleanupItem Show(List<TitleSummary> parts)
    {
        var name = (parts.FirstOrDefault(p => p.IsSeasonGroup) ?? parts[0]).FileName;
        return new(new TitleSummary
        {
            Id = parts[0].Id,
            FileName = System.Text.RegularExpressions.Regex.Replace(name, @" - Season \d+$", ""),
            StableKey = parts[0].StableKey,
            IsWholeShow = true
        }, parts);
    }
}
