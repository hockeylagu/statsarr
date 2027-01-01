using System.Net;
using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <param name="Name">The app, and for one of several torrents also which one.</param>
/// <param name="Torrent">Set when the menu lists several torrents.</param>
public record AppLink(string Name, string Url, TorrentLink? Torrent = null);

/// <param name="Detail">The instance, category and state, because cross-seeds often share one name.</param>
/// <param name="Url">Null when the browser can't open qBittorrent.</param>
/// <param name="Label">What tells it apart from the other torrents of the title, for a menu.</param>
/// <param name="Facts">What the label does not say yet.</param>
public record TorrentLink(string Name, string Detail, string? Url, string Label = "", string Facts = "");

/// <summary>Where a title has to be deleted. <paramref name="Url"/> is null when the browser can't open that app.</summary>
/// <param name="HasOthers">Deleting it also takes away seasons or other titles that are not marked.</param>
/// <remarks>Two of them are equal when they are the same title in the same app. <see cref="DeletesSameAs"/> says whether they also delete the same.</remarks>
public sealed record DeletePlace(string App, string Name, string Detail, string? Url, bool HasOthers = false)
{
    /// <summary>The app of the files on the disk, which no link opens.</summary>
    public const string Files = "Files";

    // What to ask the app to see whether it is deleted.
    public int InstanceId { get; init; }
    /// <summary>The movie or show as Statsarr stores it.</summary>
    public int RecordId { get; init; }
    /// <summary>The hash of a torrent, or the key of a title in Plex.</summary>
    public string Key { get; init; } = "";
    /// <summary>The whole movie or show, with its folder.</summary>
    public bool IsWhole { get; init; }
    /// <summary>The episodes to delete by their numbers in Sonarr, when it is not the whole show.</summary>
    public IReadOnlyList<int> Episodes { get; init; } = [];
    /// <summary>The files it had when it was listed, by their numbers in Radarr or Sonarr. With another one now, nothing is deleted.</summary>
    public IReadOnlyList<int> FileIds { get; init; } = [];
    /// <summary>The paths of the files in Plex.</summary>
    public IReadOnlyList<string> InPlex { get; init; } = [];
    /// <summary>The files that a scan found on the disk.</summary>
    public IReadOnlyList<string> OnDisk { get; init; } = [];
    /// <summary>The files it deletes on the disk, or what that app calls them when that is not known.</summary>
    public IReadOnlyList<string> Contents { get; init; } = [];
    /// <summary>The folder it deletes with everything in it.</summary>
    public string? Folder { get; init; }
    /// <summary>The folders of these files on the disk, and what the app calls them.</summary>
    public IReadOnlyList<(string Disk, string InApp)> FolderNames { get; init; } = [];
    /// <summary>The other torrents that use the files of this one.</summary>
    public IReadOnlyList<string> SharedWith { get; init; } = [];
    public string TorrentKey => TorrentContent.KeyOf(InstanceId, Key);
    /// <summary>A torrent that still seeds or downloads.</summary>
    public bool IsInUse { get; init; }
    /// <summary>A torrent with a label that says to keep it.</summary>
    public bool IsKept { get; init; }

    public bool Equals(DeletePlace? other) => other != null && (App, InstanceId, RecordId, Key) == (other.App, other.InstanceId, other.RecordId, other.Key);
    public override int GetHashCode() => HashCode.Combine(App, InstanceId, RecordId, Key);

    /// <summary>Deleting it there still takes the same episodes and files, in any order, and nothing of another title that <paramref name="seen"/> did not say.</summary>
    public bool DeletesSameAs(DeletePlace seen) => Equals(seen) && (IsWhole, HasOthers) == (seen.IsWhole, seen.HasOthers)
        && Episodes.ToHashSet().SetEquals(seen.Episodes) && FileIds.ToHashSet().SetEquals(seen.FileIds);

    /// <summary>It seeds again or has a label to keep it, and did not when it was <paramref name="seen"/>.</summary>
    public bool HasToStaySince(DeletePlace seen) => IsInUse && !seen.IsInUse || IsKept && !seen.IsKept;

    /// <summary>Statsarr can delete it there. Plex and the disk are only checked.</summary>
    public bool CanDelete => App is "Radarr" or "Sonarr" or "qBittorrent";
    /// <summary>Chosen to start with. A torrent in use or to keep, or one with more than this title, is up to the person.</summary>
    public bool IsSuggested => CanDelete && !IsInUse && !IsKept && !HasOthers;
}

/// <summary>Loads the addresses that links to the other apps are made of.</summary>
public class AppLinkService(IDbContextFactory<AppDbContext> factory, AppPaths appPaths, DeletionRuleOptions rules)
{
    public Task<AppLinks> GetAsync(CancellationToken ct = default) => LoadAsync(factory, ct);

    public static async Task<AppLinks> LoadAsync(IDbContextFactory<AppDbContext> factory, CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        return new AppLinks(
            await db.AppConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == 1, ct) ?? new AppConfig(),
            await db.RadarrInstances.AsNoTracking().ToListAsync(ct),
            await db.SonarrInstances.AsNoTracking().ToListAsync(ct),
            await db.QbittorrentInstances.AsNoTracking().ToListAsync(ct));
    }

    /// <summary>Everywhere to delete a title of the dashboard, looked up in the current matches.</summary>
    public Task<List<DeletePlace>> WhereToDeleteAsync(CleanupItem item, IReadOnlyCollection<MatchedMediaEntry> matches, CancellationToken ct = default) =>
        WhereToDeleteAsync(item.Row.StableKey, item.Parts.Select(p => p.FileName).ToHashSet(), false, matches, ct);

    /// <param name="names">The files or seasons of the title with this <paramref name="key"/> to delete. Those that are not marked any more stay.</param>
    /// <param name="onlyThese">The title stays, also when it has nothing else.</param>
    public Task<List<DeletePlace>> WhereToDeleteAsync(string key, IReadOnlySet<string> names, bool onlyThese, IReadOnlyCollection<MatchedMediaEntry> matches, CancellationToken ct = default)
    {
        var title = matches.Where(m => m.StableKey == key).ToList();
        var rows = title.Where(m => names.Contains(m.FileName) && m.RetentionPolicy == RetentionPolicyType.Delete).ToList();
        var others = title.Where(m => m.IsDownloaded && !rows.Contains(m)).ToList();
        return rows.Count == 0 ? Task.FromResult(new List<DeletePlace>()) : WhereToDeleteAsync(rows, others.Where(m => m.RetentionPolicy != RetentionPolicyType.Delete).ToList(), !onlyThese && others.Count == 0, matches, ct);
    }

    /// <summary>Everywhere to delete these rows: Radarr or Sonarr, each torrent, and Plex for what the first two don't have.</summary>
    /// <param name="rows">The rows to delete.</param>
    /// <param name="others">Rows of the same title that stay.</param>
    /// <param name="whole">The whole show or movie goes, so also from an instance that has no file of it and could download it again.</param>
    /// <param name="matches">Every title, because a torrent can also hold others.</param>
    public async Task<List<DeletePlace>> WhereToDeleteAsync(IReadOnlyCollection<MatchedMediaEntry> rows, IReadOnlyCollection<MatchedMediaEntry> others, bool whole, IReadOnlyCollection<MatchedMediaEntry> matches, CancellationToken ct = default)
    {
        var (links, folders) = (await GetAsync(ct), await appPaths.GetAsync(ct));
        using var db = await factory.CreateDbContextAsync(ct);
        var parts = Parts(rows);
        var places = new List<DeletePlace>();

        var movieIds = parts.Select(p => p.RadarrMovie?.Id).OfType<int>().ToHashSet();
        var movies = await db.RadarrMovieRecords.AsNoTracking().Include(m => m.RadarrInstance).Where(m => movieIds.Contains(m.Id)).ToListAsync(ct);
        // Radarr knows one file of a movie. When that is another version than these, it is not the place to delete them.
        // A row that only Radarr knows has the name of the folder.
        if (!whole)
        {
            var names = parts.Select(p => p.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            movies.RemoveAll(m => m.FilePath == null || !names.Contains(NameOf(m.FilePath)) && !names.Contains(NameOf(m.Path.TrimEnd('/', '\\'))));
        }
        var inRadarr = movies.Select(m => m.Id).ToHashSet();
        if (whole)
        {
            var tmdbIds = movies.Select(m => m.TmdbId).Where(id => id > 0).ToHashSet();
            movies = movies.Concat(await db.RadarrMovieRecords.AsNoTracking().Include(m => m.RadarrInstance).Where(m => tmdbIds.Contains(m.TmdbId)).ToListAsync(ct)).DistinctBy(m => m.Id).ToList();
        }
        places.AddRange(movies.OrderBy(m => m.RadarrInstanceId).Select(m => WithFiles(new DeletePlace("Radarr", m.RadarrInstance?.Name ?? "Radarr", m.FilePath == null ? "No file" : "", links.Radarr(m)) { InstanceId = m.RadarrInstanceId, RecordId = m.Id, IsWhole = whole, FileIds = m.FileId is { } file ? [file] : [] },
            folders, whole ? AppPath.Radarr(m.RadarrInstanceId, m.Path) : null, m.FilePath == null ? [] : [AppPath.Radarr(m.RadarrInstanceId, m.FilePath)])));

        var seriesIds = parts.Select(p => p.SonarrSeries?.Id ?? p.SonarrEpisode?.SonarrSeriesRecordId).OfType<int>().ToHashSet();
        var series = await db.SonarrSeriesRecords.AsNoTracking().Include(s => s.SonarrInstance).Where(s => seriesIds.Contains(s.Id)).ToListAsync(ct);
        if (whole)
        {
            var tvdbIds = series.Select(s => s.TvdbId).Where(id => id > 0).ToHashSet();
            series = series.Concat(await db.SonarrSeriesRecords.AsNoTracking().Include(s => s.SonarrInstance).Where(s => tvdbIds.Contains(s.TvdbId)).ToListAsync(ct)).DistinctBy(s => s.Id).ToList();
        }
        var seasons = rows.Select(TitleRow.SeasonOf).OfType<int>().Distinct().Order().ToList();
        var which = whole ? "Whole show" : seasons.Count == 0 ? "" : $"Only {(seasons.Count == 1 ? "season" : "seasons")} {string.Join(", ", seasons)}";
        // An episode that also belongs to a row that stays, stays.
        var staying = Episodes(Parts(others)).Select(e => (e.SonarrSeriesRecordId, e.SonarrEpisodeId)).ToHashSet();
        var going = Episodes(parts).Where(e => !staying.Contains((e.SonarrSeriesRecordId, e.SonarrEpisodeId))).Select(e => (e.SonarrSeriesRecordId, e.SonarrEpisodeId)).ToHashSet();
        var listedIds = series.Select(s => s.Id).ToList();
        var known = await db.SonarrEpisodeRecords.AsNoTracking().Where(e => listedIds.Contains(e.SonarrSeriesRecordId)).ToListAsync(ct);
        places.AddRange(series.OrderBy(s => s.SonarrInstanceId).Select(s => WithFiles(new DeletePlace("Sonarr", s.SonarrInstance?.Name ?? "Sonarr", which, links.Sonarr(s))
        {
            InstanceId = s.SonarrInstanceId, RecordId = s.Id, IsWhole = whole,
            Episodes = whole ? [] : [.. going.Where(e => e.SonarrSeriesRecordId == s.Id).Select(e => e.SonarrEpisodeId).Order()],
            FileIds = [.. known.Where(e => e.SonarrSeriesRecordId == s.Id && (whole || going.Contains((s.Id, e.SonarrEpisodeId)))).Select(e => e.FileId).OfType<int>().Distinct().Order()]
        }, folders, whole ? AppPath.Sonarr(s.SonarrInstanceId, s.Path) : null,
                known.Where(e => e.SonarrSeriesRecordId == s.Id && (whole || going.Contains((s.Id, e.SonarrEpisodeId)))).Select(e => e.FilePath).OfType<string>().Select(path => AppPath.Sonarr(s.SonarrInstanceId, path)))));

        var qbit = await db.QbittorrentInstances.AsNoTracking().ToDictionaryAsync(i => i.Id, i => i.Name, ct);
        var keys = rows.Select(r => TitleKeys.Of(r).First()).ToHashSet();
        var otherTitles = matches.Where(m => m.RetentionPolicy != RetentionPolicyType.Delete && !keys.Contains(TitleKeys.Of(m).First()));
        var kept = AppLinks.Torrents(Parts(others.Concat(otherTitles))).Select(t => (t.QbittorrentInstanceId, t.Hash)).ToHashSet();
        var torrents = AppLinks.Torrents(parts).ToList();
        var hashes = torrents.Select(t => t.Hash).ToHashSet();
        var contents = (await db.TorrentFileRecords.AsNoTracking().Where(f => hashes.Contains(f.TorrentHash)).Select(f => new { f.TorrentHash, f.TorrentRecord.QbittorrentInstanceId, f.Name }).ToListAsync(ct))
            .ToLookup(f => (f.QbittorrentInstanceId, f.TorrentHash), f => f.Name);
        var stored = torrents.Count == 0 ? [] : await SharedFiles.StoredAsync(db, hashes, ct);
        var ownKeys = torrents.Select(t => TorrentContent.KeyOf(t.QbittorrentInstanceId, t.Hash)).ToHashSet();
        var sharing = await SharedFiles.FindAsync(db, folders, [.. stored.Where(t => ownKeys.Contains(t.Key))], stored, ct);
        places.AddRange(torrents.Select(t => WithFiles(new DeletePlace("qBittorrent", t.Name,
            string.Join(" · ", new[] { qbit.GetValueOrDefault(t.QbittorrentInstanceId), t.Category, QbittorrentState.Label(t.State), rules.KeepLabelOf(t) is { } label && !t.Category.StartsWith(label, StringComparison.OrdinalIgnoreCase) ? label : null }.Where(text => !string.IsNullOrEmpty(text))),
            links.Qbittorrent(t), kept.Contains((t.QbittorrentInstanceId, t.Hash))) { InstanceId = t.QbittorrentInstanceId, Key = t.Hash, IsInUse = t.IsInUse, IsKept = rules.KeepLabelOf(t) != null, SharedWith = [.. sharing.GetValueOrDefault(TorrentContent.KeyOf(t.QbittorrentInstanceId, t.Hash), []).Order()] },
            folders, null, contents[(t.QbittorrentInstanceId, t.Hash)].Select(name => AppPath.Torrent(t, name)))));

        // Radarr and Sonarr delete the file that Plex shows.
        var onlyInPlex = Parts(rows.Where(r => Parts([r]).All(p => (p.RadarrMovie == null || !inRadarr.Contains(p.RadarrMovie.Id)) && p.SonarrSeries == null && p.SonarrEpisode == null)));
        var plex = onlyInPlex.Select(p => (Key: p.PlexMovie?.PlexKey ?? p.PlexEpisode?.ShowPlexKey, IsMovie: p.PlexMovie != null)).Where(p => !string.IsNullOrEmpty(p.Key)).Distinct();
        places.AddRange(plex.Select(p => new DeletePlace("Plex", "Plex", !p.IsMovie ? which : whole ? "" : "Only this version", links.Plex(p.Key))
        {
            Key = p.Key!,
            InPlex = [.. onlyInPlex.Where(o => (o.PlexMovie?.PlexKey ?? o.PlexEpisode?.ShowPlexKey) == p.Key).Select(o => o.PlexFile?.FilePath ?? o.PlexEpisodeFile?.FilePath)
                .OfType<string>().Where(path => path != "").Distinct().Order()]
        }));

        // The apps above delete them. Afterwards this says whether they did.
        var (paths, inPlex) = await AllocationVerifier.PathsAsync(db, folders, rows, others, ct);
        if (paths.Count > 0) places.Add(new DeletePlace(DeletePlace.Files, "Files on the disk", "", null) { OnDisk = paths, InPlex = inPlex, FolderNames = NamesOf(folders, inPlex.Select(path => AppPath.Plex(path))) });
        return places;
    }

    private static IEnumerable<SonarrEpisodeRecord> Episodes(IEnumerable<MatchedMediaEntry> parts) =>
        parts.SelectMany(p => p.AdditionalSonarrEpisodes.Append(p.SonarrEpisode).Append(p.SonarrEpisode2)).OfType<SonarrEpisodeRecord>();

    private static DeletePlace WithFiles(DeletePlace place, AppFolders folders, AppPath? folder, IEnumerable<AppPath> files)
    {
        var all = files.ToList();
        return place with
        {
            Contents = [.. all.Select(folders.Name).Distinct().Order()],
            Folder = folder is { Path.Length: > 0 } whole ? folders.Name(whole).TrimEnd('/', '\\') : null,
            FolderNames = NamesOf(folders, all)
        };
    }

    private static List<(string Disk, string InApp)> NamesOf(AppFolders folders, IEnumerable<AppPath> files) => [.. files.Select(f => (ParentOf(folders.Name(f)), ParentOf(f.Path))).Distinct()];

    private static string ParentOf(string path) => path[..Math.Max(0, path.LastIndexOfAny(['/', '\\']))];

    // The app can run on another system than Statsarr.
    private static string NameOf(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    private static List<MatchedMediaEntry> Parts(IEnumerable<MatchedMediaEntry> rows) => rows.SelectMany(r => r.GroupedEntries.Append(r)).ToList();
}

/// <summary>
/// Addresses of titles in their own app, for the browser. Null when it can't be known, so no broken link is shown.
/// </summary>
public class AppLinks
{
    private readonly string? _plex, _plexServer, _tautulli, _seer;
    private readonly Dictionary<int, AppLink> _radarr, _sonarr, _qbit;

    public AppLinks(AppConfig config, IEnumerable<RadarrInstance> radarr, IEnumerable<SonarrInstance> sonarr, IEnumerable<QbittorrentInstance> qbit)
    {
        _plex = Base(config.PlexWebUrl, config.PlexUrl);
        _plexServer = config.PlexMachineId;
        _tautulli = Base(config.TautulliWebUrl, config.TautulliUrl);
        _seer = Base(config.SeerWebUrl, config.SeerUrl);
        _radarr = Instances(radarr.Select(i => (i.Id, i.Name, Base(i.WebUrl, i.Url))));
        _sonarr = Instances(sonarr.Select(i => (i.Id, i.Name, Base(i.WebUrl, i.Url))));
        _qbit = Instances(qbit.Select(i => (i.Id, i.Name, Base(i.WebUrl, i.Url))));
    }

    /// <summary>Every app that has this title, and each of its torrents.</summary>
    public IReadOnlyCollection<AppLink> For(TitleInfo entry)
    {
        var plexKey = entry.PlexMovie?.PlexKey ?? (entry.IsSeasonGroup ? entry.PlexEpisode?.ShowPlexKey : entry.PlexEpisode?.PlexKey);
        var links = new List<(string Name, string? Url, TorrentLink? Torrent)>
        {
            ("Plex", Plex(plexKey), null),
            ("Radarr", Radarr(entry.RadarrMovie), null),
            ("Sonarr", Sonarr(entry.AllSeries.FirstOrDefault()), null)
        };
        var torrents = TorrentLinks([entry]);
        if (torrents.Count == 1) links.Add(("qBittorrent", torrents[0].Url, null));
        links.Add(("Tautulli", Tautulli(plexKey), null));
        links.Add(("Seer", Seer(entry.SeerRequest), null));
        // A season can have many, so they come after the apps.
        if (torrents.Count > 1) links.AddRange(torrents.Select(t => ($"qBittorrent: {t.Name} · {t.Detail}", t.Url, (TorrentLink?)t)));
        return links.Where(l => l.Url != null).Select(l => new AppLink(l.Name, l.Url!, l.Torrent)).ToList();
    }

    /// <summary>The apps that have this title, without its torrents.</summary>
    public IReadOnlyCollection<AppLink> AppsOf(TitleInfo entry) => [.. For(entry).Where(a => a.Torrent == null && a.Name != "qBittorrent")];

    /// <summary>Every torrent of these titles and of their files, once.</summary>
    public static List<TorrentRecord> Torrents(IEnumerable<TitleInfo> titles) => titles.SelectMany(t => t.AllTorrents)
        .DistinctBy(t => (t.QbittorrentInstanceId, t.Hash)).OrderBy(t => t.Name).ToList();

    /// <summary>Every torrent of these rows.</summary>
    public List<TorrentLink> TorrentLinks(IEnumerable<TitleInfo> rows)
    {
        var torrents = TorrentLabels.Of(Torrents(rows));
        var instances = torrents.Select(t => t.Torrent.QbittorrentInstanceId).Distinct().Count();
        var categories = torrents.Select(t => t.Torrent.Category).Distinct().Count();
        return torrents.Select(t => TorrentLink(t.Torrent) with
        {
            Label = t.Label,
            Facts = string.Join(" · ", new[]
            {
                instances > 1 ? _qbit.GetValueOrDefault(t.Torrent.QbittorrentInstanceId)?.Name : null,
                categories > 1 && t.Label != t.Torrent.Category ? t.Torrent.Category : null, QbittorrentState.Label(t.Torrent.State),
                $"ratio {(t.Torrent.Ratio < 0 ? "∞" : t.Torrent.Ratio.ToString("N2"))}"
            }.Where(text => !string.IsNullOrEmpty(text)))
        }).ToList();
    }

    public TorrentLink TorrentLink(TorrentRecord torrent) => new(torrent.Name, string.Join(" · ", new[]
    {
        _qbit.GetValueOrDefault(torrent.QbittorrentInstanceId)?.Name, torrent.Category, QbittorrentState.Label(torrent.State)
    }.Where(text => !string.IsNullOrEmpty(text))), Qbittorrent(torrent));

    /// <summary>What someone called a qBittorrent.</summary>
    public string? QbittorrentName(int instance) => _qbit.GetValueOrDefault(instance)?.Name;

    /// <summary>A movie, show or episode.</summary>
    public string? Plex(string? key) => _plex == null || string.IsNullOrEmpty(_plexServer) || string.IsNullOrEmpty(key)
        ? null : $"{_plex}/web/index.html#!/server/{_plexServer}/details?key={Uri.EscapeDataString($"/library/metadata/{key}")}";

    public string? Radarr(RadarrMovieRecord? movie) => movie is { TmdbId: > 0 } && _radarr.TryGetValue(movie.RadarrInstanceId, out var app)
        ? $"{app.Url}/movie/{movie.TmdbId}" : null;

    public string? Sonarr(SonarrSeriesRecord? series) => !string.IsNullOrEmpty(series?.TitleSlug) && _sonarr.TryGetValue(series.SonarrInstanceId, out var app)
        ? $"{app.Url}/series/{Uri.EscapeDataString(series.TitleSlug)}" : null;

    /// <summary>Opens the torrent in VueTorrent. The default page of qBittorrent has no address per torrent and shows its list.</summary>
    public string? Qbittorrent(TorrentRecord? torrent) => torrent != null && _qbit.TryGetValue(torrent.QbittorrentInstanceId, out var app)
        ? $"{app.Url}/#/torrent/{torrent.Hash}" : null;

    public string? Tautulli(string? plexKey) => _tautulli == null || string.IsNullOrEmpty(plexKey)
        ? null : $"{_tautulli}/info?rating_key={Uri.EscapeDataString(plexKey)}";

    public string? Seer(SeerRequestRecord? request) => _seer != null && request is { TmdbId: > 0, MediaType: "movie" or "tv" }
        ? $"{_seer}/{request.MediaType}/{request.TmdbId}" : null;

    private static Dictionary<int, AppLink> Instances(IEnumerable<(int Id, string Name, string? Url)> instances) =>
        instances.Where(i => i.Url != null).ToDictionary(i => i.Id, i => new AppLink(i.Name, i.Url!));

    /// <summary>The address set for the browser, or else the one Statsarr uses when a browser can open it too.</summary>
    public static string? Base(string? webUrl, string? url)
    {
        if (!string.IsNullOrWhiteSpace(webUrl)) return Clean(webUrl)?.Url;
        return Clean(url) is { } own && OpensInBrowser(own.Host) ? own.Url : null;
    }

    /// <summary>The service has an address, but no browser can open it.</summary>
    public static bool NeedsWebAddress(string? webUrl, string? url) => !string.IsNullOrWhiteSpace(url) && ServiceUrl.Validate(url) == null && Base(webUrl, url) == null;

    // Containers call each other by names such as "radarr", which mean nothing outside Docker.
    private static bool OpensInBrowser(string host) => IPAddress.TryParse(host.Trim('[', ']'), out _)
        || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.Contains('.') && !host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase);

    private static (string Url, string Host)? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || ServiceUrl.Validate(value) != null) return null;
        var uri = new Uri(UrlHelper.EnsureScheme(value.Trim()));
        // Leaves out a user name and password written in the address.
        return (uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped).TrimEnd('/'), uri.Host);
    }
}
