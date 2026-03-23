using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Statsarr.Data;
using Statsarr.Models;
using Statsarr.Services; // This using statement is already present in the original file, but the instruction implies adding it. I will ensure it's there.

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
    private readonly IManualMatchService _manualMatchService;
    private readonly ILogger<MediaMatchingService> _logger;

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".wmv", ".mov", ".flv", ".webm"
    };

    private static readonly System.Text.RegularExpressions.Regex MultiEpisodeRegex = new(
        @"S(?<season>\d+)E(?<ep1>\d+)(?:[-_]E?(?<ep2>\d+))",
        System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public MediaMatchingService(
        IPlexService plexService,
        IQbittorrentService qbitService,
        IRadarrService radarrService,
        ISonarrService sonarrService,
        ITautulliService tautulliService,
        ISeerService seerService,
        IDeletionRuleService deletionRuleService,
        IManualMatchService manualMatchService,
        ILogger<MediaMatchingService> logger)
    {
        _plexService = plexService;
        _qbitService = qbitService;
        _radarrService = radarrService;
        _sonarrService = sonarrService;
        _tautulliService = tautulliService;
        _seerService = seerService;
        _deletionRuleService = deletionRuleService;
        _manualMatchService = manualMatchService;
        _logger = logger;
    }

    public async Task<List<MatchedMediaEntry>> GetMatchedMediaAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Starting media matching...");

        // 1. Get lookup data
        var radarrLookup = await _radarrService.GetMovieFileLookupAsync(ct);
        var sonarrLookup = await _sonarrService.GetEpisodeFileLookupAsync(ct);

        var radarrByFile = radarrLookup.MovieByImportedFile;
        var sonarrByFile = sonarrLookup.EpisodeByImportedFile;

        var radarrBridge = radarrLookup.SourceToImportedMap;
        var sonarrBridge = sonarrLookup.SourceToImportedMap;

        // 2. Map Plex (Movies and Episodes)
        var plexMovies = await _plexService.GetMovieRecordsAsync(ct);
        var plexEpisodes = await _plexService.GetEpisodeRecordsAsync(ct: ct);

        var plexByFile = MapPlexMedia(plexMovies, plexEpisodes, radarrBridge, sonarrBridge);

        // 3. Map Tautulli history
        var tautulliHistory = await _tautulliService.GetHistoryRecordsAsync(ct);
        var tautulliByPlexKey = tautulliHistory
            .GroupBy(t => t.PlexKey)
            .ToDictionary(g => g.Key, g => g.ToList());

        // 4. Map qBit torrents
        var torrents = await _qbitService.GetTorrentsAsync(ct);
        var torrentFiles = await _qbitService.GetTorrentFileRecordsAsync(ct);
        var qbitByFile = MapQbitTorrents(torrents, torrentFiles, radarrBridge, sonarrBridge);

        // 5. Map Seer requests
        var seerRequests = await _seerService.GetRequestRecordsAsync(ct);
        var requestsByTmdbId = seerRequests
            .Where(r => r.TmdbId.HasValue && r.MediaType == "movie")
            .GroupBy(r => r.TmdbId!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        var requestsByTvdbId = seerRequests
            .Where(r => r.TvdbId.HasValue && r.MediaType == "tv")
            .GroupBy(r => r.TvdbId!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        // 5.5. Get manual matches and extra data
        var manualMatches = await _manualMatchService.GetManualMatchesAsync(ct);
        var manualMatchLookup = manualMatches.ToDictionary(m => m.FileName, StringComparer.OrdinalIgnoreCase);

        var allSonarrEpisodes = await _sonarrService.GetEpisodeRecordsAsync(ct);
        var allSeriesData = await _sonarrService.GetSeriesRecordsAsync(ct);
        var plexShows = await _plexService.GetShowRecordsAsync(ct);

        // 6. Full outer join by filename
        var allFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in plexByFile.Keys) allFileNames.Add(k);
        foreach (var k in radarrByFile.Keys) allFileNames.Add(k);
        foreach (var k in sonarrByFile.Keys) allFileNames.Add(k);
        foreach (var k in qbitByFile.Keys) allFileNames.Add(k);
        // Manual matches should only be applied to existing files from providers, so we don't add them to the set here.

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
            bool inQbit = qbitByFile.TryGetValue(fileName, out var qbitData);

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

            // Constraint: a torrent can't match both a movie or a show
            if (inRadarr && inSonarr)
            {
                _logger.LogWarning("File {FileName} matched in both Radarr and Sonarr history. Prioritizing Radarr movie: {MovieTitle}.", fileName, radarrData.Movie?.Title ?? "Unknown");
                inSonarr = false;
            }

            if (inPlex)
            {
                entry.PlexMovie = plexData.Movie;
                entry.PlexFile = plexData.MovieFile;
                entry.PlexEpisode = plexData.Episode;
                entry.PlexEpisodeFile = plexData.EpisodeFile;
                if (entry.PlexEpisode != null) entry.SeasonNumber = entry.PlexEpisode.SeasonNumber;
            }
            if (inRadarr)
            {
                entry.RadarrMovie = radarrData.Movie;
                entry.RadarrHistory = radarrData.History;
            }
            if (inSonarr)
            {
                var first = sonarrDataList!.First();
                entry.SonarrSeries = first.Series;
                entry.SonarrEpisode = first.Episode;
                entry.SonarrHistory = first.History;
                if (entry.SonarrEpisode != null) entry.SeasonNumber = entry.SonarrEpisode.SeasonNumber;

                if (sonarrDataList!.Count > 1)
                {
                    entry.SonarrEpisode2 = sonarrDataList[1].Episode;
                }
                else if (entry.SonarrEpisode != null && entry.SonarrSeries != null)
                {
                    // If history only found 1 episode, check filename for multi-episode pattern
                    var match = MultiEpisodeRegex.Match(fileName);
                    if (match.Success)
                    {
                        if (int.TryParse(match.Groups["ep2"].Value, out int secondEpNum))
                        {
                            var secondEp = allSonarrEpisodes.FirstOrDefault(e =>
                                e.SonarrSeriesRecordId == entry.SonarrSeries!.Id &&
                                e.SeasonNumber == entry.SonarrEpisode!.SeasonNumber &&
                                e.EpisodeNumber == secondEpNum);

                            if (secondEp != null)
                            {
                                entry.SonarrEpisode2 = secondEp;
                                matchedSonarrEpisodeIds.Add(secondEp.Id);
                            }
                        }
                    }
                }
            }
            if (inQbit)
            {
                entry.Torrent = qbitData.Torrent;
                entry.TorrentFile = qbitData.File;
            }

            // 6.5 Apply Manual Matches
            if (manualMatchLookup.TryGetValue(fileName, out var manualMatch))
            {
                entry.IsManualMatch = true;
                // Reset automatic matches for this file entry if a manual match is defined
                entry.RadarrMovie = null;
                entry.RadarrHistory = null;
                entry.SonarrSeries = null;
                entry.SonarrEpisode = null;
                entry.SonarrHistory = null;
                entry.PlexMovie = null;
                entry.PlexFile = null;
                entry.PlexEpisode = null;
                entry.PlexEpisodeFile = null;
                entry.Torrent = null;
                entry.TorrentFile = null;
                inRadarr = false;
                inSonarr = false;
                inPlex = false;
                inQbit = false;

                if (manualMatch.RadarrMovieId.HasValue && manualMatch.RadarrMovieId > 0)
                {
                    var movie = radarrLookup.AllMovies.FirstOrDefault(m =>
                        m.RadarrMovieId == manualMatch.RadarrMovieId.Value &&
                        (!manualMatch.RadarrInstanceId.HasValue || m.RadarrInstanceId == manualMatch.RadarrInstanceId.Value));
                    if (movie != null)
                    {
                        entry.RadarrMovie = movie;
                        inRadarr = true;
                        matchedRadarrMovieIds.Add(movie.Id);
                    }
                }

                if (manualMatch.SonarrSeriesId.HasValue && manualMatch.SonarrSeriesId > 0)
                {
                    var series = allSeriesData.FirstOrDefault(s =>
                        s.SonarrSeriesId == manualMatch.SonarrSeriesId.Value &&
                        (!manualMatch.SonarrInstanceId.HasValue || s.SonarrInstanceId == manualMatch.SonarrInstanceId.Value));
                    if (series != null)
                    {
                        entry.SonarrSeries = series;
                        inSonarr = true;
                        matchedSonarrSeriesIds.Add(series.Id);
                    }
                }

                if (manualMatch.SonarrEpisodeId.HasValue && manualMatch.SonarrEpisodeId > 0)
                {
                    var episode = allSonarrEpisodes.FirstOrDefault(e =>
                        e.SonarrEpisodeId == manualMatch.SonarrEpisodeId.Value &&
                        (!manualMatch.SonarrInstanceId.HasValue || e.Series?.SonarrInstanceId == manualMatch.SonarrInstanceId.Value));
                    if (episode != null)
                    {
                        entry.SonarrEpisode = episode;
                        entry.SeasonNumber = episode.SeasonNumber;
                        inSonarr = true;
                        matchedSonarrEpisodeIds.Add(episode.Id);
                    }
                }

                if (manualMatch.SonarrEpisodeId2.HasValue && manualMatch.SonarrEpisodeId2 > 0)
                {
                    var episode = allSonarrEpisodes.FirstOrDefault(e =>
                        e.SonarrEpisodeId == manualMatch.SonarrEpisodeId2.Value &&
                        (!manualMatch.SonarrInstanceId.HasValue || e.Series?.SonarrInstanceId == manualMatch.SonarrInstanceId.Value));
                    if (episode != null)
                    {
                        entry.SonarrEpisode2 = episode;
                        inSonarr = true;
                        matchedSonarrEpisodeIds.Add(episode.Id);
                    }
                }

                if (!string.IsNullOrEmpty(manualMatch.PlexKey))
                {
                    // Look in both movies and episodes
                    var plexMovie = plexMovies.FirstOrDefault(m => m.PlexKey == manualMatch.PlexKey);
                    if (plexMovie != null)
                    {
                        entry.PlexMovie = plexMovie;
                        entry.PlexFile = plexMovie.MediaFiles.FirstOrDefault();
                        inPlex = true;
                    }
                    else
                    {
                        var episode = plexEpisodes.FirstOrDefault(e => e.PlexKey == manualMatch.PlexKey);
                        if (episode != null)
                        {
                            entry.PlexEpisode = episode;
                            entry.PlexEpisodeFile = episode.MediaFiles.FirstOrDefault();
                            entry.SeasonNumber = episode.SeasonNumber;
                            inPlex = true;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(manualMatch.TorrentHash))
                {
                    var torrent = torrents.FirstOrDefault(t => t.Hash.Equals(manualMatch.TorrentHash, StringComparison.OrdinalIgnoreCase));
                    if (torrent != null)
                    {
                        entry.Torrent = torrent;
                        // Find a file in this torrent that matches the entry's filename (considering bridges)
                        entry.TorrentFile = torrentFiles.FirstOrDefault(f =>
                            f.TorrentHash.Equals(manualMatch.TorrentHash, StringComparison.OrdinalIgnoreCase) &&
                            (Path.GetFileName(f.Name).Equals(fileName, StringComparison.OrdinalIgnoreCase) ||
                             (radarrBridge.TryGetValue(Path.GetFileName(f.Name), out var radarrImported) && radarrImported.Equals(fileName, StringComparison.OrdinalIgnoreCase)) ||
                             (sonarrBridge.TryGetValue(Path.GetFileName(f.Name), out var sonarrImported) && sonarrImported.Equals(fileName, StringComparison.OrdinalIgnoreCase))));

                        inQbit = true;
                    }
                }
            }

            entry.Status = (inPlex, inRadarr, inSonarr, inQbit) switch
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

            results.Add(entry);
        }

        // 5. Add unmatched Radarr movies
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

        // 6. Add unmatched Sonarr episodes (for series that have some matches but some missing episodes)
        foreach (var episode in allSonarrEpisodes)
        {
            if (episode.Monitored && !matchedSonarrEpisodeIds.Contains(episode.Id))
            {
                results.Add(new MatchedMediaEntry
                {
                    FileName = $"{episode.Series?.Title} - S{episode.SeasonNumber:D2}E{episode.EpisodeNumber:D2} - {episode.Title}",
                    SonarrSeries = episode.Series,
                    SonarrEpisode = episode,
                    SeasonNumber = episode.SeasonNumber,
                    Status = MatchStatus.SonarrOnly
                });
            }
        }

        // 6.1 Add unmatched Sonarr series (only if NO episodes for this series were matched at all)
        foreach (var series in allSeriesData)
        {
            if (!matchedSonarrSeriesIds.Contains(series.Id))
            {
                // Also check if any episodes for this series have been added to results already 
                // (e.g. by history in the first loop or by the unmatched episodes loop above)
                if (!results.Any(r => r.SonarrSeries?.Id == series.Id))
                {
                    results.Add(new MatchedMediaEntry
                    {
                        FileName = series.Title,
                        SonarrSeries = series,
                        Status = MatchStatus.SonarrOnly
                    });
                }
            }
        }

        // 7. Group episodes by season (Sonarr and Plex-only)
        results = GroupSeasons(results, allSonarrEpisodes, plexEpisodes, plexShows);

        // 8. Group qBit-only torrents by torrent hash
        results = GroupQbitTorrents(results);

        // 9. Match Seer requests and Tautulli history for ALL entries
        foreach (var entry in results)
        {
            // Match Tautulli History
            string? plexKey = entry.PlexMovie?.PlexKey ?? entry.PlexEpisode?.PlexKey;
            if (plexKey != null && tautulliByPlexKey.TryGetValue(plexKey, out var history))
            {
                entry.TautulliHistory = history;
            }

            // Match Seer Request
            if (entry.RadarrMovie != null && requestsByTmdbId.TryGetValue(entry.RadarrMovie.TmdbId, out var movieRequest))
            {
                entry.SeerRequest = movieRequest;
            }
            else if (entry.SonarrSeries != null && requestsByTvdbId.TryGetValue(entry.SonarrSeries.TvdbId, out var tvRequest))
            {
                entry.SeerRequest = tvRequest;
            }
        }

        // 10. Populate Deletion Priorities and Rules
        await _deletionRuleService.PopulateDeletionPrioritiesAsync(results, ct);

        _logger.LogInformation("Successfully matched {Total} media entries.", results.Count);

        var statusSummary = results.GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .OrderBy(s => s.Status);
        
        foreach (var s in statusSummary)
        {
            _logger.LogDebug("Match Status Summary - {Status}: {Count}", s.Status, s.Count);
        }

        return results.OrderBy(r => r.FileName).ToList();
    }

    private List<MatchedMediaEntry> GroupSeasons(
        List<MatchedMediaEntry> entries,
        List<SonarrEpisodeRecord> allSonarrEpisodes,
        List<PlexEpisodeRecord> allPlexEpisodes,
        List<PlexShowRecord> plexShows)
    {
        var result = entries.ToList();
        var toRemove = new List<MatchedMediaEntry>();

        // 1. Group by Sonarr Series + Season
        var sonarrGroups = entries
            .Where(e => e.SonarrEpisode != null && e.SonarrSeries != null)
            .GroupBy(e => (SeriesId: e.SonarrSeries!.Id, SeasonNumber: e.SonarrEpisode!.SeasonNumber))
            .ToList();

        var sonarrEpisodesBySeason = allSonarrEpisodes
            .GroupBy(e => (SeriesId: e.SonarrSeriesRecordId, SeasonNumber: e.SeasonNumber))
            .ToDictionary(g => g.Key, g => g.Count());

        foreach (var group in sonarrGroups)
        {
            if (!sonarrEpisodesBySeason.TryGetValue(group.Key, out int totalInSeason)) continue;

            // Check if all episodes in the season are in this group AND all are "matched"
            // We count distinct episode IDs to handle multi-episode files correctly
            var episodesInGroup = group.SelectMany(e => new[] { e.SonarrEpisode?.Id, e.SonarrEpisode2?.Id })
                                       .Where(id => id.HasValue)
                                       .Distinct()
                                       .Count();

            var groupStatuses = group.Select(e => e.Status).Distinct().ToList();
            bool isAllSonarrOnly = groupStatuses.Count == 1 && groupStatuses[0] == MatchStatus.SonarrOnly;
            bool isAllMatched = groupStatuses.All(s => s == MatchStatus.AllThreeSonarr || s == MatchStatus.PlexAndSonarr);

            bool allMatched = totalInSeason > 1 &&
                              episodesInGroup == totalInSeason &&
                              (isAllSonarrOnly || isAllMatched);

            if (allMatched)
            {
                var first = group.First();
                var seasonEntry = new MatchedMediaEntry
                {
                    FileName = $"{first.SonarrSeries?.Title} - Season {group.Key.SeasonNumber:D2}",
                    SonarrSeries = first.SonarrSeries,
                    Status = isAllSonarrOnly ? MatchStatus.SonarrOnly : (group.All(e => e.Status == MatchStatus.AllThreeSonarr) ? MatchStatus.AllThreeSonarr : MatchStatus.PlexAndSonarr),
                    IsSeasonGroup = true,
                    SeasonNumber = group.Key.SeasonNumber,
                    EpisodeCount = totalInSeason,
                    PlexEpisode = first.PlexEpisode,
                    SonarrEpisode = first.SonarrEpisode,
                    SonarrHistory = first.SonarrHistory,
                    Torrent = first.Torrent,
                    GroupedEntries = group.ToList()
                };

                result.Add(seasonEntry);
                toRemove.AddRange(group);
            }
            else
            {
                // If not all matched but there is more than 1 possible episode in the season, 
                // we mark them as originating from an incomplete season.
                // An incomplete season is one where statuses are mixed (some matched, some missing).
                bool isMixed = groupStatuses.Count > 1;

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
        var groupedBySonarr = new HashSet<MatchedMediaEntry>(toRemove);
        var plexGroups = entries
            .Where(e => e.PlexEpisode != null && !groupedBySonarr.Contains(e))
            .GroupBy(e => (ShowPlexKey: e.PlexEpisode!.ShowPlexKey, SeasonNumber: e.PlexEpisode!.SeasonNumber))
            .ToList();

        var plexEpisodesBySeason = allPlexEpisodes
            .GroupBy(e => (ShowPlexKey: e.ShowPlexKey, SeasonNumber: e.SeasonNumber))
            .ToDictionary(g => g.Key, g => g.Count());

        var plexShowsByKey = plexShows.ToDictionary(s => s.PlexKey, s => s.Title);

        foreach (var group in plexGroups)
        {
            if (!plexEpisodesBySeason.TryGetValue(group.Key, out int totalInSeason)) continue;

            // Only group if there's more than one episode AND all episodes from Plex for this season are present
            bool allMatched = totalInSeason > 1 &&
                             group.Count() == totalInSeason &&
                             group.All(e => e.Status == MatchStatus.PlexOnly || e.Status == MatchStatus.PlexAndQbit);

            if (allMatched)
            {
                var first = group.First();
                plexShowsByKey.TryGetValue(group.Key.ShowPlexKey, out var showTitle);

                var seasonEntry = new MatchedMediaEntry
                {
                    FileName = $"{(showTitle ?? "Unknown Show")} - Season {group.Key.SeasonNumber:D2}",
                    Status = group.All(e => e.Status == MatchStatus.PlexAndQbit) ? MatchStatus.PlexAndQbit : MatchStatus.PlexOnly,
                    IsSeasonGroup = true,
                    SeasonNumber = group.Key.SeasonNumber,
                    EpisodeCount = totalInSeason,
                    PlexEpisode = first.PlexEpisode,
                    Torrent = first.Torrent,
                    GroupedEntries = group.ToList()
                };

                result.Add(seasonEntry);
                toRemove.AddRange(group);
            }
        }

        foreach (var item in toRemove) result.Remove(item);

        return result;
    }

    private List<MatchedMediaEntry> GroupQbitTorrents(List<MatchedMediaEntry> entries)
    {
        var qbitOnlyGroups = entries
            .Where(e => e.Status == MatchStatus.QbitOnly && e.Torrent != null)
            .GroupBy(e => e.Torrent!.Hash)
            .ToList();

        var result = entries.ToList();
        var toRemove = new List<MatchedMediaEntry>();

        foreach (var group in qbitOnlyGroups)
        {
            // Only group if there's more than one file in the torrent to reduce rows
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
            toRemove.AddRange(group);
        }

        foreach (var item in toRemove) result.Remove(item);

        return result;
    }

    private Dictionary<string, (PlexMovieRecord? Movie, PlexMovieFileRecord? MovieFile, PlexEpisodeRecord? Episode, PlexEpisodeFileRecord? EpisodeFile)> MapPlexMedia(
        IEnumerable<PlexMovieRecord> movies,
        IEnumerable<PlexEpisodeRecord> episodes,
        IReadOnlyDictionary<string, string> radarrBridge,
        IReadOnlyDictionary<string, string> sonarrBridge)
    {
        var plexByFile = new Dictionary<string, (PlexMovieRecord? Movie, PlexMovieFileRecord? MovieFile, PlexEpisodeRecord? Episode, PlexEpisodeFileRecord? EpisodeFile)>(StringComparer.OrdinalIgnoreCase);

        foreach (var movie in movies)
        {
            foreach (var file in movie.MediaFiles)
            {
                var fileName = Path.GetFileName(file.FilePath);
                if (!string.IsNullOrEmpty(fileName) && IsVideoFile(fileName))
                {
                    var matchKey = radarrBridge.TryGetValue(fileName, out var importedName) ? importedName : fileName;
                    if (importedName != null) {
                        _logger.LogDebug("Plex Movie bridge match: {Original} -> {Imported}", fileName, importedName);
                    }
                    plexByFile.TryAdd(matchKey, (movie, file, null, null));
                }
            }
        }

        foreach (var episode in episodes)
        {
            foreach (var file in episode.MediaFiles)
            {
                var fileName = Path.GetFileName(file.FilePath);
                if (!string.IsNullOrEmpty(fileName) && IsVideoFile(fileName))
                {
                    var matchKey = sonarrBridge.TryGetValue(fileName, out var importedName) ? importedName : fileName;
                    if (importedName != null) {
                        _logger.LogDebug("Plex Episode bridge match: {Original} -> {Imported}", fileName, importedName);
                    }
                    plexByFile.TryAdd(matchKey, (null, null, episode, file));
                }
            }
        }

        return plexByFile;
    }

    private Dictionary<string, (TorrentRecord? Torrent, TorrentFileRecord File)> MapQbitTorrents(
        IEnumerable<TorrentRecord> torrents,
        IEnumerable<TorrentFileRecord> torrentFiles,
        IReadOnlyDictionary<string, string> radarrBridge,
        IReadOnlyDictionary<string, string> sonarrBridge)
    {
        var torrentLookup = torrents.ToDictionary(t => t.Hash, StringComparer.OrdinalIgnoreCase);
        var qbitByFile = new Dictionary<string, (TorrentRecord? Torrent, TorrentFileRecord File)>(StringComparer.OrdinalIgnoreCase);

        foreach (var f in torrentFiles)
        {
            var fileName = Path.GetFileName(f.Name);
            if (!string.IsNullOrEmpty(fileName) && IsVideoFile(fileName))
            {
                // Try Radarr bridge first, then Sonarr bridge
                string matchKey = fileName;
                if (radarrBridge.TryGetValue(fileName, out var radarrImported))
                {
                    matchKey = radarrImported;
                    _logger.LogDebug("qBit Radarr bridge match: {Original} -> {Imported}", fileName, radarrImported);
                }
                else if (sonarrBridge.TryGetValue(fileName, out var sonarrImported))
                {
                    matchKey = sonarrImported;
                    _logger.LogDebug("qBit Sonarr bridge match: {Original} -> {Imported}", fileName, sonarrImported);
                }

                torrentLookup.TryGetValue(f.TorrentHash, out var torrent);
                qbitByFile.TryAdd(matchKey, (torrent, f));
            }
        }
        return qbitByFile;
    }

    private static bool IsVideoFile(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && VideoExtensions.Contains(ext);
    }
}
