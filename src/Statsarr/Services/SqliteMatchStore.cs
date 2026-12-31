using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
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
        if (db.Database.IsRelational())
        {
            await db.AppConfigs.Where(c => c.Id == 1).ExecuteUpdateAsync(set => set.SetProperty(c => c.MatchesStale, true)
                .SetProperty(c => c.MatchesRevision, c => c.MatchesRevision + 1), ct);
            return;
        }
        if (await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, ct) is not { } config) return;
        config.MatchesStale = true;
        config.MatchesRevision++;
        await db.SaveChangesAsync(ct);
    }

    // Without the revision: matches that are calculated right now keep their links, and their key names the choices they used.
    public async Task MarkChoicesStaleAsync(CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        if (db.Database.IsRelational())
        {
            await db.AppConfigs.Where(c => c.Id == 1).ExecuteUpdateAsync(set => set.SetProperty(c => c.MatchesStateKey, ""), ct);
            return;
        }
        if (await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, ct) is not { } config) return;
        config.MatchesStateKey = "";
        await db.SaveChangesAsync(ct);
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
        var rows = Flatten(entries);

        await WriteLock.WaitAsync(ct);
        try
        {
            using var db = await factory.CreateDbContextAsync(ct);
            db.ChangeTracker.AutoDetectChangesEnabled = false;

            var isRelational = db.Database.IsRelational();
            await using var tx = isRelational ? await db.Database.BeginTransactionAsync(ct) : null;

            if (isRelational)
            {
                await db.MatchedMediaRecords.ExecuteDeleteAsync(ct);
            }
            else
            {
                var existing = await db.MatchedMediaRecords.ToListAsync(ct);
                if (existing.Count > 0) db.MatchedMediaRecords.RemoveRange(existing);
            }

            if (rows.Count > 0)
            {
                if (db.Database.IsSqlite() && tx != null)
                {
                    await BulkInsertSqliteAsync(db.Database.GetDbConnection(), tx.GetDbTransaction(), rows, ct);
                }
                else
                {
                    db.MatchedMediaRecords.AddRange(rows);
                }
            }

            var config = await db.AppConfigs.FirstOrDefaultAsync(c => c.Id == 1, ct);
            if (config == null)
            {
                config = new AppConfig { Id = 1 };
                db.AppConfigs.Add(config);
            }
            config.MatchesStale = config.MatchesRevision != revision;
            config.MatchesComputedAtUtc = DateTime.UtcNow;
            config.MatchesStateKey = stateKey;
            db.Entry(config).State = config.Id == 1 && await db.AppConfigs.AsNoTracking().AnyAsync(c => c.Id == 1, ct)
                ? EntityState.Modified
                : EntityState.Added;

            await db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
            // The page shows these entries as they are, without loading them again.
            (await MovieNames.LoadAsync(db, ct)).Apply(entries);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<List<MatchedMediaRecord>> LoadTopLevelAsync(CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.MatchedMediaRecords
            .AsNoTracking()
            .Where(m => m.ParentId == null)
            .OrderBy(m => m.SortOrder)
            .ToListAsync(ct);
        var radarr = await db.RadarrMovieRecords.Select(m => new { m.Id, m.Title, m.Year }).ToDictionaryAsync(m => m.Id, ct);
        var plex = await db.PlexMovieRecords.Select(m => new { m.Id, m.Title, m.Year }).ToDictionaryAsync(m => m.Id, ct);
        var names = await MovieNames.LoadAsync(db, ct);
        // The same names as MatchedMediaEntry.Title.
        foreach (var row in rows)
        {
            if (row.RadarrMovieId is { } r && radarr.TryGetValue(r, out var movie)) row.Title = names.Of(movie.Title, movie.Year);
            else if (row.PlexMovieId is { } p && plex.TryGetValue(p, out var item)) row.Title = names.Of(item.Title, item.Year);
            else if (row.Status == MatchStatus.QbitOnly) row.Title = names.Shorten(row.Title);
        }
        return rows;
    }

    public async Task<List<MatchedMediaEntry>> LoadHydratedAsync(CancellationToken ct = default)
    {
        List<MatchedMediaRecord> rows;
        MovieNames names;
        using (var db = await factory.CreateDbContextAsync(ct))
        {
            rows = await db.MatchedMediaRecords
                .AsNoTracking()
                .OrderBy(m => m.SortOrder)
                .ToListAsync(ct);
            names = await MovieNames.LoadAsync(db, ct);
        }

        if (rows.Count == 0) return [];

        // Most rows of these three belong to no match.
        var radarrHistoryIds = Ids(r => r.RadarrHistoryId);
        var sonarrHistoryIds = Ids(r => r.SonarrHistoryId);
        var torrentFileIds = Ids(r => r.TorrentFileId);
        int[] Ids(Func<MatchedMediaRecord, int?> id) => rows.Select(id).OfType<int>().Distinct().ToArray();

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

        var entriesById = new Dictionary<int, MatchedMediaEntry>(rows.Count);
        var topLevel = new List<MatchedMediaEntry>();

        foreach (var row in rows)
        {
            var entry = new MatchedMediaEntry
            {
                FileName = row.FileName,
                Status = row.Status,
                MatchConfidence = row.MatchConfidence,
                IsSeasonGroup = row.IsSeasonGroup,
                IsTorrentGroup = row.IsTorrentGroup,
                IncompleteSeason = row.IncompleteSeason,
                IsManualMatch = row.IsManualMatch,
                SeasonNumber = row.SeasonNumber,
                EpisodeCount = row.EpisodeCount,
                PlexShowTvdbId = row.PlexShowTvdbId,
                DeletionLevel = row.DeletionLevel,
                DeletionScore = row.DeletionScore,
                DeletionRule = row.DeletionRule,
                RetentionPolicy = row.RetentionPolicy,
                RetentionKeepUntil = row.RetentionKeepUntil,
                RetentionSource = row.RetentionSource,
                IsSuggestedFavorite = row.IsSuggestedFavorite,
                IsDeletionPausedDueToStaleSync = row.IsDeletionPausedDueToStaleSync,
                IsDropped = row.IsDropped,
                ShouldUnmonitor = row.ShouldUnmonitor,
                VerifiedBytes = row.VerifiedBytes,

                PlexMovie = row.PlexMovieId is int pmId ? plexMovies.GetValueOrDefault(pmId) : null,
                PlexFile = row.PlexMovieFileId is int pmfId ? plexMovieFiles.GetValueOrDefault(pmfId) : null,
                RadarrMovie = row.RadarrMovieId is int rmId ? radarrMovies.GetValueOrDefault(rmId) : null,
                RadarrHistory = row.RadarrHistoryId is int rhId ? radarrHistory.GetValueOrDefault(rhId) : null,
                PlexEpisode = row.PlexEpisodeId is int peId ? plexEpisodes.GetValueOrDefault(peId) : null,
                PlexEpisodeFile = row.PlexEpisodeFileId is int pefId ? plexEpisodeFiles.GetValueOrDefault(pefId) : null,
                AdditionalPlexEpisodes = HydrateList(row.AdditionalPlexEpisodeIdsJson, plexEpisodes),
                SonarrSeries = row.SonarrSeriesId is int ssId ? sonarrSeries.GetValueOrDefault(ssId) : null,
                SonarrEpisode = row.SonarrEpisodeId is int seId ? sonarrEpisodes.GetValueOrDefault(seId) : null,
                SonarrEpisode2 = row.SonarrEpisode2Id is int se2Id ? sonarrEpisodes.GetValueOrDefault(se2Id) : null,
                AdditionalSonarrEpisodes = HydrateList(row.AdditionalSonarrEpisodeIdsJson, sonarrEpisodes),
                SonarrHistory = row.SonarrHistoryId is int shId ? sonarrHistory.GetValueOrDefault(shId) : null,
                Torrent = row.TorrentId is int tId ? torrents.GetValueOrDefault(tId) : null,
                TorrentFile = row.TorrentFileId is int tfId ? torrentFiles.GetValueOrDefault(tfId) : null,
                LinkedTorrents = HydrateList(row.LinkedTorrentIdsJson, torrents),
                TautulliHistory = HydrateList(row.TautulliHistoryIdsJson, tautulli),
                SeerRequest = row.SeerRequestId is int srId ? seer.GetValueOrDefault(srId) : null,
                MatchReasons = DeserializeList<MatchReason>(row.MatchReasonsJson),
                DeletionReasons = DeserializeList<DeletionReason>(row.DeletionReasonsJson)
            };

            entriesById[row.Id] = entry;
            if (row.ParentId == null)
            {
                topLevel.Add(entry);
            }
            else if (entriesById.TryGetValue(row.ParentId.Value, out var parent))
            {
                parent.GroupedEntries.Add(entry);
            }
        }

        names.Apply(topLevel);
        return topLevel;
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

    private static List<MatchedMediaRecord> Flatten(List<MatchedMediaEntry> entries)
    {
        var rows = new List<MatchedMediaRecord>(entries.Count);
        int nextId = 1;
        int sortOrder = 0;

        void AddTree(MatchedMediaEntry entry, int? parentId)
        {
            int id = nextId++;
            rows.Add(new MatchedMediaRecord
            {
                Id = id,
                ParentId = parentId,
                SortOrder = sortOrder++,
                FileName = entry.FileName,
                Status = entry.Status,
                MatchConfidence = entry.MatchConfidence,
                IsSeasonGroup = entry.IsSeasonGroup,
                IsTorrentGroup = entry.IsTorrentGroup,
                IncompleteSeason = entry.IncompleteSeason,
                IsManualMatch = entry.IsManualMatch,
                SeasonNumber = entry.SeasonNumber,
                EpisodeCount = entry.EpisodeCount,
                TotalSize = entry.TotalSize,
                VerifiedBytes = entry.VerifiedBytes,
                PlexShowTvdbId = entry.PlexShowTvdbId,
                IsSeeding = entry.IsSeeding,
                IsDownloaded = entry.IsDownloaded,
                IsPolicyProtected = entry.IsPolicyProtected,
                IsSuggestedFavorite = entry.IsSuggestedFavorite,
                IsDeletionPausedDueToStaleSync = entry.IsDeletionPausedDueToStaleSync,
                IsDropped = entry.IsDropped,
                ShouldUnmonitor = entry.ShouldUnmonitor,
                DeletionLevel = entry.DeletionLevel,
                DeletionScore = entry.DeletionScore,
                DeletionRule = entry.DeletionRule,
                TopDeletionReason = entry.TopDeletionReason,
                RetentionPolicy = entry.RetentionPolicy,
                RetentionKeepUntil = entry.RetentionKeepUntil,
                RetentionSource = entry.RetentionSource,
                StableKey = RetentionPolicyService.Keys(entry).First(),

                PlexMovieId = entry.PlexMovie?.Id is > 0 ? entry.PlexMovie.Id : null,
                PlexMovieFileId = entry.PlexFile?.Id is > 0 ? entry.PlexFile.Id : null,
                RadarrMovieId = entry.RadarrMovie?.Id is > 0 ? entry.RadarrMovie.Id : null,
                RadarrHistoryId = entry.RadarrHistory?.Id is > 0 ? entry.RadarrHistory.Id : null,
                PlexEpisodeId = entry.PlexEpisode?.Id is > 0 ? entry.PlexEpisode.Id : null,
                PlexEpisodeFileId = entry.PlexEpisodeFile?.Id is > 0 ? entry.PlexEpisodeFile.Id : null,
                AdditionalPlexEpisodeIdsJson = SerializeIds(entry.AdditionalPlexEpisodes.Select(e => e.Id)),
                SonarrSeriesId = entry.SonarrSeries?.Id is > 0 ? entry.SonarrSeries.Id : null,
                SonarrEpisodeId = entry.SonarrEpisode?.Id is > 0 ? entry.SonarrEpisode.Id : null,
                SonarrEpisode2Id = entry.SonarrEpisode2?.Id is > 0 ? entry.SonarrEpisode2.Id : null,
                AdditionalSonarrEpisodeIdsJson = SerializeIds(entry.AdditionalSonarrEpisodes.Select(e => e.Id)),
                SonarrHistoryId = entry.SonarrHistory?.Id is > 0 ? entry.SonarrHistory.Id : null,
                TorrentId = entry.Torrent?.Id is > 0 ? entry.Torrent.Id : null,
                TorrentFileId = entry.TorrentFile?.Id is > 0 ? entry.TorrentFile.Id : null,
                LinkedTorrentIdsJson = SerializeIds(entry.LinkedTorrents.Select(t => t.Id)),
                TautulliHistoryIdsJson = SerializeIds(entry.TautulliHistory.Select(h => h.Id)),
                SeerRequestId = entry.SeerRequest?.Id is > 0 ? entry.SeerRequest.Id : null,
                MatchReasonsJson = entry.MatchReasons.Count > 0 ? JsonSerializer.Serialize(entry.MatchReasons, JsonOptions) : null,
                DeletionReasonsJson = entry.DeletionReasons.Count > 0 ? JsonSerializer.Serialize(entry.DeletionReasons, JsonOptions) : null
            });

            foreach (var child in entry.GroupedEntries)
            {
                AddTree(child, id);
            }
        }

        foreach (var entry in entries)
        {
            AddTree(entry, null);
        }

        return rows;
    }

    private static async Task BulkInsertSqliteAsync(DbConnection connection, DbTransaction transaction, List<MatchedMediaRecord> rows, CancellationToken ct)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO MatchedMediaRecords (
                Id, ParentId, SortOrder, FileName, Status, MatchConfidence,
                IsSeasonGroup, IsTorrentGroup, IncompleteSeason, IsManualMatch, SeasonNumber, EpisodeCount,
                TotalSize, VerifiedBytes, PlexShowTvdbId, IsSeeding, IsDownloaded, IsPolicyProtected,
                IsSuggestedFavorite, IsDeletionPausedDueToStaleSync, DeletionLevel, DeletionScore, DeletionRule,
                TopDeletionReason, RetentionPolicy, RetentionKeepUntil, RetentionSource, StableKey,
                PlexMovieId, PlexMovieFileId, RadarrMovieId, RadarrHistoryId, PlexEpisodeId, PlexEpisodeFileId,
                AdditionalPlexEpisodeIdsJson, SonarrSeriesId, SonarrEpisodeId, SonarrEpisode2Id,
                AdditionalSonarrEpisodeIdsJson, SonarrHistoryId, TorrentId, TorrentFileId,
                LinkedTorrentIdsJson, TautulliHistoryIdsJson, SeerRequestId, MatchReasonsJson, DeletionReasonsJson,
                IsDropped, ShouldUnmonitor
            ) VALUES (
                $p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9,$p10,$p11,$p12,$p13,$p14,$p15,$p16,$p17,
                $p18,$p19,$p20,$p21,$p22,$p23,$p24,$p25,$p26,$p27,$p28,$p29,$p30,$p31,$p32,$p33,
                $p34,$p35,$p36,$p37,$p38,$p39,$p40,$p41,$p42,$p43,$p44,$p45,$p46,$p47,$p48
            )
            """;

        var parameters = new DbParameter[49];
        for (int i = 0; i < parameters.Length; i++)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = $"$p{i}";
            cmd.Parameters.Add(p);
            parameters[i] = p;
        }
        cmd.Prepare();

        static object DbVal(object? value) => value ?? DBNull.Value;

        foreach (var r in rows)
        {
            parameters[0].Value = r.Id;
            parameters[1].Value = DbVal(r.ParentId);
            parameters[2].Value = r.SortOrder;
            parameters[3].Value = r.FileName;
            parameters[4].Value = (int)r.Status;
            parameters[5].Value = (int)r.MatchConfidence;
            parameters[6].Value = r.IsSeasonGroup ? 1 : 0;
            parameters[7].Value = r.IsTorrentGroup ? 1 : 0;
            parameters[8].Value = r.IncompleteSeason ? 1 : 0;
            parameters[9].Value = r.IsManualMatch ? 1 : 0;
            parameters[10].Value = DbVal(r.SeasonNumber);
            parameters[11].Value = r.EpisodeCount;
            parameters[12].Value = r.TotalSize;
            parameters[13].Value = DbVal(r.VerifiedBytes);
            parameters[14].Value = DbVal(r.PlexShowTvdbId);
            parameters[15].Value = r.IsSeeding ? 1 : 0;
            parameters[16].Value = r.IsDownloaded ? 1 : 0;
            parameters[17].Value = r.IsPolicyProtected ? 1 : 0;
            parameters[18].Value = r.IsSuggestedFavorite ? 1 : 0;
            parameters[19].Value = r.IsDeletionPausedDueToStaleSync ? 1 : 0;
            parameters[20].Value = (int)r.DeletionLevel;
            parameters[21].Value = r.DeletionScore;
            parameters[22].Value = r.DeletionRule;
            parameters[23].Value = DbVal(r.TopDeletionReason);
            parameters[24].Value = (int)r.RetentionPolicy;
            parameters[25].Value = DbVal(r.RetentionKeepUntil?.ToString("O"));
            parameters[26].Value = r.RetentionSource;
            parameters[27].Value = r.StableKey;
            parameters[28].Value = DbVal(r.PlexMovieId);
            parameters[29].Value = DbVal(r.PlexMovieFileId);
            parameters[30].Value = DbVal(r.RadarrMovieId);
            parameters[31].Value = DbVal(r.RadarrHistoryId);
            parameters[32].Value = DbVal(r.PlexEpisodeId);
            parameters[33].Value = DbVal(r.PlexEpisodeFileId);
            parameters[34].Value = DbVal(r.AdditionalPlexEpisodeIdsJson);
            parameters[35].Value = DbVal(r.SonarrSeriesId);
            parameters[36].Value = DbVal(r.SonarrEpisodeId);
            parameters[37].Value = DbVal(r.SonarrEpisode2Id);
            parameters[38].Value = DbVal(r.AdditionalSonarrEpisodeIdsJson);
            parameters[39].Value = DbVal(r.SonarrHistoryId);
            parameters[40].Value = DbVal(r.TorrentId);
            parameters[41].Value = DbVal(r.TorrentFileId);
            parameters[42].Value = DbVal(r.LinkedTorrentIdsJson);
            parameters[43].Value = DbVal(r.TautulliHistoryIdsJson);
            parameters[44].Value = DbVal(r.SeerRequestId);
            parameters[45].Value = DbVal(r.MatchReasonsJson);
            parameters[46].Value = DbVal(r.DeletionReasonsJson);
            parameters[47].Value = r.IsDropped ? 1 : 0;
            parameters[48].Value = r.ShouldUnmonitor ? 1 : 0;
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    private static string? SerializeIds(IEnumerable<int> ids)
    {
        var list = ids.Where(id => id > 0).ToList();
        return list.Count > 0 ? JsonSerializer.Serialize(list, JsonOptions) : null;
    }
}
