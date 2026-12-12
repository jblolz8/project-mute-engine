using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Runtime.Rendering;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MuteEngine.Tests;

public sealed class RendererHostAndTextureCacheTests
{
    private readonly record struct DynamicRegionUploadCall(
        int Handle,
        int FullWidth,
        int FullHeight,
        int DirtyX,
        int DirtyY,
        int DirtyWidth,
        int DirtyHeight);

    private readonly record struct RetireCall(
        int Handle,
        bool IsBuildingRenderFrame,
        bool GpuAlreadyIdle);

    private sealed class FakeTextureCacheBackend : IMuteTextureCacheBackend<int>
    {
        private int _nextHandle = 100;

        public int CreateFileCount { get; private set; }
        public int CreateDynamicCount { get; private set; }
        public int BeforeRetireBatchCount { get; private set; }
        public bool LastBeforeRetireGpuAlreadyIdle { get; private set; }
        public bool LastBeforeRetireIsBuildingFrame { get; private set; }
        public List<(int Handle, int LevelCount, byte FirstPixelR, byte LastMipR)> FileMipUploads { get; } = [];
        public List<DynamicRegionUploadCall> DynamicRegionUploads { get; } = [];
        public List<RetireCall> RetireCalls { get; } = [];

        public bool TryCreateFileTexture(
            IReadOnlyList<MuteMipLevel> mipChain,
            out int handle,
            out ImTextureRef textureRef)
        {
            handle = ++_nextHandle;
            CreateFileCount++;
            textureRef = new ImTextureRef { _TexID = new ImTextureID(handle) };
            return true;
        }

        public void UpdateFileTextureMipChain(int handle, IReadOnlyList<MuteMipLevel> mipChain)
        {
            byte firstR = mipChain[0].Rgba[0];
            byte lastMipR = mipChain[^1].Rgba[0];
            FileMipUploads.Add((handle, mipChain.Count, firstR, lastMipR));
        }

        public bool TryCreateDynamicTexture(
            int width,
            int height,
            ReadOnlySpan<byte> rgbaPixels,
            out int handle,
            out ImTextureRef textureRef)
        {
            handle = ++_nextHandle;
            CreateDynamicCount++;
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
            DynamicRegionUploads.Add(new DynamicRegionUploadCall(
                handle,
                fullWidth,
                fullHeight,
                dirtyX,
                dirtyY,
                dirtyWidth,
                dirtyHeight));
        }

        public void OnBeforeRetireBatch(bool isBuildingRenderFrame, bool gpuAlreadyIdle)
        {
            BeforeRetireBatchCount++;
            LastBeforeRetireIsBuildingFrame = isBuildingRenderFrame;
            LastBeforeRetireGpuAlreadyIdle = gpuAlreadyIdle;
        }

        public void RetireTexture(int handle, bool isBuildingRenderFrame, bool gpuAlreadyIdle)
        {
            RetireCalls.Add(new RetireCall(handle, isBuildingRenderFrame, gpuAlreadyIdle));
        }
    }

    private static MuteDecodedImage CreateSolidDecodedImage(int width, int height, params (byte R, int DelayMs)[] frames)
    {
        var animFrames = new MuteAnimationFrame[frames.Length];
        var cumulativeEnd = new int[frames.Length];
        int totalMs = 0;

        for (int i = 0; i < frames.Length; i++)
        {
            byte[] rgba = new byte[width * height * 4];
            for (int p = 0; p < rgba.Length; p += 4)
            {
                rgba[p] = frames[i].R;
                rgba[p + 1] = 128;
                rgba[p + 2] = 64;
                rgba[p + 3] = 255;
            }

            int delay = frames.Length > 1 ? frames[i].DelayMs : 0;
            animFrames[i] = new MuteAnimationFrame(rgba, delay);
            totalMs += delay;
            cumulativeEnd[i] = totalMs;
        }

        return new MuteDecodedImage
        {
            Width = width,
            Height = height,
            Frames = animFrames,
            CumulativeEndMs = cumulativeEnd,
            TotalDurationMs = totalMs
        };
    }

    [Fact]
    public void FileTexture_CacheHit_HotReloadMtimeInvalidation_AndDeletedFileEviction()
    {
        long nowMs = 1000;
        var backend = new FakeTextureCacheBackend();
        var fileTimes = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase)
        {
            ["C:/proj/assets/bg/room.png"] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        int statCount = 0;
        int decodeCount = 0;

        var cache = new MuteRendererTextureCache<int>(
            backend,
            clockMs: () => nowMs,
            fileStatProvider: (string path, out DateTime mtime) =>
            {
                statCount++;
                return fileTimes.TryGetValue(path, out mtime);
            },
            imageDecoder: (string path, out MuteDecodedImage decoded) =>
            {
                decodeCount++;
                decoded = CreateSolidDecodedImage(8, 8, (42, 0));
                return true;
            });

        // 1. Initial load
        Assert.True(cache.TryGetOrLoadTexture("C:/proj/assets/bg/room.png", out var tex1));
        Assert.Equal(8, tex1.Width);
        Assert.Equal(8, tex1.Height);
        Assert.Equal(1, backend.CreateFileCount);
        Assert.Equal(1, decodeCount);
        Assert.Equal(1, statCount);
        Assert.Equal(1, cache.CachedCount);

        // 2. Cache hit strictly before HotReloadCheckIntervalMs (1500ms) — zero file stat calls
        nowMs = 1000 + MuteRendererTextureCache<int>.HotReloadCheckIntervalMs - 1;
        Assert.True(cache.TryGetOrLoadTexture("C:/proj/assets/bg/room.png", out var tex2));
        Assert.Equal(tex1.TextureRef, tex2.TextureRef);
        Assert.Equal(1, statCount);
        Assert.Equal(1, decodeCount);
        Assert.Empty(backend.RetireCalls);

        // 3. Exactly at HotReloadCheckIntervalMs with unchanged mtime — stats once, no retire/reload
        nowMs = 1000 + MuteRendererTextureCache<int>.HotReloadCheckIntervalMs;
        Assert.True(cache.TryGetOrLoadTexture("C:/proj/assets/bg/room.png", out var tex3));
        Assert.Equal(tex1.TextureRef, tex3.TextureRef);
        Assert.Equal(2, statCount);
        Assert.Equal(1, decodeCount);
        Assert.Empty(backend.RetireCalls);

        // 4. Before next hot-reload check window — zero extra stats
        nowMs += MuteRendererTextureCache<int>.HotReloadCheckIntervalMs - 1;
        Assert.True(cache.TryGetOrLoadTexture("C:/proj/assets/bg/room.png", out _));
        Assert.Equal(2, statCount);

        // 5. At next check window with changed mtime — retires old handle and reloads
        var updatedTime = new DateTime(2026, 1, 1, 0, 5, 0, DateTimeKind.Utc);
        fileTimes["C:/proj/assets/bg/room.png"] = updatedTime;
        nowMs += 1;
        Assert.True(cache.TryGetOrLoadTexture("C:/proj/assets/bg/room.png", out var tex4));
        Assert.NotEqual(tex1.TextureRef, tex4.TextureRef);
        Assert.Equal(updatedTime, tex4.LastWriteUtc);
        Assert.Equal(2, backend.CreateFileCount);
        Assert.Equal(2, decodeCount);
        Assert.Single(backend.RetireCalls);

        // 6. File deleted at next check window — retires handle and returns false
        fileTimes.Remove("C:/proj/assets/bg/room.png");
        nowMs += MuteRendererTextureCache<int>.HotReloadCheckIntervalMs;
        Assert.False(cache.TryGetOrLoadTexture("C:/proj/assets/bg/room.png", out _));
        Assert.Equal(2, backend.RetireCalls.Count);
        Assert.Equal(0, cache.CachedCount);
    }

    [Fact]
    public void AnimatedTexture_FrameAdvancement_InPlaceMipUpdate_AndRestartGapBoundary()
    {
        long nowMs = 5000;
        var backend = new FakeTextureCacheBackend();
        var mtime = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);

        var cache = new MuteRendererTextureCache<int>(
            backend,
            clockMs: () => nowMs,
            fileStatProvider: (string _, out DateTime dt) =>
            {
                dt = mtime;
                return true;
            },
            imageDecoder: (string _, out MuteDecodedImage decoded) =>
            {
                decoded = CreateSolidDecodedImage(4, 4, (10, 100), (100, 100), (200, 100));
                return true;
            });

        // Initial load uploads frame 0 via TryCreateFileTexture (no sub-image update yet)
        Assert.True(cache.TryGetOrLoadTexture("C:/proj/assets/sprites/blink.webp", out var tex));
        Assert.True(tex.IsAnimated);
        Assert.Equal(3, tex.FrameCount);
        Assert.Equal(300, tex.TotalDurationMs);
        Assert.Empty(backend.FileMipUploads);

        // +50ms: still on frame 0 — zero mip uploads
        nowMs = 5050;
        Assert.True(cache.TryGetOrLoadTexture("C:/proj/assets/sprites/blink.webp", out _));
        Assert.Empty(backend.FileMipUploads);

        // +120ms from origin (5120): advances to frame 1 -> updates all 3 mip levels in-place (4x4, 2x2, 1x1)
        nowMs = 5120;
        Assert.True(cache.TryGetOrLoadTexture("C:/proj/assets/sprites/blink.webp", out _));
        Assert.Single(backend.FileMipUploads);
        Assert.Equal(3, backend.FileMipUploads[0].LevelCount);
        Assert.Equal((byte)100, backend.FileMipUploads[0].FirstPixelR);
        Assert.Equal((byte)100, backend.FileMipUploads[0].LastMipR);

        // +220ms from origin (5220): advances to frame 2
        nowMs = 5220;
        Assert.True(cache.TryGetOrLoadTexture("C:/proj/assets/sprites/blink.webp", out _));
        Assert.Equal(2, backend.FileMipUploads.Count);
        Assert.Equal((byte)200, backend.FileMipUploads[1].FirstPixelR);
        Assert.Equal((byte)200, backend.FileMipUploads[1].LastMipR);

        // Exact boundary gap == AnimationRestartGapMs (250ms): must NOT restart origin.
        // Elapsed = 5470 - 5000 = 470ms -> 470 % 300 = 170ms -> frame 1 (R=100).
        nowMs = 5220 + MuteRendererTextureCache<int>.AnimationRestartGapMs;
        Assert.True(cache.TryGetOrLoadTexture("C:/proj/assets/sprites/blink.webp", out _));
        Assert.Equal(3, backend.FileMipUploads.Count);
        Assert.Equal((byte)100, backend.FileMipUploads[2].FirstPixelR);

        // Gap > AnimationRestartGapMs (251ms): resets AnimationOriginTickMs = nowMs -> restarts at frame 0 (R=10)!
        nowMs += MuteRendererTextureCache<int>.AnimationRestartGapMs + 1;
        Assert.True(cache.TryGetOrLoadTexture("C:/proj/assets/sprites/blink.webp", out _));
        Assert.Equal(4, backend.FileMipUploads.Count);
        Assert.Equal((byte)10, backend.FileMipUploads[3].FirstPixelR);
        Assert.Equal((byte)10, backend.FileMipUploads[3].LastMipR);
    }

    [Fact]
    public void DynamicTextureNamespace_IsIsolatedFromFileCache_Prune_ClearCache_AndClearAll()
    {
        long nowMs = 1000;
        var backend = new FakeTextureCacheBackend();
        var fileTimes = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase)
        {
            ["canvas_key"] = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc)
        };

        var cache = new MuteRendererTextureCache<int>(
            backend,
            clockMs: () => nowMs,
            fileStatProvider: (string path, out DateTime dt) => fileTimes.TryGetValue(path, out dt),
            imageDecoder: (string _, out MuteDecodedImage decoded) =>
            {
                decoded = CreateSolidDecodedImage(4, 4, (55, 0));
                return true;
            });

        byte[] dynPixels = new byte[4 * 4 * 4];
        Assert.True(cache.TryGetOrLoadTexture("canvas_key", out var fileTex));
        Assert.True(cache.TryUpdateDynamicTexture("canvas_key", 4, 4, dynPixels, out var dynTex));
        Assert.NotEqual(fileTex.TextureRef, dynTex.TextureRef);
        Assert.Equal(2, cache.CachedCount);

        // File lookup cannot probe or evict the "__dyn__:" namespace
        Assert.False(cache.TryGetOrLoadTexture(MuteRendererTextureCache<int>.DynamicTextureKeyPrefix + "canvas_key", out _));
        Assert.Empty(backend.RetireCalls);

        // PruneStaleFileTextures removes stale file texture, leaves dynamic texture untouched
        fileTimes.Remove("canvas_key");
        cache.PruneStaleFileTextures();
        Assert.Single(backend.RetireCalls);
        Assert.Equal((int)fileTex.TextureRef._TexID.Value, backend.RetireCalls[0].Handle);
        Assert.Equal(1, cache.CachedCount);

        // Reload file texture, then ClearTextureCache removes file texture only
        fileTimes["canvas_key"] = new DateTime(2026, 3, 1, 0, 1, 0, DateTimeKind.Utc);
        Assert.True(cache.TryGetOrLoadTexture("canvas_key", out var fileTex2));
        Assert.Equal(2, cache.CachedCount);

        cache.ClearTextureCache();
        Assert.Equal(2, backend.RetireCalls.Count);
        Assert.Equal((int)fileTex2.TextureRef._TexID.Value, backend.RetireCalls[1].Handle);
        Assert.Equal(1, cache.CachedCount);

        // RemoveDynamicTexture retires the dynamic texture; empty key is a safe no-op
        cache.RemoveDynamicTexture(string.Empty);
        Assert.Equal(1, cache.CachedCount);
        cache.RemoveDynamicTexture("canvas_key");
        Assert.Equal(3, backend.RetireCalls.Count);
        Assert.Equal((int)dynTex.TextureRef._TexID.Value, backend.RetireCalls[2].Handle);
        Assert.Equal(0, cache.CachedCount);

        // ClearAllTextures retires BOTH file and dynamic textures (shutdown cleanup)
        Assert.True(cache.TryGetOrLoadTexture("canvas_key", out _));
        Assert.True(cache.TryUpdateDynamicTexture("preset_preview", 4, 4, dynPixels, out _));
        Assert.Equal(2, cache.CachedCount);

        cache.ClearAllTextures(gpuAlreadyIdle: true);
        Assert.Equal(0, cache.CachedCount);
        Assert.Equal(5, backend.RetireCalls.Count);
        Assert.True(backend.RetireCalls[^1].GpuAlreadyIdle);
        Assert.True(backend.RetireCalls[^2].GpuAlreadyIdle);
    }

    [Fact]
    public void DynamicTextureRegion_Validation_Clamping_OverflowSafety_FallbackToCreate_AndResize()
    {
        var fixedUtc = new DateTime(2026, 4, 1, 12, 0, 0, DateTimeKind.Utc);
        var backend = new FakeTextureCacheBackend();
        var cache = new MuteRendererTextureCache<int>(backend, utcNow: () => fixedUtc);

        byte[] buf8x8 = new byte[8 * 8 * 4];

        // Validation guards (empty key, non-positive size, undersized buffer, int overflow size)
        Assert.False(cache.TryUpdateDynamicTextureRegion("", 8, 8, buf8x8, 0, 0, 8, 8, out _));
        Assert.False(cache.TryUpdateDynamicTextureRegion("k", 0, 8, buf8x8, 0, 0, 8, 8, out _));
        Assert.False(cache.TryUpdateDynamicTextureRegion("k", 8, -1, buf8x8, 0, 0, 8, 8, out _));
        Assert.False(cache.TryUpdateDynamicTextureRegion("k", 8, 8, buf8x8.AsSpan(0, 16), 0, 0, 8, 8, out _));
        Assert.False(cache.TryUpdateDynamicTextureRegion("k", 65536, 65536, buf8x8, 0, 0, 8, 8, out _));
        Assert.Equal(0, backend.CreateDynamicCount);

        // First upload with sub-rect falls back to full texture creation
        Assert.True(cache.TryUpdateDynamicTextureRegion("art", 8, 8, buf8x8, 2, 2, 3, 3, out var tex1));
        Assert.Equal(1, backend.CreateDynamicCount);
        Assert.Empty(backend.DynamicRegionUploads);
        Assert.Equal(8, tex1.Width);
        Assert.Equal(8, tex1.Height);
        Assert.Equal(fixedUtc, tex1.LastWriteUtc);

        // Same dimensions + partially out-of-bounds dirty rect -> clamped to (0, 0, 4, 4)
        Assert.True(cache.TryUpdateDynamicTextureRegion("art", 8, 8, buf8x8, -3, -2, 7, 6, out var tex2));
        Assert.Equal(tex1.TextureRef, tex2.TextureRef);
        Assert.Single(backend.DynamicRegionUploads);
        Assert.Equal(new DynamicRegionUploadCall((int)tex1.TextureRef._TexID.Value, 8, 8, 0, 0, 4, 4), backend.DynamicRegionUploads[0]);

        // Overflow-safe dirtyWidth (int.MaxValue) clamps cleanly to remaining width/height
        Assert.True(cache.TryUpdateDynamicTextureRegion("art", 8, 8, buf8x8, 5, 6, int.MaxValue, int.MaxValue, out _));
        Assert.Equal(2, backend.DynamicRegionUploads.Count);
        Assert.Equal(new DynamicRegionUploadCall((int)tex1.TextureRef._TexID.Value, 8, 8, 5, 6, 3, 2), backend.DynamicRegionUploads[1]);

        // Empty or completely outside dirty rect skips GPU upload while returning true with existing texture
        Assert.True(cache.TryUpdateDynamicTextureRegion("art", 8, 8, buf8x8, 10, 10, 4, 4, out var tex3));
        Assert.True(cache.TryUpdateDynamicTextureRegion("art", 8, 8, buf8x8, 2, 2, 0, 4, out _));
        Assert.True(cache.TryUpdateDynamicTextureRegion("art", 8, 8, buf8x8, 2, 2, -5, 4, out _));
        Assert.Equal(tex1.TextureRef, tex3.TextureRef);
        Assert.Equal(2, backend.DynamicRegionUploads.Count);

        // Dimension change retires old texture and creates a fresh full texture
        byte[] buf16x8 = new byte[16 * 8 * 4];
        cache.IsBuildingRenderFrame = true;
        Assert.True(cache.TryUpdateDynamicTextureRegion("art", 16, 8, buf16x8, 1, 1, 2, 2, out var tex4));
        cache.IsBuildingRenderFrame = false;

        Assert.NotEqual(tex1.TextureRef, tex4.TextureRef);
        Assert.Equal(16, tex4.Width);
        Assert.Equal(8, tex4.Height);
        Assert.Equal(2, backend.CreateDynamicCount);
        Assert.Single(backend.RetireCalls);
        Assert.Equal(new RetireCall((int)tex1.TextureRef._TexID.Value, IsBuildingRenderFrame: true, GpuAlreadyIdle: false), backend.RetireCalls[0]);
    }

    [Fact]
    public void InvalidateTexture_AndPruneStaleFileTextures_DeferDuringRenderFrame_AndBatchRetire()
    {
        long nowMs = 1000;
        var backend = new FakeTextureCacheBackend();
        var t0 = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        string keepPath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "mute_keep.png"));
        string stalePath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "mute_stale.png"));
        string invPath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "mute_inv.png"));

        var fileTimes = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase)
        {
            [keepPath] = t0,
            [stalePath] = t0,
            [invPath] = t0
        };

        var cache = new MuteRendererTextureCache<int>(
            backend,
            clockMs: () => nowMs,
            fileStatProvider: (string path, out DateTime dt) => fileTimes.TryGetValue(path, out dt),
            imageDecoder: (string _, out MuteDecodedImage decoded) =>
            {
                decoded = CreateSolidDecodedImage(4, 4, (99, 0));
                return true;
            });

        Assert.True(cache.TryGetOrLoadTexture(keepPath, out var keepTex));
        Assert.True(cache.TryGetOrLoadTexture(stalePath, out var staleTex));
        Assert.True(cache.TryGetOrLoadTexture(invPath, out var invTex));
        Assert.Equal(3, cache.CachedCount);

        // While building a render frame, InvalidateTexture & PruneStaleFileTextures must NOT retire in-flight textures
        cache.IsBuildingRenderFrame = true;
        cache.InvalidateTexture(invPath); // even though invPath's mtime did NOT change!
        fileTimes[stalePath] = t0.AddSeconds(10);
        cache.PruneStaleFileTextures();

        Assert.True(cache.HasPendingStaleFilePrune);
        Assert.Empty(backend.RetireCalls);
        Assert.Equal(3, cache.CachedCount);
        cache.IsBuildingRenderFrame = false;

        // Start of next frame (after fence wait in Vulkan): ExecutePendingStaleFilePrune retires BOTH stale & force-invalidated in 1 batch
        cache.ExecutePendingStaleFilePrune(gpuAlreadyIdle: true);

        Assert.False(cache.HasPendingStaleFilePrune);
        Assert.Equal(1, backend.BeforeRetireBatchCount);
        Assert.True(backend.LastBeforeRetireGpuAlreadyIdle);
        Assert.Equal(2, backend.RetireCalls.Count);
        Assert.Contains(backend.RetireCalls, r => r.Handle == (int)staleTex.TextureRef._TexID.Value && r.GpuAlreadyIdle);
        Assert.Contains(backend.RetireCalls, r => r.Handle == (int)invTex.TextureRef._TexID.Value && r.GpuAlreadyIdle);
        Assert.Equal(1, cache.CachedCount);

        // Outside RenderFrame, InvalidateTexture retires immediately (and handles normalized paths)
        string unnormalizedKeep = Path.Combine(Path.GetDirectoryName(keepPath)!, ".", Path.GetFileName(keepPath));
        cache.InvalidateTexture(unnormalizedKeep);
        Assert.Equal(3, backend.RetireCalls.Count);
        Assert.Equal((int)keepTex.TextureRef._TexID.Value, backend.RetireCalls[2].Handle);
        Assert.False(backend.RetireCalls[2].IsBuildingRenderFrame);
        Assert.Equal(0, cache.CachedCount);
    }

    [Fact]
    public void RealImageFile_DefaultDecoderAndFilesystemHotReload_WorksHeadlessly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_tex_cache_test_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            string pngPath = Path.Combine(tempDir, "sample.png");
            using (var img = new Image<Rgba32>(4, 4, new Rgba32(20, 40, 60, 255)))
                img.SaveAsPng(pngPath);
            var t1 = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(pngPath, t1);

            long nowMs = 1000;
            var backend = new FakeTextureCacheBackend();
            var cache = new MuteRendererTextureCache<int>(backend, clockMs: () => nowMs);

            Assert.True(cache.TryGetOrLoadTexture(pngPath, out var tex1));
            Assert.Equal(4, tex1.Width);
            Assert.Equal(4, tex1.Height);
            Assert.Equal(1, tex1.FrameCount);

            // Rewrite with different size & bumped timestamp
            using (var img2 = new Image<Rgba32>(8, 8, new Rgba32(200, 100, 50, 255)))
                img2.SaveAsPng(pngPath);
            var t2 = t1.AddSeconds(5);
            File.SetLastWriteTimeUtc(pngPath, t2);

            nowMs += MuteRendererTextureCache<int>.HotReloadCheckIntervalMs;
            Assert.True(cache.TryGetOrLoadTexture(pngPath, out var tex2));
            Assert.Equal(8, tex2.Width);
            Assert.Equal(8, tex2.Height);
            Assert.NotEqual(tex1.TextureRef, tex2.TextureRef);
            Assert.Single(backend.RetireCalls);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ImGuiRenderHost_StageTargetClamping_UvPreservation_AndPendingStateReset()
    {
        Assert.Equal((16, 16), MuteImGuiRenderHost.ClampStageTargetSize(0, -100));
        Assert.Equal((4096, 4096), MuteImGuiRenderHost.ClampStageTargetSize(9999, 5000));
        Assert.Equal((1280, 720), MuteImGuiRenderHost.ClampStageTargetSize(1280, 720));

        var host = new MuteImGuiRenderHost();
        Assert.False(host.HasPendingStage);

        int ensuredW = 0;
        int ensuredH = 0;
        MuteDrawStageCallback cb = static (_, _, _, _) => { };

        // OpenGL vertical UV flip preserved
        var glTarget = host.AcquireStageRenderTarget(
            width: 4,
            height: 8192,
            drawStageCallback: cb,
            ensureBackendTarget: (w, h) =>
            {
                ensuredW = w;
                ensuredH = h;
                return (true, new ImTextureRef { _TexID = new ImTextureID(77) });
            },
            uv0: new float2(0.0f, 1.0f),
            uv1: new float2(1.0f, 0.0f));

        Assert.True(glTarget.IsValid);
        Assert.Equal(16, ensuredW);
        Assert.Equal(4096, ensuredH);
        Assert.Equal(16, glTarget.Width);
        Assert.Equal(4096, glTarget.Height);
        Assert.Equal(new float2(0.0f, 1.0f), glTarget.Uv0);
        Assert.Equal(new float2(1.0f, 0.0f), glTarget.Uv1);
        Assert.True(host.HasPendingStage);
        Assert.Same(cb, host.PendingStageCallback);
        Assert.Equal(16, host.PendingStageWidth);
        Assert.Equal(4096, host.PendingStageHeight);

        // Vulkan top-down UVs preserved
        var vkTarget = host.AcquireStageRenderTarget(
            width: 640,
            height: 360,
            drawStageCallback: cb,
            ensureBackendTarget: (_, _) => (true, new ImTextureRef { _TexID = new ImTextureID(88) }),
            uv0: new float2(0.0f, 0.0f),
            uv1: new float2(1.0f, 1.0f));

        Assert.Equal(new float2(0.0f, 0.0f), vkTarget.Uv0);
        Assert.Equal(new float2(1.0f, 1.0f), vkTarget.Uv1);
        Assert.Equal(640, host.PendingStageWidth);
        Assert.Equal(360, host.PendingStageHeight);

        host.ResetPendingStage();
        Assert.False(host.HasPendingStage);
        Assert.Null(host.PendingStageCallback);
        Assert.Equal(0, host.PendingStageWidth);
        Assert.Equal(0, host.PendingStageHeight);
    }
}

[Collection("HeadlessImGui")]
public sealed class RendererHostHeadlessImGuiTests
{
    [Fact]
    public void ImGuiRenderHost_DualContextLifecycle_SwitchesStageContext_RunInMainContext_AndRestoresOnException()
    {
        var host = new MuteImGuiRenderHost();
        bool stageBackendInited = false;
        bool mainBackendInited = false;
        bool stageBackendDisposed = false;
        bool mainBackendDisposed = false;

        try
        {
            host.InitializeDualContexts(
                initStageBackend: () =>
                {
                    stageBackendInited = true;
                    ImGui.GetIO().BackendFlags |= ImGuiBackendFlags.RendererHasTextures;
                },
                initMainBackend: () =>
                {
                    mainBackendInited = true;
                    ImGui.GetIO().BackendFlags |= ImGuiBackendFlags.RendererHasTextures;
                });

            Assert.True(stageBackendInited);
            Assert.True(mainBackendInited);
            Assert.NotEqual(default, host.StageContext);
            Assert.NotEqual(default, host.MainContext);
            Assert.NotEqual(host.StageContext, host.MainContext);
            Assert.Equal(host.MainContext, ImGui.GetCurrentContext());
            Assert.False(host.IsRenderingOffscreenStage);
            Assert.Equal(host.MainDialogueFonts, host.StageDialogueFonts);

            // Build main frame & schedule offscreen stage draw
            bool stageCallbackRan = false;
            bool stageFlagDuringCallback = false;
            ImGuiContextPtr ctxDuringStageCallback = default;
            ImGuiContextPtr ctxInsideRunInMain = default;
            ImGuiContextPtr ctxAfterRunInMain = default;

            host.BuildMainFrame(
                backendNewFrame: () =>
                {
                    var io = ImGui.GetIO();
                    io.DisplaySize = new float2(1280, 720);
                    io.DeltaTime = 1.0f / 60.0f;
                },
                buildImGuiAction: () =>
                {
                    host.AcquireStageRenderTarget(
                        width: 640,
                        height: 360,
                        drawStageCallback: (_, min, max, _) =>
                        {
                            stageCallbackRan = true;
                            stageFlagDuringCallback = host.IsRenderingOffscreenStage;
                            ctxDuringStageCallback = ImGui.GetCurrentContext();
                            Assert.Equal(new float2(0, 0), min);
                            Assert.Equal(new float2(640, 360), max);

                            // RunInMainContext switches temporarily to MainContext and restores StageContext
                            host.RunInMainContext(() =>
                            {
                                ctxInsideRunInMain = ImGui.GetCurrentContext();
                            });
                            ctxAfterRunInMain = ImGui.GetCurrentContext();
                        },
                        ensureBackendTarget: (_, _) => (true, new ImTextureRef { _TexID = new ImTextureID(10) }),
                        uv0: new float2(0, 0),
                        uv1: new float2(1, 1));
                });

            bool renderHookRan = false;
            host.BuildOffscreenStageFrame(
                stageBackendNewFrame: static () => { },
                renderWhileStageContextActive: drawData =>
                {
                    renderHookRan = true;
                    Assert.Equal(host.StageContext, ImGui.GetCurrentContext());
                    Assert.False(drawData.Equals(default));
                });

            Assert.True(stageCallbackRan);
            Assert.True(stageFlagDuringCallback);
            Assert.True(renderHookRan);
            Assert.Equal(host.StageContext, ctxDuringStageCallback);
            Assert.Equal(host.MainContext, ctxInsideRunInMain);
            Assert.Equal(host.StageContext, ctxAfterRunInMain);
            Assert.Equal(host.MainContext, ImGui.GetCurrentContext());
            Assert.False(host.IsRenderingOffscreenStage);

            // Verify exception in stage callback still restores MainContext & IsRenderingOffscreenStage
            host.AcquireStageRenderTarget(
                width: 320,
                height: 180,
                drawStageCallback: (_, _, _, _) => throw new InvalidOperationException("Simulated stage error"),
                ensureBackendTarget: (_, _) => (true, new ImTextureRef { _TexID = new ImTextureID(11) }),
                uv0: new float2(0, 0),
                uv1: new float2(1, 1));

            Assert.Throws<InvalidOperationException>(() =>
                host.BuildOffscreenStageFrame(stageBackendNewFrame: static () => { }));

            Assert.Equal(host.MainContext, ImGui.GetCurrentContext());
            Assert.False(host.IsRenderingOffscreenStage);
        }
        finally
        {
            host.DisposeDualContexts(
                disposeStageBackend: () => stageBackendDisposed = true,
                disposeMainBackend: () => mainBackendDisposed = true);
        }

        Assert.True(stageBackendDisposed);
        Assert.True(mainBackendDisposed);
        Assert.Equal(default, host.StageContext);
        Assert.Equal(default, host.MainContext);
    }
}
