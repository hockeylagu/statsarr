using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.EntityFrameworkCore;
using Statsarr.Data;

namespace Statsarr.Services;

/// <summary>What Statsarr needs from the system to change a file. Only <see cref="HardlinkMaker"/> and <see cref="UnknownFiles"/> change any.</summary>
public static class DiskChanges
{
    private const int ReadOnlyFileSystem = 30, Write = 2;
    private static readonly ConcurrentDictionary<string, bool> Folders = new();

    /// <summary>The folder is mounted read-only, as the Docker template does. Missing rights on one folder only show when it is changed.</summary>
    public static bool IsReadOnly(string folder) =>
        OperatingSystem.IsLinux() && access(folder, Write) != 0 && Marshal.GetLastPInvokeError() == ReadOnlyFileSystem;

    /// <summary>Looks once per start, so that opening a page does not reach the disk. Docker restarts Statsarr when this changes.</summary>
    public static async Task<bool> IsReadOnlyAsync(IDbContextFactory<AppDbContext> factory)
    {
        using var db = await factory.CreateDbContextAsync();
        var root = await db.AppConfigs.Where(c => c.Id == 1).Select(c => c.RootScanFolder).FirstOrDefaultAsync();
        return !string.IsNullOrWhiteSpace(root) && Folders.GetOrAdd(root, IsReadOnly);
    }

    /// <summary>Gives a file another name. Never replaces one.</summary>
    public static void Link(string existing, string name)
    {
        if (OperatingSystem.IsWindows() ? CreateHardLink(name, existing, 0) : link(existing, name) == 0) return;
        throw new IOException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
    }

    [DllImport("libc", SetLastError = true)] private static extern int access(string path, int mode);
    [DllImport("libc", SetLastError = true)] private static extern int link(string existing, string name);
    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string name, string existing, nint security);
}
