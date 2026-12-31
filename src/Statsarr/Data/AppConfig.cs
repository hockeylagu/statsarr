using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public class AppConfig
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string PlexUrl { get; set; } = string.Empty;

    [Required]
    public string PlexToken { get; set; } = string.Empty;

    /// <summary>Address for links in the browser, when it differs from the one Statsarr uses.</summary>
    public string? PlexWebUrl { get; set; }

    /// <summary>Identifies the Plex server in links. Read during a sync.</summary>
    public string? PlexMachineId { get; set; }

    /// <summary>Identifies this installation to Plex. Created once and reused for every request.</summary>
    public string? PlexClientIdentifier { get; set; }

    [Required]
    public string RootScanFolder { get; set; } = string.Empty;

    /// <summary>Cron expression for the sync of every service. Empty turns it off.</summary>
    public string? SyncSchedule { get; set; } = Helpers.SyncSchedule.Default;

    /// <summary>Cron expression for the file scan. Empty turns it off.</summary>
    public string? ScanSchedule { get; set; } = Helpers.SyncSchedule.DefaultScan;

    public string TautulliUrl { get; set; } = string.Empty;
    public string TautulliApiKey { get; set; } = string.Empty;
    public string? TautulliWebUrl { get; set; }

    public string? SeerUrl { get; set; }
    public string? SeerApiKey { get; set; }
    public string? SeerWebUrl { get; set; }

    public bool HistoryImported { get; set; }
    public DateTime? TautulliLastSync { get; set; }
    public DateTime? PlexLastSync { get; set; }
    public DateTime? SeerLastSync { get; set; }
    public DateTime? FileScannerLastSync { get; set; }
    /// <summary>Until when the changes since that scan were followed. Null when they were not.</summary>
    public DateTime? FilesWatchedAt { get; set; }
    /// <summary>How recent the stored files are.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public DateTime? FilesAsOf => FilesWatchedAt > FileScannerLastSync ? FilesWatchedAt : FileScannerLastSync;

    /// <summary>When the last sync of every service started, quick or full.</summary>
    public DateTime? LastSyncAll { get; set; }
    public DateTime? LastFullSync { get; set; }

    public string? PlexLastError { get; set; }
    public string? TautulliLastError { get; set; }
    public string? SeerLastError { get; set; }
    public DateTime? PlexLastAttempt { get; set; }
    public DateTime? TautulliLastAttempt { get; set; }
    public DateTime? SeerLastAttempt { get; set; }

    public bool MatchesStale { get; set; } = true;
    /// <summary>Goes up with each change, so matches calculated from older data are not taken for current.</summary>
    public long MatchesRevision { get; set; }
    public DateTime? MatchesComputedAtUtc { get; set; }
    public string? MatchesStateKey { get; set; }
    /// <summary>Goes up with each choice that changes a score, so a score made before it is not taken for current.</summary>
    public long MatchesChoices { get; set; }
    /// <summary>What the scores depend on besides the titles and the choices, such as the day.</summary>
    public string? MatchesScoresKey { get; set; }
    /// <summary>The first known play. Nobody can say what was watched before it.</summary>
    public DateTime? MatchesFirstPlay { get; set; }
}
