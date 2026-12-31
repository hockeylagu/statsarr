using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public sealed class SqliteMatchStore(IDbContextFactory<AppDbContext> factory) : IMatchStore
{
    private static readonly JsonSerializerOptions JsonOptions = new();
    private static readonly SemaphoreSlim WriteLock = new(1, 1);

    public void MarkStale()
    {
        try
        {
            using var db = factory.CreateDbContext();
            MarkStaleAsync(db, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (ObjectDisposedException)
        {
            // Ignore during test teardown if in-memory connection already closed
        }
    }

    public async Task MarkStaleAsync(CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        await MarkStaleAsync(db, ct);
    }

    // Always written, also when already stale: matches may be about to be saved as current.
    private static async Task MarkStaleAsync(AppDbContext db, CancellationToken ct)
    {
        await db.AppConfigs.Where(c => c.Id == 1).ExecuteUpdateAsync(set => set.SetProperty(c => c.MatchesStale, true)
            .SetProperty(c => c.MatchesRevision, c => c.MatchesRevision + 1), ct);
    }

    // Without the revision: matches that are calculated right now keep their links, and their key names the choices they used.
    public async Task MarkChoicesStaleAsync(CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        await db.AppConfigs.Where(c => c.Id == 1).ExecuteUpdateAsync(set => set.SetProperty(c => c.MatchesStateKey, ""), ct);
    }

    public async Task<bool> AreLinksFreshAsync(CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        return await db.AppConfigs.AnyAsync(c => c.Id == 1 && !c.MatchesStale && c.MatchesComputedAtUtc != null, ct);
    }

    public async Task<long> GetRevisionAsync(CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        return await db.AppConfigs.Where(c => c.Id == 1).Select(c => c.MatchesRevision).FirstOrDefaultAsync(ct);
    }

    public async Task<bool> IsFreshAsync(string stateKey, CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        var config = await db.AppConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == 1, ct);
        if (config == null || config.MatchesStale || config.MatchesComputedAtUtc == null) return false;
        if (!string.Equals(config.MatchesStateKey, stateKey, StringComparison.Ordinal)) return false;
        return true;
    }

    public async Task SaveAsync(List<MatchedMediaEntry> entries, string stateKey, long revision, CancellationToken ct = default)
    {
        var titles = Records(entries);

        await WriteLock.WaitAsync(ct);
        try
        {
            using var db = await factory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // The rest goes with the titles.
            await db.Titles.ExecuteDeleteAsync(ct);
            await db.BulkInsertAsync(titles, ct);
            await db.BulkInsertAsync(titles.SelectMany(t => t.Files), ct);
            await db.BulkInsertAsync(titles.Select(t => t.Score!), ct);

            var now = DateTime.UtcNow;
            if (await db.AppConfigs.Where(c => c.Id == 1).ExecuteUpdateAsync(set => set
                .SetProperty(c => c.MatchesStale, c => c.MatchesRevision != revision)
                .SetProperty(c => c.MatchesComputedAtUtc, now)
                .SetProperty(c => c.MatchesStateKey, stateKey), ct) == 0)
            {
                db.AppConfigs.Add(new AppConfig { Id = 1, MatchesStale = false, MatchesComputedAtUtc = now, MatchesStateKey = stateKey });
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            // The page shows these entries as they are, without loading them again.
            (await MovieNames.LoadAsync(db, ct)).Apply(entries);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<List<TitleSummary>> LoadTopLevelAsync(CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.Titles.AsNoTracking().OrderBy(t => t.SortOrder).Select(t => new
        {
            t.PlexMovieId, t.RadarrMovieId, IsShow = t.SonarrSeriesId != null || t.SonarrEpisodeId != null || t.PlexEpisodeId != null,
            Title = new TitleSummary
            {
                Id = t.Id, FileName = t.FileName, Status = t.Status, MatchConfidence = t.MatchConfidence, IsSeasonGroup = t.IsSeasonGroup, IsTorrentGroup = t.IsTorrentGroup,
                IncompleteSeason = t.IncompleteSeason, IsManualMatch = t.IsManualMatch, SeasonNumber = t.SeasonNumber, EpisodeCount = t.EpisodeCount, TotalSize = t.TotalSize,
                PlexShowTvdbId = t.PlexShowTvdbId, IsSeeding = t.IsSeeding, IsDownloaded = t.IsDownloaded, StableKey = t.StableKey,
                VerifiedBytes = t.Score!.VerifiedBytes, IsSuggestedFavorite = t.Score.IsSuggestedFavorite, IsDeletionPausedDueToStaleSync = t.Score.IsDeletionPausedDueToStaleSync,
                IsDropped = t.Score.IsDropped, ShouldUnmonitor = t.Score.ShouldUnmonitor, DeletionLevel = t.Score.DeletionLevel, DeletionScore = t.Score.DeletionScore,
                DeletionRule = t.Score.DeletionRule, TopDeletionReason = t.Score.TopDeletionReason, RetentionPolicy = t.Score.RetentionPolicy,
                RetentionKeepUntil = t.Score.RetentionKeepUntil, RetentionSource = t.Score.RetentionSource
            }
        }).ToListAsync(ct);
        var radarr = await db.RadarrMovieRecords.Select(m => new { m.Id, m.Title, m.Year }).ToDictionaryAsync(m => m.Id, ct);
        var plex = await db.PlexMovieRecords.Select(m => new { m.Id, m.Title, m.Year }).ToDictionaryAsync(m => m.Id, ct);
        var names = await MovieNames.LoadAsync(db, ct);
        // The same names as MatchedMediaEntry.Title.
        foreach (var row in rows)
        {
            if (row.RadarrMovieId is { } r && radarr.TryGetValue(r, out var movie)) row.Title.Title = names.Of(movie.Title, movie.Year);
            else if (row.PlexMovieId is { } p && plex.TryGetValue(p, out var item)) row.Title.Title = names.Of(item.Title, item.Year);
            else if (row.IsShow) row.Title.Title = row.Title.FileName;
            else if (row.Title.Status == MatchStatus.QbitOnly) row.Title.Title = names.Shorten(row.Title.Title);
        }
        return [.. rows.Select(r => r.Title)];
    }

    public async Task<List<MatchedMediaEntry>> LoadHydratedAsync(CancellationToken ct = default)
    {
        List<TitleRecord> titles;
        List<TitleFileRecord> files;
        MovieNames names;
        using (var db = await factory.CreateDbContextAsync(ct))
        {
            titles = await db.Titles.AsNoTracking().Include(t => t.Score).OrderBy(t => t.SortOrder).ToListAsync(ct);
            files = await db.TitleFiles.AsNoTracking().OrderBy(f => f.SortOrder).ToListAsync(ct);
            names = await MovieNames.LoadAsync(db, ct);
        }
        if (titles.Count == 0) return [];

        // Most rows of these three belong to no match.
        List<LinkedRecord> rows = [.. titles, .. files];
        var radarrHistoryIds = titles.Select(t => t.RadarrHistoryId).OfType<int>().Distinct().ToArray();
        var sonarrHistoryIds = rows.Select(r => r.SonarrHistoryId).OfType<int>().Distinct().ToArray();
        var torrentFileIds = rows.Select(r => r.TorrentFileId).OfType<int>().Distinct().ToArray();

        // Load referenced entity tables concurrently
        var radarrTask = LoadDictAsync(db => db.RadarrInstances.AsNoTracking(), x => x.Id, ct);
        var sonarrTask = LoadDictAsync(db => db.SonarrInstances.AsNoTracking(), x => x.Id, ct);
        var plexMoviesTask = LoadDictAsync(db => db.PlexMovieRecords.AsNoTracking(), x => x.Id, ct);
        var plexMovieFilesTask = LoadDictAsync(db => db.PlexMovieFileRecords.AsNoTracking(), x => x.Id, ct);
        var plexEpisodesTask = LoadDictAsync(db => db.PlexEpisodeRecords.AsNoTracking(), x => x.Id, ct);
        var plexEpisodeFilesTask = LoadDictAsync(db => db.PlexEpisodeFileRecords.AsNoTracking(), x => x.Id, ct);
        var radarrMoviesTask = LoadDictAsync(db => db.RadarrMovieRecords.AsNoTracking(), x => x.Id, ct);
        var radarrHistoryTask = LoadDictAsync(db => db.RadarrHistoryRecords.AsNoTracking().Where(h => EF.Parameter(radarrHistoryIds).Contains(h.Id)), x => x.Id, ct);
        var sonarrSeriesTask = LoadDictAsync(db => db.SonarrSeriesRecords.AsNoTracking(), x => x.Id, ct);
        var sonarrEpisodesTask = LoadDictAsync(db => db.SonarrEpisodeRecords.AsNoTracking(), x => x.Id, ct);
        var sonarrHistoryTask = LoadDictAsync(db => db.SonarrHistoryRecords.AsNoTracking().Where(h => EF.Parameter(sonarrHistoryIds).Contains(h.Id)), x => x.Id, ct);
        var torrentsTask = LoadDictAsync(db => db.TorrentRecords.AsNoTracking(), x => x.Id, ct);
        var torrentFilesTask = LoadDictAsync(db => db.TorrentFileRecords.AsNoTracking().Where(f => EF.Parameter(torrentFileIds).Contains(f.Id)), x => x.Id, ct);
        var tautulliTask = LoadDictAsync(db => db.TautulliHistoryRecords.AsNoTracking(), x => x.Id, ct);
        var seerTask = LoadDictAsync(db => db.SeerRequestRecords.AsNoTracking(), x => x.Id, ct);

        await Task.WhenAll(
            plexMoviesTask, plexMovieFilesTask, plexEpisodesTask, plexEpisodeFilesTask,
            radarrMoviesTask, radarrHistoryTask, sonarrSeriesTask, sonarrEpisodesTask, sonarrHistoryTask,
            torrentsTask, torrentFilesTask, tautulliTask, seerTask, radarrTask, sonarrTask);

        var plexMovies = await plexMoviesTask;
        var plexMovieFiles = await plexMovieFilesTask;
        var plexEpisodes = await plexEpisodesTask;
        var plexEpisodeFiles = await plexEpisodeFilesTask;
        var radarrMovies = await radarrMoviesTask;
        var radarrHistory = await radarrHistoryTask;
        var sonarrSeries = await sonarrSeriesTask;
        var sonarrEpisodes = await sonarrEpisodesTask;
        var sonarrHistory = await sonarrHistoryTask;
        var torrents = await torrentsTask;
        var torrentFiles = await torrentFilesTask;
        var tautulli = await tautulliTask;
        var seer = await seerTask;

        // One instance for all, where a join makes a new one for each row.
        var (radarr, sonarr) = (await radarrTask, await sonarrTask);
        foreach (var movie in radarrMovies.Values) movie.RadarrInstance = radarr.GetValueOrDefault(movie.RadarrInstanceId);
        foreach (var item in radarrHistory.Values) item.RadarrInstance = radarr.GetValueOrDefault(item.RadarrInstanceId);
        foreach (var show in sonarrSeries.Values) show.SonarrInstance = sonarr.GetValueOrDefault(show.SonarrInstanceId);
        foreach (var item in sonarrHistory.Values) item.SonarrInstance = sonarr.GetValueOrDefault(item.SonarrInstanceId);
        foreach (var ep in sonarrEpisodes.Values)
            ep.Series = sonarrSeries.GetValueOrDefault(ep.SonarrSeriesRecordId);

        var parts = files.ToLookup(f => f.TitleId);
        var entries = new List<MatchedMediaEntry>(titles.Count);
        foreach (var title in titles)
        {
            var entry = Linked(title);
            entry.IsSeasonGroup = title.IsSeasonGroup;
            entry.IsTorrentGroup = title.IsTorrentGroup;
            entry.IncompleteSeason = title.IncompleteSeason;
            entry.EpisodeCount = title.EpisodeCount;
            entry.PlexShowTvdbId = title.PlexShowTvdbId;
            entry.PlexMovie = Of(title.PlexMovieId, plexMovies);
            entry.PlexFile = Of(title.PlexMovieFileId, plexMovieFiles);
            entry.RadarrMovie = Of(title.RadarrMovieId, radarrMovies);
            entry.RadarrHistory = Of(title.RadarrHistoryId, radarrHistory);
            entry.SeerRequest = Of(title.SeerRequestId, seer);
            entry.GroupedEntries.AddRange(parts[title.Id].Select(Linked));
            if (title.Score is { } score)
            {
                entry.VerifiedBytes = score.VerifiedBytes;
                entry.IsSuggestedFavorite = score.IsSuggestedFavorite;
                entry.IsDeletionPausedDueToStaleSync = score.IsDeletionPausedDueToStaleSync;
                entry.IsDropped = score.IsDropped;
                entry.ShouldUnmonitor = score.ShouldUnmonitor;
                entry.DeletionLevel = score.DeletionLevel;
                entry.DeletionScore = score.DeletionScore;
                entry.DeletionRule = score.DeletionRule;
                entry.DeletionReasons = DeserializeList<DeletionReason>(score.DeletionReasonsJson);
                entry.RetentionPolicy = score.RetentionPolicy;
                entry.RetentionKeepUntil = score.RetentionKeepUntil;
                entry.RetentionSource = score.RetentionSource;
            }
            entries.Add(entry);
        }
        names.Apply(entries);
        return entries;

        static T? Of<T>(int? id, Dictionary<int, T> all) where T : class => id is { } key ? all.GetValueOrDefault(key) : null;

        MatchedMediaEntry Linked(LinkedRecord row) => new()
        {
            FileName = row.FileName,
            Status = row.Status,
            MatchConfidence = row.MatchConfidence,
            IsManualMatch = row.IsManualMatch,
            SeasonNumber = row.SeasonNumber,
            PlexEpisode = Of(row.PlexEpisodeId, plexEpisodes),
            PlexEpisodeFile = Of(row.PlexEpisodeFileId, plexEpisodeFiles),
            AdditionalPlexEpisodes = HydrateList(row.AdditionalPlexEpisodeIdsJson, plexEpisodes),
            SonarrSeries = Of(row.SonarrSeriesId, sonarrSeries),
            SonarrEpisode = Of(row.SonarrEpisodeId, sonarrEpisodes),
            SonarrEpisode2 = Of(row.SonarrEpisode2Id, sonarrEpisodes),
            AdditionalSonarrEpisodes = HydrateList(row.AdditionalSonarrEpisodeIdsJson, sonarrEpisodes),
            SonarrHistory = Of(row.SonarrHistoryId, sonarrHistory),
            Torrent = Of(row.TorrentId, torrents),
            TorrentFile = Of(row.TorrentFileId, torrentFiles),
            LinkedTorrents = HydrateList(row.LinkedTorrentIdsJson, torrents),
            TautulliHistory = HydrateList(row.TautulliHistoryIdsJson, tautulli),
            MatchReasons = DeserializeList<MatchReason>(row.MatchReasonsJson)
        };
    }

    private async Task<Dictionary<int, T>> LoadDictAsync<T>(Func<AppDbContext, IQueryable<T>> query, Func<T, int> keySelector, CancellationToken ct) => await Task.Run(async () =>
    {
        // SQLite reads on the thread that asks, so each table needs its own.
        using var db = await factory.CreateDbContextAsync(ct);
        var list = await query(db).ToListAsync(ct);
        return list.ToDictionary(keySelector);
    }, ct);

    private static List<T> HydrateList<T>(string? json, Dictionary<int, T> lookup) where T : class
    {
        if (string.IsNullOrEmpty(json)) return [];
        var ids = JsonSerializer.Deserialize<List<int>>(json, JsonOptions);
        if (ids == null || ids.Count == 0) return [];
        var result = new List<T>(ids.Count);
        foreach (var id in ids)
        {
            if (lookup.TryGetValue(id, out var item)) result.Add(item);
        }
        return result;
    }

    private static List<T> DeserializeList<T>(string? json) =>
        string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<T>>(json, JsonOptions) ?? [];

    private static List<TitleRecord> Records(List<MatchedMediaEntry> entries)
    {
        var titles = new List<TitleRecord>(entries.Count);
        var files = 0;
        foreach (var entry in entries)
        {
            var title = Linked(new TitleRecord
            {
                Id = titles.Count + 1,
                SortOrder = titles.Count,
                IsSeasonGroup = entry.IsSeasonGroup,
                IsTorrentGroup = entry.IsTorrentGroup,
                IncompleteSeason = entry.IncompleteSeason,
                EpisodeCount = entry.EpisodeCount,
                PlexShowTvdbId = entry.PlexShowTvdbId,
                PlexMovieId = IdOf(entry.PlexMovie?.Id),
                PlexMovieFileId = IdOf(entry.PlexFile?.Id),
                RadarrMovieId = IdOf(entry.RadarrMovie?.Id),
                RadarrHistoryId = IdOf(entry.RadarrHistory?.Id),
                SeerRequestId = IdOf(entry.SeerRequest?.Id),
                TotalSize = entry.TotalSize,
                IsSeeding = entry.IsSeeding,
                IsDownloaded = entry.IsDownloaded,
                StableKey = RetentionPolicyService.Keys(entry).First()
            }, entry);
            title.Score = ScoreOf(entry, title.Id);
            title.Files = [.. entry.GroupedEntries.Select(file => Linked(new TitleFileRecord { Id = ++files, TitleId = title.Id, SortOrder = files }, file))];
            titles.Add(title);
        }
        return titles;
    }

    private static T Linked<T>(T row, MatchedMediaEntry entry) where T : LinkedRecord
    {
        row.FileName = entry.FileName;
        row.Status = entry.Status;
        row.MatchConfidence = entry.MatchConfidence;
        row.IsManualMatch = entry.IsManualMatch;
        row.SeasonNumber = entry.SeasonNumber;
        row.PlexEpisodeId = IdOf(entry.PlexEpisode?.Id);
        row.PlexEpisodeFileId = IdOf(entry.PlexEpisodeFile?.Id);
        row.AdditionalPlexEpisodeIdsJson = SerializeIds(entry.AdditionalPlexEpisodes.Select(e => e.Id));
        row.SonarrSeriesId = IdOf(entry.SonarrSeries?.Id);
        row.SonarrEpisodeId = IdOf(entry.SonarrEpisode?.Id);
        row.SonarrEpisode2Id = IdOf(entry.SonarrEpisode2?.Id);
        row.AdditionalSonarrEpisodeIdsJson = SerializeIds(entry.AdditionalSonarrEpisodes.Select(e => e.Id));
        row.SonarrHistoryId = IdOf(entry.SonarrHistory?.Id);
        row.TorrentId = IdOf(entry.Torrent?.Id);
        row.TorrentFileId = IdOf(entry.TorrentFile?.Id);
        row.LinkedTorrentIdsJson = SerializeIds(entry.LinkedTorrents.Select(t => t.Id));
        row.TautulliHistoryIdsJson = SerializeIds(entry.TautulliHistory.Select(h => h.Id));
        row.MatchReasonsJson = entry.MatchReasons.Count > 0 ? JsonSerializer.Serialize(entry.MatchReasons, JsonOptions) : null;
        return row;
    }

    private static TitleScoreRecord ScoreOf(MatchedMediaEntry entry, int titleId) => new()
    {
        TitleId = titleId,
        VerifiedBytes = entry.VerifiedBytes,
        IsSuggestedFavorite = entry.IsSuggestedFavorite,
        IsDeletionPausedDueToStaleSync = entry.IsDeletionPausedDueToStaleSync,
        IsDropped = entry.IsDropped,
        ShouldUnmonitor = entry.ShouldUnmonitor,
        DeletionLevel = entry.DeletionLevel,
        DeletionScore = entry.DeletionScore,
        DeletionRule = entry.DeletionRule,
        TopDeletionReason = entry.TopDeletionReason,
        DeletionReasonsJson = entry.DeletionReasons.Count > 0 ? JsonSerializer.Serialize(entry.DeletionReasons, JsonOptions) : null,
        RetentionPolicy = entry.RetentionPolicy,
        RetentionKeepUntil = entry.RetentionKeepUntil,
        RetentionSource = entry.RetentionSource
    };

    // Rows that are not stored have no id.
    private static int? IdOf(int? id) => id > 0 ? id : null;

    private static string? SerializeIds(IEnumerable<int> ids)
    {
        var list = ids.Where(id => id > 0).ToList();
        return list.Count > 0 ? JsonSerializer.Serialize(list, JsonOptions) : null;
    }
}
