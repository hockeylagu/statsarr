using Statsarr.Theme;

namespace Statsarr.Helpers;

/// <summary>Picks chart colours. The values themselves are in <see cref="AppTheme"/>.</summary>
public static class ColorHelper
{
    /// <param name="service">"radarr" or "sonarr".</param>
    public static string Instance(string service, int index) => $"var(--app-service-{service}-{index % AppTheme.Instances[service].Length + 1})";

    public static string Tint(string color) => $"color-mix(in srgb, {color}, transparent 85%)";
}
