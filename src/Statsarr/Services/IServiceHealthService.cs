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
    /// <summary>What pauses suggestions, with the settings to look at. Any app that is out of date can, but not the file scan.</summary>
    public List<(string Text, string Tab)> Pauses
    {
        get
        {
            var pauses = Items.Where(i => i.SettingsTab != "general" && i.Problem != null).Select(i => ($"{i.Name}: {i.Problem}", i.SettingsTab)).ToList();
            if (IsTautulliStale && TautulliWarning != null && Items.All(i => i.SettingsTab != "tautulli")) pauses.Add((TautulliWarning, "tautulli"));
            return pauses;
        }
    }
}

public interface IServiceHealthService
{
    Task<ServiceHealthSummary> GetHealthSummaryAsync(CancellationToken ct = default);
}
