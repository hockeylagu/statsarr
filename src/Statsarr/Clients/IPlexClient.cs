using System.Net;
using Statsarr.Models;

namespace Statsarr.Clients;

public record PlexServer(string Url, string Token, string ClientIdentifier);

/// <summary>Plex refused the token (401), or a short-lived token has expired (498).</summary>
public class PlexAuthenticationException(HttpStatusCode status)
    : HttpRequestException("Plex rejected the saved sign-in. Sign in with Plex again in Settings.", null, status);

public interface IPlexClient
{
    Task<(string PinId, string Code)> GetOAuthPinAsync(string clientIdentifier, CancellationToken cancellationToken = default);
    Task<string?> CheckOAuthPinAsync(string pinId, string clientIdentifier, CancellationToken cancellationToken = default);
    /// <summary>Exchanges an account token for the token of the server at <paramref name="url"/>, or null if the account has no such server.</summary>
    Task<string?> GetServerTokenAsync(string url, string accountToken, string clientIdentifier, CancellationToken cancellationToken = default);
    /// <summary>The id of the server itself, used in links to its titles.</summary>
    Task<string?> GetMachineIdAsync(PlexServer server, CancellationToken cancellationToken = default);
    Task<List<PlexLibrary>> GetLibrariesAsync(PlexServer server, CancellationToken cancellationToken = default);
    /// <summary>The files of one movie, or of every episode of one show. Fails with "not found" when Plex doesn't have it.</summary>
    /// <summary>The hour, in the time of the server, when Plex starts its nightly maintenance.</summary>
    Task<int?> GetMaintenanceHourAsync(PlexServer server, CancellationToken cancellationToken = default);
    Task<List<string>> GetFilePathsAsync(PlexServer server, string key, CancellationToken cancellationToken = default);
    /// <summary>Forgets the titles and files of a library that Plex can't find any more. No file is deleted.</summary>
    Task EmptyTrashAsync(PlexServer server, string libraryId, CancellationToken cancellationToken = default);
    /// <summary>A small answer that changes when a movie or episode was added, replaced or removed.</summary>
    Task<string?> GetContentKeyAsync(PlexServer server, PlexLibrary library, CancellationToken cancellationToken = default);
    Task<List<PlexMovie>> GetMoviesAsync(PlexServer server, string libraryId, CancellationToken cancellationToken = default);
    Task<List<PlexShow>> GetShowsAsync(PlexServer server, string libraryId, CancellationToken cancellationToken = default);
    Task<List<PlexEpisode>> GetEpisodesAsync(PlexServer server, string libraryId, CancellationToken cancellationToken = default);
}
