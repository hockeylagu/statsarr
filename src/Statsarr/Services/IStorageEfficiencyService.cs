using Statsarr.Models;

namespace Statsarr.Services;

public interface IStorageEfficiencyService
{
    MediaDonutModel GetMovieDonut(IEnumerable<MatchedMediaEntry> entries);
    MediaDonutModel GetShowDonut(IEnumerable<MatchedMediaEntry> entries);
}
