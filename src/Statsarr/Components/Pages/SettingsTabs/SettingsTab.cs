using Statsarr.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Statsarr.Components.Pages.SettingsTabs;

public abstract class SettingsTab : ComponentBase
{
    [Inject] protected ISnackbar Snackbar { get; set; } = null!;
    [Inject] protected IDialogService DialogService { get; set; } = null!;
    /// <summary>A sync from this tab ended, whether it worked or not.</summary>
    [Parameter] public EventCallback OnSynced { get; set; }
    [Inject] private IScrollManager Scroll { get; set; } = null!;
    [Inject] private ILoggerFactory Loggers { get; set; } = null!;

    /// <summary>Does the work and says so. When it fails the form stays as it is, to try again.</summary>
    protected async Task<bool> TryAsync(Func<Task> work, string? success = null, string failure = "Could not save. Try again.")
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            Loggers.CreateLogger(GetType()).LogError(ex, "Settings: {Failure}", failure);
            Snackbar.Add(failure, Severity.Error);
            return false;
        }
        if (success != null) Snackbar.Add(success, Severity.Success);
        return true;
    }

    /// <summary>Goes to the form that a button above it filled in.</summary>
    protected async Task ShowFormAsync(string id, MudTextField<string>? first)
    {
        StateHasChanged();
        await Task.Yield(); // The fields have the new values once they are drawn.
        await Scroll.ScrollIntoViewAsync($"#{id}", ScrollBehavior.Auto);
        if (first != null) await first.FocusAsync();
    }

    /// <summary>Asks before something is removed. The red button names it.</summary>
    protected Task<bool> ConfirmAsync(string title, string message, string yes) => ConfirmDialog.AskAsync(DialogService, title, message, yes);

    protected static string ClearText(string app) =>
        $"This removes Statsarr's copy of your {app} data. Nothing changes in {app}, and what you marked or kept stays that way. The next sync reads it again. Until then, suggestions can be wrong.";

    protected Task<bool> ConfirmDiscardAsync(string form) =>
        ConfirmDialog.AskAsync(DialogService, "Unsaved changes", $"Discard your changes to {form}?", "Discard", "Keep editing");
}
