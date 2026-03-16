using System;

namespace Statsarr.Data;

public class ScanResult
{
    public int Id { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public long Size { get; set; }
    public int HardlinkCount { get; set; }
    public bool InPlex { get; set; }
    public bool InQbit { get; set; }
    public DateTime LastScanned { get; set; }
}
