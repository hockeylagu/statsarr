using System.Text.RegularExpressions;
using Statsarr.Data;
using Statsarr.Services;

namespace Statsarr.Models;

/// <summary>One title to decide on: a movie with all of its files, a download, or a show with all of its seasons.</summary>
public sealed record TitleRow<T>(T Entry, List<T> Parts) where T : TitleInfo;

public static partial class TitleRow
{
    /// <summary>
    /// Joins the seasons of each show and the files of each movie, and keeps the order. A season that was marked by hand stands
    /// on its own, and so does a file of a movie that gets another answer than the others.
    /// </summary>
    public static List<TitleRow<T>> Group<T>(IReadOnlyCollection<T> entries) where T : TitleInfo, new()
    {
        foreach (var files in entries.Where(e => e.TotalSize > 0).GroupBy(e => e.StableKey).Where(g => TitleKeys.IsMovieKey(g.Key)))
            foreach (var file in files) file.VersionCount = files.Count();
        return entries
            .GroupBy(e => KeyOf(e.StableKey, e.RetentionPolicy, e.IsPolicyProtected, e.DeletionLevel, e.TotalSize, e))
            .Select(g => g.ToList())
            .Select(parts => new TitleRow<T>(parts.Count == 1 ? parts[0] : TitleKeys.IsMovieKey(parts[0].StableKey) ? Movie(parts) : Show(parts), parts)).ToList();
    }

    /// <summary>Rows with the same key are one title. The dashboard counts with it too.</summary>
    public static object KeyOf(string key, RetentionPolicyType policy, bool isProtected, DeletionPriority level, long size, object row) =>
        TitleKeys.IsShowKey(key) ? (key, policy == RetentionPolicyType.Delete)
        : TitleKeys.IsMovieKey(key) && size > 0 ? (key, policy == RetentionPolicyType.Delete, isProtected, level != DeletionPriority.None)
        : row;

    /// <summary>The title and what the row stands for, such as "Friends · 10 seasons" or "1917 · 2 versions".</summary>
    public static string NameOf(TitleInfo entry) => entry.Title + (
        entry.Seasons > 0 ? $" · {entry.Seasons} season{(entry.Seasons == 1 ? "" : "s")}"
        : entry.Versions > 0 ? $" · {entry.Versions} versions"
        : entry.IsSeasonGroup ? $" · {entry.EpisodeCountText} eps"
        : entry.IsVersion ? $" · {MediaQuality.Of(entry)}" : "");

    /// <summary>The number of the season that a row, or a file on its own, belongs to.</summary>
    public static int? SeasonOf(TitleInfo part) => part.SeasonNumber ?? part.PlexEpisode?.SeasonNumber ?? part.SonarrEpisode?.SeasonNumber;

    /// <summary>A season that is not out yet does not count, unless there is nothing else.</summary>
    public static int SeasonsOnDisk(IReadOnlyCollection<TitleInfo> parts) =>
        Math.Max(1, parts.Where(p => p.TotalSize > 0).Select(SeasonOf).Distinct().Count());

    /// <summary>All seasons of a show as one title, also a season that has a row of its own.</summary>
    internal static T Show<T>(List<T> parts) where T : TitleInfo, new()
    {
        var main = parts.FirstOrDefault(p => p.PlexEpisode != null) ?? parts[0];
        var series = parts.Select(p => p.SonarrSeries ?? p.SonarrEpisode?.Series).FirstOrDefault(s => s != null);
        return Total(new T
        {
            FileName = parts.FirstOrDefault(p => p.IsSeasonGroup) is { } season ? SeasonSuffix().Replace(season.FileName, "") : series?.Title ?? main.FileName,
            IsSeasonGroup = true,
            Seasons = SeasonsOnDisk(parts),
            IncompleteSeason = parts.Any(p => p.IncompleteSeason),
            EpisodeCount = parts.Sum(p => p.IsSeasonGroup ? p.EpisodeCount : 1),
            Status = main.Status,
            MatchConfidence = main.MatchConfidence,
            PlexEpisode = main.PlexEpisode,
            PlexShowTvdbId = main.PlexShowTvdbId,
            SonarrSeries = series
        }, parts);
    }

    private static T Movie<T>(List<T> parts) where T : TitleInfo, new()
    {
        var main = parts.MaxBy(p => p.TotalSize)!;
        return Total(new T
        {
            FileName = main.FullTitle,
            ShowsYear = main.ShowsYear,
            // Makes the size and the date those of all files.
            IsTorrentGroup = true,
            Versions = parts.Count,
            VersionCount = main.VersionCount,
            Status = main.Status,
            MatchConfidence = main.MatchConfidence,
            PlexMovie = parts.Select(p => p.PlexMovie).FirstOrDefault(m => m != null),
            PlexFile = parts.Select(p => p.PlexFile).FirstOrDefault(f => f != null),
            RadarrMovie = parts.Select(p => p.RadarrMovie).OfType<RadarrMovieRecord>().OrderByDescending(m => m.Monitored).FirstOrDefault()
        }, parts);
    }

    /// <summary>What holds one season back holds the show back, and the other seasons only say that they wait for it.</summary>
    public static T Decides<T>(IReadOnlyCollection<T> onDisk) where T : TitleInfo =>
        onDisk.Where(p => p.DeletionLevel == DeletionPriority.None && p.Hold != HoldReason.RestOfShow)
            .OrderByDescending(p => p.Hold == HoldReason.Seeding).ThenByDescending(p => p.ShownScore).FirstOrDefault() ?? onDisk.MaxBy(p => p.DeletionScore)!;

    private static T Total<T>(T title, List<T> parts) where T : TitleInfo
    {
        title.Join(parts);
        var onDisk = parts.Where(p => p.TotalSize > 0).ToList();
        if (onDisk.Count == 0) onDisk = parts;
        var decides = Decides(onDisk);
        var torrents = parts.SelectMany(p => p.AllTorrents)
            .DistinctBy(t => (t.QbittorrentInstanceId, t.Hash)).ToList();
        title.SeerRequest = parts.Select(p => p.SeerRequest).OfType<SeerRequestRecord>().MaxBy(r => r.CreatedAt);
        title.Torrent = torrents.FirstOrDefault();
        title.LinkedTorrents = torrents.Skip(1).ToList();
        title.DeletionLevel = decides.DeletionLevel;
        title.DeletionScore = decides.DeletionScore;
        title.Hold = decides.Hold;
        title.DeletionRule = decides.DeletionRule;
        title.DeletionReasons = decides.DeletionReasons;
        title.RetentionPolicy = decides.RetentionPolicy;
        title.RetentionKeepUntil = decides.RetentionKeepUntil;
        title.ChosenBy = decides.ChosenBy;
        title.RetentionSource = decides.RetentionSource;
        title.IsSuggestedFavorite = parts.Any(p => p.IsSuggestedFavorite);
        title.IsDeletionPausedDueToStaleSync = parts.Any(p => p.IsDeletionPausedDueToStaleSync);
        title.VerifiedBytes = parts.Any(p => p.VerifiedBytes.HasValue) ? parts.Sum(p => p.VerifiedBytes ?? 0) : null;
        title.IsDropped = parts.Any(p => p.IsDropped);
        title.ShouldUnmonitor = parts.Any(p => p.ShouldUnmonitor);
        title.CleanupRank = parts.Min(p => p.CleanupRank);
        return title;
    }

    [GeneratedRegex(@" - Season \d+$")]
    private static partial Regex SeasonSuffix();
}
