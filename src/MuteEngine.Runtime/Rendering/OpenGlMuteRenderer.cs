using System.Buffers;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using Brutal.Numerics;
using Brutal.OpenGlApi;
using MuteEngine.Core.Project;

namespace MuteEngine.Runtime.Rendering;

public unsafe sealed class OpenGlMuteRenderer : IMuteRenderer, IMuteTextureCacheBackend<GlTexture>
{
    private readonly GlfwWindow _window;
    private readonly MuteImGuiRenderHost _imguiHost = new();
    private readonly MuteRendererTextureCache<GlTexture> _textureCache;

    private GlfwBackend _imguiGlfwBackend = null!;
    private OpenGlBackend _imguiOpenGlBackend = null!;
    private OpenGlBackend _stageOpenGlBackend = null!;

    private GlFramebuffer _stageFbo;
    private GlTexture _stageColorTex;
    private int _stageTargetWidth;
    private int _stageTargetHeight;

    public string BackendName => "OpenGL 4.1 Core";
    public int2 FramebufferSize => _window.FramebufferSize;
    public ImFontPtr StageDialogueFont => _imguiHost.StageDialogueFont;
    public MuteFontFamily StageDialogueFonts => _imguiHost.StageDialogueFonts;

    public OpenGlMuteRenderer(GlfwWindow window, byte[]? customDialogueFontTtf = null)
    {
        _window = window;
        _textureCache = new MuteRendererTextureCache<GlTexture>(this);

        _window.MakeContextCurrent();
        Glfw.SwapInterval(1);

        if (!Glad.Initialize(Glfw.PInvoke.GetProcAddress))
            throw new InvalidOperationException("Failed to initialize OpenGL via GLAD.");

        _imguiHost.InitializeDualContexts(
            initStageBackend: () => _stageOpenGlBackend = new OpenGlBackend(),
            initMainBackend: () =>
            {
                _imguiGlfwBackend = new GlfwBackend(_window, GlfwBackend.ClientApi.OpenGL);
                _imguiOpenGlBackend = new OpenGlBackend();
            },
            customDialogueFontTtf: customDialogueFontTtf);

        OpenGl.ClearColor(float4.Rgb(0.10f, 0.11f, 0.13f));
    }

    public MuteStageRenderTarget AcquireStageRenderTarget(int width, int height, MuteDrawStageCallback drawStageCallback) =>
        // OpenGL FBO color attachments store top-of-viewport at V=1 and bottom-of-viewport at V=0
        _imguiHost.AcquireStageRenderTarget(
            width,
            height,
            drawStageCallback,
            EnsureStageFramebufferForHost,
            uv0: new float2(0.0f, 1.0f),
            uv1: new float2(1.0f, 0.0f));

    private (bool IsValid, ImTextureRef TextureRef) EnsureStageFramebufferForHost(int width, int height)
    {
        EnsureStageFramebuffer(width, height);
        var texRef = new ImTextureRef { _TexID = new ImTextureID((nint)_stageColorTex.Id) };
        return (_stageFbo.Id != 0 && _stageColorTex.Id != 0, texRef);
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

    public bool TryGetOrLoadTexture(string fullPath, out MuteGpuTexture texture) =>
        _textureCache.TryGetOrLoadTexture(fullPath, out texture);

    public bool TryUpdateDynamicTexture(string key, int width, int height, ReadOnlySpan<byte> rgbaPixels, out MuteGpuTexture texture) =>
        _textureCache.TryUpdateDynamicTexture(key, width, height, rgbaPixels, out texture);

    public bool TryUpdateDynamicTextureRegion(
        string key,
        int fullWidth,
        int fullHeight,
        ReadOnlySpan<byte> fullRgbaPixels,
        int dirtyX,
        int dirtyY,
        int dirtyWidth,
        int dirtyHeight,
        out MuteGpuTexture texture) =>
        _textureCache.TryUpdateDynamicTextureRegion(
            key,
            fullWidth,
            fullHeight,
            fullRgbaPixels,
            dirtyX,
            dirtyY,
            dirtyWidth,
            dirtyHeight,
            out texture);

    public void RemoveDynamicTexture(string key) => _textureCache.RemoveDynamicTexture(key);

    public void InvalidateTexture(string fullPath) => _textureCache.InvalidateTexture(fullPath);

    public void PruneStaleFileTextures() => _textureCache.PruneStaleFileTextures();

    public void SetAssetProvider(IMuteAssetProvider? assetProvider) => _textureCache.SetAssetProvider(assetProvider);

    public void ClearTextureCache() => _textureCache.ClearTextureCache();

    bool IMuteTextureCacheBackend<GlTexture>.TryCreateFileTexture(
        IReadOnlyList<MuteMipLevel> mipChain,
        out GlTexture handle,
        out ImTextureRef textureRef)
    {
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

        handle = glTex;
        textureRef = new ImTextureRef { _TexID = new ImTextureID((nint)glTex.Id) };
        return true;
    }

    void IMuteTextureCacheBackend<GlTexture>.UpdateFileTextureMipChain(
        GlTexture handle,
        IReadOnlyList<MuteMipLevel> mipChain)
    {
        OpenGl.BindTexture(OpenGl.GL_TEXTURE_2D, handle.Id);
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

    bool IMuteTextureCacheBackend<GlTexture>.TryCreateDynamicTexture(
        int width,
        int height,
        ReadOnlySpan<byte> rgbaPixels,
        out GlTexture handle,
        out ImTextureRef textureRef)
    {
        GlTexture glTex = default;
        OpenGl.GenTextures(new ReadOnlySpan<GlTexture>(&glTex, 1));
        OpenGl.BindTexture(OpenGl.GL_TEXTURE_2D, glTex.Id);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_MAX_LEVEL, [0]);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_MIN_FILTER, [(int)OpenGl.GL_LINEAR]);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_MAG_FILTER, [(int)OpenGl.GL_NEAREST]);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_WRAP_S, [(int)OpenGl.GL_CLAMP_TO_EDGE]);
        OpenGl.TexParameterInt(OpenGl.GL_TEXTURE_2D, OpenGl.GL_TEXTURE_WRAP_T, [(int)OpenGl.GL_CLAMP_TO_EDGE]);

        fixed (byte* ptr = rgbaPixels)
        {
            OpenGl.TexImage2D(
                OpenGl.GL_TEXTURE_2D,
                0,
                (int)OpenGl.GL_RGBA8,
                width,
                height,
                0,
                OpenGl.GL_RGBA,
                OpenGl.GL_UNSIGNED_BYTE,
                ptr);
        }
        OpenGl.BindTexture(OpenGl.GL_TEXTURE_2D, 0);

        handle = glTex;
        textureRef = new ImTextureRef { _TexID = new ImTextureID((nint)glTex.Id) };
        return true;
    }

    void IMuteTextureCacheBackend<GlTexture>.UpdateDynamicTextureRegion(
        GlTexture handle,
        int fullWidth,
        int fullHeight,
        ReadOnlySpan<byte> fullRgbaPixels,
        int dirtyX,
        int dirtyY,
        int dirtyWidth,
        int dirtyHeight)
    {
        OpenGl.BindTexture(OpenGl.GL_TEXTURE_2D, handle.Id);
        if (dirtyX == 0 && dirtyWidth == fullWidth)
        {
            fixed (byte* ptr = fullRgbaPixels)
            {
                OpenGl.TexSubImage2D(
                    OpenGl.GL_TEXTURE_2D,
                    0,
                    0,
                    dirtyY,
                    fullWidth,
                    dirtyHeight,
                    OpenGl.GL_RGBA,
                    OpenGl.GL_UNSIGNED_BYTE,
                    ptr + (dirtyY * fullWidth * 4));
            }
        }
        else
        {
            int subBytes = dirtyWidth * dirtyHeight * 4;
            byte[] rentedSub = ArrayPool<byte>.Shared.Rent(subBytes);
            try
            {
                int rowBytes = dirtyWidth * 4;
                for (int r = 0; r < dirtyHeight; r++)
                {
                    int srcOffset = ((dirtyY + r) * fullWidth + dirtyX) * 4;
                    fullRgbaPixels.Slice(srcOffset, rowBytes).CopyTo(rentedSub.AsSpan(r * rowBytes, rowBytes));
                }

                fixed (byte* subPtr = rentedSub)
                {
                    OpenGl.TexSubImage2D(
                        OpenGl.GL_TEXTURE_2D,
                        0,
                        dirtyX,
                        dirtyY,
                        dirtyWidth,
                        dirtyHeight,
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

    void IMuteTextureCacheBackend<GlTexture>.RetireTexture(
        GlTexture handle,
        bool isBuildingRenderFrame,
        bool gpuAlreadyIdle)
    {
        // OpenGL texture deletion happens immediately on the GL thread
        OpenGl.DeleteTextures([handle]);
    }

    public void RenderFrame(Action buildImGuiAction)
    {
        if (_window.FramebufferSize.X <= 0 || _window.FramebufferSize.Y <= 0)
            return;

        if (_textureCache.HasPendingStaleFilePrune)
        {
            _textureCache.ExecutePendingStaleFilePrune(gpuAlreadyIdle: true);
        }

        _imguiHost.ResetPendingStage();
        _textureCache.IsBuildingRenderFrame = true;

        ImDrawDataPtr mainDrawData;
        try
        {
            mainDrawData = _imguiHost.BuildMainFrame(
                backendNewFrame: () =>
                {
                    _imguiGlfwBackend.NewFrame();
                    _imguiOpenGlBackend.NewFrame();
                },
                buildImGuiAction: buildImGuiAction);

            // Pass 1: Render offscreen game stage at exact target resolution (e.g. 640x360, 1280x720, 1920x1080)
            if (_imguiHost.HasPendingStage && _stageFbo.Id != 0)
            {
                int stageW = _imguiHost.PendingStageWidth;
                int stageH = _imguiHost.PendingStageHeight;

                _imguiHost.BuildOffscreenStageFrame(
                    stageBackendNewFrame: () => _stageOpenGlBackend.NewFrame(),
                    renderWhileStageContextActive: stageDrawData =>
                    {
                        OpenGl.BindFramebuffer(OpenGl.GL_FRAMEBUFFER, _stageFbo);
                        OpenGl.Disable((GlCapability)OpenGl.GL_SCISSOR_TEST);
                        OpenGl.Viewport(0, 0, stageW, stageH);
                        OpenGl.ClearColor(new float4(20.0f / 255.0f, 22.0f / 255.0f, 28.0f / 255.0f, 1.0f));
                        OpenGl.Clear(GlClearBit.Color);
                        _stageOpenGlBackend.RenderDrawData(stageDrawData);
                        OpenGl.BindFramebuffer(OpenGl.GL_FRAMEBUFFER, default);
                    });
            }
        }
        finally
        {
            _textureCache.IsBuildingRenderFrame = false;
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
        _textureCache.ClearAllTextures(gpuAlreadyIdle: true);

        _imguiHost.DisposeDualContexts(
            disposeStageBackend: () => _stageOpenGlBackend.Dispose(),
            disposeMainBackend: () =>
            {
                _imguiOpenGlBackend.Dispose();
                _imguiGlfwBackend.Dispose();
            });
    }
}
