using System.Runtime.CompilerServices;
using Brutal.Numerics;

namespace MuteEngine.Core.Art;

/// <summary>
/// Shared RGB/HSV color-space utilities and deterministic per-stroke color jitter math.
/// </summary>
public static class MuteArtColor
{
    public static float3 HsvToRgb(float h, float s, float v)
    {
        h = (h % 1.0f + 1.0f) % 1.0f;
        s = Math.Clamp(s, 0.0f, 1.0f);
        v = Math.Clamp(v, 0.0f, 1.0f);

        if (s <= 0.0001f)
            return new float3(v, v, v);

        float sector = h * 6.0f;
        int i = (int)MathF.Floor(sector) % 6;
        float f = sector - MathF.Floor(sector);

        float p = v * (1.0f - s);
        float q = v * (1.0f - s * f);
        float t = v * (1.0f - s * (1.0f - f));

        return i switch
        {
            0 => new float3(v, t, p),
            1 => new float3(q, v, p),
            2 => new float3(p, v, t),
            3 => new float3(p, q, v),
            4 => new float3(t, p, v),
            _ => new float3(v, p, q)
        };
    }

    public static void RgbToHsv(float r, float g, float b, out float h, out float s, out float v)
    {
        float max = MathF.Max(r, MathF.Max(g, b));
        float min = MathF.Min(r, MathF.Min(g, b));
        float delta = max - min;

        v = max;
        s = max > 0.0001f ? (delta / max) : 0.0f;

        if (delta <= 0.0001f)
        {
            h = 0.0f;
            return;
        }

        if (max == r)
            h = ((g - b) / delta) % 6.0f;
        else if (max == g)
            h = ((b - r) / delta) + 2.0f;
        else
            h = ((r - g) / delta) + 4.0f;

        h /= 6.0f;
        if (h < 0.0f)
            h += 1.0f;
    }

    /// <summary>
    /// Applies deterministic per-stroke Hue and Saturation jitter (Krita <c>fuzzystroke</c> style)
    /// while preserving perceptual Value.
    /// </summary>
    public static void ApplyStrokeHsvJitter(
        byte r,
        byte g,
        byte b,
        float hueJitter,
        float saturationJitter,
        uint strokeSeed,
        out byte outR,
        out byte outG,
        out byte outB)
    {
        hueJitter = Math.Clamp(hueJitter, 0.0f, 1.0f);
        saturationJitter = Math.Clamp(saturationJitter, 0.0f, 1.0f);

        if (hueJitter <= 0.0001f && saturationJitter <= 0.0001f)
        {
            outR = r;
            outG = g;
            outB = b;
            return;
        }

        RgbToHsv(r / 255.0f, g / 255.0f, b / 255.0f, out float h, out float s, out float v);

        // Two independent deterministic bipolar [-1, +1] samples derived from strokeSeed
        float uH = HashToBipolarFloat(strokeSeed ^ 0x9E3779B9u);
        float uS = HashToBipolarFloat(strokeSeed ^ 0x85EBCA6Bu);

        // If base color is completely unsaturated (pure gray/white/black), give it a deterministic base hue
        // only when saturation jitter actually pushes saturation above zero.
        if (s <= 0.0001f && saturationJitter > 0.0001f)
        {
            h = (HashToUnitFloat(strokeSeed ^ 0xC2B2AE35u));
        }

        float newH = ((h + uH * (hueJitter * 0.5f)) % 1.0f + 1.0f) % 1.0f;
        float newS = Math.Clamp(s + uS * (saturationJitter * 0.5f), 0.0f, 1.0f);
        if (s <= 0.0001f && saturationJitter <= 0.0001f)
        {
            newS = 0.0f;
        }

        float3 rgb = HsvToRgb(newH, newS, v);
        outR = (byte)Math.Clamp((int)MathF.Round(rgb.X * 255.0f), 0, 255);
        outG = (byte)Math.Clamp((int)MathF.Round(rgb.Y * 255.0f), 0, 255);
        outB = (byte)Math.Clamp((int)MathF.Round(rgb.Z * 255.0f), 0, 255);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint MixHash(uint x)
    {
        x ^= x >> 16;
        x *= 0x7FEB352Du;
        x ^= x >> 15;
        x *= 0x846CA68Bu;
        x ^= x >> 16;
        return x;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float HashToUnitFloat(uint seed)
    {
        return (MixHash(seed) & 0x00FFFFFFu) * (1.0f / 16777215.0f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float HashToBipolarFloat(uint seed)
    {
        return HashToUnitFloat(seed) * 2.0f - 1.0f;
    }
}
