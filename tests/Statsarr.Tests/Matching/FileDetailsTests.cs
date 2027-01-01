using Xunit;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Tests.Matching;

public class FileDetailsTests
{
    private static MatchedMediaEntry Episode(int number, string file, int minutes = 42, int bitrate = 4000, string audio = "eac3", string resolution = "1080") => new()
    {
        FileName = file, PlexEpisode = new() { PlexKey = $"{number}", SeasonNumber = 1, EpisodeNumber = number, Title = $"Title {number}" },
        PlexEpisodeFile = new() { FilePath = $"/tv/{file}", Size = 1000, Resolution = resolution, Duration = minutes * 60_000L, Bitrate = bitrate, VideoCodec = "hevc", AudioCodec = audio, Container = "mkv" },
        SonarrEpisode = new() { Id = number, SeasonNumber = 1, EpisodeNumber = number, Title = "Another spelling", AirDateUtc = new DateTime(2020, 1, number, 12, 0, 0, DateTimeKind.Utc), FilePath = $"/tv/{file}" }
    };

    [Fact]
    public void AMovieSaysWhatItsFileIs()
    {
        var files = FileDetails.Of(new()
        {
            FileName = "Up.2009.1080p.REMUX.mp4",
            PlexFile = new() { FilePath = "/movies/Up.mp4", Size = 5000, Resolution = "1080", Duration = 79 * 60_000L, Bitrate = 8568, VideoCodec = "h264", AudioCodec = "dca-ma", Container = "mp4" }
        })!;

        Assert.Equal((1, 5000, "1080p REMUX", "1 h 19 min"), (files.Count, files.Size, files.Quality, files.Length));
        Assert.Equal(("H.264", "DTS-HD MA", "8.6 Mbps", "MP4"), (files.Video, files.Audio, files.Bitrate, files.Container));
        Assert.Empty(files.Parts);
    }

    [Fact]
    public void ASeasonAddsItsEpisodesUpAndListsThem()
    {
        var season = new MatchedMediaEntry
        {
            IsSeasonGroup = true, SeasonNumber = 1,
            GroupedEntries =
            [
                Episode(3, "S01E03.720p.mkv", 44, 4200, "aac", "720"), Episode(1, "S01E01.1080p.mkv", 42, 3400), Episode(2, "S01E02.1080p.mkv", 43),
                // Only monitored, so it has no file to count.
                new() { FileName = "S01E04", SonarrEpisode = new() { Id = 4, EpisodeNumber = 4 } }
            ]
        };

        var files = FileDetails.Of(season)!;

        Assert.Equal((3, 3000, "1080p, 720p", "about 43 min each"), (files.Count, files.Size, files.Quality, files.Length));
        Assert.Equal(("H.265", "E-AC3, AAC", "3.4 to 4.2 Mbps"), (files.Video, files.Audio, files.Bitrate));
        Assert.Equal(["E01 · Title 1", "E02 · Title 2", "E03 · Title 3"], files.Parts.Select(p => p.Name));
        // Only the one that differs says its quality.
        Assert.Equal([null, null, "720p"], files.Parts.Select(p => p.Quality));
        Assert.Equal(1, files.Parts[0].Aired?.Day);
    }

    [Fact]
    public void AShowListsTheFilesOfEachSeason()
    {
        static MatchedMediaEntry In(int season, int number, string resolution = "1080")
        {
            var file = Episode(number, $"S{season:00}E{number:00}.mkv", resolution: resolution);
            (file.PlexEpisode!.SeasonNumber, file.SonarrEpisode!.SeasonNumber) = (season, season);
            return file;
        }

        var files = FileDetails.Of(new() { IsSeasonGroup = true, Seasons = 3, GroupedEntries = [In(2, 1), In(1, 2), In(1, 1), In(0, 1, "480"), In(3, 1)] })!;

        Assert.Equal((5, 5000), (files.Count, files.Size));
        Assert.Empty(files.Parts);
        Assert.Equal([("Specials", "480p", 1000), ("Season 1", null, 2000), ("Season 2", null, 1000), ("Season 3", null, 1000)], files.Seasons.Select(s => (s.Name, s.Quality, s.Size)));
        Assert.Equal(["E01 · Title 1", "E02 · Title 2"], files.Seasons[1].Parts.Select(p => p.Name));
    }

    [Fact]
    public void AFileWithSeveralEpisodesNamesThem()
    {
        var two = Episode(1, "S01E01E02.mkv");
        two.AdditionalPlexEpisodes = [new() { PlexKey = "2", EpisodeNumber = 2, Title = "Title 2" }];

        var files = FileDetails.Of(new() { IsSeasonGroup = true, GroupedEntries = [two, Episode(3, "S01E03.mkv")] })!;

        Assert.Equal(["E01–E02 · Title 1 / Title 2", "E03 · Title 3"], files.Parts.Select(p => p.Name));
    }

    [Fact]
    public void OnlyTheFilesOfADiscAreNotListed()
    {
        static MatchedMediaEntry File(string name) => new() { FileName = name, TorrentFile = new() { Name = name, Size = 60_000_000 } };
        static int Listed(params string[] names) => FileDetails.Of(new() { IsTorrentGroup = true, GroupedEntries = [.. names.Select(File)] })!.Parts.Count;

        Assert.Equal(0, Listed("00001.m2ts", "00002.m2ts"));
        Assert.Equal(3, Listed("00001.m2ts", "a.mkv", "b.mkv"));
    }

    [Fact]
    public void WhatPlexDoesNotKnowIsLeftOut()
    {
        var files = FileDetails.Of(new() { FileName = "Loose.2160p.mkv", TorrentFile = new() { Name = "Loose.2160p.mkv", Size = 7 } })!;

        Assert.Equal(("4K", null, null, null), (files.Quality, files.Length, files.Video, files.Bitrate));
        Assert.Null(FileDetails.Of(new() { FileName = "Wanted", RadarrMovie = new() { Title = "Wanted" } }));
        Assert.Null(FileDetails.Of(new() { FileName = "game.iso", TorrentFile = new() { Name = "game.iso", Size = 7 } })!.Quality);
    }

    [Fact]
    public void Files_HaveACountAndAQuality()
    {
        MatchedMediaEntry File(string path) => new() { FileName = path, PlexEpisodeFile = new PlexEpisodeFileRecord { FilePath = path } };

        Assert.Equal(new(1, "1080p"), MediaFiles.Of(File("/tv/Show/Season 01/S01E01.1080p.mkv")));
        Assert.Equal(2, MediaFiles.Of(new MatchedMediaEntry { IsSeasonGroup = true, GroupedEntries = [File("/tv/1.mkv"), File("/tv/2.mkv")] })!.Count);
        Assert.Null(MediaFiles.Of(new MatchedMediaEntry { FileName = "gone" }));
    }
}
