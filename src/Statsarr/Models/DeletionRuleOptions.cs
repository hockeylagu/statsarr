namespace Statsarr.Models;

public record DeletionReason(string Code, string Description, int ScoreDelta);

public class DeletionRuleOptions
{
    public int MinWatchPercentComplete { get; set; } = 80;
    public int InProgressMinPercent { get; set; } = 20;
    public int InProgressProtectionDays { get; set; } = 30;
    public int AddedGraceDays { get; set; } = 45;
    public int RequestGraceDays { get; set; } = 90;
    public int RecentWatchProtectionDays { get; set; } = 60;
    public int ActiveSeasonProgressionDays { get; set; } = 90;
    public int MinRepeatGapHours { get; set; } = 24;
    public int StaleSyncThresholdDays { get; set; } = 2;
    public Dictionary<string, int> FreshnessHours { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> RetentionTags { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public double Hours(string source) => FreshnessHours.TryGetValue(source, out var hours) && hours > 0
        ? hours : Math.Max(1, StaleSyncThresholdDays) * 24;
    public bool EnableSyncFreshnessGate { get; set; } = true;
    public bool ProtectActiveSeeding { get; set; } = true;
    public bool ProtectMonitored { get; set; } = false;
}
