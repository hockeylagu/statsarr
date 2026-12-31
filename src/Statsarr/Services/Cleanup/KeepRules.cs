using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>What the rules know apart from the titles. It is all given to them, so they read nothing and the same facts give the same answer.</summary>
/// <param name="Today">The local day, for what is kept until a date.</param>
/// <param name="HistoryStart">Nothing is known about plays before the first recorded one, so unwatched days start there at the earliest.</param>
/// <param name="Failures">The sources that are not up to date.</param>
/// <param name="TautulliNames">Who someone in Seer is in Tautulli.</param>
public sealed record RuleFacts(DateTime Now, DateOnly Today, DateTime HistoryStart, IReadOnlyList<ServiceHealthItem> Failures, bool TautulliStale,
    IReadOnlyCollection<RetentionPolicyRecord> Choices, IReadOnlyDictionary<string, string> TautulliNames)
{
    /// <summary>Files may have been linked or removed since an old scan, so it proves nothing about the space.</summary>
    public bool ScanCurrent => Failures.All(i => i.SettingsTab != "general");
}

public sealed record Kept(HoldReason Why, string Sentence);

/// <summary>What keeps a title, whatever its points say.</summary>
public sealed class KeepRules(DeletionRuleOptions options, RuleFacts facts)
{
    private readonly HashSet<string> _protectedTorrents = new(StringComparer.OrdinalIgnoreCase);
    private ILookup<string, ShowPlay> _showPlays = Array.Empty<ShowPlay>().ToLookup(_ => "");
    // Continuing shows that nobody watches and that get no more episodes, so nothing is left to wait for.
    private readonly HashSet<MatchedMediaEntry> _finishedWith = [];
    // The same shows while they still get more, which has to stop first.
    private readonly HashSet<MatchedMediaEntry> _stopFirst = [];

    /// <summary>What one title says about the others: a torrent they share, and the episodes before it. Needs the choices.</summary>
    public void Learn(List<MatchedMediaEntry> entries)
    {
        foreach (var entry in entries.Where(e => e.IsPolicyProtected || RetentionPolicyService.IsAmbiguous(e))) CollectTorrentHashes(entry, _protectedTorrents);
        _showPlays = CollectShowPlays(entries, options);
    }

    /// <summary>Nobody watches this show, so that it continues does not keep it, or only until it is unmonitored.</summary>
    /// <param name="getsMore">Sonarr still downloads more of it.</param>
    public void AddUnwatched(MatchedMediaEntry entry, bool getsMore) => (getsMore ? _stopFirst : _finishedWith).Add(entry);

    /// <summary>The sentence for where it is clear already that the title stays.</summary>
    public static string WithoutProtected(string sentence) => sentence.Replace("Protected: ", "");

    /// <summary>There is nothing to delete, or someone decided to keep it.</summary>
    public Kept? ForGood(MatchedMediaEntry entry)
    {
        // Stage 0 — No files on disk
        if (entry.TotalSize <= 0 || entry.IsMissingOnDisk)
        {
            return new(HoldReason.NoFiles, entry.TotalSize <= 0 ? "No files on disk (0 B)" : "No files on disk");
        }

        // Stage 1A — Explicit Retention Policy Protections
        if (entry.RetentionPolicy == RetentionPolicyType.KeepForever)
        {
            return new(HoldReason.Kept, "Protected: Keep forever");
        }

        if (entry.RetentionPolicy == RetentionPolicyType.HighReplayValue)
        {
            return new(HoldReason.Kept, "Protected: High replay value (manual review only)");
        }

        if (entry.RetentionPolicy == RetentionPolicyType.KeepUntilDate &&
            entry.RetentionKeepUntil.HasValue &&
            facts.Today <= entry.RetentionKeepUntil.Value)
        {
            return new(HoldReason.Kept, $"Protected: Keep until {entry.RetentionKeepUntil.Value:yyyy-MM-dd}");
        }

        // Shared torrent/pack protection
        if (RetentionPolicyService.IsAmbiguous(entry) ||
            (entry.RetentionPolicy == RetentionPolicyType.KeepUntilDate && !entry.RetentionKeepUntil.HasValue))
        {
            return new(HoldReason.Uncertain, "Review required: uncertain identity or retention date");
        }
        if (SharesProtectedTorrent(entry, _protectedTorrents))
        {
            return new(HoldReason.SharesProtectedTorrent, "Protected: Shares torrent pack with a protected title");
        }
        return null;
    }

    /// <summary>A torrent of it still seeds or has a label to keep it. Its points still show how much it is watched.</summary>
    public Kept? ForTorrent(MatchedMediaEntry entry) =>
        options.ProtectActiveSeeding && entry.IsSeeding ? new(HoldReason.Seeding, "Protected: Actively seeding")
        : KeptTorrentLabel(entry) is { } label ? new(HoldReason.TorrentLabel, $"Protected: Torrent marked {label}") : null;

    public Kept? WhileMonitored(MatchedMediaEntry entry) => options.ProtectMonitored && entry.IsMonitored
        ? new(HoldReason.Monitored, $"Protected: Monitored in {(entry.RadarrMovie != null ? "Radarr" : "Sonarr")}") : null;

    /// <summary>Too much is unknown, or it is too new or watched too recently to say.</summary>
    /// <param name="seeds">A torrent keeps it already.</param>
    public Kept? ForNow(MatchedMediaEntry entry, Watches watches, bool seeds)
    {
        var inPlex = Watches.AreKnown(entry);
        var blocker = facts.Failures.FirstOrDefault(i => i.SettingsTab switch
        {
            "tautulli" => inPlex,
            "seer" => inPlex || entry.SeerRequest != null,
            "general" => false,
            _ => true
        });
        if ((facts.TautulliStale && inPlex) || blocker != null ||
            (inPlex && watches.History.Any(h => h.PercentComplete == 0 && h.Duration == 0)))
        {
            return new(HoldReason.Paused, blocker != null ? $"Paused: {blocker.Name} {blocker.State switch
            {
                SourceHealthState.Failed => "did not sync",
                SourceHealthState.NeverSynced => "never synced",
                SourceHealthState.Disconnected => "is not connected",
                _ => "is out of date"
            }}" : "Paused: Tautulli viewing history is incomplete or stale");
        }

        // Stage 1C — Recency & Active-Viewing Safeguards
        // A new season makes people watch the earlier ones again. A choice made by hand wins.
        if (options.ProtectContinuing && !seeds && entry.RetentionPolicy is not (RetentionPolicyType.Delete or RetentionPolicyType.Disposable)
            && !_finishedWith.Contains(entry)
            && entry.GroupedEntries.Append(entry).Any(e => (e.SonarrSeries ?? e.SonarrEpisode?.Series)?.IsContinuing == true))
        {
            return _stopFirst.Contains(entry) ? new(HoldReason.UnmonitorFirst, "Not watched: unmonitor the next season first") : new(HoldReason.Continuing, "Protected: Show is still continuing");
        }

        if (entry.AddedDate.HasValue &&
            entry.AddedDate.Value > DateTime.MinValue &&
            entry.AddedDate.Value > facts.Now.AddDays(-options.AddedGraceDays))
        {
            return new(HoldReason.Added, $"Protected: Added within {FormattingHelper.FormatDays(options.AddedGraceDays)}");
        }

        if (entry.SeerRequest != null &&
            entry.SeerRequest.CreatedAt > DateTime.MinValue &&
            entry.SeerRequest.CreatedAt > facts.Now.AddDays(-options.RequestGraceDays))
        {
            return new(HoldReason.Requested, $"Protected: Requested within {FormattingHelper.FormatDays(options.RequestGraceDays)}");
        }

        if (watches.Finished.Count > 0)
        {
            var latestCompleted = watches.Finished.Max(h => h.WatchedAt);
            if (latestCompleted > facts.Now.AddDays(-options.RecentWatchProtectionDays))
            {
                return new(HoldReason.Watched, $"Protected: Watched within {FormattingHelper.FormatDays(options.RecentWatchProtectionDays)}");
            }
        }

        if (watches.Started.Count > 0)
        {
            var latestPartial = watches.Started.Max(h => h.WatchedAt);
            if (latestPartial > facts.Now.AddDays(-options.InProgressProtectionDays))
            {
                return new(HoldReason.InProgress, $"Protected: Playback in progress within {FormattingHelper.FormatDays(options.InProgressProtectionDays)}");
            }
        }

        // Active season progression safeguard: protect a season if any viewer is partway through it recently
        if (entry.IsSeasonGroup && entry.GroupedEntries.Count > 1 && IsAnyViewerProgressingThroughSeason(entry))
        {
            return new(HoldReason.InProgress, $"Protected: Viewer actively progressing through season");
        }

        if (IsNextForAViewer(entry, watches.Finished))
        {
            return new(HoldReason.InProgress, $"Protected: Earlier part of the show watched within {FormattingHelper.FormatDays(options.ShowProgressionDays)}");
        }
        return null;
    }

    public static void ApplyChoices(List<MatchedMediaEntry> entries, IReadOnlyCollection<RetentionPolicyRecord> policies, DeletionRuleOptions options, DateOnly today)
    {
        var policyDict = policies.SelectMany(p => RetentionPolicyService.PolicyKeys(p).Select(k => (Key: k, Policy: p)))
            .ToLookup(x => x.Key, x => x.Policy, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            entry.RetentionPolicy = RetentionPolicyType.Standard;
            entry.RetentionKeepUntil = null;
            entry.ChosenBy = ChoiceOrigin.None;
            entry.RetentionSource = string.Empty;
            var matches = RetentionPolicyService.Identities(entry).Concat(RetentionPolicyService.ItemKeys(entry)).SelectMany(k => policyDict[k]).Distinct();
            foreach (var rec in matches.OrderByDescending(p => p.KeepUntilDate))
            {
                if (rec.Policy == RetentionPolicyType.KeepUntilDate && rec.KeepUntilDate < today) continue;
                // Downloaded again after it was marked, so someone wants it.
                if (rec.Policy == RetentionPolicyType.Delete && entry.AddedDate > rec.UpdatedAt) continue;
                if (Strength(rec.Policy) <= Strength(entry.RetentionPolicy)) continue;
                entry.RetentionPolicy = rec.Policy;
                entry.RetentionKeepUntil = rec.KeepUntilDate;
                (entry.ChosenBy, entry.RetentionSource) = string.IsNullOrWhiteSpace(rec.Notes) ? (ChoiceOrigin.Person, $"Manual ({rec.MediaType})") : (ChoiceOrigin.PersonWithReason, rec.Notes);
            }
            var series = entry.SonarrSeries ?? entry.SonarrEpisode?.Series;
            var source = entry.RadarrMovie is { } movie ? $"Radarr-{movie.RadarrInstanceId}" : $"Sonarr-{series?.SonarrInstanceId}";
            var tags = entry.RadarrMovie?.TagIds ?? series?.TagIds;
            foreach (var tag in (tags ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (options.RetentionTags.TryGetValue($"{source}-{tag}", out var label)
                    && Enum.TryParse<RetentionPolicyType>(label, true, out var policy)
                    && policy != RetentionPolicyType.KeepUntilDate && Strength(policy) > Strength(entry.RetentionPolicy))
                {
                    entry.RetentionPolicy = policy;
                    (entry.ChosenBy, entry.RetentionSource) = (ChoiceOrigin.Tag, $"{source} tag {tag}");
                }
            }
        }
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

    private string? KeptTorrentLabel(MatchedMediaEntry entry) => TorrentsOf(entry).Select(options.KeepLabelOf).FirstOrDefault(label => label != null);

    private static IEnumerable<TorrentRecord> TorrentsOf(MatchedMediaEntry entry) =>
        entry.LinkedTorrents.Append(entry.Torrent).OfType<TorrentRecord>().Concat(entry.GroupedEntries.SelectMany(TorrentsOf));

    private sealed record ShowPlay(string User, int Season, int Episode, DateTime WatchedAt);

    private static IEnumerable<string> ShowKeys(MatchedMediaEntry entry) => RetentionPolicyService.Keys(entry)
        .Where(k => k.StartsWith("tvdb:") || k.StartsWith("plex-show:")).Distinct();

    private static IEnumerable<MatchedMediaEntry> Episodes(MatchedMediaEntry entry) =>
        (entry.IsSeasonGroup ? entry.GroupedEntries : [entry]).Where(e => e.PlexEpisode != null);

    private static ILookup<string, ShowPlay> CollectShowPlays(List<MatchedMediaEntry> entries, DeletionRuleOptions options) => entries
        .SelectMany(entry => ShowKeys(entry).SelectMany(key => Episodes(entry)
            .SelectMany(e => e.TautulliHistory
                .Where(h => !string.IsNullOrWhiteSpace(h.User) && (h.IsFinished || Watches.IsInProgress(h, options)))
                .Select(h => (Key: key, Play: new ShowPlay(h.User, e.PlexEpisode!.SeasonNumber, e.PlexEpisode.EpisodeNumber, h.WatchedAt))))))
        .ToLookup(x => x.Key, x => x.Play);

    /// <summary>Someone recently watched an earlier season, or an earlier episode for a single episode, and has not finished this one since.</summary>
    private bool IsNextForAViewer(MatchedMediaEntry entry, List<TautulliHistoryRecord> finished)
    {
        if (entry.PlexEpisode == null && !entry.IsSeasonGroup) return false;
        var season = entry.SeasonNumber ?? entry.PlexEpisode?.SeasonNumber ?? 0;
        if (season <= 0) return false;
        var cutoff = facts.Now.AddDays(-options.ShowProgressionDays);
        return ShowKeys(entry).SelectMany(k => _showPlays[k])
            .Where(p => p.WatchedAt > cutoff && p.Season > 0 && (p.Season < season ||
                (!entry.IsSeasonGroup && p.Season == season && p.Episode < entry.PlexEpisode!.EpisodeNumber)))
            .GroupBy(p => p.User, StringComparer.OrdinalIgnoreCase)
            .Any(viewer => !Watches.CompletedTitle(entry, finished, viewer.Key, viewer.Max(p => p.WatchedAt)));
    }

    private bool IsAnyViewerProgressingThroughSeason(MatchedMediaEntry seasonEntry)
    {
        var keys = Watches.EpisodeKeys(seasonEntry);
        var cutoff = facts.Now.AddDays(-options.ActiveSeasonProgressionDays);
        return Watches.Viewers(seasonEntry, options).Any(g => g.Any(h => h.WatchedAt > cutoff) &&
            !keys.IsSubsetOf(g.Where(h => h.IsFinished).Select(h => h.PlexKey)));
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
