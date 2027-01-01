namespace Statsarr.Models;

/// <summary>Whether the files of a title share their space on the disk with another path, such as their download.</summary>
/// <param name="Found">How many of the files the last scan saw.</param>
/// <param name="Links">The paths of each file that has more than one.</param>
/// <param name="Alone">The names of the files that have only one.</param>
public sealed record FileLinks(int Found, List<int> Links, HashSet<string> Alone)
{
    public bool All => Alone.Count == 0;
    public bool Some => !All && Links.Count > 0;

    public string Text => Some ? $"{Links.Count} of {Found} hardlinked"
        : !All ? "Not hardlinked"
        : Links.Distinct().Count() > 1 ? "All hardlinked"
        : $"{Links[0]} links{(Found > 1 ? " each" : "")}";
}
