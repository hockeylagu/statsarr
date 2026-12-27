namespace Statsarr.Helpers;

public static class UrlHelper
{
    /// <summary>Dates read from the database are UTC but no longer say so, and would be taken for local time.</summary>
    public static string UtcDate(DateTime date) =>
        (date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : date).ToString("yyyy-MM-ddTHH:mm:ssZ");

    public static string EnsureScheme(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return "http://" + url;
        }
        return url;
    }
}
