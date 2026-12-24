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
    public int StaleSyncThresholdDays { get; set; } = 7;
    public bool EnableSyncFreshnessGate { get; set; } = true;
    public bool ProtectActiveSeeding { get; set; } = true;
    public bool ProtectMonitored { get; set; } = false;
}
