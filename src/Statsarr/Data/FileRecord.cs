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
    public DateTime LastScanned { get; set; }

    public int? DirectoryRecordId { get; set; }
    [ForeignKey("DirectoryRecordId")]
    public DirectoryRecord? Directory { get; set; }
}
