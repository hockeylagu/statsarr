using MudBlazor;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>Marks, keeps and releases titles for a page: says what was done, with a way back.</summary>
public sealed class Decisions(IRetentionPolicyService policies, ISnackbar snackbar, ILogger<Decisions> logger)
{
    /// <summary>A choice was taken back, maybe one that was made on another page.</summary>
    public event Func<Task>? Undone;

    /// <param name="what">The title, or how many titles.</param>
    /// <param name="done">What to say when it worked.</param>
    /// <param name="undone">Runs before the pages load their titles again.</param>
    /// <returns>False when nothing changed. The message for that is shown already.</returns>
    public async Task<bool> ChangeAsync(string what, string done, Func<Task> change, Action? undone = null)
    {
        Func<Task> undo;
        try
        {
            undo = await policies.ChangeTogetherAsync(change);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not change {Title}", what);
            snackbar.Add($"Could not change {what}. Try again.", Severity.Error);
            return false;
        }

        snackbar.Add(done, Severity.Success, options =>
        {
            options.Action = "Undo";
            options.OnClick = _ => UndoAsync(what, undo, undone);
            // A message with a button otherwise stays until it is closed.
            options.RequireInteraction = false;
            options.VisibleStateDuration = 10_000;
        });
        return true;
    }

    private async Task UndoAsync(string what, Func<Task> undo, Action? undone)
    {
        try
        {
            await undo();
            undone?.Invoke();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not undo the change of {Title}", what);
            snackbar.Add(ex is InvalidOperationException ? ex.Message : $"Could not undo the change of {what}. Try again on the title itself.", Severity.Error);
        }
        foreach (var page in Undone?.GetInvocationList().Cast<Func<Task>>() ?? []) await page();
    }

    /// <summary>What to mark for a title: a show as a whole, and each file of a movie, so that a file added later is not marked with them.</summary>
    /// <param name="onlyThis">Decides on these rows alone, and not on their whole show.</param>
    public static List<MatchedMediaRecord> MarkRows(MatchedMediaEntry title, IReadOnlyCollection<MatchedMediaEntry> rows, bool onlyThis = false) =>
        IsShow(title, onlyThis) ? [Whole(title, rows)] : Records(rows);

    /// <summary>What to keep. With all of its files it is the movie, and with it a better file that comes later.</summary>
    public static List<MatchedMediaRecord> KeepRows(MatchedMediaEntry title, IReadOnlyList<MatchedMediaEntry> rows, bool onlyThis = false) =>
        IsShow(title, onlyThis) || rows.Count == rows[0].VersionCount ? [Whole(title, rows, onlyThis)] : Records(rows);

    public static List<MatchedMediaRecord> Records(IEnumerable<MatchedMediaEntry> rows) => rows.Select(row => new MatchedMediaRecord
    {
        FileName = row.FileName, StableKey = RetentionPolicyService.Keys(row).First(), IsSeasonGroup = row.IsSeasonGroup, SeasonNumber = row.SeasonNumber, IsVersion = row.IsVersion
    }).ToList();

    public static bool IsShow(MatchedMediaEntry title, bool onlyThis = false) => !onlyThis && RetentionPolicyService.IsShowKey(RetentionPolicyService.Keys(title).First());

    /// <summary>The title as a whole.</summary>
    public static MatchedMediaRecord Whole(MatchedMediaEntry title, IReadOnlyCollection<MatchedMediaEntry> rows, bool onlyThis = false)
    {
        var isShow = IsShow(title, onlyThis);
        return new()
        {
            FileName = isShow ? System.Text.RegularExpressions.Regex.Replace(title.FileName, @" - Season \d+$", "") : rows.Count > 1 ? title.Title : title.FileName,
            StableKey = RetentionPolicyService.Keys(title).First(),
            IsWholeShow = isShow
        };
    }
}
