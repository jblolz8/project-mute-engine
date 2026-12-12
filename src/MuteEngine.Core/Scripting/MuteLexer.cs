namespace MuteEngine.Core.Scripting;

public static class MuteLexer
{
    /// <summary>
    /// Returns true if the line is a control-flow, input, storyline, switch, loop, brace/bracket, or variable assignment line
    /// (where <c>*</c> is multiplication rather than a <c>*...*</c> stage directive block).
    /// </summary>
    public static bool IsControlOrExpressionLine(string? lineText)
    {
        return ClassifyLineMode(lineText.AsSpan()) == LineLexMode.ExpressionOrControl;
    }

    /// <summary>
    /// Returns true if the line is a <c>char</c> declaration, control-flow, input, brace, or assignment line.
    /// </summary>
    public static bool IsNonBeatStatementLine(string? lineText)
    {
        return ClassifyLineMode(lineText.AsSpan()) != LineLexMode.StoryBeat;
    }

    private enum LineLexMode
    {
        StoryBeat,
        CharDeclaration,
        ExpressionOrControl
    }

    private static LineLexMode ClassifyLineMode(ReadOnlySpan<char> lineSpan)
    {
        if (lineSpan.IsEmpty)
            return LineLexMode.StoryBeat;

        int n = lineSpan.Length;
        int i = 0;
        while (i < n && char.IsWhiteSpace(lineSpan[i]))
            i++;

        if (i >= n || (i + 1 < n && lineSpan[i] == '/' && lineSpan[i + 1] == '/'))
            return LineLexMode.StoryBeat;

        // Leading '[' or ']' (choice list delimiters)
        if (lineSpan[i] == '[' || lineSpan[i] == ']')
            return LineLexMode.ExpressionOrControl;

        // Leading quoted string followed by ':' (choice option line `"key": "Label" ...`)
        if (lineSpan[i] == '"')
        {
            int q = i + 1;
            while (q < n)
            {
                if (lineSpan[q] == '\\' && q + 1 < n)
                {
                    q += 2;
                    continue;
                }
                if (lineSpan[q] == '"')
                {
                    q++;
                    break;
                }
                q++;
            }

            while (q < n && char.IsWhiteSpace(lineSpan[q]))
                q++;

            if (q < n && (lineSpan[q] == ':' || lineSpan[q] == ']'))
                return LineLexMode.ExpressionOrControl;

            return LineLexMode.StoryBeat;
        }

        // Leading '{' or '}' (e.g. `}`, `} else {`, `} else if ... {`)
        bool sawLeadingBrace = false;
        while (i < n && (lineSpan[i] == '{' || lineSpan[i] == '}'))
        {
            sawLeadingBrace = true;
            i++;
            while (i < n && char.IsWhiteSpace(lineSpan[i]))
                i++;
        }

        if (sawLeadingBrace && (i >= n || (i + 1 < n && lineSpan[i] == '/' && lineSpan[i + 1] == '/')))
            return LineLexMode.ExpressionOrControl;

        if (i >= n || !(char.IsLetter(lineSpan[i]) || lineSpan[i] == '_'))
            return sawLeadingBrace ? LineLexMode.ExpressionOrControl : LineLexMode.StoryBeat;

        int wordStart = i;
        while (i < n && (char.IsLetterOrDigit(lineSpan[i]) || lineSpan[i] == '_'))
            i++;

        ReadOnlySpan<char> firstWord = lineSpan.Slice(wordStart, i - wordStart);

        if (!sawLeadingBrace && firstWord.SequenceEqual("char"))
        {
            return LineLexMode.CharDeclaration;
        }

        if (!sawLeadingBrace && firstWord.SequenceEqual("global"))
        {
            int afterGlobal = i;
            while (afterGlobal < n && char.IsWhiteSpace(lineSpan[afterGlobal]))
                afterGlobal++;

            int secondStart = afterGlobal;
            while (afterGlobal < n && (char.IsLetterOrDigit(lineSpan[afterGlobal]) || lineSpan[afterGlobal] == '_'))
                afterGlobal++;

            ReadOnlySpan<char> secondWord = lineSpan.Slice(secondStart, afterGlobal - secondStart);
            return secondWord.SequenceEqual("char")
                ? LineLexMode.CharDeclaration
                : LineLexMode.ExpressionOrControl;
        }

        if (firstWord.SequenceEqual("storyline") ||
            firstWord.SequenceEqual("jump") ||
            firstWord.SequenceEqual("return") ||
            firstWord.SequenceEqual("credits") ||
            firstWord.SequenceEqual("if") ||
            firstWord.SequenceEqual("else") ||
            firstWord.SequenceEqual("elif") ||
            firstWord.SequenceEqual("switch") ||
            firstWord.SequenceEqual("case") ||
            firstWord.SequenceEqual("default") ||
            firstWord.SequenceEqual("while") ||
            firstWord.SequenceEqual("break") ||
            firstWord.SequenceEqual("continue") ||
            firstWord.SequenceEqual("input") ||
            firstWord.SequenceEqual("input_text") ||
            firstWord.SequenceEqual("input_choice"))
        {
            return LineLexMode.ExpressionOrControl;
        }

        // Check if followed by assignment operator: `=`, `+=`, `-=`
        while (i < n && char.IsWhiteSpace(lineSpan[i]))
            i++;

        if (i < n)
        {
            if (lineSpan[i] == '=' && (i + 1 >= n || lineSpan[i + 1] != '='))
                return LineLexMode.ExpressionOrControl;

            if ((lineSpan[i] == '+' || lineSpan[i] == '-') && i + 1 < n && lineSpan[i + 1] == '=')
                return LineLexMode.ExpressionOrControl;
        }

        return sawLeadingBrace ? LineLexMode.ExpressionOrControl : LineLexMode.StoryBeat;
    }

    public static List<MuteToken> TokenizeLine(string lineText, int lineIndex)
    {
        var tokens = new List<MuteToken>();
        if (string.IsNullOrEmpty(lineText))
            return tokens;

        TokenizeSlice(lineText, 0, lineIndex, tokens);
        return tokens;
    }

    public static List<MuteToken> TokenizeExpressionLine(string lineText, int lineIndex)
    {
        var tokens = new List<MuteToken>();
        if (string.IsNullOrEmpty(lineText))
            return tokens;

        TokenizeExpressionOrControlSlice(lineText, 0, lineIndex, tokens);
        return tokens;
    }

    private static void TokenizeSlice(string lineText, int startOffset, int lineIndex, List<MuteToken> tokens)
    {
        int n = lineText.Length;
        if (startOffset >= n)
            return;

        LineLexMode mode = ClassifyLineMode(lineText.AsSpan(startOffset));
        if (mode == LineLexMode.ExpressionOrControl)
        {
            TokenizeExpressionOrControlSlice(lineText, startOffset, lineIndex, tokens);
            return;
        }

        int i = startOffset;
        int significantWordsSeen = 0;

        while (i < n)
        {
            char c = lineText[i];

            // 1. Whitespace
            if (char.IsWhiteSpace(c))
            {
                int start = i;
                while (i < n && char.IsWhiteSpace(lineText[i]))
                    i++;
                tokens.Add(new MuteToken(MuteTokenKind.Whitespace, lineIndex, start, i - start, lineText[start..i]));
                continue;
            }

            // 2. Comment //
            if (c == '/' && i + 1 < n && lineText[i + 1] == '/')
            {
                tokens.Add(new MuteToken(MuteTokenKind.Comment, lineIndex, i, n - i, lineText[i..]));
                break;
            }

            // 3. Equals operator '='
            if (c == '=')
            {
                tokens.Add(new MuteToken(MuteTokenKind.OperatorEquals, lineIndex, i, 1, "="));
                i++;
                significantWordsSeen++;
                continue;
            }

            // 3b. Braces on beat lines (for diagnostics if misplaced)
            if (c == '{' || c == '}')
            {
                tokens.Add(new MuteToken(
                    c == '{' ? MuteTokenKind.BraceOpen : MuteTokenKind.BraceClose,
                    lineIndex,
                    i,
                    1,
                    c.ToString()));
                i++;
                significantWordsSeen++;
                continue;
            }

            // 4. Dialogue / String literal "..."
            if (c == '"')
            {
                ReadQuotedStringToken(lineText, lineIndex, ref i, tokens);
                significantWordsSeen++;
                continue;
            }

            // 5. Stage Directive block *...*
            if (c == '*')
            {
                tokens.Add(new MuteToken(MuteTokenKind.DirectiveDelimiter, lineIndex, i, 1, "*"));
                i++;

                bool closed = false;
                while (i < n)
                {
                    if (lineText[i] == '*')
                    {
                        tokens.Add(new MuteToken(MuteTokenKind.DirectiveDelimiter, lineIndex, i, 1, "*"));
                        i++;
                        closed = true;
                        break;
                    }

                    if (char.IsWhiteSpace(lineText[i]))
                    {
                        int wsStart = i;
                        while (i < n && char.IsWhiteSpace(lineText[i]))
                            i++;
                        tokens.Add(new MuteToken(MuteTokenKind.Whitespace, lineIndex, wsStart, i - wsStart, lineText[wsStart..i]));
                        continue;
                    }

                    if (lineText[i] == ',')
                    {
                        tokens.Add(new MuteToken(MuteTokenKind.DirectiveComma, lineIndex, i, 1, ","));
                        i++;
                        continue;
                    }

                    if (lineText[i] == '.')
                    {
                        tokens.Add(new MuteToken(MuteTokenKind.DirectiveDot, lineIndex, i, 1, "."));
                        i++;
                        continue;
                    }

                    // Read directive identifier segment
                    int segStart = i;
                    while (i < n && lineText[i] != '*' && lineText[i] != ',' && lineText[i] != '.' && !char.IsWhiteSpace(lineText[i]))
                    {
                        i++;
                    }

                    if (i > segStart)
                    {
                        bool afterDot = tokens.Count > 0 && tokens[^1].Kind == MuteTokenKind.DirectiveDot;
                        var kind = afterDot ? MuteTokenKind.DirectiveTarget : MuteTokenKind.DirectiveCategory;
                        tokens.Add(new MuteToken(kind, lineIndex, segStart, i - segStart, lineText[segStart..i]));
                    }
                }

                if (!closed)
                {
                    tokens.Add(new MuteToken(MuteTokenKind.UnclosedDirective, lineIndex, i, 0, string.Empty));
                }

                significantWordsSeen++;
                continue;
            }

            // 6. Identifier or Keyword
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                int start = i;
                while (i < n && (char.IsLetterOrDigit(lineText[i]) || lineText[i] == '_'))
                    i++;

                string word = lineText[start..i];
                if (mode == LineLexMode.CharDeclaration && significantWordsSeen == 0 && string.Equals(word, "global", StringComparison.Ordinal))
                {
                    tokens.Add(new MuteToken(MuteTokenKind.KeywordGlobal, lineIndex, start, i - start, word));
                }
                else if (mode == LineLexMode.CharDeclaration && significantWordsSeen <= 1 && string.Equals(word, "char", StringComparison.Ordinal))
                {
                    tokens.Add(new MuteToken(MuteTokenKind.KeywordChar, lineIndex, start, i - start, word));
                }
                else if (mode == LineLexMode.StoryBeat && string.Equals(word, "clear", StringComparison.Ordinal))
                {
                    tokens.Add(new MuteToken(MuteTokenKind.KeywordClear, lineIndex, start, i - start, word));
                }
                else
                {
                    tokens.Add(new MuteToken(MuteTokenKind.SpeakerIdentifier, lineIndex, start, i - start, word));
                }

                significantWordsSeen++;
                continue;
            }

            // 7. Unknown character
            tokens.Add(new MuteToken(MuteTokenKind.Unknown, lineIndex, i, 1, lineText[i].ToString()));
            i++;
            significantWordsSeen++;
        }
    }

    private static void TokenizeExpressionOrControlSlice(string lineText, int startOffset, int lineIndex, List<MuteToken> tokens)
    {
        int i = startOffset;
        int n = lineText.Length;
        bool isCaseOrDefaultHeader = false;
        bool seenFirstSignificantToken = false;

        while (i < n)
        {
            char c = lineText[i];

            // 1. Whitespace
            if (char.IsWhiteSpace(c))
            {
                int start = i;
                while (i < n && char.IsWhiteSpace(lineText[i]))
                    i++;
                tokens.Add(new MuteToken(MuteTokenKind.Whitespace, lineIndex, start, i - start, lineText[start..i]));
                continue;
            }

            // 2. Comment //
            if (c == '/' && i + 1 < n && lineText[i + 1] == '/')
            {
                tokens.Add(new MuteToken(MuteTokenKind.Comment, lineIndex, i, n - i, lineText[i..]));
                break;
            }

            // 3. String literal "..."
            if (c == '"')
            {
                ReadQuotedStringToken(lineText, lineIndex, ref i, tokens);
                seenFirstSignificantToken = true;
                continue;
            }

            // 4. Number literal (integer or decimal)
            if (char.IsDigit(c))
            {
                int start = i;
                while (i < n && char.IsDigit(lineText[i]))
                    i++;

                if (i + 1 < n && lineText[i] == '.' && char.IsDigit(lineText[i + 1]))
                {
                    i++; // '.'
                    while (i < n && char.IsDigit(lineText[i]))
                        i++;
                }

                tokens.Add(new MuteToken(MuteTokenKind.NumberLiteral, lineIndex, start, i - start, lineText[start..i]));
                seenFirstSignificantToken = true;
                continue;
            }

            // 5. Identifiers, Keywords, Word Operators, Built-in Functions
            if (char.IsLetter(c) || c == '_')
            {
                int start = i;
                while (i < n && (char.IsLetterOrDigit(lineText[i]) || lineText[i] == '_'))
                    i++;

                string word = lineText[start..i];
                MuteTokenKind kind = word switch
                {
                    "global" => MuteTokenKind.KeywordGlobal,
                    "char" => MuteTokenKind.KeywordChar,
                    "storyline" => MuteTokenKind.KeywordStoryline,
                    "jump" => MuteTokenKind.KeywordJump,
                    "return" => MuteTokenKind.KeywordReturn,
                    "credits" => MuteTokenKind.KeywordCredits,
                    "input" => MuteTokenKind.KeywordInput,
                    "input_text" => MuteTokenKind.KeywordInputText,
                    "input_choice" => MuteTokenKind.KeywordInputChoice,
                    "if" => MuteTokenKind.KeywordIf,
                    "else" => MuteTokenKind.KeywordElse,
                    "elif" => MuteTokenKind.KeywordElif,
                    "switch" => MuteTokenKind.KeywordSwitch,
                    "case" => MuteTokenKind.KeywordCase,
                    "default" => MuteTokenKind.KeywordDefault,
                    "while" => MuteTokenKind.KeywordWhile,
                    "break" => MuteTokenKind.KeywordBreak,
                    "continue" => MuteTokenKind.KeywordContinue,
                    "true" or "false" => MuteTokenKind.KeywordBool,
                    _ when MuteKeywords.WordOperators.Contains(word) => MuteTokenKind.KeywordWordOperator,
                    _ when MuteKeywords.BuiltinFunctions.Contains(word) => MuteTokenKind.BuiltinFunction,
                    _ => MuteTokenKind.Identifier
                };

                if (!seenFirstSignificantToken && kind is MuteTokenKind.KeywordCase or MuteTokenKind.KeywordDefault)
                {
                    isCaseOrDefaultHeader = true;
                }

                seenFirstSignificantToken = true;
                tokens.Add(new MuteToken(kind, lineIndex, start, i - start, word));
                continue;
            }

            // 6. Two-character operators
            if (i + 1 < n)
            {
                char next = lineText[i + 1];
                MuteTokenKind? twoCharKind = (c, next) switch
                {
                    ('+', '=') => MuteTokenKind.OperatorPlusAssign,
                    ('-', '=') => MuteTokenKind.OperatorMinusAssign,
                    ('=', '=') => MuteTokenKind.OperatorEqEq,
                    ('!', '=') => MuteTokenKind.OperatorNotEq,
                    ('<', '=') => MuteTokenKind.OperatorLessEq,
                    ('>', '=') => MuteTokenKind.OperatorGreaterEq,
                    ('&', '&') => MuteTokenKind.OperatorAnd,
                    ('|', '|') => MuteTokenKind.OperatorOr,
                    _ => null
                };

                if (twoCharKind.HasValue)
                {
                    tokens.Add(new MuteToken(twoCharKind.Value, lineIndex, i, 2, lineText.Substring(i, 2)));
                    i += 2;
                    seenFirstSignificantToken = true;
                    continue;
                }
            }

            // 7. Single-character operators and delimiters
            MuteTokenKind? singleKind = c switch
            {
                '=' => MuteTokenKind.OperatorEquals,
                '<' => MuteTokenKind.OperatorLess,
                '>' => MuteTokenKind.OperatorGreater,
                '!' => MuteTokenKind.OperatorNot,
                '+' => MuteTokenKind.OperatorPlus,
                '-' => MuteTokenKind.OperatorMinus,
                '*' => MuteTokenKind.OperatorMultiply,
                '/' => MuteTokenKind.OperatorDivide,
                '%' => MuteTokenKind.OperatorModulo,
                '{' => MuteTokenKind.BraceOpen,
                '}' => MuteTokenKind.BraceClose,
                '[' => MuteTokenKind.BracketOpen,
                ']' => MuteTokenKind.BracketClose,
                '(' => MuteTokenKind.ParenOpen,
                ')' => MuteTokenKind.ParenClose,
                ':' => MuteTokenKind.Colon,
                ',' => MuteTokenKind.Comma,
                _ => null
            };

            if (singleKind.HasValue)
            {
                tokens.Add(new MuteToken(singleKind.Value, lineIndex, i, 1, c.ToString()));
                i++;
                seenFirstSignificantToken = true;

                // After `case ...:` or `default:`, re-classify and tokenize any inline statement tail!
                if (isCaseOrDefaultHeader && singleKind.Value == MuteTokenKind.Colon)
                {
                    TokenizeSlice(lineText, i, lineIndex, tokens);
                    return;
                }
                continue;
            }

            // 8. Unknown character
            tokens.Add(new MuteToken(MuteTokenKind.Unknown, lineIndex, i, 1, c.ToString()));
            i++;
            seenFirstSignificantToken = true;
        }
    }

    private static void ReadQuotedStringToken(string lineText, int lineIndex, ref int i, List<MuteToken> tokens)
    {
        int n = lineText.Length;
        int start = i;
        i++; // skip opening quote
        bool closed = false;
        while (i < n)
        {
            if (lineText[i] == '\\' && i + 1 < n)
            {
                i += 2;
                continue;
            }
            if (lineText[i] == '"')
            {
                i++;
                closed = true;
                break;
            }
            i++;
        }

        tokens.Add(new MuteToken(
            closed ? MuteTokenKind.DialogueString : MuteTokenKind.UnclosedString,
            lineIndex,
            start,
            i - start,
            lineText[start..i]));
    }
}
