using System.Net;
using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

public record AppLink(string Name, string Url);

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

    public IReadOnlyCollection<AppLink> PlexApps => _plex == null ? [] : [new("Plex", $"{_plex}/web/index.html")];
    public IReadOnlyCollection<AppLink> RadarrApps => _radarr.Values;
    public IReadOnlyCollection<AppLink> SonarrApps => _sonarr.Values;
    public IReadOnlyCollection<AppLink> QbittorrentApps => _qbit.Values;

    /// <summary>Every app that has this title, and each of its torrents.</summary>
    public IReadOnlyCollection<AppLink> For(MatchedMediaEntry entry)
    {
        var parts = entry.GroupedEntries.Append(entry).ToList();
        var plexKey = entry.PlexMovie?.PlexKey ?? (entry.IsSeasonGroup ? entry.PlexEpisode?.ShowPlexKey : entry.PlexEpisode?.PlexKey);
        var links = new List<(string Name, string? Url)>
        {
            ("Plex", Plex(plexKey)),
            ("Radarr", Radarr(entry.RadarrMovie)),
            ("Sonarr", Sonarr(parts.Select(p => p.SonarrSeries ?? p.SonarrEpisode?.Series).FirstOrDefault(s => s != null)))
        };
        var torrents = parts.SelectMany(p => p.LinkedTorrents.Prepend(p.Torrent)).OfType<TorrentRecord>()
            .DistinctBy(t => (t.QbittorrentInstanceId, t.Hash)).OrderBy(t => t.Name).ToList();
        links.AddRange(torrents.Select(t => (torrents.Count == 1 ? "qBittorrent" : $"qBittorrent: {Describe(t)}", Qbittorrent(t))));
        links.Add(("Tautulli", Tautulli(plexKey)));
        links.Add(("Seer", Seer(entry.SeerRequest)));
        return links.Where(l => l.Url != null).Select(l => new AppLink(l.Name, l.Url!)).ToList();
    }

    // Cross-seeds often share the same name.
    private string Describe(TorrentRecord torrent) => string.Join(" · ", new[]
    {
        torrent.Name, _qbit.GetValueOrDefault(torrent.QbittorrentInstanceId)?.Name, torrent.Category, QbittorrentState.Label(torrent.State)
    }.Where(text => !string.IsNullOrEmpty(text)));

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
