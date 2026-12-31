using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>What the apps say about their titles, as it was synced last.</summary>
public sealed record TitleSources(RadarrLookupResult Radarr, SonarrLookupResult Sonarr, List<PlexMovieRecord> PlexMovies, List<PlexEpisodeRecord> PlexEpisodes, List<PlexShowRecord> PlexShows,
    List<TorrentRecord> Torrents, List<TorrentFileRecord> TorrentFiles, List<TautulliHistoryRecord> Plays, List<SeerRequestRecord> Requests, List<ManualMatch> ManualMatches);

/// <summary>What Radarr and Sonarr have that belongs to a file. The rest is listed without one.</summary>
public sealed class LinkedIds
{
    public HashSet<int> Movies { get; } = [];
    public HashSet<int> Episodes { get; } = [];
    public HashSet<int> Series { get; } = [];
}

/// <summary>Finds what the apps have of the same movie or episode. The surest ways go first, and a later one only fills what they left open.</summary>
public sealed class TitleLinker(TitleSources sources, ILogger logger)
{
    private const long MinExactSizeFallbackBytes = 10L * 1024 * 1024; // 10 MiB

    private readonly LinkedIds _linked = new();
    private readonly List<MatchedMediaEntry> _titles = [];
    private readonly Dictionary<string, List<TorrentRecord>> _unpacked = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(int SeriesRecordId, int SeasonNumber, int EpisodeNumber), SonarrEpisodeRecord> _episodeByNumber = [];

    public async Task<List<MatchedMediaEntry>> LinkAsync(AllocationVerifier disk, CancellationToken ct)
    {
        foreach (var ep in sources.Sonarr.AllEpisodes)
            _episodeByNumber.TryAdd((ep.SonarrSeriesRecordId, ep.SeasonNumber, ep.EpisodeNumber), ep);

        LinkByName();
        LinkUnpackedTorrents();
        LinkMoviesByIdOrFolder();
        LinkEpisodesByIdOrFolder();
        LinkBySize();
        ManualLinks.Merge(_titles);
        LinkSharedFiles(_titles, await disk.FindSharedFilesAsync(_titles, ct));
        RemoveExtrasOfLinkedTorrents();
        AddTitlesWithoutFile();
        foreach (var title in _titles) title.MatchConfidence = ConfidenceOf(title);
        return _titles;
    }

    /// <summary>By the name of the file, also the one it had before Radarr or Sonarr imported it, or by the ID of its download.</summary>
    private void LinkByName()
    {
        var plexByFile = SourceFiles.OfPlex(sources, logger);
        var qbitByFile = SourceFiles.OfTorrents(sources, _unpacked, logger);
        var radarrByFile = sources.Radarr.MovieByImportedFile;
        var sonarrByFile = sources.Sonarr.EpisodeByImportedFile;
        var byHand = new ManualLinks(sources, _linked);

        var allFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in plexByFile.Keys) allFileNames.Add(k);
        foreach (var k in radarrByFile.Keys) allFileNames.Add(k);
        foreach (var k in sonarrByFile.Keys) allFileNames.Add(k);
        foreach (var k in qbitByFile.Keys) allFileNames.Add(k);

        foreach (var fileName in allFileNames)
        {
            var entry = new MatchedMediaEntry { FileName = fileName };
            var plexData = plexByFile.GetValueOrDefault(fileName);
            bool inRadarr = radarrByFile.TryGetValue(fileName, out var radarrData);
            bool inSonarr = sonarrByFile.TryGetValue(fileName, out var sonarrDataList);

            // Track matched IDs before potential conflict resolution
            if (inRadarr && radarrData.Movie != null) _linked.Movies.Add(radarrData.Movie.Id);
            if (inSonarr)
            {
                foreach (var s in sonarrDataList!)
                {
                    if (s.Episode != null) _linked.Episodes.Add(s.Episode.Id);
                    if (s.Series != null) _linked.Series.Add(s.Series.Id);
                }
            }

            // Constraint: a torrent can't match both a movie and a show
            if (inRadarr && inSonarr)
            {
                logger.LogWarning("File {FileName} matched in both Radarr and Sonarr history. Prioritizing Radarr movie: {MovieTitle}.", fileName, radarrData.Movie?.Title ?? "Unknown");
                inSonarr = false;
            }

            if (plexData != null) AddPlex(entry, plexData);
            if (inRadarr) AddRadarr(entry, radarrData.Movie, radarrData.History, plexData);
            if (inSonarr) AddSonarr(entry, sonarrDataList!, plexData);
            if (qbitByFile.GetValueOrDefault(fileName) is { Count: > 0 } torrents) AddTorrents(entry, torrents, plexData != null, inRadarr, inSonarr);
            byHand.Apply(entry);

            entry.Status = StatusOf(entry);
            _titles.Add(entry);
        }
    }

    private static void AddPlex(MatchedMediaEntry entry, PlexMappedEntry plexData)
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

    private static void AddRadarr(MatchedMediaEntry entry, RadarrMovieRecord? movie, RadarrHistoryRecord? history, PlexMappedEntry? plexData)
    {
        entry.RadarrMovie = movie;
        entry.RadarrHistory = history;
        if (plexData != null)
        {
            var method = plexData.ViaBridge ? MatchMethod.HistoryBridge : MatchMethod.ExactFilename;
            entry.MatchReasons.Add(new MatchReason(
                "Plex↔Radarr",
                method,
                method == MatchMethod.HistoryBridge
                    ? "Matched by the import history of Radarr"
                    : "Matched by the same file name"));
        }
    }

    private void AddSonarr(MatchedMediaEntry entry, List<(SonarrSeriesRecord? Series, SonarrEpisodeRecord? Episode, SonarrHistoryRecord? History)> sonarrDataList, PlexMappedEntry? plexData)
    {
        var first = sonarrDataList.First();
        entry.SonarrSeries = first.Series;
        entry.SonarrEpisode = first.Episode;
        entry.SonarrHistory = first.History;
        if (entry.SonarrEpisode != null) entry.SeasonNumber = entry.SonarrEpisode.SeasonNumber;

        if (plexData != null)
        {
            var method = plexData.ViaBridge ? MatchMethod.HistoryBridge : MatchMethod.ExactFilename;
            entry.MatchReasons.Add(new MatchReason(
                "Plex↔Sonarr",
                method,
                method == MatchMethod.HistoryBridge
                    ? "Matched by the import history of Sonarr"
                    : "Matched by the same file name"));
        }

        // Collect additional episodes from history
        for (int i = 1; i < sonarrDataList.Count; i++)
        {
            var extraEp = sonarrDataList[i].Episode;
            if (extraEp != null)
            {
                AttachEpisode(entry, extraEp);
            }
        }

        // Expand multi-episode filenames (S01E01E02, S01E01-E02, S01E01-03, etc.) and AdditionalPlexEpisodes
        if (entry.SonarrEpisode != null && entry.SonarrSeries != null)
        {
            ExpandMultiEpisodes(entry);
        }
    }

    private static void AddTorrents(MatchedMediaEntry entry, List<QbitMappedFile> qbitList, bool inPlex, bool inRadarr, bool inSonarr)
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

    /// <summary>Torrents of archives that Radarr or Sonarr unpacked.</summary>
    private void LinkUnpackedTorrents()
    {
        foreach (var entry in _titles.Where(e => !e.IsManualMatch))
        {
            if (!_unpacked.TryGetValue(entry.FileName, out var owners)) continue;
            entry.LinkedTorrents.AddRange(owners.ExceptBy(entry.LinkedTorrents.Select(t => t.Hash), t => t.Hash, StringComparer.OrdinalIgnoreCase).ToList());
            entry.Torrent ??= owners.OrderByDescending(t => t.IsActive).First();
            entry.MatchReasons.Add(new MatchReason(entry.RadarrMovie != null ? "qBit↔Radarr" : "qBit↔Sonarr", MatchMethod.DownloadHash, $"Matched by the download ID in {(entry.RadarrMovie != null ? "Radarr" : "Sonarr")}"));
            entry.Status = StatusOf(entry);
        }
    }

    /// <summary>For movies that Plex has under another name than Radarr.</summary>
    private void LinkMoviesByIdOrFolder()
    {
        var radarrByTmdbId = sources.Radarr.AllMovies.Where(m => m.TmdbId > 0).ToLookup(m => m.TmdbId);

        var radarrByFolder = sources.Radarr.AllMovies
            .Where(m => !string.IsNullOrWhiteSpace(m.Path))
            .Select(m => (Folder: MediaPath.Leaf(m.Path), Movie: m))
            .Where(x => !string.IsNullOrEmpty(x.Folder))
            .GroupBy(x => x.Folder, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Movie, StringComparer.OrdinalIgnoreCase);

        foreach (var entry in _titles)
        {
            if (entry.IsManualMatch || entry.PlexMovie == null || entry.RadarrMovie != null || entry.SonarrSeries != null) continue;

            RadarrMovieRecord? matchedMovie = null;
            MatchMethod? method = null;
            string? detail = null;

            // 1. Plex stored TmdbId or {tmdb-123} tag in FilePath
            int? tmdbId = entry.PlexMovie.TmdbId ?? MediaPath.TmdbId(entry.PlexFile?.FilePath);
            if (tmdbId.HasValue && PickByLibrary(radarrByTmdbId[tmdbId.Value], m => m.Path, entry.PlexFile?.FilePath) is { } byTmdb)
            {
                matchedMovie = byTmdb;
                method = MatchMethod.ExternalId;
                detail = $"Matched by TMDB ID {tmdbId.Value}";
            }
            else
            {
                // 2. Parent folder name match against RadarrMovieRecord.Path
                var parentFolder = MediaPath.Parent(entry.PlexFile?.FilePath);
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
                _linked.Movies.Add(matchedMovie.Id);
                entry.MatchReasons.Add(new MatchReason("Plex↔Radarr", method.Value, detail!));
                entry.Status = StatusOf(entry);
            }
        }
    }

    /// <summary>For episodes that Plex has under another name than Sonarr.</summary>
    private void LinkEpisodesByIdOrFolder()
    {
        var sonarrByTvdbId = sources.Sonarr.AllSeries.Where(s => s.TvdbId > 0).ToLookup(s => s.TvdbId);

        var sonarrByFolder = sources.Sonarr.AllSeries
            .Where(s => !string.IsNullOrWhiteSpace(s.Path))
            .Select(s => (Folder: MediaPath.Leaf(s.Path), Series: s))
            .Where(x => !string.IsNullOrEmpty(x.Folder))
            .GroupBy(x => x.Folder, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Series, StringComparer.OrdinalIgnoreCase);

        var plexShowByKey = sources.PlexShows
            .GroupBy(s => s.PlexKey)
            .ToDictionary(g => g.Key, g => g.First());

        foreach (var entry in _titles)
        {
            if (entry.IsManualMatch || entry.PlexEpisode == null || entry.SonarrEpisode != null || entry.RadarrMovie != null) continue;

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
            tvdbId ??= MediaPath.TvdbId(entry.PlexEpisodeFile?.FilePath);

            if (tvdbId.HasValue && PickByLibrary(sonarrByTvdbId[tvdbId.Value], s => s.Path, entry.PlexEpisodeFile?.FilePath) is { } byTvdb)
            {
                matchedSeries = byTvdb;
                method = MatchMethod.ExternalId;
                detail = $"Matched by TVDB ID {tvdbId.Value} + {FormattingHelper.Episode(entry.PlexEpisode.SeasonNumber, entry.PlexEpisode.EpisodeNumber)}";
            }
            else if (!string.IsNullOrEmpty(entry.PlexEpisodeFile?.FilePath))
            {
                // 2. Any path segment matches SonarrSeriesRecord.Path leaf folder
                var segments = MediaPath.Folders(entry.PlexEpisodeFile.FilePath);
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
                _episodeByNumber.TryGetValue((matchedSeries.Id, entry.PlexEpisode.SeasonNumber, entry.PlexEpisode.EpisodeNumber), out var matchedEpisode))
            {
                entry.SonarrSeries = matchedSeries;
                entry.SonarrEpisode = matchedEpisode;
                entry.SeasonNumber = matchedEpisode.SeasonNumber;
                _linked.Series.Add(matchedSeries.Id);
                _linked.Episodes.Add(matchedEpisode.Id);
                entry.MatchReasons.Add(new MatchReason("Plex↔Sonarr", method.Value, detail!));

                ExpandMultiEpisodes(entry);
                entry.Status = StatusOf(entry);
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

        var file = MediaPath.Folders(plexFilePath ?? string.Empty);
        var best = titles.GroupBy(t => SharedFolders(MediaPath.Folders(getPath(t) ?? string.Empty))).MaxBy(g => g.Key)!;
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

    /// <summary>For a download under another name than the file in Plex.</summary>
    private void LinkBySize()
    {
        // Index non-manual Plex-backed entries with video size > 10 MiB
        var plexEntriesBySize = new Dictionary<long, List<MatchedMediaEntry>>();
        foreach (var entry in _titles)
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

        foreach (var qbitEntry in _titles)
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
                var parsed = MediaPath.Episodes(qbitEntry.FileName);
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

            target.Status = StatusOf(target);
            mergedQbitEntries.Add(qbitEntry);
        }

        if (mergedQbitEntries.Count > 0)
        {
            _titles.RemoveAll(mergedQbitEntries.Contains);
        }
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
                target.Status = StatusOf(target);
            }
            merged.UnionWith(downloads);
        }
        results.RemoveAll(merged.Contains);
    }

    /// <summary>
    /// Bonus scenes, samples and replaced episodes inside a torrent that is still in use are not unlinked downloads:
    /// they cannot be removed without it.
    /// </summary>
    private void RemoveExtrasOfLinkedTorrents()
    {
        var linked = _titles
            .Where(e => e.Status != MatchStatus.QbitOnly)
            .SelectMany(e => e.LinkedTorrents)
            .Select(t => t.Hash)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        int removed = _titles.RemoveAll(e =>
            e.Status == MatchStatus.QbitOnly && !e.IsManualMatch && e.Torrent != null && linked.Contains(e.Torrent.Hash));
        if (removed > 0) logger.LogDebug("Skipped {Count} extra files that belong to linked torrents.", removed);
    }

    private void AddTitlesWithoutFile()
    {
        // Unmatched Radarr movies
        foreach (var movie in sources.Radarr.AllMovies)
        {
            if (!_linked.Movies.Contains(movie.Id))
            {
                _titles.Add(new MatchedMediaEntry
                {
                    FileName = Path.GetFileName(movie.Path) ?? movie.Title,
                    RadarrMovie = movie,
                    Status = MatchStatus.RadarrOnly
                });
            }
        }

        // Unmatched Sonarr episodes (for series that have some matches or monitored episodes)
        foreach (var episode in sources.Sonarr.AllEpisodes)
        {
            if (episode.Monitored && !_linked.Episodes.Contains(episode.Id))
            {
                _linked.Series.Add(episode.Series?.Id ?? episode.SonarrSeriesRecordId);
                _titles.Add(new MatchedMediaEntry
                {
                    FileName = $"{episode.Series?.Title} - {FormattingHelper.Episode(episode.SeasonNumber, episode.EpisodeNumber)} - {episode.Title}",
                    SonarrSeries = episode.Series,
                    SonarrEpisode = episode,
                    SeasonNumber = episode.SeasonNumber,
                    Status = MatchStatus.SonarrOnly
                });
            }
        }

        // Unmatched Sonarr series (only if NO episodes for this series were matched at all)
        foreach (var series in sources.Sonarr.AllSeries)
        {
            if (!_linked.Series.Contains(series.Id))
            {
                _titles.Add(new MatchedMediaEntry
                {
                    FileName = series.Title,
                    SonarrSeries = series,
                    Status = MatchStatus.SonarrOnly
                });
            }
        }
    }

    private void ExpandMultiEpisodes(MatchedMediaEntry entry)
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
        var parsed = MediaPath.Episodes(entry.FileName);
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
            if (_episodeByNumber.TryGetValue((entry.SonarrSeries.Id, entry.SonarrEpisode.SeasonNumber, epNum), out var extraEp))
            {
                if (AttachEpisode(entry, extraEp))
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

    private bool AttachEpisode(MatchedMediaEntry entry, SonarrEpisodeRecord extraEp)
    {
        if (entry.SonarrEpisode?.Id == extraEp.Id) return false;
        if (entry.SonarrEpisode2?.Id == extraEp.Id) return false;
        if (entry.AdditionalSonarrEpisodes.Any(e => e.Id == extraEp.Id)) return false;

        if (entry.SonarrEpisode2 == null)
        {
            entry.SonarrEpisode2 = extraEp;
        }
        entry.AdditionalSonarrEpisodes.Add(extraEp);
        _linked.Episodes.Add(extraEp.Id);
        return true;
    }

    internal static MatchStatus StatusOf(MatchedMediaEntry entry)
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

    private static MatchConfidence ConfidenceOf(MatchedMediaEntry entry)
    {
        if (entry.IsManualMatch) return MatchConfidence.Manual;
        if (entry.MatchReasons.Count == 0) return MatchConfidence.None;

        if (entry.MatchReasons.Any(r => r.Method == MatchMethod.ExactSize))
            return MatchConfidence.Heuristic;

        if (entry.MatchReasons.Any(r => r.Method is MatchMethod.FolderPath or MatchMethod.ExternalId or MatchMethod.DownloadHash))
            return MatchConfidence.High;

        return MatchConfidence.Exact;
    }
}
