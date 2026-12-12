using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Project;

namespace MuteEngine.Runtime.Rendering;

public readonly record struct MuteGpuTexture(
    ImTextureRef TextureRef,
    int Width,
    int Height,
    DateTime LastWriteUtc,
    int FrameCount = 1,
    int TotalDurationMs = 0)
{
    public bool IsAnimated => FrameCount > 1 && TotalDurationMs > 0;
}

public readonly record struct MuteStageRenderTarget(
    bool IsValid,
    ImTextureRef TextureRef,
    int Width,
    int Height,
    float2 Uv0,
    float2 Uv1);

public readonly record struct MuteFontFamily(
    ImFontPtr Regular,
    ImFontPtr Bold = default,
    ImFontPtr Italic = default,
    ImFontPtr BoldItalic = default)
{
    public ImFontPtr Resolve(bool bold, bool italic)
    {
        if (bold && italic && !BoldItalic.IsNull())
            return BoldItalic;
        if (bold && !Bold.IsNull())
            return Bold;
        if (italic && !Italic.IsNull())
            return Italic;
        return Regular;
    }
}

public delegate void MuteDrawStageCallback(
    ImDrawListPtr drawList,
    float2 stageMin,
    float2 stageMax,
    ImFontPtr stageDialogueFont);

public interface IMuteRenderer : IDisposable
{
    string BackendName { get; }
    int2 FramebufferSize { get; }
    ImFontPtr StageDialogueFont => default;
    MuteFontFamily StageDialogueFonts => new(StageDialogueFont);
    MuteStageRenderTarget AcquireStageRenderTarget(int width, int height, MuteDrawStageCallback drawStageCallback);
    bool TryGetOrLoadTexture(string fullPath, out MuteGpuTexture texture);
    bool TryUpdateDynamicTexture(string key, int width, int height, ReadOnlySpan<byte> rgbaPixels, out MuteGpuTexture texture);
    bool TryUpdateDynamicTextureRegion(
        string key,
        int fullWidth,
        int fullHeight,
        ReadOnlySpan<byte> fullRgbaPixels,
        int dirtyX,
        int dirtyY,
        int dirtyWidth,
        int dirtyHeight,
        out MuteGpuTexture texture) =>
        TryUpdateDynamicTexture(key, fullWidth, fullHeight, fullRgbaPixels, out texture);
    void RemoveDynamicTexture(string key);
    void InvalidateTexture(string fullPath);
    void PruneStaleFileTextures() { }
    void SetAssetProvider(IMuteAssetProvider? assetProvider) { }
    void ClearTextureCache();
    void RenderFrame(Action buildImGuiAction);
}
