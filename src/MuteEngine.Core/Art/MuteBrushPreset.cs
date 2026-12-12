using System.Text.Json.Serialization;

namespace MuteEngine.Core.Art;

public enum MuteBrushAccumulationMode
{
    BuildUp = 0,
    Wash = 1
}

public enum MuteBrushTipMaskKind
{
    None = 0,
    SoftBristleCluster = 1,
    FlatBristle = 2,
    ChalkDry = 3,
    SpongeCells = 4,
    SplatterSpeckles = 5
}

public enum MuteBrushTipRotationMode
{
    Fixed = 0,
    StrokeAngle = 1,
    Random360 = 2
}

public enum MuteBrushGrainKind
{
    None = 0,
    FinePaper = 1,
    TorchonPaper = 2,
    DottedSketch = 3,
    CanvasWeave = 4,
    RockGrain = 5
}

public static class MuteBrushPresetExtensions
{
    public static string ToDisplayName(this MuteBrushKind kind) => kind switch
    {
        MuteBrushKind.Pixel => "Pixel (Aliased)",
        MuteBrushKind.PixelPressure => "Pixel Pressure (Aliased)",
        MuteBrushKind.HardRound => "Hard Round",
        MuteBrushKind.SoftRound => "Soft Round",
        MuteBrushKind.Airbrush => "Airbrush",
        _ => kind.ToString()
    };

    public static string ToDisplayName(this MuteBrushAccumulationMode mode) => mode switch
    {
        MuteBrushAccumulationMode.Wash => "Wash (Glaze)",
        _ => "Build-Up"
    };

    public static string ToDisplayName(this MuteBrushTipMaskKind tip) => tip switch
    {
        MuteBrushTipMaskKind.None => "Analytic (Procedural)",
        MuteBrushTipMaskKind.SoftBristleCluster => "Soft Bristle Cluster",
        MuteBrushTipMaskKind.FlatBristle => "Flat Chisel Rake",
        MuteBrushTipMaskKind.ChalkDry => "Dry Chalk / Charcoal",
        MuteBrushTipMaskKind.SpongeCells => "Mottled Sponge",
        MuteBrushTipMaskKind.SplatterSpeckles => "Splatter / Speckles",
        _ => tip.ToString()
    };

    public static string ToDisplayName(this MuteBrushTipRotationMode rot) => rot switch
    {
        MuteBrushTipRotationMode.StrokeAngle => "Follow Stroke Angle",
        MuteBrushTipRotationMode.Random360 => "Random 360° Jitter",
        _ => "Fixed Angle"
    };

    public static string ToDisplayName(this MuteBrushGrainKind grain) => grain switch
    {
        MuteBrushGrainKind.None => "None",
        MuteBrushGrainKind.FinePaper => "Fine Paper",
        MuteBrushGrainKind.TorchonPaper => "Torchon Paper",
        MuteBrushGrainKind.DottedSketch => "Dotted Sketch",
        MuteBrushGrainKind.CanvasWeave => "Rough Canvas Weave",
        MuteBrushGrainKind.RockGrain => "Rock / Mineral Grain",
        _ => grain.ToString()
    };
}

public sealed class MuteBrushPreset
{
    public const string DefaultActivePresetName = "Hard Round Brush";

    public const float DefaultBrushSize = 8.0f;
    public const float MinSize = 1.0f;
    public const float MaxSize = 500.0f;
    public const float MinOpacity = 0.01f;
    public const float MaxOpacity = 1.0f;
    public const float MinFlow = 0.01f;
    public const float MaxFlow = 1.0f;
    public const float MinSpacingRatio = 0.03f;
    public const float MaxSpacingRatio = 1.0f;
    public const float DefaultSpacingRatio = 0.12f;
    public const float MinTipAspect = 0.10f;
    public const float MaxTipAspect = 1.0f;
    public const float MinTipAngleDegrees = -180.0f;
    public const float MaxTipAngleDegrees = 180.0f;
    public const float MinTipSharpness = 0.0f;
    public const float MaxTipSharpness = 1.0f;
    public const float MinScatter = 0.0f;
    public const float MaxScatter = 2.0f;
    public const float MinGrainScale = 0.15f;
    public const float MaxGrainScale = 8.0f;
    public const float MinGrainStrength = 0.0f;
    public const float MaxGrainStrength = 1.0f;
    public const float MinColorJitter = 0.0f;
    public const float MaxColorJitter = 1.0f;

    private MuteBrushKind _kind = MuteBrushKind.HardRound;
    private bool? _explicitPressureSize;
    private bool? _explicitPressureOpacity;

    public string Name { get; set; } = "Brush";

    public MuteBrushKind Kind
    {
        get => _kind;
        set => _kind = value;
    }

    public float DefaultSize { get; set; } = DefaultBrushSize;

    [JsonIgnore]
    public float Size { get; set; } = DefaultBrushSize;
    public float Opacity { get; set; } = 1.0f;
    public float Flow { get; set; } = 1.0f;
    public float SpacingRatio { get; set; } = DefaultSpacingRatio;
    public bool IsCustom { get; set; }

    public bool UsesPressureSize
    {
        get => _explicitPressureSize ?? (_kind == MuteBrushKind.PixelPressure);
        set => _explicitPressureSize = value;
    }

    public bool UsesPressureOpacity
    {
        get => _explicitPressureOpacity ?? (_kind is MuteBrushKind.SoftRound or MuteBrushKind.HardRound or MuteBrushKind.Airbrush);
        set => _explicitPressureOpacity = value;
    }

    public MuteBrushAccumulationMode AccumulationMode { get; set; } = MuteBrushAccumulationMode.BuildUp;
    public MuteBrushTipMaskKind TipMask { get; set; } = MuteBrushTipMaskKind.None;
    public float TipAspect { get; set; } = 1.0f;
    public float TipAngleDegrees { get; set; }
    public float TipSharpness { get; set; }
    public MuteBrushTipRotationMode TipRotation { get; set; } = MuteBrushTipRotationMode.Fixed;
    public float Scatter { get; set; }

    public MuteBrushGrainKind GrainKind { get; set; } = MuteBrushGrainKind.None;
    public float GrainScale { get; set; } = 1.0f;
    public float GrainStrength { get; set; }
    public bool GrainRandomOffset { get; set; } = true;
    public bool GrainPressureTooth { get; set; }

    public float HueJitter { get; set; }
    public float SaturationJitter { get; set; }

    public void Sanitize(string fallbackName = "Brush", bool syncSizeToDefault = false)
    {
        Name = string.IsNullOrWhiteSpace(Name) ? fallbackName : Name.Trim();
        if (!Enum.IsDefined(Kind))
            Kind = MuteBrushKind.HardRound;
        if (!Enum.IsDefined(AccumulationMode))
            AccumulationMode = MuteBrushAccumulationMode.BuildUp;
        if (!Enum.IsDefined(TipMask))
            TipMask = MuteBrushTipMaskKind.None;
        if (!Enum.IsDefined(TipRotation))
            TipRotation = MuteBrushTipRotationMode.Fixed;
        if (!Enum.IsDefined(GrainKind))
            GrainKind = MuteBrushGrainKind.None;
        DefaultSize = SanitizeFinite(DefaultSize, MinSize, MaxSize, DefaultBrushSize);
        Size = syncSizeToDefault ? DefaultSize : SanitizeFinite(Size, MinSize, MaxSize, DefaultSize);
        Opacity = SanitizeFinite(Opacity, MinOpacity, MaxOpacity, 1.0f);
        Flow = SanitizeFinite(Flow, MinFlow, MaxFlow, 1.0f);
        SpacingRatio = SanitizeFinite(SpacingRatio, MinSpacingRatio, MaxSpacingRatio, DefaultSpacingRatio);
        TipAspect = SanitizeFinite(TipAspect, MinTipAspect, MaxTipAspect, 1.0f);
        TipAngleDegrees = SanitizeFinite(TipAngleDegrees, MinTipAngleDegrees, MaxTipAngleDegrees, 0.0f);
        TipSharpness = SanitizeFinite(TipSharpness, MinTipSharpness, MaxTipSharpness, 0.0f);
        Scatter = SanitizeFinite(Scatter, MinScatter, MaxScatter, 0.0f);
        GrainScale = SanitizeFinite(GrainScale, MinGrainScale, MaxGrainScale, 1.0f);
        GrainStrength = SanitizeFinite(GrainStrength, MinGrainStrength, MaxGrainStrength, 0.0f);
        HueJitter = SanitizeFinite(HueJitter, MinColorJitter, MaxColorJitter, 0.0f);
        SaturationJitter = SanitizeFinite(SaturationJitter, MinColorJitter, MaxColorJitter, 0.0f);
    }

    private static float SanitizeFinite(float value, float min, float max, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    public void ResetSizeToDefault()
    {
        Size = DefaultSize;
    }

    public void CopyFrom(MuteBrushPreset other)
    {
        ArgumentNullException.ThrowIfNull(other);
        Name = other.Name;
        Kind = other.Kind;
        DefaultSize = other.DefaultSize;
        Size = other.Size;
        Opacity = other.Opacity;
        Flow = other.Flow;
        SpacingRatio = other.SpacingRatio;
        IsCustom = other.IsCustom;
        UsesPressureSize = other.UsesPressureSize;
        UsesPressureOpacity = other.UsesPressureOpacity;
        AccumulationMode = other.AccumulationMode;
        TipMask = other.TipMask;
        TipAspect = other.TipAspect;
        TipAngleDegrees = other.TipAngleDegrees;
        TipSharpness = other.TipSharpness;
        TipRotation = other.TipRotation;
        Scatter = other.Scatter;
        GrainKind = other.GrainKind;
        GrainScale = other.GrainScale;
        GrainStrength = other.GrainStrength;
        GrainRandomOffset = other.GrainRandomOffset;
        GrainPressureTooth = other.GrainPressureTooth;
        HueJitter = other.HueJitter;
        SaturationJitter = other.SaturationJitter;
    }

    public MuteBrushPreset Clone(string? customName = null, bool isCustom = true)
    {
        return new MuteBrushPreset
        {
            Name = customName ?? Name,
            Kind = Kind,
            DefaultSize = Size,
            Size = Size,
            Opacity = Opacity,
            Flow = Flow,
            SpacingRatio = SpacingRatio,
            IsCustom = isCustom,
            UsesPressureSize = UsesPressureSize,
            UsesPressureOpacity = UsesPressureOpacity,
            AccumulationMode = AccumulationMode,
            TipMask = TipMask,
            TipAspect = TipAspect,
            TipAngleDegrees = TipAngleDegrees,
            TipSharpness = TipSharpness,
            TipRotation = TipRotation,
            Scatter = Scatter,
            GrainKind = GrainKind,
            GrainScale = GrainScale,
            GrainStrength = GrainStrength,
            GrainRandomOffset = GrainRandomOffset,
            GrainPressureTooth = GrainPressureTooth,
            HueJitter = HueJitter,
            SaturationJitter = SaturationJitter
        };
    }

    public MuteBrushPreset CloneExact()
    {
        var copy = Clone(Name, IsCustom);
        copy.DefaultSize = DefaultSize;
        copy.Size = Size;
        return copy;
    }

    public int ComputePreviewHash()
    {
        var hc = new HashCode();
        hc.Add(Kind);
        hc.Add((int)MathF.Round(DefaultSize * 100.0f));
        hc.Add((int)MathF.Round(Size * 100.0f));
        hc.Add((int)MathF.Round(Opacity * 1000.0f));
        hc.Add((int)MathF.Round(Flow * 1000.0f));
        hc.Add((int)MathF.Round(SpacingRatio * 1000.0f));
        hc.Add(UsesPressureSize);
        hc.Add(UsesPressureOpacity);
        hc.Add(AccumulationMode);
        hc.Add(TipMask);
        hc.Add((int)MathF.Round(TipAspect * 1000.0f));
        hc.Add((int)MathF.Round(TipAngleDegrees * 10.0f));
        hc.Add((int)MathF.Round(TipSharpness * 1000.0f));
        hc.Add(TipRotation);
        hc.Add((int)MathF.Round(Scatter * 1000.0f));
        hc.Add(GrainKind);
        hc.Add((int)MathF.Round(GrainScale * 1000.0f));
        hc.Add((int)MathF.Round(GrainStrength * 1000.0f));
        hc.Add(GrainRandomOffset);
        hc.Add(GrainPressureTooth);
        hc.Add((int)MathF.Round(HueJitter * 1000.0f));
        hc.Add((int)MathF.Round(SaturationJitter * 1000.0f));
        return hc.ToHashCode();
    }

    public bool DefinitionEquals(MuteBrushPreset? other)
    {
        if (other is null)
            return false;

        return string.Equals(Name, other.Name, StringComparison.Ordinal) &&
               Kind == other.Kind &&
               MathF.Abs(DefaultSize - other.DefaultSize) < 0.005f &&
               MathF.Abs(Opacity - other.Opacity) < 0.002f &&
               MathF.Abs(Flow - other.Flow) < 0.002f &&
               MathF.Abs(SpacingRatio - other.SpacingRatio) < 0.002f &&
               IsCustom == other.IsCustom &&
               UsesPressureSize == other.UsesPressureSize &&
               UsesPressureOpacity == other.UsesPressureOpacity &&
               AccumulationMode == other.AccumulationMode &&
               TipMask == other.TipMask &&
               MathF.Abs(TipAspect - other.TipAspect) < 0.002f &&
               MathF.Abs(TipAngleDegrees - other.TipAngleDegrees) < 0.05f &&
               MathF.Abs(TipSharpness - other.TipSharpness) < 0.002f &&
               TipRotation == other.TipRotation &&
               MathF.Abs(Scatter - other.Scatter) < 0.002f &&
               GrainKind == other.GrainKind &&
               MathF.Abs(GrainScale - other.GrainScale) < 0.002f &&
               MathF.Abs(GrainStrength - other.GrainStrength) < 0.002f &&
               GrainRandomOffset == other.GrainRandomOffset &&
               GrainPressureTooth == other.GrainPressureTooth &&
               MathF.Abs(HueJitter - other.HueJitter) < 0.002f &&
               MathF.Abs(SaturationJitter - other.SaturationJitter) < 0.002f;
    }

    public static bool PresetListsEqual(IReadOnlyList<MuteBrushPreset> a, IReadOnlyList<MuteBrushPreset> b)
    {
        if (a.Count != b.Count)
            return false;

        for (int i = 0; i < a.Count; i++)
        {
            if (!a[i].DefinitionEquals(b[i]))
                return false;
        }
        return true;
    }

    public static int FindDefaultActiveIndex(IReadOnlyList<MuteBrushPreset> presets)
    {
        for (int i = 0; i < presets.Count; i++)
        {
            if (string.Equals(presets[i].Name, DefaultActivePresetName, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return presets.Count > 0 ? 0 : 0;
    }

    /// <summary>
    /// Cached read-only template of the 14 built-in brush presets for zero-allocation equality checks.
    /// Treat elements as immutable; call <see cref="CreateDefaultPresets"/> when mutable copies are needed.
    /// </summary>
    public static IReadOnlyList<MuteBrushPreset> DefaultPresets { get; } = BuildDefaultPresetsList();

    public static List<MuteBrushPreset> CreateDefaultPresets()
    {
        var list = new List<MuteBrushPreset>(DefaultPresets.Count);
        for (int i = 0; i < DefaultPresets.Count; i++)
        {
            list.Add(DefaultPresets[i].CloneExact());
        }
        return list;
    }

    private static List<MuteBrushPreset> BuildDefaultPresetsList() =>
    [
        // --- Lineart & Basics ---
        new MuteBrushPreset
        {
            Name = "Pixel Brush",
            Kind = MuteBrushKind.Pixel,
            DefaultSize = 4.0f,
            Size = 4.0f,
            Opacity = 1.0f,
            Flow = 1.0f,
            SpacingRatio = 0.20f,
            UsesPressureSize = false,
            UsesPressureOpacity = false,
            IsCustom = false
        },
        new MuteBrushPreset
        {
            Name = "Pixel Pressure Brush",
            Kind = MuteBrushKind.PixelPressure,
            DefaultSize = 8.0f,
            Size = 8.0f,
            Opacity = 1.0f,
            Flow = 1.0f,
            SpacingRatio = 0.18f,
            UsesPressureSize = true,
            UsesPressureOpacity = false,
            IsCustom = false
        },
        new MuteBrushPreset
        {
            Name = "Hard Round Brush",
            Kind = MuteBrushKind.HardRound,
            DefaultSize = 8.0f,
            Size = 8.0f,
            Opacity = 1.0f,
            Flow = 1.0f,
            SpacingRatio = 0.12f,
            UsesPressureSize = false,
            UsesPressureOpacity = true,
            IsCustom = false
        },
        new MuteBrushPreset
        {
            Name = "Soft Round Brush",
            Kind = MuteBrushKind.SoftRound,
            DefaultSize = 8.0f,
            Size = 8.0f,
            Opacity = 1.0f,
            Flow = 1.0f,
            SpacingRatio = 0.10f,
            UsesPressureSize = false,
            UsesPressureOpacity = true,
            IsCustom = false
        },
        new MuteBrushPreset
        {
            Name = "Bristle Lineart",
            Kind = MuteBrushKind.HardRound,
            DefaultSize = 8.0f,
            Size = 8.0f,
            Opacity = 1.0f,
            Flow = 0.85f,
            SpacingRatio = 0.08f,
            UsesPressureSize = true,
            UsesPressureOpacity = true,
            AccumulationMode = MuteBrushAccumulationMode.Wash,
            TipMask = MuteBrushTipMaskKind.SoftBristleCluster,
            TipRotation = MuteBrushTipRotationMode.StrokeAngle,
            IsCustom = false
        },

        // --- Sketching & Pencils ---
        new MuteBrushPreset
        {
            Name = "Pencil",
            Kind = MuteBrushKind.HardRound,
            DefaultSize = 8.0f,
            Size = 8.0f,
            Opacity = 1.0f,
            Flow = 0.90f,
            SpacingRatio = 0.10f,
            UsesPressureSize = true,
            UsesPressureOpacity = true,
            AccumulationMode = MuteBrushAccumulationMode.Wash,
            TipAspect = 0.70f,
            TipAngleDegrees = 60.0f,
            TipSharpness = 0.60f,
            GrainKind = MuteBrushGrainKind.TorchonPaper,
            GrainScale = 0.60f,
            GrainStrength = 0.55f,
            GrainRandomOffset = true,
            IsCustom = false
        },
        new MuteBrushPreset
        {
            Name = "Pencil (Hue Jitter)",
            Kind = MuteBrushKind.HardRound,
            DefaultSize = 8.0f,
            Size = 8.0f,
            Opacity = 1.0f,
            Flow = 0.55f,
            SpacingRatio = 0.10f,
            UsesPressureSize = false,
            UsesPressureOpacity = true,
            AccumulationMode = MuteBrushAccumulationMode.Wash,
            TipAspect = 0.65f,
            TipAngleDegrees = 45.0f,
            TipSharpness = 0.70f,
            GrainKind = MuteBrushGrainKind.FinePaper,
            GrainScale = 0.50f,
            GrainStrength = 0.50f,
            GrainRandomOffset = true,
            HueJitter = 0.04f,
            SaturationJitter = 0.04f,
            IsCustom = false
        },
        new MuteBrushPreset
        {
            Name = "Sketch Pencil 2B",
            Kind = MuteBrushKind.SoftRound,
            DefaultSize = 12.0f,
            Size = 12.0f,
            Opacity = 1.0f,
            Flow = 0.70f,
            SpacingRatio = 0.12f,
            UsesPressureSize = true,
            UsesPressureOpacity = true,
            AccumulationMode = MuteBrushAccumulationMode.Wash,
            TipAspect = 0.75f,
            TipRotation = MuteBrushTipRotationMode.StrokeAngle,
            Scatter = 0.08f,
            GrainKind = MuteBrushGrainKind.DottedSketch,
            GrainScale = 0.65f,
            GrainStrength = 0.60f,
            GrainRandomOffset = true,
            GrainPressureTooth = true,
            IsCustom = false
        },

        // --- Glazing & Shading ---
        new MuteBrushPreset
        {
            Name = "Airbrush",
            Kind = MuteBrushKind.Airbrush,
            DefaultSize = 64.0f,
            Size = 64.0f,
            Opacity = 0.35f,
            Flow = 1.0f,
            SpacingRatio = 0.08f,
            UsesPressureSize = false,
            UsesPressureOpacity = true,
            AccumulationMode = MuteBrushAccumulationMode.BuildUp,
            IsCustom = false
        },
        new MuteBrushPreset
        {
            Name = "Glazing Round",
            Kind = MuteBrushKind.SoftRound,
            DefaultSize = 28.0f,
            Size = 28.0f,
            Opacity = 0.65f,
            Flow = 0.80f,
            SpacingRatio = 0.07f,
            UsesPressureSize = true,
            UsesPressureOpacity = true,
            AccumulationMode = MuteBrushAccumulationMode.Wash,
            TipMask = MuteBrushTipMaskKind.SoftBristleCluster,
            TipRotation = MuteBrushTipRotationMode.StrokeAngle,
            IsCustom = false
        },
        new MuteBrushPreset
        {
            Name = "Bristle Flat Glaze",
            Kind = MuteBrushKind.HardRound,
            DefaultSize = 32.0f,
            Size = 32.0f,
            Opacity = 0.75f,
            Flow = 0.85f,
            SpacingRatio = 0.07f,
            UsesPressureSize = true,
            UsesPressureOpacity = true,
            AccumulationMode = MuteBrushAccumulationMode.Wash,
            TipMask = MuteBrushTipMaskKind.FlatBristle,
            TipAspect = 0.55f,
            TipRotation = MuteBrushTipRotationMode.StrokeAngle,
            IsCustom = false
        },

        // --- Textured Painting & FX Stamps ---
        new MuteBrushPreset
        {
            Name = "Charcoal / Dry Canvas",
            Kind = MuteBrushKind.HardRound,
            DefaultSize = 28.0f,
            Size = 28.0f,
            Opacity = 1.0f,
            Flow = 0.85f,
            SpacingRatio = 0.12f,
            UsesPressureSize = true,
            UsesPressureOpacity = true,
            AccumulationMode = MuteBrushAccumulationMode.Wash,
            TipMask = MuteBrushTipMaskKind.ChalkDry,
            TipRotation = MuteBrushTipRotationMode.Random360,
            GrainKind = MuteBrushGrainKind.CanvasWeave,
            GrainScale = 1.15f,
            GrainStrength = 0.55f,
            GrainRandomOffset = true,
            GrainPressureTooth = true,
            IsCustom = false
        },
        new MuteBrushPreset
        {
            Name = "Texture Sponge",
            Kind = MuteBrushKind.SoftRound,
            DefaultSize = 48.0f,
            Size = 48.0f,
            Opacity = 1.0f,
            Flow = 0.90f,
            SpacingRatio = 0.24f,
            UsesPressureSize = true,
            UsesPressureOpacity = true,
            AccumulationMode = MuteBrushAccumulationMode.BuildUp,
            TipMask = MuteBrushTipMaskKind.SpongeCells,
            TipRotation = MuteBrushTipRotationMode.Random360,
            GrainKind = MuteBrushGrainKind.RockGrain,
            GrainScale = 1.0f,
            GrainStrength = 0.35f,
            GrainRandomOffset = true,
            IsCustom = false
        },
        new MuteBrushPreset
        {
            Name = "Splatter / Speckles",
            Kind = MuteBrushKind.HardRound,
            DefaultSize = 40.0f,
            Size = 40.0f,
            Opacity = 1.0f,
            Flow = 1.0f,
            SpacingRatio = 0.35f,
            UsesPressureSize = false,
            UsesPressureOpacity = true,
            AccumulationMode = MuteBrushAccumulationMode.BuildUp,
            TipMask = MuteBrushTipMaskKind.SplatterSpeckles,
            TipRotation = MuteBrushTipRotationMode.Random360,
            Scatter = 0.35f,
            IsCustom = false
        }
    ];
}
