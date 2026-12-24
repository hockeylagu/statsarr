namespace Statsarr.Models;

public record DeletionReason(string Code, string Description, int ScoreDelta);

public class DeletionRuleOptions
{
    public int MinWatchPercentComplete { get; set; } = 80;
    public int AddedGraceDays { get; set; } = 30;
    public int RequestGraceDays { get; set; } = 90;
    public int RecentWatchProtectionDays { get; set; } = 60;
    public int UnwatchedStaleDays { get; set; } = 90;
    public int UnwatchedVeryStaleDays { get; set; } = 180;
    public int InactivityNormalDays { get; set; } = 180;
    public int InactivityImportantDays { get; set; } = 360;
    public bool ProtectActiveSeeding { get; set; } = true;
    public bool ProtectMonitored { get; set; } = false;
}
