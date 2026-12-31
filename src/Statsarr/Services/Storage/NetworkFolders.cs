using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Statsarr.Services;

/// <summary>
/// Reads the files of a network share from Windows. The listing of a folder already has the size, space and identity
/// of its files, so none of them is opened: that takes a few network trips for each file.
/// </summary>
public static class NetworkFolders
{
    private const int FileIdBothDirectoryInfo = 10, NoMoreFiles = 18, FileNotFound = 2, PathNotFound = 3;

    public static bool IsNetwork(string path) => OperatingSystem.IsWindows() && Path.IsPathFullyQualified(path)
        && (path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal)
            || Path.GetPathRoot(path) is [_, ':', ..] root && new DriveInfo(root).DriveType == DriveType.Network);

    /// <summary>Every file under <paramref name="root"/>, or null when the share does not give identities.</summary>
    public static List<(string Path, FileAllocation Allocation)>? Read(string root, Action<int, string>? progress, CancellationToken ct, int workers = 32)
    {
        var files = new ConcurrentBag<(string, FileAllocation)>();
        // The whole share is one volume.
        uint volume = VolumeOf(root);
        using var folders = new BlockingCollection<string>(new ConcurrentStack<string>());
        folders.Add(root, CancellationToken.None);
        int count = 0, waiting = 1;
        bool supported = true;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ExceptionDispatchInfo? failure = null;

        void Work()
        {
            try
            {
                foreach (var folder in folders.GetConsumingEnumerable(stop.Token))
                {
                    foreach (var entry in List(folder, isRoot: folder == root))
                    {
                        var path = Path.Combine(folder, entry.Name);
                        // Links to other folders would list the same files twice.
                        if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                        if (entry.Attributes.HasFlag(FileAttributes.Directory))
                        {
                            Interlocked.Increment(ref waiting);
                            folders.Add(path, CancellationToken.None);
                            continue;
                        }
                        if (entry.Id == 0)
                        {
                            supported = false;
                            stop.Cancel();
                            return;
                        }
                        // A share reports one link for every file, so the caller counts the paths of each identity.
                        files.Add((path, new FileAllocation($"{volume}:{entry.Id >> 32}:{(uint)entry.Id}", entry.Size, entry.Allocated, 1)));
                        Interlocked.Increment(ref count);
                    }
                    progress?.Invoke(count, folder);
                    if (Interlocked.Decrement(ref waiting) == 0) folders.CompleteAdding();
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(ex), null);
                stop.Cancel();
            }
        }

        // They mostly wait for the server, so there are more than this computer has cores, outside the shared pool.
        var threads = Enumerable.Range(0, workers).Select(_ => new Thread(Work) { IsBackground = true }).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        failure?.Throw();
        ct.ThrowIfCancellationRequested();
        return supported ? [.. files] : null;
    }

    private static uint VolumeOf(string folder)
    {
        using var handle = Open(folder);
        return !handle.IsInvalid && GetFileInformationByHandle(handle, out var info) ? info.Volume : throw Failed(folder);
    }

    // The long form also accepts paths over 260 characters.
    private static SafeFileHandle Open(string folder) =>
        CreateFile(folder.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + folder[2..] : @"\\?\" + folder,
            1 /* list */, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, 0x02000000 /* a folder */, 0);

    private static IOException Failed(string folder) => new($"{folder}: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");

    private readonly record struct Entry(string Name, FileAttributes Attributes, ulong Id, long Size, long Allocated);

    private static List<Entry> List(string folder, bool isRoot)
    {
        var entries = new List<Entry>();
        using var handle = Open(folder);
        if (handle.IsInvalid)
        {
            // Removed since its parent was listed.
            if (!isRoot && Marshal.GetLastPInvokeError() is FileNotFound or PathNotFound) return entries;
            throw Failed(folder);
        }

        var buffer = new byte[64 * 1024];
        while (GetFileInformationByHandleEx(handle, FileIdBothDirectoryInfo, buffer, buffer.Length))
        {
            for (int at = 0; ;)
            {
                var item = buffer.AsSpan(at);
                var text = Encoding.Unicode.GetString(item.Slice(104, MemoryMarshal.Read<int>(item[60..])));
                if (text is not ("." or ".."))
                    entries.Add(new(text, (FileAttributes)MemoryMarshal.Read<uint>(item[56..]), MemoryMarshal.Read<ulong>(item[96..]),
                        MemoryMarshal.Read<long>(item[40..]), MemoryMarshal.Read<long>(item[48..])));
                int step = MemoryMarshal.Read<int>(item);
                if (step == 0) break;
                at += step;
            }
        }
        // An unfinished list would look like removed files.
        if (Marshal.GetLastPInvokeError() != NoMoreFiles) throw Failed(folder);
        return entries;
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct FolderInfo
    {
        [FieldOffset(28)] public uint Volume;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, nint security, FileMode mode, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FolderInfo info);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, byte[] buffer, int size);
}
