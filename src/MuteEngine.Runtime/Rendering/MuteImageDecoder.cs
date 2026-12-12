using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;

namespace MuteEngine.Runtime.Rendering;

public readonly record struct MuteMipLevel(byte[] Rgba, int Width, int Height);

public readonly record struct MuteAnimationFrame(byte[] Rgba, int DelayMs);

public sealed class MuteDecodedImage
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required MuteAnimationFrame[] Frames { get; init; }
    public required int[] CumulativeEndMs { get; init; }
    public required int TotalDurationMs { get; init; }

    public bool IsAnimated => Frames.Length > 1 && TotalDurationMs > 0;

    public int GetFrameIndexAt(long elapsedMs)
    {
        if (!IsAnimated)
            return 0;

        int loopTimeMs = (int)(((elapsedMs % TotalDurationMs) + TotalDurationMs) % TotalDurationMs);
        int idx = Array.BinarySearch(CumulativeEndMs, loopTimeMs);
        if (idx >= 0)
        {
            while (idx < CumulativeEndMs.Length && CumulativeEndMs[idx] <= loopTimeMs)
                idx++;
        }
        else
        {
            idx = ~idx;
        }

        return Math.Clamp(idx, 0, Frames.Length - 1);
    }
}

public static unsafe class MuteImageDecoder
{
    /// <summary>
    /// Upper bound on uncompressed RGBA animation frames cached per animated asset (256 MB).
    /// </summary>
    public const long MaxAnimationDecodedBytes = 256L * 1024 * 1024;

    private const int DefaultFrameDelayMs = 100;

    public static List<MuteMipLevel> BuildAlphaWeightedMipChain(byte[] baseRgba, int baseWidth, int baseHeight)
    {
        var levels = new List<MuteMipLevel>(12)
        {
            new(baseRgba, baseWidth, baseHeight)
        };

        int prevW = baseWidth;
        int prevH = baseHeight;
        while (prevW > 1 || prevH > 1)
        {
            int nextW = Math.Max(1, prevW >> 1);
            int nextH = Math.Max(1, prevH >> 1);
            levels.Add(new MuteMipLevel(new byte[nextW * nextH * 4], nextW, nextH));
            prevW = nextW;
            prevH = nextH;
        }

        UpdateAlphaWeightedMipChainInPlace(baseRgba, levels);
        return levels;
    }

    /// <summary>
    /// Updates <paramref name="mipChain"/> level 0 to point at <paramref name="frameRgba"/> and recomputes
    /// downsampled mip levels 1..N in-place with zero heap allocations.
    /// </summary>
    public static unsafe void UpdateAlphaWeightedMipChainInPlace(byte[] frameRgba, List<MuteMipLevel> mipChain)
    {
        if (mipChain.Count == 0)
            return;

        mipChain[0] = mipChain[0] with { Rgba = frameRgba };

        for (int level = 1; level < mipChain.Count; level++)
        {
            var prevLevel = mipChain[level - 1];
            var nextLevel = mipChain[level];
            byte[] prev = prevLevel.Rgba;
            int prevW = prevLevel.Width;
            int prevH = prevLevel.Height;
            byte[] next = nextLevel.Rgba;
            int nextW = nextLevel.Width;
            int nextH = nextLevel.Height;

            if (prevW <= 0 || prevH <= 0 || nextW <= 0 || nextH <= 0 ||
                prev.Length < prevW * prevH * 4 || next.Length < nextW * nextH * 4)
            {
                continue;
            }

            fixed (byte* pPrev = prev, pNext = next)
            {
                for (int ny = 0; ny < nextH; ny++)
                {
                    int sy0 = Math.Min(prevH - 1, ny * 2);
                    int sy1 = Math.Min(prevH - 1, sy0 + 1);
                    int row0 = sy0 * prevW * 4;
                    int row1 = sy1 * prevW * 4;
                    int dstRow = ny * nextW * 4;

                    for (int nx = 0; nx < nextW; nx++)
                    {
                        int sx0 = Math.Min(prevW - 1, nx * 2);
                        int sx1 = Math.Min(prevW - 1, sx0 + 1);

                        int i00 = row0 + sx0 * 4;
                        int i10 = row0 + sx1 * 4;
                        int i01 = row1 + sx0 * 4;
                        int i11 = row1 + sx1 * 4;

                        int a00 = pPrev[i00 + 3];
                        int a10 = pPrev[i10 + 3];
                        int a01 = pPrev[i01 + 3];
                        int a11 = pPrev[i11 + 3];
                        int sumA = a00 + a10 + a01 + a11;

                        int dst = dstRow + nx * 4;
                        if (sumA > 0)
                        {
                            int r = pPrev[i00] * a00 + pPrev[i10] * a10 + pPrev[i01] * a01 + pPrev[i11] * a11;
                            int g = pPrev[i00 + 1] * a00 + pPrev[i10 + 1] * a10 + pPrev[i01 + 1] * a01 + pPrev[i11 + 1] * a11;
                            int b = pPrev[i00 + 2] * a00 + pPrev[i10 + 2] * a10 + pPrev[i01 + 2] * a01 + pPrev[i11 + 2] * a11;
                            int halfA = sumA >> 1;

                            pNext[dst] = (byte)((r + halfA) / sumA);
                            pNext[dst + 1] = (byte)((g + halfA) / sumA);
                            pNext[dst + 2] = (byte)((b + halfA) / sumA);
                            pNext[dst + 3] = (byte)((sumA + 2) >> 2);
                        }
                        else
                        {
                            pNext[dst] = (byte)((pPrev[i00] + pPrev[i10] + pPrev[i01] + pPrev[i11] + 2) >> 2);
                            pNext[dst + 1] = (byte)((pPrev[i00 + 1] + pPrev[i10 + 1] + pPrev[i01 + 1] + pPrev[i11 + 1] + 2) >> 2);
                            pNext[dst + 2] = (byte)((pPrev[i00 + 2] + pPrev[i10 + 2] + pPrev[i01 + 2] + pPrev[i11 + 2] + 2) >> 2);
                            pNext[dst + 3] = 0;
                        }
                    }
                }
            }
        }
    }

    public static bool TryDecodeRgba32(string fullPath, out byte[] rgbaPixels, out int width, out int height)
    {
        if (TryDecodeImage(fullPath, out var decoded) && decoded.Frames.Length > 0)
        {
            rgbaPixels = decoded.Frames[0].Rgba;
            width = decoded.Width;
            height = decoded.Height;
            return true;
        }

        rgbaPixels = [];
        width = 0;
        height = 0;
        return false;
    }

    public static bool TryDecodeRgba32(Stream stream, out byte[] rgbaPixels, out int width, out int height)
    {
        if (TryDecodeImage(stream, out var decoded) && decoded.Frames.Length > 0)
        {
            rgbaPixels = decoded.Frames[0].Rgba;
            width = decoded.Width;
            height = decoded.Height;
            return true;
        }

        rgbaPixels = [];
        width = 0;
        height = 0;
        return false;
    }

    public static bool TryDecodeImage(string fullPath, out MuteDecodedImage decoded)
    {
        decoded = null!;
        LastDecodeError = null;
        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
            return false;

        try
        {
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return TryDecodeImage(fs, out decoded);
        }
        catch (Exception ex)
        {
            LastDecodeError = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    public static bool TryDecodeImage(byte[]? imageBytes, out MuteDecodedImage decoded)
    {
        decoded = null!;
        LastDecodeError = null;
        if (imageBytes == null || imageBytes.Length == 0)
            return false;

        using var ms = new MemoryStream(imageBytes, writable: false);
        return TryDecodeImage(ms, out decoded);
    }

    public static bool TryDecodeImage(ReadOnlySpan<byte> imageBytes, out MuteDecodedImage decoded)
    {
        decoded = null!;
        LastDecodeError = null;
        if (imageBytes.IsEmpty)
            return false;

        try
        {
            uint maxFrames = 1024u;
            try
            {
                var info = Image.Identify(imageBytes);
                maxFrames = ComputeMaxFramesForInfo(info);
            }
            catch
            {
                // Non-fatal: proceed directly to Image.Load with conservative frame cap
            }

            var options = new DecoderOptions { MaxFrames = maxFrames };
            using var image = Image.Load<Rgba32>(options, imageBytes);
            return TryExtractDecodedImage(image, out decoded);
        }
        catch (Exception ex)
        {
            LastDecodeError = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    public static bool TryDecodeImage(Stream? stream, out MuteDecodedImage decoded)
    {
        decoded = null!;
        LastDecodeError = null;
        if (stream == null || !stream.CanRead)
            return false;

        try
        {
            Stream decodeStream = stream;
            MemoryStream? buffered = null;
            try
            {
                if (!stream.CanSeek)
                {
                    buffered = new MemoryStream();
                    stream.CopyTo(buffered);
                    if (buffered.Length == 0)
                        return false;
                    buffered.Position = 0;
                    decodeStream = buffered;
                }

                long startPosition = decodeStream.Position;
                if (decodeStream.Length - startPosition <= 0)
                    return false;

                uint maxFrames = 1024u;
                try
                {
                    var info = Image.Identify(decodeStream);
                    maxFrames = ComputeMaxFramesForInfo(info);
                }
                catch
                {
                    // Non-fatal: proceed directly to Image.Load with conservative frame cap
                }

                decodeStream.Position = startPosition;
                var options = new DecoderOptions { MaxFrames = maxFrames };

                using var image = Image.Load<Rgba32>(options, decodeStream);
                return TryExtractDecodedImage(image, out decoded);
            }
            finally
            {
                buffered?.Dispose();
            }
        }
        catch (Exception ex)
        {
            LastDecodeError = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    public static string? LastDecodeError { get; private set; }

    private static uint ComputeMaxFramesForInfo(ImageInfo? info)
    {
        if (info is { Width: > 0, Height: > 0 })
        {
            long frameBytes = (long)info.Width * info.Height * 4L;
            if (frameBytes > 0)
            {
                return (uint)Math.Clamp(MaxAnimationDecodedBytes / frameBytes, 1L, 4096L);
            }
        }
        return 1024u;
    }

    private static bool TryExtractDecodedImage(Image<Rgba32> image, out MuteDecodedImage decoded)
    {
        decoded = null!;
        int width = image.Width;
        int height = image.Height;
        int rawFrameCount = image.Frames.Count;
        if (width <= 0 || height <= 0 || rawFrameCount <= 0)
            return false;

        long frameBytes = (long)width * height * 4L;
        int maxAllowedFrames = frameBytes > 0
            ? (int)Math.Clamp(MaxAnimationDecodedBytes / frameBytes, 1L, 4096L)
            : 1;
        int frameCount = Math.Min(rawFrameCount, maxAllowedFrames);

        if (frameCount == 1)
        {
            byte[] singleRgba = new byte[width * height * 4];
            image.Frames.RootFrame.CopyPixelDataTo(singleRgba);
            decoded = new MuteDecodedImage
            {
                Width = width,
                Height = height,
                Frames = [new MuteAnimationFrame(singleRgba, 0)],
                CumulativeEndMs = [0],
                TotalDurationMs = 0
            };
            return true;
        }

        IImageFormat? format = image.Metadata.DecodedImageFormat;
        var frames = new MuteAnimationFrame[frameCount];
        var cumulativeEndMs = new int[frameCount];
        long runningTotalMs = 0;

        for (int i = 0; i < frameCount; i++)
        {
            var srcFrame = image.Frames[i];
            byte[] rgba = new byte[width * height * 4];
            srcFrame.CopyPixelDataTo(rgba);

            int delayMs = ResolveFrameDelayMs(srcFrame.Metadata, format);
            frames[i] = new MuteAnimationFrame(rgba, delayMs);
            runningTotalMs = Math.Min(int.MaxValue, runningTotalMs + delayMs);
            cumulativeEndMs[i] = (int)runningTotalMs;
        }

        decoded = new MuteDecodedImage
        {
            Width = width,
            Height = height,
            Frames = frames,
            CumulativeEndMs = cumulativeEndMs,
            TotalDurationMs = (int)runningTotalMs
        };
        return true;
    }

    private static int ResolveFrameDelayMs(SixLabors.ImageSharp.Metadata.ImageFrameMetadata frameMetadata, IImageFormat? format)
    {
        if (format is GifFormat && frameMetadata.TryGetGifMetadata(out var gifMeta))
        {
            // GIF delays are in centiseconds (1/100s). Values <= 1 (<= 10ms) default to 100ms per browser convention.
            return gifMeta.FrameDelay <= 1 ? DefaultFrameDelayMs : gifMeta.FrameDelay * 10;
        }

        if (format is PngFormat && frameMetadata.TryGetPngMetadata(out var pngMeta))
        {
            // APNG fcTL delay is Numerator / Denominator seconds (Denominator == 0 means 100).
            uint num = pngMeta.FrameDelay.Numerator;
            uint den = pngMeta.FrameDelay.Denominator == 0 ? 100u : pngMeta.FrameDelay.Denominator;
            if (num == 0)
                return DefaultFrameDelayMs;

            int ms = (int)Math.Round(num * 1000.0 / den);
            return ms <= 10 ? DefaultFrameDelayMs : ms;
        }

        if (format is WebpFormat && frameMetadata.TryGetWebpFrameMetadata(out var webpMeta))
        {
            // WebP ANMF duration is in milliseconds. Values <= 10ms default to 100ms per Chromium/WebP convention.
            return webpMeta.FrameDelay <= 10 ? DefaultFrameDelayMs : (int)Math.Min(int.MaxValue, webpMeta.FrameDelay);
        }

        return DefaultFrameDelayMs;
    }
}
