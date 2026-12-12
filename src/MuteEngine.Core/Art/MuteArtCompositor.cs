using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MuteEngine.Core.Art;

/// <summary>
/// Pure CPU RGBA8888 layer compositor for <see cref="MuteArtDocument"/>.
/// Supports dirty sub-rectangle compositing, multi-core strip parallelization for large regions,
/// layer groups, visibility, opacity, blend modes (Normal, Multiply, Screen, Overlay, Add),
/// and Alpha Inheritance / Clipping Masks (<see cref="MuteArtLayer.InheritAlpha"/>).
/// </summary>
public static class MuteArtCompositor
{
    private const int ParallelPixelThreshold = 65536; // e.g., >= 256x256 dirty region

    public static byte[] Composite(MuteArtDocument document)
    {
        byte[] dst = new byte[document.Width * document.Height * 4];
        CompositeRegionInto(document, dst, new MuteArtIntRect(0, 0, document.Width, document.Height));
        return dst;
    }

    public static void CompositeInto(MuteArtDocument document, byte[] destinationRgba)
    {
        CompositeRegionInto(document, destinationRgba, new MuteArtIntRect(0, 0, document.Width, document.Height));
    }

    public static void CompositeInto(MuteArtDocument document, Span<byte> destinationRgba)
    {
        CompositeRegionInto(document, destinationRgba, new MuteArtIntRect(0, 0, document.Width, document.Height));
    }

    public static void CompositeRegionInto(MuteArtDocument document, byte[] destinationRgba, MuteArtIntRect region)
    {
        int totalBytes = document.Width * document.Height * 4;
        if (destinationRgba.Length < totalBytes)
            throw new ArgumentException("Destination buffer is smaller than Width * Height * 4.", nameof(destinationRgba));

        var clamped = region.Clamp(document.Width, document.Height);
        if (clamped.IsEmpty)
            return;

        int regionPixels = clamped.Width * clamped.Height;
        if (regionPixels >= ParallelPixelThreshold && clamped.Height >= 16 && Environment.ProcessorCount > 1)
        {
            int stripCount = Math.Min(Environment.ProcessorCount, clamped.Height / 8);
            if (stripCount > 1)
            {
                int rowsPerStrip = (clamped.Height + stripCount - 1) / stripCount;
                Parallel.For(0, stripCount, s =>
                {
                    int yStart = clamped.Y + s * rowsPerStrip;
                    int yEnd = Math.Min(clamped.Bottom, yStart + rowsPerStrip);
                    if (yEnd > yStart)
                    {
                        var stripRect = new MuteArtIntRect(clamped.X, yStart, clamped.Width, yEnd - yStart);
                        CompositeScopeRegion(
                            document,
                            parentGroupId: -1,
                            destinationRgba.AsSpan(0, totalBytes),
                            dstStridePixels: document.Width,
                            dstIsTightRegion: false,
                            stripRect);
                    }
                });
                return;
            }
        }

        CompositeScopeRegion(
            document,
            parentGroupId: -1,
            destinationRgba.AsSpan(0, totalBytes),
            dstStridePixels: document.Width,
            dstIsTightRegion: false,
            clamped);
    }

    public static void CompositeRegionInto(MuteArtDocument document, Span<byte> destinationRgba, MuteArtIntRect region)
    {
        int totalBytes = document.Width * document.Height * 4;
        if (destinationRgba.Length < totalBytes)
            throw new ArgumentException("Destination buffer is smaller than Width * Height * 4.", nameof(destinationRgba));

        var clamped = region.Clamp(document.Width, document.Height);
        if (clamped.IsEmpty)
            return;

        CompositeScopeRegion(
            document,
            parentGroupId: -1,
            destinationRgba[..totalBytes],
            dstStridePixels: document.Width,
            dstIsTightRegion: false,
            clamped);
    }

    private static void CompositeScopeRegion(
        MuteArtDocument document,
        int parentGroupId,
        Span<byte> scopeBuffer,
        int dstStridePixels,
        bool dstIsTightRegion,
        MuteArtIntRect region)
    {
        int docWidth = document.Width;
        int docTotalBytes = docWidth * document.Height * 4;
        int regionBytes = region.Width * region.Height * 4;
        bool scopeInitialized = false;

        for (int i = 0; i < document.Layers.Count; i++)
        {
            var layer = document.Layers[i];
            if (layer.ParentGroupId != parentGroupId || !layer.IsVisible || layer.Opacity <= 0.0001f)
                continue;

            if (layer.IsGroup)
            {
                if (!scopeInitialized)
                {
                    ClearRegion(scopeBuffer, dstStridePixels, dstIsTightRegion, region);
                    scopeInitialized = true;
                }

                byte[] rentedGroupBuffer = ArrayPool<byte>.Shared.Rent(regionBytes);
                try
                {
                    Span<byte> groupComposite = rentedGroupBuffer.AsSpan(0, regionBytes);
                    CompositeScopeRegion(
                        document,
                        layer.Id,
                        groupComposite,
                        dstStridePixels: region.Width,
                        dstIsTightRegion: true,
                        region);

                    BlendRegionRows(
                        scopeBuffer,
                        dstStridePixels,
                        dstIsTightRegion,
                        groupComposite,
                        srcStridePixels: region.Width,
                        srcIsTightRegion: true,
                        region,
                        layer.Opacity,
                        layer.BlendMode,
                        clipToDestinationAlpha: layer.InheritAlpha);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rentedGroupBuffer);
                }
            }
            else
            {
                if (layer.PixelsRgba.Length < docTotalBytes)
                    continue;

                if (!scopeInitialized)
                {
                    if (!layer.InheritAlpha && layer.BlendMode == MuteArtBlendMode.Normal)
                    {
                        InitializeScopeFromFirstNormalLayer(
                            scopeBuffer,
                            dstStridePixels,
                            dstIsTightRegion,
                            layer.PixelsRgba,
                            docWidth,
                            region,
                            layer.Opacity);
                        scopeInitialized = true;
                        continue;
                    }

                    ClearRegion(scopeBuffer, dstStridePixels, dstIsTightRegion, region);
                    scopeInitialized = true;
                }

                BlendRegionRows(
                    scopeBuffer,
                    dstStridePixels,
                    dstIsTightRegion,
                    layer.PixelsRgba,
                    srcStridePixels: docWidth,
                    srcIsTightRegion: false,
                    region,
                    layer.Opacity,
                    layer.BlendMode,
                    clipToDestinationAlpha: layer.InheritAlpha);
            }
        }

        if (!scopeInitialized)
        {
            ClearRegion(scopeBuffer, dstStridePixels, dstIsTightRegion, region);
        }
    }

    private static void ClearRegion(
        Span<byte> dstBuffer,
        int dstStridePixels,
        bool dstIsTightRegion,
        MuteArtIntRect region)
    {
        if (dstIsTightRegion || (region.X == 0 && region.Width == dstStridePixels))
        {
            int startByte = dstIsTightRegion ? 0 : (region.Y * dstStridePixels * 4);
            dstBuffer.Slice(startByte, region.Width * region.Height * 4).Clear();
            return;
        }

        int rowBytes = region.Width * 4;
        for (int r = 0; r < region.Height; r++)
        {
            int dstOffset = ((region.Y + r) * dstStridePixels + region.X) * 4;
            dstBuffer.Slice(dstOffset, rowBytes).Clear();
        }
    }

    private static void InitializeScopeFromFirstNormalLayer(
        Span<byte> dstBuffer,
        int dstStridePixels,
        bool dstIsTightRegion,
        ReadOnlySpan<byte> srcFullRgba,
        int srcStridePixels,
        MuteArtIntRect region,
        float layerOpacity)
    {
        float opacity = Math.Clamp(layerOpacity, 0.0f, 1.0f);
        int opacity256 = (int)MathF.Round(opacity * 256.0f);
        if (opacity256 <= 0)
        {
            ClearRegion(dstBuffer, dstStridePixels, dstIsTightRegion, region);
            return;
        }

        int rw = region.Width;
        int rowBytes = rw * 4;

        for (int r = 0; r < region.Height; r++)
        {
            int srcOffset = ((region.Y + r) * srcStridePixels + region.X) * 4;
            int dstOffset = dstIsTightRegion
                ? (r * rw * 4)
                : (((region.Y + r) * dstStridePixels + region.X) * 4);

            ReadOnlySpan<uint> srcU32 = MemoryMarshal.Cast<byte, uint>(srcFullRgba.Slice(srcOffset, rowBytes));
            Span<uint> dstU32 = MemoryMarshal.Cast<byte, uint>(dstBuffer.Slice(dstOffset, rowBytes));

            if (opacity256 >= 256)
            {
                for (int x = 0; x < rw; x++)
                {
                    uint px = srcU32[x];
                    dstU32[x] = (px & 0xFF000000u) != 0 ? px : 0u;
                }
            }
            else
            {
                for (int x = 0; x < rw; x++)
                {
                    uint px = srcU32[x];
                    uint srcA8 = px >> 24;
                    if (srcA8 == 0)
                    {
                        dstU32[x] = 0u;
                        continue;
                    }

                    int effA = ((int)srcA8 * opacity256) >> 8;
                    dstU32[x] = effA <= 0 ? 0u : ((px & 0x00FFFFFFu) | ((uint)effA << 24));
                }
            }
        }
    }

    private static void BlendRegionRows(
        Span<byte> dstBuffer,
        int dstStridePixels,
        bool dstIsTightRegion,
        ReadOnlySpan<byte> srcBuffer,
        int srcStridePixels,
        bool srcIsTightRegion,
        MuteArtIntRect region,
        float layerOpacity,
        MuteArtBlendMode blendMode,
        bool clipToDestinationAlpha)
    {
        float opacity = Math.Clamp(layerOpacity, 0.0f, 1.0f);
        if (opacity <= 0.0001f)
            return;

        // If both source and destination rows are contiguous across the region width, blend in a single span pass.
        bool dstContiguous = dstIsTightRegion || (region.X == 0 && region.Width == dstStridePixels);
        bool srcContiguous = srcIsTightRegion || (region.X == 0 && region.Width == srcStridePixels);
        if (dstContiguous && srcContiguous)
        {
            int dstStart = dstIsTightRegion ? 0 : (region.Y * dstStridePixels * 4);
            int srcStart = srcIsTightRegion ? 0 : (region.Y * srcStridePixels * 4);
            int totalBytes = region.Width * region.Height * 4;
            BlendLayerIntoBuffer(
                dstBuffer.Slice(dstStart, totalBytes),
                srcBuffer.Slice(srcStart, totalBytes),
                region.Width,
                region.Height,
                opacity,
                blendMode,
                clipToDestinationAlpha);
            return;
        }

        int rowBytes = region.Width * 4;
        for (int r = 0; r < region.Height; r++)
        {
            int dstOffset = dstIsTightRegion
                ? (r * rowBytes)
                : (((region.Y + r) * dstStridePixels + region.X) * 4);
            int srcOffset = srcIsTightRegion
                ? (r * rowBytes)
                : (((region.Y + r) * srcStridePixels + region.X) * 4);

            BlendLayerIntoBuffer(
                dstBuffer.Slice(dstOffset, rowBytes),
                srcBuffer.Slice(srcOffset, rowBytes),
                region.Width,
                1,
                opacity,
                blendMode,
                clipToDestinationAlpha);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Div255(int v)
    {
        int t = v + 128;
        return (t + (t >> 8)) >> 8;
    }

    public static void BlendLayerIntoBuffer(
        Span<byte> dstRgba,
        ReadOnlySpan<byte> srcRgba,
        int width,
        int height,
        float layerOpacity,
        MuteArtBlendMode blendMode,
        bool clipToDestinationAlpha)
    {
        float opacity = Math.Clamp(layerOpacity, 0.0f, 1.0f);
        if (opacity <= 0.0001f)
            return;

        int pixelCount = width * height;
        int opacity256 = (int)MathF.Round(opacity * 256.0f);

        // Fast integer path for Normal blend mode (covers >95% of layers and strokes)
        if (blendMode == MuteArtBlendMode.Normal)
        {
            ReadOnlySpan<uint> srcU32 = MemoryMarshal.Cast<byte, uint>(srcRgba.Slice(0, pixelCount * 4));
            Span<uint> dstU32 = MemoryMarshal.Cast<byte, uint>(dstRgba.Slice(0, pixelCount * 4));

            if (!clipToDestinationAlpha)
            {
                for (int p = 0; p < pixelCount; p++)
                {
                    uint srcPx = srcU32[p];
                    int srcA8 = (int)(srcPx >> 24);
                    if (srcA8 == 0)
                        continue;

                    int effA = (srcA8 * opacity256) >> 8;
                    if (effA <= 0)
                        continue;

                    if (effA >= 255)
                    {
                        dstU32[p] = srcPx | 0xFF000000u;
                        continue;
                    }

                    uint dstPx = dstU32[p];
                    int dstA8 = (int)(dstPx >> 24);
                    if (dstA8 == 255)
                    {
                        int invA = 255 - effA;
                        int outR = Div255(((int)(srcPx & 0xFFu)) * effA + ((int)(dstPx & 0xFFu)) * invA);
                        int outG = Div255(((int)((srcPx >> 8) & 0xFFu)) * effA + ((int)((dstPx >> 8) & 0xFFu)) * invA);
                        int outB = Div255(((int)((srcPx >> 16) & 0xFFu)) * effA + ((int)((dstPx >> 16) & 0xFFu)) * invA);
                        dstU32[p] = (uint)(outR | (outG << 8) | (outB << 16) | 0xFF000000u);
                        continue;
                    }

                    if (dstA8 == 0)
                    {
                        dstU32[p] = (srcPx & 0x00FFFFFFu) | ((uint)effA << 24);
                        continue;
                    }

                    int invSrcA = 255 - effA;
                    int outA255 = effA * 255 + dstA8 * invSrcA;
                    int outA = Div255(outA255);
                    if (outA <= 0)
                    {
                        dstU32[p] = 0u;
                    }
                    else
                    {
                        int srcW = effA * 255;
                        int dstW = dstA8 * invSrcA;
                        int half = outA255 >> 1;
                        int outR = (((int)(srcPx & 0xFFu)) * srcW + ((int)(dstPx & 0xFFu)) * dstW + half) / outA255;
                        int outG = (((int)((srcPx >> 8) & 0xFFu)) * srcW + ((int)((dstPx >> 8) & 0xFFu)) * dstW + half) / outA255;
                        int outB = (((int)((srcPx >> 16) & 0xFFu)) * srcW + ((int)((dstPx >> 16) & 0xFFu)) * dstW + half) / outA255;
                        dstU32[p] = (uint)(outR | (outG << 8) | (outB << 16) | (Math.Min(255, outA) << 24));
                    }
                }
            }
            else
            {
                for (int p = 0; p < pixelCount; p++)
                {
                    uint srcPx = srcU32[p];
                    int srcA8 = (int)(srcPx >> 24);
                    if (srcA8 == 0)
                        continue;

                    uint dstPx = dstU32[p];
                    int dstA8 = (int)(dstPx >> 24);
                    if (dstA8 == 0)
                        continue;

                    int effA = (srcA8 * opacity256) >> 8;
                    if (effA <= 0)
                        continue;

                    if (effA >= 255)
                    {
                        dstU32[p] = (srcPx & 0x00FFFFFFu) | (dstPx & 0xFF000000u);
                        continue;
                    }

                    int invA = 255 - effA;
                    int outR = Div255(((int)(srcPx & 0xFFu)) * effA + ((int)(dstPx & 0xFFu)) * invA);
                    int outG = Div255(((int)((srcPx >> 8) & 0xFFu)) * effA + ((int)((dstPx >> 8) & 0xFFu)) * invA);
                    int outB = Div255(((int)((srcPx >> 16) & 0xFFu)) * effA + ((int)((dstPx >> 16) & 0xFFu)) * invA);
                    dstU32[p] = (uint)(outR | (outG << 8) | (outB << 16)) | (dstPx & 0xFF000000u);
                }
            }
            return;
        }

        for (int p = 0; p < pixelCount; p++)
        {
            int idx = p * 4;
            byte srcA8 = srcRgba[idx + 3];
            if (srcA8 == 0)
                continue;

            byte dstA8 = dstRgba[idx + 3];
            if (clipToDestinationAlpha && dstA8 == 0)
                continue;

            float srcA = (srcA8 / 255.0f) * opacity;
            if (srcA <= 0.0001f)
                continue;

            float dstA = dstA8 / 255.0f;

            float sr = srcRgba[idx] / 255.0f;
            float sg = srcRgba[idx + 1] / 255.0f;
            float sb = srcRgba[idx + 2] / 255.0f;

            float dr = dstRgba[idx] / 255.0f;
            float dg = dstRgba[idx + 1] / 255.0f;
            float db = dstRgba[idx + 2] / 255.0f;

            float br = sr;
            float bg = sg;
            float bb = sb;

            if (dstA > 0.0001f && blendMode != MuteArtBlendMode.Normal)
            {
                switch (blendMode)
                {
                    case MuteArtBlendMode.Multiply:
                        br = dr * sr;
                        bg = dg * sg;
                        bb = db * sb;
                        break;
                    case MuteArtBlendMode.Screen:
                        br = 1.0f - (1.0f - dr) * (1.0f - sr);
                        bg = 1.0f - (1.0f - dg) * (1.0f - sg);
                        bb = 1.0f - (1.0f - db) * (1.0f - sb);
                        break;
                    case MuteArtBlendMode.Overlay:
                        br = dr < 0.5f ? (2.0f * dr * sr) : (1.0f - 2.0f * (1.0f - dr) * (1.0f - sr));
                        bg = dg < 0.5f ? (2.0f * dg * sg) : (1.0f - 2.0f * (1.0f - dg) * (1.0f - sg));
                        bb = db < 0.5f ? (2.0f * db * sb) : (1.0f - 2.0f * (1.0f - db) * (1.0f - sb));
                        break;
                    case MuteArtBlendMode.Add:
                        br = MathF.Min(1.0f, dr + sr);
                        bg = MathF.Min(1.0f, dg + sg);
                        bb = MathF.Min(1.0f, db + sb);
                        break;
                }
            }

            if (clipToDestinationAlpha)
            {
                // Alpha inheritance (Krita [a] clipping mask): destination alpha stays locked to dstA,
                // while RGB blends using srcA directly over dst RGB.
                float outR = br * srcA + dr * (1.0f - srcA);
                float outG = bg * srcA + dg * (1.0f - srcA);
                float outB = bb * srcA + db * (1.0f - srcA);

                dstRgba[idx] = (byte)Math.Clamp((int)MathF.Round(outR * 255.0f), 0, 255);
                dstRgba[idx + 1] = (byte)Math.Clamp((int)MathF.Round(outG * 255.0f), 0, 255);
                dstRgba[idx + 2] = (byte)Math.Clamp((int)MathF.Round(outB * 255.0f), 0, 255);
                // dstRgba[idx + 3] remains dstA8
            }
            else
            {
                float outA = srcA + dstA * (1.0f - srcA);
                if (outA <= 0.0001f)
                {
                    dstRgba[idx] = 0;
                    dstRgba[idx + 1] = 0;
                    dstRgba[idx + 2] = 0;
                    dstRgba[idx + 3] = 0;
                }
                else
                {
                    // Porter-Duff source-over with blend mode mix
                    float mixedR = (1.0f - dstA) * sr + dstA * br;
                    float mixedG = (1.0f - dstA) * sg + dstA * bg;
                    float mixedB = (1.0f - dstA) * sb + dstA * bb;

                    float outR = (mixedR * srcA + dr * dstA * (1.0f - srcA)) / outA;
                    float outG = (mixedG * srcA + dg * dstA * (1.0f - srcA)) / outA;
                    float outB = (mixedB * srcA + db * dstA * (1.0f - srcA)) / outA;

                    dstRgba[idx] = (byte)Math.Clamp((int)MathF.Round(outR * 255.0f), 0, 255);
                    dstRgba[idx + 1] = (byte)Math.Clamp((int)MathF.Round(outG * 255.0f), 0, 255);
                    dstRgba[idx + 2] = (byte)Math.Clamp((int)MathF.Round(outB * 255.0f), 0, 255);
                    dstRgba[idx + 3] = (byte)Math.Clamp((int)MathF.Round(outA * 255.0f), 0, 255);
                }
            }
        }
    }
}
