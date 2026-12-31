namespace Statsarr.Services;

/// <summary>A part of the dashboard that loads on its own, so one that fails does not take the others along.</summary>
public sealed class DashboardPanel(string name, Func<Task> load)
{
    public string Name => name;
    public bool Ready { get; private set; }
    /// <summary>It loaded once, so there is something to show while it refreshes.</summary>
    public bool Loaded { get; private set; }
    public bool Busy { get; private set; }
    public Exception? Error { get; private set; }
    public async Task RefreshAsync()
    {
        if (Busy) return;
        Busy = true;
        Error = null;
        Ready = false;
        try { await load(); Ready = Loaded = true; }
        catch (Exception ex) { Error = ex; }
        finally { Busy = false; }
    }
}
