using System;

namespace Statsarr.Helpers;

public static class ColorHelper
{
    public static string GetBaseColor(string? category)
    {
        return category switch
        {
            "Services" => "#2979FF", // Blue
            "Radarr" => "#FF9800", // Orange
            "Sonarr" => "#2979FF", // Blue
            "NotMatched" => "#E5A00D", // Plex Gold
            "Orphan" => "#4CAF50", // Download Green
            _ => "#E0E0E0" // Neutral light grey
        };
    }

    private static readonly string[] RadarrShades = new[]
    {
        "#FF9800", // Base
        "#E65100", // Darkest
        "#FFCC80", // Lightest
        "#EF6C00", // Rich Dark
        "#FFB74D"  // Medium Light
    };

    private static readonly string[] SonarrShades = new[]
    {
        "#2979FF", // Base
        "#0D47A1", // Darkest
        "#BBDEFB", // Lightest
        "#1565C0", // Rich Dark
        "#82B1FF"  // Medium Light
    };

    public static string GetShade(string baseColor, int? instanceIndex, string? category)
    {
        category ??= "";

        string[]? pregeneratedShades = category switch
        {
            "Radarr" => RadarrShades,
            "Sonarr" => SonarrShades,
            _ => null
        };

        if (pregeneratedShades != null)
        {
            // If index is 0 or null, return the first one (base)
            if (instanceIndex == null || instanceIndex == 0)
                return pregeneratedShades[0];

            int index = Math.Abs(instanceIndex.Value % pregeneratedShades.Length);
            return pregeneratedShades[index];
        }

        // Deterministic offset for others
        int hashVal = Math.Abs((instanceIndex?.ToString() ?? category).GetHashCode() % 6) + 1;
        double offset = (hashVal * 0.12);
        return Lighten(baseColor, offset);
    }

    public static string Lighten(string hexColor, double amount)
    {
        try
        {
            if (hexColor.StartsWith("#")) hexColor = hexColor.Substring(1);
            if (hexColor.Length == 3) hexColor = new string(new[] { hexColor[0], hexColor[0], hexColor[1], hexColor[1], hexColor[2], hexColor[2] });
            
            int r = int.Parse(hexColor.Substring(0, 2), System.Globalization.NumberStyles.HexNumber);
            int g = int.Parse(hexColor.Substring(2, 2), System.Globalization.NumberStyles.HexNumber);
            int b = int.Parse(hexColor.Substring(4, 2), System.Globalization.NumberStyles.HexNumber);

            r = (int)Math.Min(255, r + (255 - r) * amount);
            g = (int)Math.Min(255, g + (255 - g) * amount);
            b = (int)Math.Min(255, b + (255 - b) * amount);

            return $"#{r:X2}{g:X2}{b:X2}";
        }
        catch
        {
            return hexColor;
        }
    }
}
