using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Statsarr.Data;
using System.Linq;

namespace Statsarr.Services;

public class FileScannerService : IFileScannerService
{
    private readonly ILogger<FileScannerService> _logger;
    private readonly IServiceScopeFactory _scopeFactory;

    public FileScannerService(ILogger<FileScannerService> logger, IServiceScopeFactory scopeFactory)
    {
        _logger = logger;
        _scopeFactory = scopeFactory;
    }

    public int GetHardlinkCount(string filePath)
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return GetHardlinkCountWindows(filePath);
            }
            else
            {
                return GetHardlinkCountLinux(filePath);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to get hardlink count for file {FilePath}", filePath);
            return 1;
        }
    }

    public async Task ScanDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(directoryPath))
        {
            _logger.LogWarning("Directory {DirectoryPath} does not exist.", directoryPath);
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var files = Directory.EnumerateFiles(directoryPath, "*.*", SearchOption.AllDirectories);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fileInfo = new FileInfo(file);
            var linkCount = GetHardlinkCount(file);

            var existing = dbContext.ScanResults.FirstOrDefault(x => x.FilePath == file);
            if (existing != null)
            {
                existing.Size = fileInfo.Length;
                existing.HardlinkCount = linkCount;
                existing.LastScanned = DateTime.UtcNow;
            }
            else
            {
                dbContext.ScanResults.Add(new ScanResult
                {
                    FilePath = file,
                    Size = fileInfo.Length,
                    HardlinkCount = linkCount,
                    LastScanned = DateTime.UtcNow
                });
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    // --- Windows P/Invoke ---
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        [MarshalAs(UnmanagedType.U4)] uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.U4)] uint dwShareMode,
        IntPtr lpSecurityAttributes,
        [MarshalAs(UnmanagedType.U4)] uint dwCreationDisposition,
        [MarshalAs(UnmanagedType.U4)] uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle hFile,
        out BY_HANDLE_FILE_INFORMATION lpFileInformation);

    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public FILETIME CreationTime;
        public FILETIME LastAccessTime;
        public FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint DateTimeLow;
        public uint DateTimeHigh;
    }

    private const uint VIEW_ACCESS = 0; // Don't need any access rights to get info
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

    private int GetHardlinkCountWindows(string filePath)
    {
        using SafeFileHandle handle = CreateFile(
            filePath,
            VIEW_ACCESS,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            return 1;
        }

        if (GetFileInformationByHandle(handle, out BY_HANDLE_FILE_INFORMATION fileInfo))
        {
            return (int)fileInfo.NumberOfLinks;
        }

        return 1;
    }

    // --- Linux P/Invoke ---
    [DllImport("libc", EntryPoint = "stat", SetLastError = true)]
    private static extern int sys_stat(string pathname, out LinuxStat statbuf);

    [DllImport("libc", EntryPoint = "__xstat", SetLastError = true)]
    private static extern int sys_xstat(int ver, string pathname, out LinuxStat statbuf);

    [StructLayout(LayoutKind.Sequential)]
    private struct LinuxStat
    {
        public ulong st_dev;
        public ulong st_ino;
        public ulong st_nlink;
        public uint st_mode;
        public uint st_uid;
        public uint st_gid;
        public int __pad0;
        public ulong st_rdev;
        public long st_size;
        public long st_blksize;
        public long st_blocks;
        public long st_atime;
        public long st_atime_nsec;
        public long st_mtime;
        public long st_mtime_nsec;
        public long st_ctime;
        public long st_ctime_nsec;
        public long __unused4;
        public long __unused5;
        public long __unused6;
    }

    private int GetHardlinkCountLinux(string filePath)
    {
        try 
        {
            if (sys_stat(filePath, out LinuxStat buf) == 0)
            {
                return (int)buf.st_nlink;
            }
        }
        catch (EntryPointNotFoundException)
        {
            try 
            {
                // version 1 is usually _STAT_VER 
                if (sys_xstat(1, filePath, out LinuxStat buf) == 0)
                {
                    return (int)buf.st_nlink;
                }
            }
            catch (EntryPointNotFoundException) 
            {
                // Ignore, will fallback
            }
        }
        catch 
        {
            // Ignore
        }

        // Fallback to executing terminal command `stat -c %h` if P/Invoke struct mapping fails or symbol missing
        try
        {
            using var process = new System.Diagnostics.Process();
            process.StartInfo.FileName = "stat";
            process.StartInfo.Arguments = $"-c %h \"{filePath}\"";
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.RedirectStandardOutput = true;
            process.StartInfo.CreateNoWindow = true;
            process.Start();

            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();

            if (process.ExitCode == 0 && int.TryParse(output.Trim(), out int count))
            {
                return count;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to execute stat for linux hardlink count fallback on file {FilePath}", filePath);
        }

        return 1;
    }
}
