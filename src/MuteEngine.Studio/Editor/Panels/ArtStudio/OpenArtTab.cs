using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using MuteEngine.Core.Art;
using MuteEngine.Runtime.Rendering;

namespace MuteEngine.Studio.Editor.Panels.ArtStudio;

public enum MuteArtTool
{
    Brush,
    Line,
    Rectangle,
    Circle,
    Fill,
    RectangularSelection,
    FreehandSelection,
    Transform,
    ColorPicker,
    Pan,
    Zoom
}

public enum MuteTransformHandle
{
    None,
    Move,
    TopLeft,
    Top,
    TopRight,
    Right,
    BottomRight,
    Bottom,
    BottomLeft,
    Left
}

public sealed record MuteArtClipboardData(
    byte[] PixelsRgba,
    int Width,
    int Height,
    int OriginX,
    int OriginY);

public static class MuteArtToolExtensions
{
    public static string ToDisplayName(this MuteArtTool tool) => tool switch
    {
        MuteArtTool.Brush => "Brush Tool (B)",
        MuteArtTool.Line => "Line Tool (L)",
        MuteArtTool.Rectangle => "Rectangle Shape Tool (U)",
        MuteArtTool.Circle => "Circle / Ellipse Shape Tool (O)",
        MuteArtTool.Fill => "Flood Fill Tool (F)",
        MuteArtTool.RectangularSelection => "Rectangular Selection Tool (Shift+S)",
        MuteArtTool.FreehandSelection => "Freehand Selection Tool (Shift+X)",
        MuteArtTool.Transform => "Transform Tool (Shift+F)",
        MuteArtTool.ColorPicker => "Color Picker Tool (I / Hold Ctrl)",
        MuteArtTool.Pan => "Pan Tool (H / Hold Space / Middle Click)",
        MuteArtTool.Zoom => "Zoom Tool (Z / Hold Ctrl+Space)",
        _ => "Brush Tool"
    };

    public static string ToIconFileName(this MuteArtTool tool) => tool switch
    {
        MuteArtTool.Brush => "tool_brush.webp",
        MuteArtTool.Line => "tool_transform_line.webp",
        MuteArtTool.Rectangle => "tool_rectangle.webp",
        MuteArtTool.Circle => "tool_circle.webp",
        MuteArtTool.Fill => "tool_fill.webp",
        MuteArtTool.RectangularSelection => "tool_rectangular_selection.webp",
        MuteArtTool.FreehandSelection => "tool_freehand_selection.webp",
        MuteArtTool.Transform => "tool_transform_selection.webp",
        MuteArtTool.ColorPicker => "tool_color_picker.webp",
        MuteArtTool.Pan => "tool_pan.webp",
        MuteArtTool.Zoom => "tool_zoom.webp",
        _ => "tool_brush.webp"
    };
}

public sealed class OpenArtTab
{
    public const int LayerThumbWidth = 28;
    public const int LayerThumbHeight = 20;

    private const int MaxUndoSteps = 32;
    private const int MaxRecycledBuffers = 8;
    private readonly List<MuteArtDocument> _undoStack = new();
    private readonly List<MuteArtDocument> _redoStack = new();
    private readonly Dictionary<byte[], int> _historyBufferRefCounts = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<byte[]> _recycledLayerBuffers = new();
    private byte[]? _thumbnailScratchBuffer;

    private readonly Dictionary<int, MuteGpuTexture> _layerThumbnailTextures = new();
    private readonly HashSet<int> _dirtyLayerThumbnails = new();
    private bool _allLayerThumbnailsDirty = true;

    public static MuteArtClipboardData? SharedClipboard { get; set; }

    public string FullPath { get; set; }
    public string FileName { get; set; }
    public MuteArtDocument Document { get; set; }
    public bool IsDirty { get; set; }
    public string DynamicTextureKey { get; } = Guid.NewGuid().ToString("N");
    public byte[] CompositeBuffer { get; private set; }
    public bool CompositeDirty { get; set; } = true;
    public bool GpuTextureDirty { get; set; } = true;
    public MuteArtIntRect PendingCompositeRect { get; private set; }
    public MuteArtIntRect PendingGpuUploadRect { get; private set; }
    public MuteGpuTexture CachedCanvasTexture { get; set; }

    // Viewport camera state
    public float2 CameraPan { get; set; } = float2.Zero;
    public float CameraZoom { get; set; } = 1.0f;
    public bool CameraInitialized { get; set; }

    // Selection mask (0 = unselected, 255 = selected) + cached selection bounds
    public byte[] SelectionMask { get; private set; }
    public bool HasActiveSelection { get; set; }
    private bool _selectionBoundsDirty = true;
    private bool _cachedHasSelectionBounds;
    private MuteArtIntRect _cachedSelectionBounds;

    // Active Transform gizmo state (Shift+F)
    public bool IsTransforming { get; set; }
    public int TransformLayerId { get; set; } = -1;
    public byte[]? TransformSourcePixels { get; set; }
    public byte[]? TransformLayerOriginalPixels { get; set; }
    public byte[]? TransformLayerBasePixels { get; set; }
    public int TransformSrcX { get; set; }
    public int TransformSrcY { get; set; }
    public int TransformSrcW { get; set; }
    public int TransformSrcH { get; set; }
    public float2 TransformDestPos { get; set; }
    public float2 TransformDestSize { get; set; }
    public bool TransformFlipH { get; set; }
    public bool TransformFlipV { get; set; }
    public bool TransformFromPaste { get; private set; }

    public bool HasTransformModification =>
        IsTransforming &&
        (TransformFromPaste ||
         TransformFlipH ||
         TransformFlipV ||
         (int)MathF.Round(TransformDestPos.X) != TransformSrcX ||
         (int)MathF.Round(TransformDestPos.Y) != TransformSrcY ||
         Math.Max(1, (int)MathF.Round(TransformDestSize.X)) != TransformSrcW ||
         Math.Max(1, (int)MathF.Round(TransformDestSize.Y)) != TransformSrcH);

    // Cached transform preview buffers & dirty-rect tracking
    private byte[]? _transformResampledCache;
    private int _cachedResampleW;
    private int _cachedResampleH;
    private bool _cachedResampleFlipH;
    private bool _cachedResampleFlipV;
    private MuteResampleFilter _cachedResampleFilter;
    private bool _hasTransformPreviewState;
    private int _lastPreviewDstX;
    private int _lastPreviewDstY;
    private MuteArtIntRect _lastTransformDrawnRect;

    public OpenArtTab(string fullPath, MuteArtDocument document)
    {
        FullPath = Path.GetFullPath(fullPath);
        FileName = Path.GetFileName(FullPath);
        Document = document;
        CompositeBuffer = new byte[document.Width * document.Height * 4];
        SelectionMask = new byte[document.Width * document.Height];
        var fullRect = new MuteArtIntRect(0, 0, document.Width, document.Height);
        PendingCompositeRect = fullRect;
        PendingGpuUploadRect = fullRect;
    }

    /// <summary>
    /// Computes the new camera zoom and pan so that the canvas pixel underneath <paramref name="pivotScreenPos"/>
    /// remains anchored at the exact same screen position after zooming.
    /// </summary>
    public static (float NewZoom, float2 NewPan) CalculateZoomAtPivot(
        float currentZoom,
        float2 currentPan,
        float2 viewCenter,
        float2 pivotScreenPos,
        float zoomFactor,
        float minZoom = 0.1f,
        float maxZoom = 32.0f)
    {
        float safeOldZoom = MathF.Max(0.01f, currentZoom);
        float newZoom = Math.Clamp(safeOldZoom * zoomFactor, minZoom, maxZoom);
        float ratio = newZoom / safeOldZoom;
        float2 relToCenter = pivotScreenPos - viewCenter;
        float2 newPan = relToCenter * (1.0f - ratio) + currentPan * ratio;
        return (newZoom, newPan);
    }

    public void ZoomAtScreenPoint(float2 viewCenter, float2 pivotScreenPos, float zoomFactor, float minZoom = 0.1f, float maxZoom = 32.0f)
    {
        var (newZoom, newPan) = CalculateZoomAtPivot(CameraZoom, CameraPan, viewCenter, pivotScreenPos, zoomFactor, minZoom, maxZoom);
        CameraZoom = newZoom;
        CameraPan = newPan;
    }

    public static MuteTransformHandle HitTestTransformHandle(
        float2 mouseScreenPos,
        float2 boxScreenMin,
        float2 boxScreenMax,
        float handleHitRadiusScreen = 8.0f)
    {
        float midX = (boxScreenMin.X + boxScreenMax.X) * 0.5f;
        float midY = (boxScreenMin.Y + boxScreenMax.Y) * 0.5f;

        ReadOnlySpan<(MuteTransformHandle Handle, float2 Pos)> handles =
        [
            (MuteTransformHandle.TopLeft, new float2(boxScreenMin.X, boxScreenMin.Y)),
            (MuteTransformHandle.TopRight, new float2(boxScreenMax.X, boxScreenMin.Y)),
            (MuteTransformHandle.BottomRight, new float2(boxScreenMax.X, boxScreenMax.Y)),
            (MuteTransformHandle.BottomLeft, new float2(boxScreenMin.X, boxScreenMax.Y)),
            (MuteTransformHandle.Top, new float2(midX, boxScreenMin.Y)),
            (MuteTransformHandle.Right, new float2(boxScreenMax.X, midY)),
            (MuteTransformHandle.Bottom, new float2(midX, boxScreenMax.Y)),
            (MuteTransformHandle.Left, new float2(boxScreenMin.X, midY))
        ];

        float bestDistSq = handleHitRadiusScreen * handleHitRadiusScreen;
        MuteTransformHandle best = MuteTransformHandle.None;

        foreach (var (handle, pos) in handles)
        {
            float dSq = float2.DistanceSquared(mouseScreenPos, pos);
            if (dSq <= bestDistSq)
            {
                bestDistSq = dSq;
                best = handle;
            }
        }

        if (best != MuteTransformHandle.None)
            return best;

        if (mouseScreenPos.X >= boxScreenMin.X && mouseScreenPos.X <= boxScreenMax.X &&
            mouseScreenPos.Y >= boxScreenMin.Y && mouseScreenPos.Y <= boxScreenMax.Y)
        {
            return MuteTransformHandle.Move;
        }

        return MuteTransformHandle.None;
    }

    public static void ApplyTransformHandleDrag(
        MuteTransformHandle handle,
        float2 origPos,
        float2 origSize,
        float2 canvasDelta,
        out float2 newPos,
        out float2 newSize,
        bool preserveAspectRatio = false)
    {
        newPos = origPos;
        newSize = origSize;
        float right = origPos.X + origSize.X;
        float bottom = origPos.Y + origSize.Y;

        switch (handle)
        {
            case MuteTransformHandle.Move:
                newPos = origPos + canvasDelta;
                return;

            case MuteTransformHandle.TopLeft:
                newPos.X = MathF.Min(right - 1.0f, origPos.X + canvasDelta.X);
                newPos.Y = MathF.Min(bottom - 1.0f, origPos.Y + canvasDelta.Y);
                newSize.X = MathF.Max(1.0f, right - newPos.X);
                newSize.Y = MathF.Max(1.0f, bottom - newPos.Y);
                if (preserveAspectRatio && origSize.X > 0.5f && origSize.Y > 0.5f)
                {
                    float scale = MathF.Max(newSize.X / origSize.X, newSize.Y / origSize.Y);
                    newSize = new float2(MathF.Max(1.0f, origSize.X * scale), MathF.Max(1.0f, origSize.Y * scale));
                    newPos = new float2(right - newSize.X, bottom - newSize.Y);
                }
                break;

            case MuteTransformHandle.Top:
                newPos.Y = MathF.Min(bottom - 1.0f, origPos.Y + canvasDelta.Y);
                newSize.Y = MathF.Max(1.0f, bottom - newPos.Y);
                break;

            case MuteTransformHandle.TopRight:
                newPos.Y = MathF.Min(bottom - 1.0f, origPos.Y + canvasDelta.Y);
                newSize.X = MathF.Max(1.0f, origSize.X + canvasDelta.X);
                newSize.Y = MathF.Max(1.0f, bottom - newPos.Y);
                if (preserveAspectRatio && origSize.X > 0.5f && origSize.Y > 0.5f)
                {
                    float scale = MathF.Max(newSize.X / origSize.X, newSize.Y / origSize.Y);
                    newSize = new float2(MathF.Max(1.0f, origSize.X * scale), MathF.Max(1.0f, origSize.Y * scale));
                    newPos.Y = bottom - newSize.Y;
                }
                break;

            case MuteTransformHandle.Right:
                newSize.X = MathF.Max(1.0f, origSize.X + canvasDelta.X);
                break;

            case MuteTransformHandle.BottomRight:
                newSize.X = MathF.Max(1.0f, origSize.X + canvasDelta.X);
                newSize.Y = MathF.Max(1.0f, origSize.Y + canvasDelta.Y);
                if (preserveAspectRatio && origSize.X > 0.5f && origSize.Y > 0.5f)
                {
                    float scale = MathF.Max(newSize.X / origSize.X, newSize.Y / origSize.Y);
                    newSize = new float2(MathF.Max(1.0f, origSize.X * scale), MathF.Max(1.0f, origSize.Y * scale));
                }
                break;

            case MuteTransformHandle.Bottom:
                newSize.Y = MathF.Max(1.0f, origSize.Y + canvasDelta.Y);
                break;

            case MuteTransformHandle.BottomLeft:
                newPos.X = MathF.Min(right - 1.0f, origPos.X + canvasDelta.X);
                newSize.X = MathF.Max(1.0f, right - newPos.X);
                newSize.Y = MathF.Max(1.0f, origSize.Y + canvasDelta.Y);
                if (preserveAspectRatio && origSize.X > 0.5f && origSize.Y > 0.5f)
                {
                    float scale = MathF.Max(newSize.X / origSize.X, newSize.Y / origSize.Y);
                    newSize = new float2(MathF.Max(1.0f, origSize.X * scale), MathF.Max(1.0f, origSize.Y * scale));
                    newPos.X = right - newSize.X;
                }
                break;

            case MuteTransformHandle.Left:
                newPos.X = MathF.Min(right - 1.0f, origPos.X + canvasDelta.X);
                newSize.X = MathF.Max(1.0f, right - newPos.X);
                break;
        }
    }

    public void EnsureBuffersMatchDocument()
    {
        int expectedRgba = Document.Width * Document.Height * 4;
        if (CompositeBuffer.Length != expectedRgba)
        {
            CompositeBuffer = new byte[expectedRgba];
            var full = new MuteArtIntRect(0, 0, Document.Width, Document.Height);
            PendingCompositeRect = full;
            PendingGpuUploadRect = full;
        }

        int expectedMask = Document.Width * Document.Height;
        if (SelectionMask.Length != expectedMask)
        {
            SelectionMask = new byte[expectedMask];
            _selectionBoundsDirty = true;
        }
    }

    public void RecompositeIfNeeded()
    {
        if (!CompositeDirty)
            return;

        EnsureBuffersMatchDocument();
        var region = PendingCompositeRect.Clamp(Document.Width, Document.Height);
        if (region.IsEmpty)
            region = new MuteArtIntRect(0, 0, Document.Width, Document.Height);

        MuteArtCompositor.CompositeRegionInto(Document, CompositeBuffer, region);
        PendingCompositeRect = MuteArtIntRect.Empty;
        CompositeDirty = false;
        PendingGpuUploadRect = PendingGpuUploadRect.Union(region);
        GpuTextureDirty = true;
    }

    public MuteArtIntRect ConsumePendingGpuUploadRect()
    {
        var region = PendingGpuUploadRect.Clamp(Document.Width, Document.Height);
        if (region.IsEmpty)
            region = new MuteArtIntRect(0, 0, Document.Width, Document.Height);

        PendingGpuUploadRect = MuteArtIntRect.Empty;
        GpuTextureDirty = false;
        return region;
    }

    public void MarkEdited(int? editedLayerId = null, bool dirtyThumbnail = true)
    {
        MarkEditedRegion(
            new MuteArtIntRect(0, 0, Document.Width, Document.Height),
            editedLayerId,
            dirtyThumbnail);
    }

    public void MarkEditedRegion(MuteArtIntRect dirtyRegion, int? editedLayerId = null, bool dirtyThumbnail = true)
    {
        IsDirty = true;
        var clamped = dirtyRegion.Clamp(Document.Width, Document.Height);
        if (!clamped.IsEmpty)
        {
            PendingCompositeRect = PendingCompositeRect.Union(clamped);
            CompositeDirty = true;
            GpuTextureDirty = true;
        }

        if (!dirtyThumbnail)
            return;

        if (editedLayerId.HasValue)
        {
            _dirtyLayerThumbnails.Add(editedLayerId.Value);
        }
        else if (Document.GetActiveLayer() is { } active)
        {
            _dirtyLayerThumbnails.Add(active.Id);
        }
        else
        {
            _allLayerThumbnailsDirty = true;
        }
    }

    public void MarkAllThumbnailsDirty()
    {
        _allLayerThumbnailsDirty = true;
    }

    public MuteGpuTexture GetOrUpdateLayerThumbnail(MuteArtLayer layer, IMuteRenderer renderer)
    {
        if (layer.IsGroup || layer.PixelsRgba.Length < Document.Width * Document.Height * 4)
            return default;

        bool needsUpdate = _allLayerThumbnailsDirty ||
                           _dirtyLayerThumbnails.Contains(layer.Id) ||
                           !_layerThumbnailTextures.TryGetValue(layer.Id, out var cachedTex) ||
                           cachedTex.Width != LayerThumbWidth ||
                           cachedTex.Height != LayerThumbHeight;

        if (!needsUpdate && _layerThumbnailTextures.TryGetValue(layer.Id, out var validTex))
            return validTex;

        if (_allLayerThumbnailsDirty)
        {
            _allLayerThumbnailsDirty = false;
            foreach (var l in Document.Layers)
            {
                if (!l.IsGroup)
                    _dirtyLayerThumbnails.Add(l.Id);
            }
        }

        _dirtyLayerThumbnails.Remove(layer.Id);

        int thumbBytes = LayerThumbWidth * LayerThumbHeight * 4;
        if (_thumbnailScratchBuffer == null || _thumbnailScratchBuffer.Length != thumbBytes)
            _thumbnailScratchBuffer = new byte[thumbBytes];

        MuteArtRasterizer.ResampleRgbaInto(
            layer.PixelsRgba,
            Document.Width,
            Document.Height,
            _thumbnailScratchBuffer,
            LayerThumbWidth,
            LayerThumbHeight,
            MuteResampleFilter.NearestNeighbor);

        string thumbKey = $"{DynamicTextureKey}_layer_{layer.Id}";
        if (renderer.TryUpdateDynamicTexture(thumbKey, LayerThumbWidth, LayerThumbHeight, _thumbnailScratchBuffer, out var gpuTex))
        {
            _layerThumbnailTextures[layer.Id] = gpuTex;
            return gpuTex;
        }

        return default;
    }

    public void RemoveLayerThumbnail(int layerId, IMuteRenderer? renderer)
    {
        _dirtyLayerThumbnails.Remove(layerId);
        if (_layerThumbnailTextures.Remove(layerId))
        {
            renderer?.RemoveDynamicTexture($"{DynamicTextureKey}_layer_{layerId}");
        }
    }

    public void ReleaseAllGpuTextures(IMuteRenderer renderer)
    {
        renderer.RemoveDynamicTexture(DynamicTextureKey);
        foreach (int layerId in _layerThumbnailTextures.Keys)
        {
            renderer.RemoveDynamicTexture($"{DynamicTextureKey}_layer_{layerId}");
        }
        _layerThumbnailTextures.Clear();
        _dirtyLayerThumbnails.Clear();
    }

    // =========================================================================
    // Copy-On-Write (COW) Undo / Redo with Buffer Reference Counting & Recycling
    // =========================================================================

    private byte[] AcquireLayerBufferCopy(byte[] source)
    {
        while (_recycledLayerBuffers.Count > 0)
        {
            var candidate = _recycledLayerBuffers.Pop();
            if (candidate.Length == source.Length)
            {
                Buffer.BlockCopy(source, 0, candidate, 0, source.Length);
                return candidate;
            }
        }

        return (byte[])source.Clone();
    }

    private bool IsBufferReferencedByCurrentDocument(byte[] buffer)
    {
        for (int i = 0; i < Document.Layers.Count; i++)
        {
            if (ReferenceEquals(Document.Layers[i].PixelsRgba, buffer))
                return true;
        }
        return false;
    }

    private void AddSnapshotRefCounts(MuteArtDocument snapshot)
    {
        for (int i = 0; i < snapshot.Layers.Count; i++)
        {
            var buf = snapshot.Layers[i].PixelsRgba;
            if (buf.Length == 0)
                continue;

            _historyBufferRefCounts.TryGetValue(buf, out int count);
            _historyBufferRefCounts[buf] = count + 1;
        }
    }

    private void ReleaseSnapshotRefCounts(MuteArtDocument snapshot)
    {
        for (int i = 0; i < snapshot.Layers.Count; i++)
        {
            var buf = snapshot.Layers[i].PixelsRgba;
            if (buf.Length == 0)
                continue;

            if (_historyBufferRefCounts.TryGetValue(buf, out int count))
            {
                if (count <= 1)
                {
                    _historyBufferRefCounts.Remove(buf);
                    if (_recycledLayerBuffers.Count < MaxRecycledBuffers &&
                        buf.Length == Document.Width * Document.Height * 4 &&
                        !IsBufferReferencedByCurrentDocument(buf))
                    {
                        _recycledLayerBuffers.Push(buf);
                    }
                }
                else
                {
                    _historyBufferRefCounts[buf] = count - 1;
                }
            }
        }
    }

    private MuteArtDocument CaptureCowSnapshot()
    {
        var snap = new MuteArtDocument(Document.Width, Document.Height, createDefaultLayer: false)
        {
            ActiveLayerId = Document.ActiveLayerId
        };

        for (int i = 0; i < Document.Layers.Count; i++)
        {
            snap.Layers.Add(Document.Layers[i].Clone(clonePixels: false));
        }

        AddSnapshotRefCounts(snap);
        return snap;
    }

    private void RestoreFromCowSnapshot(MuteArtDocument snapshot)
    {
        bool dimsChanged = Document.Width != snapshot.Width || Document.Height != snapshot.Height;
        if (dimsChanged)
        {
            Document.RestoreDimensions(snapshot.Width, snapshot.Height);
            _recycledLayerBuffers.Clear();
        }

        Document.ActiveLayerId = snapshot.ActiveLayerId;
        Document.Layers.Clear();
        for (int i = 0; i < snapshot.Layers.Count; i++)
        {
            Document.Layers.Add(snapshot.Layers[i].Clone(clonePixels: false));
        }

        if (dimsChanged)
        {
            EnsureBuffersMatchDocument();
            ClearSelection();
        }
    }

    private void PushUndoCowSnapshot(MuteArtDocument snapshot)
    {
        _undoStack.Add(snapshot);
        if (_undoStack.Count > MaxUndoSteps)
        {
            var oldest = _undoStack[0];
            _undoStack.RemoveAt(0);
            ReleaseSnapshotRefCounts(oldest);
        }
    }

    private void ClearRedoStack()
    {
        for (int i = _redoStack.Count - 1; i >= 0; i--)
        {
            ReleaseSnapshotRefCounts(_redoStack[i]);
        }
        _redoStack.Clear();
    }

    public void EnsureLayerWritable(MuteArtLayer? layer)
    {
        if (layer == null || layer.IsGroup || layer.PixelsRgba.Length == 0)
            return;

        if (_historyBufferRefCounts.TryGetValue(layer.PixelsRgba, out int count) && count > 0)
        {
            layer.PixelsRgba = AcquireLayerBufferCopy(layer.PixelsRgba);
        }
    }

    /// <summary>
    /// Records an undo snapshot before modifying a single target paint layer.
    /// All other layers share their pixel buffers zero-copy via Copy-On-Write, and the target layer
    /// reuses recycled buffers so pen-down incurs zero LOH allocations across multi-layer documents.
    /// </summary>
    public void RecordUndoSnapshotForLayer(int targetLayerId)
    {
        ClearRedoStack();
        PushUndoCowSnapshot(CaptureCowSnapshot());
        EnsureLayerWritable(Document.GetLayerById(targetLayerId));
    }

    /// <summary>
    /// Returns the unmodified pre-stroke RGBA buffer captured in the latest undo snapshot for <paramref name="layerId"/>,
    /// enabling zero-copy Wash (Glaze) blending against the pre-stroke layer state.
    /// </summary>
    public byte[]? TryGetLatestUndoLayerPixels(int layerId)
    {
        if (_undoStack.Count == 0)
            return null;

        return _undoStack[^1].GetLayerById(layerId)?.PixelsRgba;
    }

    /// <summary>
    /// Records a zero-copy structural undo snapshot (layer add, group add, delete, reorder, visibility/blend change)
    /// without cloning any layer pixel arrays. Any subsequent pixel edit detaches on write automatically.
    /// </summary>
    public void RecordUndoSnapshotStructural()
    {
        ClearRedoStack();
        PushUndoCowSnapshot(CaptureCowSnapshot());
    }

    public void RecordUndoSnapshot()
    {
        ClearRedoStack();
        PushUndoCowSnapshot(CaptureCowSnapshot());
        for (int i = 0; i < Document.Layers.Count; i++)
        {
            EnsureLayerWritable(Document.Layers[i]);
        }
    }

    public bool Undo()
    {
        if (IsTransforming)
        {
            if (HasTransformModification)
            {
                CommitTransform(MuteResampleFilter.Lanczos3);
            }
            else
            {
                CancelTransform(revertPixels: true);
            }
        }

        if (_undoStack.Count == 0)
            return false;

        var currentSnap = CaptureCowSnapshot();
        _redoStack.Add(currentSnap);

        var prev = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        RestoreFromCowSnapshot(prev);
        ReleaseSnapshotRefCounts(prev);

        EnsureBuffersMatchDocument();
        IsDirty = true;
        var full = new MuteArtIntRect(0, 0, Document.Width, Document.Height);
        PendingCompositeRect = full;
        PendingGpuUploadRect = full;
        CompositeDirty = true;
        GpuTextureDirty = true;
        _allLayerThumbnailsDirty = true;
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0)
            return false;

        CancelTransform(revertPixels: true);
        PushUndoCowSnapshot(CaptureCowSnapshot());

        var next = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        RestoreFromCowSnapshot(next);
        ReleaseSnapshotRefCounts(next);

        EnsureBuffersMatchDocument();
        IsDirty = true;
        var full = new MuteArtIntRect(0, 0, Document.Width, Document.Height);
        PendingCompositeRect = full;
        PendingGpuUploadRect = full;
        CompositeDirty = true;
        GpuTextureDirty = true;
        _allLayerThumbnailsDirty = true;
        return true;
    }

    public void SelectAll()
    {
        EnsureBuffersMatchDocument();
        Array.Fill(SelectionMask, (byte)255);
        HasActiveSelection = true;
        _cachedHasSelectionBounds = Document.Width > 0 && Document.Height > 0;
        _cachedSelectionBounds = new MuteArtIntRect(0, 0, Document.Width, Document.Height);
        _selectionBoundsDirty = false;
    }

    public void ClearSelection()
    {
        EnsureBuffersMatchDocument();
        Array.Clear(SelectionMask, 0, SelectionMask.Length);
        HasActiveSelection = false;
        _cachedHasSelectionBounds = false;
        _cachedSelectionBounds = MuteArtIntRect.Empty;
        _selectionBoundsDirty = false;
    }

    public void InvertSelection()
    {
        EnsureBuffersMatchDocument();
        for (int i = 0; i < SelectionMask.Length; i++)
        {
            SelectionMask[i] = (byte)(255 - SelectionMask[i]);
        }
        RefreshHasActiveSelection();
    }

    public void RefreshHasActiveSelection()
    {
        int w = Document.Width;
        int h = Document.Height;
        int total = w * h;
        if (w <= 0 || h <= 0 || SelectionMask.Length < total)
        {
            HasActiveSelection = false;
            _cachedHasSelectionBounds = false;
            _cachedSelectionBounds = MuteArtIntRect.Empty;
            _selectionBoundsDirty = false;
            return;
        }

        ReadOnlySpan<byte> mask = SelectionMask.AsSpan(0, total);
        int firstNonZero = mask.IndexOfAnyExcept((byte)0);
        if (firstNonZero < 0)
        {
            HasActiveSelection = false;
            _cachedHasSelectionBounds = false;
            _cachedSelectionBounds = MuteArtIntRect.Empty;
            _selectionBoundsDirty = false;
            return;
        }

        int lastNonZero = mask.LastIndexOfAnyExcept((byte)0);
        int minY = firstNonZero / w;
        int maxY = lastNonZero / w;
        int minX = w - 1;
        int maxX = 0;

        for (int y = minY; y <= maxY; y++)
        {
            ReadOnlySpan<byte> row = mask.Slice(y * w, w);
            int rowFirst = row.IndexOfAnyExcept((byte)0);
            if (rowFirst < 0)
                continue;
            if (rowFirst < minX)
                minX = rowFirst;

            int rowLast = row.LastIndexOfAnyExcept((byte)0);
            if (rowLast > maxX)
                maxX = rowLast;
        }

        HasActiveSelection = true;
        _cachedHasSelectionBounds = maxX >= minX;
        _cachedSelectionBounds = _cachedHasSelectionBounds
            ? MuteArtIntRect.FromMinMax(minX, minY, maxX, maxY)
            : MuteArtIntRect.Empty;
        _selectionBoundsDirty = false;
    }

    public bool TryGetSelectionBounds(out int minX, out int minY, out int width, out int height)
    {
        if (_selectionBoundsDirty)
        {
            RefreshHasActiveSelection();
        }

        if (!_cachedHasSelectionBounds || _cachedSelectionBounds.IsEmpty)
        {
            minX = 0;
            minY = 0;
            width = Document.Width;
            height = Document.Height;
            return false;
        }

        minX = _cachedSelectionBounds.X;
        minY = _cachedSelectionBounds.Y;
        width = _cachedSelectionBounds.Width;
        height = _cachedSelectionBounds.Height;
        return true;
    }

    public bool CopySelectionToClipboard()
    {
        var layer = Document.GetActiveLayer();
        if (layer == null || layer.IsGroup)
            return false;

        if (IsTransforming && TransformSourcePixels != null)
        {
            SharedClipboard = new MuteArtClipboardData(
                (byte[])TransformSourcePixels.Clone(),
                TransformSrcW,
                TransformSrcH,
                (int)MathF.Round(TransformDestPos.X),
                (int)MathF.Round(TransformDestPos.Y));
            return true;
        }

        int w = Document.Width;
        int h = Document.Height;
        int bx = 0, by = 0, bw = w, bh = h;
        bool useMask = HasActiveSelection && TryGetSelectionBounds(out bx, out by, out bw, out bh);
        if (!useMask)
        {
            bx = 0;
            by = 0;
            bw = w;
            bh = h;
        }

        byte[] copied = new byte[bw * bh * 4];
        for (int ry = 0; ry < bh; ry++)
        {
            int cy = by + ry;
            if (!useMask)
            {
                layer.PixelsRgba.AsSpan((cy * w + bx) * 4, bw * 4).CopyTo(copied.AsSpan(ry * bw * 4, bw * 4));
                continue;
            }

            for (int rx = 0; rx < bw; rx++)
            {
                int cx = bx + rx;
                if (SelectionMask[cy * w + cx] == 0)
                    continue;

                int srcIdx = (cy * w + cx) * 4;
                int dstIdx = (ry * bw + rx) * 4;
                copied[dstIdx] = layer.PixelsRgba[srcIdx];
                copied[dstIdx + 1] = layer.PixelsRgba[srcIdx + 1];
                copied[dstIdx + 2] = layer.PixelsRgba[srcIdx + 2];
                copied[dstIdx + 3] = layer.PixelsRgba[srcIdx + 3];
            }
        }

        SharedClipboard = new MuteArtClipboardData(copied, bw, bh, bx, by);
        return true;
    }

    public bool CutSelectionToClipboard()
    {
        if (!CopySelectionToClipboard())
            return false;

        return DeleteSelectionPixels();
    }

    public bool DeleteSelectionPixels()
    {
        if (IsTransforming)
        {
            // Always resolve the layer that owns the floating transform via TransformLayerId
            // so switching ActiveLayerId while transforming never overwrites a different layer.
            var transformLayer = Document.GetLayerById(TransformLayerId);
            if (transformLayer != null &&
                !transformLayer.IsGroup &&
                !transformLayer.IsLocked &&
                TransformLayerOriginalPixels != null &&
                TransformLayerBasePixels != null &&
                transformLayer.PixelsRgba.Length == TransformLayerOriginalPixels.Length &&
                transformLayer.PixelsRgba.Length == TransformLayerBasePixels.Length)
            {
                EnsureLayerWritable(transformLayer);
                transformLayer.PixelsRgba = TransformLayerOriginalPixels;
                RecordUndoSnapshotStructural();
                transformLayer.PixelsRgba = TransformLayerBasePixels;
                TransformLayerOriginalPixels = null;
                TransformLayerBasePixels = null;
            }

            int editedTransformLayerId = TransformLayerId;
            ResetTransformRuntimeState();
            MarkEdited(editedTransformLayerId >= 0 ? editedTransformLayerId : null);
            return true;
        }

        var layer = Document.GetActiveLayer();
        if (layer == null || layer.IsGroup || layer.IsLocked)
            return false;

        RecordUndoSnapshotForLayer(layer.Id);

        int w = Document.Width;
        int h = Document.Height;
        MuteArtIntRect dirtyRect;
        if (HasActiveSelection && TryGetSelectionBounds(out int bx, out int by, out int bw, out int bh))
        {
            Span<uint> layerU32 = MemoryMarshal.Cast<byte, uint>(layer.PixelsRgba.AsSpan(0, w * h * 4));
            for (int y = by; y < by + bh; y++)
            {
                int rowOff = y * w;
                for (int x = bx; x < bx + bw; x++)
                {
                    if (SelectionMask[rowOff + x] > 0)
                        layerU32[rowOff + x] = 0u;
                }
            }
            dirtyRect = new MuteArtIntRect(bx, by, bw, bh);
        }
        else
        {
            Array.Clear(layer.PixelsRgba, 0, layer.PixelsRgba.Length);
            dirtyRect = new MuteArtIntRect(0, 0, w, h);
        }

        MarkEditedRegion(dirtyRect, layer.Id);
        return true;
    }

    public bool PasteFromClipboard(MuteResampleFilter filter = MuteResampleFilter.Bilinear)
    {
        var clip = SharedClipboard;
        if (clip == null || clip.Width <= 0 || clip.Height <= 0 || clip.PixelsRgba.Length < clip.Width * clip.Height * 4)
            return false;

        var layer = Document.GetActiveLayer();
        if (layer == null || layer.IsGroup || layer.IsLocked)
            return false;

        if (IsTransforming)
        {
            CommitTransform(filter);
        }

        EnsureLayerWritable(layer);
        ClearSelection();

        TransformLayerId = layer.Id;
        TransformLayerOriginalPixels = (byte[])layer.PixelsRgba.Clone();
        TransformLayerBasePixels = (byte[])layer.PixelsRgba.Clone();
        TransformSourcePixels = (byte[])clip.PixelsRgba.Clone();
        TransformSrcX = Math.Clamp(clip.OriginX, 0, Math.Max(0, Document.Width - 1));
        TransformSrcY = Math.Clamp(clip.OriginY, 0, Math.Max(0, Document.Height - 1));
        TransformSrcW = clip.Width;
        TransformSrcH = clip.Height;
        TransformDestPos = new float2(TransformSrcX, TransformSrcY);
        TransformDestSize = new float2(clip.Width, clip.Height);
        TransformFlipH = false;
        TransformFlipV = false;
        TransformFromPaste = true;
        _hasTransformPreviewState = false;
        _cachedResampleW = 0;
        _cachedResampleH = 0;
        _lastTransformDrawnRect = MuteArtIntRect.Empty;
        IsTransforming = true;

        UpdateTransformPreview(filter);
        return true;
    }

    public bool BeginTransform()
    {
        var layer = Document.GetActiveLayer();
        if (layer == null || layer.IsGroup || layer.IsLocked)
            return false;

        if (IsTransforming)
            return true;

        EnsureLayerWritable(layer);

        int w = Document.Width;
        int h = Document.Height;
        int bx = 0, by = 0, bw = w, bh = h;
        bool useMask = HasActiveSelection && TryGetSelectionBounds(out bx, out by, out bw, out bh);
        if (!useMask)
        {
            bx = 0;
            by = 0;
            bw = w;
            bh = h;
        }

        TransformLayerId = layer.Id;
        TransformLayerOriginalPixels = (byte[])layer.PixelsRgba.Clone();
        TransformSrcX = bx;
        TransformSrcY = by;
        TransformSrcW = bw;
        TransformSrcH = bh;
        TransformDestPos = new float2(bx, by);
        TransformDestSize = new float2(bw, bh);
        TransformFlipH = false;
        TransformFlipV = false;
        TransformFromPaste = false;

        TransformSourcePixels = new byte[bw * bh * 4];
        for (int ry = 0; ry < bh; ry++)
        {
            int cy = by + ry;
            if (!useMask)
            {
                Span<byte> srcRow = layer.PixelsRgba.AsSpan((cy * w + bx) * 4, bw * 4);
                srcRow.CopyTo(TransformSourcePixels.AsSpan(ry * bw * 4, bw * 4));
                srcRow.Clear();
                continue;
            }

            for (int rx = 0; rx < bw; rx++)
            {
                int cx = bx + rx;
                if (SelectionMask[cy * w + cx] == 0)
                    continue;

                int srcIdx = (cy * w + cx) * 4;
                int dstIdx = (ry * bw + rx) * 4;
                TransformSourcePixels[dstIdx] = layer.PixelsRgba[srcIdx];
                TransformSourcePixels[dstIdx + 1] = layer.PixelsRgba[srcIdx + 1];
                TransformSourcePixels[dstIdx + 2] = layer.PixelsRgba[srcIdx + 2];
                TransformSourcePixels[dstIdx + 3] = layer.PixelsRgba[srcIdx + 3];

                // Clear lifted pixels from the base copy
                layer.PixelsRgba[srcIdx] = 0;
                layer.PixelsRgba[srcIdx + 1] = 0;
                layer.PixelsRgba[srcIdx + 2] = 0;
                layer.PixelsRgba[srcIdx + 3] = 0;
            }
        }

        // Snapshot the layer with lifted selection pixels erased, then discard the old selection mask
        // so the floating transform gizmo carries the lifted data without marching ants or re-erasing!
        TransformLayerBasePixels = (byte[])layer.PixelsRgba.Clone();
        ClearSelection();

        _hasTransformPreviewState = false;
        _cachedResampleW = 0;
        _cachedResampleH = 0;
        _lastTransformDrawnRect = new MuteArtIntRect(bx, by, bw, bh).Clamp(w, h);
        IsTransforming = true;
        UpdateTransformPreview(MuteResampleFilter.Bilinear);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Div255(int v)
    {
        int t = v + 128;
        return (t + (t >> 8)) >> 8;
    }

    public void UpdateTransformPreview(MuteResampleFilter filter, bool interactiveDrag = false)
    {
        if (!IsTransforming || TransformSourcePixels == null || TransformLayerBasePixels == null)
            return;

        var layer = Document.GetLayerById(TransformLayerId);
        if (layer == null || layer.IsGroup)
            return;

        EnsureLayerWritable(layer);

        int w = Document.Width;
        int h = Document.Height;

        int dstW = Math.Max(1, (int)MathF.Round(TransformDestSize.X));
        int dstH = Math.Max(1, (int)MathF.Round(TransformDestSize.Y));
        int dstX = (int)MathF.Round(TransformDestPos.X);
        int dstY = (int)MathF.Round(TransformDestPos.Y);

        // During interactive mouse dragging of large scaled regions (> 512x512), preview with Bilinear
        // at >200 FPS, then commit/release with exact Lanczos3.
        MuteResampleFilter effectiveFilter =
            (interactiveDrag && filter == MuteResampleFilter.Lanczos3 &&
             (dstW != TransformSrcW || dstH != TransformSrcH) &&
             (long)dstW * dstH > 262144L)
                ? MuteResampleFilter.Bilinear
                : filter;

        if (_hasTransformPreviewState &&
            _lastPreviewDstX == dstX &&
            _lastPreviewDstY == dstY &&
            _cachedResampleW == dstW &&
            _cachedResampleH == dstH &&
            _cachedResampleFlipH == TransformFlipH &&
            _cachedResampleFlipV == TransformFlipV &&
            _cachedResampleFilter == effectiveFilter)
        {
            return;
        }

        // Restore ONLY the previously drawn transform rect from TransformLayerBasePixels (or full on first preview)
        if (!_hasTransformPreviewState)
        {
            Array.Copy(TransformLayerBasePixels, layer.PixelsRgba, layer.PixelsRgba.Length);
        }
        else if (!_lastTransformDrawnRect.IsEmpty)
        {
            var prev = _lastTransformDrawnRect.Clamp(w, h);
            int rowBytes = prev.Width * 4;
            for (int r = 0; r < prev.Height; r++)
            {
                int off = ((prev.Y + r) * w + prev.X) * 4;
                TransformLayerBasePixels.AsSpan(off, rowBytes).CopyTo(layer.PixelsRgba.AsSpan(off, rowBytes));
            }
        }

        // Reuse cached resampled buffer if scale/flip/filter did not change (e.g. pure Move!)
        bool needResample = !_hasTransformPreviewState ||
                            _transformResampledCache == null ||
                            _cachedResampleW != dstW ||
                            _cachedResampleH != dstH ||
                            _cachedResampleFlipH != TransformFlipH ||
                            _cachedResampleFlipV != TransformFlipV ||
                            _cachedResampleFilter != effectiveFilter;

        if (needResample)
        {
            int requiredBytes = dstW * dstH * 4;
            if (_transformResampledCache == null || _transformResampledCache.Length < requiredBytes)
            {
                _transformResampledCache = new byte[requiredBytes];
            }

            MuteArtRasterizer.ResampleRgbaInto(
                TransformSourcePixels,
                TransformSrcW,
                TransformSrcH,
                _transformResampledCache,
                dstW,
                dstH,
                effectiveFilter,
                TransformFlipH,
                TransformFlipV);

            _cachedResampleW = dstW;
            _cachedResampleH = dstH;
            _cachedResampleFlipH = TransformFlipH;
            _cachedResampleFlipV = TransformFlipV;
            _cachedResampleFilter = effectiveFilter;
        }

        var newClamped = new MuteArtIntRect(dstX, dstY, dstW, dstH).Clamp(w, h);
        byte[] resampled = _transformResampledCache!;

        if (!newClamped.IsEmpty)
        {
            int startRx = newClamped.X - dstX;
            int startRy = newClamped.Y - dstY;

            for (int r = 0; r < newClamped.Height; r++)
            {
                int cy = newClamped.Y + r;
                int ry = startRy + r;
                int dstRowBase = (cy * w + newClamped.X) * 4;
                int srcRowBase = (ry * dstW + startRx) * 4;

                for (int c = 0; c < newClamped.Width; c++)
                {
                    int sIdx = srcRowBase + c * 4;
                    int sa = resampled[sIdx + 3];
                    if (sa == 0)
                        continue;

                    int dIdx = dstRowBase + c * 4;
                    int da = layer.PixelsRgba[dIdx + 3];
                    if (sa == 255 || da == 0)
                    {
                        layer.PixelsRgba[dIdx] = resampled[sIdx];
                        layer.PixelsRgba[dIdx + 1] = resampled[sIdx + 1];
                        layer.PixelsRgba[dIdx + 2] = resampled[sIdx + 2];
                        layer.PixelsRgba[dIdx + 3] = (byte)sa;
                        continue;
                    }

                    int invSa = 255 - sa;
                    if (da == 255)
                    {
                        layer.PixelsRgba[dIdx] = (byte)Div255(resampled[sIdx] * sa + layer.PixelsRgba[dIdx] * invSa);
                        layer.PixelsRgba[dIdx + 1] = (byte)Div255(resampled[sIdx + 1] * sa + layer.PixelsRgba[dIdx + 1] * invSa);
                        layer.PixelsRgba[dIdx + 2] = (byte)Div255(resampled[sIdx + 2] * sa + layer.PixelsRgba[dIdx + 2] * invSa);
                        layer.PixelsRgba[dIdx + 3] = 255;
                        continue;
                    }

                    int outA255 = sa * 255 + da * invSa;
                    int outA = Div255(outA255);
                    if (outA > 0)
                    {
                        int srcW = sa * 255;
                        int dstWeight = da * invSa;
                        int half = outA255 >> 1;
                        layer.PixelsRgba[dIdx] = (byte)((resampled[sIdx] * srcW + layer.PixelsRgba[dIdx] * dstWeight + half) / outA255);
                        layer.PixelsRgba[dIdx + 1] = (byte)((resampled[sIdx + 1] * srcW + layer.PixelsRgba[dIdx + 1] * dstWeight + half) / outA255);
                        layer.PixelsRgba[dIdx + 2] = (byte)((resampled[sIdx + 2] * srcW + layer.PixelsRgba[dIdx + 2] * dstWeight + half) / outA255);
                        layer.PixelsRgba[dIdx + 3] = (byte)Math.Min(255, outA);
                    }
                }
            }
        }

        var dirtyUnion = _hasTransformPreviewState
            ? _lastTransformDrawnRect.Union(newClamped)
            : new MuteArtIntRect(0, 0, w, h);

        _lastPreviewDstX = dstX;
        _lastPreviewDstY = dstY;
        _lastTransformDrawnRect = newClamped;
        _hasTransformPreviewState = true;

        PendingCompositeRect = PendingCompositeRect.Union(dirtyUnion.IsEmpty ? new MuteArtIntRect(0, 0, w, h) : dirtyUnion);
        CompositeDirty = true;
        GpuTextureDirty = true;
        if (!interactiveDrag)
        {
            _dirtyLayerThumbnails.Add(layer.Id);
        }
    }

    public bool CropToSelectionOrTransform(MuteResampleFilter filter = MuteResampleFilter.Lanczos3)
    {
        MuteArtIntRect targetRect;
        if (IsTransforming)
        {
            int tx = (int)MathF.Round(TransformDestPos.X);
            int ty = (int)MathF.Round(TransformDestPos.Y);
            int tw = Math.Max(1, (int)MathF.Round(TransformDestSize.X));
            int th = Math.Max(1, (int)MathF.Round(TransformDestSize.Y));
            targetRect = new MuteArtIntRect(tx, ty, tw, th).Clamp(Document.Width, Document.Height);
            if (targetRect.IsEmpty)
                return false;

            CommitTransform(filter);
        }
        else if (HasActiveSelection && TryGetSelectionBounds(out int bx, out int by, out int bw, out int bh))
        {
            targetRect = new MuteArtIntRect(bx, by, bw, bh).Clamp(Document.Width, Document.Height);
            if (targetRect.IsEmpty)
                return false;
        }
        else
        {
            return false;
        }

        int oldW = Document.Width;
        int oldH = Document.Height;
        if (targetRect.X == 0 && targetRect.Y == 0 && targetRect.Width == oldW && targetRect.Height == oldH)
        {
            ClearSelection();
            return false;
        }

        RecordUndoSnapshotStructural();
        _recycledLayerBuffers.Clear();

        if (!Document.CropCanvas(targetRect))
            return false;

        if (CameraInitialized)
        {
            float2 centerShiftCanvas = new(
                targetRect.X + targetRect.Width * 0.5f - oldW * 0.5f,
                targetRect.Y + targetRect.Height * 0.5f - oldH * 0.5f);
            CameraPan += centerShiftCanvas * CameraZoom;
        }

        EnsureBuffersMatchDocument();
        ClearSelection();
        IsDirty = true;
        var full = new MuteArtIntRect(0, 0, Document.Width, Document.Height);
        PendingCompositeRect = full;
        PendingGpuUploadRect = full;
        CompositeDirty = true;
        GpuTextureDirty = true;
        _allLayerThumbnailsDirty = true;
        return true;
    }

    public bool CommitTransform(MuteResampleFilter filter)
    {
        if (!IsTransforming || TransformLayerOriginalPixels == null)
            return false;

        if (!HasTransformModification)
        {
            CancelTransform(revertPixels: true);
            return false;
        }

        UpdateTransformPreview(filter, interactiveDrag: false);

        var layer = Document.GetLayerById(TransformLayerId);
        if (layer != null && layer.PixelsRgba.Length == TransformLayerOriginalPixels.Length)
        {
            EnsureLayerWritable(layer);
            byte[] transformedPixels = layer.PixelsRgba;
            layer.PixelsRgba = TransformLayerOriginalPixels;
            RecordUndoSnapshotStructural();
            layer.PixelsRgba = transformedPixels;
            TransformLayerOriginalPixels = null;
        }

        int committedLayerId = layer?.Id ?? -1;
        var dirtyRect = _lastTransformDrawnRect.Union(new MuteArtIntRect(TransformSrcX, TransformSrcY, TransformSrcW, TransformSrcH));
        ResetTransformRuntimeState();
        MarkEditedRegion(dirtyRect.IsEmpty ? new MuteArtIntRect(0, 0, Document.Width, Document.Height) : dirtyRect, committedLayerId >= 0 ? committedLayerId : null);
        return true;
    }

    public void CancelTransform(bool revertPixels = true)
    {
        if (!IsTransforming)
            return;

        if (revertPixels && TransformLayerOriginalPixels != null)
        {
            var layer = Document.GetLayerById(TransformLayerId);
            if (layer != null && layer.PixelsRgba.Length == TransformLayerOriginalPixels.Length)
            {
                EnsureLayerWritable(layer);
                Array.Copy(TransformLayerOriginalPixels, layer.PixelsRgba, layer.PixelsRgba.Length);
                _dirtyLayerThumbnails.Add(layer.Id);
            }
        }

        ResetTransformRuntimeState();
        var full = new MuteArtIntRect(0, 0, Document.Width, Document.Height);
        PendingCompositeRect = full;
        PendingGpuUploadRect = full;
        CompositeDirty = true;
        GpuTextureDirty = true;
    }

    private void ResetTransformRuntimeState()
    {
        IsTransforming = false;
        TransformLayerId = -1;
        TransformFromPaste = false;
        TransformSourcePixels = null;
        TransformLayerOriginalPixels = null;
        TransformLayerBasePixels = null;
        _transformResampledCache = null;
        _hasTransformPreviewState = false;
        _cachedResampleW = 0;
        _cachedResampleH = 0;
        _lastTransformDrawnRect = MuteArtIntRect.Empty;
    }
}
