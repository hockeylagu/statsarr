using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public sealed partial class SqliteMatchStore
{
    public async Task<List<LibraryTitle>> LoadLibraryAsync(CancellationToken ct = default)
    {
        List<TitleRecord> titles;
        MovieNames names;
        using (var db = await factory.CreateDbContextAsync(ct))
        {
            titles = await db.Titles.AsNoTracking().Include(t => t.Score).OrderBy(t => t.SortOrder).ToListAsync(ct);
            names = await MovieNames.LoadAsync(db, ct);
        }
        if (titles.Count == 0) return [];

        int[] Ids(Func<TitleRecord, int?> of) => [.. titles.Select(of).OfType<int>().Distinct()];
        var plexMoviesTask = LoadAsync<PlexMovieRecord>(null, ct);
        var plexMovieFilesTask = LoadAsync<PlexMovieFileRecord>(null, ct);
        var plexEpisodesTask = LoadAsync<PlexEpisodeRecord>(Ids(t => t.PlexEpisodeId), ct);
        var plexEpisodeFilesTask = LoadAsync<PlexEpisodeFileRecord>(Ids(t => t.PlexEpisodeFileId), ct);
        var radarrMoviesTask = LoadAsync<RadarrMovieRecord>(null, ct);
        var sonarrSeriesTask = LoadAsync<SonarrSeriesRecord>(null, ct);
        var sonarrEpisodesTask = LoadAsync<SonarrEpisodeRecord>(Ids(t => t.SonarrEpisodeId), ct);
        var torrentsTask = LoadAsync<TorrentRecord>(null, ct);
        var seerTask = LoadAsync<SeerRequestRecord>(Ids(t => t.SeerRequestId), ct);
        var playsTask = LoadPlaysAsync(ct);
        var downloadsTask = LoadDownloadsAsync(ct);
        await Task.WhenAll(plexMoviesTask, plexMovieFilesTask, plexEpisodesTask, plexEpisodeFilesTask, radarrMoviesTask, sonarrSeriesTask, sonarrEpisodesTask, torrentsTask, seerTask, playsTask, downloadsTask);

        var (plexMovies, plexMovieFiles, plexEpisodes, plexEpisodeFiles) = (await plexMoviesTask, await plexMovieFilesTask, await plexEpisodesTask, await plexEpisodeFilesTask);
        var (radarrMovies, series, sonarrEpisodes, torrents, seer) = (await radarrMoviesTask, await sonarrSeriesTask, await sonarrEpisodesTask, await torrentsTask, await seerTask);
        var (allPlays, downloads) = (await playsTask, await downloadsTask);
        foreach (var episode in sonarrEpisodes.Values) episode.Series = series.GetValueOrDefault(episode.SonarrSeriesRecordId);

        return [.. titles.Select(title =>
        {
            var row = new LibraryTitle(title, [.. DeserializeList<int>(title.TautulliHistoryIdsJson).Distinct().Select(id => allPlays.GetValueOrDefault(id)).OfType<TautulliHistoryRecord>()])
            {
                Id = title.Id,
                FileName = title.FileName,
                Status = title.Status,
                LastDownload = downloads.GetValueOrDefault(title.StableKey),
                MatchConfidence = title.MatchConfidence,
                IsSeasonGroup = title.IsSeasonGroup,
                IsTorrentGroup = title.IsTorrentGroup,
                IncompleteSeason = title.IncompleteSeason,
                SeasonNumber = title.SeasonNumber,
                EpisodeCount = title.EpisodeCount,
                PlexShowTvdbId = title.PlexShowTvdbId,
                PlexMovie = Of(title.PlexMovieId, plexMovies),
                PlexFile = Of(title.PlexMovieFileId, plexMovieFiles),
                RadarrMovie = Of(title.RadarrMovieId, radarrMovies),
                PlexEpisode = Of(title.PlexEpisodeId, plexEpisodes),
                PlexEpisodeFile = Of(title.PlexEpisodeFileId, plexEpisodeFiles),
                SonarrSeries = Of(title.SonarrSeriesId, series),
                SonarrEpisode = Of(title.SonarrEpisodeId, sonarrEpisodes),
                Torrent = Of(title.TorrentId, torrents),
                LinkedTorrents = HydrateList(title.LinkedTorrentIdsJson, torrents),
                SeerRequest = Of(title.SeerRequestId, seer),
                FileTorrents = HydrateList(title.FileTorrentIdsJson, torrents),
                FileSeries = HydrateList(title.FileSeriesIdsJson, series)
            };
            SetScore(row, title.Score);
            names.Apply(row);
            return row;
        })];
    }

    private Task<Dictionary<string, LatestDownload>> LoadDownloadsAsync(CancellationToken ct) => Task.Run(async () =>
    {
        using var db = await factory.CreateDbContextAsync(ct);
        return await Download.LatestAsync(db, ct);
    }, ct);

    /// <summary>Only what <see cref="WatchProgress"/> needs of each play.</summary>
    private Task<Dictionary<int, TautulliHistoryRecord>> LoadPlaysAsync(CancellationToken ct) => Task.Run(async () =>
    {
        using var db = await factory.CreateDbContextAsync(ct);
        return await db.TautulliHistoryRecords.AsNoTracking()
            .Select(h => new TautulliHistoryRecord { Id = h.Id, User = h.User, DisplayName = h.DisplayName, PlexKey = h.PlexKey, PercentComplete = h.PercentComplete, WatchedAt = h.WatchedAt })
            .ToDictionaryAsync(h => h.Id, ct);
    }, ct);
}
