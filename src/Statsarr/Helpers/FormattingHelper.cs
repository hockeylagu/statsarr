namespace Statsarr.Helpers;

public static class FormattingHelper
{
    /// <summary>Binary units (1 TiB = 1024^4 bytes), as in qBittorrent, Radarr and Sonarr.</summary>
    public static string FormatSize(long bytes)
    {
        string[] units = { "B", "KiB", "MiB", "GiB", "TiB" };
        double size = bytes;
        int unitIndex = 0;
        while (size >= 1024 && unitIndex < units.Length - 1)
        {
            size /= 1024;
            unitIndex++;
        }
        return $"{size:N2}\u00A0{units[unitIndex]}";
    }

    /// <summary>Stored times are UTC; every page shows local time in this format.</summary>
    public static string FormatDate(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public static string DescribeForecast(Statsarr.Models.VolumeSpaceInfo volume) => volume switch
    {
        { IsStale: true } => "Reading overdue, forecast paused",
        { EstimatedDaysRemaining: int days, DailyGrowthBytes: double growth } =>
            $"Full in about {days} days at {FormatSize((long)growth)} per day",
        { SnapshotDaysCount: < 30 } => $"Forecast available after {30 - volume.SnapshotDaysCount} more daily readings",
        _ => "No growth over the last 30 readings"
    };
}
