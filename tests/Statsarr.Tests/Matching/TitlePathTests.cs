using Xunit;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;

namespace Statsarr.Tests.Matching;

public class TitlePathTests
{
    // Plex has /data/media as /data, and the second qBittorrent has /data/torrents_2 as /data/torrents.
    private static readonly AppFolders Folders = AppFolders.Learn(
        [AppPath.Plex("/data/x/Up/up.mkv"), AppPath.Radarr(1, "/data/media/x/Up/up.mkv"), AppPath.Sonarr(1, "/data/media/x/Up/up.mkv"), AppPath.Torrent(1, "/data/torrents", "One/1.mkv"), AppPath.Torrent(2, "/data/torrents", "Two/2.mkv")],
        [("/data/media/x/Up/up.mkv", 1), ("/data/torrents/One/1.mkv", 1), ("/data/torrents_2/Two/2.mkv", 1)]);

    private static TorrentRecord Torrent(int client, string hash, string path) => new() { QbittorrentInstanceId = client, Hash = hash, SavePath = "/data/torrents/movies", ContentPath = $"/data/torrents/movies/{path}" };
    private static string[] Of(MatchedMediaEntry entry) => [.. TitlePath.Of(entry, Folders).Select(p => $"{p.Path}: {string.Join(", ", p.Apps.Select(a => $"{a.App} {a.Path}"))}")];

    [Fact]
    public void EachNameOfAFileIsListedOnceWithItsApps()
    {
        var own = Torrent(2, "a", "Up.Release");
        var movie = new MatchedMediaEntry
        {
            FileName = "up.mkv", PlexFile = new() { FilePath = "/data/movies/Up/up.mkv" }, RadarrMovie = new() { RadarrInstanceId = 1, FilePath = "/data/media/movies/Up/up.mkv" },
            Torrent = own, TorrentFile = new() { TorrentHash = "a", Name = "Up.Release/up.mkv" }, LinkedTorrents = [own, Torrent(1, "b", "up.mkv"), Torrent(3, "c", "other.mkv")]
        };

        Assert.Equal(
        [
            "/data/media/movies/Up/up.mkv: Plex /data/movies/Up/up.mkv, Radarr /data/media/movies/Up/up.mkv",
            "/data/torrents_2/movies/Up.Release/up.mkv: qBittorrent /data/torrents/movies/Up.Release/up.mkv",
            "/data/torrents/movies/up.mkv: qBittorrent /data/torrents/movies/up.mkv",
            // Nothing is known about the third one, so its own path is shown.
            "/data/torrents/movies/other.mkv: qBittorrent /data/torrents/movies/other.mkv"
        ], Of(movie));
    }

    [Fact]
    public void ASeasonIsAFolder()
    {
        MatchedMediaEntry Episode(int n) => new()
        {
            FileName = $"{n}.mkv", PlexEpisodeFile = new() { FilePath = $"/data/tv/Show/Season 01/{n}.mkv" }, LinkedTorrents = [Torrent(1, $"{n}", $"Show.S01E0{n}")],
            SonarrEpisode = new() { FilePath = $"/data/media/tv/Show/Season 01/{n}.mkv", Series = new() { SonarrInstanceId = 1 } }
        };

        Assert.Equal(["/data/media/tv/Show/Season 01: Plex /data/tv/Show/Season 01, Sonarr /data/media/tv/Show/Season 01", "/data/torrents/movies: qBittorrent /data/torrents/movies"],
            Of(new() { IsSeasonGroup = true, GroupedEntries = [.. Enumerable.Range(1, 4).Select(Episode)] }));
    }
}
