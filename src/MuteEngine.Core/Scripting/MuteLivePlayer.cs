using System.Collections.ObjectModel;
using System.Text;
using MuteEngine.Core.Persistence;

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
    public const int DefaultMaxRollbackDepth = 128;
    public const double DefaultAutoReadDelaySeconds = 1.5;

    private MuteParsedScript? _script;
    private MuteParsedScript? _initialScript;
    private MuteProjectScriptIndex? _scriptIndex;
    private string? _initialEntryStoryline;

    private readonly List<PreparedDialogueSegment> _segments = new();
    private readonly List<MuteLiveChoiceOption> _activeChoices = new();
    private readonly List<MuteHistoryEntry> _history = new();
    private readonly List<MuteDecisionEntry> _decisionJournal = new();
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
    private double _autoReadElapsed;
    private bool _hasDialogueOnBeat;
    private bool _beatRequiresClickAtEnd;
    private bool _beatStartsFreshBox;
    private string? _pendingSfx;

    // Rollback ring buffer & Slice 2 tracking state
    private readonly MuteRollbackBuffer _rollbackBuffer = new(DefaultMaxRollbackDepth);
    private int _activeDecisionJournalCount;
    private MuteHistoryEntry? _pendingPromptHistoryEntry;
    private int _currentStorylinePlayableBeatCount;
    private string _currentStorylineStructureHash = string.Empty;
    private bool _currentBeatWasPreviouslySeen;
    private bool _autoReadEnabled;
    private double _autoReadDelaySeconds = DefaultAutoReadDelaySeconds;
    private MutePersistentStore? _persistentStore;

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
    public string CurrentScriptRelativePath => ResolveScriptRelativePath(_script);
    public MuteParsedScript? ActiveScript => _script;

    public int CurrentBeatIndex { get; private set; } = -1;
    public int CurrentLine { get; private set; }
    public string CurrentStorylineName { get; private set; } = string.Empty;
    public int CurrentBeatOrdinalInStoryline { get; private set; } = -1;

    /// <summary>
    /// Maximum number of backward rollback steps retained in the bounded ring buffer (default 128, clamped &gt;= 1).
    /// </summary>
    public int MaxRollbackDepth
    {
        get => _rollbackBuffer.MaxDepth;
        set => _rollbackBuffer.Resize(value);
    }

    public bool CanRollback => IsActive && _rollbackBuffer.CanRollback;

    public bool CanRollForward => IsActive && _rollbackBuffer.CanRollForward;

    public int RollbackHistoryCount => _rollbackBuffer.Count;

    /// <summary>
    /// Ordered decision journal of player choices and text-input submissions along the active playthrough branch.
    /// </summary>
    public IReadOnlyList<MuteDecisionEntry> DecisionJournal =>
        _activeDecisionJournalCount <= 0
            ? Array.Empty<MuteDecisionEntry>()
            : _decisionJournal.GetRange(0, Math.Min(_activeDecisionJournalCount, _decisionJournal.Count));

    public bool AutoReadEnabled
    {
        get => _autoReadEnabled;
        set
        {
            _autoReadEnabled = value;
            if (!value)
                _autoReadElapsed = 0.0;
        }
    }

    public double AutoReadDelaySeconds
    {
        get => _autoReadDelaySeconds;
        set => _autoReadDelaySeconds = double.IsFinite(value)
            ? Math.Clamp(value, 0.0, 300.0)
            : DefaultAutoReadDelaySeconds;
    }

    public MutePersistentStore? PersistentStore
    {
        get => _persistentStore;
        set
        {
            _persistentStore = value;
            if (_persistentStore != null && IsActive && !IsFinished && CurrentBeatOrdinalInStoryline >= 0)
            {
                string rel = CurrentScriptRelativePath;
                _currentBeatWasPreviouslySeen = !_persistentStore.MarkBeatSeen(rel, CurrentStorylineName, CurrentBeatOrdinalInStoryline);
            }
        }
    }

    public bool SkipUnseenText { get; set; }

    public bool CanSkipCurrentBeat =>
        _persistentStore == null || SkipUnseenText || _currentBeatWasPreviouslySeen;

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

    public bool WaitingForCredits { get; private set; }
    public string? PendingCreditsKey { get; private set; }

    public bool IsWaitingForInteractivePrompt => WaitingForTextInput || WaitingForChoiceInput || WaitingForCredits;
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
        WaitingForCredits = false;
        PendingCreditsKey = null;
        _activeChoices.Clear();
        _history.Clear();
        _decisionJournal.Clear();
        _activeDecisionJournalCount = 0;
        _pendingPromptHistoryEntry = null;
        ClearRollbackRing();
        CurrentStorylineName = string.Empty;
        CurrentBeatOrdinalInStoryline = -1;
        _currentStorylinePlayableBeatCount = 0;
        _currentStorylineStructureHash = string.Empty;
        _currentBeatWasPreviouslySeen = false;
        _autoReadElapsed = 0.0;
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
        _autoReadElapsed = 0.0;
        _history.Clear();
        _decisionJournal.Clear();
        _activeDecisionJournalCount = 0;
        _pendingPromptHistoryEntry = null;
        ClearRollbackRing();
        CurrentStorylineName = string.Empty;
        CurrentBeatOrdinalInStoryline = -1;
        _currentStorylinePlayableBeatCount = 0;
        _currentStorylineStructureHash = string.Empty;
        _currentBeatWasPreviouslySeen = false;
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

        _autoReadElapsed = 0.0;
        TruncateRollForwardBranch();

        string targetVar = PendingInputVariable;
        int inputLine = CurrentLine;
        string decisionStoryline = CurrentStorylineName;
        WaitingForTextInput = false;
        PendingInputVariable = null;
        PendingInputPlaceholder = string.Empty;

        MuteStoryEvaluator.ApplySubmittedInput(_script, targetVar, submittedText, CurrentStage);
        string resolvedVal = CurrentStage.Variables.TryGetValue(targetVar, out var v) ? v.ToDisplayString() : (submittedText ?? string.Empty);
        var histEntry = new MuteHistoryEntry(
            MuteHistoryEntryKind.TextInput,
            targetVar,
            resolvedVal,
            MuteRichText.StripRichTextTags(resolvedVal),
            inputLine);
        _history.Add(histEntry);
        _pendingPromptHistoryEntry = histEntry;

        _decisionJournal.Add(new MuteDecisionEntry(
            decisionStoryline,
            MuteDecisionPromptKind.TextInput,
            targetVar,
            resolvedVal));
        _activeDecisionJournalCount = _decisionJournal.Count;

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

        _autoReadElapsed = 0.0;
        TruncateRollForwardBranch();

        string targetVar = PendingChoiceVariable;
        int choiceLine = CurrentLine;
        string decisionStoryline = CurrentStorylineName;
        WaitingForChoiceInput = false;
        PendingChoiceVariable = null;
        WaitingForCredits = false;
        PendingCreditsKey = null;
        _activeChoices.Clear();

        var histEntry = new MuteHistoryEntry(
            MuteHistoryEntryKind.Choice,
            targetVar,
            chosenLabel,
            MuteRichText.StripRichTextTags(chosenLabel),
            choiceLine);
        _history.Add(histEntry);
        _pendingPromptHistoryEntry = histEntry;

        _decisionJournal.Add(new MuteDecisionEntry(
            decisionStoryline,
            MuteDecisionPromptKind.Choice,
            targetVar,
            chosenKey));
        _activeDecisionJournalCount = _decisionJournal.Count;

        MuteStoryEvaluator.ApplySubmittedChoice(_script, targetVar, chosenKey, CurrentStage);
        EnterOpSequence(_pc + 1);
        return true;
    }

    /// <summary>
    /// Completes an active <c>credits "..."</c> handoff and advances execution to the next runtime op
    /// (either resuming post-credits beats or cleanly finishing the storyline/script).
    /// </summary>
    public bool CompleteCredits()
    {
        if (!IsActive || _script == null || !WaitingForCredits)
            return false;

        _autoReadElapsed = 0.0;
        TruncateRollForwardBranch();
        WaitingForCredits = false;
        PendingCreditsKey = null;
        EnterOpSequence(_pc + 1);
        return true;
    }

    public void Update(double deltaTimeSeconds, bool isSkipping = false)
    {
        if (!IsActive || _script == null || IsFinished || IsWaitingForInteractivePrompt)
            return;

        double dt = double.IsFinite(deltaTimeSeconds) ? Math.Max(0.0, deltaTimeSeconds) : 0.0;

        if (isSkipping && CanSkipCurrentBeat)
        {
            _autoReadElapsed = 0.0;
            if (IsAnimating || WaitingForInlineStopClick)
            {
                CompleteEntireCurrentBeatAndSyncRollback();
            }

            double interval = double.IsFinite(SkipBeatIntervalSeconds)
                ? Math.Max(0.005, SkipBeatIntervalSeconds)
                : 0.075;

            _skipAccumulator += dt;
            int skipSafety = 0;
            while (_skipAccumulator >= interval && !IsFinished && !IsWaitingForInteractivePrompt && skipSafety++ < 64)
            {
                if (!CanSkipCurrentBeat)
                {
                    _skipAccumulator = 0.0;
                    break;
                }

                _skipAccumulator -= interval;
                if (WaitingForBeatClick || WaitingForInlineStopClick || IsAnimating)
                {
                    TruncateRollForwardBranch();
                    CompleteEntireCurrentBeatAndSyncRollback();
                    EnterOpSequence(_pc + 1);
                    if (!IsFinished && !IsWaitingForInteractivePrompt && CanSkipCurrentBeat)
                    {
                        CompleteEntireCurrentBeatAndSyncRollback();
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
                _autoReadElapsed = 0.0;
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
                _autoReadElapsed = 0.0;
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

            // 3. If waiting for click (/s or end of beat): tick Auto-Read if enabled (and not halted from skip)
            if (WaitingForInlineStopClick || WaitingForBeatClick)
            {
                if (!_autoReadEnabled || isSkipping)
                    break;

                double autoDelay = double.IsFinite(_autoReadDelaySeconds)
                    ? Math.Max(0.0, _autoReadDelaySeconds)
                    : DefaultAutoReadDelaySeconds;
                double remainingAuto = Math.Max(0.0, autoDelay - _autoReadElapsed);
                if (dt < remainingAuto)
                {
                    _autoReadElapsed += dt;
                    dt = 0.0;
                    break;
                }

                dt -= remainingAuto;
                _autoReadElapsed = 0.0;
                AdvancePastWaitingClick();
                continue;
            }

            // 4. Tick inline pause (/p or /p=<ms>)
            if (_inlinePauseRemaining > 0.0)
            {
                _autoReadElapsed = 0.0;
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
                _autoReadElapsed = 0.0;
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

        _autoReadElapsed = 0.0;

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
                    TruncateRollForwardBranch();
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

        // 2 & 3. Resume after inline /s stop or advance to next op
        if (WaitingForInlineStopClick || WaitingForBeatClick)
        {
            AdvancePastWaitingClick();
        }
    }

    private void AdvancePastWaitingClick()
    {
        TruncateRollForwardBranch();

        if (WaitingForInlineStopClick)
        {
            WaitingForInlineStopClick = false;
            _segIndex++;
            _currentSegmentTextAppended = false;
            BeginSegmentOrFinishBeat();
            RecordCurrentPlayableBeatSnapshot();
            return;
        }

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
                    SyncStorylineLocationAndSeenState(pc);
                    WaitingForTextInput = true;
                    PendingInputVariable = inputOp.Statement.TargetVariable;
                    PendingInputPlaceholder = CurrentStage.Variables.TryGetValue(inputOp.Statement.TargetVariable, out var existingVal) &&
                                              existingVal.Kind == MuteValueKind.String
                        ? existingVal.StringValue
                        : string.Empty;
                    RecordCurrentPlayableBeatSnapshot();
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

                    SyncStorylineLocationAndSeenState(pc);
                    WaitingForChoiceInput = true;
                    PendingChoiceVariable = choiceOp.Statement.TargetVariable;
                    RecordCurrentPlayableBeatSnapshot();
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
                    MarkFinishedFromRollbackTail();
                    return;
                }

                case MuteCreditsRuntimeOp creditsOp:
                    CurrentLine = creditsOp.Line;
                    ResetBeatRuntimeTimers();
                    PreviousStage = null;
                    SyncStorylineLocationAndSeenState(pc);
                    WaitingForCredits = true;
                    PendingCreditsKey = creditsOp.TargetCredits;
                    MarkFinishedFromRollbackTail();
                    return;

                case MuteHaltRuntimeOp haltOp:
                    CurrentLine = haltOp.Line;
                    ResetBeatRuntimeTimers();
                    PreviousStage = null;
                    IsFinished = true;
                    MarkFinishedFromRollbackTail();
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
                            SyncStorylineLocationAndSeenState(pc);
                            RecordCurrentPlayableBeatSnapshot();
                            return;
                        }

                        if (_beatRequiresClickAtEnd)
                        {
                            SyncStorylineLocationAndSeenState(pc);
                            WaitingForBeatClick = true;
                            RecordCurrentPlayableBeatSnapshot();
                            return;
                        }

                        pc++;
                        continue;
                    }

                    // Dialogue beat
                    SyncStorylineLocationAndSeenState(pc);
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
                        RecordCurrentPlayableBeatSnapshot();
                        return;
                    }

                    BeginSegmentOrFinishBeat();
                    RecordCurrentPlayableBeatSnapshot();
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
        MarkFinishedFromRollbackTail();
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
                TruncateRollForwardBranch();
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
        else if (!IsFinished && !IsWaitingForInteractivePrompt)
        {
            WaitingForBeatClick = true;
        }
    }

    private void CompleteEntireCurrentBeatAndSyncRollback()
    {
        bool wasAtInlineStopInRollback = _rollbackBuffer.Current?.Snapshot.WaitingForInlineStopClick == true;
        CompleteEntireCurrentBeatImmediately();
        if (wasAtInlineStopInRollback && !WaitingForInlineStopClick && WaitingForBeatClick)
        {
            RecordCurrentPlayableBeatSnapshot();
        }
    }

    private void LogCurrentBeatToHistoryIfComplete()
    {
        if (_currentBeatLoggedToHistory || !_hasDialogueOnBeat)
            return;

        _currentBeatLoggedToHistory = true;
        string rich = string.IsNullOrEmpty(FullBoxDialogueText) ? CurrentStage.DialogueText : FullBoxDialogueText;
        if (!TryBuildDialogueHistoryEntry(rich, CurrentStage.ActiveSpeakerDisplayName, out var entry, out bool replacesTail))
            return;

        if (replacesTail)
        {
            _history[^1] = entry;
            return;
        }

        _history.Add(entry);
    }

    private bool TryBuildDialogueHistoryEntry(
        string richText,
        string? speakerDisplayName,
        out MuteHistoryEntry entry,
        out bool replacesTail)
    {
        string plain = MuteRichText.StripRichTextTags(richText);
        if (string.IsNullOrWhiteSpace(plain))
        {
            entry = default;
            replacesTail = false;
            return false;
        }

        string? speaker = string.IsNullOrWhiteSpace(speakerDisplayName)
            ? null
            : speakerDisplayName;

        entry = new MuteHistoryEntry(
            MuteHistoryEntryKind.Dialogue,
            speaker,
            richText,
            plain,
            CurrentLine);

        replacesTail = !_beatStartsFreshBox &&
                       !string.IsNullOrEmpty(_baseDialoguePrefix) &&
                       _history.Count > 0 &&
                       _history[^1].Kind == MuteHistoryEntryKind.Dialogue &&
                       string.Equals(_history[^1].SpeakerDisplayName, speaker, StringComparison.Ordinal);
        return true;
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
        WaitingForCredits = false;
        PendingCreditsKey = null;
        _activeChoices.Clear();
        TransitionDurationSeconds = 0.0;
        TransitionRemainingSeconds = 0.0;
        ActiveTransitionKind = null;
        _stagePauseRemaining = 0.0;
        _inlinePauseRemaining = 0.0;
    }

    public static double GetTransitionDurationSeconds(string? transitionKind) =>
        MuteStoryEvaluator.GetTransitionDurationSeconds(transitionKind);

    /// <summary>
    /// Steps backward one playable beat boundary in the Rollback ring buffer, restoring exact stage,
    /// sprites, background, BGM, dialogue box, variables, interactive prompts, and Backlog history
    /// without firing stale SFX or mutating stored snapshots.
    /// </summary>
    public bool TryRollback()
    {
        if (!IsActive || !_rollbackBuffer.TryStepBack(out var target) || target == null)
            return false;

        RestoreHistoryForRollback(target);
        RestoreFromSnapshot(target.Script, target.Snapshot, target.BeatWasPreviouslySeen);
        return true;
    }

    /// <summary>
    /// Steps forward one previously rolled-back beat boundary without losing future branch state.
    /// </summary>
    public bool TryRollForward()
    {
        if (!IsActive || !_rollbackBuffer.TryStepForward(out var target) || target == null)
            return false;

        RestoreHistoryForRollForward(target);
        RestoreFromSnapshot(target.Script, target.Snapshot, target.BeatWasPreviouslySeen);
        return true;
    }

    /// <summary>
    /// Captures an immutable Beat Snapshot of the current playback boundary without mutating live player state.
    /// </summary>
    public MutePlayerSnapshot CaptureSnapshot()
    {
        BuildCurrentSettledSnapshot(out var snapshot, out _, out _);
        return snapshot;
    }

    /// <summary>
    /// Captures a complete serializable save slot payload (Beat Snapshot, Backlog History, and Decision Journal).
    /// </summary>
    public MuteSaveSlotData CaptureSaveData(string slotId = "", DateTime? savedAtUtc = null)
    {
        BuildCurrentSettledSnapshot(out var snapshot, out var settledBeatEntry, out bool replacesTail);
        var historyCopy = BuildSettledHistoryCopy(snapshot, settledBeatEntry, replacesTail);

        int journalCount = Math.Clamp(_activeDecisionJournalCount, 0, _decisionJournal.Count);
        var journalCopy = new List<MuteDecisionEntry>(journalCount);
        for (int i = 0; i < journalCount; i++)
            journalCopy.Add(_decisionJournal[i]);

        string? speaker = string.IsNullOrWhiteSpace(snapshot.Stage.ActiveSpeakerDisplayName)
            ? null
            : snapshot.Stage.ActiveSpeakerDisplayName;

        string caption = MuteRichText.StripRichTextTags(snapshot.Stage.DialogueText).Trim();
        if (string.IsNullOrEmpty(caption))
        {
            caption = snapshot.PromptKind switch
            {
                MuteSnapshotPromptKind.Choice => $"Choice: {snapshot.PendingPromptVariable}",
                MuteSnapshotPromptKind.TextInput => $"Input: {snapshot.PendingPromptVariable}",
                _ => string.IsNullOrEmpty(snapshot.StorylineName)
                    ? $"Line {snapshot.Line + 1}"
                    : snapshot.StorylineName
            };
        }

        return new MuteSaveSlotData
        {
            SchemaVersion = MuteSaveSlotData.CurrentSchemaVersion,
            SlotId = slotId ?? string.Empty,
            SavedAtUtc = savedAtUtc ?? DateTime.UtcNow,
            SpeakerName = speaker,
            Caption = caption,
            EntryScriptRelativePath = ResolveScriptRelativePath(_initialScript ?? _script),
            EntryStoryline = _initialEntryStoryline,
            Snapshot = snapshot,
            History = historyCopy,
            DecisionJournal = journalCopy
        };
    }

    /// <summary>
    /// Restores playback state from a saved <see cref="MuteSaveSlotData"/>.
    /// Uses the zero-replay Snapshot Fast Path when script hash or storyline structure/beat ordinal matches,
    /// and automatically falls back to deterministic Decision-Journal Replay (with graceful degradation if
    /// patched scripts removed choices or storylines) when post-release edits shifted beats.
    /// </summary>
    public bool TryLoadSaveData(
        MuteSaveSlotData? saveData,
        MuteParsedScript? entryScript,
        MuteProjectScriptIndex? scriptIndex,
        out MuteSaveLoadResult result)
    {
        if (saveData == null || saveData.Snapshot == null || saveData.Snapshot.Stage == null)
        {
            result = new MuteSaveLoadResult(false, MuteSaveLoadMode.Failed, Error: "Save data is missing a valid Beat Snapshot.");
            return false;
        }

        if (saveData.SchemaVersion <= 0 || saveData.SchemaVersion > MuteSaveSlotData.CurrentSchemaVersion)
        {
            result = new MuteSaveLoadResult(false, MuteSaveLoadMode.Failed, Error: $"Unsupported save schema version '{saveData.SchemaVersion}'.");
            return false;
        }

        if (entryScript == null)
        {
            result = new MuteSaveLoadResult(false, MuteSaveLoadMode.Failed, Error: "Entry script is required to load save data.");
            return false;
        }

        var snapshot = saveData.Snapshot;
        MuteParsedScript? targetScript = ResolveTargetScriptForSnapshot(snapshot, entryScript, scriptIndex);

        if (targetScript != null &&
            TryResolveFastPathPc(
                targetScript,
                snapshot,
                out int fastPc,
                out int fastBeatIdx,
                out int fastLine,
                out int playableCount,
                out string currentStructureHash,
                out bool exactHashMatch))
        {
            _initialScript = entryScript;
            _scriptIndex = scriptIndex;
            _initialEntryStoryline = saveData.EntryStoryline;

            ClearRollbackRing();
            _pendingPromptHistoryEntry = null;
            _history.Clear();
            if (saveData.History != null)
                _history.AddRange(saveData.History);

            _decisionJournal.Clear();
            if (saveData.DecisionJournal != null)
                _decisionJournal.AddRange(saveData.DecisionJournal);
            _activeDecisionJournalCount = _decisionJournal.Count;

            var adjustedSnapshot = snapshot with
            {
                ProgramCounter = fastPc,
                BeatIndex = fastBeatIdx,
                Line = fastLine,
                StorylinePlayableBeatCount = playableCount,
                StorylineStructureHash = currentStructureHash,
                HistoryCount = _history.Count,
                DecisionJournalCount = _activeDecisionJournalCount
            };

            string rel = ResolveScriptRelativePath(targetScript);
            bool previouslySeen = _persistentStore != null &&
                                  adjustedSnapshot.BeatOrdinalInStoryline >= 0 &&
                                  !_persistentStore.MarkBeatSeen(rel, adjustedSnapshot.StorylineName, adjustedSnapshot.BeatOrdinalInStoryline);

            RestoreFromSnapshot(targetScript, adjustedSnapshot, previouslySeen);

            // On non-exact Fast Path (e.g., typo fix preserving storyline structure), keep the initial
            // rollback snapshot synchronized with the live script's refreshed dialogue text and content hash.
            var storedSnapshot = exactHashMatch
                ? adjustedSnapshot
                : adjustedSnapshot with
                {
                    ScriptContentHash = MuteStoryEvaluator.ComputeScriptContentHash(targetScript),
                    Stage = MuteStageSnapshot.FromStageState(
                        CurrentStage,
                        FullBoxDialogueText,
                        VisibleDialogueCharCount,
                        dialogueTextOverride: CurrentStage.DialogueText,
                        speakerDisplayNameOverride: CurrentStage.ActiveSpeakerDisplayName)
                };

            PushRollbackEntry(new MuteRollbackEntry
            {
                Script = targetScript,
                Snapshot = storedSnapshot,
                AddedHistoryEntries = Array.Empty<MuteHistoryEntry>(),
                HistoryTailEntry = _history.Count > 0 ? _history[^1] : null,
                BeatWasPreviouslySeen = previouslySeen
            });

            result = new MuteSaveLoadResult(true, MuteSaveLoadMode.SnapshotFastPath);
            return true;
        }

        return ReplayFromDecisionJournal(saveData, entryScript, scriptIndex, out result);
    }

    private bool ReplayFromDecisionJournal(
        MuteSaveSlotData saveData,
        MuteParsedScript entryScript,
        MuteProjectScriptIndex? scriptIndex,
        out MuteSaveLoadResult result)
    {
        var snapshot = saveData.Snapshot!;
        string targetStoryline = snapshot.StorylineName ?? string.Empty;
        int targetOrdinal = snapshot.BeatOrdinalInStoryline;
        string targetAnchorPlain = MuteRichText.StripRichTextTags(snapshot.Stage.FullBoxDialogueText);
        string targetDialoguePlain = MuteRichText.StripRichTextTags(snapshot.Stage.DialogueText);
        var journal = saveData.DecisionJournal ?? [];

        // Run deterministic replay on an isolated player (PersistentStore = null) so replay never
        // mutates seen-beat tracking or leaks intermediate SFX onto the live player.
        var replay = new MuteLivePlayer
        {
            MaxRollbackDepth = MaxRollbackDepth,
            CharsPerSecond = CharsPerSecond,
            SkipBeatIntervalSeconds = SkipBeatIntervalSeconds,
            AutoReadEnabled = false,
            PersistentStore = null
        };

        // If the saved storyline no longer exists anywhere in the patched script/project, degrade safely to entry!
        if (!string.IsNullOrEmpty(targetStoryline) &&
            !StorylineExistsInProject(targetStoryline, entryScript, scriptIndex))
        {
            string? fallbackEntry = !string.IsNullOrEmpty(saveData.EntryStoryline) &&
                                    StorylineExistsInProject(saveData.EntryStoryline, entryScript, scriptIndex)
                ? saveData.EntryStoryline
                : null;

            replay.StartFromBeginning(entryScript, scriptIndex, fallbackEntry);
            CopyStateFrom(replay);
            SyncFinalSeenStateAfterLoad();
            result = new MuteSaveLoadResult(
                true,
                MuteSaveLoadMode.GracefulFallback,
                Warning: $"Saved storyline '{targetStoryline}' no longer exists in the patched script; started safely at entry.");
            return true;
        }

        string? effectiveEntryStoryline = saveData.EntryStoryline;
        string? entryWarning = null;
        if (!string.IsNullOrEmpty(effectiveEntryStoryline) &&
            !StorylineExistsInProject(effectiveEntryStoryline, entryScript, scriptIndex))
        {
            entryWarning = $"Saved entry storyline '{effectiveEntryStoryline}' was removed; replaying from script default entry.";
            effectiveEntryStoryline = null;
        }

        replay.StartFromBeginning(entryScript, scriptIndex, effectiveEntryStoryline);

        int journalIdx = 0;
        int replaySteps = 0;
        int maxReplaySteps = MaxStepSafetyLimit * 4;
        bool reachedExactCheckpoint = false;
        string? fallbackWarning = entryWarning;

        MuteParsedScript? lastTargetStorylineScript = null;
        MutePlayerSnapshot? lastTargetStorylineSnapshot = null;
        List<MuteHistoryEntry>? lastTargetStorylineHistory = null;
        List<MuteDecisionEntry>? lastTargetStorylineJournal = null;

        while (!replay.IsFinished && replaySteps++ < maxReplaySteps)
        {
            bool inTargetStoryline = string.Equals(replay.CurrentStorylineName, targetStoryline, StringComparison.Ordinal);

            // Check whether we have replayed all saved decisions and reached the saved checkpoint
            if (journalIdx >= journal.Count && inTargetStoryline)
            {
                if (snapshot.PromptKind == MuteSnapshotPromptKind.Choice &&
                    replay.WaitingForChoiceInput &&
                    string.Equals(replay.PendingChoiceVariable, snapshot.PendingPromptVariable, StringComparison.Ordinal))
                {
                    reachedExactCheckpoint = true;
                    break;
                }

                if (snapshot.PromptKind == MuteSnapshotPromptKind.TextInput &&
                    replay.WaitingForTextInput &&
                    string.Equals(replay.PendingInputVariable, snapshot.PendingPromptVariable, StringComparison.Ordinal))
                {
                    reachedExactCheckpoint = true;
                    break;
                }

                if (snapshot.PromptKind == MuteSnapshotPromptKind.None &&
                    !replay.IsWaitingForInteractivePrompt &&
                    replay._hasDialogueOnBeat == snapshot.HasDialogueOnBeat)
                {
                    bool matched;
                    if (snapshot.HasDialogueOnBeat)
                    {
                        matched = !string.IsNullOrEmpty(targetAnchorPlain)
                            ? string.Equals(MuteRichText.StripRichTextTags(replay.FullBoxDialogueText), targetAnchorPlain, StringComparison.Ordinal)
                            : replay.CurrentBeatOrdinalInStoryline >= targetOrdinal;
                    }
                    else
                    {
                        bool stageAnchorMatch =
                            string.Equals(replay.CurrentStage.ActiveBackground, snapshot.Stage.ActiveBackground, StringComparison.Ordinal) &&
                            string.Equals(replay.CurrentStage.ActiveBgm, snapshot.Stage.ActiveBgm, StringComparison.Ordinal) &&
                            string.Equals(MuteRichText.StripRichTextTags(replay.FullBoxDialogueText), targetAnchorPlain, StringComparison.Ordinal);

                        matched = stageAnchorMatch || replay.CurrentBeatOrdinalInStoryline >= targetOrdinal;
                    }

                    if (matched)
                    {
                        replay.SettleReplayedBeatForSnapshot(snapshot, targetDialoguePlain);
                        reachedExactCheckpoint = true;
                        break;
                    }
                }
            }

            // Track closest fallback inside target storyline in case the saved beat itself was deleted
            if (inTargetStoryline && replay._script != null && !replay.IsWaitingForInteractivePrompt)
            {
                if (lastTargetStorylineSnapshot == null ||
                    (targetOrdinal >= 0 && replay.CurrentBeatOrdinalInStoryline <= targetOrdinal))
                {
                    replay.BuildCurrentSettledSnapshot(out var fallbackSnap, out var fallbackBeatEntry, out bool fallbackReplacesTail);
                    lastTargetStorylineScript = replay._script;
                    lastTargetStorylineSnapshot = fallbackSnap;
                    lastTargetStorylineHistory = replay.BuildSettledHistoryCopy(fallbackSnap, fallbackBeatEntry, fallbackReplacesTail);
                    lastTargetStorylineJournal = new List<MuteDecisionEntry>(replay.DecisionJournal);
                }
            }

            // Step replay forward
            if (replay.WaitingForCredits)
            {
                replay.CompleteCredits();
                continue;
            }

            if (replay.WaitingForChoiceInput)
            {
                int matchedIdx = FindMatchingJournalDecision(
                    journal,
                    journalIdx,
                    replay.CurrentStorylineName,
                    MuteDecisionPromptKind.Choice,
                    replay.PendingChoiceVariable);
                if (matchedIdx < 0)
                {
                    fallbackWarning = $"Patched script introduced or changed choice prompt '{replay.PendingChoiceVariable}'; paused safely at choice prompt.";
                    CopyStateFrom(replay);
                    SyncFinalSeenStateAfterLoad();
                    result = new MuteSaveLoadResult(true, MuteSaveLoadMode.GracefulFallback, Warning: fallbackWarning);
                    return true;
                }

                var entry = journal[matchedIdx];
                if (!replay.SubmitChoiceKey(entry.ValueOrKey))
                {
                    fallbackWarning = $"Saved choice key '{entry.ValueOrKey}' for '{replay.PendingChoiceVariable}' is no longer available in the patched script; paused safely at choice prompt.";
                    CopyStateFrom(replay);
                    SyncFinalSeenStateAfterLoad();
                    result = new MuteSaveLoadResult(true, MuteSaveLoadMode.GracefulFallback, Warning: fallbackWarning);
                    return true;
                }

                journalIdx = matchedIdx + 1;
                continue;
            }

            if (replay.WaitingForTextInput)
            {
                int matchedIdx = FindMatchingJournalDecision(
                    journal,
                    journalIdx,
                    replay.CurrentStorylineName,
                    MuteDecisionPromptKind.TextInput,
                    replay.PendingInputVariable);
                if (matchedIdx < 0)
                {
                    fallbackWarning = $"Patched script introduced or changed text input '{replay.PendingInputVariable}'; paused safely at input prompt.";
                    CopyStateFrom(replay);
                    SyncFinalSeenStateAfterLoad();
                    result = new MuteSaveLoadResult(true, MuteSaveLoadMode.GracefulFallback, Warning: fallbackWarning);
                    return true;
                }

                var entry = journal[matchedIdx];
                replay.SubmitTextInput(entry.ValueOrKey);
                journalIdx = matchedIdx + 1;
                continue;
            }

            replay.CompleteEntireCurrentBeatAndSyncRollback();
            replay.TruncateRollForwardBranch();
            replay.WaitingForBeatClick = false;
            replay.EnterOpSequence(replay._pc + 1);
        }

        if (reachedExactCheckpoint)
        {
            CopyStateFrom(replay);
            SyncFinalSeenStateAfterLoad();
            result = new MuteSaveLoadResult(
                true,
                entryWarning == null ? MuteSaveLoadMode.DecisionJournalReplay : MuteSaveLoadMode.GracefulFallback,
                Warning: entryWarning);
            return true;
        }

        // Replay finished or hit safety limit without matching exact beat -> degrade gracefully!
        if (lastTargetStorylineScript != null && lastTargetStorylineSnapshot != null)
        {
            replay.ClearRollbackRing();
            replay._history.Clear();
            if (lastTargetStorylineHistory != null)
                replay._history.AddRange(lastTargetStorylineHistory);
            replay._decisionJournal.Clear();
            if (lastTargetStorylineJournal != null)
                replay._decisionJournal.AddRange(lastTargetStorylineJournal);
            replay._activeDecisionJournalCount = replay._decisionJournal.Count;

            replay.RestoreFromSnapshot(lastTargetStorylineScript, lastTargetStorylineSnapshot, beatWasPreviouslySeen: false);
            replay.PushRollbackEntry(new MuteRollbackEntry
            {
                Script = lastTargetStorylineScript,
                Snapshot = lastTargetStorylineSnapshot,
                AddedHistoryEntries = Array.Empty<MuteHistoryEntry>(),
                HistoryTailEntry = replay._history.Count > 0 ? replay._history[^1] : null,
                BeatWasPreviouslySeen = false
            });

            CopyStateFrom(replay);
            SyncFinalSeenStateAfterLoad();
            result = new MuteSaveLoadResult(
                true,
                MuteSaveLoadMode.GracefulFallback,
                Warning: fallbackWarning ?? $"Saved beat in storyline '{targetStoryline}' was moved or removed by a script patch; landed at nearest prior beat.");
            return true;
        }

        // Fallback to start of target storyline if it exists, otherwise start of entry script
        string? safeStartStoryline = !string.IsNullOrEmpty(targetStoryline) &&
                                     StorylineExistsInProject(targetStoryline, entryScript, scriptIndex)
            ? targetStoryline
            : null;
        replay.StartFromBeginning(entryScript, scriptIndex, safeStartStoryline);
        CopyStateFrom(replay);
        SyncFinalSeenStateAfterLoad();
        result = new MuteSaveLoadResult(
            true,
            MuteSaveLoadMode.GracefulFallback,
            Warning: fallbackWarning ?? $"Could not replay saved position in '{targetStoryline}'; restarted safely at storyline start.");
        return true;
    }

    private void SettleReplayedBeatForSnapshot(MutePlayerSnapshot savedSnapshot, string targetDialoguePlain)
    {
        if (savedSnapshot.WaitingForInlineStopClick && _hasDialogueOnBeat && _segments.Count > 1)
        {
            TransitionRemainingSeconds = 0.0;
            ActiveTransitionKind = null;
            PreviousStage = null;
            _stagePauseRemaining = 0.0;
            _inlinePauseRemaining = 0.0;
            CurrentStage.ActiveSpeakerDisplayName = _preservedSpeakerNameBeforeTransition;

            int recordedStopSeg = _rollbackBuffer.Current?.Snapshot.WaitingForInlineStopClick == true
                ? _rollbackBuffer.Current.Snapshot.SegmentIndex
                : -1;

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
                    if (_segIndex > recordedStopSeg)
                    {
                        RecordCurrentPlayableBeatSnapshot();
                        recordedStopSeg = _segIndex;
                    }

                    if (string.Equals(MuteRichText.StripRichTextTags(CurrentStage.DialogueText), targetDialoguePlain, StringComparison.Ordinal))
                        return;
                }

                _segIndex++;
                _currentSegmentTextAppended = false;
            }
        }

        CompleteEntireCurrentBeatAndSyncRollback();
    }

    private void CopyStateFrom(MuteLivePlayer source)
    {
        _script = source._script;
        _initialScript = source._initialScript;
        _scriptIndex = source._scriptIndex;
        _initialEntryStoryline = source._initialEntryStoryline;

        IsActive = source.IsActive;
        IsFinished = source.IsFinished;
        HaltedByLoopLimit = source.HaltedByLoopLimit;
        UnresolvedJumpStoryline = source.UnresolvedJumpStoryline;
        CurrentStage = source.CurrentStage;
        PreviousStage = null;

        FullBoxDialogueText = source.FullBoxDialogueText;
        VisibleDialogueCharCount = source.VisibleDialogueCharCount;
        CurrentBeatIndex = source.CurrentBeatIndex;
        CurrentLine = source.CurrentLine;
        CurrentStorylineName = source.CurrentStorylineName;
        CurrentBeatOrdinalInStoryline = source.CurrentBeatOrdinalInStoryline;
        _currentStorylinePlayableBeatCount = source._currentStorylinePlayableBeatCount;
        _currentStorylineStructureHash = source._currentStorylineStructureHash;

        _pc = source._pc;
        _segIndex = source._segIndex;
        _currentSegmentTextAppended = source._currentSegmentTextAppended;
        _charProgressInSeg = source._charProgressInSeg;
        _stagePauseRemaining = source._stagePauseRemaining;
        _inlinePauseRemaining = source._inlinePauseRemaining;
        _skipAccumulator = 0.0;
        _autoReadElapsed = 0.0;
        _hasDialogueOnBeat = source._hasDialogueOnBeat;
        _beatRequiresClickAtEnd = source._beatRequiresClickAtEnd;
        _beatStartsFreshBox = source._beatStartsFreshBox;
        _baseDialoguePrefix = source._baseDialoguePrefix;
        _baseDialogueVisibleCharCount = source._baseDialogueVisibleCharCount;
        _completedSegmentsVisibleCharCount = source._completedSegmentsVisibleCharCount;
        _preservedSpeakerNameBeforeTransition = source._preservedSpeakerNameBeforeTransition;
        _currentBeatLoggedToHistory = source._currentBeatLoggedToHistory;
        _pendingSfx = null;
        _pendingPromptHistoryEntry = null;

        ActiveTransitionKind = source.ActiveTransitionKind;
        TransitionDurationSeconds = source.TransitionDurationSeconds;
        TransitionRemainingSeconds = source.TransitionRemainingSeconds;
        IsTypewriting = source.IsTypewriting;
        WaitingForInlineStopClick = source.WaitingForInlineStopClick;
        WaitingForBeatClick = source.WaitingForBeatClick;
        WaitingForTextInput = source.WaitingForTextInput;
        PendingInputVariable = source.PendingInputVariable;
        PendingInputPlaceholder = source.PendingInputPlaceholder;
        WaitingForChoiceInput = source.WaitingForChoiceInput;
        PendingChoiceVariable = source.PendingChoiceVariable;
        WaitingForCredits = source.WaitingForCredits;
        PendingCreditsKey = source.PendingCreditsKey;

        _segments.Clear();
        _segments.AddRange(source._segments);
        _completedSegmentsText.Clear();
        _completedSegmentsText.Append(source._completedSegmentsText);
        _activeChoices.Clear();
        _activeChoices.AddRange(source._activeChoices);
        _history.Clear();
        _history.AddRange(source._history);
        _decisionJournal.Clear();
        _decisionJournal.AddRange(source._decisionJournal);
        _activeDecisionJournalCount = source._activeDecisionJournalCount;
        _rollbackBuffer.CopyFrom(source._rollbackBuffer);
    }

    private List<MuteHistoryEntry> BuildSettledHistoryCopy(
        MutePlayerSnapshot snapshot,
        MuteHistoryEntry? settledBeatEntry,
        bool replacesTail)
    {
        var historyCopy = new List<MuteHistoryEntry>(_history.Count + 1);
        historyCopy.AddRange(_history);

        if (!_currentBeatLoggedToHistory && snapshot.CurrentBeatLoggedToHistory && settledBeatEntry.HasValue)
        {
            if (replacesTail && historyCopy.Count > 0)
            {
                historyCopy[^1] = settledBeatEntry.Value;
            }
            else if (historyCopy.Count < snapshot.HistoryCount)
            {
                historyCopy.Add(settledBeatEntry.Value);
            }
        }

        while (historyCopy.Count > snapshot.HistoryCount)
            historyCopy.RemoveAt(historyCopy.Count - 1);

        return historyCopy;
    }

    private static int FindMatchingJournalDecision(
        IReadOnlyList<MuteDecisionEntry> journal,
        int startIdx,
        string currentStoryline,
        MuteDecisionPromptKind kind,
        string? targetVariable)
    {
        if (string.IsNullOrEmpty(targetVariable))
            return -1;

        for (int i = startIdx; i < journal.Count; i++)
        {
            var e = journal[i];
            if (e.PromptKind == kind &&
                string.Equals(e.TargetVariable, targetVariable, StringComparison.Ordinal) &&
                string.Equals(e.StorylineName, currentStoryline, StringComparison.Ordinal))
            {
                return i;
            }
        }

        // Only fall back across storylines when either side is top-level (empty storyline name).
        for (int i = startIdx; i < journal.Count; i++)
        {
            var e = journal[i];
            if (e.PromptKind == kind &&
                string.Equals(e.TargetVariable, targetVariable, StringComparison.Ordinal) &&
                (string.IsNullOrEmpty(currentStoryline) || string.IsNullOrEmpty(e.StorylineName)))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool StorylineExistsInProject(
        string storylineName,
        MuteParsedScript entryScript,
        MuteProjectScriptIndex? scriptIndex)
    {
        if (entryScript.StorylineEntryPcs.ContainsKey(storylineName))
            return true;

        return scriptIndex != null && scriptIndex.Storylines.ContainsKey(storylineName);
    }

    private static MuteParsedScript? ResolveTargetScriptForSnapshot(
        MutePlayerSnapshot snapshot,
        MuteParsedScript entryScript,
        MuteProjectScriptIndex? scriptIndex)
    {
        if (!string.IsNullOrEmpty(snapshot.StorylineName))
        {
            if (entryScript.StorylineEntryPcs.ContainsKey(snapshot.StorylineName))
                return entryScript;

            if (scriptIndex != null &&
                scriptIndex.TryResolveStorylineTarget(snapshot.StorylineName, out var indexedScript, out _))
            {
                return indexedScript;
            }

            return null;
        }

        if (scriptIndex != null &&
            !string.IsNullOrEmpty(snapshot.ScriptRelativePath) &&
            scriptIndex.TryResolveScriptByRelativePath(snapshot.ScriptRelativePath, out var relScript))
        {
            return relScript;
        }

        return entryScript;
    }

    private static bool TryResolveFastPathPc(
        MuteParsedScript script,
        MutePlayerSnapshot snapshot,
        out int resolvedPc,
        out int resolvedBeatIndex,
        out int resolvedLine,
        out int playableBeatCount,
        out string currentStructureHash,
        out bool exactHashMatch)
    {
        resolvedPc = -1;
        resolvedBeatIndex = -1;
        resolvedLine = 0;
        playableBeatCount = 0;
        currentStructureHash = string.Empty;

        string currentHash = MuteStoryEvaluator.ComputeScriptContentHash(script);
        exactHashMatch = !string.IsNullOrEmpty(snapshot.ScriptContentHash) &&
                         string.Equals(currentHash, snapshot.ScriptContentHash, StringComparison.Ordinal);

        bool ordinalResolved = MuteStoryEvaluator.TryResolveStorylineBeatPc(
            script,
            snapshot.StorylineName ?? string.Empty,
            snapshot.BeatOrdinalInStoryline,
            out int ordinalPc,
            out playableBeatCount,
            out currentStructureHash);

        int candidatePc = -1;
        if (exactHashMatch &&
            snapshot.ProgramCounter >= 0 &&
            snapshot.ProgramCounter < script.RuntimeOps.Count &&
            IsSnapshotOpCompatible(script, snapshot.ProgramCounter, snapshot))
        {
            candidatePc = snapshot.ProgramCounter;
        }
        else if (ordinalResolved &&
                 !string.IsNullOrEmpty(snapshot.StorylineStructureHash) &&
                 string.Equals(currentStructureHash, snapshot.StorylineStructureHash, StringComparison.Ordinal) &&
                 playableBeatCount == snapshot.StorylinePlayableBeatCount &&
                 IsSnapshotOpCompatible(script, ordinalPc, snapshot))
        {
            candidatePc = ordinalPc;
        }

        if (candidatePc < 0)
            return false;

        resolvedPc = candidatePc;
        var op = script.RuntimeOps[candidatePc];
        resolvedLine = op.Line;
        resolvedBeatIndex = op is MuteBeatRuntimeOp beatOp
            ? beatOp.BeatIndex
            : (exactHashMatch ? snapshot.BeatIndex : -1);
        return true;
    }

    private static bool IsSnapshotOpCompatible(MuteParsedScript script, int pc, MutePlayerSnapshot snapshot)
    {
        if (pc < 0 || pc >= script.RuntimeOps.Count)
            return false;

        return script.RuntimeOps[pc] switch
        {
            MuteInputChoiceRuntimeOp choiceOp =>
                snapshot.PromptKind == MuteSnapshotPromptKind.Choice &&
                string.Equals(choiceOp.Statement.TargetVariable, snapshot.PendingPromptVariable, StringComparison.Ordinal),

            MuteInputRuntimeOp inputOp =>
                snapshot.PromptKind == MuteSnapshotPromptKind.TextInput &&
                string.Equals(inputOp.Statement.TargetVariable, snapshot.PendingPromptVariable, StringComparison.Ordinal),

            MuteBeatRuntimeOp beatOp =>
                snapshot.PromptKind == MuteSnapshotPromptKind.None &&
                beatOp.BeatIndex >= 0 &&
                beatOp.BeatIndex < script.Beats.Count &&
                MuteStoryEvaluator.IsPlayableBeat(script.Beats[beatOp.BeatIndex]),

            _ => false
        };
    }

    private void SyncStorylineLocationAndSeenState(int pc)
    {
        if (_script == null)
        {
            CurrentStorylineName = string.Empty;
            CurrentBeatOrdinalInStoryline = -1;
            _currentStorylinePlayableBeatCount = 0;
            _currentStorylineStructureHash = string.Empty;
            _currentBeatWasPreviouslySeen = false;
            return;
        }

        var info = MuteStoryEvaluator.GetStorylineLocationForPc(_script, pc);
        CurrentStorylineName = info.StorylineName;
        CurrentBeatOrdinalInStoryline = info.BeatOrdinalInStoryline;
        _currentStorylinePlayableBeatCount = info.PlayableBeatCount;
        _currentStorylineStructureHash = info.StorylineStructureHash;

        if (_persistentStore != null && CurrentBeatOrdinalInStoryline >= 0)
        {
            string rel = CurrentScriptRelativePath;
            _currentBeatWasPreviouslySeen = !_persistentStore.MarkBeatSeen(rel, CurrentStorylineName, CurrentBeatOrdinalInStoryline);
        }
        else
        {
            _currentBeatWasPreviouslySeen = false;
        }
    }

    private void SyncFinalSeenStateAfterLoad()
    {
        if (_persistentStore != null && IsActive && !IsFinished && CurrentBeatOrdinalInStoryline >= 0)
        {
            string rel = CurrentScriptRelativePath;
            _currentBeatWasPreviouslySeen = !_persistentStore.MarkBeatSeen(rel, CurrentStorylineName, CurrentBeatOrdinalInStoryline);
        }
        else
        {
            _currentBeatWasPreviouslySeen = false;
        }
    }

    private string ResolveScriptRelativePath(MuteParsedScript? script)
    {
        if (script == null)
            return string.Empty;

        if (_scriptIndex != null)
            return _scriptIndex.GetRelativeScriptPath(script.FilePath);

        return (script.FilePath ?? string.Empty).Replace('\\', '/');
    }

    private void RecordCurrentPlayableBeatSnapshot()
    {
        if (_script == null)
            return;

        BuildCurrentSettledSnapshot(out var snapshot, out var settledBeatEntry, out bool replacesTail);

        var added = new List<MuteHistoryEntry>(2);
        if (_pendingPromptHistoryEntry.HasValue)
        {
            added.Add(_pendingPromptHistoryEntry.Value);
            _pendingPromptHistoryEntry = null;
        }

        if (!_currentBeatLoggedToHistory)
        {
            if (snapshot.CurrentBeatLoggedToHistory && settledBeatEntry.HasValue && !replacesTail)
            {
                added.Add(settledBeatEntry.Value);
            }
        }
        else if (snapshot.CurrentBeatLoggedToHistory && settledBeatEntry.HasValue && !replacesTail)
        {
            // Already logged during BeginSegmentOrFinishBeat (e.g. instant zero-char beat)
            if (added.Count == 0 || !added[^1].Equals(settledBeatEntry.Value))
                added.Add(settledBeatEntry.Value);
        }

        MuteHistoryEntry? tailEntry = settledBeatEntry ?? (_history.Count > 0 ? _history[^1] : null);

        PushRollbackEntry(new MuteRollbackEntry
        {
            Script = _script,
            Snapshot = snapshot,
            AddedHistoryEntries = added.Count == 0 ? Array.Empty<MuteHistoryEntry>() : added.ToArray(),
            HistoryTailEntry = tailEntry,
            BeatWasPreviouslySeen = _currentBeatWasPreviouslySeen
        });
    }

    private void BuildCurrentSettledSnapshot(
        out MutePlayerSnapshot snapshot,
        out MuteHistoryEntry? settledBeatEntry,
        out bool replacesTail)
    {
        settledBeatEntry = null;
        replacesTail = false;

        string relPath = ResolveScriptRelativePath(_script);
        string contentHash = _script != null ? MuteStoryEvaluator.ComputeScriptContentHash(_script) : string.Empty;

        MuteSnapshotPromptKind promptKind = WaitingForChoiceInput
            ? MuteSnapshotPromptKind.Choice
            : WaitingForTextInput
                ? MuteSnapshotPromptKind.TextInput
                : MuteSnapshotPromptKind.None;

        string? promptVar = WaitingForChoiceInput
            ? PendingChoiceVariable
            : WaitingForTextInput
                ? PendingInputVariable
                : null;

        IReadOnlyList<MuteLiveChoiceOption> choicesCopy = WaitingForChoiceInput && _activeChoices.Count > 0
            ? Array.AsReadOnly(_activeChoices.ToArray())
            : Array.Empty<MuteLiveChoiceOption>();

        bool snapWaitingInlineStop = false;
        bool snapWaitingBeatClick = false;
        int snapSegmentIndex = 0;
        string snapDialogueText = CurrentStage.DialogueText;
        int snapVisibleChars = VisibleDialogueCharCount;
        string snapSpeakerDisplay = _hasDialogueOnBeat && !string.IsNullOrEmpty(_preservedSpeakerNameBeforeTransition)
            ? _preservedSpeakerNameBeforeTransition
            : CurrentStage.ActiveSpeakerDisplayName;
        bool snapBeatLogged = _currentBeatLoggedToHistory;

        if (promptKind == MuteSnapshotPromptKind.None)
        {
            if (_hasDialogueOnBeat)
            {
                int stopSeg = FindNextInlineStopOrEndSegment(_segIndex);
                snapSegmentIndex = stopSeg;
                bool endsAtInlineStop = stopSeg >= 0 &&
                                        stopSeg + 1 < _segments.Count &&
                                        _segments[stopSeg].WaitForClickAfter;

                snapWaitingInlineStop = endsAtInlineStop;
                snapWaitingBeatClick = !endsAtInlineStop;

                if (endsAtInlineStop)
                {
                    var sb = new StringBuilder(_baseDialoguePrefix.Length + 64);
                    sb.Append(_baseDialoguePrefix);
                    int maxIdx = Math.Min(stopSeg, _segments.Count - 1);
                    for (int s = 0; s <= maxIdx; s++)
                        sb.Append(_segments[s].NormalizedText);
                    snapDialogueText = sb.ToString();
                }
                else
                {
                    snapDialogueText = FullBoxDialogueText;
                }

                snapVisibleChars = MuteRichText.CountVisibleCharacters(snapDialogueText, includeNewlines: false);

                if (!endsAtInlineStop)
                {
                    string rich = string.IsNullOrEmpty(FullBoxDialogueText) ? snapDialogueText : FullBoxDialogueText;
                    if (TryBuildDialogueHistoryEntry(rich, snapSpeakerDisplay, out var predictedEntry, out bool predictedReplacesTail))
                    {
                        settledBeatEntry = predictedEntry;
                        replacesTail = predictedReplacesTail;
                        snapBeatLogged = true;
                    }
                }
            }
            else
            {
                snapWaitingBeatClick = true;
            }
        }

        int settledHistoryCount = _history.Count;
        if (!_currentBeatLoggedToHistory && snapBeatLogged && settledBeatEntry.HasValue && !replacesTail)
        {
            settledHistoryCount++;
        }

        var stageSnap = MuteStageSnapshot.FromStageState(
            CurrentStage,
            FullBoxDialogueText,
            snapVisibleChars,
            dialogueTextOverride: snapDialogueText,
            speakerDisplayNameOverride: snapSpeakerDisplay);

        snapshot = new MutePlayerSnapshot(
            ScriptRelativePath: relPath,
            StorylineName: CurrentStorylineName,
            BeatOrdinalInStoryline: CurrentBeatOrdinalInStoryline,
            StorylinePlayableBeatCount: _currentStorylinePlayableBeatCount,
            ProgramCounter: _pc,
            BeatIndex: CurrentBeatIndex,
            Line: CurrentLine,
            SegmentIndex: snapSegmentIndex,
            ScriptContentHash: contentHash,
            StorylineStructureHash: _currentStorylineStructureHash,
            Stage: stageSnap,
            HasDialogueOnBeat: _hasDialogueOnBeat,
            BeatStartsFreshBox: _beatStartsFreshBox,
            BeatRequiresClickAtEnd: _beatRequiresClickAtEnd,
            BaseDialoguePrefix: _baseDialoguePrefix,
            WaitingForInlineStopClick: snapWaitingInlineStop,
            WaitingForBeatClick: snapWaitingBeatClick,
            PromptKind: promptKind,
            PendingPromptVariable: promptVar,
            PendingInputPlaceholder: WaitingForTextInput ? PendingInputPlaceholder : string.Empty,
            ActiveChoices: choicesCopy,
            CurrentBeatLoggedToHistory: snapBeatLogged,
            HistoryCount: settledHistoryCount,
            DecisionJournalCount: Math.Clamp(_activeDecisionJournalCount, 0, _decisionJournal.Count));
    }

    private int FindNextInlineStopOrEndSegment(int startSegment)
    {
        if (_segments.Count == 0)
            return 0;

        int start = Math.Clamp(startSegment, 0, _segments.Count - 1);
        for (int s = start; s < _segments.Count; s++)
        {
            if (_segments[s].WaitForClickAfter && s + 1 < _segments.Count)
                return s;
        }

        return _segments.Count - 1;
    }

    private void RestoreFromSnapshot(MuteParsedScript script, MutePlayerSnapshot snapshot, bool beatWasPreviouslySeen)
    {
        _script = script;
        IsActive = true;
        IsFinished = false;
        HaltedByLoopLimit = false;
        UnresolvedJumpStoryline = null;
        ResetBeatRuntimeTimers();
        _autoReadElapsed = 0.0;
        _skipAccumulator = 0.0;
        _pendingSfx = null;
        _pendingPromptHistoryEntry = null;
        PreviousStage = null;

        _pc = snapshot.ProgramCounter;
        CurrentBeatIndex = snapshot.BeatIndex;
        CurrentLine = snapshot.Line;
        CurrentStorylineName = snapshot.StorylineName ?? string.Empty;
        CurrentBeatOrdinalInStoryline = snapshot.BeatOrdinalInStoryline;
        _currentStorylinePlayableBeatCount = snapshot.StorylinePlayableBeatCount;
        _currentStorylineStructureHash = snapshot.StorylineStructureHash ?? string.Empty;
        _currentBeatWasPreviouslySeen = beatWasPreviouslySeen;

        CurrentStage = snapshot.Stage.ToStageState(snapshot.BeatIndex, snapshot.Line);
        FullBoxDialogueText = snapshot.Stage.FullBoxDialogueText ?? string.Empty;
        VisibleDialogueCharCount = snapshot.Stage.VisibleDialogueCharCount;

        _hasDialogueOnBeat = snapshot.HasDialogueOnBeat;
        _beatStartsFreshBox = snapshot.BeatStartsFreshBox;
        _beatRequiresClickAtEnd = snapshot.BeatRequiresClickAtEnd;
        _baseDialoguePrefix = snapshot.BaseDialoguePrefix ?? string.Empty;
        _baseDialogueVisibleCharCount = MuteRichText.CountVisibleCharacters(_baseDialoguePrefix, includeNewlines: false);
        _preservedSpeakerNameBeforeTransition = CurrentStage.ActiveSpeakerDisplayName;
        _currentBeatLoggedToHistory = snapshot.CurrentBeatLoggedToHistory;

        _segments.Clear();
        _completedSegmentsText.Clear();
        _completedSegmentsVisibleCharCount = 0;
        _segIndex = 0;
        _currentSegmentTextAppended = false;
        _charProgressInSeg = 0.0;

        if (snapshot.PromptKind == MuteSnapshotPromptKind.None &&
            _hasDialogueOnBeat &&
            snapshot.BeatIndex >= 0 &&
            snapshot.BeatIndex < script.Beats.Count)
        {
            PrepareNormalizedSegments(script.Beats[snapshot.BeatIndex].DialogueSegments, _baseDialoguePrefix);
            if (_segments.Count > 0)
            {
                int stopSeg = Math.Clamp(snapshot.SegmentIndex, 0, _segments.Count - 1);
                for (int s = 0; s <= stopSeg; s++)
                {
                    _completedSegmentsText.Append(_segments[s].NormalizedText);
                    _completedSegmentsVisibleCharCount += _segments[s].VisibleCharCount;
                }

                if (snapshot.WaitingForInlineStopClick)
                {
                    _segIndex = stopSeg;
                    _currentSegmentTextAppended = true;
                }
                else
                {
                    _segIndex = _segments.Count;
                    _currentSegmentTextAppended = false;
                }

                // When restoring via non-exact Fast Path (e.g., typo fix in an edited script),
                // rebuild full box & revealed dialogue text from the resolved live script segments
                // so resuming /s or logging to History never mixes stale v1 text with v2 segments.
                if (!string.Equals(MuteStoryEvaluator.ComputeScriptContentHash(script), snapshot.ScriptContentHash, StringComparison.Ordinal))
                {
                    var fullSb = new StringBuilder(_baseDialoguePrefix.Length + 64);
                    fullSb.Append(_baseDialoguePrefix);
                    for (int s = 0; s < _segments.Count; s++)
                        fullSb.Append(_segments[s].NormalizedText);
                    FullBoxDialogueText = fullSb.ToString();

                    CurrentStage.DialogueText = _baseDialoguePrefix + _completedSegmentsText.ToString();
                    VisibleDialogueCharCount = MuteRichText.CountVisibleCharacters(CurrentStage.DialogueText, includeNewlines: false);
                }
            }
        }

        WaitingForInlineStopClick = snapshot.WaitingForInlineStopClick;
        WaitingForBeatClick = snapshot.WaitingForBeatClick;

        if (snapshot.PromptKind == MuteSnapshotPromptKind.Choice)
        {
            WaitingForChoiceInput = true;
            PendingChoiceVariable = snapshot.PendingPromptVariable;
            _activeChoices.Clear();
            if (snapshot.ActiveChoices != null)
                _activeChoices.AddRange(snapshot.ActiveChoices);
        }
        else if (snapshot.PromptKind == MuteSnapshotPromptKind.TextInput)
        {
            WaitingForTextInput = true;
            PendingInputVariable = snapshot.PendingPromptVariable;
            PendingInputPlaceholder = snapshot.PendingInputPlaceholder ?? string.Empty;
        }

        _activeDecisionJournalCount = Math.Clamp(snapshot.DecisionJournalCount, 0, _decisionJournal.Count);
    }

    private void RestoreHistoryForRollback(MuteRollbackEntry target)
    {
        int targetCount = Math.Max(0, target.Snapshot.HistoryCount);
        while (_history.Count > targetCount)
            _history.RemoveAt(_history.Count - 1);

        if (_history.Count < targetCount && target.AddedHistoryEntries.Length > 0)
        {
            for (int i = 0; i < target.AddedHistoryEntries.Length && _history.Count < targetCount; i++)
                _history.Add(target.AddedHistoryEntries[i]);
        }

        if (targetCount > 0 && target.HistoryTailEntry.HasValue && _history.Count == targetCount)
        {
            _history[^1] = target.HistoryTailEntry.Value;
        }
    }

    private void RestoreHistoryForRollForward(MuteRollbackEntry target)
    {
        int targetCount = Math.Max(0, target.Snapshot.HistoryCount);
        if (_history.Count < targetCount && target.AddedHistoryEntries.Length > 0)
        {
            int missing = targetCount - _history.Count;
            int start = Math.Max(0, target.AddedHistoryEntries.Length - missing);
            for (int i = start; i < target.AddedHistoryEntries.Length && _history.Count < targetCount; i++)
                _history.Add(target.AddedHistoryEntries[i]);
        }
        else
        {
            while (_history.Count > targetCount)
                _history.RemoveAt(_history.Count - 1);
        }

        if (targetCount > 0 && target.HistoryTailEntry.HasValue && _history.Count == targetCount)
        {
            _history[^1] = target.HistoryTailEntry.Value;
        }
    }

    private void PushRollbackEntry(MuteRollbackEntry entry)
    {
        TruncateRollForwardBranch();
        _rollbackBuffer.Push(entry);
    }

    private void TruncateRollForwardBranch()
    {
        _rollbackBuffer.TruncateAfterCursor();

        if (_activeDecisionJournalCount < _decisionJournal.Count)
        {
            _decisionJournal.RemoveRange(_activeDecisionJournalCount, _decisionJournal.Count - _activeDecisionJournalCount);
        }
    }

    private void ClearRollbackRing() => _rollbackBuffer.Clear();

    private void MarkFinishedFromRollbackTail() => _rollbackBuffer.MarkFinishedFromTail();
}
