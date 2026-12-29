using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Statsarr.Clients;

namespace Statsarr.Helpers;

/// <summary>Says in plain words why an app could not be reached or read. It never holds a key, a password or a full address.</summary>
public static class SyncFailure
{
    /// <summary>Statsarr runs in a container, where localhost is not the server that it runs on.</summary>
    private static readonly bool InContainer = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";

    public static string Describe(Exception ex, string app, string? url = null) => Describe(ex, app, url, InContainer);

    public static string Describe(Exception ex, string app, string? url, bool inContainer)
    {
        var address = Address(url);
        switch (ex)
        {
            case PlexAuthenticationException:
                return ex.Message;
            // Each instance has its own reason in it already.
            case InvalidOperationException { InnerException: AggregateException }:
                return ex.Message;
            case HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }:
                return $"{app} refused the {(app == "qBittorrent" ? "login" : app == "Plex" ? "sign-in" : "API key")}.";
            case HttpRequestException { StatusCode: HttpStatusCode.NotFound }:
            case JsonException:
            case KeyNotFoundException:
                return WrongApp(app, address);
            case HttpRequestException { StatusCode: { } status }:
                return (int)status >= 500 ? $"{app} has a problem of its own (error {(int)status})." : $"{app} gave an unexpected answer ({(int)status}). Check the URL.";
            case HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError }:
                return $"Can't find {address ?? app}. Check the URL.";
            case HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }:
                return $"Can't make a secure connection to {address ?? app}. Check https and the certificate.";
            case HttpRequestException:
                return $"Can't reach {(address == null ? app : $"{app} at {address}")}. " + (inContainer && IsLocal(url)
                    ? "In Docker, localhost is Statsarr itself: use the address of the server."
                    : "Check that it runs, and the URL.");
            case TimeoutException:
            case OperationCanceledException:
                return $"{app} did not answer in time.";
            case HttpIOException:
                return $"{app} stopped answering halfway.";
            case UriFormatException:
                return "The URL is not valid.";
            // Statsarr's own messages. Those of a library say nothing to a reader.
            case InvalidDataException:
            case InvalidOperationException when Regex.IsMatch(ex.Message, $@"\b{Regex.Escape(app)}\b", RegexOptions.IgnoreCase):
                return Regex.IsMatch(ex.Message, "invalid api ?key", RegexOptions.IgnoreCase) ? $"{app} refused the API key." : ex.Message;
            case IOException or UnauthorizedAccessException:
                return ex.Message;
            default:
                return "Something went wrong in Statsarr. The logs say what.";
        }
    }

    public static string WrongApp(string app, string? address) => $"{(address == null ? "Something" : address)} answers, but it is not {app}. Check the URL.";

    /// <summary>A stored reason. Older versions only stored the name of the error.</summary>
    public static string? Readable(string? stored) =>
        string.IsNullOrWhiteSpace(stored) ? null : stored.Contains(' ') ? stored : "Sync again to see why.";

    /// <summary>Only the server and its port: the rest of an address can hold a login or a key.</summary>
    public static string? Address(string? url) =>
        !string.IsNullOrWhiteSpace(url) && Uri.TryCreate(UrlHelper.EnsureScheme(url), UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Authority : null;

    private static bool IsLocal(string? url) => Uri.TryCreate(UrlHelper.EnsureScheme(url ?? ""), UriKind.Absolute, out var uri) && uri.IsLoopback;
}
