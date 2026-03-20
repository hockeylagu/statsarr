namespace Statsarr.Helpers;

public static class UrlHelper
{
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
