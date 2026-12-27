using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Matching;

public class LibraryTitlesTests
{
    private static MatchedMediaEntry Movie(string plex, int year, string? radarr = null, params string[] others) => new()
    {
        PlexMovie = new() { Title = plex, Year = year },
        RadarrMovie = new() { Title = radarr ?? plex, Year = year, OtherTitles = string.Join('\n', others) }
    };

    private static MatchedMediaEntry Season(string title, int season, int episodes, params string[] others) => new()
    {
        FileName = $"{title} - Season {season:D2}",
        IsSeasonGroup = true,
        SonarrSeries = new() { Title = title, OtherTitles = string.Join('\n', others) },
        GroupedEntries = [.. Enumerable.Range(1, episodes).Select(n => new MatchedMediaEntry { PlexEpisode = new() { SeasonNumber = season, EpisodeNumber = n } })]
    };

    private static readonly LibraryTitles Library = new(
    [
        Movie("L'Âge de glace", 2002, "Ice Age"),
        Movie("Moi, moche et méchant", 2010, "Despicable Me", "Gru. Mi villano favorito"),
        Movie("Solo", 2018), Movie("Blade Runner 2049", 2017), Movie("Fast & Furious", 2009), Movie("1917", 2019),
        Season("The Parisian Agency: Exclusive Properties", 1, 5, "L’Agence - L’immobilier de luxe en famille"),
        Season("The Parisian Agency: Exclusive Properties", 2, 6, "L’Agence - L’immobilier de luxe en famille"),
        Season("True Detective", 1, 8)
    ]);

    private static MatchedMediaEntry Download(string name, params string[] files) => new()
    {
        FileName = name,
        Torrent = new() { Name = name },
        GroupedEntries = [.. files.Select(f => new MatchedMediaEntry { FileName = f, TorrentFile = new() { Name = f, Size = f.Contains("sample") ? 1 : 100 } })]
    };

    [Theory]
    [InlineData("Ice Age.2002.MULTI.1080p.BluRay.x264-FTMVHD.mkv", true)]
    [InlineData("Moi Moche et Méchant [1080p] 2010 MULTI BluRay x264-Pop .Despicable Me..mkv", true)]
    [InlineData("Gru.Mi.Villano.Favorito.2010.mkv", true)]
    [InlineData("Fast.and.Furious.2009.1080p.mkv", true)]
    [InlineData("Blade.Runner.2049.2017.2160p.mkv", true)]
    [InlineData("1917.2019.1080p.mkv", true)]
    [InlineData("Solo.2018.MULTi.1080p.mkv", true)]
    [InlineData("Solo 1080p.mkv", true)]                // No year to compare
    [InlineData("Solo.2023.FRENCH.1080p.mkv", false)]   // Another movie of the same name
    [InlineData("Blade.Runner.1982.1080p.mkv", false)]
    [InlineData("Ice.Age.The.Meltdown.2006.mkv", false)]
    [InlineData("Pluralsight.Kusto.Query.Language.mkv", false)]
    [InlineData("True.Detective.S01.1080p.HMAX.WEB-DL", true)]
    [InlineData("True.Detective.S02.1080p.HMAX.WEB-DL", false)]
    [InlineData("True.Detective.S01-03.1080p", false)]
    [InlineData("True.Detective.S01E08.1080p.mkv", true)]
    [InlineData("True.Detective.S01E09.1080p.mkv", false)]
    [InlineData("L'Agence _L'immobilier de luxe en familleSaison\u00a02", true)]
    [InlineData("L'Agence  L'immobilier de luxe en famille Saison\u00a01", true)]
    [InlineData("L'Agence  L'immobilier de luxe en famille Saison 3", false)]
    public void FindsATitleByAnyOfItsNames(string name, bool found) => Assert.Equal(found, Library.Has(Download(name)));

    [Fact]
    public void APackNeedsAllOfItsParts()
    {
        Assert.True(Library.Has(Download("Pack", "Solo.2018.mkv", "1917.2019.mkv", "sample.mkv")));
        Assert.False(Library.Has(Download("Solo.2018", "Solo.2018.mkv", "Home.Video.mkv")));
        Assert.True(Library.Has(Download("True.Detective.S01", "True.Detective.S01E01.mkv", "True.Detective.S01E02.mkv")));
        Assert.False(Library.Has(Download("True.Detective.S01", "True.Detective.S01E01.mkv", "True.Detective.S01E09.mkv")));
    }

    [Fact]
    public void ATitleWithoutAFileInPlexIsNotInTheLibrary() =>
        Assert.False(new LibraryTitles([new() { RadarrMovie = new() { Title = "Dune", Year = 2021 } }]).Has(Download("Dune.2021.mkv")));
}
