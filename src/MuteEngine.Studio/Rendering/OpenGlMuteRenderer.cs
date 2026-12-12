using System.Buffers;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using Brutal.Numerics;
using Brutal.OpenGlApi;

namespace MuteEngine.Studio.Rendering;

public unsafe sealed class OpenGlMuteRenderer : IMuteRenderer
{
    private const long HotReloadCheckIntervalMs = 1500;
    private const long AnimationRestartGapMs = 250;

    private sealed class GlCachedTexture
    {
        public required GlTexture GlTex { get; init; }
        public required MuteGpuTexture GpuTexture { get; init; }
        public required MuteDecodedImage? Animation { get; init; }
        public required List<MuteMipLevel>? MipBuffers { get; init; }
        public required long NextCheckTickMs { get; set; }
        public int CurrentFrameIndex { get; set; }
        public long AnimationOriginTickMs { get; set; }
        public long LastSampledTickMs { get; set; }
    }

    private readonly GlfwWindow _window;
    private readonly ImGuiContextPtr _imguiContext;
    private readonly MuteFontFamily _stageDialogueFonts;
    private readonly GlfwBackend _imguiGlfwBackend;
    private readonly OpenGlBackend _imguiOpenGlBackend;

    private readonly ImGuiContextPtr _stageImGuiContext;
    private readonly MuteFontFamily _stageContextDialogueFonts;
    private bool _isRenderingOffscreenStage;
    private readonly OpenGlBackend _stageOpenGlBackend;

    private GlFramebuffer _stageFbo;
    private GlTexture _stageColorTex;
    private int _stageTargetWidth;
    private int _stageTargetHeight;
    private MuteDrawStageCallback? _pendingStageCallback;
    private int _pendingStageWidth;
    private int _pendingStageHeight;

    private readonly Dictionary<string, GlCachedTexture> _textures = new(StringComparer.OrdinalIgnoreCase);

    public string BackendName => "OpenGL 4.1 Core";
    public int2 FramebufferSize => _window.FramebufferSize;
    public ImFontPtr StageDialogueFont => _isRenderingOffscreenStage ? _stageContextDialogueFonts.Regular : _stageDialogueFonts.Regular;
    public MuteFontFamily StageDialogueFonts => _isRenderingOffscreenStage ? _stageContextDialogueFonts : _stageDialogueFonts;

    public OpenGlMuteRenderer(GlfwWindow window)
    {
        _window = window;
        _window.MakeContextCurrent();
        Glfw.SwapInterval(1);

        if (!Glad.Initialize(Glfw.PInvoke.GetProcAddress))
            throw new InvalidOperationException("Failed to initialize OpenGL via GLAD.");

        // 1. Offscreen Stage ImGui Context (for true debug-resolution stage rendering)
        _stageImGuiContext = ImGui.CreateContext();
        ImGui.SetCurrentContext(_stageImGuiContext);
        var stageIo = ImGui.GetIO();
        stageIo.IniFilename = null;
        stageIo.ConfigFlags &= ~ImGuiConfigFlags.NavEnableKeyboard;
        _stageContextDialogueFonts = VulkanMuteRenderer.LoadStageDialogueFontFamily(stageIo);
        _stageOpenGlBackend = new OpenGlBackend();
        VulkanMuteRenderer.ApplyStudioStyle();

        // 2. Main Studio Workspace ImGui Context (stays active by default for GLFW input callbacks)
        _imguiContext = ImGui.CreateContext();
        ImGui.SetCurrentContext(_imguiContext);
        var io = ImGui.GetIO();
        io.IniFilename = null;
        io.ConfigFlags &= ~ImGuiConfigFlags.NavEnableKeyboard;
        _stageDialogueFonts = VulkanMuteRenderer.LoadStageDialogueFontFamily(io);

        _imguiGlfwBackend = new GlfwBackend(_window, GlfwBackend.ClientApi.OpenGL);
        _imguiOpenGlBackend = new OpenGlBackend();

        VulkanMuteRenderer.ApplyStudioStyle();
        OpenGl.ClearColor(float4.Rgb(0.10f, 0.11f, 0.13f));
    }

    public MuteStageRenderTarget AcquireStageRenderTarget(int width, int height, MuteDrawStageCallback drawStageCallback)
    {
        int targetW = Math.Clamp(width, 16, 4096);
        int targetH = Math.Clamp(height, 16, 4096);

        EnsureStageFramebuffer(targetW, targetH);
        _pendingStageCallback = drawStageCallback;
        _pendingStageWidth = targetW;
        _pendingStageHeight = targetH;

        var texRef = new ImTextureRef { _TexID = new ImTextureID((nint)_stageColorTex.Id) };
        // OpenGL FBO color attachments store top-of-viewport at V=1 and bottom-of-viewport at V=0
        return new MuteStageRenderTarget(
            IsValid: _stageFbo.Id != 0 && _stageColorTex.Id != 0,
            TextureRef: texRef,
            Width: targetW,
            Height: targetH,
            Uv0: new float2(0.0f, 1.0f),
            Uv1: new float2(1.0f, 0.0f));
    }

    private void EnsureStageFramebuffer(int width, int height)
    {
        if (_stageFbo.Id != 0 && _stageColorTex.Id != 0 &&
            _stageTargetWidth == width && _stageTargetHeight == height)
        {
            return;
        }

        DestroyStageFramebuffer();

        GlTexture colorTex = default;
        OpenGl.GenTextures(new ReadOnlySpan<GlTexture>(&colorTex, 1));
        OpenGl.BindTexture(OpenGl.GL_TEXTURE_2D, colorTex.Id);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_MIN_FILTER, [(int)OpenGl.GL_LINEAR]);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_MAG_FILTER, [(int)OpenGl.GL_LINEAR]);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_WRAP_S, [(int)OpenGl.GL_CLAMP_TO_EDGE]);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_WRAP_T, [(int)OpenGl.GL_CLAMP_TO_EDGE]);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_SWIZZLE_A, [(int)OpenGl.GL_ONE]);

        OpenGl.TexImage2D(
            OpenGl.GL_TEXTURE_2D,
            0,
            (int)OpenGl.GL_RGBA8,
            width,
            height,
            0,
            OpenGl.GL_RGBA,
            OpenGl.GL_UNSIGNED_BYTE,
            null);
        OpenGl.BindTexture(OpenGl.GL_TEXTURE_2D, 0);

        GlFramebuffer fbo = default;
        OpenGl.GenFramebuffers(new ReadOnlySpan<GlFramebuffer>(&fbo, 1));
        OpenGl.BindFramebuffer(OpenGl.GL_FRAMEBUFFER, fbo);
        OpenGl.FramebufferTexture2D(
            OpenGl.GL_FRAMEBUFFER,
            OpenGl.GL_COLOR_ATTACHMENT0,
            OpenGl.GL_TEXTURE_2D,
            colorTex.Id,
            0);
        OpenGl.BindFramebuffer(OpenGl.GL_FRAMEBUFFER, default);

        _stageColorTex = colorTex;
        _stageFbo = fbo;
        _stageTargetWidth = width;
        _stageTargetHeight = height;
    }

    private void DestroyStageFramebuffer()
    {
        if (_stageFbo.Id != 0)
        {
            OpenGl.DeleteFramebuffers([_stageFbo]);
            _stageFbo = default;
        }
        if (_stageColorTex.Id != 0)
        {
            OpenGl.DeleteTextures([_stageColorTex]);
            _stageColorTex = default;
        }
        _stageTargetWidth = 0;
        _stageTargetHeight = 0;
    }

    public bool TryGetOrLoadTexture(string fullPath, out MuteGpuTexture texture)
    {
        texture = default;
        long nowMs = Environment.TickCount64;

        if (_textures.TryGetValue(fullPath, out var cached))
        {
            bool stillValid = true;
            if (nowMs >= cached.NextCheckTickMs)
            {
                if (File.Exists(fullPath) && File.GetLastWriteTimeUtc(fullPath) == cached.GpuTexture.LastWriteUtc)
                {
                    cached.NextCheckTickMs = nowMs + HotReloadCheckIntervalMs;
                }
                else
                {
                    OpenGl.DeleteTextures([cached.GlTex]);
                    _textures.Remove(fullPath);
                    stillValid = false;
                }
            }

            if (stillValid)
            {
                if (cached.Animation is { IsAnimated: true } anim && cached.MipBuffers != null)
                {
                    if (nowMs - cached.LastSampledTickMs > AnimationRestartGapMs)
                    {
                        cached.AnimationOriginTickMs = nowMs;
                    }

                    cached.LastSampledTickMs = nowMs;
                    int nextFrame = anim.GetFrameIndexAt(nowMs - cached.AnimationOriginTickMs);
                    if (nextFrame != cached.CurrentFrameIndex)
                    {
                        MuteImageDecoder.UpdateAlphaWeightedMipChainInPlace(anim.Frames[nextFrame].Rgba, cached.MipBuffers);
                        UploadGlMipChainSubImage(cached.GlTex, cached.MipBuffers);
                        cached.CurrentFrameIndex = nextFrame;
                    }
                }

                texture = cached.GpuTexture;
                return true;
            }
        }

        if (!File.Exists(fullPath))
            return false;

        DateTime lastWrite = File.GetLastWriteTimeUtc(fullPath);
        if (!MuteImageDecoder.TryDecodeImage(fullPath, out var decoded) || decoded.Frames.Length == 0)
            return false;

        int width = decoded.Width;
        int height = decoded.Height;
        var mipChain = MuteImageDecoder.BuildAlphaWeightedMipChain(decoded.Frames[0].Rgba, width, height);

        GlTexture glTex = default;
        OpenGl.GenTextures(new ReadOnlySpan<GlTexture>(&glTex, 1));
        OpenGl.BindTexture(OpenGl.GL_TEXTURE_2D, glTex.Id);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_MAX_LEVEL, [mipChain.Count - 1]);
        OpenGl.TexParameterInt(
            OpenGl.GL_TEXTURE_2D,
            OpenGl.GL_TEXTURE_MIN_FILTER,
            [mipChain.Count > 1 ? (int)OpenGl.GL_LINEAR_MIPMAP_LINEAR : (int)OpenGl.GL_LINEAR]);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_MAG_FILTER, [(int)OpenGl.GL_LINEAR]);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_WRAP_S, [(int)OpenGl.GL_CLAMP_TO_EDGE]);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_WRAP_T, [(int)OpenGl.GL_CLAMP_TO_EDGE]);

        for (int level = 0; level < mipChain.Count; level++)
        {
            var mip = mipChain[level];
            fixed (byte* ptr = mip.Rgba)
            {
                OpenGl.TexImage2D(
                    OpenGl.GL_TEXTURE_2D,
                    level,
                    (int)OpenGl.GL_RGBA8,
                    mip.Width,
                    mip.Height,
                    0,
                    OpenGl.GL_RGBA,
                    OpenGl.GL_UNSIGNED_BYTE,
                    ptr);
            }
        }

        OpenGl.BindTexture(OpenGl.GL_TEXTURE_2D, 0);

        var texRef = new ImTextureRef { _TexID = new ImTextureID((nint)glTex.Id) };
        texture = new MuteGpuTexture(texRef, width, height, lastWrite, decoded.Frames.Length, decoded.TotalDurationMs);
        _textures[fullPath] = new GlCachedTexture
        {
            GlTex = glTex,
            GpuTexture = texture,
            Animation = decoded.IsAnimated ? decoded : null,
            MipBuffers = decoded.IsAnimated ? mipChain : null,
            NextCheckTickMs = nowMs + HotReloadCheckIntervalMs,
            CurrentFrameIndex = 0,
            AnimationOriginTickMs = nowMs,
            LastSampledTickMs = nowMs
        };
        return true;
    }

    private static void UploadGlMipChainSubImage(GlTexture glTex, IReadOnlyList<MuteMipLevel> mipChain)
    {
        OpenGl.BindTexture(OpenGl.GL_TEXTURE_2D, glTex.Id);
        for (int level = 0; level < mipChain.Count; level++)
        {
            var mip = mipChain[level];
            fixed (byte* ptr = mip.Rgba)
            {
                OpenGl.TexSubImage2D(
                    OpenGl.GL_TEXTURE_2D,
                    level,
                    0,
                    0,
                    mip.Width,
                    mip.Height,
                    OpenGl.GL_RGBA,
                    OpenGl.GL_UNSIGNED_BYTE,
                    ptr);
            }
        }
        OpenGl.BindTexture(OpenGl.GL_TEXTURE_2D, 0);
    }

    public bool TryUpdateDynamicTexture(string key, int width, int height, ReadOnlySpan<byte> rgbaPixels, out MuteGpuTexture texture) =>
        TryUpdateDynamicTextureRegion(key, width, height, rgbaPixels, 0, 0, width, height, out texture);

    public bool TryUpdateDynamicTextureRegion(
        string key,
        int fullWidth,
        int fullHeight,
        ReadOnlySpan<byte> fullRgbaPixels,
        int dirtyX,
        int dirtyY,
        int dirtyWidth,
        int dirtyHeight,
        out MuteGpuTexture texture)
    {
        texture = default;
        if (string.IsNullOrEmpty(key) || fullWidth <= 0 || fullHeight <= 0 || fullRgbaPixels.Length < fullWidth * fullHeight * 4)
            return false;

        string dynKey = "__dyn__:" + key;
        DateTime nowUtc = DateTime.UtcNow;

        if (_textures.TryGetValue(dynKey, out var existing))
        {
            if (existing.GpuTexture.Width == fullWidth && existing.GpuTexture.Height == fullHeight)
            {
                int x0 = Math.Max(0, dirtyX);
                int y0 = Math.Max(0, dirtyY);
                int x1 = Math.Min(fullWidth, dirtyX + dirtyWidth);
                int y1 = Math.Min(fullHeight, dirtyY + dirtyHeight);
                int rw = x1 - x0;
                int rh = y1 - y0;

                if (rw > 0 && rh > 0)
                {
                    OpenGl.BindTexture(OpenGl.GL_TEXTURE_2D, existing.GlTex.Id);
                    if (x0 == 0 && rw == fullWidth)
                    {
                        fixed (byte* ptr = fullRgbaPixels)
                        {
                            OpenGl.TexSubImage2D(
                                OpenGl.GL_TEXTURE_2D,
                                0,
                                0,
                                y0,
                                fullWidth,
                                rh,
                                OpenGl.GL_RGBA,
                                OpenGl.GL_UNSIGNED_BYTE,
                                ptr + (y0 * fullWidth * 4));
                        }
                    }
                    else
                    {
                        int subBytes = rw * rh * 4;
                        byte[] rentedSub = ArrayPool<byte>.Shared.Rent(subBytes);
                        try
                        {
                            int rowBytes = rw * 4;
                            for (int r = 0; r < rh; r++)
                            {
                                int srcOffset = ((y0 + r) * fullWidth + x0) * 4;
                                fullRgbaPixels.Slice(srcOffset, rowBytes).CopyTo(rentedSub.AsSpan(r * rowBytes, rowBytes));
                            }

                            fixed (byte* subPtr = rentedSub)
                            {
                                OpenGl.TexSubImage2D(
                                    OpenGl.GL_TEXTURE_2D,
                                    0,
                                    x0,
                                    y0,
                                    rw,
                                    rh,
                                    OpenGl.GL_RGBA,
                                    OpenGl.GL_UNSIGNED_BYTE,
                                    subPtr);
                            }
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(rentedSub);
                        }
                    }
                    OpenGl.BindTexture(OpenGl.GL_TEXTURE_2D, 0);
                }

                var updated = existing.GpuTexture with { LastWriteUtc = nowUtc };
                texture = updated;
                return true;
            }

            OpenGl.DeleteTextures([existing.GlTex]);
            _textures.Remove(dynKey);
        }

        GlTexture glTex = default;
        OpenGl.GenTextures(new ReadOnlySpan<GlTexture>(&glTex, 1));
        OpenGl.BindTexture(OpenGl.GL_TEXTURE_2D, glTex.Id);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_MAX_LEVEL, [0]);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_MIN_FILTER, [(int)OpenGl.GL_LINEAR]);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_MAG_FILTER, [(int)OpenGl.GL_NEAREST]);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_WRAP_S, [(int)OpenGl.GL_CLAMP_TO_EDGE]);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_WRAP_T, [(int)OpenGl.GL_CLAMP_TO_EDGE]);

        fixed (byte* ptr = fullRgbaPixels)
        {
            OpenGl.TexImage2D(
                OpenGl.GL_TEXTURE_2D,
                0,
                (int)OpenGl.GL_RGBA8,
                fullWidth,
                fullHeight,
                0,
                OpenGl.GL_RGBA,
                OpenGl.GL_UNSIGNED_BYTE,
                ptr);
        }
        OpenGl.BindTexture(OpenGl.GL_TEXTURE_2D, 0);

        var texRef = new ImTextureRef { _TexID = new ImTextureID((nint)glTex.Id) };
        texture = new MuteGpuTexture(texRef, fullWidth, fullHeight, nowUtc);
        _textures[dynKey] = new GlCachedTexture
        {
            GlTex = glTex,
            GpuTexture = texture,
            Animation = null,
            MipBuffers = null,
            NextCheckTickMs = long.MaxValue,
            CurrentFrameIndex = 0,
            AnimationOriginTickMs = 0,
            LastSampledTickMs = 0
        };
        return true;
    }

    private bool _isBuildingRenderFrame;
    private bool _pendingStaleFilePrune;

    public void RemoveDynamicTexture(string key)
    {
        if (string.IsNullOrEmpty(key))
            return;
        string dynKey = "__dyn__:" + key;
        if (_textures.Remove(dynKey, out var cached))
        {
            OpenGl.DeleteTextures([cached.GlTex]);
        }
    }

    public void InvalidateTexture(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return;

        string normalized = Path.GetFullPath(fullPath);
        if (_isBuildingRenderFrame)
        {
            if (_textures.TryGetValue(fullPath, out var activeCached))
                activeCached.NextCheckTickMs = 0;
            if (_textures.TryGetValue(normalized, out var activeNorm))
                activeNorm.NextCheckTickMs = 0;
            _pendingStaleFilePrune = true;
            return;
        }

        if (_textures.Remove(fullPath, out var cached))
        {
            OpenGl.DeleteTextures([cached.GlTex]);
            return;
        }

        if (_textures.Remove(normalized, out cached))
        {
            OpenGl.DeleteTextures([cached.GlTex]);
        }
    }

    public void PruneStaleFileTextures()
    {
        foreach (var kv in _textures)
        {
            if (!kv.Key.StartsWith("__dyn__:", StringComparison.Ordinal))
                kv.Value.NextCheckTickMs = 0;
        }

        if (_isBuildingRenderFrame)
        {
            _pendingStaleFilePrune = true;
            return;
        }

        ExecuteStaleFileTexturePrune();
    }

    private void ExecuteStaleFileTexturePrune()
    {
        _pendingStaleFilePrune = false;
        long nowMs = Environment.TickCount64;
        List<string>? keysToRemove = null;
        foreach (var kv in _textures)
        {
            if (kv.Key.StartsWith("__dyn__:", StringComparison.Ordinal))
                continue;

            if (File.Exists(kv.Key) && File.GetLastWriteTimeUtc(kv.Key) == kv.Value.GpuTexture.LastWriteUtc)
            {
                kv.Value.NextCheckTickMs = nowMs + HotReloadCheckIntervalMs;
                continue;
            }

            OpenGl.DeleteTextures([kv.Value.GlTex]);
            keysToRemove ??= new List<string>();
            keysToRemove.Add(kv.Key);
        }

        if (keysToRemove != null)
        {
            foreach (string k in keysToRemove)
                _textures.Remove(k);
        }
    }

    public void ClearTextureCache()
    {
        List<string>? keysToRemove = null;
        foreach (var kv in _textures)
        {
            if (kv.Key.StartsWith("__dyn__:", StringComparison.Ordinal))
                continue;

            OpenGl.DeleteTextures([kv.Value.GlTex]);
            keysToRemove ??= new List<string>();
            keysToRemove.Add(kv.Key);
        }

        if (keysToRemove != null)
        {
            foreach (string k in keysToRemove)
                _textures.Remove(k);
        }
    }

    public void RenderFrame(Action buildImGuiAction)
    {
        if (_window.FramebufferSize.X <= 0 || _window.FramebufferSize.Y <= 0)
            return;

        if (_pendingStaleFilePrune)
        {
            ExecuteStaleFileTexturePrune();
        }

        _pendingStageCallback = null;
        _pendingStageWidth = 0;
        _pendingStageHeight = 0;
        _isBuildingRenderFrame = true;

        ImDrawDataPtr mainDrawData;
        try
        {
            ImGui.SetCurrentContext(_imguiContext);
            _imguiGlfwBackend.NewFrame();
            _imguiOpenGlBackend.NewFrame();
            ImGui.NewFrame();
            ImString.SharedStorage.Reset();

            buildImGuiAction();

            ImGui.Render();
            mainDrawData = ImGui.GetDrawData();
        }
        finally
        {
            _isBuildingRenderFrame = false;
        }

        // Pass 1: Render offscreen game stage at exact target resolution (e.g. 640x360, 1280x720, 1920x1080)
        if (_pendingStageCallback != null && _stageFbo.Id != 0 && _pendingStageWidth > 0 && _pendingStageHeight > 0)
        {
            _isRenderingOffscreenStage = true;
            ImGui.SetCurrentContext(_stageImGuiContext);
            var stageIo = ImGui.GetIO();
            stageIo.DisplaySize = new float2(_pendingStageWidth, _pendingStageHeight);
            stageIo.DisplayFramebufferScale = new float2(1.0f, 1.0f);
            stageIo.DeltaTime = 1.0f / 60.0f;

            _stageOpenGlBackend.NewFrame();
            ImGui.NewFrame();
            ImString.SharedStorage.Reset();

            VulkanMuteRenderer.RecordOffscreenStageWindow(
                _pendingStageWidth,
                _pendingStageHeight,
                _stageContextDialogueFonts.Regular,
                _pendingStageCallback);

            ImGui.Render();
            var stageDrawData = ImGui.GetDrawData();

            OpenGl.BindFramebuffer(OpenGl.GL_FRAMEBUFFER, _stageFbo);
            OpenGl.Disable((GlCapability)OpenGl.GL_SCISSOR_TEST);
            OpenGl.Viewport(0, 0, _pendingStageWidth, _pendingStageHeight);
            OpenGl.ClearColor(new float4(20.0f / 255.0f, 22.0f / 255.0f, 28.0f / 255.0f, 1.0f));
            OpenGl.Clear(GlClearBit.Color);
            _stageOpenGlBackend.RenderDrawData(stageDrawData);
            OpenGl.BindFramebuffer(OpenGl.GL_FRAMEBUFFER, default);

            ImGui.SetCurrentContext(_imguiContext);
            _isRenderingOffscreenStage = false;
        }

        // Pass 2: Render Studio IDE & upscaled/1:1 stage texture onto window backbuffer
        OpenGl.BindFramebuffer(OpenGl.GL_FRAMEBUFFER, default);
        OpenGl.Disable((GlCapability)OpenGl.GL_SCISSOR_TEST);
        OpenGl.Viewport(0, 0, _window.FramebufferSize.X, _window.FramebufferSize.Y);
        OpenGl.ClearColor(float4.Rgb(0.10f, 0.11f, 0.13f));
        OpenGl.Clear(GlClearBit.Color);
        _imguiOpenGlBackend.RenderDrawData(mainDrawData);
        _window.SwapBuffers();
    }

    public void Dispose()
    {
        DestroyStageFramebuffer();
        ClearTextureCache();

        ImGui.SetCurrentContext(_stageImGuiContext);
        _stageOpenGlBackend.Dispose();
        ImGui.DestroyContext(_stageImGuiContext);

        ImGui.SetCurrentContext(_imguiContext);
        _imguiOpenGlBackend.Dispose();
        _imguiGlfwBackend.Dispose();
        ImGui.DestroyContext(_imguiContext);
    }
}
