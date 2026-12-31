using System.Security.Cryptography;
using Statsarr.Data;
using Statsarr.Helpers;

namespace Statsarr.Services;

/// <summary>Finds videos stored twice on the same disk that could be one file with a hardlink.</summary>
public static class UnlinkedCopies
{
    private const long MinSize = 50L * 1024 * 1024;
    private const int Samples = 8, SampleSize = 64 * 1024;

    /// <summary>Sets <see cref="FileRecord.CopyOf"/> on every extra copy, and clears it on all other files.</summary>
    public static void Mark(IReadOnlyCollection<FileRecord> files, string root, long minSize = MinSize, CancellationToken ct = default)
    {
        foreach (var file in files) file.CopyOf = null;

        var groups = files.Where(f => f.Identity != null && f.Size >= minSize
                && MediaPath.VideoExtensions.Contains(Path.GetExtension(f.FilePath)) && !IsRecycled(f.FilePath, root))
            .GroupBy(f => (Disk(f.Identity!), f.Size))
            .Where(g => g.Select(f => f.Identity).Distinct().Skip(1).Any()).ToList();

        // Few files share a size, so only those are read, and only in part.
        Parallel.ForEach(groups, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, group =>
        {
            var same = group.GroupBy(f => f.Identity!).Select(g => (Paths: g.ToList(), Content: Fingerprint(g.ToList())))
                .Where(x => x.Content != null).GroupBy(x => x.Content);
            foreach (var copies in same)
            {
                // The one with the most links stays, so the fewest files have to be replaced.
                var ordered = copies.OrderByDescending(c => c.Paths[0].HardlinkCount).ThenBy(c => c.Paths[0].FilePath, StringComparer.Ordinal).ToList();
                foreach (var extra in ordered.Skip(1).SelectMany(c => c.Paths)) extra.CopyOf = ordered[0].Paths[0].FilePath;
            }
        });
    }

    // Hardlinks only work within one disk. Linux names it by two numbers, Windows by one.
    private static string Disk(string identity) =>
        identity[..(OperatingSystem.IsWindows() ? identity.IndexOf(':') : identity.LastIndexOf(':'))];

    /// <summary>Recycle bins empty themselves, such as .RecycleBin, $RECYCLE.BIN and #recycle.</summary>
    private static bool IsRecycled(string path, string root) =>
        Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar).SkipLast(1).Any(folder => folder.Length > 0 && folder[0] is '.' or '$' or '#');

    /// <summary>Reads the content only when the file is new or changed since the last scan.</summary>
    private static string? Fingerprint(List<FileRecord> paths)
    {
        DateTime changed;
        try { changed = File.GetLastWriteTimeUtc(paths[0].FilePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }

        var prefix = $"{changed.Ticks}:";
        var known = paths.Select(p => p.Fingerprint).FirstOrDefault(f => f?.StartsWith(prefix, StringComparison.Ordinal) == true)?[prefix.Length..]
            ?? ReadSamples(paths[0].FilePath, paths[0].Size);
        foreach (var path in paths) path.Fingerprint = known == null ? null : prefix + known;
        return known;
    }

    /// <summary>
    /// A fingerprint of evenly spread parts, including the start and the end. The size alone isn't enough:
    /// a corrected release can have the same size and differ only at the start.
    /// </summary>
    private static string? ReadSamples(string path, long size)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[SampleSize];
            for (int i = 0; i < Samples; i++)
            {
                long offset = Math.Max(0, size - SampleSize) / (Samples - 1) * i;
                if (i == Samples - 1) offset = Math.Max(0, size - SampleSize);
                int read, filled = 0;
                while (filled < buffer.Length && (read = RandomAccess.Read(handle, buffer.AsSpan(filled), offset + filled)) > 0) filled += read;
                hash.AppendData(buffer, 0, filled);
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
