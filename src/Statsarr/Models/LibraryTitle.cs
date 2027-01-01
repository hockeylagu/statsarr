using Statsarr.Data;
using Statsarr.Services;

namespace Statsarr.Models;

/// <summary>A title of the Library with what its row shows, sorts and searches. <see cref="OpenTitle"/> has its files.</summary>
public sealed class LibraryTitle : TitleInfo
{
    private string? _episodeCountText;
    private string _stableKey = "";
    private long _totalSize;
    private DateTime? _addedDate;
    private bool _isSeeding, _isDownloaded, _hasFile;
    private string? _episodes;
    private IReadOnlyCollection<TautulliHistoryRecord> _plays = [];
    private WatchProgress? _watched;

    /// <summary>What its files have besides what the title has itself.</summary>
    public IReadOnlyCollection<TorrentRecord> FileTorrents { get; init; } = [];
    public IReadOnlyCollection<SonarrSeriesRecord> FileSeries { get; set; } = [];
    public int FileCount { get; }
    /// <summary>The last time Radarr or Sonarr downloaded something of it: a new episode, or a better file.</summary>
    public LatestDownload? LastDownload { get; set; }
    /// <summary>When its newest file came. One that no download is known of has the date it was added.</summary>
    public DateTime? UpdatedDate => TotalSize > 0 ? LastDownload?.Date ?? AddedDate : null;

    public LibraryTitle() { }

    public LibraryTitle(TitleRecord stored, IReadOnlyCollection<TautulliHistoryRecord> plays)
    {
        (_totalSize, _addedDate, _isSeeding, _isDownloaded, _hasFile) = (stored.TotalSize, stored.AddedDate, stored.IsSeeding, stored.IsDownloaded, stored.HasFile);
        (_stableKey, _episodeCountText, _episodes, _plays) = (stored.StableKey, stored.EpisodeCountText, stored.PlexEpisodes, plays);
        FileCount = stored.FileCount;
    }

    public override string StableKey => _stableKey;
    public override string EpisodeCountText => _episodeCountText ?? EpisodeCount.ToString();
    public override long TotalSize => _totalSize;
    public override DateTime? AddedDate => _addedDate;
    public override bool IsSeeding => _isSeeding;
    public override bool IsDownloaded => _isDownloaded;
    public override bool HasFile => _hasFile;
    public override bool IsMonitored => base.IsMonitored || FileSeries.Any(s => s.Monitored);
    public override WatchProgress Watched => _watched ??= WatchProgress.For(EpisodeKey.Read(_episodes), _plays);
    public override IEnumerable<TorrentRecord> AllTorrents => LinkedTorrents.Prepend(Torrent).OfType<TorrentRecord>().Concat(FileTorrents);
    public override IEnumerable<SonarrSeriesRecord> AllSeries => Series is { } series ? FileSeries.Prepend(series) : FileSeries;

    internal override void Join(IReadOnlyCollection<TitleInfo> parts)
    {
        var all = parts.Cast<LibraryTitle>().ToList();
        _stableKey = all[0].StableKey;
        _totalSize = all.Sum(p => p.TotalSize);
        _addedDate = all.Max(p => p.AddedDate);
        LastDownload = all.Select(p => p.LastDownload).MaxBy(d => d?.Date);
        _isSeeding = all.Any(p => p.IsSeeding);
        _isDownloaded = all.Any(p => p.IsDownloaded);
        _hasFile = all.Any(p => p.HasFile);
        // Each season can be in another Sonarr.
        FileSeries = all.SelectMany(p => p.AllSeries).Distinct().ToList();
        _episodes = string.Join(' ', all.Select(p => p._episodes).OfType<string>());
        _plays = all.SelectMany(p => p._plays).Distinct().ToList();
    }
}

/// <summary>An episode as Plex knows it.</summary>
public readonly record struct EpisodeKey(string PlexKey, int Season, int Episode)
{
    /// <summary>All of them as one short text, such as "812:1:1 813:1:2".</summary>
    public static string? Write(IEnumerable<EpisodeKey> episodes) => string.Join(' ', episodes.Distinct().Select(e => $"{e.PlexKey}:{e.Season}:{e.Episode}")) is { Length: > 0 } text ? text : null;

    public static IEnumerable<EpisodeKey> Read(string? text) => (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split(':'))
        .Select(e => new EpisodeKey(string.Join(':', e[..^2]), int.Parse(e[^2]), int.Parse(e[^1])));
}

/// <summary>A title of the Library with its files, for its details.</summary>
/// <param name="Entry">What its row stands for.</param>
/// <param name="Rows">The seasons of a show, the files of a movie, or the title alone.</param>
/// <param name="Show">All rows of the same show or movie, because how far someone got only makes sense for all of it.</param>
public sealed record OpenTitle(MatchedMediaEntry Entry, List<MatchedMediaEntry> Rows, List<MatchedMediaEntry> Show)
{
    /// <summary>Finds a row of the Library between <paramref name="titles"/>. Null when it is gone.</summary>
    /// <param name="parts">What the row stands for, by the names of the files.</param>
    /// <param name="joined">Shows are one row, not one for each season.</param>
    public static OpenTitle? Find(IEnumerable<MatchedMediaEntry> titles, string key, IReadOnlyCollection<string> parts, bool joined)
    {
        var show = titles.Where(t => t.StableKey == key).ToList();
        var rows = TitleRow.Group(show);
        if (!joined) rows = [.. show.Select(t => new TitleRow<MatchedMediaEntry>(t, [t]))];
        // A choice can have split it since.
        var row = rows.Where(r => r.Parts.Any(p => parts.Contains(p.FileName))).MinBy(r => Math.Abs(r.Parts.Count - parts.Count));
        return row == null ? null : new(row.Entry, row.Parts, ShowOf(show, row.Entry));
    }

    /// <summary>A show with all of its seasons, also one that was marked by itself. Null when it is gone.</summary>
    public static MatchedMediaEntry? WholeShow(IEnumerable<MatchedMediaEntry> titles, string key)
    {
        var rows = titles.Where(t => t.StableKey == key).ToList();
        if (rows.Count == 0) return null;
        var show = TitleRow.Show(rows);
        // As certain as its least certain season. One that is not out yet says nothing.
        show.MatchConfidence = SeasonGroups.ConfidenceOf([.. rows.Where(r => r.TotalSize > 0)]);
        return show;
    }

    /// <summary>All rows of the same show or movie, or the title alone.</summary>
    public static List<MatchedMediaEntry> ShowOf(IEnumerable<MatchedMediaEntry> titles, MatchedMediaEntry entry)
    {
        var key = entry.StableKey;
        return TitleKeys.IsShowKey(key) || TitleKeys.IsMovieKey(key) && entry.IsVersion ? titles.Where(t => t.StableKey == key).ToList() : [entry];
    }
}
