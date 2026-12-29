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

    /// <summary>The account in Tautulli of the person who asked for it in Seer.</summary>
    public static string RequesterOf(IEnumerable<UserMapping> mappings, SeerRequestRecord request) =>
        mappings.FirstOrDefault(m => Same(m.SeerUsername, request.RequestedByUsername))?.TautulliUsername
            ?? (string.IsNullOrWhiteSpace(request.PlexUsername) ? request.RequestedByUsername : request.PlexUsername);

    /// <summary>Whether the person who plays as <paramref name="viewer"/> in Tautulli asked for it in Seer.</summary>
    public static bool IsRequester(IEnumerable<UserMapping> mappings, SeerRequestRecord? request, string viewer) =>
        request != null && Same(RequesterOf(mappings, request), viewer);

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
