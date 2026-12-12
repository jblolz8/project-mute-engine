using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Brutal.ImGuiApi;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Studio.Assets;
using MuteEngine.Runtime.Audio;
using MuteEngine.Runtime.Rendering;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;

namespace MuteEngine.Tests;

public sealed class ArchiveVfsAndStreamLoaderTests
{
    private sealed class NonSeekableReadStream(byte[] data) : Stream
    {
        private readonly MemoryStream _inner = new(data, writable: false);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class FakeTextureBackend : IMuteTextureCacheBackend<int>
    {
        private int _nextId = 10;

        public int CreateCount { get; private set; }
        public int MipUpdateCount { get; private set; }
        public List<int> RetiredHandles { get; } = [];
        public byte LastUploadedFrame0R { get; private set; }

        public bool TryCreateFileTexture(
            IReadOnlyList<MuteMipLevel> mipChain,
            out int handle,
            out ImTextureRef textureRef)
        {
            handle = ++_nextId;
            CreateCount++;
            LastUploadedFrame0R = mipChain[0].Rgba[0];
            textureRef = new ImTextureRef { _TexID = new ImTextureID(handle) };
            return true;
        }

        public void UpdateFileTextureMipChain(int handle, IReadOnlyList<MuteMipLevel> mipChain)
        {
            MipUpdateCount++;
            LastUploadedFrame0R = mipChain[0].Rgba[0];
        }

        public bool TryCreateDynamicTexture(
            int width,
            int height,
            ReadOnlySpan<byte> rgbaPixels,
            out int handle,
            out ImTextureRef textureRef)
        {
            handle = ++_nextId;
            textureRef = new ImTextureRef { _TexID = new ImTextureID(handle) };
            return true;
        }

        public void UpdateDynamicTextureRegion(
            int handle,
            int fullWidth,
            int fullHeight,
            ReadOnlySpan<byte> fullRgbaPixels,
            int dirtyX,
            int dirtyY,
            int dirtyWidth,
            int dirtyHeight)
        {
        }

        public void RetireTexture(int handle, bool isBuildingRenderFrame, bool gpuAlreadyIdle)
        {
            RetiredHandles.Add(handle);
        }
    }

    private static string CreateTempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"mute_{prefix}_{Guid.NewGuid():N}"[..32]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup races
        }
    }

    private static byte[] CreateLegacyMpakV1Bytes(string passphrase, IReadOnlyList<(string RelPath, byte[] RawBytes)> entries)
    {
        byte[] key = SHA256.HashData(Encoding.UTF8.GetBytes(passphrase));
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        bw.Write("MPAK100\0"u8.ToArray());
        bw.Write(entries.Count);

        var payloads = new List<(string RelPath, byte[] Comp, int Orig)>(entries.Count);
        foreach (var (rel, raw) in entries)
        {
            byte[] comp;
            using (var cms = new MemoryStream())
            {
                using (var zlib = new ZLibStream(cms, CompressionLevel.Optimal, leaveOpen: true))
                    zlib.Write(raw, 0, raw.Length);
                comp = cms.ToArray();
            }

            // Same keystream transform as v1
            byte[] pathBytes = Encoding.UTF8.GetBytes(rel.ToLowerInvariant());
            byte[] seed = new byte[key.Length + pathBytes.Length];
            key.CopyTo(seed, 0);
            pathBytes.CopyTo(seed, key.Length);
            byte[] streamKey = SHA256.HashData(seed);
            for (int i = 0; i < comp.Length; i++)
            {
                comp[i] ^= (byte)(streamKey[i & 31] ^ (i * 37));
            }

            payloads.Add((rel, comp, raw.Length));
        }

        foreach (var item in payloads)
        {
            bw.Write(item.RelPath);
            bw.Write(item.Comp.Length);
            bw.Write(item.Orig);
        }

        foreach (var item in payloads)
        {
            bw.Write(item.Comp);
        }

        return ms.ToArray();
    }

    private static byte[] CreateAnimatedGifBytes(int width, int height, params (byte R, int DelayCentiseconds)[] frames)
    {
        using var img = new Image<Rgba32>(width, height, new Rgba32(frames[0].R, 20, 40, 255));
        img.Frames.RootFrame.Metadata.GetGifMetadata().FrameDelay = frames[0].DelayCentiseconds;

        for (int i = 1; i < frames.Length; i++)
        {
            using var next = new Image<Rgba32>(width, height, new Rgba32(frames[i].R, 20, 40, 255));
            next.Frames.RootFrame.Metadata.GetGifMetadata().FrameDelay = frames[i].DelayCentiseconds;
            img.Frames.AddFrame(next.Frames.RootFrame);
        }

        using var ms = new MemoryStream();
        img.Save(ms, new GifEncoder());
        return ms.ToArray();
    }

    private static byte[] CreateAnimatedWebpBytes(int width, int height, params (byte R, uint DelayMs)[] frames)
    {
        using var img = new Image<Rgba32>(width, height, new Rgba32(frames[0].R, 30, 60, 255));
        img.Frames.RootFrame.Metadata.GetWebpMetadata().FrameDelay = frames[0].DelayMs;

        for (int i = 1; i < frames.Length; i++)
        {
            using var next = new Image<Rgba32>(width, height, new Rgba32(frames[i].R, 30, 60, 255));
            next.Frames.RootFrame.Metadata.GetWebpMetadata().FrameDelay = frames[i].DelayMs;
            img.Frames.AddFrame(next.Frames.RootFrame);
        }

        using var ms = new MemoryStream();
        img.Save(ms, new WebpEncoder { FileFormat = WebpFileFormatType.Lossless });
        return ms.ToArray();
    }

    private static byte[] CreateAnimatedPngBytes(int width, int height, params (byte R, uint DelayNum, uint DelayDen)[] frames)
    {
        using var img = new Image<Rgba32>(width, height, new Rgba32(frames[0].R, 40, 80, 255));
        img.Frames.RootFrame.Metadata.GetPngMetadata().FrameDelay = new Rational(frames[0].DelayNum, frames[0].DelayDen);

        for (int i = 1; i < frames.Length; i++)
        {
            using var next = new Image<Rgba32>(width, height, new Rgba32(frames[i].R, 40, 80, 255));
            next.Frames.RootFrame.Metadata.GetPngMetadata().FrameDelay = new Rational(frames[i].DelayNum, frames[i].DelayDen);
            img.Frames.AddFrame(next.Frames.RootFrame);
        }

        using var ms = new MemoryStream();
        img.Save(ms, new PngEncoder());
        return ms.ToArray();
    }

    private static byte[] CreateStaticPngBytes(int width, int height, Rgba32 color)
    {
        using var img = new Image<Rgba32>(width, height, color);
        using var ms = new MemoryStream();
        img.Save(ms, new PngEncoder());
        return ms.ToArray();
    }

    private static string? TryLocateSampleProjectDirectory()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = Path.Combine(dir, "samples", "MuteSampleProject");
            if (File.Exists(Path.Combine(candidate, MuteProject.ProjectFileName)))
                return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }
        return null;
    }

    [Fact]
    public void MpakV2_WritesOffsetTable_LazyRandomAccess_ThreadSafe_AndValidatesCorruptHeaders()
    {
        string tempDir = CreateTempDir("mpakv2");
        try
        {
            var proj = MuteProject.LoadOrCreate(tempDir);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(proj);
            string mpakPath = Path.Combine(tempDir, "build", "game.mpak");

            int packedCount = MuteArchivePacker.PackProject(proj, mpakPath);
            Assert.True(packedCount >= 6);

            // Verify magic bytes are MPAK200\0
            byte[] fileBytes = File.ReadAllBytes(mpakPath);
            Assert.True(fileBytes.AsSpan(0, 8).SequenceEqual("MPAK200\0"u8));

            using (var reader = MuteArchiveReader.Open(mpakPath, proj.Settings.ArchivePassphrase))
            {
                Assert.Equal(2, reader.FormatVersion);
                Assert.Equal(packedCount, reader.Entries.Count);

                // Every header has a real non-zero Offset within file bounds and monotonically non-overlapping
                long prevEnd = 0;
                foreach (var h in reader.Entries)
                {
                    Assert.True(h.Offset > 12, $"Entry '{h.RelativePath}' must have a real data-region offset.");
                    Assert.True(h.CompressedLength >= 0);
                    Assert.True(h.OriginalLength >= 0);
                    Assert.True(h.Offset >= prevEnd);
                    Assert.True(h.Offset + h.CompressedLength <= fileBytes.Length);
                    prevEnd = h.Offset + h.CompressedLength;
                }

                // Lookup works with both '/' and '\' and case-insensitively
                Assert.True(reader.TryGetEntry("scripts\\MAIN.mscript", out var mainHeader));
                Assert.Equal("scripts/main.mscript", mainHeader.RelativePath, ignoreCase: true);

                byte[] scriptBytes = reader.ReadEntryBytes("scripts/main.mscript");
                Assert.Equal(mainHeader.OriginalLength, scriptBytes.Length);
                Assert.Contains("char mina = \"Mina\"", Encoding.UTF8.GetString(scriptBytes));

                using (var stream = reader.OpenEntryStream("scripts/main.mscript"))
                {
                    Assert.True(stream.CanRead);
                    Assert.True(stream.CanSeek);
                    Assert.Equal(mainHeader.OriginalLength, stream.Length);
                    using var sr = new StreamReader(stream, Encoding.UTF8);
                    Assert.Contains("char mina = \"Mina\"", sr.ReadToEnd());
                }

                // Concurrent random-access reads across entries are thread-safe
                var allEntries = reader.Entries.ToArray();
                Parallel.For(0, 48, i =>
                {
                    var target = allEntries[i % allEntries.Length];
                    byte[] data = reader.ReadEntryBytes(target.RelativePath);
                    Assert.Equal(target.OriginalLength, data.Length);
                });
            }

            // Lazy-read proof: corrupt ONLY entry B's payload bytes; Open() succeeds, entry A still reads cleanly,
            // and only reading entry B throws InvalidDataException.
            string lazyCorruptPath = Path.Combine(tempDir, "lazy_corrupt.mpak");
            File.Copy(mpakPath, lazyCorruptPath, overwrite: true);
            MutePackedEntryHeader entryA;
            MutePackedEntryHeader entryB;
            using (var inspect = MuteArchiveReader.Open(lazyCorruptPath, proj.Settings.ArchivePassphrase))
            {
                entryA = inspect.Entries[0];
                entryB = inspect.Entries[1];
            }

            byte[] mutated = File.ReadAllBytes(lazyCorruptPath);
            for (int k = 0; k < Math.Min(8, entryB.CompressedLength); k++)
                mutated[entryB.Offset + k] ^= 0xFF;
            File.WriteAllBytes(lazyCorruptPath, mutated);

            using (var lazyReader = MuteArchiveReader.Open(lazyCorruptPath, proj.Settings.ArchivePassphrase))
            {
                byte[] validA = lazyReader.ReadEntryBytes(entryA.RelativePath);
                Assert.Equal(entryA.OriginalLength, validA.Length);
                Assert.Throws<InvalidDataException>(() => lazyReader.ReadEntryBytes(entryB.RelativePath));
            }

            // Wrong passphrase fails on entry read with InvalidDataException
            using (var wrongKeyReader = MuteArchiveReader.Open(mpakPath, "wrong-passphrase"))
            {
                Assert.Throws<InvalidDataException>(() => wrongKeyReader.ReadEntryBytes("scripts/main.mscript"));
            }

            // Disposed reader throws ObjectDisposedException
            var disposedReader = MuteArchiveReader.Open(mpakPath, proj.Settings.ArchivePassphrase);
            disposedReader.Dispose();
            Assert.Throws<ObjectDisposedException>(() => disposedReader.ReadEntryBytes("scripts/main.mscript"));
            Assert.Throws<ObjectDisposedException>(() => disposedReader.OpenEntryStream("scripts/main.mscript"));

            // Corrupt header / bounds / OOM-prevention tests
            AssertCorruptArchiveThrows(tempDir, "bad_magic.mpak", "NOPE999\0\x00\x00\x00\x00"u8.ToArray());
            AssertCorruptArchiveThrows(tempDir, "truncated.mpak", "MPAK200"u8.ToArray());
            AssertCorruptArchiveThrows(tempDir, "neg_count.mpak", BuildRawHeader("MPAK200\0", -1));
            AssertCorruptArchiveThrows(tempDir, "huge_count.mpak", BuildRawHeader("MPAK200\0", int.MaxValue));

            // Out-of-bounds offset in v2 entry
            using (var badMs = new MemoryStream())
            using (var bw = new BinaryWriter(badMs, Encoding.UTF8, leaveOpen: true))
            {
                bw.Write("MPAK200\0"u8.ToArray());
                bw.Write(1);
                bw.Write("a.txt");
                bw.Write(999999L); // out of bounds
                bw.Write(10);
                bw.Write(10);
                AssertCorruptArchiveThrows(tempDir, "oob_offset.mpak", badMs.ToArray());
            }

            // Offset pointing back inside header/index region
            using (var overlapMs = new MemoryStream())
            using (var bw = new BinaryWriter(overlapMs, Encoding.UTF8, leaveOpen: true))
            {
                bw.Write("MPAK200\0"u8.ToArray());
                bw.Write(1);
                bw.Write("a.txt");
                bw.Write(4L); // inside magic header
                bw.Write(4);
                bw.Write(4);
                bw.Write(new byte[32]);
                AssertCorruptArchiveThrows(tempDir, "header_overlap.mpak", overlapMs.ToArray());
            }

            // Negative original length
            using (var negOrigMs = new MemoryStream())
            using (var bw = new BinaryWriter(negOrigMs, Encoding.UTF8, leaveOpen: true))
            {
                bw.Write("MPAK200\0"u8.ToArray());
                bw.Write(1);
                bw.Write("a.txt");
                bw.Write(64L);
                bw.Write(4);
                bw.Write(-5);
                bw.Write(new byte[64]);
                AssertCorruptArchiveThrows(tempDir, "neg_orig.mpak", negOrigMs.ToArray());
            }
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    private static byte[] BuildRawHeader(string magic, int count)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        bw.Write(Encoding.ASCII.GetBytes(magic));
        bw.Write(count);
        return ms.ToArray();
    }

    private static void AssertCorruptArchiveThrows(string dir, string name, byte[] bytes)
    {
        string path = Path.Combine(dir, name);
        File.WriteAllBytes(path, bytes);
        Assert.Throws<InvalidDataException>(() => MuteArchiveReader.Open(path, "key"));
        Assert.Throws<InvalidDataException>(() => MuteArchivePacker.UnpackArchiveToMemory(path, "key"));
    }

    [Fact]
    public void MpakV1_LegacyArchive_IsFullyReadableByBothReaderAndUnpackToMemory()
    {
        string tempDir = CreateTempDir("mpakv1");
        try
        {
            const string passphrase = "legacy-v1-passphrase";
            byte[] scriptPayload = Encoding.UTF8.GetBytes("char a = \"A\"\na \"Hello from v1!\"\n");
            byte[] binaryPayload = [0, 1, 2, 3, 250, 251, 252, 253, 254, 255];
            byte[] emptyPayload = [];

            string v1Path = Path.Combine(tempDir, "legacy.mpak");
            File.WriteAllBytes(v1Path, CreateLegacyMpakV1Bytes(passphrase,
            [
                ("scripts/main.mscript", scriptPayload),
                ("assets/bg/sample.bin", binaryPayload),
                ("notes/empty.txt", emptyPayload)
            ]));

            // 1. UnpackArchiveToMemory
            var unpacked = MuteArchivePacker.UnpackArchiveToMemory(v1Path, passphrase);
            Assert.Equal(3, unpacked.Count);
            Assert.Equal(scriptPayload, unpacked["scripts/main.mscript"]);
            Assert.Equal(binaryPayload, unpacked["assets/bg/sample.bin"]);
            Assert.Empty(unpacked["notes/empty.txt"]);

            // 2. Random-access MuteArchiveReader
            using var reader = MuteArchiveReader.Open(v1Path, passphrase);
            Assert.Equal(1, reader.FormatVersion);
            Assert.Equal(3, reader.Entries.Count);
            Assert.True(reader.Entries[0].Offset < reader.Entries[1].Offset);
            Assert.Equal(binaryPayload, reader.ReadEntryBytes("assets/bg/sample.bin"));
            Assert.Equal(scriptPayload, reader.ReadEntryBytes("scripts/main.mscript"));
            Assert.Empty(reader.ReadEntryBytes("notes/empty.txt"));
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void MpakAssetProvider_LoadsMuteProject_ScriptIndex_AndPlaysStorylinesWithZeroDiskExtraction()
    {
        string tempDir = CreateTempDir("vfs_proj");
        string sourceProjectDir = Path.Combine(tempDir, "src_project");
        string mpakPath = Path.Combine(tempDir, "packaged.mpak");
        try
        {
            var diskProj = MuteProject.CreateNew(sourceProjectDir, "VFS Story Test");
            diskProj.Settings.EntryScript = "scripts/intro.mscript";
            diskProj.Settings.EntryStoryline = "opening";
            diskProj.SaveProjectMetadata();
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(diskProj);

            File.WriteAllText(Path.Combine(diskProj.ScriptsDirectory, "intro.mscript"), """
                global char mina = "Mina"
                global score = 10

                storyline "opening" {
                  *bg.classroom bgm.rain_loop*
                  mina *expression.annoyed position.left* "Starting from mpak!"
                  score = score + 5
                  jump "chapter_two"
                }
                """);

            File.WriteAllText(Path.Combine(diskProj.ScriptsDirectory, "chapter2.mscript"), """
                storyline "chapter_two" {
                  mina *expression.smirk sfx.chair* "Arrived in chapter two with score {score}."
                }
                """);

            diskProj.RefreshAssetRegistry();
            int packed = MuteArchivePacker.PackProject(diskProj, mpakPath);
            Assert.True(packed >= 6);

            // Capture disk expectations, then DELETE the entire source directory to prove zero disk dependency!
            var expectedBgs = diskProj.BackgroundKeys.OrderBy(x => x).ToArray();
            var expectedBgms = diskProj.BgmKeys.OrderBy(x => x).ToArray();
            var expectedSfxs = diskProj.SfxKeys.OrderBy(x => x).ToArray();
            var expectedResolvedKeys = diskProj.ResolvedAssetPaths.Keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
            var expectedExprs = diskProj.CharacterExpressions.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.OrderBy(x => x).ToArray());

            TryDeleteDir(sourceProjectDir);
            Assert.False(Directory.Exists(sourceProjectDir));

            using var provider = MpakMuteAssetProvider.Open(mpakPath, diskProj.Settings.ArchivePassphrase);
            Assert.True(provider.IsReadOnlyArchive);

            var mpakProject = MuteProject.LoadFromAssetProvider(provider);
            Assert.Equal("VFS Story Test", mpakProject.Settings.Title);
            Assert.Equal("scripts/intro.mscript", mpakProject.Settings.EntryScript);
            Assert.Equal("opening", mpakProject.Settings.EntryStoryline);
            Assert.Equal(expectedBgs, mpakProject.BackgroundKeys.OrderBy(x => x).ToArray());
            Assert.Equal(expectedBgms, mpakProject.BgmKeys.OrderBy(x => x).ToArray());
            Assert.Equal(expectedSfxs, mpakProject.SfxKeys.OrderBy(x => x).ToArray());
            Assert.Equal(expectedResolvedKeys, mpakProject.ResolvedAssetPaths.Keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray());
            Assert.All(mpakProject.ResolvedAssetPaths.Values, v => Assert.StartsWith(MpakMuteAssetProvider.VirtualPathPrefix, v));
            foreach (var kv in expectedExprs)
            {
                Assert.True(mpakProject.CharacterExpressions.ContainsKey(kv.Key));
                Assert.Equal(kv.Value, mpakProject.CharacterExpressions[kv.Key].OrderBy(x => x).ToArray());
            }

            // Script index builds, lints with 0 diagnostics, and plays cross-file storylines headlessly
            var index = MuteProjectScriptIndex.Build(mpakProject);
            var diags = index.LintEntireProject();
            Assert.Empty(diags);
            Assert.True(index.Storylines.ContainsKey("opening"));
            Assert.True(index.Storylines.ContainsKey("chapter_two"));

            string entryPath = mpakProject.ResolveAssetPath(mpakProject.Settings.EntryScript);
            var entryParsed = index.GetOrParseScript(entryPath);

            var player = new MuteLivePlayer();
            player.StartFromBeginning(entryParsed, index, mpakProject.Settings.EntryStoryline);
            Assert.True(player.IsActive);
            Assert.False(player.IsFinished);
            Assert.Equal("classroom", player.CurrentStage.ActiveBackground);
            Assert.Equal("rain_loop", player.CurrentStage.ActiveBgm);

            // Reveal beat 1 & advance into cross-file storyline "chapter_two"
            player.AdvanceOrSkip();
            player.AdvanceOrSkip();
            player.AdvanceOrSkip();
            Assert.Contains("Arrived in chapter two with score 15.", player.FullBoxDialogueText);
            Assert.Equal("chair", player.ConsumePendingSfx());
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void SampleProject_PacksToMpak_AndMatchesDiskRegistryAndZeroLintDiagnostics()
    {
        string? sampleDir = TryLocateSampleProjectDirectory();
        Assert.NotNull(sampleDir);

        string tempDir = CreateTempDir("sample_mpak");
        try
        {
            var diskSample = MuteProject.LoadExisting(sampleDir!);
            var diskIndex = MuteProjectScriptIndex.Build(diskSample);
            var diskDiags = diskIndex.LintEntireProject();

            string mpakPath = Path.Combine(tempDir, "sample.mpak");
            int packedCount = MuteArchivePacker.PackProject(diskSample, mpakPath);
            Assert.True(packedCount > 10);

            using var provider = MpakMuteAssetProvider.Open(mpakPath, diskSample.Settings.ArchivePassphrase);
            var mpakSample = MuteProject.LoadFromAssetProvider(provider);

            Assert.Equal(diskSample.Settings.Title, mpakSample.Settings.Title);
            Assert.Equal(diskSample.Settings.BaseWidth, mpakSample.Settings.BaseWidth);
            Assert.Equal(diskSample.Settings.BaseHeight, mpakSample.Settings.BaseHeight);
            Assert.Equal(diskSample.BackgroundKeys.OrderBy(x => x), mpakSample.BackgroundKeys.OrderBy(x => x));
            Assert.Equal(diskSample.BgmKeys.OrderBy(x => x), mpakSample.BgmKeys.OrderBy(x => x));
            Assert.Equal(diskSample.SfxKeys.OrderBy(x => x), mpakSample.SfxKeys.OrderBy(x => x));
            Assert.Equal(
                diskSample.ResolvedAssetPaths.Keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase),
                mpakSample.ResolvedAssetPaths.Keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));

            var mpakIndex = MuteProjectScriptIndex.Build(mpakSample);
            var mpakDiags = mpakIndex.LintEntireProject();
            Assert.Equal(diskDiags.Count, mpakDiags.Count);
            Assert.Empty(mpakDiags);
            Assert.Equal(diskIndex.Storylines.Count, mpakIndex.Storylines.Count);

            // Start playback directly from .mpak
            string entryPath = mpakSample.ResolveAssetPath(mpakSample.Settings.EntryScript);
            var entryScript = mpakIndex.GetOrParseScript(entryPath);
            var livePlayer = new MuteLivePlayer();
            livePlayer.StartFromBeginning(entryScript, mpakIndex, mpakSample.Settings.EntryStoryline);
            Assert.True(livePlayer.IsActive);
            Assert.False(livePlayer.IsFinished);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void DiskMuteAssetProvider_ResolvesReadsEnumerates_AndBlocksPathTraversal()
    {
        string tempDir = CreateTempDir("disk_vfs");
        try
        {
            string scriptsDir = Path.Combine(tempDir, "scripts");
            Directory.CreateDirectory(scriptsDir);
            string mainPath = Path.Combine(scriptsDir, "main.mscript");
            File.WriteAllText(mainPath, "\"hello disk\"");

            using var disk = new DiskMuteAssetProvider(tempDir);
            Assert.False(disk.IsReadOnlyArchive);
            Assert.True(disk.FileExists("scripts/main.mscript"));
            Assert.True(disk.FileExists("scripts\\main.mscript"));
            Assert.False(disk.FileExists("../outside.txt"));
            Assert.True(disk.TryGetFileInfo("scripts/main.mscript", out long len, out var mtime));
            Assert.True(len > 0);
            Assert.NotEqual(default, mtime);
            Assert.Equal("\"hello disk\"", disk.ReadAllText("scripts/main.mscript"));
            Assert.Contains("scripts/main.mscript", disk.EnumerateFiles());
            Assert.True(disk.TryNormalizeToRelativePath(mainPath, out string rel));
            Assert.Equal("scripts/main.mscript", rel);
            Assert.False(disk.TryNormalizeToRelativePath(Path.Combine(tempDir, "..", "escape.txt"), out _));
            Assert.Throws<InvalidOperationException>(() => disk.ResolveAssetPath("../escape.txt"));
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void MuteImageDecoder_StreamAndBytesOverloads_DecodeStaticAndAnimatedImages_FromSeekableAndNonSeekableStreams()
    {
        byte[] staticPng = CreateStaticPngBytes(6, 4, new Rgba32(12, 34, 56, 255));
        byte[] animGif = CreateAnimatedGifBytes(4, 4, (10, 12), (120, 8), (240, 20)); // 120ms, 80ms, 200ms -> 400ms
        byte[] animPng = CreateAnimatedPngBytes(4, 4, (33, 1, 10), (199, 1, 4)); // 100ms, 250ms -> 350ms
        byte[] animWebp = CreateAnimatedWebpBytes(4, 4, (15, 90), (180, 150)); // 90ms, 150ms -> 240ms

        // Static PNG via byte[]
        Assert.True(MuteImageDecoder.TryDecodeImage(staticPng, out var decodedPng));
        Assert.Equal(6, decodedPng.Width);
        Assert.Equal(4, decodedPng.Height);
        Assert.False(decodedPng.IsAnimated);
        Assert.Single(decodedPng.Frames);
        Assert.Equal((byte)12, decodedPng.Frames[0].Rgba[0]);
        Assert.Equal((byte)34, decodedPng.Frames[0].Rgba[1]);
        Assert.Equal((byte)56, decodedPng.Frames[0].Rgba[2]);

        // Static PNG via non-seekable stream
        using (var nsPng = new NonSeekableReadStream(staticPng))
        {
            Assert.True(MuteImageDecoder.TryDecodeImage(nsPng, out var decodedNsPng));
            Assert.Equal(6, decodedNsPng.Width);
            Assert.Equal(4, decodedNsPng.Height);
            Assert.Equal(decodedPng.Frames[0].Rgba, decodedNsPng.Frames[0].Rgba);
        }

        // Animated GIF via seekable & non-seekable streams preserve exact delays & TotalDurationMs
        using (var msGif = new MemoryStream(animGif, writable: false))
        using (var nsGif = new NonSeekableReadStream(animGif))
        {
            Assert.True(MuteImageDecoder.TryDecodeImage(msGif, out var gifSeek));
            Assert.True(MuteImageDecoder.TryDecodeImage(nsGif, out var gifNonSeek));
            Assert.True(gifSeek.IsAnimated);
            Assert.Equal(3, gifSeek.Frames.Length);
            Assert.Equal(120, gifSeek.Frames[0].DelayMs);
            Assert.Equal(80, gifSeek.Frames[1].DelayMs);
            Assert.Equal(200, gifSeek.Frames[2].DelayMs);
            Assert.Equal(400, gifSeek.TotalDurationMs);
            Assert.Equal(gifSeek.TotalDurationMs, gifNonSeek.TotalDurationMs);
            Assert.Equal(gifSeek.Frames.Length, gifNonSeek.Frames.Length);
            Assert.Equal(gifSeek.Frames[2].Rgba[0], gifNonSeek.Frames[2].Rgba[0]);
        }

        // Animated APNG via non-seekable stream
        using (var nsApng = new NonSeekableReadStream(animPng))
        {
            Assert.True(MuteImageDecoder.TryDecodeImage(nsApng, out var apngDecoded));
            Assert.True(apngDecoded.IsAnimated);
            Assert.Equal(2, apngDecoded.Frames.Length);
            Assert.Equal(100, apngDecoded.Frames[0].DelayMs);
            Assert.Equal(250, apngDecoded.Frames[1].DelayMs);
            Assert.Equal(350, apngDecoded.TotalDurationMs);
            Assert.Equal((byte)33, apngDecoded.Frames[0].Rgba[0]);
            Assert.Equal((byte)199, apngDecoded.Frames[1].Rgba[0]);
        }

        // Animated WebP via non-seekable stream
        using (var nsWebp = new NonSeekableReadStream(animWebp))
        {
            Assert.True(MuteImageDecoder.TryDecodeImage(nsWebp, out var webpDecoded));
            Assert.True(webpDecoded.IsAnimated);
            Assert.Equal(2, webpDecoded.Frames.Length);
            Assert.Equal(90, webpDecoded.Frames[0].DelayMs);
            Assert.Equal(150, webpDecoded.Frames[1].DelayMs);
            Assert.Equal(240, webpDecoded.TotalDurationMs);
            Assert.Equal((byte)15, webpDecoded.Frames[0].Rgba[0]);
            Assert.Equal((byte)180, webpDecoded.Frames[1].Rgba[0]);
        }

        // Corrupt/empty inputs fail cleanly
        Assert.False(MuteImageDecoder.TryDecodeImage(Array.Empty<byte>(), out _));
        Assert.False(MuteImageDecoder.TryDecodeImage([1, 2, 3, 4, 5], out _));
        using var emptyStream = new MemoryStream();
        Assert.False(MuteImageDecoder.TryDecodeImage(emptyStream, out _));
    }

    [Fact]
    public void RendererTextureCache_WithMpakProvider_LoadsCachesAnimatesWithoutDisk_AndPreservesDiskHotReload()
    {
        string tempDir = CreateTempDir("tex_vfs");
        string projDir = Path.Combine(tempDir, "proj");
        string mpakPath = Path.Combine(tempDir, "textures.mpak");
        try
        {
            var proj = MuteProject.CreateNew(projDir, "Texture VFS");
            File.WriteAllBytes(Path.Combine(proj.BackgroundsDirectory, "sky.png"), CreateStaticPngBytes(8, 8, new Rgba32(77, 88, 99, 255)));
            string minaDir = Path.Combine(proj.SpritesDirectory, "mina");
            Directory.CreateDirectory(minaDir);
            File.WriteAllBytes(Path.Combine(minaDir, "blink.webp"), CreateAnimatedWebpBytes(4, 4, (25, 100), (210, 100)));
            proj.RefreshAssetRegistry();

            MuteArchivePacker.PackProject(proj, mpakPath);

            // Delete source disk project to guarantee zero disk reads!
            TryDeleteDir(projDir);
            Assert.False(Directory.Exists(projDir));

            long nowMs = 1000;
            var backend = new FakeTextureBackend();
            using var mpakProvider = MpakMuteAssetProvider.Open(mpakPath, proj.Settings.ArchivePassphrase);
            var mpakProject = MuteProject.LoadFromAssetProvider(mpakProvider);

            var cache = new MuteRendererTextureCache<int>(backend, clockMs: () => nowMs);
            cache.SetAssetProvider(mpakProvider);

            // Dynamic texture survives provider switch
            byte[] dyn = new byte[4 * 4 * 4];
            Assert.True(cache.TryUpdateDynamicTexture("ui_canvas", 4, 4, dyn, out _));

            // Load static texture from .mpak
            string bgVirtual = mpakProject.ResolvedAssetPaths["bg.sky"];
            Assert.True(cache.TryGetOrLoadTexture(bgVirtual, out var bgTex));
            Assert.Equal(8, bgTex.Width);
            Assert.Equal(8, bgTex.Height);
            Assert.Equal((byte)77, backend.LastUploadedFrame0R);
            Assert.Equal(1, backend.CreateCount);

            // Load animated WebP from .mpak and verify frame stepping
            string spriteVirtual = mpakProject.ResolvedAssetPaths["sprite.mina.blink"];
            Assert.True(cache.TryGetOrLoadTexture(spriteVirtual, out var animTex));
            Assert.True(animTex.IsAnimated);
            Assert.Equal(2, animTex.FrameCount);
            Assert.Equal(200, animTex.TotalDurationMs);
            Assert.Equal((byte)25, backend.LastUploadedFrame0R);

            nowMs += 120;
            Assert.True(cache.TryGetOrLoadTexture(spriteVirtual, out _));
            Assert.Equal(1, backend.MipUpdateCount);
            Assert.Equal((byte)210, backend.LastUploadedFrame0R);

            // Strict VFS isolation: real disk path outside archive must NOT load when archive provider is bound
            string outsideDiskPng = Path.Combine(tempDir, "outside.png");
            File.WriteAllBytes(outsideDiskPng, CreateStaticPngBytes(4, 4, new Rgba32(1, 2, 3, 255)));
            Assert.False(cache.TryGetOrLoadTexture(outsideDiskPng, out _));

            // Switching provider retires archive file textures while preserving dynamic texture
            cache.SetAssetProvider(null);
            Assert.Equal(2, backend.RetiredHandles.Count);
            Assert.Equal(1, cache.CachedCount); // ui_canvas remains

            // Default disk mode still supports mtime hot-reload
            var t1 = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(outsideDiskPng, t1);
            Assert.True(cache.TryGetOrLoadTexture(outsideDiskPng, out var diskTex1));
            Assert.Equal(4, diskTex1.Width);

            File.WriteAllBytes(outsideDiskPng, CreateStaticPngBytes(8, 8, new Rgba32(9, 8, 7, 255)));
            File.SetLastWriteTimeUtc(outsideDiskPng, t1.AddSeconds(10));
            nowMs += MuteRendererTextureCache<int>.HotReloadCheckIntervalMs;
            Assert.True(cache.TryGetOrLoadTexture(outsideDiskPng, out var diskTex2));
            Assert.Equal(8, diskTex2.Width);
            Assert.NotEqual(diskTex1.TextureRef, diskTex2.TextureRef);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void MuteAudioService_WithMpakProvider_SyncsStageBgmAndSfx_PrunesCleanly_AndLoadsHardwareMemoryIo()
    {
        string tempDir = CreateTempDir("audio_vfs");
        string projDir = Path.Combine(tempDir, "proj");
        string mpakPath = Path.Combine(tempDir, "audio.mpak");
        try
        {
            var proj = MuteProject.LoadOrCreate(projDir);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(proj);
            MuteArchivePacker.PackProject(proj, mpakPath);

            // Delete disk source to guarantee zero disk audio fallback
            TryDeleteDir(projDir);
            Assert.False(Directory.Exists(projDir));

            using var provider = MpakMuteAssetProvider.Open(mpakPath, proj.Settings.ArchivePassphrase);
            var mpakProject = MuteProject.LoadFromAssetProvider(provider);

            // 1. Headless mode: BGM, SFX, PruneStaleCache, Audition duration from stream
            using (var headlessAudio = new MuteAudioService(enableHardwareAudio: false))
            {
                headlessAudio.SetAssetProvider(provider);
                headlessAudio.SyncStageAudio(mpakProject, desiredBgmKey: "rain_loop", triggerSfxKey: "chair");

                Assert.True(headlessAudio.IsBgmPlaying);
                Assert.Equal("rain_loop", headlessAudio.CurrentBgmKey);
                Assert.Equal(1, headlessAudio.BgmSwitchCount);
                Assert.Equal(1, headlessAudio.SfxPlayCount);
                Assert.Equal("chair", headlessAudio.LastPlayedSfxKey);

                // PruneStaleCache must keep valid .mpak BGM active
                headlessAudio.PruneStaleCache(mpakProject);
                Assert.True(headlessAudio.IsBgmPlaying);
                Assert.Equal("rain_loop", headlessAudio.CurrentBgmKey);

                // Audition via mpak:// path resolves WAV duration via stream
                string bgmVirtual = mpakProject.ResolvedAssetPaths["bgm.rain_loop"];
                Assert.True(headlessAudio.PlayAudition(bgmVirtual, startSeconds: 0.0));
                Assert.True(headlessAudio.IsAuditioning);

                // Provider switch clears cache and stops playback cleanly
                headlessAudio.SetAssetProvider(null);
                Assert.False(headlessAudio.IsBgmPlaying);
                Assert.False(headlessAudio.IsAuditioning);
            }

            // 2. Real hardware SDL3_mixer memory-IO path (skipped gracefully only if audio hardware unavailable)
            using (var hwAudio = new MuteAudioService(enableHardwareAudio: true))
            {
                hwAudio.IsMuted = true;
                hwAudio.SetAssetProvider(provider);
                hwAudio.SyncStageAudio(mpakProject, desiredBgmKey: "rain_loop", triggerSfxKey: "chair");
                Assert.True(hwAudio.IsBgmPlaying);
                Assert.Equal("rain_loop", hwAudio.CurrentBgmKey);
            }
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    private sealed class InMemoryMutableAssetProvider(string rootId, Dictionary<string, byte[]> files) : IMuteAssetProvider
    {
        private readonly DateTime _stampUtc = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);
        public string RootId { get; } = rootId;
        public bool IsReadOnlyArchive => false;

        public bool FileExists(string relativePath) =>
            TryNormalizeToRelativePath(relativePath, out string rel) && files.ContainsKey(rel);

        public bool TryGetFileInfo(string relativePath, out long length, out DateTime lastWriteUtc)
        {
            if (TryNormalizeToRelativePath(relativePath, out string rel) && files.TryGetValue(rel, out byte[]? data))
            {
                length = data.Length;
                lastWriteUtc = _stampUtc;
                return true;
            }
            length = 0;
            lastWriteUtc = DateTime.MinValue;
            return false;
        }

        public IReadOnlyList<string> EnumerateFiles() => files.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();

        public byte[] ReadAllBytes(string relativePath)
        {
            if (!TryNormalizeToRelativePath(relativePath, out string rel) || !files.TryGetValue(rel, out byte[]? data))
                throw new FileNotFoundException(relativePath);
            return data;
        }

        public string ReadAllText(string relativePath) => Encoding.UTF8.GetString(ReadAllBytes(relativePath));

        public Stream OpenRead(string relativePath) => new MemoryStream(ReadAllBytes(relativePath), writable: false);

        public string ResolveAssetPath(string relativePath)
        {
            if (!TryNormalizeToRelativePath(relativePath, out string rel))
                throw new InvalidOperationException($"Invalid path: '{relativePath}'");
            return "mem://" + rel;
        }

        public bool TryNormalizeToRelativePath(string? pathOrVirtualPath, out string relativePath)
        {
            relativePath = string.Empty;
            if (string.IsNullOrWhiteSpace(pathOrVirtualPath))
                return false;

            string s = pathOrVirtualPath.Trim();
            if (s.StartsWith("mem://", StringComparison.OrdinalIgnoreCase))
                s = s["mem://".Length..];
            else if (s.Contains("://", StringComparison.Ordinal) || Path.IsPathRooted(s))
                return false;

            string norm = MuteProjectFileOperations.NormalizeRelativePath(s);
            if (string.IsNullOrEmpty(norm) || norm.Split('/').Any(seg => seg is "." or ".."))
                return false;

            relativePath = norm;
            return true;
        }

        public void Dispose() { }
    }

    [Fact]
    public void RendererTextureCache_CanonicalizesEquivalentProviderPaths_PreventingDuplicateGpuHandlesAndMissedInvalidations()
    {
        string tempDir = CreateTempDir("tex_canon");
        string projDir = Path.Combine(tempDir, "proj");
        string mpakPath = Path.Combine(tempDir, "canon.mpak");
        try
        {
            var proj = MuteProject.CreateNew(projDir, "Canonical Key Test");
            File.WriteAllBytes(Path.Combine(proj.BackgroundsDirectory, "room.png"), CreateStaticPngBytes(8, 8, new Rgba32(44, 55, 66, 255)));
            proj.RefreshAssetRegistry();
            MuteArchivePacker.PackProject(proj, mpakPath);
            TryDeleteDir(projDir);

            var backend = new FakeTextureBackend();
            using var provider = MpakMuteAssetProvider.Open(mpakPath, proj.Settings.ArchivePassphrase);
            var cache = new MuteRendererTextureCache<int>(backend, assetProvider: provider);

            Assert.True(cache.TryGetOrLoadTexture("assets/bg/room.png", out var tex1));
            Assert.True(cache.TryGetOrLoadTexture("mpak://assets/bg/room.png", out var tex2));
            Assert.True(cache.TryGetOrLoadTexture(@"assets\bg\room.png", out var tex3));

            Assert.Equal(1, backend.CreateCount);
            Assert.Equal(1, cache.CachedCount);
            Assert.Equal(tex1.TextureRef, tex2.TextureRef);
            Assert.Equal(tex1.TextureRef, tex3.TextureRef);

            // Invalidation via backslash relative path retires the single canonical entry
            cache.InvalidateTexture(@"assets\bg\room.png");
            Assert.Single(backend.RetiredHandles);
            Assert.Equal(0, cache.CachedCount);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void MuteAudioService_CrossArchiveSameBgmKeyAndLength_TriggersSwitchAndEvictsStaleProvider()
    {
        string tempDir = CreateTempDir("audio_xarch");
        string dirA = Path.Combine(tempDir, "projA");
        string dirB = Path.Combine(tempDir, "projB");
        string mpakA = Path.Combine(tempDir, "a.mpak");
        string mpakB = Path.Combine(tempDir, "b.mpak");
        try
        {
            var projA = MuteProject.LoadOrCreate(dirA);
            var projB = MuteProject.LoadOrCreate(dirB);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(projA);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(projB);

            MuteArchivePacker.PackProject(projA, mpakA);
            MuteArchivePacker.PackProject(projB, mpakB);

            // Equalize archive timestamps so only provider identity differentiates them
            var sharedUtc = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(mpakA, sharedUtc);
            File.SetLastWriteTimeUtc(mpakB, sharedUtc);

            TryDeleteDir(dirA);
            TryDeleteDir(dirB);

            using var provA = MpakMuteAssetProvider.Open(mpakA, projA.Settings.ArchivePassphrase);
            using var provB = MpakMuteAssetProvider.Open(mpakB, projB.Settings.ArchivePassphrase);
            var mpakProjA = MuteProject.LoadFromAssetProvider(provA);
            var mpakProjB = MuteProject.LoadFromAssetProvider(provB);

            using var audio = new MuteAudioService(enableHardwareAudio: false);
            audio.SyncStageAudio(mpakProjA, desiredBgmKey: "rain_loop", triggerSfxKey: null);
            Assert.True(audio.IsBgmPlaying);
            Assert.Equal(1, audio.BgmSwitchCount);

            // Switching to a second archive project with the exact same BGM key, file length, and timestamp must trigger a BGM switch
            audio.SyncStageAudio(mpakProjB, desiredBgmKey: "rain_loop", triggerSfxKey: null);
            Assert.True(audio.IsBgmPlaying);
            Assert.Equal(2, audio.BgmSwitchCount);

            // PruneStaleCache against projA while playing projB must detect provider mismatch and stop stale BGM
            audio.PruneStaleCache(mpakProjA);
            Assert.False(audio.IsBgmPlaying);
            Assert.Null(audio.CurrentBgmKey);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void MpakWrongPassphraseOrCorruptScript_PropagatesInvalidDataException_WhileMalformedJsonSetsLastLoadError()
    {
        string tempDir = CreateTempDir("mpak_errprop");
        string projDir = Path.Combine(tempDir, "proj");
        string mpakPath = Path.Combine(tempDir, "valid.mpak");
        string badJsonDir = Path.Combine(tempDir, "badjson");
        string badJsonMpak = Path.Combine(tempDir, "badjson.mpak");
        try
        {
            var proj = MuteProject.CreateNew(projDir, "Error Propagation");
            MuteArchivePacker.PackProject(proj, mpakPath);

            // 1. Wrong passphrase propagates InvalidDataException during LoadFromAssetProvider
            using (var wrongKeyProv = MpakMuteAssetProvider.Open(mpakPath, "definitely-wrong-passphrase"))
            {
                Assert.Throws<InvalidDataException>(() => MuteProject.LoadFromAssetProvider(wrongKeyProv));
            }

            // 2. Corrupt ONLY scripts/main.mscript payload while keeping project.mute.json valid:
            //    LoadFromAssetProvider succeeds, then MuteProjectScriptIndex.Build propagates InvalidDataException (never silently substitutes empty lines)
            string corruptScriptMpak = Path.Combine(tempDir, "corrupt_script.mpak");
            File.Copy(mpakPath, corruptScriptMpak, overwrite: true);
            MutePackedEntryHeader scriptHeader;
            using (var inspect = MuteArchiveReader.Open(corruptScriptMpak, proj.Settings.ArchivePassphrase))
            {
                Assert.True(inspect.TryGetEntry("scripts/main.mscript", out scriptHeader));
            }

            byte[] rawArchive = File.ReadAllBytes(corruptScriptMpak);
            for (int i = 0; i < Math.Min(8, scriptHeader.CompressedLength); i++)
                rawArchive[scriptHeader.Offset + i] ^= 0xFF;
            File.WriteAllBytes(corruptScriptMpak, rawArchive);

            using (var corruptProv = MpakMuteAssetProvider.Open(corruptScriptMpak, proj.Settings.ArchivePassphrase))
            {
                var loadedProj = MuteProject.LoadFromAssetProvider(corruptProv);
                Assert.Throws<InvalidDataException>(() => MuteProjectScriptIndex.Build(loadedProj));
            }

            // 3. Valid archive with malformed project.mute.json still sets LastLoadError non-throwing
            var badProj = MuteProject.CreateNew(badJsonDir, "BadJson");
            File.WriteAllText(badProj.ProjectFilePath, "{ broken json !!!");
            MuteArchivePacker.PackProject(badProj, badJsonMpak);

            using (var badJsonProv = MpakMuteAssetProvider.Open(badJsonMpak, badProj.Settings.ArchivePassphrase))
            {
                var loadedBad = MuteProject.LoadFromAssetProvider(badJsonProv);
                Assert.NotNull(loadedBad.LastLoadError);
            }
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void CustomNonDiskAssetProvider_ArchiveWriteGuards_TryGetDslInfo_AndSamePathRepackCacheIsolation()
    {
        string tempDir = CreateTempDir("vfs_guards");
        try
        {
            // 1. Custom non-disk IMuteAssetProvider with IsReadOnlyArchive == false loads with zero disk writes
            var memFiles = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
            {
                [MuteProject.ProjectFileName] = Encoding.UTF8.GetBytes("""
                    {
                      "title": "In-Memory VFS",
                      "entryScript": "scripts/main.mscript"
                    }
                    """),
                ["scripts/main.mscript"] = Encoding.UTF8.GetBytes("""
                    char mina = "Mina"
                    mina *expression.happy* "Loaded purely from memory!"
                    """),
                ["assets/sprites/mina/happy.png"] = CreateStaticPngBytes(4, 4, new Rgba32(10, 20, 30, 255))
            };

            using var memProvider = new InMemoryMutableAssetProvider("mem://nonexistent_root", memFiles);
            var memProject = MuteProject.LoadFromAssetProvider(memProvider);
            Assert.Equal("In-Memory VFS", memProject.Settings.Title);
            Assert.True(memProject.CharacterExpressions.ContainsKey("mina"));
            Assert.Contains("happy", memProject.CharacterExpressions["mina"]);

            // MuteProjectFileOperations.TryGetDslInfo works cleanly on virtual sprite paths
            var spriteEntry = memProject.Entries.Single(e => !e.IsDirectory && e.RelativePath == "assets/sprites/mina/happy.png");
            Assert.True(MuteProjectFileOperations.TryGetDslInfo(memProject, spriteEntry, out string bareToken, out string wrapped));
            Assert.Equal("show.mina expression.happy", bareToken);
            Assert.Equal("*show.mina expression.happy*", wrapped);

            var memIndex = MuteProjectScriptIndex.Build(memProject);
            Assert.Empty(memIndex.LintEntireProject());

            // 2. Archive write guards + MpakMuteAssetProvider drive-path rejection + same-path repack isolation
            string projDir = Path.Combine(tempDir, "disk_src");
            string mpakPath = Path.Combine(tempDir, "game.mpak");
            var diskProj = MuteProject.CreateNew(projDir, "Repack Guard");
            string scriptPath = Path.Combine(diskProj.ScriptsDirectory, "main.mscript");
            File.WriteAllText(scriptPath, "storyline \"alpha\" {\n  \"AAAA\"\n}\n");
            MuteArchivePacker.PackProject(diskProj, mpakPath);
            var fixedStamp = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(mpakPath, fixedStamp);

            MuteProjectScriptIndex index1;
            using (var prov1 = MpakMuteAssetProvider.Open(mpakPath, diskProj.Settings.ArchivePassphrase))
            {
                Assert.Throws<InvalidOperationException>(() => prov1.ResolveAssetPath("C:/x.txt"));
                Assert.Throws<InvalidOperationException>(() => prov1.ResolveAssetPath("/root.txt"));

                var archProj1 = MuteProject.LoadFromAssetProvider(prov1);
                Assert.Throws<InvalidOperationException>(() => archProj1.EnsureFolderStructure());
                Assert.Throws<InvalidOperationException>(() => archProj1.SaveProjectMetadata());
                Assert.Throws<InvalidOperationException>(() => archProj1.SaveAsNewProject(Path.Combine(tempDir, "dest")));
                Assert.Throws<InvalidOperationException>(() => archProj1.CopyExternalFileIntoProject(scriptPath));
                Assert.Throws<InvalidOperationException>(() => MuteArchivePacker.PackProject(archProj1, Path.Combine(tempDir, "repack.mpak")));

                index1 = MuteProjectScriptIndex.Build(archProj1);
                Assert.True(index1.Storylines.ContainsKey("alpha"));
            }

            // Overwrite game.mpak IN-PLACE with an equal-length script edit and identical timestamp
            File.WriteAllText(scriptPath, "storyline \"bravo\" {\n  \"BBBB\"\n}\n");
            MuteArchivePacker.PackProject(diskProj, mpakPath);
            File.SetLastWriteTimeUtc(mpakPath, fixedStamp);

            using (var prov2 = MpakMuteAssetProvider.Open(mpakPath, diskProj.Settings.ArchivePassphrase))
            {
                var archProj2 = MuteProject.LoadFromAssetProvider(prov2);
                var index2 = MuteProjectScriptIndex.Build(archProj2, previousIndex: index1);
                Assert.False(index2.Storylines.ContainsKey("alpha"));
                Assert.True(index2.Storylines.ContainsKey("bravo"));
            }
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void MuteImageDecoder_EnforcesMaxAnimationDecodedBytesCap_AcrossSeekableNonSeekableAndSpanOverloads()
    {
        // 8192 x 4096 RGBA32 = 128 MB/frame -> MaxAnimationDecodedBytes (256 MB) caps decoding at exactly 2 frames out of 3
        byte[] largeApngBytes;
        using (var img = new Image<Rgba32>(8192, 4096, new Rgba32(10, 20, 30, 255)))
        {
            img.Frames.RootFrame.Metadata.GetPngMetadata().FrameDelay = new Rational(1, 10); // 100ms
            using (var f2 = new Image<Rgba32>(8192, 4096, new Rgba32(40, 50, 60, 255)))
            {
                f2.Frames.RootFrame.Metadata.GetPngMetadata().FrameDelay = new Rational(1, 5); // 200ms
                img.Frames.AddFrame(f2.Frames.RootFrame);
            }
            using (var f3 = new Image<Rgba32>(8192, 4096, new Rgba32(70, 80, 90, 255)))
            {
                f3.Frames.RootFrame.Metadata.GetPngMetadata().FrameDelay = new Rational(3, 10); // 300ms (must be dropped by cap)
                img.Frames.AddFrame(f3.Frames.RootFrame);
            }

            using var ms = new MemoryStream();
            img.Save(ms, new PngEncoder
            {
                CompressionLevel = PngCompressionLevel.BestSpeed,
                FilterMethod = PngFilterMethod.None
            });
            largeApngBytes = ms.ToArray();
        }

        // 1. Seekable stream
        using (var seekable = new MemoryStream(largeApngBytes, writable: false))
        {
            Assert.True(MuteImageDecoder.TryDecodeImage(seekable, out var decoded));
            Assert.Equal(8192, decoded.Width);
            Assert.Equal(4096, decoded.Height);
            Assert.Equal(2, decoded.Frames.Length);
            Assert.Equal(300, decoded.TotalDurationMs);
            Assert.Equal((byte)10, decoded.Frames[0].Rgba[0]);
            Assert.Equal((byte)40, decoded.Frames[1].Rgba[0]);
        }

        // 2. Non-seekable stream
        using (var nonSeekable = new NonSeekableReadStream(largeApngBytes))
        {
            Assert.True(MuteImageDecoder.TryDecodeImage(nonSeekable, out var decoded));
            Assert.Equal(2, decoded.Frames.Length);
            Assert.Equal(300, decoded.TotalDurationMs);
        }

        // 3. ReadOnlySpan<byte>
        Assert.True(MuteImageDecoder.TryDecodeImage(largeApngBytes.AsSpan(), out var spanDecoded));
        Assert.Equal(2, spanDecoded.Frames.Length);
        Assert.Equal(300, spanDecoded.TotalDurationMs);
    }
}
