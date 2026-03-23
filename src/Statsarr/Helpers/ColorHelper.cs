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

    public static string GetShade(string baseColor, string? groupKey, string? category)
    {
        groupKey ??= "";
        category ??= "";

        // If the groupKey starts with or matches the category (e.g. "sonarr" in "Sonarr"), it's the base
        if (groupKey.Equals(category, StringComparison.OrdinalIgnoreCase) ||
            (groupKey.Length > category.Length && groupKey.StartsWith(category, StringComparison.OrdinalIgnoreCase)))
        {
            // Only use base color if it's the "principal" instance (shortest name usually)
            // For now, if they are equal, it's the base.
            if (groupKey.Equals(category, StringComparison.OrdinalIgnoreCase))
                return baseColor;
        }

        // Deterministic offset for others, but larger range to make it obvious
        int hash = Math.Abs(groupKey.GetHashCode() % 6) + 1; // 1-6
        double offset = (hash * 0.12); // Steps: 0.12, 0.24, 0.36, 0.48, 0.60, 0.72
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
