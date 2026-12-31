using Statsarr.Components.Shared;
using Statsarr.Helpers;
using Statsarr.Models;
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

    protected bool _syncLoading;
    protected SyncProgress? _syncProgress;

    /// <summary>Syncs from this tab, with its progress and how it went.</summary>
    /// <param name="reload">Reads what the tab shows again, also after a failure.</param>
    protected async Task SyncAsync(string app, string? url, Func<IProgress<SyncProgress>, Task> sync, Func<Task> reload)
    {
        if (_syncLoading) return;
        _syncLoading = true;
        _syncProgress = new SyncProgress { Operation = "Syncing..." };
        try
        {
            var done = false; // Progress can still arrive after the end.
            await sync(new Progress<SyncProgress>(p => { if (!done) { _syncProgress = p; StateHasChanged(); } }));
            done = true;
            await reload();
            _syncProgress = new SyncProgress { Operation = "Synced", IsCompleted = true };
        }
        catch (Exception ex)
        {
            var reason = SyncFailure.Describe(ex, app, url);
            await TryAsync(reload, failure: "Could not load this tab. Reload the page.");
            _syncProgress = new SyncProgress { Operation = $"{app} sync failed", Detail = reason, IsFailed = true };
        }
        finally
        {
            _syncLoading = false;
            await OnSynced.InvokeAsync();
        }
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
