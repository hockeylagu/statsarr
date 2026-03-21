using Statsarr.Models;

namespace Statsarr.Services;

public interface IStorageEfficiencyService
{
    LibraryBreakdownNode GetLibraryBreakdown(IEnumerable<MatchedMediaEntry> entries);
}
