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
