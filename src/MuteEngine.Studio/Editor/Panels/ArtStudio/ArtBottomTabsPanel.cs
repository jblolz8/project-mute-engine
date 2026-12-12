using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Art;
using MuteEngine.Runtime.Rendering;
using MuteEngine.Studio.Settings;

namespace MuteEngine.Studio.Editor.Panels.ArtStudio;

public enum ArtBottomSubTab
{
    BrushPresets,
    ToolOptions
}

/// <summary>
/// Cohesive state container for active Art Studio tool options shared between <see cref="ArtStudioPanel"/>
/// and <see cref="ArtBottomTabsPanel"/>.
/// </summary>
public sealed class ArtToolOptionsState
{
    public bool IsEraserMode { get; set; }
    public MuteBrushStabilizerSettings Stabilizer { get; } = new();
    public MuteResampleFilter TransformFilter { get; set; } = MuteResampleFilter.Lanczos3;
    public int FillTolerance { get; set; } = 16;
    public bool FillSampleAllLayers { get; set; } = true;
    public MuteShapeDrawMode ShapeDrawMode { get; set; } = MuteShapeDrawMode.StrokeOnly;
    public float ShapeStrokeThickness { get; set; } = 4.0f;
    public MuteSelectionCombineMode SelectionCombineMode { get; set; } = MuteSelectionCombineMode.Replace;
}

/// <summary>
/// Bottom-right pane of Art Studio containing two tabs:
/// 1. <c>Brush Presets</c> (curated default &amp; custom brushes with dynamic stroke preview thumbnails + Brush Settings modal launcher).
/// 2. <c>Tool Options</c> (contextual settings for Brush Smoothing/Stabilizer, Transform filter, Fill, Shapes, Selections).
/// </summary>
public sealed class ArtBottomTabsPanel
{
    public const int BrushPreviewWidth = 84;
    public const int BrushPreviewHeight = 26;

    private readonly record struct PresetPreviewCacheSlot(
        int PreviewHash,
        MuteGpuTexture Texture);

    private readonly List<PresetPreviewCacheSlot> _previewSlots = new();
    private readonly byte[] _previewScratchRgba = new byte[BrushPreviewWidth * BrushPreviewHeight * 4];
    private readonly MuteBrushStrokeContext _previewStrokeContext = new();

    public ArtBottomSubTab ActiveSubTab { get; set; } = ArtBottomSubTab.BrushPresets;
    public int CachedPreviewSlotCount => _previewSlots.Count;

    public static string GetPresetPreviewTextureKey(int slotIndex) => $"art_brush_preset_thumb_{slotIndex}";

    public void ReleaseGpuTextures(IMuteRenderer renderer)
    {
        for (int i = 0; i < _previewSlots.Count; i++)
        {
            renderer.RemoveDynamicTexture(GetPresetPreviewTextureKey(i));
        }
        _previewSlots.Clear();
        _previewStrokeContext.ResetBuffers();
    }

    public void Draw(
        float x,
        float y,
        float width,
        float height,
        MuteArtTool activeTool,
        List<MuteBrushPreset> presets,
        ref int activePresetIndex,
        ArtToolOptionsState toolOptions,
        OpenArtTab? activeTab,
        IMuteRenderer renderer,
        MuteStudioSettings settings,
        Action onOpenBrushSettings,
        Action<string> onStatusMessage)
    {
        ImGui.SetNextWindowPos(new float2(x, y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, height), ImGuiCond.Always);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings |
                    ImGuiWindowFlags.NoBringToFrontOnFocus;

        if (ImGui.Begin("##ArtStudioBottomTabsPanel", flags))
        {
            // Sub-tab switcher header
            DrawSubTabHeaderButton("Brush Presets", ArtBottomSubTab.BrushPresets);
            ImGui.SameLine(0.0f, 4.0f);
            DrawSubTabHeaderButton("Tool Options", ArtBottomSubTab.ToolOptions);

            ImGui.Separator();

            if (ImGui.BeginChild("##ArtBottomSubTabContent", new float2(0, 0), ImGuiChildFlags.None))
            {
                if (ActiveSubTab == ArtBottomSubTab.BrushPresets)
                {
                    DrawBrushPresetsTab(presets, ref activePresetIndex, renderer, settings, onOpenBrushSettings, onStatusMessage);
                }
                else
                {
                    DrawToolOptionsTab(
                        activeTool,
                        presets,
                        activePresetIndex,
                        toolOptions,
                        activeTab,
                        onOpenBrushSettings,
                        onStatusMessage);
                }
            }
            ImGui.EndChild();
        }
        ImGui.End();
    }

    private void DrawSubTabHeaderButton(string label, ArtBottomSubTab tab)
    {
        bool active = ActiveSubTab == tab;
        if (active)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.20f, 0.44f, 0.68f, 1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.25f, 0.50f, 0.76f, 1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.16f, 0.38f, 0.60f, 1.0f));
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.15f, 0.17f, 0.21f, 1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.22f, 0.25f, 0.30f, 1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.18f, 0.36f, 0.56f, 1.0f));
        }

        if (ImGui.Button(label))
        {
            ActiveSubTab = tab;
        }
        ImGui.PopStyleColor(3);
    }

    private MuteGpuTexture GetOrUpdatePresetPreviewTexture(int slotIndex, MuteBrushPreset preset, IMuteRenderer renderer)
    {
        while (_previewSlots.Count <= slotIndex)
        {
            _previewSlots.Add(new PresetPreviewCacheSlot(0, default));
        }

        int hash = preset.ComputePreviewHash();
        var cached = _previewSlots[slotIndex];
        if (cached.Texture.Width == BrushPreviewWidth &&
            cached.Texture.Height == BrushPreviewHeight &&
            cached.PreviewHash == hash)
        {
            return cached.Texture;
        }

        MuteArtRasterizer.RenderBrushStrokePreview(
            _previewScratchRgba,
            BrushPreviewWidth,
            BrushPreviewHeight,
            preset,
            strokeContext: _previewStrokeContext);
        if (renderer.TryUpdateDynamicTexture(
            GetPresetPreviewTextureKey(slotIndex),
            BrushPreviewWidth,
            BrushPreviewHeight,
            _previewScratchRgba,
            out var updatedTex))
        {
            _previewSlots[slotIndex] = new PresetPreviewCacheSlot(hash, updatedTex);
            return updatedTex;
        }

        return cached.Texture;
    }

    private void TrimExcessPreviewSlots(int activePresetCount, IMuteRenderer renderer)
    {
        for (int idx = _previewSlots.Count - 1; idx >= activePresetCount; idx--)
        {
            renderer.RemoveDynamicTexture(GetPresetPreviewTextureKey(idx));
            _previewSlots.RemoveAt(idx);
        }
    }

    private void DrawBrushPresetsTab(
        List<MuteBrushPreset> presets,
        ref int activePresetIndex,
        IMuteRenderer renderer,
        MuteStudioSettings settings,
        Action onOpenBrushSettings,
        Action<string> onStatusMessage)
    {
        activePresetIndex = Math.Clamp(activePresetIndex, 0, Math.Max(0, presets.Count - 1));
        TrimExcessPreviewSlots(presets.Count, renderer);

        // Top action bar: always-accessible Brush Settings modal launcher + Delete button
        ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.18f, 0.42f, 0.66f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.24f, 0.50f, 0.76f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.14f, 0.34f, 0.56f, 1.0f));
        if (ImGui.Button("Brush Settings...##OpenBrushSettingsModalBtn"u8))
        {
            onOpenBrushSettings();
        }
        ImGui.PopStyleColor(3);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Customize dab profile, tip mask, paper grain, glaze mode, or save/overwrite brush presets."u8);
        }

        ImGui.SameLine(0.0f, 6.0f);
        bool canDelete = presets.Count > 1;
        if (!canDelete)
            ImGui.BeginDisabled();

        bool deleteClicked = ImGui.Button("Delete##DeleteActiveBrushPresetBtn"u8);

        if (!canDelete)
        {
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Cannot delete the last remaining brush preset."u8);
        }
        else if (deleteClicked)
        {
            if (settings.TryDeleteBrushPresetAt(presets, ref activePresetIndex, onStatusMessage))
            {
                TrimExcessPreviewSlots(presets.Count, renderer);
            }
        }

        ImGui.Separator();

        if (ImGui.BeginChild("##BrushPresetRowsScroll"u8, new float2(0.0f, 0.0f), ImGuiChildFlags.None))
        {
            var dl = ImGui.GetWindowDrawList();
            const float rowHeight = 32.0f;
            float lineH = ImGui.GetTextLineHeight();

            for (int i = 0; i < presets.Count; i++)
            {
                var preset = presets[i];
                bool selected = (i == activePresetIndex);
                float availW = MathF.Max(120.0f, ImGui.GetContentRegionAvail().X);

                if (ImGui.Selectable($"##BrushPreset_{i}", selected, ImGuiSelectableFlags.None, new float2(availW, rowHeight)))
                {
                    activePresetIndex = i;
                    onStatusMessage($"Selected brush preset: {preset.Name} ({preset.Size:0.#}px).");
                }

                float2 rowMin = ImGui.GetItemRectMin();
                float thumbY = MathF.Floor(rowMin.Y + (rowHeight - BrushPreviewHeight) * 0.5f);
                float2 thumbMin = new(rowMin.X + 4.0f, thumbY);
                float2 thumbMax = new(thumbMin.X + BrushPreviewWidth, thumbY + BrushPreviewHeight);

                // Dark framed swatch behind dynamic brush stroke preview
                dl.AddRectFilled(thumbMin, thumbMax, MuteStudioTheme.PackCol(18, 21, 28, 255), 3.0f);
                var previewTex = GetOrUpdatePresetPreviewTexture(i, preset, renderer);
                if (previewTex.Width > 0 && previewTex.Height > 0)
                {
                    dl.AddImage(previewTex.TextureRef, thumbMin, thumbMax);
                }
                uint borderCol = selected
                    ? MuteStudioTheme.TabActiveAccentColor
                    : MuteStudioTheme.PackCol(62, 68, 84, 230);
                dl.AddRect(thumbMin, thumbMax, borderCol, 3.0f, ImDrawFlags.None, selected ? 1.4f : 1.0f);

                string pressureLabel = preset.UsesPressureSize && preset.UsesPressureOpacity
                    ? "Pressure Size & Opacity"
                    : preset.UsesPressureSize
                        ? "Pressure Size"
                        : preset.UsesPressureOpacity
                            ? "Pressure Opacity"
                            : "Fixed";
                string modeTag = preset.AccumulationMode == MuteBrushAccumulationMode.Wash ? " · Wash" : string.Empty;
                string subLine = $"{preset.Size:0.#}px · {MathF.Round(preset.Opacity * 100.0f):0}%{modeTag} · {pressureLabel}";

                float textX = thumbMax.X + 8.0f;
                float topTextY = MathF.Floor(rowMin.Y + MathF.Max(1.0f, (rowHeight - lineH * 2.0f) * 0.5f));
                dl.AddText(new float2(textX, topTextY), MuteStudioTheme.PackCol(238, 241, 248, 255), preset.Name);
                dl.AddText(new float2(textX, topTextY + lineH), MuteStudioTheme.PackCol(150, 160, 178, 225), subLine);
            }
        }
        ImGui.EndChild();
    }

    private static void DrawToolOptionsTab(
        MuteArtTool activeTool,
        List<MuteBrushPreset> presets,
        int activePresetIndex,
        ArtToolOptionsState toolOptions,
        OpenArtTab? activeTab,
        Action onOpenBrushSettings,
        Action<string> onStatusMessage)
    {
        ImGui.Text(activeTool.ToDisplayName());
        ImGui.Separator();

        if (presets.Count == 0)
            return;

        var activePreset = presets[Math.Clamp(activePresetIndex, 0, presets.Count - 1)];
        var stabilizerSettings = toolOptions.Stabilizer;

        switch (activeTool)
        {
            case MuteArtTool.Brush:
            {
                float size = activePreset.Size;
                ImGui.SetNextItemWidth(MathF.Max(64.0f, ImGui.GetContentRegionAvail().X - 75.0f));
                if (ImGui.SliderFloat("Size (px)##BrushSizeOpt"u8, ref size, MuteBrushPreset.MinSize, 300.0f, "%.1f"))
                {
                    activePreset.Size = Math.Clamp(size, MuteBrushPreset.MinSize, MuteBrushPreset.MaxSize);
                }
                ImGui.SameLine(0.0f, 4.0f);
                if (ImGui.SmallButton("Reset (G)"u8))
                {
                    activePreset.ResetSizeToDefault();
                    toolOptions.IsEraserMode = false;
                    onStatusMessage($"Reset '{activePreset.Name}' size to {activePreset.Size:0.#}px and exited Eraser mode (G).");
                }

                int opacityPct = (int)MathF.Round(activePreset.Opacity * 100.0f);
                if (ImGui.SliderInt("Opacity %##BrushOpacOpt"u8, ref opacityPct, 1, 100))
                {
                    activePreset.Opacity = Math.Clamp(opacityPct / 100.0f, MuteBrushPreset.MinOpacity, MuteBrushPreset.MaxOpacity);
                }

                int flowPct = (int)MathF.Round(activePreset.Flow * 100.0f);
                if (ImGui.SliderInt("Flow %##BrushFlowOpt"u8, ref flowPct, 1, 100))
                {
                    activePreset.Flow = Math.Clamp(flowPct / 100.0f, MuteBrushPreset.MinFlow, MuteBrushPreset.MaxFlow);
                }

                bool eraser = toolOptions.IsEraserMode;
                if (ImGui.Checkbox("Eraser Mode (E)"u8, ref eraser))
                    toolOptions.IsEraserMode = eraser;
                ImGui.SameLine(0.0f, 8.0f);
                if (ImGui.SmallButton("Brush Settings...##ToolOptBrushSettingsBtn"u8))
                {
                    onOpenBrushSettings();
                }

                ImGui.Spacing();
                ImGui.Text("Brush Smoothing:"u8);
                if (ImGui.RadioButton("None##SmoothNone"u8, stabilizerSettings.Mode == MuteBrushSmoothingMode.None))
                    stabilizerSettings.Mode = MuteBrushSmoothingMode.None;
                ImGui.SameLine();
                if (ImGui.RadioButton("Basic##SmoothBasic"u8, stabilizerSettings.Mode == MuteBrushSmoothingMode.Basic))
                    stabilizerSettings.Mode = MuteBrushSmoothingMode.Basic;
                ImGui.SameLine();
                if (ImGui.RadioButton("Stabilizer##SmoothStab"u8, stabilizerSettings.Mode == MuteBrushSmoothingMode.Stabilizer))
                    stabilizerSettings.Mode = MuteBrushSmoothingMode.Stabilizer;

                if (stabilizerSettings.Mode == MuteBrushSmoothingMode.Stabilizer)
                {
                    ImGui.Spacing();
                    float minD = stabilizerSettings.DistanceMinSpeed;
                    if (ImGui.SliderFloat("Dist @ Min Speed"u8, ref minD, 1.0f, 200.0f, "%.1f px"))
                        stabilizerSettings.DistanceMinSpeed = Math.Clamp(minD, 1.0f, 300.0f);

                    float maxD = stabilizerSettings.DistanceMaxSpeed;
                    if (ImGui.SliderFloat("Dist @ Max Speed"u8, ref maxD, 1.0f, 300.0f, "%.1f px"))
                        stabilizerSettings.DistanceMaxSpeed = Math.Clamp(maxD, 1.0f, 400.0f);

                    float ending = stabilizerSettings.StrokeEnding;
                    if (ImGui.SliderFloat("Stroke Ending"u8, ref ending, 0.0f, 1.0f, "%.2f"))
                        stabilizerSettings.StrokeEnding = Math.Clamp(ending, 0.0f, 1.0f);

                    bool smoothP = stabilizerSettings.SmoothPressure;
                    if (ImGui.Checkbox("Smooth Pressure"u8, ref smoothP))
                        stabilizerSettings.SmoothPressure = smoothP;

                    bool scaleDist = stabilizerSettings.ScalableDistance;
                    if (ImGui.Checkbox("Scalable Distance (Zoom)"u8, ref scaleDist))
                        stabilizerSettings.ScalableDistance = scaleDist;
                }
                break;
            }

            case MuteArtTool.Transform:
            {
                ImGui.Text("Filter:"u8);
                if (ImGui.RadioButton("Lanczos3"u8, toolOptions.TransformFilter == MuteResampleFilter.Lanczos3))
                {
                    toolOptions.TransformFilter = MuteResampleFilter.Lanczos3;
                    activeTab?.UpdateTransformPreview(toolOptions.TransformFilter);
                }
                if (ImGui.RadioButton("Nearest Neighbor"u8, toolOptions.TransformFilter == MuteResampleFilter.NearestNeighbor))
                {
                    toolOptions.TransformFilter = MuteResampleFilter.NearestNeighbor;
                    activeTab?.UpdateTransformPreview(toolOptions.TransformFilter);
                }
                if (ImGui.RadioButton("Bilinear"u8, toolOptions.TransformFilter == MuteResampleFilter.Bilinear))
                {
                    toolOptions.TransformFilter = MuteResampleFilter.Bilinear;
                    activeTab?.UpdateTransformPreview(toolOptions.TransformFilter);
                }

                if (activeTab != null)
                {
                    ImGui.Spacing();
                    if (!activeTab.IsTransforming)
                    {
                        if (ImGui.Button("Start Transform (Shift+F)"u8))
                        {
                            activeTab.BeginTransform();
                        }
                    }
                    else
                    {
                        float2 pos = activeTab.TransformDestPos;
                        if (ImGui.DragFloat2("Position (X, Y)"u8, ref pos, 1.0f))
                        {
                            activeTab.TransformDestPos = pos;
                            activeTab.UpdateTransformPreview(toolOptions.TransformFilter);
                        }

                        float2 sz = activeTab.TransformDestSize;
                        if (ImGui.DragFloat2("Size (W, H)"u8, ref sz, 1.0f, 1.0f, 8192.0f))
                        {
                            activeTab.TransformDestSize = new float2(MathF.Max(1.0f, sz.X), MathF.Max(1.0f, sz.Y));
                            activeTab.UpdateTransformPreview(toolOptions.TransformFilter);
                        }

                        if (ImGui.Button("Flip H"u8))
                        {
                            activeTab.TransformFlipH = !activeTab.TransformFlipH;
                            activeTab.UpdateTransformPreview(toolOptions.TransformFilter);
                        }
                        ImGui.SameLine();
                        if (ImGui.Button("Flip V"u8))
                        {
                            activeTab.TransformFlipV = !activeTab.TransformFlipV;
                            activeTab.UpdateTransformPreview(toolOptions.TransformFilter);
                        }

                        ImGui.Spacing();
                        if (ImGui.Button("Crop Canvas (Ctrl+Shift+X)"u8))
                        {
                            if (activeTab.CropToSelectionOrTransform(toolOptions.TransformFilter))
                                onStatusMessage($"Cropped canvas to {activeTab.Document.Width}x{activeTab.Document.Height} (Ctrl+Shift+X).");
                            else
                                onStatusMessage("Selection matches full canvas or is empty.");
                        }
                        ImGui.SameLine();
                        if (ImGui.Button("Deselect (Esc)"u8))
                        {
                            activeTab.CommitTransform(toolOptions.TransformFilter);
                            activeTab.ClearSelection();
                            onStatusMessage("Removed selection (Esc).");
                        }
                    }
                }
                break;
            }

            case MuteArtTool.RectangularSelection:
            case MuteArtTool.FreehandSelection:
            {
                ImGui.Text("Selection Mode:"u8);
                if (ImGui.RadioButton("Replace"u8, toolOptions.SelectionCombineMode == MuteSelectionCombineMode.Replace))
                    toolOptions.SelectionCombineMode = MuteSelectionCombineMode.Replace;
                ImGui.SameLine();
                if (ImGui.RadioButton("Add"u8, toolOptions.SelectionCombineMode == MuteSelectionCombineMode.Add))
                    toolOptions.SelectionCombineMode = MuteSelectionCombineMode.Add;
                if (ImGui.RadioButton("Subtract"u8, toolOptions.SelectionCombineMode == MuteSelectionCombineMode.Subtract))
                    toolOptions.SelectionCombineMode = MuteSelectionCombineMode.Subtract;
                ImGui.SameLine();
                if (ImGui.RadioButton("Intersect"u8, toolOptions.SelectionCombineMode == MuteSelectionCombineMode.Intersect))
                    toolOptions.SelectionCombineMode = MuteSelectionCombineMode.Intersect;

                if (activeTab != null)
                {
                    ImGui.Spacing();
                    if (ImGui.Button("Select All (Ctrl+A)"u8))
                        activeTab.SelectAll();
                    ImGui.SameLine();
                    if (ImGui.Button("Deselect (Ctrl+D)"u8))
                        activeTab.ClearSelection();
                    if (ImGui.Button("Invert Selection"u8))
                        activeTab.InvertSelection();
                    if (activeTab.HasActiveSelection && ImGui.Button("Crop Canvas (Ctrl+Shift+X)"u8))
                    {
                        if (activeTab.CropToSelectionOrTransform(toolOptions.TransformFilter))
                            onStatusMessage($"Cropped canvas to {activeTab.Document.Width}x{activeTab.Document.Height} (Ctrl+Shift+X).");
                        else
                            onStatusMessage("Selection matches full canvas or is empty.");
                    }
                }
                break;
            }

            case MuteArtTool.Fill:
            {
                int tol = toolOptions.FillTolerance;
                if (ImGui.SliderInt("Tolerance (0-255)"u8, ref tol, 0, 255))
                    toolOptions.FillTolerance = Math.Clamp(tol, 0, 255);
                bool sampleAll = toolOptions.FillSampleAllLayers;
                if (ImGui.Checkbox("Sample All Visible Layers"u8, ref sampleAll))
                    toolOptions.FillSampleAllLayers = sampleAll;
                bool eraser = toolOptions.IsEraserMode;
                if (ImGui.Checkbox("Eraser Mode (E)"u8, ref eraser))
                    toolOptions.IsEraserMode = eraser;
                break;
            }

            case MuteArtTool.Line:
            case MuteArtTool.Rectangle:
            case MuteArtTool.Circle:
            {
                float strokeW = toolOptions.ShapeStrokeThickness;
                if (ImGui.SliderFloat("Stroke Width (px)"u8, ref strokeW, 1.0f, 128.0f, "%.1f"))
                    toolOptions.ShapeStrokeThickness = Math.Clamp(strokeW, 1.0f, 128.0f);
                if (activeTool is MuteArtTool.Rectangle or MuteArtTool.Circle)
                {
                    if (ImGui.RadioButton("Stroke Only"u8, toolOptions.ShapeDrawMode == MuteShapeDrawMode.StrokeOnly))
                        toolOptions.ShapeDrawMode = MuteShapeDrawMode.StrokeOnly;
                    if (ImGui.RadioButton("Fill Only"u8, toolOptions.ShapeDrawMode == MuteShapeDrawMode.FillOnly))
                        toolOptions.ShapeDrawMode = MuteShapeDrawMode.FillOnly;
                    if (ImGui.RadioButton("Stroke + Fill"u8, toolOptions.ShapeDrawMode == MuteShapeDrawMode.StrokeAndFill))
                        toolOptions.ShapeDrawMode = MuteShapeDrawMode.StrokeAndFill;
                }
                bool eraser = toolOptions.IsEraserMode;
                if (ImGui.Checkbox("Eraser Mode (E)"u8, ref eraser))
                    toolOptions.IsEraserMode = eraser;
                ImGui.TextDisabled("Tip: Hold Shift to snap angle/aspect ratio."u8);
                break;
            }

            case MuteArtTool.ColorPicker:
            {
                ImGui.TextWrapped("Click or hold Ctrl + Left Click on the canvas to sample color. Releases back to previous tool when using Ctrl.");
                break;
            }

            case MuteArtTool.Pan:
            {
                ImGui.TextWrapped("Drag on the canvas (or hold Space + Left Click) to pan the viewport.");
                if (activeTab != null && ImGui.Button("Reset View"u8))
                {
                    activeTab.CameraPan = float2.Zero;
                    activeTab.CameraZoom = 1.0f;
                }
                break;
            }

            case MuteArtTool.Zoom:
            {
                ImGui.TextWrapped("Hold Ctrl + Space + Left Click and drag UP to zoom in, or drag DOWN to zoom out.");
                if (activeTab != null)
                {
                    float zPct = activeTab.CameraZoom * 100.0f;
                    if (ImGui.SliderFloat("Zoom %"u8, ref zPct, 10.0f, 1600.0f, "%.0f%%"))
                    {
                        activeTab.CameraZoom = Math.Clamp(zPct / 100.0f, 0.1f, 32.0f);
                    }
                    if (ImGui.Button("100% Zoom"u8))
                        activeTab.CameraZoom = 1.0f;
                }
                break;
            }
        }
    }
}
