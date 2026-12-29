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
/// <param name="HasOthers">Deleting it also takes away seasons that are not marked.</param>
public record DeletePlace(string App, string Name, string Detail, string? Url, bool HasOthers = false)
{
    /// <summary>The app of the files on the disk, which no link opens.</summary>
    public const string Files = "Files";

    // What to ask the app to see whether it is deleted.
    public int InstanceId { get; init; }
    /// <summary>The movie or show as Statsarr stores it.</summary>
    public int RecordId { get; init; }
    /// <summary>The hash of a torrent, the key of a title in Plex, or what Plex calls the files on the disk.</summary>
    public string Key { get; init; } = "";
    /// <summary>One per line: the episodes in Sonarr, or the paths in Plex or on the disk.</summary>
    public string Parts { get; init; } = "";
    public bool IsWhole { get; init; }
}

/// <summary>Loads the addresses that links to the other apps are made of.</summary>
public class AppLinkService(IDbContextFactory<AppDbContext> factory)
{
    public async Task<AppLinks> GetAsync(CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        return new AppLinks(
            await db.AppConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == 1, ct) ?? new AppConfig(),
            await db.RadarrInstances.AsNoTracking().ToListAsync(ct),
            await db.SonarrInstances.AsNoTracking().ToListAsync(ct),
            await db.QbittorrentInstances.AsNoTracking().ToListAsync(ct));
    }

    /// <summary>Everywhere to delete a title of the dashboard, looked up in the current matches.</summary>
    public Task<List<DeletePlace>> WhereToDeleteAsync(CleanupItem item, IReadOnlyCollection<MatchedMediaEntry> matches, CancellationToken ct = default)
    {
        var key = item.Row.StableKey;
        var names = item.Parts.Select(p => p.FileName).ToHashSet();
        var title = matches.Where(m => RetentionPolicyService.Keys(m).First() == key).ToList();
        var rows = title.Where(m => names.Contains(m.FileName)).ToList();
        var others = title.Where(m => m.IsDownloaded && !rows.Contains(m)).ToList();
        return WhereToDeleteAsync(rows, others.Where(m => m.RetentionPolicy != RetentionPolicyType.Delete).ToList(), others.Count == 0, ct);
    }

    /// <summary>Everywhere to delete these rows: Radarr or Sonarr, each torrent, and Plex for what the first two don't have.</summary>
    /// <param name="rows">The rows to delete.</param>
    /// <param name="others">Rows of the same title that stay.</param>
    /// <param name="whole">The whole show or movie goes, so also from an instance that has no file of it and could download it again.</param>
    public async Task<List<DeletePlace>> WhereToDeleteAsync(IReadOnlyCollection<MatchedMediaEntry> rows, IReadOnlyCollection<MatchedMediaEntry> others, bool whole, CancellationToken ct = default)
    {
        var links = await GetAsync(ct);
        using var db = await factory.CreateDbContextAsync(ct);
        var parts = Parts(rows);
        var places = new List<DeletePlace>();

        var movieIds = parts.Select(p => p.RadarrMovie?.Id).OfType<int>().ToHashSet();
        var movies = await db.RadarrMovieRecords.AsNoTracking().Include(m => m.RadarrInstance).Where(m => movieIds.Contains(m.Id)).ToListAsync(ct);
        if (whole)
        {
            var tmdbIds = movies.Select(m => m.TmdbId).Where(id => id > 0).ToHashSet();
            movies = movies.Concat(await db.RadarrMovieRecords.AsNoTracking().Include(m => m.RadarrInstance).Where(m => tmdbIds.Contains(m.TmdbId)).ToListAsync(ct)).DistinctBy(m => m.Id).ToList();
        }
        places.AddRange(movies.OrderBy(m => m.RadarrInstanceId).Select(m => new DeletePlace("Radarr", m.RadarrInstance?.Name ?? "Radarr", m.FilePath == null ? "No file" : "", links.Radarr(m)) { InstanceId = m.RadarrInstanceId, RecordId = m.Id }));

        var seriesIds = parts.Select(p => p.SonarrSeries?.Id ?? p.SonarrEpisode?.SonarrSeriesRecordId).OfType<int>().ToHashSet();
        var series = await db.SonarrSeriesRecords.AsNoTracking().Include(s => s.SonarrInstance).Where(s => seriesIds.Contains(s.Id)).ToListAsync(ct);
        if (whole)
        {
            var tvdbIds = series.Select(s => s.TvdbId).Where(id => id > 0).ToHashSet();
            series = series.Concat(await db.SonarrSeriesRecords.AsNoTracking().Include(s => s.SonarrInstance).Where(s => tvdbIds.Contains(s.TvdbId)).ToListAsync(ct)).DistinctBy(s => s.Id).ToList();
        }
        var seasons = rows.Select(TitleRow.SeasonOf).OfType<int>().Distinct().Order().ToList();
        var which = whole ? "Whole show" : seasons.Count == 0 ? "" : $"Only {(seasons.Count == 1 ? "season" : "seasons")} {string.Join(", ", seasons)}";
        places.AddRange(series.OrderBy(s => s.SonarrInstanceId).Select(s => new DeletePlace("Sonarr", s.SonarrInstance?.Name ?? "Sonarr", which, links.Sonarr(s))
        {
            InstanceId = s.SonarrInstanceId, RecordId = s.Id, IsWhole = whole,
            Parts = whole ? "" : string.Join("\n", parts.SelectMany(p => p.AdditionalSonarrEpisodes.Append(p.SonarrEpisode).Append(p.SonarrEpisode2)).OfType<SonarrEpisodeRecord>()
                .Where(e => e.SonarrSeriesRecordId == s.Id).Select(e => e.SonarrEpisodeId).Distinct().Order())
        }));

        var qbit = await db.QbittorrentInstances.AsNoTracking().ToDictionaryAsync(i => i.Id, i => i.Name, ct);
        var kept = AppLinks.Torrents(Parts(others)).Select(t => (t.QbittorrentInstanceId, t.Hash)).ToHashSet();
        places.AddRange(AppLinks.Torrents(parts).Select(t => new DeletePlace("qBittorrent", t.Name,
            string.Join(" · ", new[] { qbit.GetValueOrDefault(t.QbittorrentInstanceId), t.Category, QbittorrentState.Label(t.State) }.Where(text => !string.IsNullOrEmpty(text))),
            links.Qbittorrent(t), kept.Contains((t.QbittorrentInstanceId, t.Hash))) { InstanceId = t.QbittorrentInstanceId, Key = t.Hash }));

        // Radarr and Sonarr delete the file that Plex shows.
        var onlyInPlex = Parts(rows.Where(r => Parts([r]).All(p => p.RadarrMovie == null && p.SonarrSeries == null && p.SonarrEpisode == null)));
        var plex = onlyInPlex.Select(p => (Key: p.PlexMovie?.PlexKey ?? p.PlexEpisode?.ShowPlexKey, IsMovie: p.PlexMovie != null)).Where(p => !string.IsNullOrEmpty(p.Key)).Distinct();
        places.AddRange(plex.Select(p => new DeletePlace("Plex", "Plex", !p.IsMovie ? which : whole ? "" : "Only this version", links.Plex(p.Key))
        {
            Key = p.Key!,
            Parts = string.Join("\n", onlyInPlex.Where(o => (o.PlexMovie?.PlexKey ?? o.PlexEpisode?.ShowPlexKey) == p.Key).Select(o => o.PlexFile?.FilePath ?? o.PlexEpisodeFile?.FilePath)
                .Where(path => !string.IsNullOrEmpty(path)).Distinct().Order())
        }));

        // The apps above delete them. Afterwards this says whether they did.
        var (paths, inPlex) = await AllocationVerifier.PathsAsync(db, rows, others, ct);
        if (paths.Count > 0) places.Add(new DeletePlace(DeletePlace.Files, "Files on the disk", "", null) { Parts = string.Join("\n", paths), Key = string.Join("\n", inPlex) });
        return places;
    }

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
    public IReadOnlyCollection<AppLink> For(MatchedMediaEntry entry)
    {
        var parts = entry.GroupedEntries.Append(entry).ToList();
        var plexKey = entry.PlexMovie?.PlexKey ?? (entry.IsSeasonGroup ? entry.PlexEpisode?.ShowPlexKey : entry.PlexEpisode?.PlexKey);
        var links = new List<(string Name, string? Url, TorrentLink? Torrent)>
        {
            ("Plex", Plex(plexKey), null),
            ("Radarr", Radarr(entry.RadarrMovie), null),
            ("Sonarr", Sonarr(parts.Select(p => p.SonarrSeries ?? p.SonarrEpisode?.Series).FirstOrDefault(s => s != null)), null)
        };
        var torrents = TorrentLinks([entry]);
        if (torrents.Count == 1) links.Add(("qBittorrent", torrents[0].Url, null));
        links.Add(("Tautulli", Tautulli(plexKey), null));
        links.Add(("Seer", Seer(entry.SeerRequest), null));
        // A season can have many, so they come after the apps.
        if (torrents.Count > 1) links.AddRange(torrents.Select(t => ($"qBittorrent: {t.Name} · {t.Detail}", t.Url, (TorrentLink?)t)));
        return links.Where(l => l.Url != null).Select(l => new AppLink(l.Name, l.Url!, l.Torrent)).ToList();
    }

    public static List<TorrentRecord> Torrents(IEnumerable<MatchedMediaEntry> parts) => parts.SelectMany(p => p.LinkedTorrents.Prepend(p.Torrent)).OfType<TorrentRecord>()
        .DistinctBy(t => (t.QbittorrentInstanceId, t.Hash)).OrderBy(t => t.Name).ToList();

    /// <summary>Every torrent of these rows.</summary>
    public List<TorrentLink> TorrentLinks(IEnumerable<MatchedMediaEntry> rows)
    {
        var torrents = TorrentLabels.Of(Torrents(rows.SelectMany(r => r.GroupedEntries.Append(r))));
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
