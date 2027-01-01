using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>A title that has another ID in Plex than in Radarr or Sonarr, so one of them can be wrong.</summary>
/// <param name="Url">Its page in Plex, where its match is fixed, when the browser can open it.</param>
public record DifferentId(string Title, string Key, SiteId InPlex, SiteId InApp, string? Url)
{
    public static async Task<List<DifferentId>> LoadAsync(IDbContextFactory<AppDbContext> factory)
    {
        using var db = await factory.CreateDbContextAsync();
        var shows = await (from title in db.Titles
            join series in db.SonarrSeriesRecords on title.SonarrSeriesId equals series.Id
            join episode in db.PlexEpisodeRecords on title.PlexEpisodeId equals episode.Id
            where series.TvdbId > 0 && title.PlexShowTvdbId > 0 && series.TvdbId != title.PlexShowTvdbId
            select new { series.Title, InApp = series.TvdbId, InPlex = title.PlexShowTvdbId!.Value, PlexKey = episode.ShowPlexKey }).Distinct().ToListAsync();
        var movies = await (from title in db.Titles
            join movie in db.RadarrMovieRecords on title.RadarrMovieId equals movie.Id
            join plex in db.PlexMovieRecords on title.PlexMovieId equals plex.Id
            where movie.TmdbId > 0 && plex.TmdbId > 0 && movie.TmdbId != plex.TmdbId
            select new { movie.Title, movie.Year, InApp = movie.TmdbId, InPlex = plex.TmdbId!.Value, plex.PlexKey }).Distinct().ToListAsync();
        if (shows.Count + movies.Count == 0) return [];

        var (links, names) = (await AppLinkService.LoadAsync(factory), await MovieNames.LoadAsync(db));
        // Two instances can have the same title.
        return [.. shows.DistinctBy(s => (s.PlexKey, s.InApp))
            .Select(s => new DifferentId(s.Title, $"tvdb:{s.InApp}", SiteId.Tvdb("Plex", s.InPlex, false), SiteId.Tvdb("Sonarr", s.InApp, false), links.Plex(s.PlexKey)))
            .Concat(movies.DistinctBy(m => (m.PlexKey, m.InApp))
                .Select(m => new DifferentId(names.Of(m.Title, m.Year), $"tmdb:{m.InApp}", SiteId.Tmdb("Plex", m.InPlex, true), SiteId.Tmdb("Radarr", m.InApp, true), links.Plex(m.PlexKey))))
            .OrderBy(d => d.Title, StringComparer.CurrentCultureIgnoreCase)];
    }
}
