using Brutal.ImGuiApi;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Project;
using MuteEngine.Runtime.Rendering;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;

namespace MuteEngine.Tests;

public sealed class StreamImageAndTextureCacheVfsTests
{
    [Fact]
    public void MuteImageDecoder_StreamOffsetsSpanRgba32OddMipsDelayClamping_AndFrameIndexBoundaries()
    {
        // Arrange: animated 4x4 GIF (120ms, 80ms -> total 200ms) & static 6x4 PNG
        byte[] gifBytes = BuildAnimatedGifBytes(
            4,
            4,
            (new Rgba32(10, 20, 30, 255), 12),
            (new Rgba32(180, 40, 60, 255), 8));
        byte[] pngBytes = BuildSolidPngBytes(6, 4, new Rgba32(12, 34, 56, 255));

        byte[] prefix = "NOT_AN_IMAGE_HDR"u8.ToArray();
        Assert.Equal(16, prefix.Length);

        byte[] gifWithPrefix = CombinePrefixAndPayload(prefix, gifBytes);
        byte[] pngWithPrefix = CombinePrefixAndPayload(prefix, pngBytes);

        // Act & Assert: stream decoding from non-zero offset & EOF
        using (var gifMs = new MemoryStream(gifWithPrefix, writable: false))
        {
            gifMs.Position = 16;
            Assert.True(MuteImageDecoder.TryDecodeImage(gifMs, out var gifFromOffset));
            Assert.Equal(4, gifFromOffset.Width);
            Assert.Equal(4, gifFromOffset.Height);
            Assert.True(gifFromOffset.IsAnimated);
            Assert.Equal(2, gifFromOffset.Frames.Length);
            Assert.Equal(120, gifFromOffset.Frames[0].DelayMs);
            Assert.Equal(80, gifFromOffset.Frames[1].DelayMs);
            Assert.Equal(200, gifFromOffset.TotalDurationMs);
            Assert.Equal(10, gifFromOffset.Frames[0].Rgba[0]);
            Assert.Equal(180, gifFromOffset.Frames[1].Rgba[0]);

            // Seeking to EOF should fail cleanly
            gifMs.Position = gifMs.Length;
            Assert.False(MuteImageDecoder.TryDecodeImage(gifMs, out _));

            // Span overload parity against offset stream decode
            ReadOnlySpan<byte> gifSpan = gifBytes;
            Assert.True(MuteImageDecoder.TryDecodeImage(gifSpan, out var gifFromSpan));
            Assert.Equal(gifFromOffset.Width, gifFromSpan.Width);
            Assert.Equal(gifFromOffset.Height, gifFromSpan.Height);
            Assert.Equal(gifFromOffset.TotalDurationMs, gifFromSpan.TotalDurationMs);
            Assert.Equal(gifFromOffset.CumulativeEndMs, gifFromSpan.CumulativeEndMs);
            Assert.Equal(gifFromOffset.Frames.Length, gifFromSpan.Frames.Length);
            for (int i = 0; i < gifFromOffset.Frames.Length; i++)
            {
                Assert.Equal(gifFromOffset.Frames[i].DelayMs, gifFromSpan.Frames[i].DelayMs);
                Assert.Equal(gifFromOffset.Frames[i].Rgba, gifFromSpan.Frames[i].Rgba);
            }
        }

        // Null, write-only, empty span, and truncated magic guards
        Assert.False(MuteImageDecoder.TryDecodeImage((Stream?)null, out _));
        using (var writeOnly = new WriteOnlyStream())
        {
            Assert.False(MuteImageDecoder.TryDecodeImage(writeOnly, out _));
        }
        Assert.False(MuteImageDecoder.TryDecodeImage(ReadOnlySpan<byte>.Empty, out _));
        ReadOnlySpan<byte> truncatedPng = [0x89, 0x50, 0x4E];
        Assert.False(MuteImageDecoder.TryDecodeImage(truncatedPng, out _));

        // TryDecodeRgba32(Stream) from non-zero offset & empty stream
        using (var pngMs = new MemoryStream(pngWithPrefix, writable: false))
        {
            pngMs.Position = 16;
            Assert.True(MuteImageDecoder.TryDecodeRgba32(pngMs, out byte[] rgba, out int w, out int h));
            Assert.Equal(6, w);
            Assert.Equal(4, h);
            Assert.Equal(6 * 4 * 4, rgba.Length);
            Assert.Equal(12, rgba[0]);
            Assert.Equal(34, rgba[1]);
            Assert.Equal(56, rgba[2]);
            Assert.Equal(255, rgba[3]);
        }

        using (var emptyMs = new MemoryStream())
        {
            Assert.False(MuteImageDecoder.TryDecodeRgba32(emptyMs, out byte[] emptyRgba, out int ew, out int eh));
            Assert.Equal(0, ew);
            Assert.Equal(0, eh);
            Assert.Empty(emptyRgba);
        }

        // Minimum 1x1 & odd 3x5 mip chains
        var mip1x1 = MuteImageDecoder.BuildAlphaWeightedMipChain(new byte[4], 1, 1);
        Assert.Single(mip1x1);
        Assert.Equal((1, 1), (mip1x1[0].Width, mip1x1[0].Height));

        var mip3x5 = MuteImageDecoder.BuildAlphaWeightedMipChain(new byte[3 * 5 * 4], 3, 5);
        Assert.Equal(3, mip3x5.Count);
        Assert.Equal((3, 5), (mip3x5[0].Width, mip3x5[0].Height));
        Assert.Equal((1, 2), (mip3x5[1].Width, mip3x5[1].Height));
        Assert.Equal((1, 1), (mip3x5[2].Width, mip3x5[2].Height));

        // Sub-10ms / zero frame-delay clamping across GIF / APNG / WebP
        byte[] gifClampedBytes = BuildAnimatedGifBytes(
            4,
            4,
            (new Rgba32(10, 0, 0, 255), 0),
            (new Rgba32(20, 0, 0, 255), 1),
            (new Rgba32(30, 0, 0, 255), 2));
        Assert.True(MuteImageDecoder.TryDecodeImage((ReadOnlySpan<byte>)gifClampedBytes, out var gifClamped));
        Assert.Equal(new[] { 100, 100, 20 }, gifClamped.Frames.Select(f => f.DelayMs).ToArray());
        Assert.Equal(220, gifClamped.TotalDurationMs);

        byte[] apngClampedBytes = BuildAnimatedPngBytes(
            4,
            4,
            (new Rgba32(40, 0, 0, 255), new Rational(0u, 100u)),
            (new Rgba32(50, 0, 0, 255), new Rational(1u, 200u)),
            (new Rgba32(60, 0, 0, 255), new Rational(2u, 100u)));
        Assert.True(MuteImageDecoder.TryDecodeImage((ReadOnlySpan<byte>)apngClampedBytes, out var apngClamped));
        Assert.Equal(new[] { 100, 100, 20 }, apngClamped.Frames.Select(f => f.DelayMs).ToArray());
        Assert.Equal(220, apngClamped.TotalDurationMs);

        byte[] webpClampedBytes = BuildAnimatedWebpBytes(
            4,
            4,
            (CreateSolidRgba(4, 4, new Rgba32(70, 0, 0, 255)), 0u),
            (CreateSolidRgba(4, 4, new Rgba32(80, 0, 0, 255)), 10u),
            (CreateSolidRgba(4, 4, new Rgba32(90, 0, 0, 255)), 11u));
        Assert.True(MuteImageDecoder.TryDecodeImage((ReadOnlySpan<byte>)webpClampedBytes, out var webpClamped));
        Assert.Equal(new[] { 100, 100, 11 }, webpClamped.Frames.Select(f => f.DelayMs).ToArray());
        Assert.Equal(211, webpClamped.TotalDurationMs);

        // GetFrameIndexAt boundaries on [100, 200] ms (TotalDurationMs == 300)
        var boundaryImage = new MuteDecodedImage
        {
            Width = 2,
            Height = 2,
            Frames =
            [
                new MuteAnimationFrame(new byte[16], 100),
                new MuteAnimationFrame(new byte[16], 200)
            ],
            CumulativeEndMs = [100, 300],
            TotalDurationMs = 300
        };

        Assert.Equal(0, boundaryImage.GetFrameIndexAt(0));
        Assert.Equal(0, boundaryImage.GetFrameIndexAt(99));
        Assert.Equal(1, boundaryImage.GetFrameIndexAt(100));
        Assert.Equal(1, boundaryImage.GetFrameIndexAt(299));
        Assert.Equal(0, boundaryImage.GetFrameIndexAt(300));
        Assert.Equal(1, boundaryImage.GetFrameIndexAt(-1));
        int expectedMaxLongFrame = (long.MaxValue % 300) < 100 ? 0 : 1;
        Assert.Equal(expectedMaxLongFrame, boundaryImage.GetFrameIndexAt(long.MaxValue));
    }

    [Fact]
    public void RendererTextureCache_DiskAssetProvider_PreservesHotReloadAndExternalFallback_WhileMpakSuppressesHotReload()
    {
        string tempRoot = CreateTempDir("mute_cache_disk_mpak");
        try
        {
            string projDir = Path.Combine(tempRoot, "proj");
            string outsidePng = Path.Combine(tempRoot, "outside.png");
            string mpakPath = Path.Combine(tempRoot, "game.mpak");

            var project = MuteProject.CreateNew(projDir, "DiskVsMpakTest");
            var writeUtc1 = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);

            string roomDiskPath = Path.Combine(project.BackgroundsDirectory, "room.png");
            Directory.CreateDirectory(Path.GetDirectoryName(roomDiskPath)!);
            File.WriteAllBytes(roomDiskPath, BuildSolidPngBytes(4, 4, new Rgba32(25, 50, 75, 255)));
            File.SetLastWriteTimeUtc(roomDiskPath, writeUtc1);

            File.WriteAllBytes(outsidePng, BuildSolidPngBytes(6, 6, new Rgba32(15, 30, 45, 255)));
            File.SetLastWriteTimeUtc(outsidePng, writeUtc1);

            project.RefreshAssetRegistry();
            MuteArchivePacker.PackProject(project, mpakPath);

            using var mpakProvider = MpakMuteAssetProvider.Open(mpakPath, project.Settings.ArchivePassphrase);
            using var diskProvider = new DiskMuteAssetProvider(projDir);

            var backend = new FakeTextureBackend();
            long nowMs = 10_000;
            int customDecoderCalls = 0;
            string projDirPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projDir)) + Path.DirectorySeparatorChar;

            MuteTryDecodeImage customDecoder = (string fullPath, out MuteDecodedImage decoded) =>
            {
                customDecoderCalls++;
                if (Path.GetFullPath(fullPath).StartsWith(projDirPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    decoded = null!;
                    return false;
                }
                return MuteImageDecoder.TryDecodeImage(fullPath, out decoded);
            };

            var cache = new MuteRendererTextureCache<int>(
                backend,
                clockMs: () => nowMs,
                imageDecoder: customDecoder,
                assetProvider: diskProvider);

            // Load project asset via DiskMuteAssetProvider (bypasses customDecoder)
            string roomPath = diskProvider.ResolveAssetPath("assets/bg/room.png");
            Assert.True(cache.TryGetOrLoadTexture(roomPath, out var tex1));
            Assert.Equal(4, tex1.Width);
            Assert.Equal(4, tex1.Height);
            Assert.Equal(0, customDecoderCalls);
            Assert.Equal(1, backend.CreateCount);

            // Idempotent SetAssetProvider(same ref)
            cache.SetAssetProvider(diskProvider);
            Assert.Empty(backend.RetiredHandles);
            Assert.Equal(1, backend.CreateCount);

            // Rewrite room.png as 8x8 with newer timestamp and advance past hot-reload interval
            File.WriteAllBytes(roomPath, BuildSolidPngBytes(8, 8, new Rgba32(90, 120, 150, 255)));
            File.SetLastWriteTimeUtc(roomPath, writeUtc1.AddSeconds(10));
            nowMs += MuteRendererTextureCache<int>.HotReloadCheckIntervalMs;

            Assert.True(cache.TryGetOrLoadTexture(roomPath, out var tex2));
            Assert.Equal(8, tex2.Width);
            Assert.Equal(8, tex2.Height);
            Assert.NotEqual(tex1.TextureRef, tex2.TextureRef);
            Assert.Single(backend.RetiredHandles);

            // Non-archive provider falls back cleanly to customDecoder for external paths
            Assert.True(cache.TryGetOrLoadTexture(outsidePng, out var texOutside));
            Assert.Equal(6, texOutside.Width);
            Assert.Equal(6, texOutside.Height);
            Assert.Equal(1, customDecoderCalls);
            Assert.Equal(2, cache.CachedCount);

            // Switch to MpakMuteAssetProvider: retires both disk handles
            cache.SetAssetProvider(mpakProvider, clearFileCache: true);
            Assert.Equal(3, backend.RetiredHandles.Count);
            Assert.Equal(0, cache.CachedCount);

            string mpakRoom = mpakProvider.ResolveAssetPath("assets/bg/room.png");
            Assert.True(cache.TryGetOrLoadTexture(mpakRoom, out var texMpak));
            Assert.Equal(4, texMpak.Width);
            Assert.Equal(4, texMpak.Height);
            int createsAfterMpakLoad = backend.CreateCount;

            // Advance 10x hot-reload interval: immutable archive suppresses re-stat/retire/recreate
            nowMs += MuteRendererTextureCache<int>.HotReloadCheckIntervalMs * 10;
            Assert.True(cache.TryGetOrLoadTexture(mpakRoom, out _));
            Assert.Equal(3, backend.RetiredHandles.Count);
            Assert.Equal(createsAfterMpakLoad, backend.CreateCount);

            // Relative backslash path normalizes to "mpak://assets/bg/room.png" and retires exact handle
            cache.InvalidateTexture("assets\\bg\\room.png");
            Assert.Equal(4, backend.RetiredHandles.Count);
            Assert.Equal(0, cache.CachedCount);
        }
        finally
        {
            TryDeleteTempDir(tempRoot);
        }
    }

    [Fact]
    public void RendererTextureCache_MidFrameDeferral_ArchiveToArchiveHotswap_AndShutdownLifecycle()
    {
        string tempRoot = CreateTempDir("mute_cache_lifecycle");
        try
        {
            string projDirA = Path.Combine(tempRoot, "projA");
            string projDirB = Path.Combine(tempRoot, "projB");
            string mpakAPath = Path.Combine(tempRoot, "a.mpak");
            string mpakBPath = Path.Combine(tempRoot, "b.mpak");

            var projA = MuteProject.CreateNew(projDirA, "ProjA");
            string skyAPath = Path.Combine(projA.BackgroundsDirectory, "sky.png");
            Directory.CreateDirectory(Path.GetDirectoryName(skyAPath)!);
            File.WriteAllBytes(skyAPath, BuildSolidPngBytes(4, 4, new Rgba32(20, 0, 0, 255)));

            string blinkPath = Path.Combine(projA.SpritesDirectory, "mina", "blink.webp");
            Directory.CreateDirectory(Path.GetDirectoryName(blinkPath)!);
            File.WriteAllBytes(
                blinkPath,
                BuildAnimatedWebpBytes(
                    4,
                    4,
                    (CreateSolidRgba(4, 4, new Rgba32(10, 0, 0, 255)), 100u),
                    (CreateSolidRgba(4, 4, new Rgba32(110, 0, 0, 255)), 100u)));
            projA.RefreshAssetRegistry();
            MuteArchivePacker.PackProject(projA, mpakAPath);

            var projB = MuteProject.CreateNew(projDirB, "ProjB");
            string skyBPath = Path.Combine(projB.BackgroundsDirectory, "sky.png");
            Directory.CreateDirectory(Path.GetDirectoryName(skyBPath)!);
            File.WriteAllBytes(skyBPath, BuildSolidPngBytes(8, 8, new Rgba32(220, 0, 0, 255)));
            projB.RefreshAssetRegistry();
            MuteArchivePacker.PackProject(projB, mpakBPath);

            // Delete disk source directories to prove pure-archive serving
            Directory.Delete(projDirA, recursive: true);
            Directory.Delete(projDirB, recursive: true);

            using var mpakProviderA = MpakMuteAssetProvider.Open(mpakAPath, projA.Settings.ArchivePassphrase);
            using var mpakProviderB = MpakMuteAssetProvider.Open(mpakBPath, projB.Settings.ArchivePassphrase);

            var backend = new FakeTextureBackend();
            long nowMs = 5_000;
            var cache = new MuteRendererTextureCache<int>(
                backend,
                clockMs: () => nowMs,
                assetProvider: mpakProviderA);

            // Create dynamic texture + load sky.png & animated blink.webp
            Assert.True(cache.TryUpdateDynamicTexture("hud", 2, 2, new byte[2 * 2 * 4], out _));
            int hudHandle = backend.CreatedDynamicHandles[0];

            Assert.True(cache.TryGetOrLoadTexture("mpak://assets/bg/sky.png", out var skyA));
            Assert.Equal(4, skyA.Width);
            Assert.Equal(4, skyA.Height);
            Assert.Equal(20, backend.LastUploadedFrame0R);
            int skyAHandle = backend.CreatedFileHandles[0];

            Assert.True(cache.TryGetOrLoadTexture("mpak://assets/sprites/mina/blink.webp", out var blinkA));
            Assert.True(blinkA.IsAnimated);
            Assert.Equal(10, backend.LastUploadedFrame0R);
            int blinkAHandle = backend.CreatedFileHandles[1];
            Assert.Equal(3, cache.CachedCount);

            // Advance 120ms -> frame 1 (R=110) uploaded
            nowMs += 120;
            Assert.True(cache.TryGetOrLoadTexture("mpak://assets/sprites/mina/blink.webp", out _));
            Assert.Equal(110, backend.LastUploadedFrame0R);
            Assert.Equal(1, backend.MipUpdateCount);

            // Mid-frame invalidation + prune must defer retirement
            cache.IsBuildingRenderFrame = true;
            cache.InvalidateTexture("assets/sprites/mina/blink.webp");
            cache.PruneStaleFileTextures();
            Assert.Empty(backend.RetiredHandles);
            Assert.True(cache.HasPendingStaleFilePrune);
            Assert.Equal(3, cache.CachedCount);

            // Execute deferred prune with gpuAlreadyIdle=true -> ONLY blink.webp retires
            cache.IsBuildingRenderFrame = false;
            cache.ExecutePendingStaleFilePrune(gpuAlreadyIdle: true);
            Assert.False(cache.HasPendingStaleFilePrune);
            Assert.Equal(new[] { blinkAHandle }, backend.RetiredHandles);
            Assert.Single(backend.RetireBatches);
            Assert.Equal((false, true), backend.RetireBatches[0]);
            Assert.Single(backend.RetireCalls);
            Assert.Equal((blinkAHandle, false, true), backend.RetireCalls[0]);
            Assert.Equal(2, cache.CachedCount);

            // Reloading blink.webp recreates a fresh handle at frame 0 (R=10)
            Assert.True(cache.TryGetOrLoadTexture("mpak://assets/sprites/mina/blink.webp", out _));
            int blinkA2Handle = backend.CreatedFileHandles[2];
            Assert.NotEqual(blinkAHandle, blinkA2Handle);
            Assert.Equal(10, backend.LastUploadedFrame0R);
            Assert.Equal(3, cache.CachedCount);

            // Archive-to-archive hotswap retires both mpakA file textures while keeping "__dyn__:hud"
            cache.SetAssetProvider(mpakProviderB);
            Assert.Equal(3, backend.RetiredHandles.Count);
            Assert.Contains(skyAHandle, backend.RetiredHandles);
            Assert.Contains(blinkA2Handle, backend.RetiredHandles);
            Assert.DoesNotContain(hudHandle, backend.RetiredHandles);
            Assert.Equal(1, cache.CachedCount);

            Assert.True(cache.TryGetOrLoadTexture("mpak://assets/bg/sky.png", out var skyB));
            Assert.Equal(8, skyB.Width);
            Assert.Equal(8, skyB.Height);
            Assert.Equal(220, backend.LastUploadedFrame0R);
            int skyBHandle = backend.CreatedFileHandles[3];
            Assert.Equal(2, cache.CachedCount);

            // Shutdown lifecycle retires all remaining textures (both file and dynamic)
            cache.ClearAllTextures(gpuAlreadyIdle: true);
            Assert.Equal(5, backend.RetiredHandles.Count);
            Assert.Contains(hudHandle, backend.RetiredHandles);
            Assert.Contains(skyBHandle, backend.RetiredHandles);
            Assert.Equal((false, true), backend.RetireBatches[^1]);
            Assert.Equal((false, true), (backend.RetireCalls[^1].IsBuildingRenderFrame, backend.RetireCalls[^1].GpuAlreadyIdle));
            Assert.Equal(0, cache.CachedCount);
        }
        finally
        {
            TryDeleteTempDir(tempRoot);
        }
    }

    [Fact]
    public void MuteImageDecoder_AndTextureCache_MicroSoak_PreservesOddMipParityAndModuloWrapStability()
    {
        string tempRoot = CreateTempDir("mute_soak_odd_mip");
        try
        {
            const int width = 13;
            const int height = 11;
            int[] delaysMs = [30, 50, 70, 90, 40, 60, 80];
            const int totalDurationMs = 420;

            var rng = new Random(4242);
            var rawFrames = new (byte[] Rgba, uint DelayMs)[delaysMs.Length];
            for (int f = 0; f < delaysMs.Length; f++)
            {
                byte[] rgba = new byte[width * height * 4];
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        int idx = (y * width + x) * 4;
                        byte r = (byte)rng.Next(1, 256);
                        byte g = (byte)rng.Next(1, 256);
                        byte b = (byte)rng.Next(1, 256);
                        byte a;
                        if (x < 5)
                        {
                            a = 255;
                        }
                        else if (x < 9)
                        {
                            // Keep cumulative alpha under 255 even if composited over prior frames
                            a = (byte)rng.Next(1, 25);
                        }
                        else
                        {
                            a = 0;
                        }

                        rgba[idx] = r;
                        rgba[idx + 1] = g;
                        rgba[idx + 2] = b;
                        rgba[idx + 3] = a;
                    }
                }
                rawFrames[f] = (rgba, (uint)delaysMs[f]);
            }

            string projDir = Path.Combine(tempRoot, "proj");
            string mpakPath = Path.Combine(tempRoot, "soak.mpak");
            var project = MuteProject.CreateNew(projDir, "SoakProj");
            string animDiskPath = Path.Combine(project.SpritesDirectory, "soak", "anim.webp");
            Directory.CreateDirectory(Path.GetDirectoryName(animDiskPath)!);
            File.WriteAllBytes(animDiskPath, BuildAnimatedWebpBytes(width, height, rawFrames));
            project.RefreshAssetRegistry();
            MuteArchivePacker.PackProject(project, mpakPath);

            Directory.Delete(projDir, recursive: true);

            using var mpakProvider = MpakMuteAssetProvider.Open(mpakPath, project.Settings.ArchivePassphrase);
            byte[] entryBytes = mpakProvider.ReadAllBytes("assets/sprites/soak/anim.webp");

            Assert.True(MuteImageDecoder.TryDecodeImage((ReadOnlySpan<byte>)entryBytes, out var oracle));
            Assert.Equal(width, oracle.Width);
            Assert.Equal(height, oracle.Height);
            Assert.Equal(delaysMs.Length, oracle.Frames.Length);
            Assert.Equal(totalDurationMs, oracle.TotalDurationMs);

            // Verify every decoded oracle frame contains opaque, translucent, and transparent pixels
            for (int f = 0; f < oracle.Frames.Length; f++)
            {
                byte[] frameRgba = oracle.Frames[f].Rgba;
                bool hasOpaque = false;
                bool hasTranslucent = false;
                bool hasTransparent = false;
                for (int p = 3; p < frameRgba.Length; p += 4)
                {
                    byte a = frameRgba[p];
                    if (a == 255) hasOpaque = true;
                    else if (a == 0) hasTransparent = true;
                    else hasTranslucent = true;
                }
                Assert.True(hasOpaque);
                Assert.True(hasTranslucent);
                Assert.True(hasTransparent);
            }

            var oracleMips = new List<MuteMipLevel>[oracle.Frames.Length];
            for (int f = 0; f < oracle.Frames.Length; f++)
            {
                oracleMips[f] = MuteImageDecoder.BuildAlphaWeightedMipChain(oracle.Frames[f].Rgba, width, height);
            }

            var backend = new FakeTextureBackend();
            long nowMs = 1000;
            const long originMs = 1000;
            var cache = new MuteRendererTextureCache<int>(
                backend,
                clockMs: () => nowMs,
                assetProvider: mpakProvider);

            string animVirtualPath = mpakProvider.ResolveAssetPath("assets/sprites/soak/anim.webp");
            Assert.True(cache.TryGetOrLoadTexture(animVirtualPath, out _));
            Assert.Equal(1, backend.CreateCount);
            AssertOddMipParity(backend.LastUploadedMipChain!, oracleMips[0]);

            int currentFrame = 0;
            int prevMipUpdateCount = backend.MipUpdateCount;

            for (int tick = 1; tick <= 1200; tick++)
            {
                nowMs += 16;
                Assert.True(cache.TryGetOrLoadTexture(animVirtualPath, out _));
                Assert.Equal(1, backend.CreateCount);

                int expectedFrame = oracle.GetFrameIndexAt(nowMs - originMs);
                if (expectedFrame != currentFrame)
                {
                    Assert.Equal(prevMipUpdateCount + 1, backend.MipUpdateCount);
                    AssertOddMipParity(backend.LastUploadedMipChain!, oracleMips[expectedFrame]);
                    currentFrame = expectedFrame;
                    prevMipUpdateCount = backend.MipUpdateCount;
                }
                else
                {
                    Assert.Equal(prevMipUpdateCount, backend.MipUpdateCount);
                }
            }

            Assert.Equal(1, backend.CreateCount);
            Assert.Empty(backend.RetiredHandles);
            Assert.True(backend.MipUpdateCount > 45 * 6);

            // Direct boundary, negative, and > int.MaxValue long probes vs independent reference formula
            long[] probes =
            [
                0, 30, 80, 150, 240, 280, 340, 420,
                -1, -420, -421,
                (long)int.MaxValue + 1,
                10_000_000_000L + 150
            ];

            foreach (long probeMs in probes)
            {
                int expected = ReferenceFrameAt(probeMs, delaysMs, totalDurationMs);
                Assert.Equal(expected, oracle.GetFrameIndexAt(probeMs));
            }
        }
        finally
        {
            TryDeleteTempDir(tempRoot);
        }
    }

    private static int ReferenceFrameAt(long elapsedMs, int[] delaysMs, int totalDurationMs)
    {
        long mod = elapsedMs % totalDurationMs;
        if (mod < 0)
            mod += totalDurationMs;

        long cumulative = 0;
        for (int i = 0; i < delaysMs.Length; i++)
        {
            cumulative += delaysMs[i];
            if (mod < cumulative)
                return i;
        }
        return delaysMs.Length - 1;
    }

    private static void AssertOddMipParity(MipLevelSnapshot[] actual, List<MuteMipLevel> expected)
    {
        (int W, int H)[] expectedDims = [(13, 11), (6, 5), (3, 2), (1, 1)];
        Assert.Equal(expectedDims.Length, expected.Count);
        Assert.Equal(expected.Count, actual.Length);

        for (int level = 0; level < expected.Count; level++)
        {
            Assert.Equal(expectedDims[level].W, actual[level].Width);
            Assert.Equal(expectedDims[level].H, actual[level].Height);
            Assert.Equal(expected[level].Width, actual[level].Width);
            Assert.Equal(expected[level].Height, actual[level].Height);
            Assert.Equal(expected[level].Rgba, actual[level].Rgba);
        }
    }

    private static byte[] CombinePrefixAndPayload(byte[] prefix, byte[] payload)
    {
        byte[] combined = new byte[prefix.Length + payload.Length];
        Buffer.BlockCopy(prefix, 0, combined, 0, prefix.Length);
        Buffer.BlockCopy(payload, 0, combined, prefix.Length, payload.Length);
        return combined;
    }

    private static byte[] CreateSolidRgba(int width, int height, Rgba32 color)
    {
        byte[] rgba = new byte[width * height * 4];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = color.R;
            rgba[i + 1] = color.G;
            rgba[i + 2] = color.B;
            rgba[i + 3] = color.A;
        }
        return rgba;
    }

    private static byte[] BuildSolidPngBytes(int width, int height, Rgba32 color)
    {
        byte[] rgba = CreateSolidRgba(width, height, color);
        using var img = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var ms = new MemoryStream();
        img.Save(ms, new PngEncoder
        {
            ColorType = PngColorType.RgbWithAlpha,
            CompressionLevel = PngCompressionLevel.BestSpeed
        });
        return ms.ToArray();
    }

    private static byte[] BuildAnimatedGifBytes(
        int width,
        int height,
        params (Rgba32 Color, int DelayCentiseconds)[] frames)
    {
        using var img = Image.LoadPixelData<Rgba32>(CreateSolidRgba(width, height, frames[0].Color), width, height);
        img.Frames[0].Metadata.GetGifMetadata().FrameDelay = frames[0].DelayCentiseconds;

        for (int i = 1; i < frames.Length; i++)
        {
            using var next = Image.LoadPixelData<Rgba32>(CreateSolidRgba(width, height, frames[i].Color), width, height);
            img.Frames.AddFrame(next.Frames.RootFrame);
            img.Frames[i].Metadata.GetGifMetadata().FrameDelay = frames[i].DelayCentiseconds;
        }

        using var ms = new MemoryStream();
        img.Save(ms, new GifEncoder());
        return ms.ToArray();
    }

    private static byte[] BuildAnimatedPngBytes(
        int width,
        int height,
        params (Rgba32 Color, Rational Delay)[] frames)
    {
        using var img = Image.LoadPixelData<Rgba32>(CreateSolidRgba(width, height, frames[0].Color), width, height);
        img.Frames[0].Metadata.GetPngMetadata().FrameDelay = frames[0].Delay;

        for (int i = 1; i < frames.Length; i++)
        {
            using var next = Image.LoadPixelData<Rgba32>(CreateSolidRgba(width, height, frames[i].Color), width, height);
            img.Frames.AddFrame(next.Frames.RootFrame);
            img.Frames[i].Metadata.GetPngMetadata().FrameDelay = frames[i].Delay;
        }

        using var ms = new MemoryStream();
        img.Save(ms, new PngEncoder
        {
            ColorType = PngColorType.RgbWithAlpha,
            CompressionLevel = PngCompressionLevel.BestSpeed
        });
        return ms.ToArray();
    }

    private static byte[] BuildAnimatedWebpBytes(
        int width,
        int height,
        params (byte[] Rgba, uint DelayMs)[] frames)
    {
        using var img = Image.LoadPixelData<Rgba32>(frames[0].Rgba, width, height);
        img.Frames[0].Metadata.GetWebpMetadata().FrameDelay = frames[0].DelayMs;

        for (int i = 1; i < frames.Length; i++)
        {
            using var next = Image.LoadPixelData<Rgba32>(frames[i].Rgba, width, height);
            img.Frames.AddFrame(next.Frames.RootFrame);
            img.Frames[i].Metadata.GetWebpMetadata().FrameDelay = frames[i].DelayMs;
        }

        using var ms = new MemoryStream();
        img.Save(ms, new WebpEncoder
        {
            FileFormat = WebpFileFormatType.Lossless
        });
        return ms.ToArray();
    }

    private static string CreateTempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteTempDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup errors
        }
    }

    private sealed record MipLevelSnapshot(int Width, int Height, byte[] Rgba);

    private sealed class FakeTextureBackend : IMuteTextureCacheBackend<int>
    {
        private int _nextHandle = 1;

        public int CreateCount { get; private set; }
        public int DynamicCreateCount { get; private set; }
        public int MipUpdateCount { get; private set; }
        public byte LastUploadedFrame0R { get; private set; }
        public List<int> CreatedFileHandles { get; } = new();
        public List<int> CreatedDynamicHandles { get; } = new();
        public List<int> RetiredHandles { get; } = new();
        public List<(bool IsBuildingRenderFrame, bool GpuAlreadyIdle)> RetireBatches { get; } = new();
        public List<(int Handle, bool IsBuildingRenderFrame, bool GpuAlreadyIdle)> RetireCalls { get; } = new();
        public List<MipLevelSnapshot[]> UploadedMipSnapshots { get; } = new();
        public MipLevelSnapshot[]? LastUploadedMipChain =>
            UploadedMipSnapshots.Count > 0 ? UploadedMipSnapshots[^1] : null;

        public bool TryCreateFileTexture(
            IReadOnlyList<MuteMipLevel> mipChain,
            out int handle,
            out ImTextureRef textureRef)
        {
            handle = _nextHandle++;
            textureRef = new ImTextureRef { _TexID = new ImTextureID((nint)handle) };
            CreateCount++;
            CreatedFileHandles.Add(handle);
            RecordMipSnapshot(mipChain);
            return true;
        }

        public void UpdateFileTextureMipChain(int handle, IReadOnlyList<MuteMipLevel> mipChain)
        {
            MipUpdateCount++;
            RecordMipSnapshot(mipChain);
        }

        public bool TryCreateDynamicTexture(
            int width,
            int height,
            ReadOnlySpan<byte> rgbaPixels,
            out int handle,
            out ImTextureRef textureRef)
        {
            handle = _nextHandle++;
            textureRef = new ImTextureRef { _TexID = new ImTextureID((nint)handle) };
            DynamicCreateCount++;
            CreatedDynamicHandles.Add(handle);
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

        public void OnBeforeRetireBatch(bool isBuildingRenderFrame, bool gpuAlreadyIdle)
        {
            RetireBatches.Add((isBuildingRenderFrame, gpuAlreadyIdle));
        }

        public void RetireTexture(int handle, bool isBuildingRenderFrame, bool gpuAlreadyIdle)
        {
            RetiredHandles.Add(handle);
            RetireCalls.Add((handle, isBuildingRenderFrame, gpuAlreadyIdle));
        }

        private void RecordMipSnapshot(IReadOnlyList<MuteMipLevel> mipChain)
        {
            var snapshot = new MipLevelSnapshot[mipChain.Count];
            for (int i = 0; i < mipChain.Count; i++)
            {
                var level = mipChain[i];
                snapshot[i] = new MipLevelSnapshot(level.Width, level.Height, (byte[])level.Rgba.Clone());
            }

            UploadedMipSnapshots.Add(snapshot);
            if (mipChain.Count > 0 && mipChain[0].Rgba.Length > 0)
            {
                LastUploadedFrame0R = mipChain[0].Rgba[0];
            }
        }
    }

    private sealed class WriteOnlyStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { }
    }
}
