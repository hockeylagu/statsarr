namespace Statsarr.Services;

public enum SourceHealthState
{
    Healthy,
    Overdue,
    NeverSynced,
    Disconnected,
    Failed
}

public record ServiceHealthItem(
    string Name,
    string SettingsTab,
    SourceHealthState State,
    DateTime? LastSuccessUtc,
    DateTime? LastAttemptUtc,
    string? LastError)
{
    public const string SignInRequired = "Sign in again";

    /// <summary>Why it is not up to date, or null when it is.</summary>
    public string? Problem => State switch
    {
        SourceHealthState.Healthy => null,
        SourceHealthState.Failed => LastError == SignInRequired ? LastError : Helpers.SyncFailure.Readable(LastError),
        SourceHealthState.Disconnected => "The connection is not complete.",
        SourceHealthState.NeverSynced => "Never synced.",
        _ => LastError ?? $"Last synced {(LastSuccessUtc is { } last ? Helpers.FormattingHelper.FormatDate(last) : "too long ago")}, which is too long ago."
    };
}

public record ServiceHealthSummary(
    List<ServiceHealthItem> Items,
    int HealthyCount,
    int TotalConfiguredCount,
    bool IsTautulliStale,
    string? TautulliWarning)
{
    /// <summary>What needs attention, with the settings to look at: the ones to sign in to first, then those with a reason of their own.</summary>
    public List<(string Text, string Tab)> Alerts
    {
        get
        {
            var own = Items.Where(i => i.State is SourceHealthState.Failed or SourceHealthState.Disconnected || i.State == SourceHealthState.Overdue && i.LastError != null).ToList();
            var alerts = own.OrderBy(i => i.LastError == ServiceHealthItem.SignInRequired ? 0 : 1).Select(i => ($"{i.Name}: {i.Problem}", i.SettingsTab)).ToList();
            Add(SourceHealthState.Overdue, "out of date");
            Add(SourceHealthState.NeverSynced, "never synced");
            if (IsTautulliStale && TautulliWarning != null && Items.All(i => i.SettingsTab != "tautulli")) alerts.Add((TautulliWarning, "tautulli"));
            return alerts;

            void Add(SourceHealthState state, string text)
            {
                var items = Items.Except(own).Where(i => i.State == state).ToList();
                if (items.Count > 0) alerts.Add(($"{items.Count} of {TotalConfiguredCount} sources {text}: {string.Join(", ", items.Select(i => i.Name))}", items[0].SettingsTab));
            }
        }
    }
}

public interface IServiceHealthService
{
    Task<ServiceHealthSummary> GetHealthSummaryAsync(CancellationToken ct = default);
}
