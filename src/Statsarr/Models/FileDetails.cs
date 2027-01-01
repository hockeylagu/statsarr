using Statsarr.Data;
using Statsarr.Helpers;

namespace Statsarr.Models;

/// <summary>One file of a season or a download with several files.</summary>
/// <param name="Name">Its episodes with their titles, or the name of the file.</param>
/// <param name="Quality">Only when it is not what most of the others have.</param>
public sealed record FilePart(string Name, string FileName, DateTime? Aired, string? Quality, long Size);

/// <summary>The files of one season of a show.</summary>
/// <param name="Quality">Only when it is not what most of the other seasons have.</param>
public sealed record SeasonFiles(string Name, string? Quality, long Size, List<FilePart> Parts);

/// <summary>What the files of a title are, in words. What nothing says is null. <see cref="TitlePath"/> says where they are.</summary>
/// <param name="Parts">Each file, or none when they are in <paramref name="Seasons"/>.</param>
/// <param name="Seasons">For a show with files of several seasons.</param>
public sealed record FileDetails(int Count, long Size, string? Quality, string? Length, string? Video, string? Audio, string? Bitrate, string? Container, List<FilePart> Parts, List<SeasonFiles> Seasons)
{
    public static FileDetails? Of(MatchedMediaEntry entry)
    {
        var files = MediaFiles.In(entry);
        if (files.Count == 0) return null;
        var plex = files.Select(Plex).OfType<(long Duration, int Bitrate, string Video, string Audio, string Container)>().ToList();
        // A release like a repack says something about one file, but not about a season.
        var quality = files.Count > 1 ? MostFirst(files.Select(MediaQuality.Resolution)) : MediaQuality.Of(files[0]) is var one && one != files[0].FileName ? one : null;
        var seasons = SeasonsOf(files);
        return new(files.Count, entry.TotalSize, quality, LengthOf([.. plex.Select(p => p.Duration).Where(d => d > 0)]),
            MostFirst(plex.Select(p => CodecName(p.Video))), MostFirst(plex.Select(p => CodecName(p.Audio))),
            BitrateOf([.. plex.Select(p => p.Bitrate).Where(b => b > 0)]), MostFirst(plex.Select(p => p.Container.ToUpperInvariant())),
            // The parts of a disc or an archive say nothing on their own.
            files.Count > 1 && seasons.Count == 0 && files.Count(PackedRelease.IsPart) * 2 < files.Count ? PartsOf(files) : [], seasons);
    }

    private static List<SeasonFiles> SeasonsOf(List<MatchedMediaEntry> files)
    {
        var seasons = files.Where(f => f.PlexEpisode != null || f.SonarrEpisode != null).GroupBy(TitleRow.SeasonOf).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
        if (seasons.Count < 2) return [];
        // A download that no app knows the episode of comes after them.
        if (files.Except(seasons.SelectMany(s => s)).ToList() is { Count: > 0 } others) seasons.Add(others);
        var usual = seasons.GroupBy(QualityOf).MaxBy(g => g.Count())!.Key;
        return [.. seasons.Select(s => new SeasonFiles(TitleRow.SeasonOf(s[0]) is { } number ? number == 0 ? "Specials" : $"Season {number}" : "Other files",
            QualityOf(s) is var quality && quality != usual ? quality : null, s.Sum(f => f.TotalSize), PartsOf(s)))];

        static string? QualityOf(List<MatchedMediaEntry> season) => MostFirst(season.Select(MediaQuality.Resolution));
    }

    private static List<FilePart> PartsOf(List<MatchedMediaEntry> files)
    {
        var usual = files.GroupBy(QualityOf).MaxBy(g => g.Count())!.Key;
        return [.. files.Select(f => (File: f, Episodes: EpisodesOf(f))).OrderBy(f => f.Episodes.Count == 0).ThenBy(f => f.Episodes.FirstOrDefault().Number).ThenBy(f => f.File.FileName)
            .Select(f => new FilePart(NameOf(f.File, f.Episodes), f.File.FileName, f.File.SonarrEpisode?.AirDateUtc, QualityOf(f.File) is var quality && quality != usual ? quality : null, f.File.TotalSize))];

        static string? QualityOf(MatchedMediaEntry file) => MediaQuality.Of(file) is var quality && quality != file.FileName ? quality : null;
    }

    private static string NameOf(MatchedMediaEntry file, List<(int Number, string Title)> episodes)
    {
        if (episodes.Count == 0) return file.FileName;
        var titles = string.Join(" / ", episodes.Select(e => e.Title).Where(t => t != "").Distinct());
        return string.Join("–", new[] { episodes[0].Number, episodes[^1].Number }.Distinct().Select(n => $"E{n:00}")) + (titles == "" ? "" : $" · {titles}");
    }

    /// <summary>A file can have more than one. Plex and Sonarr often write a title differently, so only one of them counts.</summary>
    private static List<(int Number, string Title)> EpisodesOf(MatchedMediaEntry file) =>
    [
        .. file.AdditionalPlexEpisodes.Append(file.PlexEpisode).OfType<PlexEpisodeRecord>().Select(e => (Number: e.EpisodeNumber, e.Title))
            .Concat(file.AdditionalSonarrEpisodes.Append(file.SonarrEpisode).Append(file.SonarrEpisode2).OfType<SonarrEpisodeRecord>().Select(e => (Number: e.EpisodeNumber, e.Title)))
            .DistinctBy(e => e.Number).OrderBy(e => e.Number)
    ];

    private static (long, int, string, string, string)? Plex(MatchedMediaEntry file) =>
        file.PlexFile is { } movie ? (movie.Duration, movie.Bitrate, movie.VideoCodec, movie.AudioCodec, movie.Container)
        : file.PlexEpisodeFile is { } episode ? (episode.Duration, episode.Bitrate, episode.VideoCodec, episode.AudioCodec, episode.Container) : null;

    /// <summary>Each once, starting with what most files have.</summary>
    private static string? MostFirst(IEnumerable<string?> values) =>
        string.Join(", ", values.Where(v => !string.IsNullOrEmpty(v)).GroupBy(v => v).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key)) is { Length: > 0 } all ? all : null;

    private static string? LengthOf(List<long> milliseconds) => milliseconds.Count switch
    {
        0 => null,
        1 => FormattingHelper.FormatLength(milliseconds[0]),
        _ => $"about {FormattingHelper.FormatLength((long)milliseconds.Average())} each"
    };

    private static string? BitrateOf(List<int> kilobits)
    {
        if (kilobits.Count == 0) return null;
        var (low, high) = ($"{kilobits.Min() / 1000d:N1}", $"{kilobits.Max() / 1000d:N1}");
        return low == high ? $"{low} Mbps" : $"{low} to {high} Mbps";
    }

    /// <summary>The names that people know, for what Plex calls them.</summary>
    private static string CodecName(string codec) => codec.ToLowerInvariant() switch
    {
        "h264" => "H.264",
        "hevc" => "H.265",
        "vc1" => "VC-1",
        "mpeg2video" => "MPEG-2",
        "mpeg4" => "MPEG-4",
        "eac3" => "E-AC3",
        "dca" => "DTS",
        "dca-ma" => "DTS-HD MA",
        "truehd" => "TrueHD",
        _ => codec.ToUpperInvariant()
    };
}
