using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Statsarr.Theme;
using Xunit;

namespace Statsarr.Tests.Theme;

public class AppThemeTests
{
    public static TheoryData<string> Names => new(AppTheme.All.Select(t => t.Name));

    [Theory, MemberData(nameof(Names))]
    public void Theme_TextIsReadable(string name)
    {
        var t = AppTheme.Find(name);
        foreach (var color in new[] { t.Text, t.MutedText, t.Primary, t.Success, t.Warning, t.Error, t.Info })
            foreach (var surface in new[] { t.Background, t.Surface, t.Navigation })
                Assert.True(Contrast(color, surface) >= 4.5, $"{color} on {surface}: {Contrast(color, surface):F1}");
        foreach (var surface in new[] { t.Background, t.Surface })
        {
            Assert.True(Contrast(t.Link, surface) >= 7, $"link on {surface}: {Contrast(t.Link, surface):F1}");
            Assert.True(Contrast(t.FieldLine, surface) >= 3, $"field outline on {surface}: {Contrast(t.FieldLine, surface):F1}");
        }
        foreach (var fill in new[] { t.Primary, t.Success, t.Warning, t.Error, t.Info, t.Unlinked }.Concat(AppTheme.Instances.Values.SelectMany(c => c)))
            Assert.True(Contrast(t.OnColor, fill) >= 4.5, $"{t.OnColor} on {fill}: {Contrast(t.OnColor, fill):F1}");
    }

    [Fact]
    public void Find_UnknownNameUsesTheFirstTheme()
    {
        Assert.Same(AppTheme.All[0], AppTheme.Find("nope"));
        Assert.Equal("Cinema", AppTheme.Find("cinema").Name);
    }

    [Fact]
    public void Source_HasNoFixedColors()
    {
        var root = Path.GetFullPath(Path.Combine(ThisFolder(), "../../../src/Statsarr"));
        var fixedColor = new Regex(@"#(?:[0-9a-f]{8}|[0-9a-f]{6}|[0-9a-f]{3})\b(?!-)|\b(?:rgb|hsl)a?\(|(?<![\w-])(?:color|background(?:-color)?|fill|stroke): *(?:white|black|gr[ae]y|red|blue|green|orange)\b", RegexOptions.IgnoreCase);
        var found = new[] { "Components", "Helpers", "Models", "Services", "wwwroot" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, d), "*.*", SearchOption.AllDirectories))
            .Where(f => Path.GetExtension(f) is ".razor" or ".cs" or ".css" or ".js" && Path.GetFileName(f) != "ServiceIcons.cs") // Logos keep their own colours.
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (Line: line, At: $"{Path.GetRelativePath(root, f)}:{i + 1}")))
            .Where(l => fixedColor.IsMatch(l.Line)).Select(l => l.At).ToList();
        Assert.True(found.Count == 0, "Move these colours to AppTheme: " + string.Join(", ", found));
    }

    private static string ThisFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private static double Contrast(string a, string b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(string hex)
    {
        double Channel(int at)
        {
            var v = int.Parse(hex.AsSpan(at, 2), NumberStyles.HexNumber) / 255d;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }
}
