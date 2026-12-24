namespace Statsarr.Models;

public record SyncProgress
{
    public string Operation { get; init; } = string.Empty;
    public int Current { get; init; }
    public int Total { get; init; }
    public string Detail { get; init; } = string.Empty;
    public bool IsCompleted { get; init; }
    public bool IsFailed { get; init; }

    public double Percentage => Total > 0 ? (double)Current / Total * 100 : 0;
    public int Remaining => Total - Current;
}

public record ServiceSyncResult
{
    public string ServiceName { get; init; } = string.Empty;
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }
    public TimeSpan Duration { get; init; }
}

public record SyncResult
{
    public List<ServiceSyncResult> Services { get; init; } = new();
    public bool AllSucceeded => Services.All(s => s.Success);
    public bool AnyFailed => Services.Any(s => !s.Success);
    public IEnumerable<ServiceSyncResult> FailedServices => Services.Where(s => !s.Success);
    public TimeSpan TotalDuration { get; init; }
}
