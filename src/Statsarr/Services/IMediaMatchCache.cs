using Statsarr.Models;

namespace Statsarr.Services;

public interface IMediaMatchCache
{
    bool TryGet(out List<MatchedMediaEntry> entries);
    void Set(List<MatchedMediaEntry> entries);
    void Invalidate();
}

public static class MediaMatchCacheExtensions
{
    /// <summary>Discards the saved matches when the returned scope ends, also after a failure that changed part of the data.</summary>
    public static IDisposable InvalidateWhenDone(this IMediaMatchCache? cache) => new Scope(cache);

    private sealed class Scope(IMediaMatchCache? cache) : IDisposable
    {
        public void Dispose() => cache?.Invalidate();
    }
}
