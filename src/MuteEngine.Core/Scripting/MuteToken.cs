namespace MuteEngine.Core.Scripting;

public enum MuteTokenKind
{
    Whitespace,
    Comment,
    KeywordGlobal,
    KeywordChar,
    KeywordStoryline,
    KeywordJump,
    KeywordReturn,
    KeywordCredits,
    KeywordInput,
    KeywordInputText,
    KeywordInputChoice,
    KeywordIf,
    KeywordElse,
    KeywordElif,
    KeywordSwitch,
    KeywordCase,
    KeywordDefault,
    KeywordWhile,
    KeywordBreak,
    KeywordContinue,
    KeywordClear,
    KeywordBool,
    KeywordWordOperator,
    BuiltinFunction,
    OperatorEquals,
    OperatorPlusAssign,
    OperatorMinusAssign,
    OperatorEqEq,
    OperatorNotEq,
    OperatorLessEq,
    OperatorGreaterEq,
    OperatorLess,
    OperatorGreater,
    OperatorAnd,
    OperatorOr,
    OperatorNot,
    OperatorPlus,
    OperatorMinus,
    OperatorMultiply,
    OperatorDivide,
    OperatorModulo,
    BraceOpen,
    BraceClose,
    BracketOpen,
    BracketClose,
    ParenOpen,
    ParenClose,
    Colon,
    Comma,
    NumberLiteral,
    SpeakerIdentifier,
    Identifier,
    DirectiveDelimiter,
    DirectiveCategory,
    DirectiveDot,
    DirectiveTarget,
    DirectiveComma,
    DialogueString,
    JsonPropertyKey,
    IgnoreNegation,
    IgnoreWildcard,
    IgnorePattern,
    UnclosedString,
    UnclosedDirective,
    Unknown
}

public readonly record struct MuteToken(
    MuteTokenKind Kind,
    int Line,       // 0-based line index
    int StartCol,   // 0-based start column
    int Length,
    string Text)
{
    public int EndCol => StartCol + Length;
}

public static class MuteKeywords
{
    public static readonly HashSet<string> WordOperators = new(StringComparer.Ordinal)
    {
        "equals",
        "not_equals",
        "greater_than",
        "less_than",
        "greater_or_equal",
        "less_or_equal",
        "match_in",
        "not_match_in",
        "and",
        "or",
        "not"
    };

    public static readonly HashSet<string> BuiltinFunctions = new(StringComparer.Ordinal)
    {
        "normalized",
        "lowercase",
        "uppercase",
        "trim",
        "length"
    };

    public static readonly Dictionary<string, string> RenamedBuiltinFunctions = new(StringComparer.Ordinal)
    {
        ["lower"] = "lowercase",
        ["upper"] = "uppercase",
        ["len"] = "length"
    };

    public static readonly HashSet<string> BannedIdentifiersAndFilenames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Declarations, storylines, input & control flow
        "global", "char", "storyline", "input", "input_text", "input_choice",
        "label", "jump", "call", "return", "credits", "choice",
        "if", "elif", "else", "switch", "case", "default",
        "while", "break", "continue",
        "set", "true", "false", "null", "none",
        // Word operators & built-in functions (including legacy names)
        "equals", "not_equals", "greater_than", "less_than", "greater_or_equal", "less_or_equal",
        "match_in", "not_match_in", "and", "or", "not",
        "normalized", "lowercase", "uppercase", "trim", "length",
        "lower", "upper", "len",
        // Positions & slots
        "left", "center", "right", "far_left", "far_right", "offscreen", "bg", "cg", "fg",
        // Directives & transitions
        "expression", "position", "transition", "fade", "dissolve", "instant", "wipe", "shake", "vpunch", "hpunch",
        "pause", "wait", "clear", "hide", "show", "all",
        // Audio
        "bgm", "sfx", "voice", "ambience", "stop", "loop", "fadein", "fadeout"
    };

    public static readonly IReadOnlyList<string> OrderedPositions =
    [
        "left", "center", "right", "far_left", "far_right", "offscreen"
    ];

    public static readonly HashSet<string> ValidPositions = new(OrderedPositions, StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlyList<string> OrderedTransitions =
    [
        "dissolve", "fade", "instant", "wipe", "shake", "vpunch", "hpunch"
    ];

    public static readonly HashSet<string> ValidTransitions = new(OrderedTransitions, StringComparer.OrdinalIgnoreCase);

    public static readonly HashSet<string> ValidDirectiveCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "expression", "expr",
        "position", "pos",
        "bg", "background",
        "transition", "trans",
        "bgm", "music",
        "sfx", "sound",
        "hide", "show",
        "clear", "pause", "wait"
    };
}
