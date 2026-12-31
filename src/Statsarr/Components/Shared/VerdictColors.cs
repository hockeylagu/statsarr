using MudBlazor;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Components.Shared;

/// <summary>
/// The colours mean the same everywhere: red for deleting and for what failed, orange for what someone has to look at or decide,
/// green for what is safe or works, and none for what waits by itself or only is a fact.
/// </summary>
public static class VerdictColors
{
    public static Color Of(VerdictKind kind) => kind switch
    {
        VerdictKind.Yes or VerdictKind.Marked => Color.Error,
        VerdictKind.Probably or VerdictKind.Check or VerdictKind.Unknown => Color.Warning,
        VerdictKind.Maybe or VerdictKind.NotYet => Color.Default,
        _ => Color.Success
    };

    public static Color Of(DeletionPriority level) => level switch
    {
        DeletionPriority.Critical => Color.Error,
        DeletionPriority.Important => Color.Warning,
        _ => Color.Default
    };
}
