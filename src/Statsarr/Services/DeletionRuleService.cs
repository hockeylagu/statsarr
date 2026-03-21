using Statsarr.Models;
using Statsarr.Data;

namespace Statsarr.Services;

public class DeletionRuleService : IDeletionRuleService
{
    private readonly IUserMappingService _mappingService;
    private readonly ILogger<DeletionRuleService> _logger;

    public DeletionRuleService(IUserMappingService mappingService, ILogger<DeletionRuleService> logger)
    {
        _mappingService = mappingService;
        _logger = logger;
    }

    public async Task PopulateDeletionPrioritiesAsync(List<MatchedMediaEntry> entries, CancellationToken ct = default)
    {
        _logger.LogInformation("Calculating deletion priorities for {Count} entries...", entries.Count);

        var userMappings = await _mappingService.GetMappingsAsync();
        var mappingDict = userMappings.ToDictionary(m => m.SeerUsername, m => m.TautulliUsername);

        foreach (var entry in entries)
        {
            if (entry.IsSeeding) continue;

            // Rule: Requester-Aware (180 days grace)
            if (entry.SeerRequest != null)
            {
                var requesterTautulliUser = mappingDict.GetValueOrDefault(entry.SeerRequest.RequestedByUsername);
                var hasRequesterWatched = false;

                if (requesterTautulliUser != null)
                {
                    hasRequesterWatched = entry.TautulliHistory.Any(h => h.User == requesterTautulliUser);
                }
                else
                {
                    // Fallback to same username
                    hasRequesterWatched = entry.TautulliHistory.Any(h => h.User == entry.SeerRequest.RequestedByUsername);
                }

                if (hasRequesterWatched && entry.SeerRequest.CreatedAt < DateTime.UtcNow.AddDays(-180))
                {
                    entry.DeletionLevel = DeletionPriority.Normal;
                    entry.DeletionRule = $"Requested by {entry.SeerRequest.RequestedByUsername} > 180 days ago and watched";
                    continue;
                }
                
                // Exemption: If it's a request and within grace period (90 days), don't flag for deletion yet
                if (entry.SeerRequest.CreatedAt >= DateTime.UtcNow.AddDays(-90))
                {
                    entry.DeletionLevel = DeletionPriority.None;
                    entry.DeletionRule = "Requested recently (within 90 days grace)";
                    continue;
                }
            }

            // Rule: Series Completion (Multi-User Aware)
            if (entry.SonarrSeries != null && entry.IsSeasonGroup)
            {
                // For season/series groups, check if any user has watched all episodes in history
                var totalEpisodes = entry.EpisodeCount;
                if (totalEpisodes > 0)
                {
                    var userWatchCounts = entry.GroupedEntries
                        .SelectMany(e => e.TautulliHistory)
                        .GroupBy(h => h.User)
                        .Select(g => new { User = g.Key, Count = g.Select(h => h.PlexKey).Distinct().Count() })
                        .Where(u => u.Count >= totalEpisodes)
                        .ToList();

                    if (userWatchCounts.Any())
                    {
                        entry.DeletionLevel = DeletionPriority.Low;
                        entry.DeletionRule = "Season/Series completed by at least one user";
                        continue;
                    }
                }
            }

            // Inactivity Rules (Swapped priority: 360 = Important, 180 = Normal)
            var lastView = entry.TautulliHistory.OrderByDescending(h => h.WatchedAt).FirstOrDefault();
            if (lastView != null)
            {
                if (lastView.WatchedAt < DateTime.UtcNow.AddDays(-360))
                {
                    entry.DeletionLevel = DeletionPriority.Important;
                    entry.DeletionRule = "Last watched more than 360 days ago";
                    continue;
                }
                if (lastView.WatchedAt < DateTime.UtcNow.AddDays(-180))
                {
                    entry.DeletionLevel = DeletionPriority.Normal;
                    entry.DeletionRule = "Last watched more than 180 days ago";
                    continue;
                }
            }

            // Level 1: Orphans (Plex-only, Arr-only) AND Not Seeding
            if (entry.TotalViews == 0 && !entry.IsSeeding)
            {
                if (entry.Status == MatchStatus.PlexOnly || entry.Status == MatchStatus.PlexAndRadarr || entry.Status == MatchStatus.PlexAndSonarr ||
                    entry.Status == MatchStatus.RadarrAndQbit || entry.Status == MatchStatus.SonarrAndQbit)
                {
                    entry.DeletionLevel = DeletionPriority.Critical;
                    entry.DeletionRule = "Orphaned media (Plex-only or Arr-only) and unwatched and not seeding";
                    continue;
                }
            }

            // Level 2 (Important): Old Request (> 90 days) AND Not Watched AND Not Seeding
            // (Keeping this as a fallback rule)
            if (entry.SeerRequest != null && entry.TotalViews == 0)
            {
                if (entry.SeerRequest.CreatedAt < DateTime.UtcNow.AddDays(-90))
                {
                    entry.DeletionLevel = DeletionPriority.Important;
                    entry.DeletionRule = "Requested more than 90 days ago and never watched";
                    continue;
                }
            }

            // Level 3 (Normal): Torrent-Only AND Not Seeding AND Not Watched AND Not Requested
            if (!entry.IsSeeding && entry.TotalViews == 0 && entry.SeerRequest == null)
            {
                if (entry.Status == MatchStatus.QbitOnly)
                {
                    entry.DeletionLevel = DeletionPriority.Normal;
                    entry.DeletionRule = "Unwatched, unrequested, and unmonitored";
                    continue;
                }
            }

            // Level 4 (Low): Plex-only matches AND Not Seeding
            if (!entry.IsSeeding)
            {
                if (entry.Status == MatchStatus.PlexAndRadarr || entry.Status == MatchStatus.PlexAndSonarr)
                {
                    entry.DeletionLevel = DeletionPriority.Low;
                    entry.DeletionRule = "Plex-only and unmonitored media (not seeding)";
                    continue;
                }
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
}
