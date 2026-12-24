namespace Statsarr.Helpers;

public static class ServiceUrl
{
    public static string? Validate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        var candidate = trimmed.Contains("://", StringComparison.Ordinal)
            ? trimmed
            : UrlHelper.EnsureScheme(trimmed);

        return Uri.TryCreate(candidate, UriKind.Absolute, out var uri) &&
               uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host)
            ? null
            : "Enter a valid host, IP:port, or http(s):// URL.";
    }
}
