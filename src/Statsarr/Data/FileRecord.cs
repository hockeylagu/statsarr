using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Statsarr.Data;

public class FileRecord
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string FilePath { get; set; } = string.Empty;

    public long Size { get; set; }
    public int HardlinkCount { get; set; }

    /// <summary>The same for all paths that share the same space on disk. Null when it couldn't be read.</summary>
    public string? Identity { get; set; }
    public long Allocated { get; set; }
    public DateTime LastScanned { get; set; }

    public int? DirectoryRecordId { get; set; }
    [ForeignKey("DirectoryRecordId")]
    public DirectoryRecord? Directory { get; set; }
}
