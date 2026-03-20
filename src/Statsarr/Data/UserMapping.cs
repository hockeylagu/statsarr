using System.ComponentModel.DataAnnotations;

namespace Statsarr.Data;

public class UserMapping
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string SeerUsername { get; set; } = string.Empty;

    [Required]
    public string TautulliUsername { get; set; } = string.Empty;
}
