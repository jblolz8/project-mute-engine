using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Art;
using MuteEngine.Runtime.Rendering;

namespace MuteEngine.Studio.Editor.Panels.ArtStudio;

/// <summary>
/// Krita-inspired Layers Panel supporting adding paint layers and groups, merging down, deleting,
/// drag-and-drop reordering and grouping, visibility toggles (<c>layer_view.webp</c> / <c>layer_hide.webp</c>),
/// lock toggles (<c>layer_locked.webp</c> / <c>layer_unlock.webp</c>), and Alpha Inheritance / Clipping Masks
/// (<c>layer_mask_on.webp</c> / <c>layer_mask_off.webp</c>).
/// </summary>
public sealed class ArtLayersPanel
{
    private int _draggedLayerId = -1;
    private float2 _dragStartMouse;
    private bool _isDraggingLayer;

    private int _renamingLayerId = -1;
    private readonly ImInputString _renameLayerBuffer = new(128, ""u8);
    private bool _focusRenameNextFrame;

    private static readonly MuteArtBlendMode[] AllBlendModes =
    [
        MuteArtBlendMode.Normal,
        MuteArtBlendMode.Multiply,
        MuteArtBlendMode.Screen,
        MuteArtBlendMode.Overlay,
        MuteArtBlendMode.Add
    ];

    public void Draw(
        float x,
        float y,
        float width,
        float height,
        OpenArtTab? activeTab,
        IMuteRenderer renderer,
        MuteResampleFilter transformFilter,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action<string> onStatusMessage)
    {
        ImGui.SetNextWindowPos(new float2(x, y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, height), ImGuiCond.Always);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings |
                    ImGuiWindowFlags.NoBringToFrontOnFocus;

        if (ImGui.Begin("##ArtStudioLayersPanel", flags))
        {
            const float iconSize = 16.0f;
            float2 iconDim = new(iconSize, iconSize);

            ImGui.AlignTextToFramePadding();
            ImGui.Text("LAYERS"u8);

            if (activeTab == null)
            {
                ImGui.Separator();
                ImGui.TextDisabled("No .mart document open."u8);
                ImGui.End();
                return;
            }

            var doc = activeTab.Document;
            var activeLayer = doc.GetActiveLayer();

            // Header action buttons on the right
            const float btnSpacing = 4.0f;
            var style = ImGui.GetStyle();
            float iconBtnW = iconSize + style.FramePadding.X * 2.0f;
            float mergeBtnW = ImGui.CalcTextSize("Merge"u8).X + style.FramePadding.X * 2.0f;
            float totalActionW = iconBtnW * 3.0f + mergeBtnW + btnSpacing * 3.0f;

            float rightStart = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - totalActionW;
            ImGui.SameLine();
            if (rightStart > ImGui.GetCursorPosX())
                ImGui.SetCursorPosX(rightStart);

            // 1. Add New Layer (layer_new_layer.webp)
            var (foundNewLayer, newLayerTex) = tryGetEngineIcon("layer_new_layer.webp");
            bool addLayerClicked = foundNewLayer
                ? ImGui.ImageButton("##ArtAddLayerBtn"u8, newLayerTex.TextureRef, iconDim)
                : ImGui.Button("+L##ArtAddLayerBtn"u8);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Add New Paint Layer"u8);
            if (addLayerClicked)
            {
                AddPaintLayer(activeTab, transformFilter, onStatusMessage);
                activeLayer = doc.GetActiveLayer();
            }

            ImGui.SameLine(0.0f, btnSpacing);

            // 2. Add New Group (layer_new_group.webp)
            var (foundNewGroup, newGroupTex) = tryGetEngineIcon("layer_new_group.webp");
            bool addGroupClicked = foundNewGroup
                ? ImGui.ImageButton("##ArtAddGroupBtn"u8, newGroupTex.TextureRef, iconDim)
                : ImGui.Button("+G##ArtAddGroupBtn"u8);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Add New Layer Group"u8);
            if (addGroupClicked)
            {
                AddLayerGroup(activeTab, transformFilter, onStatusMessage);
                activeLayer = doc.GetActiveLayer();
            }

            ImGui.SameLine(0.0f, btnSpacing);

            // 3. Merge Down
            if (ImGui.Button("Merge##ArtMergeDownBtn"u8))
            {
                TryMergeActiveLayerDown(activeTab, renderer, transformFilter, onStatusMessage);
                activeLayer = doc.GetActiveLayer();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Merge Active Layer Down into Layer Below"u8);

            ImGui.SameLine(0.0f, btnSpacing);

            // 4. Delete Layer (layer_delete.webp)
            var (foundDelLayer, delLayerTex) = tryGetEngineIcon("layer_delete.webp");
            bool delClicked = foundDelLayer
                ? ImGui.ImageButton("##ArtDelLayerBtn"u8, delLayerTex.TextureRef, iconDim)
                : ImGui.Button("X##ArtDelLayerBtn"u8);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Delete Selected Layer / Group"u8);
            if (delClicked)
            {
                TryDeleteActiveLayer(activeTab, renderer, transformFilter, onStatusMessage);
                activeLayer = doc.GetActiveLayer();
            }

            // Active Layer Opacity & Blend Mode Bar
            if (activeLayer != null)
            {
                int opacityPct = (int)MathF.Round(activeLayer.Opacity * 100.0f);
                ImGui.SetNextItemWidth(MathF.Max(64.0f, ImGui.GetContentRegionAvail().X * 0.52f));
                if (ImGui.SliderInt("Opacity##ArtLayerOpacity"u8, ref opacityPct, 0, 100))
                {
                    activeLayer.Opacity = Math.Clamp(opacityPct / 100.0f, 0.0f, 1.0f);
                    activeTab.MarkEdited();
                }

                ImGui.SameLine(0.0f, 6.0f);
                ImGui.SetNextItemWidth(MathF.Max(54.0f, ImGui.GetContentRegionAvail().X));
                string blendPreview = activeLayer.BlendMode.ToString();
                if (ImGui.BeginCombo("##ArtLayerBlendModeCombo"u8, blendPreview))
                {
                    foreach (var mode in AllBlendModes)
                    {
                        bool isSel = activeLayer.BlendMode == mode;
                        if (ImGui.Selectable(mode.ToString(), isSel))
                        {
                            activeLayer.BlendMode = mode;
                            activeTab.MarkEdited();
                        }
                    }
                    ImGui.EndCombo();
                }
            }

            ImGui.Separator();

            // Layer Stack List (rendered top-to-bottom: index Count-1 down to 0)
            if (ImGui.BeginChild("##ArtLayerTreeChild", new float2(0, 0), ImGuiChildFlags.None))
            {
                var dl = ImGui.GetWindowDrawList();
                var io = ImGui.GetIO();
                float2 mp = io.MousePos;
                float rowHeight = 24.0f;

                int hoveredLayerIndex = -1;
                int hoveredGroupId = -1;

                for (int idx = doc.Layers.Count - 1; idx >= 0; idx--)
                {
                    var layer = doc.Layers[idx];
                    bool isSelected = layer.Id == doc.ActiveLayerId;

                    // Compute nesting depth
                    int depth = 0;
                    int curParent = layer.ParentGroupId;
                    while (curParent != -1 && depth < 8)
                    {
                        depth++;
                        var pLayer = doc.GetLayerById(curParent);
                        curParent = pLayer?.ParentGroupId ?? -1;
                    }

                    float indentX = depth * 14.0f + (layer.InheritAlpha ? 6.0f : 0.0f);
                    float2 rowStart = ImGui.GetCursorScreenPos();
                    float availW = ImGui.GetContentRegionAvail().X;

                    ImGui.PushID(layer.Id);

                    // Inline layer rename
                    if (_renamingLayerId == layer.Id)
                    {
                        ImGui.SetNextItemWidth(availW);
                        if (_focusRenameNextFrame)
                        {
                            ImGui.SetKeyboardFocusHere();
                            _focusRenameNextFrame = false;
                        }
                        if (ImGui.InputText("##RenameLayerInput"u8, _renameLayerBuffer, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll))
                        {
                            string newName = _renameLayerBuffer.ToString().Trim();
                            if (!string.IsNullOrEmpty(newName))
                            {
                                layer.Name = newName;
                                activeTab.IsDirty = true;
                            }
                            _renamingLayerId = -1;
                        }
                        else if (ImGui.IsKeyPressed(ImGuiKey.Escape) || (!ImGui.IsItemActive() && !_focusRenameNextFrame && ImGui.IsMouseClicked(ImGuiMouseButton.Left)))
                        {
                            _renamingLayerId = -1;
                        }
                        ImGui.PopID();
                        continue;
                    }

                    ImGui.Selectable(
                        "##LayerRowSelect"u8,
                        isSelected,
                        ImGuiSelectableFlags.AllowDoubleClick,
                        new float2(availW, rowHeight));

                    float2 rowMin = ImGui.GetItemRectMin();
                    float2 rowMax = ImGui.GetItemRectMax();
                    bool rowHovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);

                    if (rowHovered)
                    {
                        hoveredLayerIndex = idx;
                        if (layer.IsGroup)
                            hoveredGroupId = layer.Id;
                        else
                            hoveredGroupId = layer.ParentGroupId;
                    }

                    // 1. Visibility icon button (layer_view.webp / layer_hide.webp)
                    float curX = rowMin.X + 4.0f;
                    float iconY = MathF.Floor(rowMin.Y + (rowHeight - iconSize) * 0.5f);

                    float2 visMin = new(curX, iconY);
                    float2 visMax = visMin + iconDim;
                    string visIcon = layer.IsVisible ? "layer_view.webp" : "layer_hide.webp";
                    var (foundVis, visTex) = tryGetEngineIcon(visIcon);
                    if (foundVis)
                    {
                        byte vAlpha = layer.IsVisible ? (byte)255 : (byte)130;
                        dl.AddImage(visTex.TextureRef, visMin, visMax, new float2(0, 0), new float2(1, 1), MuteStudioTheme.PackCol(255, 255, 255, vAlpha));
                    }
                    curX += iconSize + 5.0f;

                    // 2. Lock icon button (layer_locked.webp / layer_unlock.webp)
                    float2 lockMin = new(curX, iconY);
                    float2 lockMax = lockMin + iconDim;
                    string lockIcon = layer.IsLocked ? "layer_locked.webp" : "layer_unlock.webp";
                    var (foundLock, lockTex) = tryGetEngineIcon(lockIcon);
                    if (foundLock)
                    {
                        byte lAlpha = layer.IsLocked ? (byte)255 : (byte)140;
                        dl.AddImage(lockTex.TextureRef, lockMin, lockMax, new float2(0, 0), new float2(1, 1), MuteStudioTheme.PackCol(255, 255, 255, lAlpha));
                    }
                    curX += iconSize + 5.0f;

                    // 3. Alpha Inheritance / Clipping Mask toggle (layer_mask_on.webp / layer_mask_off.webp)
                    float2 maskMin = new(curX, iconY);
                    float2 maskMax = maskMin + iconDim;
                    string maskIcon = layer.InheritAlpha ? "layer_mask_on.webp" : "layer_mask_off.webp";
                    var (foundMask, maskTex) = tryGetEngineIcon(maskIcon);
                    if (foundMask)
                    {
                        byte mAlpha = layer.InheritAlpha ? (byte)255 : (byte)140;
                        dl.AddImage(maskTex.TextureRef, maskMin, maskMax, new float2(0, 0), new float2(1, 1), MuteStudioTheme.PackCol(255, 255, 255, mAlpha));
                    }
                    curX += iconSize + 6.0f + indentX;

                    // 4. Group folder icon if IsGroup, or Isolated Layer Thumbnail if Paint Layer
                    if (layer.IsGroup)
                    {
                        var (foundGrp, grpTex) = tryGetEngineIcon("layer_group.webp");
                        if (foundGrp)
                        {
                            dl.AddImage(grpTex.TextureRef, new float2(curX, iconY), new float2(curX + iconSize, iconY + iconSize));
                            curX += iconSize + 5.0f;
                        }
                    }
                    else
                    {
                        float thumbW = OpenArtTab.LayerThumbWidth;
                        float thumbH = OpenArtTab.LayerThumbHeight;
                        float thumbY = MathF.Floor(rowMin.Y + (rowHeight - thumbH) * 0.5f);
                        float2 thumbMin = new(curX, thumbY);
                        float2 thumbMax = new(curX + thumbW, thumbY + thumbH);

                        // Mini 2x2 checkerboard background inside thumbnail box
                        uint chkLight = MuteStudioTheme.PackCol(175, 178, 186, 255);
                        uint chkDark = MuteStudioTheme.PackCol(118, 122, 130, 255);
                        dl.AddRectFilled(thumbMin, thumbMax, chkLight);
                        float halfW = thumbW * 0.5f;
                        float halfH = thumbH * 0.5f;
                        dl.AddRectFilled(thumbMin, new float2(thumbMin.X + halfW, thumbMin.Y + halfH), chkDark);
                        dl.AddRectFilled(new float2(thumbMin.X + halfW, thumbMin.Y + halfH), thumbMax, chkDark);

                        var thumbTex = activeTab.GetOrUpdateLayerThumbnail(layer, renderer);
                        if (thumbTex.Width > 0 && thumbTex.Height > 0)
                        {
                            dl.AddImage(thumbTex.TextureRef, thumbMin, thumbMax);
                        }
                        dl.AddRect(thumbMin, thumbMax, MuteStudioTheme.PackCol(72, 78, 94, 240));
                        curX += thumbW + 6.0f;
                    }

                    // 5. Layer Name & Clipping Badge
                    string labelText = layer.InheritAlpha ? $"[α] {layer.Name}" : layer.Name;
                    uint textCol = layer.IsVisible
                        ? MuteStudioTheme.PackCol(238, 241, 248, 255)
                        : MuteStudioTheme.PackCol(145, 152, 168, 180);
                    float textY = MathF.Floor(rowMin.Y + (rowHeight - ImGui.GetTextLineHeight()) * 0.5f);
                    dl.AddText(new float2(curX, textY), textCol, labelText);

                    // Handle clicks on icons vs row selection
                    if (rowHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                    {
                        if (mp.X >= visMin.X && mp.X <= visMax.X)
                        {
                            layer.IsVisible = !layer.IsVisible;
                            activeTab.MarkEdited();
                        }
                        else if (mp.X >= lockMin.X && mp.X <= lockMax.X)
                        {
                            layer.IsLocked = !layer.IsLocked;
                            activeTab.IsDirty = true;
                        }
                        else if (mp.X >= maskMin.X && mp.X <= maskMax.X)
                        {
                            layer.InheritAlpha = !layer.InheritAlpha;
                            activeTab.MarkEdited();
                            onStatusMessage(layer.InheritAlpha
                                ? $"Enabled Alpha Inheritance (Clipping Mask) on '{layer.Name}'."
                                : $"Disabled Alpha Inheritance on '{layer.Name}'.");
                        }
                        else if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                        {
                            _renamingLayerId = layer.Id;
                            _renameLayerBuffer.Value16 = layer.Name;
                            _focusRenameNextFrame = true;
                        }
                        else
                        {
                            if (doc.ActiveLayerId != layer.Id && activeTab.IsTransforming)
                            {
                                activeTab.CommitTransform(transformFilter);
                            }
                            doc.ActiveLayerId = layer.Id;
                            _draggedLayerId = layer.Id;
                            _dragStartMouse = mp;
                            _isDraggingLayer = false;
                        }
                    }

                    if (_isDraggingLayer && hoveredLayerIndex == idx && _draggedLayerId != layer.Id)
                    {
                        dl.AddRect(rowMin, rowMax, MuteStudioTheme.TabActiveAccentColor, 2.0f, ImDrawFlags.None, 1.5f);
                    }

                    ImGui.PopID();
                }

                // Drag-and-drop layer reorder / group assignment
                if (_draggedLayerId != -1)
                {
                    if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                    {
                        if (!_isDraggingLayer && float2.Distance(mp, _dragStartMouse) >= 5.0f)
                        {
                            _isDraggingLayer = true;
                        }
                    }
                    else
                    {
                        if (_isDraggingLayer && hoveredLayerIndex >= 0)
                        {
                            if (activeTab.IsTransforming)
                            {
                                activeTab.CommitTransform(transformFilter);
                            }

                            var targetEntry = doc.Layers[hoveredLayerIndex];
                            int newParent = targetEntry.IsGroup ? targetEntry.Id : targetEntry.ParentGroupId;
                            activeTab.RecordUndoSnapshotStructural();
                            if (doc.MoveLayerOrder(_draggedLayerId, hoveredLayerIndex, newParent))
                            {
                                activeTab.MarkEdited();
                                onStatusMessage("Reordered layer stack.");
                            }
                        }
                        _draggedLayerId = -1;
                        _isDraggingLayer = false;
                    }
                }
            }
            ImGui.EndChild();
        }
        ImGui.End();
    }

    public static MuteArtLayer AddPaintLayer(
        OpenArtTab activeTab,
        MuteResampleFilter transformFilter = MuteResampleFilter.Lanczos3,
        Action<string>? onStatusMessage = null)
    {
        ArgumentNullException.ThrowIfNull(activeTab);
        if (activeTab.IsTransforming)
        {
            activeTab.CommitTransform(transformFilter);
        }

        activeTab.RecordUndoSnapshotStructural();
        var added = activeTab.Document.AddNewLayer();
        activeTab.MarkEdited();
        onStatusMessage?.Invoke($"Added '{added.Name}'.");
        return added;
    }

    public static MuteArtLayer AddLayerGroup(
        OpenArtTab activeTab,
        MuteResampleFilter transformFilter = MuteResampleFilter.Lanczos3,
        Action<string>? onStatusMessage = null)
    {
        ArgumentNullException.ThrowIfNull(activeTab);
        if (activeTab.IsTransforming)
        {
            activeTab.CommitTransform(transformFilter);
        }

        activeTab.RecordUndoSnapshotStructural();
        var grp = activeTab.Document.AddNewGroup();
        activeTab.MarkEdited();
        onStatusMessage?.Invoke($"Added group '{grp.Name}'.");
        return grp;
    }

    public static bool TryMergeActiveLayerDown(
        OpenArtTab activeTab,
        IMuteRenderer? renderer = null,
        MuteResampleFilter transformFilter = MuteResampleFilter.Lanczos3,
        Action<string>? onStatusMessage = null)
    {
        ArgumentNullException.ThrowIfNull(activeTab);
        if (activeTab.IsTransforming)
        {
            activeTab.CommitTransform(transformFilter);
        }

        var doc = activeTab.Document;
        var activeLayer = doc.GetActiveLayer();
        if (activeLayer == null)
            return false;

        int mergedFromId = activeLayer.Id;
        string mergedFromName = activeLayer.Name;
        int topIdx = doc.Layers.FindIndex(l => l.Id == mergedFromId);
        bool canMerge = topIdx > 0 &&
                        !doc.Layers[topIdx].IsGroup &&
                        !doc.Layers[topIdx - 1].IsGroup &&
                        !doc.Layers[topIdx].IsLocked &&
                        !doc.Layers[topIdx - 1].IsLocked;
        if (canMerge)
        {
            activeTab.RecordUndoSnapshotForLayer(doc.Layers[topIdx - 1].Id);
        }

        if (canMerge && doc.MergeLayerDown(mergedFromId))
        {
            activeTab.RemoveLayerThumbnail(mergedFromId, renderer);
            activeTab.MarkEdited();
            onStatusMessage?.Invoke($"Merged '{mergedFromName}' down.");
            return true;
        }

        onStatusMessage?.Invoke("Cannot merge down (select an unlocked paint layer with another paint layer directly below it).");
        return false;
    }

    public static bool TryDeleteActiveLayer(
        OpenArtTab activeTab,
        IMuteRenderer? renderer = null,
        MuteResampleFilter transformFilter = MuteResampleFilter.Lanczos3,
        Action<string>? onStatusMessage = null)
    {
        ArgumentNullException.ThrowIfNull(activeTab);
        if (activeTab.IsTransforming)
        {
            activeTab.CommitTransform(transformFilter);
        }

        var doc = activeTab.Document;
        var activeLayer = doc.GetActiveLayer();
        if (activeLayer == null)
            return false;

        int delId = activeLayer.Id;
        string oldName = activeLayer.Name;
        bool canDelete = activeLayer.IsGroup || doc.Layers.Count(l => !l.IsGroup) > 1;
        if (canDelete)
        {
            activeTab.RecordUndoSnapshotStructural();
        }

        if (canDelete && doc.DeleteLayer(delId))
        {
            activeTab.RemoveLayerThumbnail(delId, renderer);
            activeTab.MarkEdited();
            onStatusMessage?.Invoke($"Deleted '{oldName}'.");
            return true;
        }

        onStatusMessage?.Invoke("Cannot delete the last remaining paint layer.");
        return false;
    }
}
