using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services;
using Statsarr.Tests.TestSupport;
using Xunit;

namespace Statsarr.Tests.Retention;

/// <summary>Titles to score.</summary>
internal static class RuleSamples
{
    public const long GiB = 1024L * 1024 * 1024;

    public static DeletionRuleService CreateService(
        List<UserMapping>? mappings = null,
        DeletionRuleOptions? options = null,
        IRetentionPolicyService? retentionPolicyService = null,
        IAppConfigService? appConfigService = null)
    {
        var mappingService = new Mock<IUserMappingService>();
        mappingService.Setup(m => m.GetMappingsAsync())
            .ReturnsAsync(mappings ?? new List<UserMapping>());

        return Parts.Rules(mappingService.Object, options, retentionPolicyService, appConfigService);
    }

    public static MatchedMediaEntry CreateMovieEntry(
        string fileName = "Movie.mkv",
        long sizeBytes = 10 * GiB,
        DateTime? addedAt = null,
        bool monitored = false,
        int tmdbId = 1001,
        MatchStatus status = MatchStatus.PlexAndRadarr)
    {
        return new MatchedMediaEntry
        {
            FileName = fileName,
            Status = status,
            PlexMovie = new PlexMovieRecord
            {
                PlexKey = $"plex-{tmdbId}",
                Title = fileName,
                TmdbId = tmdbId,
                AddedAt = addedAt ?? DateTime.UtcNow.AddDays(-730)
            },
            PlexFile = new PlexMovieFileRecord
            {
                FilePath = $"/movies/{fileName}",
                Size = sizeBytes
            },
            RadarrMovie = new RadarrMovieRecord
            {
                Id = 1,
                RadarrMovieId = 1,
                Title = fileName,
                TmdbId = tmdbId,
                Monitored = monitored
            }
        };
    }

    // An old play on another title: unwatched days are only counted from the first recorded play.
    public static TautulliHistoryRecord HistoryStart(int daysAgo) =>
        new() { PlexKey = "first", User = "Alice", WatchedAt = DateTime.UtcNow.AddDays(-daysAgo), Duration = 6000, PercentComplete = 100 };

    public static MatchedMediaEntry CreateEpisode(int season, int episode) => new()
    {
        FileName = $"S{season}E{episode}",
        PlexEpisode = new() { PlexKey = $"{season}-{episode}", ShowPlexKey = "show", SeasonNumber = season, EpisodeNumber = episode, AddedAt = DateTime.UtcNow.AddDays(-1000) },
        PlexEpisodeFile = new() { Size = GiB }
    };

    public static MatchedMediaEntry CreateSeason(int season) => new()
    {
        FileName = $"Show - Season {season}",
        IsSeasonGroup = true,
        SeasonNumber = season,
        EpisodeCount = 2,
        PlexEpisode = CreateEpisode(season, 1).PlexEpisode,
        GroupedEntries = [CreateEpisode(season, 1), CreateEpisode(season, 2)]
    };

    public static void Watch(MatchedMediaEntry episode, string user, int daysAgo) => episode.TautulliHistory.Add(
        new() { PlexKey = episode.PlexEpisode!.PlexKey, User = user, WatchedAt = DateTime.UtcNow.AddDays(-daysAgo), Duration = 2500, PercentComplete = 100 });
}
