namespace Statsarr.Helpers;

/// <summary>Picks chart colours. The values themselves are in <see cref="Theme.AppTheme"/>.</summary>
public static class ColorHelper
{
    // Tells the instances of one service apart, such as radarr and radarr-4k.
    private static readonly (string With, int Percent)[] InstanceShades = [("", 0), ("white", 35), ("black", 25), ("white", 60), ("black", 12)];

    public static string GetBaseColor(string? category) => category switch
    {
        "Services" => "var(--app-accent)",
        "Radarr" => "var(--app-service-radarr)",
        "Sonarr" => "var(--app-service-sonarr)",
        "NotMatched" => "var(--app-service-plex)",
        "Orphan" => "var(--app-unlinked)",
        _ => "var(--app-other)"
    };

    public static string GetShade(string? category, int? instanceIndex)
    {
        var (with, percent) = InstanceShades[Math.Abs((instanceIndex ?? 0) % InstanceShades.Length)];
        return percent == 0 ? GetBaseColor(category) : Mix(GetBaseColor(category), with, percent);
    }

    public static string Mix(string color, string with, int percent) => $"color-mix(in srgb, {color}, {with} {percent}%)";

    public static string Tint(string color) => Mix(color, "transparent", 85);
}
