using Statsarr.Models;

namespace Statsarr.Services;

public class MediaMatchCache : IMediaMatchCache
{
    private readonly object _lock = new();
    private List<MatchedMediaEntry>? _cached;

    public bool TryGet(out List<MatchedMediaEntry> entries)
    {
        lock (_lock)
        {
            if (_cached is not null)
            {
                entries = new List<MatchedMediaEntry>(_cached);
                return true;
            }
        }

        entries = [];
        return false;
    }

    public void Set(List<MatchedMediaEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        lock (_lock)
        {
            _cached = new List<MatchedMediaEntry>(entries);
        }
    }

    public void Invalidate()
    {
        lock (_lock)
        {
            _cached = null;
        }
    }
}
