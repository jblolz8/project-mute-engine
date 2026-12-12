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

public static class MuteArchivePacker
{
    private static readonly byte[] MagicBytes = "MPAK100\0"u8.ToArray();

    public static int PackProject(MuteProject project, string outputMpakPath)
    {
        project.RefreshAssetRegistry();
        string fullOutputPath = Path.GetFullPath(outputMpakPath);
        var filesToPack = project.Entries
            .Where(e => !e.IsDirectory &&
                        !e.IsIgnored &&
                        !string.Equals(e.RelativePath, MuteProject.MuteIgnoreFileName, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(Path.GetFullPath(e.FullPath), fullOutputPath, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputMpakPath))!);

        byte[] passphraseKey = SHA256.HashData(Encoding.UTF8.GetBytes(project.Settings.ArchivePassphrase));

        using var fs = new FileStream(outputMpakPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);

        bw.Write(MagicBytes);
        bw.Write(filesToPack.Count);

        var headers = new List<(string RelPath, byte[] Payload, int OrigLen)>(filesToPack.Count);

        foreach (var file in filesToPack)
        {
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
            ApplyKeystreamTransform(compressed, passphraseKey, file.RelativePath);
            headers.Add((file.RelativePath, compressed, rawBytes.Length));
        }

        // Write index table
        foreach (var item in headers)
        {
            bw.Write(item.RelPath);
            bw.Write(item.Payload.Length);
            bw.Write(item.OrigLen);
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
        byte[] passphraseKey = SHA256.HashData(Encoding.UTF8.GetBytes(passphrase));
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        using var fs = new FileStream(mpakPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);

        byte[] magic = br.ReadBytes(MagicBytes.Length);
        if (!magic.AsSpan().SequenceEqual(MagicBytes))
            throw new InvalidDataException("Invalid .mpak archive header.");

        int count = br.ReadInt32();
        var meta = new List<(string RelPath, int CompLen, int OrigLen)>(count);
        for (int i = 0; i < count; i++)
        {
            string rel = br.ReadString();
            int compLen = br.ReadInt32();
            int origLen = br.ReadInt32();
            meta.Add((rel, compLen, origLen));
        }

        foreach (var item in meta)
        {
            byte[] payload = br.ReadBytes(item.CompLen);
            ApplyKeystreamTransform(payload, passphraseKey, item.RelPath);

            using var inMs = new MemoryStream(payload);
            using var zlib = new ZLibStream(inMs, CompressionMode.Decompress);
            byte[] raw = new byte[item.OrigLen];
            int totalRead = 0;
            while (totalRead < item.OrigLen)
            {
                int read = zlib.Read(raw, totalRead, item.OrigLen - totalRead);
                if (read <= 0)
                    break;
                totalRead += read;
            }
            result[item.RelPath] = raw;
        }

        return result;
    }

    private static void ApplyKeystreamTransform(Span<byte> buffer, ReadOnlySpan<byte> masterKey, string saltPath)
    {
        byte[] pathBytes = Encoding.UTF8.GetBytes(saltPath.ToLowerInvariant());
        Span<byte> seed = stackalloc byte[masterKey.Length + pathBytes.Length];
        masterKey.CopyTo(seed);
        pathBytes.CopyTo(seed[masterKey.Length..]);

        byte[] streamKey = SHA256.HashData(seed);
        for (int i = 0; i < buffer.Length; i++)
        {
            byte k = (byte)(streamKey[i & 31] ^ (i * 37));
            buffer[i] ^= k;
        }
    }
}
