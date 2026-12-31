using Statsarr.Models;

namespace Statsarr.Services;

/// <summary>Replaces a copy by a hardlink to the same content, when someone asks for it. The path stays, and the space of the copy is freed.</summary>
public class HardlinkMaker(IFileScannerService scanner, SyncMonitor monitor, ILogger<HardlinkMaker> logger)
{
    private const int BufferSize = 4 * 1024 * 1024;
    private static readonly SemaphoreSlim Lock = new(1, 1);

    /// <param name="onStep">Told what is compared, and how much of all the data is behind it.</param>
    /// <returns>How many paths are hardlinks now, and why the others are not.</returns>
    public async Task<(int Made, List<string> Problems)> ReplaceAsync(IReadOnlyCollection<MissingHardlink> items, Action<FileStep>? onStep = null)
    {
        var made = 0;
        var problems = new List<string>();
        await monitor.RunAsync("Hardlinks", null, async run =>
        {
            // The sizes say how long each one takes.
            var sizes = items.ToDictionary(i => i, i => SizeOf(i.Original));
            var (done, total, number, count) = (0L, items.Sum(i => sizes[i] * i.Copies.Count), 0, items.Sum(i => i.Copies.Count));
            void Report(string text, string? detail, long at)
            {
                var step = new FileStep(text, at, total);
                run.Report(new SyncProgress { Operation = "Comparing copies...", Current = (int)step.Percent, Total = 100, Detail = detail ?? "" });
                onStep?.Invoke(step);
            }

            await Lock.WaitAsync();
            try
            {
                foreach (var item in items)
                    foreach (var copy in item.Copies)
                    {
                        var (name, size, before) = (Path.GetFileName(copy), sizes[item], done);
                        var text = $"Comparing {name}{FileStep.Of(++number, count)}";
                        Report(text, name, before);
                        try
                        {
                            Replace(item.Original, copy, part => Report(text, name, before + size / 100 * part));
                            made++;
                            logger.LogInformation("Replaced {Copy} by a hardlink to {Original}", copy, item.Original);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            logger.LogWarning(ex, "Could not replace {Copy} by a hardlink to {Original}", copy, item.Original);
                            problems.Add($"{Path.GetFileName(copy)}: {ex.Message}");
                        }
                        done += size;
                    }
                Report("Updating the list", null, total);
                await scanner.UpdateFilesAsync([.. items.SelectMany(i => i.Copies.Append(i.Original))]);
            }
            finally { Lock.Release(); }
            return null;
        });
        return (made, problems);
    }

    private static long SizeOf(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>The copy only goes after the hardlink is in its place. When a step fails, the copy is put back.</summary>
    public static void Replace(string original, string copy, Action<int>? progress = null)
    {
        if (AllocationVerifier.Inspect(original) is not { } kept || AllocationVerifier.Inspect(copy) is not { } old) throw new IOException("One of the files can't be read.");
        if (kept.Identity == old.Identity) return;
        var before = (File.GetLastWriteTimeUtc(original), File.GetLastWriteTimeUtc(copy));
        if (kept.Size != old.Size || !HasSameContent(original, copy, kept.Size, progress)) throw new IOException("The files are not the same, so nothing was changed.");

        var name = $"{copy}.statsarr-{Guid.NewGuid():N}";
        var (added, aside) = ($"{name}.new", $"{name}.old");
        DiskChanges.Link(original, added);
        try
        {
            // Comparing takes minutes, and a download can write to one of them meanwhile.
            if (AllocationVerifier.Inspect(added)?.Identity != kept.Identity || AllocationVerifier.Inspect(copy) != old
                || before != (File.GetLastWriteTimeUtc(original), File.GetLastWriteTimeUtc(copy)))
                throw new IOException("One of the files changed meanwhile, so nothing was changed.");
            File.Move(copy, aside);
            try
            {
                File.Move(added, copy);
                if (AllocationVerifier.Inspect(copy)?.Identity != kept.Identity) throw new IOException("The hardlink did not work, so the copy was put back.");
            }
            catch
            {
                File.Move(aside, copy, overwrite: true);
                throw;
            }
        }
        catch
        {
            // Another name of the original, so nothing is lost with it.
            File.Delete(added);
            throw;
        }
        File.Delete(aside);
    }

    private static bool HasSameContent(string one, string other, long size, Action<int>? progress)
    {
        using var a = new FileStream(one, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, FileOptions.SequentialScan);
        using var b = new FileStream(other, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, FileOptions.SequentialScan);
        var (first, second) = (new byte[BufferSize], new byte[BufferSize]);
        long done = 0;
        for (var last = -1; ;)
        {
            var read = a.ReadAtLeast(first, BufferSize, throwOnEndOfStream: false);
            if (read != b.ReadAtLeast(second, BufferSize, throwOnEndOfStream: false) || !first.AsSpan(0, read).SequenceEqual(second.AsSpan(0, read))) return false;
            done += read;
            if (read < BufferSize) return done == size;
            var part = (int)(done * 100 / size);
            if (part != last) progress?.Invoke(last = part);
        }
    }
}
