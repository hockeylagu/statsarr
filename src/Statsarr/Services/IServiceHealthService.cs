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
}

public record ServiceHealthSummary(
    List<ServiceHealthItem> Items,
    int HealthyCount,
    int TotalConfiguredCount,
    bool IsTautulliStale,
    string? TautulliWarning);

public interface IServiceHealthService
{
    Task<ServiceHealthSummary> GetHealthSummaryAsync(CancellationToken ct = default);
}
