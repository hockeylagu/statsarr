using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

public class DeletionRuleService : IDeletionRuleService
{
    private readonly IUserMappingService _mappingService;
    private readonly ILogger<DeletionRuleService> _logger;
    private readonly DeletionRuleOptions _options;
    private readonly IRetentionPolicyService? _retentionPolicyService;
    private readonly IAppConfigService? _appConfigService;

    private static readonly (double Days, double Score)[] UnwatchedCurve =
    {
        (0, 0), (90, 10), (180, 25), (365, 40), (730, 55), (1095, 60)
    };

    private static readonly (double Days, double Score)[] CompletedCurve =
    {
        (0, 0), (90, 5), (180, 15), (365, 30), (730, 45), (1095, 55)
    };

    public DeletionRuleService(
        IUserMappingService mappingService,
        ILogger<DeletionRuleService> logger,
        DeletionRuleOptions? options = null,
        IRetentionPolicyService? retentionPolicyService = null,
        IAppConfigService? appConfigService = null)
    {
        _mappingService = mappingService;
        _logger = logger;
        _options = options ?? new DeletionRuleOptions();
        _retentionPolicyService = retentionPolicyService;
        _appConfigService = appConfigService;
    }

    public async Task PopulateDeletionPrioritiesAsync(List<MatchedMediaEntry> entries, CancellationToken ct = default)
    {
        _logger.LogInformation("Calculating deletion priorities for {Count} entries...", entries.Count);

        var now = DateTime.UtcNow;
        var todayLocal = DateOnly.FromDateTime(DateTime.Now);

        var userMappings = await _mappingService.GetMappingsAsync();
        var mappingDict = userMappings
            .Where(m => !string.IsNullOrWhiteSpace(m.SeerUsername))
            .GroupBy(m => m.SeerUsername, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().TautulliUsername, StringComparer.OrdinalIgnoreCase);

        // Load manual retention policies
        var policyDict = new Dictionary<string, RetentionPolicyRecord>(StringComparer.OrdinalIgnoreCase);
        if (_retentionPolicyService != null)
        {
            var policies = await _retentionPolicyService.GetPoliciesAsync(ct);
            foreach (var p in policies)
            {
                policyDict[p.StableKey] = p;
            }
        }

        // Check Tautulli sync freshness gate
        bool tautulliStale = false;
        string tautulliStaleDetail = string.Empty;
        if (_options.EnableSyncFreshnessGate && _appConfigService != null)
        {
            var config = await _appConfigService.GetConfigAsync();
            if (!string.IsNullOrWhiteSpace(config.TautulliUrl))
            {
                if (!config.TautulliLastSync.HasValue)
                {
                    tautulliStale = true;
                    tautulliStaleDetail = "Tautulli has never synced";
                }
                else if ((now - config.TautulliLastSync.Value).TotalDays > _options.StaleSyncThresholdDays)
                {
                    tautulliStale = true;
                    tautulliStaleDetail = $"Tautulli last synced {config.TautulliLastSync.Value:yyyy-MM-dd} (>{_options.StaleSyncThresholdDays}d ago)";
                }
            }
        }

        // Pass 1: Resolve retention policies & collect torrent hashes belonging to protected entries (shared-pack safety)
        var protectedTorrentHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            entry.RetentionPolicy = RetentionPolicyType.Standard;
            entry.RetentionKeepUntil = null;
            entry.RetentionSource = string.Empty;
            entry.IsSuggestedFavorite = false;
            entry.IsDeletionPausedDueToStaleSync = false;

            if (_retentionPolicyService != null && policyDict.Count > 0)
            {
                var key = _retentionPolicyService.ResolveStableKey(entry);
                if (policyDict.TryGetValue(key, out var rec))
                {
                    entry.RetentionPolicy = rec.Policy;
                    entry.RetentionKeepUntil = rec.KeepUntilDate;
                    entry.RetentionSource = $"Manual ({rec.MediaType})";

                    bool isProtectedPolicy = rec.Policy is RetentionPolicyType.KeepForever or RetentionPolicyType.HighReplayValue
                        || (rec.Policy == RetentionPolicyType.KeepUntilDate && rec.KeepUntilDate.HasValue && todayLocal <= rec.KeepUntilDate.Value);

                    if (isProtectedPolicy)
                    {
                        CollectTorrentHashes(entry, protectedTorrentHashes);
                    }
                }
            }
        }

        // Pass 2: Evaluate every entry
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
                entry.DeletionRule = "No files on disk (0 B)";
                continue;
            }

            // Stage 1A — Explicit Retention Policy Protections
            if (entry.RetentionPolicy == RetentionPolicyType.KeepForever)
            {
                entry.DeletionRule = "Protected: Keep forever";
                continue;
            }

            if (entry.RetentionPolicy == RetentionPolicyType.HighReplayValue)
            {
                entry.DeletionRule = "Protected: High replay value (manual review only)";
                continue;
            }

            if (entry.RetentionPolicy == RetentionPolicyType.KeepUntilDate &&
                entry.RetentionKeepUntil.HasValue &&
                todayLocal <= entry.RetentionKeepUntil.Value)
            {
                entry.DeletionRule = $"Protected: Keep until {entry.RetentionKeepUntil.Value:yyyy-MM-dd}";
                continue;
            }

            // Shared torrent/pack protection
            if (SharesProtectedTorrent(entry, protectedTorrentHashes))
            {
                entry.DeletionRule = "Protected: Shares torrent pack with a protected title";
                continue;
            }

            // Stage 1B — Active seeding / transfer protection
            if (_options.ProtectActiveSeeding && entry.IsSeeding)
            {
                entry.DeletionRule = "Protected: Actively seeding";
                continue;
            }

            if (_options.ProtectMonitored && entry.IsMonitored)
            {
                entry.DeletionRule = "Protected: Monitored in Arr";
                continue;
            }

            // Gather watch history
            var historySource = entry.TautulliHistory.Count > 0
                ? entry.TautulliHistory
                : (entry.IsSeasonGroup || entry.IsTorrentGroup) && entry.GroupedEntries.Count > 0
                    ? entry.GroupedEntries.SelectMany(e => e.TautulliHistory).ToList()
                    : entry.TautulliHistory;

            var completedWatches = historySource.Where(IsCompletedWatch).ToList();
            var inProgressWatches = historySource.Where(IsInProgressWatch).ToList();

            // Check repeat / seasonal favorite signals (even if later protected, so owner sees Suggested Favorites!)
            var replayStats = AnalyzeReplayValue(completedWatches);
            if (replayStats.IsSeasonalFavorite || replayStats.MultipleViewersRepeated)
            {
                entry.IsSuggestedFavorite = true;
            }

            // Sync freshness gate for Plex-backed items
            bool hasPlexIdentity = entry.PlexMovie != null || entry.PlexEpisode != null ||
                                   (entry.IsSeasonGroup && entry.GroupedEntries.Any(c => c.PlexEpisode != null));
            if (tautulliStale && hasPlexIdentity)
            {
                entry.IsDeletionPausedDueToStaleSync = true;
                entry.DeletionRule = $"Paused: {tautulliStaleDetail}";
                continue;
            }

            // Stage 1C — Recency & Active-Viewing Safeguards
            if (entry.AddedDate.HasValue &&
                entry.AddedDate.Value > DateTime.MinValue &&
                entry.AddedDate.Value > now.AddDays(-_options.AddedGraceDays))
            {
                entry.DeletionRule = $"Protected: Added within {_options.AddedGraceDays} days";
                continue;
            }

            if (entry.SeerRequest != null &&
                entry.SeerRequest.CreatedAt > DateTime.MinValue &&
                entry.SeerRequest.CreatedAt > now.AddDays(-_options.RequestGraceDays))
            {
                entry.DeletionRule = $"Protected: Requested within {_options.RequestGraceDays} days";
                continue;
            }

            if (completedWatches.Count > 0)
            {
                var latestCompleted = completedWatches.Max(h => h.WatchedAt);
                if (latestCompleted > now.AddDays(-_options.RecentWatchProtectionDays))
                {
                    entry.DeletionRule = $"Protected: Watched within {_options.RecentWatchProtectionDays} days";
                    continue;
                }
            }

            if (inProgressWatches.Count > 0)
            {
                var latestPartial = inProgressWatches.Max(h => h.WatchedAt);
                if (latestPartial > now.AddDays(-_options.InProgressProtectionDays))
                {
                    entry.DeletionRule = $"Protected: Playback in progress within {_options.InProgressProtectionDays} days";
                    continue;
                }
            }

            // Active season progression safeguard: protect a season if any viewer is partway through it recently
            if (entry.IsSeasonGroup && entry.GroupedEntries.Count > 1 && IsAnyViewerProgressingThroughSeason(entry, now))
            {
                entry.DeletionRule = $"Protected: Viewer actively progressing through season";
                continue;
            }

            // Stage 2 — Additive Scoring
            var reasons = new List<DeletionReason>();
            double rawScore = 0;

            // 2A. Structural orphans (reviewed separately from Plex inactivity)
            if (entry.Status == MatchStatus.QbitOnly)
            {
                reasons.Add(new DeletionReason("ORPHAN_QBIT", "Unmatched qBittorrent download (not in Plex/Arr)", 45));
                rawScore += 45;
            }
            else if (entry.Status == MatchStatus.RadarrAndQbit || entry.Status == MatchStatus.SonarrAndQbit)
            {
                reasons.Add(new DeletionReason("ORPHAN_ARR_QBIT", "Download missing from Plex library", 25));
                rawScore += 25;
            }

            // 2B. Smooth age / inactivity curve (ONLY when Plex identity is present!)
            if (hasPlexIdentity)
            {
                if (completedWatches.Count == 0)
                {
                    if (entry.AddedDate.HasValue && entry.AddedDate.Value > DateTime.MinValue)
                    {
                        double daysUnwatched = Math.Max(0, (now - entry.AddedDate.Value).TotalDays);
                        int agePoints = (int)Math.Round(InterpolateCurve(daysUnwatched, UnwatchedCurve));
                        if (agePoints > 0)
                        {
                            reasons.Add(new DeletionReason("AGE_UNWATCHED", $"Unwatched for {(int)daysUnwatched} days", agePoints));
                            rawScore += agePoints;
                        }
                    }
                }
                else
                {
                    var lastWatched = completedWatches.Max(h => h.WatchedAt);
                    double daysSinceWatch = Math.Max(0, (now - lastWatched).TotalDays);
                    int agePoints = (int)Math.Round(InterpolateCurve(daysSinceWatch, CompletedCurve));
                    if (agePoints > 0)
                    {
                        reasons.Add(new DeletionReason("AGE_INACTIVE", $"Last completed {(int)daysSinceWatch} days ago", agePoints));
                        rawScore += agePoints;
                    }
                }
            }

            // 2C. Viewer breadth & replay value deductions (combined cap = -40)
            if (completedWatches.Count > 0)
            {
                int uniqueViewers = completedWatches
                    .Where(h => !string.IsNullOrWhiteSpace(h.User))
                    .Select(h => h.User)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();

                int viewerCredit = uniqueViewers switch
                {
                    >= 10 => 30,
                    >= 5 => 20,
                    >= 3 => 12,
                    2 => 5,
                    _ => 0
                };

                int replayCredit = 0;
                string replayLabel = string.Empty;
                if (replayStats.MultipleViewersRepeated)
                {
                    replayCredit = 40;
                    replayLabel = "Rewatched by multiple viewers";
                }
                else if (replayStats.TotalRepeatCount >= 2)
                {
                    replayCredit = 30;
                    replayLabel = $"Rewatched {replayStats.TotalRepeatCount} times";
                }
                else if (replayStats.TotalRepeatCount == 1)
                {
                    replayCredit = 15;
                    replayLabel = "Rewatched once";
                }

                int totalPopularityCredit = Math.Min(40, viewerCredit + replayCredit);
                if (totalPopularityCredit > 0)
                {
                    if (viewerCredit > 0 && replayCredit > 0)
                    {
                        reasons.Add(new DeletionReason("VIEWERS_AND_REPLAY", $"{uniqueViewers} viewers & {replayLabel.ToLowerInvariant()} (capped)", -totalPopularityCredit));
                    }
                    else if (replayCredit > 0)
                    {
                        reasons.Add(new DeletionReason("REPLAY_VALUE", replayLabel, -totalPopularityCredit));
                    }
                    else
                    {
                        reasons.Add(new DeletionReason("VIEWER_BREADTH", $"Watched by {uniqueViewers} unique viewers", -totalPopularityCredit));
                    }
                    rawScore -= totalPopularityCredit;
                }
            }

            // 2D. Monitoring adjustment (+10 unmonitored, -10 monitored)
            bool hasArr = entry.RadarrMovie != null || entry.SonarrSeries != null || entry.SonarrEpisode != null;
            if (hasArr)
            {
                if (entry.IsMonitored)
                {
                    reasons.Add(new DeletionReason("MONITORED", "Monitored in Arr", -10));
                    rawScore -= 10;
                }
                else
                {
                    reasons.Add(new DeletionReason("UNMONITORED", "Unmonitored in Arr", 10));
                    rawScore += 10;
                }
            }

            // 2E. Request adjustment (apply at most one)
            if (entry.SeerRequest != null)
            {
                bool requesterCompleted = HasRequesterCompleted(entry.SeerRequest, completedWatches, mappingDict);
                if (requesterCompleted)
                {
                    reasons.Add(new DeletionReason("REQUESTER_COMPLETED", $"Requester ({entry.SeerRequest.RequestedByUsername}) completed", 5));
                    rawScore += 5;
                }
                else if (completedWatches.Count == 0 &&
                         entry.SeerRequest.CreatedAt > DateTime.MinValue &&
                         entry.SeerRequest.CreatedAt < now.AddDays(-_options.RequestGraceDays))
                {
                    reasons.Add(new DeletionReason("REQUEST_UNWATCHED", $"Requested by {entry.SeerRequest.RequestedByUsername} and unwatched", 10));
                    rawScore += 10;
                }
            }

            // 2F. Season completion / incomplete season adjustment (apply at most one)
            if (entry.IsSeasonGroup && entry.GroupedEntries.Count > 1)
            {
                if (HaveAllViewersFinishedSeason(entry))
                {
                    reasons.Add(new DeletionReason("SEASON_FINISHED", "All viewers finished season", 10));
                    rawScore += 10;
                }
            }
            else if (entry.IncompleteSeason)
            {
                reasons.Add(new DeletionReason("SEASON_INCOMPLETE", "Part of incomplete season", -10));
                rawScore -= 10;
            }

            // 2G. Disposable policy bonus (+10 after completion)
            if (entry.RetentionPolicy == RetentionPolicyType.Disposable && completedWatches.Count > 0)
            {
                reasons.Add(new DeletionReason("DISPOSABLE", "Marked Disposable & completed", 10));
                rawScore += 10;
            }

            // 2H. Verified recoverable space bonus (only when score > 0 and space is verified recoverable)
            if (rawScore > 0 && entry.HasVerifiedSavings)
            {
                double sizeGiB = entry.TotalSize / (1024.0 * 1024.0 * 1024.0);
                if (sizeGiB >= 25.0)
                {
                    reasons.Add(new DeletionReason("SIZE_LARGE", $"Verified recoverable space ≥ 25 GiB ({FormattingHelper.FormatSize(entry.TotalSize)})", 10));
                    rawScore += 10;
                }
                else if (sizeGiB >= 12.0)
                {
                    reasons.Add(new DeletionReason("SIZE_MEDIUM", $"Verified recoverable space ≥ 12 GiB ({FormattingHelper.FormatSize(entry.TotalSize)})", 5));
                    rawScore += 5;
                }
            }

            // Stage 3 — Round once, clamp 0..100, and map to DeletionPriority
            int finalScore = Math.Clamp((int)Math.Round(rawScore), 0, 100);
            entry.DeletionScore = finalScore;
            entry.DeletionReasons = reasons;
            entry.DeletionLevel = finalScore switch
            {
                < 20 => DeletionPriority.None,
                < 40 => DeletionPriority.Low,
                < 60 => DeletionPriority.Normal,
                < 80 => DeletionPriority.Important,
                _ => DeletionPriority.Critical
            };

            if (reasons.Count > 0)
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

    private bool IsCompletedWatch(TautulliHistoryRecord h)
    {
        return h.PercentComplete >= _options.MinWatchPercentComplete ||
               (h.PercentComplete == 0 && h.Duration == 0);
    }

    private bool IsInProgressWatch(TautulliHistoryRecord h)
    {
        return h.PercentComplete >= _options.InProgressMinPercent &&
               h.PercentComplete < _options.MinWatchPercentComplete;
    }

    private (int TotalRepeatCount, bool MultipleViewersRepeated, bool IsSeasonalFavorite) AnalyzeReplayValue(List<TautulliHistoryRecord> completedWatches)
    {
        if (completedWatches.Count < 2)
            return (0, false, false);

        int totalRepeats = 0;
        var repeatingUsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var minGap = TimeSpan.FromHours(_options.MinRepeatGapHours);

        // Group by (User, PlexKey) so watching 10 different episodes does NOT count as replaying!
        var byUserAndItem = completedWatches
            .Where(h => !string.IsNullOrWhiteSpace(h.User) && !string.IsNullOrWhiteSpace(h.PlexKey))
            .GroupBy(h => (User: h.User.ToLowerInvariant(), Key: h.PlexKey));

        foreach (var group in byUserAndItem)
        {
            var ordered = group.OrderBy(h => h.WatchedAt).ToList();
            DateTime lastCounted = ordered[0].WatchedAt;
            for (int i = 1; i < ordered.Count; i++)
            {
                if (ordered[i].WatchedAt - lastCounted >= minGap)
                {
                    totalRepeats++;
                    repeatingUsers.Add(group.Key.User);
                    lastCounted = ordered[i].WatchedAt;
                }
            }
        }

        // Seasonal viewing: completed in the same calendar month across >= 2 distinct years
        bool isSeasonal = completedWatches
            .Where(h => h.WatchedAt > DateTime.MinValue)
            .GroupBy(h => h.WatchedAt.Month)
            .Any(g => g.Select(h => h.WatchedAt.Year).Distinct().Count() >= 2);

        return (totalRepeats, repeatingUsers.Count >= 2, isSeasonal);
    }

    private bool IsAnyViewerProgressingThroughSeason(MatchedMediaEntry seasonEntry, DateTime now)
    {
        int totalEpisodes = seasonEntry.GroupedEntries.Count;
        if (totalEpisodes <= 1) return false;

        var cutoff = now.AddDays(-_options.ActiveSeasonProgressionDays);
        var episodesByUser = new Dictionary<string, (HashSet<int> CompletedIndices, DateTime LatestWatch)>(StringComparer.OrdinalIgnoreCase);

        for (int idx = 0; idx < totalEpisodes; idx++)
        {
            var ep = seasonEntry.GroupedEntries[idx];
            foreach (var h in ep.TautulliHistory)
            {
                if (string.IsNullOrWhiteSpace(h.User)) continue;
                if (!IsCompletedWatch(h) && !IsInProgressWatch(h)) continue;

                if (!episodesByUser.TryGetValue(h.User, out var state))
                {
                    state = (new HashSet<int>(), h.WatchedAt);
                }

                if (IsCompletedWatch(h))
                {
                    state.CompletedIndices.Add(idx);
                }
                if (h.WatchedAt > state.LatestWatch)
                {
                    state.LatestWatch = h.WatchedAt;
                }
                episodesByUser[h.User] = state;
            }
        }

        return episodesByUser.Values.Any(s =>
            s.LatestWatch > cutoff &&
            s.CompletedIndices.Count < totalEpisodes);
    }

    private bool HaveAllViewersFinishedSeason(MatchedMediaEntry seasonEntry)
    {
        int totalEpisodes = seasonEntry.GroupedEntries.Count;
        if (totalEpisodes <= 1) return false;

        var episodesByUser = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        for (int idx = 0; idx < totalEpisodes; idx++)
        {
            var ep = seasonEntry.GroupedEntries[idx];
            foreach (var h in ep.TautulliHistory.Where(IsCompletedWatch))
            {
                if (string.IsNullOrWhiteSpace(h.User)) continue;
                if (!episodesByUser.TryGetValue(h.User, out var set))
                {
                    set = new HashSet<int>();
                    episodesByUser[h.User] = set;
                }
                set.Add(idx);
            }
        }

        return episodesByUser.Count > 0 &&
               episodesByUser.Values.All(set => set.Count >= totalEpisodes);
    }

    private static bool HasRequesterCompleted(
        SeerRequestRecord request,
        List<TautulliHistoryRecord> completedWatches,
        Dictionary<string, string> mappingDict)
    {
        if (completedWatches.Count == 0) return false;

        string? mappedUser = null;
        if (!string.IsNullOrWhiteSpace(request.RequestedByUsername))
        {
            mappingDict.TryGetValue(request.RequestedByUsername, out mappedUser);
        }

        var candidateUsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(mappedUser)) candidateUsers.Add(mappedUser);
        if (!string.IsNullOrWhiteSpace(request.PlexUsername)) candidateUsers.Add(request.PlexUsername);
        if (!string.IsNullOrWhiteSpace(request.RequestedByUsername)) candidateUsers.Add(request.RequestedByUsername);

        return completedWatches.Any(h => !string.IsNullOrWhiteSpace(h.User) && candidateUsers.Contains(h.User));
    }

    internal static double InterpolateCurve(double days, (double Days, double Score)[] curve)
    {
        if (days <= curve[0].Days) return curve[0].Score;
        if (days >= curve[^1].Days) return curve[^1].Score;

        for (int i = 0; i < curve.Length - 1; i++)
        {
            var (d0, s0) = curve[i];
            var (d1, s1) = curve[i + 1];
            if (days >= d0 && days <= d1)
            {
                double t = (days - d0) / (d1 - d0);
                return s0 + t * (s1 - s0);
            }
        }

        return curve[^1].Score;
    }

    private static void CollectTorrentHashes(MatchedMediaEntry entry, HashSet<string> hashes)
    {
        if (!string.IsNullOrWhiteSpace(entry.Torrent?.Hash))
            hashes.Add(entry.Torrent.Hash);
        foreach (var t in entry.LinkedTorrents)
        {
            if (!string.IsNullOrWhiteSpace(t.Hash))
                hashes.Add(t.Hash);
        }
        foreach (var child in entry.GroupedEntries)
        {
            CollectTorrentHashes(child, hashes);
        }
    }

    private static bool SharesProtectedTorrent(MatchedMediaEntry entry, HashSet<string> protectedHashes)
    {
        if (protectedHashes.Count == 0) return false;
        if (!string.IsNullOrWhiteSpace(entry.Torrent?.Hash) && protectedHashes.Contains(entry.Torrent.Hash))
            return true;
        if (entry.LinkedTorrents.Any(t => !string.IsNullOrWhiteSpace(t.Hash) && protectedHashes.Contains(t.Hash)))
            return true;
        return entry.GroupedEntries.Any(c => SharesProtectedTorrent(c, protectedHashes));
    }
}
