using Statsarr.Models;

namespace Statsarr.Services;

public interface IMediaMatchCache
{
    bool TryGet(out List<MatchedMediaEntry> entries);
    void Set(List<MatchedMediaEntry> entries);
    void Invalidate();
}
