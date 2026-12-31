using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

public sealed class PlexMappedEntry
{
    public PlexMovieRecord? Movie { get; init; }
    public PlexMovieFileRecord? MovieFile { get; init; }
    public PlexEpisodeRecord? Episode { get; init; }
    public PlexEpisodeFileRecord? EpisodeFile { get; init; }
    public List<PlexEpisodeRecord> AdditionalEpisodes { get; } = new();
    public bool ViaBridge { get; init; }
}

public sealed class QbitMappedFile
{
    public TorrentRecord? Torrent { get; init; }
    public TorrentFileRecord File { get; init; } = null!;
    public bool ViaBridge { get; init; }
    public bool ViaDownloadHash { get; init; }
}

/// <summary>The files of Plex and qBittorrent by the name that Radarr or Sonarr gave them.</summary>
public static class SourceFiles
{
    public static Dictionary<string, PlexMappedEntry> OfPlex(TitleSources sources, ILogger logger)
    {
        var (radarrBridge, sonarrBridge) = (sources.Radarr.SourceToImportedMap, sources.Sonarr.SourceToImportedMap);
        var plexByFile = new Dictionary<string, PlexMappedEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var movie in sources.PlexMovies)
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
                        logger.LogDebug("Plex Movie bridge match: {Original} -> {Imported}", fileName, importedName);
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

        foreach (var episode in sources.PlexEpisodes)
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
                        logger.LogDebug("Plex Episode bridge match: {Original} -> {Imported}", fileName, importedName);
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

    /// <param name="unpacked">Gets the torrents whose archives Radarr or Sonarr unpacked, by the name of the imported file.</param>
    public static Dictionary<string, List<QbitMappedFile>> OfTorrents(TitleSources sources, Dictionary<string, List<TorrentRecord>> unpacked, ILogger logger)
    {
        var (radarrBridge, sonarrBridge) = (sources.Radarr.SourceToImportedMap, sources.Sonarr.SourceToImportedMap);
        var (radarrByDownloadId, sonarrByDownloadId) = (sources.Radarr.DownloadIdToImportedFile, sources.Sonarr.DownloadIdToImportedFiles);
        // Two instances can hold the same torrent. It counts as seeding when either one seeds it.
        var torrentLookup = sources.Torrents
            .GroupBy(t => t.Hash, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(t => t.IsActive).First(), StringComparer.OrdinalIgnoreCase);
        var qbitByFile = new Dictionary<string, List<QbitMappedFile>>(StringComparer.OrdinalIgnoreCase);
        var packed = sources.TorrentFiles.GroupBy(f => f.TorrentHash, StringComparer.OrdinalIgnoreCase)
            .Where(g => torrentLookup.TryGetValue(g.Key, out var t) && PackedRelease.Is(t.Name, g.Select(f => (f.Name, f.Size, MediaPath.IsVideo(f.Name))).ToList()))
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var hash in packed)
        {
            // Radarr or Sonarr took the video out of it, so it belongs to that video and is no download of its own.
            var imported = radarrByDownloadId.TryGetValue(hash, out var movieFile) ? [movieFile] : sonarrByDownloadId.GetValueOrDefault(hash) ?? [];
            foreach (var file in imported)
            {
                if (!unpacked.TryGetValue(file, out var owners)) unpacked[file] = owners = [];
                owners.Add(torrentLookup[hash]);
            }
            if (imported.Count > 0) known.Add(hash);
        }

        foreach (var f in sources.TorrentFiles)
        {
            var fileName = Path.GetFileName(f.Name);
            if (string.IsNullOrEmpty(fileName)) continue;
            if (!MediaPath.IsVideo(fileName))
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
                logger.LogDebug("qBit Radarr bridge match: {Original} -> {Imported}", fileName, radarrImported);
            }
            else if (sonarrBridge.TryGetValue(fileName, out var sonarrImported))
            {
                matchKey = sonarrImported;
                viaBridge = true;
                logger.LogDebug("qBit Sonarr bridge match: {Original} -> {Imported}", fileName, sonarrImported);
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
                        var parsed = MediaPath.Episodes(fileName);
                        if (parsed.HasValue)
                        {
                            var matchedImported = sonarrFiles.FirstOrDefault(sf =>
                            {
                                var sp = MediaPath.Episodes(sf);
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
}
