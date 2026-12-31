using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

public class MediaMatchingService : IMediaMatchingService
{
    private readonly IPlexService _plexService;
    private readonly IQbittorrentService _qbitService;
    private readonly IRadarrService _radarrService;
    private readonly ISonarrService _sonarrService;
    private readonly ITautulliService _tautulliService;
    private readonly ISeerService _seerService;
    private readonly IDeletionRuleService _deletionRuleService;
    private readonly AllocationVerifier _allocationVerifier;
    private readonly IManualMatchService _manualMatchService;
    private readonly ILogger<MediaMatchingService> _logger;
    private readonly IMatchStore _matchStore;
    private readonly IServiceHealthService _healthService;
    private readonly CleanupHistory _cleanups;
    private readonly GoneFiles _goneFiles;

    public MediaMatchingService(
        IPlexService plexService,
        IQbittorrentService qbitService,
        IRadarrService radarrService,
        ISonarrService sonarrService,
        ITautulliService tautulliService,
        ISeerService seerService,
        IDeletionRuleService deletionRuleService,
        IManualMatchService manualMatchService,
        ILogger<MediaMatchingService> logger,
        IMatchStore matchStore,
        IServiceHealthService healthService,
        AllocationVerifier allocationVerifier,
        CleanupHistory cleanups,
        GoneFiles goneFiles)
    {
        _goneFiles = goneFiles;
        _cleanups = cleanups;
        _allocationVerifier = allocationVerifier;
        _plexService = plexService;
        _qbitService = qbitService;
        _radarrService = radarrService;
        _sonarrService = sonarrService;
        _tautulliService = tautulliService;
        _seerService = seerService;
        _deletionRuleService = deletionRuleService;
        _manualMatchService = manualMatchService;
        _logger = logger;
        _matchStore = matchStore;
        _healthService = healthService;
    }

    public async Task<List<MatchedMediaEntry>> GetMatchedMediaAsync(CancellationToken ct = default) =>
        (await UpdateAsync(ct)).All ?? await _matchStore.LoadHydratedAsync(ct: ct);

    public async Task<List<MatchedMediaEntry>> GetGroupsAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default)
    {
        await UpdateAsync(ct);
        return await LoadTitlesAsync(keys, ct);
    }

    public async Task<List<MatchedMediaEntry>> LoadTitlesAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default) =>
        keys.Count == 0 ? [] : await _matchStore.LoadHydratedAsync(await _matchStore.FindGroupsAsync(keys, ct), ct);

    public async Task<List<LibraryTitle>> GetLibraryAsync(CancellationToken ct = default)
    {
        await UpdateAsync(ct);
        return await _matchStore.LoadLibraryAsync(ct);
    }

    public async Task<List<TitleSummary>> GetMatchSummaryAsync(CancellationToken ct = default)
    {
        await UpdateAsync(ct);
        return await _matchStore.LoadTopLevelAsync(ct);
    }

    public Task RebuildMatchesAsync(CancellationToken ct = default) => UpdateAsync(ct, relink: true);

    public async Task<bool> UpdateMatchesAsync(CancellationToken ct = default) => (await UpdateAsync(ct)).Changed;

    // Several pages can ask at once, and the first one does it for all.
    private static readonly SemaphoreSlim Calculating = new(1, 1);

    // Every build has another ID, so after an update everything stored is calculated again with the new rules and texts.
    private static readonly string LinksKey = $"build {typeof(MediaMatchingService).Module.ModuleVersionId:N}";

    /// <summary>Calculates what is out of date: everything after a sync, all scores on another day, or only the titles that a choice changed.</summary>
    /// <returns>Whether something was, and all titles when they were loaded for it.</returns>
    private async Task<(bool Changed, List<MatchedMediaEntry>? All)> UpdateAsync(CancellationToken ct, bool relink = false)
    {
        var scoresKey = await BuildScoresKeyAsync(ct);
        if (!relink && (await _matchStore.GetStateAsync(ct)).IsCurrent(LinksKey, scoresKey)) return default;
        await Calculating.WaitAsync(ct);
        try
        {
            scoresKey = await BuildScoresKeyAsync(ct);
            var state = await _matchStore.GetStateAsync(ct);
            if (relink || !state.HasLinks(LinksKey)) return (true, await LinkAsync(state with { LinksKey = LinksKey, ScoresKey = scoresKey }, ct));
            if (state.ScoresKey != scoresKey) return (true, await ScoreAsync(state with { ScoresKey = scoresKey }, null, ct));
            if (state.ChangedGroups.Length == 0) return default;
            await ScoreAsync(state, state.ChangedGroups, ct);
            return (true, null);
        }
        finally
        {
            Calculating.Release();
        }
    }

    private async Task<List<MatchedMediaEntry>> LinkAsync(MatchState state, CancellationToken ct)
    {
        var (entries, firstPlay) = await ComputeMatchesAsync(ct);
        await _matchStore.SaveAsync(entries, state with { FirstPlay = firstPlay }, ct);
        // Something changed since, such as a mark. The next calculation has it.
        if (await _matchStore.GetStateAsync(ct) is var now && now.Revision == state.Revision && now.Choices == state.Choices) await UpdateCleanupsAsync(entries, true, ct);
        return entries;
    }

    /// <param name="groups">Only the titles of these groups, or null for all of them.</param>
    private async Task<List<MatchedMediaEntry>> ScoreAsync(MatchState state, int[]? groups, CancellationToken ct)
    {
        if (groups != null) groups = await _cleanups.WithSharedFilesAsync(groups, ct);
        var entries = await _matchStore.LoadHydratedAsync(groups, ct);
        await _deletionRuleService.ScoreAsync(entries, state.FirstPlay, ct);
        await _matchStore.SaveScoresAsync(entries, state, groups == null, ct);
        await UpdateCleanupsAsync(entries, groups == null, ct);
        return entries;
    }

    private async Task UpdateCleanupsAsync(List<MatchedMediaEntry> entries, bool all, CancellationToken ct)
    {
        try
        {
            await _cleanups.UpdateAsync(entries, all, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not update the cleanup history");
        }
    }

    // What changes scores without anyone changing something: the day, and an app or a scan that is out of date.
    private async Task<string> BuildScoresKeyAsync(CancellationToken ct)
    {
        var day = $"{DateOnly.FromDateTime(DateTime.Now):O}";
        var summary = await _healthService.GetHealthSummaryAsync(ct);
        return $"{day}|{string.Join(";", summary.Items.OrderBy(i => i.Name, StringComparer.Ordinal).Select(i => $"{i.Name}={(int)i.State}"))}";
    }

    private async Task<(List<MatchedMediaEntry> Entries, DateTime? FirstPlay)> ComputeMatchesAsync(CancellationToken ct)
    {
        _logger.LogDebug("Starting media matching...");

        try
        {
            // This runs after quick syncs too, so it must not wake the disks.
            await _goneFiles.CompareChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not check which files of Plex are gone from the disk");
        }

        var sources = await LoadSourcesAsync(ct);
        var results = SeasonGroups.Group(await new TitleLinker(sources, _logger).LinkAsync(_allocationVerifier, ct), sources);
        TitleActivity.Add(results, sources);

        // In the order in which they are stored.
        results = [.. results.OrderBy(r => r.FileName)];
        var firstPlay = await _deletionRuleService.FindFactsAsync(results, ct);
        await _deletionRuleService.ScoreAsync(results, firstPlay, ct);

        _logger.LogDebug("Successfully matched {Total} media entries.", results.Count);

        var statusSummary = results.GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .OrderBy(s => s.Status);

        foreach (var s in statusSummary)
        {
            _logger.LogDebug("Match Status Summary - {Status}: {Count}", s.Status, s.Count);
        }

        return (results, firstPlay);
    }

    private async Task<TitleSources> LoadSourcesAsync(CancellationToken ct)
    {
        // Load all independent service datasets concurrently (SQLite WAL allows concurrent readers).
        // SQLite reads on the thread that asks, so each needs its own.
        var radarrLookupTask = Task.Run(() => _radarrService.GetMovieFileLookupAsync(ct), ct);
        var sonarrLookupTask = Task.Run(() => _sonarrService.GetEpisodeFileLookupAsync(ct), ct);
        var plexMoviesTask = Task.Run(() => _plexService.GetMovieRecordsAsync(ct), ct);
        var plexEpisodesTask = Task.Run(() => _plexService.GetEpisodeRecordsAsync(ct: ct), ct);
        var tautulliHistoryTask = Task.Run(() => _tautulliService.GetHistoryRecordsAsync(ct), ct);
        var torrentsTask = Task.Run(() => _qbitService.GetTorrentsAsync(ct), ct);
        var torrentFilesTask = Task.Run(() => _qbitService.GetTorrentFileRecordsAsync(ct), ct);
        var seerRequestsTask = Task.Run(() => _seerService.GetRequestRecordsAsync(ct), ct);
        var manualMatchesTask = Task.Run(() => _manualMatchService.GetManualMatchesAsync(ct), ct);
        var plexShowsTask = Task.Run(() => _plexService.GetShowRecordsAsync(ct), ct);

        await Task.WhenAll(radarrLookupTask, sonarrLookupTask, plexMoviesTask, plexEpisodesTask, tautulliHistoryTask,
            torrentsTask, torrentFilesTask, seerRequestsTask, manualMatchesTask, plexShowsTask);

        var plexMovies = await plexMoviesTask;
        var plexEpisodes = await plexEpisodesTask;
        // Plex keeps a deleted file until its trash is emptied. It takes no space, and there is nothing left to decide.
        foreach (var movie in plexMovies) movie.MediaFiles.RemoveAll(f => f.IsGone);
        foreach (var episode in plexEpisodes) episode.MediaFiles.RemoveAll(f => f.IsGone);

        return new(await radarrLookupTask, await sonarrLookupTask, plexMovies, plexEpisodes, await plexShowsTask,
            await torrentsTask, await torrentFilesTask, await tautulliHistoryTask, await seerRequestsTask, await manualMatchesTask);
    }
}
