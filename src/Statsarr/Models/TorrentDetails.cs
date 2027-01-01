using Statsarr.Data;
using Statsarr.Helpers;

namespace Statsarr.Models;

/// <summary>Torrents of one title that share a name. Cross-seeds of a release do.</summary>
/// <param name="Size">Only when they also have files that are not of this title. Otherwise the size of the title says it.</param>
public sealed record TorrentRelease(string Name, string? Size, List<TorrentDetails> Torrents)
{
    /// <param name="app">The name of a qBittorrent.</param>
    /// <param name="others">The other seasons of the show, or versions of the movie.</param>
    public static List<TorrentRelease> Of(IReadOnlyCollection<TorrentRecord> torrents, MatchedMediaEntry entry, IEnumerable<MatchedMediaEntry> others, Func<int, string?> app)
    {
        var elsewhere = others.SelectMany(o => o.AllTorrents).Select(t => t.Hash).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. torrents.GroupBy(t => t.Name).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g => Release(g.Key, [.. g.OrderByDescending(t => t.Uploaded).ThenBy(t => t.AddedOn)]))];

        TorrentRelease Release(string name, List<TorrentRecord> same)
        {
            var rest = same.Any(t => elsewhere.Contains(t.Hash)) ? entry.IsSeasonGroup ? "other seasons" : "other versions"
                // Small extras, such as subtitles, are not worth a word.
                : entry.TotalSize > 0 && same.Any(t => t.Size > entry.TotalSize * 1.05) ? "other files" : null;
            var largest = same.Max(t => t.Size);
            var size = rest == null ? null : $"{FormattingHelper.FormatSize(largest)}{(same.Count > 1 ? " each" : "")}, with {rest}";

            // Each part is only in the name when it tells more of them apart than the parts before it.
            Func<TorrentRecord, string?>[] parts = [t => t.Tracker ?? "Unknown tracker", t => TitlePath.NameOf(t.SavePath.TrimEnd('/', '\\')), t => t.Category, t => app(t.QbittorrentInstanceId)];
            var telling = new List<int>();
            foreach (var part in Enumerable.Range(0, parts.Length))
                if (Different([.. telling, part]) > Different(telling)) telling.Add(part);

            return new(name, size, [.. same.Select(t => new TorrentDetails(t, string.Join(" · ", telling.Select(i => parts[i](t)).Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } label ? label : null,
                !telling.Contains(0), telling.Contains(3) ? null : app(t.QbittorrentInstanceId), !telling.Contains(2) && (same.Count == 1 || Differs(x => x.Category)), same.Count == 1 || Differs(TagsOf)))]);

            int Different(List<int> by) => same.Select(t => string.Join('|', by.Select(i => parts[i](t)))).Distinct().Count();
            bool Differs(Func<TorrentRecord, string> of) => same.Select(of).Distinct().Count() > 1;
        }
    }

    /// <summary>The error of a tracker is said in words.</summary>
    internal static string TagsOf(TorrentRecord torrent) => string.Join(", ", torrent.Tags.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(t => !t.Equals("issue", StringComparison.OrdinalIgnoreCase)));
}

/// <summary>What qBittorrent says about one torrent: what matters first, and the rest.</summary>
public sealed class TorrentDetails
{
    public TorrentRecord Torrent { get; }
    /// <summary>What tells it apart from the others of its release, such as its tracker. Null when it is the only one.</summary>
    public string? Label { get; }
    /// <summary>What it does now.</summary>
    public string Activity { get; }
    /// <summary>Where it belongs.</summary>
    public string Origin { get; }
    /// <summary>Since when, such as "added 2024-09-01".</summary>
    public string? Added { get; }
    /// <summary>In the order to show them. <c>Long</c> for what needs a line of its own.</summary>
    public List<(string Label, string Value, bool Long)> More { get; }

    internal TorrentDetails(TorrentRecord torrent, string? label, bool showTracker, string? app, bool showCategory, bool showTags)
    {
        (Torrent, Label) = (torrent, label);
        var tags = TorrentRelease.TagsOf(torrent);
        Activity = Join(QbittorrentState.Label(torrent.State), torrent.HasTrackerError ? "tracker error" : null, $"ratio {(torrent.Ratio < 0 ? "∞" : torrent.Ratio.ToString("N2"))}",
            torrent.Uploaded > 0 ? $"{FormattingHelper.FormatSize(torrent.Uploaded)} uploaded" : "nothing uploaded");
        Origin = Join(showTracker ? torrent.Tracker : null, app, showCategory ? torrent.Category : null, showTags ? tags : null);
        Added = DateOf(torrent.AddedOn) is { } added ? $"added {FormattingHelper.FormatDay(added)}" : null;
        More = [.. new[]
        {
            ("Category", showCategory ? null : torrent.Category, false),
            ("Tags", showTags ? null : tags, false),
            ("Completed", DateOf(torrent.CompletionOn) is { } completed ? FormattingHelper.FormatDate(completed) : null, false),
            // A cross-seed downloads nothing.
            ("Downloaded", torrent.Downloaded > 0 ? FormattingHelper.FormatSize(torrent.Downloaded) : null, false),
            ("Size", FormattingHelper.FormatSize(torrent.Size), false),
            ("Folder", torrent.SavePath, true),
            ("Hash", torrent.Hash, true)
        }.Where(l => !string.IsNullOrEmpty(l.Item2)).Select(l => (l.Item1, l.Item2!, l.Item3))];
    }

    private static string Join(params string?[] facts) => string.Join(" · ", facts.Where(f => !string.IsNullOrEmpty(f)));

    /// <summary>qBittorrent counts seconds, and has 0, -1 or the highest number for what did not happen yet.</summary>
    private static DateTime? DateOf(long seconds) => seconds is > 0 and < uint.MaxValue ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null;
}
