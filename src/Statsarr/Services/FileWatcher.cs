using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Statsarr.Data;

namespace Statsarr.Services;

/// <summary>
/// Follows the changes in the root folder, so only a changed file is read and the other disks can sleep.
/// After a restart it compares the names of the files, which reads no more than following them does.
/// </summary>
public sealed class FileWatcher(IServiceScopeFactory scopes, ILogger<FileWatcher> logger) : BackgroundService
{
    /// <summary>After this long without Statsarr, everything is scanned again.</summary>
    public static readonly TimeSpan MaxGap = TimeSpan.FromHours(6);
    private static readonly TimeSpan Retry = TimeSpan.FromHours(1), Heartbeat = TimeSpan.FromMinutes(5);

    /// <summary>How long a path has to be left alone, and how long a file has to keep its size, before it is read.</summary>
    public TimeSpan Quiet { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan Settled { get; init; } = TimeSpan.FromMinutes(1);

    private sealed record Change(DateTime LookAt, FileAllocation? Seen = null);

    private readonly ConcurrentDictionary<string, Change> _changes = new();
    private FileSystemWatcher? _watcher;
    private string? _root;
    private DateTime _failedAt, _retryAt, _savedAt;
    private volatile bool _isCurrent, _compare;
    private volatile Exception? _error;

    /// <summary>The stored files are those on the disk, but for changes of the last minutes. No scan is needed then.</summary>
    public bool IsCurrent => _isCurrent;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            do
            {
                try
                {
                    // Starting to follow thousands of folders blocks.
                    await Task.Run(() => LookAsync(DateTime.UtcNow, stoppingToken), stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Could not follow the changes of the files");
                    Stop();
                    _retryAt = DateTime.UtcNow + Retry;
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
        finally
        {
            // What is still waiting is not stored, so the next start finds it.
            if (_isCurrent) await SaveDateAsync(DateTime.UtcNow, CancellationToken.None);
            Stop();
        }
    }

    /// <summary>One look at what changed. The service does this every few seconds.</summary>
    public async Task LookAsync(DateTime now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var config = await scope.ServiceProvider.GetRequiredService<IAppConfigService>().GetConfigAsync(ct);
        var scanner = scope.ServiceProvider.GetRequiredService<IFileScannerService>();

        if (_error is { } error)
        {
            logger.LogWarning("Stopped following the changes of the files: {Reason}. Sync all scans them until it works again", error.Message);
            Stop();
            _retryAt = now + Retry;
        }
        // A share only tells Windows about some of its changes.
        if (string.IsNullOrWhiteSpace(config.RootScanFolder) || NetworkFolders.IsNetwork(config.RootScanFolder))
        {
            Stop();
            return;
        }
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(config.RootScanFolder));
        if (_root != root)
        {
            if (_root == null && now < _retryAt) return;
            Stop();
            Start(root, now);
            if (_error != null) return;
        }
        if (config.FileScannerLastSync is not { } scannedAt)
        {
            // Nothing to compare with before the first scan.
            _changes.Clear();
            (_isCurrent, _compare) = (false, true);
            return;
        }
        // A scan worked, so there is no need to wait. It can have missed what changed while it ran, so the names are still compared.
        if (_compare && !_isCurrent && scannedAt > _failedAt) _retryAt = now;
        if (_compare && now >= _retryAt)
        {
            _compare = false;
            try
            {
                if (!_isCurrent && config.FilesWatchedAt is { } last && last > scannedAt && now - last > MaxGap)
                {
                    logger.LogInformation("Statsarr was off since {Date:u}, so the files are scanned again", last);
                    await scanner.ScanFromConfigAsync(cancellationToken: ct);
                }
                else
                {
                    if (await scanner.FindChangesAsync(ct) is { } changed)
                    {
                        foreach (var path in changed) _changes.TryAdd(path, new(now));
                        logger.LogInformation("Following the changes of the files. {Count} changed before", changed.Count);
                    }
                    else
                    {
                        logger.LogInformation("The root folder is another one now, so the files are scanned again");
                        await scanner.ScanFromConfigAsync(cancellationToken: ct);
                    }
                }
                _isCurrent = true;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Could not compare the files with the last scan: {Reason}", ex.Message);
                (_isCurrent, _compare, _failedAt, _retryAt) = (false, true, now, now + Retry);
            }
        }
        if (!_isCurrent) return;

        await ReadChangesAsync(scanner, now, ct);
        if (now - _savedAt >= Heartbeat) await SaveDateAsync(now, ct);
    }

    private async Task ReadChangesAsync(IFileScannerService scanner, DateTime now, CancellationToken ct)
    {
        var ready = new List<string>();
        foreach (var change in _changes.Where(c => c.Value.LookAt <= now).ToList())
        {
            ct.ThrowIfCancellationRequested();
            var path = change.Key;
            switch (GoneFiles.OnDisk(path))
            {
                case null:
                    _changes.TryUpdate(path, new(now + Settled), change.Value);
                    break;
                case true when Directory.Exists(path):
                    if (!_changes.TryRemove(change)) break;
                    // Files that came with a folder, or before it was followed, are not told apart.
                    foreach (var file in FileScannerService.ListFiles(path)) _changes.TryAdd(file, new(now));
                    break;
                case true when AllocationVerifier.Inspect(path) is { } seen && seen != change.Value.Seen:
                    // A download still grows. It is on a disk that is awake.
                    _changes.TryUpdate(path, new(now + Settled, seen), change.Value);
                    break;
                default:
                    if (_changes.TryRemove(change)) ready.Add(path);
                    break;
            }
        }
        // A file that moved, such as to a recycle bin, only leaves its old place when the new one is read. Until then its space would look free.
        foreach (var path in ready.Where(p => GoneFiles.OnDisk(p) == false).ToList())
        {
            var name = Path.GetFileName(path);
            if (!_changes.Keys.Any(p => p.Split('/', '\\').Contains(name) && GoneFiles.OnDisk(p) == true)) continue;
            ready.Remove(path);
            _changes.TryAdd(path, new(now));
        }
        if (ready.Count == 0) return;
        try
        {
            await scanner.UpdateFilesAsync(ready, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Could not read the changed files: {Reason}", ex.Message);
            (_isCurrent, _compare, _failedAt, _retryAt) = (false, true, now, now + Retry);
        }
    }

    private void Start(string root, DateTime now)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"The folder {root} can't be reached.");
        (_root, _compare) = (root, true);
        // Not the sizes: a download would tell about every part it writes.
        var watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName, InternalBufferSize = 64 * 1024 };
        watcher.Created += (_, e) => Changed(e.FullPath);
        watcher.Deleted += (_, e) => Changed(e.FullPath);
        watcher.Renamed += (_, e) => { Changed(e.OldFullPath); Changed(e.FullPath); };
        watcher.Error += (_, e) =>
        {
            // Too many at once, so some were not told. The names say which.
            if (e.GetException() is InternalBufferOverflowException) _compare = true;
            else _error = e.GetException();
        };
        _watcher = watcher;
        watcher.EnableRaisingEvents = true;
    }

    private void Changed(string path) => _changes[path] = new(DateTime.UtcNow + Quiet);

    private void Stop()
    {
        _watcher?.Dispose();
        (_watcher, _root, _error) = (null, null, null);
        (_isCurrent, _compare) = (false, false);
        _changes.Clear();
    }

    private async Task SaveDateAsync(DateTime now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().AppConfigs
            .Where(c => c.Id == 1 && c.FileScannerLastSync != null).ExecuteUpdateAsync(set => set.SetProperty(c => c.FilesWatchedAt, now), ct);
        _savedAt = now;
    }

    public override void Dispose()
    {
        _watcher?.Dispose();
        base.Dispose();
    }
}
