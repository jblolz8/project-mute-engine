using System.Text;

namespace MuteEngine.Core.Scripting;

/// <summary>
/// Canonical prettifier / formatter for Mute Visual Novel scripts (<c>.mscript</c>).
/// Normalizes block &amp; continuation indentation to tabs (rendered as 2 spaces in Studio),
/// trims trailing whitespace, collapses excessive blank lines, and standardizes spacing
/// around declarations, storylines, choices, switches, loops, expressions, stage directives, and dialogue.
/// </summary>
public static class MuteScriptFormatter
{
    /// <summary>
    /// Visual width of a single indentation tab in columns.
    /// </summary>
    public const int TabSpaceWidth = 2;

    private sealed class FormatterBlockState
    {
        public required bool IsSwitch { get; init; }
        public bool HasActiveCase { get; set; }
    }

    public static string Format(string scriptText)
    {
        if (string.IsNullOrEmpty(scriptText))
            return string.Empty;

        string normalized = scriptText.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] rawLines = normalized.Split('\n');
        var formatted = FormatLines(rawLines);
        return string.Join("\n", formatted);
    }

    public static List<string> FormatLines(IReadOnlyList<string> lines)
    {
        var output = new List<string>(lines.Count);
        if (lines.Count == 0)
        {
            output.Add(string.Empty);
            return output;
        }

        int consecutiveBlankCount = 0;
        var blockStack = new List<FormatterBlockState>();
        int choiceBracketDepth = 0;
        int? activeSpeakerRawIndent = null;

        for (int lineIdx = 0; lineIdx < lines.Count; lineIdx++)
        {
            string raw = lines[lineIdx] ?? string.Empty;
            string formattedLine = FormatSingleLine(
                raw,
                lineIdx,
                blockStack,
                ref choiceBracketDepth,
                ref activeSpeakerRawIndent);

            if (formattedLine.Length == 0)
            {
                consecutiveBlankCount++;
                if (consecutiveBlankCount <= 1)
                {
                    output.Add(string.Empty);
                }
            }
            else
            {
                consecutiveBlankCount = 0;
                output.Add(formattedLine);
            }
        }

        while (output.Count > 1 && output[^1].Length == 0 && output[^2].Length == 0)
        {
            output.RemoveAt(output.Count - 1);
        }

        if (output.Count == 0)
            output.Add(string.Empty);

        return output;
    }

    private static int ComputeEffectiveDepth(List<FormatterBlockState> blockStack, bool isCaseOrDefaultHeader, int bracketDepth)
    {
        int depth = Math.Max(0, bracketDepth);
        for (int i = 0; i < blockStack.Count; i++)
        {
            depth++;
            bool isInnermostCaseHeader = isCaseOrDefaultHeader && i == blockStack.Count - 1;
            if (blockStack[i].IsSwitch && blockStack[i].HasActiveCase && !isInnermostCaseHeader)
            {
                depth++;
            }
        }
        return depth;
    }

    private static string FormatSingleLine(
        string rawLine,
        int lineIdx,
        List<FormatterBlockState> blockStack,
        ref int choiceBracketDepth,
        ref int? activeSpeakerRawIndent)
    {
        if (string.IsNullOrWhiteSpace(rawLine))
            return string.Empty;

        int firstNonWs = 0;
        while (firstNonWs < rawLine.Length && char.IsWhiteSpace(rawLine[firstNonWs]))
        {
            firstNonWs++;
        }

        var tokens = choiceBracketDepth > 0
            ? MuteLexer.TokenizeExpressionLine(rawLine, lineIdx)
            : MuteLexer.TokenizeLine(rawLine, lineIdx);
        if (tokens.Count == 0)
            return string.Empty;

        bool hasLexicalError = false;
        MuteToken? trailingComment = null;
        var significant = new List<MuteToken>(tokens.Count);

        foreach (var tok in tokens)
        {
            if (tok.Kind == MuteTokenKind.Whitespace)
                continue;

            if (tok.Kind == MuteTokenKind.Comment)
            {
                trailingComment = tok;
                continue;
            }

            if (tok.Kind is MuteTokenKind.UnclosedString or MuteTokenKind.UnclosedDirective or MuteTokenKind.Unknown)
            {
                hasLexicalError = true;
            }

            significant.Add(tok);
        }

        // Pure comment line
        if (significant.Count == 0 && trailingComment is { } commentOnly)
        {
            int curDepth = ComputeEffectiveDepth(blockStack, isCaseOrDefaultHeader: false, choiceBracketDepth);
            bool commentIndentedExtra = MuteParser.IsIndentedContinuationLine(rawLine, curDepth);
            int commentTabs = curDepth + (commentIndentedExtra ? 1 : 0);
            return new string('\t', commentTabs) + NormalizeCommentText(commentOnly.Text);
        }

        // Pop leading '}' before computing this line's indent
        int leadingCloseBraces = 0;
        while (leadingCloseBraces < significant.Count && significant[leadingCloseBraces].Kind == MuteTokenKind.BraceClose)
        {
            leadingCloseBraces++;
            if (blockStack.Count > 0)
                blockStack.RemoveAt(blockStack.Count - 1);
        }

        int leadingCloseBrackets = 0;
        int scanBr = leadingCloseBraces;
        while (scanBr < significant.Count && significant[scanBr].Kind == MuteTokenKind.BracketClose)
        {
            leadingCloseBrackets++;
            scanBr++;
        }

        int effectiveBracketDepth = Math.Max(0, choiceBracketDepth - leadingCloseBrackets);

        var firstAfterCloses = leadingCloseBraces < significant.Count
            ? significant[leadingCloseBraces]
            : significant[0];
        bool isCaseOrDefault = firstAfterCloses.Kind is MuteTokenKind.KeywordCase or MuteTokenKind.KeywordDefault;

        int effectiveDepth = ComputeEffectiveDepth(blockStack, isCaseOrDefault, effectiveBracketDepth);

        if (isCaseOrDefault && blockStack.Count > 0 && blockStack[^1].IsSwitch)
        {
            blockStack[^1].HasActiveCase = true;
        }

        bool isCharDecl = significant.Count > 0 &&
                          (significant[0].Kind == MuteTokenKind.KeywordChar ||
                           (significant.Count >= 2 &&
                            significant[0].Kind == MuteTokenKind.KeywordGlobal &&
                            significant[1].Kind == MuteTokenKind.KeywordChar));
        bool isExprOrControl = choiceBracketDepth > 0 || MuteLexer.IsControlOrExpressionLine(rawLine);

        bool wasIndentedContinuation = false;
        if (isCharDecl || isExprOrControl)
        {
            activeSpeakerRawIndent = null;
        }
        else
        {
            int rawVisualIndent = MuteParser.GetLeadingVisualIndent(rawLine);
            bool hasExplicitSpeaker = false;
            for (int i = 0; i < significant.Count; i++)
            {
                if (significant[i].Kind == MuteTokenKind.SpeakerIdentifier)
                {
                    hasExplicitSpeaker = true;
                    break;
                }
            }

            if (hasExplicitSpeaker)
            {
                activeSpeakerRawIndent = rawVisualIndent;
                wasIndentedContinuation = MuteParser.IsIndentedContinuationLine(rawLine, effectiveDepth);
            }
            else
            {
                wasIndentedContinuation = MuteParser.IsIndentedContinuationLine(rawLine, effectiveDepth) ||
                                          (activeSpeakerRawIndent.HasValue && rawVisualIndent >= activeSpeakerRawIndent.Value + TabSpaceWidth);
                if (!wasIndentedContinuation)
                    activeSpeakerRawIndent = null;
            }
        }

        int indentTabs = isCharDecl
            ? effectiveDepth
            : effectiveDepth + (wasIndentedContinuation ? 1 : 0);

        string canonicalIndent = indentTabs > 0 ? new string('\t', indentTabs) : string.Empty;

        // Update blockStack for remaining braces on this line (after leadingCloseBraces)
        bool startsSwitchBlock = firstAfterCloses.Kind == MuteTokenKind.KeywordSwitch;
        for (int i = leadingCloseBraces; i < significant.Count; i++)
        {
            if (significant[i].Kind == MuteTokenKind.BraceOpen)
            {
                blockStack.Add(new FormatterBlockState { IsSwitch = startsSwitchBlock });
                startsSwitchBlock = false;
            }
            else if (significant[i].Kind == MuteTokenKind.BraceClose && blockStack.Count > 0)
            {
                blockStack.RemoveAt(blockStack.Count - 1);
            }
        }

        for (int i = 0; i < significant.Count; i++)
        {
            if (significant[i].Kind == MuteTokenKind.BracketOpen)
                choiceBracketDepth++;
            else if (significant[i].Kind == MuteTokenKind.BracketClose && choiceBracketDepth > 0)
                choiceBracketDepth--;
        }

        if (hasLexicalError)
        {
            string body = rawLine[firstNonWs..].TrimEnd();
            return canonicalIndent + body;
        }

        var sb = new StringBuilder(rawLine.Length + 4);
        sb.Append(canonicalIndent);

        if (isCharDecl)
        {
            for (int i = 0; i < significant.Count; i++)
            {
                if (i > 0)
                    sb.Append(' ');
                sb.Append(significant[i].Text);
            }
        }
        else if (isExprOrControl)
        {
            FormatExpressionOrControlOrCaseTokens(significant, sb);
        }
        else
        {
            FormatBeatTokens(significant, sb);
        }

        if (trailingComment is { } inlineComment)
        {
            if (sb.Length > canonicalIndent.Length)
                sb.Append("  ");
            sb.Append(NormalizeCommentText(inlineComment.Text));
        }

        return sb.ToString();
    }

    private static void FormatExpressionOrControlOrCaseTokens(List<MuteToken> significant, StringBuilder sb)
    {
        if (significant.Count > 0 && significant[0].Kind is MuteTokenKind.KeywordCase or MuteTokenKind.KeywordDefault)
        {
            int colonIdx = -1;
            for (int i = 1; i < significant.Count; i++)
            {
                if (significant[i].Kind == MuteTokenKind.Colon)
                {
                    colonIdx = i;
                    break;
                }
            }

            if (colonIdx >= 0 && colonIdx + 1 < significant.Count)
            {
                var headerSlice = significant.GetRange(0, colonIdx + 1);
                FormatExpressionOrControlTokens(headerSlice, sb);
                sb.Append(' ');

                var tailSlice = significant.GetRange(colonIdx + 1, significant.Count - (colonIdx + 1));
                bool isBeatTail = tailSlice.Any(t =>
                    t.Kind is MuteTokenKind.DirectiveDelimiter or MuteTokenKind.SpeakerIdentifier or MuteTokenKind.KeywordClear) ||
                    tailSlice[0].Kind == MuteTokenKind.DialogueString;

                if (isBeatTail)
                    FormatBeatTokens(tailSlice, sb);
                else
                    FormatExpressionOrControlTokens(tailSlice, sb);
                return;
            }
        }

        FormatExpressionOrControlTokens(significant, sb);
    }

    private static void FormatExpressionOrControlTokens(List<MuteToken> significant, StringBuilder sb)
    {
        for (int i = 0; i < significant.Count; i++)
        {
            var tok = significant[i];
            if (i > 0)
            {
                var prev = significant[i - 1];
                if (ShouldInsertSpaceBetweenExpressionTokens(significant, i - 1, prev, tok))
                {
                    sb.Append(' ');
                }
            }
            sb.Append(tok.Text);
        }
    }

    private static bool ShouldInsertSpaceBetweenExpressionTokens(
        List<MuteToken> tokens,
        int prevIndex,
        in MuteToken prev,
        in MuteToken curr)
    {
        // Never space before ',', ')', or ':'
        if (curr.Kind is MuteTokenKind.Comma or MuteTokenKind.ParenClose or MuteTokenKind.Colon)
            return false;

        // Empty brackets `[]` have no space inside
        if (prev.Kind == MuteTokenKind.BracketOpen && curr.Kind == MuteTokenKind.BracketClose)
            return false;

        // Never space immediately after '(' or unary '!'
        if (prev.Kind is MuteTokenKind.ParenOpen or MuteTokenKind.OperatorNot)
            return false;

        // Function call `normalized(` or `length(` -> no space before '('
        if (curr.Kind == MuteTokenKind.ParenOpen &&
            prev.Kind is MuteTokenKind.BuiltinFunction or MuteTokenKind.Identifier)
        {
            return false;
        }

        // Unary minus `-5` or `(-x)`: no space between unary '-' and operand
        if (prev.Kind == MuteTokenKind.OperatorMinus && IsUnaryMinusPosition(tokens, prevIndex))
        {
            return false;
        }

        return true;
    }

    private static bool IsUnaryMinusPosition(List<MuteToken> tokens, int minusIndex)
    {
        if (minusIndex <= 0)
            return true;

        var before = tokens[minusIndex - 1].Kind;
        return before is MuteTokenKind.ParenOpen
            or MuteTokenKind.BracketOpen
            or MuteTokenKind.Colon
            or MuteTokenKind.Comma
            or MuteTokenKind.KeywordIf
            or MuteTokenKind.KeywordElif
            or MuteTokenKind.KeywordWhile
            or MuteTokenKind.KeywordSwitch
            or MuteTokenKind.KeywordCase
            or MuteTokenKind.KeywordWordOperator
            or MuteTokenKind.OperatorEquals
            or MuteTokenKind.OperatorPlusAssign
            or MuteTokenKind.OperatorMinusAssign
            or MuteTokenKind.OperatorEqEq
            or MuteTokenKind.OperatorNotEq
            or MuteTokenKind.OperatorLess
            or MuteTokenKind.OperatorLessEq
            or MuteTokenKind.OperatorGreater
            or MuteTokenKind.OperatorGreaterEq
            or MuteTokenKind.OperatorAnd
            or MuteTokenKind.OperatorOr
            or MuteTokenKind.OperatorNot
            or MuteTokenKind.OperatorPlus
            or MuteTokenKind.OperatorMinus
            or MuteTokenKind.OperatorMultiply
            or MuteTokenKind.OperatorDivide
            or MuteTokenKind.OperatorModulo;
    }

    private static void FormatBeatTokens(List<MuteToken> significant, StringBuilder sb)
    {
        int i = 0;
        bool needSpaceBeforeNextItem = false;

        while (i < significant.Count)
        {
            var tok = significant[i];

            if (tok.Kind == MuteTokenKind.DirectiveDelimiter)
            {
                if (needSpaceBeforeNextItem)
                    sb.Append(' ');

                sb.Append('*');
                i++; // consume opening '*'

                bool needSpaceInsideDirective = false;
                while (i < significant.Count && significant[i].Kind != MuteTokenKind.DirectiveDelimiter)
                {
                    var dTok = significant[i];
                    if (dTok.Kind == MuteTokenKind.DirectiveComma)
                    {
                        needSpaceInsideDirective = true;
                        i++;
                        continue;
                    }

                    if (dTok.Kind == MuteTokenKind.DirectiveDot)
                    {
                        sb.Append('.');
                        needSpaceInsideDirective = false;
                        i++;
                        continue;
                    }

                    if (dTok.Kind == MuteTokenKind.DirectiveCategory)
                    {
                        if (needSpaceInsideDirective)
                            sb.Append(' ');
                        sb.Append(dTok.Text);
                        needSpaceInsideDirective = true;
                        i++;
                        continue;
                    }

                    if (dTok.Kind == MuteTokenKind.DirectiveTarget)
                    {
                        sb.Append(dTok.Text);
                        needSpaceInsideDirective = true;
                        i++;
                        continue;
                    }

                    if (needSpaceInsideDirective)
                        sb.Append(' ');
                    sb.Append(dTok.Text);
                    needSpaceInsideDirective = true;
                    i++;
                }

                if (i < significant.Count && significant[i].Kind == MuteTokenKind.DirectiveDelimiter)
                {
                    sb.Append('*');
                    i++; // consume closing '*'
                }

                needSpaceBeforeNextItem = true;
                continue;
            }

            if (needSpaceBeforeNextItem)
                sb.Append(' ');

            sb.Append(tok.Text);
            needSpaceBeforeNextItem = true;
            i++;
        }
    }

    private static string NormalizeCommentText(string rawComment)
    {
        string trimmed = rawComment.TrimEnd();
        if (!trimmed.StartsWith("//", StringComparison.Ordinal))
            return trimmed;

        if (trimmed.Length == 2)
            return "//";

        if (trimmed[2] == '/' || trimmed[2] == ' ' || trimmed[2] == '\t')
            return trimmed;

        return "// " + trimmed[2..];
    }
}
