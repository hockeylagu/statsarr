using Statsarr.Data;
using Statsarr.Helpers;
using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>The matches that someone made by hand. They win from everything else.</summary>
public sealed class ManualLinks
{
    private readonly TitleSources _sources;
    private readonly LinkedIds _linked;
    private readonly Dictionary<string, ManualMatch> _byFile;
    private readonly Dictionary<(int InstanceId, int RadarrMovieId), RadarrMovieRecord> _radarrByInstanceAndId = new();
    private readonly Dictionary<int, RadarrMovieRecord> _radarrById = new();
    private readonly Dictionary<(int InstanceId, int SonarrSeriesId), SonarrSeriesRecord> _sonarrSeriesByInstanceAndId = new();
    private readonly Dictionary<int, SonarrSeriesRecord> _sonarrSeriesById = new();
    private readonly Dictionary<(int InstanceId, int SonarrEpisodeId), SonarrEpisodeRecord> _sonarrEpisodeByInstanceAndId = new();
    private readonly Dictionary<int, SonarrEpisodeRecord> _sonarrEpisodeById = new();
    private readonly Dictionary<string, PlexMovieRecord> _plexMoviesByKey = new();
    private readonly Dictionary<string, PlexEpisodeRecord> _plexEpisodesByKey = new();
    private readonly Dictionary<string, TorrentRecord> _torrentsByHash = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<TorrentFileRecord>> _torrentFilesByHash = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="linked">Gets what a match by hand uses.</param>
    public ManualLinks(TitleSources sources, LinkedIds linked)
    {
        (_sources, _linked) = (sources, linked);
        _byFile = sources.ManualMatches.ToDictionary(m => m.FileName, StringComparer.OrdinalIgnoreCase);
        if (_byFile.Count == 0) return;

        foreach (var m in sources.Radarr.AllMovies)
        {
            _radarrByInstanceAndId.TryAdd((m.RadarrInstanceId, m.RadarrMovieId), m);
            _radarrById.TryAdd(m.RadarrMovieId, m);
        }

        foreach (var s in sources.Sonarr.AllSeries)
        {
            _sonarrSeriesByInstanceAndId.TryAdd((s.SonarrInstanceId, s.SonarrSeriesId), s);
            _sonarrSeriesById.TryAdd(s.SonarrSeriesId, s);
        }

        foreach (var ep in sources.Sonarr.AllEpisodes)
        {
            if (ep.Series != null)
            {
                _sonarrEpisodeByInstanceAndId.TryAdd((ep.Series.SonarrInstanceId, ep.SonarrEpisodeId), ep);
            }
            _sonarrEpisodeById.TryAdd(ep.SonarrEpisodeId, ep);
        }

        foreach (var m in sources.PlexMovies)
        {
            _plexMoviesByKey.TryAdd(m.PlexKey, m);
        }

        foreach (var ep in sources.PlexEpisodes)
        {
            _plexEpisodesByKey.TryAdd(ep.PlexKey, ep);
        }

        foreach (var t in sources.Torrents)
        {
            _torrentsByHash.TryAdd(t.Hash, t);
        }

        foreach (var f in sources.TorrentFiles)
        {
            if (!_torrentFilesByHash.TryGetValue(f.TorrentHash, out var list))
            {
                list = new List<TorrentFileRecord>();
                _torrentFilesByHash[f.TorrentHash] = list;
            }
            list.Add(f);
        }
    }

    /// <summary>Replaces what was found for this file, when someone matched it by hand.</summary>
    public void Apply(MatchedMediaEntry entry)
    {
        var fileName = entry.FileName;
        if (!_byFile.TryGetValue(fileName, out var manualMatch)) return;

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
                _radarrByInstanceAndId.TryGetValue((manualMatch.RadarrInstanceId.Value, manualMatch.RadarrMovieId.Value), out movie);
            else
                _radarrById.TryGetValue(manualMatch.RadarrMovieId.Value, out movie);

            if (movie != null)
            {
                entry.RadarrMovie = movie;
                _linked.Movies.Add(movie.Id);
            }
        }

        if (manualMatch.SonarrSeriesId.HasValue && manualMatch.SonarrSeriesId > 0)
        {
            SonarrSeriesRecord? series = null;
            if (manualMatch.SonarrInstanceId.HasValue)
                _sonarrSeriesByInstanceAndId.TryGetValue((manualMatch.SonarrInstanceId.Value, manualMatch.SonarrSeriesId.Value), out series);
            else
                _sonarrSeriesById.TryGetValue(manualMatch.SonarrSeriesId.Value, out series);

            if (series != null)
            {
                entry.SonarrSeries = series;
                _linked.Series.Add(series.Id);
            }
        }

        if (manualMatch.SonarrEpisodeId.HasValue && manualMatch.SonarrEpisodeId > 0)
        {
            SonarrEpisodeRecord? episode = null;
            if (manualMatch.SonarrInstanceId.HasValue)
                _sonarrEpisodeByInstanceAndId.TryGetValue((manualMatch.SonarrInstanceId.Value, manualMatch.SonarrEpisodeId.Value), out episode);
            else
                _sonarrEpisodeById.TryGetValue(manualMatch.SonarrEpisodeId.Value, out episode);

            if (episode != null)
            {
                entry.SonarrEpisode = episode;
                entry.SeasonNumber = episode.SeasonNumber;
                _linked.Episodes.Add(episode.Id);
            }
        }

        if (manualMatch.SonarrEpisodeId2.HasValue && manualMatch.SonarrEpisodeId2 > 0)
        {
            SonarrEpisodeRecord? episode = null;
            if (manualMatch.SonarrInstanceId.HasValue)
                _sonarrEpisodeByInstanceAndId.TryGetValue((manualMatch.SonarrInstanceId.Value, manualMatch.SonarrEpisodeId2.Value), out episode);
            else
                _sonarrEpisodeById.TryGetValue(manualMatch.SonarrEpisodeId2.Value, out episode);

            if (episode != null)
            {
                entry.SonarrEpisode2 = episode;
                _linked.Episodes.Add(episode.Id);
            }
        }

        if (!string.IsNullOrEmpty(manualMatch.PlexKey))
        {
            if (_plexMoviesByKey.TryGetValue(manualMatch.PlexKey, out var plexMovie))
            {
                entry.PlexMovie = plexMovie;
                entry.PlexFile = plexMovie.MediaFiles.FirstOrDefault(f => MediaPath.IsNamed(f.FilePath, fileName)) ?? plexMovie.MediaFiles.FirstOrDefault();
            }
            else if (_plexEpisodesByKey.TryGetValue(manualMatch.PlexKey, out var episode))
            {
                entry.PlexEpisode = episode;
                entry.PlexEpisodeFile = episode.MediaFiles.FirstOrDefault(f => MediaPath.IsNamed(f.FilePath, fileName)) ?? episode.MediaFiles.FirstOrDefault();
                entry.SeasonNumber = episode.SeasonNumber;
            }
        }

        if (!string.IsNullOrEmpty(manualMatch.TorrentHash))
        {
            if (_torrentsByHash.TryGetValue(manualMatch.TorrentHash, out var torrent))
            {
                entry.Torrent = torrent;
                entry.LinkedTorrents.Add(torrent);
                if (_torrentFilesByHash.TryGetValue(manualMatch.TorrentHash, out var filesForTorrent))
                {
                    entry.TorrentFile = filesForTorrent.FirstOrDefault(f =>
                    {
                        var fName = Path.GetFileName(f.Name);
                        return fName.Equals(fileName, StringComparison.OrdinalIgnoreCase) ||
                               (_sources.Radarr.SourceToImportedMap.TryGetValue(fName, out var radarrImported) && radarrImported.Equals(fileName, StringComparison.OrdinalIgnoreCase)) ||
                               (_sources.Sonarr.SourceToImportedMap.TryGetValue(fName, out var sonarrImported) && sonarrImported.Equals(fileName, StringComparison.OrdinalIgnoreCase));
                    });
                }
            }
        }

        entry.MatchReasons.Add(new MatchReason("Manual", MatchMethod.Manual, "Overridden by saved manual match"));
    }

    /// <summary>
    /// A manual match saved under another file name, such as the download's, would list its Plex file twice.
    /// The manual entry stays, because it is edited by that name, and takes what it does not set itself.
    /// </summary>
    public static void Merge(List<MatchedMediaEntry> results)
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
            manual.Status = TitleLinker.StatusOf(manual);
        }
        results.RemoveAll(merged.Contains);
    }
}
