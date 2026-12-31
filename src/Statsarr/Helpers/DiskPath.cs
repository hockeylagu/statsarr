namespace Statsarr.Helpers;

/// <summary>Paths on the disk of Statsarr itself. <see cref="MediaPath"/> is for those of the other apps.</summary>
public static class DiskPath
{
    public static StringComparison Comparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    public static StringComparer Comparer => StringComparer.FromComparison(Comparison);

    /// <summary>The top of a drive, such as D:\ or /, already ends with a separator.</summary>
    public static bool IsUnder(string root, string path) => path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, Comparison);

    // Such as .RecycleBin, $RECYCLE.BIN, #recycle and .Trash-1000.
    public static bool IsRecycleBin(string folder) => folder[0] is '.' or '$' or '#'
        && (folder[1..].StartsWith("recycle", StringComparison.OrdinalIgnoreCase) || folder[1..].StartsWith("trash", StringComparison.OrdinalIgnoreCase));

    public static bool IsRecycled(string root, string path) => Path.GetRelativePath(root, path).Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).SkipLast(1).Any(IsRecycleBin);

    /// <summary>Radarr, Sonarr and qBit Manage date a file when they put it there, because they empty the bin by that date.</summary>
    public static DateTime? RecycledAt(string root, string path)
    {
        if (!IsRecycled(root, path)) return null;
        try { return File.GetLastWriteTimeUtc(path) is { Year: > 1970 } at ? at : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
