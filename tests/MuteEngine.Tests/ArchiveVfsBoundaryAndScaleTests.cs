using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;

namespace MuteEngine.Tests;

public sealed class ArchiveVfsBoundaryAndScaleTests
{
    private const string DefaultTestPassphrase = "mute-test-passphrase-2026";

    private static readonly byte[] MagicV1 = "MPAK100\0"u8.ToArray();
    private static readonly byte[] MagicV2 = "MPAK200\0"u8.ToArray();

    private sealed record SyntheticArchiveEntry(
        string RelativePath,
        byte[] ObfuscatedPayload,
        int OriginalLength,
        long? OverrideOffset = null,
        int? OverrideCompressedLength = null);

    [Theory]
    [InlineData("v2_offset_before_data_region")]
    [InlineData("v2_payload_past_eof")]
    [InlineData("v2_negative_compressed_length")]
    [InlineData("v2_duplicate_normalized_paths")]
    [InlineData("v2_path_len_4097_exceeds_max")]
    [InlineData("v2_varint_shift_overflow_35")]
    [InlineData("v1_negative_count")]
    [InlineData("v1_payload_past_eof")]
    [InlineData("v2_zlib_truncated_orig_len")]
    [InlineData("v2_zlib_trailing_bytes_orig_len")]
    public void MuteArchiveReader_CorruptBoundsVarintDuplicateAndZlibMismatch_ThrowsInvalidData(string caseId)
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string mpakPath = Path.Combine(tempDir, $"{caseId}.mpak");
            bool expectLazyDecompressFailure = false;

            switch (caseId)
            {
                case "v2_offset_before_data_region":
                {
                    long dataRegionStart = ComputeV2DataRegionStart(["a.txt"]);
                    WriteSyntheticV2Archive(
                        mpakPath,
                        [new SyntheticArchiveEntry("a.txt", [], 0, OverrideOffset: dataRegionStart - 1, OverrideCompressedLength: 4)],
                        trailingPaddingBytes: 16);
                    break;
                }
                case "v2_payload_past_eof":
                {
                    long dataRegionStart = ComputeV2DataRegionStart(["a.txt"]);
                    WriteSyntheticV2Archive(
                        mpakPath,
                        [new SyntheticArchiveEntry("a.txt", [], 0, OverrideOffset: dataRegionStart, OverrideCompressedLength: 17)],
                        trailingPaddingBytes: 16);
                    break;
                }
                case "v2_negative_compressed_length":
                {
                    long dataRegionStart = ComputeV2DataRegionStart(["a.txt"]);
                    WriteSyntheticV2Archive(
                        mpakPath,
                        [new SyntheticArchiveEntry("a.txt", [], 0, OverrideOffset: dataRegionStart, OverrideCompressedLength: -1)],
                        trailingPaddingBytes: 16);
                    break;
                }
                case "v2_duplicate_normalized_paths":
                {
                    byte[] payload1 = CompressAndObfuscate([1, 2, 3], DefaultTestPassphrase, "scripts/a.mscript");
                    byte[] payload2 = CompressAndObfuscate([4, 5, 6], DefaultTestPassphrase, @"SCRIPTS\a.mscript");
                    WriteSyntheticV2Archive(
                        mpakPath,
                        [
                            new SyntheticArchiveEntry("scripts/a.mscript", payload1, 3),
                            new SyntheticArchiveEntry(@"SCRIPTS\a.mscript", payload2, 3)
                        ]);
                    break;
                }
                case "v2_path_len_4097_exceeds_max":
                {
                    using var fs = new FileStream(mpakPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);
                    bw.Write(MagicV2);
                    bw.Write(1);
                    bw.Write((byte)0x81);
                    bw.Write((byte)0x20); // 7-bit varint encoding 4097
                    byte[] oversizedPathBytes = new byte[4097];
                    Array.Fill(oversizedPathBytes, (byte)'a');
                    bw.Write(oversizedPathBytes);
                    long dataRegionStart = fs.Position + sizeof(long) + sizeof(int) + sizeof(int);
                    bw.Write(dataRegionStart);
                    bw.Write(0);
                    bw.Write(0);
                    bw.Write(new byte[16]);
                    break;
                }
                case "v2_varint_shift_overflow_35":
                {
                    using var fs = new FileStream(mpakPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);
                    bw.Write(MagicV2);
                    bw.Write(1);
                    bw.Write(new byte[] { 0x80, 0x80, 0x80, 0x80, 0x80, 0x01 });
                    bw.Write(new byte[32]);
                    break;
                }
                case "v1_negative_count":
                {
                    using var fs = new FileStream(mpakPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);
                    bw.Write(MagicV1);
                    bw.Write(-1);
                    break;
                }
                case "v1_payload_past_eof":
                {
                    using var fs = new FileStream(mpakPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);
                    bw.Write(MagicV1);
                    bw.Write(1);
                    bw.Write("a.txt");
                    bw.Write(10); // compLen
                    bw.Write(5);  // origLen
                    bw.Write(new byte[9]); // only 9 bytes remain after index
                    break;
                }
                case "v2_zlib_truncated_orig_len":
                {
                    expectLazyDecompressFailure = true;
                    byte[] payload = CompressAndObfuscate([1, 2, 3, 4, 5], DefaultTestPassphrase, "a.txt");
                    WriteSyntheticV2Archive(
                        mpakPath,
                        [new SyntheticArchiveEntry("a.txt", payload, OriginalLength: 10)]);
                    break;
                }
                case "v2_zlib_trailing_bytes_orig_len":
                {
                    expectLazyDecompressFailure = true;
                    byte[] payload = CompressAndObfuscate([1, 2, 3, 4, 5], DefaultTestPassphrase, "a.txt");
                    WriteSyntheticV2Archive(
                        mpakPath,
                        [new SyntheticArchiveEntry("a.txt", payload, OriginalLength: 2)]);
                    break;
                }
                default:
                    throw new ArgumentOutOfRangeException(nameof(caseId), caseId, "Unknown corruption test case.");
            }

            if (expectLazyDecompressFailure)
            {
                using (var reader = MuteArchiveReader.Open(mpakPath, DefaultTestPassphrase))
                {
                    Assert.Equal(1, reader.EntryCount);
                    Assert.Throws<InvalidDataException>(() => reader.ReadEntryBytes("a.txt"));
                }

                Assert.Throws<InvalidDataException>(() => MuteArchivePacker.UnpackArchiveToMemory(mpakPath, DefaultTestPassphrase));
            }
            else
            {
                Assert.Throws<InvalidDataException>(() =>
                {
                    using var _ = MuteArchiveReader.Open(mpakPath, DefaultTestPassphrase);
                });

                Assert.Throws<InvalidDataException>(() => MuteArchivePacker.UnpackArchiveToMemory(mpakPath, DefaultTestPassphrase));
            }
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void MuteArchiveReader_ZipBombOriginalLength_ThrowsInvalidDataWithoutOom()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string mpakPath = Path.Combine(tempDir, "zip_bomb_orig_len.mpak");
            byte[] compressedEmpty = CompressAndObfuscate([], DefaultTestPassphrase, "scripts/main.mscript");

            WriteSyntheticV2Archive(
                mpakPath,
                [new SyntheticArchiveEntry("scripts/main.mscript", compressedEmpty, OriginalLength: int.MaxValue)]);

            Assert.Throws<InvalidDataException>(() =>
            {
                using var reader = MuteArchiveReader.Open(mpakPath, DefaultTestPassphrase);
                _ = reader.ReadEntryBytes("scripts/main.mscript");
            });

            Assert.Throws<InvalidDataException>(() => MuteArchivePacker.UnpackArchiveToMemory(mpakPath, DefaultTestPassphrase));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void MuteArchiveReader_PathTraversalEntryInIndex_ThrowsInvalidData()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string archive1Path = Path.Combine(tempDir, "traversal_root.mpak");
            string archive2Path = Path.Combine(tempDir, "traversal_nested.mpak");

            byte[] payload1 = CompressAndObfuscate("outside"u8, DefaultTestPassphrase, "../outside.txt");
            byte[] payload2 = CompressAndObfuscate("evil"u8, DefaultTestPassphrase, "scripts/../evil.txt");

            WriteSyntheticV2Archive(archive1Path, [new SyntheticArchiveEntry("../outside.txt", payload1, 7)]);
            WriteSyntheticV2Archive(archive2Path, [new SyntheticArchiveEntry("scripts/../evil.txt", payload2, 4)]);

            Assert.Throws<InvalidDataException>(() =>
            {
                using var _ = MuteArchiveReader.Open(archive1Path, DefaultTestPassphrase);
            });

            Assert.Throws<InvalidDataException>(() =>
            {
                using var _ = MuteArchiveReader.Open(archive2Path, DefaultTestPassphrase);
            });
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void MuteArchive_SelfExcludedRepack_LegacyV1InterleavedSeek_AndReaderOwnershipLifecycle()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            // Step 1: Create disk project, add assets, and pack into <projRoot>/dist/game.mpak (Pack 1)
            string projRoot = Path.Combine(tempDir, "proj");
            var project = MuteProject.CreateNew(projRoot, "RepackV1Lifecycle");
            project.Settings.ArchivePassphrase = DefaultTestPassphrase;
            project.SaveProjectMetadata();
            // Clear default *.mpak ignore rule so Pack 2 directly proves PackProject self-excludes outputMpakPath
            File.WriteAllText(project.MuteIgnoreFilePath, "# self-exclusion check\n");

            string oldBgPath = Path.Combine(project.BackgroundsDirectory, "old_bg.png");
            string bgmPath = Path.Combine(project.BgmDirectory, "theme.wav");
            byte[] oldBgBytes = [0x89, 0x50, 0x4E, 0x47, 0x01, 0x02, 0x03, 0x04];
            byte[] bgmBytes = [0x52, 0x49, 0x46, 0x46, 0x10, 0x20, 0x30, 0x40];
            File.WriteAllBytes(oldBgPath, oldBgBytes);
            File.WriteAllBytes(bgmPath, bgmBytes);

            string distMpakPath = Path.Combine(projRoot, "dist", "game.mpak");
            int pack1Count = MuteArchivePacker.PackProject(project, distMpakPath);
            Assert.True(File.Exists(distMpakPath));
            Assert.Equal(4, pack1Count);

            // Step 2: Delete old_bg, add new_bg, update main.mscript, repack into same <projRoot>/dist/game.mpak (Pack 2)
            File.Delete(oldBgPath);
            string newBgPath = Path.Combine(project.BackgroundsDirectory, "new_bg.png");
            byte[] newBgBytes = [0x89, 0x50, 0x4E, 0x47, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE];
            File.WriteAllBytes(newBgPath, newBgBytes);

            string mainScriptPath = Path.Combine(project.ScriptsDirectory, "main.mscript");
            byte[] updatedScriptBytes = Encoding.UTF8.GetBytes("\"Updated script after repack.\"\n");
            File.WriteAllBytes(mainScriptPath, updatedScriptBytes);

            int pack2Count = MuteArchivePacker.PackProject(project, distMpakPath);
            Assert.Equal(4, pack2Count);

            using (var v2Reader = MuteArchiveReader.Open(distMpakPath, DefaultTestPassphrase))
            {
                Assert.Equal(2, v2Reader.FormatVersion);
                Assert.Equal(4, v2Reader.EntryCount);
                Assert.True(v2Reader.ContainsEntry("assets/bg/new_bg.png"));
                Assert.Equal(newBgBytes, v2Reader.ReadEntryBytes("assets/bg/new_bg.png"));
                Assert.Equal(updatedScriptBytes, v2Reader.ReadEntryBytes("scripts/main.mscript"));
                Assert.Equal(bgmBytes, v2Reader.ReadEntryBytes("assets/bgm/theme.wav"));
                Assert.False(v2Reader.ContainsEntry("assets/bg/old_bg.png"));
                Assert.False(v2Reader.ContainsEntry("dist/game.mpak"));

                var unpacked = MuteArchivePacker.UnpackArchiveToMemory(distMpakPath, DefaultTestPassphrase);
                Assert.Equal(v2Reader.EntryCount, unpacked.Count);
                foreach (var entry in v2Reader.Entries)
                {
                    Assert.True(unpacked.TryGetValue(entry.RelativePath, out byte[]? unpackedBytes));
                    Assert.NotNull(unpackedBytes);
                    Assert.Equal(v2Reader.ReadEntryBytes(entry.RelativePath), unpackedBytes);
                }
            }

            // Step 3: Build legacy MPAK100\0 archive and test interleaved random-access seeking
            string v1MpakPath = Path.Combine(tempDir, "legacy_v1.mpak");
            byte[] projectJsonBytes = Encoding.UTF8.GetBytes(
                MuteProject.SerializeSettingsToJson(new MuteProjectSettings
                {
                    Title = "Legacy V1 Project",
                    EntryScript = "scripts/missing.mscript",
                    ArchivePassphrase = DefaultTestPassphrase
                }));
            byte[] muteIgnoreBytes = Encoding.UTF8.GetBytes("scripts/alpha_ignored.mscript\n");
            byte[] alphaScriptBytes = Encoding.UTF8.GetBytes("\"Alpha ignored script.\"\n");
            byte[] betaScriptBytes = Encoding.UTF8.GetBytes("\"Beta fallback entry script.\"\n");
            byte[] binaryPayloadBytes = new byte[128];
            new Random(99).NextBytes(binaryPayloadBytes);

            const string lastEntryPath = "assets/bg/legacy_panel.png";
            WriteSyntheticV1Archive(
                v1MpakPath,
                [
                    new SyntheticArchiveEntry(
                        MuteProject.ProjectFileName,
                        CompressAndObfuscate(projectJsonBytes, DefaultTestPassphrase, MuteProject.ProjectFileName),
                        projectJsonBytes.Length),
                    new SyntheticArchiveEntry(
                        MuteProject.MuteIgnoreFileName,
                        CompressAndObfuscate(muteIgnoreBytes, DefaultTestPassphrase, MuteProject.MuteIgnoreFileName),
                        muteIgnoreBytes.Length),
                    new SyntheticArchiveEntry(
                        "scripts/alpha_ignored.mscript",
                        CompressAndObfuscate(alphaScriptBytes, DefaultTestPassphrase, "scripts/alpha_ignored.mscript"),
                        alphaScriptBytes.Length),
                    new SyntheticArchiveEntry(
                        "scripts/beta_entry.mscript",
                        CompressAndObfuscate(betaScriptBytes, DefaultTestPassphrase, "scripts/beta_entry.mscript"),
                        betaScriptBytes.Length),
                    new SyntheticArchiveEntry(
                        lastEntryPath,
                        CompressAndObfuscate(binaryPayloadBytes, DefaultTestPassphrase, lastEntryPath),
                        binaryPayloadBytes.Length)
                ]);

            var v1Reader = MuteArchiveReader.Open(v1MpakPath, DefaultTestPassphrase);
            try
            {
                Assert.Equal(1, v1Reader.FormatVersion);
                Assert.Equal(5, v1Reader.EntryCount);

                using (Stream entryStream = v1Reader.OpenEntryStream(lastEntryPath))
                {
                    Assert.True(entryStream.CanSeek);
                    byte[] partial = new byte[16];
                    entryStream.ReadExactly(partial);
                    Assert.Equal(binaryPayloadBytes[..16], partial);

                    long rewoundPos = entryStream.Seek(0, SeekOrigin.Begin);
                    Assert.Equal(0L, rewoundPos);

                    byte[] fullFromStream = ReadAllStreamBytes(entryStream);
                    Assert.Equal(binaryPayloadBytes, fullFromStream);
                }

                byte[] entry0Bytes = v1Reader.ReadEntryBytes(v1Reader.Entries[0].RelativePath);
                Assert.Equal(projectJsonBytes, entry0Bytes);

                Assert.True(v1Reader.TryReadEntryBytes(lastEntryPath, out byte[] tryLastBytes));
                Assert.Equal(binaryPayloadBytes, tryLastBytes);

                // Step 4: Provider reader ownership lifecycle (ownsReader: false -> ownsReader: true)
                var provider1 = new MpakMuteAssetProvider(v1Reader, ownsReader: false);
                var loadedProject = MuteProject.LoadFromAssetProvider(provider1);
                Assert.Equal("scripts/beta_entry.mscript", loadedProject.Settings.EntryScript);

                provider1.Dispose();
                Assert.Equal(betaScriptBytes, v1Reader.ReadEntryBytes("scripts/beta_entry.mscript"));

                var provider2 = new MpakMuteAssetProvider(v1Reader, ownsReader: true);
                provider2.Dispose();
                provider2.Dispose();
                v1Reader.Dispose();

                Assert.Throws<ObjectDisposedException>(() => provider2.ReadAllBytes("scripts/beta_entry.mscript"));
                Assert.Throws<ObjectDisposedException>(() => v1Reader.ReadEntryBytes("scripts/beta_entry.mscript"));
            }
            finally
            {
                v1Reader.Dispose();
            }
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void ArchiveProviders_EmptyArchiveBoundaryPayloads_AndPathIsolationContracts()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            // Empty 0-entry MPAK200\0 archive (exact 12 bytes)
            string emptyMpakPath = Path.Combine(tempDir, "empty.mpak");
            using (var fs = new FileStream(emptyMpakPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true))
            {
                bw.Write(MagicV2);
                bw.Write(0);
            }
            Assert.Equal(12L, new FileInfo(emptyMpakPath).Length);

            using (var emptyReader = MuteArchiveReader.Open(emptyMpakPath, DefaultTestPassphrase))
            {
                Assert.Equal(2, emptyReader.FormatVersion);
                Assert.Equal(0, emptyReader.EntryCount);
                Assert.False(emptyReader.ContainsEntry("a"));
            }

            // Synthetic MPAK200\0 boundary payloads & keystream seed lengths
            string boundaryMpakPath = Path.Combine(tempDir, "boundary.mpak");
            byte[] zeroPayload = [];
            byte[] oneBytePayload = [0xAB];
            byte[] incompressiblePayload = new byte[256];
            new Random(77).NextBytes(incompressiblePayload);

            string path480 = new string('a', 480);   // seedLen == 32 + 480 == 512 (stackalloc branch)
            string path481 = new string('b', 481);   // seedLen == 32 + 481 == 513 (heap branch)
            string path4096 = new string('c', 4096); // MaxPathByteLength
            Assert.Equal(480, Encoding.UTF8.GetByteCount(path480));
            Assert.Equal(481, Encoding.UTF8.GetByteCount(path481));
            Assert.Equal(4096, Encoding.UTF8.GetByteCount(path4096));

            byte[] payload480 = Encoding.UTF8.GetBytes("payload-480");
            byte[] payload481 = Encoding.UTF8.GetBytes("payload-481");
            byte[] payload4096 = Encoding.UTF8.GetBytes("payload-4096");
            byte[] utf8BomOnly = [0xEF, 0xBB, 0xBF];
            byte[] partialBom = [0xEF, 0xBB];

            var boundaryEntries = new List<(string RelPath, byte[] Raw)>
            {
                ("empty.bin", zeroPayload),
                ("one.bin", oneBytePayload),
                ("incompressible.bin", incompressiblePayload),
                (path480, payload480),
                (path481, payload481),
                (path4096, payload4096),
                ("bom_only.txt", utf8BomOnly),
                ("partial_bom.txt", partialBom)
            };

            var syntheticEntries = boundaryEntries
                .Select(item => new SyntheticArchiveEntry(
                    item.RelPath,
                    CompressAndObfuscate(item.Raw, DefaultTestPassphrase, item.RelPath),
                    item.Raw.Length))
                .ToList();

            WriteSyntheticV2Archive(boundaryMpakPath, syntheticEntries);

            using (var reader = MuteArchiveReader.Open(boundaryMpakPath, DefaultTestPassphrase))
            {
                Assert.Equal(boundaryEntries.Count, reader.EntryCount);
                Assert.True(reader.TryGetEntry("incompressible.bin", out var incompHeader));
                Assert.Equal(256, incompHeader.OriginalLength);
                Assert.True(incompHeader.CompressedLength > incompHeader.OriginalLength);

                foreach (var (relPath, expectedRaw) in boundaryEntries)
                {
                    Assert.Equal(expectedRaw, reader.ReadEntryBytes(relPath));
                    using Stream s = reader.OpenEntryStream(relPath);
                    Assert.Equal(expectedRaw, ReadAllStreamBytes(s));
                }

                using var mpakProvider = new MpakMuteAssetProvider(reader, ownsReader: false);
                Assert.Equal(string.Empty, mpakProvider.ReadAllText("empty.bin"));
                Assert.Equal(string.Empty, mpakProvider.ReadAllText("bom_only.txt"));
                string partialDecoded = mpakProvider.ReadAllText("partial_bom.txt");
                Assert.NotNull(partialDecoded);

                // MpakMuteAssetProvider normalization & isolation
                string[] rejectedVirtualOrRelative =
                [
                    MpakMuteAssetProvider.VirtualPathPrefix,
                    "scripts/./main.mscript",
                    "scripts/../main.mscript",
                    "/scripts/main.mscript",
                    "file:///c:/x.txt",
                    @"C:\x.txt",
                    "",
                    "   "
                ];
                foreach (string badPath in rejectedVirtualOrRelative)
                {
                    Assert.False(mpakProvider.TryNormalizeToRelativePath(badPath, out _));
                }

                Assert.True(mpakProvider.TryNormalizeToRelativePath(@"MPAK://scripts\main.mscript", out string normVirtual));
                Assert.Equal("scripts/main.mscript", normVirtual);

                Assert.True(mpakProvider.TryNormalizeToRelativePath("  scripts/main.mscript/  ", out string normSpaced));
                Assert.Equal("scripts/main.mscript", normSpaced);
            }

            // DiskMuteAssetProvider isolation (including sibling directory prefix collision)
            string diskProjDir = Path.Combine(tempDir, "proj");
            string siblingDir = Path.Combine(tempDir, "proj_sibling");
            Directory.CreateDirectory(diskProjDir);
            Directory.CreateDirectory(siblingDir);
            string siblingSecretFile = Path.Combine(siblingDir, "secret.txt");
            File.WriteAllText(siblingSecretFile, "sibling-secret");

            using var diskProvider = new DiskMuteAssetProvider(diskProjDir);
            string[] isolatedDiskPaths =
            [
                siblingSecretFile,
                "../proj_sibling/secret.txt",
                "",
                "   ",
                ".",
                "./",
                "/",
                @"\"
            ];

            foreach (string badDiskPath in isolatedDiskPaths)
            {
                Assert.False(diskProvider.FileExists(badDiskPath));
                Assert.False(diskProvider.TryGetFileInfo(badDiskPath, out _, out _));
                Assert.False(diskProvider.TryNormalizeToRelativePath(badDiskPath, out _));
                Assert.Throws<InvalidOperationException>(() => diskProvider.ResolveAssetPath(badDiskPath));
            }
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void MuteArchivePacker_ScaleDeterminismVarint128_AndShuffledRandomAccessSeeks()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            var rng = new Random(1337);
            var deterministicFiles = new List<(string RelPath, byte[] Content)>(158);

            // 1. Exact UTF-8 byte lengths 127 and 128 (7-bit varint 1-byte vs 2-byte boundary)
            string path127 = "assets/pack/" + new string('a', 111) + ".dat";
            string path128 = "assets/pack/" + new string('b', 112) + ".dat";
            Assert.Equal(127, Encoding.UTF8.GetByteCount(path127));
            Assert.Equal(128, Encoding.UTF8.GetByteCount(path128));

            // 2. Multi-byte UTF-8 CJK path (< 80 chars, >= 140 UTF-8 bytes, safe under Windows MAX_PATH)
            string cjkPath = "assets/pack/" + new string('文', 48) + ".dat";
            Assert.True(cjkPath.Length < 80);
            Assert.True(Encoding.UTF8.GetByteCount(cjkPath) >= 140);

            byte[] bytes127 = new byte[64];
            byte[] bytes128 = new byte[64];
            byte[] bytesCjk = new byte[128];
            byte[] large40k = new byte[40_960]; // > 8,192-byte keystream period and multiple ZLib reads
            rng.NextBytes(bytes127);
            rng.NextBytes(bytes128);
            rng.NextBytes(bytesCjk);
            rng.NextBytes(large40k);

            deterministicFiles.Add((path127, bytes127));
            deterministicFiles.Add((path128, bytes128));
            deterministicFiles.Add((cjkPath, bytesCjk));
            deterministicFiles.Add(("assets/pack/zero_alpha.dat", []));
            deterministicFiles.Add(("assets/pack/large_40k.bin", large40k));

            for (int i = 0; i < 153; i++)
            {
                string rel = $"assets/pack/sub_{i % 4}/item_{i:D3}.dat";
                byte[] data = i % 15 == 0 ? [] : new byte[1 + rng.Next(512)];
                if (data.Length > 0)
                    rng.NextBytes(data);
                deterministicFiles.Add((rel, data));
            }

            string dirA = Path.Combine(tempDir, "projA");
            string dirB = Path.Combine(tempDir, "projB");
            var projectA = MuteProject.CreateNew(dirA, "ScaleDeterminismProject");
            var projectB = MuteProject.CreateNew(dirB, "ScaleDeterminismProject");

            // Write the 158 deterministic files in forward order in dirA, reversed order in dirB
            for (int i = 0; i < deterministicFiles.Count; i++)
            {
                var (relPath, content) = deterministicFiles[i];
                string fullA = Path.Combine(dirA, relPath.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(fullA)!);
                File.WriteAllBytes(fullA, content);
            }

            for (int i = deterministicFiles.Count - 1; i >= 0; i--)
            {
                var (relPath, content) = deterministicFiles[i];
                string fullB = Path.Combine(dirB, relPath.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(fullB)!);
                File.WriteAllBytes(fullB, content);
            }

            string mpakA = Path.Combine(tempDir, "archiveA.mpak");
            string mpakB = Path.Combine(tempDir, "archiveB.mpak");

            int countA = MuteArchivePacker.PackProject(projectA, mpakA);
            int countB = MuteArchivePacker.PackProject(projectB, mpakB);
            Assert.Equal(160, countA);
            Assert.Equal(160, countB);

            byte[] rawMpakA = File.ReadAllBytes(mpakA);
            byte[] rawMpakB = File.ReadAllBytes(mpakB);
            Assert.True(rawMpakA.AsSpan().SequenceEqual(rawMpakB));

            var expectedByPath = new Dictionary<string, byte[]>(160, StringComparer.OrdinalIgnoreCase)
            {
                [MuteProject.ProjectFileName] = File.ReadAllBytes(Path.Combine(dirA, MuteProject.ProjectFileName)),
                ["scripts/main.mscript"] = File.ReadAllBytes(Path.Combine(dirA, "scripts", "main.mscript"))
            };
            foreach (var (relPath, content) in deterministicFiles)
            {
                expectedByPath[relPath] = content;
            }
            Assert.Equal(160, expectedByPath.Count);

            using var reader = MuteArchiveReader.Open(mpakA, projectA.Settings.ArchivePassphrase);
            Assert.Equal(160, reader.EntryCount);

            for (int i = 0; i < reader.EntryCount - 1; i++)
            {
                Assert.Equal(
                    reader.Entries[i].Offset + reader.Entries[i].CompressedLength,
                    reader.Entries[i + 1].Offset);
            }

            using var provider = new MpakMuteAssetProvider(reader, ownsReader: false);
            string[] shuffledPaths = expectedByPath.Keys.ToArray();
            for (int i = shuffledPaths.Length - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (shuffledPaths[i], shuffledPaths[j]) = (shuffledPaths[j], shuffledPaths[i]);
            }

            foreach (string relPath in shuffledPaths)
            {
                byte[] expected = expectedByPath[relPath];
                Assert.Equal(expected, reader.ReadEntryBytes(relPath));

                using Stream entryStream = provider.OpenRead(relPath);
                Assert.Equal(expected, ReadAllStreamBytes(entryStream));
            }
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "mute_vfs_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Ignore transient file cleanup races.
        }
    }

    private static byte[] CompressAndObfuscate(ReadOnlySpan<byte> rawBytes, string passphrase, string saltPath)
    {
        byte[] compressed = CompressZlib(rawBytes);
        byte[] masterKey = SHA256.HashData(Encoding.UTF8.GetBytes(passphrase));
        ApplyKeystreamTransform(compressed, masterKey, saltPath);
        return compressed;
    }

    private static byte[] CompressZlib(ReadOnlySpan<byte> rawBytes)
    {
        using var ms = new MemoryStream();
        using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(rawBytes);
        }
        return ms.ToArray();
    }

    private static void ApplyKeystreamTransform(Span<byte> buffer, ReadOnlySpan<byte> masterKey, string saltPath)
    {
        byte[] pathBytes = Encoding.UTF8.GetBytes(saltPath.ToLowerInvariant());
        byte[] seed = new byte[masterKey.Length + pathBytes.Length];
        masterKey.CopyTo(seed);
        pathBytes.CopyTo(seed.AsSpan(masterKey.Length));

        byte[] streamKey = SHA256.HashData(seed);
        for (int i = 0; i < buffer.Length; i++)
        {
            buffer[i] ^= (byte)(streamKey[i & 31] ^ (i * 37));
        }
    }

    private static long ComputeV2DataRegionStart(IReadOnlyList<string> relativePaths)
    {
        long indexBytes = 0;
        foreach (string rel in relativePaths)
        {
            int utf8Len = Encoding.UTF8.GetByteCount(rel);
            indexBytes += Get7BitEncodedIntByteCount(utf8Len) + utf8Len + sizeof(long) + sizeof(int) + sizeof(int);
        }
        return MagicV2.Length + sizeof(int) + indexBytes;
    }

    private static void WriteSyntheticV2Archive(
        string path,
        IReadOnlyList<SyntheticArchiveEntry> entries,
        int trailingPaddingBytes = 0)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);

        bw.Write(MagicV2);
        bw.Write(entries.Count);

        long indexBytes = 0;
        foreach (var entry in entries)
        {
            int utf8Len = Encoding.UTF8.GetByteCount(entry.RelativePath);
            indexBytes += Get7BitEncodedIntByteCount(utf8Len) + utf8Len + sizeof(long) + sizeof(int) + sizeof(int);
        }

        long cursor = fs.Position + indexBytes;
        foreach (var entry in entries)
        {
            bw.Write(entry.RelativePath);
            bw.Write(entry.OverrideOffset ?? cursor);
            bw.Write(entry.OverrideCompressedLength ?? entry.ObfuscatedPayload.Length);
            bw.Write(entry.OriginalLength);
            cursor += entry.ObfuscatedPayload.Length;
        }

        foreach (var entry in entries)
        {
            if (entry.ObfuscatedPayload.Length > 0)
                bw.Write(entry.ObfuscatedPayload);
        }

        if (trailingPaddingBytes > 0)
            bw.Write(new byte[trailingPaddingBytes]);
    }

    private static void WriteSyntheticV1Archive(string path, IReadOnlyList<SyntheticArchiveEntry> entries)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);

        bw.Write(MagicV1);
        bw.Write(entries.Count);

        foreach (var entry in entries)
        {
            bw.Write(entry.RelativePath);
            bw.Write(entry.OverrideCompressedLength ?? entry.ObfuscatedPayload.Length);
            bw.Write(entry.OriginalLength);
        }

        foreach (var entry in entries)
        {
            if (entry.ObfuscatedPayload.Length > 0)
                bw.Write(entry.ObfuscatedPayload);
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

    private static byte[] ReadAllStreamBytes(Stream stream)
    {
        using var ms = new MemoryStream();
        byte[] buffer = new byte[4096];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }
}
