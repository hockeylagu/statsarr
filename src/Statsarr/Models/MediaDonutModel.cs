namespace Statsarr.Models;

public class MediaDonutModel
{
    public string Title { get; set; } = string.Empty;
    public long TotalSize { get; set; }
    public List<MediaDonutDataPoint> DataPoints { get; set; } = new(); // Hierarchical
    public List<MediaDonutDataPoint> DirectDataPoints { get; set; } = new(); // Flattened (Direct to items)
}

public class MediaDonutDataPoint
{
    public string Label { get; set; } = string.Empty;
    public long Size { get; set; }
    public List<MediaDonutDataPoint> Children { get; set; } = new();
    public string? Category { get; set; }
    public int? InstanceIndex { get; set; }
}
