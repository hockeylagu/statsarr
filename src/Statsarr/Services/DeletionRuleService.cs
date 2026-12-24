using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

public class DeletionRuleService : IDeletionRuleService
{
    private readonly IUserMappingService _mappingService;
    private readonly ILogger<DeletionRuleService> _logger;
    private readonly DeletionRuleOptions _options;

    public DeletionRuleService(
        IUserMappingService mappingService,
        ILogger<DeletionRuleService> logger,
        DeletionRuleOptions? options = null)
    {
        _mappingService = mappingService;
        _logger = logger;
        _options = options ?? new DeletionRuleOptions();
    }

    public async Task PopulateDeletionPrioritiesAsync(List<MatchedMediaEntry> entries, CancellationToken ct = default)
    {
        _logger.LogInformation("Calculating deletion priorities for {Count} entries...", entries.Count);

        var now = DateTime.UtcNow;
        var userMappings = await _mappingService.GetMappingsAsync();
        var mappingDict = userMappings
            .Where(m => !string.IsNullOrWhiteSpace(m.SeerUsername))
            .GroupBy(m => m.SeerUsername, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().TautulliUsername, StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();

            entry.DeletionLevel = DeletionPriority.None;
            entry.DeletionScore = 0;
            entry.DeletionRule = string.Empty;
            entry.DeletionReasons = new List<DeletionReason>();

            // Stage 0 — No files on disk
            if (entry.TotalSize <= 0)
            {
                entry.DeletionLevel = DeletionPriority.None;
                entry.DeletionRule = "No files on disk (0 B)";
                continue;
            }

            var historySource = entry.TautulliHistory.Count > 0
                ? entry.TautulliHistory
                : (entry.IsSeasonGroup || entry.IsTorrentGroup) && entry.GroupedEntries.Count > 0
                    ? entry.GroupedEntries.SelectMany(e => e.TautulliHistory).ToList()
                    : entry.TautulliHistory;

            var validWatches = historySource.Where(IsValidWatch).ToList();
            var lastValidWatch = validWatches.OrderByDescending(h => h.WatchedAt).FirstOrDefault();

            // Stage 1 — Hard Protections
            if (_options.ProtectActiveSeeding && entry.IsSeeding)
            {
                entry.DeletionRule = "Protected: actively seeding";
                continue;
            }

            if (_options.ProtectMonitored && entry.IsMonitored)
            {
                entry.DeletionRule = "Protected: monitored in Radarr/Sonarr";
                continue;
            }

            if (entry.AddedDate.HasValue && entry.AddedDate.Value >= now.AddDays(-_options.AddedGraceDays))
            {
                entry.DeletionRule = $"Protected: added within {_options.AddedGraceDays} days";
                continue;
            }

            if (entry.SeerRequest != null && entry.SeerRequest.CreatedAt >= now.AddDays(-_options.RequestGraceDays))
            {
                entry.DeletionRule = $"Protected: requested within {_options.RequestGraceDays} days";
                continue;
            }

            if (lastValidWatch != null && lastValidWatch.WatchedAt >= now.AddDays(-_options.RecentWatchProtectionDays))
            {
                entry.DeletionRule = $"Protected: watched within {_options.RecentWatchProtectionDays} days";
                continue;
            }

            // Stage 2 — Additive Signals
            var reasons = new List<DeletionReason>();

            // True Orphans ONLY (never flag normal PlexAndRadarr / PlexAndSonarr as orphans)
            switch (entry.Status)
            {
                case MatchStatus.QbitOnly:
                    reasons.Add(new DeletionReason("ORPHAN_QBIT", "Orphaned torrent (not in Plex or Arr)", 45));
                    break;
                case MatchStatus.PlexOnly:
                    reasons.Add(new DeletionReason("ORPHAN_PLEX", "Plex-only media (unmanaged by Arr)", 30));
                    break;
                case MatchStatus.RadarrAndQbit:
                case MatchStatus.SonarrAndQbit:
                    reasons.Add(new DeletionReason("ORPHAN_ARR_QBIT", "Not in Plex (Arr + inactive torrent only)", 25));
                    break;
            }

            // Watch / Inactivity
            if (lastValidWatch == null)
            {
                if (entry.SeerRequest != null && entry.SeerRequest.CreatedAt < now.AddDays(-_options.RequestGraceDays))
                {
                    reasons.Add(new DeletionReason(
                        "UNWATCHED_OLD_REQUEST",
                        $"Requested > {_options.RequestGraceDays} days ago and never watched",
                        45));
                }
                else if (entry.AddedDate.HasValue && entry.AddedDate.Value < now.AddDays(-_options.UnwatchedVeryStaleDays))
                {
                    reasons.Add(new DeletionReason(
                        "UNWATCHED_VERY_STALE",
                        $"Never watched (added > {_options.UnwatchedVeryStaleDays} days ago)",
                        40));
                }
                else if (!entry.AddedDate.HasValue || entry.AddedDate.Value < now.AddDays(-_options.UnwatchedStaleDays))
                {
                    reasons.Add(new DeletionReason("UNWATCHED_STALE", "Never watched", 25));
                }
            }
            else
            {
                if (lastValidWatch.WatchedAt < now.AddDays(-_options.InactivityImportantDays))
                {
                    reasons.Add(new DeletionReason(
                        "INACTIVE_IMPORTANT",
                        $"Last watched > {_options.InactivityImportantDays} days ago",
                        50));
                }
                else if (lastValidWatch.WatchedAt < now.AddDays(-_options.InactivityNormalDays))
                {
                    reasons.Add(new DeletionReason(
                        "INACTIVE_NORMAL",
                        $"Last watched > {_options.InactivityNormalDays} days ago",
                        30));
                }
            }

            // Requester-Aware
            if (entry.SeerRequest != null)
            {
                var requesterUser = ResolveRequesterTautulliUsername(entry.SeerRequest, mappingDict);
                if (!string.IsNullOrWhiteSpace(requesterUser) &&
                    validWatches.Any(h => string.Equals(h.User, requesterUser, StringComparison.OrdinalIgnoreCase)))
                {
                    reasons.Add(new DeletionReason(
                        "REQUESTER_WATCHED",
                        $"Requester ({entry.SeerRequest.RequestedByUsername}) already watched",
                        20));
                }
            }

            // Season Completion
            if (entry.IsSeasonGroup && entry.EpisodeCount > 0 && entry.GroupedEntries.Count > 0)
            {
                var seasonCompleted = entry.GroupedEntries
                    .SelectMany(e => e.TautulliHistory)
                    .Where(IsValidWatch)
                    .Where(h => !string.IsNullOrWhiteSpace(h.User) && !string.IsNullOrWhiteSpace(h.PlexKey))
                    .GroupBy(h => h.User, StringComparer.OrdinalIgnoreCase)
                    .Any(g => g.Select(h => h.PlexKey).Distinct(StringComparer.OrdinalIgnoreCase).Count() >= entry.EpisodeCount);

                if (seasonCompleted)
                {
                    reasons.Add(new DeletionReason("SEASON_COMPLETED", "Season completed by at least one user", 20));
                }
            }

            // Unmonitored
            if ((entry.RadarrMovie != null || entry.SonarrSeries != null || entry.SonarrEpisode != null) && !entry.IsMonitored)
            {
                reasons.Add(new DeletionReason("UNMONITORED", "Unmonitored in Arr", 15));
            }

            // Stage 3 — Normalized Size Adjustment
            var preSizeScore = reasons.Sum(r => r.ScoreDelta);
            var finalScore = preSizeScore;

            if (preSizeScore > 0)
            {
                var totalGb = entry.TotalSize / (1024.0 * 1024.0 * 1024.0);
                var perItemGb = (entry.IsSeasonGroup && entry.EpisodeCount > 0)
                    ? totalGb / entry.EpisodeCount
                    : totalGb;

                if (totalGb >= 50.0 || perItemGb >= 25.0)
                {
                    reasons.Add(new DeletionReason("SIZE_HUGE", $"Huge ({FormattingHelper.FormatSize(entry.TotalSize)})", 20));
                    finalScore += 20;
                }
                else if (totalGb >= 25.0 || perItemGb >= 12.0)
                {
                    reasons.Add(new DeletionReason("SIZE_LARGE", $"Large ({FormattingHelper.FormatSize(entry.TotalSize)})", 10));
                    finalScore += 10;
                }
                else if (totalGb < 2.0)
                {
                    reasons.Add(new DeletionReason("SIZE_SMALL", $"Small ({FormattingHelper.FormatSize(entry.TotalSize)})", -5));
                    finalScore = Math.Max(1, finalScore - 5);
                }
            }

            // Map score to DeletionPriority
            entry.DeletionLevel = finalScore switch
            {
                <= 0 => DeletionPriority.None,
                <= 29 => DeletionPriority.Low,
                <= 54 => DeletionPriority.Normal,
                <= 79 => DeletionPriority.Important,
                _ => DeletionPriority.Critical
            };

            entry.DeletionScore = finalScore;
            entry.DeletionReasons = reasons;

            if (finalScore > 0)
            {
                entry.DeletionRule = string.Join(" | ", reasons.Select(r => $"{r.Description} ({(r.ScoreDelta >= 0 ? "+" : "")}{r.ScoreDelta})"))
                    + $" [Score: {finalScore}]";
            }
        }

        var summary = entries.GroupBy(e => e.DeletionLevel)
            .Select(g => new { Level = g.Key, Count = g.Count() })
            .OrderBy(s => s.Level);

        foreach (var s in summary)
        {
            _logger.LogInformation("Flagged {Count} items for deletion priority: {Level}", s.Count, s.Level);
        }
    }

    private bool IsValidWatch(TautulliHistoryRecord h) =>
        h.PercentComplete >= _options.MinWatchPercentComplete || (h.PercentComplete == 0 && h.Duration == 0);

    private static string? ResolveRequesterTautulliUsername(SeerRequestRecord request, Dictionary<string, string> mappingDict)
    {
        if (!string.IsNullOrWhiteSpace(request.RequestedByUsername) &&
            mappingDict.TryGetValue(request.RequestedByUsername, out var mapped) &&
            !string.IsNullOrWhiteSpace(mapped))
        {
            return mapped;
        }

        if (!string.IsNullOrWhiteSpace(request.PlexUsername))
        {
            return request.PlexUsername;
        }

        return string.IsNullOrWhiteSpace(request.RequestedByUsername) ? null : request.RequestedByUsername;
    }
}
