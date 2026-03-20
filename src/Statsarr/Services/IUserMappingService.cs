using Statsarr.Data;

namespace Statsarr.Services;

public interface IUserMappingService
{
    Task<List<UserMapping>> GetMappingsAsync();
    Task AddMappingAsync(UserMapping mapping);
    Task DeleteMappingAsync(int id);
    Task<string?> GetTautulliUserAsync(string seerUsername);
}
