using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Statsarr.Services;
using Xunit;

namespace Statsarr.Tests;

/// <summary>What keeps a change in one place. Each reads the code without its comments and texts.</summary>
public class StructureTests
{
    /// <summary>What decides whether a title can go, and the names it goes by.</summary>
    private static readonly string[] Rules = ["DeletionDecisions.cs", "DeletionPoints.cs", "KeepRules.cs", "Watches.cs", "TitleKeys.cs"];

    [Fact]
    public void ComponentsUseServicesForTheDatabaseAndTheApps() =>
        None(Files("Components"), @"\w*DbContext\w*|EntityFrameworkCore|Statsarr\.Clients", "Ask a service for this");

    [Fact]
    public void ModelsAndRulesDoNotKnowTheInterface() =>
        None([..Files("Models"), ..RuleFiles()], "MudBlazor", "The component picks how it looks");

    [Fact]
    public void RulesGetTheTime() =>
        None(RuleFiles(), @"DateTime(Offset)?\.(Utc)?(Now|Today)|TimeProvider", "Use the time in RuleFacts");

    [Fact]
    public void ServicesDoNotNeedEachOtherInACircle()
    {
        var files = Files("Services").ToList();
        // A service and its interface are one, just like the types of one file and the files of one partial class.
        var owner = new Dictionary<string, string>();
        foreach (var (name, code) in files)
            foreach (Match type in Regex.Matches(code, @"^(?:public|internal) (?:\w+ )*?(?:class|record struct|record|struct|interface|enum) (\w+)", RegexOptions.Multiline))
                owner.TryAdd(type.Groups[1].Value, name);
        var types = typeof(IMatchStore).Assembly.GetTypes().Where(t => t.Namespace == typeof(IMatchStore).Namespace && !t.IsNested).ToList();
        var service = types.Where(t => t.IsInterface && owner.ContainsKey(t.Name))
            .Select(i => (Interface: owner[i.Name], Class: types.FirstOrDefault(t => t.IsClass && i.IsAssignableFrom(t))))
            .Where(x => x.Class != null).ToDictionary(x => x.Interface, x => owner[x.Class!.Name]);
        string Service(string file) => service.GetValueOrDefault(file, file);

        var needs = files.GroupBy(f => Service(owner.GetValueOrDefault(Path.GetFileName(f.Name).Split('.')[0], f.Name))).ToDictionary(g => g.Key, g => g
            .SelectMany(f => Regex.Matches(f.Code, @"(?<![.\w])[A-Z]\w+").Select(m => owner.GetValueOrDefault(m.Value))).OfType<string>()
            .Select(Service).Where(s => s != g.Key).Distinct().ToList());
        Assert.Contains(needs, n => n.Value.Count > 0);

        var (done, path) = (new HashSet<string>(), new List<string>());
        foreach (var name in needs.Keys) Follow(name);

        void Follow(string name)
        {
            if (path.IndexOf(name) is >= 0 and var start)
                Assert.Fail($"Move what they share to a file of its own: {string.Join(" > ", path.Skip(start).Append(name))}");
            if (done.Contains(name)) return;
            path.Add(name);
            foreach (var next in needs.GetValueOrDefault(name, [])) Follow(next);
            path.RemoveAt(path.Count - 1);
            done.Add(name);
        }
    }

    private static void None(IReadOnlyCollection<(string Name, string Code)> files, string pattern, string advice)
    {
        Assert.NotEmpty(files);
        var found = files.SelectMany(f => Regex.Matches(f.Code, pattern).Select(m => $"{f.Name} ({m.Value})")).Distinct().ToList();
        Assert.True(found.Count == 0, $"{advice}: {string.Join(", ", found)}");
    }

    private static List<(string Name, string Code)> RuleFiles()
    {
        var files = Files("Services/Cleanup").Concat(Files("Models")).Where(f => Rules.Contains(Path.GetFileName(f.Name))).ToList();
        Assert.Equal(Rules.Length, files.Count);
        return files;
    }

    private static List<(string Name, string Code)> Files(string folder, [CallerFilePath] string path = "")
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../../src/Statsarr"));
        return [..Directory.EnumerateFiles(Path.Combine(root, folder), "*.*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f) is ".cs" or ".razor")
            .Select(f => (Path.GetRelativePath(root, f).Replace('\\', '/'), Code(File.ReadAllText(f))))];
    }

    private static string Code(string text) => Regex.Replace(text, """@\*.*?\*@|/\*.*?\*/|(?<!:)//[^\n]*|"(\\.|[^"\\\n])*?" """.TrimEnd(), "", RegexOptions.Singleline);
}
