using Statsarr.Models;

namespace Statsarr.Services;

public interface IMovieMatchingService
{
    Task<List<MatchedMovieEntry>> GetMatchedMoviesAsync(CancellationToken ct = default);
}
