using Statsarr.Data;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Dashboard;

public class DifferentIdTests
{
    [Fact]
    public async Task ListsATitleOnceWhenPlexHasAnotherIdThanRadarrOrSonarr()
    {
        using var factory = TestDbContextFactory.CreateSqlite();
        using (var db = factory.CreateDbContext())
        {
            var config = db.AppConfigs.Single();
            (config.PlexUrl, config.PlexMachineId) = ("http://192.168.1.10:32400", "server");
            var (sonarr, radarr) = (new SonarrInstance { Name = "sonarr", Url = "http://a", ApiKey = "x" }, new RadarrInstance { Name = "radarr", Url = "http://a", ApiKey = "x" });
            SonarrSeriesRecord Series(string title, int tvdb) => new() { Title = title, TvdbId = tvdb, SonarrSeriesId = tvdb, SonarrInstance = sonarr };
            RadarrMovieRecord Movie(string title, int tmdb) => new() { Title = title, TmdbId = tmdb, RadarrMovieId = tmdb, RadarrInstance = radarr };
            PlexEpisodeRecord Episode(string show, int season) => new() { PlexKey = $"{show}{season}", ShowPlexKey = show, Title = "x", SeasonNumber = season, EpisodeNumber = 1, LibraryKey = "2" };
            PlexMovieRecord InPlex(string key, int? tmdb) => new() { PlexKey = key, Title = key, TmdbId = tmdb, LibraryKey = "1" };
            var (other, same) = (Series("Other show", 7), Series("Same show", 8));
            var (wrong, right, unknown) = (Movie("Wrong movie", 1), Movie("Right movie", 2), Movie("Unknown movie", 3));
            PlexEpisodeRecord[] episodes = [Episode("s1", 1), Episode("s1", 2), Episode("s2", 1)];
            PlexMovieRecord[] movies = [InPlex("m1", 9), InPlex("m2", 2), InPlex("m3", null)];
            db.AddRange(other, same, wrong, right, unknown);
            db.AddRange(episodes);
            db.AddRange(movies);
            db.SaveChanges();
            db.Titles.AddRange(
                new() { FileName = "a", SonarrSeriesId = other.Id, PlexShowTvdbId = 5, PlexEpisodeId = episodes[0].Id },
                new() { FileName = "b", SonarrSeriesId = other.Id, PlexShowTvdbId = 5, PlexEpisodeId = episodes[1].Id },
                new() { FileName = "c", SonarrSeriesId = same.Id, PlexShowTvdbId = 8, PlexEpisodeId = episodes[2].Id },
                new() { FileName = "d", RadarrMovieId = wrong.Id, PlexMovieId = movies[0].Id },
                new() { FileName = "e", RadarrMovieId = right.Id, PlexMovieId = movies[1].Id },
                new() { FileName = "f", RadarrMovieId = unknown.Id, PlexMovieId = movies[2].Id });
            db.SaveChanges();
        }

        var found = await DifferentId.LoadAsync(factory);

        Assert.Equal([("Other show", "tvdb:7", "5", "7", "Sonarr"), ("Wrong movie", "tmdb:1", "9", "1", "Radarr")],
            found.Select(d => (d.Title, d.Key, d.InPlex.Id, d.InApp.Id, d.InApp.Name)));
        Assert.EndsWith("/series/5", found[0].InPlex.Url);
        Assert.EndsWith("/movie/9", found[1].InPlex.Url);
        Assert.EndsWith("%2Flibrary%2Fmetadata%2Fs1", found[0].Url);
    }
}
