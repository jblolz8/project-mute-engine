using System.Globalization;

namespace MuteEngine.Core.Scripting;

public enum MuteValueKind
{
    String,
    Number,
    Bool
}

public readonly record struct MuteValue(
    MuteValueKind Kind,
    string StringValue,
    double NumberValue,
    bool BoolValue)
{
    public static MuteValue EmptyString => new(MuteValueKind.String, string.Empty, 0.0, false);

    public static MuteValue FromString(string? value) =>
        new(MuteValueKind.String, value ?? string.Empty, 0.0, false);

    public static MuteValue FromNumber(double value) =>
        new(MuteValueKind.Number, string.Empty, double.IsNaN(value) || double.IsInfinity(value) ? 0.0 : value, false);

    public static MuteValue FromBool(bool value) =>
        new(MuteValueKind.Bool, string.Empty, 0.0, value);

    public string ToDisplayString()
    {
        return Kind switch
        {
            MuteValueKind.String => StringValue ?? string.Empty,
            MuteValueKind.Bool => BoolValue ? "true" : "false",
            MuteValueKind.Number => FormatNumber(NumberValue),
            _ => string.Empty
        };
    }

    public bool ValueEquals(MuteValue other)
    {
        if (Kind != other.Kind)
            return false;

        return Kind switch
        {
            MuteValueKind.String => string.Equals(StringValue, other.StringValue, StringComparison.Ordinal),
            MuteValueKind.Number => Math.Abs(NumberValue - other.NumberValue) < 1e-9,
            MuteValueKind.Bool => BoolValue == other.BoolValue,
            _ => false
        };
    }

    private static string FormatNumber(double val)
    {
        if (Math.Abs(val) < 1e15)
        {
            double rounded = Math.Round(val);
            if (Math.Abs(val - rounded) < 1e-9)
                return ((long)rounded).ToString(CultureInfo.InvariantCulture);
        }
        return val.ToString("G", CultureInfo.InvariantCulture);
    }
}

public enum MuteExprType
{
    Unknown,
    String,
    Number,
    Bool
}

public enum MuteAssignOp
{
    Assign,
    AddAssign,
    SubAssign
}

public enum MuteUnaryOp
{
    Not,
    Negate
}

public enum MuteBinaryOp
{
    Or,
    And,
    Equals,
    NotEquals,
    GreaterThan,
    LessThan,
    GreaterOrEqual,
    LessOrEqual,
    Add,
    Subtract,
    Multiply,
    Divide,
    Modulo
}

public abstract record MuteExpr(int Line, int StartCol, int EndCol);

public sealed record MuteLiteralExpr(
    MuteValue Value,
    int Line,
    int StartCol,
    int EndCol) : MuteExpr(Line, StartCol, EndCol);

public sealed record MuteVariableExpr(
    string Name,
    int Line,
    int StartCol,
    int EndCol) : MuteExpr(Line, StartCol, EndCol);

public sealed record MuteUnaryExpr(
    MuteUnaryOp Op,
    string OpText,
    MuteExpr Operand,
    int Line,
    int StartCol,
    int EndCol) : MuteExpr(Line, StartCol, EndCol);

public sealed record MuteBinaryExpr(
    MuteBinaryOp Op,
    string OpText,
    MuteExpr Left,
    MuteExpr Right,
    int Line,
    int StartCol,
    int EndCol) : MuteExpr(Line, StartCol, EndCol);

public sealed record MuteMatchInExpr(
    bool Negated,
    string OpText,
    MuteExpr Target,
    IReadOnlyList<MuteExpr> Candidates,
    int Line,
    int StartCol,
    int EndCol) : MuteExpr(Line, StartCol, EndCol);

public sealed record MuteCallExpr(
    string FunctionName,
    IReadOnlyList<MuteExpr> Arguments,
    int Line,
    int StartCol,
    int EndCol) : MuteExpr(Line, StartCol, EndCol);

public sealed record MuteErrorExpr(
    int Line,
    int StartCol,
    int EndCol) : MuteExpr(Line, StartCol, EndCol);

public static class MuteExpressionParser
{
    public static MuteExpr Parse(
        IReadOnlyList<MuteToken> tokens,
        int startIndex,
        int endExclusive,
        string filePath,
        int lineIdx,
        int fallbackCol,
        List<MuteDiagnostic> diagnostics)
    {
        if (startIndex >= endExclusive)
        {
            diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                fallbackCol,
                "MUTE072",
                "Expected an expression."));
            return new MuteErrorExpr(lineIdx, fallbackCol, fallbackCol + 1);
        }

        var cursor = new TokenCursor(tokens, startIndex, endExclusive, filePath, lineIdx, diagnostics);
        var expr = cursor.ParseOr();

        if (!cursor.IsAtEnd && expr is not MuteErrorExpr)
        {
            var stray = cursor.Current;
            diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                lineIdx,
                stray.StartCol,
                "MUTE072",
                $"Unexpected token '{stray.Text}' in expression."));
        }

        return expr;
    }

    private struct TokenCursor
    {
        private readonly IReadOnlyList<MuteToken> _tokens;
        private readonly int _end;
        private readonly string _filePath;
        private readonly int _lineIdx;
        private readonly List<MuteDiagnostic> _diagnostics;
        private int _pos;

        public TokenCursor(
            IReadOnlyList<MuteToken> tokens,
            int start,
            int end,
            string filePath,
            int lineIdx,
            List<MuteDiagnostic> diagnostics)
        {
            _tokens = tokens;
            _pos = start;
            _end = end;
            _filePath = filePath;
            _lineIdx = lineIdx;
            _diagnostics = diagnostics;
        }

        public readonly bool IsAtEnd => _pos >= _end;
        public readonly MuteToken Current => _tokens[_pos];

        private MuteToken Advance() => _tokens[_pos++];

        public MuteExpr ParseOr()
        {
            var left = ParseAnd();
            while (!IsAtEnd && IsOrToken(Current))
            {
                var opTok = Advance();
                var right = ParseAnd();
                left = new MuteBinaryExpr(MuteBinaryOp.Or, opTok.Text, left, right, _lineIdx, left.StartCol, right.EndCol);
            }
            return left;
        }

        public MuteExpr ParseAnd()
        {
            var left = ParseEqualityAndMatch();
            while (!IsAtEnd && IsAndToken(Current))
            {
                var opTok = Advance();
                var right = ParseEqualityAndMatch();
                left = new MuteBinaryExpr(MuteBinaryOp.And, opTok.Text, left, right, _lineIdx, left.StartCol, right.EndCol);
            }
            return left;
        }

        private MuteExpr ParseEqualityAndMatch()
        {
            var left = ParseComparison();
            while (!IsAtEnd)
            {
                if (TryGetEqualityOp(Current, out var eqOp))
                {
                    var opTok = Advance();
                    var right = ParseComparison();
                    left = new MuteBinaryExpr(eqOp, opTok.Text, left, right, _lineIdx, left.StartCol, right.EndCol);
                    continue;
                }

                if (Current.Kind == MuteTokenKind.KeywordWordOperator &&
                    (string.Equals(Current.Text, "match_in", StringComparison.Ordinal) ||
                     string.Equals(Current.Text, "not_match_in", StringComparison.Ordinal)))
                {
                    var opTok = Advance();
                    bool negated = string.Equals(opTok.Text, "not_match_in", StringComparison.Ordinal);

                    if (IsAtEnd || Current.Kind != MuteTokenKind.ParenOpen)
                    {
                        int errCol = IsAtEnd ? opTok.EndCol : Current.StartCol;
                        _diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Error,
                            _filePath,
                            _lineIdx,
                            errCol,
                            "MUTE073",
                            $"Expected '(' after '{opTok.Text}', e.g., {opTok.Text} (\"a\", \"b\")."));
                        return new MuteErrorExpr(_lineIdx, left.StartCol, errCol);
                    }

                    var openParen = Advance(); // '('
                    var candidates = new List<MuteExpr>();

                    if (!IsAtEnd && Current.Kind == MuteTokenKind.ParenClose)
                    {
                        var closeEmpty = Advance();
                        _diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Error,
                            _filePath,
                            _lineIdx,
                            openParen.StartCol,
                            "MUTE073",
                            $"'{opTok.Text} (...)' requires at least one candidate value inside parentheses."));
                        left = new MuteMatchInExpr(negated, opTok.Text, left, candidates, _lineIdx, left.StartCol, closeEmpty.EndCol);
                        continue;
                    }

                    while (!IsAtEnd)
                    {
                        var item = ParseOr();
                        candidates.Add(item);

                        if (!IsAtEnd && Current.Kind == MuteTokenKind.Comma)
                        {
                            Advance(); // ','
                            if (!IsAtEnd && Current.Kind == MuteTokenKind.ParenClose)
                            {
                                _diagnostics.Add(new MuteDiagnostic(
                                    MuteDiagnosticSeverity.Error,
                                    _filePath,
                                    _lineIdx,
                                    Current.StartCol,
                                    "MUTE073",
                                    $"Trailing comma before ')' in '{opTok.Text}' list."));
                                break;
                            }
                            continue;
                        }
                        break;
                    }

                    if (IsAtEnd || Current.Kind != MuteTokenKind.ParenClose)
                    {
                        int errCol = IsAtEnd ? openParen.EndCol : Current.StartCol;
                        _diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Error,
                            _filePath,
                            _lineIdx,
                            errCol,
                            "MUTE073",
                            $"Missing closing ')' for '{opTok.Text} (...)' list."));
                        return new MuteErrorExpr(_lineIdx, left.StartCol, errCol);
                    }

                    var closeParen = Advance();
                    left = new MuteMatchInExpr(negated, opTok.Text, left, candidates, _lineIdx, left.StartCol, closeParen.EndCol);
                    continue;
                }

                break;
            }
            return left;
        }

        private MuteExpr ParseComparison()
        {
            var left = ParseAdditive();
            while (!IsAtEnd && TryGetComparisonOp(Current, out var cmpOp))
            {
                var opTok = Advance();
                var right = ParseAdditive();
                left = new MuteBinaryExpr(cmpOp, opTok.Text, left, right, _lineIdx, left.StartCol, right.EndCol);
            }
            return left;
        }

        private MuteExpr ParseAdditive()
        {
            var left = ParseMultiplicative();
            while (!IsAtEnd && (Current.Kind is MuteTokenKind.OperatorPlus or MuteTokenKind.OperatorMinus))
            {
                var opTok = Advance();
                var op = opTok.Kind == MuteTokenKind.OperatorPlus ? MuteBinaryOp.Add : MuteBinaryOp.Subtract;
                var right = ParseMultiplicative();
                left = new MuteBinaryExpr(op, opTok.Text, left, right, _lineIdx, left.StartCol, right.EndCol);
            }
            return left;
        }

        private MuteExpr ParseMultiplicative()
        {
            var left = ParseUnary();
            while (!IsAtEnd &&
                   Current.Kind is MuteTokenKind.OperatorMultiply or MuteTokenKind.OperatorDivide or MuteTokenKind.OperatorModulo)
            {
                var opTok = Advance();
                var op = opTok.Kind switch
                {
                    MuteTokenKind.OperatorMultiply => MuteBinaryOp.Multiply,
                    MuteTokenKind.OperatorDivide => MuteBinaryOp.Divide,
                    _ => MuteBinaryOp.Modulo
                };
                var right = ParseUnary();
                left = new MuteBinaryExpr(op, opTok.Text, left, right, _lineIdx, left.StartCol, right.EndCol);
            }
            return left;
        }

        private MuteExpr ParseUnary()
        {
            if (!IsAtEnd)
            {
                if (IsNotToken(Current))
                {
                    var opTok = Advance();
                    var operand = ParseUnary();
                    return new MuteUnaryExpr(MuteUnaryOp.Not, opTok.Text, operand, _lineIdx, opTok.StartCol, operand.EndCol);
                }

                if (Current.Kind == MuteTokenKind.OperatorMinus)
                {
                    var opTok = Advance();
                    var operand = ParseUnary();
                    return new MuteUnaryExpr(MuteUnaryOp.Negate, opTok.Text, operand, _lineIdx, opTok.StartCol, operand.EndCol);
                }
            }

            return ParsePrimary();
        }

        private MuteExpr ParsePrimary()
        {
            if (IsAtEnd)
            {
                int col = _end > 0 ? _tokens[_end - 1].EndCol : 0;
                _diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    _filePath,
                    _lineIdx,
                    col,
                    "MUTE072",
                    "Unexpected end of expression."));
                return new MuteErrorExpr(_lineIdx, col, col + 1);
            }

            var tok = Current;

            if (tok.Kind is MuteTokenKind.DialogueString or MuteTokenKind.UnclosedString)
            {
                Advance();
                string unquoted = MuteParser.UnquoteString(tok.Text);
                return new MuteLiteralExpr(MuteValue.FromString(unquoted), _lineIdx, tok.StartCol, tok.EndCol);
            }

            if (tok.Kind == MuteTokenKind.NumberLiteral)
            {
                Advance();
                if (!double.TryParse(tok.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double num))
                    num = 0.0;
                return new MuteLiteralExpr(MuteValue.FromNumber(num), _lineIdx, tok.StartCol, tok.EndCol);
            }

            if (tok.Kind == MuteTokenKind.KeywordBool)
            {
                Advance();
                bool val = string.Equals(tok.Text, "true", StringComparison.Ordinal);
                return new MuteLiteralExpr(MuteValue.FromBool(val), _lineIdx, tok.StartCol, tok.EndCol);
            }

            if (tok.Kind == MuteTokenKind.ParenOpen)
            {
                var openTok = Advance();
                var inner = ParseOr();
                if (IsAtEnd || Current.Kind != MuteTokenKind.ParenClose)
                {
                    int errCol = IsAtEnd ? inner.EndCol : Current.StartCol;
                    _diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        _filePath,
                        _lineIdx,
                        openTok.StartCol,
                        "MUTE072",
                        "Missing closing ')' in parenthesized expression."));
                    return new MuteErrorExpr(_lineIdx, openTok.StartCol, errCol);
                }
                var closeTok = Advance();
                return inner with { StartCol = openTok.StartCol, EndCol = closeTok.EndCol };
            }

            if (tok.Kind is MuteTokenKind.BuiltinFunction or MuteTokenKind.Identifier)
            {
                Advance();

                // Check for function call `name(...)`
                if (!IsAtEnd && Current.Kind == MuteTokenKind.ParenOpen)
                {
                    var openParen = Advance();
                    var args = new List<MuteExpr>();

                    if (!IsAtEnd && Current.Kind != MuteTokenKind.ParenClose)
                    {
                        while (!IsAtEnd)
                        {
                            args.Add(ParseOr());
                            if (!IsAtEnd && Current.Kind == MuteTokenKind.Comma)
                            {
                                Advance();
                                continue;
                            }
                            break;
                        }
                    }

                    if (IsAtEnd || Current.Kind != MuteTokenKind.ParenClose)
                    {
                        int errCol = IsAtEnd ? openParen.EndCol : Current.StartCol;
                        _diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Error,
                            _filePath,
                            _lineIdx,
                            openParen.StartCol,
                            "MUTE072",
                            $"Missing closing ')' in call to '{tok.Text}(...)'."));
                        return new MuteErrorExpr(_lineIdx, tok.StartCol, errCol);
                    }

                    var closeParen = Advance();
                    return new MuteCallExpr(tok.Text, args, _lineIdx, tok.StartCol, closeParen.EndCol);
                }

                if (tok.Kind == MuteTokenKind.BuiltinFunction)
                {
                    _diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        _filePath,
                        _lineIdx,
                        tok.StartCol,
                        "MUTE074",
                        $"Built-in function '{tok.Text}' must be called with parentheses, e.g., {tok.Text}(value)."));
                    return new MuteErrorExpr(_lineIdx, tok.StartCol, tok.EndCol);
                }

                return new MuteVariableExpr(tok.Text, _lineIdx, tok.StartCol, tok.EndCol);
            }

            Advance();
            if (tok.Kind == MuteTokenKind.OperatorEquals)
            {
                _diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    _filePath,
                    _lineIdx,
                    tok.StartCol,
                    "MUTE072",
                    "Single '=' is for assignment; use 'equals' or '==' to compare values."));
            }
            else
            {
                _diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    _filePath,
                    _lineIdx,
                    tok.StartCol,
                    "MUTE072",
                    $"Unexpected token '{tok.Text}' in expression."));
            }
            return new MuteErrorExpr(_lineIdx, tok.StartCol, tok.EndCol);
        }

        private static bool IsOrToken(in MuteToken tok) =>
            tok.Kind == MuteTokenKind.OperatorOr ||
            (tok.Kind == MuteTokenKind.KeywordWordOperator && string.Equals(tok.Text, "or", StringComparison.Ordinal));

        private static bool IsAndToken(in MuteToken tok) =>
            tok.Kind == MuteTokenKind.OperatorAnd ||
            (tok.Kind == MuteTokenKind.KeywordWordOperator && string.Equals(tok.Text, "and", StringComparison.Ordinal));

        private static bool IsNotToken(in MuteToken tok) =>
            tok.Kind == MuteTokenKind.OperatorNot ||
            (tok.Kind == MuteTokenKind.KeywordWordOperator && string.Equals(tok.Text, "not", StringComparison.Ordinal));

        private static bool TryGetEqualityOp(in MuteToken tok, out MuteBinaryOp op)
        {
            if (tok.Kind == MuteTokenKind.OperatorEqEq ||
                (tok.Kind == MuteTokenKind.KeywordWordOperator && string.Equals(tok.Text, "equals", StringComparison.Ordinal)))
            {
                op = MuteBinaryOp.Equals;
                return true;
            }

            if (tok.Kind == MuteTokenKind.OperatorNotEq ||
                (tok.Kind == MuteTokenKind.KeywordWordOperator && string.Equals(tok.Text, "not_equals", StringComparison.Ordinal)))
            {
                op = MuteBinaryOp.NotEquals;
                return true;
            }

            op = default;
            return false;
        }

        private static bool TryGetComparisonOp(in MuteToken tok, out MuteBinaryOp op)
        {
            if (tok.Kind == MuteTokenKind.OperatorGreater ||
                (tok.Kind == MuteTokenKind.KeywordWordOperator && string.Equals(tok.Text, "greater_than", StringComparison.Ordinal)))
            {
                op = MuteBinaryOp.GreaterThan;
                return true;
            }

            if (tok.Kind == MuteTokenKind.OperatorLess ||
                (tok.Kind == MuteTokenKind.KeywordWordOperator && string.Equals(tok.Text, "less_than", StringComparison.Ordinal)))
            {
                op = MuteBinaryOp.LessThan;
                return true;
            }

            if (tok.Kind == MuteTokenKind.OperatorGreaterEq ||
                (tok.Kind == MuteTokenKind.KeywordWordOperator && string.Equals(tok.Text, "greater_or_equal", StringComparison.Ordinal)))
            {
                op = MuteBinaryOp.GreaterOrEqual;
                return true;
            }

            if (tok.Kind == MuteTokenKind.OperatorLessEq ||
                (tok.Kind == MuteTokenKind.KeywordWordOperator && string.Equals(tok.Text, "less_or_equal", StringComparison.Ordinal)))
            {
                op = MuteBinaryOp.LessOrEqual;
                return true;
            }

            op = default;
            return false;
        }
    }
}

public static class MuteExpressionEvaluator
{
    public static MuteValue Evaluate(MuteExpr expr, IReadOnlyDictionary<string, MuteValue> variables)
    {
        switch (expr)
        {
            case MuteLiteralExpr lit:
                return lit.Value;

            case MuteVariableExpr varExpr:
                return variables.TryGetValue(varExpr.Name, out var found)
                    ? found
                    : MuteValue.EmptyString;

            case MuteUnaryExpr unary:
            {
                var val = Evaluate(unary.Operand, variables);
                return unary.Op switch
                {
                    MuteUnaryOp.Not => MuteValue.FromBool(!ToBool(val)),
                    MuteUnaryOp.Negate => MuteValue.FromNumber(-ToNumber(val)),
                    _ => MuteValue.EmptyString
                };
            }

            case MuteBinaryExpr bin:
            {
                if (bin.Op == MuteBinaryOp.Or)
                {
                    var leftVal = Evaluate(bin.Left, variables);
                    if (ToBool(leftVal))
                        return MuteValue.FromBool(true);
                    return MuteValue.FromBool(ToBool(Evaluate(bin.Right, variables)));
                }

                if (bin.Op == MuteBinaryOp.And)
                {
                    var leftVal = Evaluate(bin.Left, variables);
                    if (!ToBool(leftVal))
                        return MuteValue.FromBool(false);
                    return MuteValue.FromBool(ToBool(Evaluate(bin.Right, variables)));
                }

                var l = Evaluate(bin.Left, variables);
                var r = Evaluate(bin.Right, variables);

                return bin.Op switch
                {
                    MuteBinaryOp.Equals => MuteValue.FromBool(l.ValueEquals(r)),
                    MuteBinaryOp.NotEquals => MuteValue.FromBool(!l.ValueEquals(r)),
                    MuteBinaryOp.GreaterThan => MuteValue.FromBool(CompareValues(l, r) > 0),
                    MuteBinaryOp.LessThan => MuteValue.FromBool(CompareValues(l, r) < 0),
                    MuteBinaryOp.GreaterOrEqual => MuteValue.FromBool(CompareValues(l, r) >= 0),
                    MuteBinaryOp.LessOrEqual => MuteValue.FromBool(CompareValues(l, r) <= 0),
                    MuteBinaryOp.Add => (l.Kind == MuteValueKind.String || r.Kind == MuteValueKind.String)
                        ? MuteValue.FromString(l.ToDisplayString() + r.ToDisplayString())
                        : MuteValue.FromNumber(ToNumber(l) + ToNumber(r)),
                    MuteBinaryOp.Subtract => MuteValue.FromNumber(ToNumber(l) - ToNumber(r)),
                    MuteBinaryOp.Multiply => MuteValue.FromNumber(ToNumber(l) * ToNumber(r)),
                    MuteBinaryOp.Divide => Math.Abs(ToNumber(r)) < 1e-12
                        ? MuteValue.FromNumber(0.0)
                        : MuteValue.FromNumber(ToNumber(l) / ToNumber(r)),
                    MuteBinaryOp.Modulo => Math.Abs(ToNumber(r)) < 1e-12
                        ? MuteValue.FromNumber(0.0)
                        : MuteValue.FromNumber(ToNumber(l) % ToNumber(r)),
                    _ => MuteValue.EmptyString
                };
            }

            case MuteMatchInExpr matchIn:
            {
                var targetVal = Evaluate(matchIn.Target, variables);
                bool anyMatch = false;
                for (int i = 0; i < matchIn.Candidates.Count; i++)
                {
                    var candVal = Evaluate(matchIn.Candidates[i], variables);
                    if (targetVal.ValueEquals(candVal))
                    {
                        anyMatch = true;
                        break;
                    }
                }
                return MuteValue.FromBool(matchIn.Negated ? !anyMatch : anyMatch);
            }

            case MuteCallExpr call:
            {
                var arg0 = call.Arguments.Count > 0
                    ? Evaluate(call.Arguments[0], variables)
                    : MuteValue.EmptyString;
                string s = arg0.ToDisplayString();

                return call.FunctionName switch
                {
                    "normalized" => MuteValue.FromString(s.Trim().ToLowerInvariant()),
                    "lowercase" => MuteValue.FromString(s.ToLowerInvariant()),
                    "uppercase" => MuteValue.FromString(s.ToUpperInvariant()),
                    "trim" => MuteValue.FromString(s.Trim()),
                    "length" => MuteValue.FromNumber(s.Length),
                    _ => MuteValue.EmptyString
                };
            }

            default:
                return MuteValue.EmptyString;
        }
    }

    public static bool EvaluateCondition(MuteExpr expr, IReadOnlyDictionary<string, MuteValue> variables)
    {
        return ToBool(Evaluate(expr, variables));
    }

    public static MuteValue ApplyAssignment(
        MuteAssignOp op,
        MuteValue existingValue,
        MuteValue rhsValue)
    {
        return op switch
        {
            MuteAssignOp.Assign => rhsValue,
            MuteAssignOp.AddAssign => (existingValue.Kind == MuteValueKind.String || rhsValue.Kind == MuteValueKind.String)
                ? MuteValue.FromString(existingValue.ToDisplayString() + rhsValue.ToDisplayString())
                : MuteValue.FromNumber(ToNumber(existingValue) + ToNumber(rhsValue)),
            MuteAssignOp.SubAssign => MuteValue.FromNumber(ToNumber(existingValue) - ToNumber(rhsValue)),
            _ => rhsValue
        };
    }

    private static bool ToBool(MuteValue v) => v.Kind switch
    {
        MuteValueKind.Bool => v.BoolValue,
        MuteValueKind.Number => Math.Abs(v.NumberValue) > 1e-9,
        MuteValueKind.String => !string.IsNullOrEmpty(v.StringValue),
        _ => false
    };

    private static double ToNumber(MuteValue v) => v.Kind switch
    {
        MuteValueKind.Number => v.NumberValue,
        MuteValueKind.Bool => v.BoolValue ? 1.0 : 0.0,
        MuteValueKind.String => double.TryParse(v.StringValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0.0,
        _ => 0.0
    };

    private static int CompareValues(MuteValue l, MuteValue r)
    {
        if (l.Kind == MuteValueKind.Number && r.Kind == MuteValueKind.Number)
            return l.NumberValue.CompareTo(r.NumberValue);

        if (l.Kind == MuteValueKind.String && r.Kind == MuteValueKind.String)
            return string.CompareOrdinal(l.StringValue, r.StringValue);

        return ToNumber(l).CompareTo(ToNumber(r));
    }
}
