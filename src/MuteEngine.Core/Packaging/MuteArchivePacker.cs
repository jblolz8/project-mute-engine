using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MuteEngine.Core.Project;

namespace MuteEngine.Core.Packaging;

public sealed record MutePackedEntryHeader(
    string RelativePath,
    long Offset,
    int CompressedLength,
    int OriginalLength);

/// <summary>
/// Random-access reader for <c>.mpak</c> archives supporting both offset-indexed v2 (<c>MPAK200\0</c>)
/// and legacy sequential v1 (<c>MPAK100\0</c>) archives. Reads only the index table on open and
/// seeks, unscrambles, and decompresses individual entries on demand.
/// </summary>
public sealed class MuteArchiveReader : IDisposable
{
    public const int MaxEntryOriginalLength = 512 * 1024 * 1024;
    private const int MaxPathByteLength = 4096;

    private readonly FileStream _stream;
    private readonly byte[] _passphraseKey;
    private readonly List<MutePackedEntryHeader> _entries;
    private readonly Dictionary<string, MutePackedEntryHeader> _entryMap;
    private readonly object _sync = new();
    private bool _disposed;

    public string ArchivePath { get; }
    public int FormatVersion { get; }
    public IReadOnlyList<MutePackedEntryHeader> Entries => _entries;
    public int EntryCount => _entries.Count;

    private MuteArchiveReader(
        string archivePath,
        int formatVersion,
        FileStream stream,
        byte[] passphraseKey,
        List<MutePackedEntryHeader> entries,
        Dictionary<string, MutePackedEntryHeader> entryMap)
    {
        ArchivePath = archivePath;
        FormatVersion = formatVersion;
        _stream = stream;
        _passphraseKey = passphraseKey;
        _entries = entries;
        _entryMap = entryMap;
    }

    public static MuteArchiveReader Open(string mpakPath, string passphrase)
    {
        if (string.IsNullOrWhiteSpace(mpakPath))
            throw new ArgumentException("Archive path cannot be empty.", nameof(mpakPath));
        ArgumentNullException.ThrowIfNull(passphrase);

        string fullPath = Path.GetFullPath(mpakPath);
        byte[] passphraseKey = SHA256.HashData(Encoding.UTF8.GetBytes(passphrase));
        var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);

        try
        {
            long fileLength = fs.Length;
            if (fileLength < MuteArchivePacker.MagicLength + sizeof(int))
                throw new InvalidDataException("Truncated .mpak archive header.");

            using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);

            byte[] magic = br.ReadBytes(MuteArchivePacker.MagicLength);
            int version;
            if (magic.AsSpan().SequenceEqual(MuteArchivePacker.MagicV2))
            {
                version = 2;
            }
            else if (magic.AsSpan().SequenceEqual(MuteArchivePacker.MagicV1))
            {
                version = 1;
            }
            else
            {
                throw new InvalidDataException("Invalid .mpak archive magic header.");
            }

            int count = br.ReadInt32();
            int minEntryHeaderBytes = version == 2
                ? 1 + sizeof(long) + sizeof(int) + sizeof(int)
                : 1 + sizeof(int) + sizeof(int);

            if (count < 0 || (long)count * minEntryHeaderBytes > fileLength - fs.Position)
                throw new InvalidDataException($"Invalid .mpak entry count ({count}).");

            var rawEntries = new List<(string RawRelPath, string NormRelPath, long Offset, int CompLen, int OrigLen)>(count);

            for (int i = 0; i < count; i++)
            {
                string rawRel = ReadBoundedString(br, fs, fileLength);
                if (!TryValidateAndNormalizeEntryPath(rawRel, out string normRel))
                    throw new InvalidDataException($"Archive index contains an invalid or unsafe entry path: '{rawRel}'.");

                long offset = 0;
                if (version == 2)
                {
                    if (fileLength - fs.Position < sizeof(long) + sizeof(int) + sizeof(int))
                        throw new InvalidDataException("Truncated .mpak v2 index entry.");
                    offset = br.ReadInt64();
                }
                else
                {
                    if (fileLength - fs.Position < sizeof(int) + sizeof(int))
                        throw new InvalidDataException("Truncated .mpak v1 index entry.");
                }

                int compLen = br.ReadInt32();
                int origLen = br.ReadInt32();

                if (compLen < 0 || origLen < 0 || origLen > MaxEntryOriginalLength)
                    throw new InvalidDataException($"Archive entry '{rawRel}' has invalid length metadata.");

                rawEntries.Add((rawRel, normRel, offset, compLen, origLen));
            }

            long dataRegionStart = fs.Position;
            long v1Cursor = dataRegionStart;

            var entries = new List<MutePackedEntryHeader>(count);
            var entryMap = new Dictionary<string, MutePackedEntryHeader>(count, StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < rawEntries.Count; i++)
            {
                var item = rawEntries[i];
                long entryOffset = version == 2 ? item.Offset : v1Cursor;

                if (entryOffset < dataRegionStart || entryOffset > fileLength)
                    throw new InvalidDataException($"Archive entry '{item.RawRelPath}' offset ({entryOffset}) is out of bounds.");

                if (item.CompLen > fileLength - entryOffset)
                    throw new InvalidDataException($"Archive entry '{item.RawRelPath}' payload exceeds archive length.");

                if (version == 1)
                {
                    v1Cursor = checked(v1Cursor + item.CompLen);
                }

                var header = new MutePackedEntryHeader(item.RawRelPath, entryOffset, item.CompLen, item.OrigLen);
                if (!entryMap.TryAdd(item.NormRelPath, header))
                    throw new InvalidDataException($"Duplicate archive entry path '{item.NormRelPath}'.");

                entries.Add(header);
            }

            return new MuteArchiveReader(fullPath, version, fs, passphraseKey, entries, entryMap);
        }
        catch (EndOfStreamException ex)
        {
            fs.Dispose();
            throw new InvalidDataException("Unexpected end of stream while reading .mpak archive index.", ex);
        }
        catch (OverflowException ex)
        {
            fs.Dispose();
            throw new InvalidDataException("Corrupt .mpak archive offset metadata.", ex);
        }
        catch
        {
            fs.Dispose();
            throw;
        }
    }

    public bool ContainsEntry(string relativePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string norm = NormalizeEntryPath(relativePath);
        return !string.IsNullOrEmpty(norm) && _entryMap.ContainsKey(norm);
    }

    public bool TryGetEntry(string relativePath, out MutePackedEntryHeader header)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string norm = NormalizeEntryPath(relativePath);
        if (string.IsNullOrEmpty(norm))
        {
            header = null!;
            return false;
        }
        return _entryMap.TryGetValue(norm, out header!);
    }

    public byte[] ReadEntryBytes(string relativePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!TryGetEntry(relativePath, out var header))
            throw new FileNotFoundException($"Archive entry not found: '{relativePath}'.", relativePath);

        return ReadEntryBytes(header);
    }

    public bool TryReadEntryBytes(string relativePath, out byte[] bytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!TryGetEntry(relativePath, out var header))
        {
            bytes = [];
            return false;
        }

        bytes = ReadEntryBytes(header);
        return true;
    }

    public Stream OpenEntryStream(string relativePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!TryGetEntry(relativePath, out var header))
            throw new FileNotFoundException($"Archive entry not found: '{relativePath}'.", relativePath);

        return DecompressEntryToMemoryStream(header);
    }

    internal byte[] ReadEntryBytes(MutePackedEntryHeader header)
    {
        using var outMs = DecompressEntryToMemoryStream(header);
        if (outMs.Length == 0)
            return [];

        if (outMs.TryGetBuffer(out ArraySegment<byte> seg) &&
            seg.Offset == 0 &&
            seg.Array != null &&
            seg.Count == seg.Array.Length)
        {
            return seg.Array;
        }

        return outMs.ToArray();
    }

    private MemoryStream DecompressEntryToMemoryStream(MutePackedEntryHeader header)
    {
        byte[]? rented = header.CompressedLength > 0
            ? ArrayPool<byte>.Shared.Rent(header.CompressedLength)
            : null;

        try
        {
            Span<byte> compressedSpan = rented != null
                ? rented.AsSpan(0, header.CompressedLength)
                : Span<byte>.Empty;

            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _stream.Seek(header.Offset, SeekOrigin.Begin);
                if (header.CompressedLength > 0)
                {
                    try
                    {
                        _stream.ReadExactly(compressedSpan);
                    }
                    catch (EndOfStreamException ex)
                    {
                        throw new InvalidDataException($"Truncated payload for archive entry '{header.RelativePath}'.", ex);
                    }
                }
            }

            MuteArchivePacker.ApplyKeystreamTransform(compressedSpan, _passphraseKey, header.RelativePath);

            try
            {
                using var inMs = rented != null
                    ? new MemoryStream(rented, 0, header.CompressedLength, writable: false)
                    : new MemoryStream([], writable: false);
                using var zlib = new ZLibStream(inMs, CompressionMode.Decompress);

                if (header.OriginalLength == 0)
                {
                    Span<byte> extraZero = stackalloc byte[1];
                    if (zlib.Read(extraZero) > 0)
                    {
                        throw new InvalidDataException(
                            $"Archive entry '{header.RelativePath}' decompressed data exceeds declared OriginalLength (0).");
                    }
                    return new MemoryStream([], writable: false);
                }

                // Stream incrementally into a bounded MemoryStream instead of blindly pre-allocating
                // header.OriginalLength up front, preventing OOM on crafted zip-bomb headers.
                int initialCapacity = Math.Min(header.OriginalLength, 65_536);
                var outMs = new MemoryStream(initialCapacity);
                try
                {
                    Span<byte> chunk = stackalloc byte[4096];
                    int totalRead = 0;

                    while (totalRead < header.OriginalLength)
                    {
                        int remaining = header.OriginalLength - totalRead;
                        int toRead = Math.Min(chunk.Length, remaining);
                        int read = zlib.Read(chunk[..toRead]);
                        if (read <= 0)
                            break;
                        outMs.Write(chunk[..read]);
                        totalRead += read;
                    }

                    if (totalRead != header.OriginalLength)
                    {
                        throw new InvalidDataException(
                            $"Decompressed length mismatch for archive entry '{header.RelativePath}' (expected {header.OriginalLength}, got {totalRead}).");
                    }

                    Span<byte> extraByte = stackalloc byte[1];
                    if (zlib.Read(extraByte) > 0)
                    {
                        throw new InvalidDataException(
                            $"Archive entry '{header.RelativePath}' decompressed data exceeds declared OriginalLength ({header.OriginalLength}).");
                    }

                    outMs.Position = 0;
                    return outMs;
                }
                catch
                {
                    outMs.Dispose();
                    throw;
                }
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or EndOfStreamException)
            {
                throw new InvalidDataException($"Failed to decompress archive entry '{header.RelativePath}'.", ex);
            }
        }
        finally
        {
            if (rented != null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            _stream.Dispose();
        }
    }

    internal static bool TryValidateAndNormalizeEntryPath(string? rawPath, out string normalizedPath)
    {
        normalizedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        string trimmed = rawPath.Trim();
        if (Path.IsPathRooted(trimmed) ||
            trimmed.Contains("://", StringComparison.Ordinal) ||
            (trimmed.Length >= 2 && trimmed[1] == ':'))
        {
            return false;
        }

        string normalized = NormalizeEntryPath(trimmed);
        if (string.IsNullOrEmpty(normalized))
            return false;

        foreach (string seg in normalized.Split('/'))
        {
            if (seg is "." or "..")
                return false;
        }

        normalizedPath = normalized;
        return true;
    }

    internal static string NormalizeEntryPath(string? relativePath) =>
        MuteProjectFileOperations.NormalizeRelativePath(relativePath);

    private static string ReadBoundedString(BinaryReader br, FileStream fs, long fileLength)
    {
        int byteLen = 0;
        int shift = 0;
        while (true)
        {
            if (fs.Position >= fileLength || shift >= 35)
                throw new InvalidDataException("Corrupt 7-bit string length in .mpak index.");

            byte b = br.ReadByte();
            byteLen |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                break;
            shift += 7;
        }

        if (byteLen < 0 || byteLen > MaxPathByteLength || byteLen > fileLength - fs.Position)
            throw new InvalidDataException($"Invalid .mpak entry path byte length ({byteLen}).");

        if (byteLen == 0)
            return string.Empty;

        byte[] strBytes = br.ReadBytes(byteLen);
        if (strBytes.Length != byteLen)
            throw new InvalidDataException("Truncated .mpak entry path string.");

        return Encoding.UTF8.GetString(strBytes);
    }
}

public static class MuteArchivePacker
{
    internal const int MagicLength = 8;
    internal static readonly byte[] MagicV1 = "MPAK100\0"u8.ToArray();
    internal static readonly byte[] MagicV2 = "MPAK200\0"u8.ToArray();

    public static int PackProject(MuteProject project, string outputMpakPath, string? excludeDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.IsArchiveBacked)
            throw new InvalidOperationException("Cannot pack an archive-backed MuteProject.");

        project.RefreshAssetRegistry();
        string fullOutputPath = Path.GetFullPath(outputMpakPath);
        string? excludedPrefix = null;
        if (!string.IsNullOrWhiteSpace(excludeDirectory))
        {
            excludedPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(excludeDirectory)) + Path.DirectorySeparatorChar;
        }
        StringComparison pathCmp = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var filesToPack = project.Entries
            .Where(e => !e.IsDirectory &&
                        !e.IsIgnored &&
                        !string.Equals(e.RelativePath, MuteProject.MuteIgnoreFileName, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(Path.GetFullPath(e.FullPath), fullOutputPath, StringComparison.OrdinalIgnoreCase) &&
                        (excludedPrefix == null || !Path.GetFullPath(e.FullPath).StartsWith(excludedPrefix, pathCmp)))
            .ToList();

        Directory.CreateDirectory(Path.GetDirectoryName(fullOutputPath)!);

        byte[] passphraseKey = SHA256.HashData(Encoding.UTF8.GetBytes(project.Settings.ArchivePassphrase));

        using var fs = new FileStream(fullOutputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);

        bw.Write(MagicV2);
        bw.Write(filesToPack.Count);

        var headers = new List<(string RelPath, byte[] Payload, int OrigLen)>(filesToPack.Count);
        long indexTableBytes = 0;

        foreach (var file in filesToPack)
        {
            string normalizedRel = MuteArchiveReader.NormalizeEntryPath(file.RelativePath);
            byte[] rawBytes = File.ReadAllBytes(file.FullPath);
            byte[] compressed;
            using (var ms = new MemoryStream())
            {
                using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                {
                    zlib.Write(rawBytes, 0, rawBytes.Length);
                }
                compressed = ms.ToArray();
            }

            // Obfuscate compressed payload with keyed stream transform
            ApplyKeystreamTransform(compressed, passphraseKey, normalizedRel);
            headers.Add((normalizedRel, compressed, rawBytes.Length));

            int utf8Len = Encoding.UTF8.GetByteCount(normalizedRel);
            indexTableBytes += Get7BitEncodedIntByteCount(utf8Len) + utf8Len + sizeof(long) + sizeof(int) + sizeof(int);
        }

        // Write v2 offset-indexed table
        long dataOffset = fs.Position + indexTableBytes;
        foreach (var item in headers)
        {
            bw.Write(item.RelPath);
            bw.Write(dataOffset);
            bw.Write(item.Payload.Length);
            bw.Write(item.OrigLen);
            dataOffset += item.Payload.Length;
        }

        // Write obfuscated payloads
        foreach (var item in headers)
        {
            bw.Write(item.Payload);
        }

        return filesToPack.Count;
    }

    public static Dictionary<string, byte[]> UnpackArchiveToMemory(string mpakPath, string passphrase)
    {
        using var reader = MuteArchiveReader.Open(mpakPath, passphrase);
        var result = new Dictionary<string, byte[]>(reader.EntryCount, StringComparer.OrdinalIgnoreCase);

        foreach (var header in reader.Entries)
        {
            result[header.RelativePath] = reader.ReadEntryBytes(header);
        }

        return result;
    }

    internal static void ApplyKeystreamTransform(Span<byte> buffer, ReadOnlySpan<byte> masterKey, string saltPath)
    {
        byte[] pathBytes = Encoding.UTF8.GetBytes(saltPath.ToLowerInvariant());
        int seedLen = masterKey.Length + pathBytes.Length;
        byte[]? rented = seedLen > 512 ? new byte[seedLen] : null;
        Span<byte> seed = rented != null ? rented : stackalloc byte[seedLen];

        masterKey.CopyTo(seed);
        pathBytes.CopyTo(seed[masterKey.Length..]);

        byte[] streamKey = SHA256.HashData(seed);
        for (int i = 0; i < buffer.Length; i++)
        {
            byte k = (byte)(streamKey[i & 31] ^ (i * 37));
            buffer[i] ^= k;
        }
    }

    private static int Get7BitEncodedIntByteCount(int value)
    {
        uint v = (uint)value;
        int count = 1;
        while (v >= 0x80u)
        {
            v >>= 7;
            count++;
        }
        return count;
    }
}
