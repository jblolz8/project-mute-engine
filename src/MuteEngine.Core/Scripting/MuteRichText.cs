using System.Globalization;
using System.Text;

namespace MuteEngine.Core.Scripting;

[Flags]
public enum MuteTextStyleFlags : byte
{
    None = 0,
    Bold = 1 << 0,
    Italic = 1 << 1,
    Underline = 1 << 2,
    Strikethrough = 1 << 3,
    Shake = 1 << 4,
    Wave = 1 << 5
}

public readonly record struct MuteRichTextRun(
    string Text,
    MuteTextStyleFlags Style,
    uint? ColorAbgr = null,
    float WaveIntensity = MuteRichText.DefaultAnimationIntensity,
    float ShakeIntensity = MuteRichText.DefaultAnimationIntensity);

public readonly record struct MuteRichTextRow(
    IReadOnlyList<MuteRichTextRun> Runs,
    string PlainText,
    int VisibleCharCount);

/// <summary>
/// Headless rich text parser, visible-character slicer, and pre-wrapped styled dialogue row layout engine.
/// Supports unified bracket tags: [b], [/b], [i], [/i], [u], [/u], [s], [/s],
/// [color=#RRGGBB], [color=#RRGGBBAA], [color=name], [/color],
/// [shake], [shake=0.2], [/shake], [wave], [wave=0.2], [/wave], and [/].
/// </summary>
public static class MuteRichText
{
    public const float DefaultAnimationIntensity = 1.0f;
    public const float MinAnimationIntensity = 0.0f;
    public const float MaxAnimationIntensity = 10.0f;

    internal const char EscapedOpenBracketSentinel = '\uFDD2';
    internal const char EscapedCloseBracketSentinel = '\uFDD3';

    private static readonly (string Name, uint PackedAbgr)[] PresetColorTable =
    [
        ("red", PackAbgr(0xFF, 0x55, 0x55, 0xFF)),
        ("orange", PackAbgr(0xFF, 0x99, 0x33, 0xFF)),
        ("gold", PackAbgr(0xFF, 0xCC, 0x33, 0xFF)),
        ("yellow", PackAbgr(0xFF, 0xEA, 0x55, 0xFF)),
        ("green", PackAbgr(0x55, 0xE6, 0x8C, 0xFF)),
        ("cyan", PackAbgr(0x55, 0xDD, 0xFF, 0xFF)),
        ("purple", PackAbgr(0xC6, 0x78, 0xFF, 0xFF)),
        ("pink", PackAbgr(0xFF, 0x77, 0xB8, 0xFF)),
        ("white", PackAbgr(0xFF, 0xFF, 0xFF, 0xFF)),
        ("gray", PackAbgr(0xA8, 0xB0, 0xBC, 0xFF))
    ];

    public static IReadOnlyList<(string Name, uint PackedAbgr)> PresetColors => PresetColorTable;

    public static bool TryMatchBracketTag(
        string raw,
        int openBracketIdx,
        int contentEnd,
        out MuteInlineTagSpan span,
        out bool isMatchedRichTextTag)
    {
        span = default;
        isMatchedRichTextTag = false;

        if (openBracketIdx < 0 || openBracketIdx >= contentEnd || raw[openBracketIdx] != '[')
            return false;

        int closeIdx = -1;
        for (int k = openBracketIdx + 1; k < contentEnd; k++)
        {
            char ch = raw[k];
            if (ch == '\\' && k + 1 < contentEnd)
            {
                k++;
                continue;
            }
            if (ch == '\r' || ch == '\n' || ch == '[')
                break;
            if (ch == ']')
            {
                closeIdx = k;
                break;
            }
        }

        if (closeIdx < 0)
            return false;

        int totalLen = closeIdx - openBracketIdx + 1;
        ReadOnlySpan<char> inner = raw.AsSpan(openBracketIdx + 1, closeIdx - openBracketIdx - 1).Trim();
        if (inner.IsEmpty)
            return false;

        // Check closing tags: [/] or [/tag]
        if (inner[0] == '/')
        {
            ReadOnlySpan<char> closeName = inner[1..].Trim();
            if (closeName.IsEmpty ||
                closeName.Equals("b", StringComparison.OrdinalIgnoreCase) ||
                closeName.Equals("i", StringComparison.OrdinalIgnoreCase) ||
                closeName.Equals("u", StringComparison.OrdinalIgnoreCase) ||
                closeName.Equals("s", StringComparison.OrdinalIgnoreCase) ||
                closeName.Equals("color", StringComparison.OrdinalIgnoreCase) ||
                closeName.Equals("shake", StringComparison.OrdinalIgnoreCase) ||
                closeName.Equals("wave", StringComparison.OrdinalIgnoreCase))
            {
                isMatchedRichTextTag = true;
                span = new MuteInlineTagSpan(
                    Kind: MuteInlineTagKind.RichTextStyle,
                    RawTokenOffset: openBracketIdx,
                    RawTokenLength: totalLen,
                    PauseMs: 0,
                    IsValid: true,
                    ErrorMessage: null);
                return true;
            }

            if (LooksLikeStyleIdentifier(closeName))
            {
                isMatchedRichTextTag = true;
                span = new MuteInlineTagSpan(
                    Kind: MuteInlineTagKind.RichTextStyle,
                    RawTokenOffset: openBracketIdx,
                    RawTokenLength: totalLen,
                    PauseMs: 0,
                    IsValid: false,
                    ErrorMessage: $"Unknown closing style tag '{raw.Substring(openBracketIdx, totalLen)}'. Supported closing tags: [/b], [/i], [/u], [/s], [/color], [/shake], [/wave], or [/].");
                return true;
            }

            return false;
        }

        // Check [color=...] or malformed [color...]
        if (inner.StartsWith("color", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> rest = inner[5..].TrimStart();
            if (rest.IsEmpty || rest[0] != '=')
            {
                if (rest.IsEmpty || !char.IsLetterOrDigit(rest[0]))
                {
                    isMatchedRichTextTag = true;
                    span = new MuteInlineTagSpan(
                        Kind: MuteInlineTagKind.RichTextStyle,
                        RawTokenOffset: openBracketIdx,
                        RawTokenLength: totalLen,
                        PauseMs: 0,
                        IsValid: false,
                        ErrorMessage: $"Invalid color tag '{raw.Substring(openBracketIdx, totalLen)}'. Expected [color=#RRGGBB] or [color=gold].");
                    return true;
                }
                return false;
            }

            ReadOnlySpan<char> colorArg = rest[1..].Trim();
            if (TryParseColorAbgr(colorArg, out _))
            {
                isMatchedRichTextTag = true;
                span = new MuteInlineTagSpan(
                    Kind: MuteInlineTagKind.RichTextStyle,
                    RawTokenOffset: openBracketIdx,
                    RawTokenLength: totalLen,
                    PauseMs: 0,
                    IsValid: true,
                    ErrorMessage: null);
                return true;
            }

            isMatchedRichTextTag = true;
            span = new MuteInlineTagSpan(
                Kind: MuteInlineTagKind.RichTextStyle,
                RawTokenOffset: openBracketIdx,
                RawTokenLength: totalLen,
                PauseMs: 0,
                IsValid: false,
                ErrorMessage: $"Invalid color value '{colorArg.ToString()}' in '{raw.Substring(openBracketIdx, totalLen)}'. Expected #RRGGBB, #RRGGBBAA, or a named color (red, gold, cyan, green, yellow, orange, purple, pink, white, gray).");
            return true;
        }

        // Check simple open tags: [b], [i], [u], [s], [shake], [wave]
        if (inner.Equals("b", StringComparison.OrdinalIgnoreCase) ||
            inner.Equals("i", StringComparison.OrdinalIgnoreCase) ||
            inner.Equals("u", StringComparison.OrdinalIgnoreCase) ||
            inner.Equals("s", StringComparison.OrdinalIgnoreCase) ||
            inner.Equals("shake", StringComparison.OrdinalIgnoreCase) ||
            inner.Equals("wave", StringComparison.OrdinalIgnoreCase))
        {
            isMatchedRichTextTag = true;
            span = new MuteInlineTagSpan(
                Kind: MuteInlineTagKind.RichTextStyle,
                RawTokenOffset: openBracketIdx,
                RawTokenLength: totalLen,
                PauseMs: 0,
                IsValid: true,
                ErrorMessage: null);
            return true;
        }

        // Check parameterized [wave=...] or [shake=...] (and malformed [wave ...], [shake ...])
        if (TryMatchAnimationIntensityTag(raw, openBracketIdx, totalLen, inner, "wave", out span) ||
            TryMatchAnimationIntensityTag(raw, openBracketIdx, totalLen, inner, "shake", out span))
        {
            isMatchedRichTextTag = true;
            return true;
        }

        // Catch common typos of style tags with '=' or unknown style tag with '='
        int eqIdx = inner.IndexOf('=');
        if (eqIdx > 0)
        {
            ReadOnlySpan<char> key = inner[..eqIdx].Trim();
            if (key.Equals("b", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("i", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("u", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("s", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("colour", StringComparison.OrdinalIgnoreCase))
            {
                isMatchedRichTextTag = true;
                span = new MuteInlineTagSpan(
                    Kind: MuteInlineTagKind.RichTextStyle,
                    RawTokenOffset: openBracketIdx,
                    RawTokenLength: totalLen,
                    PauseMs: 0,
                    IsValid: false,
                    ErrorMessage: $"Invalid rich text style tag '{raw.Substring(openBracketIdx, totalLen)}'. Supported tags: [b], [i], [u], [s], [color=#RRGGBB], [shake], [shake=0.2], [wave], [wave=0.2], [/].");
                return true;
            }
        }

        return false;
    }

    private static bool TryMatchAnimationIntensityTag(
        string raw,
        int openBracketIdx,
        int totalLen,
        ReadOnlySpan<char> inner,
        string tagName,
        out MuteInlineTagSpan span)
    {
        span = default;
        if (!inner.StartsWith(tagName, StringComparison.OrdinalIgnoreCase))
            return false;

        ReadOnlySpan<char> rest = inner[tagName.Length..];
        if (!rest.IsEmpty && (char.IsLetterOrDigit(rest[0]) || rest[0] == '_'))
            return false;

        rest = rest.TrimStart();
        if (rest.IsEmpty || rest[0] != '=')
        {
            span = new MuteInlineTagSpan(
                Kind: MuteInlineTagKind.RichTextStyle,
                RawTokenOffset: openBracketIdx,
                RawTokenLength: totalLen,
                PauseMs: 0,
                IsValid: false,
                ErrorMessage: $"Invalid {tagName} tag '{raw.Substring(openBracketIdx, totalLen)}'. Expected [{tagName}] or [{tagName}=0.2].");
            return true;
        }

        ReadOnlySpan<char> intensityArg = rest[1..].Trim();
        if (TryParseAnimationIntensity(intensityArg, out _))
        {
            span = new MuteInlineTagSpan(
                Kind: MuteInlineTagKind.RichTextStyle,
                RawTokenOffset: openBracketIdx,
                RawTokenLength: totalLen,
                PauseMs: 0,
                IsValid: true,
                ErrorMessage: null);
            return true;
        }

        span = new MuteInlineTagSpan(
            Kind: MuteInlineTagKind.RichTextStyle,
            RawTokenOffset: openBracketIdx,
            RawTokenLength: totalLen,
            PauseMs: 0,
            IsValid: false,
            ErrorMessage: $"Invalid {tagName} intensity '{intensityArg.ToString()}' in '{raw.Substring(openBracketIdx, totalLen)}'. Expected a number between {MinAnimationIntensity:0.0} and {MaxAnimationIntensity:0.0} (e.g., [{tagName}=0.2], default {DefaultAnimationIntensity:0.0}).");
        return true;
    }

    public static bool TryParseAnimationIntensity(ReadOnlySpan<char> intensitySpec, out float intensity)
    {
        intensity = DefaultAnimationIntensity;
        intensitySpec = intensitySpec.Trim();
        if (intensitySpec.IsEmpty)
            return false;

        bool hasDigit = false;
        bool hasDot = false;
        for (int i = 0; i < intensitySpec.Length; i++)
        {
            char c = intensitySpec[i];
            if (c is >= '0' and <= '9')
            {
                hasDigit = true;
            }
            else if (c == '.' && !hasDot)
            {
                hasDot = true;
            }
            else
            {
                return false;
            }
        }

        if (!hasDigit)
            return false;

        if (!float.TryParse(intensitySpec, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out float parsed) ||
            !float.IsFinite(parsed) ||
            parsed < MinAnimationIntensity ||
            parsed > MaxAnimationIntensity)
        {
            return false;
        }

        intensity = parsed;
        return true;
    }

    private static bool LooksLikeStyleIdentifier(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || text.Length > 16)
            return false;
        for (int i = 0; i < text.Length; i++)
        {
            if (!(char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Parses a color argument into packed ABGR uint32 compatible with Dear ImGui (0xAABBGGRR).
    /// Supports #RGB, #RRGGBB, #RRGGBBAA, or named presets.
    /// </summary>
    public static bool TryParseColorAbgr(ReadOnlySpan<char> colorSpec, out uint packedAbgr)
    {
        packedAbgr = 0;
        colorSpec = colorSpec.Trim();
        if (colorSpec.IsEmpty)
            return false;

        if (colorSpec[0] == '#')
        {
            ReadOnlySpan<char> hex = colorSpec[1..];
            if (hex.Length == 3)
            {
                if (!TryParseHexNibble(hex[0], out byte r4) ||
                    !TryParseHexNibble(hex[1], out byte g4) ||
                    !TryParseHexNibble(hex[2], out byte b4))
                {
                    return false;
                }
                byte r = (byte)((r4 << 4) | r4);
                byte g = (byte)((g4 << 4) | g4);
                byte b = (byte)((b4 << 4) | b4);
                packedAbgr = PackAbgr(r, g, b, 255);
                return true;
            }

            if (hex.Length == 6)
            {
                if (!byte.TryParse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) ||
                    !byte.TryParse(hex.Slice(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) ||
                    !byte.TryParse(hex.Slice(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                {
                    return false;
                }
                packedAbgr = PackAbgr(r, g, b, 255);
                return true;
            }

            if (hex.Length == 8)
            {
                if (!byte.TryParse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) ||
                    !byte.TryParse(hex.Slice(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) ||
                    !byte.TryParse(hex.Slice(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b) ||
                    !byte.TryParse(hex.Slice(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte a))
                {
                    return false;
                }
                packedAbgr = PackAbgr(r, g, b, a);
                return true;
            }

            return false;
        }

        for (int i = 0; i < PresetColorTable.Length; i++)
        {
            if (colorSpec.Equals(PresetColorTable[i].Name, StringComparison.OrdinalIgnoreCase))
            {
                packedAbgr = PresetColorTable[i].PackedAbgr;
                return true;
            }
        }

        if (colorSpec.Equals("grey", StringComparison.OrdinalIgnoreCase))
        {
            packedAbgr = PackAbgr(0xA8, 0xB0, 0xBC, 0xFF);
            return true;
        }

        return false;
    }

    public static uint PackAbgr(byte r, byte g, byte b, byte a = 255) =>
        (uint)(r | (g << 8) | (b << 16) | (a << 24));

    public static void UnpackAbgr(uint packedAbgr, out byte r, out byte g, out byte b, out byte a)
    {
        r = (byte)(packedAbgr & 0xFF);
        g = (byte)((packedAbgr >> 8) & 0xFF);
        b = (byte)((packedAbgr >> 16) & 0xFF);
        a = (byte)((packedAbgr >> 24) & 0xFF);
    }

    public static string FormatColorHex(uint packedAbgr)
    {
        UnpackAbgr(packedAbgr, out byte r, out byte g, out byte b, out byte a);
        return a == 255
            ? $"#{r:x2}{g:x2}{b:x2}"
            : $"#{r:x2}{g:x2}{b:x2}{a:x2}";
    }

    /// <summary>
    /// Inspects a bracket tag substring (e.g., "[color=#ff5577]" or "[color = gold]") and extracts
    /// the offset of '=', the offset and length of its color argument within <paramref name="rawTagSlice"/>, and its packed ABGR color.
    /// </summary>
    public static bool TryInspectColorOpenTag(
        ReadOnlySpan<char> rawTagSlice,
        out int eqOffsetInSlice,
        out int argOffsetInSlice,
        out int argLength,
        out uint packedAbgr)
    {
        eqOffsetInSlice = 0;
        argOffsetInSlice = 0;
        argLength = 0;
        packedAbgr = 0;

        if (rawTagSlice.Length < 9 || rawTagSlice[0] != '[' || rawTagSlice[^1] != ']')
            return false;

        int cursor = 1;
        int endExclusive = rawTagSlice.Length - 1;
        while (cursor < endExclusive && char.IsWhiteSpace(rawTagSlice[cursor]))
            cursor++;

        if (endExclusive - cursor < 6 ||
            !rawTagSlice.Slice(cursor, 5).Equals("color", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        cursor += 5;

        while (cursor < endExclusive && char.IsWhiteSpace(rawTagSlice[cursor]))
            cursor++;

        if (cursor >= endExclusive || rawTagSlice[cursor] != '=')
            return false;
        int foundEqOffset = cursor;
        cursor++;

        while (cursor < endExclusive && char.IsWhiteSpace(rawTagSlice[cursor]))
            cursor++;

        int trimEnd = endExclusive;
        while (trimEnd > cursor && char.IsWhiteSpace(rawTagSlice[trimEnd - 1]))
            trimEnd--;

        if (trimEnd <= cursor)
            return false;

        ReadOnlySpan<char> colorArg = rawTagSlice.Slice(cursor, trimEnd - cursor);
        if (!TryParseColorAbgr(colorArg, out packedAbgr))
            return false;

        eqOffsetInSlice = foundEqOffset;
        argOffsetInSlice = cursor;
        argLength = trimEnd - cursor;
        return true;
    }

    private static bool TryParseHexNibble(char c, out byte value)
    {
        if (c is >= '0' and <= '9')
        {
            value = (byte)(c - '0');
            return true;
        }
        if (c is >= 'a' and <= 'f')
        {
            value = (byte)(10 + (c - 'a'));
            return true;
        }
        if (c is >= 'A' and <= 'F')
        {
            value = (byte)(10 + (c - 'A'));
            return true;
        }
        value = 0;
        return false;
    }

    /// <summary>
    /// Strips valid rich text style tags and restores escaped bracket sentinels (\[ and \]).
    /// </summary>
    public static string StripRichTextTags(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        bool hasBracketOrSentinel = false;
        for (int k = 0; k < text.Length; k++)
        {
            char ch = text[k];
            if (ch is '[' or EscapedOpenBracketSentinel or EscapedCloseBracketSentinel)
            {
                hasBracketOrSentinel = true;
                break;
            }
        }

        if (!hasBracketOrSentinel)
            return text;

        var sb = new StringBuilder(text.Length);
        int i = 0;
        int n = text.Length;
        while (i < n)
        {
            char c = text[i];
            if (c == EscapedOpenBracketSentinel)
            {
                sb.Append('[');
                i++;
                continue;
            }
            if (c == EscapedCloseBracketSentinel)
            {
                sb.Append(']');
                i++;
                continue;
            }

            if (c == '[' && TryMatchValidStyleTag(text, i, n, out int tagLen))
            {
                i += tagLen;
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    /// <summary>
    /// Counts visible characters in <paramref name="text"/> after stripping valid rich text tags
    /// (excluding \r and \n control characters).
    /// </summary>
    public static int CountVisibleCharacters(string? text, bool includeNewlines = true)
    {
        if (string.IsNullOrEmpty(text))
            return 0;

        int count = 0;
        int i = 0;
        int n = text.Length;
        while (i < n)
        {
            char c = text[i];
            if (c == '[' && TryMatchValidStyleTag(text, i, n, out int tagLen))
            {
                i += tagLen;
                continue;
            }

            if (c == '\r')
            {
                i++;
                continue;
            }

            if (c == '\n' && !includeNewlines)
            {
                i++;
                continue;
            }

            count++;
            i += char.IsSurrogatePair(text, i) ? 2 : 1;
        }

        return count;
    }

    /// <summary>
    /// Slices <paramref name="text"/> so that at most <paramref name="visibleChars"/> visible characters are included,
    /// preserving any valid rich text tags opened before or at the slice boundary without ever slicing mid-tag or mid-surrogate-pair.
    /// </summary>
    public static string SliceRichTextByVisibleChars(string? text, int visibleChars)
    {
        if (string.IsNullOrEmpty(text) || visibleChars <= 0)
            return string.Empty;

        var sb = new StringBuilder(text.Length);
        int seenVisible = 0;
        int i = 0;
        int n = text.Length;

        while (i < n)
        {
            char c = text[i];
            if (c == '[' && TryMatchValidStyleTag(text, i, n, out int tagLen))
            {
                if (seenVisible < visibleChars)
                {
                    sb.Append(text, i, tagLen);
                }
                else
                {
                    // Include closing tags immediately following the last visible character
                    ReadOnlySpan<char> tagInner = text.AsSpan(i + 1, tagLen - 2).Trim();
                    if (tagInner.StartsWith("/"))
                        sb.Append(text, i, tagLen);
                    else
                        break;
                }
                i += tagLen;
                continue;
            }

            if (seenVisible >= visibleChars)
                break;

            if (char.IsSurrogatePair(text, i))
            {
                sb.Append(text, i, 2);
                seenVisible++;
                i += 2;
                continue;
            }

            sb.Append(c);
            if (c != '\r')
                seenVisible++;
            i++;
        }

        return sb.ToString();
    }

    /// <summary>
    /// Slices plain (already tag-stripped) text by at most <paramref name="maxVisibleScalars"/> Unicode scalars,
    /// keeping UTF-16 surrogate pairs atomic and reporting how many scalars were included.
    /// </summary>
    public static string SlicePlainTextByVisibleScalars(string? text, int maxVisibleScalars, out int consumedScalars)
    {
        consumedScalars = 0;
        if (string.IsNullOrEmpty(text) || maxVisibleScalars <= 0)
            return string.Empty;

        int i = 0;
        int n = text.Length;
        while (i < n && consumedScalars < maxVisibleScalars)
        {
            i += char.IsSurrogatePair(text, i) ? 2 : 1;
            consumedScalars++;
        }

        return i >= n ? text : text[..i];
    }

    [ThreadStatic]
    private static Stack<uint>? _parseColorStackTls;
    [ThreadStatic]
    private static Stack<float>? _parseWaveStackTls;
    [ThreadStatic]
    private static Stack<float>? _parseShakeStackTls;

    /// <summary>
    /// Parses <paramref name="text"/> into styled runs with resolved <see cref="MuteTextStyleFlags"/>, optional packed ABGR color,
    /// and wave/shake animation intensities.
    /// </summary>
    public static void ParseRuns(string? text, List<MuteRichTextRun> outputRuns)
    {
        outputRuns.Clear();
        if (string.IsNullOrEmpty(text))
            return;

        bool hasBracketOrSentinel = false;
        for (int k = 0; k < text.Length; k++)
        {
            char ch = text[k];
            if (ch is '[' or EscapedOpenBracketSentinel or EscapedCloseBracketSentinel)
            {
                hasBracketOrSentinel = true;
                break;
            }
        }

        if (!hasBracketOrSentinel)
        {
            outputRuns.Add(new MuteRichTextRun(text, MuteTextStyleFlags.None, null, DefaultAnimationIntensity, DefaultAnimationIntensity));
            return;
        }

        var currentStyle = MuteTextStyleFlags.None;
        var colorStack = _parseColorStackTls ??= new Stack<uint>(4);
        var waveStack = _parseWaveStackTls ??= new Stack<float>(4);
        var shakeStack = _parseShakeStackTls ??= new Stack<float>(4);
        colorStack.Clear();
        waveStack.Clear();
        shakeStack.Clear();

        var runBuilder = new StringBuilder(text.Length);

        void FlushRun(MuteTextStyleFlags style, uint? color, float waveIntensity, float shakeIntensity)
        {
            if (runBuilder.Length == 0)
                return;

            string chunk = runBuilder.ToString();
            runBuilder.Clear();

            float resolvedWave = (style & MuteTextStyleFlags.Wave) != 0 ? waveIntensity : DefaultAnimationIntensity;
            float resolvedShake = (style & MuteTextStyleFlags.Shake) != 0 ? shakeIntensity : DefaultAnimationIntensity;

            if (outputRuns.Count > 0 &&
                outputRuns[^1].Style == style &&
                outputRuns[^1].ColorAbgr == color &&
                outputRuns[^1].WaveIntensity == resolvedWave &&
                outputRuns[^1].ShakeIntensity == resolvedShake)
            {
                var prev = outputRuns[^1];
                outputRuns[^1] = prev with { Text = prev.Text + chunk };
            }
            else
            {
                outputRuns.Add(new MuteRichTextRun(chunk, style, color, resolvedWave, resolvedShake));
            }
        }

        try
        {
            int i = 0;
            int n = text.Length;
            while (i < n)
            {
                char c = text[i];
                if (c == EscapedOpenBracketSentinel)
                {
                    runBuilder.Append('[');
                    i++;
                    continue;
                }
                if (c == EscapedCloseBracketSentinel)
                {
                    runBuilder.Append(']');
                    i++;
                    continue;
                }

                if (c == '[')
                {
                    var prevStyle = currentStyle;
                    uint? prevColor = colorStack.Count > 0 ? colorStack.Peek() : null;
                    float prevWave = waveStack.Count > 0 ? waveStack.Peek() : DefaultAnimationIntensity;
                    float prevShake = shakeStack.Count > 0 ? shakeStack.Peek() : DefaultAnimationIntensity;
                    if (TryApplyStyleTag(text, i, n, out int tagLen, ref currentStyle, colorStack, waveStack, shakeStack))
                    {
                        uint? nextColor = colorStack.Count > 0 ? colorStack.Peek() : null;
                        float nextWave = waveStack.Count > 0 ? waveStack.Peek() : DefaultAnimationIntensity;
                        float nextShake = shakeStack.Count > 0 ? shakeStack.Peek() : DefaultAnimationIntensity;
                        if (prevStyle != currentStyle ||
                            prevColor != nextColor ||
                            prevWave != nextWave ||
                            prevShake != nextShake)
                        {
                            FlushRun(prevStyle, prevColor, prevWave, prevShake);
                        }
                        i += tagLen;
                        continue;
                    }
                }

                runBuilder.Append(c);
                i++;
            }

            uint? finalColor = colorStack.Count > 0 ? colorStack.Peek() : null;
            float finalWave = waveStack.Count > 0 ? waveStack.Peek() : DefaultAnimationIntensity;
            float finalShake = shakeStack.Count > 0 ? shakeStack.Peek() : DefaultAnimationIntensity;
            FlushRun(currentStyle, finalColor, finalWave, finalShake);
        }
        finally
        {
            colorStack.Clear();
            waveStack.Clear();
            shakeStack.Clear();
        }
    }

    private static bool TryMatchValidStyleTag(
        string text,
        int openBracketIdx,
        int contentEnd,
        out int tagLength)
    {
        tagLength = 0;
        if (openBracketIdx < 0 || openBracketIdx >= contentEnd || text[openBracketIdx] != '[')
            return false;

        int closeIdx = -1;
        for (int k = openBracketIdx + 1; k < contentEnd; k++)
        {
            char ch = text[k];
            if (ch == '\r' || ch == '\n' || ch == '[')
                break;
            if (ch == ']')
            {
                closeIdx = k;
                break;
            }
        }

        if (closeIdx < 0)
            return false;

        int len = closeIdx - openBracketIdx + 1;
        ReadOnlySpan<char> inner = text.AsSpan(openBracketIdx + 1, closeIdx - openBracketIdx - 1).Trim();
        if (inner.IsEmpty)
            return false;

        if (inner[0] == '/')
        {
            ReadOnlySpan<char> closeName = inner[1..].Trim();
            if (closeName.IsEmpty ||
                closeName.Equals("b", StringComparison.OrdinalIgnoreCase) ||
                closeName.Equals("i", StringComparison.OrdinalIgnoreCase) ||
                closeName.Equals("u", StringComparison.OrdinalIgnoreCase) ||
                closeName.Equals("s", StringComparison.OrdinalIgnoreCase) ||
                closeName.Equals("shake", StringComparison.OrdinalIgnoreCase) ||
                closeName.Equals("wave", StringComparison.OrdinalIgnoreCase) ||
                closeName.Equals("color", StringComparison.OrdinalIgnoreCase))
            {
                tagLength = len;
                return true;
            }
            return false;
        }

        if (inner.Equals("b", StringComparison.OrdinalIgnoreCase) ||
            inner.Equals("i", StringComparison.OrdinalIgnoreCase) ||
            inner.Equals("u", StringComparison.OrdinalIgnoreCase) ||
            inner.Equals("s", StringComparison.OrdinalIgnoreCase) ||
            inner.Equals("shake", StringComparison.OrdinalIgnoreCase) ||
            inner.Equals("wave", StringComparison.OrdinalIgnoreCase))
        {
            tagLength = len;
            return true;
        }

        if (inner.StartsWith("shake", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> rest = inner[5..].TrimStart();
            if (!rest.IsEmpty && rest[0] == '=' && TryParseAnimationIntensity(rest[1..].Trim(), out _))
            {
                tagLength = len;
                return true;
            }
        }

        if (inner.StartsWith("wave", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> rest = inner[4..].TrimStart();
            if (!rest.IsEmpty && rest[0] == '=' && TryParseAnimationIntensity(rest[1..].Trim(), out _))
            {
                tagLength = len;
                return true;
            }
        }

        if (inner.StartsWith("color", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> rest = inner[5..].TrimStart();
            if (!rest.IsEmpty && rest[0] == '=' && TryParseColorAbgr(rest[1..].Trim(), out _))
            {
                tagLength = len;
                return true;
            }
        }

        return false;
    }

    private static bool TryApplyStyleTag(
        string text,
        int openBracketIdx,
        int contentEnd,
        out int tagLength,
        ref MuteTextStyleFlags style,
        Stack<uint> colorStack,
        Stack<float> waveStack,
        Stack<float> shakeStack)
    {
        tagLength = 0;
        if (openBracketIdx < 0 || openBracketIdx >= contentEnd || text[openBracketIdx] != '[')
            return false;

        int closeIdx = -1;
        for (int k = openBracketIdx + 1; k < contentEnd; k++)
        {
            char ch = text[k];
            if (ch == '\r' || ch == '\n' || ch == '[')
                break;
            if (ch == ']')
            {
                closeIdx = k;
                break;
            }
        }

        if (closeIdx < 0)
            return false;

        int len = closeIdx - openBracketIdx + 1;
        ReadOnlySpan<char> inner = text.AsSpan(openBracketIdx + 1, closeIdx - openBracketIdx - 1).Trim();
        if (inner.IsEmpty)
            return false;

        if (inner[0] == '/')
        {
            ReadOnlySpan<char> closeName = inner[1..].Trim();
            if (closeName.IsEmpty)
            {
                style = MuteTextStyleFlags.None;
                colorStack.Clear();
                waveStack.Clear();
                shakeStack.Clear();
                tagLength = len;
                return true;
            }
            if (closeName.Equals("b", StringComparison.OrdinalIgnoreCase))
            {
                style &= ~MuteTextStyleFlags.Bold;
                tagLength = len;
                return true;
            }
            if (closeName.Equals("i", StringComparison.OrdinalIgnoreCase))
            {
                style &= ~MuteTextStyleFlags.Italic;
                tagLength = len;
                return true;
            }
            if (closeName.Equals("u", StringComparison.OrdinalIgnoreCase))
            {
                style &= ~MuteTextStyleFlags.Underline;
                tagLength = len;
                return true;
            }
            if (closeName.Equals("s", StringComparison.OrdinalIgnoreCase))
            {
                style &= ~MuteTextStyleFlags.Strikethrough;
                tagLength = len;
                return true;
            }
            if (closeName.Equals("shake", StringComparison.OrdinalIgnoreCase))
            {
                if (shakeStack.Count > 0)
                    shakeStack.Pop();
                if (shakeStack.Count == 0)
                    style &= ~MuteTextStyleFlags.Shake;
                tagLength = len;
                return true;
            }
            if (closeName.Equals("wave", StringComparison.OrdinalIgnoreCase))
            {
                if (waveStack.Count > 0)
                    waveStack.Pop();
                if (waveStack.Count == 0)
                    style &= ~MuteTextStyleFlags.Wave;
                tagLength = len;
                return true;
            }
            if (closeName.Equals("color", StringComparison.OrdinalIgnoreCase))
            {
                if (colorStack.Count > 0)
                    colorStack.Pop();
                tagLength = len;
                return true;
            }
            return false;
        }

        if (inner.Equals("b", StringComparison.OrdinalIgnoreCase))
        {
            style |= MuteTextStyleFlags.Bold;
            tagLength = len;
            return true;
        }
        if (inner.Equals("i", StringComparison.OrdinalIgnoreCase))
        {
            style |= MuteTextStyleFlags.Italic;
            tagLength = len;
            return true;
        }
        if (inner.Equals("u", StringComparison.OrdinalIgnoreCase))
        {
            style |= MuteTextStyleFlags.Underline;
            tagLength = len;
            return true;
        }
        if (inner.Equals("s", StringComparison.OrdinalIgnoreCase))
        {
            style |= MuteTextStyleFlags.Strikethrough;
            tagLength = len;
            return true;
        }
        if (inner.Equals("shake", StringComparison.OrdinalIgnoreCase))
        {
            style |= MuteTextStyleFlags.Shake;
            shakeStack.Push(DefaultAnimationIntensity);
            tagLength = len;
            return true;
        }
        if (inner.Equals("wave", StringComparison.OrdinalIgnoreCase))
        {
            style |= MuteTextStyleFlags.Wave;
            waveStack.Push(DefaultAnimationIntensity);
            tagLength = len;
            return true;
        }

        if (inner.StartsWith("shake", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> rest = inner[5..].TrimStart();
            if (!rest.IsEmpty && rest[0] == '=')
            {
                ReadOnlySpan<char> intensityArg = rest[1..].Trim();
                if (TryParseAnimationIntensity(intensityArg, out float shakeIntensity))
                {
                    style |= MuteTextStyleFlags.Shake;
                    shakeStack.Push(shakeIntensity);
                    tagLength = len;
                    return true;
                }
            }
        }

        if (inner.StartsWith("wave", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> rest = inner[4..].TrimStart();
            if (!rest.IsEmpty && rest[0] == '=')
            {
                ReadOnlySpan<char> intensityArg = rest[1..].Trim();
                if (TryParseAnimationIntensity(intensityArg, out float waveIntensity))
                {
                    style |= MuteTextStyleFlags.Wave;
                    waveStack.Push(waveIntensity);
                    tagLength = len;
                    return true;
                }
            }
        }

        if (inner.StartsWith("color", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> rest = inner[5..].TrimStart();
            if (!rest.IsEmpty && rest[0] == '=')
            {
                ReadOnlySpan<char> colorArg = rest[1..].Trim();
                if (TryParseColorAbgr(colorArg, out uint packedAbgr))
                {
                    colorStack.Push(packedAbgr);
                    tagLength = len;
                    return true;
                }
            }
        }

        return false;
    }

    private readonly record struct StyledGlyph(
        Rune Scalar,
        MuteTextStyleFlags Style,
        uint? ColorAbgr,
        float WaveIntensity = DefaultAnimationIntensity,
        float ShakeIntensity = DefaultAnimationIntensity);

    /// <summary>
    /// Pre-wraps styled rich text into at most <paramref name="maxRows"/> rows (60 visible chars/row, 180 visible chars max),
    /// measuring word and run widths with <paramref name="measureWidth"/> so that word boundaries are locked before typewriter animation.
    /// </summary>
    public static bool WrapStyledDialogueBoxRows(
        string? text,
        float maxWidth,
        Func<string, MuteTextStyleFlags, float> measureWidth,
        List<MuteRichTextRow> outputRows,
        int maxCharsPerRow = MuteDialogueStyle.DefaultMaxCharsPerRow,
        int maxRows = MuteDialogueStyle.DefaultMaxDialogueRows,
        int maxTotalChars = MuteDialogueStyle.DefaultMaxDialogueChars)
    {
        outputRows.Clear();
        if (string.IsNullOrEmpty(text))
            return false;

        float safeMaxW = MathF.Max(24.0f, maxWidth);
        int safeMaxCharsPerRow = Math.Max(10, maxCharsPerRow);
        int safeMaxRows = Math.Max(1, maxRows);
        int safeMaxTotalChars = Math.Max(safeMaxCharsPerRow, maxTotalChars);

        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');

        var parsedRuns = new List<MuteRichTextRun>(8);
        ParseRuns(normalized, parsedRuns);

        // Flatten into styled Unicode scalar glyphs (preserving '\n') capped at safeMaxTotalChars visible scalars
        var glyphs = new List<StyledGlyph>(normalized.Length);
        bool truncatedByTotalChars = false;
        int visibleCount = 0;

        for (int r = 0; r < parsedRuns.Count; r++)
        {
            var run = parsedRuns[r];
            string runText = run.Text;
            for (int c = 0; c < runText.Length; c++)
            {
                char ch = runText[c];
                if (ch == '\n')
                {
                    glyphs.Add(new StyledGlyph(new Rune('\n'), run.Style, run.ColorAbgr, run.WaveIntensity, run.ShakeIntensity));
                    continue;
                }

                Rune scalar;
                if (char.IsSurrogatePair(runText, c) && Rune.TryCreate(ch, runText[c + 1], out scalar))
                {
                    c++;
                }
                else if (!Rune.TryCreate(ch, out scalar))
                {
                    scalar = Rune.ReplacementChar;
                }

                visibleCount++;
                if (visibleCount > safeMaxTotalChars)
                {
                    truncatedByTotalChars = true;
                    break;
                }

                glyphs.Add(new StyledGlyph(scalar, run.Style, run.ColorAbgr, run.WaveIntensity, run.ShakeIntensity));
            }

            if (truncatedByTotalChars)
                break;
        }

        // Split into paragraphs by '\n'
        var rawRowGlyphs = new List<List<StyledGlyph>>(safeMaxRows + 2);
        int pStart = 0;
        for (int idx = 0; idx <= glyphs.Count; idx++)
        {
            if (idx == glyphs.Count || glyphs[idx].Scalar.Value == '\n')
            {
                int pLen = idx - pStart;
                if (pLen == 0)
                {
                    rawRowGlyphs.Add(new List<StyledGlyph>(0));
                }
                else
                {
                    WrapParagraphGlyphs(
                        glyphs,
                        pStart,
                        pLen,
                        safeMaxW,
                        safeMaxCharsPerRow,
                        measureWidth,
                        rawRowGlyphs);
                }
                pStart = idx + 1;
            }
        }

        bool truncatedByRowCap = rawRowGlyphs.Count > safeMaxRows;
        if (truncatedByRowCap)
        {
            rawRowGlyphs.RemoveRange(safeMaxRows, rawRowGlyphs.Count - safeMaxRows);
        }

        bool wasTruncated = truncatedByTotalChars || truncatedByRowCap;
        if (wasTruncated && rawRowGlyphs.Count > 0)
        {
            var lastRow = rawRowGlyphs[^1];
            TrimTrailingSpaces(lastRow);

            // If sliced mid-word by the 180-char cap on the final row, step back to the clean word boundary when nearby
            if (truncatedByTotalChars && !truncatedByRowCap)
            {
                int lastSpace = -1;
                for (int k = lastRow.Count - 1; k >= 0; k--)
                {
                    if (lastRow[k].Scalar.Value == ' ')
                    {
                        lastSpace = k;
                        break;
                    }
                }
                if (lastSpace >= Math.Max(1, lastRow.Count - 16))
                {
                    lastRow.RemoveRange(lastSpace, lastRow.Count - lastSpace);
                    TrimTrailingSpaces(lastRow);
                }
            }

            var ellipsisStyle = lastRow.Count > 0 ? lastRow[^1].Style : MuteTextStyleFlags.None;
            uint? ellipsisColor = lastRow.Count > 0 ? lastRow[^1].ColorAbgr : null;
            float ellipsisWave = lastRow.Count > 0 ? lastRow[^1].WaveIntensity : DefaultAnimationIntensity;
            float ellipsisShake = lastRow.Count > 0 ? lastRow[^1].ShakeIntensity : DefaultAnimationIntensity;

            while (lastRow.Count > 0 &&
                   (lastRow.Count + 3 > safeMaxCharsPerRow ||
                    MeasureGlyphSliceWithEllipsis(lastRow, ellipsisStyle, measureWidth) > safeMaxW))
            {
                lastRow.RemoveAt(lastRow.Count - 1);
                TrimTrailingSpaces(lastRow);
            }

            ellipsisStyle = lastRow.Count > 0 ? lastRow[^1].Style : ellipsisStyle;
            ellipsisColor = lastRow.Count > 0 ? lastRow[^1].ColorAbgr : ellipsisColor;
            ellipsisWave = lastRow.Count > 0 ? lastRow[^1].WaveIntensity : ellipsisWave;
            ellipsisShake = lastRow.Count > 0 ? lastRow[^1].ShakeIntensity : ellipsisShake;
            var dotRune = new Rune('.');
            lastRow.Add(new StyledGlyph(dotRune, ellipsisStyle, ellipsisColor, ellipsisWave, ellipsisShake));
            lastRow.Add(new StyledGlyph(dotRune, ellipsisStyle, ellipsisColor, ellipsisWave, ellipsisShake));
            lastRow.Add(new StyledGlyph(dotRune, ellipsisStyle, ellipsisColor, ellipsisWave, ellipsisShake));
        }

        for (int r = 0; r < rawRowGlyphs.Count; r++)
        {
            outputRows.Add(BuildRowFromGlyphs(rawRowGlyphs[r]));
        }

        return wasTruncated;
    }

    private static void WrapParagraphGlyphs(
        List<StyledGlyph> glyphs,
        int start,
        int length,
        float safeMaxW,
        int safeMaxCharsPerRow,
        Func<string, MuteTextStyleFlags, float> measureWidth,
        List<List<StyledGlyph>> outputRows)
    {
        int end = start + length;
        var currentLine = new List<StyledGlyph>(safeMaxCharsPerRow);
        int i = start;

        while (i < end)
        {
            // Find next space-delimited word token (mirroring string.Split(' '))
            int wordStart = i;
            int wordEnd = i;
            while (wordEnd < end && glyphs[wordEnd].Scalar.Value != ' ')
                wordEnd++;

            int wordLen = wordEnd - wordStart;
            StyledGlyph spaceGlyph = wordStart > start && glyphs[wordStart - 1].Scalar.Value == ' '
                ? glyphs[wordStart - 1]
                : new StyledGlyph(
                    new Rune(' '),
                    wordStart < end ? glyphs[wordStart].Style : MuteTextStyleFlags.None,
                    wordStart < end ? glyphs[wordStart].ColorAbgr : null,
                    wordStart < end ? glyphs[wordStart].WaveIntensity : DefaultAnimationIntensity,
                    wordStart < end ? glyphs[wordStart].ShakeIntensity : DefaultAnimationIntensity);

            if (currentLine.Count == 0)
            {
                if (wordLen == 0)
                {
                    // Leading or consecutive space
                    if (i < end && glyphs[i].Scalar.Value == ' ')
                    {
                        currentLine.Add(glyphs[i]);
                    }
                    i = wordEnd + 1;
                    continue;
                }

                if (wordLen <= safeMaxCharsPerRow &&
                    MeasureGlyphRangeWidth(glyphs, wordStart, wordLen, measureWidth) <= safeMaxW)
                {
                    for (int k = wordStart; k < wordEnd; k++)
                        currentLine.Add(glyphs[k]);
                }
                else
                {
                    BreakLongWordIntoRows(glyphs, wordStart, wordLen, safeMaxW, safeMaxCharsPerRow, measureWidth, currentLine, outputRows);
                }
            }
            else
            {
                int candidateLen = currentLine.Count + 1 + wordLen;
                if (candidateLen <= safeMaxCharsPerRow &&
                    MeasureCandidateWidth(currentLine, spaceGlyph, glyphs, wordStart, wordLen, measureWidth) <= safeMaxW)
                {
                    currentLine.Add(spaceGlyph);
                    for (int k = wordStart; k < wordEnd; k++)
                        currentLine.Add(glyphs[k]);
                }
                else
                {
                    outputRows.Add(new List<StyledGlyph>(currentLine));
                    currentLine.Clear();

                    if (wordLen > 0)
                    {
                        if (wordLen <= safeMaxCharsPerRow &&
                            MeasureGlyphRangeWidth(glyphs, wordStart, wordLen, measureWidth) <= safeMaxW)
                        {
                            for (int k = wordStart; k < wordEnd; k++)
                                currentLine.Add(glyphs[k]);
                        }
                        else
                        {
                            BreakLongWordIntoRows(glyphs, wordStart, wordLen, safeMaxW, safeMaxCharsPerRow, measureWidth, currentLine, outputRows);
                        }
                    }
                }
            }

            i = wordEnd + 1;
        }

        if (currentLine.Count > 0)
        {
            outputRows.Add(currentLine);
        }
    }

    private static void BreakLongWordIntoRows(
        List<StyledGlyph> glyphs,
        int wordStart,
        int wordLen,
        float safeMaxW,
        int safeMaxCharsPerRow,
        Func<string, MuteTextStyleFlags, float> measureWidth,
        List<StyledGlyph> currentLine,
        List<List<StyledGlyph>> outputRows)
    {
        int wordEnd = wordStart + wordLen;
        for (int k = wordStart; k < wordEnd; k++)
        {
            currentLine.Add(glyphs[k]);
            bool overCharCap = currentLine.Count > safeMaxCharsPerRow;
            bool overPixelCap = currentLine.Count > 1 && MeasureGlyphListWidth(currentLine, measureWidth) > safeMaxW;
            if (overCharCap || overPixelCap)
            {
                var overflowGlyph = currentLine[^1];
                currentLine.RemoveAt(currentLine.Count - 1);
                outputRows.Add(new List<StyledGlyph>(currentLine));
                currentLine.Clear();
                currentLine.Add(overflowGlyph);
            }
        }
    }

    private static float MeasureGlyphRangeWidth(
        List<StyledGlyph> glyphs,
        int start,
        int count,
        Func<string, MuteTextStyleFlags, float> measureWidth)
    {
        if (count <= 0)
            return 0.0f;

        float total = 0.0f;
        int i = start;
        int end = start + count;
        var sb = new StringBuilder(count);
        Span<char> runeBuf = stackalloc char[2];

        while (i < end)
        {
            var fontStyle = glyphs[i].Style & (MuteTextStyleFlags.Bold | MuteTextStyleFlags.Italic);
            sb.Clear();
            while (i < end && (glyphs[i].Style & (MuteTextStyleFlags.Bold | MuteTextStyleFlags.Italic)) == fontStyle)
            {
                int written = glyphs[i].Scalar.EncodeToUtf16(runeBuf);
                sb.Append(runeBuf[..written]);
                i++;
            }
            total += measureWidth(sb.ToString(), fontStyle);
        }

        return total;
    }

    private static float MeasureGlyphListWidth(
        List<StyledGlyph> glyphs,
        Func<string, MuteTextStyleFlags, float> measureWidth)
    {
        return MeasureGlyphRangeWidth(glyphs, 0, glyphs.Count, measureWidth);
    }

    private static float MeasureCandidateWidth(
        List<StyledGlyph> currentLine,
        StyledGlyph spaceGlyph,
        List<StyledGlyph> glyphs,
        int wordStart,
        int wordLen,
        Func<string, MuteTextStyleFlags, float> measureWidth)
    {
        var combined = new List<StyledGlyph>(currentLine.Count + 1 + wordLen);
        combined.AddRange(currentLine);
        combined.Add(spaceGlyph);
        for (int k = 0; k < wordLen; k++)
            combined.Add(glyphs[wordStart + k]);
        return MeasureGlyphListWidth(combined, measureWidth);
    }

    private static float MeasureGlyphSliceWithEllipsis(
        List<StyledGlyph> row,
        MuteTextStyleFlags ellipsisStyle,
        Func<string, MuteTextStyleFlags, float> measureWidth)
    {
        var combined = new List<StyledGlyph>(row.Count + 3);
        combined.AddRange(row);
        var dotRune = new Rune('.');
        combined.Add(new StyledGlyph(dotRune, ellipsisStyle, null));
        combined.Add(new StyledGlyph(dotRune, ellipsisStyle, null));
        combined.Add(new StyledGlyph(dotRune, ellipsisStyle, null));
        return MeasureGlyphListWidth(combined, measureWidth);
    }

    private static void TrimTrailingSpaces(List<StyledGlyph> row)
    {
        while (row.Count > 0 && Rune.IsWhiteSpace(row[^1].Scalar))
        {
            row.RemoveAt(row.Count - 1);
        }
    }

    private static MuteRichTextRow BuildRowFromGlyphs(List<StyledGlyph> glyphs)
    {
        if (glyphs.Count == 0)
            return new MuteRichTextRow(Array.Empty<MuteRichTextRun>(), string.Empty, 0);

        var runs = new List<MuteRichTextRun>(4);
        var plainBuilder = new StringBuilder(glyphs.Count);
        var runBuilder = new StringBuilder(glyphs.Count);
        Span<char> runeBuf = stackalloc char[2];

        var curStyle = glyphs[0].Style;
        uint? curColor = glyphs[0].ColorAbgr;
        float curWave = glyphs[0].WaveIntensity;
        float curShake = glyphs[0].ShakeIntensity;

        for (int i = 0; i < glyphs.Count; i++)
        {
            var g = glyphs[i];
            int written = g.Scalar.EncodeToUtf16(runeBuf);
            ReadOnlySpan<char> encoded = runeBuf[..written];
            plainBuilder.Append(encoded);

            if (g.Style != curStyle ||
                g.ColorAbgr != curColor ||
                g.WaveIntensity != curWave ||
                g.ShakeIntensity != curShake)
            {
                runs.Add(new MuteRichTextRun(runBuilder.ToString(), curStyle, curColor, curWave, curShake));
                runBuilder.Clear();
                curStyle = g.Style;
                curColor = g.ColorAbgr;
                curWave = g.WaveIntensity;
                curShake = g.ShakeIntensity;
            }

            runBuilder.Append(encoded);
        }

        if (runBuilder.Length > 0)
        {
            runs.Add(new MuteRichTextRun(runBuilder.ToString(), curStyle, curColor, curWave, curShake));
        }

        string plain = plainBuilder.ToString();
        return new MuteRichTextRow(runs, plain, glyphs.Count);
    }
}
