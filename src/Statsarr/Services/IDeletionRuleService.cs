using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public interface IDeletionRuleService
{
    /// <summary>Finds what the scores need from outside of a title and those it depends on, such as the space it would free. Needs every title.</summary>
    /// <returns>The first known play, for <see cref="ScoreAsync"/>.</returns>
    Task<DateTime?> FindFactsAsync(List<MatchedMediaEntry> entries, CancellationToken ct = default);

    /// <summary>Applies the choices and the rules. Works for some titles only, when all that depend on each other are there (<see cref="TitleRecord.GroupId"/>).</summary>
    Task ScoreAsync(List<MatchedMediaEntry> entries, DateTime? firstPlay, CancellationToken ct = default);
}
