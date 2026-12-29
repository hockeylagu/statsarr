using Statsarr.Data;

namespace Statsarr.Services;

/// <summary>The names that were synced.</summary>
/// <param name="Requesters">From Seer, those without plays first.</param>
/// <param name="Viewers">From Tautulli.</param>
/// <param name="Unmatched">Requesters whose Plex name has no plays.</param>
public record UserNames(List<string> Requesters, List<string> Viewers, List<string> Unmatched);

public interface IUserMappingService
{
    Task<List<UserMapping>> GetMappingsAsync();
    /// <returns>False when the Seer name already has a link: a request has one person.</returns>
    Task<bool> AddMappingAsync(UserMapping mapping);
    Task<UserNames> GetNamesAsync();
    /// <summary>The name that Tautulli shows for an account, or null when it has no plays.</summary>
    Task<string?> GetDisplayNameAsync(string tautulliUser);
    Task DeleteMappingAsync(int id);
    Task<string?> GetTautulliUserAsync(string seerUsername);
}
