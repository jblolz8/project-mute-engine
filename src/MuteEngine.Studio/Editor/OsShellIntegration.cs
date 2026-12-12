using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MuteEngine.Studio.Editor;

public static class OsShellIntegration
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct SHFILEOPSTRUCTW_64
    {
        public nint hwnd;
        public uint wFunc;
        public nint pFrom;
        public nint pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public nint hNameMappings;
        public nint lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct SHFILEOPSTRUCTW_32
    {
        public nint hwnd;
        public uint wFunc;
        public nint pFrom;
        public nint pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public nint hNameMappings;
        public nint lpszProgressTitle;
    }

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHFileOperation64(ref SHFILEOPSTRUCTW_64 lpFileOp);

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHFileOperation32(ref SHFILEOPSTRUCTW_32 lpFileOp);

    public static string NormalizePathForShell(string fullPath)
    {
        string resolved = Path.GetFullPath(fullPath);
        return Path.TrimEndingDirectorySeparator(resolved);
    }

    public static bool MoveToRecycleBin(string fullPath, bool isDirectory)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return false;

        string normalized = NormalizePathForShell(fullPath);
        if (!File.Exists(normalized) && !Directory.Exists(normalized))
            return false;

        if (OperatingSystem.IsWindows())
        {
            return TryMoveToWindowsRecycleBin(normalized);
        }

        if (OperatingSystem.IsMacOS())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string trashDir = Path.Combine(home, ".Trash");
            if (TryMoveIntoTrashFolder(normalized, isDirectory, trashDir))
                return true;
        }
        else if (OperatingSystem.IsLinux())
        {
            if (TryRunProcessQuietly("gio", $"trash \"{normalized}\""))
                return !File.Exists(normalized) && !Directory.Exists(normalized);

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string xdgTrash = Path.Combine(home, ".local", "share", "Trash", "files");
            if (TryMoveIntoTrashFolder(normalized, isDirectory, xdgTrash))
                return true;
        }

        // Never silently degrade to permanent deletion when OS Recycle Bin / Trash is unavailable.
        return false;
    }

    private static bool TryMoveToWindowsRecycleBin(string normalizedFullPath)
    {
        // SHFileOperationW requires a double-null-terminated UTF-16 string and an absolute path without trailing slash.
        string doubleNullPath = normalizedFullPath + "\0\0";
        nint pFrom = Marshal.StringToHGlobalUni(doubleNullPath);
        try
        {
            ushort flags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT;
            int result;
            int aborted;

            if (nint.Size == 8)
            {
                var op = new SHFILEOPSTRUCTW_64
                {
                    hwnd = 0,
                    wFunc = FO_DELETE,
                    pFrom = pFrom,
                    pTo = 0,
                    fFlags = flags
                };
                result = SHFileOperation64(ref op);
                aborted = op.fAnyOperationsAborted;
            }
            else
            {
                var op = new SHFILEOPSTRUCTW_32
                {
                    hwnd = 0,
                    wFunc = FO_DELETE,
                    pFrom = pFrom,
                    pTo = 0,
                    fFlags = flags
                };
                result = SHFileOperation32(ref op);
                aborted = op.fAnyOperationsAborted;
            }

            return result == 0 &&
                   aborted == 0 &&
                   !File.Exists(normalizedFullPath) &&
                   !Directory.Exists(normalizedFullPath);
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(pFrom);
        }
    }

    private static bool TryMoveIntoTrashFolder(string sourcePath, bool isDirectory, string trashFolder)
    {
        try
        {
            Directory.CreateDirectory(trashFolder);
            string fileName = Path.GetFileName(sourcePath);
            string destPath = Path.Combine(trashFolder, fileName);
            if (File.Exists(destPath) || Directory.Exists(destPath))
            {
                string ext = isDirectory ? string.Empty : Path.GetExtension(fileName);
                string stem = isDirectory ? fileName : Path.GetFileNameWithoutExtension(fileName);
                destPath = Path.Combine(trashFolder, $"{stem}_{DateTime.UtcNow:yyyyMMddHHmmssfff}{ext}");
            }

            if (isDirectory)
                Directory.Move(sourcePath, destPath);
            else
                File.Move(sourcePath, destPath);

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool RevealInFileExplorer(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return false;

        try
        {
            string normalized = NormalizePathForShell(fullPath);
            bool targetExists = File.Exists(normalized) || Directory.Exists(normalized);

            if (OperatingSystem.IsWindows())
            {
                if (targetExists)
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,\"{normalized}\"",
                        UseShellExecute = false
                    };
                    Process.Start(psi);
                    return true;
                }

                string? fallbackDir = Path.GetDirectoryName(normalized);
                if (!string.IsNullOrEmpty(fallbackDir) && Directory.Exists(fallbackDir))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{fallbackDir}\"",
                        UseShellExecute = false
                    });
                    return true;
                }

                return false;
            }

            if (OperatingSystem.IsMacOS())
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "open",
                    Arguments = targetExists ? $"-R \"{normalized}\"" : $"\"{Path.GetDirectoryName(normalized) ?? normalized}\"",
                    UseShellExecute = false
                });
                return true;
            }

            if (OperatingSystem.IsLinux())
            {
                string folderToOpen = Directory.Exists(normalized)
                    ? normalized
                    : (Path.GetDirectoryName(normalized) ?? normalized);
                Process.Start(new ProcessStartInfo
                {
                    FileName = "xdg-open",
                    Arguments = $"\"{folderToOpen}\"",
                    UseShellExecute = false
                });
                return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private static bool TryRunProcessQuietly(string fileName, string arguments)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            });
            if (proc == null)
                return false;
            proc.WaitForExit(3000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
