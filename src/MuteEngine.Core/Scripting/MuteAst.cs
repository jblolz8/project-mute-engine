namespace MuteEngine.Core.Scripting;

public enum MuteDiagnosticSeverity
{
    Warning,
    Error
}

public sealed record MuteDiagnostic(
    MuteDiagnosticSeverity Severity,
    string FilePath,
    int Line,       // 0-based line index
    int Column,     // 0-based column index
    string Code,
    string Message);

public sealed record MuteCharDeclaration(
    string CharId,
    string DisplayName,
    int Line,
    int Column,
    bool IsGlobal = false);

public sealed record MuteDirectiveItem(
    string Category,
    string? Target,
    int Line,
    int StartCol,
    int EndCol,
    string? SubjectCharId = null);

public enum MuteInlineTagKind
{
    Pause,
    Stop,
    Interpolation,
    RichTextStyle
}

public readonly record struct MuteInlineTagSpan(
    MuteInlineTagKind Kind,
    int RawTokenOffset,
    int RawTokenLength,
    int PauseMs,
    bool IsValid,
    string? ErrorMessage,
    string? VariableName = null);

public readonly record struct MuteDialogueSegment(
    string Text,
    int PauseAfterMs,
    bool WaitForClickAfter,
    int RawLineEndCol);

public sealed class MuteStoryBeat
{
    public required int Line { get; init; }
    public required int StartCol { get; init; }
    public required int EndCol { get; init; }
    public string? ExplicitSpeakerId { get; init; }
    public string? ParagraphSpeakerId { get; init; }
    public bool StartsFreshBox { get; init; }
    public bool IsStandaloneSpeakerHeader { get; init; }
    public List<MuteDirectiveItem> Directives { get; } = new();
    public string? DialogueText { get; set; }
    public int DialogueStartCol { get; init; } = -1;
    public List<MuteDialogueSegment> DialogueSegments { get; } = new();
    public List<(string VariableName, int Column)> Interpolations { get; } = new();
}

public abstract record MuteStatement(int StartLine)
{
    public int EndLine { get; internal set; } = StartLine;
}

public sealed record MuteCharDeclStatement(
    MuteCharDeclaration Declaration)
    : MuteStatement(Declaration.Line);

public sealed record MuteBeatStatement(
    int BeatIndex,
    MuteStoryBeat Beat)
    : MuteStatement(Beat.Line);

public sealed record MuteInputStatement(
    string TargetVariable,
    int Line,
    int TargetCol)
    : MuteStatement(Line);

public sealed record MuteChoiceOption(
    string Key,
    string LabelText,
    List<(string VariableName, int Column)> Interpolations,
    MuteExpr? Condition,
    int Line,
    int KeyCol,
    int LabelCol);

public sealed record MuteInputChoiceStatement(
    string TargetVariable,
    List<MuteChoiceOption> Options,
    int StartLine,
    int TargetCol)
    : MuteStatement(StartLine);

public sealed record MuteAssignmentStatement(
    string TargetVariable,
    MuteAssignOp Op,
    string OpText,
    MuteExpr Expression,
    int Line,
    int TargetCol,
    int OpCol,
    bool IsGlobal = false)
    : MuteStatement(Line);

public sealed class MuteConditionalBranch
{
    public MuteExpr? Condition { get; init; }
    public required int HeaderLine { get; init; }
    public required int ConditionCol { get; init; }
    public required int BodyStartLine { get; init; }
    public int BodyEndLine { get; internal set; }
    public List<MuteStatement> Body { get; } = new();
}

public sealed record MuteIfChainStatement(
    List<MuteConditionalBranch> Branches,
    int StartLine)
    : MuteStatement(StartLine);

public sealed class MuteSwitchCaseBranch
{
    public List<MuteExpr> Values { get; } = new();
    public bool IsDefault { get; init; }
    public required int HeaderLine { get; init; }
    public required int HeaderCol { get; init; }
    public required int BodyStartLine { get; init; }
    public int BodyEndLine { get; internal set; }
    public List<MuteStatement> Body { get; } = new();
}

public sealed record MuteSwitchStatement(
    MuteExpr Target,
    List<MuteSwitchCaseBranch> Cases,
    int StartLine)
    : MuteStatement(StartLine);

public sealed record MuteWhileStatement(
    MuteExpr Condition,
    int HeaderLine,
    int ConditionCol,
    int BodyStartLine,
    List<MuteStatement> Body,
    int StartLine)
    : MuteStatement(StartLine)
{
    public int BodyEndLine { get; internal set; } = BodyStartLine;
}

public sealed record MuteBreakStatement(int Line, int Col) : MuteStatement(Line);
public sealed record MuteContinueStatement(int Line, int Col) : MuteStatement(Line);

public sealed record MuteStorylineStatement(
    string Name,
    int NameLine,
    int NameCol,
    int BodyStartLine,
    List<MuteStatement> Body,
    int StartLine)
    : MuteStatement(StartLine)
{
    public int BodyEndLine { get; internal set; } = BodyStartLine;
}

public sealed record MuteJumpStatement(
    string TargetStoryline,
    int Line,
    int TargetCol)
    : MuteStatement(Line);

public sealed record MuteReturnStatement(int Line, int Col) : MuteStatement(Line);

public sealed record MuteCreditsStatement(
    string TargetCredits,
    int Line,
    int TargetCol,
    bool IsExplicitTarget)
    : MuteStatement(Line);

public abstract record MuteRuntimeOp(int Line);

public sealed record MuteBeatRuntimeOp(int BeatIndex, int Line) : MuteRuntimeOp(Line);
public sealed record MuteAssignRuntimeOp(MuteAssignmentStatement Statement) : MuteRuntimeOp(Statement.Line);
public sealed record MuteInputRuntimeOp(MuteInputStatement Statement) : MuteRuntimeOp(Statement.Line);
public sealed record MuteInputChoiceRuntimeOp(MuteInputChoiceStatement Statement) : MuteRuntimeOp(Statement.StartLine);
public sealed record MuteJumpIfFalseRuntimeOp(MuteExpr Condition, int TargetPc, int Line) : MuteRuntimeOp(Line);
public sealed record MuteJumpIfEqualRuntimeOp(MuteExpr Left, MuteExpr Right, int TargetPc, int Line) : MuteRuntimeOp(Line);
public sealed record MuteJumpRuntimeOp(int TargetPc, int Line) : MuteRuntimeOp(Line);
public sealed record MuteJumpStorylineRuntimeOp(string TargetStoryline, int Line) : MuteRuntimeOp(Line);
public sealed record MuteCreditsRuntimeOp(string TargetCredits, int Line) : MuteRuntimeOp(Line);
public sealed record MuteHaltRuntimeOp(int Line) : MuteRuntimeOp(Line);

public sealed class MuteParsedScript
{
    public int TotalLines => LineTokens.Count;
    public required string FilePath { get; init; }
    public List<List<MuteToken>> LineTokens { get; } = new();
    public Dictionary<string, MuteCharDeclaration> Characters { get; } = new(StringComparer.Ordinal);
    public HashSet<string> DeclaredVariables { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, MuteStorylineStatement> Storylines { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> StorylineEntryPcs { get; } = new(StringComparer.Ordinal);
    public List<string> StorylineOrder { get; } = new();
    public bool HasTopLevelExecutableOps { get; internal set; }
    public List<MuteStoryBeat> Beats { get; } = new();
    public List<int>[] LineToBeatIndices { get; set; } = [];
    public List<MuteStatement> Statements { get; } = new();
    public List<MuteRuntimeOp> RuntimeOps { get; } = new();
    public List<MuteDiagnostic> Diagnostics { get; } = new();
}
