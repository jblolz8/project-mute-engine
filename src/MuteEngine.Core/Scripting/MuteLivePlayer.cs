using System.Text;

namespace MuteEngine.Core.Scripting;

public readonly record struct MuteLiveChoiceOption(
    string Key,
    string DisplayLabel);

public enum MuteHistoryEntryKind : byte
{
    Dialogue = 0,
    Choice = 1,
    TextInput = 2
}

public readonly record struct MuteHistoryEntry(
    MuteHistoryEntryKind Kind,
    string? SpeakerDisplayName,
    string RichText,
    string PlainText,
    int SourceLine);

/// <summary>
/// Stateful runtime playback controller for "Play Live" mode (docked and fullscreen).
/// Drives typewriter text reveal, inline /p pauses, inline /s stops, stage transitions,
/// *pause.X* / *wait* directives, auto-continuing pure stage beats, live user text input
/// (<c>input_text &lt;var&gt;</c>), interactive player choices (<c>input_choice</c>),
/// runtime variable assignments, <c>if/else</c>, <c>switch/case</c>, <c>while</c> loops,
/// cross-file <c>storyline</c> / <c>jump</c> routing, and fast-forward test skip.
/// </summary>
public sealed class MuteLivePlayer
{
    public const int MaxStepSafetyLimit = 8192;

    private MuteParsedScript? _script;
    private MuteParsedScript? _initialScript;
    private MuteProjectScriptIndex? _scriptIndex;
    private string? _initialEntryStoryline;

    private readonly List<PreparedDialogueSegment> _segments = new();
    private readonly List<MuteLiveChoiceOption> _activeChoices = new();
    private readonly List<MuteHistoryEntry> _history = new();
    private readonly StringBuilder _completedSegmentsText = new();
    private string _baseDialoguePrefix = string.Empty;
    private int _baseDialogueVisibleCharCount;
    private int _completedSegmentsVisibleCharCount;
    private string _preservedSpeakerNameBeforeTransition = string.Empty;
    private bool _currentBeatLoggedToHistory;

    private int _pc;
    private int _segIndex;
    private bool _currentSegmentTextAppended;
    private double _charProgressInSeg;
    private double _stagePauseRemaining;
    private double _inlinePauseRemaining;
    private double _skipAccumulator;
    private bool _hasDialogueOnBeat;
    private bool _beatRequiresClickAtEnd;
    private bool _beatStartsFreshBox;
    private string? _pendingSfx;

    private readonly record struct PreparedDialogueSegment(
        string NormalizedText,
        int VisibleCharCount,
        double PauseAfterSeconds,
        bool WaitForClickAfter);

    public bool IsActive { get; private set; }
    public bool IsFinished { get; private set; }
    public bool HaltedByLoopLimit { get; private set; }
    public string? UnresolvedJumpStoryline { get; private set; }
    public MuteStageState CurrentStage { get; private set; } = new();
    public MuteStageState? PreviousStage { get; private set; }

    /// <summary>
    /// The complete target dialogue box text for the current beat (including any prefix from same-box continuation
    /// and all segments of the current beat), used by the stage renderer to word-wrap the full box once before typewriter animation.
    /// </summary>
    public string FullBoxDialogueText { get; private set; } = string.Empty;

    /// <summary>
    /// Number of visible characters (excluding rich text markup tags and '\n') revealed so far in <see cref="FullBoxDialogueText"/>.
    /// </summary>
    public int VisibleDialogueCharCount { get; private set; }

    /// <summary>
    /// Chronological log of dialogue beats, player choices, and submitted text inputs during the active playthrough.
    /// </summary>
    public IReadOnlyList<MuteHistoryEntry> History => _history;

    public string CurrentScriptPath => _script?.FilePath ?? string.Empty;
    public MuteParsedScript? ActiveScript => _script;

    public int CurrentBeatIndex { get; private set; } = -1;
    public int CurrentLine { get; private set; }

    public string? ActiveTransitionKind { get; private set; }
    public double TransitionDurationSeconds { get; private set; }
    public double TransitionRemainingSeconds { get; private set; }
    public float TransitionProgress => TransitionDurationSeconds > 0.0001
        ? (float)Math.Clamp(1.0 - (TransitionRemainingSeconds / TransitionDurationSeconds), 0.0, 1.0)
        : 1.0f;

    public bool IsInTransition => TransitionRemainingSeconds > 0.0001;
    public bool IsInStagePause => _stagePauseRemaining > 0.0001;
    public bool IsInInlinePause => _inlinePauseRemaining > 0.0001;
    public bool IsTypewriting { get; private set; }
    public bool WaitingForInlineStopClick { get; private set; }
    public bool WaitingForBeatClick { get; private set; }
    public bool WaitingForTextInput { get; private set; }
    public string? PendingInputVariable { get; private set; }
    public string PendingInputPlaceholder { get; private set; } = string.Empty;

    public bool WaitingForChoiceInput { get; private set; }
    public string? PendingChoiceVariable { get; private set; }
    public IReadOnlyList<MuteLiveChoiceOption> ActiveChoices => _activeChoices;

    public bool IsWaitingForInteractivePrompt => WaitingForTextInput || WaitingForChoiceInput;
    public bool IsWaitingForAnyClick => !IsFinished && !IsWaitingForInteractivePrompt && (WaitingForInlineStopClick || WaitingForBeatClick);
    public bool IsAnimating => !IsFinished && !IsWaitingForInteractivePrompt && (IsInTransition || IsInStagePause || IsTypewriting || IsInInlinePause);

    /// <summary>
    /// True while a scene transition or pre-dialogue stage pause is running before a fresh dialogue box begins typing.
    /// </summary>
    public bool HideFreshDialogueDuringStageIntro =>
        _hasDialogueOnBeat && _beatStartsFreshBox && (IsInTransition || IsInStagePause);

    public double CharsPerSecond { get; set; } = 45.0;
    public double SkipBeatIntervalSeconds { get; set; } = 0.075;

    public string? ConsumePendingSfx()
    {
        string? sfx = _pendingSfx;
        _pendingSfx = null;
        return sfx;
    }

    public void Stop()
    {
        IsActive = false;
        IsFinished = false;
        HaltedByLoopLimit = false;
        UnresolvedJumpStoryline = null;
        IsTypewriting = false;
        WaitingForInlineStopClick = false;
        WaitingForBeatClick = false;
        WaitingForTextInput = false;
        PendingInputVariable = null;
        PendingInputPlaceholder = string.Empty;
        WaitingForChoiceInput = false;
        PendingChoiceVariable = null;
        _activeChoices.Clear();
        _history.Clear();
        FullBoxDialogueText = string.Empty;
        VisibleDialogueCharCount = 0;
        TransitionRemainingSeconds = 0.0;
        TransitionDurationSeconds = 0.0;
        ActiveTransitionKind = null;
        _stagePauseRemaining = 0.0;
        _inlinePauseRemaining = 0.0;
        _pendingSfx = null;
    }

    public void StartFromBeginning(
        MuteParsedScript script,
        MuteProjectScriptIndex? scriptIndex = null,
        string? entryStoryline = null)
    {
        Start(script, 0, 0, restartFromBeginning: true, scriptIndex, entryStoryline);
    }

    public void Start(
        MuteParsedScript script,
        int startLine,
        int startCol = 0,
        bool restartFromBeginning = false,
        MuteProjectScriptIndex? scriptIndex = null,
        string? entryStoryline = null)
    {
        _script = script;
        _initialScript = script;
        _scriptIndex = scriptIndex;
        _initialEntryStoryline = entryStoryline;

        IsActive = true;
        IsFinished = false;
        HaltedByLoopLimit = false;
        UnresolvedJumpStoryline = null;
        PreviousStage = null;
        _pendingSfx = null;
        _skipAccumulator = 0.0;
        _history.Clear();
        FullBoxDialogueText = string.Empty;
        VisibleDialogueCharCount = 0;
        ResetBeatRuntimeTimers();

        if (script.RuntimeOps.Count == 0 && string.IsNullOrWhiteSpace(entryStoryline))
        {
            CurrentStage = new MuteStageState();
            MuteStoryEvaluator.SeedInitialState(script, CurrentStage, scriptIndex);
            CurrentBeatIndex = -1;
            CurrentLine = Math.Clamp(startLine, 0, Math.Max(0, script.TotalLines - 1));
            IsFinished = true;
            return;
        }

        if (restartFromBeginning || !string.IsNullOrWhiteSpace(entryStoryline))
        {
            CurrentStage = new MuteStageState();
            MuteStoryEvaluator.SeedInitialState(script, CurrentStage, scriptIndex);

            int startPc = 0;
            if (!string.IsNullOrWhiteSpace(entryStoryline))
            {
                string trimmedStory = entryStoryline.Trim();
                if (script.StorylineEntryPcs.TryGetValue(trimmedStory, out int localEntryPc))
                {
                    startPc = localEntryPc;
                }
                else if (scriptIndex != null &&
                         scriptIndex.TryResolveStorylineTarget(trimmedStory, out var extScript, out int extEntryPc))
                {
                    _script = extScript;
                    MuteStoryEvaluator.MergeNewScriptCharactersIntoState(_script, CurrentStage);
                    startPc = extEntryPc;
                }
                else
                {
                    UnresolvedJumpStoryline = trimmedStory;
                    CurrentBeatIndex = -1;
                    CurrentLine = 0;
                    IsFinished = true;
                    return;
                }
            }
            else if (!script.HasTopLevelExecutableOps &&
                     script.StorylineOrder.Count > 0 &&
                     script.StorylineEntryPcs.TryGetValue(script.StorylineOrder[0], out int firstStoryPc))
            {
                startPc = firstStoryPc;
            }

            EnterOpSequence(startPc);
            return;
        }

        int clampedLine = Math.Clamp(startLine, 0, Math.Max(0, script.TotalLines - 1));
        int targetPc = -1;
        int? targetBeatIdxForLineStart = null;

        for (int pc = 0; pc < script.RuntimeOps.Count; pc++)
        {
            var op = script.RuntimeOps[pc];
            if (op is MuteJumpRuntimeOp)
                continue;

            if (op.Line < clampedLine)
                continue;

            if (op is MuteBeatRuntimeOp beatOp &&
                op.Line == clampedLine &&
                startCol > 0 &&
                clampedLine < script.LineToBeatIndices.Length &&
                script.LineToBeatIndices[clampedLine].Count > 1)
            {
                var lineBeats = script.LineToBeatIndices[clampedLine];
                int chosenBeatIdx = lineBeats[^1];
                for (int k = 0; k < lineBeats.Count; k++)
                {
                    int candidateIdx = lineBeats[k];
                    if (startCol < script.Beats[candidateIdx].EndCol)
                    {
                        chosenBeatIdx = candidateIdx;
                        break;
                    }
                }

                for (int scanPc = pc; scanPc < script.RuntimeOps.Count; scanPc++)
                {
                    if (script.RuntimeOps[scanPc] is MuteBeatRuntimeOp bScan && bScan.BeatIndex == chosenBeatIdx)
                    {
                        targetPc = scanPc;
                        targetBeatIdxForLineStart = chosenBeatIdx;
                        break;
                    }
                }
                if (targetPc < 0)
                {
                    targetPc = pc;
                    targetBeatIdxForLineStart = beatOp.BeatIndex;
                }
            }
            else
            {
                targetPc = pc;
                if (op is MuteBeatRuntimeOp bOp)
                    targetBeatIdxForLineStart = bOp.BeatIndex;
                else
                    targetBeatIdxForLineStart = int.MaxValue;
            }
            break;
        }

        if (targetPc < 0)
        {
            if (!script.HasTopLevelExecutableOps &&
                script.StorylineOrder.Count > 0 &&
                script.StorylineEntryPcs.TryGetValue(script.StorylineOrder[0], out int fallbackStoryPc))
            {
                CurrentStage = new MuteStageState();
                MuteStoryEvaluator.SeedInitialState(script, CurrentStage, scriptIndex);
                EnterOpSequence(fallbackStoryPc);
                return;
            }

            targetPc = 0;
            targetBeatIdxForLineStart = null;
        }

        if (targetPc == 0)
        {
            CurrentStage = new MuteStageState();
            MuteStoryEvaluator.SeedInitialState(script, CurrentStage, scriptIndex);
        }
        else
        {
            int targetOpLine = script.RuntimeOps[targetPc].Line;
            CurrentStage = MuteStoryEvaluator.EvaluateStateBeforeLiveStart(
                script,
                targetOpLine,
                targetBeatIdxForLineStart,
                scriptIndex);
        }

        EnterOpSequence(targetPc);
    }

    public bool SubmitTextInput(string? submittedText)
    {
        if (!IsActive || _script == null || !WaitingForTextInput || PendingInputVariable == null)
            return false;

        string targetVar = PendingInputVariable;
        int inputLine = CurrentLine;
        WaitingForTextInput = false;
        PendingInputVariable = null;
        PendingInputPlaceholder = string.Empty;

        MuteStoryEvaluator.ApplySubmittedInput(_script, targetVar, submittedText, CurrentStage);
        string resolvedVal = CurrentStage.Variables.TryGetValue(targetVar, out var v) ? v.ToDisplayString() : (submittedText ?? string.Empty);
        _history.Add(new MuteHistoryEntry(
            MuteHistoryEntryKind.TextInput,
            targetVar,
            resolvedVal,
            MuteRichText.StripRichTextTags(resolvedVal),
            inputLine));

        EnterOpSequence(_pc + 1);
        return true;
    }

    public bool SubmitChoiceInput(int optionIndex)
    {
        if (!IsActive || _script == null || !WaitingForChoiceInput || PendingChoiceVariable == null)
            return false;

        if (optionIndex < 0 || optionIndex >= _activeChoices.Count)
            return false;

        string chosenKey = _activeChoices[optionIndex].Key;
        return SubmitChoiceKey(chosenKey);
    }

    public bool SubmitChoiceKey(string chosenKey)
    {
        if (!IsActive || _script == null || !WaitingForChoiceInput || PendingChoiceVariable == null)
            return false;

        bool exists = false;
        string chosenLabel = chosenKey;
        for (int i = 0; i < _activeChoices.Count; i++)
        {
            if (string.Equals(_activeChoices[i].Key, chosenKey, StringComparison.Ordinal))
            {
                exists = true;
                chosenLabel = _activeChoices[i].DisplayLabel;
                break;
            }
        }

        if (!exists)
            return false;

        string targetVar = PendingChoiceVariable;
        int choiceLine = CurrentLine;
        WaitingForChoiceInput = false;
        PendingChoiceVariable = null;
        _activeChoices.Clear();

        _history.Add(new MuteHistoryEntry(
            MuteHistoryEntryKind.Choice,
            targetVar,
            chosenLabel,
            MuteRichText.StripRichTextTags(chosenLabel),
            choiceLine));

        MuteStoryEvaluator.ApplySubmittedChoice(_script, targetVar, chosenKey, CurrentStage);
        EnterOpSequence(_pc + 1);
        return true;
    }

    public void Update(double deltaTimeSeconds, bool isSkipping = false)
    {
        if (!IsActive || _script == null || IsFinished || IsWaitingForInteractivePrompt)
            return;

        double dt = Math.Max(0.0, deltaTimeSeconds);

        if (isSkipping)
        {
            if (IsAnimating || WaitingForInlineStopClick)
            {
                CompleteEntireCurrentBeatImmediately();
            }

            double interval = double.IsFinite(SkipBeatIntervalSeconds)
                ? Math.Max(0.005, SkipBeatIntervalSeconds)
                : 0.075;

            _skipAccumulator += dt;
            int skipSafety = 0;
            while (_skipAccumulator >= interval && !IsFinished && !IsWaitingForInteractivePrompt && skipSafety++ < 64)
            {
                _skipAccumulator -= interval;
                if (WaitingForBeatClick || WaitingForInlineStopClick || IsAnimating)
                {
                    CompleteEntireCurrentBeatImmediately();
                    EnterOpSequence(_pc + 1);
                    if (!IsFinished && !IsWaitingForInteractivePrompt)
                    {
                        CompleteEntireCurrentBeatImmediately();
                    }
                }
            }
            return;
        }

        _skipAccumulator = 0.0;

        int safety = 0;
        while (dt > 0.0 && !IsFinished && !IsWaitingForInteractivePrompt && safety++ < 64)
        {
            // 1. Tick stage transition
            if (TransitionRemainingSeconds > 0.0)
            {
                double consume = Math.Min(dt, TransitionRemainingSeconds);
                TransitionRemainingSeconds -= consume;
                dt -= consume;
                if (TransitionRemainingSeconds <= 1e-6)
                {
                    TransitionRemainingSeconds = 0.0;
                    ActiveTransitionKind = null;
                    PreviousStage = null;
                    OnStageIntroPhaseAdvanced();
                }
                continue;
            }

            // 2. Tick stage timed pause (*pause.1.5*)
            if (_stagePauseRemaining > 0.0)
            {
                double consume = Math.Min(dt, _stagePauseRemaining);
                _stagePauseRemaining -= consume;
                dt -= consume;
                if (_stagePauseRemaining <= 1e-6)
                {
                    _stagePauseRemaining = 0.0;
                    OnStageIntroPhaseAdvanced();
                }
                continue;
            }

            // 3. If waiting for click (/s or end of beat), consume no further time
            if (WaitingForInlineStopClick || WaitingForBeatClick)
                break;

            // 4. Tick inline pause (/p or /p=<ms>)
            if (_inlinePauseRemaining > 0.0)
            {
                double consume = Math.Min(dt, _inlinePauseRemaining);
                _inlinePauseRemaining -= consume;
                dt -= consume;
                if (_inlinePauseRemaining <= 1e-6)
                {
                    _inlinePauseRemaining = 0.0;
                    AdvanceAfterSegmentPostDelay();
                }
                continue;
            }

            // 5. Tick typewriter characters
            if (IsTypewriting && _segIndex < _segments.Count)
            {
                var seg = _segments[_segIndex];
                int totalChars = seg.VisibleCharCount;
                double charsRemaining = Math.Max(0.0, totalChars - _charProgressInSeg);
                double rate = Math.Max(1.0, CharsPerSecond);
                double timeNeeded = charsRemaining / rate;

                if (dt < timeNeeded)
                {
                    _charProgressInSeg += dt * rate;
                    dt = 0.0;
                    SyncDisplayedDialogue();
                }
                else
                {
                    dt -= timeNeeded;
                    _charProgressInSeg = totalChars;
                    if (!_currentSegmentTextAppended)
                    {
                        _completedSegmentsText.Append(seg.NormalizedText);
                        _completedSegmentsVisibleCharCount += seg.VisibleCharCount;
                        _currentSegmentTextAppended = true;
                    }
                    SyncDisplayedDialogue(currentSegPartialCount: 0);
                    IsTypewriting = false;

                    if (seg.PauseAfterSeconds > 0.0)
                    {
                        _inlinePauseRemaining = seg.PauseAfterSeconds;
                    }
                    else
                    {
                        AdvanceAfterSegmentPostDelay();
                    }
                }
                continue;
            }

            break;
        }
    }

    public void AdvanceOrSkip()
    {
        if (!IsActive || _script == null || IsWaitingForInteractivePrompt)
            return;

        if (IsFinished)
        {
            var restartScript = _initialScript ?? _script;
            Start(
                restartScript,
                startLine: 0,
                startCol: 0,
                restartFromBeginning: true,
                scriptIndex: _scriptIndex,
                entryStoryline: _initialEntryStoryline);
            return;
        }

        // 1. Skip active animations up to next /s stop or end of beat
        if (IsAnimating)
        {
            TransitionRemainingSeconds = 0.0;
            ActiveTransitionKind = null;
            PreviousStage = null;
            _stagePauseRemaining = 0.0;
            _inlinePauseRemaining = 0.0;

            if (!_hasDialogueOnBeat)
            {
                if (_beatRequiresClickAtEnd)
                {
                    WaitingForBeatClick = true;
                }
                else
                {
                    EnterOpSequence(_pc + 1);
                }
                return;
            }

            CurrentStage.ActiveSpeakerDisplayName = _preservedSpeakerNameBeforeTransition;

            while (_segIndex < _segments.Count)
            {
                var seg = _segments[_segIndex];
                if (!_currentSegmentTextAppended)
                {
                    _completedSegmentsText.Append(seg.NormalizedText);
                    _completedSegmentsVisibleCharCount += seg.VisibleCharCount;
                    _currentSegmentTextAppended = true;
                }
                _charProgressInSeg = 0.0;

                if (seg.WaitForClickAfter && _segIndex + 1 < _segments.Count)
                {
                    IsTypewriting = false;
                    WaitingForInlineStopClick = true;
                    SyncDisplayedDialogue(currentSegPartialCount: 0);
                    return;
                }

                _segIndex++;
                _currentSegmentTextAppended = false;
            }

            IsTypewriting = false;
            WaitingForInlineStopClick = false;
            WaitingForBeatClick = true;
            SyncDisplayedDialogue(currentSegPartialCount: 0);
            LogCurrentBeatToHistoryIfComplete();
            return;
        }

        // 2. Resume after inline /s stop
        if (WaitingForInlineStopClick)
        {
            WaitingForInlineStopClick = false;
            _segIndex++;
            _currentSegmentTextAppended = false;
            BeginSegmentOrFinishBeat();
            return;
        }

        // 3. Advance to next op
        if (WaitingForBeatClick)
        {
            WaitingForBeatClick = false;
            EnterOpSequence(_pc + 1);
        }
    }

    private void EnterOpSequence(int startPc)
    {
        if (_script == null)
            return;

        int pc = startPc;
        int safety = 0;

        while (pc >= 0 && pc < _script.RuntimeOps.Count && safety < MaxStepSafetyLimit)
        {
            safety++;
            ResetBeatRuntimeTimers();
            _pc = pc;
            var op = _script.RuntimeOps[pc];

            switch (op)
            {
                case MuteAssignRuntimeOp assignOp:
                    CurrentLine = assignOp.Statement.Line;
                    MuteStoryEvaluator.ApplyAssignment(_script, assignOp.Statement, CurrentStage);
                    pc++;
                    continue;

                case MuteInputRuntimeOp inputOp:
                    CurrentLine = inputOp.Statement.Line;
                    WaitingForTextInput = true;
                    PendingInputVariable = inputOp.Statement.TargetVariable;
                    PendingInputPlaceholder = CurrentStage.Variables.TryGetValue(inputOp.Statement.TargetVariable, out var existingVal) &&
                                              existingVal.Kind == MuteValueKind.String
                        ? existingVal.StringValue
                        : string.Empty;
                    return;

                case MuteInputChoiceRuntimeOp choiceOp:
                {
                    CurrentLine = choiceOp.Statement.StartLine;
                    var evaluated = MuteStoryEvaluator.EvaluateChoiceOptions(_script, choiceOp.Statement, CurrentStage);
                    _activeChoices.Clear();
                    for (int i = 0; i < evaluated.Count; i++)
                    {
                        if (evaluated[i].IsEnabled && !string.IsNullOrEmpty(evaluated[i].Key))
                        {
                            _activeChoices.Add(new MuteLiveChoiceOption(evaluated[i].Key, evaluated[i].DisplayLabel));
                        }
                    }

                    if (_activeChoices.Count == 0)
                    {
                        CurrentStage.Variables[choiceOp.Statement.TargetVariable] = MuteValue.EmptyString;
                        pc++;
                        continue;
                    }

                    WaitingForChoiceInput = true;
                    PendingChoiceVariable = choiceOp.Statement.TargetVariable;
                    return;
                }

                case MuteJumpIfFalseRuntimeOp jumpFalseOp:
                    CurrentLine = jumpFalseOp.Line;
                    if (!MuteExpressionEvaluator.EvaluateCondition(jumpFalseOp.Condition, CurrentStage.Variables))
                    {
                        pc = jumpFalseOp.TargetPc;
                    }
                    else
                    {
                        pc++;
                    }
                    continue;

                case MuteJumpIfEqualRuntimeOp jumpEqOp:
                {
                    CurrentLine = jumpEqOp.Line;
                    var leftVal = MuteExpressionEvaluator.Evaluate(jumpEqOp.Left, CurrentStage.Variables);
                    var rightVal = MuteExpressionEvaluator.Evaluate(jumpEqOp.Right, CurrentStage.Variables);
                    if (leftVal.ValueEquals(rightVal))
                    {
                        pc = jumpEqOp.TargetPc;
                    }
                    else
                    {
                        pc++;
                    }
                    continue;
                }

                case MuteJumpRuntimeOp jumpOp:
                    pc = jumpOp.TargetPc;
                    continue;

                case MuteJumpStorylineRuntimeOp storyJumpOp:
                {
                    CurrentLine = storyJumpOp.Line;
                    if (_script.StorylineEntryPcs.TryGetValue(storyJumpOp.TargetStoryline, out int sameFilePc))
                    {
                        pc = sameFilePc;
                        continue;
                    }

                    if (_scriptIndex != null &&
                        _scriptIndex.TryResolveStorylineTarget(storyJumpOp.TargetStoryline, out var targetScript, out int crossFilePc))
                    {
                        _script = targetScript;
                        MuteStoryEvaluator.MergeNewScriptCharactersIntoState(_script, CurrentStage);
                        pc = crossFilePc;
                        continue;
                    }

                    // Unresolved storyline target: halt cleanly and record diagnostic target
                    UnresolvedJumpStoryline = storyJumpOp.TargetStoryline;
                    ResetBeatRuntimeTimers();
                    PreviousStage = null;
                    IsFinished = true;
                    return;
                }

                case MuteHaltRuntimeOp haltOp:
                    CurrentLine = haltOp.Line;
                    ResetBeatRuntimeTimers();
                    PreviousStage = null;
                    IsFinished = true;
                    return;

                case MuteBeatRuntimeOp beatOp:
                {
                    int beatIndex = beatOp.BeatIndex;
                    CurrentBeatIndex = beatIndex;
                    var beat = _script.Beats[beatIndex];
                    CurrentLine = beat.Line;

                    var stageBeforeBeat = CurrentStage.Clone();
                    string dialogueBeforeBeat = CurrentStage.DialogueText;

                    MuteStoryEvaluator.ApplyBeatStageAndSpeaker(_script, beat, beatIndex, CurrentStage);

                    if (!string.IsNullOrEmpty(CurrentStage.LastSfx))
                    {
                        _pendingSfx = CurrentStage.LastSfx;
                    }

                    double transDur = GetTransitionDurationSeconds(CurrentStage.BeatTransition);
                    if (transDur > 0.0)
                    {
                        PreviousStage = stageBeforeBeat;
                        ActiveTransitionKind = CurrentStage.BeatTransition;
                        TransitionDurationSeconds = transDur;
                        TransitionRemainingSeconds = transDur;
                    }
                    else
                    {
                        PreviousStage = null;
                        ActiveTransitionKind = null;
                        TransitionDurationSeconds = 0.0;
                        TransitionRemainingSeconds = 0.0;
                    }

                    _stagePauseRemaining = Math.Max(0.0, CurrentStage.BeatPauseSeconds);

                    if (beat.IsStandaloneSpeakerHeader || beat.DialogueText == null)
                    {
                        _hasDialogueOnBeat = false;
                        _beatStartsFreshBox = false;
                        _beatRequiresClickAtEnd = !beat.IsStandaloneSpeakerHeader && CurrentStage.BeatWaitForClick;
                        _currentBeatLoggedToHistory = false;
                        if (string.IsNullOrEmpty(CurrentStage.DialogueText))
                        {
                            FullBoxDialogueText = string.Empty;
                            VisibleDialogueCharCount = 0;
                        }

                        if (TransitionRemainingSeconds > 0.0 || _stagePauseRemaining > 0.0)
                        {
                            return;
                        }

                        if (_beatRequiresClickAtEnd)
                        {
                            WaitingForBeatClick = true;
                            return;
                        }

                        pc++;
                        continue;
                    }

                    // Dialogue beat
                    _hasDialogueOnBeat = true;
                    _beatStartsFreshBox = beat.StartsFreshBox;
                    _beatRequiresClickAtEnd = true;
                    _currentBeatLoggedToHistory = false;
                    _preservedSpeakerNameBeforeTransition = CurrentStage.ActiveSpeakerDisplayName;

                    string inheritedText = CurrentStage.DialogueText;
                    _baseDialoguePrefix = (_beatStartsFreshBox || string.IsNullOrEmpty(inheritedText) || string.IsNullOrEmpty(dialogueBeforeBeat))
                        ? string.Empty
                        : inheritedText;
                    _baseDialogueVisibleCharCount = MuteRichText.CountVisibleCharacters(_baseDialoguePrefix, includeNewlines: false);

                    PrepareNormalizedSegments(beat.DialogueSegments, _baseDialoguePrefix);
                    _completedSegmentsText.Clear();
                    _completedSegmentsVisibleCharCount = 0;
                    _segIndex = 0;
                    _currentSegmentTextAppended = false;
                    _charProgressInSeg = 0.0;

                    var fullBoxSb = new StringBuilder(_baseDialoguePrefix.Length + 64);
                    fullBoxSb.Append(_baseDialoguePrefix);
                    for (int s = 0; s < _segments.Count; s++)
                        fullBoxSb.Append(_segments[s].NormalizedText);
                    FullBoxDialogueText = fullBoxSb.ToString();

                    if (TransitionRemainingSeconds > 0.0 || _stagePauseRemaining > 0.0)
                    {
                        CurrentStage.DialogueText = _beatStartsFreshBox ? string.Empty : _baseDialoguePrefix;
                        VisibleDialogueCharCount = _beatStartsFreshBox ? 0 : _baseDialogueVisibleCharCount;
                        return;
                    }

                    BeginSegmentOrFinishBeat();
                    return;
                }

                default:
                    pc++;
                    continue;
            }
        }

        if (safety >= MaxStepSafetyLimit)
        {
            HaltedByLoopLimit = true;
        }

        ResetBeatRuntimeTimers();
        PreviousStage = null;
        IsFinished = true;
    }

    private void OnStageIntroPhaseAdvanced()
    {
        if (TransitionRemainingSeconds > 0.0 || _stagePauseRemaining > 0.0)
            return;

        if (!_hasDialogueOnBeat)
        {
            if (_beatRequiresClickAtEnd)
            {
                WaitingForBeatClick = true;
            }
            else
            {
                EnterOpSequence(_pc + 1);
            }
            return;
        }

        CurrentStage.ActiveSpeakerDisplayName = _preservedSpeakerNameBeforeTransition;
        BeginSegmentOrFinishBeat();
    }

    private void AdvanceAfterSegmentPostDelay()
    {
        if (_segIndex < _segments.Count)
        {
            var seg = _segments[_segIndex];
            if (seg.WaitForClickAfter && _segIndex + 1 < _segments.Count)
            {
                WaitingForInlineStopClick = true;
                SyncDisplayedDialogue(currentSegPartialCount: 0);
                return;
            }
            _segIndex++;
            _currentSegmentTextAppended = false;
        }

        BeginSegmentOrFinishBeat();
    }

    private void BeginSegmentOrFinishBeat()
    {
        while (_segIndex < _segments.Count)
        {
            var seg = _segments[_segIndex];
            _charProgressInSeg = 0.0;

            if (seg.VisibleCharCount == 0)
            {
                if (!_currentSegmentTextAppended && seg.NormalizedText.Length > 0)
                {
                    _completedSegmentsText.Append(seg.NormalizedText);
                    _currentSegmentTextAppended = true;
                }

                if (seg.PauseAfterSeconds > 0.0)
                {
                    IsTypewriting = false;
                    _inlinePauseRemaining = seg.PauseAfterSeconds;
                    SyncDisplayedDialogue(currentSegPartialCount: 0);
                    return;
                }

                if (seg.WaitForClickAfter && _segIndex + 1 < _segments.Count)
                {
                    IsTypewriting = false;
                    WaitingForInlineStopClick = true;
                    SyncDisplayedDialogue(currentSegPartialCount: 0);
                    return;
                }

                _segIndex++;
                _currentSegmentTextAppended = false;
                continue;
            }

            _currentSegmentTextAppended = false;
            IsTypewriting = true;
            SyncDisplayedDialogue(currentSegPartialCount: 0);
            return;
        }

        IsTypewriting = false;
        WaitingForInlineStopClick = false;
        WaitingForBeatClick = true;
        SyncDisplayedDialogue(currentSegPartialCount: 0);
        LogCurrentBeatToHistoryIfComplete();
    }

    private void CompleteEntireCurrentBeatImmediately()
    {
        TransitionRemainingSeconds = 0.0;
        ActiveTransitionKind = null;
        PreviousStage = null;
        _stagePauseRemaining = 0.0;
        _inlinePauseRemaining = 0.0;
        IsTypewriting = false;
        WaitingForInlineStopClick = false;

        if (_hasDialogueOnBeat)
        {
            CurrentStage.ActiveSpeakerDisplayName = _preservedSpeakerNameBeforeTransition;
            while (_segIndex < _segments.Count)
            {
                if (!_currentSegmentTextAppended)
                {
                    _completedSegmentsText.Append(_segments[_segIndex].NormalizedText);
                    _completedSegmentsVisibleCharCount += _segments[_segIndex].VisibleCharCount;
                }
                _currentSegmentTextAppended = false;
                _segIndex++;
            }
            _charProgressInSeg = 0.0;
            SyncDisplayedDialogue(currentSegPartialCount: 0);
            WaitingForBeatClick = true;
            LogCurrentBeatToHistoryIfComplete();
        }
        else if (_beatRequiresClickAtEnd)
        {
            WaitingForBeatClick = true;
        }
    }

    private void LogCurrentBeatToHistoryIfComplete()
    {
        if (_currentBeatLoggedToHistory || !_hasDialogueOnBeat)
            return;

        _currentBeatLoggedToHistory = true;
        string rich = string.IsNullOrEmpty(FullBoxDialogueText) ? CurrentStage.DialogueText : FullBoxDialogueText;
        string plain = MuteRichText.StripRichTextTags(rich);
        if (string.IsNullOrWhiteSpace(plain))
            return;

        string? speaker = string.IsNullOrWhiteSpace(CurrentStage.ActiveSpeakerDisplayName)
            ? null
            : CurrentStage.ActiveSpeakerDisplayName;

        // If this beat appended onto the previous same-box dialogue entry, update that entry in-place
        if (!_beatStartsFreshBox &&
            !string.IsNullOrEmpty(_baseDialoguePrefix) &&
            _history.Count > 0 &&
            _history[^1].Kind == MuteHistoryEntryKind.Dialogue &&
            string.Equals(_history[^1].SpeakerDisplayName, speaker, StringComparison.Ordinal))
        {
            _history[^1] = new MuteHistoryEntry(
                MuteHistoryEntryKind.Dialogue,
                speaker,
                rich,
                plain,
                CurrentLine);
            return;
        }

        _history.Add(new MuteHistoryEntry(
            MuteHistoryEntryKind.Dialogue,
            speaker,
            rich,
            plain,
            CurrentLine));
    }

    private void SyncDisplayedDialogue(int? currentSegPartialCount = null)
    {
        int partialCount = currentSegPartialCount ??
                           ((IsTypewriting && _segIndex < _segments.Count)
                               ? Math.Clamp((int)Math.Floor(_charProgressInSeg), 0, _segments[_segIndex].VisibleCharCount)
                               : 0);

        if (_baseDialoguePrefix.Length == 0 && _completedSegmentsText.Length == 0 && partialCount == 0)
        {
            CurrentStage.DialogueText = string.Empty;
            VisibleDialogueCharCount = 0;
            return;
        }

        var sb = new StringBuilder(_baseDialoguePrefix.Length + _completedSegmentsText.Length + partialCount + 8);
        sb.Append(_baseDialoguePrefix);
        sb.Append(_completedSegmentsText);

        int partialNonNewlineCount = 0;
        if (partialCount > 0 && _segIndex < _segments.Count)
        {
            string sliced = MuteRichText.SliceRichTextByVisibleChars(_segments[_segIndex].NormalizedText, partialCount);
            sb.Append(sliced);
            partialNonNewlineCount = MuteRichText.CountVisibleCharacters(sliced, includeNewlines: false);
        }

        CurrentStage.DialogueText = sb.ToString();
        VisibleDialogueCharCount = _baseDialogueVisibleCharCount +
                                   MuteRichText.CountVisibleCharacters(_completedSegmentsText.ToString(), includeNewlines: false) +
                                   partialNonNewlineCount;
    }

    private void PrepareNormalizedSegments(List<MuteDialogueSegment> rawSegments, string basePrefix)
    {
        _segments.Clear();
        char lastChar = basePrefix.Length > 0 ? basePrefix[^1] : '\0';
        bool hasPrior = basePrefix.Length > 0;

        for (int i = 0; i < rawSegments.Count; i++)
        {
            var raw = rawSegments[i];
            string text = _script != null
                ? MuteStoryEvaluator.InterpolateStageText(_script, CurrentStage, raw.Text)
                : (raw.Text ?? string.Empty);

            if (i == 0 && hasPrior && text.Length > 0 && lastChar != ' ' && lastChar != '\n' && text[0] != ' ')
            {
                text = " " + text;
            }
            else if (hasPrior && lastChar == ' ' && text.StartsWith(' '))
            {
                text = text[1..];
            }

            if (text.Length > 0)
            {
                lastChar = text[^1];
                hasPrior = true;
            }

            _segments.Add(new PreparedDialogueSegment(
                NormalizedText: text,
                VisibleCharCount: MuteRichText.CountVisibleCharacters(text, includeNewlines: true),
                PauseAfterSeconds: Math.Max(0, raw.PauseAfterMs) / 1000.0,
                WaitForClickAfter: raw.WaitForClickAfter));
        }
    }

    private void ResetBeatRuntimeTimers()
    {
        IsTypewriting = false;
        WaitingForInlineStopClick = false;
        WaitingForBeatClick = false;
        WaitingForTextInput = false;
        PendingInputVariable = null;
        PendingInputPlaceholder = string.Empty;
        WaitingForChoiceInput = false;
        PendingChoiceVariable = null;
        _activeChoices.Clear();
        TransitionDurationSeconds = 0.0;
        TransitionRemainingSeconds = 0.0;
        ActiveTransitionKind = null;
        _stagePauseRemaining = 0.0;
        _inlinePauseRemaining = 0.0;
    }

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
}
