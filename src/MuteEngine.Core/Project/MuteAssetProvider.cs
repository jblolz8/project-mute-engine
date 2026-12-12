using System.Text;
using MuteEngine.Core.Packaging;

namespace MuteEngine.Core.Project;

/// <summary>
/// Unified virtual file system (VFS) abstraction for reading Mute Engine project scripts,
/// metadata, images, and audio from either a local disk project folder (<see cref="DiskMuteAssetProvider"/>)
/// or an obfuscated random-access <c>.mpak</c> archive (<see cref="MpakMuteAssetProvider"/>).
/// </summary>
public interface IMuteAssetProvider : IDisposable
{
    /// <summary>
    /// Identity root string (normalized full directory path for disk providers, or archive full path for <c>.mpak</c>).
    /// </summary>
    string RootId { get; }

    /// <summary>
    /// True when backed by an immutable packaged archive (<c>.mpak</c>) that does not reside as loose files on disk.
    /// </summary>
    bool IsReadOnlyArchive { get; }

    bool FileExists(string relativePath);

    bool TryGetFileInfo(string relativePath, out long length, out DateTime lastWriteUtc);

    IReadOnlyList<string> EnumerateFiles();

    byte[] ReadAllBytes(string relativePath);

    string ReadAllText(string relativePath);

    Stream OpenRead(string relativePath);

    /// <summary>
    /// Converts a project-relative path into a canonical lookup string stored in
    /// <see cref="MuteAssetEntry.FullPath"/> and <see cref="MuteProject.ResolvedAssetPaths"/>.
    /// </summary>
    string ResolveAssetPath(string relativePath);

    /// <summary>
    /// Maps a canonical lookup path (disk path, <c>mpak://</c> virtual path, or relative path)
    /// back to a normalized project-relative path owned by this provider.
    /// </summary>
    bool TryNormalizeToRelativePath(string? pathOrVirtualPath, out string relativePath);
}

/// <summary>
/// Live local-filesystem <see cref="IMuteAssetProvider"/> backing Mute Studio editing and hot-reload workflows.
/// Rejects path traversal outside <see cref="RootDirectory"/>.
/// </summary>
public sealed class DiskMuteAssetProvider : IMuteAssetProvider
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private readonly string _rootPrefix;

    public string RootDirectory { get; }
    public string RootId => RootDirectory;
    public bool IsReadOnlyArchive => false;

    public DiskMuteAssetProvider(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
            throw new ArgumentException("Project root directory cannot be empty.", nameof(rootDirectory));

        RootDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        _rootPrefix = RootDirectory + Path.DirectorySeparatorChar;
    }

    public bool FileExists(string relativePath) =>
        TryResolveSafeDiskPath(relativePath, out string fullPath) && File.Exists(fullPath);

    public bool TryGetFileInfo(string relativePath, out long length, out DateTime lastWriteUtc)
    {
        length = 0;
        lastWriteUtc = DateTime.MinValue;
        if (!TryResolveSafeDiskPath(relativePath, out string fullPath))
            return false;

        try
        {
            var fi = new FileInfo(fullPath);
            if (!fi.Exists)
                return false;
            length = fi.Length;
            lastWriteUtc = fi.LastWriteTimeUtc;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public IReadOnlyList<string> EnumerateFiles()
    {
        var files = new List<string>();
        if (!Directory.Exists(RootDirectory))
            return files;

        CollectFilesRecursive(RootDirectory, files);
        return files;
    }

    public byte[] ReadAllBytes(string relativePath)
    {
        string fullPath = ResolveAssetPath(relativePath);
        return File.ReadAllBytes(fullPath);
    }

    public string ReadAllText(string relativePath)
    {
        string fullPath = ResolveAssetPath(relativePath);
        return File.ReadAllText(fullPath, Encoding.UTF8);
    }

    public Stream OpenRead(string relativePath)
    {
        string fullPath = ResolveAssetPath(relativePath);
        return new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    }

    public string ResolveAssetPath(string relativePath)
    {
        if (!TryResolveSafeDiskPath(relativePath, out string fullPath))
            throw new InvalidOperationException($"Path '{relativePath}' resolves outside project root '{RootDirectory}'.");
        return fullPath;
    }

    public bool TryNormalizeToRelativePath(string? pathOrVirtualPath, out string relativePath)
    {
        relativePath = string.Empty;
        if (string.IsNullOrWhiteSpace(pathOrVirtualPath))
            return false;

        string trimmed = pathOrVirtualPath.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal))
            return false;

        try
        {
            string full;
            if (Path.IsPathRooted(trimmed))
            {
                full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
                if (!full.StartsWith(_rootPrefix, PathComparison))
                    return false;
            }
            else
            {
                if (!TryResolveSafeDiskPath(trimmed, out full))
                    return false;
            }

            string rel = Path.GetRelativePath(RootDirectory, full).Replace('\\', '/').Trim('/');
            if (string.IsNullOrEmpty(rel) || rel == ".")
                return false;

            relativePath = rel;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        // Local filesystem provider holds no unmanaged handles.
    }

    private bool TryResolveSafeDiskPath(string? relativePath, out string fullPath)
    {
        fullPath = string.Empty;
        string norm = MuteProjectFileOperations.NormalizeRelativePath(relativePath);
        if (string.IsNullOrEmpty(norm))
            return false;

        try
        {
            string candidate = Path.GetFullPath(Path.Combine(RootDirectory, norm.Replace('/', Path.DirectorySeparatorChar)));
            if (!candidate.StartsWith(_rootPrefix, PathComparison))
                return false;

            fullPath = Path.TrimEndingDirectorySeparator(candidate);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void CollectFilesRecursive(string currentDir, List<string> results)
    {
        foreach (string subDir in Directory.GetDirectories(currentDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(subDir);
            if (MuteProject.IsExcludedDirectoryName(name))
            {
                continue;
            }

            CollectFilesRecursive(subDir, results);
        }

        foreach (string file in Directory.GetFiles(currentDir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            string rel = Path.GetRelativePath(RootDirectory, file).Replace('\\', '/');
            results.Add(rel);
        }
    }
}

/// <summary>
/// Read-only <see cref="IMuteAssetProvider"/> backed by a lazy random-access <see cref="MuteArchiveReader"/>.
/// Serves scripts, metadata, images, and audio directly from <c>.mpak</c> without extracting files to disk.
/// </summary>
public sealed class MpakMuteAssetProvider : IMuteAssetProvider
{
    public const string VirtualPathPrefix = "mpak://";

    private readonly MuteArchiveReader _reader;
    private readonly bool _ownsReader;
    private readonly DateTime _archiveTimestampUtc;
    private readonly string[] _sortedFiles;

    public MuteArchiveReader Reader => _reader;
    public string RootId => _reader.ArchivePath;
    public bool IsReadOnlyArchive => true;

    public MpakMuteAssetProvider(MuteArchiveReader reader, bool ownsReader = true)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _ownsReader = ownsReader;
        _archiveTimestampUtc = ResolveArchiveTimestampUtc(reader.ArchivePath);
        _sortedFiles = _reader.Entries
            .Select(e => MuteArchiveReader.NormalizeEntryPath(e.RelativePath))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static MpakMuteAssetProvider Open(string mpakPath, string passphrase)
    {
        var reader = MuteArchiveReader.Open(mpakPath, passphrase);
        return new MpakMuteAssetProvider(reader, ownsReader: true);
    }

    public bool FileExists(string relativePath) =>
        TryNormalizeArchiveRelative(relativePath, out string norm) && _reader.ContainsEntry(norm);

    public bool TryGetFileInfo(string relativePath, out long length, out DateTime lastWriteUtc)
    {
        length = 0;
        lastWriteUtc = DateTime.MinValue;
        if (!TryNormalizeArchiveRelative(relativePath, out string norm) ||
            !_reader.TryGetEntry(norm, out var header))
        {
            return false;
        }

        length = header.OriginalLength;
        lastWriteUtc = _archiveTimestampUtc;
        return true;
    }

    public IReadOnlyList<string> EnumerateFiles() => _sortedFiles;

    public byte[] ReadAllBytes(string relativePath)
    {
        if (!TryNormalizeArchiveRelative(relativePath, out string norm))
            throw new FileNotFoundException($"Invalid archive entry path: '{relativePath}'.", relativePath);

        return _reader.ReadEntryBytes(norm);
    }

    public string ReadAllText(string relativePath)
    {
        byte[] bytes = ReadAllBytes(relativePath);
        return DecodeUtf8StrippingBom(bytes);
    }

    public Stream OpenRead(string relativePath)
    {
        if (!TryNormalizeArchiveRelative(relativePath, out string norm))
            throw new FileNotFoundException($"Invalid archive entry path: '{relativePath}'.", relativePath);

        return _reader.OpenEntryStream(norm);
    }

    public string ResolveAssetPath(string relativePath)
    {
        if (!TryNormalizeArchiveRelative(relativePath, out string norm))
            throw new InvalidOperationException($"Invalid archive relative path '{relativePath}'.");

        return VirtualPathPrefix + norm;
    }

    public bool TryNormalizeToRelativePath(string? pathOrVirtualPath, out string relativePath)
    {
        relativePath = string.Empty;
        if (string.IsNullOrWhiteSpace(pathOrVirtualPath))
            return false;

        string trimmed = pathOrVirtualPath.Trim();
        if (trimmed.StartsWith(VirtualPathPrefix, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[VirtualPathPrefix.Length..];
        }
        else if (trimmed.Contains("://", StringComparison.Ordinal) || Path.IsPathRooted(trimmed))
        {
            return false;
        }

        return TryNormalizeArchiveRelative(trimmed, out relativePath);
    }

    public void Dispose()
    {
        if (_ownsReader)
            _reader.Dispose();
    }

    private static bool TryNormalizeArchiveRelative(string? path, out string normalized) =>
        MuteArchiveReader.TryValidateAndNormalizeEntryPath(path, out normalized);

    private static DateTime ResolveArchiveTimestampUtc(string archivePath)
    {
        try
        {
            if (File.Exists(archivePath))
                return File.GetLastWriteTimeUtc(archivePath);
        }
        catch
        {
            // Fall back to deterministic epoch
        }
        return DateTime.UnixEpoch;
    }

    private static string DecodeUtf8StrippingBom(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        return Encoding.UTF8.GetString(bytes);
    }
}
