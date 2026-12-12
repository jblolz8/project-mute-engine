using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Art;
using MuteEngine.Core.Project;
using MuteEngine.Studio.Input;
using MuteEngine.Runtime.Rendering;
using MuteEngine.Studio.Rendering;
using MuteEngine.Studio.Settings;

namespace MuteEngine.Studio.Editor.Panels.ArtStudio;

/// <summary>
/// Orchestrates the Center Canvas Workspace (multi-tab <c>.mart</c> bar, 1-column 11-icon tool strip,
/// interactive canvas viewport with custom cursors and Krita gestures) and the Right Pane
/// (Color Selector, Layers Panel, and Brush Presets / Tool Options).
/// </summary>
public sealed class ArtStudioPanel
{
    private static readonly MuteArtTool[] ToolStripOrder =
    [
        MuteArtTool.Brush,
        MuteArtTool.Line,
        MuteArtTool.Rectangle,
        MuteArtTool.Circle,
        MuteArtTool.Fill,
        MuteArtTool.RectangularSelection,
        MuteArtTool.FreehandSelection,
        MuteArtTool.Transform,
        MuteArtTool.ColorPicker,
        MuteArtTool.Pan,
        MuteArtTool.Zoom
    ];

    private readonly List<OpenArtTab> _tabs = new();
    private int _activeTabIndex = -1;

    private readonly ArtColorSelectorPanel _colorSelector = new();
    private readonly ArtLayersPanel _layersPanel = new();
    private readonly ArtBottomTabsPanel _bottomTabsPanel = new();
    private readonly ArtBrushSettingsModal _brushSettingsModal = new();
    private readonly MuteBrushStrokeContext _activeStrokeContext = new();
    private readonly List<MuteBrushPreset> _brushPresets = MuteBrushPreset.CreateDefaultPresets();
    private int _activePresetIndex;

    public ArtStudioPanel()
    {
        _activePresetIndex = MuteBrushPreset.FindDefaultActiveIndex(_brushPresets);
    }

    private MuteArtTool _selectedTool = MuteArtTool.Brush;
    private readonly ArtToolOptionsState _toolOptions = new();
    private readonly MuteStrokeStabilizerState _stabilizerState = new();

    private readonly MuteBrushPreset _lineStrokePixelPreset = new()
    {
        Name = "Line Stroke (Pixel)",
        Kind = MuteBrushKind.Pixel,
        SpacingRatio = 0.08f
    };

    private readonly MuteBrushPreset _lineStrokeRoundPreset = new()
    {
        Name = "Line Stroke (Round)",
        Kind = MuteBrushKind.HardRound,
        SpacingRatio = 0.08f
    };

    // Interactive canvas stroke / drag state
    private readonly List<MuteStrokeInputEvent> _strokeInputEvents = new(64);
    private bool _isStrokeActive;
    private float2 _prevStabilizedPos;
    private float _prevStabilizedPressure = 1.0f;
    private float2 _prevStrokeMidpoint;
    private float _prevMidpointPressure = 1.0f;
    private float _strokeCarryDistance;

    // Shape / Selection drag state
    private bool _isShapeOrRectDragActive;
    private float2 _dragStartCanvasPos;
    private float2 _dragCurrentCanvasPos;
    private readonly List<float2> _freehandLassoPoints = new();

    // Transform gizmo mouse drag state
    private MuteTransformHandle _activeTransformHandle = MuteTransformHandle.None;
    private float2 _transformDragStartMouseCanvas;
    private float2 _transformDragOrigPos;
    private float2 _transformDragOrigSize;

    // Transient Krita gesture states (Space/MMB Pan, Ctrl+Space Zoom, Shift Brush Resize, Ctrl Color Pick)
    private bool _isPanningWithSpaceOrTool;
    private float2 _panDragLastMouseScreen;
    private bool _isZoomingWithCtrlSpaceOrTool;
    private float2 _zoomDragLastMouseScreen;
    private float2 _zoomDragAnchorMouseScreen;
    private bool _isResizingBrushWithShift;
    private float2 _brushResizeAnchorMouseScreen;
    private float _brushResizeStartSize;
    private bool _isColorPickingWithCtrlOrTool;
    private (byte R, byte G, byte B) _pendingPickedColor;

    // New Art (.mart) Modal state
    private bool _openNewArtModal;
    private readonly ImInputString _newArtNameInput = new(128, "new_art.mart"u8);
    private int _newArtWidth = 1280;
    private int _newArtHeight = 720;
    private bool _newArtTargetSpritesFolder;
    private bool _newArtTransparentBg = true;

    public IReadOnlyList<OpenArtTab> Tabs => _tabs;
    public int ActiveTabIndex
    {
        get => _activeTabIndex;
        set
        {
            int clamped = (_tabs.Count == 0) ? -1 : Math.Clamp(value, 0, _tabs.Count - 1);
            if (clamped != _activeTabIndex)
            {
                CancelActiveStroke();
                CommitActiveTransformIfAny();
                _activeTabIndex = clamped;
            }
        }
    }
    public OpenArtTab? ActiveTab =>
        (_activeTabIndex >= 0 && _activeTabIndex < _tabs.Count) ? _tabs[_activeTabIndex] : null;

    public ArtColorSelectorPanel ColorSelector => _colorSelector;
    public ArtLayersPanel LayersPanel => _layersPanel;
    public ArtBottomTabsPanel BottomTabs => _bottomTabsPanel;
    public ArtBrushSettingsModal BrushSettingsModal => _brushSettingsModal;
    public ArtToolOptionsState ToolOptions => _toolOptions;
    public bool IsStrokeActive => _isStrokeActive;
    public byte[]? ActiveStrokeBaseLayerRgba => _activeStrokeContext.BaseLayerRgba;
    public IReadOnlyList<MuteBrushPreset> BrushPresets => _brushPresets;
    public int ActivePresetIndex
    {
        get => _activePresetIndex;
        set => _activePresetIndex = _brushPresets.Count == 0 ? 0 : Math.Clamp(value, 0, _brushPresets.Count - 1);
    }
    public MuteBrushPreset ActiveBrushPreset =>
        _brushPresets.Count == 0
            ? MuteBrushPreset.DefaultPresets[0].CloneExact()
            : _brushPresets[Math.Clamp(_activePresetIndex, 0, _brushPresets.Count - 1)];
    public MuteArtTool SelectedTool
    {
        get => _selectedTool;
        set => SelectTool(value, beginTransformOnSelect: false);
    }
    public bool IsEraserMode
    {
        get => _toolOptions.IsEraserMode;
        set => _toolOptions.IsEraserMode = value;
    }
    public MuteBrushStabilizerSettings StabilizerSettings => _toolOptions.Stabilizer;
    public MuteResampleFilter TransformFilter
    {
        get => _toolOptions.TransformFilter;
        set => _toolOptions.TransformFilter = value;
    }
    public MuteShapeDrawMode ShapeDrawMode
    {
        get => _toolOptions.ShapeDrawMode;
        set => _toolOptions.ShapeDrawMode = value;
    }
    public float ShapeStrokeThickness
    {
        get => _toolOptions.ShapeStrokeThickness;
        set => _toolOptions.ShapeStrokeThickness = Math.Clamp(value, 1.0f, 128.0f);
    }
    public bool HasUnsavedChanges => _tabs.Any(t => t.IsDirty);

    public void CancelActiveStroke(MuteTabletInputService? tabletInput = null)
    {
        _isStrokeActive = false;
        _isShapeOrRectDragActive = false;
        _freehandLassoPoints.Clear();
        _activeStrokeContext.EndStroke();
        tabletInput?.ClearCoalescedEvents();
    }

    public bool BeginBrushStrokeAtCanvas(
        OpenArtTab tab,
        float2 startCanvasPos,
        float startPressure = 1.0f,
        double timestamp = 0.0,
        bool eraserInverted = false)
    {
        ArgumentNullException.ThrowIfNull(tab);
        var activeLayer = tab.Document.GetActiveLayer();
        if (activeLayer is not { IsGroup: false, IsLocked: false })
            return false;

        var (colR, colG, colB) = _colorSelector.ActiveColorBytes;
        bool effectiveEraser = _toolOptions.IsEraserMode || eraserInverted;
        ReadOnlySpan<byte> selMask = tab.HasActiveSelection ? tab.SelectionMask : default;

        byte[]? preStrokePixels = tab.Document.GetLayerById(activeLayer.Id)?.PixelsRgba;
        tab.RecordUndoSnapshotForLayer(activeLayer.Id);
        preStrokePixels = tab.TryGetLatestUndoLayerPixels(activeLayer.Id) ?? preStrokePixels;
        _activeStrokeContext.BeginStroke(
            ActiveBrushPreset,
            tab.Document.Width,
            tab.Document.Height,
            colR,
            colG,
            colB,
            preStrokeLayerRgba: preStrokePixels,
            fallbackCurrentLayerRgba: activeLayer.PixelsRgba);

        _isStrokeActive = true;
        _strokeCarryDistance = 0.0f;
        _stabilizerState.Reset(startCanvasPos, startPressure, timestamp);
        _prevStabilizedPos = startCanvasPos;
        _prevStabilizedPressure = startPressure;
        _prevStrokeMidpoint = startCanvasPos;
        _prevMidpointPressure = startPressure;

        var dabRect = MuteArtRasterizer.StampBrushDabWithBounds(
            activeLayer.PixelsRgba,
            tab.Document.Width,
            tab.Document.Height,
            startCanvasPos.X,
            startCanvasPos.Y,
            ActiveBrushPreset,
            startPressure,
            colR,
            colG,
            colB,
            effectiveEraser,
            selMask,
            _activeStrokeContext);
        tab.MarkEditedRegion(dabRect, activeLayer.Id, dirtyThumbnail: false);
        return true;
    }

    public void CommitActiveTransformIfAny()
    {
        _activeTransformHandle = MuteTransformHandle.None;
        ActiveTab?.CommitTransform(_toolOptions.TransformFilter);
    }

    public void ReleaseAllGpuTextures(IMuteRenderer renderer)
    {
        foreach (var tab in _tabs)
        {
            tab.ReleaseAllGpuTextures(renderer);
        }
        _bottomTabsPanel.ReleaseGpuTextures(renderer);
        _brushSettingsModal.ReleaseGpuTextures(renderer);
        _activeStrokeContext.ResetBuffers();
    }

    public void ApplyBrushPresetsFromSettings(MuteStudioSettings settings, IMuteRenderer? renderer = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string? prevActiveName = (_activePresetIndex >= 0 && _activePresetIndex < _brushPresets.Count)
            ? _brushPresets[_activePresetIndex].Name
            : null;

        if (renderer != null)
        {
            _bottomTabsPanel.ReleaseGpuTextures(renderer);
            _brushSettingsModal.ReleaseGpuTextures(renderer);
        }

        _brushPresets.Clear();
        _brushPresets.AddRange(settings.GetBrushPresets());
        if (_brushPresets.Count == 0)
        {
            _brushPresets.AddRange(MuteBrushPreset.CreateDefaultPresets());
        }

        int nextIdx = -1;
        if (!string.IsNullOrWhiteSpace(prevActiveName))
        {
            nextIdx = _brushPresets.FindIndex(p => string.Equals(p.Name, prevActiveName, StringComparison.OrdinalIgnoreCase));
        }

        _activePresetIndex = nextIdx >= 0
            ? nextIdx
            : MuteBrushPreset.FindDefaultActiveIndex(_brushPresets);
    }

    public void RestoreDefaultBrushPresets(
        IMuteRenderer? renderer,
        MuteStudioSettings settings,
        Action<string>? onStatusMessage = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.ResetBrushPresetsToDefaults(saveImmediately: true);
        if (renderer != null)
        {
            _bottomTabsPanel.ReleaseGpuTextures(renderer);
            _brushSettingsModal.ReleaseGpuTextures(renderer);
        }

        _brushPresets.Clear();
        _brushPresets.AddRange(MuteBrushPreset.CreateDefaultPresets());
        _activePresetIndex = MuteBrushPreset.FindDefaultActiveIndex(_brushPresets);
        onStatusMessage?.Invoke($"Restored {_brushPresets.Count} default Art Studio brush presets.");
    }

    public void OverwriteActiveBrushPreset(MuteBrushPreset draft, MuteStudioSettings settings, Action<string>? onStatusMessage = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.OverwriteBrushPresetAt(_brushPresets, _activePresetIndex, draft, onStatusMessage);
    }

    public int SaveNewBrushPreset(MuteBrushPreset draft, MuteStudioSettings settings, Action<string>? onStatusMessage = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _activePresetIndex = settings.SaveNewBrushPreset(_brushPresets, draft, onStatusMessage);
        return _activePresetIndex;
    }

    public bool TryDeleteActiveBrushPreset(MuteStudioSettings settings, IMuteRenderer? renderer = null, Action<string>? onStatusMessage = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        bool deleted = settings.TryDeleteBrushPresetAt(_brushPresets, ref _activePresetIndex, onStatusMessage);
        if (deleted && renderer != null)
        {
            _bottomTabsPanel.ReleaseGpuTextures(renderer);
        }
        return deleted;
    }

    public void ClearAllTabs(IMuteRenderer renderer)
    {
        CancelActiveStroke();
        _activeTransformHandle = MuteTransformHandle.None;
        ReleaseAllGpuTextures(renderer);
        _tabs.Clear();
        _activeTabIndex = -1;
    }

    private void SelectTool(MuteArtTool tool, bool beginTransformOnSelect = true)
    {
        CancelActiveStroke();
        _activeTransformHandle = MuteTransformHandle.None;
        if (tool != MuteArtTool.Transform && ActiveTab is { IsTransforming: true })
        {
            ActiveTab.CommitTransform(_toolOptions.TransformFilter);
        }

        _selectedTool = tool;
        if (beginTransformOnSelect && tool == MuteArtTool.Transform && ActiveTab is { IsTransforming: false })
        {
            ActiveTab.BeginTransform();
        }
    }

    public static float StepBrushSize(float currentSize, int direction, float maxSize = 500.0f)
    {
        if (direction == 0)
            return Math.Clamp(currentSize, 1.0f, maxSize);

        float step = direction > 0
            ? (currentSize < 10.0f ? 1.0f : currentSize < 30.0f ? 2.0f : currentSize < 100.0f ? 5.0f : 10.0f)
            : (currentSize <= 10.0f ? 1.0f : currentSize <= 30.0f ? 2.0f : currentSize <= 100.0f ? 5.0f : 10.0f);

        return Math.Clamp(currentSize + MathF.Sign(direction) * step, 1.0f, maxSize);
    }

    public static float2 SnapShapeDragEndpoint(MuteArtTool tool, float2 startCanvas, float2 currentCanvas, bool shiftHeld)
    {
        if (!shiftHeld)
            return currentCanvas;

        float2 delta = currentCanvas - startCanvas;
        switch (tool)
        {
            case MuteArtTool.Line:
            {
                float len = delta.Length();
                if (len < 0.001f)
                    return currentCanvas;

                const float snapStep = MathF.PI * 0.25f; // 45 degrees
                float snappedAngle = MathF.Round(MathF.Atan2(delta.Y, delta.X) / snapStep) * snapStep;
                return startCanvas + new float2(MathF.Cos(snappedAngle), MathF.Sin(snappedAngle)) * len;
            }

            case MuteArtTool.Rectangle:
            case MuteArtTool.Circle:
            case MuteArtTool.RectangularSelection:
            {
                float side = MathF.Max(MathF.Abs(delta.X), MathF.Abs(delta.Y));
                float sx = delta.X < 0.0f ? -1.0f : 1.0f;
                float sy = delta.Y < 0.0f ? -1.0f : 1.0f;
                return startCanvas + new float2(sx * side, sy * side);
            }

            default:
                return currentCanvas;
        }
    }

    public void TriggerNewArtModal(MuteProject project, string selectedDirectoryRelative)
    {
        bool inSprites = selectedDirectoryRelative.StartsWith("assets/sprites", StringComparison.OrdinalIgnoreCase);
        _newArtTargetSpritesFolder = inSprites;
        _newArtWidth = inSprites ? 720 : project.Settings.BaseWidth;
        _newArtHeight = inSprites ? 1080 : project.Settings.BaseHeight;
        _newArtTransparentBg = inSprites;
        _newArtNameInput.Value16 = inSprites ? $"sprite_{_tabs.Count + 1}.mart" : $"bg_{_tabs.Count + 1}.mart";
        _openNewArtModal = true;
    }

    public OpenArtTab CreateNewArtTab(
        MuteProject project,
        string relativeMartPath,
        int width,
        int height,
        bool transparentBackground = true,
        bool saveImmediately = true)
    {
        string normRel = relativeMartPath.Replace('\\', '/').Trim('/');
        if (!normRel.EndsWith(MuteAssetTypes.ArtExtension, StringComparison.OrdinalIgnoreCase))
            normRel += MuteAssetTypes.ArtExtension;

        if (!normRel.StartsWith("assets/bg/", StringComparison.OrdinalIgnoreCase) &&
            !normRel.StartsWith("assets/sprites/", StringComparison.OrdinalIgnoreCase))
        {
            normRel = "assets/bg/" + Path.GetFileName(normRel);
        }

        string fullPath = Path.GetFullPath(Path.Combine(project.RootDirectory, normRel.Replace('/', Path.DirectorySeparatorChar)));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        MuteArtDocument.byte4? fill = transparentBackground
            ? null
            : new MuteArtDocument.byte4(255, 255, 255, 255);

        var doc = new MuteArtDocument(width, height, createDefaultLayer: true, initialFillColor: fill);
        var tab = new OpenArtTab(fullPath, doc)
        {
            IsDirty = !saveImmediately
        };

        if (saveImmediately)
        {
            doc.Save(fullPath);
            MuteArtCompanionExporter.ExportCompanionImage(doc, fullPath, project.Settings.ArtExportFormat);
            project.RefreshAssetRegistry();
        }

        CancelActiveStroke();
        CommitActiveTransformIfAny();
        _tabs.Add(tab);
        _activeTabIndex = _tabs.Count - 1;
        return tab;
    }

    public OpenArtTab? OpenOrFocusArtTab(
        MuteProject project,
        string fullPath,
        Action<string>? onStatusMessage = null)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return null;

        string normFull = Path.GetFullPath(fullPath);

        // If the user double-clicked a flat image (.png/.webp), check for or create a companion .mart file
        if (!MuteAssetTypes.IsArtFile(normFull) && MuteAssetTypes.IsImageFile(normFull))
        {
            string companionMart = Path.ChangeExtension(normFull, MuteAssetTypes.ArtExtension);
            if (File.Exists(companionMart))
            {
                normFull = companionMart;
            }
            else if (MuteImageDecoder.TryDecodeRgba32(normFull, out byte[] flatRgba, out int imgW, out int imgH))
            {
                var importedDoc = new MuteArtDocument(imgW, imgH, createDefaultLayer: true);
                var baseLayer = importedDoc.GetActiveLayer()!;
                Array.Copy(flatRgba, baseLayer.PixelsRgba, Math.Min(flatRgba.Length, baseLayer.PixelsRgba.Length));
                importedDoc.Save(companionMart);
                project.RefreshAssetRegistry();
                normFull = companionMart;
                onStatusMessage?.Invoke($"Created Mute Art document '{Path.GetFileName(companionMart)}' from '{Path.GetFileName(fullPath)}'.");
            }
            else
            {
                return null;
            }
        }

        for (int i = 0; i < _tabs.Count; i++)
        {
            if (string.Equals(_tabs[i].FullPath, normFull, StringComparison.OrdinalIgnoreCase))
            {
                ActiveTabIndex = i;
                return _tabs[i];
            }
        }

        if (!File.Exists(normFull))
            return null;

        try
        {
            var doc = MuteArtDocument.Load(normFull);
            var tab = new OpenArtTab(normFull, doc);
            CancelActiveStroke();
            CommitActiveTransformIfAny();
            _tabs.Add(tab);
            _activeTabIndex = _tabs.Count - 1;
            onStatusMessage?.Invoke($"Opened '{tab.FileName}' ({doc.Width}x{doc.Height}, {doc.Layers.Count} layers) in Art Studio.");
            return tab;
        }
        catch (Exception ex)
        {
            onStatusMessage?.Invoke($"Failed to open .mart file: {ex.Message}");
            return null;
        }
    }

    public bool SaveArtTab(
        OpenArtTab tab,
        MuteProject project,
        IMuteRenderer renderer,
        Action onAssetsChanged,
        Action<string> onStatusMessage)
    {
        try
        {
            if (tab == ActiveTab)
            {
                CancelActiveStroke();
            }

            if (tab.IsTransforming)
            {
                tab.CommitTransform(_toolOptions.TransformFilter);
            }

            tab.Document.Save(tab.FullPath);
            string exportedCompanion = MuteArtCompanionExporter.ExportCompanionImage(
                tab.Document,
                tab.FullPath,
                project.Settings.ArtExportFormat);

            tab.IsDirty = false;
            project.RefreshAssetRegistry();
            renderer.InvalidateTexture(exportedCompanion);
            onAssetsChanged();
            onStatusMessage($"Saved '{tab.FileName}' and auto-exported '{Path.GetFileName(exportedCompanion)}'.");
            return true;
        }
        catch (Exception ex)
        {
            onStatusMessage($"Failed to save '{tab.FileName}': {ex.Message}");
            return false;
        }
    }

    public int SaveAllArtTabs(
        MuteProject project,
        IMuteRenderer renderer,
        Action onAssetsChanged,
        Action<string> onStatusMessage)
    {
        int count = 0;
        foreach (var tab in _tabs)
        {
            if (SaveArtTab(tab, project, renderer, onAssetsChanged, onStatusMessage))
                count++;
        }
        return count;
    }

    public void CloseArtTabAt(int index, IMuteRenderer renderer)
    {
        if (index < 0 || index >= _tabs.Count)
            return;

        var removed = _tabs[index];
        if (index == _activeTabIndex)
        {
            CancelActiveStroke();
            _activeTransformHandle = MuteTransformHandle.None;
        }

        if (removed.IsTransforming)
        {
            removed.CancelTransform(revertPixels: false);
        }

        removed.ReleaseAllGpuTextures(renderer);
        _tabs.RemoveAt(index);

        if (_tabs.Count == 0)
        {
            _activeTabIndex = -1;
            _activeStrokeContext.ResetBuffers();
        }
        else if (index < _activeTabIndex)
        {
            _activeTabIndex--;
        }
        else if (_activeTabIndex >= _tabs.Count)
        {
            _activeTabIndex = _tabs.Count - 1;
        }
    }

    public void HandlePathsMovedOrRenamed(IReadOnlyList<MutePathMoveRecord> moves)
    {
        if (moves == null || moves.Count == 0 || _tabs.Count == 0)
            return;

        foreach (var move in moves)
        {
            string oldFullNorm = Path.TrimEndingDirectorySeparator(Path.GetFullPath(move.OldFullPath));
            string newFullNorm = Path.TrimEndingDirectorySeparator(Path.GetFullPath(move.NewFullPath));
            string oldDirPrefix = oldFullNorm + Path.DirectorySeparatorChar;

            foreach (var tab in _tabs)
            {
                string tabFull = Path.GetFullPath(tab.FullPath);
                if (!move.IsDirectory && string.Equals(tabFull, oldFullNorm, StringComparison.OrdinalIgnoreCase))
                {
                    tab.FullPath = newFullNorm;
                    tab.FileName = Path.GetFileName(newFullNorm);
                }
                else if (move.IsDirectory && tabFull.StartsWith(oldDirPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string subPath = tabFull[oldDirPrefix.Length..];
                    string remapped = Path.Combine(newFullNorm, subPath);
                    tab.FullPath = remapped;
                    tab.FileName = Path.GetFileName(remapped);
                }
            }
        }
    }

    public void HandlePathsDeleted(IReadOnlyList<MuteDeletedEntryRecord> deleted, IMuteRenderer renderer)
    {
        if (deleted == null || deleted.Count == 0 || _tabs.Count == 0)
            return;

        for (int i = _tabs.Count - 1; i >= 0; i--)
        {
            string tabFull = Path.GetFullPath(_tabs[i].FullPath);
            bool isDeleted = false;
            foreach (var d in deleted)
            {
                string delFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(d.FullPath));
                string delDirPrefix = delFull + Path.DirectorySeparatorChar;
                if ((!d.IsDirectory && string.Equals(tabFull, delFull, StringComparison.OrdinalIgnoreCase)) ||
                    (d.IsDirectory && tabFull.StartsWith(delDirPrefix, StringComparison.OrdinalIgnoreCase)))
                {
                    isDeleted = true;
                    break;
                }
            }

            if (isDeleted)
                CloseArtTabAt(i, renderer);
        }
    }

    public void ProcessKey(
        GlfwKey key,
        GlfwModifier mods,
        MuteProject project,
        IMuteRenderer renderer,
        Action onAssetsChanged,
        Action<string> onStatusMessage,
        Action<int>? onRequestCloseTab = null)
    {
        bool ctrl = (mods & GlfwModifier.Control) != 0;
        bool shift = (mods & GlfwModifier.Shift) != 0;
        bool alt = (mods & GlfwModifier.Alt) != 0;
        var tab = ActiveTab;

        if (ctrl && !alt)
        {
            switch (key)
            {
                case GlfwKey.Z when !shift:
                    CancelActiveStroke();
                    if (tab != null && tab.Undo())
                        onStatusMessage("Undo art stroke/edit.");
                    return;

                case GlfwKey.Y:
                case GlfwKey.Z when shift:
                    CancelActiveStroke();
                    if (tab != null && tab.Redo())
                        onStatusMessage("Redo art stroke/edit.");
                    return;

                case GlfwKey.C when !shift:
                    if (tab != null && tab.CopySelectionToClipboard())
                        onStatusMessage("Copied selection/layer to Art Studio clipboard (Ctrl+C).");
                    return;

                case GlfwKey.X when shift:
                    if (tab != null)
                    {
                        CancelActiveStroke();
                        _activeTransformHandle = MuteTransformHandle.None;
                        if (tab.CropToSelectionOrTransform(_toolOptions.TransformFilter))
                            onStatusMessage($"Cropped canvas to {tab.Document.Width}x{tab.Document.Height} (Ctrl+Shift+X).");
                        else
                            onStatusMessage("Select an area or enter Transform mode first to crop canvas (Ctrl+Shift+X).");
                    }
                    return;

                case GlfwKey.X when !shift:
                    CancelActiveStroke();
                    if (tab != null && tab.CutSelectionToClipboard())
                        onStatusMessage("Cut selection/layer to Art Studio clipboard (Ctrl+X).");
                    return;

                case GlfwKey.V when !shift:
                    CancelActiveStroke();
                    if (tab != null && tab.PasteFromClipboard(_toolOptions.TransformFilter))
                    {
                        _activeTransformHandle = MuteTransformHandle.None;
                        _selectedTool = MuteArtTool.Transform;
                        onStatusMessage("Pasted from Art Studio clipboard into Transform mode (Ctrl+V).");
                    }
                    return;

                case GlfwKey.S when !shift:
                    if (tab != null)
                        SaveArtTab(tab, project, renderer, onAssetsChanged, onStatusMessage);
                    return;

                case GlfwKey.A when !shift:
                    if (tab != null)
                    {
                        CancelActiveStroke();
                        CommitActiveTransformIfAny();
                        tab.SelectAll();
                        onStatusMessage("Selected entire canvas.");
                    }
                    return;

                case GlfwKey.D when !shift:
                    if (tab != null)
                    {
                        CancelActiveStroke();
                        CommitActiveTransformIfAny();
                        tab.ClearSelection();
                        onStatusMessage("Cleared selection.");
                    }
                    return;

                case GlfwKey.W when !shift:
                    if (_activeTabIndex >= 0)
                    {
                        if (onRequestCloseTab != null)
                            onRequestCloseTab(_activeTabIndex);
                        else
                            CloseArtTabAt(_activeTabIndex, renderer);
                    }
                    return;
            }
            return;
        }

        if (alt)
            return;

        if (shift)
        {
            switch (key)
            {
                case GlfwKey.X:
                    SelectTool(MuteArtTool.FreehandSelection);
                    onStatusMessage("Switched to Freehand Selection Tool (Shift+X).");
                    return;

                case GlfwKey.S:
                    SelectTool(MuteArtTool.RectangularSelection);
                    onStatusMessage("Switched to Rectangular Selection Tool (Shift+S).");
                    return;

                case GlfwKey.F:
                    SelectTool(MuteArtTool.Transform);
                    onStatusMessage("Switched to Transform Tool (Shift+F).");
                    return;
            }
            return;
        }

        // Unmodified single-key Krita shortcuts
        switch (key)
        {
            case GlfwKey.Y:
                CancelActiveStroke();
                if (tab != null && tab.Redo())
                    onStatusMessage("Redo art stroke/edit (Y).");
                break;

            case GlfwKey.Delete:
            case GlfwKey.Backspace:
                CancelActiveStroke();
                _activeTransformHandle = MuteTransformHandle.None;
                if (tab != null && tab.DeleteSelectionPixels())
                    onStatusMessage("Deleted selected pixels.");
                break;

            case GlfwKey.B:
                SelectTool(MuteArtTool.Brush);
                onStatusMessage("Switched to Brush Tool (B).");
                break;

            case GlfwKey.E:
                _toolOptions.IsEraserMode = !_toolOptions.IsEraserMode;
                onStatusMessage(_toolOptions.IsEraserMode ? "Eraser Mode ON (E)." : "Eraser Mode OFF (E).");
                break;

            case GlfwKey.G:
                ActiveBrushPreset.ResetSizeToDefault();
                _toolOptions.IsEraserMode = false;
                onStatusMessage($"Reset '{ActiveBrushPreset.Name}' to {ActiveBrushPreset.Size:0.#}px and exited Eraser Mode (G).");
                break;

            case GlfwKey.LeftBracket:
            case GlfwKey.RightBracket:
            {
                int dir = key == GlfwKey.RightBracket ? 1 : -1;
                string keyTag = dir > 0 ? "]" : "[";
                if (_selectedTool is MuteArtTool.Line or MuteArtTool.Rectangle or MuteArtTool.Circle)
                {
                    _toolOptions.ShapeStrokeThickness = StepBrushSize(_toolOptions.ShapeStrokeThickness, dir, 128.0f);
                    onStatusMessage($"Shape stroke width: {_toolOptions.ShapeStrokeThickness:0.#}px ({keyTag}).");
                }
                else
                {
                    ActiveBrushPreset.Size = StepBrushSize(ActiveBrushPreset.Size, dir, MuteBrushPreset.MaxSize);
                    onStatusMessage($"Brush '{ActiveBrushPreset.Name}' size: {ActiveBrushPreset.Size:0.#}px ({keyTag}).");
                }
                break;
            }

            case GlfwKey.L:
                SelectTool(MuteArtTool.Line);
                onStatusMessage("Switched to Line Tool (L).");
                break;

            case GlfwKey.U:
                SelectTool(MuteArtTool.Rectangle);
                onStatusMessage("Switched to Rectangle Shape Tool (U).");
                break;

            case GlfwKey.O:
                SelectTool(MuteArtTool.Circle);
                onStatusMessage("Switched to Circle / Ellipse Shape Tool (O).");
                break;

            case GlfwKey.F:
                SelectTool(MuteArtTool.Fill);
                onStatusMessage("Switched to Flood Fill Tool (F).");
                break;

            case GlfwKey.I:
                SelectTool(MuteArtTool.ColorPicker);
                onStatusMessage("Switched to Color Picker Tool (I).");
                break;

            case GlfwKey.H:
                SelectTool(MuteArtTool.Pan);
                onStatusMessage("Switched to Pan Tool (H).");
                break;

            case GlfwKey.Z:
                SelectTool(MuteArtTool.Zoom);
                onStatusMessage("Switched to Zoom Tool (Z).");
                break;

            case GlfwKey.Enter:
            case GlfwKey.KpEnter:
                if (tab is { IsTransforming: true })
                {
                    _activeTransformHandle = MuteTransformHandle.None;
                    tab.CommitTransform(_toolOptions.TransformFilter);
                    tab.ClearSelection();
                    onStatusMessage("Applied transform.");
                }
                break;

            case GlfwKey.Escape:
                CancelActiveStroke();
                if (_activeTransformHandle != MuteTransformHandle.None && tab is { IsTransforming: true })
                {
                    tab.TransformDestPos = _transformDragOrigPos;
                    tab.TransformDestSize = _transformDragOrigSize;
                    tab.UpdateTransformPreview(_toolOptions.TransformFilter, interactiveDrag: false);
                    _activeTransformHandle = MuteTransformHandle.None;
                    onStatusMessage("Canceled active transform drag (Esc).");
                }
                else if (tab is { IsTransforming: true })
                {
                    tab.CommitTransform(_toolOptions.TransformFilter);
                    tab.ClearSelection();
                    onStatusMessage("Removed selection (Esc).");
                }
                else if (tab is { HasActiveSelection: true })
                {
                    tab.ClearSelection();
                    onStatusMessage("Removed selection (Esc).");
                }
                break;
        }
    }

    public void DrawCenterAndRightColumns(
        float centerX,
        float topY,
        float centerWidth,
        float rightX,
        float rightWidth,
        float workspaceHeight,
        float rightColorHeight,
        float rightLayersHeight,
        float rightBottomHeight,
        double currentTimeSeconds,
        MuteProject project,
        IMuteRenderer renderer,
        MuteTabletInputService tabletInput,
        MuteStudioSettings settings,
        string selectedDirectoryRelative,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action onAssetsChanged,
        Action<string> onStatusMessage,
        Action<int>? onRequestCloseTab = null)
    {
        // 1. Center Column: Tab bar + 1-Column Tool Strip + Canvas Viewport + Footer
        DrawCenterCanvasWorkspace(
            centerX,
            topY,
            centerWidth,
            workspaceHeight,
            currentTimeSeconds,
            project,
            renderer,
            tabletInput,
            settings,
            selectedDirectoryRelative,
            tryGetEngineIcon,
            onAssetsChanged,
            onStatusMessage,
            onRequestCloseTab);

        // 2. Right Column, Top: Krita Color Selector
        _colorSelector.Draw(rightX, topY, rightWidth, rightColorHeight);

        // 3. Right Column, Middle: Layers Panel
        _layersPanel.Draw(
            rightX,
            topY + rightColorHeight,
            rightWidth,
            rightLayersHeight,
            ActiveTab,
            renderer,
            _toolOptions.TransformFilter,
            tryGetEngineIcon,
            onStatusMessage);

        // 4. Right Column, Bottom: Brush Presets & Tool Options Tabs
        _bottomTabsPanel.Draw(
            rightX,
            topY + rightColorHeight + rightLayersHeight,
            rightWidth,
            rightBottomHeight,
            _selectedTool,
            _brushPresets,
            ref _activePresetIndex,
            _toolOptions,
            ActiveTab,
            renderer,
            settings,
            () => _brushSettingsModal.Open(ActiveBrushPreset),
            onStatusMessage);

        // 5. New Art (.mart) Modal & Brush Settings Modal
        DrawNewArtModal(project, onAssetsChanged, onStatusMessage);
        _brushSettingsModal.Draw(_brushPresets, ref _activePresetIndex, _colorSelector.ActiveColorBytes, renderer, settings, onStatusMessage);
    }

    private void DrawCenterCanvasWorkspace(
        float x,
        float y,
        float width,
        float height,
        double currentTimeSeconds,
        MuteProject project,
        IMuteRenderer renderer,
        MuteTabletInputService tabletInput,
        MuteStudioSettings settings,
        string selectedDirectoryRelative,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action onAssetsChanged,
        Action<string> onStatusMessage,
        Action<int>? onRequestCloseTab)
    {
        ImGui.SetNextWindowPos(new float2(x, y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, height), ImGuiCond.Always);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings |
                    ImGuiWindowFlags.NoBringToFrontOnFocus;

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0.0f, 0.0f));
        bool open = ImGui.Begin("##ArtStudioCenterCanvasWindow", flags);
        ImGui.PopStyleVar();

        if (open)
        {
            const float tabBarHeight = 28.0f;
            const float footerHeight = 22.0f;
            const float toolStripWidth = 34.0f;
            float bodyHeight = MathF.Max(40.0f, height - tabBarHeight - footerHeight);

            // A. Top Document Tab Bar
            DrawArtTabBar(x, y, width, tabBarHeight, project, renderer, selectedDirectoryRelative, onAssetsChanged, onStatusMessage, onRequestCloseTab);

            // B. Left 1-Column Tool Strip (11 tool_*.webp icons)
            DrawLeftToolStrip(x, y + tabBarHeight, toolStripWidth, bodyHeight, tryGetEngineIcon, onStatusMessage);

            // C. Interactive Canvas Viewport
            float canvasViewX = x + toolStripWidth;
            float canvasViewY = y + tabBarHeight;
            float canvasViewW = MathF.Max(32.0f, width - toolStripWidth);
            DrawInteractiveCanvasViewport(
                canvasViewX,
                canvasViewY,
                canvasViewW,
                bodyHeight,
                currentTimeSeconds,
                renderer,
                tabletInput,
                settings,
                tryGetEngineIcon,
                onStatusMessage);

            // D. Bottom Canvas Footer Bar
            DrawCanvasFooterBar(x, y + tabBarHeight + bodyHeight, width, footerHeight, settings);
        }
        ImGui.End();
    }

    private void DrawArtTabBar(
        float x,
        float y,
        float width,
        float height,
        MuteProject project,
        IMuteRenderer renderer,
        string selectedDirectoryRelative,
        Action onAssetsChanged,
        Action<string> onStatusMessage,
        Action<int>? onRequestCloseTab)
    {
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(new float2(x, y), new float2(x + width, y + height), MuteStudioTheme.PackCol(22, 24, 30, 255));
        dl.AddLine(new float2(x, y + height - 1.0f), new float2(x + width, y + height - 1.0f), MuteStudioTheme.PackCol(46, 50, 62, 255));

        ImGui.SetCursorScreenPos(new float2(x + 6.0f, y + 3.0f));
        int tabToClose = -1;

        for (int i = 0; i < _tabs.Count; i++)
        {
            var tab = _tabs[i];
            bool isActive = (i == _activeTabIndex);
            string tabLabel = tab.IsDirty ? $"{tab.FileName} *" : tab.FileName;

            if (isActive)
            {
                ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.20f, 0.42f, 0.65f, 1.0f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.24f, 0.48f, 0.72f, 1.0f));
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.16f, 0.36f, 0.56f, 1.0f));
            }
            else
            {
                ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.14f, 0.16f, 0.20f, 1.0f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.20f, 0.23f, 0.28f, 1.0f));
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.18f, 0.34f, 0.52f, 1.0f));
            }

            if (ImGui.Button($"{tabLabel}##ArtTab_{i}"))
            {
                ActiveTabIndex = i;
            }
            if (ImGui.IsItemClicked(ImGuiMouseButton.Middle))
            {
                tabToClose = i;
            }
            ImGui.PopStyleColor(3);

            ImGui.SameLine(0.0f, 2.0f);
            if (ImGui.SmallButton($"x##CloseArtTab_{i}"))
            {
                tabToClose = i;
            }
            ImGui.SameLine(0.0f, 6.0f);
        }

        if (ImGui.Button("+##NewArtTabBtn"u8, new float2(24.0f, 21.0f)))
        {
            TriggerNewArtModal(project, selectedDirectoryRelative);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Create New Mute Art (.mart) Document"u8);

        if (ActiveTab != null)
        {
            ImGui.SameLine(0.0f, 8.0f);
            if (ImGui.Button("Save (.mart + Export)##SaveArtTopBtn"u8))
            {
                SaveArtTab(ActiveTab, project, renderer, onAssetsChanged, onStatusMessage);
            }
        }

        if (tabToClose >= 0)
        {
            if (onRequestCloseTab != null)
                onRequestCloseTab(tabToClose);
            else
                CloseArtTabAt(tabToClose, renderer);
        }
    }

    private void DrawLeftToolStrip(
        float x,
        float y,
        float width,
        float height,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action<string> onStatusMessage)
    {
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(new float2(x, y), new float2(x + width, y + height), MuteStudioTheme.PackCol(25, 28, 35, 255));
        dl.AddLine(new float2(x + width - 1.0f, y), new float2(x + width - 1.0f, y + height), MuteStudioTheme.PackCol(48, 52, 64, 255));

        const float iconSize = 18.0f;
        float2 iconDim = new(iconSize, iconSize);
        float curY = y + 6.0f;

        for (int i = 0; i < ToolStripOrder.Length; i++)
        {
            var tool = ToolStripOrder[i];
            bool isActive = (_selectedTool == tool);

            ImGui.SetCursorScreenPos(new float2(x + 4.0f, curY));
            if (isActive)
            {
                ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.22f, 0.48f, 0.74f, 1.0f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.26f, 0.54f, 0.80f, 1.0f));
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.18f, 0.42f, 0.66f, 1.0f));
            }
            else
            {
                ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.16f, 0.18f, 0.23f, 1.0f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.24f, 0.27f, 0.34f, 1.0f));
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.20f, 0.38f, 0.58f, 1.0f));
            }

            var (foundIcon, iconTex) = tryGetEngineIcon(tool.ToIconFileName());
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(4.0f, 4.0f));
            bool clicked = foundIcon
                ? ImGui.ImageButton($"##ArtToolBtn_{i}", iconTex.TextureRef, iconDim)
                : ImGui.Button($"{tool.ToString()[0]}##ArtToolBtn_{i}", new float2(26.0f, 26.0f));
            ImGui.PopStyleVar();
            ImGui.PopStyleColor(3);

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(tool.ToDisplayName());
            }

            if (clicked)
            {
                SelectTool(tool);
                onStatusMessage($"Selected {tool.ToDisplayName()}.");
            }

            curY += 30.0f;
        }
    }

    private enum CanvasOverlayMode
    {
        ActiveTool,
        ZoomCursor,
        PanCursor,
        ColorPicker,
        ShiftBrushResize
    }

    private void DrawInteractiveCanvasViewport(
        float x,
        float y,
        float width,
        float height,
        double currentTimeSeconds,
        IMuteRenderer renderer,
        MuteTabletInputService tabletInput,
        MuteStudioSettings settings,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action<string> onStatusMessage)
    {
        var dl = ImGui.GetWindowDrawList();
        float2 viewMin = new(x, y);
        float2 viewMax = new(x + width, y + height);
        dl.AddRectFilled(viewMin, viewMax, MuteStudioTheme.PackCol(18, 20, 25, 255));

        var tab = ActiveTab;
        if (tab == null)
        {
            string msg = "No .mart file open. Double-click a file in Art Directory or click '+' to create one.";
            float2 ts = ImGui.CalcTextSize(msg);
            dl.AddText(
                new float2(x + MathF.Max(12.0f, (width - ts.X) * 0.5f), y + (height - ts.Y) * 0.5f),
                MuteStudioTheme.PackCol(145, 152, 168, 220),
                msg);
            return;
        }

        var doc = tab.Document;
        if (!tab.CameraInitialized && width > 32.0f && height > 32.0f)
        {
            float fitX = (width - 48.0f) / Math.Max(1, doc.Width);
            float fitY = (height - 48.0f) / Math.Max(1, doc.Height);
            tab.CameraZoom = Math.Clamp(MathF.Min(fitX, fitY), 0.1f, 8.0f);
            tab.CameraPan = float2.Zero;
            tab.CameraInitialized = true;
        }

        ImGui.SetCursorScreenPos(viewMin);
        ImGui.InvisibleButton("##ArtCanvasViewportHitbox"u8, new float2(width, height));
        bool canvasHovered = ImGui.IsItemHovered();

        float2 viewCenter = new(x + width * 0.5f, y + height * 0.5f);
        float scaledW = doc.Width * tab.CameraZoom;
        float scaledH = doc.Height * tab.CameraZoom;
        float2 canvasScreenMin = new(
            MathF.Floor(viewCenter.X - scaledW * 0.5f + tab.CameraPan.X),
            MathF.Floor(viewCenter.Y - scaledH * 0.5f + tab.CameraPan.Y));

        // 1. Process Mouse / Tablet / Keyboard Modifier Gestures & Tool Edits BEFORE compositing/uploading
        //    so every stroke dab, zoom, pan, fill, and transform drag renders on the very same frame (0-frame lag).
        ProcessCanvasInputAndTools(
            tab,
            canvasHovered,
            viewCenter,
            ref canvasScreenMin,
            currentTimeSeconds,
            tabletInput,
            settings,
            onStatusMessage,
            out var overlayMode);

        // Recompute screen rect in case camera zoom/pan changed during input processing
        scaledW = doc.Width * tab.CameraZoom;
        scaledH = doc.Height * tab.CameraZoom;
        canvasScreenMin = new float2(
            MathF.Floor(viewCenter.X - scaledW * 0.5f + tab.CameraPan.X),
            MathF.Floor(viewCenter.Y - scaledH * 0.5f + tab.CameraPan.Y));
        float2 canvasScreenMax = canvasScreenMin + new float2(scaledW, scaledH);

        // 2. Recomposite dirty sub-region & upload only the dirty sub-rectangle to the GPU texture
        tab.RecompositeIfNeeded();
        bool fullUploadNeeded = tab.CachedCanvasTexture.Width != doc.Width || tab.CachedCanvasTexture.Height != doc.Height;
        if (tab.GpuTextureDirty || fullUploadNeeded)
        {
            var uploadRect = tab.ConsumePendingGpuUploadRect();
            if (fullUploadNeeded)
            {
                uploadRect = new MuteArtIntRect(0, 0, doc.Width, doc.Height);
            }

            if (renderer.TryUpdateDynamicTextureRegion(
                tab.DynamicTextureKey,
                doc.Width,
                doc.Height,
                tab.CompositeBuffer,
                uploadRect.X,
                uploadRect.Y,
                uploadRect.Width,
                uploadRect.Height,
                out var uploadedTex))
            {
                tab.CachedCanvasTexture = uploadedTex;
            }
            tab.GpuTextureDirty = false;
        }
        var canvasGpuTex = tab.CachedCanvasTexture;

        dl.PushClipRect(viewMin, viewMax, true);

        // 3. Draw transparency checkerboard background behind canvas
        DrawCheckerboardRect(dl, canvasScreenMin, canvasScreenMax, viewMin, viewMax);

        // 4. Draw composited RGBA canvas texture
        dl.AddImage(canvasGpuTex.TextureRef, canvasScreenMin, canvasScreenMax);
        dl.AddRect(canvasScreenMin, canvasScreenMax, MuteStudioTheme.PackCol(90, 98, 118, 220));

        // 5. Draw active selection outline
        if (tab.HasActiveSelection && tab.TryGetSelectionBounds(out int selX, out int selY, out int selW, out int selH))
        {
            float2 sMin = CanvasToScreen(new float2(selX, selY), canvasScreenMin, tab.CameraZoom);
            float2 sMax = CanvasToScreen(new float2(selX + selW, selY + selH), canvasScreenMin, tab.CameraZoom);
            dl.AddRect(sMin, sMax, MuteStudioTheme.PackCol(0, 0, 0, 220), 0.0f, ImDrawFlags.None, 2.0f);
            dl.AddRect(sMin, sMax, MuteStudioTheme.PackCol(110, 215, 255, 245), 0.0f, ImDrawFlags.None, 1.0f);
        }

        // 6. Draw Transform Gizmo handles (4 corners + 4 sides) when active
        if (tab.IsTransforming)
        {
            float2 tMin = CanvasToScreen(tab.TransformDestPos, canvasScreenMin, tab.CameraZoom);
            float2 tMax = CanvasToScreen(tab.TransformDestPos + tab.TransformDestSize, canvasScreenMin, tab.CameraZoom);
            float midX = (tMin.X + tMax.X) * 0.5f;
            float midY = (tMin.Y + tMax.Y) * 0.5f;

            dl.AddRect(tMin, tMax, MuteStudioTheme.PackCol(0, 0, 0, 200), 0.0f, ImDrawFlags.None, 2.6f);
            dl.AddRect(tMin, tMax, MuteStudioTheme.PackCol(255, 195, 65, 245), 0.0f, ImDrawFlags.None, 1.6f);

            Span<float2> handleCenters = stackalloc float2[8]
            {
                tMin,                        // TopLeft
                new float2(midX, tMin.Y),    // Top
                new float2(tMax.X, tMin.Y),  // TopRight
                new float2(tMax.X, midY),    // Right
                tMax,                        // BottomRight
                new float2(midX, tMax.Y),    // Bottom
                new float2(tMin.X, tMax.Y),  // BottomLeft
                new float2(tMin.X, midY)     // Left
            };

            uint handleFill = MuteStudioTheme.PackCol(255, 205, 80, 255);
            uint handleBorder = MuteStudioTheme.PackCol(20, 22, 28, 255);
            float2 halfH = new(4.5f, 4.5f);
            for (int h = 0; h < handleCenters.Length; h++)
            {
                float2 hc = handleCenters[h];
                dl.AddRectFilled(hc - halfH, hc + halfH, handleFill);
                dl.AddRect(hc - halfH, hc + halfH, handleBorder, 0.0f, ImDrawFlags.None, 1.2f);
            }
        }

        // 7. Draw Tool Overlays & Custom Cursors on top of the freshly updated canvas
        DrawCanvasToolOverlays(
            dl,
            tab,
            canvasHovered,
            canvasScreenMin,
            overlayMode,
            tryGetEngineIcon);

        dl.PopClipRect();
    }

    private void ProcessCanvasInputAndTools(
        OpenArtTab tab,
        bool canvasHovered,
        float2 viewCenter,
        ref float2 canvasScreenMin,
        double currentTimeSeconds,
        MuteTabletInputService tabletInput,
        MuteStudioSettings settings,
        Action<string> onStatusMessage,
        out CanvasOverlayMode overlayMode)
    {
        overlayMode = CanvasOverlayMode.ActiveTool;

        var io = ImGui.GetIO();
        float2 mp = io.MousePos;
        bool lmbDown = ImGui.IsMouseDown(ImGuiMouseButton.Left);
        bool lmbClicked = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        bool lmbReleased = ImGui.IsMouseReleased(ImGuiMouseButton.Left);
        bool mmbDown = ImGui.IsMouseDown(ImGuiMouseButton.Middle);
        bool mmbClicked = ImGui.IsMouseClicked(ImGuiMouseButton.Middle);

        bool spaceHeld = ImGui.IsKeyDown(ImGuiKey.Space);
        bool ctrlHeld = io.KeyCtrl;
        bool shiftHeld = io.KeyShift;

        // Mouse wheel zoom centered at mouse cursor
        if (canvasHovered && MathF.Abs(io.MouseWheel) > 0.001f)
        {
            float factor = io.MouseWheel > 0 ? 1.15f : (1.0f / 1.15f);
            tab.ZoomAtScreenPoint(viewCenter, mp, factor);
            float scaledW = tab.Document.Width * tab.CameraZoom;
            float scaledH = tab.Document.Height * tab.CameraZoom;
            canvasScreenMin = new float2(
                MathF.Floor(viewCenter.X - scaledW * 0.5f + tab.CameraPan.X),
                MathF.Floor(viewCenter.Y - scaledH * 0.5f + tab.CameraPan.Y));
        }

        // Determine transient override mode:
        // - Ctrl + Space: Transient Zoom (drag UP = zoom in, drag DOWN = zoom out, centered at initial click position)
        // - Space (without Ctrl) OR Middle Mouse Button: Transient Pan
        // - Ctrl (without Space): Transient Color Picker (picks on release)
        // - Shift (while on Brush tool and not mid-stroke): Interactive Brush Size drag (right = increase, left = decrease)
        bool transientZoom = (ctrlHeld && spaceHeld) || _selectedTool == MuteArtTool.Zoom;
        bool transientPan = (!ctrlHeld && spaceHeld) || _selectedTool == MuteArtTool.Pan || mmbDown;
        bool transientPick = !_isStrokeActive && ((ctrlHeld && !spaceHeld && !mmbDown) || _selectedTool == MuteArtTool.ColorPicker);
        bool transientBrushResize = !_isStrokeActive && !ctrlHeld && !spaceHeld && !mmbDown && shiftHeld && _selectedTool == MuteArtTool.Brush;

        // 1. Transient / Tool Zoom (Ctrl + Space + LMB vertical drag: UP = zoom in, DOWN = zoom out, centered on mouse pivot)
        if (transientZoom || _isZoomingWithCtrlSpaceOrTool)
        {
            overlayMode = CanvasOverlayMode.ZoomCursor;
            if (canvasHovered && lmbClicked && transientZoom)
            {
                _isZoomingWithCtrlSpaceOrTool = true;
                _zoomDragLastMouseScreen = mp;
                _zoomDragAnchorMouseScreen = mp;
            }

            if (_isZoomingWithCtrlSpaceOrTool)
            {
                if (lmbDown)
                {
                    float dy = _zoomDragLastMouseScreen.Y - mp.Y; // Positive when dragging UP
                    if (MathF.Abs(dy) > 0.1f)
                    {
                        float zoomFactor = MathF.Pow(1.01f, dy);
                        tab.ZoomAtScreenPoint(viewCenter, _zoomDragAnchorMouseScreen, zoomFactor);
                        _zoomDragLastMouseScreen = mp;
                    }
                }
                else
                {
                    _isZoomingWithCtrlSpaceOrTool = false;
                }
            }
            return;
        }

        // 2. Transient / Tool Pan (Space + LMB drag OR Middle Mouse Button drag)
        if (transientPan || _isPanningWithSpaceOrTool)
        {
            overlayMode = CanvasOverlayMode.PanCursor;
            if (canvasHovered && ((lmbClicked && transientPan) || mmbClicked))
            {
                _isPanningWithSpaceOrTool = true;
                _panDragLastMouseScreen = mp;
            }

            if (_isPanningWithSpaceOrTool)
            {
                if ((lmbDown && ((!ctrlHeld && spaceHeld) || _selectedTool == MuteArtTool.Pan)) || mmbDown)
                {
                    float2 delta = mp - _panDragLastMouseScreen;
                    tab.CameraPan += delta;
                    _panDragLastMouseScreen = mp;
                }
                else
                {
                    _isPanningWithSpaceOrTool = false;
                }
            }
            return;
        }

        // 3. Transient / Tool Color Picker (Hold Ctrl + LMB and pick color on release)
        if (transientPick || _isColorPickingWithCtrlOrTool)
        {
            overlayMode = CanvasOverlayMode.ColorPicker;
            float2 canvasPos = ScreenToCanvas(mp, canvasScreenMin, tab.CameraZoom);
            int px = Math.Clamp((int)MathF.Floor(canvasPos.X), 0, tab.Document.Width - 1);
            int py = Math.Clamp((int)MathF.Floor(canvasPos.Y), 0, tab.Document.Height - 1);

            if (canvasHovered && lmbClicked && transientPick)
            {
                _isColorPickingWithCtrlOrTool = true;
            }

            if (_isColorPickingWithCtrlOrTool && (lmbDown || lmbReleased))
            {
                tab.RecompositeIfNeeded();
                int idx = (py * tab.Document.Width + px) * 4;
                _pendingPickedColor = (
                    tab.CompositeBuffer[idx],
                    tab.CompositeBuffer[idx + 1],
                    tab.CompositeBuffer[idx + 2]);

                if (lmbReleased)
                {
                    _colorSelector.SetFromBytes(_pendingPickedColor.R, _pendingPickedColor.G, _pendingPickedColor.B);
                    _isColorPickingWithCtrlOrTool = false;
                    onStatusMessage($"Picked color #{_pendingPickedColor.R:X2}{_pendingPickedColor.G:X2}{_pendingPickedColor.B:X2}.");
                }
            }
            return;
        }

        // 4. Interactive Brush Resize (Hold Shift + LMB drag right = increase, left = decrease)
        if (transientBrushResize || _isResizingBrushWithShift)
        {
            overlayMode = CanvasOverlayMode.ShiftBrushResize;
            var preset = ActiveBrushPreset;
            if (canvasHovered && lmbClicked && transientBrushResize)
            {
                _isResizingBrushWithShift = true;
                _brushResizeAnchorMouseScreen = mp;
                _brushResizeStartSize = preset.Size;
            }

            if (_isResizingBrushWithShift)
            {
                if (lmbDown)
                {
                    float dx = mp.X - _brushResizeAnchorMouseScreen.X;
                    preset.Size = Math.Clamp(_brushResizeStartSize + dx * 0.5f, 1.0f, 500.0f);
                }
                else
                {
                    _isResizingBrushWithShift = false;
                }
            }
            return;
        }

        // Convert screen position to canvas pixel coordinates
        float2 curCanvasPos = ScreenToCanvas(mp, canvasScreenMin, tab.CameraZoom);
        var activeLayer = tab.Document.GetActiveLayer();
        var (colR, colG, colB) = _colorSelector.ActiveColorBytes;

        // 5. Active Tool Dispatch
        switch (_selectedTool)
        {
            case MuteArtTool.Brush:
            {
                var tabletSample = tabletInput.SampleCurrentStroke(settings.ArtTabletInputApi, lmbDown);
                bool effectiveEraser = _toolOptions.IsEraserMode || tabletSample.IsEraserInverted;
                ReadOnlySpan<byte> selMask = tab.HasActiveSelection ? tab.SelectionMask : default;
                var stabilizerSettings = _toolOptions.Stabilizer;

                if (canvasHovered && lmbClicked && activeLayer is { IsGroup: false, IsLocked: false })
                {
                    tabletInput.ClearCoalescedEvents();
                    BeginBrushStrokeAtCanvas(tab, curCanvasPos, tabletSample.Pressure, currentTimeSeconds, tabletSample.IsEraserInverted);
                }
                else if (_isStrokeActive && lmbDown && activeLayer is { IsGroup: false, IsLocked: false })
                {
                    tab.EnsureLayerWritable(activeLayer);
                    tabletInput.DrainStrokeEvents(settings.ArtTabletInputApi, isMouseDown: true, mp, currentTimeSeconds, _strokeInputEvents);

                    var frameDirty = MuteArtIntRect.Empty;
                    for (int i = 0; i < _strokeInputEvents.Count; i++)
                    {
                        var ev = _strokeInputEvents[i];
                        float2 evCanvasPos = ScreenToCanvas(ev.ScreenPos, canvasScreenMin, tab.CameraZoom);
                        bool evEraser = _toolOptions.IsEraserMode || ev.IsEraserInverted;

                        var (smoothedPos, smoothedPressure) = _stabilizerState.Step(
                            evCanvasPos,
                            ev.Pressure,
                            ev.Timestamp,
                            tab.CameraZoom,
                            stabilizerSettings);

                        float2 midPos = (_prevStabilizedPos + smoothedPos) * 0.5f;
                        float midPressure = (_prevStabilizedPressure + smoothedPressure) * 0.5f;

                        _strokeCarryDistance = MuteArtRasterizer.StrokeQuadraticCurveWithBounds(
                            activeLayer.PixelsRgba,
                            tab.Document.Width,
                            tab.Document.Height,
                            _prevStrokeMidpoint,
                            _prevMidpointPressure,
                            _prevStabilizedPos,
                            _prevStabilizedPressure,
                            midPos,
                            midPressure,
                            _strokeCarryDistance,
                            ActiveBrushPreset,
                            colR,
                            colG,
                            colB,
                            evEraser,
                            out var segDirty,
                            selMask,
                            _activeStrokeContext);

                        frameDirty = frameDirty.Union(segDirty);
                        _prevStrokeMidpoint = midPos;
                        _prevMidpointPressure = midPressure;
                        _prevStabilizedPos = smoothedPos;
                        _prevStabilizedPressure = smoothedPressure;
                    }

                    if (!frameDirty.IsEmpty)
                    {
                        tab.MarkEditedRegion(frameDirty, activeLayer.Id, dirtyThumbnail: false);
                    }
                }
                else if (_isStrokeActive && !lmbDown)
                {
                    var tailDirty = MuteArtIntRect.Empty;
                    if (activeLayer is { IsGroup: false, IsLocked: false })
                    {
                        tab.EnsureLayerWritable(activeLayer);
                        float2 finalPos = stabilizerSettings.Mode == MuteBrushSmoothingMode.Stabilizer
                            ? (stabilizerSettings.StrokeEnding > 0.001f
                                ? float2.Lerp(_prevStabilizedPos, curCanvasPos, stabilizerSettings.StrokeEnding)
                                : _prevStabilizedPos)
                            : curCanvasPos;

                        _strokeCarryDistance = MuteArtRasterizer.StrokeQuadraticCurveWithBounds(
                            activeLayer.PixelsRgba,
                            tab.Document.Width,
                            tab.Document.Height,
                            _prevStrokeMidpoint,
                            _prevMidpointPressure,
                            _prevStabilizedPos,
                            _prevStabilizedPressure,
                            finalPos,
                            _prevStabilizedPressure,
                            _strokeCarryDistance,
                            ActiveBrushPreset,
                            colR,
                            colG,
                            colB,
                            effectiveEraser,
                            out tailDirty,
                            selMask,
                            _activeStrokeContext);
                    }

                    tab.MarkEditedRegion(tailDirty, activeLayer?.Id, dirtyThumbnail: true);
                    CancelActiveStroke(tabletInput);
                }
                break;
            }

            case MuteArtTool.Fill:
            {
                if (canvasHovered && lmbClicked && activeLayer is { IsGroup: false, IsLocked: false })
                {
                    int sx = (int)MathF.Floor(curCanvasPos.X);
                    int sy = (int)MathF.Floor(curCanvasPos.Y);
                    if (sx >= 0 && sx < tab.Document.Width && sy >= 0 && sy < tab.Document.Height)
                    {
                        if (_toolOptions.FillSampleAllLayers)
                        {
                            tab.RecompositeIfNeeded();
                        }

                        tab.RecordUndoSnapshotForLayer(activeLayer.Id);
                        ReadOnlySpan<byte> sampleBuf = _toolOptions.FillSampleAllLayers ? tab.CompositeBuffer : activeLayer.PixelsRgba;
                        ReadOnlySpan<byte> selMask = tab.HasActiveSelection ? tab.SelectionMask : default;
                        var fillDirty = MuteArtRasterizer.FloodFillWithBounds(
                            activeLayer.PixelsRgba,
                            sampleBuf,
                            tab.Document.Width,
                            tab.Document.Height,
                            sx,
                            sy,
                            colR,
                            colG,
                            colB,
                            ActiveBrushPreset.Opacity,
                            _toolOptions.FillTolerance,
                            _toolOptions.IsEraserMode,
                            selMask);
                        tab.MarkEditedRegion(fillDirty, activeLayer.Id, dirtyThumbnail: true);
                    }
                }
                break;
            }

            case MuteArtTool.Line:
            case MuteArtTool.Rectangle:
            case MuteArtTool.Circle:
            case MuteArtTool.RectangularSelection:
            {
                if (canvasHovered && lmbClicked)
                {
                    _isShapeOrRectDragActive = true;
                    _dragStartCanvasPos = curCanvasPos;
                    _dragCurrentCanvasPos = curCanvasPos;
                }
                else if (_isShapeOrRectDragActive && lmbDown)
                {
                    _dragCurrentCanvasPos = SnapShapeDragEndpoint(_selectedTool, _dragStartCanvasPos, curCanvasPos, shiftHeld);
                }
                else if (_isShapeOrRectDragActive && !lmbDown)
                {
                    _isShapeOrRectDragActive = false;
                    _dragCurrentCanvasPos = SnapShapeDragEndpoint(_selectedTool, _dragStartCanvasPos, curCanvasPos, shiftHeld);

                    if (_selectedTool == MuteArtTool.RectangularSelection)
                    {
                        float dragDx = MathF.Abs(_dragCurrentCanvasPos.X - _dragStartCanvasPos.X);
                        float dragDy = MathF.Abs(_dragCurrentCanvasPos.Y - _dragStartCanvasPos.Y);
                        if (dragDx < 1.0f && dragDy < 1.0f)
                        {
                            tab.ClearSelection();
                            onStatusMessage("Cleared selection.");
                        }
                        else
                        {
                            MuteArtRasterizer.ApplyRectangularSelection(
                                tab.SelectionMask,
                                tab.Document.Width,
                                tab.Document.Height,
                                (int)MathF.Floor(_dragStartCanvasPos.X),
                                (int)MathF.Floor(_dragStartCanvasPos.Y),
                                (int)MathF.Floor(_dragCurrentCanvasPos.X),
                                (int)MathF.Floor(_dragCurrentCanvasPos.Y),
                                _toolOptions.SelectionCombineMode);
                            tab.RefreshHasActiveSelection();
                        }
                    }
                    else if (activeLayer is { IsGroup: false, IsLocked: false })
                    {
                        tab.RecordUndoSnapshotForLayer(activeLayer.Id);
                        ReadOnlySpan<byte> selMask = tab.HasActiveSelection ? tab.SelectionMask : default;
                        var shapeDirty = MuteArtIntRect.Empty;

                        if (_selectedTool == MuteArtTool.Line)
                        {
                            var linePreset = ActiveBrushPreset.Kind is MuteBrushKind.Pixel or MuteBrushKind.PixelPressure
                                ? _lineStrokePixelPreset
                                : _lineStrokeRoundPreset;
                            linePreset.Size = Math.Max(1.0f, _toolOptions.ShapeStrokeThickness);
                            linePreset.Opacity = ActiveBrushPreset.Opacity;

                            shapeDirty = MuteArtRasterizer.DrawStraightLineWithBounds(
                                activeLayer.PixelsRgba,
                                tab.Document.Width,
                                tab.Document.Height,
                                _dragStartCanvasPos,
                                _dragCurrentCanvasPos,
                                linePreset,
                                colR,
                                colG,
                                colB,
                                _toolOptions.IsEraserMode,
                                selMask);
                        }
                        else if (_selectedTool == MuteArtTool.Rectangle)
                        {
                            shapeDirty = MuteArtRasterizer.DrawRectangleShapeWithBounds(
                                activeLayer.PixelsRgba,
                                tab.Document.Width,
                                tab.Document.Height,
                                _dragStartCanvasPos,
                                _dragCurrentCanvasPos,
                                _toolOptions.ShapeDrawMode,
                                _toolOptions.ShapeStrokeThickness,
                                colR,
                                colG,
                                colB,
                                ActiveBrushPreset.Opacity,
                                _toolOptions.IsEraserMode,
                                selMask);
                        }
                        else if (_selectedTool == MuteArtTool.Circle)
                        {
                            shapeDirty = MuteArtRasterizer.DrawEllipseShapeWithBounds(
                                activeLayer.PixelsRgba,
                                tab.Document.Width,
                                tab.Document.Height,
                                _dragStartCanvasPos,
                                _dragCurrentCanvasPos,
                                _toolOptions.ShapeDrawMode,
                                _toolOptions.ShapeStrokeThickness,
                                colR,
                                colG,
                                colB,
                                ActiveBrushPreset.Opacity,
                                _toolOptions.IsEraserMode,
                                selMask);
                        }
                        tab.MarkEditedRegion(shapeDirty, activeLayer.Id, dirtyThumbnail: true);
                    }
                }
                break;
            }

            case MuteArtTool.FreehandSelection:
            {
                if (canvasHovered && lmbClicked)
                {
                    _freehandLassoPoints.Clear();
                    _freehandLassoPoints.Add(curCanvasPos);
                }
                else if (_freehandLassoPoints.Count > 0 && lmbDown)
                {
                    if (float2.Distance(_freehandLassoPoints[^1], curCanvasPos) >= 2.0f)
                        _freehandLassoPoints.Add(curCanvasPos);
                }
                else if (_freehandLassoPoints.Count > 0 && !lmbDown)
                {
                    float minX = float.MaxValue, minY = float.MaxValue;
                    float maxX = float.MinValue, maxY = float.MinValue;
                    for (int i = 0; i < _freehandLassoPoints.Count; i++)
                    {
                        var p = _freehandLassoPoints[i];
                        if (p.X < minX) minX = p.X;
                        if (p.Y < minY) minY = p.Y;
                        if (p.X > maxX) maxX = p.X;
                        if (p.Y > maxY) maxY = p.Y;
                    }

                    if (_freehandLassoPoints.Count < 3 || ((maxX - minX) < 1.0f && (maxY - minY) < 1.0f))
                    {
                        tab.ClearSelection();
                        onStatusMessage("Cleared selection.");
                    }
                    else
                    {
                        MuteArtRasterizer.ApplyFreehandPolygonSelection(
                            tab.SelectionMask,
                            tab.Document.Width,
                            tab.Document.Height,
                            _freehandLassoPoints,
                            _toolOptions.SelectionCombineMode);
                        tab.RefreshHasActiveSelection();
                    }
                    _freehandLassoPoints.Clear();
                }
                break;
            }

            case MuteArtTool.Transform:
            {
                if (tab.IsTransforming)
                {
                    float2 tMin = CanvasToScreen(tab.TransformDestPos, canvasScreenMin, tab.CameraZoom);
                    float2 tMax = CanvasToScreen(tab.TransformDestPos + tab.TransformDestSize, canvasScreenMin, tab.CameraZoom);
                    var hoveredHandle = OpenArtTab.HitTestTransformHandle(mp, tMin, tMax);

                    if (canvasHovered)
                    {
                        var activeOrHover = _activeTransformHandle != MuteTransformHandle.None ? _activeTransformHandle : hoveredHandle;
                        switch (activeOrHover)
                        {
                            case MuteTransformHandle.TopLeft:
                            case MuteTransformHandle.BottomRight:
                                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNWSE);
                                break;
                            case MuteTransformHandle.TopRight:
                            case MuteTransformHandle.BottomLeft:
                                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNESW);
                                break;
                            case MuteTransformHandle.Top:
                            case MuteTransformHandle.Bottom:
                                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNS);
                                break;
                            case MuteTransformHandle.Left:
                            case MuteTransformHandle.Right:
                                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);
                                break;
                            case MuteTransformHandle.Move:
                                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
                                break;
                        }
                    }

                    if (canvasHovered && lmbClicked)
                    {
                        if (hoveredHandle != MuteTransformHandle.None)
                        {
                            _activeTransformHandle = hoveredHandle;
                            _transformDragStartMouseCanvas = curCanvasPos;
                            _transformDragOrigPos = tab.TransformDestPos;
                            _transformDragOrigSize = tab.TransformDestSize;
                        }
                        else
                        {
                            // Clicking outside the floating gizmo plants/applies right away and clears selection
                            _activeTransformHandle = MuteTransformHandle.None;
                            bool hadModification = tab.HasTransformModification;
                            tab.CommitTransform(_toolOptions.TransformFilter);
                            tab.ClearSelection();
                            onStatusMessage(hadModification ? "Applied transform." : "Removed selection.");
                        }
                    }
                    else if (lmbDown && _activeTransformHandle != MuteTransformHandle.None)
                    {
                        float2 delta = curCanvasPos - _transformDragStartMouseCanvas;
                        OpenArtTab.ApplyTransformHandleDrag(
                            _activeTransformHandle,
                            _transformDragOrigPos,
                            _transformDragOrigSize,
                            delta,
                            out var newPos,
                            out var newSize,
                            preserveAspectRatio: shiftHeld);
                        tab.TransformDestPos = newPos;
                        tab.TransformDestSize = newSize;
                        tab.UpdateTransformPreview(_toolOptions.TransformFilter, interactiveDrag: true);
                    }
                    else if (!lmbDown && _activeTransformHandle != MuteTransformHandle.None)
                    {
                        tab.UpdateTransformPreview(_toolOptions.TransformFilter, interactiveDrag: false);
                        _activeTransformHandle = MuteTransformHandle.None;
                    }
                }
                else if (canvasHovered && lmbClicked)
                {
                    int cx = (int)MathF.Floor(curCanvasPos.X);
                    int cy = (int)MathF.Floor(curCanvasPos.Y);
                    bool inCanvas = cx >= 0 && cx < tab.Document.Width && cy >= 0 && cy < tab.Document.Height;

                    if (tab.HasActiveSelection)
                    {
                        bool insideSelectionBounds = tab.TryGetSelectionBounds(out int sx, out int sy, out int sw, out int sh) &&
                            curCanvasPos.X >= sx && curCanvasPos.X <= sx + sw &&
                            curCanvasPos.Y >= sy && curCanvasPos.Y <= sy + sh;

                        if (!insideSelectionBounds)
                        {
                            tab.ClearSelection();
                            onStatusMessage("Removed selection.");
                        }
                        else if (tab.BeginTransform())
                        {
                            _activeTransformHandle = MuteTransformHandle.Move;
                            _transformDragStartMouseCanvas = curCanvasPos;
                            _transformDragOrigPos = tab.TransformDestPos;
                            _transformDragOrigSize = tab.TransformDestSize;
                        }
                    }
                    else if (inCanvas && tab.BeginTransform())
                    {
                        _activeTransformHandle = MuteTransformHandle.Move;
                        _transformDragStartMouseCanvas = curCanvasPos;
                        _transformDragOrigPos = tab.TransformDestPos;
                        _transformDragOrigSize = tab.TransformDestSize;
                    }
                }
                break;
            }
        }
    }

    private void DrawCanvasToolOverlays(
        ImDrawListPtr dl,
        OpenArtTab tab,
        bool canvasHovered,
        float2 canvasScreenMin,
        CanvasOverlayMode overlayMode,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon)
    {
        float2 mp = ImGui.GetIO().MousePos;
        bool lmbDown = ImGui.IsMouseDown(ImGuiMouseButton.Left);

        switch (overlayMode)
        {
            case CanvasOverlayMode.ZoomCursor:
                if (canvasHovered || _isZoomingWithCtrlSpaceOrTool)
                    DrawCustomCursorIcon(mp, "cursor_zoom.webp", tryGetEngineIcon);
                return;

            case CanvasOverlayMode.PanCursor:
                if (canvasHovered || _isPanningWithSpaceOrTool)
                    DrawCustomCursorIcon(mp, "cursor_pan.webp", tryGetEngineIcon);
                return;

            case CanvasOverlayMode.ColorPicker:
                if (_isColorPickingWithCtrlOrTool && lmbDown)
                {
                    uint loupeCol = MuteStudioTheme.PackCol(_pendingPickedColor.R, _pendingPickedColor.G, _pendingPickedColor.B, 255);
                    dl.AddCircle(mp, 18.0f, loupeCol, 24, 5.0f);
                    dl.AddCircle(mp, 20.5f, MuteStudioTheme.PackCol(255, 255, 255, 230), 24, 1.5f);
                }
                if (canvasHovered || _isColorPickingWithCtrlOrTool)
                    DrawCustomCursorIcon(mp, "cursor_pick.webp", tryGetEngineIcon);
                return;

            case CanvasOverlayMode.ShiftBrushResize:
                if (_isResizingBrushWithShift && lmbDown)
                {
                    float previewRadius = (ActiveBrushPreset.Size * 0.5f) * tab.CameraZoom;
                    dl.AddCircle(_brushResizeAnchorMouseScreen, MathF.Max(1.5f, previewRadius), MuteStudioTheme.PackCol(110, 215, 255, 240), 32, 1.8f);
                }
                return;
        }

        if (canvasHovered && _selectedTool == MuteArtTool.Brush)
        {
            float radiusScreen = MathF.Max(1.5f, (ActiveBrushPreset.Size * 0.5f) * tab.CameraZoom);
            dl.AddCircle(mp, radiusScreen, MuteStudioTheme.PackCol(255, 255, 255, 200), 32, 1.2f);
            dl.AddCircle(mp, radiusScreen + 1.0f, MuteStudioTheme.PackCol(0, 0, 0, 180), 32, 1.0f);

            if (_isStrokeActive && ActiveBrushPreset.UsesPressureSize)
            {
                float liveDiam = Math.Max(1.0f, ActiveBrushPreset.Size * Math.Clamp(_prevStabilizedPressure, 0.02f, 1.0f));
                float liveRadiusScreen = MathF.Max(1.0f, (liveDiam * 0.5f) * tab.CameraZoom);
                dl.AddCircle(mp, liveRadiusScreen, MuteStudioTheme.PackCol(110, 215, 255, 210), 24, 1.2f);
            }
        }

        if (_isShapeOrRectDragActive && lmbDown &&
            _selectedTool is MuteArtTool.Line or MuteArtTool.Rectangle or MuteArtTool.Circle or MuteArtTool.RectangularSelection)
        {
            float2 p0Screen = CanvasToScreen(_dragStartCanvasPos, canvasScreenMin, tab.CameraZoom);
            float2 p1Screen = CanvasToScreen(_dragCurrentCanvasPos, canvasScreenMin, tab.CameraZoom);
            uint previewCol = MuteStudioTheme.PackCol(110, 215, 255, 240);

            if (_selectedTool == MuteArtTool.Line)
            {
                float previewThickness = Math.Clamp(_toolOptions.ShapeStrokeThickness * tab.CameraZoom, 1.5f, 96.0f);
                dl.AddLine(p0Screen, p1Screen, previewCol, previewThickness);
            }
            else if (_selectedTool == MuteArtTool.Circle)
            {
                float2 center = (p0Screen + p1Screen) * 0.5f;
                float2 radius = new(
                    MathF.Max(0.5f, MathF.Abs(p1Screen.X - p0Screen.X) * 0.5f),
                    MathF.Max(0.5f, MathF.Abs(p1Screen.Y - p0Screen.Y) * 0.5f));
                dl.AddEllipse(center, radius, previewCol, 0.0f, 0, 1.5f);
            }
            else
            {
                float2 rMin = float2.Min(p0Screen, p1Screen);
                float2 rMax = float2.Max(p0Screen, p1Screen);
                dl.AddRect(rMin, rMax, previewCol, 0.0f, ImDrawFlags.None, 1.5f);
            }
        }

        if (_selectedTool == MuteArtTool.FreehandSelection && _freehandLassoPoints.Count > 1 && lmbDown)
        {
            uint lassoCol = MuteStudioTheme.PackCol(110, 215, 255, 240);
            for (int i = 0; i < _freehandLassoPoints.Count - 1; i++)
            {
                float2 a = CanvasToScreen(_freehandLassoPoints[i], canvasScreenMin, tab.CameraZoom);
                float2 b = CanvasToScreen(_freehandLassoPoints[i + 1], canvasScreenMin, tab.CameraZoom);
                dl.AddLine(a, b, lassoCol, 1.5f);
            }
        }
    }

    private static void DrawCustomCursorIcon(
        float2 mouseScreenPos,
        string cursorIconName,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon)
    {
        var (found, tex) = tryGetEngineIcon(cursorIconName);
        if (!found)
            return;

        ImGui.SetMouseCursor(ImGuiMouseCursor.None);
        var fgDl = ImGui.GetForegroundDrawList();
        float2 half = new(10.0f, 10.0f);
        fgDl.AddImage(tex.TextureRef, mouseScreenPos - half, mouseScreenPos + half);
    }

    private static void DrawCheckerboardRect(
        ImDrawListPtr dl,
        float2 canvasMin,
        float2 canvasMax,
        float2 clipMin,
        float2 clipMax)
    {
        float x0 = MathF.Max(canvasMin.X, clipMin.X);
        float y0 = MathF.Max(canvasMin.Y, clipMin.Y);
        float x1 = MathF.Min(canvasMax.X, clipMax.X);
        float y1 = MathF.Min(canvasMax.Y, clipMax.Y);
        if (x1 <= x0 || y1 <= y0)
            return;

        uint lightCol = MuteStudioTheme.PackCol(185, 188, 194, 255);
        uint darkCol = MuteStudioTheme.PackCol(138, 142, 148, 255);
        dl.AddRectFilled(new float2(x0, y0), new float2(x1, y1), lightCol);

        const float tile = 32.0f;
        int startCol = (int)MathF.Floor((x0 - canvasMin.X) / tile);
        int endCol = (int)MathF.Ceiling((x1 - canvasMin.X) / tile);
        int startRow = (int)MathF.Floor((y0 - canvasMin.Y) / tile);
        int endRow = (int)MathF.Ceiling((y1 - canvasMin.Y) / tile);

        for (int r = startRow; r < endRow; r++)
        {
            float ry0 = MathF.Max(y0, canvasMin.Y + r * tile);
            float ry1 = MathF.Min(y1, canvasMin.Y + (r + 1) * tile);
            for (int c = startCol; c < endCol; c++)
            {
                if (((r + c) & 1) == 0)
                    continue;
                float cx0 = MathF.Max(x0, canvasMin.X + c * tile);
                float cx1 = MathF.Min(x1, canvasMin.X + (c + 1) * tile);
                dl.AddRectFilled(new float2(cx0, ry0), new float2(cx1, ry1), darkCol);
            }
        }
    }

    private void DrawCanvasFooterBar(
        float x,
        float y,
        float width,
        float height,
        MuteStudioSettings settings)
    {
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(new float2(x, y), new float2(x + width, y + height), MuteStudioTheme.PackCol(20, 22, 28, 255));
        dl.AddLine(new float2(x, y), new float2(x + width, y), MuteStudioTheme.PackCol(46, 50, 62, 255));

        var tab = ActiveTab;
        string eraserTag = _toolOptions.IsEraserMode ? " [ERASER ON]" : string.Empty;
        string info = tab != null
            ? $"{tab.FileName} ({tab.Document.Width}x{tab.Document.Height})  |  Zoom: {tab.CameraZoom * 100.0f:0}%  |  Tool: {_selectedTool.ToDisplayName()}{eraserTag}  |  Brush: {ActiveBrushPreset.Name} ({ActiveBrushPreset.Size:0.#}px)  |  Tablet API: {settings.ArtTabletInputApi.ToDisplayName()}"
            : $"Tool: {_selectedTool.ToDisplayName()}{eraserTag}  |  Tablet API: {settings.ArtTabletInputApi.ToDisplayName()}";

        dl.AddText(new float2(x + 8.0f, y + 3.0f), MuteStudioTheme.PackCol(185, 192, 208, 255), info);
    }

    private void DrawNewArtModal(
        MuteProject project,
        Action onAssetsChanged,
        Action<string> onStatusMessage)
    {
        if (_openNewArtModal)
        {
            ImGui.OpenPopup("New Mute Art (.mart)##Modal"u8);
            _openNewArtModal = false;
        }

        if (ImGui.BeginPopupModal("New Mute Art (.mart)##Modal"u8))
        {
            ImGui.Text("Create a new layered Mute Art (.mart) file:"u8);
            ImGui.InputText("Filename (.mart)"u8, _newArtNameInput);

            if (ImGui.RadioButton("Background (assets/bg/)"u8, !_newArtTargetSpritesFolder))
            {
                _newArtTargetSpritesFolder = false;
                _newArtWidth = project.Settings.BaseWidth;
                _newArtHeight = project.Settings.BaseHeight;
                _newArtTransparentBg = false;
            }
            ImGui.SameLine();
            if (ImGui.RadioButton("Character Sprite (assets/sprites/)"u8, _newArtTargetSpritesFolder))
            {
                _newArtTargetSpritesFolder = true;
                _newArtWidth = 720;
                _newArtHeight = 1080;
                _newArtTransparentBg = true;
            }

            ImGui.InputInt("Canvas Width (px)"u8, ref _newArtWidth);
            ImGui.InputInt("Canvas Height (px)"u8, ref _newArtHeight);
            _newArtWidth = Math.Clamp(_newArtWidth, 16, 8192);
            _newArtHeight = Math.Clamp(_newArtHeight, 16, 8192);

            ImGui.Checkbox("Transparent Initial Layer"u8, ref _newArtTransparentBg);

            ImGui.Separator();
            if (ImGui.Button("Create .mart"u8))
            {
                string folder = _newArtTargetSpritesFolder ? "assets/sprites" : "assets/bg";
                string rawName = _newArtNameInput.ToString().Trim();
                if (string.IsNullOrEmpty(rawName))
                    rawName = "new_art.mart";

                var created = CreateNewArtTab(
                    project,
                    $"{folder}/{rawName}",
                    _newArtWidth,
                    _newArtHeight,
                    _newArtTransparentBg,
                    saveImmediately: true);

                onAssetsChanged();
                onStatusMessage($"Created '{created.FileName}' ({_newArtWidth}x{_newArtHeight}) and companion '{project.Settings.ArtExportFormat.ToExtension()}' asset.");
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("Cancel"u8))
            {
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }
    }

    private static float2 CanvasToScreen(float2 canvasPos, float2 canvasScreenMin, float zoom) =>
        canvasScreenMin + canvasPos * zoom;

    private static float2 ScreenToCanvas(float2 screenPos, float2 canvasScreenMin, float zoom) =>
        (screenPos - canvasScreenMin) / MathF.Max(0.01f, zoom);
}
