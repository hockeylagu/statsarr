using Statsarr.Data;

namespace Statsarr.Services;

public record LibraryItem(string Key, DateTime Added, int? Movie, int? Show, int Season, int Episode)
{
    /// <summary>Whether its plays say how much of it was watched.</summary>
    public bool IsKnown(ILookup<string, TautulliHistoryRecord> plays) =>
        !string.IsNullOrWhiteSpace(Key) && !plays[Key].Any(w => w.Duration == 0 && w.PercentComplete == 0);
}
