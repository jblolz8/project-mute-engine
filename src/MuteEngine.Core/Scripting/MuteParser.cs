namespace MuteEngine.Core.Scripting;

public static class MuteParser
{
    private enum BlockFrameKind
    {
        IfChain,
        Storyline,
        Switch,
        While
    }

    private sealed class OpenBlockFrame
    {
        public required BlockFrameKind Kind { get; init; }
        public required int HeaderLine { get; init; }
        public required int OpenBraceCol { get; init; }

        // IfChain
        public MuteIfChainStatement? Chain { get; init; }
        public MuteConditionalBranch? Branch { get; init; }

        // Storyline
        public MuteStorylineStatement? Storyline { get; init; }

        // Switch
        public MuteSwitchStatement? Switch { get; init; }
        public MuteSwitchCaseBranch? ActiveSwitchBranch { get; set; }
        public bool SwitchHasDefault { get; set; }

        // While
        public MuteWhileStatement? While { get; init; }
    }

    private sealed class LoopCompileContext
    {
        public required int ContinuePc { get; init; }
        public List<int> BreakJumpIndices { get; } = new();
    }

    public static MuteParsedScript Parse(
        string scriptText,
        string filePath,
        IReadOnlyDictionary<string, MuteCharDeclaration>? externalCharacters = null,
        IReadOnlyCollection<string>? externalVariables = null)
    {
        string normalized = scriptText.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        return Parse(lines, filePath, externalCharacters, externalVariables);
    }

    public static MuteParsedScript Parse(
        IReadOnlyList<string> lines,
        string filePath,
        IReadOnlyDictionary<string, MuteCharDeclaration>? externalCharacters = null,
        IReadOnlyCollection<string>? externalVariables = null)
    {
        var result = new MuteParsedScript { FilePath = filePath };
        if (externalCharacters != null)
        {
            foreach (var kv in externalCharacters)
            {
                result.Characters[kv.Key] = kv.Value;
                result.DeclaredVariables.Add(kv.Key);
            }
        }

        if (externalVariables != null)
        {
            foreach (string varName in externalVariables)
            {
                result.DeclaredVariables.Add(varName);
            }
        }

        int lineCount = lines.Count;
        result.LineToBeatIndices = new List<int>[lineCount];

        // First pass: tokenize all lines & collect character declarations (`char id = "Name"` and `global char id = "Name"`)
        int openChoiceBrackets = 0;
        int braceDepthPass1 = 0;

        for (int lineIdx = 0; lineIdx < lineCount; lineIdx++)
        {
            string lineText = lines[lineIdx] ?? string.Empty;
            result.LineToBeatIndices[lineIdx] = new List<int>();

            if (openChoiceBrackets > 0 && ShouldAutoRecoverUnclosedChoiceBracket(lineText))
            {
                openChoiceBrackets = 0;
            }

            var tokens = openChoiceBrackets > 0
                ? MuteLexer.TokenizeExpressionLine(lineText, lineIdx)
                : MuteLexer.TokenizeLine(lineText, lineIdx);
            result.LineTokens.Add(tokens);

            foreach (var tok in tokens)
            {
                if (tok.Kind == MuteTokenKind.BracketOpen)
                    openChoiceBrackets++;
                else if (tok.Kind == MuteTokenKind.BracketClose && openChoiceBrackets > 0)
                    openChoiceBrackets--;

                if (tok.Kind == MuteTokenKind.UnclosedString)
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        filePath,
                        lineIdx,
                        tok.StartCol,
                        "MUTE001",
                        "Unclosed string literal (missing closing '\"')."));
                }
                else if (tok.Kind == MuteTokenKind.UnclosedDirective)
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        filePath,
                        lineIdx,
                        tok.StartCol,
                        "MUTE002",
                        "Unclosed stage directive block (missing closing '*')."));
                }
                else if (tok.Kind == MuteTokenKind.Unknown)
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        filePath,
                        lineIdx,
                        tok.StartCol,
                        "MUTE003",
                        $"Unexpected character '{tok.Text}'."));
                }
            }

            var significant = GetSignificantTokens(tokens);
            if (significant.Count > 0)
            {
                if (significant[0].Kind == MuteTokenKind.KeywordChar)
                {
                    ParseCharDeclaration(significant, startIdx: 0, isGlobal: false, braceDepthPass1 > 0, lineIdx, filePath, result);
                }
                else if (significant.Count >= 2 &&
                         significant[0].Kind == MuteTokenKind.KeywordGlobal &&
                         significant[1].Kind == MuteTokenKind.KeywordChar)
                {
                    ParseCharDeclaration(significant, startIdx: 1, isGlobal: true, braceDepthPass1 > 0, lineIdx, filePath, result);
                }

                for (int t = 0; t < significant.Count; t++)
                {
                    if (significant[t].Kind == MuteTokenKind.BraceOpen)
                        braceDepthPass1++;
                    else if (significant[t].Kind == MuteTokenKind.BraceClose && braceDepthPass1 > 0)
                        braceDepthPass1--;
                }
            }
        }

        // Second pass: parse structured statements
        bool pendingStandaloneSpeaker = false;
        string? activeParagraphSpeaker = null;
        int? activeSpeakerRawIndent = null;
        var blockStack = new List<OpenBlockFrame>();
        MuteIfChainStatement? lastClosedChain = null;

        for (int lineIdx = 0; lineIdx < lineCount; lineIdx++)
        {
            var significant = GetSignificantTokens(result.LineTokens[lineIdx]);
            if (significant.Count == 0)
            {
                if (!pendingStandaloneSpeaker)
                {
                    activeParagraphSpeaker = null;
                    activeSpeakerRawIndent = null;
                }
                continue;
            }

            // 1. Leading closing brace(s) `}` (possibly followed by `else if ... {` or `else {`)
            int tokOffset = 0;
            while (tokOffset < significant.Count && significant[tokOffset].Kind == MuteTokenKind.BraceClose)
            {
                var closeTok = significant[tokOffset];
                tokOffset++;

                pendingStandaloneSpeaker = false;
                activeParagraphSpeaker = null;
                activeSpeakerRawIndent = null;

                if (blockStack.Count == 0)
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        filePath,
                        lineIdx,
                        closeTok.StartCol,
                        "MUTE071",
                        "Unmatched closing '}'."));
                    lastClosedChain = null;
                }
                else
                {
                    var closedFrame = blockStack[^1];
                    blockStack.RemoveAt(blockStack.Count - 1);
                    CloseBlockFrame(closedFrame, lineIdx, out lastClosedChain);
                }
            }

            if (tokOffset >= significant.Count)
                continue;

            ParseLineStatementAtOffset(
                lines,
                result,
                significant,
                tokOffset,
                ref lineIdx,
                filePath,
                blockStack,
                ref lastClosedChain,
                ref pendingStandaloneSpeaker,
                ref activeParagraphSpeaker,
                ref activeSpeakerRawIndent,
                isInlineAfterColon: false);
        }

        // Report any unclosed '{' blocks at EOF
        while (blockStack.Count > 0)
        {
            var unclosed = blockStack[^1];
            blockStack.RemoveAt(blockStack.Count - 1);

            int eofLine = Math.Max(0, lineCount - 1);
            CloseBlockFrame(unclosed, eofLine, out _);

            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                unclosed.HeaderLine,
                unclosed.OpenBraceCol,
                "MUTE071",
                "Unclosed '{' block (missing closing '}')."));
        }

        CompileTopLevelRuntimeOps(result);
        return result;
    }

    private static void CloseBlockFrame(OpenBlockFrame closedFrame, int closeLine, out MuteIfChainStatement? lastClosedChain)
    {
        lastClosedChain = null;
        switch (closedFrame.Kind)
        {
            case BlockFrameKind.IfChain:
                if (closedFrame.Branch != null && closedFrame.Chain != null)
                {
                    closedFrame.Branch.BodyEndLine = closeLine;
                    closedFrame.Chain.EndLine = Math.Max(closedFrame.Chain.EndLine, closeLine);
                    lastClosedChain = closedFrame.Chain;
                }
                break;

            case BlockFrameKind.Storyline:
                if (closedFrame.Storyline != null)
                {
                    closedFrame.Storyline.BodyEndLine = closeLine;
                    closedFrame.Storyline.EndLine = Math.Max(closedFrame.Storyline.EndLine, closeLine);
                }
                break;

            case BlockFrameKind.Switch:
                if (closedFrame.Switch != null)
                {
                    if (closedFrame.ActiveSwitchBranch != null)
                    {
                        closedFrame.ActiveSwitchBranch.BodyEndLine = Math.Max(closedFrame.ActiveSwitchBranch.BodyStartLine, closeLine - 1);
                    }
                    closedFrame.Switch.EndLine = Math.Max(closedFrame.Switch.EndLine, closeLine);
                }
                break;

            case BlockFrameKind.While:
                if (closedFrame.While != null)
                {
                    closedFrame.While.BodyEndLine = closeLine;
                    closedFrame.While.EndLine = Math.Max(closedFrame.While.EndLine, closeLine);
                }
                break;
        }
    }

    private static List<MuteStatement> GetTargetStatementList(
        MuteParsedScript result,
        List<OpenBlockFrame> blockStack,
        string filePath,
        int lineIdx,
        int errCol)
    {
        if (blockStack.Count == 0)
            return result.Statements;

        var top = blockStack[^1];
        return top.Kind switch
        {
            BlockFrameKind.IfChain => top.Branch!.Body,
            BlockFrameKind.Storyline => top.Storyline!.Body,
            BlockFrameKind.While => top.While!.Body,
            BlockFrameKind.Switch => GetSwitchStatementTarget(top, result, filePath, lineIdx, errCol),
            _ => result.Statements
        };
    }

    private static List<MuteStatement> GetSwitchStatementTarget(
        OpenBlockFrame switchFrame,
        MuteParsedScript result,
        string filePath,
        int lineIdx,
        int errCol)
    {
        if (switchFrame.ActiveSwitchBranch != null)
            return switchFrame.ActiveSwitchBranch.Body;

        result.Diagnostics.Add(new MuteDiagnostic(
            MuteDiagnosticSeverity.Error,
            filePath,
            lineIdx,
            errCol,
            "MUTE085",
            "Statements inside 'switch' must follow a 'case <value>:' or 'default:' label."));

        var recoveryBranch = new MuteSwitchCaseBranch
        {
            IsDefault = false,
            HeaderLine = lineIdx,
            HeaderCol = errCol,
            BodyStartLine = lineIdx,
            BodyEndLine = lineIdx
        };
        switchFrame.Switch!.Cases.Add(recoveryBranch);
        switchFrame.ActiveSwitchBranch = recoveryBranch;
        return recoveryBranch.Body;
    }

    private static int GetEffectiveBeatBlockDepth(List<OpenBlockFrame> blockStack)
    {
        int depth = 0;
        for (int i = 0; i < blockStack.Count; i++)
        {
            depth++;
            if (blockStack[i].Kind == BlockFrameKind.Switch && blockStack[i].ActiveSwitchBranch != null)
            {
                depth++;
            }
        }
        return depth;
    }

    private static bool IsInsideWhileLoop(List<OpenBlockFrame> blockStack)
    {
        for (int i = blockStack.Count - 1; i >= 0; i--)
        {
            if (blockStack[i].Kind == BlockFrameKind.While)
                return true;
        }
        return false;
    }

    private static void ParseLineStatementAtOffset(
        IReadOnlyList<string> lines,
        MuteParsedScript result,
        List<MuteToken> significant,
        int tokOffset,
        ref int lineIdx,
        string filePath,
        List<OpenBlockFrame> blockStack,
        ref MuteIfChainStatement? lastClosedChain,
        ref bool pendingStandaloneSpeaker,
        ref string? activeParagraphSpeaker,
        ref int? activeSpeakerRawIndent,
        bool isInlineAfterColon)
    {
        var firstTok = significant[tokOffset];

        // 1. Character declaration (`char ...` or `global char ...`)
        if (firstTok.Kind == MuteTokenKind.KeywordChar)
        {
            lastClosedChain = null;
            if (tokOffset + 1 < significant.Count &&
                result.Characters.TryGetValue(significant[tokOffset + 1].Text, out var decl) &&
                decl.Line == lineIdx)
            {
                GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol)
                    .Add(new MuteCharDeclStatement(decl));
            }
            return;
        }

        if (firstTok.Kind == MuteTokenKind.KeywordGlobal)
        {
            lastClosedChain = null;
            pendingStandaloneSpeaker = false;
            activeParagraphSpeaker = null;
            activeSpeakerRawIndent = null;

            if (tokOffset + 1 < significant.Count && significant[tokOffset + 1].Kind == MuteTokenKind.KeywordChar)
            {
                if (tokOffset + 2 < significant.Count &&
                    result.Characters.TryGetValue(significant[tokOffset + 2].Text, out var decl) &&
                    decl.Line == lineIdx)
                {
                    GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol)
                        .Add(new MuteCharDeclStatement(decl));
                }
                return;
            }

            ParseGlobalVariableDeclaration(
                significant,
                tokOffset,
                lineIdx,
                blockStack.Count > 0,
                filePath,
                result,
                GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol));
            return;
        }

        // 2. Switch `case` / `default` labels
        if (firstTok.Kind is MuteTokenKind.KeywordCase or MuteTokenKind.KeywordDefault)
        {
            lastClosedChain = null;
            pendingStandaloneSpeaker = false;
            activeParagraphSpeaker = null;
            activeSpeakerRawIndent = null;
            ParseSwitchCaseOrDefaultHeader(
                lines,
                result,
                significant,
                tokOffset,
                ref lineIdx,
                filePath,
                blockStack,
                ref lastClosedChain,
                ref pendingStandaloneSpeaker,
                ref activeParagraphSpeaker,
                ref activeSpeakerRawIndent);
            return;
        }

        // 3. Storyline block `storyline "name" {`
        if (firstTok.Kind == MuteTokenKind.KeywordStoryline)
        {
            lastClosedChain = null;
            pendingStandaloneSpeaker = false;
            activeParagraphSpeaker = null;
            activeSpeakerRawIndent = null;
            ParseStorylineHeaderAndPushBlock(
                result,
                significant,
                tokOffset,
                ref lineIdx,
                filePath,
                blockStack);
            return;
        }

        // 4. `if` / `else` / `elif`
        if (firstTok.Kind == MuteTokenKind.KeywordIf)
        {
            lastClosedChain = null;
            pendingStandaloneSpeaker = false;
            activeParagraphSpeaker = null;
            activeSpeakerRawIndent = null;

            var parentList = GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol);
            ParseIfHeaderAndPushBlock(
                lines,
                result,
                significant,
                tokOffset + 1,
                ref lineIdx,
                firstTok.Line,
                firstTok.StartCol,
                filePath,
                existingChain: null,
                blockStack,
                parentList);
            return;
        }

        if (firstTok.Kind is MuteTokenKind.KeywordElse or MuteTokenKind.KeywordElif)
        {
            pendingStandaloneSpeaker = false;
            activeParagraphSpeaker = null;
            activeSpeakerRawIndent = null;

            var parentList = GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol);
            ParseElseOrElifHeaderAndPushBlock(
                lines,
                result,
                significant,
                tokOffset,
                ref lineIdx,
                filePath,
                lastClosedChain,
                blockStack,
                parentList);
            lastClosedChain = null;
            return;
        }

        // Any other statement terminates an eligible `if ... } else` chain
        lastClosedChain = null;

        // 5. `switch <expr> {`
        if (firstTok.Kind == MuteTokenKind.KeywordSwitch)
        {
            pendingStandaloneSpeaker = false;
            activeParagraphSpeaker = null;
            activeSpeakerRawIndent = null;
            var parentList = GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol);
            ParseSwitchHeaderAndPushBlock(result, significant, tokOffset, ref lineIdx, filePath, blockStack, parentList);
            return;
        }

        // 6. `while <condition> {`
        if (firstTok.Kind == MuteTokenKind.KeywordWhile)
        {
            pendingStandaloneSpeaker = false;
            activeParagraphSpeaker = null;
            activeSpeakerRawIndent = null;
            var parentList = GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol);
            ParseWhileHeaderAndPushBlock(result, significant, tokOffset, ref lineIdx, filePath, blockStack, parentList);
            return;
        }

        // 7. `jump "<storyline>"` and `return`
        if (firstTok.Kind == MuteTokenKind.KeywordJump)
        {
            pendingStandaloneSpeaker = false;
            activeParagraphSpeaker = null;
            activeSpeakerRawIndent = null;
            var parentList = GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol);
            ParseJumpStatement(significant, tokOffset, lineIdx, filePath, result, parentList);
            return;
        }

        if (firstTok.Kind == MuteTokenKind.KeywordReturn)
        {
            pendingStandaloneSpeaker = false;
            activeParagraphSpeaker = null;
            activeSpeakerRawIndent = null;
            var parentList = GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol);
            ParseReturnStatement(significant, tokOffset, lineIdx, filePath, result, parentList);
            return;
        }

        if (firstTok.Kind == MuteTokenKind.KeywordCredits)
        {
            pendingStandaloneSpeaker = false;
            activeParagraphSpeaker = null;
            activeSpeakerRawIndent = null;
            var parentList = GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol);
            ParseCreditsStatement(significant, tokOffset, lineIdx, filePath, result, parentList);
            return;
        }

        // 8. `break` and `continue`
        if (firstTok.Kind is MuteTokenKind.KeywordBreak or MuteTokenKind.KeywordContinue)
        {
            pendingStandaloneSpeaker = false;
            activeParagraphSpeaker = null;
            activeSpeakerRawIndent = null;
            var parentList = GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol);
            ParseBreakOrContinueStatement(significant, tokOffset, lineIdx, filePath, result, blockStack, parentList);
            return;
        }

        // 9. `input_text`, `input_choice`, and legacy `input`
        if (firstTok.Kind == MuteTokenKind.KeywordInput)
        {
            pendingStandaloneSpeaker = false;
            activeParagraphSpeaker = null;
            activeSpeakerRawIndent = null;
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                firstTok.StartCol,
                "MUTE075",
                "'input' was renamed to 'input_text'. Use 'input_text <variable>' for free-text prompts or 'input_choice <variable> [...]' for branching choices."));

            // Still register variable target if present so downstream lines don't cascade undeclared-variable noise
            if (tokOffset + 1 < significant.Count &&
                significant[tokOffset + 1].Kind == MuteTokenKind.Identifier &&
                !MuteKeywords.BannedIdentifiersAndFilenames.Contains(significant[tokOffset + 1].Text))
            {
                result.DeclaredVariables.Add(significant[tokOffset + 1].Text);
                GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol)
                    .Add(new MuteInputStatement(significant[tokOffset + 1].Text, lineIdx, significant[tokOffset + 1].StartCol));
            }
            return;
        }

        if (firstTok.Kind == MuteTokenKind.KeywordInputText)
        {
            pendingStandaloneSpeaker = false;
            activeParagraphSpeaker = null;
            activeSpeakerRawIndent = null;
            var parentList = GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol);
            ParseInputTextStatement(significant, tokOffset, lineIdx, filePath, result, parentList);
            return;
        }

        if (firstTok.Kind == MuteTokenKind.KeywordInputChoice)
        {
            pendingStandaloneSpeaker = false;
            activeParagraphSpeaker = null;
            activeSpeakerRawIndent = null;
            var parentList = GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol);
            ParseInputChoiceStatement(significant, tokOffset, ref lineIdx, filePath, result, parentList);
            return;
        }

        // 10. Variable assignment (`x = ...`, `x += ...`, `x -= ...`)
        if (IsAssignmentStart(significant, tokOffset))
        {
            pendingStandaloneSpeaker = false;
            activeParagraphSpeaker = null;
            activeSpeakerRawIndent = null;
            var parentList = GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol);
            ParseAssignmentStatement(significant, tokOffset, lineIdx, filePath, result, parentList);
            return;
        }

        if (firstTok.Kind == MuteTokenKind.BraceOpen)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                firstTok.StartCol,
                "MUTE071",
                "Unexpected standalone '{'. Blocks must start with 'storyline', 'if', 'else', 'switch', or 'while'."));
            return;
        }

        // 11. Story beat line!
        var beatTargetList = GetTargetStatementList(result, blockStack, filePath, lineIdx, firstTok.StartCol);
        int blockDepth = GetEffectiveBeatBlockDepth(blockStack);
        int beatsBefore = result.Beats.Count;
        var beatTokens = tokOffset == 0 ? significant : significant.GetRange(tokOffset, significant.Count - tokOffset);

        ParseLineBeats(
            lines[lineIdx] ?? string.Empty,
            beatTokens,
            lineIdx,
            blockDepth,
            filePath,
            result,
            ref pendingStandaloneSpeaker,
            ref activeParagraphSpeaker,
            ref activeSpeakerRawIndent,
            forceInlineNonContinuation: isInlineAfterColon);

        for (int bIdx = beatsBefore; bIdx < result.Beats.Count; bIdx++)
        {
            beatTargetList.Add(new MuteBeatStatement(bIdx, result.Beats[bIdx]));
        }
    }

    private static bool ShouldAutoRecoverUnclosedChoiceBracket(string rawLine)
    {
        if (string.IsNullOrWhiteSpace(rawLine))
            return false;

        int i = 0;
        while (i < rawLine.Length && char.IsWhiteSpace(rawLine[i]))
            i++;

        if (i >= rawLine.Length)
            return false;

        if (rawLine[i] == '}')
            return true;

        // Only auto-recover at top-level or clearly new block headers
        int wordEnd = i;
        while (wordEnd < rawLine.Length && (char.IsLetterOrDigit(rawLine[wordEnd]) || rawLine[wordEnd] == '_'))
            wordEnd++;

        if (wordEnd == i)
            return false;

        ReadOnlySpan<char> w = rawLine.AsSpan(i, wordEnd - i);
        return w.SequenceEqual("storyline") ||
               w.SequenceEqual("switch") ||
               w.SequenceEqual("while") ||
               w.SequenceEqual("jump") ||
               w.SequenceEqual("return") ||
               w.SequenceEqual("credits") ||
               w.SequenceEqual("input_choice") ||
               w.SequenceEqual("input_text") ||
               w.SequenceEqual("global") ||
               w.SequenceEqual("char");
    }

    public static bool IsIndentedContinuationLine(string rawLine, int blockDepth = 0)
    {
        if (string.IsNullOrEmpty(rawLine))
            return false;

        int visualIndent = GetLeadingVisualIndent(rawLine);
        int requiredVisualIndent = (Math.Max(0, blockDepth) + 1) * 2;
        return visualIndent >= requiredVisualIndent;
    }

    public static int GetLeadingVisualIndent(string? rawLine)
    {
        if (string.IsNullOrEmpty(rawLine))
            return 0;

        int visual = 0;
        for (int i = 0; i < rawLine.Length; i++)
        {
            char c = rawLine[i];
            if (c == '\t')
                visual += 2;
            else if (c == ' ')
                visual += 1;
            else
                break;
        }
        return visual;
    }

    private static List<MuteToken> GetSignificantTokens(List<MuteToken> tokens)
    {
        var list = new List<MuteToken>(tokens.Count);
        for (int i = 0; i < tokens.Count; i++)
        {
            var k = tokens[i].Kind;
            if (k is not MuteTokenKind.Whitespace and not MuteTokenKind.Comment)
                list.Add(tokens[i]);
        }
        return list;
    }

    private static void ParseStorylineHeaderAndPushBlock(
        MuteParsedScript result,
        List<MuteToken> significant,
        int kwIdx,
        ref int lineIdx,
        string filePath,
        List<OpenBlockFrame> blockStack)
    {
        var kwTok = significant[kwIdx];
        int headerLine = kwTok.Line;

        if (blockStack.Count > 0)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                headerLine,
                kwTok.StartCol,
                "MUTE080",
                "Storylines cannot be nested inside other blocks; declare 'storyline \"name\" {' at the top level of the script."));
        }

        int afterKw = kwIdx + 1;
        int endExclusive = significant.Count;
        int openBraceLine = headerLine;
        int openBraceCol = significant[^1].EndCol;
        bool foundOpenBrace = false;

        if (afterKw < significant.Count && significant[^1].Kind == MuteTokenKind.BraceOpen)
        {
            endExclusive = significant.Count - 1;
            openBraceCol = significant[^1].StartCol;
            foundOpenBrace = true;
        }
        else if (TryConsumeNextLineStandaloneOpenBrace(result, ref lineIdx, out openBraceLine, out openBraceCol))
        {
            foundOpenBrace = true;
        }

        string storylineName = string.Empty;
        int nameCol = kwTok.EndCol;

        if (afterKw >= endExclusive ||
            significant[afterKw].Kind is not (MuteTokenKind.DialogueString or MuteTokenKind.UnclosedString))
        {
            int errCol = afterKw < endExclusive ? significant[afterKw].StartCol : kwTok.StartCol;
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                headerLine,
                errCol,
                "MUTE080",
                "Expected a quoted storyline name after 'storyline' (e.g., storyline \"intro\" {)."));
        }
        else
        {
            var nameTok = significant[afterKw];
            nameCol = nameTok.StartCol;
            storylineName = UnquoteString(nameTok.Text).Trim();
            if (string.IsNullOrEmpty(storylineName))
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    headerLine,
                    nameTok.StartCol,
                    "MUTE080",
                    "Storyline name cannot be empty."));
            }

            if (afterKw + 1 < endExclusive)
            {
                var extra = significant[afterKw + 1];
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    headerLine,
                    extra.StartCol,
                    "MUTE080",
                    $"Unexpected token '{extra.Text}' in storyline header; expected '{{'."));
            }
        }

        if (!foundOpenBrace)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                headerLine,
                openBraceCol,
                "MUTE080",
                "Expected '{' to open storyline block (e.g., storyline \"intro\" {). " +
                "To transition to another storyline, use: jump \"storyline_name\""));
            return;
        }

        var storylineStmt = new MuteStorylineStatement(
            storylineName,
            headerLine,
            nameCol,
            openBraceLine,
            new List<MuteStatement>(),
            headerLine)
        {
            BodyEndLine = openBraceLine,
            EndLine = openBraceLine
        };

        if (!string.IsNullOrEmpty(storylineName))
        {
            if (result.Storylines.ContainsKey(storylineName))
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    headerLine,
                    nameCol,
                    "MUTE081",
                    $"Duplicate storyline '{storylineName}' in script '{Path.GetFileName(filePath)}'. Storyline names must be unique across the project."));
            }
            else
            {
                result.Storylines[storylineName] = storylineStmt;
                result.StorylineOrder.Add(storylineName);
            }
        }

        result.Statements.Add(storylineStmt);
        blockStack.Add(new OpenBlockFrame
        {
            Kind = BlockFrameKind.Storyline,
            HeaderLine = headerLine,
            OpenBraceCol = openBraceCol,
            Storyline = storylineStmt
        });
    }

    private static void ParseJumpStatement(
        List<MuteToken> significant,
        int kwIdx,
        int lineIdx,
        string filePath,
        MuteParsedScript result,
        List<MuteStatement> targetList)
    {
        var kwTok = significant[kwIdx];
        if (kwIdx + 1 >= significant.Count)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                kwTok.StartCol,
                "MUTE082",
                "Expected a quoted storyline name after 'jump' (e.g., jump \"hallway_run\")."));
            return;
        }

        var targetTok = significant[kwIdx + 1];
        if (targetTok.Kind is not (MuteTokenKind.DialogueString or MuteTokenKind.UnclosedString))
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                targetTok.StartCol,
                "MUTE082",
                $"Expected a quoted storyline name after 'jump' (e.g., jump \"{targetTok.Text}\")."));
            return;
        }

        string targetName = UnquoteString(targetTok.Text).Trim();
        if (string.IsNullOrEmpty(targetName))
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                targetTok.StartCol,
                "MUTE082",
                "Target storyline name in 'jump' cannot be empty."));
            return;
        }

        if (kwIdx + 2 < significant.Count)
        {
            var extra = significant[kwIdx + 2];
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                extra.StartCol,
                "MUTE082",
                $"Unexpected token '{extra.Text}' after 'jump \"{targetName}\"'."));
        }

        targetList.Add(new MuteJumpStatement(targetName, lineIdx, targetTok.StartCol));
    }

    private static void ParseReturnStatement(
        List<MuteToken> significant,
        int kwIdx,
        int lineIdx,
        string filePath,
        MuteParsedScript result,
        List<MuteStatement> targetList)
    {
        var kwTok = significant[kwIdx];
        if (kwIdx + 1 < significant.Count)
        {
            var extra = significant[kwIdx + 1];
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                extra.StartCol,
                "MUTE083",
                "'return' does not take a value in Mute Script; use 'jump \"storyline_name\"' to transition to another storyline."));
        }

        targetList.Add(new MuteReturnStatement(lineIdx, kwTok.StartCol));
    }

    private static void ParseCreditsStatement(
        List<MuteToken> significant,
        int kwIdx,
        int lineIdx,
        string filePath,
        MuteParsedScript result,
        List<MuteStatement> targetList)
    {
        var kwTok = significant[kwIdx];
        if (kwIdx + 1 >= significant.Count)
        {
            // Bare `credits` defaults to "credits" (scripts/credits.mcredits)
            targetList.Add(new MuteCreditsStatement("credits", lineIdx, kwTok.StartCol, IsExplicitTarget: false));
            return;
        }

        var targetTok = significant[kwIdx + 1];
        if (targetTok.Kind is not (MuteTokenKind.DialogueString or MuteTokenKind.UnclosedString))
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                targetTok.StartCol,
                "MUTE092",
                $"Expected a quoted credits name after 'credits' (e.g., credits \"{targetTok.Text}\") or bare 'credits'."));
            return;
        }

        string targetName = UnquoteString(targetTok.Text).Trim();
        if (string.IsNullOrEmpty(targetName))
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                targetTok.StartCol,
                "MUTE092",
                "Target credits name in 'credits' cannot be empty."));
            return;
        }

        if (kwIdx + 2 < significant.Count)
        {
            var extra = significant[kwIdx + 2];
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                extra.StartCol,
                "MUTE092",
                $"Unexpected token '{extra.Text}' after 'credits \"{targetName}\"'."));
        }

        targetList.Add(new MuteCreditsStatement(targetName, lineIdx, targetTok.StartCol, IsExplicitTarget: true));
    }

    private static void ParseSwitchHeaderAndPushBlock(
        MuteParsedScript result,
        List<MuteToken> significant,
        int kwIdx,
        ref int lineIdx,
        string filePath,
        List<OpenBlockFrame> blockStack,
        List<MuteStatement> targetParentList)
    {
        var kwTok = significant[kwIdx];
        int headerLine = kwTok.Line;
        int exprStartIdx = kwIdx + 1;
        int exprEndExclusive = significant.Count;
        int openBraceLine = headerLine;
        int openBraceCol = significant[^1].EndCol;
        bool foundOpenBrace = false;

        if (exprStartIdx < significant.Count && significant[^1].Kind == MuteTokenKind.BraceOpen)
        {
            exprEndExclusive = significant.Count - 1;
            openBraceCol = significant[^1].StartCol;
            foundOpenBrace = true;
        }
        else if (TryConsumeNextLineStandaloneOpenBrace(result, ref lineIdx, out openBraceLine, out openBraceCol))
        {
            foundOpenBrace = true;
        }

        int exprCol = exprStartIdx < exprEndExclusive ? significant[exprStartIdx].StartCol : kwTok.EndCol;
        MuteExpr targetExpr = MuteExpressionParser.Parse(
            significant,
            exprStartIdx,
            exprEndExclusive,
            filePath,
            headerLine,
            exprCol,
            result.Diagnostics);

        if (!foundOpenBrace)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                headerLine,
                openBraceCol,
                "MUTE085",
                "Expected '{' after 'switch <expression>' to open switch block."));
            return;
        }

        var switchStmt = new MuteSwitchStatement(targetExpr, new List<MuteSwitchCaseBranch>(), headerLine)
        {
            EndLine = openBraceLine
        };
        targetParentList.Add(switchStmt);

        blockStack.Add(new OpenBlockFrame
        {
            Kind = BlockFrameKind.Switch,
            HeaderLine = headerLine,
            OpenBraceCol = openBraceCol,
            Switch = switchStmt
        });
    }

    private static void ParseSwitchCaseOrDefaultHeader(
        IReadOnlyList<string> lines,
        MuteParsedScript result,
        List<MuteToken> significant,
        int kwIdx,
        ref int lineIdx,
        string filePath,
        List<OpenBlockFrame> blockStack,
        ref MuteIfChainStatement? lastClosedChain,
        ref bool pendingStandaloneSpeaker,
        ref string? activeParagraphSpeaker,
        ref int? activeSpeakerRawIndent)
    {
        var kwTok = significant[kwIdx];
        int headerLine = kwTok.Line;
        bool isDefault = kwTok.Kind == MuteTokenKind.KeywordDefault;

        if (blockStack.Count == 0 || blockStack[^1].Kind != BlockFrameKind.Switch || blockStack[^1].Switch == null)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                headerLine,
                kwTok.StartCol,
                "MUTE085",
                $"'{kwTok.Text}' can only be used directly inside a 'switch' block."));
            return;
        }

        var switchFrame = blockStack[^1];
        if (switchFrame.ActiveSwitchBranch != null)
        {
            switchFrame.ActiveSwitchBranch.BodyEndLine = Math.Max(switchFrame.ActiveSwitchBranch.BodyStartLine, headerLine - 1);
        }

        int colonIdx = -1;
        for (int i = kwIdx + 1; i < significant.Count; i++)
        {
            if (significant[i].Kind == MuteTokenKind.Colon)
            {
                colonIdx = i;
                break;
            }
        }

        if (colonIdx < 0)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                headerLine,
                significant[^1].EndCol,
                "MUTE085",
                $"Expected ':' after '{kwTok.Text}' header (e.g., {(isDefault ? "default:" : "case \"option\":")})."));
            colonIdx = significant.Count;
        }

        var branch = new MuteSwitchCaseBranch
        {
            IsDefault = isDefault,
            HeaderLine = headerLine,
            HeaderCol = kwTok.StartCol,
            BodyStartLine = headerLine,
            BodyEndLine = headerLine
        };

        if (isDefault)
        {
            if (switchFrame.SwitchHasDefault)
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    headerLine,
                    kwTok.StartCol,
                    "MUTE086",
                    "Duplicate 'default:' branch in 'switch' block."));
            }
            switchFrame.SwitchHasDefault = true;

            if (colonIdx > kwIdx + 1)
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    headerLine,
                    significant[kwIdx + 1].StartCol,
                    "MUTE086",
                    "'default:' does not take a match value; write 'default:'."));
            }
        }
        else
        {
            if (switchFrame.SwitchHasDefault)
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Warning,
                    filePath,
                    headerLine,
                    kwTok.StartCol,
                    "MUTE086",
                    "'default:' should be placed last in a 'switch' block."));
            }

            if (colonIdx == kwIdx + 1)
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    headerLine,
                    kwTok.EndCol,
                    "MUTE085",
                    "Expected at least one value after 'case' before ':'."));
            }
            else
            {
                // Parse comma-separated expressions between `kwIdx + 1` and `colonIdx`
                int segStart = kwIdx + 1;
                int parenDepth = 0;
                for (int i = kwIdx + 1; i <= colonIdx; i++)
                {
                    bool atEnd = (i == colonIdx);
                    if (!atEnd)
                    {
                        if (significant[i].Kind == MuteTokenKind.ParenOpen)
                            parenDepth++;
                        else if (significant[i].Kind == MuteTokenKind.ParenClose && parenDepth > 0)
                            parenDepth--;
                    }

                    if (atEnd || (parenDepth == 0 && significant[i].Kind == MuteTokenKind.Comma))
                    {
                        int fallbackCol = segStart < significant.Count ? significant[segStart].StartCol : kwTok.EndCol;
                        var valExpr = MuteExpressionParser.Parse(
                            significant,
                            segStart,
                            i,
                            filePath,
                            headerLine,
                            fallbackCol,
                            result.Diagnostics);
                        branch.Values.Add(valExpr);
                        segStart = i + 1;
                    }
                }
            }
        }

        switchFrame.Switch!.Cases.Add(branch);
        switchFrame.ActiveSwitchBranch = branch;

        // Parse inline statement on the same line after `:` (if any!)
        if (colonIdx + 1 < significant.Count)
        {
            ParseLineStatementAtOffset(
                lines,
                result,
                significant,
                colonIdx + 1,
                ref lineIdx,
                filePath,
                blockStack,
                ref lastClosedChain,
                ref pendingStandaloneSpeaker,
                ref activeParagraphSpeaker,
                ref activeSpeakerRawIndent,
                isInlineAfterColon: true);
        }
    }

    private static void ParseWhileHeaderAndPushBlock(
        MuteParsedScript result,
        List<MuteToken> significant,
        int kwIdx,
        ref int lineIdx,
        string filePath,
        List<OpenBlockFrame> blockStack,
        List<MuteStatement> targetParentList)
    {
        var kwTok = significant[kwIdx];
        int headerLine = kwTok.Line;
        int condStartIdx = kwIdx + 1;
        int condEndExclusive = significant.Count;
        int openBraceLine = headerLine;
        int openBraceCol = significant[^1].EndCol;
        bool foundOpenBrace = false;

        if (condStartIdx < significant.Count && significant[^1].Kind == MuteTokenKind.BraceOpen)
        {
            condEndExclusive = significant.Count - 1;
            openBraceCol = significant[^1].StartCol;
            foundOpenBrace = true;
        }
        else if (TryConsumeNextLineStandaloneOpenBrace(result, ref lineIdx, out openBraceLine, out openBraceCol))
        {
            foundOpenBrace = true;
        }

        int condCol = condStartIdx < condEndExclusive ? significant[condStartIdx].StartCol : kwTok.EndCol;
        MuteExpr condition = MuteExpressionParser.Parse(
            significant,
            condStartIdx,
            condEndExclusive,
            filePath,
            headerLine,
            condCol,
            result.Diagnostics);

        if (!foundOpenBrace)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                headerLine,
                openBraceCol,
                "MUTE091",
                "Expected '{' after 'while <condition>' to open loop block."));
            return;
        }

        var whileStmt = new MuteWhileStatement(
            condition,
            headerLine,
            condCol,
            openBraceLine,
            new List<MuteStatement>(),
            headerLine)
        {
            BodyEndLine = openBraceLine,
            EndLine = openBraceLine
        };
        targetParentList.Add(whileStmt);

        blockStack.Add(new OpenBlockFrame
        {
            Kind = BlockFrameKind.While,
            HeaderLine = headerLine,
            OpenBraceCol = openBraceCol,
            While = whileStmt
        });
    }

    private static void ParseBreakOrContinueStatement(
        List<MuteToken> significant,
        int kwIdx,
        int lineIdx,
        string filePath,
        MuteParsedScript result,
        List<OpenBlockFrame> blockStack,
        List<MuteStatement> targetList)
    {
        var kwTok = significant[kwIdx];
        bool isBreak = kwTok.Kind == MuteTokenKind.KeywordBreak;

        if (!IsInsideWhileLoop(blockStack))
        {
            string extraNote = isBreak && blockStack.Any(f => f.Kind == BlockFrameKind.Switch)
                ? " (note: 'switch' cases already stop automatically without 'break')."
                : ".";
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                kwTok.StartCol,
                "MUTE091",
                $"'{kwTok.Text}' can only be used inside a 'while' loop{extraNote}"));
            return;
        }

        if (kwIdx + 1 < significant.Count)
        {
            var extra = significant[kwIdx + 1];
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                extra.StartCol,
                "MUTE091",
                $"Unexpected token '{extra.Text}' after '{kwTok.Text}'."));
        }

        if (isBreak)
            targetList.Add(new MuteBreakStatement(lineIdx, kwTok.StartCol));
        else
            targetList.Add(new MuteContinueStatement(lineIdx, kwTok.StartCol));
    }

    private static void ParseGlobalVariableDeclaration(
        List<MuteToken> significant,
        int kwIdx,
        int lineIdx,
        bool insideBlock,
        string filePath,
        MuteParsedScript result,
        List<MuteStatement> targetList)
    {
        var kwTok = significant[kwIdx];
        if (insideBlock)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                kwTok.StartCol,
                "MUTE084",
                "'global' declarations must be placed at the top level of the script file."));
        }

        if (kwIdx + 1 >= significant.Count)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                kwTok.StartCol,
                "MUTE084",
                "Expected 'char <id> = \"Name\"' or '<variable> = <value>' after 'global'."));
            return;
        }

        var lhsTok = significant[kwIdx + 1];
        if (lhsTok.Kind != MuteTokenKind.Identifier || MuteKeywords.BannedIdentifiersAndFilenames.Contains(lhsTok.Text))
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                lhsTok.StartCol,
                "MUTE084",
                $"Invalid global variable name '{lhsTok.Text}'. Choose a non-reserved identifier."));
            return;
        }

        if (kwIdx + 2 >= significant.Count || significant[kwIdx + 2].Kind != MuteTokenKind.OperatorEquals)
        {
            int errCol = kwIdx + 2 < significant.Count ? significant[kwIdx + 2].StartCol : lhsTok.EndCol;
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                errCol,
                "MUTE084",
                $"Global variable declaration must assign an initial value with '=', e.g., global {lhsTok.Text} = 0"));
            return;
        }

        var opTok = significant[kwIdx + 2];
        var rhsExpr = MuteExpressionParser.Parse(
            significant,
            kwIdx + 3,
            significant.Count,
            filePath,
            lineIdx,
            opTok.EndCol,
            result.Diagnostics);

        result.DeclaredVariables.Add(lhsTok.Text);
        targetList.Add(new MuteAssignmentStatement(
            lhsTok.Text,
            MuteAssignOp.Assign,
            "=",
            rhsExpr,
            lineIdx,
            lhsTok.StartCol,
            opTok.StartCol,
            IsGlobal: true));
    }

    private static void ParseIfHeaderAndPushBlock(
        IReadOnlyList<string> allLines,
        MuteParsedScript result,
        List<MuteToken> significant,
        int condStartIdx,
        ref int lineIdx,
        int headerLine,
        int headerCol,
        string filePath,
        MuteIfChainStatement? existingChain,
        List<OpenBlockFrame> blockStack,
        List<MuteStatement> targetParentList)
    {
        int condEndExclusive = significant.Count;
        int openBraceLine = headerLine;
        int openBraceCol = significant[^1].EndCol;
        bool foundOpenBrace = false;

        if (condStartIdx < significant.Count && significant[^1].Kind == MuteTokenKind.BraceOpen)
        {
            condEndExclusive = significant.Count - 1;
            openBraceCol = significant[^1].StartCol;
            foundOpenBrace = true;
        }
        else if (TryConsumeNextLineStandaloneOpenBrace(result, ref lineIdx, out openBraceLine, out openBraceCol))
        {
            foundOpenBrace = true;
        }

        int condCol = condStartIdx < condEndExclusive ? significant[condStartIdx].StartCol : headerCol;
        MuteExpr condition = MuteExpressionParser.Parse(
            significant,
            condStartIdx,
            condEndExclusive,
            filePath,
            headerLine,
            condCol,
            result.Diagnostics);

        if (!foundOpenBrace)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                headerLine,
                openBraceCol,
                "MUTE071",
                "Expected '{' after condition to open block (e.g., if condition {)."));
            return;
        }

        var branch = new MuteConditionalBranch
        {
            Condition = condition,
            HeaderLine = headerLine,
            ConditionCol = condCol,
            BodyStartLine = openBraceLine,
            BodyEndLine = openBraceLine
        };

        MuteIfChainStatement chain;
        if (existingChain != null)
        {
            chain = existingChain;
            chain.Branches.Add(branch);
            chain.EndLine = Math.Max(chain.EndLine, openBraceLine);
        }
        else
        {
            chain = new MuteIfChainStatement([branch], headerLine) { EndLine = openBraceLine };
            targetParentList.Add(chain);
        }

        blockStack.Add(new OpenBlockFrame
        {
            Kind = BlockFrameKind.IfChain,
            HeaderLine = headerLine,
            Chain = chain,
            Branch = branch,
            OpenBraceCol = openBraceCol
        });
    }

    private static void ParseElseOrElifHeaderAndPushBlock(
        IReadOnlyList<string> allLines,
        MuteParsedScript result,
        List<MuteToken> significant,
        int kwIdx,
        ref int lineIdx,
        string filePath,
        MuteIfChainStatement? lastClosedChain,
        List<OpenBlockFrame> blockStack,
        List<MuteStatement> targetParentList)
    {
        var kwTok = significant[kwIdx];
        int headerLine = kwTok.Line;
        MuteIfChainStatement? attachChain = lastClosedChain;

        if (kwTok.Kind == MuteTokenKind.KeywordElif)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                headerLine,
                kwTok.StartCol,
                "MUTE070",
                "Keyword 'elif' is not supported in Mute Script; use 'else if' instead."));

            if (attachChain == null)
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    headerLine,
                    kwTok.StartCol,
                    "MUTE071",
                    "'else if' must immediately follow a closing '}' of an 'if' block."));
            }

            ParseIfHeaderAndPushBlock(
                allLines,
                result,
                significant,
                kwIdx + 1,
                ref lineIdx,
                headerLine,
                kwTok.StartCol,
                filePath,
                attachChain,
                blockStack,
                targetParentList);
            return;
        }

        if (attachChain == null)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                headerLine,
                kwTok.StartCol,
                "MUTE071",
                "'else' without a matching preceding 'if' block."));
        }
        else if (attachChain.Branches.Any(b => b.Condition == null))
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                headerLine,
                kwTok.StartCol,
                "MUTE071",
                "Cannot add another 'else' or 'else if' after a final 'else' block."));
        }

        // Check if `else if <condition> {`
        if (kwIdx + 1 < significant.Count && significant[kwIdx + 1].Kind == MuteTokenKind.KeywordIf)
        {
            ParseIfHeaderAndPushBlock(
                allLines,
                result,
                significant,
                kwIdx + 2,
                ref lineIdx,
                headerLine,
                kwTok.StartCol,
                filePath,
                attachChain,
                blockStack,
                targetParentList);
            return;
        }

        // Plain `else {`
        int afterElseIdx = kwIdx + 1;
        int openBraceLine = headerLine;
        int openBraceCol = kwTok.EndCol;
        bool foundOpenBrace = false;

        if (afterElseIdx < significant.Count && significant[^1].Kind == MuteTokenKind.BraceOpen)
        {
            if (afterElseIdx < significant.Count - 1)
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    headerLine,
                    significant[afterElseIdx].StartCol,
                    "MUTE071",
                    "Unexpected condition after 'else'; use 'else if <condition> {' for conditional branches."));
            }
            openBraceCol = significant[^1].StartCol;
            foundOpenBrace = true;
        }
        else if (afterElseIdx >= significant.Count &&
                 TryConsumeNextLineStandaloneOpenBrace(result, ref lineIdx, out openBraceLine, out openBraceCol))
        {
            foundOpenBrace = true;
        }
        else if (afterElseIdx < significant.Count)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                headerLine,
                significant[afterElseIdx].StartCol,
                "MUTE071",
                "Unexpected token after 'else'; expected '{' or 'if'."));
        }

        if (!foundOpenBrace)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                headerLine,
                openBraceCol,
                "MUTE071",
                "Expected '{' after 'else' (e.g., } else {)."));
            return;
        }

        var elseBranch = new MuteConditionalBranch
        {
            Condition = null,
            HeaderLine = headerLine,
            ConditionCol = kwTok.StartCol,
            BodyStartLine = openBraceLine,
            BodyEndLine = openBraceLine
        };

        MuteIfChainStatement targetChain;
        if (attachChain != null)
        {
            targetChain = attachChain;
            targetChain.Branches.Add(elseBranch);
            targetChain.EndLine = Math.Max(targetChain.EndLine, openBraceLine);
        }
        else
        {
            targetChain = new MuteIfChainStatement([elseBranch], headerLine) { EndLine = openBraceLine };
            targetParentList.Add(targetChain);
        }

        blockStack.Add(new OpenBlockFrame
        {
            Kind = BlockFrameKind.IfChain,
            HeaderLine = headerLine,
            Chain = targetChain,
            Branch = elseBranch,
            OpenBraceCol = openBraceCol
        });
    }

    private static bool TryConsumeNextLineStandaloneOpenBrace(
        MuteParsedScript result,
        ref int lineIdx,
        out int braceLine,
        out int braceCol)
    {
        braceLine = lineIdx;
        braceCol = 0;

        for (int look = lineIdx + 1; look < result.LineTokens.Count; look++)
        {
            var sig = GetSignificantTokens(result.LineTokens[look]);
            if (sig.Count == 0)
                continue;

            if (sig.Count == 1 && sig[0].Kind == MuteTokenKind.BraceOpen)
            {
                lineIdx = look;
                braceLine = look;
                braceCol = sig[0].StartCol;
                return true;
            }

            return false;
        }

        return false;
    }

    private static void ParseInputTextStatement(
        List<MuteToken> significant,
        int kwIdx,
        int lineIdx,
        string filePath,
        MuteParsedScript result,
        List<MuteStatement> targetList)
    {
        var kwTok = significant[kwIdx];
        if (kwIdx + 1 >= significant.Count)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                kwTok.StartCol,
                "MUTE075",
                "Expected a target variable identifier after 'input_text' (e.g., input_text user)."));
            return;
        }

        var targetTok = significant[kwIdx + 1];
        if (targetTok.Kind != MuteTokenKind.Identifier || MuteKeywords.BannedIdentifiersAndFilenames.Contains(targetTok.Text))
        {
            if (MuteKeywords.BannedIdentifiersAndFilenames.Contains(targetTok.Text))
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    lineIdx,
                    targetTok.StartCol,
                    "MUTE075",
                    $"'{targetTok.Text}' is a reserved keyword and cannot be used as an 'input_text' variable name."));
            }
            else
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    lineIdx,
                    targetTok.StartCol,
                    "MUTE075",
                    $"Invalid 'input_text' target '{targetTok.Text}'. Expected a variable identifier (e.g., input_text user)."));
            }
            return;
        }

        if (kwIdx + 2 < significant.Count)
        {
            var extra = significant[kwIdx + 2];
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                extra.StartCol,
                "MUTE075",
                $"Unexpected token '{extra.Text}' after 'input_text {targetTok.Text}'."));
        }

        result.DeclaredVariables.Add(targetTok.Text);
        targetList.Add(new MuteInputStatement(targetTok.Text, lineIdx, targetTok.StartCol));
    }

    private static void ParseInputChoiceStatement(
        List<MuteToken> firstLineSig,
        int kwIdx,
        ref int lineIdx,
        string filePath,
        MuteParsedScript result,
        List<MuteStatement> targetList)
    {
        var kwTok = firstLineSig[kwIdx];
        int startLine = lineIdx;

        if (kwIdx + 1 >= firstLineSig.Count)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                startLine,
                kwTok.StartCol,
                "MUTE088",
                "Expected a target variable identifier and '[' after 'input_choice' (e.g., input_choice decision [)."));
            return;
        }

        var targetTok = firstLineSig[kwIdx + 1];
        if (targetTok.Kind != MuteTokenKind.Identifier || MuteKeywords.BannedIdentifiersAndFilenames.Contains(targetTok.Text))
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                startLine,
                targetTok.StartCol,
                "MUTE088",
                MuteKeywords.BannedIdentifiersAndFilenames.Contains(targetTok.Text)
                    ? $"'{targetTok.Text}' is a reserved keyword and cannot be used as an 'input_choice' variable name."
                    : $"Invalid 'input_choice' target '{targetTok.Text}'. Expected a variable identifier."));
            return;
        }

        result.DeclaredVariables.Add(targetTok.Text);

        // Locate opening '[' on this line or next non-empty line
        var bodyTokens = new List<MuteToken>();
        int openBracketLine = startLine;
        int openBracketCol = targetTok.EndCol;
        bool foundOpenBracket = false;
        bool foundCloseBracket = false;
        int endLine = startLine;

        if (kwIdx + 2 < firstLineSig.Count)
        {
            if (firstLineSig[kwIdx + 2].Kind != MuteTokenKind.BracketOpen)
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    startLine,
                    firstLineSig[kwIdx + 2].StartCol,
                    "MUTE088",
                    $"Expected '[' after 'input_choice {targetTok.Text}', got '{firstLineSig[kwIdx + 2].Text}'."));
                return;
            }

            foundOpenBracket = true;
            openBracketCol = firstLineSig[kwIdx + 2].StartCol;

            for (int t = kwIdx + 3; t < firstLineSig.Count; t++)
            {
                if (firstLineSig[t].Kind == MuteTokenKind.BracketClose)
                {
                    foundCloseBracket = true;
                    if (t + 1 < firstLineSig.Count)
                    {
                        result.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Error,
                            filePath,
                            startLine,
                            firstLineSig[t + 1].StartCol,
                            "MUTE088",
                            $"Unexpected token '{firstLineSig[t + 1].Text}' after closing ']'."));
                    }
                    break;
                }
                bodyTokens.Add(firstLineSig[t]);
            }
        }
        else
        {
            // Look for '[' on next non-blank line
            for (int look = lineIdx + 1; look < result.LineTokens.Count; look++)
            {
                var sig = GetSignificantTokens(result.LineTokens[look]);
                if (sig.Count == 0)
                    continue;

                if (sig[0].Kind == MuteTokenKind.BracketOpen)
                {
                    foundOpenBracket = true;
                    openBracketLine = look;
                    openBracketCol = sig[0].StartCol;
                    lineIdx = look;
                    endLine = look;

                    for (int t = 1; t < sig.Count; t++)
                    {
                        if (sig[t].Kind == MuteTokenKind.BracketClose)
                        {
                            foundCloseBracket = true;
                            break;
                        }
                        bodyTokens.Add(sig[t]);
                    }
                }
                break;
            }
        }

        if (!foundOpenBracket)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                startLine,
                targetTok.EndCol,
                "MUTE088",
                $"Expected '[' after 'input_choice {targetTok.Text}' to list options."));
            return;
        }

        // Continue scanning lines until matching ']'
        while (!foundCloseBracket && lineIdx + 1 < result.LineTokens.Count)
        {
            int nextLine = lineIdx + 1;
            var sig = GetSignificantTokens(result.LineTokens[nextLine]);
            if (sig.Count == 0)
            {
                lineIdx = nextLine;
                endLine = nextLine;
                continue;
            }

            // Auto-recover if the user left '[' unclosed and started a new top-level block
            if (sig[0].Kind is MuteTokenKind.BraceClose or MuteTokenKind.KeywordStoryline or MuteTokenKind.KeywordSwitch or
                MuteTokenKind.KeywordWhile or MuteTokenKind.KeywordJump or MuteTokenKind.KeywordReturn or MuteTokenKind.KeywordCredits or
                MuteTokenKind.KeywordInputChoice or MuteTokenKind.KeywordInputText or MuteTokenKind.KeywordGlobal or MuteTokenKind.KeywordChar)
            {
                break;
            }

            lineIdx = nextLine;
            endLine = nextLine;

            for (int t = 0; t < sig.Count; t++)
            {
                if (sig[t].Kind == MuteTokenKind.BracketClose)
                {
                    foundCloseBracket = true;
                    if (t + 1 < sig.Count)
                    {
                        result.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Error,
                            filePath,
                            nextLine,
                            sig[t + 1].StartCol,
                            "MUTE088",
                            $"Unexpected token '{sig[t + 1].Text}' after closing ']'."));
                    }
                    break;
                }
                bodyTokens.Add(sig[t]);
            }
        }

        if (!foundCloseBracket)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                openBracketLine,
                openBracketCol,
                "MUTE088",
                "Unclosed '[' in 'input_choice' block (missing closing ']')."));
        }

        var options = new List<MuteChoiceOption>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var tagSpansScratch = new List<MuteInlineTagSpan>();
        var dummySegments = new List<MuteDialogueSegment>();

        int pos = 0;
        while (pos < bodyTokens.Count)
        {
            if (bodyTokens[pos].Kind == MuteTokenKind.Comma)
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    bodyTokens[pos].Line,
                    bodyTokens[pos].StartCol,
                    "MUTE088",
                    "Unexpected leading ',' in 'input_choice' options."));
                pos++;
                continue;
            }

            var keyTok = bodyTokens[pos];
            if (keyTok.Kind is not (MuteTokenKind.DialogueString or MuteTokenKind.UnclosedString))
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    keyTok.Line,
                    keyTok.StartCol,
                    "MUTE088",
                    $"Expected quoted option key (e.g., \"option_id\": \"Choice label\"), got '{keyTok.Text}'."));
                pos++;
                continue;
            }
            pos++;

            if (pos >= bodyTokens.Count || bodyTokens[pos].Kind != MuteTokenKind.Colon)
            {
                int errLine = pos < bodyTokens.Count ? bodyTokens[pos].Line : keyTok.Line;
                int errCol = pos < bodyTokens.Count ? bodyTokens[pos].StartCol : keyTok.EndCol;
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    errLine,
                    errCol,
                    "MUTE088",
                    $"Expected ':' after choice key {keyTok.Text} (e.g., {keyTok.Text}: \"Display text\")."));
                continue;
            }
            pos++; // consume ':'

            if (pos >= bodyTokens.Count ||
                bodyTokens[pos].Kind is not (MuteTokenKind.DialogueString or MuteTokenKind.UnclosedString))
            {
                int errLine = pos < bodyTokens.Count ? bodyTokens[pos].Line : keyTok.Line;
                int errCol = pos < bodyTokens.Count ? bodyTokens[pos].StartCol : keyTok.EndCol;
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    errLine,
                    errCol,
                    "MUTE088",
                    $"Expected quoted display label after '{keyTok.Text}:'."));
                continue;
            }

            var labelTok = bodyTokens[pos];
            pos++;

            string keyStr = UnquoteString(keyTok.Text);
            if (string.IsNullOrEmpty(keyStr))
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    keyTok.Line,
                    keyTok.StartCol,
                    "MUTE088",
                    "Choice option key cannot be empty."));
            }
            else if (!seenKeys.Add(keyStr))
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    keyTok.Line,
                    keyTok.StartCol,
                    "MUTE088",
                    $"Duplicate choice key '{keyStr}' in 'input_choice {targetTok.Text}'."));
            }

            dummySegments.Clear();
            tagSpansScratch.Clear();
            string cleanLabel = MuteInlineDialogue.ParseDialogueToken(
                labelTok.Text,
                labelTok.StartCol,
                dummySegments,
                tagSpansScratch);

            var interpolations = new List<(string VariableName, int Column)>();
            bool warnedTypewriterTag = false;
            foreach (var span in tagSpansScratch)
            {
                int spanCol = labelTok.StartCol + span.RawTokenOffset;
                if (!span.IsValid && span.ErrorMessage != null)
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        filePath,
                        labelTok.Line,
                        spanCol,
                        span.Kind == MuteInlineTagKind.Interpolation ? "MUTE037" : "MUTE036",
                        span.ErrorMessage));
                }
                else if (span.Kind == MuteInlineTagKind.Interpolation && span.IsValid && span.VariableName != null)
                {
                    interpolations.Add((span.VariableName, spanCol));
                }
                else if (span.IsValid && span.Kind is MuteInlineTagKind.Pause or MuteInlineTagKind.Stop && !warnedTypewriterTag)
                {
                    warnedTypewriterTag = true;
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Warning,
                        filePath,
                        labelTok.Line,
                        spanCol,
                        "MUTE089",
                        "Inline '/p' and '/s' typewriter tags have no effect inside choice button labels."));
                }
            }

            if (string.IsNullOrWhiteSpace(MuteRichText.StripRichTextTags(cleanLabel)))
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Warning,
                    filePath,
                    labelTok.Line,
                    labelTok.StartCol,
                    "MUTE089",
                    $"Choice option '{keyStr}' has an empty display label."));
            }

            // Optional `if <condition>` guard on this option
            MuteExpr? guardExpr = null;
            if (pos < bodyTokens.Count && bodyTokens[pos].Kind == MuteTokenKind.KeywordIf)
            {
                var ifTok = bodyTokens[pos];
                pos++; // consume 'if'
                int condStart = pos;
                int parenDepth = 0;

                while (pos < bodyTokens.Count)
                {
                    var cur = bodyTokens[pos];
                    if (cur.Kind == MuteTokenKind.ParenOpen)
                    {
                        parenDepth++;
                        pos++;
                        continue;
                    }
                    if (cur.Kind == MuteTokenKind.ParenClose && parenDepth > 0)
                    {
                        parenDepth--;
                        pos++;
                        continue;
                    }

                    if (parenDepth == 0)
                    {
                        if (cur.Kind == MuteTokenKind.Comma)
                            break;

                        // Next option `"key":` on a subsequent line when comma was omitted
                        if (cur.Kind is MuteTokenKind.DialogueString or MuteTokenKind.UnclosedString &&
                            pos + 1 < bodyTokens.Count &&
                            bodyTokens[pos + 1].Kind == MuteTokenKind.Colon)
                        {
                            break;
                        }
                    }

                    pos++;
                }

                int condFallbackCol = condStart < bodyTokens.Count ? bodyTokens[condStart].StartCol : ifTok.EndCol;
                int condLine = condStart < bodyTokens.Count ? bodyTokens[condStart].Line : ifTok.Line;
                guardExpr = MuteExpressionParser.Parse(
                    bodyTokens,
                    condStart,
                    pos,
                    filePath,
                    condLine,
                    condFallbackCol,
                    result.Diagnostics);
            }

            if (pos < bodyTokens.Count && bodyTokens[pos].Kind == MuteTokenKind.Comma)
            {
                pos++; // optional comma separator
            }

            options.Add(new MuteChoiceOption(
                keyStr,
                cleanLabel,
                interpolations,
                guardExpr,
                keyTok.Line,
                keyTok.StartCol,
                labelTok.StartCol));
        }

        if (options.Count == 0)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                startLine,
                kwTok.StartCol,
                "MUTE088",
                "'input_choice' must define at least one choice option (e.g., \"yes\": \"Agree\")."));
        }

        var choiceStmt = new MuteInputChoiceStatement(targetTok.Text, options, startLine, targetTok.StartCol)
        {
            EndLine = endLine
        };
        targetList.Add(choiceStmt);
    }

    private static bool IsAssignmentStart(List<MuteToken> significant, int offset)
    {
        if (offset + 1 >= significant.Count)
            return false;

        var opKind = significant[offset + 1].Kind;
        return opKind is MuteTokenKind.OperatorEquals or MuteTokenKind.OperatorPlusAssign or MuteTokenKind.OperatorMinusAssign;
    }

    private static void ParseAssignmentStatement(
        List<MuteToken> significant,
        int offset,
        int lineIdx,
        string filePath,
        MuteParsedScript result,
        List<MuteStatement> targetList)
    {
        var lhsTok = significant[offset];
        var opTok = significant[offset + 1];

        if (lhsTok.Kind != MuteTokenKind.Identifier || MuteKeywords.BannedIdentifiersAndFilenames.Contains(lhsTok.Text))
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                lhsTok.StartCol,
                "MUTE075",
                $"Cannot assign to reserved keyword '{lhsTok.Text}'. Choose a non-reserved variable name."));
            return;
        }

        MuteAssignOp assignOp = opTok.Kind switch
        {
            MuteTokenKind.OperatorPlusAssign => MuteAssignOp.AddAssign,
            MuteTokenKind.OperatorMinusAssign => MuteAssignOp.SubAssign,
            _ => MuteAssignOp.Assign
        };

        var rhsExpr = MuteExpressionParser.Parse(
            significant,
            offset + 2,
            significant.Count,
            filePath,
            lineIdx,
            opTok.EndCol,
            result.Diagnostics);

        result.DeclaredVariables.Add(lhsTok.Text);
        targetList.Add(new MuteAssignmentStatement(
            lhsTok.Text,
            assignOp,
            opTok.Text,
            rhsExpr,
            lineIdx,
            lhsTok.StartCol,
            opTok.StartCol));
    }

    private static void ParseCharDeclaration(
        List<MuteToken> significant,
        int startIdx,
        bool isGlobal,
        bool insideBlock,
        int lineIdx,
        string filePath,
        MuteParsedScript result)
    {
        if (isGlobal && insideBlock)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                significant[0].StartCol,
                "MUTE084",
                "'global char' declarations must be placed at the top level of the script file."));
        }

        // Expected at startIdx: char <identifier> = "<DisplayName>"
        if (significant.Count < startIdx + 4 ||
            significant[startIdx + 1].Kind != MuteTokenKind.SpeakerIdentifier ||
            significant[startIdx + 2].Kind != MuteTokenKind.OperatorEquals ||
            significant[startIdx + 3].Kind != MuteTokenKind.DialogueString)
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                significant[0].StartCol,
                "MUTE010",
                isGlobal
                    ? "Invalid global character declaration. Expected format: global char mina = \"Mina\""
                    : "Invalid character declaration. Expected format: char mina = \"Mina\""));
            return;
        }

        var idToken = significant[startIdx + 1];
        string charId = idToken.Text;

        if (MuteKeywords.BannedIdentifiersAndFilenames.Contains(charId))
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                idToken.StartCol,
                "MUTE011",
                $"Character identifier '{charId}' is a reserved keyword and cannot be used."));
            return;
        }

        string displayName = UnquoteString(significant[startIdx + 3].Text);
        if (result.Characters.ContainsKey(charId))
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Warning,
                filePath,
                lineIdx,
                idToken.StartCol,
                "MUTE012",
                $"Duplicate character declaration for '{charId}'. Overwriting previous definition."));
        }

        result.Characters[charId] = new MuteCharDeclaration(charId, displayName, lineIdx, idToken.StartCol, isGlobal);
        result.DeclaredVariables.Add(charId);
    }

    private static void ParseLineBeats(
        string rawLine,
        List<MuteToken> significant,
        int lineIdx,
        int blockDepth,
        string filePath,
        MuteParsedScript result,
        ref bool pendingStandaloneSpeaker,
        ref string? activeParagraphSpeaker,
        ref int? activeSpeakerRawIndent,
        bool forceInlineNonContinuation = false)
    {
        int idx = 0;
        string? lineExplicitSpeaker = null;
        int lineStartCol = significant[0].StartCol;
        int preSpeakerEndCol = lineStartCol;

        // 1. Consume any leading *...* stage directive blocks that appear at the start of the line
        var preSpeakerDirectives = new List<MuteDirectiveItem>();
        bool consumedPreSpeakerDirectiveBlock = ConsumeDirectiveBlocks(
            significant,
            ref idx,
            lineIdx,
            filePath,
            result,
            preSpeakerDirectives,
            ref preSpeakerEndCol);

        // 2. Check for optional speaker identifier
        if (idx < significant.Count && significant[idx].Kind == MuteTokenKind.SpeakerIdentifier)
        {
            var speakerTok = significant[idx];
            lineExplicitSpeaker = speakerTok.Text;
            activeParagraphSpeaker = lineExplicitSpeaker;
            activeSpeakerRawIndent = forceInlineNonContinuation
                ? (Math.Max(0, blockDepth) * 2)
                : GetLeadingVisualIndent(rawLine);
            preSpeakerEndCol = speakerTok.EndCol;
            idx++;

            if (MuteKeywords.BannedIdentifiersAndFilenames.Contains(lineExplicitSpeaker))
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    lineIdx,
                    speakerTok.StartCol,
                    "MUTE020",
                    $"'{lineExplicitSpeaker}' is a reserved keyword and cannot be used as a speaker name."));
            }
            else if (!result.Characters.ContainsKey(lineExplicitSpeaker))
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    lineIdx,
                    speakerTok.StartCol,
                    "MUTE021",
                    $"Undeclared character '{lineExplicitSpeaker}'. Declare it first with: char {lineExplicitSpeaker} = \"Name\""));
            }

            if (idx >= significant.Count)
            {
                var headerBeat = new MuteStoryBeat
                {
                    Line = lineIdx,
                    StartCol = lineStartCol,
                    EndCol = speakerTok.EndCol,
                    ExplicitSpeakerId = lineExplicitSpeaker,
                    ParagraphSpeakerId = activeParagraphSpeaker,
                    StartsFreshBox = true,
                    IsStandaloneSpeakerHeader = true,
                    DialogueText = null
                };
                headerBeat.Directives.AddRange(preSpeakerDirectives);

                int beatIndex = result.Beats.Count;
                result.Beats.Add(headerBeat);
                result.LineToBeatIndices[lineIdx].Add(beatIndex);
                pendingStandaloneSpeaker = true;
                return;
            }
        }
        else
        {
            int rawVisualIndent = GetLeadingVisualIndent(rawLine);
            bool isIndented = !forceInlineNonContinuation &&
                              (activeParagraphSpeaker != null && activeSpeakerRawIndent.HasValue
                                  ? rawVisualIndent >= activeSpeakerRawIndent.Value + 2
                                  : IsIndentedContinuationLine(rawLine, blockDepth));
            if (isIndented)
            {
                pendingStandaloneSpeaker = false;
                if (activeParagraphSpeaker == null)
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Warning,
                        filePath,
                        lineIdx,
                        significant[0].StartCol,
                        "MUTE022",
                        "Indented continuation line has no active speaker above it; treating as narration."));
                }
            }
            else if (!pendingStandaloneSpeaker || forceInlineNonContinuation)
            {
                activeParagraphSpeaker = null;
                activeSpeakerRawIndent = null;
            }
        }

        // 3. Parse one or more beats on this line
        bool isFirstBeatOnLine = true;
        bool hasSeenDialogueOnLine = false;
        var tagSpansBuffer = new List<MuteInlineTagSpan>();

        while (idx < significant.Count || isFirstBeatOnLine)
        {
            int beatStartCol = isFirstBeatOnLine
                ? lineStartCol
                : significant[idx].StartCol;
            int beatEndCol = isFirstBeatOnLine ? preSpeakerEndCol : beatStartCol;

            var directives = new List<MuteDirectiveItem>();
            bool consumedDirectiveBlock = false;

            if (isFirstBeatOnLine && (preSpeakerDirectives.Count > 0 || consumedPreSpeakerDirectiveBlock))
            {
                directives.AddRange(preSpeakerDirectives);
                preSpeakerDirectives.Clear();
                consumedDirectiveBlock = true;
            }

            if (ConsumeDirectiveBlocks(significant, ref idx, lineIdx, filePath, result, directives, ref beatEndCol))
            {
                consumedDirectiveBlock = true;
            }

            string? dialogueText = null;
            int dialogueStartCol = -1;
            var dialogueSegments = new List<MuteDialogueSegment>();
            var interpolations = new List<(string VariableName, int Column)>();

            if (idx < significant.Count &&
                (significant[idx].Kind == MuteTokenKind.DialogueString ||
                 significant[idx].Kind == MuteTokenKind.UnclosedString))
            {
                var strTok = significant[idx];
                dialogueStartCol = strTok.StartCol;
                string cleanDialogue = MuteInlineDialogue.ParseDialogueToken(
                    strTok.Text,
                    strTok.StartCol,
                    dialogueSegments,
                    tagSpansBuffer);

                foreach (var tagSpan in tagSpansBuffer)
                {
                    int spanCol = strTok.StartCol + tagSpan.RawTokenOffset;
                    if (!tagSpan.IsValid && tagSpan.ErrorMessage != null)
                    {
                        result.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Error,
                            filePath,
                            lineIdx,
                            spanCol,
                            tagSpan.Kind == MuteInlineTagKind.Interpolation ? "MUTE037" : "MUTE036",
                            tagSpan.ErrorMessage));
                    }
                    else if (tagSpan.Kind == MuteInlineTagKind.Interpolation && tagSpan.IsValid && tagSpan.VariableName != null)
                    {
                        interpolations.Add((tagSpan.VariableName, spanCol));
                    }
                }

                dialogueText = cleanDialogue;
                beatEndCol = strTok.EndCol;
                idx++;
            }

            if (directives.Count == 0 && dialogueText == null)
            {
                if (consumedDirectiveBlock)
                {
                    if (isFirstBeatOnLine && lineExplicitSpeaker != null)
                    {
                        var partialSpeakerBeat = new MuteStoryBeat
                        {
                            Line = lineIdx,
                            StartCol = beatStartCol,
                            EndCol = beatEndCol,
                            ExplicitSpeakerId = lineExplicitSpeaker,
                            ParagraphSpeakerId = activeParagraphSpeaker,
                            StartsFreshBox = true,
                            IsStandaloneSpeakerHeader = true,
                            DialogueText = null
                        };
                        int bIdx = result.Beats.Count;
                        result.Beats.Add(partialSpeakerBeat);
                        result.LineToBeatIndices[lineIdx].Add(bIdx);
                        pendingStandaloneSpeaker = true;
                    }
                    isFirstBeatOnLine = false;
                    if (idx >= significant.Count)
                        break;
                    continue;
                }

                if (idx < significant.Count)
                {
                    var stray = significant[idx];
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        filePath,
                        lineIdx,
                        stray.StartCol,
                        "MUTE035",
                        $"Unexpected token '{stray.Text}'. Wrap stage directions in *...* and dialogue in \"...\"."));
                    idx++;
                }

                isFirstBeatOnLine = false;
                if (idx >= significant.Count)
                    break;
                continue;
            }

            bool startsFreshBox = false;
            if (dialogueText != null)
            {
                if (!hasSeenDialogueOnLine)
                {
                    startsFreshBox = true;
                    hasSeenDialogueOnLine = true;
                }
                pendingStandaloneSpeaker = false;
            }
            else if (directives.Any(d => string.Equals(d.Category, "clear", StringComparison.OrdinalIgnoreCase)))
            {
                pendingStandaloneSpeaker = false;
            }

            string? effectiveExplicitSpeaker = isFirstBeatOnLine
                ? (lineExplicitSpeaker ?? activeParagraphSpeaker)
                : null;

            var beat = new MuteStoryBeat
            {
                Line = lineIdx,
                StartCol = beatStartCol,
                EndCol = beatEndCol,
                ExplicitSpeakerId = effectiveExplicitSpeaker,
                ParagraphSpeakerId = activeParagraphSpeaker,
                StartsFreshBox = startsFreshBox,
                IsStandaloneSpeakerHeader = false,
                DialogueText = dialogueText,
                DialogueStartCol = dialogueStartCol
            };
            beat.Directives.AddRange(directives);
            beat.DialogueSegments.AddRange(dialogueSegments);
            beat.Interpolations.AddRange(interpolations);

            int addedIdx = result.Beats.Count;
            result.Beats.Add(beat);
            result.LineToBeatIndices[lineIdx].Add(addedIdx);

            isFirstBeatOnLine = false;
            if (idx >= significant.Count)
                break;
        }
    }

    private static bool ConsumeDirectiveBlocks(
        List<MuteToken> significant,
        ref int idx,
        int lineIdx,
        string filePath,
        MuteParsedScript result,
        List<MuteDirectiveItem> directives,
        ref int beatEndCol)
    {
        bool consumedAnyBlock = false;

        while (idx < significant.Count &&
               (significant[idx].Kind == MuteTokenKind.DirectiveDelimiter ||
                significant[idx].Kind == MuteTokenKind.KeywordClear))
        {
            if (significant[idx].Kind == MuteTokenKind.KeywordClear)
            {
                var clearTok = significant[idx];
                directives.Add(new MuteDirectiveItem("clear", null, clearTok.Line, clearTok.StartCol, clearTok.EndCol));
                beatEndCol = clearTok.EndCol;
                consumedAnyBlock = true;
                idx++;
                continue;
            }

            consumedAnyBlock = true;
            int openStarCol = significant[idx].StartCol;
            beatEndCol = significant[idx].EndCol;
            idx++; // skip opening '*'

            int itemsInThisBlock = 0;
            bool wasUnclosed = false;
            string? blockSubjectOverride = null;

            while (idx < significant.Count &&
                   significant[idx].Kind != MuteTokenKind.DirectiveDelimiter &&
                   significant[idx].Kind != MuteTokenKind.UnclosedDirective)
            {
                if (significant[idx].Kind == MuteTokenKind.DirectiveComma)
                {
                    var commaTok = significant[idx];
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        filePath,
                        lineIdx,
                        commaTok.StartCol,
                        "MUTE032",
                        "Commas ',' are not used in directive blocks; separate directives with spaces (e.g., *expression.annoyed position.left*)."));
                    idx++;
                    continue;
                }

                if (significant[idx].Kind == MuteTokenKind.DirectiveCategory)
                {
                    var catTok = significant[idx];
                    string category = catTok.Text;
                    int dirEndCol = catTok.EndCol;
                    string? target = null;
                    idx++;

                    if (idx < significant.Count &&
                        significant[idx].Kind == MuteTokenKind.DirectiveDot &&
                        significant[idx].StartCol == catTok.EndCol)
                    {
                        var dotTok = significant[idx];
                        dirEndCol = dotTok.EndCol;
                        idx++; // skip '.'

                        if (idx < significant.Count &&
                            significant[idx].Kind == MuteTokenKind.DirectiveTarget &&
                            significant[idx].StartCol == dotTok.EndCol)
                        {
                            var targetTok = significant[idx];
                            target = targetTok.Text;
                            dirEndCol = targetTok.EndCol;
                            idx++;

                            if (idx + 1 < significant.Count &&
                                significant[idx].Kind == MuteTokenKind.DirectiveDot &&
                                significant[idx].StartCol == targetTok.EndCol &&
                                significant[idx + 1].Kind == MuteTokenKind.DirectiveTarget &&
                                significant[idx + 1].StartCol == significant[idx].EndCol)
                            {
                                target = $"{target}.{significant[idx + 1].Text}";
                                dirEndCol = significant[idx + 1].EndCol;
                                idx += 2;
                            }
                        }
                        else
                        {
                            result.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                filePath,
                                lineIdx,
                                catTok.StartCol,
                                "MUTE030",
                                $"Directive '{category}.' is missing a target value immediately after the dot (no spaces allowed)."));
                        }
                    }

                    if (string.Equals(category, "show", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrEmpty(target))
                    {
                        blockSubjectOverride = target;
                    }

                    var dirItem = new MuteDirectiveItem(
                        category,
                        target,
                        lineIdx,
                        catTok.StartCol,
                        dirEndCol,
                        blockSubjectOverride);
                    directives.Add(dirItem);
                    itemsInThisBlock++;
                }
                else
                {
                    var unexpectedTok = significant[idx];
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        filePath,
                        lineIdx,
                        unexpectedTok.StartCol,
                        "MUTE030",
                        $"Unexpected token '{unexpectedTok.Text}' in directive block."));
                    idx++;
                }
            }

            if (idx < significant.Count &&
                (significant[idx].Kind == MuteTokenKind.DirectiveDelimiter ||
                 significant[idx].Kind == MuteTokenKind.UnclosedDirective))
            {
                wasUnclosed = significant[idx].Kind == MuteTokenKind.UnclosedDirective;
                beatEndCol = significant[idx].EndCol;
                idx++;
            }

            if (!wasUnclosed && itemsInThisBlock == 0)
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Warning,
                    filePath,
                    lineIdx,
                    openStarCol,
                    "MUTE031",
                    "Empty directive block '**'."));
            }
        }

        return consumedAnyBlock;
    }

    private static void CompileTopLevelRuntimeOps(MuteParsedScript result)
    {
        var ops = result.RuntimeOps;
        bool hasTopLevelExec = false;

        for (int i = 0; i < result.Statements.Count; i++)
        {
            var stmt = result.Statements[i];
            if (stmt is MuteStorylineStatement storyline)
            {
                int skipJumpIdx = ops.Count;
                ops.Add(new MuteJumpRuntimeOp(-1, storyline.StartLine));

                if (!string.IsNullOrEmpty(storyline.Name) && !result.StorylineEntryPcs.ContainsKey(storyline.Name))
                {
                    result.StorylineEntryPcs[storyline.Name] = ops.Count;
                }

                CompileRuntimeOps(storyline.Body, ops, loopContext: null);
                ops.Add(new MuteHaltRuntimeOp(storyline.EndLine));

                ops[skipJumpIdx] = new MuteJumpRuntimeOp(ops.Count, storyline.StartLine);
                continue;
            }

            if (stmt is MuteCharDeclStatement)
                continue;

            if (stmt is MuteAssignmentStatement topAssign &&
                (topAssign.IsGlobal || (topAssign.Op == MuteAssignOp.Assign && !hasTopLevelExec)))
            {
                ops.Add(new MuteAssignRuntimeOp(topAssign));
                continue;
            }

            hasTopLevelExec = true;
            CompileSingleStatement(stmt, ops, loopContext: null);
        }

        result.HasTopLevelExecutableOps = hasTopLevelExec;
    }

    private static void CompileRuntimeOps(
        IReadOnlyList<MuteStatement> statements,
        List<MuteRuntimeOp> ops,
        LoopCompileContext? loopContext)
    {
        for (int i = 0; i < statements.Count; i++)
        {
            CompileSingleStatement(statements[i], ops, loopContext);
        }
    }

    private static void CompileSingleStatement(
        MuteStatement stmt,
        List<MuteRuntimeOp> ops,
        LoopCompileContext? loopContext)
    {
        switch (stmt)
        {
            case MuteBeatStatement beatStmt:
                ops.Add(new MuteBeatRuntimeOp(beatStmt.BeatIndex, beatStmt.Beat.Line));
                break;

            case MuteAssignmentStatement assignStmt:
                ops.Add(new MuteAssignRuntimeOp(assignStmt));
                break;

            case MuteInputStatement inputStmt:
                ops.Add(new MuteInputRuntimeOp(inputStmt));
                break;

            case MuteInputChoiceStatement choiceStmt:
                ops.Add(new MuteInputChoiceRuntimeOp(choiceStmt));
                break;

            case MuteJumpStatement jumpStmt:
                ops.Add(new MuteJumpStorylineRuntimeOp(jumpStmt.TargetStoryline, jumpStmt.Line));
                break;

            case MuteReturnStatement returnStmt:
                ops.Add(new MuteHaltRuntimeOp(returnStmt.Line));
                break;

            case MuteCreditsStatement creditsStmt:
                ops.Add(new MuteCreditsRuntimeOp(creditsStmt.TargetCredits, creditsStmt.Line));
                break;

            case MuteBreakStatement breakStmt:
                if (loopContext != null)
                {
                    loopContext.BreakJumpIndices.Add(ops.Count);
                    ops.Add(new MuteJumpRuntimeOp(-1, breakStmt.Line));
                }
                break;

            case MuteContinueStatement continueStmt:
                if (loopContext != null)
                {
                    ops.Add(new MuteJumpRuntimeOp(loopContext.ContinuePc, continueStmt.Line));
                }
                break;

            case MuteWhileStatement whileStmt:
            {
                int loopStartPc = ops.Count;
                int exitJumpIdx = ops.Count;
                ops.Add(new MuteJumpIfFalseRuntimeOp(whileStmt.Condition, -1, whileStmt.HeaderLine));

                var innerLoop = new LoopCompileContext { ContinuePc = loopStartPc };
                CompileRuntimeOps(whileStmt.Body, ops, innerLoop);

                ops.Add(new MuteJumpRuntimeOp(loopStartPc, whileStmt.BodyEndLine));

                int loopEndPc = ops.Count;
                ops[exitJumpIdx] = ((MuteJumpIfFalseRuntimeOp)ops[exitJumpIdx]) with { TargetPc = loopEndPc };
                for (int b = 0; b < innerLoop.BreakJumpIndices.Count; b++)
                {
                    int brkIdx = innerLoop.BreakJumpIndices[b];
                    ops[brkIdx] = ((MuteJumpRuntimeOp)ops[brkIdx]) with { TargetPc = loopEndPc };
                }
                break;
            }

            case MuteSwitchStatement switchStmt:
            {
                var caseDispatchPatches = new List<(int OpIndex, int CaseIndex)>();
                int defaultJumpOpIndex = -1;
                int defaultCaseIndex = -1;

                for (int c = 0; c < switchStmt.Cases.Count; c++)
                {
                    var branch = switchStmt.Cases[c];
                    if (branch.IsDefault)
                    {
                        if (defaultCaseIndex < 0)
                            defaultCaseIndex = c;
                        continue;
                    }

                    for (int v = 0; v < branch.Values.Count; v++)
                    {
                        caseDispatchPatches.Add((ops.Count, c));
                        ops.Add(new MuteJumpIfEqualRuntimeOp(switchStmt.Target, branch.Values[v], -1, branch.HeaderLine));
                    }
                }

                defaultJumpOpIndex = ops.Count;
                ops.Add(new MuteJumpRuntimeOp(-1, switchStmt.EndLine));

                var branchEntryPcs = new int[switchStmt.Cases.Count];
                var endJumpIndices = new List<int>(switchStmt.Cases.Count);

                for (int c = 0; c < switchStmt.Cases.Count; c++)
                {
                    var branch = switchStmt.Cases[c];
                    branchEntryPcs[c] = ops.Count;
                    CompileRuntimeOps(branch.Body, ops, loopContext);
                    endJumpIndices.Add(ops.Count);
                    ops.Add(new MuteJumpRuntimeOp(-1, branch.BodyEndLine));
                }

                int switchEndPc = ops.Count;

                for (int p = 0; p < caseDispatchPatches.Count; p++)
                {
                    var (opIdx, caseIdx) = caseDispatchPatches[p];
                    var prev = (MuteJumpIfEqualRuntimeOp)ops[opIdx];
                    ops[opIdx] = prev with { TargetPc = branchEntryPcs[caseIdx] };
                }

                int defaultTargetPc = defaultCaseIndex >= 0 ? branchEntryPcs[defaultCaseIndex] : switchEndPc;
                ops[defaultJumpOpIndex] = ((MuteJumpRuntimeOp)ops[defaultJumpOpIndex]) with { TargetPc = defaultTargetPc };

                for (int e = 0; e < endJumpIndices.Count; e++)
                {
                    int jmpIdx = endJumpIndices[e];
                    ops[jmpIdx] = ((MuteJumpRuntimeOp)ops[jmpIdx]) with { TargetPc = switchEndPc };
                }
                break;
            }

            case MuteIfChainStatement chainStmt:
            {
                var endJumpIndices = new List<int>(chainStmt.Branches.Count);
                for (int b = 0; b < chainStmt.Branches.Count; b++)
                {
                    var branch = chainStmt.Branches[b];
                    int jumpFalseIndex = -1;
                    if (branch.Condition != null)
                    {
                        jumpFalseIndex = ops.Count;
                        ops.Add(new MuteJumpIfFalseRuntimeOp(branch.Condition, -1, branch.HeaderLine));
                    }

                    CompileRuntimeOps(branch.Body, ops, loopContext);

                    if (b + 1 < chainStmt.Branches.Count)
                    {
                        endJumpIndices.Add(ops.Count);
                        ops.Add(new MuteJumpRuntimeOp(-1, branch.BodyEndLine));
                    }

                    if (jumpFalseIndex >= 0)
                    {
                        var prevJumpFalse = (MuteJumpIfFalseRuntimeOp)ops[jumpFalseIndex];
                        ops[jumpFalseIndex] = prevJumpFalse with { TargetPc = ops.Count };
                    }
                }

                int endPc = ops.Count;
                for (int j = 0; j < endJumpIndices.Count; j++)
                {
                    int jumpIdx = endJumpIndices[j];
                    var prevJump = (MuteJumpRuntimeOp)ops[jumpIdx];
                    ops[jumpIdx] = prevJump with { TargetPc = endPc };
                }
                break;
            }
        }
    }

    public static string UnquoteString(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        int start = raw[0] == '"' ? 1 : 0;
        var sb = new System.Text.StringBuilder(raw.Length);
        for (int i = start; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c == '\\' && i + 1 < raw.Length)
            {
                char next = raw[i + 1];
                sb.Append(next switch
                {
                    'n' => '\n',
                    't' => '\t',
                    '"' => '"',
                    '\\' => '\\',
                    '/' => '/',
                    _ => next
                });
                i++;
                continue;
            }
            if (c == '"' && i == raw.Length - 1)
                break;
            sb.Append(c);
        }
        return sb.ToString();
    }
}
