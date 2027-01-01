using Xunit;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Tests.Matching;

public class TorrentDetailsTests
{
    private static TorrentRecord Torrent(string hash, string name = "Show.S01", string folder = "/data/torrents/tv", string category = "tv", string tags = "", long uploaded = 0, long size = 1000, int app = 1, string? tracker = null) => new()
    {
        Hash = hash, Name = name, SavePath = folder, Category = category, Tags = tags, Uploaded = uploaded, Size = size, Ratio = 1.5, State = QbittorrentState.StalledUpload,
        QbittorrentInstanceId = app, Tracker = tracker, AddedOn = new DateTimeOffset(2024, 9, 1, 12, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(), CompletionOn = -1
    };

    private static List<TorrentRelease> Of(MatchedMediaEntry? entry, MatchedMediaEntry[] others, params TorrentRecord[] torrents) =>
        TorrentRelease.Of(torrents, entry ?? new() { TorrentFile = new() { Size = 1000 } }, others, id => id == 1 ? "main" : "vpn");

    private static string[] Labels(TorrentRelease release) => [.. release.Torrents.Select(t => t.Label ?? "")];

    [Fact]
    public void OneTorrentSaysEverythingThatMatters()
    {
        var torrent = Of(null, [], Torrent("a", tags: "lts", uploaded: 2048)).Single().Torrents.Single();

        Assert.Null(torrent.Label);
        Assert.Equal("Seeding · ratio 1.50 · 2.00\u00A0KiB uploaded", torrent.Activity);
        Assert.Equal(("main · tv · lts", "added 2024-09-01"), (torrent.Origin, torrent.Added));
        // It never completed and downloaded nothing, so there is no line for either.
        Assert.Equal(["Size", "Folder", "Hash"], torrent.More.Select(l => l.Label));
    }

    [Fact]
    public void CrossSeedsAreNamedByWhatDiffers()
    {
        Assert.Equal(["C", "B"], Labels(Of(null, [], Torrent("a", folder: "/x/B"), Torrent("b", folder: "/x/C/", uploaded: 5)).Single()));
        Assert.Equal(["tv", "tv.cross-seed"], Labels(Of(null, [], Torrent("a", uploaded: 1), Torrent("b", category: "tv.cross-seed")).Single()));
        Assert.Equal(["main", "vpn"], Labels(Of(null, [], Torrent("a", uploaded: 1), Torrent("b", app: 2)).Single()));
        Assert.Equal(["", ""], Labels(Of(null, [], Torrent("a"), Torrent("b")).Single()));
    }

    [Fact]
    public void TheTrackerIsSaidOnce()
    {
        Assert.Equal("one.example · main · tv", Of(null, [], Torrent("a", tracker: "one.example")).Single().Torrents.Single().Origin);

        var different = Of(null, [], Torrent("a", folder: "/x/B", tracker: "one.example", uploaded: 1), Torrent("b", folder: "/x/C")).Single();
        Assert.Equal(["one.example", "Unknown tracker"], Labels(different));
        Assert.All(different.Torrents, t => Assert.Equal("main", t.Origin));

        var same = Of(null, [], Torrent("a", folder: "/x/B", tracker: "one.example", uploaded: 1), Torrent("b", folder: "/x/C", tracker: "one.example")).Single();
        Assert.Equal(["B", "C"], Labels(same));
        Assert.All(same.Torrents, t => Assert.StartsWith("one.example · ", t.Origin));
    }

    [Theory]
    [InlineData("https://tracker.one.example:443/PASSKEY/announce", null, "one.example")]
    [InlineData("udp://two.example:80/announce", null, "two.example")]
    [InlineData("https://tracker.example/announce", null, "tracker.example")]
    [InlineData("https://PASSKEY.tracker.one.example/announce", null, "one.example")]
    [InlineData("https://tracker.one.co.uk/announce", null, "one.co.uk")]
    [InlineData("http://192.168.1.10:6969/announce", null, "192.168.1.10")]
    [InlineData("", "magnet:?xt=urn:btih:a&dn=x&tr=https%3A%2F%2Fwww.one.example%2FPASSKEY%2Fannounce&tr=udp%3A%2F%2Ftwo.example", "one.example")]
    [InlineData("** [DHT] **", "magnet:?xt=urn:btih:a", null)]
    [InlineData(null, null, null)]
    public void OnlyTheSiteOfATrackerIsKept(string? tracker, string? magnet, string? expected) =>
        Assert.Equal(expected, new QbitTorrentItem { Tracker = tracker, MagnetUri = magnet }.TrackerHost);

    [Fact]
    public void WhatCrossSeedsShareIsUnderMore()
    {
        var torrents = Of(null, [], Torrent("a", folder: "/x/B", tags: "cross-seed"), Torrent("b", folder: "/x/C", tags: "cross-seed")).Single().Torrents;

        Assert.All(torrents, t => Assert.Equal("main", t.Origin));
        Assert.All(torrents, t => Assert.Equal(["tv", "cross-seed"], t.More.Take(2).Select(l => l.Value)));
    }

    [Fact]
    public void AnErrorOfTheTrackerIsSaidInWords()
    {
        var torrent = Of(null, [], Torrent("a", tags: "cross-seed, issue")).Single().Torrents.Single();

        Assert.StartsWith("Seeding · tracker error · ", torrent.Activity);
        Assert.Equal("main · tv · cross-seed", torrent.Origin);
    }

    [Fact]
    public void ASharedTorrentSaysThatItsSizeIsNotOfThisTitle()
    {
        var season = new MatchedMediaEntry { IsSeasonGroup = true, GroupedEntries = [new() { TorrentFile = new() { Size = 1000 } }] };
        var other = new MatchedMediaEntry { IsSeasonGroup = true, Torrent = Torrent("A") };

        Assert.Null(Of(season, [], Torrent("a", size: 1010)).Single().Size);
        Assert.Equal("2.00\u00A0KiB, with other files", Of(season, [], Torrent("a", size: 2048)).Single().Size);
        Assert.Equal("2.00\u00A0KiB each, with other seasons", Of(season, [other], Torrent("a", size: 2048), Torrent("b", size: 2048)).Single().Size);
    }

    [Fact]
    public void DifferentReleasesAreApart() =>
        Assert.Equal(["Show.S01E01", "Show.S01E02"], Of(null, [], Torrent("b", "Show.S01E02"), Torrent("a", "Show.S01E01")).Select(r => r.Name));
}
