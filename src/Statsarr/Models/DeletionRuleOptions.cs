using Statsarr.Data;

namespace Statsarr.Models;

/// <param name="Hold">What <paramref name="Description"/> is about, when it says that someone still wants the title and not a part of its score.</param>
public record DeletionReason(string Code, string Description, int ScoreDelta, HoldReason Hold = HoldReason.None);

public class DeletionRuleOptions
{
    public int InProgressMinPercent { get; set; } = 20;
    public int InProgressProtectionDays { get; set; } = 30;
    public int AddedGraceDays { get; set; } = 45;
    public int RequestGraceDays { get; set; } = 90;
    public int RecentWatchProtectionDays { get; set; } = 60;
    public int ActiveSeasonProgressionDays { get; set; } = 90;
    public int ShowProgressionDays { get; set; } = 180;
    /// <summary>A show counts as unwatched when less than this share of it was watched, and nothing in the last <see cref="AbandonedAfterDays"/> days.</summary>
    public int AbandonedMaxPercent { get; set; } = 25;
    public int AbandonedAfterDays { get; set; } = 365;
    /// <summary>A title that was only started counts as dropped when nobody played it in this many days.</summary>
    public int DroppedAfterDays { get; set; } = 90;
    public int MinRepeatGapHours { get; set; } = 24;
    public int StaleSyncThresholdDays { get; set; } = 2;
    public Dictionary<string, int> FreshnessHours { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> RetentionTags { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>qBittorrent tags or categories of torrents to keep, even when stopped. Values from configuration are added to these.</summary>
    public List<string> KeepTorrentLabels { get; set; } = ["lts", "upload", "to-reupload"];
    /// <summary>Why to keep a torrent. Null when it has none of those labels.</summary>
    public string? KeepLabelOf(TorrentRecord torrent) => torrent.Tags.Split(',', StringSplitOptions.TrimEntries).Append(torrent.Category.Split('.')[0])
        .FirstOrDefault(label => KeepTorrentLabels.Contains(label, StringComparer.OrdinalIgnoreCase));
    public double Hours(string source) => FreshnessHours.TryGetValue(source, out var hours) && hours > 0
        ? hours : Math.Max(1, StaleSyncThresholdDays) * 24;
    public bool EnableSyncFreshnessGate { get; set; } = true;
    public bool ProtectActiveSeeding { get; set; } = true;
    public bool ProtectMonitored { get; set; } = false;
    /// <summary>Keeps shows that Sonarr expects more episodes of, unless nobody watches them and the next season is not monitored.</summary>
    public bool ProtectContinuing { get; set; } = true;
}
