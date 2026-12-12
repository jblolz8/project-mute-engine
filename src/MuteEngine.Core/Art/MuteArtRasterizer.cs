using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.Numerics;

namespace MuteEngine.Core.Art;

public enum MuteBrushKind
{
    Pixel,
    PixelPressure,
    SoftRound,
    HardRound,
    Airbrush
}

public enum MuteBrushSmoothingMode
{
    None,
    Basic,
    Stabilizer
}

public enum MuteResampleFilter
{
    NearestNeighbor,
    Bilinear,
    Lanczos3
}

public enum MuteShapeDrawMode
{
    StrokeOnly,
    FillOnly,
    StrokeAndFill
}

public enum MuteSelectionCombineMode
{
    Replace,
    Add,
    Subtract,
    Intersect
}

/// <summary>
/// Reusable per-stroke execution state for <see cref="MuteArtRasterizer"/> supporting
/// zero-allocation Wash (Glaze) opacity ceilings, per-stroke HSV color jitter, random paper
/// grain offsets, and stroke-tangent tip rotation.
/// </summary>
public sealed class MuteBrushStrokeContext
{
    private byte[]? _ownedFallbackBaseRgba;
    private MuteBrushPreset? _previewScratchPreset;

    public uint StrokeSeed { get; private set; } = 1u;
    public uint DabIndex { get; set; }
    public byte StrokeR { get; private set; }
    public byte StrokeG { get; private set; }
    public byte StrokeB { get; private set; }
    public bool HasStrokeColor { get; private set; }
    public float GrainOffsetX { get; private set; }
    public float GrainOffsetY { get; private set; }
    public float CurrentStrokeAngleRadians { get; set; }
    public bool HasStrokeAngle { get; set; }

    public byte[]? WashAlphaAccumulator { get; private set; }
    public byte[]? BaseLayerRgba { get; private set; }
    public int CanvasWidth { get; private set; }
    public int CanvasHeight { get; private set; }
    public MuteArtIntRect TouchedWashBounds { get; set; } = MuteArtIntRect.Empty;

    /// <summary>
    /// Initializes per-stroke state. When <paramref name="preset"/> uses <see cref="MuteBrushAccumulationMode.Wash"/>,
    /// reuses a 1-byte-per-pixel coverage buffer and references <paramref name="preStrokeLayerRgba"/> zero-copy.
    /// </summary>
    public void BeginStroke(
        MuteBrushPreset preset,
        int width,
        int height,
        byte r,
        byte g,
        byte b,
        byte[]? preStrokeLayerRgba = null,
        ReadOnlySpan<byte> fallbackCurrentLayerRgba = default,
        uint? explicitSeed = null)
    {
        uint seed = explicitSeed ?? MuteArtColor.MixHash(StrokeSeed + 0x9E3779B9u);
        if (seed == 0)
            seed = 1u;
        StrokeSeed = seed;
        DabIndex = 0;
        HasStrokeAngle = false;
        CurrentStrokeAngleRadians = 0.0f;

        MuteArtColor.ApplyStrokeHsvJitter(
            r,
            g,
            b,
            preset.HueJitter,
            preset.SaturationJitter,
            seed,
            out byte jr,
            out byte jg,
            out byte jb);
        StrokeR = jr;
        StrokeG = jg;
        StrokeB = jb;
        HasStrokeColor = true;

        if (preset.GrainRandomOffset && preset.GrainKind != MuteBrushGrainKind.None)
        {
            GrainOffsetX = MuteArtColor.HashToUnitFloat(seed ^ 0xA1B2C3D4u) * MuteBrushMasks.GrainSize;
            GrainOffsetY = MuteArtColor.HashToUnitFloat(seed ^ 0xD4C3B2A1u) * MuteBrushMasks.GrainSize;
        }
        else
        {
            GrainOffsetX = 0.0f;
            GrainOffsetY = 0.0f;
        }

        if (preset.AccumulationMode == MuteBrushAccumulationMode.Wash && width > 0 && height > 0)
        {
            int pixelCount = width * height;
            if (WashAlphaAccumulator == null || WashAlphaAccumulator.Length < pixelCount)
            {
                WashAlphaAccumulator = new byte[pixelCount];
                TouchedWashBounds = MuteArtIntRect.Empty;
            }
            else if (CanvasWidth == width && CanvasHeight == height && !TouchedWashBounds.IsEmpty)
            {
                ClearWashRegion(TouchedWashBounds, width, height);
                TouchedWashBounds = MuteArtIntRect.Empty;
            }
            else
            {
                WashAlphaAccumulator.AsSpan(0, pixelCount).Clear();
                TouchedWashBounds = MuteArtIntRect.Empty;
            }

            CanvasWidth = width;
            CanvasHeight = height;

            int byteLen = pixelCount * 4;
            if (preStrokeLayerRgba != null && preStrokeLayerRgba.Length >= byteLen)
            {
                BaseLayerRgba = preStrokeLayerRgba;
            }
            else if (fallbackCurrentLayerRgba.Length >= byteLen)
            {
                if (_ownedFallbackBaseRgba == null || _ownedFallbackBaseRgba.Length < byteLen)
                    _ownedFallbackBaseRgba = new byte[byteLen];
                fallbackCurrentLayerRgba.Slice(0, byteLen).CopyTo(_ownedFallbackBaseRgba);
                BaseLayerRgba = _ownedFallbackBaseRgba;
            }
            else
            {
                if (_ownedFallbackBaseRgba == null || _ownedFallbackBaseRgba.Length < byteLen)
                    _ownedFallbackBaseRgba = new byte[byteLen];
                else
                    _ownedFallbackBaseRgba.AsSpan(0, byteLen).Clear();
                BaseLayerRgba = _ownedFallbackBaseRgba;
            }
        }
        else
        {
            BaseLayerRgba = null;
        }
    }

    /// <summary>
    /// Releases any reference to the external pre-stroke layer buffer at pen-up so Large Object Heap
    /// canvas buffers are never retained across tab lifetimes or undo evictions, while keeping the
    /// internal 1-byte-per-pixel wash accumulator warm for subsequent strokes.
    /// </summary>
    public void EndStroke()
    {
        BaseLayerRgba = null;
        HasStrokeAngle = false;
        CurrentStrokeAngleRadians = 0.0f;
        HasStrokeColor = false;
        StrokeR = 0;
        StrokeG = 0;
        StrokeB = 0;
        DabIndex = 0;
    }

    /// <summary>
    /// Releases all pooled stroke scratch buffers when closing tabs or tearing down panels.
    /// </summary>
    public void ResetBuffers()
    {
        EndStroke();
        WashAlphaAccumulator = null;
        _ownedFallbackBaseRgba = null;
        TouchedWashBounds = MuteArtIntRect.Empty;
        CanvasWidth = 0;
        CanvasHeight = 0;
    }

    internal MuteBrushPreset AcquirePreviewPreset(MuteBrushPreset source, float previewSize)
    {
        _previewScratchPreset ??= new MuteBrushPreset
        {
            Name = source.Name,
            Kind = source.Kind
        };
        _previewScratchPreset.CopyFrom(source);
        _previewScratchPreset.DefaultSize = previewSize;
        _previewScratchPreset.Size = previewSize;
        _previewScratchPreset.Opacity = Math.Clamp(source.Opacity, 0.01f, 1.0f);
        _previewScratchPreset.SpacingRatio = Math.Clamp(source.SpacingRatio, 0.03f, 1.0f);
        return _previewScratchPreset;
    }

    private void ClearWashRegion(MuteArtIntRect rect, int width, int height)
    {
        if (WashAlphaAccumulator == null)
            return;

        int minX = Math.Clamp(rect.X, 0, width - 1);
        int minY = Math.Clamp(rect.Y, 0, height - 1);
        int maxX = Math.Clamp(rect.Right - 1, 0, width - 1);
        int maxY = Math.Clamp(rect.Bottom - 1, 0, height - 1);
        if (minX > maxX || minY > maxY)
            return;

        int spanW = maxX - minX + 1;
        for (int y = minY; y <= maxY; y++)
        {
            WashAlphaAccumulator.AsSpan(y * width + minX, spanW).Clear();
        }
    }
}

public sealed class MuteBrushStabilizerSettings
{
    public MuteBrushSmoothingMode Mode { get; set; } = MuteBrushSmoothingMode.Basic;
    public float DistanceMinSpeed { get; set; } = 12.0f;
    public float DistanceMaxSpeed { get; set; } = 45.0f;
    public float StrokeEnding { get; set; } = 0.50f;
    public bool SmoothPressure { get; set; } = true;
    public bool ScalableDistance { get; set; } = true;
}

public sealed class MuteStrokeStabilizerState
{
    public float2 CurrentPos;
    public float CurrentPressure = 1.0f;
    public float2 LastRawPos;
    public double LastTimestamp;
    public bool IsInitialized;

    public void Reset(float2 startPos, float startPressure, double timestamp)
    {
        CurrentPos = startPos;
        CurrentPressure = Math.Clamp(startPressure, 0.01f, 1.0f);
        LastRawPos = startPos;
        LastTimestamp = timestamp;
        IsInitialized = true;
    }

    public (float2 Pos, float Pressure) Step(
        float2 targetPos,
        float targetPressure,
        double timestamp,
        float canvasZoom,
        MuteBrushStabilizerSettings settings)
    {
        targetPressure = Math.Clamp(targetPressure, 0.01f, 1.0f);
        if (!IsInitialized)
        {
            Reset(targetPos, targetPressure, timestamp);
            return (CurrentPos, CurrentPressure);
        }

        if (settings.Mode == MuteBrushSmoothingMode.None)
        {
            CurrentPos = targetPos;
            CurrentPressure = targetPressure;
            LastRawPos = targetPos;
            LastTimestamp = timestamp;
            return (CurrentPos, CurrentPressure);
        }

        double dt = Math.Clamp(timestamp - LastTimestamp, 0.0004, 0.100);

        if (settings.Mode == MuteBrushSmoothingMode.Basic)
        {
            // Time-normalized low-latency micro-jitter filter (~4.5ms time constant):
            // smooths high-frequency mouse/digitizer jitter without visible rubber-banding.
            float basicPosAlpha = Math.Clamp(1.0f - MathF.Exp(-(float)(dt / 0.0045)), 0.30f, 0.92f);
            float basicPressureAlpha = Math.Max(basicPosAlpha, 0.80f);
            CurrentPos = float2.Lerp(CurrentPos, targetPos, basicPosAlpha);
            CurrentPressure = settings.SmoothPressure
                ? CurrentPressure + (targetPressure - CurrentPressure) * basicPressureAlpha
                : targetPressure;
            LastRawPos = targetPos;
            LastTimestamp = timestamp;
            return (CurrentPos, CurrentPressure);
        }

        // Stabilizer mode: dynamic smoothing distance between DistanceMinSpeed and DistanceMaxSpeed
        float rawDelta = float2.Distance(targetPos, LastRawPos);
        float speedPxPerSec = (float)(rawDelta / Math.Max(0.001, dt));
        float speedFactor = Math.Clamp(speedPxPerSec / 1200.0f, 0.0f, 1.0f);

        float minD = Math.Max(1.0f, settings.DistanceMinSpeed);
        float maxD = Math.Max(minD, settings.DistanceMaxSpeed);
        float effectiveDist = minD + (maxD - minD) * speedFactor;

        if (settings.ScalableDistance && canvasZoom > 0.01f)
        {
            effectiveDist /= Math.Clamp(canvasZoom, 0.25f, 8.0f);
        }

        float baseAlpha60Hz = Math.Clamp(6.0f / (6.0f + effectiveDist), 0.04f, 0.85f);
        float posAlpha = Math.Clamp(1.0f - MathF.Pow(1.0f - baseAlpha60Hz, (float)(dt * 60.0)), 0.01f, 0.92f);
        // Keep pressure responsive even when position stabilizer distance is high (especially when stationary)
        float pressureAlpha = Math.Max(posAlpha, Math.Clamp(1.0f - MathF.Pow(1.0f - 0.65f, (float)(dt * 60.0)), 0.25f, 0.92f));
        CurrentPos = float2.Lerp(CurrentPos, targetPos, posAlpha);
        CurrentPressure = settings.SmoothPressure
            ? CurrentPressure + (targetPressure - CurrentPressure) * pressureAlpha
            : targetPressure;

        LastRawPos = targetPos;
        LastTimestamp = timestamp;
        return (CurrentPos, CurrentPressure);
    }
}

/// <summary>
/// Pure 2D raster, selection, flood-fill, shape, and resampling engine for Mute Art Studio.
/// </summary>
public static class MuteArtRasterizer
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Div255(int v)
    {
        int t = v + 128;
        return (t + (t >> 8)) >> 8;
    }

    public static void StampBrushDab(
        Span<byte> layerRgba,
        int width,
        int height,
        float centerX,
        float centerY,
        MuteBrushPreset preset,
        float pressure,
        byte r,
        byte g,
        byte b,
        bool isEraser,
        ReadOnlySpan<byte> selectionMask = default,
        MuteBrushStrokeContext? strokeContext = null)
    {
        StampBrushDabWithBounds(layerRgba, width, height, centerX, centerY, preset, pressure, r, g, b, isEraser, selectionMask, strokeContext);
    }

    public static MuteArtIntRect StampBrushDabWithBounds(
        Span<byte> layerRgba,
        int width,
        int height,
        float centerX,
        float centerY,
        MuteBrushPreset preset,
        float pressure,
        byte r,
        byte g,
        byte b,
        bool isEraser,
        ReadOnlySpan<byte> selectionMask = default,
        MuteBrushStrokeContext? strokeContext = null)
    {
        if (width <= 0 || height <= 0 || layerRgba.Length < width * height * 4)
            return MuteArtIntRect.Empty;

        byte dabR = r;
        byte dabG = g;
        byte dabB = b;
        if (strokeContext is { HasStrokeColor: true })
        {
            dabR = strokeContext.StrokeR;
            dabG = strokeContext.StrokeG;
            dabB = strokeContext.StrokeB;
        }

        pressure = Math.Clamp(pressure, 0.02f, 1.0f);
        float diameter = preset.UsesPressureSize
            ? Math.Max(1.0f, preset.Size * pressure)
            : Math.Max(1.0f, preset.Size);

        float baseOpacity = Math.Clamp(preset.Opacity, 0.01f, 1.0f);
        float effectiveOpacity = preset.UsesPressureOpacity
            ? baseOpacity * pressure
            : baseOpacity;

        if (preset.Kind == MuteBrushKind.Airbrush)
        {
            // Airbrush accumulates softly per dab
            effectiveOpacity *= 0.35f;
        }

        float flow = Math.Clamp(preset.Flow, 0.01f, 1.0f);
        bool isWash = preset.AccumulationMode == MuteBrushAccumulationMode.Wash &&
                      strokeContext?.WashAlphaAccumulator != null &&
                      strokeContext.BaseLayerRgba != null &&
                      strokeContext.CanvasWidth == width &&
                      strokeContext.CanvasHeight == height;

        bool usesAdvancedDab = isWash ||
                               preset.TipMask != MuteBrushTipMaskKind.None ||
                               MathF.Abs(preset.TipAspect - 1.0f) > 0.001f ||
                               preset.TipSharpness > 0.001f ||
                               preset.Scatter > 0.001f ||
                               (preset.GrainKind != MuteBrushGrainKind.None && preset.GrainStrength > 0.001f);

        bool hasSelection = selectionMask.Length >= width * height;
        bool isPixelBrush = preset.Kind is MuteBrushKind.Pixel or MuteBrushKind.PixelPressure;

        if (usesAdvancedDab)
        {
            return StampAdvancedBrushDabWithBounds(
                layerRgba,
                width,
                height,
                centerX,
                centerY,
                diameter,
                effectiveOpacity,
                flow,
                pressure,
                preset,
                dabR,
                dabG,
                dabB,
                isEraser,
                isWash,
                hasSelection,
                selectionMask,
                strokeContext);
        }

        effectiveOpacity *= flow;
        int effAlpha255 = Math.Clamp((int)MathF.Round(effectiveOpacity * 255.0f), 0, 255);
        if (effAlpha255 <= 0)
            return MuteArtIntRect.Empty;

        if (isPixelBrush && diameter <= 1.25f)
        {
            int px = (int)MathF.Floor(centerX);
            int py = (int)MathF.Floor(centerY);
            if ((uint)px >= (uint)width || (uint)py >= (uint)height)
                return MuteArtIntRect.Empty;
            if (hasSelection && selectionMask[py * width + px] == 0)
                return MuteArtIntRect.Empty;

            int selAlpha = hasSelection ? Div255(effAlpha255 * selectionMask[py * width + px]) : effAlpha255;
            if (selAlpha <= 0)
                return MuteArtIntRect.Empty;

            ApplyDabToPixel255(layerRgba, (py * width + px) * 4, dabR, dabG, dabB, selAlpha, isEraser);
            return new MuteArtIntRect(px, py, 1, 1);
        }

        float radius = diameter * 0.5f;
        float outerRadius = isPixelBrush
            ? radius
            : (preset.Kind == MuteBrushKind.HardRound ? (radius + 0.5f) : Math.Max(0.5f, radius));

        int minX = Math.Max(0, (int)MathF.Floor(centerX - outerRadius - 0.5f));
        int maxX = Math.Min(width - 1, (int)MathF.Ceiling(centerX + outerRadius + 0.5f));
        int minY = Math.Max(0, (int)MathF.Floor(centerY - outerRadius - 0.5f));
        int maxY = Math.Min(height - 1, (int)MathF.Ceiling(centerY + outerRadius + 0.5f));
        if (minX > maxX || minY > maxY)
            return MuteArtIntRect.Empty;

        float outerRadiusSq = outerRadius * outerRadius;
        float radiusSq = radius * radius;
        float invSoftRadius = 1.0f / Math.Max(0.5f, radius);
        float hardInnerRadius = Math.Max(0.0f, radius - 0.5f);
        float hardInnerRadiusSq = hardInnerRadius * hardInnerRadius;

        uint solidPacked = isEraser ? 0u : (uint)(dabR | (dabG << 8) | (dabB << 16) | 0xFF000000u);
        bool canFastSolidFill = !hasSelection && effAlpha255 >= 255;
        Span<uint> layerU32 = MemoryMarshal.Cast<byte, uint>(layerRgba.Slice(0, width * height * 4));

        int touchedMinX = int.MaxValue, touchedMaxX = int.MinValue;
        int touchedMinY = int.MaxValue, touchedMaxY = int.MinValue;

        for (int y = minY; y <= maxY; y++)
        {
            float dy = (y + 0.5f) - centerY;
            float dy2 = dy * dy;
            if (dy2 > outerRadiusSq)
                continue;

            float maxDx = MathF.Sqrt(Math.Max(0.0f, outerRadiusSq - dy2));
            int rowMinX = Math.Max(minX, (int)MathF.Ceiling(centerX - 0.5f - maxDx - 1e-4f));
            int rowMaxX = Math.Min(maxX, (int)MathF.Floor(centerX - 0.5f + maxDx + 1e-4f));
            if (rowMinX > rowMaxX)
                continue;

            int rowOffset = y * width;

            if (isPixelBrush)
            {
                // Tighten exact circle endpoints against radiusSq
                while (rowMinX <= rowMaxX)
                {
                    float dx = (rowMinX + 0.5f) - centerX;
                    if (dx * dx + dy2 <= radiusSq) break;
                    rowMinX++;
                }
                while (rowMaxX >= rowMinX)
                {
                    float dx = (rowMaxX + 0.5f) - centerX;
                    if (dx * dx + dy2 <= radiusSq) break;
                    rowMaxX--;
                }
                if (rowMinX > rowMaxX)
                    continue;

                if (canFastSolidFill)
                {
                    layerU32.Slice(rowOffset + rowMinX, rowMaxX - rowMinX + 1).Fill(solidPacked);
                }
                else if (!hasSelection)
                {
                    for (int x = rowMinX; x <= rowMaxX; x++)
                    {
                        ApplyDabToPixel255(layerRgba, (rowOffset + x) * 4, dabR, dabG, dabB, effAlpha255, isEraser);
                    }
                }
                else
                {
                    for (int x = rowMinX; x <= rowMaxX; x++)
                    {
                        byte sel = selectionMask[rowOffset + x];
                        if (sel == 0) continue;
                        int a255 = sel == 255 ? effAlpha255 : Div255(effAlpha255 * sel);
                        if (a255 > 0)
                            ApplyDabToPixel255(layerRgba, (rowOffset + x) * 4, dabR, dabG, dabB, a255, isEraser);
                    }
                }

                if (rowMinX < touchedMinX) touchedMinX = rowMinX;
                if (rowMaxX > touchedMaxX) touchedMaxX = rowMaxX;
                if (y < touchedMinY) touchedMinY = y;
                if (y > touchedMaxY) touchedMaxY = y;
                continue;
            }

            if (preset.Kind == MuteBrushKind.HardRound)
            {
                int innerMinX = rowMaxX + 1;
                int innerMaxX = rowMinX - 1;
                if (hardInnerRadius > 0.0f && dy2 < hardInnerRadiusSq)
                {
                    float innerDx = MathF.Sqrt(hardInnerRadiusSq - dy2);
                    innerMinX = Math.Max(rowMinX, (int)MathF.Ceiling(centerX - 0.5f - innerDx + 1e-4f));
                    innerMaxX = Math.Min(rowMaxX, (int)MathF.Floor(centerX - 0.5f + innerDx - 1e-4f));
                }

                // Left anti-aliased edge
                int leftEnd = Math.Min(rowMaxX, innerMinX - 1);
                for (int x = rowMinX; x <= leftEnd; x++)
                {
                    byte sel = hasSelection ? selectionMask[rowOffset + x] : (byte)255;
                    if (sel == 0) continue;
                    float dx = (x + 0.5f) - centerX;
                    float coverage = Math.Clamp(outerRadius - MathF.Sqrt(dx * dx + dy2), 0.0f, 1.0f);
                    int a255 = (int)MathF.Round(effectiveOpacity * coverage * (sel == 255 ? 255.0f : (sel * (255.0f / 255.0f))));
                    if (a255 > 0)
                        ApplyDabToPixel255(layerRgba, (rowOffset + x) * 4, dabR, dabG, dabB, Math.Min(255, a255), isEraser);
                }

                // Solid interior core (zero Sqrt)
                if (innerMinX <= innerMaxX)
                {
                    if (canFastSolidFill)
                    {
                        layerU32.Slice(rowOffset + innerMinX, innerMaxX - innerMinX + 1).Fill(solidPacked);
                    }
                    else if (!hasSelection)
                    {
                        for (int x = innerMinX; x <= innerMaxX; x++)
                        {
                            ApplyDabToPixel255(layerRgba, (rowOffset + x) * 4, dabR, dabG, dabB, effAlpha255, isEraser);
                        }
                    }
                    else
                    {
                        for (int x = innerMinX; x <= innerMaxX; x++)
                        {
                            byte sel = selectionMask[rowOffset + x];
                            if (sel == 0) continue;
                            int a255 = sel == 255 ? effAlpha255 : Div255(effAlpha255 * sel);
                            if (a255 > 0)
                                ApplyDabToPixel255(layerRgba, (rowOffset + x) * 4, dabR, dabG, dabB, a255, isEraser);
                        }
                    }
                }

                // Right anti-aliased edge
                int rightStart = Math.Max(rowMinX, Math.Max(leftEnd + 1, innerMaxX + 1));
                for (int x = rightStart; x <= rowMaxX; x++)
                {
                    byte sel = hasSelection ? selectionMask[rowOffset + x] : (byte)255;
                    if (sel == 0) continue;
                    float dx = (x + 0.5f) - centerX;
                    float coverage = Math.Clamp(outerRadius - MathF.Sqrt(dx * dx + dy2), 0.0f, 1.0f);
                    int a255 = (int)MathF.Round(effectiveOpacity * coverage * sel);
                    if (a255 > 0)
                        ApplyDabToPixel255(layerRgba, (rowOffset + x) * 4, dabR, dabG, dabB, Math.Min(255, a255), isEraser);
                }

                if (rowMinX < touchedMinX) touchedMinX = rowMinX;
                if (rowMaxX > touchedMaxX) touchedMaxX = rowMaxX;
                if (y < touchedMinY) touchedMinY = y;
                if (y > touchedMaxY) touchedMaxY = y;
                continue;
            }

            bool isSoftRound = preset.Kind == MuteBrushKind.SoftRound;
            for (int x = rowMinX; x <= rowMaxX; x++)
            {
                byte sel = hasSelection ? selectionMask[rowOffset + x] : (byte)255;
                if (sel == 0)
                    continue;

                float dx = (x + 0.5f) - centerX;
                float distSq = dx * dx + dy2;
                if (distSq >= outerRadiusSq)
                    continue;

                float norm = MathF.Sqrt(distSq) * invSoftRadius;
                if (norm >= 1.0f)
                    continue;

                float t = 1.0f - norm;
                float coverage = isSoftRound
                    ? (t * t * (3.0f - 2.0f * t))
                    : (t * t * t);

                int a255 = (int)MathF.Round(effectiveOpacity * coverage * sel);
                if (a255 <= 0)
                    continue;

                ApplyDabToPixel255(layerRgba, (rowOffset + x) * 4, dabR, dabG, dabB, Math.Min(255, a255), isEraser);
            }

            if (rowMinX < touchedMinX) touchedMinX = rowMinX;
            if (rowMaxX > touchedMaxX) touchedMaxX = rowMaxX;
            if (y < touchedMinY) touchedMinY = y;
            if (y > touchedMaxY) touchedMaxY = y;
        }

        return touchedMinX <= touchedMaxX
            ? MuteArtIntRect.FromMinMax(touchedMinX, touchedMinY, touchedMaxX, touchedMaxY)
            : MuteArtIntRect.Empty;
    }

    private static MuteArtIntRect StampAdvancedBrushDabWithBounds(
        Span<byte> layerRgba,
        int width,
        int height,
        float centerX,
        float centerY,
        float diameter,
        float effectiveOpacity,
        float flow,
        float pressure,
        MuteBrushPreset preset,
        byte dabR,
        byte dabG,
        byte dabB,
        bool isEraser,
        bool isWash,
        bool hasSelection,
        ReadOnlySpan<byte> selectionMask,
        MuteBrushStrokeContext? strokeContext)
    {
        if (effectiveOpacity * 255.0f < 0.5f)
            return MuteArtIntRect.Empty;

        uint dabSeed;
        if (strokeContext != null)
        {
            uint dabIdx = ++strokeContext.DabIndex;
            dabSeed = MuteArtColor.MixHash(strokeContext.StrokeSeed ^ (dabIdx * 0x85EBCA6Bu));
        }
        else
        {
            uint hx = (uint)BitConverter.SingleToInt32Bits(centerX);
            uint hy = (uint)BitConverter.SingleToInt32Bits(centerY);
            dabSeed = MuteArtColor.MixHash(hx ^ (hy * 0xC2B2AE35u));
        }

        float dabCenterX = centerX;
        float dabCenterY = centerY;
        float scatter = Math.Clamp(preset.Scatter, 0.0f, 2.0f);
        if (scatter > 0.001f)
        {
            float scatterDist = MuteArtColor.HashToUnitFloat(dabSeed ^ 0x13579BDFu) * (diameter * scatter * 0.5f);
            float scatterAngle = MuteArtColor.HashToUnitFloat(dabSeed ^ 0x2468ACE0u) * (MathF.PI * 2.0f);
            dabCenterX += MathF.Cos(scatterAngle) * scatterDist;
            dabCenterY += MathF.Sin(scatterAngle) * scatterDist;
        }

        bool isPixelBrush = preset.Kind is MuteBrushKind.Pixel or MuteBrushKind.PixelPressure;
        float radius = Math.Max(0.5f, diameter * 0.5f);
        float aspect = Math.Clamp(preset.TipAspect, 0.10f, 1.0f);
        float minorRadius = Math.Max(0.40f, radius * aspect);

        float sharpness = Math.Clamp(preset.TipSharpness, 0.0f, 1.0f);
        bool hasTipMask = preset.TipMask != MuteBrushTipMaskKind.None;
        float aaExtra = (!hasTipMask && preset.Kind == MuteBrushKind.HardRound) ? 0.5f * (1.0f - sharpness * 0.80f) : 0.0f;
        float outerRadius = radius + aaExtra;
        float outerRadiusSq = outerRadius * outerRadius;

        int minX = Math.Max(0, (int)MathF.Floor(dabCenterX - outerRadius - 0.5f));
        int maxX = Math.Min(width - 1, (int)MathF.Ceiling(dabCenterX + outerRadius + 0.5f));
        int minY = Math.Max(0, (int)MathF.Floor(dabCenterY - outerRadius - 0.5f));
        int maxY = Math.Min(height - 1, (int)MathF.Ceiling(dabCenterY + outerRadius + 0.5f));
        if (minX > maxX || minY > maxY)
            return MuteArtIntRect.Empty;

        float angleRad = preset.TipAngleDegrees * (MathF.PI / 180.0f);
        if (preset.TipRotation == MuteBrushTipRotationMode.StrokeAngle && strokeContext is { HasStrokeAngle: true })
        {
            angleRad += strokeContext.CurrentStrokeAngleRadians;
        }
        else if (preset.TipRotation == MuteBrushTipRotationMode.Random360)
        {
            angleRad += MuteArtColor.HashToUnitFloat(dabSeed ^ 0x5A5A5A5Au) * (MathF.PI * 2.0f);
        }

        float cosA = MathF.Cos(angleRad);
        float sinA = MathF.Sin(angleRad);
        float invRadius = 1.0f / radius;
        float invMinorRadius = 1.0f / minorRadius;
        float aaNormBand = Math.Max(0.02f, (1.0f / Math.Max(1.0f, minorRadius)) * (1.0f - sharpness * 0.82f));
        float hardMaxNorm = 1.0f + aaNormBand * 0.5f;
        float hardMaxNormSq = hardMaxNorm * hardMaxNorm;
        float hardMinNorm = Math.Max(0.0f, 1.0f - aaNormBand * 0.5f);
        float hardMinNormSq = hardMinNorm * hardMinNorm;
        float invAaNormBand = 1.0f / aaNormBand;

        float grainOffsetX = strokeContext?.GrainOffsetX ?? 0.0f;
        float grainOffsetY = strokeContext?.GrainOffsetY ?? 0.0f;
        var grainSampler = (preset.GrainKind != MuteBrushGrainKind.None && preset.GrainStrength > 0.001f)
            ? MuteBrushMasks.PrepareGrainSampler(
                preset.GrainKind,
                preset.GrainScale,
                grainOffsetX,
                grainOffsetY,
                preset.GrainStrength,
                pressure,
                preset.GrainPressureTooth)
            : default;
        bool hasGrain = grainSampler.IsActive;

        Span<byte> washBuf = isWash ? strokeContext!.WashAlphaAccumulator.AsSpan(0, width * height) : Span<byte>.Empty;
        ReadOnlySpan<byte> baseRgba = isWash ? strokeContext!.BaseLayerRgba.AsSpan(0, width * height * 4) : ReadOnlySpan<byte>.Empty;

        int touchedMinX = int.MaxValue, touchedMaxX = int.MinValue;
        int touchedMinY = int.MaxValue, touchedMaxY = int.MinValue;

        for (int y = minY; y <= maxY; y++)
        {
            float dy = (y + 0.5f) - dabCenterY;
            float dy2 = dy * dy;
            if (dy2 > outerRadiusSq)
                continue;

            float maxDx = MathF.Sqrt(Math.Max(0.0f, outerRadiusSq - dy2));
            int rowMinX = Math.Max(minX, (int)MathF.Ceiling(dabCenterX - 0.5f - maxDx - 1e-4f));
            int rowMaxX = Math.Min(maxX, (int)MathF.Floor(dabCenterX - 0.5f + maxDx + 1e-4f));
            if (rowMinX > rowMaxX)
                continue;

            int grainRow0 = 0, grainRow1 = 0;
            float grainTy = 0.0f;
            if (hasGrain)
            {
                grainSampler.PrepareRow(y + 0.5f, out grainRow0, out grainRow1, out grainTy);
            }

            int rowOffset = y * width;
            bool rowTouched = false;
            int rowFirstX = int.MaxValue;
            int rowLastX = int.MinValue;

            for (int x = rowMinX; x <= rowMaxX; x++)
            {
                int pIdx = rowOffset + x;
                byte sel = hasSelection ? selectionMask[pIdx] : (byte)255;
                if (sel == 0)
                    continue;

                float dx = (x + 0.5f) - dabCenterX;
                float localX = dx * cosA + dy * sinA;
                float localY = -dx * sinA + dy * cosA;
                float u = localX * invRadius;
                float v = localY * invMinorRadius;
                float normSq = u * u + v * v;

                float coverage;
                if (hasTipMask)
                {
                    if (normSq >= 1.0f)
                        continue;

                    coverage = MuteBrushMasks.SampleTipAlpha(preset.TipMask, u, v);
                    if (coverage <= 0.002f)
                        continue;

                    if (preset.Kind == MuteBrushKind.SoftRound)
                    {
                        coverage *= (1.0f - normSq * 0.42f);
                    }
                    else if (preset.Kind == MuteBrushKind.Airbrush)
                    {
                        float tAir = 1.0f - MathF.Sqrt(normSq);
                        coverage *= tAir * tAir;
                    }
                    else if (isPixelBrush)
                    {
                        coverage = coverage >= 0.45f ? 1.0f : 0.0f;
                    }

                    if (sharpness > 0.001f && !isPixelBrush)
                    {
                        coverage = Math.Clamp((coverage - 0.35f * sharpness) / (1.0f - 0.65f * sharpness), 0.0f, 1.0f);
                    }
                }
                else if (isPixelBrush)
                {
                    if (normSq > 1.0f)
                        continue;
                    coverage = 1.0f;
                }
                else if (preset.Kind == MuteBrushKind.HardRound)
                {
                    if (normSq >= hardMaxNormSq)
                        continue;
                    if (normSq <= hardMinNormSq)
                    {
                        coverage = 1.0f;
                    }
                    else
                    {
                        float norm = MathF.Sqrt(normSq);
                        coverage = Math.Clamp((hardMaxNorm - norm) * invAaNormBand, 0.0f, 1.0f);
                    }
                }
                else
                {
                    if (normSq >= 1.0f)
                        continue;
                    float norm = MathF.Sqrt(normSq);
                    float t = 1.0f - norm;
                    coverage = preset.Kind == MuteBrushKind.SoftRound
                        ? (t * t * (3.0f - 2.0f * t))
                        : (t * t * t);

                    if (sharpness > 0.001f)
                    {
                        coverage = Math.Clamp((coverage - 0.35f * sharpness) / (1.0f - 0.65f * sharpness), 0.0f, 1.0f);
                    }
                }

                if (coverage <= 0.001f)
                    continue;

                float grainMult = hasGrain
                    ? grainSampler.SampleRowPixel(x + 0.5f, grainRow0, grainRow1, grainTy)
                    : 1.0f;

                if (grainMult <= 0.001f)
                    continue;

                if (isWash)
                {
                    int ceiling255 = Math.Clamp((int)MathF.Round(effectiveOpacity * grainMult * sel), 0, 255);
                    if (ceiling255 <= 0)
                        continue;

                    int prevWash = washBuf[pIdx];
                    if (ceiling255 <= prevWash)
                        continue;

                    int step255 = Math.Clamp((int)MathF.Round(flow * coverage * 255.0f), 0, 255);
                    if (step255 <= 0)
                        continue;

                    int delta = Div255((ceiling255 - prevWash) * step255);
                    if (delta == 0 && step255 >= 8)
                        delta = 1;
                    if (delta <= 0)
                        continue;

                    int nextWash = Math.Min(ceiling255, prevWash + delta);
                    washBuf[pIdx] = (byte)nextWash;

                    int byteIdx = pIdx * 4;
                    layerRgba[byteIdx] = baseRgba[byteIdx];
                    layerRgba[byteIdx + 1] = baseRgba[byteIdx + 1];
                    layerRgba[byteIdx + 2] = baseRgba[byteIdx + 2];
                    layerRgba[byteIdx + 3] = baseRgba[byteIdx + 3];
                    ApplyDabToPixel255(layerRgba, byteIdx, dabR, dabG, dabB, nextWash, isEraser);
                }
                else
                {
                    int a255 = (int)MathF.Round(effectiveOpacity * flow * coverage * grainMult * sel);
                    if (a255 <= 0)
                        continue;

                    ApplyDabToPixel255(layerRgba, pIdx * 4, dabR, dabG, dabB, Math.Min(255, a255), isEraser);
                }

                rowTouched = true;
                if (x < rowFirstX) rowFirstX = x;
                if (x > rowLastX) rowLastX = x;
            }

            if (rowTouched)
            {
                if (rowFirstX < touchedMinX) touchedMinX = rowFirstX;
                if (rowLastX > touchedMaxX) touchedMaxX = rowLastX;
                if (y < touchedMinY) touchedMinY = y;
                if (y > touchedMaxY) touchedMaxY = y;
            }
        }

        if (touchedMinX > touchedMaxX)
            return MuteArtIntRect.Empty;

        var dirty = MuteArtIntRect.FromMinMax(touchedMinX, touchedMinY, touchedMaxX, touchedMaxY);
        if (isWash && strokeContext != null)
        {
            strokeContext.TouchedWashBounds = strokeContext.TouchedWashBounds.Union(dirty);
        }
        return dirty;
    }

    public static float StrokeSegment(
        Span<byte> layerRgba,
        int width,
        int height,
        float2 p0,
        float pressure0,
        float2 p1,
        float pressure1,
        float carryDistance,
        MuteBrushPreset preset,
        byte r,
        byte g,
        byte b,
        bool isEraser,
        ReadOnlySpan<byte> selectionMask = default,
        MuteBrushStrokeContext? strokeContext = null)
    {
        return StrokeSegmentWithBounds(
            layerRgba,
            width,
            height,
            p0,
            pressure0,
            p1,
            pressure1,
            carryDistance,
            preset,
            r,
            g,
            b,
            isEraser,
            out _,
            selectionMask,
            strokeContext);
    }

    public static float StrokeSegmentWithBounds(
        Span<byte> layerRgba,
        int width,
        int height,
        float2 p0,
        float pressure0,
        float2 p1,
        float pressure1,
        float carryDistance,
        MuteBrushPreset preset,
        byte r,
        byte g,
        byte b,
        bool isEraser,
        out MuteArtIntRect dirtyRect,
        ReadOnlySpan<byte> selectionMask = default,
        MuteBrushStrokeContext? strokeContext = null)
    {
        dirtyRect = MuteArtIntRect.Empty;
        float dist = float2.Distance(p0, p1);
        if (strokeContext != null && dist >= 0.05f)
        {
            strokeContext.CurrentStrokeAngleRadians = MathF.Atan2(p1.Y - p0.Y, p1.X - p0.X);
            strokeContext.HasStrokeAngle = true;
        }

        float spacing = Math.Clamp(preset.SpacingRatio, 0.03f, 1.0f);
        float avgPressure = Math.Clamp((pressure0 + pressure1) * 0.5f, 0.05f, 1.0f);
        float effSize = preset.UsesPressureSize
            ? Math.Max(1.0f, preset.Size * avgPressure)
            : Math.Max(1.0f, preset.Size);

        float stepDist = Math.Max(0.5f, effSize * spacing);
        if (preset.Kind is MuteBrushKind.Pixel or MuteBrushKind.PixelPressure && effSize <= 2.0f)
            stepDist = 0.5f;

        if (dist < 0.001f)
        {
            if (pressure1 - pressure0 >= 0.005f)
            {
                dirtyRect = StampBrushDabWithBounds(layerRgba, width, height, p1.X, p1.Y, preset, pressure1, r, g, b, isEraser, selectionMask, strokeContext);
            }
            return carryDistance;
        }

        float d = stepDist - carryDistance;
        if (d < 0.0f)
            d = 0.0f;

        bool stampedAny = false;
        while (d <= dist)
        {
            float t = d / dist;
            float2 pos = float2.Lerp(p0, p1, t);
            float p = pressure0 + (pressure1 - pressure0) * t;
            dirtyRect = dirtyRect.Union(
                StampBrushDabWithBounds(layerRgba, width, height, pos.X, pos.Y, preset, p, r, g, b, isEraser, selectionMask, strokeContext));

            float curEffSize = preset.UsesPressureSize
                ? Math.Max(1.0f, preset.Size * Math.Clamp(p, 0.05f, 1.0f))
                : Math.Max(1.0f, preset.Size);
            stepDist = Math.Max(0.5f, curEffSize * spacing);
            if (preset.Kind is MuteBrushKind.Pixel or MuteBrushKind.PixelPressure && curEffSize <= 2.0f)
                stepDist = 0.5f;

            d += stepDist;
            stampedAny = true;
        }

        if (!stampedAny && (pressure1 - pressure0 >= 0.005f))
        {
            dirtyRect = dirtyRect.Union(
                StampBrushDabWithBounds(layerRgba, width, height, p1.X, p1.Y, preset, pressure1, r, g, b, isEraser, selectionMask, strokeContext));
            return 0.0f;
        }

        return dist - (d - stepDist);
    }

    public static float StrokeQuadraticCurveWithBounds(
        Span<byte> layerRgba,
        int width,
        int height,
        float2 p0,
        float pressure0,
        float2 control,
        float pressureControl,
        float2 p2,
        float pressure2,
        float carryDistance,
        MuteBrushPreset preset,
        byte r,
        byte g,
        byte b,
        bool isEraser,
        out MuteArtIntRect dirtyRect,
        ReadOnlySpan<byte> selectionMask = default,
        MuteBrushStrokeContext? strokeContext = null)
    {
        float deviation = float2.Distance(control, (p0 + p2) * 0.5f);
        if (deviation < 0.35f)
        {
            return StrokeSegmentWithBounds(
                layerRgba,
                width,
                height,
                p0,
                pressure0,
                p2,
                pressure2,
                carryDistance,
                preset,
                r,
                g,
                b,
                isEraser,
                out dirtyRect,
                selectionMask,
                strokeContext);
        }

        dirtyRect = MuteArtIntRect.Empty;
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(deviation * 2.5f)), 2, 16);
        float invSteps = 1.0f / steps;

        float2 prevPos = p0;
        float prevPressure = pressure0;
        float carry = carryDistance;

        for (int i = 1; i <= steps; i++)
        {
            float t = i * invSteps;
            float u = 1.0f - t;
            float w0 = u * u;
            float w1 = 2.0f * u * t;
            float w2 = t * t;

            float2 curPos = p0 * w0 + control * w1 + p2 * w2;
            float curPressure = pressure0 * w0 + pressureControl * w1 + pressure2 * w2;

            carry = StrokeSegmentWithBounds(
                layerRgba,
                width,
                height,
                prevPos,
                prevPressure,
                curPos,
                curPressure,
                carry,
                preset,
                r,
                g,
                b,
                isEraser,
                out var segDirty,
                selectionMask,
                strokeContext);

            dirtyRect = dirtyRect.Union(segDirty);
            prevPos = curPos;
            prevPressure = curPressure;
        }

        return carry;
    }

    /// <summary>
    /// Renders a deterministic S-curve brush stroke preview into <paramref name="dstRgba"/>
    /// with a smooth pressure ramp (<c>0.08 -&gt; 1.0 -&gt; 0.08</c>) so Brush Presets thumbnails
    /// dynamically reflect each brush's dab profile, tip mask, grain, pressure taper/opacity, spacing, opacity, and size.
    /// </summary>
    public static void RenderBrushStrokePreview(
        Span<byte> dstRgba,
        int width,
        int height,
        MuteBrushPreset preset,
        byte r = 236,
        byte g = 241,
        byte b = 250,
        MuteBrushStrokeContext? strokeContext = null)
    {
        if (width <= 0 || height <= 0 || dstRgba.Length < width * height * 4)
            return;

        dstRgba.Slice(0, width * height * 4).Clear();

        float rawSize = Math.Max(1.0f, preset.Size);
        float previewSize = rawSize <= 6.0f
            ? rawSize
            : Math.Min(height * 0.76f, 6.0f + MathF.Sqrt(rawSize - 6.0f) * 1.35f);

        var ctx = strokeContext ?? new MuteBrushStrokeContext();
        var previewPreset = ctx.AcquirePreviewPreset(preset, previewSize);

        float padX = Math.Clamp(previewSize * 0.55f + 4.0f, 5.0f, width * 0.24f);
        float midY = height * 0.5f;
        float ampY = Math.Max(1.5f, (height - previewSize) * 0.28f);

        RenderParametricPreviewStroke(
            dstRgba,
            width,
            height,
            previewPreset,
            ctx,
            r,
            g,
            b,
            padX,
            midY,
            ampY,
            segments: 28,
            minPressure: 0.08f,
            peakPressure: 1.0f,
            seed: 0x517CC1B7u);
    }

    /// <summary>
    /// Renders a rich two-stroke live preview into <paramref name="dstRgba"/> for the Brush Settings modal,
    /// demonstrating stroke taper, tip mask, paper grain, Wash vs. Build-Up stroke crossings, and per-stroke HSV jitter.
    /// </summary>
    public static void RenderBrushSettingsLivePreview(
        Span<byte> dstRgba,
        int width,
        int height,
        MuteBrushPreset preset,
        byte r = 98,
        byte g = 186,
        byte b = 250,
        MuteBrushStrokeContext? strokeContext = null)
    {
        if (width <= 0 || height <= 0 || dstRgba.Length < width * height * 4)
            return;

        int byteLen = width * height * 4;
        dstRgba.Slice(0, byteLen).Clear();

        float rawSize = Math.Max(1.0f, preset.DefaultSize > 0.0f ? preset.DefaultSize : preset.Size);
        float previewSize = Math.Clamp(rawSize, 1.0f, height * 0.56f);

        var ctx = strokeContext ?? new MuteBrushStrokeContext();
        var previewPreset = ctx.AcquirePreviewPreset(preset, previewSize);

        float padX = Math.Clamp(previewSize * 0.55f + 10.0f, 10.0f, width * 0.20f);
        float midY = height * 0.50f;
        float ampY = Math.Max(3.0f, (height - previewSize) * 0.26f);

        RenderParametricPreviewStroke(dstRgba, width, height, previewPreset, ctx, r, g, b, padX, midY - ampY * 0.16f, ampY, segments: 44, minPressure: 0.06f, peakPressure: 1.0f, seed: 0x517CC1B7u);
        RenderParametricPreviewStroke(dstRgba, width, height, previewPreset, ctx, r, g, b, padX + 8.0f, midY + ampY * 0.22f, -ampY * 0.82f, segments: 44, minPressure: 0.06f, peakPressure: 0.92f, seed: 0x9E3779B9u);
    }

    private static void RenderParametricPreviewStroke(
        Span<byte> dstRgba,
        int width,
        int height,
        MuteBrushPreset previewPreset,
        MuteBrushStrokeContext ctx,
        byte r,
        byte g,
        byte b,
        float padX,
        float centerY,
        float ampY,
        int segments,
        float minPressure,
        float peakPressure,
        uint seed)
    {
        ctx.BeginStroke(
            previewPreset,
            width,
            height,
            r,
            g,
            b,
            preStrokeLayerRgba: null,
            fallbackCurrentLayerRgba: dstRgba.Slice(0, width * height * 4),
            explicitSeed: seed);

        float spanX = Math.Max(2.0f, width - 2.0f * padX);
        float2 prevPos = new(padX, centerY);
        float prevPressure = minPressure;

        float firstT = 1.0f / segments;
        float2 firstNext = new(
            padX + spanX * firstT,
            centerY - MathF.Sin(firstT * MathF.PI * 2.0f) * ampY);
        ctx.CurrentStrokeAngleRadians = MathF.Atan2(firstNext.Y - prevPos.Y, firstNext.X - prevPos.X);
        ctx.HasStrokeAngle = true;

        StampBrushDabWithBounds(dstRgba, width, height, prevPos.X, prevPos.Y, previewPreset, prevPressure, r, g, b, isEraser: false, default, ctx);

        float carry = 0.0f;
        for (int s = 1; s <= segments; s++)
        {
            float t = s / (float)segments;
            float x = padX + spanX * t;
            float y = centerY - MathF.Sin(t * MathF.PI * 2.0f) * ampY;
            float pressure = Math.Clamp(minPressure + (peakPressure - minPressure) * MathF.Sin(t * MathF.PI), minPressure, 1.0f);
            float2 curPos = new(x, y);

            carry = StrokeSegmentWithBounds(
                dstRgba,
                width,
                height,
                prevPos,
                prevPressure,
                curPos,
                pressure,
                carry,
                previewPreset,
                r,
                g,
                b,
                isEraser: false,
                out _,
                default,
                ctx);

            prevPos = curPos;
            prevPressure = pressure;
        }

        ctx.EndStroke();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ApplyDabToPixel255(
        Span<byte> layerRgba,
        int idx,
        byte r,
        byte g,
        byte b,
        int alpha255,
        bool isEraser)
    {
        if (alpha255 <= 0)
            return;

        if (isEraser)
        {
            int curA = layerRgba[idx + 3];
            if (curA == 0)
                return;

            int newA = alpha255 >= 255 ? 0 : Div255(curA * (255 - alpha255));
            if (newA <= 0)
            {
                layerRgba[idx] = 0;
                layerRgba[idx + 1] = 0;
                layerRgba[idx + 2] = 0;
                layerRgba[idx + 3] = 0;
            }
            else
            {
                layerRgba[idx + 3] = (byte)newA;
            }
            return;
        }

        if (alpha255 >= 255)
        {
            layerRgba[idx] = r;
            layerRgba[idx + 1] = g;
            layerRgba[idx + 2] = b;
            layerRgba[idx + 3] = 255;
            return;
        }

        int dstA = layerRgba[idx + 3];
        if (dstA == 0)
        {
            layerRgba[idx] = r;
            layerRgba[idx + 1] = g;
            layerRgba[idx + 2] = b;
            layerRgba[idx + 3] = (byte)alpha255;
            return;
        }

        int invA = 255 - alpha255;
        if (dstA == 255)
        {
            layerRgba[idx] = (byte)Div255(r * alpha255 + layerRgba[idx] * invA);
            layerRgba[idx + 1] = (byte)Div255(g * alpha255 + layerRgba[idx + 1] * invA);
            layerRgba[idx + 2] = (byte)Div255(b * alpha255 + layerRgba[idx + 2] * invA);
            layerRgba[idx + 3] = 255;
            return;
        }

        int outA255 = alpha255 * 255 + dstA * invA;
        int outA = Div255(outA255);
        if (outA <= 0)
            return;

        int srcW = alpha255 * 255;
        int dstW = dstA * invA;
        int half = outA255 >> 1;
        layerRgba[idx] = (byte)((r * srcW + layerRgba[idx] * dstW + half) / outA255);
        layerRgba[idx + 1] = (byte)((g * srcW + layerRgba[idx + 1] * dstW + half) / outA255);
        layerRgba[idx + 2] = (byte)((b * srcW + layerRgba[idx + 2] * dstW + half) / outA255);
        layerRgba[idx + 3] = (byte)Math.Min(255, outA);
    }

    public static void DrawStraightLine(
        Span<byte> layerRgba,
        int width,
        int height,
        float2 start,
        float2 end,
        MuteBrushPreset preset,
        byte r,
        byte g,
        byte b,
        bool isEraser,
        ReadOnlySpan<byte> selectionMask = default,
        MuteBrushStrokeContext? strokeContext = null)
    {
        DrawStraightLineWithBounds(layerRgba, width, height, start, end, preset, r, g, b, isEraser, selectionMask, strokeContext);
    }

    public static MuteArtIntRect DrawStraightLineWithBounds(
        Span<byte> layerRgba,
        int width,
        int height,
        float2 start,
        float2 end,
        MuteBrushPreset preset,
        byte r,
        byte g,
        byte b,
        bool isEraser,
        ReadOnlySpan<byte> selectionMask = default,
        MuteBrushStrokeContext? strokeContext = null)
    {
        if (strokeContext != null && float2.Distance(start, end) >= 0.05f)
        {
            strokeContext.CurrentStrokeAngleRadians = MathF.Atan2(end.Y - start.Y, end.X - start.X);
            strokeContext.HasStrokeAngle = true;
        }

        var d0 = StampBrushDabWithBounds(layerRgba, width, height, start.X, start.Y, preset, 1.0f, r, g, b, isEraser, selectionMask, strokeContext);
        StrokeSegmentWithBounds(layerRgba, width, height, start, 1.0f, end, 1.0f, 0.0f, preset, r, g, b, isEraser, out var d1, selectionMask, strokeContext);
        return d0.Union(d1);
    }

    public static void DrawRectangleShape(
        Span<byte> layerRgba,
        int width,
        int height,
        float2 p0,
        float2 p1,
        MuteShapeDrawMode mode,
        float strokeThickness,
        byte r,
        byte g,
        byte b,
        float opacity,
        bool isEraser,
        ReadOnlySpan<byte> selectionMask = default)
    {
        DrawRectangleShapeWithBounds(layerRgba, width, height, p0, p1, mode, strokeThickness, r, g, b, opacity, isEraser, selectionMask);
    }

    public static MuteArtIntRect DrawRectangleShapeWithBounds(
        Span<byte> layerRgba,
        int width,
        int height,
        float2 p0,
        float2 p1,
        MuteShapeDrawMode mode,
        float strokeThickness,
        byte r,
        byte g,
        byte b,
        float opacity,
        bool isEraser,
        ReadOnlySpan<byte> selectionMask = default)
    {
        if (width <= 0 || height <= 0 || layerRgba.Length < width * height * 4)
            return MuteArtIntRect.Empty;

        int baseAlpha255 = Math.Clamp((int)MathF.Round(Math.Clamp(opacity, 0.0f, 1.0f) * 255.0f), 0, 255);
        if (baseAlpha255 <= 0)
            return MuteArtIntRect.Empty;

        float left = MathF.Min(p0.X, p1.X);
        float right = MathF.Max(p0.X, p1.X);
        float top = MathF.Min(p0.Y, p1.Y);
        float bottom = MathF.Max(p0.Y, p1.Y);
        float halfStroke = Math.Max(0.5f, strokeThickness * 0.5f);

        int minX = Math.Clamp((int)MathF.Floor(left - halfStroke - 1), 0, width - 1);
        int maxX = Math.Clamp((int)MathF.Ceiling(right + halfStroke + 1), 0, width - 1);
        int minY = Math.Clamp((int)MathF.Floor(top - halfStroke - 1), 0, height - 1);
        int maxY = Math.Clamp((int)MathF.Ceiling(bottom + halfStroke + 1), 0, height - 1);
        bool hasSelection = selectionMask.Length >= width * height;

        for (int y = minY; y <= maxY; y++)
        {
            float py = y + 0.5f;
            int rowOffset = y * width;
            for (int x = minX; x <= maxX; x++)
            {
                byte sel = hasSelection ? selectionMask[rowOffset + x] : (byte)255;
                if (sel == 0)
                    continue;

                float px = x + 0.5f;
                bool insideFill = px >= left && px <= right && py >= top && py <= bottom;
                bool insideOuter = px >= left - halfStroke && px <= right + halfStroke &&
                                   py >= top - halfStroke && py <= bottom + halfStroke;
                bool insideInner = px > left + halfStroke && px < right - halfStroke &&
                                   py > top + halfStroke && py < bottom - halfStroke;
                bool onStroke = insideOuter && !insideInner;

                bool hit = mode switch
                {
                    MuteShapeDrawMode.FillOnly => insideFill,
                    MuteShapeDrawMode.StrokeOnly => onStroke,
                    _ => insideOuter
                };

                if (hit)
                {
                    int a255 = sel == 255 ? baseAlpha255 : Div255(baseAlpha255 * sel);
                    if (a255 > 0)
                        ApplyDabToPixel255(layerRgba, (rowOffset + x) * 4, r, g, b, a255, isEraser);
                }
            }
        }

        return MuteArtIntRect.FromMinMax(minX, minY, maxX, maxY);
    }

    public static void DrawEllipseShape(
        Span<byte> layerRgba,
        int width,
        int height,
        float2 p0,
        float2 p1,
        MuteShapeDrawMode mode,
        float strokeThickness,
        byte r,
        byte g,
        byte b,
        float opacity,
        bool isEraser,
        ReadOnlySpan<byte> selectionMask = default)
    {
        DrawEllipseShapeWithBounds(layerRgba, width, height, p0, p1, mode, strokeThickness, r, g, b, opacity, isEraser, selectionMask);
    }

    public static MuteArtIntRect DrawEllipseShapeWithBounds(
        Span<byte> layerRgba,
        int width,
        int height,
        float2 p0,
        float2 p1,
        MuteShapeDrawMode mode,
        float strokeThickness,
        byte r,
        byte g,
        byte b,
        float opacity,
        bool isEraser,
        ReadOnlySpan<byte> selectionMask = default)
    {
        if (width <= 0 || height <= 0 || layerRgba.Length < width * height * 4)
            return MuteArtIntRect.Empty;

        int baseAlpha255 = Math.Clamp((int)MathF.Round(Math.Clamp(opacity, 0.0f, 1.0f) * 255.0f), 0, 255);
        if (baseAlpha255 <= 0)
            return MuteArtIntRect.Empty;

        float cx = (p0.X + p1.X) * 0.5f;
        float cy = (p0.Y + p1.Y) * 0.5f;
        float rx = Math.Max(0.5f, MathF.Abs(p1.X - p0.X) * 0.5f);
        float ry = Math.Max(0.5f, MathF.Abs(p1.Y - p0.Y) * 0.5f);
        float halfStroke = Math.Max(0.5f, strokeThickness * 0.5f);

        int minX = Math.Clamp((int)MathF.Floor(cx - rx - halfStroke - 1), 0, width - 1);
        int maxX = Math.Clamp((int)MathF.Ceiling(cx + rx + halfStroke + 1), 0, width - 1);
        int minY = Math.Clamp((int)MathF.Floor(cy - ry - halfStroke - 1), 0, height - 1);
        int maxY = Math.Clamp((int)MathF.Ceiling(cy + ry + halfStroke + 1), 0, height - 1);
        bool hasSelection = selectionMask.Length >= width * height;

        float outerRx = rx + halfStroke;
        float outerRy = ry + halfStroke;
        float innerRx = Math.Max(0.0f, rx - halfStroke);
        float innerRy = Math.Max(0.0f, ry - halfStroke);

        float invRx2 = 1.0f / (rx * rx);
        float invRy2 = 1.0f / (ry * ry);
        float invOuterRx2 = 1.0f / (outerRx * outerRx);
        float invOuterRy2 = 1.0f / (outerRy * outerRy);
        bool hasInner = innerRx > 0.5f && innerRy > 0.5f;
        float invInnerRx2 = hasInner ? 1.0f / (innerRx * innerRx) : 0.0f;
        float invInnerRy2 = hasInner ? 1.0f / (innerRy * innerRy) : 0.0f;

        for (int y = minY; y <= maxY; y++)
        {
            float dy = (y + 0.5f) - cy;
            float dy2 = dy * dy;
            float fillY = dy2 * invRy2;
            float outerY = dy2 * invOuterRy2;
            float innerY = dy2 * invInnerRy2;
            int rowOffset = y * width;

            for (int x = minX; x <= maxX; x++)
            {
                byte sel = hasSelection ? selectionMask[rowOffset + x] : (byte)255;
                if (sel == 0)
                    continue;

                float dx = (x + 0.5f) - cx;
                float dx2 = dx * dx;

                bool hit = mode switch
                {
                    MuteShapeDrawMode.FillOnly => (dx2 * invRx2 + fillY) <= 1.0f,
                    MuteShapeDrawMode.StrokeOnly => (dx2 * invOuterRx2 + outerY) <= 1.0f &&
                                                    (!hasInner || (dx2 * invInnerRx2 + innerY) >= 1.0f),
                    _ => (dx2 * invOuterRx2 + outerY) <= 1.0f
                };

                if (hit)
                {
                    int a255 = sel == 255 ? baseAlpha255 : Div255(baseAlpha255 * sel);
                    if (a255 > 0)
                        ApplyDabToPixel255(layerRgba, (rowOffset + x) * 4, r, g, b, a255, isEraser);
                }
            }
        }

        return MuteArtIntRect.FromMinMax(minX, minY, maxX, maxY);
    }

    public static void FloodFill(
        Span<byte> targetLayerRgba,
        ReadOnlySpan<byte> sampleRgba,
        int width,
        int height,
        int startX,
        int startY,
        byte fillR,
        byte fillG,
        byte fillB,
        float opacity,
        int tolerance,
        bool isEraser,
        ReadOnlySpan<byte> selectionMask = default)
    {
        FloodFillWithBounds(
            targetLayerRgba,
            sampleRgba,
            width,
            height,
            startX,
            startY,
            fillR,
            fillG,
            fillB,
            opacity,
            tolerance,
            isEraser,
            selectionMask);
    }

    public static MuteArtIntRect FloodFillWithBounds(
        Span<byte> targetLayerRgba,
        ReadOnlySpan<byte> sampleRgba,
        int width,
        int height,
        int startX,
        int startY,
        byte fillR,
        byte fillG,
        byte fillB,
        float opacity,
        int tolerance,
        bool isEraser,
        ReadOnlySpan<byte> selectionMask = default)
    {
        if (width <= 0 || height <= 0 || startX < 0 || startX >= width || startY < 0 || startY >= height)
            return MuteArtIntRect.Empty;

        int pixelCount = width * height;
        if (targetLayerRgba.Length < pixelCount * 4 || sampleRgba.Length < pixelCount * 4)
            return MuteArtIntRect.Empty;

        int baseAlpha255 = Math.Clamp((int)MathF.Round(Math.Clamp(opacity, 0.0f, 1.0f) * 255.0f), 0, 255);
        if (baseAlpha255 <= 0)
            return MuteArtIntRect.Empty;

        bool hasSelection = selectionMask.Length >= pixelCount;
        if (hasSelection && selectionMask[startY * width + startX] == 0)
            return MuteArtIntRect.Empty;

        int startIdx = (startY * width + startX) * 4;
        byte seedR = sampleRgba[startIdx];
        byte seedG = sampleRgba[startIdx + 1];
        byte seedB = sampleRgba[startIdx + 2];
        byte seedA = sampleRgba[startIdx + 3];
        int tol = Math.Clamp(tolerance, 0, 255);

        uint solidPacked = isEraser ? 0u : (uint)(fillR | (fillG << 8) | (fillB << 16) | 0xFF000000u);
        bool canFastSolidFill = !hasSelection && baseAlpha255 >= 255;
        Span<uint> targetU32 = MemoryMarshal.Cast<byte, uint>(targetLayerRgba.Slice(0, pixelCount * 4));

        byte[] rentedVisited = ArrayPool<byte>.Shared.Rent(pixelCount);
        try
        {
            Span<byte> visited = rentedVisited.AsSpan(0, pixelCount);
            visited.Clear();

            var stack = new Stack<(int LeftX, int RightX, int Y)>(Math.Min(1024, height * 2));

            int minX = startX, maxX = startX;
            int minY = startY, maxY = startY;

            // Expand initial horizontal span around (startX, startY)
            int startRow = startY * width;
            int lx = startX;
            while (lx > 0 && CanVisit(startRow + lx - 1, visited, sampleRgba, selectionMask, hasSelection, seedR, seedG, seedB, seedA, tol))
                lx--;

            int rx = startX;
            while (rx + 1 < width && CanVisit(startRow + rx + 1, visited, sampleRgba, selectionMask, hasSelection, seedR, seedG, seedB, seedA, tol))
                rx++;

            visited.Slice(startRow + lx, rx - lx + 1).Fill(1);
            PaintSpan(targetLayerRgba, targetU32, selectionMask, hasSelection, canFastSolidFill, solidPacked, startRow, lx, rx, fillR, fillG, fillB, baseAlpha255, isEraser);
            minX = lx;
            maxX = rx;
            stack.Push((lx, rx, startY));

            while (stack.Count > 0)
            {
                var (spanLeft, spanRight, y) = stack.Pop();

                for (int dir = -1; dir <= 1; dir += 2)
                {
                    int ny = y + dir;
                    if ((uint)ny >= (uint)height)
                        continue;

                    int rowOffset = ny * width;
                    int x = spanLeft;
                    while (x <= spanRight)
                    {
                        if (!CanVisit(rowOffset + x, visited, sampleRgba, selectionMask, hasSelection, seedR, seedG, seedB, seedA, tol))
                        {
                            x++;
                            continue;
                        }

                        int nlx = x;
                        while (nlx > 0 && CanVisit(rowOffset + nlx - 1, visited, sampleRgba, selectionMask, hasSelection, seedR, seedG, seedB, seedA, tol))
                            nlx--;

                        int nrx = x;
                        while (nrx + 1 < width && CanVisit(rowOffset + nrx + 1, visited, sampleRgba, selectionMask, hasSelection, seedR, seedG, seedB, seedA, tol))
                            nrx++;

                        visited.Slice(rowOffset + nlx, nrx - nlx + 1).Fill(1);
                        PaintSpan(targetLayerRgba, targetU32, selectionMask, hasSelection, canFastSolidFill, solidPacked, rowOffset, nlx, nrx, fillR, fillG, fillB, baseAlpha255, isEraser);

                        if (nlx < minX) minX = nlx;
                        if (nrx > maxX) maxX = nrx;
                        if (ny < minY) minY = ny;
                        if (ny > maxY) maxY = ny;

                        stack.Push((nlx, nrx, ny));
                        x = nrx + 2;
                    }
                }
            }

            return MuteArtIntRect.FromMinMax(minX, minY, maxX, maxY);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rentedVisited);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool CanVisit(
            int flat,
            ReadOnlySpan<byte> visited,
            ReadOnlySpan<byte> sampleRgba,
            ReadOnlySpan<byte> selectionMask,
            bool hasSelection,
            byte seedR,
            byte seedG,
            byte seedB,
            byte seedA,
            int tol)
        {
            if (visited[flat] != 0)
                return false;
            if (hasSelection && selectionMask[flat] == 0)
                return false;

            int idx = flat * 4;
            return Math.Abs(sampleRgba[idx] - seedR) <= tol &&
                   Math.Abs(sampleRgba[idx + 1] - seedG) <= tol &&
                   Math.Abs(sampleRgba[idx + 2] - seedB) <= tol &&
                   Math.Abs(sampleRgba[idx + 3] - seedA) <= tol;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void PaintSpan(
            Span<byte> targetRgba,
            Span<uint> targetU32,
            ReadOnlySpan<byte> selectionMask,
            bool hasSelection,
            bool canFastSolidFill,
            uint solidPacked,
            int rowOffset,
            int lx,
            int rx,
            byte fillR,
            byte fillG,
            byte fillB,
            int baseAlpha255,
            bool isEraser)
        {
            if (canFastSolidFill)
            {
                targetU32.Slice(rowOffset + lx, rx - lx + 1).Fill(solidPacked);
                return;
            }

            if (!hasSelection)
            {
                for (int px = lx; px <= rx; px++)
                {
                    ApplyDabToPixel255(targetRgba, (rowOffset + px) * 4, fillR, fillG, fillB, baseAlpha255, isEraser);
                }
                return;
            }

            for (int px = lx; px <= rx; px++)
            {
                byte sel = selectionMask[rowOffset + px];
                int a255 = sel == 255 ? baseAlpha255 : Div255(baseAlpha255 * sel);
                if (a255 > 0)
                    ApplyDabToPixel255(targetRgba, (rowOffset + px) * 4, fillR, fillG, fillB, a255, isEraser);
            }
        }
    }

    public static void ApplyRectangularSelection(
        Span<byte> mask,
        int width,
        int height,
        int x0,
        int y0,
        int x1,
        int y1,
        MuteSelectionCombineMode combineMode)
    {
        if (combineMode == MuteSelectionCombineMode.Replace)
            mask[..(width * height)].Clear();

        int minX = Math.Clamp(Math.Min(x0, x1), 0, width - 1);
        int maxX = Math.Clamp(Math.Max(x0, x1), 0, width - 1);
        int minY = Math.Clamp(Math.Min(y0, y1), 0, height - 1);
        int maxY = Math.Clamp(Math.Max(y0, y1), 0, height - 1);

        if (combineMode == MuteSelectionCombineMode.Intersect)
        {
            if (minY > 0)
                mask[..(minY * width)].Clear();
            if (maxY < height - 1)
                mask[((maxY + 1) * width)..(width * height)].Clear();

            for (int y = minY; y <= maxY; y++)
            {
                int rowStart = y * width;
                if (minX > 0)
                    mask.Slice(rowStart, minX).Clear();
                if (maxX < width - 1)
                    mask.Slice(rowStart + maxX + 1, width - 1 - maxX).Clear();
            }
            return;
        }

        byte fillVal = combineMode == MuteSelectionCombineMode.Subtract ? (byte)0 : (byte)255;
        int spanLen = maxX - minX + 1;
        for (int y = minY; y <= maxY; y++)
        {
            mask.Slice(y * width + minX, spanLen).Fill(fillVal);
        }
    }

    public static void ApplyFreehandPolygonSelection(
        Span<byte> mask,
        int width,
        int height,
        IReadOnlyList<float2> polygon,
        MuteSelectionCombineMode combineMode)
    {
        int polyCount = polygon.Count;
        if (polyCount < 3 || width <= 0 || height <= 0 || mask.Length < width * height)
            return;

        if (combineMode == MuteSelectionCombineMode.Replace)
            mask[..(width * height)].Clear();

        float minXf = float.MaxValue, maxXf = float.MinValue;
        float minYf = float.MaxValue, maxYf = float.MinValue;
        for (int i = 0; i < polyCount; i++)
        {
            var pt = polygon[i];
            if (pt.X < minXf) minXf = pt.X;
            if (pt.X > maxXf) maxXf = pt.X;
            if (pt.Y < minYf) minYf = pt.Y;
            if (pt.Y > maxYf) maxYf = pt.Y;
        }

        int minX = Math.Clamp((int)MathF.Floor(minXf), 0, width - 1);
        int maxX = Math.Clamp((int)MathF.Ceiling(maxXf), 0, width - 1);
        int minY = Math.Clamp((int)MathF.Floor(minYf), 0, height - 1);
        int maxY = Math.Clamp((int)MathF.Ceiling(maxYf), 0, height - 1);

        if (combineMode == MuteSelectionCombineMode.Intersect)
        {
            if (minY > 0)
                mask[..(minY * width)].Clear();
            if (maxY < height - 1)
                mask[((maxY + 1) * width)..(width * height)].Clear();

            for (int y = minY; y <= maxY; y++)
            {
                int rowStart = y * width;
                if (minX > 0)
                    mask.Slice(rowStart, minX).Clear();
                if (maxX < width - 1)
                    mask.Slice(rowStart + maxX + 1, width - 1 - maxX).Clear();
            }
        }

        // Scanline edge-intersection fill: O(H * V) instead of O(W * H * V),
        // algebraically identical to IsPointInPolygon(x + 0.5f, y + 0.5f, polygon).
        float[] rentedCrossings = ArrayPool<float>.Shared.Rent(Math.Max(16, polyCount));
        try
        {
            Span<float> crossings = rentedCrossings.AsSpan(0, polyCount);
            for (int y = minY; y <= maxY; y++)
            {
                float py = y + 0.5f;
                int crossCount = 0;

                for (int i = 0, j = polyCount - 1; i < polyCount; j = i++)
                {
                    float yi = polygon[i].Y;
                    float yj = polygon[j].Y;
                    if ((yi > py) != (yj > py))
                    {
                        float xi = polygon[i].X;
                        float xj = polygon[j].X;
                        crossings[crossCount++] = (xj - xi) * (py - yi) / (yj - yi + 1e-6f) + xi;
                    }
                }

                if (crossCount < 2)
                {
                    if (combineMode == MuteSelectionCombineMode.Intersect)
                        mask.Slice(y * width + minX, maxX - minX + 1).Clear();
                    continue;
                }

                crossings[..crossCount].Sort();
                int rowStart = y * width;

                if (combineMode is MuteSelectionCombineMode.Replace or MuteSelectionCombineMode.Add)
                {
                    for (int k = 0; k + 1 < crossCount; k += 2)
                    {
                        int xStart = Math.Max(minX, (int)MathF.Ceiling(crossings[k] - 0.5f));
                        int xEnd = Math.Min(maxX, (int)MathF.Ceiling(crossings[k + 1] - 0.5f) - 1);
                        if (xEnd >= xStart)
                            mask.Slice(rowStart + xStart, xEnd - xStart + 1).Fill(255);
                    }
                }
                else if (combineMode == MuteSelectionCombineMode.Subtract)
                {
                    for (int k = 0; k + 1 < crossCount; k += 2)
                    {
                        int xStart = Math.Max(minX, (int)MathF.Ceiling(crossings[k] - 0.5f));
                        int xEnd = Math.Min(maxX, (int)MathF.Ceiling(crossings[k + 1] - 0.5f) - 1);
                        if (xEnd >= xStart)
                            mask.Slice(rowStart + xStart, xEnd - xStart + 1).Clear();
                    }
                }
                else // Intersect
                {
                    int cursor = minX;
                    for (int k = 0; k + 1 < crossCount; k += 2)
                    {
                        int xStart = Math.Max(minX, (int)MathF.Ceiling(crossings[k] - 0.5f));
                        int xEnd = Math.Min(maxX, (int)MathF.Ceiling(crossings[k + 1] - 0.5f) - 1);
                        if (xEnd < xStart)
                            continue;

                        if (xStart > cursor)
                            mask.Slice(rowStart + cursor, xStart - cursor).Clear();
                        cursor = Math.Max(cursor, xEnd + 1);
                    }

                    if (cursor <= maxX)
                        mask.Slice(rowStart + cursor, maxX - cursor + 1).Clear();
                }
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(rentedCrossings);
        }
    }

    /// <summary>
    /// Resamples a source RGBA8888 region of size (<paramref name="srcW"/> × <paramref name="srcH"/>)
    /// into a destination buffer of size (<paramref name="dstW"/> × <paramref name="dstH"/>) using
    /// NearestNeighbor, Bilinear, or 2-pass separable Lanczos3 filtering, with optional horizontal/vertical flip.
    /// </summary>
    public static byte[] ResampleRgba(
        ReadOnlySpan<byte> srcRgba,
        int srcW,
        int srcH,
        int dstW,
        int dstH,
        MuteResampleFilter filter,
        bool flipHorizontal = false,
        bool flipVertical = false)
    {
        dstW = Math.Max(1, dstW);
        dstH = Math.Max(1, dstH);
        byte[] dst = new byte[dstW * dstH * 4];
        ResampleRgbaInto(srcRgba, srcW, srcH, dst, dstW, dstH, filter, flipHorizontal, flipVertical);
        return dst;
    }

    public static void ResampleRgbaInto(
        ReadOnlySpan<byte> srcRgba,
        int srcW,
        int srcH,
        Span<byte> dstRgba,
        int dstW,
        int dstH,
        MuteResampleFilter filter,
        bool flipHorizontal = false,
        bool flipVertical = false)
    {
        dstW = Math.Max(1, dstW);
        dstH = Math.Max(1, dstH);
        int dstBytes = dstW * dstH * 4;
        if (dstRgba.Length < dstBytes)
            throw new ArgumentException("Destination buffer is too small.", nameof(dstRgba));

        if (srcW <= 0 || srcH <= 0 || srcRgba.Length < srcW * srcH * 4)
        {
            dstRgba[..dstBytes].Clear();
            return;
        }

        // Fast identity / pure-flip path when unscaled (e.g. moving or flipping a Transform selection!)
        if (srcW == dstW && srcH == dstH)
        {
            if (!flipHorizontal && !flipVertical)
            {
                srcRgba[..dstBytes].CopyTo(dstRgba[..dstBytes]);
                return;
            }

            ReadOnlySpan<uint> srcU32 = MemoryMarshal.Cast<byte, uint>(srcRgba[..dstBytes]);
            Span<uint> dstU32 = MemoryMarshal.Cast<byte, uint>(dstRgba[..dstBytes]);
            for (int dy = 0; dy < dstH; dy++)
            {
                int sy = flipVertical ? (dstH - 1 - dy) : dy;
                ReadOnlySpan<uint> srcRow = srcU32.Slice(sy * dstW, dstW);
                Span<uint> dstRow = dstU32.Slice(dy * dstW, dstW);
                if (!flipHorizontal)
                {
                    srcRow.CopyTo(dstRow);
                }
                else
                {
                    for (int dx = 0; dx < dstW; dx++)
                        dstRow[dx] = srcRow[dstW - 1 - dx];
                }
            }
            return;
        }

        switch (filter)
        {
            case MuteResampleFilter.NearestNeighbor:
                ResampleNearestNeighbor(srcRgba, srcW, srcH, dstRgba, dstW, dstH, flipHorizontal, flipVertical);
                break;
            case MuteResampleFilter.Bilinear:
                ResampleBilinearPrecomputed(srcRgba, srcW, srcH, dstRgba, dstW, dstH, flipHorizontal, flipVertical);
                break;
            case MuteResampleFilter.Lanczos3:
                ResampleLanczos3Separable(srcRgba, srcW, srcH, dstRgba, dstW, dstH, flipHorizontal, flipVertical);
                break;
        }
    }

    private static void ResampleNearestNeighbor(
        ReadOnlySpan<byte> srcRgba,
        int srcW,
        int srcH,
        Span<byte> dstRgba,
        int dstW,
        int dstH,
        bool flipHorizontal,
        bool flipVertical)
    {
        int[] rentedX = ArrayPool<int>.Shared.Rent(dstW);
        try
        {
            Span<int> xMap = rentedX.AsSpan(0, dstW);
            for (int dx = 0; dx < dstW; dx++)
            {
                float u = (dx + 0.5f) / dstW;
                if (flipHorizontal) u = 1.0f - u;
                float sx = u * srcW - 0.5f;
                xMap[dx] = Math.Clamp((int)MathF.Floor(sx + 0.5f), 0, srcW - 1);
            }

            ReadOnlySpan<uint> srcU32 = MemoryMarshal.Cast<byte, uint>(srcRgba.Slice(0, srcW * srcH * 4));
            Span<uint> dstU32 = MemoryMarshal.Cast<byte, uint>(dstRgba.Slice(0, dstW * dstH * 4));

            for (int dy = 0; dy < dstH; dy++)
            {
                float v = (dy + 0.5f) / dstH;
                if (flipVertical) v = 1.0f - v;
                float sy = v * srcH - 0.5f;
                int iy = Math.Clamp((int)MathF.Floor(sy + 0.5f), 0, srcH - 1);

                ReadOnlySpan<uint> srcRow = srcU32.Slice(iy * srcW, srcW);
                Span<uint> dstRow = dstU32.Slice(dy * dstW, dstW);
                for (int dx = 0; dx < dstW; dx++)
                {
                    dstRow[dx] = srcRow[xMap[dx]];
                }
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(rentedX);
        }
    }

    private static void ResampleBilinearPrecomputed(
        ReadOnlySpan<byte> srcRgba,
        int srcW,
        int srcH,
        Span<byte> dstRgba,
        int dstW,
        int dstH,
        bool flipHorizontal,
        bool flipVertical)
    {
        int[] rentedIdx = ArrayPool<int>.Shared.Rent(dstW * 2);
        float[] rentedFx = ArrayPool<float>.Shared.Rent(dstW);
        try
        {
            Span<int> cx0Arr = rentedIdx.AsSpan(0, dstW);
            Span<int> cx1Arr = rentedIdx.AsSpan(dstW, dstW);
            Span<float> fxArr = rentedFx.AsSpan(0, dstW);

            for (int dx = 0; dx < dstW; dx++)
            {
                float u = (dx + 0.5f) / dstW;
                if (flipHorizontal) u = 1.0f - u;
                float sx = u * srcW - 0.5f;
                int x0 = (int)MathF.Floor(sx);
                fxArr[dx] = sx - x0;
                cx0Arr[dx] = Math.Clamp(x0, 0, srcW - 1) * 4;
                cx1Arr[dx] = Math.Clamp(x0 + 1, 0, srcW - 1) * 4;
            }

            const float inv255 = 1.0f / 255.0f;
            int srcStride = srcW * 4;

            for (int dy = 0; dy < dstH; dy++)
            {
                float v = (dy + 0.5f) / dstH;
                if (flipVertical) v = 1.0f - v;
                float sy = v * srcH - 0.5f;
                int y0 = (int)MathF.Floor(sy);
                float fy = sy - y0;
                float invFy = 1.0f - fy;

                int row0 = Math.Clamp(y0, 0, srcH - 1) * srcStride;
                int row1 = Math.Clamp(y0 + 1, 0, srcH - 1) * srcStride;
                int outRow = dy * dstW * 4;

                for (int dx = 0; dx < dstW; dx++)
                {
                    float fx = fxArr[dx];
                    float invFx = 1.0f - fx;
                    int x0 = cx0Arr[dx];
                    int x1 = cx1Arr[dx];

                    int i00 = row0 + x0;
                    int i10 = row0 + x1;
                    int i01 = row1 + x0;
                    int i11 = row1 + x1;

                    float a00 = (srcRgba[i00 + 3] * inv255) * (invFx * invFy);
                    float a10 = (srcRgba[i10 + 3] * inv255) * (fx * invFy);
                    float a01 = (srcRgba[i01 + 3] * inv255) * (invFx * fy);
                    float a11 = (srcRgba[i11 + 3] * inv255) * (fx * fy);
                    float outA = a00 + a10 + a01 + a11;

                    int outIdx = outRow + dx * 4;
                    if (outA <= 0.0001f)
                    {
                        dstRgba[outIdx] = 0;
                        dstRgba[outIdx + 1] = 0;
                        dstRgba[outIdx + 2] = 0;
                        dstRgba[outIdx + 3] = 0;
                        continue;
                    }

                    float invOutA = 1.0f / outA;
                    float r = (srcRgba[i00] * a00 + srcRgba[i10] * a10 + srcRgba[i01] * a01 + srcRgba[i11] * a11) * invOutA;
                    float g = (srcRgba[i00 + 1] * a00 + srcRgba[i10 + 1] * a10 + srcRgba[i01 + 1] * a01 + srcRgba[i11 + 1] * a11) * invOutA;
                    float b = (srcRgba[i00 + 2] * a00 + srcRgba[i10 + 2] * a10 + srcRgba[i01 + 2] * a01 + srcRgba[i11 + 2] * a11) * invOutA;

                    dstRgba[outIdx] = (byte)Math.Clamp((int)MathF.Round(r), 0, 255);
                    dstRgba[outIdx + 1] = (byte)Math.Clamp((int)MathF.Round(g), 0, 255);
                    dstRgba[outIdx + 2] = (byte)Math.Clamp((int)MathF.Round(b), 0, 255);
                    dstRgba[outIdx + 3] = (byte)Math.Clamp((int)MathF.Round(outA * 255.0f), 0, 255);
                }
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(rentedIdx);
            ArrayPool<float>.Shared.Return(rentedFx);
        }
    }

    private static void ResampleLanczos3Separable(
        ReadOnlySpan<byte> srcRgba,
        int srcW,
        int srcH,
        Span<byte> dstRgba,
        int dstW,
        int dstH,
        bool flipHorizontal,
        bool flipVertical)
    {
        const int a = 3;
        const int taps = 6; // [-2..+3] around floor(s)

        int[] rentedXIdx = ArrayPool<int>.Shared.Rent(dstW * taps);
        float[] rentedXW = ArrayPool<float>.Shared.Rent(dstW * taps);
        int[] rentedYIdx = ArrayPool<int>.Shared.Rent(dstH * taps);
        float[] rentedYW = ArrayPool<float>.Shared.Rent(dstH * taps);
        int tempFloats = srcH * dstW * 4;
        float[] rentedTemp = ArrayPool<float>.Shared.Rent(tempFloats);

        try
        {
            // Precompute normalized horizontal Lanczos3 weights & byte offsets (only dstW * 6 Sin pairs!)
            for (int dx = 0; dx < dstW; dx++)
            {
                float u = (dx + 0.5f) / dstW;
                if (flipHorizontal) u = 1.0f - u;
                float sx = u * srcW - 0.5f;
                int centerX = (int)MathF.Floor(sx);

                float sumW = 0.0f;
                int baseOff = dx * taps;
                for (int k = 0; k < taps; k++)
                {
                    int jx = centerX - a + 1 + k;
                    float w = LanczosKernel(sx - jx, a);
                    rentedXIdx[baseOff + k] = Math.Clamp(jx, 0, srcW - 1) * 4;
                    rentedXW[baseOff + k] = w;
                    sumW += w;
                }

                float invSum = MathF.Abs(sumW) > 1e-5f ? (1.0f / sumW) : 0.0f;
                for (int k = 0; k < taps; k++)
                    rentedXW[baseOff + k] *= invSum;
            }

            // Precompute normalized vertical Lanczos3 weights & row indices (only dstH * 6 Sin pairs!)
            for (int dy = 0; dy < dstH; dy++)
            {
                float v = (dy + 0.5f) / dstH;
                if (flipVertical) v = 1.0f - v;
                float sy = v * srcH - 0.5f;
                int centerY = (int)MathF.Floor(sy);

                float sumW = 0.0f;
                int baseOff = dy * taps;
                for (int k = 0; k < taps; k++)
                {
                    int jy = centerY - a + 1 + k;
                    float w = LanczosKernel(sy - jy, a);
                    rentedYIdx[baseOff + k] = Math.Clamp(jy, 0, srcH - 1);
                    rentedYW[baseOff + k] = w;
                    sumW += w;
                }

                float invSum = MathF.Abs(sumW) > 1e-5f ? (1.0f / sumW) : 0.0f;
                for (int k = 0; k < taps; k++)
                    rentedYW[baseOff + k] *= invSum;
            }

            // Pass 1 (Horizontal): srcW -> dstW for each of the srcH rows, storing premultiplied (R*a, G*a, B*a, a)
            const float inv255 = 1.0f / 255.0f;
            int srcRowStride = srcW * 4;
            int tmpRowStride = dstW * 4;

            for (int sy = 0; sy < srcH; sy++)
            {
                ReadOnlySpan<byte> srcRow = srcRgba.Slice(sy * srcRowStride, srcRowStride);
                Span<float> tmpRow = rentedTemp.AsSpan(sy * tmpRowStride, tmpRowStride);

                for (int dx = 0; dx < dstW; dx++)
                {
                    int tapBase = dx * taps;
                    float pr = 0.0f, pg = 0.0f, pb = 0.0f, pa = 0.0f;

                    for (int k = 0; k < taps; k++)
                    {
                        float wx = rentedXW[tapBase + k];
                        if (MathF.Abs(wx) < 1e-6f)
                            continue;

                        int sIdx = rentedXIdx[tapBase + k];
                        byte a8 = srcRow[sIdx + 3];
                        if (a8 == 0)
                            continue;

                        float aw = (a8 * inv255) * wx;
                        pa += aw;
                        pr += srcRow[sIdx] * aw;
                        pg += srcRow[sIdx + 1] * aw;
                        pb += srcRow[sIdx + 2] * aw;
                    }

                    int tIdx = dx * 4;
                    tmpRow[tIdx] = pr;
                    tmpRow[tIdx + 1] = pg;
                    tmpRow[tIdx + 2] = pb;
                    tmpRow[tIdx + 3] = pa;
                }
            }

            // Pass 2 (Vertical): srcH -> dstH for each of the dstH output rows
            for (int dy = 0; dy < dstH; dy++)
            {
                int yTapBase = dy * taps;
                int r0 = rentedYIdx[yTapBase] * tmpRowStride;
                int r1 = rentedYIdx[yTapBase + 1] * tmpRowStride;
                int r2 = rentedYIdx[yTapBase + 2] * tmpRowStride;
                int r3 = rentedYIdx[yTapBase + 3] * tmpRowStride;
                int r4 = rentedYIdx[yTapBase + 4] * tmpRowStride;
                int r5 = rentedYIdx[yTapBase + 5] * tmpRowStride;

                float w0 = rentedYW[yTapBase];
                float w1 = rentedYW[yTapBase + 1];
                float w2 = rentedYW[yTapBase + 2];
                float w3 = rentedYW[yTapBase + 3];
                float w4 = rentedYW[yTapBase + 4];
                float w5 = rentedYW[yTapBase + 5];

                int dstRowOffset = dy * dstW * 4;
                for (int dx = 0; dx < dstW; dx++)
                {
                    int c = dx * 4;
                    float sumA =
                        rentedTemp[r0 + c + 3] * w0 +
                        rentedTemp[r1 + c + 3] * w1 +
                        rentedTemp[r2 + c + 3] * w2 +
                        rentedTemp[r3 + c + 3] * w3 +
                        rentedTemp[r4 + c + 3] * w4 +
                        rentedTemp[r5 + c + 3] * w5;

                    int outIdx = dstRowOffset + c;
                    float normA = Math.Clamp(sumA, 0.0f, 1.0f);
                    if (normA <= 0.0005f)
                    {
                        dstRgba[outIdx] = 0;
                        dstRgba[outIdx + 1] = 0;
                        dstRgba[outIdx + 2] = 0;
                        dstRgba[outIdx + 3] = 0;
                        continue;
                    }

                    float sumPremulR =
                        rentedTemp[r0 + c] * w0 +
                        rentedTemp[r1 + c] * w1 +
                        rentedTemp[r2 + c] * w2 +
                        rentedTemp[r3 + c] * w3 +
                        rentedTemp[r4 + c] * w4 +
                        rentedTemp[r5 + c] * w5;
                    float sumPremulG =
                        rentedTemp[r0 + c + 1] * w0 +
                        rentedTemp[r1 + c + 1] * w1 +
                        rentedTemp[r2 + c + 1] * w2 +
                        rentedTemp[r3 + c + 1] * w3 +
                        rentedTemp[r4 + c + 1] * w4 +
                        rentedTemp[r5 + c + 1] * w5;
                    float sumPremulB =
                        rentedTemp[r0 + c + 2] * w0 +
                        rentedTemp[r1 + c + 2] * w1 +
                        rentedTemp[r2 + c + 2] * w2 +
                        rentedTemp[r3 + c + 2] * w3 +
                        rentedTemp[r4 + c + 2] * w4 +
                        rentedTemp[r5 + c + 2] * w5;

                    float invDenomA = 1.0f / Math.Max(0.001f, sumA);
                    dstRgba[outIdx] = (byte)Math.Clamp((int)MathF.Round(sumPremulR * invDenomA), 0, 255);
                    dstRgba[outIdx + 1] = (byte)Math.Clamp((int)MathF.Round(sumPremulG * invDenomA), 0, 255);
                    dstRgba[outIdx + 2] = (byte)Math.Clamp((int)MathF.Round(sumPremulB * invDenomA), 0, 255);
                    dstRgba[outIdx + 3] = (byte)Math.Clamp((int)MathF.Round(normA * 255.0f), 0, 255);
                }
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(rentedXIdx);
            ArrayPool<float>.Shared.Return(rentedXW);
            ArrayPool<int>.Shared.Return(rentedYIdx);
            ArrayPool<float>.Shared.Return(rentedYW);
            ArrayPool<float>.Shared.Return(rentedTemp);
        }
    }

    private static float LanczosKernel(float x, int a)
    {
        x = MathF.Abs(x);
        if (x < 1e-5f)
            return 1.0f;
        if (x >= a)
            return 0.0f;

        float piX = MathF.PI * x;
        float piXOverA = piX / a;
        return (MathF.Sin(piX) / piX) * (MathF.Sin(piXOverA) / piXOverA);
    }
}
