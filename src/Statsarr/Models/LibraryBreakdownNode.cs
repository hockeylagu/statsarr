namespace Statsarr.Models;

public class LibraryBreakdownNode
{
    public string Name { get; set; } = string.Empty;
    public long Size { get; set; }
    public List<LibraryBreakdownNode> Children { get; set; } = new();
}
