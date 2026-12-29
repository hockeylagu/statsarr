using Microsoft.JSInterop;

namespace Statsarr.Helpers;

public static class BackButton
{
    /// <summary>Says that a panel over the page opened or closed, so that Back closes it. See back-button.js.</summary>
    public static async ValueTask SetPanelAsync(this IJSRuntime js, string name, bool open)
    {
        try { await js.InvokeVoidAsync("backButton.set", name, open); }
        catch (Exception ex) when (ex is JSDisconnectedException or TaskCanceledException) { } // The page was closed.
    }
}
