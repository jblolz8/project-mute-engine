using System.Runtime.CompilerServices;
using Brutal.Numerics;

namespace MuteEngine.Core.Art;

/// <summary>
/// Deterministic, self-contained 8-bit alpha tip masks (48x48) and seamless tileable paper/canvas
/// grain patterns (64x64) for <see cref="MuteArtRasterizer"/>. Zero runtime file I/O.
/// </summary>
public static class MuteBrushMasks
{
    public const int TipMaskSize = 48;
    public const int GrainSize = 64;
    private const int GrainWrapMask = GrainSize - 1;

    private static readonly byte[] SoftBristleTip = BuildSoftBristleClusterTip();
    private static readonly byte[] FlatBristleTip = BuildFlatBristleTip();
    private static readonly byte[] ChalkDryTip = BuildChalkDryTip();
    private static readonly byte[] SpongeCellsTip = BuildSpongeCellsTip();
    private static readonly byte[] SplatterSpecklesTip = BuildSplatterSpecklesTip();

    private static readonly byte[] FinePaperGrain = BuildFinePaperGrain();
    private static readonly byte[] TorchonPaperGrain = BuildTorchonPaperGrain();
    private static readonly byte[] DottedSketchGrain = BuildDottedSketchGrain();
    private static readonly byte[] CanvasWeaveGrain = BuildCanvasWeaveGrain();
    private static readonly byte[] RockMineralGrain = BuildRockGrain();

    public static ReadOnlySpan<byte> GetTipMaskBytes(MuteBrushTipMaskKind kind) => kind switch
    {
        MuteBrushTipMaskKind.SoftBristleCluster => SoftBristleTip,
        MuteBrushTipMaskKind.FlatBristle => FlatBristleTip,
        MuteBrushTipMaskKind.ChalkDry => ChalkDryTip,
        MuteBrushTipMaskKind.SpongeCells => SpongeCellsTip,
        MuteBrushTipMaskKind.SplatterSpeckles => SplatterSpecklesTip,
        _ => ReadOnlySpan<byte>.Empty
    };

    public static ReadOnlySpan<byte> GetGrainBytes(MuteBrushGrainKind kind) => kind switch
    {
        MuteBrushGrainKind.FinePaper => FinePaperGrain,
        MuteBrushGrainKind.TorchonPaper => TorchonPaperGrain,
        MuteBrushGrainKind.DottedSketch => DottedSketchGrain,
        MuteBrushGrainKind.CanvasWeave => CanvasWeaveGrain,
        MuteBrushGrainKind.RockGrain => RockMineralGrain,
        _ => ReadOnlySpan<byte>.Empty
    };

    /// <summary>
    /// Bilinearly samples a 48x48 brush tip alpha mask for normalized tip coordinates <paramref name="u"/>, <paramref name="v"/> in [-1, +1].
    /// Returns coverage in [0, 1].
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SampleTipAlpha(MuteBrushTipMaskKind kind, float u, float v)
    {
        if (u * u + v * v >= 1.0f)
            return 0.0f;

        ReadOnlySpan<byte> mask = GetTipMaskBytes(kind);
        if (mask.IsEmpty)
            return 1.0f;

        float fx = (u * 0.5f + 0.5f) * (TipMaskSize - 1);
        float fy = (v * 0.5f + 0.5f) * (TipMaskSize - 1);

        int x0 = Math.Clamp((int)MathF.Floor(fx), 0, TipMaskSize - 1);
        int y0 = Math.Clamp((int)MathF.Floor(fy), 0, TipMaskSize - 1);
        int x1 = Math.Min(TipMaskSize - 1, x0 + 1);
        int y1 = Math.Min(TipMaskSize - 1, y0 + 1);

        float tx = fx - x0;
        float ty = fy - y0;

        int row0 = y0 * TipMaskSize;
        int row1 = y1 * TipMaskSize;

        float a00 = mask[row0 + x0];
        float a10 = mask[row0 + x1];
        float a01 = mask[row1 + x0];
        float a11 = mask[row1 + x1];

        float top = a00 + (a10 - a00) * tx;
        float bot = a01 + (a11 - a01) * tx;
        return (top + (bot - top) * ty) * (1.0f / 255.0f);
    }

    public readonly struct MutePreparedGrainSampler
    {
        private readonly byte[]? _grain;
        public readonly float InvScale;
        public readonly float OffsetX;
        public readonly float OffsetY;
        public readonly float BaseTerm;
        public readonly float EffStrength;
        public readonly float Cutoff;
        public readonly float InvDenom;
        public bool IsActive => _grain != null;

        public MutePreparedGrainSampler(
            byte[]? grain,
            float invScale,
            float offsetX,
            float offsetY,
            float effStrength,
            float cutoff,
            float invDenom)
        {
            _grain = grain;
            InvScale = invScale;
            OffsetX = offsetX;
            OffsetY = offsetY;
            BaseTerm = 1.0f - effStrength;
            EffStrength = effStrength;
            Cutoff = cutoff;
            InvDenom = invDenom;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void PrepareRow(float canvasY, out int row0, out int row1, out float ty)
        {
            float gy = canvasY * InvScale + OffsetY;
            int iy = (int)MathF.Floor(gy);
            ty = gy - iy;
            row0 = (iy & GrainWrapMask) * GrainSize;
            row1 = ((iy + 1) & GrainWrapMask) * GrainSize;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float SampleRowPixel(float canvasX, int row0, int row1, float ty)
        {
            byte[] grain = _grain!;
            float gx = canvasX * InvScale + OffsetX;
            int ix = (int)MathF.Floor(gx);
            float tx = gx - ix;

            int x0 = ix & GrainWrapMask;
            int x1 = (ix + 1) & GrainWrapMask;

            float g00 = grain[row0 + x0];
            float g10 = grain[row0 + x1];
            float g01 = grain[row1 + x0];
            float g11 = grain[row1 + x1];

            float top = g00 + (g10 - g00) * tx;
            float bot = g01 + (g11 - g01) * tx;
            float grainVal = (top + (bot - top) * ty) * (1.0f / 255.0f);

            float tooth = Math.Clamp((grainVal - Cutoff) * InvDenom, 0.0f, 1.0f);
            return BaseTerm + EffStrength * tooth;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MutePreparedGrainSampler PrepareGrainSampler(
        MuteBrushGrainKind kind,
        float scale,
        float offsetX,
        float offsetY,
        float strength,
        float pressure,
        bool pressureTooth)
    {
        if (kind == MuteBrushGrainKind.None || strength <= 0.001f)
            return default;

        byte[]? grain = GetGrainArray(kind);
        if (grain == null)
            return default;

        float effStrength = Math.Clamp(strength, 0.0f, 1.0f);
        if (pressureTooth)
        {
            float p = Math.Clamp(pressure, 0.0f, 1.0f);
            // Light pressure catches high ridges only; firm pressure fills paper valleys smoothly.
            effStrength = Math.Clamp(effStrength * (1.28f - 0.88f * p * p), 0.0f, 1.0f);
        }

        if (effStrength <= 0.001f)
            return default;

        float invScale = 1.0f / Math.Clamp(scale, 0.15f, 8.0f);
        float cutoff = effStrength * 0.62f;
        float denom = MathF.Max(0.16f, 1.0f - effStrength * 0.55f);
        return new MutePreparedGrainSampler(grain, invScale, offsetX, offsetY, effStrength, cutoff, 1.0f / denom);
    }

    private static byte[]? GetGrainArray(MuteBrushGrainKind kind) => kind switch
    {
        MuteBrushGrainKind.FinePaper => FinePaperGrain,
        MuteBrushGrainKind.TorchonPaper => TorchonPaperGrain,
        MuteBrushGrainKind.DottedSketch => DottedSketchGrain,
        MuteBrushGrainKind.CanvasWeave => CanvasWeaveGrain,
        MuteBrushGrainKind.RockGrain => RockMineralGrain,
        _ => null
    };

    /// <summary>
    /// Samples seamless tileable paper/canvas grain and computes the resulting dab alpha multiplier in [0, 1].
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float EvaluateGrainMultiplier(
        MuteBrushGrainKind kind,
        float canvasX,
        float canvasY,
        float scale,
        float offsetX,
        float offsetY,
        float strength,
        float pressure,
        bool pressureTooth)
    {
        var sampler = PrepareGrainSampler(kind, scale, offsetX, offsetY, strength, pressure, pressureTooth);
        if (!sampler.IsActive)
            return 1.0f;

        sampler.PrepareRow(canvasY, out int row0, out int row1, out float ty);
        return sampler.SampleRowPixel(canvasX, row0, row1, ty);
    }

    private static byte[] BuildSoftBristleClusterTip()
    {
        var buf = new byte[TipMaskSize * TipMaskSize];
        const int bristleCount = 34;
        Span<float3> bristles = stackalloc float3[bristleCount];

        // Deterministic organic distribution of fine bristles (x, y, radius)
        for (int i = 0; i < bristleCount; i++)
        {
            uint seed = (uint)(i * 747796405u + 2891336453u);
            float t = (i + 0.5f) / bristleCount;
            float r = MathF.Sqrt(t) * 0.78f;
            float angle = i * 2.3999632f + MuteArtColor.HashToBipolarFloat(seed) * 0.22f; // Golden angle + jitter
            float bx = MathF.Cos(angle) * r;
            float by = MathF.Sin(angle) * r;
            float rad = 0.13f + (1.0f - t) * 0.11f + MuteArtColor.HashToUnitFloat(seed ^ 0xA5A5u) * 0.05f;
            bristles[i] = new float3(bx, by, rad);
        }

        for (int y = 0; y < TipMaskSize; y++)
        {
            float ny = ((y + 0.5f) / TipMaskSize) * 2.0f - 1.0f;
            for (int x = 0; x < TipMaskSize; x++)
            {
                float nx = ((x + 0.5f) / TipMaskSize) * 2.0f - 1.0f;
                float dist = MathF.Sqrt(nx * nx + ny * ny);
                if (dist >= 0.96f)
                    continue;

                float accum = 0.0f;
                for (int b = 0; b < bristleCount; b++)
                {
                    float dx = nx - bristles[b].X;
                    float dy = ny - bristles[b].Y;
                    float d = MathF.Sqrt(dx * dx + dy * dy) / bristles[b].Z;
                    if (d < 1.0f)
                    {
                        float s = 1.0f - d;
                        accum = 1.0f - (1.0f - accum) * (1.0f - s * s * 0.82f);
                    }
                }

                float rimFade = SmoothStep(0.96f, 0.70f, dist);
                buf[y * TipMaskSize + x] = ToByte(accum * rimFade);
            }
        }
        return buf;
    }

    private static byte[] BuildFlatBristleTip()
    {
        // Chisel rake oriented so u (X) is along stroke travel and v (Y) is across the flat chisel width
        var buf = new byte[TipMaskSize * TipMaskSize];
        const int teeth = 11;
        Span<float> toothCenterV = stackalloc float[teeth];
        Span<float> toothHalfW = stackalloc float[teeth];
        Span<float> toothLenU = stackalloc float[teeth];
        Span<float> toothStrength = stackalloc float[teeth];

        for (int i = 0; i < teeth; i++)
        {
            uint seed = (uint)(i * 1597334677u + 3812015801u);
            float baseV = -0.80f + (1.60f * i) / (teeth - 1);
            toothCenterV[i] = baseV + MuteArtColor.HashToBipolarFloat(seed) * 0.035f;
            toothHalfW[i] = 0.055f + MuteArtColor.HashToUnitFloat(seed ^ 0x11u) * 0.045f;
            toothLenU[i] = 0.62f + MuteArtColor.HashToUnitFloat(seed ^ 0x22u) * 0.26f;
            toothStrength[i] = 0.78f + MuteArtColor.HashToUnitFloat(seed ^ 0x33u) * 0.22f;
        }

        for (int y = 0; y < TipMaskSize; y++)
        {
            float v = ((y + 0.5f) / TipMaskSize) * 2.0f - 1.0f;
            for (int x = 0; x < TipMaskSize; x++)
            {
                float u = ((x + 0.5f) / TipMaskSize) * 2.0f - 1.0f;
                float r = MathF.Sqrt(u * u + v * v);
                if (r >= 0.96f)
                    continue;

                float val = 0.0f;
                for (int t = 0; t < teeth; t++)
                {
                    float dv = MathF.Abs(v - toothCenterV[t]) / toothHalfW[t];
                    if (dv >= 1.25f)
                        continue;

                    float across = SmoothStep(1.25f, 0.20f, dv);
                    float along = SmoothStep(toothLenU[t], toothLenU[t] * 0.35f, MathF.Abs(u));
                    val = MathF.Max(val, across * along * toothStrength[t]);
                }

                float rim = SmoothStep(0.96f, 0.80f, r);
                buf[y * TipMaskSize + x] = ToByte(val * rim);
            }
        }
        return buf;
    }

    private static byte[] BuildChalkDryTip()
    {
        var buf = new byte[TipMaskSize * TipMaskSize];
        for (int y = 0; y < TipMaskSize; y++)
        {
            float ny = ((y + 0.5f) / TipMaskSize) * 2.0f - 1.0f;
            for (int x = 0; x < TipMaskSize; x++)
            {
                float nx = ((x + 0.5f) / TipMaskSize) * 2.0f - 1.0f;
                float r = MathF.Sqrt(nx * nx + ny * ny);
                if (r >= 0.96f)
                    continue;

                float n1 = PeriodicValueNoise((x + 5) * 0.28f, (y + 11) * 0.28f, 16, 0x1234u);
                float n2 = PeriodicValueNoise((x + 17) * 0.62f, (y + 3) * 0.62f, 32, 0x5678u);
                float n3 = PeriodicValueNoise(x * 1.15f, y * 1.15f, 64, 0x9ABCu);
                float rough = n1 * 0.50f + n2 * 0.32f + n3 * 0.18f;

                // Irregular craggy silhouette + pitted interior tooth
                float edgeRadius = 0.64f + (n1 - 0.5f) * 0.34f + (n2 - 0.5f) * 0.16f;
                float silhouette = SmoothStep(edgeRadius + 0.12f, edgeRadius - 0.10f, r);
                float interior = Math.Clamp(0.45f + rough * 0.78f, 0.0f, 1.0f);
                float rimGuard = SmoothStep(0.96f, 0.82f, r);
                buf[y * TipMaskSize + x] = ToByte(silhouette * interior * rimGuard);
            }
        }
        return buf;
    }

    private static byte[] BuildSpongeCellsTip()
    {
        var buf = new byte[TipMaskSize * TipMaskSize];
        for (int y = 0; y < TipMaskSize; y++)
        {
            float ny = ((y + 0.5f) / TipMaskSize) * 2.0f - 1.0f;
            for (int x = 0; x < TipMaskSize; x++)
            {
                float nx = ((x + 0.5f) / TipMaskSize) * 2.0f - 1.0f;
                float r = MathF.Sqrt(nx * nx + ny * ny);
                if (r >= 0.96f)
                    continue;

                float cellA = PeriodicCellular(x * (7.0f / TipMaskSize), y * (7.0f / TipMaskSize), 7, 0xCAFEu);
                float cellB = PeriodicCellular(x * (13.0f / TipMaskSize), y * (13.0f / TipMaskSize), 13, 0xBEEFu);
                float fbm = PeriodicValueNoise(x * 0.35f, y * 0.35f, 16, 0x7777u);

                // Sponge ridges live along cellular walls with porous holes inside cells
                float ridgeA = SmoothStep(0.18f, 0.52f, cellA);
                float ridgeB = SmoothStep(0.14f, 0.48f, cellB);
                float sponge = Math.Clamp(ridgeA * 0.68f + ridgeB * 0.42f + (fbm - 0.4f) * 0.25f, 0.0f, 1.0f);

                float edge = SmoothStep(0.95f, 0.55f + (fbm - 0.5f) * 0.25f, r);
                buf[y * TipMaskSize + x] = ToByte(sponge * edge);
            }
        }
        return buf;
    }

    private static byte[] BuildSplatterSpecklesTip()
    {
        var buf = new byte[TipMaskSize * TipMaskSize];
        const int dropCount = 19;
        Span<float3> drops = stackalloc float3[dropCount];
        Span<float> dropAlpha = stackalloc float[dropCount];

        // Ensure a few crisp central droplets plus varied outer satellite speckles
        drops[0] = new float3(0.02f, -0.03f, 0.14f);
        dropAlpha[0] = 1.0f;

        for (int i = 1; i < dropCount; i++)
        {
            uint seed = (uint)(i * 2246822519u + 3266489917u);
            float dist = 0.18f + MathF.Sqrt((i - 0.5f) / (dropCount - 1)) * 0.64f;
            float ang = i * 2.3999632f + MuteArtColor.HashToBipolarFloat(seed) * 0.45f;
            float rad = 0.055f + MuteArtColor.HashToUnitFloat(seed ^ 0x55u) * 0.095f;
            drops[i] = new float3(MathF.Cos(ang) * dist, MathF.Sin(ang) * dist, rad);
            dropAlpha[i] = 0.65f + MuteArtColor.HashToUnitFloat(seed ^ 0x99u) * 0.35f;
        }

        for (int y = 0; y < TipMaskSize; y++)
        {
            float ny = ((y + 0.5f) / TipMaskSize) * 2.0f - 1.0f;
            for (int x = 0; x < TipMaskSize; x++)
            {
                float nx = ((x + 0.5f) / TipMaskSize) * 2.0f - 1.0f;
                if (nx * nx + ny * ny >= 0.96f * 0.96f)
                    continue;

                float val = 0.0f;
                for (int d = 0; d < dropCount; d++)
                {
                    float dx = nx - drops[d].X;
                    float dy = ny - drops[d].Y;
                    float distNorm = MathF.Sqrt(dx * dx + dy * dy) / drops[d].Z;
                    if (distNorm < 1.0f)
                    {
                        float cov = SmoothStep(1.0f, 0.45f, distNorm) * dropAlpha[d];
                        if (cov > val)
                            val = cov;
                    }
                }
                buf[y * TipMaskSize + x] = ToByte(val);
            }
        }
        return buf;
    }

    private static byte[] BuildFinePaperGrain()
    {
        var buf = new byte[GrainSize * GrainSize];
        for (int y = 0; y < GrainSize; y++)
        {
            for (int x = 0; x < GrainSize; x++)
            {
                float n1 = PeriodicValueNoise(x * 0.5f, y * 0.5f, 32, 0x1010u);
                float n2 = PeriodicValueNoise(x * 1.0f, y * 1.0f, 64, 0x2020u);
                float fiber = MuteArtColor.HashToUnitFloat((uint)(x * 73856093 ^ y * 19349663 ^ 0x3030));
                float v = n1 * 0.42f + n2 * 0.38f + fiber * 0.20f;
                buf[y * GrainSize + x] = ToByte(Math.Clamp(0.18f + v * 0.78f, 0.0f, 1.0f));
            }
        }
        return buf;
    }

    private static byte[] BuildTorchonPaperGrain()
    {
        var buf = new byte[GrainSize * GrainSize];
        for (int y = 0; y < GrainSize; y++)
        {
            for (int x = 0; x < GrainSize; x++)
            {
                // Cold-press watercolor/graphite Torchon bumps (inverted cellular distance + fine fiber)
                float cell = 1.0f - PeriodicCellular(x * (10.0f / GrainSize), y * (10.0f / GrainSize), 10, 0x4040u);
                float med = PeriodicValueNoise(x * 0.25f, y * 0.25f, 16, 0x5050u);
                float fine = PeriodicValueNoise(x * 0.5f, y * 0.5f, 32, 0x6060u);
                float v = cell * 0.55f + med * 0.28f + fine * 0.17f;
                buf[y * GrainSize + x] = ToByte(Math.Clamp(0.12f + v * 0.85f, 0.0f, 1.0f));
            }
        }
        return buf;
    }

    private static byte[] BuildDottedSketchGrain()
    {
        var buf = new byte[GrainSize * GrainSize];
        for (int y = 0; y < GrainSize; y++)
        {
            for (int x = 0; x < GrainSize; x++)
            {
                // Stippled sketchbook tooth (staggered dot ridges + organic jitter)
                float cell = 1.0f - PeriodicCellular(x * (16.0f / GrainSize), y * (16.0f / GrainSize), 16, 0x7070u);
                float sharpDot = SmoothStep(0.25f, 0.78f, cell);
                float fine = PeriodicValueNoise(x * 0.5f, y * 0.5f, 32, 0x8080u);
                float v = sharpDot * 0.72f + fine * 0.28f;
                buf[y * GrainSize + x] = ToByte(Math.Clamp(0.10f + v * 0.88f, 0.0f, 1.0f));
            }
        }
        return buf;
    }

    private static byte[] BuildCanvasWeaveGrain()
    {
        var buf = new byte[GrainSize * GrainSize];
        for (int y = 0; y < GrainSize; y++)
        {
            for (int x = 0; x < GrainSize; x++)
            {
                // Seamless 8px-period linen warp/weft canvas threads + organic fiber irregularity
                float warp = 0.5f + 0.5f * MathF.Cos((x * MathF.Tau) / 4.0f);
                float weft = 0.5f + 0.5f * MathF.Cos((y * MathF.Tau) / 4.0f);
                int phase = ((x / 4) + (y / 4)) & 1;
                float weave = phase == 0
                    ? (warp * 0.72f + weft * 0.28f)
                    : (weft * 0.72f + warp * 0.28f);

                float rough = PeriodicValueNoise(x * 0.25f, y * 0.25f, 16, 0x9090u);
                float micro = PeriodicValueNoise(x * 1.0f, y * 1.0f, 64, 0xA0A0u);
                float v = weave * 0.58f + rough * 0.26f + micro * 0.16f;
                buf[y * GrainSize + x] = ToByte(Math.Clamp(0.10f + v * 0.86f, 0.0f, 1.0f));
            }
        }
        return buf;
    }

    private static byte[] BuildRockGrain()
    {
        var buf = new byte[GrainSize * GrainSize];
        for (int y = 0; y < GrainSize; y++)
        {
            for (int x = 0; x < GrainSize; x++)
            {
                float c1 = PeriodicCellular(x * (8.0f / GrainSize), y * (8.0f / GrainSize), 8, 0xB0B0u);
                float c2 = PeriodicCellular(x * (16.0f / GrainSize), y * (16.0f / GrainSize), 16, 0xC0C0u);
                float fbm = PeriodicValueNoise(x * 0.5f, y * 0.5f, 32, 0xD0D0u);
                float crag = SmoothStep(0.10f, 0.58f, c1) * 0.55f + (1.0f - c2) * 0.25f + fbm * 0.20f;
                buf[y * GrainSize + x] = ToByte(Math.Clamp(0.08f + crag * 0.88f, 0.0f, 1.0f));
            }
        }
        return buf;
    }

    private static float PeriodicValueNoise(float x, float y, int period, uint seed)
    {
        int ix = (int)MathF.Floor(x);
        int iy = (int)MathF.Floor(y);
        float fx = x - ix;
        float fy = y - iy;

        float ux = fx * fx * (3.0f - 2.0f * fx);
        float uy = fy * fy * (3.0f - 2.0f * fy);

        int x0 = ((ix % period) + period) % period;
        int y0 = ((iy % period) + period) % period;
        int x1 = (x0 + 1) % period;
        int y1 = (y0 + 1) % period;

        float v00 = LatticeHash(x0, y0, seed);
        float v10 = LatticeHash(x1, y0, seed);
        float v01 = LatticeHash(x0, y1, seed);
        float v11 = LatticeHash(x1, y1, seed);

        float top = v00 + (v10 - v00) * ux;
        float bot = v01 + (v11 - v01) * ux;
        return top + (bot - top) * uy;
    }

    private static float PeriodicCellular(float x, float y, int period, uint seed)
    {
        int ix = (int)MathF.Floor(x);
        int iy = (int)MathF.Floor(y);
        float minDistSq = 8.0f;

        for (int oy = -1; oy <= 1; oy++)
        {
            for (int ox = -1; ox <= 1; ox++)
            {
                int cx = ix + ox;
                int cy = iy + oy;
                int wx = ((cx % period) + period) % period;
                int wy = ((cy % period) + period) % period;

                float px = cx + 0.15f + LatticeHash(wx, wy, seed ^ 0x1357u) * 0.70f;
                float py = cy + 0.15f + LatticeHash(wx, wy, seed ^ 0x2468u) * 0.70f;
                float dx = x - px;
                float dy = y - py;
                float dSq = dx * dx + dy * dy;
                if (dSq < minDistSq)
                    minDistSq = dSq;
            }
        }

        return Math.Clamp(MathF.Sqrt(minDistSq), 0.0f, 1.0f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float LatticeHash(int x, int y, uint seed)
    {
        uint h = (uint)(x * 374761393) ^ (uint)(y * 668265263) ^ seed;
        return MuteArtColor.HashToUnitFloat(h);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float SmoothStep(float edge0, float edge1, float x)
    {
        if (MathF.Abs(edge1 - edge0) < 1e-6f)
            return x >= edge1 ? 1.0f : 0.0f;

        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0f, 1.0f);
        return t * t * (3.0f - 2.0f * t);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ToByte(float v) =>
        (byte)Math.Clamp((int)MathF.Round(v * 255.0f), 0, 255);
}
