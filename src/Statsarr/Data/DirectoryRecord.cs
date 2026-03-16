using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Statsarr.Data;

public class DirectoryRecord
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string Name { get; set; } = string.Empty;

    [Required]
    public string FullPath { get; set; } = string.Empty;

    public int? ParentId { get; set; }

    [ForeignKey("ParentId")]
    public DirectoryRecord? Parent { get; set; }

    public ICollection<DirectoryRecord> SubDirectories { get; set; } = new List<DirectoryRecord>();

    public ICollection<FileRecord> Files { get; set; } = new List<FileRecord>();
}
