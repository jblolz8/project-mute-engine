using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace MuteEngine.Core.Scripting;

public readonly record struct MuteChoicePreviewItem(
    string Key,
    string DisplayLabel,
    bool IsEnabled);

public sealed class MuteSpriteState
{
    public required string CharId { get; init; }
    public string Expression { get; set; } = "neutral";
    public string PositionSlot { get; set; } = "center";
    public bool Visible { get; set; } = false;

    public MuteSpriteState Clone() => new()
    {
        CharId = CharId,
        Expression = Expression,
        PositionSlot = PositionSlot,
        Visible = Visible
    };
}

public sealed class MuteStageState
{
    public string? ActiveSpeakerId { get; set; }
    public string ActiveSpeakerDisplayName { get; set; } = string.Empty;
    public string DialogueText { get; set; } = string.Empty;
    public string? ActiveBackground { get; set; }
    public string ActiveTransition { get; set; } = "instant";
    public string? BeatTransition { get; set; }
    public double BeatPauseSeconds { get; set; }
    public bool BeatWaitForClick { get; set; }
    public string? ActiveBgm { get; set; }
    public string? LastSfx { get; set; }
    public int LastEvaluatedBeatIndex { get; set; } = -1;
    public int LastEvaluatedLine { get; set; } = 0;
    public int ActiveCursorBeatIndex { get; set; } = -1;
    public int ActiveCursorLineLocalBeatIndex { get; set; } = -1;
    public string? PreviewChoiceVariable { get; set; }
    public List<MuteChoicePreviewItem> PreviewChoices { get; } = new();
    public string? PreviewInputVariable { get; set; }
    public string? PreviewInputPlaceholder { get; set; }

    public Dictionary<string, MuteSpriteState> Sprites { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, MuteValue> Variables { get; } = new(StringComparer.Ordinal);

    public MuteStageState Clone()
    {
        var copy = new MuteStageState
        {
            ActiveSpeakerId = ActiveSpeakerId,
            ActiveSpeakerDisplayName = ActiveSpeakerDisplayName,
            DialogueText = DialogueText,
            ActiveBackground = ActiveBackground,
            ActiveTransition = ActiveTransition,
            BeatTransition = BeatTransition,
            BeatPauseSeconds = BeatPauseSeconds,
            BeatWaitForClick = BeatWaitForClick,
            ActiveBgm = ActiveBgm,
            LastSfx = LastSfx,
            LastEvaluatedBeatIndex = LastEvaluatedBeatIndex,
            LastEvaluatedLine = LastEvaluatedLine,
            ActiveCursorBeatIndex = ActiveCursorBeatIndex,
            ActiveCursorLineLocalBeatIndex = ActiveCursorLineLocalBeatIndex,
            PreviewChoiceVariable = PreviewChoiceVariable,
            PreviewInputVariable = PreviewInputVariable,
            PreviewInputPlaceholder = PreviewInputPlaceholder
        };

        copy.PreviewChoices.AddRange(PreviewChoices);

        foreach (var kv in Sprites)
        {
            copy.Sprites[kv.Key] = kv.Value.Clone();
        }

        foreach (var kv in Variables)
        {
            copy.Variables[kv.Key] = kv.Value;
        }

        return copy;
    }
}

public static class MuteStoryEvaluator
{
    public const int MaxSubmittedInputLength = 24;
    public const int MaxInspectLoopIterations = 64;

    private enum InspectFlowSignal
    {
        Normal,
        Break,
        Continue,
        Halt
    }

    public static void SeedInitialState(
        MuteParsedScript script,
        MuteStageState state,
        MuteProjectScriptIndex? scriptIndex = null)
    {
        scriptIndex?.SeedGlobalStateInto(state);

        foreach (var kv in script.Characters)
        {
            state.Sprites[kv.Key] = new MuteSpriteState
            {
                CharId = kv.Key,
                Expression = "neutral",
                PositionSlot = "center",
                Visible = false
            };
            state.Variables[kv.Key] = MuteValue.FromString(kv.Value.DisplayName);
        }

        // Apply top-level global variable initializers (and file-header local initializers when storylines are used)
        bool allowFileHeaderLocals = script.Storylines.Count > 0;
        foreach (var stmt in script.Statements)
        {
            if (stmt is MuteCharDeclStatement)
                continue;

            if (stmt is MuteAssignmentStatement assignStmt)
            {
                if (assignStmt.IsGlobal || (allowFileHeaderLocals && assignStmt.Op == MuteAssignOp.Assign))
                {
                    state.Variables[assignStmt.TargetVariable] =
                        MuteExpressionEvaluator.Evaluate(assignStmt.Expression, state.Variables);
                    continue;
                }
            }

            allowFileHeaderLocals = false;
        }
    }

    /// <summary>
    /// Ensures any local <c>char</c> declarations and file-header local variable initializers from a newly
    /// entered script are registered without overwriting existing global variables or active stage sprites.
    /// </summary>
    public static void MergeNewScriptCharactersIntoState(MuteParsedScript script, MuteStageState state)
    {
        foreach (var kv in script.Characters)
        {
            if (!state.Sprites.ContainsKey(kv.Key))
            {
                state.Sprites[kv.Key] = new MuteSpriteState
                {
                    CharId = kv.Key,
                    Expression = "neutral",
                    PositionSlot = "center",
                    Visible = false
                };
            }

            if (!state.Variables.ContainsKey(kv.Key))
            {
                state.Variables[kv.Key] = MuteValue.FromString(kv.Value.DisplayName);
            }
        }

        if (script.Storylines.Count > 0)
        {
            foreach (var stmt in script.Statements)
            {
                if (stmt is MuteCharDeclStatement)
                    continue;

                if (stmt is MuteAssignmentStatement { Op: MuteAssignOp.Assign } assignStmt)
                {
                    if (!assignStmt.IsGlobal && !state.Variables.ContainsKey(assignStmt.TargetVariable))
                    {
                        state.Variables[assignStmt.TargetVariable] =
                            MuteExpressionEvaluator.Evaluate(assignStmt.Expression, state.Variables);
                    }
                    continue;
                }

                break;
            }
        }
    }

    public static string ResolveCharacterDisplayName(MuteParsedScript script, MuteStageState state, string charId)
    {
        if (state.Variables.TryGetValue(charId, out var val))
        {
            string str = val.ToDisplayString();
            if (!string.IsNullOrEmpty(str))
                return str;
        }

        return script.Characters.TryGetValue(charId, out var decl)
            ? decl.DisplayName
            : charId;
    }

    public static string InterpolateStageText(MuteParsedScript script, MuteStageState state, string? text)
    {
        return MuteInlineDialogue.Interpolate(text, varName =>
        {
            if (state.Variables.TryGetValue(varName, out var val))
                return val.ToDisplayString();
            if (script.Characters.TryGetValue(varName, out var decl))
                return decl.DisplayName;
            return null;
        });
    }

    public static void ApplyAssignment(
        MuteParsedScript script,
        MuteAssignmentStatement stmt,
        MuteStageState state)
    {
        var rhs = MuteExpressionEvaluator.Evaluate(stmt.Expression, state.Variables);
        var existing = state.Variables.GetValueOrDefault(stmt.TargetVariable, MuteValue.EmptyString);
        var nextVal = MuteExpressionEvaluator.ApplyAssignment(stmt.Op, existing, rhs);
        state.Variables[stmt.TargetVariable] = nextVal;
        state.LastEvaluatedLine = stmt.Line;

        if (string.Equals(state.ActiveSpeakerId, stmt.TargetVariable, StringComparison.Ordinal))
        {
            state.ActiveSpeakerDisplayName = ResolveCharacterDisplayName(script, state, stmt.TargetVariable);
        }
    }

    public static void ApplyInputDefault(MuteInputStatement stmt, MuteStageState state)
    {
        state.LastEvaluatedLine = stmt.Line;
        if (state.Variables.TryGetValue(stmt.TargetVariable, out var existing) &&
            existing.Kind == MuteValueKind.String &&
            !string.IsNullOrEmpty(existing.StringValue))
        {
            return;
        }

        if (!state.Variables.ContainsKey(stmt.TargetVariable))
        {
            state.Variables[stmt.TargetVariable] = MuteValue.EmptyString;
        }
    }

    public static List<MuteChoicePreviewItem> EvaluateChoiceOptions(
        MuteParsedScript script,
        MuteInputChoiceStatement stmt,
        MuteStageState state)
    {
        var list = new List<MuteChoicePreviewItem>(stmt.Options.Count);
        for (int i = 0; i < stmt.Options.Count; i++)
        {
            var opt = stmt.Options[i];
            bool enabled = opt.Condition == null ||
                           MuteExpressionEvaluator.EvaluateCondition(opt.Condition, state.Variables);
            string display = InterpolateStageText(script, state, opt.LabelText);
            list.Add(new MuteChoicePreviewItem(opt.Key, display, enabled));
        }
        return list;
    }

    public static void ApplyInputChoiceDefault(
        MuteParsedScript script,
        MuteInputChoiceStatement stmt,
        MuteStageState state)
    {
        state.LastEvaluatedLine = stmt.EndLine;
        var evaluated = EvaluateChoiceOptions(script, stmt, state);
        string fallbackKey = string.Empty;

        for (int i = 0; i < evaluated.Count; i++)
        {
            if (evaluated[i].IsEnabled && !string.IsNullOrEmpty(evaluated[i].Key))
            {
                fallbackKey = evaluated[i].Key;
                break;
            }
        }

        if (string.IsNullOrEmpty(fallbackKey) && evaluated.Count > 0)
        {
            fallbackKey = evaluated[0].Key;
        }

        state.Variables[stmt.TargetVariable] = MuteValue.FromString(fallbackKey);
    }

    public static void ApplySubmittedChoice(
        MuteParsedScript script,
        string targetVariable,
        string chosenKey,
        MuteStageState state)
    {
        state.Variables[targetVariable] = MuteValue.FromString(chosenKey);
        if (string.Equals(state.ActiveSpeakerId, targetVariable, StringComparison.Ordinal))
        {
            state.ActiveSpeakerDisplayName = ResolveCharacterDisplayName(script, state, targetVariable);
        }
    }

    public static void ApplySubmittedInput(
        MuteParsedScript script,
        string targetVariable,
        string? rawSubmittedText,
        MuteStageState state)
    {
        string cleaned = (rawSubmittedText ?? string.Empty)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal)
            .Trim();

        if (cleaned.Length > MaxSubmittedInputLength)
        {
            cleaned = cleaned[..MaxSubmittedInputLength].TrimEnd();
        }

        if (cleaned.Length == 0)
        {
            if (state.Variables.TryGetValue(targetVariable, out var existing) &&
                existing.Kind == MuteValueKind.String &&
                !string.IsNullOrEmpty(existing.StringValue))
            {
                // Keep non-empty default (e.g. `char user = "Anon"` -> `input_text user` submitted blank keeps "Anon")
            }
            else
            {
                state.Variables[targetVariable] = MuteValue.EmptyString;
            }
        }
        else
        {
            state.Variables[targetVariable] = MuteValue.FromString(cleaned);
        }

        if (string.Equals(state.ActiveSpeakerId, targetVariable, StringComparison.Ordinal))
        {
            state.ActiveSpeakerDisplayName = ResolveCharacterDisplayName(script, state, targetVariable);
        }
    }

    public static MuteStageState EvaluateAtCursor(
        MuteParsedScript script,
        int cursorLine,
        int cursorColumn,
        MuteProjectScriptIndex? scriptIndex = null)
    {
        var state = new MuteStageState();
        if (script.LineToBeatIndices.Length == 0)
            return state;

        int clampedLine = Math.Clamp(cursorLine, 0, script.LineToBeatIndices.Length - 1);
        SeedInitialState(script, state, scriptIndex);

        var activeCursorLineBeats = new List<int>();
        ExecuteStatementsForInspect(script, script.Statements, clampedLine, stopBeforeBeatIdx: null, state, activeCursorLineBeats);

        // Clear transient impulses from prior lines, then execute beats on clampedLine
        state.LastSfx = null;
        state.BeatTransition = null;
        state.BeatPauseSeconds = 0.0;
        state.BeatWaitForClick = false;
        state.ActiveCursorBeatIndex = -1;
        state.ActiveCursorLineLocalBeatIndex = -1;

        if (activeCursorLineBeats.Count == 1)
        {
            int bIdx = activeCursorLineBeats[0];
            int? activeCol = cursorColumn > 0 ? cursorColumn : null;
            ApplyBeat(script, script.Beats[bIdx], bIdx, state, activeCol);
            state.ActiveCursorBeatIndex = bIdx;
            state.ActiveCursorLineLocalBeatIndex = 0;
        }
        else if (activeCursorLineBeats.Count > 1)
        {
            if (cursorColumn <= 0)
            {
                string? lineSfx = null;
                for (int i = 0; i < activeCursorLineBeats.Count; i++)
                {
                    int bIdx = activeCursorLineBeats[i];
                    ApplyBeat(script, script.Beats[bIdx], bIdx, state);
                    if (!string.IsNullOrEmpty(state.LastSfx))
                        lineSfx = state.LastSfx;
                    state.ActiveCursorBeatIndex = bIdx;
                    state.ActiveCursorLineLocalBeatIndex = i;
                }
                state.LastSfx = lineSfx;
            }
            else
            {
                for (int i = 0; i < activeCursorLineBeats.Count; i++)
                {
                    int bIdx = activeCursorLineBeats[i];
                    var beat = script.Beats[bIdx];
                    if (i == 0 || cursorColumn >= beat.EndCol)
                    {
                        ApplyBeat(script, beat, bIdx, state, cursorColumn);
                        state.ActiveCursorBeatIndex = bIdx;
                        state.ActiveCursorLineLocalBeatIndex = i;
                    }
                    else
                    {
                        break;
                    }
                }
            }
        }

        return state;
    }

    /// <summary>
    /// Reconstructs stage &amp; variable state strictly prior to starting Live Play at <paramref name="startLine"/>
    /// (and optionally strictly before <paramref name="stopBeforeBeatIdx"/> on that line).
    /// </summary>
    public static MuteStageState EvaluateStateBeforeLiveStart(
        MuteParsedScript script,
        int startLine,
        int? stopBeforeBeatIdx,
        MuteProjectScriptIndex? scriptIndex = null)
    {
        var state = new MuteStageState();
        SeedInitialState(script, state, scriptIndex);
        if (script.TotalLines == 0 || (startLine <= 0 && (!stopBeforeBeatIdx.HasValue || stopBeforeBeatIdx.Value <= 0)))
            return state;

        int clampedLine = Math.Clamp(startLine, 0, Math.Max(0, script.TotalLines - 1));
        var lineBeats = new List<int>();
        ExecuteStatementsForInspect(script, script.Statements, clampedLine, stopBeforeBeatIdx, state, lineBeats);

        if (stopBeforeBeatIdx.HasValue)
        {
            for (int i = 0; i < lineBeats.Count; i++)
            {
                int bIdx = lineBeats[i];
                if (bIdx >= stopBeforeBeatIdx.Value)
                    break;
                ApplyBeat(script, script.Beats[bIdx], bIdx, state);
            }
        }

        state.PreviewChoices.Clear();
        state.PreviewChoiceVariable = null;
        state.PreviewInputVariable = null;
        state.PreviewInputPlaceholder = null;
        state.LastSfx = null;
        state.BeatTransition = null;
        state.BeatPauseSeconds = 0.0;
        state.BeatWaitForClick = false;
        return state;
    }

    private static InspectFlowSignal ExecuteStatementsForInspect(
        MuteParsedScript script,
        IReadOnlyList<MuteStatement> statements,
        int targetLine,
        int? stopBeforeBeatIdx,
        MuteStageState state,
        List<int> targetLineBeats)
    {
        bool targetIsInsideAnyStoryline = false;
        for (int i = 0; i < statements.Count; i++)
        {
            if (statements[i] is MuteStorylineStatement s &&
                targetLine >= s.StartLine &&
                targetLine <= s.EndLine)
            {
                targetIsInsideAnyStoryline = true;
                break;
            }
        }

        for (int i = 0; i < statements.Count; i++)
        {
            var stmt = statements[i];
            if (stmt.StartLine > targetLine)
                break;

            switch (stmt)
            {
                case MuteCharDeclStatement charStmt:
                    if (!state.Variables.ContainsKey(charStmt.Declaration.CharId))
                    {
                        state.Variables[charStmt.Declaration.CharId] = MuteValue.FromString(charStmt.Declaration.DisplayName);
                    }
                    break;

                case MuteStorylineStatement storylineStmt:
                    // Only evaluate the storyline enclosing `targetLine`; never run sibling storylines into each other!
                    if (targetLine >= storylineStmt.StartLine && targetLine <= storylineStmt.EndLine)
                    {
                        var sig = ExecuteStatementsForInspect(
                            script,
                            storylineStmt.Body,
                            targetLine,
                            stopBeforeBeatIdx,
                            state,
                            targetLineBeats);
                        if (sig != InspectFlowSignal.Normal)
                            return sig;
                    }
                    break;

                case MuteInputStatement inputStmt:
                    if (targetIsInsideAnyStoryline && statements == script.Statements)
                        break;
                    if (stopBeforeBeatIdx.HasValue && inputStmt.Line == targetLine)
                        return InspectFlowSignal.Halt;
                    if (inputStmt.Line == targetLine)
                    {
                        state.PreviewChoiceVariable = null;
                        state.PreviewChoices.Clear();
                        state.PreviewInputVariable = inputStmt.TargetVariable;
                        state.PreviewInputPlaceholder = state.Variables.TryGetValue(inputStmt.TargetVariable, out var curInVal) &&
                                                        curInVal.Kind == MuteValueKind.String &&
                                                        !string.IsNullOrEmpty(curInVal.StringValue)
                            ? curInVal.StringValue
                            : null;
                    }
                    else
                    {
                        state.PreviewInputVariable = null;
                        state.PreviewInputPlaceholder = null;
                    }
                    ApplyInputDefault(inputStmt, state);
                    break;

                case MuteInputChoiceStatement choiceStmt:
                    if (targetIsInsideAnyStoryline && statements == script.Statements)
                        break;

                    if (stopBeforeBeatIdx.HasValue && targetLine >= choiceStmt.StartLine && targetLine <= choiceStmt.EndLine)
                        return InspectFlowSignal.Halt;

                    if (targetLine >= choiceStmt.StartLine && targetLine <= choiceStmt.EndLine)
                    {
                        state.PreviewInputVariable = null;
                        state.PreviewInputPlaceholder = null;
                        state.PreviewChoiceVariable = choiceStmt.TargetVariable;
                        state.PreviewChoices.Clear();
                        state.PreviewChoices.AddRange(EvaluateChoiceOptions(script, choiceStmt, state));
                    }
                    else
                    {
                        state.PreviewChoiceVariable = null;
                        state.PreviewChoices.Clear();
                    }

                    ApplyInputChoiceDefault(script, choiceStmt, state);
                    break;

                case MuteAssignmentStatement assignStmt:
                    if (targetIsInsideAnyStoryline && statements == script.Statements && !assignStmt.IsGlobal)
                        break;
                    if (stopBeforeBeatIdx.HasValue && assignStmt.Line == targetLine)
                        return InspectFlowSignal.Halt;
                    ApplyAssignment(script, assignStmt, state);
                    break;

                case MuteBeatStatement beatStmt:
                    if (targetIsInsideAnyStoryline && statements == script.Statements)
                        break;
                    if (beatStmt.Beat.Line < targetLine)
                    {
                        ApplyBeat(script, beatStmt.Beat, beatStmt.BeatIndex, state);
                    }
                    else if (beatStmt.Beat.Line == targetLine)
                    {
                        targetLineBeats.Add(beatStmt.BeatIndex);
                    }
                    break;

                case MuteBreakStatement:
                    if (stmt.StartLine < targetLine)
                        return InspectFlowSignal.Break;
                    break;

                case MuteContinueStatement:
                    if (stmt.StartLine < targetLine)
                        return InspectFlowSignal.Continue;
                    break;

                case MuteReturnStatement:
                case MuteJumpStatement:
                    if (stmt.StartLine < targetLine)
                        return InspectFlowSignal.Halt;
                    break;

                case MuteCreditsStatement:
                    break;

                case MuteWhileStatement whileStmt:
                {
                    if (targetIsInsideAnyStoryline && statements == script.Statements)
                        break;

                    if (targetLine >= whileStmt.StartLine && targetLine <= whileStmt.EndLine)
                    {
                        // Cursor is inside the while block: preview a single pass up to targetLine without risking infinite loops
                        var sig = ExecuteStatementsForInspect(
                            script,
                            whileStmt.Body,
                            targetLine,
                            stopBeforeBeatIdx,
                            state,
                            targetLineBeats);
                        if (sig == InspectFlowSignal.Halt)
                            return sig;
                    }
                    else
                    {
                        // Cursor is past the while block: run loop up to MaxInspectLoopIterations
                        int iter = 0;
                        while (iter++ < MaxInspectLoopIterations &&
                               MuteExpressionEvaluator.EvaluateCondition(whileStmt.Condition, state.Variables))
                        {
                            var sig = ExecuteStatementsForInspect(
                                script,
                                whileStmt.Body,
                                targetLine,
                                stopBeforeBeatIdx,
                                state,
                                targetLineBeats);
                            if (sig == InspectFlowSignal.Break)
                                break;
                            if (sig == InspectFlowSignal.Halt)
                                return InspectFlowSignal.Halt;
                        }
                    }
                    break;
                }

                case MuteSwitchStatement switchStmt:
                {
                    if (targetIsInsideAnyStoryline && statements == script.Statements)
                        break;

                    int enclosingCaseIdx = FindEnclosingSwitchCaseIndex(switchStmt, targetLine);
                    if (enclosingCaseIdx >= 0)
                    {
                        var forcedCase = switchStmt.Cases[enclosingCaseIdx];
                        if (!forcedCase.IsDefault &&
                            forcedCase.Values.Count > 0 &&
                            switchStmt.Target is MuteVariableExpr targetVar &&
                            forcedCase.Values[0] is MuteLiteralExpr firstLit)
                        {
                            state.Variables[targetVar.Name] = firstLit.Value;
                        }

                        var sig = ExecuteStatementsForInspect(
                            script,
                            forcedCase.Body,
                            targetLine,
                            stopBeforeBeatIdx,
                            state,
                            targetLineBeats);
                        if (sig != InspectFlowSignal.Normal)
                            return sig;
                    }
                    else
                    {
                        var targetVal = MuteExpressionEvaluator.Evaluate(switchStmt.Target, state.Variables);
                        MuteSwitchCaseBranch? matchedBranch = null;
                        MuteSwitchCaseBranch? defaultBranch = null;

                        for (int c = 0; c < switchStmt.Cases.Count; c++)
                        {
                            var br = switchStmt.Cases[c];
                            if (br.IsDefault)
                            {
                                defaultBranch ??= br;
                                continue;
                            }

                            for (int v = 0; v < br.Values.Count; v++)
                            {
                                var caseVal = MuteExpressionEvaluator.Evaluate(br.Values[v], state.Variables);
                                if (targetVal.ValueEquals(caseVal))
                                {
                                    matchedBranch = br;
                                    break;
                                }
                            }

                            if (matchedBranch != null)
                                break;
                        }

                        var chosen = matchedBranch ?? defaultBranch;
                        if (chosen != null)
                        {
                            var sig = ExecuteStatementsForInspect(
                                script,
                                chosen.Body,
                                targetLine,
                                stopBeforeBeatIdx,
                                state,
                                targetLineBeats);
                            if (sig != InspectFlowSignal.Normal)
                                return sig;
                        }
                    }
                    break;
                }

                case MuteIfChainStatement chainStmt:
                {
                    if (targetIsInsideAnyStoryline && statements == script.Statements)
                        break;

                    int enclosingBranchIdx = FindEnclosingBranchIndex(chainStmt, targetLine);
                    if (enclosingBranchIdx >= 0)
                    {
                        var forcedBranch = chainStmt.Branches[enclosingBranchIdx];
                        var sig = ExecuteStatementsForInspect(
                            script,
                            forcedBranch.Body,
                            targetLine,
                            stopBeforeBeatIdx,
                            state,
                            targetLineBeats);
                        if (sig != InspectFlowSignal.Normal)
                            return sig;
                    }
                    else
                    {
                        for (int b = 0; b < chainStmt.Branches.Count; b++)
                        {
                            var branch = chainStmt.Branches[b];
                            if (branch.Condition == null ||
                                MuteExpressionEvaluator.EvaluateCondition(branch.Condition, state.Variables))
                            {
                                var sig = ExecuteStatementsForInspect(
                                    script,
                                    branch.Body,
                                    targetLine,
                                    stopBeforeBeatIdx,
                                    state,
                                    targetLineBeats);
                                if (sig != InspectFlowSignal.Normal)
                                    return sig;
                                break;
                            }
                        }
                    }
                    break;
                }
            }
        }

        return InspectFlowSignal.Normal;
    }

    private static int FindEnclosingSwitchCaseIndex(MuteSwitchStatement switchStmt, int targetLine)
    {
        if (targetLine <= switchStmt.StartLine || targetLine >= switchStmt.EndLine)
            return -1;

        for (int c = switchStmt.Cases.Count - 1; c >= 0; c--)
        {
            var br = switchStmt.Cases[c];
            if (targetLine >= br.HeaderLine && targetLine <= br.BodyEndLine)
                return c;
        }

        return -1;
    }

    private static int FindEnclosingBranchIndex(MuteIfChainStatement chain, int targetLine)
    {
        for (int b = chain.Branches.Count - 1; b >= 0; b--)
        {
            var branch = chain.Branches[b];
            if (targetLine == branch.HeaderLine)
                return b;

            if (targetLine >= branch.BodyStartLine &&
                (targetLine < branch.BodyEndLine ||
                 (targetLine == branch.BodyEndLine && targetLine < chain.EndLine)))
            {
                return b;
            }
        }

        return -1;
    }

    public static void ApplyBeatStageAndSpeaker(
        MuteParsedScript script,
        MuteStoryBeat beat,
        int beatIndex,
        MuteStageState state)
    {
        state.LastEvaluatedBeatIndex = beatIndex;
        state.LastEvaluatedLine = beat.Line;
        state.LastSfx = null;
        state.BeatTransition = null;
        state.BeatPauseSeconds = 0.0;
        state.BeatWaitForClick = false;

        // 1. Reset speaker on unindented narration box before directives run
        if (beat.ExplicitSpeakerId == null && beat.ParagraphSpeakerId == null && beat.StartsFreshBox && beat.DialogueText != null && !stateHasPendingStandaloneSpeaker(script, beatIndex))
        {
            // Narration / Thought line (no speaker)
            state.ActiveSpeakerId = null;
            state.ActiveSpeakerDisplayName = string.Empty;
        }

        // 2. Apply directives in order (even on standalone speaker headers like `*show.mina* mute`)
        string? beatSubjectCharId = beat.ExplicitSpeakerId ?? beat.ParagraphSpeakerId ?? state.ActiveSpeakerId;
        foreach (var dir in beat.Directives)
        {
            ApplyDirective(dir, state, beatSubjectCharId);
        }

        if (beat.ExplicitSpeakerId != null && (beat.DialogueText != null || beat.IsStandaloneSpeakerHeader))
        {
            state.ActiveSpeakerId = beat.ExplicitSpeakerId;
            state.ActiveSpeakerDisplayName = ResolveCharacterDisplayName(script, state, beat.ExplicitSpeakerId);
        }
    }

    public static void ApplyBeat(
        MuteParsedScript script,
        MuteStoryBeat beat,
        int beatIndex,
        MuteStageState state,
        int? activeLineCursorColumn = null)
    {
        ApplyBeatStageAndSpeaker(script, beat, beatIndex, state);

        if (beat.IsStandaloneSpeakerHeader)
            return;

        if (beat.DialogueText != null)
        {
            string rawEffectiveDialogue = ResolveDialogueForCursor(beat, activeLineCursorColumn);
            string effectiveDialogue = InterpolateStageText(script, state, rawEffectiveDialogue);

            if (beat.StartsFreshBox || string.IsNullOrEmpty(state.DialogueText))
            {
                state.DialogueText = effectiveDialogue;
            }
            else
            {
                state.DialogueText = MuteDialogueStyle.AppendBeatDialogue(state.DialogueText, effectiveDialogue);
            }
        }
    }

    private static string ResolveDialogueForCursor(MuteStoryBeat beat, int? activeLineCursorColumn)
    {
        if (activeLineCursorColumn is not { } col ||
            beat.DialogueStartCol < 0 ||
            col <= beat.DialogueStartCol ||
            col >= beat.EndCol ||
            beat.DialogueSegments.Count <= 1)
        {
            return beat.DialogueText ?? string.Empty;
        }

        bool hasAnyStop = false;
        for (int i = 0; i < beat.DialogueSegments.Count; i++)
        {
            if (beat.DialogueSegments[i].WaitForClickAfter)
            {
                hasAnyStop = true;
                break;
            }
        }

        if (!hasAnyStop)
            return beat.DialogueText ?? string.Empty;

        var sb = new System.Text.StringBuilder(beat.DialogueText?.Length ?? 32);
        for (int i = 0; i < beat.DialogueSegments.Count; i++)
        {
            var seg = beat.DialogueSegments[i];
            if (sb.Length > 0 && sb[^1] == ' ' && seg.Text.StartsWith(' '))
                sb.Append(seg.Text.AsSpan(1));
            else
                sb.Append(seg.Text);

            if (seg.WaitForClickAfter && col <= seg.RawLineEndCol)
                break;
        }

        return sb.ToString();
    }

    private static bool stateHasPendingStandaloneSpeaker(MuteParsedScript script, int beatIndex)
    {
        for (int i = beatIndex - 1; i >= 0; i--)
        {
            var prev = script.Beats[i];
            if (prev.IsStandaloneSpeakerHeader)
                return true;
            if (prev.DialogueText != null ||
                prev.Directives.Any(d => string.Equals(d.Category, "clear", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        return false;
    }

    private static void ApplyDirective(MuteDirectiveItem dir, MuteStageState state, string? defaultSubjectCharId = null)
    {
        string cat = dir.Category.ToLowerInvariant();
        string? target = dir.Target;
        string? subjectCharId = dir.SubjectCharId ?? defaultSubjectCharId ?? state.ActiveSpeakerId;

        switch (cat)
        {
            case "bg":
            case "background":
                state.ActiveBackground = string.Equals(target, "none", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : target;
                break;

            case "transition":
            case "trans":
                if (!string.IsNullOrEmpty(target))
                {
                    string normTrans = target.ToLowerInvariant();
                    state.ActiveTransition = normTrans;
                    state.BeatTransition = normTrans;
                }
                break;

            case "pause":
            case "wait":
                if (string.IsNullOrEmpty(target))
                {
                    state.BeatWaitForClick = true;
                }
                else if (double.TryParse(target, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double pauseSecs) &&
                         !double.IsNaN(pauseSecs) &&
                         !double.IsInfinity(pauseSecs) &&
                         pauseSecs >= 0.0)
                {
                    state.BeatPauseSeconds += pauseSecs;
                }
                break;

            case "bgm":
            case "music":
                state.ActiveBgm = string.Equals(target, "stop", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : target;
                break;

            case "sfx":
            case "sound":
                state.LastSfx = target;
                break;

            case "expression":
            case "expr":
                if (!string.IsNullOrEmpty(subjectCharId) && !string.IsNullOrEmpty(target))
                {
                    var sprite = GetOrCreateSprite(state, subjectCharId);
                    sprite.Expression = target;
                    sprite.Visible = true;
                }
                break;

            case "position":
            case "pos":
                if (!string.IsNullOrEmpty(subjectCharId) && !string.IsNullOrEmpty(target))
                {
                    var sprite = GetOrCreateSprite(state, subjectCharId);
                    sprite.PositionSlot = target.ToLowerInvariant();
                    sprite.Visible = !string.Equals(sprite.PositionSlot, "offscreen", StringComparison.OrdinalIgnoreCase);
                }
                break;

            case "show":
                if (!string.IsNullOrEmpty(target))
                {
                    var sprite = GetOrCreateSprite(state, target);
                    sprite.Visible = true;
                }
                else if (!string.IsNullOrEmpty(subjectCharId))
                {
                    var sprite = GetOrCreateSprite(state, subjectCharId);
                    sprite.Visible = true;
                }
                break;

            case "hide":
                if (string.IsNullOrEmpty(target))
                {
                    if (!string.IsNullOrEmpty(subjectCharId) &&
                        state.Sprites.TryGetValue(subjectCharId, out var activeSpr))
                    {
                        activeSpr.Visible = false;
                    }
                }
                else if (string.Equals(target, "all", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var s in state.Sprites.Values)
                        s.Visible = false;
                }
                else if (MuteKeywords.ValidPositions.Contains(target))
                {
                    foreach (var s in state.Sprites.Values)
                    {
                        if (string.Equals(s.PositionSlot, target, StringComparison.OrdinalIgnoreCase))
                            s.Visible = false;
                    }
                }
                else if (state.Sprites.TryGetValue(target, out var charSpr))
                {
                    charSpr.Visible = false;
                }
                break;

            case "clear":
                state.DialogueText = string.Empty;
                state.ActiveSpeakerId = null;
                state.ActiveSpeakerDisplayName = string.Empty;
                if (string.Equals(target, "all", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var s in state.Sprites.Values)
                        s.Visible = false;
                }
                break;
        }
    }

    private static MuteSpriteState GetOrCreateSprite(MuteStageState state, string charId)
    {
        if (!state.Sprites.TryGetValue(charId, out var sprite))
        {
            sprite = new MuteSpriteState
            {
                CharId = charId,
                Expression = "neutral",
                PositionSlot = "center",
                Visible = true
            };
            state.Sprites[charId] = sprite;
        }
        return sprite;
    }

    private sealed class StorylineScopeMetadata
    {
        public required int[] PlayablePcs { get; init; }
        public required string StructureHash { get; init; }
    }

    private sealed class ScriptReplayMetadata
    {
        public required string ContentHash { get; init; }
        public required Dictionary<int, MuteStorylinePcInfo> PcToInfo { get; init; }
        public required Dictionary<string, StorylineScopeMetadata> Scopes { get; init; }
    }

    private static readonly ConditionalWeakTable<MuteParsedScript, ScriptReplayMetadata> ReplayMetadataCache = new();

    public static double GetTransitionDurationSeconds(string? transitionKind)
    {
        if (string.IsNullOrEmpty(transitionKind))
            return 0.0;

        return transitionKind.ToLowerInvariant() switch
        {
            "instant" => 0.0,
            "dissolve" => 0.45,
            "fade" => 0.60,
            "wipe" => 0.45,
            "shake" or "vpunch" or "hpunch" => 0.35,
            _ => 0.0
        };
    }

    /// <summary>
    /// Computes (and caches per immutable parsed script) a deterministic SHA-256 hex digest of the script's
    /// token stream so save slots can detect exact script matches vs. post-release edits across runs and machines.
    /// </summary>
    public static string ComputeScriptContentHash(MuteParsedScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        return GetOrBuildReplayMetadata(script).ContentHash;
    }

    /// <summary>
    /// Returns true when a parsed <see cref="MuteStoryBeat"/> can stop or pause Live Play
    /// (dialogue line, timed stage pause, explicit stage wait, or timed stage transition).
    /// </summary>
    public static bool IsPlayableBeat(MuteStoryBeat beat)
    {
        if (beat.IsStandaloneSpeakerHeader)
            return false;

        if (beat.DialogueText != null)
            return true;

        for (int i = 0; i < beat.Directives.Count; i++)
        {
            var dir = beat.Directives[i];
            string cat = dir.Category.ToLowerInvariant();
            if (cat is "pause" or "wait")
            {
                if (string.IsNullOrEmpty(dir.Target))
                    return true;
                if (double.TryParse(dir.Target, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double secs) &&
                    double.IsFinite(secs) &&
                    secs > 0.0)
                {
                    return true;
                }
            }
            else if (cat is "transition" or "trans")
            {
                if (GetTransitionDurationSeconds(dir.Target) > 0.0)
                    return true;
            }
        }

        return false;
    }

    public readonly record struct MuteStorylinePcInfo(
        string StorylineName,
        int BeatOrdinalInStoryline,
        int PlayableBeatCount,
        string StorylineStructureHash);

    public static MuteStorylinePcInfo GetStorylineLocationForPc(MuteParsedScript script, int pc)
    {
        ArgumentNullException.ThrowIfNull(script);
        var meta = GetOrBuildReplayMetadata(script);
        if (meta.PcToInfo.TryGetValue(pc, out var info))
            return info;

        var topScope = meta.Scopes[string.Empty];
        return new MuteStorylinePcInfo(string.Empty, -1, topScope.PlayablePcs.Length, topScope.StructureHash);
    }

    public static bool TryResolveStorylineBeatPc(
        MuteParsedScript script,
        string storylineName,
        int beatOrdinalInStoryline,
        out int resolvedPc,
        out int playableBeatCount,
        out string storylineStructureHash)
    {
        ArgumentNullException.ThrowIfNull(script);
        resolvedPc = -1;
        playableBeatCount = 0;
        storylineStructureHash = string.Empty;

        string key = storylineName ?? string.Empty;
        var meta = GetOrBuildReplayMetadata(script);
        if (!meta.Scopes.TryGetValue(key, out var scope))
            return false;

        playableBeatCount = scope.PlayablePcs.Length;
        storylineStructureHash = scope.StructureHash;
        if (beatOrdinalInStoryline < 0 || beatOrdinalInStoryline >= scope.PlayablePcs.Length)
            return false;

        resolvedPc = scope.PlayablePcs[beatOrdinalInStoryline];
        return true;
    }

    private static ScriptReplayMetadata GetOrBuildReplayMetadata(MuteParsedScript script) =>
        ReplayMetadataCache.GetValue(script, static s => BuildReplayMetadata(s));

    private static ScriptReplayMetadata BuildReplayMetadata(MuteParsedScript script)
    {
        // 1. Compute deterministic token-stream SHA-256 once
        var contentSb = new StringBuilder(Math.Max(64, script.LineTokens.Count * 24));
        for (int lineIdx = 0; lineIdx < script.LineTokens.Count; lineIdx++)
        {
            var tokens = script.LineTokens[lineIdx];
            for (int t = 0; t < tokens.Count; t++)
            {
                var tok = tokens[t];
                if (tok.Kind is MuteTokenKind.Whitespace or MuteTokenKind.Comment)
                    continue;
                contentSb.Append((int)tok.Kind);
                contentSb.Append(':');
                contentSb.Append(tok.Text);
                contentSb.Append('\u001F');
            }
            contentSb.Append('\n');
        }
        string contentHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(contentSb.ToString())));

        // 2. Single-pass scope indexing over RuntimeOps (O(Ops) total, zero duplicate scans)
        int opCount = script.RuntimeOps.Count;
        var ranges = CollectStorylineRanges(script);
        var pcOwner = new string[opCount];
        Array.Fill(pcOwner, string.Empty);
        for (int r = 0; r < ranges.Count; r++)
        {
            var range = ranges[r];
            for (int curPc = range.StartPc; curPc < range.EndPc; curPc++)
            {
                pcOwner[curPc] = range.Name;
            }
        }

        var scopeBuilders = new Dictionary<string, (List<int> PlayablePcs, StringBuilder Sig)>(
            ranges.Count + 1,
            StringComparer.Ordinal);
        scopeBuilders[string.Empty] = (new List<int>(), new StringBuilder("S:|"));
        for (int r = 0; r < ranges.Count; r++)
        {
            string name = ranges[r].Name;
            if (!scopeBuilders.ContainsKey(name))
            {
                var sb = new StringBuilder(64);
                sb.Append("S:").Append(name).Append('|');
                scopeBuilders[name] = (new List<int>(), sb);
            }
        }

        var pcToOrdinal = new int[opCount];
        Array.Fill(pcToOrdinal, -1);

        for (int curPc = 0; curPc < opCount; curPc++)
        {
            string owner = pcOwner[curPc];
            var (playablePcs, sig) = scopeBuilders[owner];
            var op = script.RuntimeOps[curPc];
            if (AppendPlayableOpSignature(script, op, sig))
            {
                pcToOrdinal[curPc] = playablePcs.Count;
                playablePcs.Add(curPc);
            }
            else if (op is MuteJumpStorylineRuntimeOp storyJump)
            {
                sig.Append("J:").Append(storyJump.TargetStoryline).Append(';');
            }
            else if (op is MuteCreditsRuntimeOp creditsOp)
            {
                sig.Append("CR:").Append(creditsOp.TargetCredits).Append(';');
            }
        }

        var scopes = new Dictionary<string, StorylineScopeMetadata>(scopeBuilders.Count, StringComparer.Ordinal);
        foreach (var kv in scopeBuilders)
        {
            string structHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(kv.Value.Sig.ToString())));
            scopes[kv.Key] = new StorylineScopeMetadata
            {
                PlayablePcs = kv.Value.PlayablePcs.ToArray(),
                StructureHash = structHash
            };
        }

        var pcToInfo = new Dictionary<int, MuteStorylinePcInfo>(opCount);
        for (int curPc = 0; curPc < opCount; curPc++)
        {
            string owner = pcOwner[curPc];
            var scope = scopes[owner];
            pcToInfo[curPc] = new MuteStorylinePcInfo(
                owner,
                pcToOrdinal[curPc],
                scope.PlayablePcs.Length,
                scope.StructureHash);
        }

        return new ScriptReplayMetadata
        {
            ContentHash = contentHash,
            PcToInfo = pcToInfo,
            Scopes = scopes
        };
    }

    private static List<(string Name, int StartPc, int EndPc)> CollectStorylineRanges(MuteParsedScript script)
    {
        var ranges = new List<(string Name, int StartPc, int EndPc)>(script.StorylineEntryPcs.Count);
        foreach (var kv in script.StorylineEntryPcs)
        {
            int entryPc = kv.Value;
            if (entryPc < 0 || entryPc >= script.RuntimeOps.Count)
                continue;

            int endPc = script.RuntimeOps.Count;
            if (entryPc > 0 &&
                script.RuntimeOps[entryPc - 1] is MuteJumpRuntimeOp skipJump &&
                skipJump.TargetPc >= entryPc &&
                skipJump.TargetPc <= script.RuntimeOps.Count)
            {
                endPc = skipJump.TargetPc;
            }
            ranges.Add((kv.Key, entryPc, endPc));
        }
        return ranges;
    }

    private static bool AppendPlayableOpSignature(MuteParsedScript script, MuteRuntimeOp op, StringBuilder sig)
    {
        switch (op)
        {
            case MuteBeatRuntimeOp beatOp when beatOp.BeatIndex >= 0 && beatOp.BeatIndex < script.Beats.Count:
            {
                var beat = script.Beats[beatOp.BeatIndex];
                if (!IsPlayableBeat(beat))
                    return false;

                int stopCount = 0;
                for (int s = 0; s + 1 < beat.DialogueSegments.Count; s++)
                {
                    if (beat.DialogueSegments[s].WaitForClickAfter)
                        stopCount++;
                }

                sig.Append(beat.DialogueText != null ? 'D' : 'P');
                sig.Append(stopCount);
                sig.Append(';');
                return true;
            }

            case MuteInputRuntimeOp inputOp:
                sig.Append("I:").Append(inputOp.Statement.TargetVariable).Append(';');
                return true;

            case MuteInputChoiceRuntimeOp choiceOp:
                sig.Append("C:").Append(choiceOp.Statement.TargetVariable).Append('(');
                for (int i = 0; i < choiceOp.Statement.Options.Count; i++)
                {
                    if (i > 0) sig.Append(',');
                    sig.Append(choiceOp.Statement.Options[i].Key);
                }
                sig.Append(");");
                return true;

            default:
                return false;
        }
    }
}
