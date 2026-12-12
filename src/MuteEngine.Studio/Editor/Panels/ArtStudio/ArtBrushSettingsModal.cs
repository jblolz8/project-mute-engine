using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Art;
using MuteEngine.Runtime.Rendering;
using MuteEngine.Studio.Settings;

namespace MuteEngine.Studio.Editor.Panels.ArtStudio;

/// <summary>
/// Dedicated Brush Settings modal window allowing artists to customize brush dab profiles,
/// Wash vs. Build-Up glazing, sampled tip masks, paper/canvas grain, scatter, and per-stroke
/// color jitter with a live stroke preview, and Overwrite, Save as New, or Delete presets.
/// </summary>
public sealed class ArtBrushSettingsModal
{
    public const string LivePreviewTextureKey = "art_brush_settings_live_preview";
    public const int LivePreviewWidth = 340;
    public const int LivePreviewHeight = 76;

    private static readonly MuteBrushKind[] AllBrushKinds =
    [
        MuteBrushKind.Pixel,
        MuteBrushKind.PixelPressure,
        MuteBrushKind.HardRound,
        MuteBrushKind.SoftRound,
        MuteBrushKind.Airbrush
    ];

    private static readonly MuteBrushTipMaskKind[] AllTipMasks =
    [
        MuteBrushTipMaskKind.None,
        MuteBrushTipMaskKind.SoftBristleCluster,
        MuteBrushTipMaskKind.FlatBristle,
        MuteBrushTipMaskKind.ChalkDry,
        MuteBrushTipMaskKind.SpongeCells,
        MuteBrushTipMaskKind.SplatterSpeckles
    ];

    private static readonly MuteBrushTipRotationMode[] AllTipRotations =
    [
        MuteBrushTipRotationMode.Fixed,
        MuteBrushTipRotationMode.StrokeAngle,
        MuteBrushTipRotationMode.Random360
    ];

    private static readonly MuteBrushGrainKind[] AllGrainKinds =
    [
        MuteBrushGrainKind.None,
        MuteBrushGrainKind.FinePaper,
        MuteBrushGrainKind.TorchonPaper,
        MuteBrushGrainKind.DottedSketch,
        MuteBrushGrainKind.CanvasWeave,
        MuteBrushGrainKind.RockGrain
    ];

    private bool _pendingOpenPopup;
    private bool _lightPreviewBackdrop;
    private readonly ImInputString _nameInput = new(96, "Hard Round Brush"u8);
    private readonly MuteBrushPreset _draft = new()
    {
        Name = "Hard Round Brush",
        Kind = MuteBrushKind.HardRound
    };

    private readonly byte[] _livePreviewScratchRgba = new byte[LivePreviewWidth * LivePreviewHeight * 4];
    private readonly MuteBrushStrokeContext _previewStrokeContext = new();
    private int _cachedPreviewHash;
    private uint _cachedPreviewColorPacked;
    private MuteGpuTexture _cachedPreviewTexture;

    public MuteBrushPreset WorkingDraft => _draft;

    public void Open(MuteBrushPreset sourcePreset)
    {
        ArgumentNullException.ThrowIfNull(sourcePreset);
        _draft.CopyFrom(sourcePreset);
        // Initialize DefaultSize to the current working Size if the artist resized it before opening settings
        _draft.DefaultSize = Math.Clamp(sourcePreset.Size, MuteBrushPreset.MinSize, MuteBrushPreset.MaxSize);
        _draft.Size = _draft.DefaultSize;
        _draft.Sanitize("Brush", syncSizeToDefault: true);
        _nameInput.Value16 = _draft.Name;
        _cachedPreviewHash = 0;
        _pendingOpenPopup = true;
    }

    public void ReleaseGpuTextures(IMuteRenderer renderer)
    {
        renderer.RemoveDynamicTexture(LivePreviewTextureKey);
        _cachedPreviewTexture = default;
        _cachedPreviewHash = 0;
        _previewStrokeContext.ResetBuffers();
    }

    public void Draw(
        List<MuteBrushPreset> presets,
        ref int activePresetIndex,
        (byte R, byte G, byte B) activeBrushColor,
        IMuteRenderer renderer,
        MuteStudioSettings settings,
        Action<string> onStatusMessage)
    {
        if (_pendingOpenPopup)
        {
            ImGui.OpenPopup("Brush Settings##Modal"u8);
            _pendingOpenPopup = false;
        }

        ImGui.SetNextWindowSize(new float2(520.0f, 600.0f), ImGuiCond.FirstUseEver);
        if (!ImGui.BeginPopupModal("Brush Settings##Modal"u8))
            return;

        activePresetIndex = Math.Clamp(activePresetIndex, 0, Math.Max(0, presets.Count - 1));
        string currentTargetName = presets.Count > 0 ? presets[activePresetIndex].Name : "Preset";

        // 1. Live Two-Stroke Preview Banner
        DrawLiveStrokePreviewBanner(activeBrushColor, renderer);

        ImGui.Spacing();
        ImGui.Separator();

        // 2. Scrollable Brush Parameter Editor
        float footerReserveHeight = 62.0f;
        float scrollHeight = MathF.Max(160.0f, ImGui.GetContentRegionAvail().Y - footerReserveHeight);
        if (ImGui.BeginChild("##BrushSettingsScrollRegion"u8, new float2(0.0f, scrollHeight), ImGuiChildFlags.None))
        {
            // --- Identity & Core Profile ---
            ImGui.Text("Preset Identity & Core Profile"u8);
            if (ImGui.InputText("Preset Name##BrushSetName"u8, _nameInput))
            {
                string trimmed = _nameInput.ToString().Trim();
                if (!string.IsNullOrEmpty(trimmed))
                    _draft.Name = trimmed;
            }

            if (ImGui.BeginCombo("Dab Profile##BrushSetKind"u8, _draft.Kind.ToDisplayName()))
            {
                foreach (var kind in AllBrushKinds)
                {
                    bool isSel = _draft.Kind == kind;
                    if (ImGui.Selectable(kind.ToDisplayName(), isSel))
                    {
                        _draft.Kind = kind;
                    }
                }
                ImGui.EndCombo();
            }

            if (ImGui.BeginCombo("Tip Mask##BrushSetTipMask"u8, _draft.TipMask.ToDisplayName()))
            {
                foreach (var tip in AllTipMasks)
                {
                    bool isSel = _draft.TipMask == tip;
                    if (ImGui.Selectable(tip.ToDisplayName(), isSel))
                    {
                        _draft.TipMask = tip;
                    }
                }
                ImGui.EndCombo();
            }

            ImGui.AlignTextToFramePadding();
            ImGui.Text("Paint Mode:"u8);
            ImGui.SameLine();
            if (ImGui.RadioButton("Build-Up##AccumBuildUp"u8, _draft.AccumulationMode == MuteBrushAccumulationMode.BuildUp))
                _draft.AccumulationMode = MuteBrushAccumulationMode.BuildUp;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Overlapping dabs within the same stroke continue darkening/accumulating opacity."u8);

            ImGui.SameLine();
            if (ImGui.RadioButton("Wash (Glaze)##AccumWash"u8, _draft.AccumulationMode == MuteBrushAccumulationMode.Wash))
                _draft.AccumulationMode = MuteBrushAccumulationMode.Wash;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Caps a single stroke at Opacity % (even when dabs overlap) while glazing smoothly across separate strokes."u8);

            ImGui.Spacing();
            ImGui.Separator();

            // --- Stroke & Stylus Dynamics ---
            ImGui.Text("Stroke & Stylus Dynamics"u8);

            float defSize = _draft.DefaultSize;
            if (ImGui.SliderFloat("Default Size (px)##BrushSetSize"u8, ref defSize, MuteBrushPreset.MinSize, 300.0f, "%.1f px"))
            {
                _draft.DefaultSize = Math.Clamp(defSize, MuteBrushPreset.MinSize, MuteBrushPreset.MaxSize);
                _draft.Size = _draft.DefaultSize;
            }

            int opacityPct = (int)MathF.Round(_draft.Opacity * 100.0f);
            if (ImGui.SliderInt("Opacity %##BrushSetOpacity"u8, ref opacityPct, 1, 100))
            {
                _draft.Opacity = Math.Clamp(opacityPct / 100.0f, MuteBrushPreset.MinOpacity, MuteBrushPreset.MaxOpacity);
            }

            int flowPct = (int)MathF.Round(_draft.Flow * 100.0f);
            if (ImGui.SliderInt("Flow %##BrushSetFlow"u8, ref flowPct, 1, 100))
            {
                _draft.Flow = Math.Clamp(flowPct / 100.0f, MuteBrushPreset.MinFlow, MuteBrushPreset.MaxFlow);
            }

            int spacingPct = (int)MathF.Round(_draft.SpacingRatio * 100.0f);
            if (ImGui.SliderInt("Dab Spacing %##BrushSetSpacing"u8, ref spacingPct, 3, 100))
            {
                _draft.SpacingRatio = Math.Clamp(spacingPct / 100.0f, MuteBrushPreset.MinSpacingRatio, MuteBrushPreset.MaxSpacingRatio);
            }

            bool pSize = _draft.UsesPressureSize;
            if (ImGui.Checkbox("Stylus Pressure -> Size##BrushSetPSize"u8, ref pSize))
                _draft.UsesPressureSize = pSize;

            ImGui.SameLine();
            bool pOpac = _draft.UsesPressureOpacity;
            if (ImGui.Checkbox("Stylus Pressure -> Opacity##BrushSetPOpac"u8, ref pOpac))
                _draft.UsesPressureOpacity = pOpac;

            ImGui.Spacing();
            ImGui.Separator();

            // --- Tip Geometry & Scatter ---
            ImGui.Text("Tip Geometry & Scatter"u8);

            float aspect = _draft.TipAspect;
            if (ImGui.SliderFloat("Tip Aspect Ratio##BrushSetAspect"u8, ref aspect, 0.15f, MuteBrushPreset.MaxTipAspect, "%.2f"))
                _draft.TipAspect = Math.Clamp(aspect, MuteBrushPreset.MinTipAspect, MuteBrushPreset.MaxTipAspect);

            int sharpnessPct = (int)MathF.Round(_draft.TipSharpness * 100.0f);
            if (ImGui.SliderInt("Edge Sharpness %##BrushSetSharp"u8, ref sharpnessPct, 0, 100))
                _draft.TipSharpness = Math.Clamp(sharpnessPct / 100.0f, MuteBrushPreset.MinTipSharpness, MuteBrushPreset.MaxTipSharpness);

            if (ImGui.BeginCombo("Tip Rotation##BrushSetRot"u8, _draft.TipRotation.ToDisplayName()))
            {
                foreach (var rot in AllTipRotations)
                {
                    bool isSel = _draft.TipRotation == rot;
                    if (ImGui.Selectable(rot.ToDisplayName(), isSel))
                        _draft.TipRotation = rot;
                }
                ImGui.EndCombo();
            }

            float angleDeg = _draft.TipAngleDegrees;
            if (ImGui.SliderFloat("Tip Angle (°)##BrushSetAngle"u8, ref angleDeg, MuteBrushPreset.MinTipAngleDegrees, MuteBrushPreset.MaxTipAngleDegrees, "%.0f°"))
                _draft.TipAngleDegrees = Math.Clamp(angleDeg, MuteBrushPreset.MinTipAngleDegrees, MuteBrushPreset.MaxTipAngleDegrees);

            int scatterPct = (int)MathF.Round(_draft.Scatter * 100.0f);
            if (ImGui.SliderInt("Dab Scatter %##BrushSetScatter"u8, ref scatterPct, 0, 150))
                _draft.Scatter = Math.Clamp(scatterPct / 100.0f, MuteBrushPreset.MinScatter, MuteBrushPreset.MaxScatter);

            ImGui.Spacing();
            ImGui.Separator();

            // --- Paper / Canvas Grain ---
            ImGui.Text("Paper / Canvas Grain Texture"u8);

            if (ImGui.BeginCombo("Grain Pattern##BrushSetGrain"u8, _draft.GrainKind.ToDisplayName()))
            {
                foreach (var grain in AllGrainKinds)
                {
                    bool isSel = _draft.GrainKind == grain;
                    if (ImGui.Selectable(grain.ToDisplayName(), isSel))
                    {
                        _draft.GrainKind = grain;
                        if (grain != MuteBrushGrainKind.None && _draft.GrainStrength <= 0.001f)
                            _draft.GrainStrength = 0.50f;
                    }
                }
                ImGui.EndCombo();
            }

            if (_draft.GrainKind != MuteBrushGrainKind.None)
            {
                int grainStrengthPct = (int)MathF.Round(_draft.GrainStrength * 100.0f);
                if (ImGui.SliderInt("Grain Strength %##BrushSetGrainStr"u8, ref grainStrengthPct, 0, 100))
                    _draft.GrainStrength = Math.Clamp(grainStrengthPct / 100.0f, MuteBrushPreset.MinGrainStrength, MuteBrushPreset.MaxGrainStrength);

                float grainScale = _draft.GrainScale;
                if (ImGui.SliderFloat("Grain Scale##BrushSetGrainScale"u8, ref grainScale, 0.25f, 4.0f, "%.2fx"))
                    _draft.GrainScale = Math.Clamp(grainScale, MuteBrushPreset.MinGrainScale, MuteBrushPreset.MaxGrainScale);

                bool randOffset = _draft.GrainRandomOffset;
                if (ImGui.Checkbox("Randomize Grain Offset per Stroke##BrushSetGrainOff"u8, ref randOffset))
                    _draft.GrainRandomOffset = randOffset;

                bool tooth = _draft.GrainPressureTooth;
                if (ImGui.Checkbox("Light-Pressure Paper Tooth (Fills Valleys at High Pressure)##BrushSetTooth"u8, ref tooth))
                    _draft.GrainPressureTooth = tooth;
            }

            ImGui.Spacing();
            ImGui.Separator();

            // --- Per-Stroke Color Dynamics ---
            ImGui.Text("Per-Stroke Color Jitter"u8);

            int hueJitPct = (int)MathF.Round(_draft.HueJitter * 100.0f);
            if (ImGui.SliderInt("Hue Jitter (±%)##BrushSetHueJit"u8, ref hueJitPct, 0, 50))
                _draft.HueJitter = Math.Clamp(hueJitPct / 100.0f, MuteBrushPreset.MinColorJitter, MuteBrushPreset.MaxColorJitter);

            int satJitPct = (int)MathF.Round(_draft.SaturationJitter * 100.0f);
            if (ImGui.SliderInt("Saturation Jitter (±%)##BrushSetSatJit"u8, ref satJitPct, 0, 50))
                _draft.SaturationJitter = Math.Clamp(satJitPct / 100.0f, MuteBrushPreset.MinColorJitter, MuteBrushPreset.MaxColorJitter);
        }
        ImGui.EndChild();

        // 3. Modal Footer Actions: Overwrite / Save as New / Delete / Cancel
        ImGui.Separator();
        ImGui.TextDisabled($"Editing from: {currentTargetName}");

        string typedName = _nameInput.ToString().Trim();
        if (!string.IsNullOrEmpty(typedName))
            _draft.Name = typedName;

        ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.18f, 0.44f, 0.68f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.24f, 0.52f, 0.78f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.14f, 0.36f, 0.58f, 1.0f));
        if (ImGui.Button("Overwrite Selected##BrushSetOverwrite"u8))
        {
            settings.OverwriteBrushPresetAt(presets, activePresetIndex, _draft, onStatusMessage);
            ImGui.PopStyleColor(3);
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }
        ImGui.PopStyleColor(3);

        ImGui.SameLine(0.0f, 6.0f);
        ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.18f, 0.52f, 0.36f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.22f, 0.62f, 0.43f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.14f, 0.42f, 0.29f, 1.0f));
        if (ImGui.Button("Save as New Preset##BrushSetSaveNew"u8))
        {
            string baseName = _draft.Name;
            if (presets.Count > 0 && string.Equals(baseName, presets[activePresetIndex].Name, StringComparison.OrdinalIgnoreCase))
            {
                _draft.Name = $"{baseName} Copy";
                _nameInput.Value16 = _draft.Name;
            }
            activePresetIndex = settings.SaveNewBrushPreset(presets, _draft, onStatusMessage);
            ImGui.PopStyleColor(3);
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }
        ImGui.PopStyleColor(3);

        ImGui.SameLine(0.0f, 6.0f);
        bool canDelete = presets.Count > 1;
        if (!canDelete)
            ImGui.BeginDisabled();

        ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.56f, 0.20f, 0.22f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.68f, 0.25f, 0.28f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.46f, 0.16f, 0.18f, 1.0f));
        bool deleteClicked = ImGui.Button("Delete Preset##BrushSetDelete"u8);
        ImGui.PopStyleColor(3);

        if (!canDelete)
        {
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Cannot delete the last remaining brush preset."u8);
        }
        else if (deleteClicked)
        {
            settings.TryDeleteBrushPresetAt(presets, ref activePresetIndex, onStatusMessage);
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        ImGui.SameLine(0.0f, 10.0f);
        if (ImGui.Button("Cancel##BrushSetCancel"u8))
        {
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void DrawLiveStrokePreviewBanner((byte R, byte G, byte B) activeBrushColor, IMuteRenderer renderer)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("Live Brush Stroke Preview (2 Overlapping Strokes):"u8);
        ImGui.SameLine();
        if (ImGui.SmallButton(_lightPreviewBackdrop ? "Paper Backdrop##PrevBgToggle"u8 : "Dark Backdrop##PrevBgToggle"u8))
        {
            _lightPreviewBackdrop = !_lightPreviewBackdrop;
        }

        var (pr, pg, pb) = ResolveReadablePreviewColor(activeBrushColor, _lightPreviewBackdrop, _draft.HueJitter > 0.001f);
        uint packedColor = (uint)(pr | (pg << 8) | (pb << 16));
        _draft.Size = _draft.DefaultSize;
        int hash = _draft.ComputePreviewHash();

        if (_cachedPreviewTexture.Width != LivePreviewWidth ||
            _cachedPreviewTexture.Height != LivePreviewHeight ||
            _cachedPreviewHash != hash ||
            _cachedPreviewColorPacked != packedColor)
        {
            MuteArtRasterizer.RenderBrushSettingsLivePreview(
                _livePreviewScratchRgba,
                LivePreviewWidth,
                LivePreviewHeight,
                _draft,
                pr,
                pg,
                pb,
                _previewStrokeContext);
            if (renderer.TryUpdateDynamicTexture(
                LivePreviewTextureKey,
                LivePreviewWidth,
                LivePreviewHeight,
                _livePreviewScratchRgba,
                out var tex))
            {
                _cachedPreviewTexture = tex;
                _cachedPreviewHash = hash;
                _cachedPreviewColorPacked = packedColor;
            }
        }

        float availW = MathF.Max(160.0f, ImGui.GetContentRegionAvail().X);
        ImGui.InvisibleButton("##BrushSettingsPreviewCanvas"u8, new float2(availW, LivePreviewHeight));
        float2 rectMin = ImGui.GetItemRectMin();
        float2 rectMax = ImGui.GetItemRectMax();

        var dl = ImGui.GetWindowDrawList();
        uint bgCol = _lightPreviewBackdrop
            ? MuteStudioTheme.PackCol(240, 238, 232, 255)
            : MuteStudioTheme.PackCol(18, 21, 28, 255);
        dl.AddRectFilled(rectMin, rectMax, bgCol, 4.0f);

        if (_cachedPreviewTexture.Width > 0 && _cachedPreviewTexture.Height > 0)
        {
            dl.AddImage(_cachedPreviewTexture.TextureRef, rectMin, rectMax);
        }

        dl.AddRect(rectMin, rectMax, MuteStudioTheme.PackCol(68, 76, 94, 240), 4.0f);
    }

    private static (byte R, byte G, byte B) ResolveReadablePreviewColor(
        (byte R, byte G, byte B) activeColor,
        bool lightBackdrop,
        bool hasHueJitter)
    {
        MuteArtColor.RgbToHsv(activeColor.R, activeColor.G, activeColor.B, out _, out float s, out float v);

        // If Hue Jitter is enabled and the active color is completely grayscale, use a chromatic accent
        // in the preview banner so the artist can immediately see per-stroke hue variation.
        if (hasHueJitter && s < 0.08f)
        {
            return lightBackdrop ? ((byte)38, (byte)118, (byte)210) : ((byte)102, (byte)188, (byte)250);
        }

        if (lightBackdrop && v > 0.86f && s < 0.20f)
            return (36, 42, 54);
        if (!lightBackdrop && v < 0.22f)
            return (232, 238, 248);

        return activeColor;
    }
}
