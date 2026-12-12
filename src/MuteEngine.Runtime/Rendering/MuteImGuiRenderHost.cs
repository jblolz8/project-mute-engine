using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace MuteEngine.Runtime.Rendering;

/// <summary>
/// Shared dual-ImGui context host (Studio workspace context + offscreen stage context),
/// stage target clamping/callback state, and common Studio styling/font-loading helpers
/// used by both Vulkan 1.3 and OpenGL 4.1 Core renderers.
/// </summary>
public unsafe sealed class MuteImGuiRenderHost
{
    public const int MinStageTargetDimension = 16;
    public const int MaxStageTargetDimension = 4096;

    private readonly List<nint> _ownedFontBuffers = new();

    public ImGuiContextPtr MainContext { get; private set; }
    public ImGuiContextPtr StageContext { get; private set; }
    public MuteFontFamily MainDialogueFonts { get; private set; }
    public MuteFontFamily StageContextDialogueFonts { get; private set; }
    public bool IsRenderingOffscreenStage { get; private set; }

    public ImFontPtr StageDialogueFont =>
        IsRenderingOffscreenStage ? StageContextDialogueFonts.Regular : MainDialogueFonts.Regular;

    public MuteFontFamily StageDialogueFonts =>
        IsRenderingOffscreenStage ? StageContextDialogueFonts : MainDialogueFonts;

    public MuteDrawStageCallback? PendingStageCallback { get; private set; }
    public int PendingStageWidth { get; private set; }
    public int PendingStageHeight { get; private set; }

    public bool HasPendingStage =>
        PendingStageCallback != null && PendingStageWidth > 0 && PendingStageHeight > 0;

    public static (int Width, int Height) ClampStageTargetSize(int width, int height) => (
        Math.Clamp(width, MinStageTargetDimension, MaxStageTargetDimension),
        Math.Clamp(height, MinStageTargetDimension, MaxStageTargetDimension));

    public void InitializeDualContexts(
        Action initStageBackend,
        Action initMainBackend,
        byte[]? customDialogueFontTtf = null)
    {
        ArgumentNullException.ThrowIfNull(initStageBackend);
        ArgumentNullException.ThrowIfNull(initMainBackend);

        // 1. Offscreen Stage ImGui Context (for true debug-resolution stage rendering)
        StageContext = CreateConfiguredContext(customDialogueFontTtf, out var stageFonts);
        StageContextDialogueFonts = stageFonts;
        initStageBackend();
        ApplyStudioStyle();

        // 2. Main Studio Workspace ImGui Context (stays active by default for GLFW input callbacks)
        MainContext = CreateConfiguredContext(customDialogueFontTtf, out var mainFonts);
        MainDialogueFonts = mainFonts;
        initMainBackend();
        ApplyStudioStyle();
    }

    public MuteStageRenderTarget AcquireStageRenderTarget(
        int width,
        int height,
        MuteDrawStageCallback drawStageCallback,
        Func<int, int, (bool IsValid, ImTextureRef TextureRef)> ensureBackendTarget,
        float2 uv0,
        float2 uv1)
    {
        ArgumentNullException.ThrowIfNull(drawStageCallback);
        ArgumentNullException.ThrowIfNull(ensureBackendTarget);

        var (targetW, targetH) = ClampStageTargetSize(width, height);
        var (isValid, texRef) = ensureBackendTarget(targetW, targetH);

        PendingStageCallback = drawStageCallback;
        PendingStageWidth = targetW;
        PendingStageHeight = targetH;

        return new MuteStageRenderTarget(
            IsValid: isValid,
            TextureRef: texRef,
            Width: targetW,
            Height: targetH,
            Uv0: uv0,
            Uv1: uv1);
    }

    public void ResetPendingStage()
    {
        PendingStageCallback = null;
        PendingStageWidth = 0;
        PendingStageHeight = 0;
    }

    public ImDrawDataPtr BuildMainFrame(Action backendNewFrame, Action buildImGuiAction)
    {
        ImGui.SetCurrentContext(MainContext);
        backendNewFrame();
        ImGui.NewFrame();
        ImString.SharedStorage.Reset();

        buildImGuiAction();

        ImGui.Render();
        return ImGui.GetDrawData();
    }

    public ImDrawDataPtr BuildOffscreenStageFrame(
        Action stageBackendNewFrame,
        Action<ImDrawDataPtr>? renderWhileStageContextActive = null)
    {
        IsRenderingOffscreenStage = true;
        ImGui.SetCurrentContext(StageContext);
        try
        {
            var stageIo = ImGui.GetIO();
            stageIo.DisplaySize = new float2(PendingStageWidth, PendingStageHeight);
            stageIo.DisplayFramebufferScale = new float2(1.0f, 1.0f);
            stageIo.DeltaTime = 1.0f / 60.0f;

            stageBackendNewFrame();
            ImGui.NewFrame();
            ImString.SharedStorage.Reset();

            RecordOffscreenStageWindow(
                PendingStageWidth,
                PendingStageHeight,
                StageContextDialogueFonts.Regular,
                PendingStageCallback!);

            ImGui.Render();
            var stageDrawData = ImGui.GetDrawData();
            renderWhileStageContextActive?.Invoke(stageDrawData);
            return stageDrawData;
        }
        finally
        {
            ImGui.SetCurrentContext(MainContext);
            IsRenderingOffscreenStage = false;
        }
    }

    public T RunInMainContext<T>(Func<T> action)
    {
        var prev = ImGui.GetCurrentContext();
        bool switched = !prev.Equals(MainContext);
        if (switched)
            ImGui.SetCurrentContext(MainContext);
        try
        {
            return action();
        }
        finally
        {
            if (switched)
                ImGui.SetCurrentContext(prev);
        }
    }

    public void RunInMainContext(Action action)
    {
        var prev = ImGui.GetCurrentContext();
        bool switched = !prev.Equals(MainContext);
        if (switched)
            ImGui.SetCurrentContext(MainContext);
        try
        {
            action();
        }
        finally
        {
            if (switched)
                ImGui.SetCurrentContext(prev);
        }
    }

    public void RunInStageContext(Action action)
    {
        var prev = ImGui.GetCurrentContext();
        bool switched = !prev.Equals(StageContext);
        if (switched)
            ImGui.SetCurrentContext(StageContext);
        try
        {
            action();
        }
        finally
        {
            if (switched)
                ImGui.SetCurrentContext(prev);
        }
    }

    public void DisposeDualContexts(Action disposeStageBackend, Action disposeMainBackend)
    {
        if (!StageContext.Equals(default))
        {
            ImGui.SetCurrentContext(StageContext);
            disposeStageBackend();
            ImGui.DestroyContext(StageContext);
            StageContext = default;
        }

        if (!MainContext.Equals(default))
        {
            ImGui.SetCurrentContext(MainContext);
            disposeMainBackend();
            ImGui.DestroyContext(MainContext);
            MainContext = default;
        }

        IsRenderingOffscreenStage = false;
        ResetPendingStage();
        FreeOwnedFontBuffers();
    }

    private void FreeOwnedFontBuffers()
    {
        for (int i = 0; i < _ownedFontBuffers.Count; i++)
        {
            if (_ownedFontBuffers[i] != 0)
            {
                NativeMemory.Free((void*)_ownedFontBuffers[i]);
            }
        }
        _ownedFontBuffers.Clear();
    }

    public static void ApplyStudioStyle()
    {
        // Barebones base Dear ImGui dark theme — no custom rounding, padding, or margin overrides.
        ImGui.StyleColorsDark();
    }

    public static MuteFontFamily LoadStageDialogueFontFamily(ImGuiIOPtr io) =>
        LoadStageDialogueFontFamily(io, customDialogueFontTtf: null, ownedFontBuffers: null);

    private static MuteFontFamily LoadStageDialogueFontFamily(
        ImGuiIOPtr io,
        byte[]? customDialogueFontTtf,
        List<nint>? ownedFontBuffers)
    {
        // Keep Font 0 as ImGui's default crisp monospace font for the Studio IDE & Script Editor
        io.Fonts.AddFontDefault(default);

        if (customDialogueFontTtf is { Length: > 0 } && ownedFontBuffers != null)
        {
            var customFont = TryAddFontFromMemory(io, customDialogueFontTtf, 45.0f, ownedFontBuffers);
            if (!customFont.IsNull())
            {
                return new MuteFontFamily(
                    Regular: customFont,
                    Bold: customFont,
                    Italic: customFont,
                    BoldItalic: customFont);
            }
        }

        (string Regular, string Bold, string Italic, string BoldItalic)[] families =
        [
            (
                @"C:\Windows\Fonts\segoeui.ttf",
                @"C:\Windows\Fonts\segoeuib.ttf",
                @"C:\Windows\Fonts\segoeuii.ttf",
                @"C:\Windows\Fonts\segoeuiz.ttf"
            ),
            (
                @"C:\Windows\Fonts\arial.ttf",
                @"C:\Windows\Fonts\arialbd.ttf",
                @"C:\Windows\Fonts\ariali.ttf",
                @"C:\Windows\Fonts\arialbi.ttf"
            ),
            (
                "/System/Library/Fonts/Supplemental/Arial.ttf",
                "/System/Library/Fonts/Supplemental/Arial Bold.ttf",
                "/System/Library/Fonts/Supplemental/Arial Italic.ttf",
                "/System/Library/Fonts/Supplemental/Arial Bold Italic.ttf"
            ),
            (
                "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
                "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
                "/usr/share/fonts/truetype/dejavu/DejaVuSans-Oblique.ttf",
                "/usr/share/fonts/truetype/dejavu/DejaVuSans-BoldOblique.ttf"
            )
        ];

        static ImFontPtr TryAddFont(ImGuiIOPtr ioPtr, string path)
        {
            if (!File.Exists(path))
                return default;
            try
            {
                return ioPtr.Fonts.AddFontFromFileTTF(path, 45.0f, default, default);
            }
            catch
            {
                return default;
            }
        }

        foreach (var fam in families)
        {
            var reg = TryAddFont(io, fam.Regular);
            if (!reg.IsNull())
            {
                var bold = TryAddFont(io, fam.Bold);
                var italic = TryAddFont(io, fam.Italic);
                var boldItalic = TryAddFont(io, fam.BoldItalic);
                return new MuteFontFamily(
                    Regular: reg,
                    Bold: bold.IsNull() ? reg : bold,
                    Italic: italic.IsNull() ? reg : italic,
                    BoldItalic: boldItalic.IsNull() ? (!bold.IsNull() ? bold : reg) : boldItalic);
            }
        }

        return default;
    }

    public static void RecordOffscreenStageWindow(
        int width,
        int height,
        ImFontPtr stageDialogueFont,
        MuteDrawStageCallback callback)
    {
        ImGui.SetNextWindowPos(new float2(0, 0), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, height), ImGuiCond.Always);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
                    ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoInputs;

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0.0f);
        try
        {
            if (ImGui.Begin("##OffscreenStageTargetHost"u8, flags))
            {
                var dl = ImGui.GetWindowDrawList();
                callback(dl, new float2(0, 0), new float2(width, height), stageDialogueFont);
            }
        }
        finally
        {
            ImGui.End();
            ImGui.PopStyleVar(2);
        }
    }

    private static ImFontPtr TryAddFontFromMemory(
        ImGuiIOPtr io,
        byte[] fontBytes,
        float sizePixels,
        List<nint> ownedFontBuffers)
    {
        if (fontBytes.Length < 12)
            return default;

        // Basic TrueType / OpenType magic validation so dummy/corrupt bytes never crash stb_truetype
        bool looksValidTtf =
            (fontBytes[0] == 0x00 && fontBytes[1] == 0x01 && fontBytes[2] == 0x00 && fontBytes[3] == 0x00) ||
            (fontBytes[0] == (byte)'O' && fontBytes[1] == (byte)'T' && fontBytes[2] == (byte)'T' && fontBytes[3] == (byte)'O') ||
            (fontBytes[0] == (byte)'t' && fontBytes[1] == (byte)'r' && fontBytes[2] == (byte)'u' && fontBytes[3] == (byte)'e') ||
            (fontBytes[0] == (byte)'t' && fontBytes[1] == (byte)'t' && fontBytes[2] == (byte)'c' && fontBytes[3] == (byte)'f');
        if (!looksValidTtf)
            return default;

        void* nativeBuf = null;
        try
        {
            nativeBuf = NativeMemory.Alloc((nuint)fontBytes.Length);
            fontBytes.AsSpan().CopyTo(new Span<byte>(nativeBuf, fontBytes.Length));

            ImFontConfig cfg = new()
            {
                FontDataOwnedByAtlas = false,
                OversampleH = 2,
                OversampleV = 1,
                PixelSnapH = false,
                GlyphMaxAdvanceX = float.MaxValue,
                RasterizerMultiply = 1.0f,
                RasterizerDensity = 1.0f,
                EllipsisChar = 0
            };

            ImFontPtr added = ImGui.PInvoke.ImFontAtlas_AddFontFromMemoryTTF(
                io.Fonts,
                nativeBuf,
                fontBytes.Length,
                sizePixels,
                &cfg,
                null);

            if (!added.IsNull())
            {
                ownedFontBuffers.Add((nint)nativeBuf);
                nativeBuf = null;
                return added;
            }
        }
        catch
        {
            // Fall back to system font family cleanly
        }
        finally
        {
            if (nativeBuf != null)
            {
                NativeMemory.Free(nativeBuf);
            }
        }

        return default;
    }

    private ImGuiContextPtr CreateConfiguredContext(byte[]? customDialogueFontTtf, out MuteFontFamily dialogueFonts)
    {
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);
        var io = ImGui.GetIO();
        io.IniFilename = null;
        io.ConfigFlags &= ~ImGuiConfigFlags.NavEnableKeyboard;
        dialogueFonts = LoadStageDialogueFontFamily(io, customDialogueFontTtf, _ownedFontBuffers);
        return ctx;
    }
}
