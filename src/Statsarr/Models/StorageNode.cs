using Statsarr.Helpers;
namespace Statsarr.Models;

public enum StorageKind { Movies, Shows, Unlinked, Other }

/// <summary>The Radarr or Sonarr instance that manages a file.</summary>
public record StorageService(string Name, string Color);

/// <summary>A category, title, season or file, with the space it takes.</summary>
/// <param name="search">Finds the title in Library.</param>
public class StorageNode(string name, StorageKind kind, StorageNode? parent = null, string? search = null, StorageService? service = null)
{
    public string Name { get; } = name;
    public StorageKind Kind { get; } = kind;
    public StorageNode? Parent { get; } = parent;
    public string? Search { get; } = search ?? parent?.Search;
    public List<StorageNode> Children { get; } = [];
    public long Size { get; private set; }

    /// <summary>For more than one file, the service of the largest.</summary>
    public StorageService? Service => Children.Count > 0 ? Children[0].Service : service;

    /// <summary>Every service that has a file in it.</summary>
    public IEnumerable<StorageService> Services() =>
        (Children.Count > 0 ? Children.SelectMany(c => c.Services()) : service is null ? [] : [service]).Distinct().OrderBy(s => s.Color.Contains("other")).ThenBy(s => s.Color);

    public StorageNode Add(string name, long size = 0, StorageKind? kind = null, string? search = null, StorageService? service = null)
    {
        var child = new StorageNode(name, kind ?? Kind, this, search, service);
        Children.Add(child);
        for (var node = child; node != null; node = node.Parent) node.Size += size;
        return child;
    }

    /// <summary>Stands for the smallest of what is in another node.</summary>
    public bool IsRest { get; private init; }

    /// <summary>What is left after the first ones, as one node.</summary>
    public StorageNode Rest(int skip)
    {
        var items = Children.Skip(skip).ToList();
        StorageNode real = this;
        while (real.IsRest) real = real.Parent!;
        var noun = real.Kind == StorageKind.Unlinked ? "download"
            : real.Parent?.Parent == null ? "title"
            : items[0].Children.Count > 0 ? "season" : "file";
        var rest = new StorageNode(FormattingHelper.Count(items.Count, $"smaller {noun}"), Kind, this) { IsRest = true, Size = items.Sum(i => i.Size) };
        rest.Children.AddRange(items);
        return rest;
    }

    /// <summary>Largest first.</summary>
    public void Sort()
    {
        Children.Sort((a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size) : string.CompareOrdinal(a.Name, b.Name));
        foreach (var child in Children) child.Sort();
    }

    /// <summary>From the root down to this one.</summary>
    public List<StorageNode> Path()
    {
        var path = new List<StorageNode>();
        for (var node = this; node != null; node = node.Parent) path.Insert(0, node);
        return path;
    }
}
