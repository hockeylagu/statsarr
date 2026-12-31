using System.Text.RegularExpressions;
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
    private readonly AllocationVerifier? _allocationVerifier;
    private readonly IManualMatchService _manualMatchService;
    private readonly ILogger<MediaMatchingService> _logger;
    private readonly IMatchStore? _matchStore;
    private readonly IServiceHealthService? _healthService;
    private readonly IRetentionPolicyService? _retentionPolicyService;
    private readonly CleanupHistory? _cleanups;
    private readonly GoneFiles? _goneFiles;

    private const long MinExactSizeFallbackBytes = 10L * 1024 * 1024; // 10 MiB

    internal static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".wmv", ".mov", ".flv", ".webm", ".m4v", ".mpg", ".mpeg"
    };

    // Matches S01E01, S01E01E02, S01E01-E02, S01E01_E02, S01E01-02, S01E01E02E03
    private static readonly Regex SeasonEpisodeRegex = new(
        @"S(?<season>\d{1,3})E(?<ep1>\d{1,3})(?<rest>(?:(?:[-_]?E|[-_])\d{1,3})*)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ExtraEpisodeTokenRegex = new(
        @"(?<sep>[-_]?E|[-_])(?<ep>\d{1,3})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex TmdbTagRegex = new(
        @"\{tmdb-(?<id>\d+)\}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex TvdbTagRegex = new(
        @"\{tvdb-(?<id>\d+)\}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private sealed class PlexMappedEntry
    {
        public PlexMovieRecord? Movie { get; init; }
        public PlexMovieFileRecord? MovieFile { get; init; }
        public PlexEpisodeRecord? Episode { get; init; }
        public PlexEpisodeFileRecord? EpisodeFile { get; init; }
        public List<PlexEpisodeRecord> AdditionalEpisodes { get; } = new();
        public bool ViaBridge { get; init; }
    }

    private sealed class QbitMappedFile
    {
        public TorrentRecord? Torrent { get; init; }
        public TorrentFileRecord File { get; init; } = null!;
        public bool ViaBridge { get; init; }
        public bool ViaDownloadHash { get; init; }
    }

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
        IMatchStore? matchStore = null,
        IServiceHealthService? healthService = null,
        IRetentionPolicyService? retentionPolicyService = null,
        AllocationVerifier? allocationVerifier = null,
        CleanupHistory? cleanups = null,
        GoneFiles? goneFiles = null)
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
        _retentionPolicyService = retentionPolicyService;
    }

    public async Task<List<MatchedMediaEntry>> GetMatchedMediaAsync(CancellationToken ct = default)
    {
        if (_matchStore == null) return (await ComputeMatchesAsync(ct)).Entries;
        return (await UpdateAsync(_matchStore, ct)).All ?? await _matchStore.LoadHydratedAsync(ct: ct);
    }

    public async Task<List<MatchedMediaEntry>> GetGroupsAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default)
    {
        if (_matchStore == null) return (await ComputeMatchesAsync(ct)).Entries;
        await UpdateAsync(_matchStore, ct);
        return await LoadTitlesAsync(keys, ct);
    }

    public async Task<List<MatchedMediaEntry>> LoadTitlesAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default) =>
        _matchStore == null || keys.Count == 0 ? [] : await _matchStore.LoadHydratedAsync(await _matchStore.FindGroupsAsync(keys, ct), ct);

    public async Task<List<LibraryTitle>> GetLibraryAsync(CancellationToken ct = default)
    {
        var store = _matchStore ?? throw new InvalidOperationException("Only stored titles can be listed.");
        await UpdateAsync(store, ct);
        return await store.LoadLibraryAsync(ct);
    }

    public async Task<List<TitleSummary>> GetMatchSummaryAsync(CancellationToken ct = default)
    {
        if (_matchStore == null) return [.. (await ComputeMatchesAsync(ct)).Entries.Select(TitleSummary.Of)];
        await UpdateAsync(_matchStore, ct);
        return await _matchStore.LoadTopLevelAsync(ct);
    }

    public async Task RebuildMatchesAsync(CancellationToken ct = default)
    {
        if (_matchStore != null) await UpdateAsync(_matchStore, ct, relink: true);
    }

    public async Task<bool> UpdateMatchesAsync(CancellationToken ct = default) => _matchStore != null && (await UpdateAsync(_matchStore, ct)).Changed;

    // Several pages can ask at once, and the first one does it for all.
    private static readonly SemaphoreSlim Calculating = new(1, 1);

    private static readonly string LinksKey = $"rules{DeletionRuleService.RulesVersion}";

    /// <summary>Calculates what is out of date: everything after a sync, all scores on another day, or only the titles that a choice changed.</summary>
    /// <returns>Whether something was, and all titles when they were loaded for it.</returns>
    private async Task<(bool Changed, List<MatchedMediaEntry>? All)> UpdateAsync(IMatchStore store, CancellationToken ct, bool relink = false)
    {
        var scoresKey = await BuildScoresKeyAsync(ct);
        if (!relink && (await store.GetStateAsync(ct)).IsCurrent(LinksKey, scoresKey)) return default;
        await Calculating.WaitAsync(ct);
        try
        {
            scoresKey = await BuildScoresKeyAsync(ct);
            var state = await store.GetStateAsync(ct);
            if (relink || !state.HasLinks(LinksKey)) return (true, await LinkAsync(store, state with { LinksKey = LinksKey, ScoresKey = scoresKey }, ct));
            if (state.ScoresKey != scoresKey) return (true, await ScoreAsync(store, state with { ScoresKey = scoresKey }, null, ct));
            if (state.ChangedGroups.Length == 0) return default;
            await ScoreAsync(store, state, state.ChangedGroups, ct);
            return (true, null);
        }
        finally
        {
            Calculating.Release();
        }
    }

    private async Task<List<MatchedMediaEntry>> LinkAsync(IMatchStore store, MatchState state, CancellationToken ct)
    {
        var (entries, firstPlay) = await ComputeMatchesAsync(ct);
        await store.SaveAsync(entries, state with { FirstPlay = firstPlay }, ct);
        // Something changed since, such as a mark. The next calculation has it.
        if (await store.GetStateAsync(ct) is var now && now.Revision == state.Revision && now.Choices == state.Choices) await UpdateCleanupsAsync(entries, true, ct);
        return entries;
    }

    /// <param name="groups">Only the titles of these groups, or null for all of them.</param>
    private async Task<List<MatchedMediaEntry>> ScoreAsync(IMatchStore store, MatchState state, int[]? groups, CancellationToken ct)
    {
        if (groups != null && _cleanups != null) groups = await _cleanups.WithSharedFilesAsync(groups, ct);
        var entries = await store.LoadHydratedAsync(groups, ct);
        await _deletionRuleService.ScoreAsync(entries, state.FirstPlay, ct);
        await store.SaveScoresAsync(entries, state, groups == null, ct);
        await UpdateCleanupsAsync(entries, groups == null, ct);
        return entries;
    }

    private async Task UpdateCleanupsAsync(List<MatchedMediaEntry> entries, bool all, CancellationToken ct)
    {
        if (_cleanups == null) return;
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
        if (_healthService == null) return day;
        var summary = await _healthService.GetHealthSummaryAsync(ct);
        return $"{day}|{string.Join(";", summary.Items.OrderBy(i => i.Name, StringComparer.Ordinal).Select(i => $"{i.Name}={(int)i.State}"))}";
    }

    private async Task<(List<MatchedMediaEntry> Entries, DateTime? FirstPlay)> ComputeMatchesAsync(CancellationToken ct)
    {
        _logger.LogDebug("Starting media matching...");

        if (_goneFiles != null)
        {
            try
            {
                // This runs after quick syncs too, so it must not wake the disks.
                await _goneFiles.CompareChangesAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Could not check which files of Plex are gone from the disk");
            }
        }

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

        await Task.WhenAll(
            radarrLookupTask,
            sonarrLookupTask,
            plexMoviesTask,
            plexEpisodesTask,
            tautulliHistoryTask,
            torrentsTask,
            torrentFilesTask,
            seerRequestsTask,
            manualMatchesTask,
            plexShowsTask);

        // 1. Get lookup data
        var radarrLookup = await radarrLookupTask;
        var sonarrLookup = await sonarrLookupTask;

        var radarrByFile = radarrLookup.MovieByImportedFile;
        var sonarrByFile = sonarrLookup.EpisodeByImportedFile;

        var radarrBridge = radarrLookup.SourceToImportedMap;
        var sonarrBridge = sonarrLookup.SourceToImportedMap;

        // 2. Map Plex (Movies and Episodes)
        var plexMovies = await plexMoviesTask;
        var plexEpisodes = await plexEpisodesTask;
        // Plex keeps a deleted file until its trash is emptied. It takes no space, and there is nothing left to decide.
        foreach (var movie in plexMovies) movie.MediaFiles.RemoveAll(f => f.IsGone);
        foreach (var episode in plexEpisodes) episode.MediaFiles.RemoveAll(f => f.IsGone);

        var plexByFile = MapPlexMedia(plexMovies, plexEpisodes, radarrBridge, sonarrBridge);

        // 3. Map Tautulli history
        var tautulliHistory = await tautulliHistoryTask;
        var tautulliByPlexKey = tautulliHistory
            .GroupBy(t => t.PlexKey)
            .ToDictionary(g => g.Key, g => g.ToList());

        // 4. Map qBit torrents (supporting cross-seeds and DownloadId hash bridges)
        var torrents = await torrentsTask;
        var torrentFiles = await torrentFilesTask;
        var unpackedTorrents = new Dictionary<string, List<TorrentRecord>>(StringComparer.OrdinalIgnoreCase);
        var qbitByFile = MapQbitTorrents(
            torrents,
            torrentFiles,
            unpackedTorrents,
            radarrBridge,
            sonarrBridge,
            radarrLookup.DownloadIdToImportedFile,
            sonarrLookup.DownloadIdToImportedFiles);

        // 5. Map Seer requests
        var seerRequests = (await seerRequestsTask)
            .Where(r => r.Status != 3).OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.ExternalId);
        var requestsByTmdbId = seerRequests
            .Where(r => r.TmdbId.HasValue && r.MediaType == "movie")
            .GroupBy(r => r.TmdbId!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        var requestsByTvdbId = seerRequests
            .Where(r => r.TvdbId.HasValue && r.MediaType == "tv")
            .GroupBy(r => r.TvdbId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        // 5.5. Get manual matches and extra data (reuse Sonarr episodes/series already loaded in sonarrLookup)
        var manualMatches = await manualMatchesTask;
        var manualMatchLookup = manualMatches.ToDictionary(m => m.FileName, StringComparer.OrdinalIgnoreCase);

        var allSonarrEpisodes = sonarrLookup.AllEpisodes.Count > 0
            ? sonarrLookup.AllEpisodes
            : await _sonarrService.GetEpisodeRecordsAsync(ct);
        var allSeriesData = sonarrLookup.AllSeries.Count > 0
            ? sonarrLookup.AllSeries
            : await _sonarrService.GetSeriesRecordsAsync(ct);
        var plexShows = await plexShowsTask;

        // O(1) lookup for episode matching
        var sonarrEpisodeByKey = new Dictionary<(int SeriesRecordId, int SeasonNumber, int EpisodeNumber), SonarrEpisodeRecord>(allSonarrEpisodes.Count);
        foreach (var ep in allSonarrEpisodes)
        {
            sonarrEpisodeByKey.TryAdd((ep.SonarrSeriesRecordId, ep.SeasonNumber, ep.EpisodeNumber), ep);
        }

        // O(1) lookups for manual matches (only built when manual matches exist)
        Dictionary<(int InstanceId, int RadarrMovieId), RadarrMovieRecord>? radarrByInstanceAndId = null;
        Dictionary<int, RadarrMovieRecord>? radarrById = null;
        Dictionary<(int InstanceId, int SonarrSeriesId), SonarrSeriesRecord>? sonarrSeriesByInstanceAndId = null;
        Dictionary<int, SonarrSeriesRecord>? sonarrSeriesById = null;
        Dictionary<(int InstanceId, int SonarrEpisodeId), SonarrEpisodeRecord>? sonarrEpisodeByInstanceAndId = null;
        Dictionary<int, SonarrEpisodeRecord>? sonarrEpisodeById = null;
        Dictionary<string, PlexMovieRecord>? plexMoviesByKey = null;
        Dictionary<string, PlexEpisodeRecord>? plexEpisodesByKey = null;
        Dictionary<string, TorrentRecord>? torrentsByHash = null;
        Dictionary<string, List<TorrentFileRecord>>? torrentFilesByHash = null;

        if (manualMatches.Count > 0)
        {
            radarrByInstanceAndId = new Dictionary<(int, int), RadarrMovieRecord>(radarrLookup.AllMovies.Count);
            radarrById = new Dictionary<int, RadarrMovieRecord>(radarrLookup.AllMovies.Count);
            foreach (var m in radarrLookup.AllMovies)
            {
                radarrByInstanceAndId.TryAdd((m.RadarrInstanceId, m.RadarrMovieId), m);
                radarrById.TryAdd(m.RadarrMovieId, m);
            }

            sonarrSeriesByInstanceAndId = new Dictionary<(int, int), SonarrSeriesRecord>(allSeriesData.Count);
            sonarrSeriesById = new Dictionary<int, SonarrSeriesRecord>(allSeriesData.Count);
            foreach (var s in allSeriesData)
            {
                sonarrSeriesByInstanceAndId.TryAdd((s.SonarrInstanceId, s.SonarrSeriesId), s);
                sonarrSeriesById.TryAdd(s.SonarrSeriesId, s);
            }

            sonarrEpisodeByInstanceAndId = new Dictionary<(int, int), SonarrEpisodeRecord>(allSonarrEpisodes.Count);
            sonarrEpisodeById = new Dictionary<int, SonarrEpisodeRecord>(allSonarrEpisodes.Count);
            foreach (var ep in allSonarrEpisodes)
            {
                if (ep.Series != null)
                {
                    sonarrEpisodeByInstanceAndId.TryAdd((ep.Series.SonarrInstanceId, ep.SonarrEpisodeId), ep);
                }
                sonarrEpisodeById.TryAdd(ep.SonarrEpisodeId, ep);
            }

            plexMoviesByKey = new Dictionary<string, PlexMovieRecord>(plexMovies.Count);
            foreach (var m in plexMovies)
            {
                plexMoviesByKey.TryAdd(m.PlexKey, m);
            }

            plexEpisodesByKey = new Dictionary<string, PlexEpisodeRecord>(plexEpisodes.Count);
            foreach (var ep in plexEpisodes)
            {
                plexEpisodesByKey.TryAdd(ep.PlexKey, ep);
            }

            torrentsByHash = new Dictionary<string, TorrentRecord>(torrents.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var t in torrents)
            {
                torrentsByHash.TryAdd(t.Hash, t);
            }

            torrentFilesByHash = new Dictionary<string, List<TorrentFileRecord>>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in torrentFiles)
            {
                if (!torrentFilesByHash.TryGetValue(f.TorrentHash, out var list))
                {
                    list = new List<TorrentFileRecord>();
                    torrentFilesByHash[f.TorrentHash] = list;
                }
                list.Add(f);
            }
        }

        // 6. Tier 1: Full outer join by filename + Arr bridges + DownloadId hash
        var allFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in plexByFile.Keys) allFileNames.Add(k);
        foreach (var k in radarrByFile.Keys) allFileNames.Add(k);
        foreach (var k in sonarrByFile.Keys) allFileNames.Add(k);
        foreach (var k in qbitByFile.Keys) allFileNames.Add(k);

        var results = new List<MatchedMediaEntry>(allFileNames.Count);
        var matchedRadarrMovieIds = new HashSet<int>();
        var matchedSonarrEpisodeIds = new HashSet<int>();
        var matchedSonarrSeriesIds = new HashSet<int>();

        foreach (var fileName in allFileNames)
        {
            var entry = new MatchedMediaEntry { FileName = fileName };

            bool inPlex = plexByFile.TryGetValue(fileName, out var plexData);
            bool inRadarr = radarrByFile.TryGetValue(fileName, out var radarrData);
            bool inSonarr = sonarrByFile.TryGetValue(fileName, out var sonarrDataList);
            bool inQbit = qbitByFile.TryGetValue(fileName, out var qbitList) && qbitList.Count > 0;

            // Track matched IDs before potential conflict resolution
            if (inRadarr && radarrData.Movie != null) matchedRadarrMovieIds.Add(radarrData.Movie.Id);
            if (inSonarr)
            {
                foreach (var s in sonarrDataList!)
                {
                    if (s.Episode != null) matchedSonarrEpisodeIds.Add(s.Episode.Id);
                    if (s.Series != null) matchedSonarrSeriesIds.Add(s.Series.Id);
                }
            }

            // Constraint: a torrent can't match both a movie and a show
            if (inRadarr && inSonarr)
            {
                _logger.LogWarning("File {FileName} matched in both Radarr and Sonarr history. Prioritizing Radarr movie: {MovieTitle}.", fileName, radarrData.Movie?.Title ?? "Unknown");
                inSonarr = false;
            }

            if (inPlex && plexData != null)
            {
                entry.PlexMovie = plexData.Movie;
                entry.PlexFile = plexData.MovieFile;
                entry.PlexEpisode = plexData.Episode;
                entry.PlexEpisodeFile = plexData.EpisodeFile;
                if (plexData.AdditionalEpisodes.Count > 0)
                {
                    entry.AdditionalPlexEpisodes.AddRange(plexData.AdditionalEpisodes);
                }
                if (entry.PlexEpisode != null) entry.SeasonNumber = entry.PlexEpisode.SeasonNumber;
            }

            if (inRadarr)
            {
                entry.RadarrMovie = radarrData.Movie;
                entry.RadarrHistory = radarrData.History;
                if (inPlex)
                {
                    var method = plexData?.ViaBridge == true ? MatchMethod.HistoryBridge : MatchMethod.ExactFilename;
                    entry.MatchReasons.Add(new MatchReason(
                        "Plex↔Radarr",
                        method,
                        method == MatchMethod.HistoryBridge
                            ? "Matched by the import history of Radarr"
                            : "Matched by the same file name"));
                }
            }

            if (inSonarr)
            {
                var first = sonarrDataList!.First();
                entry.SonarrSeries = first.Series;
                entry.SonarrEpisode = first.Episode;
                entry.SonarrHistory = first.History;
                if (entry.SonarrEpisode != null) entry.SeasonNumber = entry.SonarrEpisode.SeasonNumber;

                if (inPlex)
                {
                    var method = plexData?.ViaBridge == true ? MatchMethod.HistoryBridge : MatchMethod.ExactFilename;
                    entry.MatchReasons.Add(new MatchReason(
                        "Plex↔Sonarr",
                        method,
                        method == MatchMethod.HistoryBridge
                            ? "Matched by the import history of Sonarr"
                            : "Matched by the same file name"));
                }

                // Collect additional episodes from history
                for (int i = 1; i < sonarrDataList!.Count; i++)
                {
                    var extraEp = sonarrDataList[i].Episode;
                    if (extraEp != null)
                    {
                        AttachAdditionalSonarrEpisode(entry, extraEp, matchedSonarrEpisodeIds);
                    }
                }

                // Expand multi-episode filenames (S01E01E02, S01E01-E02, S01E01-03, etc.) and AdditionalPlexEpisodes
                if (entry.SonarrEpisode != null && entry.SonarrSeries != null)
                {
                    ExpandMultiEpisodesForEntry(entry, fileName, sonarrEpisodeByKey, matchedSonarrEpisodeIds);
                }
            }

            if (inQbit && qbitList != null)
            {
                // Prefer an actively seeding torrent as the primary Torrent reference,
                // and the imported file itself, which has the same size, over a sample or bonus file.
                long? plexSize = entry.PlexFile?.Size ?? entry.PlexEpisodeFile?.Size;
                var primary = qbitList
                    .OrderByDescending(q => q.File.Size == plexSize)
                    .ThenByDescending(q => q.Torrent?.IsActive == true)
                    .First();
                entry.Torrent = primary.Torrent;
                entry.TorrentFile = primary.File;

                var distinctTorrents = qbitList
                    .Where(q => q.Torrent != null)
                    .Select(q => q.Torrent!)
                    .GroupBy(t => t.Hash, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();
                entry.LinkedTorrents.AddRange(distinctTorrents);

                if (inPlex || inRadarr || inSonarr)
                {
                    var linkName = inRadarr ? "qBit↔Radarr" : (inSonarr ? "qBit↔Sonarr" : "qBit↔Plex");
                    if (primary.ViaDownloadHash)
                    {
                        entry.MatchReasons.Add(new MatchReason(linkName, MatchMethod.DownloadHash, $"Matched by the download ID in {(inRadarr ? "Radarr" : "Sonarr")}"));
                    }
                    else if (primary.ViaBridge)
                    {
                        entry.MatchReasons.Add(new MatchReason(linkName, MatchMethod.HistoryBridge, $"Matched by the import history of {(inRadarr ? "Radarr" : "Sonarr")}"));
                    }
                    else
                    {
                        entry.MatchReasons.Add(new MatchReason(linkName, MatchMethod.ExactFilename, "Matched by the same file name"));
                    }

                    if (distinctTorrents.Count > 1)
                    {
                        entry.MatchReasons.Add(new MatchReason("qBit", MatchMethod.CrossSeed, $"Linked {distinctTorrents.Count} torrents (including cross-seeds)"));
                    }
                }
            }

            // 6.5 Tier 0: Apply Manual Matches (highest priority override, locked from later fallbacks)
            if (manualMatchLookup.TryGetValue(fileName, out var manualMatch))
            {
                entry.IsManualMatch = true;
                entry.RadarrMovie = null;
                entry.RadarrHistory = null;
                entry.SonarrSeries = null;
                entry.SonarrEpisode = null;
                entry.SonarrEpisode2 = null;
                entry.AdditionalSonarrEpisodes.Clear();
                entry.SonarrHistory = null;
                entry.PlexMovie = null;
                entry.PlexFile = null;
                entry.PlexEpisode = null;
                entry.PlexEpisodeFile = null;
                entry.AdditionalPlexEpisodes.Clear();
                entry.Torrent = null;
                entry.TorrentFile = null;
                entry.LinkedTorrents.Clear();
                entry.MatchReasons.Clear();

                if (manualMatch.RadarrMovieId.HasValue && manualMatch.RadarrMovieId > 0)
                {
                    RadarrMovieRecord? movie = null;
                    if (manualMatch.RadarrInstanceId.HasValue)
                        radarrByInstanceAndId!.TryGetValue((manualMatch.RadarrInstanceId.Value, manualMatch.RadarrMovieId.Value), out movie);
                    else
                        radarrById!.TryGetValue(manualMatch.RadarrMovieId.Value, out movie);

                    if (movie != null)
                    {
                        entry.RadarrMovie = movie;
                        matchedRadarrMovieIds.Add(movie.Id);
                    }
                }

                if (manualMatch.SonarrSeriesId.HasValue && manualMatch.SonarrSeriesId > 0)
                {
                    SonarrSeriesRecord? series = null;
                    if (manualMatch.SonarrInstanceId.HasValue)
                        sonarrSeriesByInstanceAndId!.TryGetValue((manualMatch.SonarrInstanceId.Value, manualMatch.SonarrSeriesId.Value), out series);
                    else
                        sonarrSeriesById!.TryGetValue(manualMatch.SonarrSeriesId.Value, out series);

                    if (series != null)
                    {
                        entry.SonarrSeries = series;
                        matchedSonarrSeriesIds.Add(series.Id);
                    }
                }

                if (manualMatch.SonarrEpisodeId.HasValue && manualMatch.SonarrEpisodeId > 0)
                {
                    SonarrEpisodeRecord? episode = null;
                    if (manualMatch.SonarrInstanceId.HasValue)
                        sonarrEpisodeByInstanceAndId!.TryGetValue((manualMatch.SonarrInstanceId.Value, manualMatch.SonarrEpisodeId.Value), out episode);
                    else
                        sonarrEpisodeById!.TryGetValue(manualMatch.SonarrEpisodeId.Value, out episode);

                    if (episode != null)
                    {
                        entry.SonarrEpisode = episode;
                        entry.SeasonNumber = episode.SeasonNumber;
                        matchedSonarrEpisodeIds.Add(episode.Id);
                    }
                }

                if (manualMatch.SonarrEpisodeId2.HasValue && manualMatch.SonarrEpisodeId2 > 0)
                {
                    SonarrEpisodeRecord? episode = null;
                    if (manualMatch.SonarrInstanceId.HasValue)
                        sonarrEpisodeByInstanceAndId!.TryGetValue((manualMatch.SonarrInstanceId.Value, manualMatch.SonarrEpisodeId2.Value), out episode);
                    else
                        sonarrEpisodeById!.TryGetValue(manualMatch.SonarrEpisodeId2.Value, out episode);

                    if (episode != null)
                    {
                        entry.SonarrEpisode2 = episode;
                        matchedSonarrEpisodeIds.Add(episode.Id);
                    }
                }

                if (!string.IsNullOrEmpty(manualMatch.PlexKey))
                {
                    if (plexMoviesByKey!.TryGetValue(manualMatch.PlexKey, out var plexMovie))
                    {
                        entry.PlexMovie = plexMovie;
                        entry.PlexFile = plexMovie.MediaFiles.FirstOrDefault(f => IsNamed(f.FilePath, fileName)) ?? plexMovie.MediaFiles.FirstOrDefault();
                    }
                    else if (plexEpisodesByKey!.TryGetValue(manualMatch.PlexKey, out var episode))
                    {
                        entry.PlexEpisode = episode;
                        entry.PlexEpisodeFile = episode.MediaFiles.FirstOrDefault(f => IsNamed(f.FilePath, fileName)) ?? episode.MediaFiles.FirstOrDefault();
                        entry.SeasonNumber = episode.SeasonNumber;
                    }
                }

                if (!string.IsNullOrEmpty(manualMatch.TorrentHash))
                {
                    if (torrentsByHash!.TryGetValue(manualMatch.TorrentHash, out var torrent))
                    {
                        entry.Torrent = torrent;
                        entry.LinkedTorrents.Add(torrent);
                        if (torrentFilesByHash!.TryGetValue(manualMatch.TorrentHash, out var filesForTorrent))
                        {
                            entry.TorrentFile = filesForTorrent.FirstOrDefault(f =>
                            {
                                var fName = Path.GetFileName(f.Name);
                                return fName.Equals(fileName, StringComparison.OrdinalIgnoreCase) ||
                                       (radarrBridge.TryGetValue(fName, out var radarrImported) && radarrImported.Equals(fileName, StringComparison.OrdinalIgnoreCase)) ||
                                       (sonarrBridge.TryGetValue(fName, out var sonarrImported) && sonarrImported.Equals(fileName, StringComparison.OrdinalIgnoreCase));
                            });
                        }
                    }
                }

                entry.MatchReasons.Add(new MatchReason("Manual", MatchMethod.Manual, "Overridden by saved manual match"));
            }

            entry.Status = ComputeStatus(entry);
            results.Add(entry);
        }

        // 6.6 Torrents that Radarr or Sonarr unpacked
        foreach (var entry in results.Where(e => !e.IsManualMatch))
        {
            if (!unpackedTorrents.TryGetValue(entry.FileName, out var owners)) continue;
            entry.LinkedTorrents.AddRange(owners.ExceptBy(entry.LinkedTorrents.Select(t => t.Hash), t => t.Hash, StringComparer.OrdinalIgnoreCase).ToList());
            entry.Torrent ??= owners.OrderByDescending(t => t.IsActive).First();
            entry.MatchReasons.Add(new MatchReason(entry.RadarrMovie != null ? "qBit↔Radarr" : "qBit↔Sonarr", MatchMethod.DownloadHash, $"Matched by the download ID in {(entry.RadarrMovie != null ? "Radarr" : "Sonarr")}"));
            entry.Status = ComputeStatus(entry);
        }

        // 6.7 Tier 2: External ID & Folder-Path Fallback (Plex ↔ Radarr/Sonarr) for non-manual unmatched Plex entries
        ApplyExternalIdAndFolderFallbacks(
            results,
            radarrLookup.AllMovies,
            allSeriesData,
            plexShows,
            sonarrEpisodeByKey,
            matchedRadarrMovieIds,
            matchedSonarrEpisodeIds,
            matchedSonarrSeriesIds);

        // 6.8 Tier 4: Exact Byte-Size Fallback (qBit ↔ Plex) for remaining QbitOnly entries (> 10 MiB)
        ApplyExactSizeFallback(results);
        MergeManualMatches(results);
        // 6.9 Same file on disk, whatever its name
        if (_allocationVerifier != null)
            LinkSharedFiles(results, await _allocationVerifier.FindSharedFilesAsync(results, ct));
        RemoveExtrasOfLinkedTorrents(results);

        // 7. Add unmatched Radarr movies
        foreach (var movie in radarrLookup.AllMovies)
        {
            if (!matchedRadarrMovieIds.Contains(movie.Id))
            {
                results.Add(new MatchedMediaEntry
                {
                    FileName = Path.GetFileName(movie.Path) ?? movie.Title,
                    RadarrMovie = movie,
                    Status = MatchStatus.RadarrOnly
                });
            }
        }

        // 8. Add unmatched Sonarr episodes (for series that have some matches or monitored episodes)
        foreach (var episode in allSonarrEpisodes)
        {
            if (episode.Monitored && !matchedSonarrEpisodeIds.Contains(episode.Id))
            {
                matchedSonarrSeriesIds.Add(episode.Series?.Id ?? episode.SonarrSeriesRecordId);
                results.Add(new MatchedMediaEntry
                {
                    FileName = $"{episode.Series?.Title} - {FormattingHelper.Episode(episode.SeasonNumber, episode.EpisodeNumber)} - {episode.Title}",
                    SonarrSeries = episode.Series,
                    SonarrEpisode = episode,
                    SeasonNumber = episode.SeasonNumber,
                    Status = MatchStatus.SonarrOnly
                });
            }
        }

        // 8.1 Add unmatched Sonarr series (only if NO episodes for this series were matched at all)
        foreach (var series in allSeriesData)
        {
            if (!matchedSonarrSeriesIds.Contains(series.Id))
            {
                results.Add(new MatchedMediaEntry
                {
                    FileName = series.Title,
                    SonarrSeries = series,
                    Status = MatchStatus.SonarrOnly
                });
            }
        }

        // Compute MatchConfidence for all individual entries before grouping
        foreach (var entry in results)
        {
            entry.MatchConfidence = ComputeConfidence(entry);
        }

        // 9. Group episodes by season (Sonarr and Plex-only)
        results = GroupSeasons(results, allSonarrEpisodes, plexEpisodes, plexShows);

        // 10. Group qBit-only torrents by torrent hash
        results = GroupQbitTorrents(results);

        var showIds = plexShows.GroupBy(show => show.PlexKey).ToDictionary(g => g.Key, g => g.First().TvdbId);
        // 11. Match Seer requests and Tautulli history for ALL entries (including grouped children & multi-episode Plex keys)
        foreach (var entry in results)
        {
            if (entry.GroupedEntries.Count > 0)
            {
                foreach (var child in entry.GroupedEntries)
                {
                    child.TautulliHistory = CollectTautulliHistory(child, tautulliByPlexKey);
                }
            }

            if (entry.IsSeasonGroup && entry.GroupedEntries.Count > 0)
            {
                entry.TautulliHistory = entry.GroupedEntries
                    .SelectMany(e => e.TautulliHistory)
                    .ToList();
            }
            else
            {
                entry.TautulliHistory = CollectTautulliHistory(entry, tautulliByPlexKey);
            }

            if (entry.PlexEpisode != null)
                entry.PlexShowTvdbId = showIds.GetValueOrDefault(entry.PlexEpisode.ShowPlexKey);
            // Match Seer Request (prefer Radarr/Sonarr IDs, fallback to Plex external IDs)
            int? movieTmdbId = entry.RadarrMovie?.TmdbId ?? entry.PlexMovie?.TmdbId;
            if (movieTmdbId.HasValue && movieTmdbId > 0 && requestsByTmdbId.TryGetValue(movieTmdbId.Value, out var movieRequest))
            {
                entry.SeerRequest = movieRequest;
            }
            else if ((entry.SonarrSeries?.TvdbId ?? entry.PlexShowTvdbId) is int tvdb && requestsByTvdbId.TryGetValue(tvdb, out var tvRequest))
            {
                var season = entry.SeasonNumber ?? entry.PlexEpisode?.SeasonNumber ?? entry.SonarrEpisode?.SeasonNumber;
                entry.SeerRequest = tvRequest.FirstOrDefault(r => !season.HasValue || string.IsNullOrEmpty(r.RequestedSeasons)
                    || r.RequestedSeasons.Split(',').Contains(season.Value.ToString()));
            }
        }

        // 12. Populate Deletion Priorities and Rules, in the order in which they are stored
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

    private void ApplyExternalIdAndFolderFallbacks(
        List<MatchedMediaEntry> results,
        List<RadarrMovieRecord> allRadarrMovies,
        List<SonarrSeriesRecord> allSonarrSeries,
        List<PlexShowRecord> plexShows,
        Dictionary<(int SeriesRecordId, int SeasonNumber, int EpisodeNumber), SonarrEpisodeRecord> sonarrEpisodeByKey,
        HashSet<int> matchedRadarrMovieIds,
        HashSet<int> matchedSonarrEpisodeIds,
        HashSet<int> matchedSonarrSeriesIds)
    {
        // Build unambiguous lookups for Radarr movies
        var radarrByTmdbId = allRadarrMovies.Where(m => m.TmdbId > 0).ToLookup(m => m.TmdbId);

        var radarrByFolder = allRadarrMovies
            .Where(m => !string.IsNullOrWhiteSpace(m.Path))
            .Select(m => (Folder: GetLeafName(m.Path), Movie: m))
            .Where(x => !string.IsNullOrEmpty(x.Folder))
            .GroupBy(x => x.Folder, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Movie, StringComparer.OrdinalIgnoreCase);

        // Build unambiguous lookups for Sonarr series
        var sonarrByTvdbId = allSonarrSeries.Where(s => s.TvdbId > 0).ToLookup(s => s.TvdbId);

        var sonarrByFolder = allSonarrSeries
            .Where(s => !string.IsNullOrWhiteSpace(s.Path))
            .Select(s => (Folder: GetLeafName(s.Path), Series: s))
            .Where(x => !string.IsNullOrEmpty(x.Folder))
            .GroupBy(x => x.Folder, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Series, StringComparer.OrdinalIgnoreCase);

        var plexShowByKey = plexShows
            .GroupBy(s => s.PlexKey)
            .ToDictionary(g => g.Key, g => g.First());

        foreach (var entry in results)
        {
            if (entry.IsManualMatch) continue;

            // Fallback for Plex Movies missing Radarr link
            if (entry.PlexMovie != null && entry.RadarrMovie == null && entry.SonarrSeries == null)
            {
                RadarrMovieRecord? matchedMovie = null;
                MatchMethod? method = null;
                string? detail = null;

                // 1. Plex stored TmdbId or {tmdb-123} tag in FilePath
                int? tmdbId = entry.PlexMovie.TmdbId ?? ExtractTagInt(entry.PlexFile?.FilePath, TmdbTagRegex);
                if (tmdbId.HasValue && PickByLibrary(radarrByTmdbId[tmdbId.Value], m => m.Path, entry.PlexFile?.FilePath) is { } byTmdb)
                {
                    matchedMovie = byTmdb;
                    method = MatchMethod.ExternalId;
                    detail = $"Matched by TMDB ID {tmdbId.Value}";
                }
                else
                {
                    // 2. Parent folder name match against RadarrMovieRecord.Path
                    var parentFolder = GetParentFolderName(entry.PlexFile?.FilePath);
                    if (!string.IsNullOrEmpty(parentFolder) && radarrByFolder.TryGetValue(parentFolder, out var byFolder))
                    {
                        matchedMovie = byFolder;
                        method = MatchMethod.FolderPath;
                        detail = $"Matched by parent folder '{parentFolder}'";
                    }
                }

                if (matchedMovie != null && method.HasValue)
                {
                    entry.RadarrMovie = matchedMovie;
                    matchedRadarrMovieIds.Add(matchedMovie.Id);
                    entry.MatchReasons.Add(new MatchReason("Plex↔Radarr", method.Value, detail!));
                    entry.Status = ComputeStatus(entry);
                }
            }
            // Fallback for Plex Episodes missing Sonarr link
            else if (entry.PlexEpisode != null && entry.SonarrEpisode == null && entry.RadarrMovie == null)
            {
                SonarrSeriesRecord? matchedSeries = null;
                MatchMethod? method = null;
                string? detail = null;

                // 1. PlexShow stored TvdbId or {tvdb-123} tag in FilePath
                int? tvdbId = null;
                if (!string.IsNullOrEmpty(entry.PlexEpisode.ShowPlexKey) &&
                    plexShowByKey.TryGetValue(entry.PlexEpisode.ShowPlexKey, out var plexShow))
                {
                    tvdbId = plexShow.TvdbId;
                }
                tvdbId ??= ExtractTagInt(entry.PlexEpisodeFile?.FilePath, TvdbTagRegex);

                if (tvdbId.HasValue && PickByLibrary(sonarrByTvdbId[tvdbId.Value], s => s.Path, entry.PlexEpisodeFile?.FilePath) is { } byTvdb)
                {
                    matchedSeries = byTvdb;
                    method = MatchMethod.ExternalId;
                    detail = $"Matched by TVDB ID {tvdbId.Value} + {FormattingHelper.Episode(entry.PlexEpisode.SeasonNumber, entry.PlexEpisode.EpisodeNumber)}";
                }
                else if (!string.IsNullOrEmpty(entry.PlexEpisodeFile?.FilePath))
                {
                    // 2. Any path segment matches SonarrSeriesRecord.Path leaf folder
                    var segments = GetPathSegments(entry.PlexEpisodeFile.FilePath);
                    for (int i = segments.Length - 2; i >= 0; i--)
                    {
                        if (sonarrByFolder.TryGetValue(segments[i], out var byFolder))
                        {
                            matchedSeries = byFolder;
                            method = MatchMethod.FolderPath;
                            detail = $"Matched by series folder '{segments[i]}' + {FormattingHelper.Episode(entry.PlexEpisode.SeasonNumber, entry.PlexEpisode.EpisodeNumber)}";
                            break;
                        }
                    }
                }

                if (matchedSeries != null &&
                    method.HasValue &&
                    sonarrEpisodeByKey.TryGetValue((matchedSeries.Id, entry.PlexEpisode.SeasonNumber, entry.PlexEpisode.EpisodeNumber), out var matchedEpisode))
                {
                    entry.SonarrSeries = matchedSeries;
                    entry.SonarrEpisode = matchedEpisode;
                    entry.SeasonNumber = matchedEpisode.SeasonNumber;
                    matchedSonarrSeriesIds.Add(matchedSeries.Id);
                    matchedSonarrEpisodeIds.Add(matchedEpisode.Id);
                    entry.MatchReasons.Add(new MatchReason("Plex↔Sonarr", method.Value, detail!));

                    ExpandMultiEpisodesForEntry(entry, entry.FileName, sonarrEpisodeByKey, matchedSonarrEpisodeIds);
                    entry.Status = ComputeStatus(entry);
                }
            }
        }
    }

    /// <summary>
    /// Picks the title in the same library as the Plex file, for example "movies-4k/Dune (2021)", when several
    /// Radarr or Sonarr instances have it. Returns null when that does not settle it.
    /// </summary>
    private static T? PickByLibrary<T>(IEnumerable<T> candidates, Func<T, string?> getPath, string? plexFilePath) where T : class
    {
        var titles = candidates.ToList();
        if (titles.Count < 2) return titles.FirstOrDefault();

        var file = GetPathSegments(plexFilePath ?? string.Empty);
        var best = titles.GroupBy(t => SharedFolders(GetPathSegments(getPath(t) ?? string.Empty))).MaxBy(g => g.Key)!;
        return best.Key > 1 && best.Count() == 1 ? best.First() : null;

        // How many folders match, going up from the title's own folder.
        int SharedFolders(string[] folder)
        {
            int most = 0;
            for (int end = file.Length - 2; end >= 0; end--)
            {
                int n = 0;
                while (n < folder.Length && n <= end && folder[^(n + 1)].Equals(file[end - n], StringComparison.OrdinalIgnoreCase)) n++;
                most = Math.Max(most, n);
            }
            return most;
        }
    }

    /// <summary>
    /// A manual match saved under another file name, such as the download's, would list its Plex file twice.
    /// The manual entry stays, because it is edited by that name, and takes what it does not set itself.
    /// </summary>
    private static void MergeManualMatches(List<MatchedMediaEntry> results)
    {
        static string? PlexPath(MatchedMediaEntry e) => e.PlexFile?.FilePath ?? e.PlexEpisodeFile?.FilePath;

        var automatic = results.Where(e => !e.IsManualMatch && PlexPath(e) != null).ToLookup(e => PlexPath(e)!, StringComparer.OrdinalIgnoreCase);
        var merged = new HashSet<MatchedMediaEntry>();
        foreach (var manual in results.Where(e => e.IsManualMatch && PlexPath(e) != null))
        {
            if (automatic[PlexPath(manual)!].FirstOrDefault() is not { } other || !merged.Add(other)) continue;

            if (manual.RadarrMovie == null && manual.SonarrSeries == null)
            {
                (manual.RadarrMovie, manual.RadarrHistory) = (other.RadarrMovie, other.RadarrHistory);
                (manual.SonarrSeries, manual.SonarrEpisode, manual.SonarrHistory) = (other.SonarrSeries, other.SonarrEpisode, other.SonarrHistory);
                manual.SonarrEpisode2 = other.SonarrEpisode2;
                manual.AdditionalSonarrEpisodes.AddRange(other.AdditionalSonarrEpisodes);
            }
            manual.AdditionalPlexEpisodes.AddRange(other.AdditionalPlexEpisodes);
            if (manual.Torrent == null) (manual.Torrent, manual.TorrentFile) = (other.Torrent, other.TorrentFile);
            manual.LinkedTorrents.AddRange(other.LinkedTorrents.ExceptBy(manual.LinkedTorrents.Select(t => t.Hash), t => t.Hash));
            manual.Status = ComputeStatus(manual);
        }
        results.RemoveAll(merged.Contains);
    }

    /// <summary>
    /// Bonus scenes, samples and replaced episodes inside a torrent that is still in use are not unlinked downloads:
    /// they cannot be removed without it.
    /// </summary>
    private void RemoveExtrasOfLinkedTorrents(List<MatchedMediaEntry> results)
    {
        var linked = results
            .Where(e => e.Status != MatchStatus.QbitOnly)
            .SelectMany(e => e.LinkedTorrents)
            .Select(t => t.Hash)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        int removed = results.RemoveAll(e =>
            e.Status == MatchStatus.QbitOnly && !e.IsManualMatch && e.Torrent != null && linked.Contains(e.Torrent.Hash));
        if (removed > 0) _logger.LogDebug("Skipped {Count} extra files that belong to linked torrents.", removed);
    }

    /// <summary>
    /// A cross-seed under another name is the same file, so it belongs to the title: it keeps that title seeding,
    /// and its space counts once.
    /// </summary>
    public static void LinkSharedFiles(List<MatchedMediaEntry> results, List<List<MatchedMediaEntry>> shared)
    {
        var merged = new HashSet<MatchedMediaEntry>();
        foreach (var group in shared)
        {
            var downloads = group.Where(e => e.Status == MatchStatus.QbitOnly && !e.IsManualMatch && e.Torrent != null)
                .OrderByDescending(e => e.IsSeeding).ToList();
            var targets = group.Where(e => e.Status != MatchStatus.QbitOnly).ToList();
            if (targets.Count == 0)
            {
                targets = downloads.Take(1).ToList();
                downloads = downloads.Skip(1).ToList();
            }
            if (targets.Count == 0 || downloads.Count == 0) continue;

            foreach (var target in targets)
            {
                foreach (var download in downloads)
                {
                    var torrents = download.LinkedTorrents.Append(download.Torrent!).DistinctBy(t => t.Hash, StringComparer.OrdinalIgnoreCase);
                    target.LinkedTorrents.AddRange(torrents.ExceptBy(target.LinkedTorrents.Select(t => t.Hash), t => t.Hash, StringComparer.OrdinalIgnoreCase).ToList());
                    if (target.Torrent == null) (target.Torrent, target.TorrentFile) = (download.Torrent, download.TorrentFile);
                }
                target.MatchReasons.Add(new MatchReason("qBit", MatchMethod.CrossSeed, "Same file on disk"));
                target.Status = ComputeStatus(target);
            }
            merged.UnionWith(downloads);
        }
        results.RemoveAll(merged.Contains);
    }

    private void ApplyExactSizeFallback(List<MatchedMediaEntry> results)
    {
        // Index non-manual Plex-backed entries with video size > 10 MiB
        var plexEntriesBySize = new Dictionary<long, List<MatchedMediaEntry>>();
        foreach (var entry in results)
        {
            if (entry.IsManualMatch) continue;
            long plexSize = entry.PlexFile?.Size ?? entry.PlexEpisodeFile?.Size ?? 0;
            if (plexSize < MinExactSizeFallbackBytes) continue;

            if (!plexEntriesBySize.TryGetValue(plexSize, out var list))
            {
                list = new List<MatchedMediaEntry>();
                plexEntriesBySize[plexSize] = list;
            }
            list.Add(entry);
        }

        if (plexEntriesBySize.Count == 0) return;

        var mergedQbitEntries = new HashSet<MatchedMediaEntry>();

        foreach (var qbitEntry in results)
        {
            if (qbitEntry.IsManualMatch || qbitEntry.Status != MatchStatus.QbitOnly || qbitEntry.TorrentFile == null)
                continue;

            long size = qbitEntry.TorrentFile.Size;
            if (size < MinExactSizeFallbackBytes) continue;

            if (!plexEntriesBySize.TryGetValue(size, out var candidates) || candidates.Count == 0)
                continue;

            MatchedMediaEntry? target = null;
            if (candidates.Count == 1)
            {
                target = candidates[0];
            }
            else
            {
                // Disambiguate multiple same-size Plex entries using SxxExx when available
                var parsed = ExtractSeasonEpisodes(qbitEntry.FileName);
                if (parsed.HasValue)
                {
                    var matchingEp = candidates
                        .Where(c => c.PlexEpisode != null &&
                                    c.PlexEpisode.SeasonNumber == parsed.Value.Season &&
                                    parsed.Value.Episodes.Contains(c.PlexEpisode.EpisodeNumber))
                        .ToList();
                    if (matchingEp.Count == 1)
                    {
                        target = matchingEp[0];
                    }
                }
            }

            if (target == null) continue;

            // Attach torrent(s) to target
            if (qbitEntry.Torrent != null)
            {
                // Several torrents can have this file under the same name.
                target.LinkedTorrents.AddRange(qbitEntry.LinkedTorrents.Append(qbitEntry.Torrent).DistinctBy(t => t.Hash, StringComparer.OrdinalIgnoreCase)
                    .ExceptBy(target.LinkedTorrents.Select(t => t.Hash), t => t.Hash, StringComparer.OrdinalIgnoreCase).ToList());

                if (target.Torrent == null || (!target.Torrent.IsActive && qbitEntry.Torrent.IsActive))
                {
                    target.Torrent = qbitEntry.Torrent;
                    target.TorrentFile ??= qbitEntry.TorrentFile;
                }
            }
            else if (target.TorrentFile == null)
            {
                target.TorrentFile = qbitEntry.TorrentFile;
            }

            target.MatchReasons.Add(new MatchReason(
                "qBit↔Plex",
                MatchMethod.ExactSize,
                $"Matched by the same file size ({FormattingHelper.FormatSize(size)})"));
            if (target.LinkedTorrents.Count > 1 && !target.MatchReasons.Any(r => r.Method == MatchMethod.CrossSeed))
            {
                target.MatchReasons.Add(new MatchReason("qBit", MatchMethod.CrossSeed, $"Linked {target.LinkedTorrents.Count} torrents (including cross-seeds)"));
            }

            target.Status = ComputeStatus(target);
            mergedQbitEntries.Add(qbitEntry);
        }

        if (mergedQbitEntries.Count > 0)
        {
            results.RemoveAll(mergedQbitEntries.Contains);
        }
    }

    private static void ExpandMultiEpisodesForEntry(
        MatchedMediaEntry entry,
        string fileName,
        Dictionary<(int SeriesRecordId, int SeasonNumber, int EpisodeNumber), SonarrEpisodeRecord> sonarrEpisodeByKey,
        HashSet<int> matchedSonarrEpisodeIds)
    {
        if (entry.SonarrSeries == null || entry.SonarrEpisode == null) return;

        var candidateEpNumbers = new HashSet<int>();

        // 1. From Plex duplicate episode records sharing this exact file
        foreach (var extraPlex in entry.AdditionalPlexEpisodes)
        {
            if (extraPlex.SeasonNumber == entry.SonarrEpisode.SeasonNumber &&
                extraPlex.EpisodeNumber != entry.SonarrEpisode.EpisodeNumber)
            {
                candidateEpNumbers.Add(extraPlex.EpisodeNumber);
            }
        }

        // 2. From filename pattern (S01E01E02, S01E01-E02, S01E01_E02, S01E01-03)
        var parsed = ExtractSeasonEpisodes(fileName);
        if (parsed.HasValue && parsed.Value.Season == entry.SonarrEpisode.SeasonNumber)
        {
            foreach (var epNum in parsed.Value.Episodes)
            {
                if (epNum != entry.SonarrEpisode.EpisodeNumber)
                {
                    candidateEpNumbers.Add(epNum);
                }
            }
        }

        var attachedNumbers = new List<int>();
        foreach (var epNum in candidateEpNumbers.OrderBy(n => n))
        {
            if (sonarrEpisodeByKey.TryGetValue((entry.SonarrSeries.Id, entry.SonarrEpisode.SeasonNumber, epNum), out var extraEp))
            {
                if (AttachAdditionalSonarrEpisode(entry, extraEp, matchedSonarrEpisodeIds))
                {
                    attachedNumbers.Add(epNum);
                }
            }
        }

        if (attachedNumbers.Count > 0)
        {
            var epList = string.Join(", ", attachedNumbers.Select(n => $"E{n:D2}"));
            entry.MatchReasons.Add(new MatchReason(
                "Sonarr",
                MatchMethod.MultiEpisode,
                $"Expanded multi-episode file to include {epList}"));
        }
    }

    private static bool AttachAdditionalSonarrEpisode(
        MatchedMediaEntry entry,
        SonarrEpisodeRecord extraEp,
        HashSet<int> matchedSonarrEpisodeIds)
    {
        if (entry.SonarrEpisode?.Id == extraEp.Id) return false;
        if (entry.SonarrEpisode2?.Id == extraEp.Id) return false;
        if (entry.AdditionalSonarrEpisodes.Any(e => e.Id == extraEp.Id)) return false;

        if (entry.SonarrEpisode2 == null)
        {
            entry.SonarrEpisode2 = extraEp;
        }
        entry.AdditionalSonarrEpisodes.Add(extraEp);
        matchedSonarrEpisodeIds.Add(extraEp.Id);
        return true;
    }

    private static List<TautulliHistoryRecord> CollectTautulliHistory(
        MatchedMediaEntry entry,
        Dictionary<string, List<TautulliHistoryRecord>> tautulliByPlexKey)
    {
        string? primaryKey = entry.PlexMovie?.PlexKey ?? entry.PlexEpisode?.PlexKey;
        if (entry.AdditionalPlexEpisodes.Count == 0)
        {
            return primaryKey != null && tautulliByPlexKey.TryGetValue(primaryKey, out var singleHistory)
                ? singleHistory
                : new List<TautulliHistoryRecord>();
        }

        var combined = new List<TautulliHistoryRecord>();
        var seenRowIds = new HashSet<long>();

        void AddForKey(string? key)
        {
            if (key == null || !tautulliByPlexKey.TryGetValue(key, out var list)) return;
            foreach (var h in list)
            {
                long dedupKey = h.TautulliRowId != 0 ? h.TautulliRowId : h.Id;
                if (dedupKey == 0 || seenRowIds.Add(dedupKey))
                {
                    combined.Add(h);
                }
            }
        }

        AddForKey(primaryKey);
        foreach (var extra in entry.AdditionalPlexEpisodes)
        {
            AddForKey(extra.PlexKey);
        }

        return combined;
    }

    private List<MatchedMediaEntry> GroupSeasons(
        List<MatchedMediaEntry> entries,
        List<SonarrEpisodeRecord> allSonarrEpisodes,
        List<PlexEpisodeRecord> allPlexEpisodes,
        List<PlexShowRecord> plexShows)
    {
        var result = entries.ToList();
        var toRemove = new HashSet<MatchedMediaEntry>();

        // 1. Group by Sonarr Series + Season
        var sonarrGroups = entries
            .Where(e => e.SonarrEpisode != null && e.SonarrSeries != null)
            .GroupBy(e => (SeriesId: e.SonarrSeries!.Id, SeasonNumber: e.SonarrEpisode!.SeasonNumber))
            .ToList();

        var sonarrEpisodesBySeason = allSonarrEpisodes
            .GroupBy(e => (SeriesId: e.SonarrSeriesRecordId, SeasonNumber: e.SeasonNumber))
            .ToDictionary(g => g.Key, g => g.Count());

        foreach (var seasonEntries in sonarrGroups)
        {
            if (!sonarrEpisodesBySeason.TryGetValue(seasonEntries.Key, out int totalInSeason)) continue;

            // Episodes that are not out yet, or missing, are left to Sonarr once the season has files: the row says "9 of 20".
            var missing = seasonEntries.Where(e => e.Status == MatchStatus.SonarrOnly && !e.IsDownloaded).ToList();
            var group = missing.Count < seasonEntries.Count() ? seasonEntries.Except(missing).ToList() : missing;
            var hasMissing = group.Count < seasonEntries.Count();

            // Count distinct episode IDs across SonarrEpisode, SonarrEpisode2, and AdditionalSonarrEpisodes
            var episodesInGroup = group
                .SelectMany(e => e.AdditionalSonarrEpisodes
                    .Select(a => (int?)a.Id)
                    .Append(e.SonarrEpisode?.Id)
                    .Append(e.SonarrEpisode2?.Id))
                .Where(id => id.HasValue)
                .Distinct()
                .Count();

            var groupStatuses = group.Select(e => e.Status).Distinct().ToList();
            bool isAllSonarrOnly = groupStatuses.Count == 1 && groupStatuses[0] == MatchStatus.SonarrOnly;
            bool isAllMatched = groupStatuses.All(s => s == MatchStatus.AllThreeSonarr || s == MatchStatus.PlexAndSonarr);

            bool isComplete = episodesInGroup == totalInSeason;
            bool allMatched = totalInSeason > 1 &&
                              (isAllMatched ? isComplete || hasMissing || group.Count > 1 : isAllSonarrOnly && isComplete);

            if (allMatched)
            {
                var first = group.First();
                var groupList = group;
                var seasonEntry = new MatchedMediaEntry
                {
                    FileName = $"{first.SonarrSeries?.Title} - Season {seasonEntries.Key.SeasonNumber:D2}",
                    SonarrSeries = first.SonarrSeries,
                    Status = isAllSonarrOnly ? MatchStatus.SonarrOnly : (groupList.All(e => e.Status == MatchStatus.AllThreeSonarr) ? MatchStatus.AllThreeSonarr : MatchStatus.PlexAndSonarr),
                    IsSeasonGroup = true,
                    IncompleteSeason = !isComplete,
                    IsManualMatch = groupList.Any(e => e.IsManualMatch),
                    SeasonNumber = seasonEntries.Key.SeasonNumber,
                    EpisodeCount = totalInSeason,
                    PlexEpisode = first.PlexEpisode,
                    SonarrEpisode = first.SonarrEpisode,
                    SonarrHistory = first.SonarrHistory,
                    Torrent = first.Torrent,
                    GroupedEntries = groupList,
                    MatchConfidence = ComputeGroupConfidence(groupList),
                    MatchReasons = groupList
                        .SelectMany(e => e.MatchReasons)
                        .GroupBy(r => (r.Link, r.Method))
                        .Select(g => g.First())
                        .ToList()
                };

                result.Add(seasonEntry);
                toRemove.UnionWith(seasonEntries);
            }
            else
            {
                bool isMixed = groupStatuses.Count > 1 || hasMissing;
                if (totalInSeason > 1 && isMixed)
                {
                    foreach (var entry in group)
                    {
                        entry.IncompleteSeason = true;
                    }
                }
            }
        }

        // 2. Group by Plex Show + Season (for those NOT already grouped by Sonarr)
        var plexGroups = entries
            .Where(e => e.PlexEpisode != null && !toRemove.Contains(e))
            .GroupBy(e => (ShowPlexKey: e.PlexEpisode!.ShowPlexKey, SeasonNumber: e.PlexEpisode!.SeasonNumber))
            .ToList();

        var plexEpisodesBySeason = allPlexEpisodes
            .GroupBy(e => (ShowPlexKey: e.ShowPlexKey, SeasonNumber: e.SeasonNumber))
            .ToDictionary(g => g.Key, g => g.Count());

        var plexShowsByKey = plexShows.ToDictionary(s => s.PlexKey, s => s.Title);

        foreach (var group in plexGroups)
        {
            if (!plexEpisodesBySeason.TryGetValue(group.Key, out int totalInSeason)) continue;

            // Count distinct Plex episodes including multi-episode AdditionalPlexEpisodes
            var plexEpCount = group
                .SelectMany(e => e.AdditionalPlexEpisodes
                    .Select(a => a.PlexKey)
                    .Append(e.PlexEpisode?.PlexKey))
                .Where(k => !string.IsNullOrEmpty(k))
                .Distinct()
                .Count();

            bool allMatched = totalInSeason > 1 &&
                             (group.Count() == totalInSeason || plexEpCount == totalInSeason) &&
                             group.All(e => e.Status == MatchStatus.PlexOnly || e.Status == MatchStatus.PlexAndQbit);

            if (allMatched)
            {
                var first = group.First();
                var groupList = group.ToList();
                plexShowsByKey.TryGetValue(group.Key.ShowPlexKey, out var showTitle);

                var seasonEntry = new MatchedMediaEntry
                {
                    FileName = $"{(showTitle ?? "Unknown Show")} - Season {group.Key.SeasonNumber:D2}",
                    Status = groupList.All(e => e.Status == MatchStatus.PlexAndQbit) ? MatchStatus.PlexAndQbit : MatchStatus.PlexOnly,
                    IsSeasonGroup = true,
                    IsManualMatch = groupList.Any(e => e.IsManualMatch),
                    SeasonNumber = group.Key.SeasonNumber,
                    EpisodeCount = totalInSeason,
                    PlexEpisode = first.PlexEpisode,
                    Torrent = first.Torrent,
                    GroupedEntries = groupList,
                    MatchConfidence = ComputeGroupConfidence(groupList),
                    MatchReasons = groupList
                        .SelectMany(e => e.MatchReasons)
                        .GroupBy(r => (r.Link, r.Method))
                        .Select(g => g.First())
                        .ToList()
                };

                result.Add(seasonEntry);
                toRemove.UnionWith(groupList);
            }
        }

        if (toRemove.Count > 0)
        {
            result.RemoveAll(toRemove.Contains);
        }

        return result;
    }

    private List<MatchedMediaEntry> GroupQbitTorrents(List<MatchedMediaEntry> entries)
    {
        var qbitOnlyGroups = entries
            .Where(e => e.Status == MatchStatus.QbitOnly && e.Torrent != null)
            .GroupBy(e => e.Torrent!.Hash)
            .ToList();

        var result = entries.ToList();
        var toRemove = new HashSet<MatchedMediaEntry>();

        foreach (var group in qbitOnlyGroups)
        {
            if (group.Count() <= 1) continue;

            var first = group.First();
            var torrentEntry = new MatchedMediaEntry
            {
                FileName = first.Torrent!.Name,
                Torrent = first.Torrent,
                Status = MatchStatus.QbitOnly,
                IsTorrentGroup = true,
                GroupedEntries = group.ToList()
            };

            result.Add(torrentEntry);
            toRemove.UnionWith(group);
        }

        if (toRemove.Count > 0)
        {
            result.RemoveAll(toRemove.Contains);
        }

        return result;
    }

    private Dictionary<string, PlexMappedEntry> MapPlexMedia(
        IEnumerable<PlexMovieRecord> movies,
        IEnumerable<PlexEpisodeRecord> episodes,
        IReadOnlyDictionary<string, string> radarrBridge,
        IReadOnlyDictionary<string, string> sonarrBridge)
    {
        var plexByFile = new Dictionary<string, PlexMappedEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var movie in movies)
        {
            foreach (var file in movie.MediaFiles)
            {
                var fileName = Path.GetFileName(file.FilePath);
                if (!string.IsNullOrEmpty(fileName))
                {
                    bool viaBridge = radarrBridge.TryGetValue(fileName, out var importedName);
                    var matchKey = viaBridge ? importedName! : fileName;
                    if (viaBridge)
                    {
                        _logger.LogDebug("Plex Movie bridge match: {Original} -> {Imported}", fileName, importedName);
                    }
                    plexByFile.TryAdd(matchKey, new PlexMappedEntry
                    {
                        Movie = movie,
                        MovieFile = file,
                        ViaBridge = viaBridge
                    });
                }
            }
        }

        foreach (var episode in episodes)
        {
            foreach (var file in episode.MediaFiles)
            {
                var fileName = Path.GetFileName(file.FilePath);
                if (!string.IsNullOrEmpty(fileName))
                {
                    bool viaBridge = sonarrBridge.TryGetValue(fileName, out var importedName);
                    var matchKey = viaBridge ? importedName! : fileName;
                    if (viaBridge)
                    {
                        _logger.LogDebug("Plex Episode bridge match: {Original} -> {Imported}", fileName, importedName);
                    }

                    if (plexByFile.TryGetValue(matchKey, out var existing))
                    {
                        // Multi-episode file in Plex: preserve secondary episode record instead of dropping it
                        if (existing.Episode != null &&
                            existing.Episode.PlexKey != episode.PlexKey &&
                            !existing.AdditionalEpisodes.Any(e => e.PlexKey == episode.PlexKey))
                        {
                            existing.AdditionalEpisodes.Add(episode);
                        }
                    }
                    else
                    {
                        plexByFile[matchKey] = new PlexMappedEntry
                        {
                            Episode = episode,
                            EpisodeFile = file,
                            ViaBridge = viaBridge
                        };
                    }
                }
            }
        }

        return plexByFile;
    }

    private Dictionary<string, List<QbitMappedFile>> MapQbitTorrents(
        IEnumerable<TorrentRecord> torrents,
        IReadOnlyCollection<TorrentFileRecord> torrentFiles,
        Dictionary<string, List<TorrentRecord>> unpackedTorrents,
        IReadOnlyDictionary<string, string> radarrBridge,
        IReadOnlyDictionary<string, string> sonarrBridge,
        IReadOnlyDictionary<string, string> radarrByDownloadId,
        IReadOnlyDictionary<string, List<string>> sonarrByDownloadId)
    {
        // Two instances can hold the same torrent. It counts as seeding when either one seeds it.
        var torrentLookup = torrents
            .GroupBy(t => t.Hash, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(t => t.IsActive).First(), StringComparer.OrdinalIgnoreCase);
        var qbitByFile = new Dictionary<string, List<QbitMappedFile>>(StringComparer.OrdinalIgnoreCase);
        var packed = torrentFiles.GroupBy(f => f.TorrentHash, StringComparer.OrdinalIgnoreCase)
            .Where(g => torrentLookup.TryGetValue(g.Key, out var t) && PackedRelease.Is(t.Name, g.Select(f => (f.Name, f.Size, IsVideoFile(f.Name))).ToList()))
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var hash in packed)
        {
            // Radarr or Sonarr took the video out of it, so it belongs to that video and is no download of its own.
            var imported = radarrByDownloadId.TryGetValue(hash, out var movieFile) ? [movieFile] : sonarrByDownloadId.GetValueOrDefault(hash) ?? [];
            foreach (var file in imported)
            {
                if (!unpackedTorrents.TryGetValue(file, out var owners)) unpackedTorrents[file] = owners = [];
                owners.Add(torrentLookup[hash]);
            }
            if (imported.Count > 0) known.Add(hash);
        }

        foreach (var f in torrentFiles)
        {
            var fileName = Path.GetFileName(f.Name);
            if (string.IsNullOrEmpty(fileName)) continue;
            if (!IsVideoFile(fileName))
            {
                if (!packed.Contains(f.TorrentHash) || known.Contains(f.TorrentHash) || !PackedRelease.IsPart(f.Name, f.Size)) continue;
                // With its folder: every disc has a 00001.m2ts.
                Add(f.Name, new QbitMappedFile { Torrent = torrentLookup[f.TorrentHash], File = f });
                continue;
            }

            string matchKey = fileName;
            bool viaBridge = false;
            bool viaDownloadHash = false;

            if (radarrBridge.TryGetValue(fileName, out var radarrImported))
            {
                matchKey = radarrImported;
                viaBridge = true;
                _logger.LogDebug("qBit Radarr bridge match: {Original} -> {Imported}", fileName, radarrImported);
            }
            else if (sonarrBridge.TryGetValue(fileName, out var sonarrImported))
            {
                matchKey = sonarrImported;
                viaBridge = true;
                _logger.LogDebug("qBit Sonarr bridge match: {Original} -> {Imported}", fileName, sonarrImported);
            }
            else if (!string.IsNullOrEmpty(f.TorrentHash))
            {
                // Tier 5: Direct DownloadId (torrent infohash) bridge
                if (radarrByDownloadId.TryGetValue(f.TorrentHash, out var radarrByHash))
                {
                    matchKey = radarrByHash;
                    viaDownloadHash = true;
                }
                else if (sonarrByDownloadId.TryGetValue(f.TorrentHash, out var sonarrFiles) && sonarrFiles.Count > 0)
                {
                    if (sonarrFiles.Contains(fileName, StringComparer.OrdinalIgnoreCase))
                    {
                        // Imported under its own name. Two parts can share one episode number, so do not pair those by number.
                    }
                    else if (sonarrFiles.Count == 1)
                    {
                        matchKey = sonarrFiles[0];
                        viaDownloadHash = true;
                    }
                    else
                    {
                        // Season pack torrent: pair torrent file to imported file by SxxExx
                        var parsed = ExtractSeasonEpisodes(fileName);
                        if (parsed.HasValue)
                        {
                            var matchedImported = sonarrFiles.FirstOrDefault(sf =>
                            {
                                var sp = ExtractSeasonEpisodes(sf);
                                return sp.HasValue &&
                                       sp.Value.Season == parsed.Value.Season &&
                                       sp.Value.Episodes.Intersect(parsed.Value.Episodes).Any();
                            });
                            if (matchedImported != null)
                            {
                                matchKey = matchedImported;
                                viaDownloadHash = true;
                            }
                        }
                    }
                }
            }

            torrentLookup.TryGetValue(f.TorrentHash, out var torrent);

            Add(matchKey, new QbitMappedFile
            {
                Torrent = torrent,
                File = f,
                ViaBridge = viaBridge,
                ViaDownloadHash = viaDownloadHash
            });
        }

        return qbitByFile;

        void Add(string key, QbitMappedFile file)
        {
            if (!qbitByFile.TryGetValue(key, out var list)) qbitByFile[key] = list = [];
            list.Add(file);
        }
    }

    private static MatchStatus ComputeStatus(MatchedMediaEntry entry)
    {
        bool inPlex = entry.PlexMovie != null || entry.PlexEpisode != null;
        bool inRadarr = entry.RadarrMovie != null;
        bool inSonarr = entry.SonarrSeries != null || entry.SonarrEpisode != null;
        bool inQbit = entry.Torrent != null || entry.TorrentFile != null;

        return (inPlex, inRadarr, inSonarr, inQbit) switch
        {
            (true, true, false, true) => MatchStatus.AllThreeRadarr,
            (true, false, true, true) => MatchStatus.AllThreeSonarr,
            (true, true, false, false) => MatchStatus.PlexAndRadarr,
            (true, false, true, false) => MatchStatus.PlexAndSonarr,
            (true, false, false, true) => MatchStatus.PlexAndQbit,
            (false, true, false, true) => MatchStatus.RadarrAndQbit,
            (false, false, true, true) => MatchStatus.SonarrAndQbit,
            (true, false, false, false) => MatchStatus.PlexOnly,
            (false, true, false, false) => MatchStatus.RadarrOnly,
            (false, false, true, false) => MatchStatus.SonarrOnly,
            (false, false, false, true) => MatchStatus.QbitOnly,
            _ => MatchStatus.QbitOnly
        };
    }

    private static MatchConfidence ComputeConfidence(MatchedMediaEntry entry)
    {
        if (entry.IsManualMatch) return MatchConfidence.Manual;
        if (entry.MatchReasons.Count == 0) return MatchConfidence.None;

        if (entry.MatchReasons.Any(r => r.Method == MatchMethod.ExactSize))
            return MatchConfidence.Heuristic;

        if (entry.MatchReasons.Any(r => r.Method is MatchMethod.FolderPath or MatchMethod.ExternalId or MatchMethod.DownloadHash))
            return MatchConfidence.High;

        return MatchConfidence.Exact;
    }

    private static MatchConfidence ComputeGroupConfidence(List<MatchedMediaEntry> children)
    {
        if (children.Any(c => c.IsManualMatch)) return MatchConfidence.Manual;
        var nonNone = children.Where(c => c.MatchConfidence != MatchConfidence.None).Select(c => c.MatchConfidence).ToList();
        if (nonNone.Count == 0) return MatchConfidence.None;
        return nonNone.Min();
    }

    internal static (int Season, List<int> Episodes)? ExtractSeasonEpisodes(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return null;

        var m = SeasonEpisodeRegex.Match(fileName);
        if (!m.Success) return null;

        if (!int.TryParse(m.Groups["season"].Value, out int season) ||
            !int.TryParse(m.Groups["ep1"].Value, out int ep1))
        {
            return null;
        }

        var episodes = new List<int> { ep1 };
        var rest = m.Groups["rest"].Value;
        if (!string.IsNullOrEmpty(rest))
        {
            int prev = ep1;
            foreach (Match token in ExtraEpisodeTokenRegex.Matches(rest))
            {
                if (!int.TryParse(token.Groups["ep"].Value, out int nextEp)) continue;
                var sep = token.Groups["sep"].Value;
                bool isRange = sep.StartsWith('-') && nextEp > prev && (nextEp - prev) <= 6;
                if (isRange)
                {
                    for (int e = prev + 1; e <= nextEp; e++)
                    {
                        if (!episodes.Contains(e)) episodes.Add(e);
                    }
                }
                else if (!episodes.Contains(nextEp))
                {
                    episodes.Add(nextEp);
                }
                prev = nextEp;
            }
        }

        return (season, episodes);
    }

    private static int? ExtractTagInt(string? path, Regex regex)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var m = regex.Match(path);
        return m.Success && int.TryParse(m.Groups["id"].Value, out int id) ? id : null;
    }

    private static string GetLeafName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var parts = GetPathSegments(path);
        return parts.Length > 0 ? parts[^1] : string.Empty;
    }

    private static string GetParentFolderName(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return string.Empty;
        var parts = GetPathSegments(filePath);
        return parts.Length >= 2 ? parts[^2] : string.Empty;
    }

    private static string[] GetPathSegments(string path)
    {
        return path.Replace('\\', '/').TrimEnd('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
    }

    private static bool IsNamed(string? path, string fileName) =>
        fileName.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase);

    private static bool IsVideoFile(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && VideoExtensions.Contains(ext);
    }
}
