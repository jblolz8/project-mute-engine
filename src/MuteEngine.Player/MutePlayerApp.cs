using System.Diagnostics;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Persistence;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Runtime.Audio;
using MuteEngine.Runtime.Rendering;
using MuteEngine.Runtime.Stage;

namespace MuteEngine.Player;

public enum MutePlayerScreen
{
    Title = 0,
    Playing = 1,
    Credits = 2
}

public enum MutePlayerOverlay
{
    None = 0,
    PauseMenu = 1,
    SaveGrid = 2,
    LoadGrid = 3,
    Preferences = 4,
    Backlog = 5
}

/// <summary>
/// Headless-testable Standalone Visual Novel Player application rendering at native window/display
/// resolution over <see cref="IMuteRenderer"/> + <see cref="MuteAudioService"/> + shared <see cref="MuteStageRenderer"/>.
/// Implements Title Screen, Playing Screen with compact bottom-right quick HUD, Esc/Right-Click Pause Drawer,
/// Rollback/Roll-Forward, Backlog, Auto-Read, Skip Seen Only, Quick Save/Load, Save/Load Grid with overwrite guard,
/// Preferences overlay, 250ms Choice Input Grace Lock, and drop-in artist skinning.
/// </summary>
public sealed class MutePlayerApp : IDisposable
{
    public const double ChoiceConfirmGraceSeconds = 0.25;
    public const int NumberedSlotCount = 8;
    private const double ToastDurationSeconds = 2.2;

    private readonly record struct QueuedKeyEvent(GlfwKey Key, GlfwModifier Mods, bool IsRepeat);

    private readonly GlfwWindow? _window;
    private readonly IMuteRenderer _renderer;
    private readonly MuteAudioService _audio;
    private readonly MuteProject _project;
    private readonly MuteProjectScriptIndex _scriptIndex;
    private readonly MuteSaveStore _saveStore;
    private readonly MutePersistentStore _persistentStore;
    private readonly MutePlayerPreferences _preferences;
    private readonly MutePlayerSkin _skin;
    private readonly Func<double> _clockSeconds;
    private readonly Action<bool>? _onSetFullscreen;

    private readonly record struct QuickHudItem(string Id, string Label, string ButtonId);

    private static readonly QuickHudItem[] QuickHudItems =
    [
        new("Back", "Back", "##QuickHud_Back"),
        new("Log", "Log", "##QuickHud_Log"),
        new("Auto", "Auto", "##QuickHud_Auto"),
        new("Skip", "Skip", "##QuickHud_Skip"),
        new("Save", "Save", "##QuickHud_Save"),
        new("Q.Save", "Q.Save", "##QuickHud_Q.Save"),
        new("Q.Load", "Q.Load", "##QuickHud_Q.Load"),
        new("Prefs", "Prefs", "##QuickHud_Prefs")
    ];

    private readonly MuteLivePlayer _livePlayer = new();
    private readonly MuteStageRenderer _stageRenderer = new();
    private readonly MuteStagePromptRenderer _promptRenderer = new();
    private readonly StageBacklogOverlay _backlogOverlay = new();
    private readonly MuteCreditsOverlay _creditsOverlay = new();
    private readonly Queue<QueuedKeyEvent> _pendingKeys = new();
    private readonly Queue<char> _pendingChars = new();
    private readonly Dictionary<string, (float2 Min, float2 Max)> _lastHudButtonRects = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (float2 Min, float2 Max)> _lastTitleButtonRects = new(StringComparer.OrdinalIgnoreCase);

    private MuteParsedScript? _entryScript;
    private double _lastFrameTimeSeconds;
    private bool _hasFrameClock;
    private bool _disposed;

    private MutePlayerScreen _screen = MutePlayerScreen.Title;
    private MutePlayerOverlay _overlay = MutePlayerOverlay.None;
    private bool _creditsOpenedFromStory;
    private bool _isQuitRequested;
    private bool _isUiHidden;
    private bool _isSkipToggled;
    private bool _isFullscreen;
    private bool _prefsDirtyPendingSave;

    // Stage click suppression (guarantees zero click-bleed from HUD/overlays/choices/inputs)
    private bool _suppressStageClickUntilMouseUp;
    private bool _consumedClickThisFrame;
    private float2 _lastHudStripMin;
    private float2 _lastHudStripMax;

    // 250ms Choice Input Grace Lock state
    private bool _wasWaitingForChoice;
    private string? _lastChoicePromptVar;
    private int _lastChoicePromptLine = -1;
    private double _choicePromptOpenedAtSeconds;

    // Save/Load & Toast state
    private string? _pendingOverwriteSlotId;
    private string? _lastToastMessage;
    private double _toastExpiresAtSeconds;
    private IReadOnlyList<MuteSaveSlotSummary> _cachedSlotSummaries = Array.Empty<MuteSaveSlotSummary>();
    private bool _slotSummariesDirty = true;
    private bool _hasQuickSave;

    public MutePlayerScreen Screen => _screen;
    public MutePlayerOverlay Overlay => _overlay;
    public bool IsQuitRequested => _isQuitRequested;
    public bool IsUiHidden => _isUiHidden;
    public bool IsSkipToggled => _isSkipToggled;
    public bool IsFullscreen => _isFullscreen;
    public string? PendingOverwriteSlotId => _pendingOverwriteSlotId;
    public string? LastToastMessage => _lastToastMessage;
    public double ToastRemainingSeconds => Math.Max(0.0, _toastExpiresAtSeconds - GetNowSeconds());
    public float2 LastStageMin { get; private set; }
    public float2 LastStageMax { get; private set; }
    public IReadOnlyDictionary<string, (float2 Min, float2 Max)> LastHudButtonRects => _lastHudButtonRects;
    public IReadOnlyDictionary<string, (float2 Min, float2 Max)> LastTitleButtonRects => _lastTitleButtonRects;
    public IReadOnlyList<(float2 Min, float2 Max)> LastChoiceButtonRects => _promptRenderer.LastChoiceButtonRects;
    public MuteLivePlayer LivePlayer => _livePlayer;
    public MuteCreditsOverlay CreditsOverlay => _creditsOverlay;
    public MutePlayerSkin Skin => _skin;
    public MutePlayerPreferences Preferences => _preferences;
    public MuteSaveStore SaveStore => _saveStore;
    public MutePersistentStore PersistentStore => _persistentStore;
    public MuteProject Project => _project;

    public bool IsChoiceKeyboardConfirmLocked =>
        _screen == MutePlayerScreen.Playing &&
        _livePlayer.WaitingForChoiceInput &&
        (GetNowSeconds() - _choicePromptOpenedAtSeconds) < ChoiceConfirmGraceSeconds;

    public MutePlayerApp(
        GlfwWindow? window,
        IMuteRenderer renderer,
        MuteAudioService audio,
        MuteProject project,
        MuteProjectScriptIndex scriptIndex,
        MuteSaveStore saveStore,
        MutePersistentStore persistentStore,
        MutePlayerPreferences preferences,
        Func<double>? clockSeconds = null,
        Action<bool>? onSetFullscreen = null,
        bool? initialFullscreenOverride = null)
    {
        _window = window;
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _audio = audio ?? throw new ArgumentNullException(nameof(audio));
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _scriptIndex = scriptIndex ?? throw new ArgumentNullException(nameof(scriptIndex));
        _saveStore = saveStore ?? throw new ArgumentNullException(nameof(saveStore));
        _persistentStore = persistentStore ?? throw new ArgumentNullException(nameof(persistentStore));
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _clockSeconds = clockSeconds ?? (static () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
        _onSetFullscreen = onSetFullscreen;

        _skin = MutePlayerSkin.Resolve(_project);
        _renderer.SetAssetProvider(_project.AssetProvider);
        _audio.SetAssetProvider(_project.AssetProvider);

        _livePlayer.PersistentStore = _persistentStore;
        _preferences.ApplyToLivePlayer(_livePlayer);
        _preferences.ApplyToAudio(_audio);
        _isFullscreen = initialFullscreenOverride ?? _preferences.Fullscreen;
        _hasQuickSave = _saveStore.SlotExists(MuteSaveStore.QuickSlotId);

        _entryScript = ResolveEntryScript();

        if (_window != null)
        {
            _window.OnKey += OnGlfwKey;
            _window.OnChar += OnGlfwChar;
        }

        SyncTitleScreenAudio();
    }

    public void EnqueueKey(GlfwKey key, GlfwModifier mods = 0, bool isRepeat = false)
    {
        _pendingKeys.Enqueue(new QueuedKeyEvent(key, mods, isRepeat));
    }

    public void EnqueueChar(char ch)
    {
        _pendingChars.Enqueue(ch);
    }

    public void StepFrame()
    {
        double now = GetNowSeconds();
        double dt = _hasFrameClock ? Math.Clamp(now - _lastFrameTimeSeconds, 0.0, 0.1) : (1.0 / 60.0);
        _lastFrameTimeSeconds = now;
        _hasFrameClock = true;
        _consumedClickThisFrame = false;

        ProcessPendingInputs(now);

        if (_screen == MutePlayerScreen.Playing && _overlay == MutePlayerOverlay.None)
        {
            bool skipping = _isSkipToggled || IsCtrlKeyHeld();
            _livePlayer.Update(dt, isSkipping: skipping);
            if (_livePlayer.IsWaitingForInteractivePrompt)
                _isUiHidden = false;
            SyncChoicePromptGraceTracking(now);
            TryEnterStoryCreditsIfPending();
            HandleEndOfScriptIfFinished();
            if (_screen == MutePlayerScreen.Playing)
                SyncPlayingAudio();
        }
        else if (_screen == MutePlayerScreen.Credits && _overlay == MutePlayerOverlay.None)
        {
            bool fastForward = IsCreditsFastForwardKeyHeld();
            if (_creditsOverlay.Update(dt, fastForward))
            {
                CompleteActiveCredits();
            }
            if (_screen == MutePlayerScreen.Credits)
                SyncCreditsAudio();
        }
        else if (_screen == MutePlayerScreen.Title)
        {
            SyncTitleScreenAudio();
        }

        _renderer.RenderFrame(() => BuildPlayerUi(now));
    }

    public void StartNewGame()
    {
        _entryScript ??= ResolveEntryScript();
        if (_entryScript == null)
        {
            ShowToast("No entry script found in package.");
            return;
        }

        _preferences.ApplyToLivePlayer(_livePlayer);
        _livePlayer.AutoReadEnabled = false;
        _creditsOverlay.Stop();
        _creditsOpenedFromStory = false;
        _isSkipToggled = false;
        _isUiHidden = false;
        _overlay = MutePlayerOverlay.None;
        _pendingOverwriteSlotId = null;
        _wasWaitingForChoice = false;
        ResetLiveTextInputDraft();
        _promptRenderer.ResetChoiceSelection();

        _livePlayer.StartFromBeginning(_entryScript, _scriptIndex, _project.Settings.EntryStoryline);
        _screen = MutePlayerScreen.Playing;
        SyncChoicePromptGraceTracking(GetNowSeconds());
        TryEnterStoryCreditsIfPending();

        if (_screen == MutePlayerScreen.Playing && _livePlayer.IsFinished)
        {
            ReturnToTitle();
            return;
        }

        if (_screen == MutePlayerScreen.Playing)
            SyncPlayingAudio();
    }

    public bool StartTitleCredits()
    {
        if (!MuteCreditsParser.TryLoadFromProject(_project, "credits", out var doc))
            return false;

        _livePlayer.AutoReadEnabled = false;
        _isSkipToggled = false;
        _isUiHidden = false;
        _overlay = MutePlayerOverlay.None;
        _pendingOverwriteSlotId = null;
        _creditsOpenedFromStory = false;
        _suppressStageClickUntilMouseUp = true;
        _creditsOverlay.Start(doc, "credits");
        _screen = MutePlayerScreen.Credits;
        SyncCreditsAudio();
        return true;
    }

    public bool ContinueMostRecentSave()
    {
        var slots = GetSlotSummaries();
        if (slots.Count == 0)
            return false;

        return LoadFromSlot(slots[0].SlotId);
    }

    public bool QuickSave()
    {
        if (_screen != MutePlayerScreen.Playing || !_livePlayer.IsActive || _livePlayer.IsFinished || _livePlayer.WaitingForCredits)
            return false;

        try
        {
            var data = _livePlayer.CaptureSaveData(MuteSaveStore.QuickSlotId, DateTime.UtcNow);
            _saveStore.SaveSlot(MuteSaveStore.QuickSlotId, data);
            _persistentStore.Save();
            _slotSummariesDirty = true;
            _hasQuickSave = true;
            ShowToast("Quick Saved");
            return true;
        }
        catch (Exception ex)
        {
            ShowToast($"Quick Save failed: {ex.Message}");
            return false;
        }
    }

    public bool QuickLoad()
    {
        if (!_saveStore.SlotExists(MuteSaveStore.QuickSlotId))
        {
            ShowToast("No Quick Save found");
            return false;
        }

        return LoadFromSlot(MuteSaveStore.QuickSlotId, successToast: "Quick Loaded");
    }

    public bool SaveToSlot(string slotId)
    {
        if (_screen != MutePlayerScreen.Playing || !_livePlayer.IsActive || _livePlayer.IsFinished || _livePlayer.WaitingForCredits)
            return false;
        if (!MuteSaveStore.IsValidSlotId(slotId))
            return false;

        try
        {
            var data = _livePlayer.CaptureSaveData(slotId, DateTime.UtcNow);
            _saveStore.SaveSlot(slotId, data);
            _persistentStore.Save();
            _slotSummariesDirty = true;
            if (slotId.Equals(MuteSaveStore.QuickSlotId, StringComparison.OrdinalIgnoreCase))
                _hasQuickSave = true;
            _pendingOverwriteSlotId = null;
            ShowToast($"Saved to {FormatSlotDisplayName(slotId)}");
            return true;
        }
        catch (Exception ex)
        {
            ShowToast($"Save failed: {ex.Message}");
            return false;
        }
    }

    public void RequestSaveToSlotWithOverwriteGuard(string slotId)
    {
        if (!MuteSaveStore.IsValidSlotId(slotId))
            return;

        if (_saveStore.SlotExists(slotId))
        {
            _pendingOverwriteSlotId = slotId;
        }
        else
        {
            SaveToSlot(slotId);
        }
    }

    public bool ConfirmPendingOverwrite()
    {
        if (string.IsNullOrEmpty(_pendingOverwriteSlotId))
            return false;

        string target = _pendingOverwriteSlotId;
        _pendingOverwriteSlotId = null;
        return SaveToSlot(target);
    }

    public void CancelPendingOverwrite()
    {
        _pendingOverwriteSlotId = null;
    }

    public bool LoadFromSlot(string slotId, string? successToast = null)
    {
        _entryScript ??= ResolveEntryScript();
        if (_entryScript == null)
        {
            ShowToast("Load failed: missing entry script.");
            return false;
        }

        if (!_saveStore.TryLoadSlot(slotId, out var saveData, out var loadErr) || saveData == null)
        {
            if (slotId.Equals(MuteSaveStore.QuickSlotId, StringComparison.OrdinalIgnoreCase))
                _hasQuickSave = _saveStore.SlotExists(MuteSaveStore.QuickSlotId);
            ShowToast(loadErr ?? $"Failed to load {FormatSlotDisplayName(slotId)}.");
            return false;
        }

        if (!_livePlayer.TryLoadSaveData(saveData, _entryScript, _scriptIndex, out var result))
        {
            ShowToast(result.Error ?? $"Failed to restore {FormatSlotDisplayName(slotId)}.");
            return false;
        }

        _preferences.ApplyToLivePlayer(_livePlayer);
        _livePlayer.AutoReadEnabled = false;
        _creditsOverlay.Stop();
        _creditsOpenedFromStory = false;
        _isSkipToggled = false;
        _isUiHidden = false;
        _overlay = MutePlayerOverlay.None;
        _pendingOverwriteSlotId = null;
        _screen = MutePlayerScreen.Playing;
        _wasWaitingForChoice = false;
        ResetLiveTextInputDraft();
        SyncChoicePromptGraceTracking(GetNowSeconds());
        SyncPlayingAudio();

        if (!string.IsNullOrEmpty(result.Warning))
            ShowToast(result.Warning);
        else
            ShowToast(successToast ?? $"Loaded {FormatSlotDisplayName(slotId)}");

        return true;
    }

    public void OpenOverlay(MutePlayerOverlay overlay)
    {
        _overlay = overlay;
        _pendingOverwriteSlotId = null;
        if (overlay == MutePlayerOverlay.Backlog)
            _backlogOverlay.ResetScroll();
        if (overlay is MutePlayerOverlay.SaveGrid or MutePlayerOverlay.LoadGrid)
            _slotSummariesDirty = true;
    }

    public void CloseOverlay()
    {
        if (_overlay == MutePlayerOverlay.Preferences && _prefsDirtyPendingSave)
        {
            _prefsDirtyPendingSave = false;
            TrySavePreferences();
        }
        _overlay = MutePlayerOverlay.None;
        _pendingOverwriteSlotId = null;
    }

    public void ReturnToTitle()
    {
        _livePlayer.AutoReadEnabled = false;
        _livePlayer.Stop();
        _creditsOverlay.Stop();
        _creditsOpenedFromStory = false;
        _isSkipToggled = false;
        _isUiHidden = false;
        _overlay = MutePlayerOverlay.None;
        _pendingOverwriteSlotId = null;
        _wasWaitingForChoice = false;
        ResetLiveTextInputDraft();
        FlushDirtyPreferencesIfNeeded();
        _screen = MutePlayerScreen.Title;
        _slotSummariesDirty = true;

        try
        {
            _persistentStore.Save();
        }
        catch
        {
            // Ignore persistent save errors on read-only paths
        }

        SyncTitleScreenAudio();
    }

    public void ToggleFullscreen()
    {
        SetFullscreen(!_isFullscreen);
    }

    public void SetFullscreen(bool enabled)
    {
        _isFullscreen = enabled;
        _preferences.Fullscreen = enabled;
        _onSetFullscreen?.Invoke(enabled);
        TrySavePreferences();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_window != null)
        {
            _window.OnKey -= OnGlfwKey;
            _window.OnChar -= OnGlfwChar;
        }

        FlushDirtyPreferencesIfNeeded();

        try
        {
            _persistentStore.Save();
        }
        catch
        {
            // Ignore shutdown persistence errors
        }
    }

    private void FlushDirtyPreferencesIfNeeded()
    {
        if (!_prefsDirtyPendingSave)
            return;

        _prefsDirtyPendingSave = false;
        TrySavePreferences();
    }

    private void OnGlfwKey(GlfwWindow window, GlfwKey key, int scancode, GlfwKeyAction action, GlfwModifier mods)
    {
        if (action is GlfwKeyAction.Press or GlfwKeyAction.Repeat)
        {
            _pendingKeys.Enqueue(new QueuedKeyEvent(key, mods, action == GlfwKeyAction.Repeat));
        }
    }

    private void OnGlfwChar(GlfwWindow window, uint codepoint)
    {
        if (codepoint <= char.MaxValue)
        {
            char ch = (char)codepoint;
            if (!char.IsControl(ch))
                _pendingChars.Enqueue(ch);
        }
    }

    private void ProcessPendingInputs(double now)
    {
        bool imguiWantsText = !ImGui.GetCurrentContext().IsNull() && ImGui.GetIO().WantTextInput;

        while (_pendingChars.Count > 0)
        {
            char ch = _pendingChars.Dequeue();
            if (_screen == MutePlayerScreen.Playing &&
                _overlay == MutePlayerOverlay.None &&
                !_isUiHidden &&
                _livePlayer.WaitingForTextInput &&
                !imguiWantsText &&
                _promptRenderer.LiveInputText.Length < MuteStoryEvaluator.MaxSubmittedInputLength)
            {
                _promptRenderer.LiveInputText += ch;
            }
        }

        while (_pendingKeys.Count > 0)
        {
            var ev = _pendingKeys.Dequeue();
            bool alt = (ev.Mods & GlfwModifier.Alt) != 0;
            bool ctrl = (ev.Mods & GlfwModifier.Control) != 0;

            // Global borderless fullscreen toggle: F11 or Alt+Enter
            if (!ev.IsRepeat && (ev.Key == GlfwKey.F11 || (alt && ev.Key is GlfwKey.Enter or GlfwKey.KpEnter)))
            {
                ToggleFullscreen();
                continue;
            }

            // Escape closes active overlay -> unhides UI -> opens Pause Menu in Playing
            if (!ev.IsRepeat && ev.Key == GlfwKey.Escape)
            {
                if (_pendingOverwriteSlotId != null)
                {
                    _pendingOverwriteSlotId = null;
                    continue;
                }

                if (_overlay != MutePlayerOverlay.None)
                {
                    CloseOverlay();
                    continue;
                }

                if (_screen == MutePlayerScreen.Credits)
                {
                    _creditsOverlay.Skip();
                    CompleteActiveCredits();
                    continue;
                }

                if (_screen == MutePlayerScreen.Playing)
                {
                    if (_isUiHidden)
                    {
                        _isUiHidden = false;
                        continue;
                    }

                    OpenOverlay(MutePlayerOverlay.PauseMenu);
                }
                continue;
            }

            if (_screen != MutePlayerScreen.Playing)
                continue;

            // Backlog toggle ('H') works while Playing (or closes Backlog when open)
            if (!ev.IsRepeat && !ctrl && !imguiWantsText && ev.Key == GlfwKey.H &&
                (_overlay == MutePlayerOverlay.None || _overlay == MutePlayerOverlay.Backlog))
            {
                if (_overlay == MutePlayerOverlay.Backlog)
                    CloseOverlay();
                else
                    OpenOverlay(MutePlayerOverlay.Backlog);
                continue;
            }

            if (_overlay != MutePlayerOverlay.None)
                continue;

            // Hide-UI toggle ('Tab') — always allow unhiding if already hidden
            if (!ev.IsRepeat && !ctrl && !imguiWantsText && ev.Key == GlfwKey.Tab &&
                (_isUiHidden || !_livePlayer.IsWaitingForInteractivePrompt))
            {
                _isUiHidden = !_isUiHidden;
                continue;
            }

            // Quick Save (F5) & Quick Load (F9)
            if (!ev.IsRepeat && !imguiWantsText && ev.Key == GlfwKey.F5)
            {
                QuickSave();
                continue;
            }

            if (!ev.IsRepeat && !imguiWantsText && ev.Key == GlfwKey.F9)
            {
                QuickLoad();
                continue;
            }

            // Rollback (PageUp)
            if (!imguiWantsText && !ctrl && ev.Key == GlfwKey.PageUp)
            {
                PerformRollback();
                continue;
            }

            // Roll-Forward (PageDown)
            if (!imguiWantsText && !ctrl && ev.Key == GlfwKey.PageDown)
            {
                PerformRollForward(allowAdvanceIfAtHead: false);
                continue;
            }

            // Auto-Read toggle ('A')
            if (!ev.IsRepeat && !ctrl && !imguiWantsText && ev.Key == GlfwKey.A && !_livePlayer.IsWaitingForInteractivePrompt)
            {
                _livePlayer.AutoReadEnabled = !_livePlayer.AutoReadEnabled;
                if (_livePlayer.AutoReadEnabled)
                    _isSkipToggled = false;
                continue;
            }

            // Text Input keyboard fallback when widget isn't actively capturing
            if (_livePlayer.WaitingForTextInput && !_isUiHidden && !imguiWantsText)
            {
                if (ev.Key == GlfwKey.Backspace && _promptRenderer.LiveInputText.Length > 0)
                {
                    _promptRenderer.LiveInputText = _promptRenderer.LiveInputText[..^1];
                }
                else if (!ev.IsRepeat && ev.Key is GlfwKey.Enter or GlfwKey.KpEnter)
                {
                    SubmitLiveTextInput(_promptRenderer.LiveInputText);
                }
                continue;
            }

            // Choice Input keyboard navigation + 250ms Space/Enter grace lock (1-9 stay responsive!)
            if (_livePlayer.WaitingForChoiceInput && !_isUiHidden && !imguiWantsText)
            {
                int count = _livePlayer.ActiveChoices.Count;
                if (count > 0)
                {
                    if (ev.Key == GlfwKey.Up)
                    {
                        _promptRenderer.SelectedChoiceIndex = ((_promptRenderer.SelectedChoiceIndex - 1) % count + count) % count;
                        continue;
                    }
                    if (ev.Key == GlfwKey.Down)
                    {
                        _promptRenderer.SelectedChoiceIndex = (_promptRenderer.SelectedChoiceIndex + 1) % count;
                        continue;
                    }

                    // Digit keys 1..9 & numpad Kp1..Kp9 stay immediately responsive even during grace lock!
                    int keyCode = (int)ev.Key;
                    int digitIdx = -1;
                    if (keyCode >= '1' && keyCode <= '9')
                        digitIdx = keyCode - '1';
                    else if (ev.Key >= GlfwKey.Kp1 && ev.Key <= GlfwKey.Kp9)
                        digitIdx = (int)ev.Key - (int)GlfwKey.Kp1;

                    if (!ev.IsRepeat && digitIdx >= 0 && digitIdx < count)
                    {
                        _promptRenderer.SelectedChoiceIndex = digitIdx;
                        SubmitLiveChoice(digitIdx);
                        continue;
                    }

                    // Space / Enter confirm is locked for 250ms after choice opens
                    if (!ev.IsRepeat && ev.Key is GlfwKey.Space or GlfwKey.Enter or GlfwKey.KpEnter)
                    {
                        if ((now - _choicePromptOpenedAtSeconds) >= ChoiceConfirmGraceSeconds)
                        {
                            SubmitLiveChoice(Math.Clamp(_promptRenderer.SelectedChoiceIndex, 0, count - 1));
                        }
                        continue;
                    }
                }
                continue;
            }

            // Standard dialogue advance (Space / Enter)
            if (!ev.IsRepeat && !imguiWantsText && ev.Key is GlfwKey.Space or GlfwKey.Enter or GlfwKey.KpEnter)
            {
                if (_isUiHidden)
                {
                    _isUiHidden = false;
                }
                else
                {
                    AdvanceDialogue();
                }
            }
        }
    }

    private void BuildPlayerUi(double now)
    {
        var io = ImGui.GetIO();
        float2 displaySize = io.DisplaySize;
        if (displaySize.X <= 4.0f || displaySize.Y <= 4.0f)
            return;

        UpdateStageClickSuppressionGuard();

        ImGui.SetNextWindowPos(new float2(0.0f, 0.0f), ImGuiCond.Always);
        ImGui.SetNextWindowSize(displaySize, ImGuiCond.Always);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings;

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0.0f, 0.0f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0.0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new float4(0.0f, 0.0f, 0.0f, 1.0f));

        if (ImGui.Begin("##MuteStandalonePlayerViewport"u8, flags))
        {
            var (stageMin, stageMax) = MuteStageRenderer.ComputeAspectFittedRect(
                new float2(0.0f, 0.0f),
                displaySize,
                _project.Settings.BaseWidth,
                _project.Settings.BaseHeight);
            LastStageMin = stageMin;
            LastStageMax = stageMax;

            var dl = ImGui.GetWindowDrawList();

            if (_screen == MutePlayerScreen.Title)
            {
                DrawTitleScreen(dl, stageMin, stageMax);
            }
            else if (_screen == MutePlayerScreen.Credits)
            {
                DrawCreditsScreen(dl, stageMin, stageMax, now);
            }
            else
            {
                DrawPlayingScreen(dl, stageMin, stageMax, now);
            }

            DrawActiveOverlay(dl, stageMin, stageMax, now);
            DrawToastIfActive(dl, stageMin, stageMax, now);
        }
        ImGui.End();

        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
    }

    private void DrawTitleScreen(ImDrawListPtr dl, float2 stageMin, float2 stageMax)
    {
        _lastTitleButtonRects.Clear();
        _lastHudButtonRects.Clear();
        _promptRenderer.ResetChoiceSelection();

        float stageW = MathF.Max(1.0f, stageMax.X - stageMin.X);
        float stageH = MathF.Max(1.0f, stageMax.Y - stageMin.Y);
        float scaleY = stageH / MuteDialogueStyle.VirtualHeight;

        dl.PushClipRect(stageMin, stageMax, true);

        // Cover art (`player.titleBackground` -> `assets/ui/title_bg` -> stylized fallback)
        if (!string.IsNullOrEmpty(_skin.TitleBackgroundPath) &&
            _renderer.TryGetOrLoadTexture(_skin.TitleBackgroundPath, out var bgTex))
        {
            dl.AddImage(bgTex.TextureRef, stageMin, stageMax, new float2(0, 0), new float2(1, 1), MuteStageTheme.PackCol(255, 255, 255, 255));
            dl.AddRectFilled(stageMin, stageMax, MuteStageTheme.PackCol(8, 10, 16, 110));
        }
        else
        {
            dl.AddRectFilled(stageMin, stageMax, MuteStageTheme.PackCol(16, 20, 30, 255));
            dl.AddRectFilled(
                new float2(stageMin.X, stageMin.Y + stageH * 0.58f),
                stageMax,
                MuteStageTheme.PackCol(10, 12, 18, 180));
        }

        MuteFontFamily stageFonts = MuteStageRenderer.ResolveStageFontFamily(_renderer, _renderer.StageDialogueFont);
        ImFontPtr titleFont = !stageFonts.Regular.IsNull() ? stageFonts.Regular : ImGui.GetFont();

        // Game Title & Author Banner
        string title = string.IsNullOrWhiteSpace(_project.Settings.Title) ? "Untitled Visual Novel" : _project.Settings.Title;
        float titleFontSize = Math.Clamp(MathF.Round(46.0f * scaleY), 22.0f, 76.0f);
        ImGui.PushFont(titleFont, titleFontSize);
        float2 titleSize = ImGui.CalcTextSize(title);
        float titleX = MathF.Round(stageMin.X + (stageW - titleSize.X) * 0.5f);
        float titleY = MathF.Round(stageMin.Y + stageH * 0.18f);
        dl.AddText(titleFont, titleFontSize, new float2(titleX + 2.0f, titleY + 2.0f), MuteStageTheme.PackCol(0, 0, 0, 180), title);
        dl.AddText(titleFont, titleFontSize, new float2(titleX, titleY), _skin.StageStyle.NameplateTextColor, title);
        ImGui.PopFont();

        if (!string.IsNullOrWhiteSpace(_project.Settings.Author))
        {
            float authorFontSize = Math.Clamp(MathF.Round(18.0f * scaleY), 12.0f, 28.0f);
            ImGui.PushFont(titleFont, authorFontSize);
            string authorLine = _project.Settings.Author;
            float2 authorSize = ImGui.CalcTextSize(authorLine);
            dl.AddText(
                titleFont,
                authorFontSize,
                new float2(MathF.Round(stageMin.X + (stageW - authorSize.X) * 0.5f), MathF.Round(titleY + titleSize.Y + 8.0f * scaleY)),
                MuteStageTheme.PackCol(205, 214, 230, 215),
                authorLine);
            ImGui.PopFont();
        }

        // Title Menu Buttons (only interactive when no overlay is open)
        bool hasAnySave = GetSlotSummaries().Count > 0;
        bool hasDefaultCredits = _project.CreditsKeys.Contains("credits");
        var menuList = new List<(string Id, string Label, bool Enabled, Action OnClick)>(6)
        {
            ("Start", "Start", true, StartNewGame),
            ("Continue", "Continue", hasAnySave, () => ContinueMostRecentSave()),
            ("Load", "Load", true, () => OpenOverlay(MutePlayerOverlay.LoadGrid)),
            ("Preferences", "Preferences", true, () => OpenOverlay(MutePlayerOverlay.Preferences))
        };
        if (hasDefaultCredits)
        {
            menuList.Add(("Credits", "Credits", true, () => StartTitleCredits()));
        }
        menuList.Add(("Quit", "Quit", true, () => _isQuitRequested = true));
        var menuItems = menuList.ToArray();

        float btnFontSize = Math.Clamp(MathF.Round(21.0f * scaleY), 13.0f, 32.0f);
        float maxBtnW = MathF.Max(1.0f, stageW * 0.65f);
        float minBtnW = MathF.Min(160.0f, maxBtnW);
        float btnW = Math.Clamp(MathF.Round(260.0f * scaleY), minBtnW, maxBtnW);
        float btnH = Math.Clamp(MathF.Round(42.0f * scaleY), 28.0f, 64.0f);
        float btnGap = Math.Clamp(MathF.Round(10.0f * scaleY), 6.0f, 16.0f);
        float totalMenuH = menuItems.Length * btnH + (menuItems.Length - 1) * btnGap;
        float menuStartX = MathF.Round(stageMin.X + (stageW - btnW) * 0.5f);
        float menuStartY = MathF.Round(MathF.Max(titleY + titleSize.Y + 42.0f * scaleY, stageMax.Y - totalMenuH - stageH * 0.12f));

        ImGui.PushFont(titleFont, btnFontSize);
        for (int i = 0; i < menuItems.Length; i++)
        {
            var item = menuItems[i];
            float y = MathF.Round(menuStartY + i * (btnH + btnGap));
            float2 bMin = new(menuStartX, y);
            float2 bMax = new(menuStartX + btnW, y + btnH);
            _lastTitleButtonRects[item.Id] = (bMin, bMax);

            bool clicked = false;
            bool hovered = false;
            if (_overlay == MutePlayerOverlay.None && item.Enabled)
            {
                ImGui.SetCursorScreenPos(bMin);
                clicked = ImGui.InvisibleButton($"##TitleBtn_{item.Id}", new float2(btnW, btnH));
                hovered = ImGui.IsItemHovered();
            }

            uint bgCol = !item.Enabled
                ? MuteStageTheme.PackCol(18, 20, 26, 150)
                : (hovered ? MuteStageTheme.PackCol(40, 56, 86, 240) : _skin.StageStyle.DialogueBoxBgColor);
            uint borderCol = !item.Enabled
                ? MuteStageTheme.PackCol(75, 80, 92, 140)
                : (hovered ? _skin.StageStyle.AccentColor : _skin.StageStyle.DialogueBoxBorderColor);
            uint textCol = !item.Enabled
                ? MuteStageTheme.PackCol(130, 136, 148, 175)
                : (hovered ? _skin.StageStyle.NameplateTextColor : _skin.StageStyle.DialogueTextColor);

            dl.AddRectFilled(bMin, bMax, bgCol, 5.0f);
            dl.AddRect(bMin, bMax, borderCol, 5.0f, ImDrawFlags.None, hovered ? 1.8f : 1.1f);
            float2 lblSz = ImGui.CalcTextSize(item.Label);
            dl.AddText(
                titleFont,
                btnFontSize,
                new float2(MathF.Round(bMin.X + (btnW - lblSz.X) * 0.5f), MathF.Round(bMin.Y + (btnH - lblSz.Y) * 0.5f)),
                textCol,
                item.Label);

            if (clicked)
            {
                _suppressStageClickUntilMouseUp = true;
                item.OnClick();
            }
        }
        ImGui.PopFont();

        dl.PopClipRect();
    }

    private void DrawCreditsScreen(ImDrawListPtr dl, float2 stageMin, float2 stageMax, double now)
    {
        _lastTitleButtonRects.Clear();
        _lastHudButtonRects.Clear();
        _lastHudStripMin = default;
        _lastHudStripMax = default;

        MuteFontFamily stageFonts = MuteStageRenderer.ResolveStageFontFamily(_renderer, _renderer.StageDialogueFont);
        bool clickedToSkip = _creditsOverlay.Draw(
            dl,
            stageMin,
            stageMax,
            now,
            _project,
            _renderer,
            stageFonts,
            _skin.StageStyle,
            allowClickSkip: _overlay == MutePlayerOverlay.None && !_suppressStageClickUntilMouseUp);

        if (clickedToSkip)
        {
            _creditsOverlay.Skip();
            CompleteActiveCredits();
        }
    }

    private void DrawPlayingScreen(ImDrawListPtr dl, float2 stageMin, float2 stageMax, double now)
    {
        _lastTitleButtonRects.Clear();
        _lastHudButtonRects.Clear();

        if (_livePlayer.IsWaitingForInteractivePrompt)
            _isUiHidden = false;

        float stageW = MathF.Max(1.0f, stageMax.X - stageMin.X);
        float stageH = MathF.Max(1.0f, stageMax.Y - stageMin.Y);

        ImFontPtr stageFont = !_renderer.StageDialogueFont.IsNull()
            ? _renderer.StageDialogueFont
            : ImGui.GetFont();

        // 1. Render stage background, sprites, transitions, and dialogue box directly at NATIVE resolution!
        bool showDialogue = !_isUiHidden && MuteStageRenderer.ShouldShowDialogueUi(_livePlayer.CurrentStage, _livePlayer, isPlayLive: true);
        _stageRenderer.DrawStageContent(
            dl,
            stageMin,
            stageMax,
            stageFont,
            now,
            _project,
            _livePlayer.CurrentStage,
            _livePlayer,
            isPlayLive: true,
            renderDialogueInTarget: showDialogue,
            renderer: _renderer,
            style: _skin.StageStyle);

        // 2. Render Compact Bottom-Right Quick HUD FIRST so its buttons strictly consume pointer clicks (ZERO click-bleed!)
        if (!_isUiHidden && _overlay == MutePlayerOverlay.None)
        {
            DrawQuickHudStrip(dl, stageMin, stageMax);
        }
        else
        {
            _lastHudStripMin = default;
            _lastHudStripMax = default;
        }

        // 3. Render Choice / Text Input overlays via shared MuteStagePromptRenderer
        if (_screen == MutePlayerScreen.Playing && !_isUiHidden && _overlay == MutePlayerOverlay.None)
        {
            float hudReserveH = _lastHudStripMax.Y > _lastHudStripMin.Y
                ? MathF.Max(0.0f, stageMax.Y - _lastHudStripMin.Y + 4.0f)
                : 0.0f;
            float2 promptBoundsMax = new(stageMax.X, MathF.Max(stageMin.Y + 32.0f, stageMax.Y - (showDialogue ? 0.0f : hudReserveH)));

            dl.PushClipRect(stageMin, stageMax, true);
            if (_livePlayer.WaitingForChoiceInput)
                SyncChoicePromptGraceTracking(now);

            if (_promptRenderer.UpdateAndDrawChoiceOverlay(
                    dl,
                    _stageRenderer,
                    stageMin,
                    stageMax,
                    stageMin,
                    promptBoundsMax,
                    referenceResolutionHeight: stageH,
                    currentTimeSeconds: now,
                    _livePlayer.CurrentStage,
                    _livePlayer,
                    isPlayLive: true,
                    dialogueUiVisible: showDialogue,
                    _renderer,
                    _skin.StageStyle,
                    idx =>
                    {
                        _consumedClickThisFrame = true;
                        _suppressStageClickUntilMouseUp = true;
                        SubmitLiveChoice(idx);
                    },
                    blockClickOnOpenFrame: false,
                    widgetIdPrefix: "##PlayerChoiceCard_"))
            {
                _consumedClickThisFrame = true;
                _suppressStageClickUntilMouseUp = true;
            }

            if (_screen == MutePlayerScreen.Playing &&
                _promptRenderer.UpdateAndDrawLiveTextInputOverlay(
                    dl,
                    stageMin,
                    stageMax,
                    stageMin,
                    promptBoundsMax,
                    referenceResolutionHeight: stageH,
                    _livePlayer.CurrentStage,
                    _livePlayer,
                    isPlayLive: true,
                    dialogueUiVisible: showDialogue,
                    _renderer,
                    _skin.StageStyle,
                    raw =>
                    {
                        _consumedClickThisFrame = true;
                        _suppressStageClickUntilMouseUp = true;
                        SubmitLiveTextInput(raw);
                    },
                    widgetIdPrefix: "##PlayerStage"))
            {
                _consumedClickThisFrame = true;
                _suppressStageClickUntilMouseUp = true;
            }
            dl.PopClipRect();
        }

        // 4. Right-click opens Pause Drawer; Scroll Up/Down performs Rollback/Roll-Forward; Left-click advances
        if (_screen == MutePlayerScreen.Playing && _overlay == MutePlayerOverlay.None)
        {
            var io = ImGui.GetIO();
            float2 mp = io.MousePos;
            bool insideStage = mp.X >= stageMin.X && mp.X <= stageMax.X &&
                               mp.Y >= stageMin.Y && mp.Y <= stageMax.Y;
            bool insideHud = !_isUiHidden &&
                             _lastHudStripMax.X > _lastHudStripMin.X &&
                             mp.X >= _lastHudStripMin.X && mp.X <= _lastHudStripMax.X &&
                             mp.Y >= _lastHudStripMin.Y && mp.Y <= _lastHudStripMax.Y;

            if (insideStage)
            {
                // Mouse wheel Rollback / Roll-Forward works anywhere over the stage (even if cursor rests on quick HUD)
                if (MathF.Abs(io.MouseWheel) > 0.1f)
                {
                    if (io.MouseWheel > 0.1f)
                    {
                        PerformRollback();
                        return;
                    }
                    if (io.MouseWheel < -0.1f)
                    {
                        PerformRollForward(allowAdvanceIfAtHead: true);
                        return;
                    }
                }
            }

            if (insideStage && !insideHud && !_consumedClickThisFrame)
            {
                // Right-click opens Pause Drawer (or unhides UI if hidden)
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                {
                    if (_isUiHidden)
                        _isUiHidden = false;
                    else
                        OpenOverlay(MutePlayerOverlay.PauseMenu);
                    return;
                }

                // Left-click on stage advances (strictly gated against HUD, prompts, and click-suppression)
                bool blockedByPrompt = _livePlayer.IsWaitingForInteractivePrompt;
                if (!blockedByPrompt &&
                    !_suppressStageClickUntilMouseUp &&
                    ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                {
                    if (_isUiHidden)
                    {
                        _isUiHidden = false;
                        _suppressStageClickUntilMouseUp = true;
                    }
                    else
                    {
                        AdvanceDialogue();
                    }
                }
            }
        }

        // Subtle status indicator for Auto / Skip when active
        if (_screen == MutePlayerScreen.Playing && !_isUiHidden && _overlay == MutePlayerOverlay.None && (_livePlayer.AutoReadEnabled || _isSkipToggled || IsCtrlKeyHeld()))
        {
            string badge = (_isSkipToggled || IsCtrlKeyHeld()) ? "SKIP >>" : "AUTO";
            float2 sz = ImGui.CalcTextSize(badge);
            float2 bMin = new(stageMax.X - sz.X - 24.0f, stageMin.Y + 10.0f);
            float2 bMax = new(stageMax.X - 10.0f, stageMin.Y + sz.Y + 18.0f);
            dl.AddRectFilled(bMin, bMax, MuteStageTheme.PackCol(24, 30, 42, 220), 4.0f);
            dl.AddRect(bMin, bMax, _skin.StageStyle.AccentColor, 4.0f);
            dl.AddText(new float2(bMin.X + 7.0f, bMin.Y + 4.0f), _skin.StageStyle.NameplateTextColor, badge);
        }
    }

    private void DrawQuickHudStrip(ImDrawListPtr dl, float2 stageMin, float2 stageMax)
    {
        float stageH = MathF.Max(1.0f, stageMax.Y - stageMin.Y);
        float scaleY = stageH / MuteDialogueStyle.VirtualHeight;
        float padX = MathF.Max(5.0f, MathF.Round(7.0f * scaleY));
        float btnH = MathF.Max(18.0f, MathF.Round(22.0f * scaleY));
        float gap = MathF.Max(3.0f, MathF.Round(4.0f * scaleY));

        Span<float> widths = stackalloc float[QuickHudItems.Length];
        float totalW = 0.0f;
        for (int i = 0; i < QuickHudItems.Length; i++)
        {
            widths[i] = MathF.Ceiling(ImGui.CalcTextSize(QuickHudItems[i].Label).X + padX * 2.0f);
            totalW += widths[i] + (i + 1 < QuickHudItems.Length ? gap : 0.0f);
        }

        float marginRight = MathF.Max(8.0f, MathF.Round(12.0f * scaleY));
        float marginBottom = MathF.Max(4.0f, MathF.Round(6.0f * scaleY));
        float startX = MathF.Round(MathF.Max(stageMin.X + 6.0f, stageMax.X - marginRight - totalW));
        float startY = MathF.Round(stageMax.Y - marginBottom - btnH);

        _lastHudStripMin = new float2(startX - 4.0f, startY - 3.0f);
        _lastHudStripMax = new float2(startX + totalW + 4.0f, startY + btnH + 3.0f);

        float curX = startX;
        float textH = ImGui.GetTextLineHeight();
        for (int i = 0; i < QuickHudItems.Length; i++)
        {
            var item = QuickHudItems[i];
            bool active = i switch
            {
                2 => _livePlayer.AutoReadEnabled,
                3 => _isSkipToggled,
                _ => false
            };
            bool enabled = i switch
            {
                0 => _livePlayer.CanRollback,
                6 => _hasQuickSave,
                _ => true
            };

            float bw = widths[i];
            float2 bMin = new(curX, startY);
            float2 bMax = new(curX + bw, startY + btnH);
            _lastHudButtonRects[item.Id] = (bMin, bMax);

            ImGui.SetCursorScreenPos(bMin);
            bool clicked = ImGui.InvisibleButton(item.ButtonId, new float2(bw, btnH));
            bool hovered = ImGui.IsItemHovered();

            uint bgCol = active
                ? MuteStageTheme.PackCol(48, 72, 112, 238)
                : (hovered && enabled
                    ? MuteStageTheme.PackCol(34, 44, 64, 230)
                    : MuteStageTheme.PackCol(16, 19, 28, 200));
            uint borderCol = active || (hovered && enabled)
                ? _skin.StageStyle.AccentColor
                : MuteStageTheme.PackCol(85, 96, 118, 170);
            uint txtCol = !enabled
                ? MuteStageTheme.PackCol(120, 126, 140, 165)
                : (active || hovered ? _skin.StageStyle.NameplateTextColor : MuteStageTheme.PackCol(215, 222, 235, 235));

            dl.AddRectFilled(bMin, bMax, bgCol, 3.5f);
            dl.AddRect(bMin, bMax, borderCol, 3.5f);
            dl.AddText(
                new float2(MathF.Round(bMin.X + padX), MathF.Round(bMin.Y + (btnH - textH) * 0.5f)),
                txtCol,
                item.Label);

            if (clicked && enabled)
            {
                _consumedClickThisFrame = true;
                _suppressStageClickUntilMouseUp = true;
                ExecuteQuickHudAction(i);
            }

            curX += bw + gap;
        }
    }

    private void ExecuteQuickHudAction(int index)
    {
        switch (index)
        {
            case 0:
                PerformRollback();
                break;
            case 1:
                OpenOverlay(MutePlayerOverlay.Backlog);
                break;
            case 2:
                _livePlayer.AutoReadEnabled = !_livePlayer.AutoReadEnabled;
                if (_livePlayer.AutoReadEnabled) _isSkipToggled = false;
                break;
            case 3:
                _isSkipToggled = !_isSkipToggled;
                if (_isSkipToggled) _livePlayer.AutoReadEnabled = false;
                break;
            case 4:
                OpenOverlay(MutePlayerOverlay.SaveGrid);
                break;
            case 5:
                QuickSave();
                break;
            case 6:
                QuickLoad();
                break;
            case 7:
                OpenOverlay(MutePlayerOverlay.Preferences);
                break;
        }
    }

    private void DrawActiveOverlay(ImDrawListPtr dl, float2 stageMin, float2 stageMax, double now)
    {
        switch (_overlay)
        {
            case MutePlayerOverlay.Backlog:
            {
                MuteFontFamily stageFonts = MuteStageRenderer.ResolveStageFontFamily(_renderer, _renderer.StageDialogueFont);
                bool closed = _backlogOverlay.Draw(dl, stageMin, stageMax, now, _livePlayer, stageFonts, _skin.StageStyle);
                if (closed)
                {
                    CloseOverlay();
                    _suppressStageClickUntilMouseUp = true;
                }
                break;
            }

            case MutePlayerOverlay.PauseMenu:
                DrawPauseDrawerOverlay(dl, stageMin, stageMax);
                break;

            case MutePlayerOverlay.SaveGrid:
                DrawSaveLoadGridOverlay(dl, stageMin, stageMax, isSaveMode: true);
                break;

            case MutePlayerOverlay.LoadGrid:
                DrawSaveLoadGridOverlay(dl, stageMin, stageMax, isSaveMode: false);
                break;

            case MutePlayerOverlay.Preferences:
                DrawPreferencesOverlay(dl, stageMin, stageMax);
                break;
        }
    }

    private void DrawPauseDrawerOverlay(ImDrawListPtr dl, float2 stageMin, float2 stageMax)
    {
        dl.AddRectFilled(stageMin, stageMax, MuteStageTheme.PackCol(6, 8, 12, 185));

        float stageW = stageMax.X - stageMin.X;
        float stageH = stageMax.Y - stageMin.Y;
        float maxPauseW = MathF.Max(140.0f, MathF.Min(320.0f, stageW - 16.0f));
        float minPauseW = MathF.Min(220.0f, maxPauseW);
        float cardW = Math.Clamp(stageW * 0.30f, minPauseW, maxPauseW);
        float btnH = 34.0f;
        float gap = 8.0f;
        (string Label, Action OnClick)[] actions =
        [
            ("Resume", CloseOverlay),
            ("Save", () => OpenOverlay(MutePlayerOverlay.SaveGrid)),
            ("Load", () => OpenOverlay(MutePlayerOverlay.LoadGrid)),
            ("Preferences", () => OpenOverlay(MutePlayerOverlay.Preferences)),
            ("Title Screen", ReturnToTitle),
            ("Quit", () => _isQuitRequested = true)
        ];

        float cardH = 54.0f + actions.Length * btnH + (actions.Length - 1) * gap + 18.0f;
        float2 cMin = new(MathF.Round(stageMin.X + (stageW - cardW) * 0.5f), MathF.Round(stageMin.Y + (stageH - cardH) * 0.5f));
        float2 cMax = new(cMin.X + cardW, cMin.Y + cardH);

        dl.AddRectFilled(cMin, cMax, MuteStageTheme.PackCol(18, 22, 32, 248), 6.0f);
        dl.AddRect(cMin, cMax, _skin.StageStyle.AccentColor, 6.0f, ImDrawFlags.None, 1.4f);

        const string heading = "PAUSED";
        float2 hSz = ImGui.CalcTextSize(heading);
        dl.AddText(new float2(MathF.Round(cMin.X + (cardW - hSz.X) * 0.5f), cMin.Y + 14.0f), _skin.StageStyle.NameplateTextColor, heading);

        float curY = cMin.Y + 46.0f;
        float btnW = cardW - 32.0f;
        for (int i = 0; i < actions.Length; i++)
        {
            ImGui.SetCursorScreenPos(new float2(cMin.X + 16.0f, curY));
            if (ImGui.Button($"{actions[i].Label}##PauseBtn_{i}", new float2(btnW, btnH)))
            {
                _suppressStageClickUntilMouseUp = true;
                actions[i].OnClick();
                break;
            }
            curY += btnH + gap;
        }
    }

    private void DrawSaveLoadGridOverlay(ImDrawListPtr dl, float2 stageMin, float2 stageMax, bool isSaveMode)
    {
        dl.AddRectFilled(stageMin, stageMax, MuteStageTheme.PackCol(6, 8, 14, 210));

        float stageW = stageMax.X - stageMin.X;
        float stageH = stageMax.Y - stageMin.Y;
        float marginX = Math.Clamp(stageW * 0.08f, 16.0f, 72.0f);
        float marginY = Math.Clamp(stageH * 0.08f, 14.0f, 52.0f);
        float2 pMin = new(MathF.Round(stageMin.X + marginX), MathF.Round(stageMin.Y + marginY));
        float2 pMax = new(MathF.Round(stageMax.X - marginX), MathF.Round(stageMax.Y - marginY));
        float panelW = MathF.Max(260.0f, pMax.X - pMin.X);
        float panelH = MathF.Max(200.0f, pMax.Y - pMin.Y);

        dl.AddRectFilled(pMin, pMax, MuteStageTheme.PackCol(18, 21, 30, 248), 6.0f);
        dl.AddRect(pMin, pMax, _skin.StageStyle.DialogueBoxBorderColor, 6.0f, ImDrawFlags.None, 1.3f);

        string header = isSaveMode ? "SAVE GAME" : "LOAD GAME";
        dl.AddText(new float2(pMin.X + 16.0f, pMin.Y + 12.0f), _skin.StageStyle.NameplateTextColor, header);

        ImGui.SetCursorScreenPos(new float2(pMax.X - 88.0f, pMin.Y + 8.0f));
        if (ImGui.Button("Close##SaveLoadClose", new float2(74.0f, 24.0f)))
        {
            _suppressStageClickUntilMouseUp = true;
            CloseOverlay();
            return;
        }

        var summaries = GetSlotSummaries();
        var summaryMap = new Dictionary<string, MuteSaveSlotSummary>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < summaries.Count; i++)
            summaryMap[summaries[i].SlotId] = summaries[i];

        float innerX = pMin.X + 16.0f;
        float innerW = panelW - 32.0f;
        float curY = pMin.Y + 44.0f;

        // Quick / Auto summary bar
        float specialW = MathF.Floor((innerW - 10.0f) * 0.5f);
        const float specialH = 38.0f;
        string[] specialIds = [MuteSaveStore.QuickSlotId, MuteSaveStore.AutoSlotId];
        for (int s = 0; s < specialIds.Length; s++)
        {
            string sid = specialIds[s];
            float sx = innerX + s * (specialW + 10.0f);
            bool exists = summaryMap.TryGetValue(sid, out var sum);
            string lbl = exists
                ? $"{FormatSlotDisplayName(sid)} — {sum.SavedAtUtc.ToLocalTime():MM/dd HH:mm} | {MuteStageRenderer.TruncateTextWithEllipsis(sum.Caption, specialW - 140.0f, out _)}"
                : $"{FormatSlotDisplayName(sid)} — (Empty)";

            ImGui.SetCursorScreenPos(new float2(sx, curY));
            if (ImGui.Button($"{lbl}##SpecialSlot_{sid}", new float2(specialW, specialH)))
            {
                _suppressStageClickUntilMouseUp = true;
                if (isSaveMode && sid == MuteSaveStore.QuickSlotId)
                    RequestSaveToSlotWithOverwriteGuard(sid);
                else if (!isSaveMode && exists)
                    LoadFromSlot(sid);
            }
        }

        curY += specialH + 14.0f;

        // Numbered slots grid (2 columns x 4 rows = 8 slots)
        const int cols = 2;
        const int rows = NumberedSlotCount / cols;
        const float cellGap = 10.0f;
        float cellW = MathF.Floor((innerW - cellGap * (cols - 1)) / cols);
        float availGridH = MathF.Max(110.0f, pMax.Y - curY - (_pendingOverwriteSlotId != null ? 54.0f : 16.0f));
        float cellH = MathF.Max(34.0f, MathF.Floor((availGridH - cellGap * (rows - 1)) / rows));

        for (int i = 0; i < NumberedSlotCount; i++)
        {
            string slotId = $"slot_{i + 1}";
            int r = i / cols;
            int c = i % cols;
            float cx = innerX + c * (cellW + cellGap);
            float cy = curY + r * (cellH + cellGap);

            bool exists = summaryMap.TryGetValue(slotId, out var sum);
            string slotTitle = exists
                ? $"Slot {i + 1}  •  {sum.SavedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}\n{MuteStageRenderer.TruncateTextWithEllipsis(sum.Caption, cellW - 20.0f, out _)}"
                : $"Slot {i + 1}\n(Empty)";

            ImGui.SetCursorScreenPos(new float2(cx, cy));
            if (ImGui.Button($"{slotTitle}##GridSlot_{slotId}", new float2(cellW, cellH)))
            {
                _suppressStageClickUntilMouseUp = true;
                if (isSaveMode)
                    RequestSaveToSlotWithOverwriteGuard(slotId);
                else if (exists)
                    LoadFromSlot(slotId);
            }
        }

        // Inline overwrite confirmation strip
        if (isSaveMode && !string.IsNullOrEmpty(_pendingOverwriteSlotId))
        {
            float barY = pMax.Y - 44.0f;
            float2 bMin = new(innerX, barY);
            float2 bMax = new(innerX + innerW, barY + 32.0f);
            dl.AddRectFilled(bMin, bMax, MuteStageTheme.PackCol(46, 30, 22, 240), 4.0f);
            dl.AddRect(bMin, bMax, _skin.StageStyle.AccentColor, 4.0f);
            dl.AddText(new float2(bMin.X + 10.0f, bMin.Y + 8.0f), _skin.StageStyle.NameplateTextColor, $"Overwrite {FormatSlotDisplayName(_pendingOverwriteSlotId)}?");

            ImGui.SetCursorScreenPos(new float2(bMax.X - 186.0f, barY + 4.0f));
            if (ImGui.Button("Confirm Overwrite##ConfirmOverwriteBtn", new float2(116.0f, 24.0f)))
            {
                _suppressStageClickUntilMouseUp = true;
                ConfirmPendingOverwrite();
            }
            ImGui.SameLine(0.0f, 6.0f);
            if (ImGui.Button("Cancel##CancelOverwriteBtn", new float2(60.0f, 24.0f)))
            {
                _suppressStageClickUntilMouseUp = true;
                CancelPendingOverwrite();
            }
        }
    }

    private void DrawPreferencesOverlay(ImDrawListPtr dl, float2 stageMin, float2 stageMax)
    {
        dl.AddRectFilled(stageMin, stageMax, MuteStageTheme.PackCol(6, 8, 14, 210));

        float stageW = stageMax.X - stageMin.X;
        float stageH = stageMax.Y - stageMin.Y;
        float maxPrefsW = MathF.Max(180.0f, MathF.Min(520.0f, stageW - 16.0f));
        float minPrefsW = MathF.Min(300.0f, maxPrefsW);
        float cardW = Math.Clamp(stageW * 0.56f, minPrefsW, maxPrefsW);
        const float cardH = 310.0f;
        float2 pMin = new(MathF.Round(stageMin.X + (stageW - cardW) * 0.5f), MathF.Round(stageMin.Y + (stageH - cardH) * 0.5f));
        float2 pMax = new(pMin.X + cardW, pMin.Y + cardH);

        dl.AddRectFilled(pMin, pMax, MuteStageTheme.PackCol(18, 21, 30, 248), 6.0f);
        dl.AddRect(pMin, pMax, _skin.StageStyle.AccentColor, 6.0f, ImDrawFlags.None, 1.3f);

        dl.AddText(new float2(pMin.X + 18.0f, pMin.Y + 14.0f), _skin.StageStyle.NameplateTextColor, "PREFERENCES");

        ImGui.SetCursorScreenPos(new float2(pMax.X - 88.0f, pMin.Y + 10.0f));
        if (ImGui.Button("Close##PrefsCloseBtn", new float2(74.0f, 24.0f)))
        {
            _suppressStageClickUntilMouseUp = true;
            CloseOverlay();
            return;
        }

        bool saveImmediately = false;
        float contentX = pMin.X + 20.0f;
        float sliderW = cardW - 40.0f;
        float curY = pMin.Y + 52.0f;

        // 1. Master Volume (apply live on drag; write to disk only on edit release or overlay close)
        float volPct = _preferences.MasterVolume * 100.0f;
        ImGui.SetCursorScreenPos(new float2(contentX, curY));
        ImGui.Text("Master Volume"u8);
        curY += 20.0f;
        ImGui.SetCursorScreenPos(new float2(contentX, curY));
        ImGui.SetNextItemWidth(sliderW);
        if (ImGui.SliderFloat("##PrefsMasterVolume"u8, ref volPct, 0.0f, 100.0f, "%.0f%%"u8))
        {
            _preferences.MasterVolume = Math.Clamp(volPct / 100.0f, 0.0f, 1.0f);
            if (_preferences.MasterVolume > 0.005f) _preferences.IsMuted = false;
            _preferences.ApplyToAudio(_audio);
            _prefsDirtyPendingSave = true;
        }
        if (ImGui.IsItemDeactivatedAfterEdit())
            saveImmediately = true;
        curY += 32.0f;

        // 2. Text Speed
        float textSpeed = (float)_preferences.TextSpeedCharsPerSecond;
        ImGui.SetCursorScreenPos(new float2(contentX, curY));
        ImGui.Text("Text Speed (chars/sec)"u8);
        curY += 20.0f;
        ImGui.SetCursorScreenPos(new float2(contentX, curY));
        ImGui.SetNextItemWidth(sliderW);
        if (ImGui.SliderFloat("##PrefsTextSpeed"u8, ref textSpeed, 10.0f, 200.0f, "%.0f cps"u8))
        {
            _preferences.TextSpeedCharsPerSecond = textSpeed;
            _preferences.ApplyToLivePlayer(_livePlayer);
            _prefsDirtyPendingSave = true;
        }
        if (ImGui.IsItemDeactivatedAfterEdit())
            saveImmediately = true;
        curY += 32.0f;

        // 3. Auto-Read Delay
        float autoDelay = (float)_preferences.AutoReadDelaySeconds;
        ImGui.SetCursorScreenPos(new float2(contentX, curY));
        ImGui.Text("Auto-Read Delay (seconds)"u8);
        curY += 20.0f;
        ImGui.SetCursorScreenPos(new float2(contentX, curY));
        ImGui.SetNextItemWidth(sliderW);
        if (ImGui.SliderFloat("##PrefsAutoDelay"u8, ref autoDelay, 0.2f, 10.0f, "%.1f s"u8))
        {
            _preferences.AutoReadDelaySeconds = autoDelay;
            _preferences.ApplyToLivePlayer(_livePlayer);
            _prefsDirtyPendingSave = true;
        }
        if (ImGui.IsItemDeactivatedAfterEdit())
            saveImmediately = true;
        curY += 34.0f;

        // 4. Skip Unseen Text
        bool skipUnseen = _preferences.SkipUnseenText;
        ImGui.SetCursorScreenPos(new float2(contentX, curY));
        if (ImGui.Checkbox("Skip Unseen Text##PrefsSkipUnseen"u8, ref skipUnseen))
        {
            _preferences.SkipUnseenText = skipUnseen;
            _preferences.ApplyToLivePlayer(_livePlayer);
            saveImmediately = true;
        }
        curY += 30.0f;

        // 5. Fullscreen
        bool fs = _isFullscreen;
        ImGui.SetCursorScreenPos(new float2(contentX, curY));
        if (ImGui.Checkbox("Borderless Fullscreen (F11 / Alt+Enter)##PrefsFullscreen"u8, ref fs))
        {
            SetFullscreen(fs);
            _prefsDirtyPendingSave = false;
            saveImmediately = false;
        }

        if (saveImmediately)
        {
            _prefsDirtyPendingSave = false;
            TrySavePreferences();
        }
    }

    private void DrawToastIfActive(ImDrawListPtr dl, float2 stageMin, float2 stageMax, double now)
    {
        if (string.IsNullOrEmpty(_lastToastMessage) || now >= _toastExpiresAtSeconds)
            return;

        double remaining = _toastExpiresAtSeconds - now;
        float alpha01 = remaining < 0.45 ? (float)Math.Clamp(remaining / 0.45, 0.0, 1.0) : 1.0f;
        byte bgAlpha = (byte)Math.Clamp(alpha01 * 230.0f, 0.0f, 230.0f);
        byte fgAlpha = (byte)Math.Clamp(alpha01 * 255.0f, 0.0f, 255.0f);

        float2 sz = ImGui.CalcTextSize(_lastToastMessage);
        float cx = (stageMin.X + stageMax.X) * 0.5f;
        float topY = stageMin.Y + 14.0f;
        float2 bMin = new(MathF.Round(cx - sz.X * 0.5f - 14.0f), MathF.Round(topY));
        float2 bMax = new(MathF.Round(cx + sz.X * 0.5f + 14.0f), MathF.Round(topY + sz.Y + 10.0f));
        dl.AddRectFilled(bMin, bMax, MuteStageTheme.PackCol(18, 24, 36, bgAlpha), 5.0f);
        dl.AddRect(bMin, bMax, MuteStageTheme.PackCol(235, 195, 95, fgAlpha), 5.0f);
        dl.AddText(new float2(MathF.Round(cx - sz.X * 0.5f), MathF.Round(topY + 5.0f)), MuteStageTheme.PackCol(250, 235, 185, fgAlpha), _lastToastMessage);
    }

    private void AdvanceDialogue()
    {
        if (_screen != MutePlayerScreen.Playing || !_livePlayer.IsActive || _livePlayer.IsWaitingForInteractivePrompt)
            return;

        _isSkipToggled = false;
        _livePlayer.AdvanceOrSkip();
        if (_livePlayer.IsWaitingForInteractivePrompt)
            _isUiHidden = false;
        SyncChoicePromptGraceTracking(GetNowSeconds());
        TryEnterStoryCreditsIfPending();
        HandleEndOfScriptIfFinished();
        if (_screen == MutePlayerScreen.Playing)
            SyncPlayingAudio();
    }

    private void PerformRollback()
    {
        if (_screen != MutePlayerScreen.Playing || !_livePlayer.IsActive)
            return;

        _isSkipToggled = false;
        _livePlayer.AutoReadEnabled = false;
        _isUiHidden = false;
        if (_livePlayer.TryRollback())
        {
            ResetLiveTextInputDraft();
            SyncChoicePromptGraceTracking(GetNowSeconds());
            SyncPlayingAudio();
        }
    }

    private void PerformRollForward(bool allowAdvanceIfAtHead)
    {
        if (_screen != MutePlayerScreen.Playing || !_livePlayer.IsActive)
            return;

        _isSkipToggled = false;
        _isUiHidden = false;
        if (_livePlayer.TryRollForward())
        {
            ResetLiveTextInputDraft();
            SyncChoicePromptGraceTracking(GetNowSeconds());
            SyncPlayingAudio();
            return;
        }

        if (allowAdvanceIfAtHead && !_isUiHidden && !_livePlayer.IsWaitingForInteractivePrompt)
        {
            AdvanceDialogue();
        }
    }

    private void SubmitLiveChoice(int choiceIndex)
    {
        if (_screen != MutePlayerScreen.Playing || !_livePlayer.WaitingForChoiceInput)
            return;

        if (_livePlayer.SubmitChoiceInput(choiceIndex))
        {
            _wasWaitingForChoice = false;
            _promptRenderer.ResetChoiceSelection();
            if (_livePlayer.IsWaitingForInteractivePrompt)
                _isUiHidden = false;
            SyncChoicePromptGraceTracking(GetNowSeconds());
            TryEnterStoryCreditsIfPending();
            HandleEndOfScriptIfFinished();
            if (_screen == MutePlayerScreen.Playing)
                SyncPlayingAudio();
        }
    }

    private void SubmitLiveTextInput(string? rawInput)
    {
        if (_screen != MutePlayerScreen.Playing || !_livePlayer.WaitingForTextInput)
            return;

        if (_livePlayer.SubmitTextInput(rawInput))
        {
            ResetLiveTextInputDraft();
            if (_livePlayer.IsWaitingForInteractivePrompt)
                _isUiHidden = false;
            SyncChoicePromptGraceTracking(GetNowSeconds());
            TryEnterStoryCreditsIfPending();
            HandleEndOfScriptIfFinished();
            if (_screen == MutePlayerScreen.Playing)
                SyncPlayingAudio();
        }
    }

    private void ResetLiveTextInputDraft()
    {
        _promptRenderer.ResetLiveTextInputDraft();
    }

    private void HandleEndOfScriptIfFinished()
    {
        if (_screen == MutePlayerScreen.Playing && _livePlayer.IsFinished)
        {
            ReturnToTitle();
        }
    }

    private void TryEnterStoryCreditsIfPending()
    {
        int safety = 0;
        while (_screen == MutePlayerScreen.Playing && _livePlayer.WaitingForCredits && safety++ < 64)
        {
            string key = _livePlayer.PendingCreditsKey ?? "credits";
            if (MuteCreditsParser.TryLoadFromProject(_project, key, out var doc))
            {
                _creditsOverlay.Start(doc, key);
                _creditsOpenedFromStory = true;
                _isSkipToggled = false;
                _livePlayer.AutoReadEnabled = false;
                _isUiHidden = false;
                _overlay = MutePlayerOverlay.None;
                _suppressStageClickUntilMouseUp = true;
                _screen = MutePlayerScreen.Credits;
                SyncCreditsAudio();
                return;
            }

            ShowToast($"Credits file '{key}.mcredits' not found.");
            _livePlayer.CompleteCredits();
        }
    }

    private void CompleteActiveCredits()
    {
        _creditsOverlay.Stop();
        _suppressStageClickUntilMouseUp = true;

        if (_creditsOpenedFromStory)
        {
            _creditsOpenedFromStory = false;
            _livePlayer.CompleteCredits();
            if (_livePlayer.IsFinished)
            {
                ReturnToTitle();
            }
            else
            {
                _screen = MutePlayerScreen.Playing;
                SyncChoicePromptGraceTracking(GetNowSeconds());
                TryEnterStoryCreditsIfPending();
                if (_screen == MutePlayerScreen.Playing)
                    SyncPlayingAudio();
            }
        }
        else
        {
            ReturnToTitle();
        }
    }

    private void SyncCreditsAudio() =>
        _creditsOverlay.SyncAudio(_audio, _project);

    private bool IsCreditsFastForwardKeyHeld() =>
        MuteCreditsOverlay.IsFastForwardInputHeld(_window);

    private void SyncChoicePromptGraceTracking(double now)
    {
        if (_livePlayer.WaitingForChoiceInput)
        {
            bool changed = !_wasWaitingForChoice ||
                           !string.Equals(_lastChoicePromptVar, _livePlayer.PendingChoiceVariable, StringComparison.Ordinal) ||
                           _lastChoicePromptLine != _livePlayer.CurrentLine;
            if (changed)
            {
                _wasWaitingForChoice = true;
                _lastChoicePromptVar = _livePlayer.PendingChoiceVariable;
                _lastChoicePromptLine = _livePlayer.CurrentLine;
                _choicePromptOpenedAtSeconds = now;
                _promptRenderer.SelectedChoiceIndex = 0;
            }
        }
        else
        {
            _wasWaitingForChoice = false;
            _lastChoicePromptVar = null;
            _lastChoicePromptLine = -1;
        }
    }

    private void SyncTitleScreenAudio()
    {
        _audio.SyncStageAudio(_project, _skin.TitleBgmKey, triggerSfxKey: null);
    }

    private void SyncPlayingAudio()
    {
        string? sfx = _livePlayer.ConsumePendingSfx();
        _audio.SyncStageAudio(_project, _livePlayer.CurrentStage.ActiveBgm, sfx);
    }

    private void UpdateStageClickSuppressionGuard()
    {
        if (_suppressStageClickUntilMouseUp &&
            !ImGui.IsMouseDown(ImGuiMouseButton.Left) &&
            !ImGui.IsMouseClicked(ImGuiMouseButton.Left) &&
            !ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            _suppressStageClickUntilMouseUp = false;
        }
    }

    private bool IsCtrlKeyHeld()
    {
        if (_window != null)
        {
            return _window.GetKey(GlfwKey.LeftControl) == GlfwKeyAction.Press ||
                   _window.GetKey(GlfwKey.RightControl) == GlfwKeyAction.Press;
        }

        return !ImGui.GetCurrentContext().IsNull() && ImGui.GetIO().KeyCtrl;
    }

    private IReadOnlyList<MuteSaveSlotSummary> GetSlotSummaries()
    {
        if (_slotSummariesDirty)
        {
            _cachedSlotSummaries = _saveStore.ListSlots();
            _hasQuickSave = false;
            for (int i = 0; i < _cachedSlotSummaries.Count; i++)
            {
                if (_cachedSlotSummaries[i].SlotId.Equals(MuteSaveStore.QuickSlotId, StringComparison.OrdinalIgnoreCase))
                {
                    _hasQuickSave = true;
                    break;
                }
            }
            _slotSummariesDirty = false;
        }
        return _cachedSlotSummaries;
    }

    private MuteParsedScript? ResolveEntryScript()
    {
        if (!string.IsNullOrWhiteSpace(_project.Settings.EntryScript) &&
            _scriptIndex.TryResolveScriptByRelativePath(_project.Settings.EntryScript, out var parsed) &&
            parsed != null)
        {
            return parsed;
        }

        if (_scriptIndex.ScriptFullPaths.Count > 0)
        {
            return _scriptIndex.GetOrParseScript(_scriptIndex.ScriptFullPaths[0], includeAssetDiagnostics: false);
        }

        return null;
    }

    private void ShowToast(string message)
    {
        _lastToastMessage = message;
        _toastExpiresAtSeconds = GetNowSeconds() + ToastDurationSeconds;
    }

    private void TrySavePreferences()
    {
        try
        {
            _preferences.Save();
        }
        catch
        {
            // Ignore preference write failure on read-only paths
        }
    }

    private double GetNowSeconds() => _clockSeconds();

    private static string FormatSlotDisplayName(string slotId)
    {
        if (slotId.Equals(MuteSaveStore.QuickSlotId, StringComparison.OrdinalIgnoreCase))
            return "Quick Save";
        if (slotId.Equals(MuteSaveStore.AutoSlotId, StringComparison.OrdinalIgnoreCase))
            return "Auto Save";
        if (slotId.StartsWith("slot_", StringComparison.OrdinalIgnoreCase))
            return "Slot " + slotId["slot_".Length..];
        return slotId;
    }
}
