using Statsarr.Helpers;
using Statsarr.Models;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests.Storage;

public class StorageMapTests
{
    [Fact]
    public void MediaIsArrangedByTitleSeasonAndFile()
    {
        var places = new Dictionary<string, MediaPlace>
        {
            ["/a/Heat.1080p.mkv"] = new("tmdb:1", "Heat", 1995, null),
            ["/b/Heat.2160p.mkv"] = new("tmdb:1", "Heat", 1995, null),
            ["/a/Up.mkv"] = new("tmdb:2", "Up", 2009, null),
            ["/tv/S01E01.mkv"] = new("tvdb:1", "Show (2020)", 2020, 1),
            ["/tv/S00E01.mkv"] = new("tvdb:1", "Show (2020)", 2020, 0)
        };
        MediaFile[] files = [new("/a/Heat.1080p.mkv", 10, true), new("/b/Heat.2160p.mkv", 40, true), new("/a/Up.mkv", 5, true),
            new("/a/Unknown.mkv", 1, true), new("/tv/S01E01.mkv", 7, false), new("/tv/S00E01.mkv", 2, false)];

        var root = StorageMapService.Build("/data", files, f => places.GetValueOrDefault(f.Path), [("Left Over", "Left.Over", 20)], 15);

        Assert.Equal([("Movies", 56), ("Downloads not in library", 20), ("Other (estimate)", 15), ("Shows", 9)], Names(root));
        Assert.Equal(100, root.Size);
        Assert.Equal([("Heat (1995)", 50), ("Up (2009)", 5), ("Unknown.mkv", 1)], Names(root.Children[0]));
        Assert.Equal([("Heat.2160p.mkv", 40), ("Heat.1080p.mkv", 10)], Names(root.Children[0].Children[0]));
        var show = Assert.Single(root.Children[3].Children);
        Assert.Equal("Show (2020)", show.Name);
        Assert.Equal([("Season 01", 7), ("Specials", 2)], Names(show));
        Assert.Equal("Show (2020)", show.Children[0].Children[0].Search);
        Assert.Equal(["/data", "Shows", "Show (2020)", "Season 01"], show.Children[0].Path().Select(n => n.Name));
    }

    [Fact]
    public void FilesTakeTheColorOfTheInstanceThatManagesThem()
    {
        StorageService hd = new("radarr", "a"), uhd = new("radarr-4k", "b");
        var serviceOf = StorageMapService.ServiceOf(
            [("/data/media/movies/Heat/Heat.mkv", 1), ("/data/media/movies-4k/Heat/Heat.mkv", 2), ("/data/media/movies-4k/Up/Up.mkv", 2)],
            [("/data/media/movies/Up", 1), ("/data/media/movies-4k/Up", 2)], [(1, hd), (2, uhd)]);
        MediaFile[] files = [new("/data/movies/Heat/Heat.mkv", 10, true), new("/data/movies-4k/Heat/Heat.mkv", 40, true), new("/data/movies/Own.mkv", 5, true)];

        var root = StorageMapService.Build("/data", files, f => new(f.Path.Contains("Heat") ? "1" : "2", "T", null, null, serviceOf(f.Path)), [], 0);

        Assert.Equal("Not in Radarr or Sonarr", root.Children[0].Children[1].Service!.Name);
        var heat = root.Children[0].Children[0];
        Assert.Equal(uhd, heat.Service); // The largest file decides for the title.
        Assert.Equal([uhd, hd], heat.Children.Select(c => c.Service));
        Assert.Equal(uhd, serviceOf("/data/movies-4k/Up/Up.mkv"));
        Assert.Equal(uhd, serviceOf("/data/movies-4k/Up/Extra.copy.mkv"));
        Assert.Equal("Not in Radarr or Sonarr", serviceOf("/data/movies-french/Up/Up.vf.mkv").Name);
    }

    [Theory]
    [InlineData(820, 480)]
    [InlineData(100, 900)]
    public void TilesFillTheAreaInProportionWithoutOverlap(double width, double height)
    {
        long[] sizes = [500, 300, 120, 80, 40, 40, 10, 5, 1, 0];
        var tiles = TreemapLayout.Arrange(sizes, width, height);

        Assert.Equal(9, tiles.Count);
        Assert.All(tiles, t => Assert.Equal(sizes[t.Index] / 1096d, t.Width * t.Height / (width * height), 6));
        Assert.All(tiles, t => Assert.True(t.X >= -1e-6 && t.Y >= -1e-6 && t.X + t.Width <= width + 1e-6 && t.Y + t.Height <= height + 1e-6));
        foreach (var a in tiles)
            foreach (var b in tiles.Where(b => b.Index > a.Index))
                Assert.False(a.X + a.Width > b.X + 1e-6 && b.X + b.Width > a.X + 1e-6 && a.Y + a.Height > b.Y + 1e-6 && b.Y + b.Height > a.Y + 1e-6);
        Assert.Empty(TreemapLayout.Arrange([], width, height));
    }

    [Fact]
    public void OnlyTilesWithRoomForANameAreShownAndTheRestShareOne()
    {
        var sizes = Enumerable.Range(0, 1000).Select(i => 2000L - i).ToList();
        var (tiles, rest) = TreemapLayout.ArrangeReadable(sizes, 600, 480);
        Assert.InRange(tiles.Count, 20, 150);
        Assert.All(tiles, t => Assert.True(t.Readable));
        Assert.Equal(tiles.Count, rest!.Index);
        Assert.All(tiles, t => Assert.True(t.Y + t.Height <= rest.Y + 1e-6));

        Assert.Null(TreemapLayout.ArrangeReadable([3, 2, 1], 600, 480).Strip);
        Assert.Empty(TreemapLayout.ArrangeReadable(sizes, 10, 10).Tiles);
    }

    [Fact]
    public void TheRestCanBeOpenedAndSplitAgain()
    {
        MediaFile[] files = [.. Enumerable.Range(1, 5).Select(i => new MediaFile($"/m/{i}.mkv", i, true))];
        var movies = StorageMapService.Build("/data", files, _ => null, [], 0).Children[0];

        var rest = movies.Rest(2);
        Assert.Equal(("3 smaller titles", 6L), (rest.Name, rest.Size));
        Assert.Equal([("3.mkv", 3), ("2.mkv", 2), ("1.mkv", 1)], Names(rest));
        Assert.Equal("1 smaller title", rest.Rest(2).Name);
        Assert.Equal(["/data", "Movies", "3.mkv"], rest.Children[0].Path().Select(n => n.Name));
        Assert.Equal(15, movies.Size);
    }

    [Fact]
    public void DownloadsWithTheSameNameTellTheirRelease()
    {
        var downloads = StorageMapService.Build("/data", [], _ => null,
            [("Heat (1995) · 4K", "Heat.1995.2160p-AAA.mkv", 5), ("Heat (1995) · 4K", "Heat.1995.2160p-BBB", 4), ("Up", "Up.one", 3), ("Up", "Up.two", 2), ("Solo", "Solo-CCC", 1)], 0).Children[0];

        Assert.Equal([("Heat (1995) · 4K · AAA", 5), ("Heat (1995) · 4K · BBB", 4), ("Up.one", 3), ("Up.two", 2), ("Solo", 1)], Names(downloads));
    }

    private static IEnumerable<(string, long)> Names(StorageNode node) => node.Children.Select(c => (c.Name, c.Size));
}
