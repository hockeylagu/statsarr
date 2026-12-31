using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

public class DeletionRuleService : IDeletionRuleService
{
    /// <summary>Titles that score less are not suggested.</summary>
    public const int LowestScore = 20;

    public const string SeedingRule = "Protected: Actively seeding";
    public const string WaitingForShow = "Waiting for the rest of the show";
    private const string KeptLabel = "Protected: Torrent marked";
    private const string ContinuingRule = "Protected: Show is still continuing";
    /// <summary>Raise this when the rules or the season grouping change, so stored suggestions are calculated again.</summary>
    public const int RulesVersion = 25;
    public const string UnmonitorRule = "Not watched: unmonitor the next season first";
    private readonly IUserMappingService _mappingService;
    private readonly ILogger<DeletionRuleService> _logger;
    private readonly DeletionRuleOptions _options;
    private readonly IRetentionPolicyService? _retentionPolicyService;
    private readonly IServiceHealthService? _health;
    private readonly AllocationVerifier? _verifier;
    private readonly IAppConfigService? _appConfigService;

    private static readonly (double Days, double Score)[] UnwatchedCurve =
    {
        (0, 0), (90, 10), (180, 25), (365, 40), (730, 55), (1095, 60)
    };

    /// <summary>Size only gives a push: whether anyone still wants the title counts for more.</summary>
    public static int SpacePoints(long bytes) => (bytes / (1024.0 * 1024 * 1024)) switch { >= 50 => 15, >= 25 => 10, >= 12 => 5, _ => 0 };

    private static readonly (double Days, double Score)[] CompletedCurve =
    {
        (0, 0), (90, 5), (180, 15), (365, 30), (730, 45), (1095, 55)
    };

    public DeletionRuleService(
        IUserMappingService mappingService,
        ILogger<DeletionRuleService> logger,
        DeletionRuleOptions? options = null,
        IRetentionPolicyService? retentionPolicyService = null,
        IAppConfigService? appConfigService = null,
        IServiceHealthService? health = null,
        AllocationVerifier? verifier = null)
    {
        _mappingService = mappingService;
        _logger = logger;
        _options = options ?? new DeletionRuleOptions();
        _retentionPolicyService = retentionPolicyService;
        _appConfigService = appConfigService;
        _health = health;
        _verifier = verifier;
    }

    private async Task<List<RetentionPolicyRecord>> LoadPoliciesAsync(List<MatchedMediaEntry> entries, CancellationToken ct)
    {
        await _retentionPolicyService!.RememberAliasesAsync(entries, ct);
        return await _retentionPolicyService.GetPoliciesAsync(ct);
    }

    private void ApplyChoices(List<MatchedMediaEntry> entries, IReadOnlyCollection<RetentionPolicyRecord> policies)
    {
        var todayLocal = DateOnly.FromDateTime(DateTime.Now);
        var policyDict = policies.SelectMany(p => RetentionPolicyService.PolicyKeys(p).Select(k => (Key: k, Policy: p)))
            .ToLookup(x => x.Key, x => x.Policy, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            entry.RetentionPolicy = RetentionPolicyType.Standard;
            entry.RetentionKeepUntil = null;
            entry.RetentionSource = string.Empty;
            var matches = RetentionPolicyService.Identities(entry).Concat(RetentionPolicyService.ItemKeys(entry)).SelectMany(k => policyDict[k]).Distinct();
            foreach (var rec in matches.OrderByDescending(p => p.KeepUntilDate))
            {
                if (rec.Policy == RetentionPolicyType.KeepUntilDate && rec.KeepUntilDate < todayLocal) continue;
                // Downloaded again after it was marked, so someone wants it.
                if (rec.Policy == RetentionPolicyType.Delete && entry.AddedDate > rec.UpdatedAt) continue;
                if (Strength(rec.Policy) <= Strength(entry.RetentionPolicy)) continue;
                entry.RetentionPolicy = rec.Policy;
                entry.RetentionKeepUntil = rec.KeepUntilDate;
                entry.RetentionSource = string.IsNullOrWhiteSpace(rec.Notes) ? $"Manual ({rec.MediaType})" : rec.Notes;
            }
            var series = entry.SonarrSeries ?? entry.SonarrEpisode?.Series;
            var source = entry.RadarrMovie is { } movie ? $"Radarr-{movie.RadarrInstanceId}" : $"Sonarr-{series?.SonarrInstanceId}";
            var tags = entry.RadarrMovie?.TagIds ?? series?.TagIds;
            foreach (var tag in (tags ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (_options.RetentionTags.TryGetValue($"{source}-{tag}", out var label)
                    && Enum.TryParse<RetentionPolicyType>(label, true, out var policy)
                    && policy != RetentionPolicyType.KeepUntilDate && Strength(policy) > Strength(entry.RetentionPolicy))
                {
                    entry.RetentionPolicy = policy;
                    entry.RetentionSource = $"{source} tag {tag}";
                }
            }
        }
    }

    public async Task<DateTime?> FindFactsAsync(List<MatchedMediaEntry> entries, CancellationToken ct = default)
    {
        var shows = GroupShows(entries);
        if (_verifier != null) await _verifier.VerifyAsync(entries, shows.Select(s => s.Show).ToList(), ct);
        var library = new LibraryTitles(entries);
        foreach (var entry in entries)
        {
            (entry.Frees, entry.ShowFrees) = (entry.VerifiedBytes, null);
            entry.IsInLibrary = entry.Status == MatchStatus.QbitOnly && library.Has(entry);
        }
        foreach (var (show, parts) in shows.Where(s => s.Parts.Count > 1))
            foreach (var part in parts) part.ShowFrees = show.VerifiedBytes;
        var plays = entries.SelectMany(e => e.TautulliHistory).Select(h => h.WatchedAt).Where(d => d > DateTime.MinValue);
        return plays.Any() ? plays.Min() : null;
    }

    public async Task ScoreAsync(List<MatchedMediaEntry> entries, DateTime? firstPlay, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var todayLocal = DateOnly.FromDateTime(DateTime.Now);

        var mappingsTask = _mappingService.GetMappingsAsync();
        var policiesTask = _retentionPolicyService != null
            ? LoadPoliciesAsync(entries, ct)
            : Task.FromResult(new List<RetentionPolicyRecord>());
        Task<ServiceHealthSummary?> healthTask = _health != null
            ? _health.GetHealthSummaryAsync(ct).ContinueWith<ServiceHealthSummary?>(t => t.Result, ct, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default)
            : Task.FromResult<ServiceHealthSummary?>(null);
        Task<AppConfig?> configTask = _options.EnableSyncFreshnessGate && _appConfigService != null
            ? _appConfigService.GetConfigAsync(ct).ContinueWith<AppConfig?>(t => t.Result, ct, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default)
            : Task.FromResult<AppConfig?>(null);
        var shows = GroupShows(entries);
        foreach (var entry in entries) entry.VerifiedBytes = entry.Frees;
        foreach (var (show, parts) in shows.Where(s => s.Parts.Count > 1)) show.VerifiedBytes = parts[0].ShowFrees;

        await Task.WhenAll(mappingsTask, policiesTask, healthTask, configTask);

        var userMappings = await mappingsTask;
        var mappingDict = userMappings
            .Where(m => !string.IsNullOrWhiteSpace(m.SeerUsername))
            .GroupBy(m => m.SeerUsername, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().TautulliUsername, StringComparer.OrdinalIgnoreCase);

        var policies = await policiesTask;
        var health = await healthTask;
        var failures = health?.Items.Where(i => i.State != SourceHealthState.Healthy).ToList() ?? [];
        // Files may have been linked or removed since an old scan, so it proves nothing about the space.
        var scanCurrent = failures.All(i => i.SettingsTab != "general");
        bool tautulliStale = false;
        if (await configTask is { } config)
        {
            tautulliStale = string.IsNullOrWhiteSpace(config.TautulliUrl) || string.IsNullOrWhiteSpace(config.TautulliApiKey)
                || !config.HistoryImported || config.TautulliLastError != null || !config.TautulliLastSync.HasValue
                || (now - config.TautulliLastSync.Value).TotalHours > _options.Hours("Tautulli");
        }
        var protectedTorrentHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ApplyChoices(entries, policies);
        foreach (var entry in entries)
        {
            entry.IsSuggestedFavorite = false;
            entry.IsDeletionPausedDueToStaleSync = false;
            if (entry.IsPolicyProtected || RetentionPolicyService.IsAmbiguous(entry))
                CollectTorrentHashes(entry, protectedTorrentHashes);
        }

        // Nothing is known about plays before the first recorded one, so unwatched days start there at the earliest.
        var historyStart = firstPlay ?? DateTime.MinValue;

        var showPlays = CollectShowPlays(entries);

        // Continuing shows that nobody watches and that get no more episodes, so nothing is left to wait for.
        var finishedWith = new HashSet<MatchedMediaEntry>();
        // The same shows while they still get more, which has to stop first.
        var stopFirst = new HashSet<MatchedMediaEntry>();
        // Plex can have the files of a movie as separate items, each with its own plays.
        foreach (var files in entries.Except(shows.SelectMany(s => s.Parts))
            .GroupBy(e => RetentionPolicyService.Keys(e).First() is var key && RetentionPolicyService.IsMovieKey(key) ? (object)key : e))
        {
            var dropped = WatchProgress.For(files).IsDropped(now, _options.DroppedAfterDays);
            foreach (var file in files) (file.ShouldUnmonitor, file.IsDropped) = (false, dropped);
        }
        var skipped = RetentionPolicyService.SkippedShows(policies);
        foreach (var (show, parts) in shows)
        {
            var progress = WatchProgress.For(parts);
            var dropped = progress.IsDropped(now, _options.DroppedAfterDays);
            var neverWatched = progress.State == WatchState.NotWatched && parts.Any(p => p.PlexEpisode != null)
                && parts.Max(p => p.AddedDate) < now.AddDays(-_options.RequestGraceDays);
            var unwatched = (dropped || neverWatched) && !tautulliStale;
            var series = parts.SelectMany(p => p.GroupedEntries.Append(p)).Select(p => p.SonarrSeries ?? p.SonarrEpisode?.Series)
                .OfType<SonarrSeriesRecord>().Distinct().ToList();
            var downloadsMore = series.Any(s => s.WillDownloadMore);
            // Keeping what is there says nothing about wanting more of it.
            var notFollowed = series.Any(s => s.WillDownloadMore && !s.OnlyAiring) && !tautulliStale && !series.Any(s => skipped.ContainsKey(RetentionPolicyService.SkipKey(s)))
                && SeasonInterest.For(parts, now) is { IsFinished: false } interest && !interest.IsWatchedNow(now);
            foreach (var part in parts)
            {
                part.IsDropped = dropped;
                part.ShouldUnmonitor = notFollowed;
                if (unwatched && notFollowed) stopFirst.Add(part);
                if (unwatched && !downloadsMore) finishedWith.Add(part);
            }
            show.IsDropped = dropped;
            if (unwatched && !downloadsMore) finishedWith.Add(show);
            if (unwatched && notFollowed) stopFirst.Add(show);
        }

        // Pass 2: Evaluate every title. Returns false when something protects it.
        // A title that still seeds also gets the reasons for its score, to see how much it is watched, but it is never suggested.
        bool Evaluate(MatchedMediaEntry entry)
        {
            var free = Judge(entry, out var kept);
            if (kept == null) return free;
            if (entry.IsDeletionPausedDueToStaleSync) entry.DeletionReasons = [];
            else if (!free) entry.DeletionReasons = [new DeletionReason("WANTED", entry.DeletionRule.Replace("Protected: ", ""), 0)];
            entry.IsDeletionPausedDueToStaleSync = false;
            entry.DeletionLevel = DeletionPriority.None;
            entry.DeletionScore = 0;
            entry.VerifiedBytes = null;
            entry.DeletionRule = kept;
            return false;
        }

        bool Judge(MatchedMediaEntry entry, out string? kept)
        {
            kept = null;
            ct.ThrowIfCancellationRequested();

            entry.DeletionLevel = DeletionPriority.None;
            entry.DeletionScore = 0;
            var verifiedBytes = scanCurrent ? entry.VerifiedBytes : null;
            entry.VerifiedBytes = null;
            entry.DeletionRule = string.Empty;
            entry.DeletionReasons = new List<DeletionReason>();

            // Stage 0 — No files on disk
            if (entry.TotalSize <= 0 || entry.IsMissingOnDisk)
            {
                entry.DeletionRule = entry.TotalSize <= 0 ? "No files on disk (0 B)" : "No files on disk";
                return false;
            }

            // Stage 1A — Explicit Retention Policy Protections
            if (entry.RetentionPolicy == RetentionPolicyType.KeepForever)
            {
                entry.DeletionRule = "Protected: Keep forever";
                return false;
            }

            if (entry.RetentionPolicy == RetentionPolicyType.HighReplayValue)
            {
                entry.DeletionRule = "Protected: High replay value (manual review only)";
                return false;
            }

            if (entry.RetentionPolicy == RetentionPolicyType.KeepUntilDate &&
                entry.RetentionKeepUntil.HasValue &&
                todayLocal <= entry.RetentionKeepUntil.Value)
            {
                entry.DeletionRule = $"Protected: Keep until {entry.RetentionKeepUntil.Value:yyyy-MM-dd}";
                return false;
            }

            // Shared torrent/pack protection
            if (RetentionPolicyService.IsAmbiguous(entry) ||
                (entry.RetentionPolicy == RetentionPolicyType.KeepUntilDate && !entry.RetentionKeepUntil.HasValue))
            {
                entry.DeletionRule = "Review required: uncertain identity or retention date";
                return false;
            }
            if (SharesProtectedTorrent(entry, protectedTorrentHashes))
            {
                entry.DeletionRule = "Protected: Shares torrent pack with a protected title";
                return false;
            }

            // Stage 1B — Active seeding / transfer protection
            if (_options.ProtectActiveSeeding && entry.IsSeeding) kept = SeedingRule;
            else if (KeptTorrentLabel(entry) is { } keepLabel) kept = $"{KeptLabel} {keepLabel}";

            if (_options.ProtectMonitored && entry.IsMonitored)
            {
                entry.DeletionRule = $"Protected: Monitored in {(entry.RadarrMovie != null ? "Radarr" : "Sonarr")}";
                return false;
            }

            // Gather watch history
            var historySource = entry.TautulliHistory.Count > 0
                ? entry.TautulliHistory
                : (entry.IsSeasonGroup || entry.IsTorrentGroup) && entry.GroupedEntries.Count > 0
                    ? entry.GroupedEntries.SelectMany(e => e.TautulliHistory).ToList()
                    : entry.TautulliHistory;

            var completedWatches = historySource.Where(IsCompletedWatch).ToList();
            var inProgressWatches = historySource.Where(IsInProgressWatch).ToList();

            // A few episodes tried long ago, and nothing since: the show counts as unwatched.
            string? abandoned = null;
            if (entry.IsSeasonGroup && completedWatches.Count + inProgressWatches.Count > 0)
            {
                var plays = completedWatches.Concat(inProgressWatches).ToList();
                int tried = plays.Select(h => h.PlexKey).Distinct().Count(), episodes = EpisodeKeys(entry).Count;
                double idleDays = (now - plays.Max(h => h.WatchedAt)).TotalDays;
                if (tried * 100 < episodes * _options.AbandonedMaxPercent && idleDays > _options.AbandonedAfterDays)
                {
                    // Counted like in the list, where an episode that was only started is not watched.
                    var watched = completedWatches.Select(h => h.PlexKey).Distinct().Count();
                    abandoned = $"{watched} of {episodes} episodes watched{(tried > watched ? $", {tried - watched} started" : "")}, last played {FormattingHelper.FormatDays(idleDays)} ago";
                }
            }

            // Check repeat / seasonal favorite signals (even if later protected, so owner sees Suggested Favorites!)
            var replayStats = AnalyzeReplayValue(completedWatches);
            if (kept == null && (replayStats.IsSeasonalFavorite || replayStats.MultipleViewersRepeated))
            {
                entry.IsSuggestedFavorite = true;
            }

            // Sync freshness gate for Plex-backed items
            bool hasPlexIdentity = entry.PlexMovie != null || entry.PlexEpisode != null ||
                                   (entry.IsSeasonGroup && entry.GroupedEntries.Any(c => c.PlexEpisode != null));
            var blocker = failures.FirstOrDefault(i => i.SettingsTab switch
            {
                "tautulli" => hasPlexIdentity,
                "seer" => hasPlexIdentity || entry.SeerRequest != null,
                "general" => false,
                _ => true
            });
            if ((tautulliStale && hasPlexIdentity) || blocker != null ||
                (hasPlexIdentity && historySource.Any(h => h.PercentComplete == 0 && h.Duration == 0)))
            {
                entry.IsDeletionPausedDueToStaleSync = true;
                entry.DeletionRule = blocker != null ? $"Paused: {blocker.Name} {blocker.State switch
                {
                    SourceHealthState.Failed => "did not sync",
                    SourceHealthState.NeverSynced => "never synced",
                    SourceHealthState.Disconnected => "is not connected",
                    _ => "is out of date"
                }}" : "Paused: Tautulli viewing history is incomplete or stale";
                return false;
            }

            // Stage 1C — Recency & Active-Viewing Safeguards
            // A new season makes people watch the earlier ones again. A choice made by hand wins.
            if (_options.ProtectContinuing && kept == null && entry.RetentionPolicy is not (RetentionPolicyType.Delete or RetentionPolicyType.Disposable)
                && !finishedWith.Contains(entry)
                && entry.GroupedEntries.Append(entry).Any(e => (e.SonarrSeries ?? e.SonarrEpisode?.Series)?.IsContinuing == true))
            {
                entry.DeletionRule = stopFirst.Contains(entry) ? UnmonitorRule : ContinuingRule;
                return false;
            }

            if (entry.AddedDate.HasValue &&
                entry.AddedDate.Value > DateTime.MinValue &&
                entry.AddedDate.Value > now.AddDays(-_options.AddedGraceDays))
            {
                entry.DeletionRule = $"Protected: Added within {FormattingHelper.FormatDays(_options.AddedGraceDays)}";
                return false;
            }

            if (entry.SeerRequest != null &&
                entry.SeerRequest.CreatedAt > DateTime.MinValue &&
                entry.SeerRequest.CreatedAt > now.AddDays(-_options.RequestGraceDays))
            {
                entry.DeletionRule = $"Protected: Requested within {FormattingHelper.FormatDays(_options.RequestGraceDays)}";
                return false;
            }

            if (completedWatches.Count > 0)
            {
                var latestCompleted = completedWatches.Max(h => h.WatchedAt);
                if (latestCompleted > now.AddDays(-_options.RecentWatchProtectionDays))
                {
                    entry.DeletionRule = $"Protected: Watched within {FormattingHelper.FormatDays(_options.RecentWatchProtectionDays)}";
                    return false;
                }
            }

            if (inProgressWatches.Count > 0)
            {
                var latestPartial = inProgressWatches.Max(h => h.WatchedAt);
                if (latestPartial > now.AddDays(-_options.InProgressProtectionDays))
                {
                    entry.DeletionRule = $"Protected: Playback in progress within {FormattingHelper.FormatDays(_options.InProgressProtectionDays)}";
                    return false;
                }
            }

            // Active season progression safeguard: protect a season if any viewer is partway through it recently
            if (entry.IsSeasonGroup && entry.GroupedEntries.Count > 1 && IsAnyViewerProgressingThroughSeason(entry, now))
            {
                entry.DeletionRule = $"Protected: Viewer actively progressing through season";
                return false;
            }

            if (IsNextForAViewer(entry, showPlays, completedWatches, now))
            {
                entry.DeletionRule = $"Protected: Earlier part of the show watched within {FormattingHelper.FormatDays(_options.ShowProgressionDays)}";
                return false;
            }

            // Files that still seed free nothing.
            entry.VerifiedBytes = kept == null ? verifiedBytes : null;
            if (abandoned != null)
            {
                completedWatches = [];
                inProgressWatches = [];
            }
            // Tried and never picked up again is not the same as watched to the end.
            DateTime? dropped = abandoned == null && entry.IsDropped && historySource.Count > 0 ? historySource.Max(h => h.WatchedAt) : null;
            var droppedPartway = dropped != null && completedWatches.Count > 0;
            if (droppedPartway)
            {
                completedWatches = [];
                inProgressWatches = [];
            }
            // Stage 2 — Additive Scoring
            var reasons = new List<DeletionReason>();
            double rawScore = 0;

            // 2A. Structural orphans (reviewed separately from Plex inactivity)
            if (entry.Status == MatchStatus.QbitOnly)
            {
                // Verified space means the scan found every hardlink, and all of them belong to this stopped download:
                // nothing else uses the files. Without that proof it is only likely. One that still seeds has a use,
                // and one that is not in the library can be the only copy, so neither is recommended.
                var stopped = entry.Torrent?.IsActive == true ? ", tracker error" : "";
                var (points, reason) = entry.IsSeeding ? (45, "Not in Plex, Radarr or Sonarr")
                    : !entry.IsInLibrary ? (45, "Stopped seeding, not found in your library")
                    : entry.HasVerifiedSavings ? (100, "Leftover download" + stopped)
                    : (60, "Stopped seeding, not in Plex, Radarr or Sonarr");
                reasons.Add(new DeletionReason("ORPHAN_QBIT", reason, points));
                rawScore += points;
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
                        var unwatchedSince = entry.AddedDate.Value > historyStart ? entry.AddedDate.Value : historyStart;
                        var lastPartial = inProgressWatches.Select(h => h.WatchedAt).DefaultIfEmpty(DateTime.MinValue).Max();
                        if (lastPartial > unwatchedSince) unwatchedSince = lastPartial;
                        if (droppedPartway && dropped > unwatchedSince) unwatchedSince = dropped.Value;
                        double daysUnwatched = Math.Max(0, (now - unwatchedSince).TotalDays);
                        int agePoints = (int)Math.Round(InterpolateCurve(daysUnwatched, UnwatchedCurve));
                        if (agePoints > 0)
                        {
                            reasons.Add(new DeletionReason("AGE_UNWATCHED", abandoned ?? (dropped != null && inProgressWatches.Count == 0
                                ? $"Tried, then dropped {FormattingHelper.FormatDays((now - dropped.Value).TotalDays)} ago"
                                : inProgressWatches.Count > 0
                                ? $"Started but not finished, last played {FormattingHelper.FormatDays((now - lastPartial).TotalDays)} ago"
                                : entry.AddedDate.Value < historyStart
                                // Nobody can say if it was watched before that.
                                ? $"Not watched in {FormattingHelper.FormatDays(daysUnwatched)}, added before that"
                                : $"Never watched, added {FormattingHelper.FormatDays(daysUnwatched)} ago"), agePoints));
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
                        reasons.Add(new DeletionReason("AGE_INACTIVE", $"Last completed {FormattingHelper.FormatDays(daysSinceWatch)} ago", agePoints));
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
                var arr = entry.RadarrMovie != null ? "Radarr" : "Sonarr";
                if (entry.IsMonitored)
                {
                    reasons.Add(new DeletionReason("MONITORED", entry.MayDownloadAgain ? "Monitored, may download again" : $"Monitored in {arr}", -10));
                    rawScore -= 10;
                }
                else
                {
                    reasons.Add(new DeletionReason("UNMONITORED", $"Not monitored in {arr}", 10));
                    rawScore += 10;
                }
            }

            // 2E. Request adjustment (apply at most one)
            if (entry.SeerRequest != null)
            {
                var request = entry.SeerRequest;
                var user = mappingDict.GetValueOrDefault(request.RequestedByUsername);
                if (string.IsNullOrWhiteSpace(user)) user = string.IsNullOrWhiteSpace(request.PlexUsername) ? request.RequestedByUsername : request.PlexUsername;
                var since = request.FulfilledAt ?? request.CreatedAt;
                bool requesterCompleted = !string.IsNullOrWhiteSpace(user) && CompletedTitle(entry, completedWatches, user, since);
                if (requesterCompleted)
                {
                    reasons.Add(new DeletionReason("REQUESTER_COMPLETED", $"Requester ({entry.SeerRequest.RequestedByUsername}) completed", 5));
                    rawScore += 5;
                }
                else if (completedWatches.Count == 0 &&
                         entry.SeerRequest.CreatedAt > DateTime.MinValue &&
                         entry.SeerRequest.CreatedAt < now.AddDays(-_options.RequestGraceDays))
                {
                    var started = historySource.Any(h => string.Equals(h.User, user, StringComparison.OrdinalIgnoreCase));
                    reasons.Add(new DeletionReason("REQUEST_UNWATCHED", $"Requested by {entry.SeerRequest.RequestedByUsername} and {(started ? "not finished" : "unwatched")}", 10));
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
            if (entry.RetentionPolicy == RetentionPolicyType.Disposable && CompletedTitle(entry, completedWatches))
            {
                reasons.Add(new DeletionReason("DISPOSABLE", "Marked Disposable & completed", 10));
                rawScore += 10;
            }

            // 2H. Space bonus (only when something else speaks for deletion, and the scan confirmed the space)
            if (rawScore is > 0 and < 100 && entry.HasVerifiedSavings && SpacePoints(entry.VerifiedBytes!.Value) is > 0 and var spacePoints)
            {
                reasons.Add(new DeletionReason("SIZE", $"Frees {FormattingHelper.FormatSize(entry.VerifiedBytes.Value)}", spacePoints));
                rawScore += spacePoints;
            }

            // Stage 3 — Round once, clamp 0..100, and map to DeletionPriority
            int finalScore = Math.Clamp((int)Math.Round(rawScore), 0, 100);
            entry.DeletionScore = finalScore;
            entry.DeletionReasons = reasons;
            entry.DeletionLevel = finalScore switch
            {
                < LowestScore => DeletionPriority.None,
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
            return true;
        }

        foreach (var entry in entries.Except(shows.SelectMany(s => s.Parts))) Evaluate(entry);
        foreach (var (show, parts) in shows) EvaluateShow(show, parts, Evaluate);
    }

    /// <summary>
    /// The seasons and loose episodes of each show, with the show as one title. A season on its own is not suggested:
    /// it would leave a hole in the show.
    /// </summary>
    private static List<(MatchedMediaEntry Show, List<MatchedMediaEntry> Parts)> GroupShows(List<MatchedMediaEntry> entries) => entries
        .Where(e => e.TotalSize > 0)
        .GroupBy(e => RetentionPolicyService.Keys(e).First())
        .Where(g => RetentionPolicyService.IsShowKey(g.Key))
        .Select(g =>
        {
            var parts = g.ToList();
            if (parts.Count == 1) return (parts[0], parts);
            var main = parts.FirstOrDefault(p => p.PlexEpisode != null) ?? parts[0];
            return (new MatchedMediaEntry
            {
                FileName = main.FileName,
                IsSeasonGroup = true,
                Status = main.Status,
                MatchConfidence = main.MatchConfidence,
                PlexEpisode = main.PlexEpisode,
                PlexShowTvdbId = main.PlexShowTvdbId,
                SonarrSeries = parts.Select(p => p.SonarrSeries ?? p.SonarrEpisode?.Series).FirstOrDefault(s => s != null),
                SeerRequest = parts.Select(p => p.SeerRequest).OfType<SeerRequestRecord>().MaxBy(r => r.CreatedAt),
                TautulliHistory = parts.SelectMany(p => p.TautulliHistory).ToList(),
                GroupedEntries = parts.SelectMany(p => p.GroupedEntries.Count > 0 ? p.GroupedEntries : [p]).ToList(),
                EpisodeCount = parts.Sum(p => p.IsSeasonGroup ? p.EpisodeCount : 1)
            }, parts);
        }).ToList();

    /// <summary>Every part must be free to go before the show is suggested, and then all parts carry the show's score.</summary>
    private static void EvaluateShow(MatchedMediaEntry show, List<MatchedMediaEntry> parts, Func<MatchedMediaEntry, bool> evaluate)
    {
        var held = parts.Where(p => !evaluate(p)).ToList();
        if (parts.Count == 1) return;
        if (held.Any(IsKeptForSeeding)) ScoreSeedingShow(show, parts, held, evaluate);

        // A season marked by hand stands on its own, unless the whole show is marked.
        var open = parts.Except(held).Where(p => p.RetentionPolicy != RetentionPolicyType.Delete).ToList();
        if (held.Count == 0 && open.Count == 0) open = parts;
        if (open.Count == 0) return;

        if (held.Count > 0)
        {
            var rule = (held.FirstOrDefault(p => p.DeletionRule == SeedingRule) ?? held[0]).DeletionRule;
            show.DeletionRule = $"{WaitingForShow}: {rule.Replace("Protected: ", "")}";
            show.DeletionScore = 0;
            show.DeletionLevel = DeletionPriority.None;
            show.VerifiedBytes = null;
        }
        else
        {
            // A torrent with several seasons is only freed with the whole show, so the show can free more than its seasons.
            show.VerifiedBytes = Math.Max(show.VerifiedBytes ?? 0, parts.Sum(p => p.VerifiedBytes ?? 0));
            show.RetentionPolicy = open.All(p => p.RetentionPolicy == open[0].RetentionPolicy) ? open[0].RetentionPolicy : RetentionPolicyType.Standard;
            evaluate(show);
            var shared = parts.Where(p => p.VerifiedBytes == null).ToList();
            var rest = (show.VerifiedBytes ?? 0) - parts.Sum(p => p.VerifiedBytes ?? 0);
            if (rest > 0)
                foreach (var part in shared) part.VerifiedBytes = (long)((double)rest * part.TotalSize / shared.Sum(p => p.TotalSize));
        }

        foreach (var part in open)
        {
            part.DeletionScore = show.DeletionScore;
            part.DeletionLevel = show.DeletionLevel;
            part.DeletionRule = show.DeletionRule;
            part.DeletionReasons = show.DeletionReasons;
            if (show.VerifiedBytes == null) part.VerifiedBytes = null;
        }
    }

    private static bool IsKeptForSeeding(MatchedMediaEntry entry) => entry.DeletionRule == SeedingRule || entry.DeletionRule.StartsWith(KeptLabel);

    /// <summary>The seasons that seed show how much the whole show is watched, because it is decided as a whole.</summary>
    private static void ScoreSeedingShow(MatchedMediaEntry show, List<MatchedMediaEntry> parts, List<MatchedMediaEntry> held, Func<MatchedMediaEntry, bool> evaluate)
    {
        // Someone still wants one of the other seasons. That more episodes are coming says nothing about who watches.
        if (held.FirstOrDefault(p => !IsKeptForSeeding(p) && p.DeletionRule is not (ContinuingRule or UnmonitorRule)) is { } wanted)
            show.DeletionReasons = wanted.IsDeletionPausedDueToStaleSync ? [] : [new DeletionReason("WANTED", wanted.DeletionRule.Replace("Protected: ", ""), 0)];
        else
            evaluate(show);
        foreach (var part in parts.Where(p => IsKeptForSeeding(p) && (p.RetentionPolicy != RetentionPolicyType.Delete || parts.All(o => o.RetentionPolicy == RetentionPolicyType.Delete)))) part.DeletionReasons = show.DeletionReasons;
    }

    private bool IsCompletedWatch(TautulliHistoryRecord h)
    {
        return h.PercentComplete >= _options.MinWatchPercentComplete;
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

    private string? KeptTorrentLabel(MatchedMediaEntry entry) => TorrentsOf(entry)
        .SelectMany(t => t.Tags.Split(',', StringSplitOptions.TrimEntries).Append(t.Category.Split('.')[0]))
        .FirstOrDefault(label => _options.KeepTorrentLabels.Contains(label, StringComparer.OrdinalIgnoreCase));

    private static IEnumerable<TorrentRecord> TorrentsOf(MatchedMediaEntry entry) =>
        entry.LinkedTorrents.Append(entry.Torrent).OfType<TorrentRecord>().Concat(entry.GroupedEntries.SelectMany(TorrentsOf));

    private sealed record ShowPlay(string User, int Season, int Episode, DateTime WatchedAt);

    private static IEnumerable<string> ShowKeys(MatchedMediaEntry entry) => RetentionPolicyService.Keys(entry)
        .Where(k => k.StartsWith("tvdb:") || k.StartsWith("plex-show:")).Distinct();

    private static IEnumerable<MatchedMediaEntry> Episodes(MatchedMediaEntry entry) =>
        (entry.IsSeasonGroup ? entry.GroupedEntries : [entry]).Where(e => e.PlexEpisode != null);

    private ILookup<string, ShowPlay> CollectShowPlays(List<MatchedMediaEntry> entries) => entries
        .SelectMany(entry => ShowKeys(entry).SelectMany(key => Episodes(entry)
            .SelectMany(e => e.TautulliHistory
                .Where(h => !string.IsNullOrWhiteSpace(h.User) && (IsCompletedWatch(h) || IsInProgressWatch(h)))
                .Select(h => (Key: key, Play: new ShowPlay(h.User, e.PlexEpisode!.SeasonNumber, e.PlexEpisode.EpisodeNumber, h.WatchedAt))))))
        .ToLookup(x => x.Key, x => x.Play);

    /// <summary>Someone recently watched an earlier season, or an earlier episode for a single episode, and has not finished this one since.</summary>
    private bool IsNextForAViewer(MatchedMediaEntry entry, ILookup<string, ShowPlay> showPlays, List<TautulliHistoryRecord> completedWatches, DateTime now)
    {
        if (entry.PlexEpisode == null && !entry.IsSeasonGroup) return false;
        var season = entry.SeasonNumber ?? entry.PlexEpisode?.SeasonNumber ?? 0;
        if (season <= 0) return false;
        var cutoff = now.AddDays(-_options.ShowProgressionDays);
        return ShowKeys(entry).SelectMany(k => showPlays[k])
            .Where(p => p.WatchedAt > cutoff && p.Season > 0 && (p.Season < season ||
                (!entry.IsSeasonGroup && p.Season == season && p.Episode < entry.PlexEpisode!.EpisodeNumber)))
            .GroupBy(p => p.User, StringComparer.OrdinalIgnoreCase)
            .Any(viewer => !CompletedTitle(entry, completedWatches, viewer.Key, viewer.Max(p => p.WatchedAt)));
    }

    private bool IsAnyViewerProgressingThroughSeason(MatchedMediaEntry seasonEntry, DateTime now)
    {
        var keys = EpisodeKeys(seasonEntry);
        var cutoff = now.AddDays(-_options.ActiveSeasonProgressionDays);
        return Viewers(seasonEntry).Any(g => g.Any(h => h.WatchedAt > cutoff) &&
            !keys.IsSubsetOf(g.Where(IsCompletedWatch).Select(h => h.PlexKey)));
    }

    private IEnumerable<IGrouping<string, TautulliHistoryRecord>> Viewers(MatchedMediaEntry season) =>
        season.GroupedEntries.SelectMany(e => e.TautulliHistory)
            .Where(h => !string.IsNullOrWhiteSpace(h.User) && (IsCompletedWatch(h) || IsInProgressWatch(h)))
            .GroupBy(h => h.User, StringComparer.OrdinalIgnoreCase);

    private bool HaveAllViewersFinishedSeason(MatchedMediaEntry seasonEntry)
    {
        var keys = EpisodeKeys(seasonEntry);
        var viewers = Viewers(seasonEntry).ToList();
        return keys.Count >= Math.Max(2, seasonEntry.EpisodeCount) && viewers.Count > 0 &&
            viewers.All(g => keys.IsSubsetOf(g.Where(IsCompletedWatch).Select(h => h.PlexKey)));
    }

    private static int Strength(RetentionPolicyType policy) => policy switch
    {
        RetentionPolicyType.KeepForever => 6,
        RetentionPolicyType.HighReplayValue => 5,
        RetentionPolicyType.KeepUntilDate => 4,
        RetentionPolicyType.Delete => 3,
        RetentionPolicyType.Disposable => 2,
        _ => 1
    };

    private static bool CompletedTitle(MatchedMediaEntry entry, List<TautulliHistoryRecord> watches,
        string? user = null, DateTime since = default)
    {
        var eligible = watches.Where(w => w.WatchedAt >= since &&
            (user == null || string.Equals(user, w.User, StringComparison.OrdinalIgnoreCase)));
        if (!entry.IsSeasonGroup) return eligible.Any();
        var keys = EpisodeKeys(entry);
        return keys.Count >= Math.Max(1, entry.EpisodeCount) &&
            eligible.Where(w => !string.IsNullOrWhiteSpace(w.User)).GroupBy(w => w.User, StringComparer.OrdinalIgnoreCase)
                .Any(g => keys.IsSubsetOf(g.Select(w => w.PlexKey)));
    }

    private static HashSet<string> EpisodeKeys(MatchedMediaEntry entry) => entry.GroupedEntries
        .SelectMany(e => e.AdditionalPlexEpisodes.Select(ep => ep.PlexKey).Append(e.PlexEpisode?.PlexKey ?? ""))
        .Where(k => k.Length > 0).ToHashSet();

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
