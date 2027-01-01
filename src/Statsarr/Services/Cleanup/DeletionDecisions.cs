using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>Decides on each title, and on a show as a whole: what keeps it, or else its points.</summary>
public sealed class DeletionDecisions(DeletionRuleOptions options, RuleFacts facts)
{
    private readonly KeepRules _keep = new(options, facts);

    public void DecideAll(List<MatchedMediaEntry> entries, CancellationToken ct = default)
    {
        var shows = GroupShows(entries);
        foreach (var entry in entries) entry.VerifiedBytes = entry.Frees;
        foreach (var (show, parts) in shows.Where(s => s.Parts.Count > 1)) show.VerifiedBytes = parts[0].ShowFrees;
        KeepRules.ApplyChoices(entries, facts.Choices, options, facts.Today);
        foreach (var entry in entries) (entry.IsSuggestedFavorite, entry.IsDeletionPausedDueToStaleSync) = (false, false);
        _keep.Learn(entries);
        FindUnwatched(entries, shows);

        foreach (var entry in entries.Except(shows.SelectMany(s => s.Parts)))
        {
            ct.ThrowIfCancellationRequested();
            Decide(entry);
        }
        foreach (var (show, parts) in shows)
        {
            ct.ThrowIfCancellationRequested();
            DecideShow(show, parts);
        }
    }

    /// <summary>What people gave up on, and shows whose next season nobody waits for.</summary>
    private void FindUnwatched(List<MatchedMediaEntry> entries, List<(MatchedMediaEntry Show, List<MatchedMediaEntry> Parts)> shows)
    {
        var now = facts.Now;
        // Plex can have the files of a movie as separate items, each with its own plays.
        foreach (var files in entries.Except(shows.SelectMany(s => s.Parts))
            .GroupBy(e => TitleKeys.Of(e).First() is var key && TitleKeys.IsMovieKey(key) ? (object)key : e))
        {
            var dropped = WatchProgress.For(files).IsDropped(now, options.DroppedAfterDays);
            foreach (var file in files) (file.ShouldUnmonitor, file.IsDropped) = (false, dropped);
        }
        var skipped = TitleKeys.SkippedShows(facts.Choices, facts.Today);
        foreach (var (show, parts) in shows)
        {
            var progress = WatchProgress.For(parts);
            var dropped = progress.IsDropped(now, options.DroppedAfterDays);
            var neverWatched = progress.State == WatchState.NotWatched && parts.Any(p => p.PlexEpisode != null)
                && parts.Max(p => p.AddedDate) < now.AddDays(-options.RequestGraceDays);
            var unwatched = (dropped || neverWatched) && !facts.TautulliStale;
            var series = parts.SelectMany(p => p.GroupedEntries.Append(p)).Select(p => p.SonarrSeries ?? p.SonarrEpisode?.Series)
                .OfType<SonarrSeriesRecord>().Distinct().ToList();
            var downloadsMore = series.Any(s => s.WillDownloadMore);
            // Keeping what is there says nothing about wanting more of it.
            var notFollowed = series.Any(s => s.WillDownloadMore && !s.OnlyAiring) && !facts.TautulliStale && !series.Any(s => skipped.ContainsKey(TitleKeys.SkipKey(s)))
                && SeasonInterest.For(parts, now) is { IsFinished: false } interest && !interest.IsWatchedNow(now);
            foreach (var part in parts)
            {
                part.IsDropped = dropped;
                part.ShouldUnmonitor = notFollowed;
            }
            show.IsDropped = dropped;
            foreach (var row in parts.Append(show))
            {
                if (unwatched && notFollowed) _keep.AddUnwatched(row, getsMore: true);
                if (unwatched && !downloadsMore) _keep.AddUnwatched(row, getsMore: false);
            }
        }
    }

    /// <summary>Returns false when something keeps the title. One that seeds also gets the reasons for its score, to see how much it is watched, but it is never suggested.</summary>
    private bool Decide(MatchedMediaEntry entry)
    {
        var frees = facts.ScanCurrent ? entry.VerifiedBytes : null;
        (entry.DeletionLevel, entry.DeletionScore, entry.VerifiedBytes, entry.DeletionReasons) = (DeletionPriority.None, 0, null, []);
        (entry.Hold, entry.DeletionRule) = (HoldReason.None, string.Empty);
        if (_keep.ForGood(entry) is { } forGood) return Hold(entry, forGood);

        var torrent = _keep.ForTorrent(entry);
        var kept = _keep.WhileMonitored(entry);
        var watches = Watches.Of(entry, options);
        if (kept == null)
        {
            // Also when something else keeps it for now, so it can be made a favorite.
            if (torrent == null && watches.IsFavorite) entry.IsSuggestedFavorite = true;
            kept = _keep.ForNow(entry, watches, seeds: torrent != null);
        }
        if (torrent != null)
        {
            // Files that still seed free nothing, except a second copy: only its torrent uses it.
            if (kept == null && DeletionPoints.IsSecondCopy(entry, facts, options)) entry.VerifiedBytes = frees;
            entry.DeletionReasons = kept == null ? DeletionPoints.Of(entry, watches, facts, options) : kept.Why == HoldReason.Paused ? [] : [Wanted(kept.Why, kept.Sentence)];
            return Hold(entry, torrent);
        }
        if (kept != null)
        {
            entry.IsDeletionPausedDueToStaleSync = kept.Why == HoldReason.Paused;
            return Hold(entry, kept);
        }

        entry.VerifiedBytes = frees;
        entry.DeletionReasons = DeletionPoints.Of(entry, watches, facts, options);
        entry.DeletionScore = Math.Clamp(entry.DeletionReasons.Sum(r => r.ScoreDelta), 0, 100);
        entry.DeletionLevel = DeletionPoints.LevelOf(entry.DeletionScore);
        if (entry.DeletionReasons.Count > 0)
            entry.DeletionRule = string.Join(" | ", entry.DeletionReasons.Select(r => $"{r.Description} ({(r.ScoreDelta >= 0 ? "+" : "")}{r.ScoreDelta})")) + $" [Score: {entry.DeletionScore}]";
        return true;
    }

    private static bool Hold(MatchedMediaEntry entry, Kept kept)
    {
        (entry.Hold, entry.DeletionRule) = (kept.Why, kept.Sentence);
        return false;
    }

    /// <summary>
    /// The seasons and loose episodes of each show, with the show as one title. A season on its own is not suggested:
    /// it would leave a hole in the show.
    /// </summary>
    public static List<(MatchedMediaEntry Show, List<MatchedMediaEntry> Parts)> GroupShows(List<MatchedMediaEntry> entries) => entries
        .Where(e => e.TotalSize > 0)
        .GroupBy(e => TitleKeys.Of(e).First())
        .Where(g => TitleKeys.IsShowKey(g.Key))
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
    private void DecideShow(MatchedMediaEntry show, List<MatchedMediaEntry> parts)
    {
        var held = parts.Where(p => !Decide(p)).ToList();
        if (parts.Count == 1) return;
        if (held.Any(IsKeptForSeeding)) ScoreSeedingShow(show, parts, held);

        // A season marked by hand stands on its own, unless the whole show is marked.
        var open = parts.Except(held).Where(p => p.RetentionPolicy != RetentionPolicyType.Delete).ToList();
        if (held.Count == 0 && open.Count == 0) open = parts;
        if (open.Count == 0) return;

        if (held.Count > 0)
        {
            var decides = held.FirstOrDefault(p => p.Hold == HoldReason.Seeding) ?? held[0];
            (show.Hold, show.DeletionRule) = (HoldReason.RestOfShow, $"Waiting for the rest of the show: {decides.DeletionRule}");
            show.DeletionScore = 0;
            show.DeletionLevel = DeletionPriority.None;
            show.VerifiedBytes = null;
        }
        else
        {
            // A torrent with several seasons is only freed with the whole show, so the show can free more than its seasons.
            show.VerifiedBytes = Math.Max(show.VerifiedBytes ?? 0, parts.Sum(p => p.VerifiedBytes ?? 0));
            show.RetentionPolicy = open.All(p => p.RetentionPolicy == open[0].RetentionPolicy) ? open[0].RetentionPolicy : RetentionPolicyType.Standard;
            Decide(show);
            var shared = parts.Where(p => p.VerifiedBytes == null).ToList();
            var rest = (show.VerifiedBytes ?? 0) - parts.Sum(p => p.VerifiedBytes ?? 0);
            if (rest > 0)
                foreach (var part in shared) part.VerifiedBytes = (long)((double)rest * part.TotalSize / shared.Sum(p => p.TotalSize));
        }

        foreach (var part in open)
        {
            part.DeletionScore = show.DeletionScore;
            part.DeletionLevel = show.DeletionLevel;
            (part.Hold, part.DeletionRule) = (show.Hold, show.DeletionRule);
            part.DeletionReasons = show.DeletionReasons;
            if (show.VerifiedBytes == null) part.VerifiedBytes = null;
        }
    }

    private static bool IsKeptForSeeding(MatchedMediaEntry entry) => entry.Hold is HoldReason.Seeding or HoldReason.TorrentLabel;

    /// <summary>Says instead of a score that someone still wants it.</summary>
    private static DeletionReason Wanted(HoldReason why, string sentence) => new("WANTED", sentence, 0, why);

    /// <summary>The seasons that seed show how much the whole show is watched, because it is decided as a whole.</summary>
    private void ScoreSeedingShow(MatchedMediaEntry show, List<MatchedMediaEntry> parts, List<MatchedMediaEntry> held)
    {
        // Someone still wants one of the other seasons. That more episodes are coming says nothing about who watches.
        if (held.FirstOrDefault(p => !IsKeptForSeeding(p) && p.Hold is not (HoldReason.Continuing or HoldReason.UnmonitorFirst)) is { } wanted)
            show.DeletionReasons = wanted.IsDeletionPausedDueToStaleSync ? [] : [Wanted(wanted.Hold, wanted.DeletionRule)];
        else
            Decide(show);
        foreach (var part in parts.Where(p => IsKeptForSeeding(p) && (p.RetentionPolicy != RetentionPolicyType.Delete || parts.All(o => o.RetentionPolicy == RetentionPolicyType.Delete)))) part.DeletionReasons = show.DeletionReasons;
    }
}
