using System.Globalization;
using System.Text;

namespace MuteEngine.Core.Scripting;

public static class MuteInlineDialogue
{
    public const int DefaultPauseMs = 200;

    internal const char EscapedOpenBraceSentinel = '\uFDD0';
    internal const char EscapedCloseBraceSentinel = '\uFDD1';

    public static string ParseDialogueToken(
        string rawTokenText,
        int tokenLineStartCol,
        List<MuteDialogueSegment> segments,
        List<MuteInlineTagSpan>? tagSpans = null)
    {
        segments.Clear();
        tagSpans?.Clear();

        if (string.IsNullOrEmpty(rawTokenText))
            return string.Empty;

        GetUnquotedBounds(rawTokenText, out int start, out int contentEnd);

        var fullBuilder = new StringBuilder(rawTokenText.Length);
        var segBuilder = new StringBuilder(rawTokenText.Length);
        bool justStrippedTag = false;

        for (int i = start; i < contentEnd; i++)
        {
            char c = rawTokenText[i];

            // 1. Escape sequences: \", \\, \n, \t, \/, \{, \}, \[, \]
            if (c == '\\' && i + 1 < contentEnd)
            {
                char next = rawTokenText[i + 1];
                char unescaped = next switch
                {
                    'n' => '\n',
                    't' => '\t',
                    '"' => '"',
                    '\\' => '\\',
                    '/' => '/',
                    '{' => EscapedOpenBraceSentinel,
                    '}' => EscapedCloseBraceSentinel,
                    '[' => MuteRichText.EscapedOpenBracketSentinel,
                    ']' => MuteRichText.EscapedCloseBracketSentinel,
                    _ => next
                };
                fullBuilder.Append(unescaped);
                segBuilder.Append(unescaped);
                justStrippedTag = false;
                i++;
                continue;
            }

            // 1b. Rich text style tags: [b], [/b], [i], [/i], [u], [/u], [s], [/s], [color=...], [/color], [shake], [/shake], [wave], [/wave], [/]
            if (c == '[' && MuteRichText.TryMatchBracketTag(rawTokenText, i, contentEnd, out var styleSpan, out bool isMatchedStyle))
            {
                if (isMatchedStyle)
                {
                    tagSpans?.Add(styleSpan);
                    fullBuilder.Append(rawTokenText, styleSpan.RawTokenOffset, styleSpan.RawTokenLength);
                    segBuilder.Append(rawTokenText, styleSpan.RawTokenOffset, styleSpan.RawTokenLength);
                    justStrippedTag = false;
                    i += styleSpan.RawTokenLength - 1;
                    continue;
                }
            }

            // 2. Variable interpolation placeholder: {identifier}
            if (c == '{' && TryMatchInterpolationTag(rawTokenText, i, contentEnd, out var interpSpan))
            {
                tagSpans?.Add(interpSpan);
                if (interpSpan.IsValid && interpSpan.VariableName != null)
                {
                    string canonical = $"{{{interpSpan.VariableName}}}";
                    fullBuilder.Append(canonical);
                    segBuilder.Append(canonical);
                }
                else
                {
                    fullBuilder.Append(rawTokenText, interpSpan.RawTokenOffset, interpSpan.RawTokenLength);
                    segBuilder.Append(rawTokenText, interpSpan.RawTokenOffset, interpSpan.RawTokenLength);
                }

                justStrippedTag = false;
                i += interpSpan.RawTokenLength - 1;
                continue;
            }

            // 3. Inline control tags: /p, /p=<ms>, /s
            if (c == '/' && TryMatchInlineTag(rawTokenText, i, contentEnd, out var tagSpan))
            {
                tagSpans?.Add(tagSpan);

                if (tagSpan.IsValid)
                {
                    int tagLineEndCol = tokenLineStartCol + tagSpan.RawTokenOffset + tagSpan.RawTokenLength;
                    if (segBuilder.Length == 0 &&
                        segments.Count > 0 &&
                        tagSpan.Kind == MuteInlineTagKind.Stop &&
                        !segments[^1].WaitForClickAfter)
                    {
                        var prevSeg = segments[^1];
                        segments[^1] = prevSeg with
                        {
                            WaitForClickAfter = true,
                            RawLineEndCol = tagLineEndCol
                        };
                    }
                    else
                    {
                        segments.Add(new MuteDialogueSegment(
                            Text: segBuilder.ToString(),
                            PauseAfterMs: tagSpan.Kind == MuteInlineTagKind.Pause ? tagSpan.PauseMs : 0,
                            WaitForClickAfter: tagSpan.Kind == MuteInlineTagKind.Stop,
                            RawLineEndCol: tagLineEndCol));
                    }

                    segBuilder.Clear();
                    justStrippedTag = true;
                }
                else
                {
                    // Preserve malformed tag text in fallback preview while reporting diagnostic via tagSpan
                    fullBuilder.Append(rawTokenText, tagSpan.RawTokenOffset, tagSpan.RawTokenLength);
                    segBuilder.Append(rawTokenText, tagSpan.RawTokenOffset, tagSpan.RawTokenLength);
                    justStrippedTag = false;
                }

                i += tagSpan.RawTokenLength - 1;
                continue;
            }

            if (justStrippedTag && c == ' ' && fullBuilder.Length > 0 && fullBuilder[^1] == ' ')
            {
                justStrippedTag = false;
                continue;
            }

            fullBuilder.Append(c);
            segBuilder.Append(c);
            justStrippedTag = false;
        }

        if (segBuilder.Length > 0 || segments.Count == 0)
        {
            segments.Add(new MuteDialogueSegment(
                Text: segBuilder.ToString(),
                PauseAfterMs: 0,
                WaitForClickAfter: false,
                RawLineEndCol: tokenLineStartCol + rawTokenText.Length));
        }

        return fullBuilder.ToString();
    }

    public static string Interpolate(
        string? rawDialogueText,
        Func<string, string?>? variableResolver)
    {
        if (string.IsNullOrEmpty(rawDialogueText))
            return string.Empty;

        bool hasBraceOrSentinel = false;
        for (int k = 0; k < rawDialogueText.Length; k++)
        {
            char ch = rawDialogueText[k];
            if (ch is '{' or EscapedOpenBraceSentinel or EscapedCloseBraceSentinel)
            {
                hasBraceOrSentinel = true;
                break;
            }
        }

        if (!hasBraceOrSentinel)
            return rawDialogueText;

        var sb = new StringBuilder(rawDialogueText.Length + 8);
        int i = 0;
        int n = rawDialogueText.Length;

        while (i < n)
        {
            char c = rawDialogueText[i];
            if (c == EscapedOpenBraceSentinel)
            {
                sb.Append('{');
                i++;
                continue;
            }

            if (c == EscapedCloseBraceSentinel)
            {
                sb.Append('}');
                i++;
                continue;
            }

            if (c == '{')
            {
                int closeIdx = rawDialogueText.IndexOf('}', i + 1);
                if (closeIdx > i + 1)
                {
                    string candidate = rawDialogueText[(i + 1)..closeIdx];
                    if (IsValidInterpolationIdentifier(candidate))
                    {
                        string? resolved = variableResolver?.Invoke(candidate);
                        if (resolved != null)
                        {
                            sb.Append(resolved);
                        }
                        else
                        {
                            sb.Append('{').Append(candidate).Append('}');
                        }
                        i = closeIdx + 1;
                        continue;
                    }
                }
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    public static List<MuteInlineTagSpan> ScanTagSpans(string rawTokenText)
    {
        var spans = new List<MuteInlineTagSpan>();
        ScanTagSpans(rawTokenText, spans);
        return spans;
    }

    public static void ScanTagSpans(string rawTokenText, List<MuteInlineTagSpan> destination)
    {
        destination.Clear();
        if (string.IsNullOrEmpty(rawTokenText) ||
            (!rawTokenText.Contains('/') && !rawTokenText.Contains('{') && !rawTokenText.Contains('[')))
            return;

        GetUnquotedBounds(rawTokenText, out int start, out int contentEnd);

        for (int i = start; i < contentEnd; i++)
        {
            char c = rawTokenText[i];
            if (c == '\\' && i + 1 < contentEnd)
            {
                i++;
                continue;
            }

            if (c == '[' && MuteRichText.TryMatchBracketTag(rawTokenText, i, contentEnd, out var styleSpan, out bool isMatchedStyle) && isMatchedStyle)
            {
                destination.Add(styleSpan);
                i += styleSpan.RawTokenLength - 1;
                continue;
            }

            if (c == '{' && TryMatchInterpolationTag(rawTokenText, i, contentEnd, out var interpSpan))
            {
                destination.Add(interpSpan);
                i += interpSpan.RawTokenLength - 1;
                continue;
            }

            if (c == '/' && TryMatchInlineTag(rawTokenText, i, contentEnd, out var span))
            {
                destination.Add(span);
                i += span.RawTokenLength - 1;
            }
        }
    }

    private static void GetUnquotedBounds(string rawTokenText, out int start, out int contentEnd)
    {
        start = rawTokenText[0] == '"' ? 1 : 0;
        contentEnd = rawTokenText.Length;
        if (contentEnd > start && rawTokenText[contentEnd - 1] == '"')
        {
            int backslashes = 0;
            for (int k = contentEnd - 2; k >= start && rawTokenText[k] == '\\'; k--)
                backslashes++;
            if ((backslashes & 1) == 0)
                contentEnd--;
        }
    }

    private static bool TryMatchInterpolationTag(
        string raw,
        int openBraceIdx,
        int contentEnd,
        out MuteInlineTagSpan span)
    {
        int closeIdx = -1;
        for (int k = openBraceIdx + 1; k < contentEnd; k++)
        {
            if (raw[k] == '\\' && k + 1 < contentEnd)
            {
                k++;
                continue;
            }
            if (raw[k] == '}')
            {
                closeIdx = k;
                break;
            }
        }

        if (closeIdx < 0)
        {
            int len = contentEnd - openBraceIdx;
            span = new MuteInlineTagSpan(
                Kind: MuteInlineTagKind.Interpolation,
                RawTokenOffset: openBraceIdx,
                RawTokenLength: Math.Max(1, len),
                PauseMs: 0,
                IsValid: false,
                ErrorMessage: "Unclosed '{...}' variable placeholder (missing '}' or escape literal '{' as '\\{').",
                VariableName: null);
            return true;
        }

        int totalLen = closeIdx - openBraceIdx + 1;
        string inner = raw[(openBraceIdx + 1)..closeIdx].Trim();
        if (IsValidInterpolationIdentifier(inner))
        {
            span = new MuteInlineTagSpan(
                Kind: MuteInlineTagKind.Interpolation,
                RawTokenOffset: openBraceIdx,
                RawTokenLength: totalLen,
                PauseMs: 0,
                IsValid: true,
                ErrorMessage: null,
                VariableName: inner);
            return true;
        }

        span = new MuteInlineTagSpan(
            Kind: MuteInlineTagKind.Interpolation,
            RawTokenOffset: openBraceIdx,
            RawTokenLength: totalLen,
            PauseMs: 0,
            IsValid: false,
            ErrorMessage: $"Invalid variable placeholder '{raw.Substring(openBraceIdx, totalLen)}'. Expected a variable identifier like {{user}} (or escape literal '{{' as '\\{{').",
            VariableName: null);
        return true;
    }

    internal static bool IsValidInterpolationIdentifier(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        if (!(char.IsLetter(text[0]) || text[0] == '_'))
            return false;

        for (int i = 1; i < text.Length; i++)
        {
            if (!(char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                return false;
        }

        return !MuteKeywords.BannedIdentifiersAndFilenames.Contains(text);
    }

    private static bool TryMatchInlineTag(
        string raw,
        int slashIdx,
        int contentEnd,
        out MuteInlineTagSpan span)
    {
        span = default;
        if (slashIdx + 1 >= contentEnd)
            return false;

        char code = raw[slashIdx + 1];

        // 1. /s (Stop / wait for click)
        if (code == 's')
        {
            int afterIdx = slashIdx + 2;
            if (afterIdx < contentEnd && IsWordContinuationChar(raw[afterIdx]))
                return false; // e.g. "he/she", "/start"

            span = new MuteInlineTagSpan(
                Kind: MuteInlineTagKind.Stop,
                RawTokenOffset: slashIdx,
                RawTokenLength: 2,
                PauseMs: 0,
                IsValid: true,
                ErrorMessage: null);
            return true;
        }

        // 2. /p or /p=<ms> (Pause)
        if (code == 'p')
        {
            int afterIdx = slashIdx + 2;
            if (afterIdx < contentEnd && raw[afterIdx] == '=')
            {
                int valStart = afterIdx + 1;
                int valEnd = valStart;
                while (valEnd < contentEnd &&
                       !char.IsWhiteSpace(raw[valEnd]) &&
                       raw[valEnd] != '/' &&
                       raw[valEnd] != '{' &&
                       raw[valEnd] != '"')
                {
                    valEnd++;
                }

                int totalLen = valEnd - slashIdx;
                ReadOnlySpan<char> valSlice = raw.AsSpan(valStart, valEnd - valStart);
                if (valSlice.Length > 0 &&
                    int.TryParse(valSlice, NumberStyles.None, CultureInfo.InvariantCulture, out int pauseMs))
                {
                    span = new MuteInlineTagSpan(
                        Kind: MuteInlineTagKind.Pause,
                        RawTokenOffset: slashIdx,
                        RawTokenLength: totalLen,
                        PauseMs: pauseMs,
                        IsValid: true,
                        ErrorMessage: null);
                }
                else
                {
                    span = new MuteInlineTagSpan(
                        Kind: MuteInlineTagKind.Pause,
                        RawTokenOffset: slashIdx,
                        RawTokenLength: totalLen,
                        PauseMs: 0,
                        IsValid: false,
                        ErrorMessage: $"Invalid inline pause tag '{raw.Substring(slashIdx, totalLen)}'. Expected milliseconds, e.g., /p=1000.");
                }
                return true;
            }

            if (afterIdx < contentEnd && IsWordContinuationChar(raw[afterIdx]))
                return false; // e.g. "/path", "/page"

            span = new MuteInlineTagSpan(
                Kind: MuteInlineTagKind.Pause,
                RawTokenOffset: slashIdx,
                RawTokenLength: 2,
                PauseMs: DefaultPauseMs,
                IsValid: true,
                ErrorMessage: null);
            return true;
        }

        return false;
    }

    private static bool IsWordContinuationChar(char c) =>
        char.IsLetterOrDigit(c) || c == '_' || c == '=';
}
