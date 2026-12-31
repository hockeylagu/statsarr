using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Statsarr.Data;
using Statsarr.Models;

namespace Statsarr.Services;

public sealed partial class SqliteMatchStore(IDbContextFactory<AppDbContext> factory) : IMatchStore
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

    public async Task SaveChoiceAsync(AppDbContext db, IReadOnlyCollection<string>? keys, CancellationToken ct = default)
    {
        await using var tx = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.AppConfigs.Where(c => c.Id == 1).ExecuteUpdateAsync(set => set.SetProperty(c => c.MatchesChoices, c => c.MatchesChoices + 1), ct);
        if (keys == null) await db.AppConfigs.Where(c => c.Id == 1).ExecuteUpdateAsync(set => set.SetProperty(c => c.MatchesScoresKey, (string?)null), ct);
        else
        {
            var groups = GroupsOf(db, keys);
            var choices = await db.AppConfigs.Where(c => c.Id == 1).Select(c => c.MatchesChoices).FirstOrDefaultAsync(ct);
            await db.Titles.Where(t => groups.Contains(t.GroupId)).ExecuteUpdateAsync(set => set.SetProperty(t => t.ChangedAt, choices), ct);
        }
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
    }

    public async Task SaveLinksAsync(AppDbContext db, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await MarkStaleAsync(db, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static IQueryable<int> GroupsOf(AppDbContext db, IReadOnlyCollection<string> keys)
    {
        var all = keys.ToArray();
        return db.TitleKeys.Where(k => EF.Parameter(all).Contains(k.Key)).Select(k => k.GroupId).Distinct();
    }

    public async Task<int[]> FindGroupsAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        return await GroupsOf(db, keys).ToArrayAsync(ct);
    }

    public async Task<MatchState> GetStateAsync(CancellationToken ct = default)
    {
        using var db = await factory.CreateDbContextAsync(ct);
        var config = await db.AppConfigs.Where(c => c.Id == 1).Select(c => new
        {
            IsStale = c.MatchesStale || c.MatchesComputedAtUtc == null, c.MatchesStateKey, c.MatchesScoresKey, c.MatchesFirstPlay, c.MatchesRevision, c.MatchesChoices
        }).FirstOrDefaultAsync(ct);
        if (config == null) return new(true, null, null, null, 0, 0, []);
        var changed = await db.Titles.Where(t => t.ChangedAt > t.Score!.Choices).Select(t => t.GroupId).Distinct().ToArrayAsync(ct);
        return new(config.IsStale, config.MatchesStateKey, config.MatchesScoresKey, config.MatchesFirstPlay, config.MatchesRevision, config.MatchesChoices, changed);
    }

    public async Task SaveAsync(List<MatchedMediaEntry> entries, MatchState state, CancellationToken ct = default)
    {
        var titles = Records(entries, state.Choices);
        var keys = titles.Zip(entries).SelectMany(x => TitleGroups.KeysOf(x.Second).Select(key => (Key: key.ToLowerInvariant(), x.First.GroupId))).Distinct()
            .Select(k => new TitleKeyRecord { Key = k.Key, GroupId = k.GroupId });

        await WriteLock.WaitAsync(ct);
        try
        {
            using var db = await factory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Their files and scores go with them.
            await db.Titles.ExecuteDeleteAsync(ct);
            await db.TitleKeys.ExecuteDeleteAsync(ct);
            await db.BulkInsertAsync(titles, ct);
            await db.BulkInsertAsync(titles.SelectMany(t => t.Files), ct);
            await db.BulkInsertAsync(titles.Select(t => t.Score!), ct);
            await db.BulkInsertAsync(keys, ct);
            await db.BulkInsertAsync(NextSeasonsOf(entries), ct);

            var now = DateTime.UtcNow;
            if (await db.AppConfigs.Where(c => c.Id == 1).ExecuteUpdateAsync(set => set
                .SetProperty(c => c.MatchesStale, c => c.MatchesRevision != state.Revision)
                .SetProperty(c => c.MatchesComputedAtUtc, now)
                .SetProperty(c => c.MatchesStateKey, state.LinksKey)
                // A choice made meanwhile could not be noted on these titles, so they all get new scores.
                .SetProperty(c => c.MatchesScoresKey, c => c.MatchesChoices == state.Choices ? state.ScoresKey : null)
                .SetProperty(c => c.MatchesFirstPlay, state.FirstPlay), ct) == 0)
            {
                db.AppConfigs.Add(new AppConfig { Id = 1, MatchesStale = false, MatchesComputedAtUtc = now, MatchesStateKey = state.LinksKey, MatchesScoresKey = state.ScoresKey, MatchesFirstPlay = state.FirstPlay });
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

    public async Task SaveScoresAsync(List<MatchedMediaEntry> entries, MatchState state, bool all, CancellationToken ct = default)
    {
        var ids = entries.Select(e => e.Id).ToArray();
        using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.TitleScores.Where(s => all || EF.Parameter(ids).Contains(s.TitleId)).ExecuteDeleteAsync(ct);
        await db.BulkInsertAsync(entries.Select(e => ScoreOf(e, state.Choices)), ct);
        await db.NextSeasons.Where(n => all || EF.Parameter(ids).Contains(n.TitleId)).ExecuteDeleteAsync(ct);
        await db.BulkInsertAsync(NextSeasonsOf(entries), ct);
        if (all) await db.AppConfigs.Where(c => c.Id == 1).ExecuteUpdateAsync(set => set
            .SetProperty(c => c.MatchesScoresKey, c => c.MatchesChoices == state.Choices ? state.ScoresKey : null), ct);
        await tx.CommitAsync(ct);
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
                Hold = t.Score.Hold, DeletionRule = t.Score.DeletionRule, TopDeletionReason = t.Score.TopDeletionReason, RetentionPolicy = t.Score.RetentionPolicy,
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

    public async Task<List<MatchedMediaEntry>> LoadHydratedAsync(int[]? groups = null, CancellationToken ct = default)
    {
        List<TitleRecord> titles;
        List<TitleFileRecord> files;
        MovieNames names;
        using (var db = await factory.CreateDbContextAsync(ct))
        {
            var some = db.Titles.AsNoTracking().Where(t => groups == null || EF.Parameter(groups).Contains(t.GroupId));
            titles = await some.Include(t => t.Score).OrderBy(t => t.SortOrder).ToListAsync(ct);
            files = await db.TitleFiles.AsNoTracking().Where(f => groups == null || some.Select(t => t.Id).Contains(f.TitleId)).OrderBy(f => f.SortOrder).ToListAsync(ct);
            names = await MovieNames.LoadAsync(db, ct);
        }
        if (titles.Count == 0) return [];

        List<LinkedRecord> rows = [.. titles, .. files];
        // Most plays, imports and files of torrents belong to no title. The other tables are read whole when all titles are.
        int[] Ids(params Func<LinkedRecord, IEnumerable<int?>>[] of) => [.. rows.SelectMany(r => of.SelectMany(f => f(r))).OfType<int>().Distinct()];
        int[] TitleIds(Func<TitleRecord, int?> of) => [.. titles.Select(of).OfType<int>().Distinct()];
        int[]? Some(Func<int[]> ids) => groups == null ? null : ids();
        var radarrTask = LoadAsync<RadarrInstance>(null, ct);
        var sonarrTask = LoadAsync<SonarrInstance>(null, ct);
        var plexMoviesTask = LoadAsync<PlexMovieRecord>(Some(() => TitleIds(t => t.PlexMovieId)), ct);
        var plexMovieFilesTask = LoadAsync<PlexMovieFileRecord>(Some(() => TitleIds(t => t.PlexMovieFileId)), ct);
        var plexEpisodesTask = LoadAsync<PlexEpisodeRecord>(Some(() => Ids(r => [r.PlexEpisodeId], r => Listed(r.AdditionalPlexEpisodeIdsJson))), ct);
        var plexEpisodeFilesTask = LoadAsync<PlexEpisodeFileRecord>(Some(() => Ids(r => [r.PlexEpisodeFileId])), ct);
        var radarrMoviesTask = LoadAsync<RadarrMovieRecord>(Some(() => TitleIds(t => t.RadarrMovieId)), ct);
        var radarrHistoryTask = LoadAsync<RadarrHistoryRecord>(TitleIds(t => t.RadarrHistoryId), ct);
        var sonarrEpisodesTask = LoadAsync<SonarrEpisodeRecord>(Some(() => Ids(r => [r.SonarrEpisodeId, r.SonarrEpisode2Id], r => Listed(r.AdditionalSonarrEpisodeIdsJson))), ct);
        // A row can have an episode without its show.
        var sonarrSeriesTask = LoadAsync<SonarrSeriesRecord>(groups == null ? null : [.. Ids(r => [r.SonarrSeriesId]).Union((await sonarrEpisodesTask).Values.Select(e => e.SonarrSeriesRecordId))], ct);
        var sonarrHistoryTask = LoadAsync<SonarrHistoryRecord>(Ids(r => [r.SonarrHistoryId]), ct);
        var torrentsTask = LoadAsync<TorrentRecord>(Some(() => Ids(r => [r.TorrentId], r => Listed(r.LinkedTorrentIdsJson))), ct);
        var torrentFilesTask = LoadAsync<TorrentFileRecord>(Ids(r => [r.TorrentFileId]), ct);
        var tautulliTask = LoadAsync<TautulliHistoryRecord>(Some(() => Ids(r => Listed(r.TautulliHistoryIdsJson))), ct);
        var seerTask = LoadAsync<SeerRequestRecord>(Some(() => TitleIds(t => t.SeerRequestId)), ct);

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
            entry.Id = title.Id;
            entry.Frees = title.Frees;
            entry.ShowFrees = title.ShowFrees;
            entry.IsMissingOnDisk = title.IsMissingOnDisk;
            entry.IsInLibrary = title.IsInLibrary;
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
            SetScore(entry, title.Score);
            entries.Add(entry);
        }
        names.Apply(entries);
        return entries;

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

    private static void SetScore(TitleInfo entry, TitleScoreRecord? score)
    {
        if (score == null) return;
        entry.VerifiedBytes = score.VerifiedBytes;
        entry.IsSuggestedFavorite = score.IsSuggestedFavorite;
        entry.IsDeletionPausedDueToStaleSync = score.IsDeletionPausedDueToStaleSync;
        entry.IsDropped = score.IsDropped;
        entry.ShouldUnmonitor = score.ShouldUnmonitor;
        entry.DeletionLevel = score.DeletionLevel;
        entry.DeletionScore = score.DeletionScore;
        entry.Hold = score.Hold;
        entry.DeletionRule = score.DeletionRule;
        entry.DeletionReasons = DeserializeList<DeletionReason>(score.DeletionReasonsJson);
        entry.RetentionPolicy = score.RetentionPolicy;
        entry.RetentionKeepUntil = score.RetentionKeepUntil;
        entry.ChosenBy = score.ChosenBy;
        entry.RetentionSource = score.RetentionSource;
    }

    private static T? Of<T>(int? id, Dictionary<int, T> all) where T : class => id is { } key ? all.GetValueOrDefault(key) : null;

    /// <param name="ids">Only these rows, or null for all of them.</param>
    private async Task<Dictionary<int, T>> LoadAsync<T>(int[]? ids, CancellationToken ct) where T : class => ids is [] ? [] : await Task.Run(async () =>
    {
        // SQLite reads on the thread that asks, so each table needs its own.
        using var db = await factory.CreateDbContextAsync(ct);
        var id = db.Model.FindEntityType(typeof(T))!.FindPrimaryKey()!.Properties.Single();
        var rows = db.Set<T>().AsNoTracking();
        if (ids != null) rows = rows.Where(x => EF.Parameter(ids).Contains(EF.Property<int>(x, "Id")));
        return (await rows.ToListAsync(ct)).ToDictionary(x => (int)id.GetGetter().GetClrValue(x)!);
    }, ct);

    private static IEnumerable<int?> Listed(string? json) => DeserializeList<int>(json).Select(id => (int?)id);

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

    private static List<TitleRecord> Records(List<MatchedMediaEntry> entries, long choices)
    {
        var groups = TitleGroups.Find(entries);
        var titles = new List<TitleRecord>(entries.Count);
        var files = 0;
        foreach (var entry in entries)
        {
            var title = Linked(new TitleRecord
            {
                Id = entry.Id = titles.Count + 1,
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
                HasFile = entry.HasFile,
                FileCount = entry.GroupedEntries.Count,
                AddedDate = entry.AddedDate,
                EpisodeCountText = entry.EpisodeCountText,
                PlexEpisodes = EpisodeKey.Write(WatchProgress.EpisodesOf(entry.GroupedEntries.Append(entry))),
                FileTorrentIdsJson = SerializeIds(entry.AllTorrents.Select(t => t.Id).Except(entry.LinkedTorrents.Append(entry.Torrent).OfType<TorrentRecord>().Select(t => t.Id))),
                FileSeriesIdsJson = SerializeIds(entry.AllSeries.Select(s => s.Id).Except(entry.Series is { } own ? [own.Id] : [])),
                StableKey = entry.StableKey,
                GroupId = groups[titles.Count],
                Frees = entry.Frees,
                ShowFrees = entry.ShowFrees,
                IsMissingOnDisk = entry.IsMissingOnDisk,
                IsInLibrary = entry.IsInLibrary
            }, entry);
            title.Score = ScoreOf(entry, choices);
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

    private static TitleScoreRecord ScoreOf(MatchedMediaEntry entry, long choices) => new()
    {
        TitleId = entry.Id,
        Choices = choices,
        VerifiedBytes = entry.VerifiedBytes,
        IsSuggestedFavorite = entry.IsSuggestedFavorite,
        IsDeletionPausedDueToStaleSync = entry.IsDeletionPausedDueToStaleSync,
        IsDropped = entry.IsDropped,
        ShouldUnmonitor = entry.ShouldUnmonitor,
        DeletionLevel = entry.DeletionLevel,
        DeletionScore = entry.DeletionScore,
        Hold = entry.Hold,
        DeletionRule = entry.DeletionRule,
        TopDeletionReason = entry.TopDeletionReason,
        DeletionReasonsJson = entry.DeletionReasons.Count > 0 ? JsonSerializer.Serialize(entry.DeletionReasons, JsonOptions) : null,
        RetentionPolicy = entry.RetentionPolicy,
        RetentionKeepUntil = entry.RetentionKeepUntil,
        ChosenBy = entry.ChosenBy,
        RetentionSource = entry.RetentionSource
    };

    private static List<NextSeasonRecord> NextSeasonsOf(List<MatchedMediaEntry> entries)
    {
        var now = DateTime.UtcNow;
        return [.. MonitoringItem.ToStop(entries, now).Select(i => Of(i, true)), .. MonitoringItem.ToStart(entries, now).Select(i => Of(i, false))];

        static NextSeasonRecord Of(MonitoringItem item, bool stop) => new()
        {
            TitleId = item.TitleId, Stop = stop, SonarrSeriesId = IdOf(item.Series?.Id), RequestedBy = item.RequestedBy, SeasonSize = item.SeasonSize,
            Season = item.Interest?.Season, Completed = item.Interest?.Completed ?? 0, Total = item.Interest?.Total ?? 0, User = item.Interest?.User, LastWatched = item.Interest?.LastWatched
        };
    }

    // Rows that are not stored have no id.
    private static int? IdOf(int? id) => id > 0 ? id : null;

    private static string? SerializeIds(IEnumerable<int> ids)
    {
        var list = ids.Where(id => id > 0).ToList();
        return list.Count > 0 ? JsonSerializer.Serialize(list, JsonOptions) : null;
    }
}
