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
    /// <summary>The path of a separate file with the same content, which this one could be a hardlink to.</summary>
    public string? CopyOf { get; set; }
    /// <summary>When the file last changed and a fingerprint of its content, so a sleeping disk isn't woken to read it again.</summary>
    public string? Fingerprint { get; set; }
    /// <summary>When it was put in a recycle bin. Null for a file anywhere else.</summary>
    public DateTime? RecycledAt { get; set; }
    /// <summary><see cref="Gone"/> when it was looked up after the scan and no longer there. The next scan removes it.</summary>
    public DateTime LastScanned { get; set; }
    public static readonly DateTime Gone = DateTime.UnixEpoch;

    public int? DirectoryRecordId { get; set; }
    [ForeignKey("DirectoryRecordId")]
    public DirectoryRecord? Directory { get; set; }
}
