using System.Runtime.CompilerServices;
using Xunit;

namespace Statsarr.Tests;

public class FileLengthTests
{
    private const int Most = 1000;

    /// <summary>A longer file does more than one thing. Entity Framework writes the migrations, and nobody edits those.</summary>
    [Fact]
    public void NoFileIsTooLong()
    {
        var root = Path.GetFullPath(Path.Combine(ThisFolder(), "../.."));
        var files = new[] { "src", "tests" }.SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, d), "*.*", SearchOption.AllDirectories))
            .Where(f => Path.GetExtension(f) is ".cs" or ".razor" or ".css" or ".js" && !Path.GetRelativePath(root, f).Split('/', '\\').Any(p => p is "bin" or "obj" or "Migrations")).ToList();
        Assert.NotEmpty(files);
        var tooLong = files.Select(f => (Name: Path.GetRelativePath(root, f), Lines: File.ReadLines(f).Count())).Where(f => f.Lines > Most).Select(f => $"{f.Name} ({f.Lines})").ToList();
        Assert.True(tooLong.Count == 0, $"Split these by what they do, at most {Most} lines each: {string.Join(", ", tooLong)}");
    }

    private static string ThisFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
