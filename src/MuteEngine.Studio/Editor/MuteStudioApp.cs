using System.Diagnostics;
using System.Text;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.NativeFileDialogApi;
using Brutal.Numerics;
using Brutal.Strings;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Runtime.Stage;
using MuteEngine.Studio.Assets;
using MuteEngine.Runtime.Audio;
using MuteEngine.Studio.Editor.Modals;
using MuteEngine.Studio.Editor.Panels;
using MuteEngine.Studio.Editor.Panels.ArtStudio;
using MuteEngine.Studio.Input;
using MuteEngine.Runtime.Rendering;
using MuteEngine.Studio.Settings;

namespace MuteEngine.Studio.Editor;

public unsafe sealed class MuteStudioApp : IDisposable
{
    private readonly GlfwWindow? _window;
    private readonly IMuteRenderer _renderer;
    private readonly MuteAudioService _audio;
    private readonly GlfwDropUnmanagedCallback? _dropCallback;
    private readonly bool _nfdInitialized;
    private readonly string _engineAssetsDirectory;
    private readonly MuteStudioSettings _settings;

    private readonly ScriptEditorPanel _scriptEditorPanel = new();
    private readonly StagePreviewPanel _stagePreviewPanel = new();
    private readonly ProjectDirectoryPanel _projectDirectoryPanel = new();
    private readonly FileInspectorPanel _fileInspectorPanel = new();
    private readonly ArtStudioPanel _artStudioPanel = new();
    private readonly StudioGuidePanel _guidePanel = new();
    private readonly MuteLivePlayer _livePlayer = new();
    private readonly MuteCreditsOverlay _creditsOverlay = new();
    private readonly StudioModals _modals = new();
    private readonly MuteTabletInputService _tabletInput;
    private readonly List<PendingEditorInput> _pendingInputs = new();

    private MuteProject _project;
    private MuteProjectScriptIndex? _scriptIndex;
    private readonly List<MuteDiagnostic> _projectDiagnostics = new();
    private readonly List<OpenScriptTab> _tabs = new();
    private int _activeTabIndex = -1;
    private bool _editorHasFocus = true;
    private bool _projectDirectoryHasFocus;
    private MuteWorkspaceTab _activeWorkspaceTab = MuteWorkspaceTab.StoryWriting;

    // Play Live & Fullscreen state
    private bool _isPlayLive;
    private bool _isFullscreen;
    private double _lastStepClockSeconds = -1.0;
    private double _fullscreenEnteredAtSeconds;
    private bool _customClockAssigned;
    private int2 _savedWindowedPos = new(100, 100);
    private int2 _savedWindowedSize = new(1480, 860);
    private bool _savedWasMaximized;

    // Resizable 5-panel splitter ratios (Left: Preview + Project Directory + File Inspector; Right: Script Editor + Errors & Warnings)
    private float _leftPanelRatio = 0.48f;
    private float _leftTopRatio = 0.48f;
    private float _leftInspectorRatio = 0.44f;
    private float _rightTopRatio = 0.72f;
    private bool _draggingCenterVertical;
    private bool _draggingLeftHorizontal;
    private bool _draggingLeftInspectorHorizontal;
    private bool _draggingRightHorizontal;

    // Art Studio 3-column splitter ratios
    private float _artLeftColumnRatio = 0.22f;
    private float _artRightColumnRatio = 0.24f;
    private float _artRightColorRatio = 0.34f;
    private float _artRightLayersRatio = 0.34f;
    private bool _draggingArtLeftVertical;
    private bool _draggingArtRightVertical;
    private bool _draggingArtRightTopHorizontal;
    private bool _draggingArtRightBottomHorizontal;

    // Dirty Guard & Quit state
    private bool _hasPendingDirtyConfirmation;
    private string _pendingDirtyPrompt = string.Empty;
    private Action? _pendingDirtySaveAction;
    private Action? _pendingDirtyProceedAction;
    private bool _isQuitRequested;

    // Per-project session persistence state
    private bool _hasLoadedInitialProject;
    private bool _hasPersistedSessionOnce;
    private int _lastObservedSessionHash;
    private int _lastSavedSessionHash;
    private bool _sessionAutosavePending;
    private double _sessionAutosaveDeadlineSeconds = -1.0;
    private const double SessionAutosaveDebounceSeconds = 1.25;

    private const double BgmRepeatSettleSeconds = 0.15;

    private enum PreviewEvaluationKind
    {
        PassiveSync,
        ForwardStep,
        RepeatedNavigation,
        DirectJump,
        TextEdit
    }

    // Live evaluated stage state at cursor
    private MuteStageState _stageState = new();
    private int _lastEvaluatedTabIndex = -1;
    private int _lastEvaluatedLine = -1;
    private int _lastEvaluatedCol = -1;
    private int _lastEvaluatedRevision = -1;
    private int _lastEvaluatedTabRevision = -1;
    private int _documentRevision = 0;

    // One-shot SFX beat gate & held-navigation BGM settle state
    private string _activeSfxTabPath = string.Empty;
    private int _activeSfxLine = -1;
    private int _activeSfxLocalBeatIndex = -1;
    private string? _activeSfxResolvedKey;
    private bool _pendingBgmSync;
    private double _bgmSettleDeadlineSeconds;

    // Project Directory Panel & status bar state
    private string _selectedDirectoryRelative = "assets/bg";
    private string _statusMessage = "Ready. Use Up/Down/Left/Right arrow keys in the Script Editor to scrub the Preview.";

    private Func<double> _clockSeconds =
        () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public Func<string?>? ClipboardProvider { get; set; }
    public Action<string>? ClipboardSetter { get; set; }
    public Func<double> ClockSeconds
    {
        get => _clockSeconds;
        set
        {
            _clockSeconds = value;
            _customClockAssigned = true;
            _lastStepClockSeconds = -1.0;
        }
    }

    public bool ForceSkipHeldForTesting { get; set; }
    public string? PlayerTemplateDirectoryOverride { get; set; }
    public Func<MutePackedBuildLaunchRequest, bool>? PackedBuildProcessLauncher { get; set; }

    public MuteProject Project => _project;
    public MuteProjectScriptIndex? ScriptIndex => _scriptIndex;
    public IReadOnlyList<MuteDiagnostic> ProjectDiagnostics => _projectDiagnostics;
    public IReadOnlyList<OpenScriptTab> Tabs => _tabs;
    public OpenScriptTab? ActiveTab =>
        (_activeTabIndex >= 0 && _activeTabIndex < _tabs.Count) ? _tabs[_activeTabIndex] : null;
    public MuteStageState CurrentStageState => _isPlayLive ? _livePlayer.CurrentStage : _stageState;
    public MuteAudioService Audio => _audio;
    public string StatusMessage => _statusMessage;
    public ScriptEditorPanel ScriptEditor => _scriptEditorPanel;
    public StagePreviewPanel StagePreview => _stagePreviewPanel;
    public ProjectDirectoryPanel ProjectDirectory => _projectDirectoryPanel;
    public FileInspectorPanel FileInspector => _fileInspectorPanel;
    public ArtStudioPanel ArtStudio => _artStudioPanel;
    public StudioGuidePanel Guide => _guidePanel;
    public StudioModals Modals => _modals;
    public MuteTabletInputService TabletInput => _tabletInput;
    public MuteLivePlayer LivePlayer => _livePlayer;
    public MuteCreditsOverlay CreditsOverlay => _creditsOverlay;
    public MuteWorkspaceTab ActiveWorkspaceTab => _activeWorkspaceTab;
    public bool IsPlayLive => _isPlayLive;
    public bool IsFullscreen => _isFullscreen;
    public bool EditorHasFocus => _editorHasFocus;
    public bool ProjectDirectoryHasFocus => _projectDirectoryHasFocus;
    public string SelectedDirectoryRelative
    {
        get => _selectedDirectoryRelative;
        set => _selectedDirectoryRelative = string.IsNullOrWhiteSpace(value) ? "assets/bg" : value;
    }
    public MuteStudioSettings Settings => _settings;
    public float LeftPanelRatio => _leftPanelRatio;
    public float LeftTopRatio => _leftTopRatio;
    public float LeftInspectorRatio => _leftInspectorRatio;
    public float RightTopRatio => _rightTopRatio;
    public bool HasUnsavedChanges => _tabs.Any(t => t.IsDirty) || _artStudioPanel.HasUnsavedChanges;
    public bool HasPendingDirtyConfirmation => _hasPendingDirtyConfirmation;
    public string PendingDirtyPrompt => _pendingDirtyPrompt;
    public bool IsQuitRequested => _isQuitRequested;

    public void SwitchWorkspaceTab(MuteWorkspaceTab tab)
    {
        if (_activeWorkspaceTab == tab)
            return;

        if (_activeWorkspaceTab == MuteWorkspaceTab.ArtStudio && tab != MuteWorkspaceTab.ArtStudio)
        {
            _artStudioPanel.CancelActiveStroke(_tabletInput);
            _artStudioPanel.CommitActiveTransformIfAny();
        }

        _activeWorkspaceTab = tab;
        if (tab != MuteWorkspaceTab.StoryWriting)
        {
            _editorHasFocus = false;
            _scriptEditorPanel.IsFindBarFocused = false;
            _scriptEditorPanel.DismissCompletionPopup();
        }

        if (tab == MuteWorkspaceTab.FullPreview)
        {
            _projectDirectoryHasFocus = false;
        }

        if (tab == MuteWorkspaceTab.ArtStudio)
        {
            if (!_selectedDirectoryRelative.StartsWith("assets/bg", StringComparison.OrdinalIgnoreCase) &&
                !_selectedDirectoryRelative.StartsWith("assets/sprites", StringComparison.OrdinalIgnoreCase))
            {
                _selectedDirectoryRelative = "assets/bg";
            }
            _statusMessage = "Art Studio workspace active. Press B for Brush, E to toggle Eraser, G to reset brush, Space+Drag to pan.";
        }
        else if (tab == MuteWorkspaceTab.FullPreview)
        {
            _statusMessage = "Full Preview workspace active. Press Esc to return to Story Writing.";
        }
        else
        {
            _statusMessage = "Story Writing workspace active.";
        }
    }

    public void OpenOrFocusArtTab(string fullPath)
    {
        SwitchWorkspaceTab(MuteWorkspaceTab.ArtStudio);
        _projectDirectoryHasFocus = false;
        _editorHasFocus = false;
        _artStudioPanel.OpenOrFocusArtTab(_project, fullPath, msg => _statusMessage = msg);
    }

    public void FocusProjectDirectory()
    {
        _projectDirectoryHasFocus = true;
        _editorHasFocus = false;
    }

    public void FocusScriptEditor()
    {
        _editorHasFocus = true;
        _projectDirectoryHasFocus = false;
    }

    public MuteStudioApp(
        GlfwWindow? window,
        IMuteRenderer renderer,
        MuteAudioService audio,
        MuteProject initialProject,
        bool enableNativeDialogs = true,
        MuteStudioSettings? settings = null)
    {
        _window = window;
        _renderer = renderer;
        _audio = audio;
        _project = initialProject;
        _engineAssetsDirectory = ResolveEngineAssetsDirectory();
        _settings = settings ?? MuteStudioSettings.Load();
        _tabletInput = new MuteTabletInputService(window);
        _stagePreviewPanel.AutoFocusLiveInputWidget = _window != null;
        _audio.Volume = _settings.AudioVolume;
        _audio.IsMuted = _settings.AudioMuted;
        ApplyLayoutFromSettings();

        if (_window != null)
        {
            _window.OnKey += OnWindowKey;
            _window.OnChar += OnWindowChar;

            _dropCallback = OnOsFilesDropped;
            Glfw.PInvoke.SetDropCallback(_window, _dropCallback);

            ClipboardProvider = () => Glfw.Clipboard;
            ClipboardSetter = text => Glfw.Clipboard = text;

            if (enableNativeDialogs)
            {
                try
                {
                    NativeFileDialog.Initialize();
                    _nfdInitialized = true;
                }
                catch
                {
                    _nfdInitialized = false;
                }
            }
        }

        LoadProjectIntoWorkspace(_project);
    }

    public void StepFrame()
    {
        double now = ClockSeconds();
        double dt;
        if (_lastStepClockSeconds < 0.0)
        {
            dt = 1.0 / 60.0;
        }
        else if (_window == null && !_customClockAssigned)
        {
            dt = 1.0 / 60.0;
        }
        else
        {
            dt = Math.Clamp(now - _lastStepClockSeconds, 0.0, 0.25);
        }
        _lastStepClockSeconds = now;
        _audio.Update(dt);

        if (_isPlayLive)
        {
            if (ActiveTab == null)
            {
                StopPlayLiveToInspect();
            }
            else
            {
                if (_creditsOverlay.IsActive)
                {
                    if (_creditsOverlay.Update(dt, fastForward: IsCreditsFastForwardHeld()))
                    {
                        CompletePlayLiveCredits();
                    }
                }
                else
                {
                    _livePlayer.Update(dt, isSkipping: IsSkipKeyHeld());
                    TryStartPlayLiveCreditsIfPending();
                }
                SyncEditorCursorToLiveLine();
                SyncLivePlayerAudio();
            }
        }
        else
        {
            ReevaluateCursorStateIfNeeded();
            FlushPendingBgmIfSettled();
        }

        _renderer.RenderFrame(DrawStudioWorkspace);

        if (!_isPlayLive)
        {
            FlushPendingBgmIfSettled();
        }

        PollProjectSessionAutosave(now);
    }

    public void StartPlayLive(bool restartFromBeginning = false)
    {
        var tab = ActiveTab;
        if (tab == null || tab.DocumentKind != MuteDocumentKind.MuteScript)
        {
            string entryFull = Path.Combine(_project.RootDirectory, _project.Settings.EntryScript.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(entryFull))
            {
                OpenOrFocusScriptTab(entryFull);
                restartFromBeginning = true;
            }
            else
            {
                var firstScript = _project.Entries.FirstOrDefault(
                    e => !e.IsDirectory && !e.IsIgnored && e.Category == "scripts" && MuteAssetTypes.IsScriptFile(e.FileName));
                if (firstScript != null)
                {
                    OpenOrFocusScriptTab(firstScript.FullPath);
                    restartFromBeginning = true;
                }
            }

            tab = ActiveTab;
            if (tab == null || tab.DocumentKind != MuteDocumentKind.MuteScript)
                return;
        }

        tab.EnsureValidCursor();
        _isPlayLive = true;
        _editorHasFocus = false;
        _projectDirectoryHasFocus = false;
        _scriptEditorPanel.DismissCompletionPopup();
        _pendingBgmSync = false;

        string entryExpectedFull = Path.GetFullPath(Path.Combine(_project.RootDirectory, _project.Settings.EntryScript.Replace('/', Path.DirectorySeparatorChar)));
        bool isEntryScript = string.Equals(Path.GetFullPath(tab.FullPath), entryExpectedFull, StringComparison.OrdinalIgnoreCase);
        string? entryStoryline = (restartFromBeginning && isEntryScript && !string.IsNullOrWhiteSpace(_project.Settings.EntryStoryline))
            ? _project.Settings.EntryStoryline
            : null;

        _livePlayer.Start(
            tab.Parsed,
            tab.CursorLine,
            tab.CursorCol,
            restartFromBeginning,
            _scriptIndex,
            entryStoryline);
        _creditsOverlay.Stop();
        TryStartPlayLiveCreditsIfPending();
        SyncEditorCursorToLiveLine();
        SyncLivePlayerAudio();

        _statusMessage = $"Play Live started at line {_livePlayer.CurrentLine + 1}. Click stage or Space/Enter to advance, hold Ctrl to skip.";
    }

    public void StopPlayLiveToInspect()
    {
        if (_isFullscreen)
        {
            ExitFullscreenWindowMode();
        }

        if (!_isPlayLive)
            return;

        _isPlayLive = false;
        _creditsOverlay.Stop();
        _livePlayer.Stop();
        _editorHasFocus = true;
        _projectDirectoryHasFocus = false;

        if (ActiveTab != null)
        {
            ActiveTab.EnsureValidCursor();
            _scriptEditorPanel.RequestScrollToCursor();
        }

        ReevaluateCursorStateIfNeeded(force: true, kind: PreviewEvaluationKind.PassiveSync);
        _statusMessage = ActiveTab != null
            ? $"Code Inspect at line {ActiveTab.CursorLine + 1}."
            : "Code Inspect mode.";
    }

    public void TogglePlayLive()
    {
        if (_isPlayLive)
            StopPlayLiveToInspect();
        else
            StartPlayLive();
    }

    public void EnterFullscreenPlayLive()
    {
        if (ActiveTab == null)
            return;

        if (!_isPlayLive)
        {
            StartPlayLive();
        }
        else
        {
            _editorHasFocus = false;
        }

        if (!_isFullscreen)
        {
            _isFullscreen = true;
            _fullscreenEnteredAtSeconds = ClockSeconds();

            if (_window != null)
            {
                try
                {
                    _savedWasMaximized = _window.IsMaximised;
                    if (_savedWasMaximized)
                        _window.Restore();

                    _savedWindowedPos = _window.Position;
                    _savedWindowedSize = _window.Size;

                    var monitor = FindBestMonitorForWindow(_window);
                    if (!monitor.IsNull())
                    {
                        var vid = monitor.VideoMode;
                        int2 monPos = monitor.Position;
                        _window.SetAttribute(GlfwWindowAttribute.Decorated, 0);
                        _window.Position = monPos;
                        _window.Size = new int2(Math.Max(640, vid.Width), Math.Max(360, vid.Height));
                    }
                    _window.Focus();
                }
                catch
                {
                    // Fallback gracefully on headless / virtual display environments
                }
            }

            _statusMessage = "Fullscreen Play Live active. Press Esc to exit back to Code Inspect.";
        }
    }

    public void ExitFullscreenToInspect()
    {
        ExitFullscreenWindowMode();
        StopPlayLiveToInspect();
    }

    private void ExitFullscreenWindowMode()
    {
        if (!_isFullscreen)
            return;

        _isFullscreen = false;
        if (_window != null)
        {
            try
            {
                _window.SetAttribute(GlfwWindowAttribute.Decorated, 1);
                _window.Position = _savedWindowedPos;
                _window.Size = new int2(Math.Max(640, _savedWindowedSize.X), Math.Max(400, _savedWindowedSize.Y));
                if (_savedWasMaximized)
                    _window.Maximize();
                _window.Focus();
            }
            catch
            {
                // Ignore window restore errors on headless systems
            }
        }
    }

    private static GlfwMonitor FindBestMonitorForWindow(GlfwWindow window)
    {
        var monitors = Glfw.GetMonitors();
        if (monitors.Length > 0)
        {
            int2 winPos = window.Position;
            int2 winSize = window.Size;
            int cx = winPos.X + winSize.X / 2;
            int cy = winPos.Y + winSize.Y / 2;

            for (int i = 0; i < monitors.Length; i++)
            {
                var m = monitors[i];
                if (m.IsNull())
                    continue;
                int2 mp = m.Position;
                var vid = m.VideoMode;
                if (cx >= mp.X && cx < mp.X + vid.Width &&
                    cy >= mp.Y && cy < mp.Y + vid.Height)
                {
                    return m;
                }
            }
        }

        return Glfw.PrimaryMonitor;
    }

    public void HandleStageCanvasClick()
    {
        if (ActiveTab == null)
            return;

        if (!_isPlayLive)
        {
            StartPlayLive();
            return;
        }

        if (_isPlayLive && _creditsOverlay.IsActive)
        {
            _creditsOverlay.Skip();
            CompletePlayLiveCredits();
            SyncEditorCursorToLiveLine();
            SyncLivePlayerAudio();
            return;
        }

        if (_isPlayLive && _livePlayer.IsWaitingForInteractivePrompt)
            return;

        _livePlayer.AdvanceOrSkip();
        TryStartPlayLiveCreditsIfPending();
        SyncEditorCursorToLiveLine();
        SyncLivePlayerAudio();
    }

    public bool HandlePlayLiveRollback()
    {
        if (!_isPlayLive || !_livePlayer.IsActive || _stagePreviewPanel.IsBacklogOpen)
            return false;

        if (_livePlayer.TryRollback())
        {
            _creditsOverlay.Stop();
            SyncEditorCursorToLiveLine();
            SyncLivePlayerAudio();
            return true;
        }

        return false;
    }

    public bool HandlePlayLiveRollForward()
    {
        if (!_isPlayLive || !_livePlayer.IsActive || _stagePreviewPanel.IsBacklogOpen)
            return false;

        if (_livePlayer.TryRollForward())
        {
            _creditsOverlay.Stop();
            TryStartPlayLiveCreditsIfPending();
            SyncEditorCursorToLiveLine();
            SyncLivePlayerAudio();
            return true;
        }

        return false;
    }

    public bool SubmitLiveTextInput(string? rawInput)
    {
        if (!_isPlayLive || !_livePlayer.WaitingForTextInput)
            return false;

        bool ok = _livePlayer.SubmitTextInput(rawInput);
        if (ok)
        {
            _stagePreviewPanel.LiveInputText = string.Empty;
            TryStartPlayLiveCreditsIfPending();
            SyncEditorCursorToLiveLine();
            SyncLivePlayerAudio();
        }

        return ok;
    }

    public bool SubmitLiveChoiceInput(int choiceIndex)
    {
        if (!_isPlayLive || !_livePlayer.WaitingForChoiceInput)
            return false;

        bool ok = _livePlayer.SubmitChoiceInput(choiceIndex);
        if (ok)
        {
            TryStartPlayLiveCreditsIfPending();
            SyncEditorCursorToLiveLine();
            SyncLivePlayerAudio();
        }

        return ok;
    }

    public string? ResolvePlayerTemplateDirectory(string? explicitOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitOverride))
            return explicitOverride.Trim();
        if (!string.IsNullOrWhiteSpace(PlayerTemplateDirectoryOverride))
            return PlayerTemplateDirectoryOverride.Trim();
        return MuteReleaseExporter.TryFindDefaultPlayerTemplateDirectory(AppContext.BaseDirectory);
    }

    public MuteReleaseExportResult ExportReleaseBundle(
        string outputDirectory,
        string? playerTemplateDirectory = null,
        bool portableSaves = false,
        bool startFullscreen = false)
    {
        SaveActiveProject();
        string resolvedTemplate = ResolvePlayerTemplateDirectory(playerTemplateDirectory) ?? string.Empty;
        var result = MuteReleaseExporter.ExportReleaseBundle(_project, new MuteReleaseExportOptions
        {
            OutputDirectory = outputDirectory,
            PlayerTemplateDirectory = resolvedTemplate,
            PortableSaves = portableSaves,
            StartFullscreen = startFullscreen
        });

        _statusMessage = result.Succeeded
            ? $"Exported Release Bundle ({result.PackedAssetCount} assets) to: {result.OutputDirectory}"
            : (result.ErrorMessage ?? "Release Bundle export failed.");
        return result;
    }

    public MuteReleaseExportResult PackObfuscatedArchive()
    {
        SaveActiveProject();
        string buildDir = Path.Combine(_project.RootDirectory, "build");
        string safeBase = MuteReleaseExporter.SanitizeExecutableBaseName(_project.Settings.Title);
        string mpakOut = Path.Combine(buildDir, $"{safeBase}.mpak");

        try
        {
            int count = MuteArchivePacker.PackProject(_project, mpakOut, excludeDirectory: buildDir);
            _statusMessage = $"Packed {count} files into obfuscated archive: {mpakOut}";
            return new MuteReleaseExportResult(
                Succeeded: true,
                OutputDirectory: buildDir,
                ArchivePath: mpakOut,
                ManifestPath: string.Empty,
                ExecutablePath: string.Empty,
                PackedAssetCount: count,
                CopiedRuntimeFileCount: 0,
                ErrorMessage: null);
        }
        catch (Exception ex)
        {
            string err = $"Failed to pack .mpak archive: {ex.Message}";
            _statusMessage = err;
            return new MuteReleaseExportResult(
                Succeeded: false,
                OutputDirectory: buildDir,
                ArchivePath: mpakOut,
                ManifestPath: string.Empty,
                ExecutablePath: string.Empty,
                PackedAssetCount: 0,
                CopiedRuntimeFileCount: 0,
                ErrorMessage: err);
        }
    }

    public MuteReleaseExportResult TestPackedBuild(string? playerTemplateDirectory = null)
    {
        SaveActiveProject();
        string resolvedTemplate = ResolvePlayerTemplateDirectory(playerTemplateDirectory) ?? string.Empty;
        string testDir = MuteReleaseExporter.GetTestPackedBuildDirectory(_project);

        var result = MuteReleaseExporter.ExportReleaseBundle(_project, new MuteReleaseExportOptions
        {
            OutputDirectory = testDir,
            PlayerTemplateDirectory = resolvedTemplate,
            PortableSaves = true,
            StartFullscreen = false,
            CleanOutputDirectory = true
        });

        if (!result.Succeeded)
        {
            _statusMessage = result.ErrorMessage ?? "Test Packed Build failed.";
            return result;
        }

        var launchRequest = MuteReleaseExporter.CreateLaunchRequest(result);
        bool launched = false;
        try
        {
            if (PackedBuildProcessLauncher != null)
            {
                launched = PackedBuildProcessLauncher(launchRequest);
            }
            else
            {
                var psi = new ProcessStartInfo
                {
                    FileName = launchRequest.ExecutablePath,
                    Arguments = launchRequest.Arguments,
                    WorkingDirectory = launchRequest.WorkingDirectory,
                    UseShellExecute = false
                };
                launched = Process.Start(psi) != null;
            }
        }
        catch (Exception ex)
        {
            _statusMessage = $"Packed build exported to '{result.OutputDirectory}', but failed to launch player: {ex.Message}";
            return result with { Succeeded = false, ErrorMessage = _statusMessage };
        }

        _statusMessage = launched
            ? $"Launched Test Packed Build: {Path.GetFileName(result.ExecutablePath)} ({result.PackedAssetCount} assets)"
            : $"Test Packed Build staged at '{result.OutputDirectory}', but player launcher returned false.";
        return result;
    }

    private void TryStartPlayLiveCreditsIfPending()
    {
        int safety = 0;
        while (_isPlayLive && _livePlayer.WaitingForCredits && !_creditsOverlay.IsActive && safety++ < 64)
        {
            string key = _livePlayer.PendingCreditsKey ?? "credits";
            var openLines = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in _tabs)
                openLines[Path.GetFullPath(t.FullPath)] = t.Lines;

            if (MuteCreditsParser.TryLoadFromProject(_project, key, out var doc, openLines))
            {
                _creditsOverlay.Start(doc, key);
                _statusMessage = $"Rolling credits '{key}.mcredits' — Hold Space/Down for 3x, Click or Esc to skip.";
                return;
            }

            _statusMessage = $"Credits file '{key}.mcredits' not found in scripts/; continuing playback.";
            _livePlayer.CompleteCredits();
        }
    }

    private void CompletePlayLiveCredits()
    {
        _creditsOverlay.Stop();
        _livePlayer.CompleteCredits();
        TryStartPlayLiveCreditsIfPending();
        if (!_creditsOverlay.IsActive && _livePlayer.IsFinished)
        {
            _statusMessage = "Play Live reached end of credits. Click stage to restart or press Esc for Code Inspect.";
        }
    }

    private bool IsCreditsFastForwardHeld() =>
        ForceSkipHeldForTesting || MuteCreditsOverlay.IsFastForwardInputHeld(_window);

    private void SyncEditorCursorToLiveLine()
    {
        if (!_isPlayLive)
            return;

        if (!string.IsNullOrEmpty(_livePlayer.CurrentScriptPath))
        {
            string liveFull = Path.GetFullPath(_livePlayer.CurrentScriptPath);
            if (ActiveTab == null || !string.Equals(Path.GetFullPath(ActiveTab.FullPath), liveFull, StringComparison.OrdinalIgnoreCase))
            {
                FocusOrOpenTabPreservingPlayLive(liveFull);
            }
        }

        var tab = ActiveTab;
        if (tab == null)
            return;

        int targetLine = Math.Clamp(_livePlayer.CurrentLine, 0, Math.Max(0, tab.Lines.Count - 1));
        if (tab.CursorLine != targetLine || tab.HasSelection)
        {
            tab.ClearSelection();
            tab.CursorLine = targetLine;
            tab.CursorCol = 0;
            _scriptEditorPanel.RequestScrollToCursor();
        }
    }

    private void FocusOrOpenTabPreservingPlayLive(string fullPath)
    {
        string normalizedPath = Path.GetFullPath(fullPath);
        for (int i = 0; i < _tabs.Count; i++)
        {
            if (string.Equals(_tabs[i].FullPath, normalizedPath, StringComparison.OrdinalIgnoreCase))
            {
                _activeTabIndex = i;
                return;
            }
        }

        if (!File.Exists(normalizedPath))
            return;

        string content = File.ReadAllText(normalizedPath);
        string[] rawLines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (rawLines.Length == 0)
            rawLines = [string.Empty];

        var tab = new OpenScriptTab
        {
            FullPath = normalizedPath,
            FileName = Path.GetFileName(normalizedPath),
            IsDirty = false,
            CursorLine = 0,
            CursorCol = 0
        };
        tab.Lines.AddRange(rawLines);
        tab.EnsureValidCursor();
        ReparseTabCore(tab);

        _tabs.Add(tab);
        _activeTabIndex = _tabs.Count - 1;
        _documentRevision++;
    }

    private void SyncLivePlayerAudio()
    {
        if (!_isPlayLive)
            return;

        if (_creditsOverlay.IsActive)
        {
            _creditsOverlay.SyncAudio(_audio, _project);
            return;
        }

        string? pendingSfx = _livePlayer.ConsumePendingSfx();
        string? resolvedSfx = (!string.IsNullOrEmpty(pendingSfx) &&
                               _project.ResolvedAssetPaths.ContainsKey($"sfx.{pendingSfx}"))
            ? pendingSfx
            : null;

        _audio.SyncStageAudio(_project, _livePlayer.CurrentStage.ActiveBgm, resolvedSfx);
    }

    private bool IsSkipKeyHeld()
    {
        if (_isPlayLive && _livePlayer.IsWaitingForInteractivePrompt)
            return false;

        if (ForceSkipHeldForTesting)
            return true;

        if (_window != null)
        {
            bool lCtrl = _window.GetKey(GlfwKey.LeftControl) == GlfwKeyAction.Press;
            bool rCtrl = _window.GetKey(GlfwKey.RightControl) == GlfwKeyAction.Press;
            if (lCtrl || rCtrl)
                return true;
        }

        return false;
    }

    public void SetPreviewResolution(MutePreviewResolution preset)
    {
        _settings.PreviewResolution = preset;
        _settings.SaveUserSettings();
        var (pw, ph) = StagePreviewPanel.ComputePresetPixelSize(
            preset,
            _project.Settings.BaseWidth,
            _project.Settings.BaseHeight);
        string scaleLabel = _settings.PreviewScaleMode == MutePreviewScaleMode.Fit ? "Fit to Panel" : "1:1 Pixel Size";
        _statusMessage = $"Debug Render Resolution set to {preset.ToShortLabel()} ({pw}x{ph}) [{scaleLabel}].";
    }

    public void SetPreviewScaleMode(MutePreviewScaleMode mode)
    {
        _settings.PreviewScaleMode = mode;
        _settings.SaveUserSettings();
        var (pw, ph) = StagePreviewPanel.ComputePresetPixelSize(
            _settings.PreviewResolution,
            _project.Settings.BaseWidth,
            _project.Settings.BaseHeight);
        string scaleLabel = mode == MutePreviewScaleMode.Fit ? "Fit to Panel (Linear Smooth Upscale)" : "1:1 Pixel Size";
        _statusMessage = $"Preview Display Scale set to {scaleLabel} [Render: {pw}x{ph}].";
    }

    public void TogglePreviewScaleMode()
    {
        SetPreviewScaleMode(
            _settings.PreviewScaleMode == MutePreviewScaleMode.Fit
                ? MutePreviewScaleMode.OneToOne
                : MutePreviewScaleMode.Fit);
    }

    public void SetPreviewCrispUi(bool enabled)
    {
        _settings.PreviewCrispUi = enabled;
        _settings.SaveUserSettings();
        string uiMode = enabled
            ? "Crisp Native Vector UI Overlay"
            : "Baked into Debug Render Target";
        _statusMessage = $"Preview UI Layer set to {uiMode}.";
    }

    public void TogglePreviewCrispUi()
    {
        SetPreviewCrispUi(!_settings.PreviewCrispUi);
    }

    private void PersistAudioSettings()
    {
        _settings.AudioVolume = _audio.Volume;
        _settings.AudioMuted = _audio.IsMuted;
        _settings.SaveUserSettings();
    }

    public void EnqueueKey(GlfwKey key, GlfwModifier mods = default, bool isRepeat = false)
    {
        _pendingInputs.Add(new PendingEditorInput(IsChar: false, Codepoint: 0, Key: key, Mods: mods, IsRepeat: isRepeat));
    }

    public void EnqueueChar(char ch)
    {
        _pendingInputs.Add(new PendingEditorInput(IsChar: true, Codepoint: ch, Key: default, Mods: default));
    }

    public void EnqueueText(string text)
    {
        foreach (char ch in text)
        {
            if (ch == '\n')
                EnqueueKey(GlfwKey.Enter);
            else if (ch == '\t')
                EnqueueKey(GlfwKey.Tab);
            else if (ch >= ' ')
                EnqueueChar(ch);
        }
    }

    public void SetSplitterRatios(float leftPanelRatio, float leftTopRatio, float rightTopRatio, float? leftInspectorRatio = null)
    {
        _leftPanelRatio = MuteStudioSettings.ClampLeftPanelRatio(leftPanelRatio);
        _leftTopRatio = MuteStudioSettings.ClampLeftTopRatio(leftTopRatio);
        _rightTopRatio = MuteStudioSettings.ClampRightTopRatio(rightTopRatio);
        if (leftInspectorRatio.HasValue)
            _leftInspectorRatio = MuteStudioSettings.ClampLeftInspectorRatio(leftInspectorRatio.Value);
        PersistWorkspaceLayout();
    }

    public void ApplyLayoutFromSettings()
    {
        _leftPanelRatio = MuteStudioSettings.ClampLeftPanelRatio(_settings.WorkspaceLeftPanelRatio);
        _leftTopRatio = MuteStudioSettings.ClampLeftTopRatio(_settings.WorkspaceLeftTopRatio);
        _leftInspectorRatio = MuteStudioSettings.ClampLeftInspectorRatio(_settings.WorkspaceLeftInspectorRatio);
        _rightTopRatio = MuteStudioSettings.ClampRightTopRatio(_settings.WorkspaceRightTopRatio);
        _fileInspectorPanel.IsExpanded = _settings.WorkspaceInspectorExpanded;
        _guidePanel.IsPinned = _settings.WorkspaceGuidePinned;
        _audio.Volume = _settings.AudioVolume;
        _audio.IsMuted = _settings.AudioMuted;
        _artStudioPanel.ApplyBrushPresetsFromSettings(_settings, _renderer);
    }

    public void PersistWorkspaceLayout()
    {
        _settings.WorkspaceLeftPanelRatio = MuteStudioSettings.ClampLeftPanelRatio(_leftPanelRatio);
        _settings.WorkspaceLeftTopRatio = MuteStudioSettings.ClampLeftTopRatio(_leftTopRatio);
        _settings.WorkspaceLeftInspectorRatio = MuteStudioSettings.ClampLeftInspectorRatio(_leftInspectorRatio);
        _settings.WorkspaceRightTopRatio = MuteStudioSettings.ClampRightTopRatio(_rightTopRatio);
        _settings.WorkspaceInspectorExpanded = _fileInspectorPanel.IsExpanded;
        _settings.WorkspaceGuidePinned = _guidePanel.IsPinned;
        _settings.SaveUserSettings();
    }

    public bool FormatActiveScript()
    {
        var tab = ActiveTab;
        if (tab == null)
            return false;

        if (_isPlayLive)
            StopPlayLiveToInspect();

        bool changed = tab.FormatDocument();
        if (changed)
        {
            MarkTabEdited(tab, refreshCompletions: false, evalKind: PreviewEvaluationKind.TextEdit);
            _statusMessage = $"Formatted '{tab.FileName}'.";
        }
        else
        {
            _statusMessage = $"'{tab.FileName}' is already formatted.";
        }

        return changed;
    }

    public void OpenScriptTabAtLine(string fullPath, int lineIndex)
    {
        OpenOrFocusScriptTab(fullPath);
        var tab = ActiveTab;
        if (tab != null)
        {
            tab.CursorLine = Math.Clamp(lineIndex, 0, Math.Max(0, tab.Lines.Count - 1));
            tab.CursorCol = 0;
            tab.ClearSelection();
            _editorHasFocus = true;
            _projectDirectoryHasFocus = false;
            _scriptEditorPanel.RequestScrollToCursor();
            ReevaluateCursorStateIfNeeded(force: true, kind: PreviewEvaluationKind.DirectJump);
        }
    }

    public void TriggerNewProjectModal(string defaultPath) => _modals.TriggerNewProjectModal(defaultPath);

    public void TriggerProjectSettingsModal() => _modals.TriggerProjectSettingsModal();

    public void TriggerStudioSettingsModal() => _modals.TriggerStudioSettingsModal();

    public bool NavigateToStoryline(string storylineName)
    {
        if (string.IsNullOrWhiteSpace(storylineName))
            return false;

        if (_scriptIndex != null && _scriptIndex.Storylines.TryGetValue(storylineName, out var loc))
        {
            OpenScriptTabAtLine(loc.FilePath, loc.HeaderLine);
            _statusMessage = $"Jumped to storyline \"{storylineName}\" ({Path.GetFileName(loc.FilePath)}:Ln {loc.HeaderLine + 1}).";
            return true;
        }

        var active = ActiveTab;
        if (active != null && active.Parsed.Storylines.TryGetValue(storylineName, out var local))
        {
            OpenScriptTabAtLine(active.FullPath, local.StartLine);
            _statusMessage = $"Jumped to storyline \"{storylineName}\" (Ln {local.StartLine + 1}).";
            return true;
        }

        _statusMessage = $"Storyline \"{storylineName}\" not found in project.";
        return false;
    }

    public void ActivateDiagnostic(MuteDiagnostic diag)
    {
        if (string.IsNullOrWhiteSpace(diag.FilePath))
            return;

        if (_isPlayLive)
            StopPlayLiveToInspect();

        if (OpenScriptTab.IsEditableTextFile(diag.FilePath) && File.Exists(diag.FilePath))
        {
            OpenOrFocusScriptTab(diag.FilePath);
            var tab = ActiveTab;
            if (tab != null)
            {
                tab.CursorLine = Math.Clamp(diag.Line, 0, Math.Max(0, tab.Lines.Count - 1));
                tab.CursorCol = Math.Clamp(diag.Column, 0, tab.Lines[tab.CursorLine].Length);
                tab.ClearSelection();
                _editorHasFocus = true;
                _projectDirectoryHasFocus = false;
                _scriptEditorPanel.RequestScrollToCursor();
                ReevaluateCursorStateIfNeeded(force: true, kind: PreviewEvaluationKind.DirectJump);
            }
            return;
        }

        if (File.Exists(diag.FilePath))
        {
            string rel = Path.GetRelativePath(_project.RootDirectory, diag.FilePath).Replace('\\', '/');
            if (!rel.StartsWith("..", StringComparison.Ordinal))
            {
                _projectDirectoryPanel.SelectSingle(_project, rel, ref _selectedDirectoryRelative);
                FocusProjectDirectory();
            }
        }
    }

    public void CloseTabAt(int index)
    {
        if (index < 0 || index >= _tabs.Count)
            return;
        if (_isPlayLive)
            StopPlayLiveToInspect();
        var closing = _tabs[index];
        _tabs.RemoveAt(index);
        if (index < _activeTabIndex)
            _activeTabIndex--;
        else if (_activeTabIndex >= _tabs.Count)
            _activeTabIndex = _tabs.Count - 1;
        if (closing.IsDirty)
        {
            RebuildScriptIndexAndRefreshOpenTabs();
        }
        else
        {
            RefreshProjectDiagnosticsSnapshot();
        }
        _documentRevision++;
    }

    public void SaveTabAt(int index)
    {
        if (index < 0 || index >= _tabs.Count)
            return;

        var tab = _tabs[index];
        WriteAndMarkTabSaved(tab);

        string projJsonFull = Path.GetFullPath(_project.ProjectFilePath);
        if (string.Equals(Path.GetFullPath(tab.FullPath), projJsonFull, StringComparison.OrdinalIgnoreCase))
        {
            _project.TryReloadMetadataFromJson(tab.GetFullText(), out _);
        }

        RefreshWorkspaceAfterSave();
        _statusMessage = $"Saved '{tab.FileName}'.";
    }

    public void RequestCloseTabAt(int index)
    {
        if (index < 0 || index >= _tabs.Count)
            return;

        var targetTab = _tabs[index];
        if (!targetTab.IsDirty)
        {
            CloseTabAt(index);
            return;
        }

        _hasPendingDirtyConfirmation = true;
        _pendingDirtyPrompt = $"'{targetTab.FileName}' has unsaved changes. Save before closing?";
        _pendingDirtySaveAction = () => SaveTabAt(index);
        _pendingDirtyProceedAction = () => CloseTabAt(index);
        _modals.TriggerUnsavedChangesModal();
    }

    public void SaveArtTabAt(int index)
    {
        if (index < 0 || index >= _artStudioPanel.Tabs.Count)
            return;

        var tab = _artStudioPanel.Tabs[index];
        _artStudioPanel.SaveArtTab(
            tab,
            _project,
            _renderer,
            HandleProjectAssetsChanged,
            msg => _statusMessage = msg);
    }

    public void RequestCloseArtTabAt(int index)
    {
        if (index < 0 || index >= _artStudioPanel.Tabs.Count)
            return;

        var targetTab = _artStudioPanel.Tabs[index];
        if (!targetTab.IsDirty)
        {
            _artStudioPanel.CloseArtTabAt(index, _renderer);
            return;
        }

        _artStudioPanel.CancelActiveStroke(_tabletInput);
        _hasPendingDirtyConfirmation = true;
        _pendingDirtyPrompt = $"'{targetTab.FileName}' has unsaved art changes. Save before closing?";
        _pendingDirtySaveAction = () => SaveArtTabAt(index);
        _pendingDirtyProceedAction = () => _artStudioPanel.CloseArtTabAt(index, _renderer);
        _modals.TriggerUnsavedChangesModal();
    }

    public void RequestLoadProject(MuteProject project)
    {
        if (!HasUnsavedChanges)
        {
            LoadProjectIntoWorkspace(project);
            return;
        }

        int dirtyCount = _tabs.Count(t => t.IsDirty) + _artStudioPanel.Tabs.Count(t => t.IsDirty);
        _hasPendingDirtyConfirmation = true;
        _pendingDirtyPrompt = $"Project '{_project.Settings.Title}' has {dirtyCount} unsaved file(s). Save before switching projects?";
        _pendingDirtySaveAction = SaveActiveProject;
        _pendingDirtyProceedAction = () => LoadProjectIntoWorkspace(project);
        _modals.TriggerUnsavedChangesModal();
    }

    public void RequestCloseApplication()
    {
        if (!HasUnsavedChanges)
        {
            PersistCurrentProjectSession();
            _isQuitRequested = true;
            return;
        }

        int dirtyCount = _tabs.Count(t => t.IsDirty) + _artStudioPanel.Tabs.Count(t => t.IsDirty);
        _hasPendingDirtyConfirmation = true;
        _pendingDirtyPrompt = $"Project '{_project.Settings.Title}' has {dirtyCount} unsaved file(s). Save before exiting Mute Engine?";
        _pendingDirtySaveAction = SaveActiveProject;
        _pendingDirtyProceedAction = () =>
        {
            PersistCurrentProjectSession();
            _isQuitRequested = true;
        };
        _modals.TriggerUnsavedChangesModal();
    }

    public void ResolvePendingDirtyConfirmation(DirtyModalResolution resolution)
    {
        if (!_hasPendingDirtyConfirmation)
            return;

        var saveAction = _pendingDirtySaveAction;
        var proceedAction = _pendingDirtyProceedAction;

        _hasPendingDirtyConfirmation = false;
        _pendingDirtyPrompt = string.Empty;
        _pendingDirtySaveAction = null;
        _pendingDirtyProceedAction = null;

        switch (resolution)
        {
            case DirtyModalResolution.SaveAndContinue:
                saveAction?.Invoke();
                proceedAction?.Invoke();
                break;

            case DirtyModalResolution.Discard:
                proceedAction?.Invoke();
                break;

            case DirtyModalResolution.Cancel:
                _statusMessage = "Cancelled.";
                break;
        }
    }

    public void LoadProjectIntoWorkspace(MuteProject project)
    {
        if (_isPlayLive || _isFullscreen)
            StopPlayLiveToInspect();

        if (_hasLoadedInitialProject)
        {
            PersistCurrentProjectSession();
        }

        _project = project;
        bool hasSavedSession = _settings.TryGetProjectSession(_project.RootDirectory, out var savedSession);

        _activeWorkspaceTab = MuteWorkspaceTab.StoryWriting;
        _selectedDirectoryRelative = "assets/bg";
        _projectDirectoryPanel.ResetWorkspaceState();
        _fileInspectorPanel.ResetCache();
        _projectDirectoryHasFocus = false;
        _editorHasFocus = false;
        _scriptEditorPanel.IsFindBarFocused = false;
        _scriptEditorPanel.DismissCompletionPopup();
        _artStudioPanel.ClearAllTabs(_renderer);
        _renderer.ClearTextureCache();
        _audio.ClearCache();
        _tabs.Clear();
        _activeTabIndex = -1;
        _scriptIndex = null;
        _settings.RecordOpenedProject(_project.RootDirectory);

        RestoreProjectSessionOrOpenDefaults(hasSavedSession, savedSession);

        _documentRevision++;
        ReevaluateCursorStateIfNeeded(force: true);

        _hasLoadedInitialProject = true;
        _lastObservedSessionHash = ComputeProjectSessionHash();
        _lastSavedSessionHash = _lastObservedSessionHash;
        _hasPersistedSessionOnce = hasSavedSession;
        _sessionAutosavePending = false;
        _sessionAutosaveDeadlineSeconds = -1.0;

        _statusMessage = $"Opened project '{_project.Settings.Title}' ({_project.RootDirectory})";
    }

    private void OpenDefaultProjectEntryScript()
    {
        string entryFull = Path.Combine(_project.RootDirectory, _project.Settings.EntryScript.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(entryFull))
        {
            OpenOrFocusScriptTab(entryFull);
        }
        else
        {
            var firstScript = _project.Entries.FirstOrDefault(
                e => !e.IsDirectory && !e.IsIgnored && e.Category == "scripts" && MuteAssetTypes.IsScriptFile(e.FileName));
            if (firstScript != null)
                OpenOrFocusScriptTab(firstScript.FullPath);
        }
    }

    private void RestoreProjectSessionOrOpenDefaults(bool hasSavedSession, MuteProjectSessionDto? session)
    {
        if (!hasSavedSession || session == null)
        {
            RebuildScriptIndexAndRefreshOpenTabs();
            OpenDefaultProjectEntryScript();
            return;
        }

        // 1. Restore open Story Writing / config tabs & per-tab cursor positions
        bool hadRememberedScriptTabs = session.ScriptTabs is { Count: > 0 };
        int restoredActiveScriptIdx = -1;
        int desiredScriptIdx = session.ActiveScriptTabIndex ?? int.MaxValue;

        if (hadRememberedScriptTabs)
        {
            for (int i = 0; i < session.ScriptTabs!.Count; i++)
            {
                var tabDto = session.ScriptTabs[i];
                if (!TryResolveProjectRelativePath(tabDto?.Path, out string fullScriptPath, out _) ||
                    !File.Exists(fullScriptPath) ||
                    !OpenScriptTab.IsEditableTextFile(fullScriptPath))
                {
                    continue;
                }

                string normalizedPath = Path.GetFullPath(fullScriptPath);
                if (_tabs.Any(t => string.Equals(t.FullPath, normalizedPath, StringComparison.OrdinalIgnoreCase)))
                    continue;

                string content = File.ReadAllText(normalizedPath);
                string[] rawLines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                if (rawLines.Length == 0)
                    rawLines = [string.Empty];

                var tab = new OpenScriptTab
                {
                    FullPath = normalizedPath,
                    FileName = Path.GetFileName(normalizedPath),
                    IsDirty = false,
                    CursorLine = Math.Max(0, tabDto!.CursorLine),
                    CursorCol = Math.Max(0, tabDto.CursorCol)
                };
                tab.Lines.AddRange(rawLines);
                tab.EnsureValidCursor();
                _tabs.Add(tab);

                if (i == desiredScriptIdx || (restoredActiveScriptIdx < 0 && i < desiredScriptIdx))
                {
                    restoredActiveScriptIdx = _tabs.Count - 1;
                }
            }
        }

        RebuildScriptIndexAndRefreshOpenTabs();

        if (_tabs.Count > 0)
        {
            _activeTabIndex = restoredActiveScriptIdx >= 0
                ? Math.Clamp(restoredActiveScriptIdx, 0, _tabs.Count - 1)
                : (_tabs.Count - 1);
            _tabs[_activeTabIndex].EnsureValidCursor();
            _scriptEditorPanel.RequestScrollToCursor();
        }
        else if (hadRememberedScriptTabs)
        {
            // All previously open script files were deleted/missing -> fall back to EntryScript
            OpenDefaultProjectEntryScript();
        }

        // 2. Restore open Art Studio (.mart) tabs, active layers, and camera zoom/pan
        if (session.ArtTabs is { Count: > 0 })
        {
            int restoredActiveArtIdx = -1;
            int desiredArtIdx = session.ActiveArtTabIndex ?? int.MaxValue;

            for (int i = 0; i < session.ArtTabs.Count; i++)
            {
                var artDto = session.ArtTabs[i];
                if (!TryResolveProjectRelativePath(artDto?.Path, out string fullArtPath, out _) ||
                    !MuteAssetTypes.IsArtFile(fullArtPath) ||
                    !File.Exists(fullArtPath))
                {
                    continue;
                }

                var openedArtTab = _artStudioPanel.OpenOrFocusArtTab(_project, fullArtPath, onStatusMessage: null);
                if (openedArtTab == null)
                    continue;

                if (artDto!.ActiveLayerId.HasValue &&
                    openedArtTab.Document.GetLayerById(artDto.ActiveLayerId.Value) != null)
                {
                    openedArtTab.Document.ActiveLayerId = artDto.ActiveLayerId.Value;
                }

                if (artDto.CameraZoom.HasValue &&
                    float.IsFinite(artDto.CameraZoom.Value) &&
                    artDto.CameraZoom.Value > 0.01f)
                {
                    openedArtTab.CameraZoom = Math.Clamp(artDto.CameraZoom.Value, 0.1f, 32.0f);
                    openedArtTab.CameraPan = new float2(
                        artDto.CameraPanX.HasValue && float.IsFinite(artDto.CameraPanX.Value) ? artDto.CameraPanX.Value : 0.0f,
                        artDto.CameraPanY.HasValue && float.IsFinite(artDto.CameraPanY.Value) ? artDto.CameraPanY.Value : 0.0f);
                    openedArtTab.CameraInitialized = true;
                }

                if (i == desiredArtIdx || (restoredActiveArtIdx < 0 && i < desiredArtIdx))
                {
                    restoredActiveArtIdx = _artStudioPanel.Tabs.Count - 1;
                }
            }

            if (_artStudioPanel.Tabs.Count > 0)
            {
                _artStudioPanel.ActiveTabIndex = restoredActiveArtIdx >= 0
                    ? Math.Clamp(restoredActiveArtIdx, 0, _artStudioPanel.Tabs.Count - 1)
                    : (_artStudioPanel.Tabs.Count - 1);
            }
        }

        // 3. Restore selected Project Directory folder & active top workspace tab
        string restoredDir = "assets/bg";
        if (TryResolveProjectRelativePath(session.SelectedDirectoryRelative, out string fullSelDir, out string normSelDir) &&
            Directory.Exists(fullSelDir))
        {
            restoredDir = normSelDir;
        }
        _selectedDirectoryRelative = restoredDir;

        bool restoreArtStudio = string.Equals(session.ActiveWorkspaceTab, "artStudio", StringComparison.OrdinalIgnoreCase);
        if (restoreArtStudio)
        {
            SwitchWorkspaceTab(MuteWorkspaceTab.ArtStudio);
            if (restoredDir.StartsWith("assets/bg", StringComparison.OrdinalIgnoreCase) ||
                restoredDir.StartsWith("assets/sprites", StringComparison.OrdinalIgnoreCase))
            {
                _selectedDirectoryRelative = restoredDir;
            }
            _editorHasFocus = false;
            _projectDirectoryHasFocus = false;
        }
        else
        {
            _activeWorkspaceTab = MuteWorkspaceTab.StoryWriting;
            _editorHasFocus = _tabs.Count > 0;
            _projectDirectoryHasFocus = false;
        }
    }

    public void PersistCurrentProjectSession(bool force = false)
    {
        int currentHash = ComputeProjectSessionHash();
        _lastObservedSessionHash = currentHash;
        _sessionAutosavePending = false;
        _sessionAutosaveDeadlineSeconds = -1.0;

        if (!force && _hasPersistedSessionOnce && currentHash == _lastSavedSessionHash)
            return;

        var scriptDtos = new List<MuteScriptTabSessionDto>(_tabs.Count);
        int? mappedActiveScriptIdx = null;
        for (int i = 0; i < _tabs.Count; i++)
        {
            var tab = _tabs[i];
            if (!TryGetProjectRelativePath(tab.FullPath, out string relScript))
                continue;

            tab.EnsureValidCursor();
            if (i == _activeTabIndex)
                mappedActiveScriptIdx = scriptDtos.Count;

            scriptDtos.Add(new MuteScriptTabSessionDto
            {
                Path = relScript,
                CursorLine = tab.CursorLine,
                CursorCol = tab.CursorCol
            });
        }

        if (mappedActiveScriptIdx == null && scriptDtos.Count > 0)
            mappedActiveScriptIdx = Math.Clamp(_activeTabIndex, 0, scriptDtos.Count - 1);

        var artDtos = new List<MuteArtTabSessionDto>(_artStudioPanel.Tabs.Count);
        int? mappedActiveArtIdx = null;
        for (int i = 0; i < _artStudioPanel.Tabs.Count; i++)
        {
            var artTab = _artStudioPanel.Tabs[i];
            if (!TryGetProjectRelativePath(artTab.FullPath, out string relArt))
                continue;

            if (i == _artStudioPanel.ActiveTabIndex)
                mappedActiveArtIdx = artDtos.Count;

            artDtos.Add(new MuteArtTabSessionDto
            {
                Path = relArt,
                ActiveLayerId = artTab.Document.ActiveLayerId,
                CameraZoom = artTab.CameraInitialized ? MathF.Round(artTab.CameraZoom, 4) : null,
                CameraPanX = artTab.CameraInitialized ? MathF.Round(artTab.CameraPan.X, 2) : null,
                CameraPanY = artTab.CameraInitialized ? MathF.Round(artTab.CameraPan.Y, 2) : null
            });
        }

        if (mappedActiveArtIdx == null && artDtos.Count > 0)
            mappedActiveArtIdx = Math.Clamp(_artStudioPanel.ActiveTabIndex, 0, artDtos.Count - 1);

        string normSelDir = MuteProjectFileOperations.NormalizeRelativePath(_selectedDirectoryRelative);
        if (string.IsNullOrEmpty(normSelDir))
            normSelDir = "assets/bg";

        var dto = new MuteProjectSessionDto
        {
            ActiveWorkspaceTab = _activeWorkspaceTab == MuteWorkspaceTab.ArtStudio ? "artStudio" : "storyWriting",
            SelectedDirectoryRelative = normSelDir,
            ScriptTabs = scriptDtos,
            ActiveScriptTabIndex = mappedActiveScriptIdx,
            ArtTabs = artDtos.Count > 0 ? artDtos : null,
            ActiveArtTabIndex = mappedActiveArtIdx
        };

        _settings.SetProjectSession(_project.RootDirectory, dto, saveImmediately: true);
        _lastSavedSessionHash = currentHash;
        _hasPersistedSessionOnce = true;
    }

    private void PollProjectSessionAutosave(double now)
    {
        if (!_hasLoadedInitialProject)
            return;

        int currentHash = ComputeProjectSessionHash();
        if (currentHash != _lastObservedSessionHash)
        {
            _lastObservedSessionHash = currentHash;
            _sessionAutosavePending = true;
            _sessionAutosaveDeadlineSeconds = now + SessionAutosaveDebounceSeconds;
        }

        if (_sessionAutosavePending && !_isPlayLive && now >= _sessionAutosaveDeadlineSeconds)
        {
            PersistCurrentProjectSession();
        }
    }

    private int ComputeProjectSessionHash()
    {
        var hc = new HashCode();
        hc.Add(_activeWorkspaceTab == MuteWorkspaceTab.ArtStudio);
        hc.Add(_selectedDirectoryRelative, StringComparer.OrdinalIgnoreCase);
        hc.Add(_activeTabIndex);
        hc.Add(_tabs.Count);
        for (int i = 0; i < _tabs.Count; i++)
        {
            var t = _tabs[i];
            hc.Add(t.FullPath, StringComparer.OrdinalIgnoreCase);
            hc.Add(t.CursorLine);
            hc.Add(t.CursorCol);
        }

        hc.Add(_artStudioPanel.ActiveTabIndex);
        hc.Add(_artStudioPanel.Tabs.Count);
        for (int i = 0; i < _artStudioPanel.Tabs.Count; i++)
        {
            var a = _artStudioPanel.Tabs[i];
            hc.Add(a.FullPath, StringComparer.OrdinalIgnoreCase);
            hc.Add(a.Document.ActiveLayerId);
            hc.Add(a.CameraInitialized);
            if (a.CameraInitialized)
            {
                hc.Add((int)MathF.Round(a.CameraZoom * 1000.0f));
                hc.Add((int)MathF.Round(a.CameraPan.X));
                hc.Add((int)MathF.Round(a.CameraPan.Y));
            }
        }

        return hc.ToHashCode();
    }

    private bool TryGetProjectRelativePath(string fullPath, out string normRel)
    {
        normRel = string.Empty;
        if (string.IsNullOrWhiteSpace(fullPath))
            return false;

        try
        {
            string rel = Path.GetRelativePath(_project.RootDirectory, Path.GetFullPath(fullPath));
            if (Path.IsPathRooted(rel))
                return false;

            string normalized = MuteProjectFileOperations.NormalizeRelativePath(rel);
            if (string.IsNullOrEmpty(normalized) ||
                !MuteProjectFileOperations.TryResolveSafeFullPath(_project, normalized, out _))
            {
                return false;
            }

            normRel = normalized;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool TryResolveProjectRelativePath(string? relativePath, out string fullPath, out string normalizedRel)
    {
        fullPath = string.Empty;
        normalizedRel = MuteProjectFileOperations.NormalizeRelativePath(relativePath);
        if (string.IsNullOrEmpty(normalizedRel))
            return false;

        try
        {
            if (!MuteProjectFileOperations.TryResolveSafeFullPath(_project, normalizedRel, out fullPath))
            {
                normalizedRel = string.Empty;
                return false;
            }

            return true;
        }
        catch
        {
            fullPath = string.Empty;
            normalizedRel = string.Empty;
            return false;
        }
    }

    public void OpenOrFocusScriptTab(string fullPath)
    {
        if (_isPlayLive)
            StopPlayLiveToInspect();

        string normalizedPath = Path.GetFullPath(fullPath);
        for (int i = 0; i < _tabs.Count; i++)
        {
            if (string.Equals(_tabs[i].FullPath, normalizedPath, StringComparison.OrdinalIgnoreCase))
            {
                _activeTabIndex = i;
                _editorHasFocus = true;
                _projectDirectoryHasFocus = false;
                return;
            }
        }

        string content = File.Exists(normalizedPath)
            ? File.ReadAllText(normalizedPath)
            : string.Empty;

        string[] rawLines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (rawLines.Length == 0)
            rawLines = [string.Empty];

        var tab = new OpenScriptTab
        {
            FullPath = normalizedPath,
            FileName = Path.GetFileName(normalizedPath),
            IsDirty = false,
            CursorLine = 0,
            CursorCol = 0
        };
        tab.Lines.AddRange(rawLines);
        tab.EnsureValidCursor();
        ReparseTabCore(tab);
        if (tab.DocumentKind == MuteDocumentKind.MuteScript)
        {
            tab.CursorLine = tab.Parsed.Beats.Count > 0
                ? Math.Clamp(tab.Parsed.Beats[0].Line, 0, Math.Max(0, tab.Lines.Count - 1))
                : 0;
        }
        tab.EnsureValidCursor();

        _tabs.Add(tab);
        _activeTabIndex = _tabs.Count - 1;
        _editorHasFocus = true;
        _projectDirectoryHasFocus = false;
        _documentRevision++;
    }

    public void HandleProjectPathsMovedOrRenamed(IReadOnlyList<MutePathMoveRecord> moves)
    {
        if (moves == null || moves.Count == 0)
            return;

        bool nonScriptChanged = false;
        foreach (var move in moves)
        {
            if (move.IsDirectory || !MuteAssetTypes.IsScriptFile(move.NewFullPath))
                nonScriptChanged = true;

            string oldFullNorm = Path.TrimEndingDirectorySeparator(Path.GetFullPath(move.OldFullPath));
            string newFullNorm = Path.TrimEndingDirectorySeparator(Path.GetFullPath(move.NewFullPath));
            string oldDirPrefix = oldFullNorm + Path.DirectorySeparatorChar;

            foreach (var tab in _tabs)
            {
                string tabFull = Path.GetFullPath(tab.FullPath);
                if (!move.IsDirectory && string.Equals(tabFull, oldFullNorm, StringComparison.OrdinalIgnoreCase))
                {
                    tab.FullPath = newFullNorm;
                    tab.FileName = Path.GetFileName(newFullNorm);
                }
                else if (move.IsDirectory && tabFull.StartsWith(oldDirPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string subPath = tabFull[oldDirPrefix.Length..];
                    string remapped = Path.Combine(newFullNorm, subPath);
                    tab.FullPath = remapped;
                    tab.FileName = Path.GetFileName(remapped);
                }
            }
        }

        _artStudioPanel.HandlePathsMovedOrRenamed(moves);
        _fileInspectorPanel.ResetCache();
        if (nonScriptChanged)
        {
            _renderer.PruneStaleFileTextures();
            _audio.PruneStaleCache(_project);
        }

        RebuildScriptIndexAndRefreshOpenTabs();

        _documentRevision++;
        ReevaluateCursorStateIfNeeded(force: true, preserveActiveAudition: true);
        PersistCurrentProjectSession();
    }

    public void HandleProjectPathsDeleted(IReadOnlyList<MuteDeletedEntryRecord> deleted)
    {
        if (deleted == null || deleted.Count == 0)
            return;

        for (int i = _tabs.Count - 1; i >= 0; i--)
        {
            string tabFull = Path.GetFullPath(_tabs[i].FullPath);
            bool isDeleted = false;
            foreach (var d in deleted)
            {
                string delFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(d.FullPath));
                string delDirPrefix = delFull + Path.DirectorySeparatorChar;
                if ((!d.IsDirectory && string.Equals(tabFull, delFull, StringComparison.OrdinalIgnoreCase)) ||
                    (d.IsDirectory && tabFull.StartsWith(delDirPrefix, StringComparison.OrdinalIgnoreCase)))
                {
                    isDeleted = true;
                    break;
                }
            }

            if (isDeleted)
                CloseTabAt(i);
        }

        _artStudioPanel.HandlePathsDeleted(deleted, _renderer);
        _fileInspectorPanel.ResetCache();
        _renderer.PruneStaleFileTextures();
        _audio.PruneStaleCache(_project);
        _scriptIndex = null;

        RebuildScriptIndexAndRefreshOpenTabs();

        _documentRevision++;
        ReevaluateCursorStateIfNeeded(force: true, preserveActiveAudition: true);
        PersistCurrentProjectSession();
    }

    private void HandleProjectAssetsChanged()
    {
        _fileInspectorPanel.ResetCache();
        _renderer.PruneStaleFileTextures();
        _audio.PruneStaleCache(_project);
        _scriptIndex = null;
        RebuildScriptIndexAndRefreshOpenTabs();
        _documentRevision++;
        ReevaluateCursorStateIfNeeded(force: true, preserveActiveAudition: true);
        PersistCurrentProjectSession();
    }

    private void RebuildScriptIndexAndRefreshOpenTabs()
    {
        Dictionary<string, IReadOnlyList<string>>? openOverrides = null;
        foreach (var t in _tabs)
        {
            openOverrides ??= new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            openOverrides[Path.GetFullPath(t.FullPath)] = t.Lines;
        }

        _scriptIndex = MuteProjectScriptIndex.Build(_project, openOverrides, previousIndex: _scriptIndex);
        foreach (var t in _tabs)
        {
            ReparseTabCore(t);
        }

        RefreshProjectDiagnosticsSnapshot();
    }

    private void RefreshProjectDiagnosticsSnapshot()
    {
        _projectDiagnostics.Clear();
        if (_scriptIndex != null)
        {
            _projectDiagnostics.AddRange(_scriptIndex.LintEntireProject());
        }
    }

    private void ReparseTab(OpenScriptTab tab)
    {
        RebuildScriptIndexAndRefreshOpenTabs();
    }

    private void ReparseTabCore(OpenScriptTab tab)
    {
        tab.EnsureValidCursor();
        tab.Parsed = tab.DocumentKind switch
        {
            MuteDocumentKind.ProjectJson => MuteConfigValidator.ParseAndValidateProjectJson(tab.Lines, tab.FullPath, _project, _scriptIndex),
            MuteDocumentKind.MuteIgnore => MuteConfigValidator.ParseAndValidateMuteIgnore(tab.Lines, tab.FullPath, _project),
            MuteDocumentKind.MuteCredits => MuteCreditsParser.ParseAsEditorScript(tab.Lines, tab.FullPath, _project),
            _ => _scriptIndex != null
                ? _scriptIndex.ParseAndLintScript(tab.Lines, tab.FullPath)
                : MuteParserAndLinter.ParseAndLint(tab.Lines, tab.FullPath, _project)
        };
    }

    private void SyncOpenProjectJsonFromSettings()
    {
        string projJsonFull = Path.GetFullPath(_project.ProjectFilePath);
        var openProjJson = _tabs.FirstOrDefault(t => string.Equals(Path.GetFullPath(t.FullPath), projJsonFull, StringComparison.OrdinalIgnoreCase));
        if (openProjJson != null && File.Exists(projJsonFull))
        {
            string raw = File.ReadAllText(projJsonFull);
            string[] lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            openProjJson.Lines.Clear();
            openProjJson.Lines.AddRange(lines.Length > 0 ? lines : [string.Empty]);
            openProjJson.EnsureValidCursor();
            openProjJson.MarkSaved();
        }

        RebuildScriptIndexAndRefreshOpenTabs();
        _documentRevision++;
    }

    public void SaveActiveProject()
    {
        string projJsonFull = Path.GetFullPath(_project.ProjectFilePath);
        var openProjJson = _tabs.FirstOrDefault(t => string.Equals(Path.GetFullPath(t.FullPath), projJsonFull, StringComparison.OrdinalIgnoreCase));
        if (openProjJson == null)
        {
            _project.SaveProjectMetadata();
        }

        int savedCount = 0;
        foreach (var tab in _tabs)
        {
            WriteAndMarkTabSaved(tab);
            savedCount++;
        }

        if (_artStudioPanel.Tabs.Count > 0)
        {
            savedCount += _artStudioPanel.SaveAllArtTabs(
                _project,
                _renderer,
                HandleProjectAssetsChanged,
                msg => _statusMessage = msg);
        }

        if (openProjJson != null)
        {
            _project.TryReloadMetadataFromJson(openProjJson.GetFullText(), out _);
        }

        RefreshWorkspaceAfterSave();
        _statusMessage = $"Saved project '{_project.Settings.Title}' and {savedCount} open file(s).";
    }

    private void WriteAndMarkTabSaved(OpenScriptTab tab)
    {
        if (_settings.EditorFormatOnSave && tab.FormatDocument())
        {
            ReparseTabCore(tab);
        }

        string? dir = Path.GetDirectoryName(tab.FullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(tab.FullPath, tab.GetFullText());
        tab.MarkSaved();
    }

    private void RefreshWorkspaceAfterSave()
    {
        _project.RefreshAssetRegistry();
        _fileInspectorPanel.ResetCache();
        _renderer.PruneStaleFileTextures();
        _audio.PruneStaleCache(_project);
        _scriptIndex = null;
        RebuildScriptIndexAndRefreshOpenTabs();
        _documentRevision++;
        ReevaluateCursorStateIfNeeded(force: true, preserveActiveAudition: true);
        PersistCurrentProjectSession();
    }

    private void FlushPendingBgmIfSettled()
    {
        if (!_pendingBgmSync || ClockSeconds() < _bgmSettleDeadlineSeconds)
            return;

        _pendingBgmSync = false;
        _audio.SyncStageAudio(_project, _stageState.ActiveBgm, triggerSfxKey: null);
    }

    private void ReevaluateCursorStateIfNeeded(
        bool force = false,
        PreviewEvaluationKind kind = PreviewEvaluationKind.PassiveSync,
        bool preserveActiveAudition = false)
    {
        var tab = ActiveTab;
        if (tab == null)
        {
            _stageState = new MuteStageState();
            _activeSfxTabPath = string.Empty;
            _activeSfxLine = -1;
            _activeSfxLocalBeatIndex = -1;
            _activeSfxResolvedKey = null;
            _pendingBgmSync = false;
            if (!(preserveActiveAudition && _audio.IsAuditioning))
            {
                _audio.SyncStageAudio(_project, desiredBgmKey: null, triggerSfxKey: null);
            }
            return;
        }

        tab.EnsureValidCursor();

        if (!force &&
            _lastEvaluatedTabIndex == _activeTabIndex &&
            _lastEvaluatedLine == tab.CursorLine &&
            _lastEvaluatedCol == tab.CursorCol &&
            _lastEvaluatedRevision == _documentRevision &&
            _lastEvaluatedTabRevision == tab.Revision)
        {
            return;
        }

        _lastEvaluatedTabIndex = _activeTabIndex;
        _lastEvaluatedLine = tab.CursorLine;
        _lastEvaluatedCol = tab.CursorCol;
        _lastEvaluatedRevision = _documentRevision;
        _lastEvaluatedTabRevision = tab.Revision;

        if (tab.DocumentKind != MuteDocumentKind.MuteScript)
        {
            return;
        }

        _stageState = MuteStoryEvaluator.EvaluateAtCursor(
            tab.Parsed,
            tab.CursorLine,
            tab.CursorCol,
            _scriptIndex);

        int curLine = tab.CursorLine;
        int curLocalBeat = _stageState.ActiveCursorLineLocalBeatIndex;
        string? rawSfx = _stageState.LastSfx;
        string? resolvedSfx = (!string.IsNullOrEmpty(rawSfx) &&
                               _project.ResolvedAssetPaths.ContainsKey($"sfx.{rawSfx}"))
            ? rawSfx
            : null;

        bool sameTab = string.Equals(_activeSfxTabPath, tab.FullPath, StringComparison.OrdinalIgnoreCase);
        bool enteredDifferentBeat = !sameTab ||
                                    curLine != _activeSfxLine ||
                                    curLocalBeat != _activeSfxLocalBeatIndex;
        bool movedForward = sameTab &&
                            (curLine > _activeSfxLine ||
                             (curLine == _activeSfxLine && curLocalBeat > _activeSfxLocalBeatIndex));

        bool shouldPlaySfx = kind switch
        {
            PreviewEvaluationKind.ForwardStep => movedForward && resolvedSfx != null,
            PreviewEvaluationKind.DirectJump => enteredDifferentBeat && resolvedSfx != null,
            PreviewEvaluationKind.TextEdit => resolvedSfx != null &&
                                              !string.Equals(resolvedSfx, _activeSfxResolvedKey, StringComparison.OrdinalIgnoreCase),
            _ => false
        };

        _activeSfxTabPath = tab.FullPath;
        _activeSfxLine = curLine;
        _activeSfxLocalBeatIndex = curLocalBeat;
        _activeSfxResolvedKey = resolvedSfx;

        string? sfxTrigger = shouldPlaySfx ? resolvedSfx : null;

        if (kind == PreviewEvaluationKind.RepeatedNavigation)
        {
            _pendingBgmSync = true;
            _bgmSettleDeadlineSeconds = ClockSeconds() + BgmRepeatSettleSeconds;
        }
        else
        {
            _pendingBgmSync = false;
            if (!(preserveActiveAudition && _audio.IsAuditioning))
            {
                _audio.SyncStageAudio(_project, _stageState.ActiveBgm, sfxTrigger);
            }
        }
    }

    public void DrawStudioWorkspace()
    {
        DrainPendingInputs();

        var io = ImGui.GetIO();
        float2 displaySize = io.DisplaySize;
        if (displaySize.X <= 4.0f || displaySize.Y <= 4.0f)
            return;

        double now = ClockSeconds();

        if (_isFullscreen && _isPlayLive)
        {
            _stagePreviewPanel.DrawFullscreen(
                displaySize,
                now,
                _fullscreenEnteredAtSeconds,
                _project,
                _livePlayer.CurrentStage,
                _livePlayer,
                IsSkipKeyHeld(),
                _settings.PreviewResolution,
                _settings.PreviewCrispUi,
                _renderer,
                HandleStageCanvasClick,
                raw => SubmitLiveTextInput(raw),
                idx => SubmitLiveChoiceInput(idx),
                () => HandlePlayLiveRollback(),
                () => HandlePlayLiveRollForward(),
                _creditsOverlay);
            return;
        }

        const float topBarHeight = 28.0f;
        const float bottomStatusHeight = 24.0f;
        float workspaceHeight = MathF.Max(80.0f, displaySize.Y - topBarHeight - bottomStatusHeight);

        // 1. Top Toolbar (with Workspace Tabs: Full Preview, Story Writing, Art Studio)
        _modals.DrawTopToolbar(
            displaySize.X,
            topBarHeight,
            _project,
            _renderer.BackendName,
            TryGetEngineIconTexture,
            SaveActiveProject,
            RequestLoadProject,
            msg => _statusMessage = msg,
            TryPickFolderWithNativeDialog,
            () => FormatActiveScript(),
            _settings,
            _guidePanel.IsOpen,
            () => _guidePanel.Toggle(),
            _activeWorkspaceTab,
            SwitchWorkspaceTab,
            () => ResolvePlayerTemplateDirectory(),
            () => _ = TestPackedBuild());

        MuteStageState displayedStage = _isPlayLive ? _livePlayer.CurrentStage : _stageState;

        if (_activeWorkspaceTab == MuteWorkspaceTab.FullPreview)
        {
            // Full Preview Tab: Entire workspace view dedicated to displaying the Preview's screen,
            // while also following Play Live / Code Inspect from the Story Writing tab.
            _stagePreviewPanel.DrawDocked(
                0,
                topBarHeight,
                displaySize.X,
                workspaceHeight,
                now,
                _project,
                displayedStage,
                _isPlayLive ? _livePlayer : null,
                _isPlayLive,
                IsSkipKeyHeld(),
                _settings.PreviewResolution,
                _settings.PreviewScaleMode,
                _settings.PreviewCrispUi,
                _audio,
                _renderer,
                TryGetEngineIconTexture,
                TogglePlayLive,
                TogglePreviewScaleMode,
                SetPreviewResolution,
                SetPreviewCrispUi,
                EnterFullscreenPlayLive,
                HandleStageCanvasClick,
                PersistAudioSettings,
                raw => SubmitLiveTextInput(raw),
                idx => SubmitLiveChoiceInput(idx),
                () => HandlePlayLiveRollback(),
                () => HandlePlayLiveRollForward(),
                _creditsOverlay);
        }
        else if (_activeWorkspaceTab == MuteWorkspaceTab.ArtStudio)
        {
            DrawArtStudioWorkspace(displaySize, topBarHeight, workspaceHeight, now);
        }
        else
        {
            _leftPanelRatio = Math.Clamp(_leftPanelRatio, 0.22f, 0.78f);
            _leftTopRatio = Math.Clamp(_leftTopRatio, 0.20f, 0.80f);
            _leftInspectorRatio = Math.Clamp(_leftInspectorRatio, 0.20f, 0.75f);
            _rightTopRatio = Math.Clamp(_rightTopRatio, 0.25f, 0.85f);

            float splitX = MathF.Floor(displaySize.X * _leftPanelRatio);
            float rightWidth = MathF.Max(80.0f, displaySize.X - splitX);

            float leftPreviewHeight = MathF.Floor(workspaceHeight * _leftTopRatio);
            float leftLowerHeight = MathF.Max(68.0f, workspaceHeight - leftPreviewHeight);
            leftPreviewHeight = MathF.Max(40.0f, workspaceHeight - leftLowerHeight);

            float leftInspectorHeight;
            if (!_fileInspectorPanel.IsExpanded)
            {
                leftInspectorHeight = MathF.Min(FileInspectorPanel.CollapsedHeaderHeight, MathF.Max(24.0f, leftLowerHeight - 40.0f));
            }
            else
            {
                leftInspectorHeight = MathF.Floor(leftLowerHeight * _leftInspectorRatio);
                leftInspectorHeight = Math.Clamp(leftInspectorHeight, 84.0f, MathF.Max(84.0f, leftLowerHeight - 80.0f));
            }
            float leftDirectoryHeight = MathF.Max(40.0f, leftLowerHeight - leftInspectorHeight);

            float rightTopHeight = MathF.Floor(workspaceHeight * _rightTopRatio);
            float rightBottomHeight = MathF.Max(40.0f, workspaceHeight - rightTopHeight);

            // 2. Right Panel, Top Side: Tabs + Script Editor + Bottom Cursor Bar
            // (Drawn before ProjectDirectory so drag-and-drop hints & release consumption run on the exact frame)
            int? activeLiveLine = _isPlayLive ? _livePlayer.CurrentLine : null;
            bool editorHadFocusBefore = _editorHasFocus;
            _scriptEditorPanel.Draw(
                splitX,
                topBarHeight,
                rightWidth,
                rightTopHeight,
                _tabs,
                ref _activeTabIndex,
                ref _editorHasFocus,
                _settings.EditorWordWrap,
                _settings.EditorQuickSuggestions,
                _project,
                RequestCloseTabAt,
                () => _modals.TriggerNewScriptModal($"scene_{_tabs.Count + 1}{MuteAssetTypes.ScriptExtension}"),
                () =>
                {
                    _projectDirectoryHasFocus = false;
                    if (_isPlayLive)
                    {
                        StopPlayLiveToInspect();
                    }
                    ReevaluateCursorStateIfNeeded(
                        force: true,
                        kind: (_scriptEditorPanel.IsMouseSelecting && ActiveTab?.HasSelection == true)
                            ? PreviewEvaluationKind.PassiveSync
                            : PreviewEvaluationKind.DirectJump);
                },
                tab =>
                {
                    _projectDirectoryHasFocus = false;
                    if (_isPlayLive)
                    {
                        StopPlayLiveToInspect();
                    }
                    MarkTabEdited(tab, refreshCompletions: false, evalKind: PreviewEvaluationKind.TextEdit);
                },
                TryGetEngineIconTexture,
                activeLiveLine,
                _projectDirectoryPanel,
                OpenOrFocusScriptTab,
                msg => _statusMessage = msg,
                () => FormatActiveScript(),
                _scriptIndex,
                NavigateToStoryline,
                text => ClipboardSetter?.Invoke(text),
                () => ClipboardProvider?.Invoke());

            if (!editorHadFocusBefore && _editorHasFocus)
            {
                _projectDirectoryHasFocus = false;
            }

            // 3. Right Panel, Bottom Side: Errors and Warnings
            DiagnosticsPanel.Draw(
                splitX,
                topBarHeight + rightTopHeight,
                rightWidth,
                rightBottomHeight,
                ActiveTab,
                _settings.DiagnosticsWordWrap,
                (line, col) =>
                {
                    var tab = ActiveTab;
                    if (tab != null)
                    {
                        if (_isPlayLive)
                        {
                            StopPlayLiveToInspect();
                        }
                        tab.CursorLine = Math.Clamp(line, 0, Math.Max(0, tab.Lines.Count - 1));
                        tab.CursorCol = Math.Clamp(col, 0, tab.Lines[tab.CursorLine].Length);
                        _editorHasFocus = true;
                        _projectDirectoryHasFocus = false;
                        _scriptEditorPanel.RequestScrollToCursor();
                        ReevaluateCursorStateIfNeeded(force: true, kind: PreviewEvaluationKind.DirectJump);
                    }
                },
                _projectDiagnostics,
                ActivateDiagnostic);

            // 4. Left Panel, Top Side: Stage Preview
            _stagePreviewPanel.DrawDocked(
                0,
                topBarHeight,
                splitX,
                leftPreviewHeight,
                now,
                _project,
                displayedStage,
                _isPlayLive ? _livePlayer : null,
                _isPlayLive,
                IsSkipKeyHeld(),
                _settings.PreviewResolution,
                _settings.PreviewScaleMode,
                _settings.PreviewCrispUi,
                _audio,
                _renderer,
                TryGetEngineIconTexture,
                TogglePlayLive,
                TogglePreviewScaleMode,
                SetPreviewResolution,
                SetPreviewCrispUi,
                EnterFullscreenPlayLive,
                HandleStageCanvasClick,
                PersistAudioSettings,
                raw => SubmitLiveTextInput(raw),
                idx => SubmitLiveChoiceInput(idx),
                () => HandlePlayLiveRollback(),
                () => HandlePlayLiveRollForward(),
                _creditsOverlay);

            // 5. Left Panel, Middle Side: Project Directory
            _projectDirectoryPanel.Draw(
                0,
                topBarHeight + leftPreviewHeight,
                splitX,
                leftDirectoryHeight,
                now,
                _project,
                _tabs,
                _audio,
                _renderer,
                ref _selectedDirectoryRelative,
                ref _projectDirectoryHasFocus,
                ref _editorHasFocus,
                TryGetEngineIconTexture,
                () =>
                {
                    _project.RefreshAssetRegistry();
                    HandleProjectAssetsChanged();
                },
                OpenOrFocusScriptTab,
                HandleProjectPathsMovedOrRenamed,
                HandleProjectPathsDeleted,
                HandleProjectAssetsChanged,
                text => ClipboardSetter?.Invoke(text),
                msg => _statusMessage = msg,
                artStudioScopeOnly: false,
                onOpenArtFile: OpenOrFocusArtTab);

            // 6. Left Panel, Bottom Side: Collapsible File Inspector (Image Viewer / Script Viewer / Audio Waveform Player)
            bool inspectorWasExpanded = _fileInspectorPanel.IsExpanded;
            _fileInspectorPanel.Draw(
                0,
                topBarHeight + leftPreviewHeight + leftDirectoryHeight,
                splitX,
                leftInspectorHeight,
                _project,
                _projectDirectoryPanel,
                _tabs,
                _renderer,
                _audio,
                TryGetEngineIconTexture,
                OpenOrFocusScriptTab,
                OpenScriptTabAtLine,
                () => _modals.TriggerProjectSettingsModal(),
                text => ClipboardSetter?.Invoke(text),
                msg => _statusMessage = msg,
                OpenOrFocusArtTab);
            if (_fileInspectorPanel.IsExpanded != inspectorWasExpanded)
            {
                PersistWorkspaceLayout();
            }

            // 7. Resizable Panel Splitters
            HandleResizableSplitters(
                displaySize,
                topBarHeight,
                workspaceHeight,
                splitX,
                leftPreviewHeight,
                leftLowerHeight,
                leftDirectoryHeight,
                rightTopHeight);
        }

        // 8. Bottom Status Bar
        DrawBottomStatusBar(displaySize.X, displaySize.Y, bottomStatusHeight);

        // 9. Developer Guide Popover / Pinned Window
        bool guideWasPinned = _guidePanel.IsPinned;
        _guidePanel.Draw(
            displaySize,
            topBarHeight,
            now,
            _modals.LastGuideButtonMin,
            _modals.LastGuideButtonMax,
            text => ClipboardSetter?.Invoke(text),
            msg => _statusMessage = msg,
            TryGetEngineIconTexture);
        if (_guidePanel.IsPinned != guideWasPinned)
        {
            PersistWorkspaceLayout();
        }

        // 10. Modals
        _modals.DrawModals(
            _project,
            _settings,
            _nfdInitialized,
            SaveActiveProject,
            RequestLoadProject,
            OpenOrFocusScriptTab,
            msg => _statusMessage = msg,
            TryPickFolderWithNativeDialog,
            SyncOpenProjectJsonFromSettings,
            ApplyLayoutFromSettings,
            _hasPendingDirtyConfirmation,
            _pendingDirtyPrompt,
            ResolvePendingDirtyConfirmation,
            onRestoreDefaultBrushPresets: () => _artStudioPanel.RestoreDefaultBrushPresets(_renderer, _settings, msg => _statusMessage = msg),
            onExportReleaseBundle: (outDir, tplDir, portable, fullscreen) => ExportReleaseBundle(outDir, tplDir, portable, fullscreen),
            onTestPackedBuild: tplDir => TestPackedBuild(tplDir),
            onPackMpakOnly: PackObfuscatedArchive);
    }

    private void HandleResizableSplitters(
        float2 displaySize,
        float topBarHeight,
        float workspaceHeight,
        float splitX,
        float leftPreviewHeight,
        float leftLowerHeight,
        float leftDirectoryHeight,
        float rightTopHeight)
    {
        if (ImGui.IsPopupOpen(""u8, ImGuiPopupFlags.AnyPopupId) ||
            _guidePanel.IsPointInsideOpenWindow(ImGui.GetIO().MousePos, padding: 6.0f))
        {
            _draggingCenterVertical = false;
            _draggingLeftHorizontal = false;
            _draggingLeftInspectorHorizontal = false;
            _draggingRightHorizontal = false;
            return;
        }

        var io = ImGui.GetIO();
        float2 mp = io.MousePos;
        bool lmbDown = ImGui.IsMouseDown(ImGuiMouseButton.Left);
        bool lmbClicked = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        var fgDl = ImGui.GetForegroundDrawList();
        const float grabHalf = 5.0f;

        bool wasDragging = _draggingCenterVertical || _draggingLeftHorizontal ||
                           _draggingLeftInspectorHorizontal || _draggingRightHorizontal;

        if (!lmbDown)
        {
            if (wasDragging)
            {
                PersistWorkspaceLayout();
            }

            _draggingCenterVertical = false;
            _draggingLeftHorizontal = false;
            _draggingLeftInspectorHorizontal = false;
            _draggingRightHorizontal = false;
        }

        bool anySplitterDragging = _draggingCenterVertical || _draggingLeftHorizontal ||
                                   _draggingLeftInspectorHorizontal || _draggingRightHorizontal;
        if (!anySplitterDragging && (ImGui.IsAnyItemActive() || _scriptEditorPanel.IsMouseSelecting || _projectDirectoryPanel.IsDragging))
            return;

        // 1. Center Vertical Splitter
        bool hoverCenter = MathF.Abs(mp.X - splitX) <= grabHalf &&
                           mp.Y >= topBarHeight && mp.Y <= (topBarHeight + workspaceHeight);
        if (hoverCenter || _draggingCenterVertical)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);
            fgDl.AddLine(
                new float2(splitX, topBarHeight),
                new float2(splitX, topBarHeight + workspaceHeight),
                MuteStudioTheme.SplitterHoverColor,
                2.0f);
            if (lmbClicked)
                _draggingCenterVertical = true;
        }
        if (_draggingCenterVertical && lmbDown)
        {
            _leftPanelRatio = MuteStudioSettings.ClampLeftPanelRatio(mp.X / MathF.Max(1.0f, displaySize.X));
        }

        // 2. Left Top Horizontal Splitter (between Stage Preview & Project Directory)
        float leftSplitY = topBarHeight + leftPreviewHeight;
        bool hoverLeftH = mp.X >= 0 && mp.X <= splitX && MathF.Abs(mp.Y - leftSplitY) <= grabHalf;
        if (hoverLeftH || _draggingLeftHorizontal)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNS);
            fgDl.AddLine(
                new float2(0, leftSplitY),
                new float2(splitX, leftSplitY),
                MuteStudioTheme.SplitterHoverColor,
                2.0f);
            if (lmbClicked)
                _draggingLeftHorizontal = true;
        }
        if (_draggingLeftHorizontal && lmbDown)
        {
            _leftTopRatio = MuteStudioSettings.ClampLeftTopRatio((mp.Y - topBarHeight) / MathF.Max(1.0f, workspaceHeight));
        }

        // 3. Left Lower Horizontal Splitter (between Project Directory & File Inspector, when expanded)
        if (_fileInspectorPanel.IsExpanded)
        {
            float leftInspSplitY = topBarHeight + leftPreviewHeight + leftDirectoryHeight;
            bool hoverLeftInspH = mp.X >= 0 && mp.X <= splitX && MathF.Abs(mp.Y - leftInspSplitY) <= grabHalf;
            if (hoverLeftInspH || _draggingLeftInspectorHorizontal)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNS);
                fgDl.AddLine(
                    new float2(0, leftInspSplitY),
                    new float2(splitX, leftInspSplitY),
                    MuteStudioTheme.SplitterHoverColor,
                    2.0f);
                if (lmbClicked)
                    _draggingLeftInspectorHorizontal = true;
            }
            if (_draggingLeftInspectorHorizontal && lmbDown)
            {
                float lowerTopY = topBarHeight + leftPreviewHeight;
                float newDirRatio = (mp.Y - lowerTopY) / MathF.Max(1.0f, leftLowerHeight);
                _leftInspectorRatio = MuteStudioSettings.ClampLeftInspectorRatio(1.0f - newDirRatio);
            }
        }

        // 4. Right Horizontal Splitter (between Script Editor & Errors/Warnings)
        float rightSplitY = topBarHeight + rightTopHeight;
        bool hoverRightH = mp.X >= splitX && mp.X <= displaySize.X && MathF.Abs(mp.Y - rightSplitY) <= grabHalf;
        if (hoverRightH || _draggingRightHorizontal)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNS);
            fgDl.AddLine(
                new float2(splitX, rightSplitY),
                new float2(displaySize.X, rightSplitY),
                MuteStudioTheme.SplitterHoverColor,
                2.0f);
            if (lmbClicked)
                _draggingRightHorizontal = true;
        }
        if (_draggingRightHorizontal && lmbDown)
        {
            _rightTopRatio = MuteStudioSettings.ClampRightTopRatio((mp.Y - topBarHeight) / MathF.Max(1.0f, workspaceHeight));
        }
    }

    private void DrawArtStudioWorkspace(
        float2 displaySize,
        float topBarHeight,
        float workspaceHeight,
        double now)
    {
        _artLeftColumnRatio = Math.Clamp(_artLeftColumnRatio, 0.16f, 0.34f);
        _artRightColumnRatio = Math.Clamp(_artRightColumnRatio, 0.18f, 0.36f);
        _artRightColorRatio = Math.Clamp(_artRightColorRatio, 0.24f, 0.45f);
        _artRightLayersRatio = Math.Clamp(_artRightLayersRatio, 0.22f, 0.45f);

        float leftColW = MathF.Floor(displaySize.X * _artLeftColumnRatio);
        float rightColW = MathF.Floor(displaySize.X * _artRightColumnRatio);
        float centerColW = MathF.Max(180.0f, displaySize.X - leftColW - rightColW);
        float rightColX = leftColW + centerColW;

        float leftInspectorHeight;
        if (!_fileInspectorPanel.IsExpanded)
        {
            leftInspectorHeight = MathF.Min(FileInspectorPanel.CollapsedHeaderHeight, MathF.Max(24.0f, workspaceHeight - 60.0f));
        }
        else
        {
            leftInspectorHeight = MathF.Floor(workspaceHeight * _leftInspectorRatio);
            leftInspectorHeight = Math.Clamp(leftInspectorHeight, 84.0f, MathF.Max(84.0f, workspaceHeight - 100.0f));
        }
        float leftDirectoryHeight = MathF.Max(60.0f, workspaceHeight - leftInspectorHeight);

        float rightColorH = MathF.Floor(workspaceHeight * _artRightColorRatio);
        float rightLayersH = MathF.Floor(workspaceHeight * _artRightLayersRatio);
        float rightBottomH = MathF.Max(90.0f, workspaceHeight - rightColorH - rightLayersH);

        // 1. Left Column, Top: Scoped Art Directory (assets/bg and assets/sprites/* only)
        _projectDirectoryPanel.Draw(
            0,
            topBarHeight,
            leftColW,
            leftDirectoryHeight,
            now,
            _project,
            _tabs,
            _audio,
            _renderer,
            ref _selectedDirectoryRelative,
            ref _projectDirectoryHasFocus,
            ref _editorHasFocus,
            TryGetEngineIconTexture,
            () =>
            {
                _project.RefreshAssetRegistry();
                HandleProjectAssetsChanged();
            },
            OpenOrFocusScriptTab,
            HandleProjectPathsMovedOrRenamed,
            HandleProjectPathsDeleted,
            HandleProjectAssetsChanged,
            text => ClipboardSetter?.Invoke(text),
            msg => _statusMessage = msg,
            artStudioScopeOnly: true,
            onOpenArtFile: OpenOrFocusArtTab,
            onCreateNewArtFile: () => _artStudioPanel.TriggerNewArtModal(_project, _selectedDirectoryRelative));

        // 2. Left Column, Bottom: Collapsible File Inspector
        bool inspectorWasExpanded = _fileInspectorPanel.IsExpanded;
        _fileInspectorPanel.Draw(
            0,
            topBarHeight + leftDirectoryHeight,
            leftColW,
            leftInspectorHeight,
            _project,
            _projectDirectoryPanel,
            _tabs,
            _renderer,
            _audio,
            TryGetEngineIconTexture,
            OpenOrFocusScriptTab,
            OpenScriptTabAtLine,
            () => _modals.TriggerProjectSettingsModal(),
            text => ClipboardSetter?.Invoke(text),
            msg => _statusMessage = msg,
            OpenOrFocusArtTab);
        if (_fileInspectorPanel.IsExpanded != inspectorWasExpanded)
        {
            PersistWorkspaceLayout();
        }

        // Clear Art Directory keyboard focus whenever the user clicks in the Art Studio center canvas or right panels
        if ((ImGui.IsMouseClicked(ImGuiMouseButton.Left) ||
             ImGui.IsMouseClicked(ImGuiMouseButton.Right) ||
             ImGui.IsMouseClicked(ImGuiMouseButton.Middle)) &&
            ImGui.GetIO().MousePos.X >= leftColW &&
            !ImGui.IsPopupOpen(""u8, ImGuiPopupFlags.AnyPopupId))
        {
            _projectDirectoryHasFocus = false;
        }

        // 3. Center Canvas Workspace + Right Pane (Color Selector, Layers, Brush Presets & Tool Options)
        _artStudioPanel.DrawCenterAndRightColumns(
            leftColW,
            topBarHeight,
            centerColW,
            rightColX,
            rightColW,
            workspaceHeight,
            rightColorH,
            rightLayersH,
            rightBottomH,
            now,
            _project,
            _renderer,
            _tabletInput,
            _settings,
            _selectedDirectoryRelative,
            TryGetEngineIconTexture,
            HandleProjectAssetsChanged,
            msg => _statusMessage = msg,
            RequestCloseArtTabAt);

        // 4. Art Studio Column Splitters
        HandleArtStudioSplitters(
            displaySize,
            topBarHeight,
            workspaceHeight,
            leftColW,
            rightColX,
            leftDirectoryHeight,
            rightColorH,
            rightLayersH);
    }

    private void HandleArtStudioSplitters(
        float2 displaySize,
        float topBarHeight,
        float workspaceHeight,
        float leftColW,
        float rightColX,
        float leftDirectoryHeight,
        float rightColorH,
        float rightLayersH)
    {
        if (ImGui.IsPopupOpen(""u8, ImGuiPopupFlags.AnyPopupId) ||
            _guidePanel.IsPointInsideOpenWindow(ImGui.GetIO().MousePos, padding: 6.0f))
        {
            _draggingArtLeftVertical = false;
            _draggingArtRightVertical = false;
            _draggingArtRightTopHorizontal = false;
            _draggingArtRightBottomHorizontal = false;
            _draggingLeftInspectorHorizontal = false;
            return;
        }

        var io = ImGui.GetIO();
        float2 mp = io.MousePos;
        bool lmbDown = ImGui.IsMouseDown(ImGuiMouseButton.Left);
        bool lmbClicked = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        var fgDl = ImGui.GetForegroundDrawList();
        const float grabHalf = 5.0f;

        if (!lmbDown)
        {
            _draggingArtLeftVertical = false;
            _draggingArtRightVertical = false;
            _draggingArtRightTopHorizontal = false;
            _draggingArtRightBottomHorizontal = false;
            _draggingLeftInspectorHorizontal = false;
        }

        bool anyArtSplitterDragging = _draggingArtLeftVertical || _draggingArtRightVertical ||
                                      _draggingArtRightTopHorizontal || _draggingArtRightBottomHorizontal ||
                                      _draggingLeftInspectorHorizontal;
        if (!anyArtSplitterDragging && (ImGui.IsAnyItemActive() || _projectDirectoryPanel.IsDragging))
            return;

        // 1. Left Column Vertical Splitter
        bool hoverLeftV = MathF.Abs(mp.X - leftColW) <= grabHalf &&
                          mp.Y >= topBarHeight && mp.Y <= (topBarHeight + workspaceHeight);
        if (hoverLeftV || _draggingArtLeftVertical)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);
            fgDl.AddLine(new float2(leftColW, topBarHeight), new float2(leftColW, topBarHeight + workspaceHeight), MuteStudioTheme.SplitterHoverColor, 2.0f);
            if (lmbClicked)
                _draggingArtLeftVertical = true;
        }
        if (_draggingArtLeftVertical && lmbDown)
        {
            _artLeftColumnRatio = Math.Clamp(mp.X / MathF.Max(1.0f, displaySize.X), 0.16f, 0.34f);
        }

        // 2. Right Column Vertical Splitter
        bool hoverRightV = MathF.Abs(mp.X - rightColX) <= grabHalf &&
                           mp.Y >= topBarHeight && mp.Y <= (topBarHeight + workspaceHeight);
        if (hoverRightV || _draggingArtRightVertical)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);
            fgDl.AddLine(new float2(rightColX, topBarHeight), new float2(rightColX, topBarHeight + workspaceHeight), MuteStudioTheme.SplitterHoverColor, 2.0f);
            if (lmbClicked)
                _draggingArtRightVertical = true;
        }
        if (_draggingArtRightVertical && lmbDown)
        {
            _artRightColumnRatio = Math.Clamp((displaySize.X - mp.X) / MathF.Max(1.0f, displaySize.X), 0.18f, 0.36f);
        }

        // 3. Left Column Horizontal Splitter (Project Directory vs File Inspector)
        if (_fileInspectorPanel.IsExpanded)
        {
            float leftInspY = topBarHeight + leftDirectoryHeight;
            bool hoverLeftInsp = mp.X >= 0 && mp.X <= leftColW && MathF.Abs(mp.Y - leftInspY) <= grabHalf;
            if (hoverLeftInsp || _draggingLeftInspectorHorizontal)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNS);
                fgDl.AddLine(new float2(0, leftInspY), new float2(leftColW, leftInspY), MuteStudioTheme.SplitterHoverColor, 2.0f);
                if (lmbClicked)
                    _draggingLeftInspectorHorizontal = true;
            }
            if (_draggingLeftInspectorHorizontal && lmbDown)
            {
                float newDirRatio = (mp.Y - topBarHeight) / MathF.Max(1.0f, workspaceHeight);
                _leftInspectorRatio = MuteStudioSettings.ClampLeftInspectorRatio(1.0f - newDirRatio);
            }
        }

        // 4. Right Column Top Horizontal Splitter (Color Selector vs Layers)
        float rightTopY = topBarHeight + rightColorH;
        bool hoverRightTopH = mp.X >= rightColX && mp.X <= displaySize.X && MathF.Abs(mp.Y - rightTopY) <= grabHalf;
        if (hoverRightTopH || _draggingArtRightTopHorizontal)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNS);
            fgDl.AddLine(new float2(rightColX, rightTopY), new float2(displaySize.X, rightTopY), MuteStudioTheme.SplitterHoverColor, 2.0f);
            if (lmbClicked)
                _draggingArtRightTopHorizontal = true;
        }
        if (_draggingArtRightTopHorizontal && lmbDown)
        {
            _artRightColorRatio = Math.Clamp((mp.Y - topBarHeight) / MathF.Max(1.0f, workspaceHeight), 0.24f, 0.45f);
        }

        // 5. Right Column Bottom Horizontal Splitter (Layers vs Brush Presets / Tool Options)
        float rightBottomY = topBarHeight + rightColorH + rightLayersH;
        bool hoverRightBottomH = mp.X >= rightColX && mp.X <= displaySize.X && MathF.Abs(mp.Y - rightBottomY) <= grabHalf;
        if (hoverRightBottomH || _draggingArtRightBottomHorizontal)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNS);
            fgDl.AddLine(new float2(rightColX, rightBottomY), new float2(displaySize.X, rightBottomY), MuteStudioTheme.SplitterHoverColor, 2.0f);
            if (lmbClicked)
                _draggingArtRightBottomHorizontal = true;
        }
        if (_draggingArtRightBottomHorizontal && lmbDown)
        {
            _artRightLayersRatio = Math.Clamp((mp.Y - topBarHeight - rightColorH) / MathF.Max(1.0f, workspaceHeight), 0.22f, 0.45f);
        }
    }

    private void DrawBottomStatusBar(float width, float displayHeight, float barHeight)
    {
        ImGui.SetNextWindowPos(new float2(0, displayHeight - barHeight), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, barHeight), ImGuiCond.Always);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings |
                    ImGuiWindowFlags.NoBringToFrontOnFocus;

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(8.0f, 4.0f));
        if (ImGui.Begin("##MuteBottomStatusBar", flags))
        {
            ImGui.Text(_statusMessage);
        }
        ImGui.End();
        ImGui.PopStyleVar();
    }

    private void OnWindowKey(GlfwWindow window, GlfwKey key, int scancode, GlfwKeyAction action, GlfwModifier mods)
    {
        if (action is not GlfwKeyAction.Press and not GlfwKeyAction.Repeat)
            return;

        // Enqueue only — never call ImGui.* inside Glfw.PollEvents() outside NewFrame()!
        bool isRepeat = (action == GlfwKeyAction.Repeat);
        _pendingInputs.Add(new PendingEditorInput(IsChar: false, Codepoint: 0, Key: key, Mods: mods, IsRepeat: isRepeat));
    }

    private void OnWindowChar(GlfwWindow window, uint codepoint)
    {
        if (codepoint < 32)
            return;

        // Enqueue only — processed safely inside DrawStudioWorkspace()!
        _pendingInputs.Add(new PendingEditorInput(IsChar: true, Codepoint: codepoint, Key: default, Mods: default));
    }

    private void DrainPendingInputs()
    {
        if (_pendingInputs.Count == 0)
            return;

        bool anyPopupOpen = ImGui.IsPopupOpen(""u8, ImGuiPopupFlags.AnyPopupId);
        bool imguiWantsText = ImGui.GetIO().WantTextInput;

        for (int i = 0; i < _pendingInputs.Count; i++)
        {
            var ev = _pendingInputs[i];
            if (!ev.IsChar)
            {
                bool ctrl = (ev.Mods & GlfwModifier.Control) != 0;
                bool shift = (ev.Mods & GlfwModifier.Shift) != 0;
                if (ctrl && !shift && ev.Key == GlfwKey.S && !anyPopupOpen)
                {
                    SaveActiveProject();
                    continue;
                }

                if (!ev.IsRepeat && ev.Key == GlfwKey.F1 && !anyPopupOpen && !_isFullscreen)
                {
                    _guidePanel.Toggle();
                    continue;
                }

                if (ev.Key == GlfwKey.Escape && _guidePanel.IsOpen && !_guidePanel.IsPinned && !anyPopupOpen && !_isFullscreen)
                {
                    _guidePanel.Close();
                    continue;
                }

                if (ev.Key == GlfwKey.Escape && _isPlayLive && _creditsOverlay.IsActive && !anyPopupOpen)
                {
                    _creditsOverlay.Skip();
                    CompletePlayLiveCredits();
                    SyncEditorCursorToLiveLine();
                    SyncLivePlayerAudio();
                    continue;
                }

                if (ev.Key == GlfwKey.Escape && _isPlayLive && _stagePreviewPanel.IsBacklogOpen && !anyPopupOpen)
                {
                    _stagePreviewPanel.IsBacklogOpen = false;
                    continue;
                }

                // Esc in Full Preview tab switches back to the Story Writing tab
                if (ev.Key == GlfwKey.Escape && _activeWorkspaceTab == MuteWorkspaceTab.FullPreview && !_isFullscreen && !anyPopupOpen)
                {
                    if (_isPlayLive)
                    {
                        StopPlayLiveToInspect();
                    }
                    SwitchWorkspaceTab(MuteWorkspaceTab.StoryWriting);
                    continue;
                }

                // Esc exits Fullscreen Play Live (or docked Play Live) back into Code Inspect
                if (ev.Key == GlfwKey.Escape && (_isFullscreen || (_isPlayLive && !anyPopupOpen)))
                {
                    ExitFullscreenToInspect();
                    continue;
                }

                if (_activeWorkspaceTab == MuteWorkspaceTab.ArtStudio)
                {
                    if (anyPopupOpen || imguiWantsText)
                        continue;

                    if (_projectDirectoryHasFocus)
                    {
                        _projectDirectoryPanel.ProcessKey(
                            ev.Key,
                            ev.Mods,
                            _project,
                            _audio,
                            ref _selectedDirectoryRelative,
                            ref _projectDirectoryHasFocus,
                            ref _editorHasFocus,
                            () =>
                            {
                                _project.RefreshAssetRegistry();
                                HandleProjectAssetsChanged();
                            },
                            OpenOrFocusScriptTab,
                            HandleProjectPathsMovedOrRenamed,
                            HandleProjectPathsDeleted,
                            HandleProjectAssetsChanged,
                            text => ClipboardSetter?.Invoke(text),
                            msg => _statusMessage = msg,
                            artStudioScopeOnly: true,
                            onOpenArtFile: OpenOrFocusArtTab);
                        continue;
                    }

                    if (!ev.IsRepeat || ev.Key is GlfwKey.LeftBracket or GlfwKey.RightBracket)
                    {
                        _artStudioPanel.ProcessKey(
                            ev.Key,
                            ev.Mods,
                            _project,
                            _renderer,
                            HandleProjectAssetsChanged,
                            msg => _statusMessage = msg,
                            RequestCloseArtTabAt);
                    }
                    continue;
                }

                if (_isPlayLive && !_creditsOverlay.IsActive && !_editorHasFocus && !anyPopupOpen && !imguiWantsText &&
                    !ev.IsRepeat && !ctrl && ev.Key == GlfwKey.H)
                {
                    _stagePreviewPanel.IsBacklogOpen = !_stagePreviewPanel.IsBacklogOpen;
                    continue;
                }

                if (_isPlayLive && !_editorHasFocus && !anyPopupOpen && !imguiWantsText &&
                    !_stagePreviewPanel.IsBacklogOpen && !ctrl && ev.Key == GlfwKey.PageUp)
                {
                    HandlePlayLiveRollback();
                    continue;
                }

                if (_isPlayLive && !_editorHasFocus && !anyPopupOpen && !imguiWantsText &&
                    !_stagePreviewPanel.IsBacklogOpen && !ctrl && ev.Key == GlfwKey.PageDown)
                {
                    HandlePlayLiveRollForward();
                    continue;
                }

                if (_isPlayLive && _livePlayer.WaitingForTextInput && !_editorHasFocus && !anyPopupOpen && !imguiWantsText)
                {
                    if (ev.Key == GlfwKey.Backspace)
                    {
                        string cur = _stagePreviewPanel.LiveInputText;
                        if (cur.Length > 0)
                            _stagePreviewPanel.LiveInputText = cur[..^1];
                        continue;
                    }

                    if (!ev.IsRepeat && (ev.Key == GlfwKey.Enter || ev.Key == GlfwKey.KpEnter))
                    {
                        SubmitLiveTextInput(_stagePreviewPanel.LiveInputText);
                        continue;
                    }

                    continue;
                }

                if (_isPlayLive && _livePlayer.WaitingForChoiceInput && !_editorHasFocus && !anyPopupOpen && !imguiWantsText)
                {
                    int choiceCount = _livePlayer.ActiveChoices.Count;
                    if (choiceCount > 0)
                    {
                        if (ev.Key == GlfwKey.Up)
                        {
                            _stagePreviewPanel.SelectedChoiceIndex = ((_stagePreviewPanel.SelectedChoiceIndex - 1) % choiceCount + choiceCount) % choiceCount;
                            continue;
                        }

                        if (ev.Key == GlfwKey.Down)
                        {
                            _stagePreviewPanel.SelectedChoiceIndex = (_stagePreviewPanel.SelectedChoiceIndex + 1) % choiceCount;
                            continue;
                        }

                        if (!ev.IsRepeat && (ev.Key == GlfwKey.Enter || ev.Key == GlfwKey.KpEnter || ev.Key == GlfwKey.Space))
                        {
                            SubmitLiveChoiceInput(_stagePreviewPanel.SelectedChoiceIndex);
                            continue;
                        }

                        int keyCode = (int)ev.Key;
                        int digitIdx = -1;
                        if (keyCode >= '1' && keyCode <= '9')
                        {
                            digitIdx = keyCode - '1';
                        }
                        else if (ev.Key >= GlfwKey.Kp1 && ev.Key <= GlfwKey.Kp9)
                        {
                            digitIdx = (int)ev.Key - (int)GlfwKey.Kp1;
                        }

                        if (!ev.IsRepeat && digitIdx >= 0 && digitIdx < choiceCount)
                        {
                            _stagePreviewPanel.SelectedChoiceIndex = digitIdx;
                            SubmitLiveChoiceInput(digitIdx);
                            continue;
                        }
                    }

                    continue;
                }

                if (_isPlayLive && !_editorHasFocus && !anyPopupOpen && !imguiWantsText)
                {
                    if (!ev.IsRepeat && ctrl && ev.Key == GlfwKey.Tab && !_isFullscreen &&
                        _activeWorkspaceTab == MuteWorkspaceTab.StoryWriting && _tabs.Count > 1)
                    {
                        StopPlayLiveToInspect();
                        int n = _tabs.Count;
                        _activeTabIndex = ((_activeTabIndex + (shift ? -1 : +1)) % n + n) % n;
                        _scriptEditorPanel.DismissCompletionPopup();
                        ReevaluateCursorStateIfNeeded(force: true);
                        continue;
                    }

                    if (!_creditsOverlay.IsActive && !ev.IsRepeat && (ev.Key == GlfwKey.Space || ev.Key == GlfwKey.Enter || ev.Key == GlfwKey.KpEnter))
                    {
                        HandleStageCanvasClick();
                    }
                    continue;
                }

                if (_activeWorkspaceTab != MuteWorkspaceTab.StoryWriting)
                    continue;

                if (!anyPopupOpen && !imguiWantsText && _projectDirectoryHasFocus && !_editorHasFocus)
                {
                    _projectDirectoryPanel.ProcessKey(
                        ev.Key,
                        ev.Mods,
                        _project,
                        _audio,
                        ref _selectedDirectoryRelative,
                        ref _projectDirectoryHasFocus,
                        ref _editorHasFocus,
                        () =>
                        {
                            _project.RefreshAssetRegistry();
                            HandleProjectAssetsChanged();
                        },
                        OpenOrFocusScriptTab,
                        HandleProjectPathsMovedOrRenamed,
                        HandleProjectPathsDeleted,
                        HandleProjectAssetsChanged,
                        text => ClipboardSetter?.Invoke(text),
                        msg => _statusMessage = msg,
                        artStudioScopeOnly: false,
                        onOpenArtFile: OpenOrFocusArtTab);
                    continue;
                }

                if (anyPopupOpen || imguiWantsText || !_editorHasFocus)
                    continue;

                if (_isPlayLive)
                {
                    StopPlayLiveToInspect();
                }

                var tab = ActiveTab;
                if (tab == null)
                    continue;

                ProcessEditorKey(tab, ev.Key, ev.Mods, ev.IsRepeat);
            }
            else
            {
                if (_activeWorkspaceTab != MuteWorkspaceTab.ArtStudio &&
                    _isPlayLive && _livePlayer.WaitingForTextInput && !_editorHasFocus && !anyPopupOpen && !imguiWantsText)
                {
                    if (ev.Codepoint is >= 32 and <= 0x10FFFF)
                    {
                        string ch = char.ConvertFromUtf32((int)ev.Codepoint);
                        _stagePreviewPanel.LiveInputText += ch;
                    }
                    continue;
                }

                if (_activeWorkspaceTab != MuteWorkspaceTab.StoryWriting || anyPopupOpen || imguiWantsText || !_editorHasFocus)
                    continue;

                if (_isPlayLive)
                {
                    StopPlayLiveToInspect();
                }

                var tab = ActiveTab;
                if (tab == null)
                    continue;

                if (ev.Codepoint is >= 32 and <= 0x10FFFF)
                {
                    string ch = char.ConvertFromUtf32((int)ev.Codepoint);
                    if (_scriptEditorPanel.IsFindBarOpen && _scriptEditorPanel.IsFindBarFocused)
                    {
                        _scriptEditorPanel.SetFindQuery(tab, _scriptEditorPanel.FindQuery + ch, jumpToNearest: true);
                        ReevaluateCursorStateIfNeeded();
                    }
                    else
                    {
                        tab.InsertTypedCharacter(ch, _settings.EditorAutoClosingPairs);
                        MarkTabEdited(tab, refreshCompletions: true, evalKind: PreviewEvaluationKind.TextEdit);
                    }
                }
            }
        }

        _pendingInputs.Clear();
    }

    private void ProcessEditorKey(OpenScriptTab tab, GlfwKey key, GlfwModifier mods, bool isRepeat = false)
    {
        tab.EnsureValidCursor();

        bool ctrl = (mods & GlfwModifier.Control) != 0;
        bool shift = (mods & GlfwModifier.Shift) != 0;
        bool alt = (mods & GlfwModifier.Alt) != 0;

        if (_scriptEditorPanel.IsFindBarOpen && _scriptEditorPanel.IsFindBarFocused && !ctrl && !alt)
        {
            if (key == GlfwKey.Escape)
            {
                _scriptEditorPanel.CloseFindBar();
                return;
            }

            if (key == GlfwKey.Enter || key == GlfwKey.KpEnter)
            {
                if (_scriptEditorPanel.FindNext(tab, forward: !shift))
                    ReevaluateCursorStateIfNeeded();
                return;
            }

            if (key == GlfwKey.Backspace)
            {
                _scriptEditorPanel.BackspaceFindQuery(tab, clearAll: false);
                ReevaluateCursorStateIfNeeded();
                return;
            }
        }

        if (key == GlfwKey.F3 && !ctrl && !alt)
        {
            if (_scriptEditorPanel.FindNext(tab, forward: !shift))
                ReevaluateCursorStateIfNeeded();
            return;
        }

        if (ctrl && !alt && key == GlfwKey.Space)
        {
            _scriptEditorPanel.RefreshCompletions(tab, _project, _settings.EditorQuickSuggestions, forceManual: true, scriptIndex: _scriptIndex);
            return;
        }

        if (_scriptEditorPanel.IsCompletionPopupOpen && !ctrl && !alt)
        {
            if (!shift && key == GlfwKey.Up)
            {
                _scriptEditorPanel.MoveCompletionSelection(-1);
                return;
            }

            if (!shift && key == GlfwKey.Down)
            {
                _scriptEditorPanel.MoveCompletionSelection(+1);
                return;
            }

            if (key == GlfwKey.Tab)
            {
                _scriptEditorPanel.MoveCompletionSelection(shift ? -1 : +1);
                return;
            }

            if (!shift && (key == GlfwKey.Enter || key == GlfwKey.KpEnter))
            {
                if (_settings.EditorAcceptSuggestionOnEnter &&
                    _scriptEditorPanel.AcceptSelectedCompletion(
                        tab,
                        _project,
                        _settings.EditorQuickSuggestions,
                        editedTab => MarkTabEdited(editedTab, refreshCompletions: false, evalKind: PreviewEvaluationKind.TextEdit),
                        _scriptIndex))
                {
                    return;
                }

                _scriptEditorPanel.DismissCompletionPopup();
            }

            if (key == GlfwKey.Escape)
            {
                _scriptEditorPanel.DismissCompletionPopup();
                return;
            }
        }

        if (ctrl && !alt)
        {
            switch (key)
            {
                case GlfwKey.A:
                    tab.SelectAll();
                    ReevaluateCursorStateIfNeeded();
                    return;

                case GlfwKey.C:
                {
                    string toCopy = tab.HasSelection
                        ? tab.GetSelectedText()
                        : (tab.Lines[tab.CursorLine] + "\n");
                    ClipboardSetter?.Invoke(toCopy);
                    return;
                }

                case GlfwKey.X:
                {
                    if (tab.HasSelection)
                    {
                        ClipboardSetter?.Invoke(tab.GetSelectedText());
                        tab.DeleteSelection(recordUndo: true);
                        MarkTabEdited(tab);
                    }
                    else if (tab.CutCurrentLine(out string cutLine))
                    {
                        ClipboardSetter?.Invoke(cutLine);
                        MarkTabEdited(tab);
                    }
                    return;
                }

                case GlfwKey.V:
                {
                    string? clip = ClipboardProvider?.Invoke();
                    if (!string.IsNullOrEmpty(clip))
                    {
                        tab.InsertTextAtCursor(clip.Replace("\r\n", "\n").Replace('\r', '\n'));
                        MarkTabEdited(tab);
                    }
                    return;
                }

                case GlfwKey.Z when !shift:
                    if (tab.Undo())
                        MarkTabEdited(tab);
                    return;

                case GlfwKey.Y:
                case GlfwKey.Z when shift:
                    if (tab.Redo())
                        MarkTabEdited(tab);
                    return;

                case GlfwKey.D:
                    tab.DuplicateLineOrSelection();
                    MarkTabEdited(tab);
                    return;

                case GlfwKey.B when !shift:
                    if (tab.WrapOrUnwrapSelection("[b]", "[/b]"))
                        MarkTabEdited(tab, refreshCompletions: false, evalKind: PreviewEvaluationKind.TextEdit);
                    return;

                case GlfwKey.I when !shift:
                    if (tab.WrapOrUnwrapSelection("[i]", "[/i]"))
                        MarkTabEdited(tab, refreshCompletions: false, evalKind: PreviewEvaluationKind.TextEdit);
                    return;

                case GlfwKey.U when !shift:
                    if (tab.WrapOrUnwrapSelection("[u]", "[/u]"))
                        MarkTabEdited(tab, refreshCompletions: false, evalKind: PreviewEvaluationKind.TextEdit);
                    return;

                case GlfwKey.S when shift:
                    if (tab.WrapOrUnwrapSelection("[s]", "[/s]"))
                        MarkTabEdited(tab, refreshCompletions: false, evalKind: PreviewEvaluationKind.TextEdit);
                    return;

                case GlfwKey.Apostrophe when shift:
                case GlfwKey.Q when shift:
                    if (tab.WrapOrUnwrapSelectionEscapedQuotes())
                        MarkTabEdited(tab, refreshCompletions: false, evalKind: PreviewEvaluationKind.TextEdit);
                    return;

                case GlfwKey.Slash:
                    tab.ToggleLineComment();
                    MarkTabEdited(tab);
                    return;

                case GlfwKey.L when !shift:
                    tab.SelectLine(tab.CursorLine);
                    _scriptEditorPanel.DismissCompletionPopup();
                    ReevaluateCursorStateIfNeeded();
                    return;

                case GlfwKey.K when shift:
                    tab.DeleteCurrentLine();
                    MarkTabEdited(tab);
                    return;

                case GlfwKey.F when !shift:
                    _scriptEditorPanel.OpenFindBar(tab);
                    return;

                case GlfwKey.W when !shift:
                    if (_activeTabIndex >= 0 && _activeTabIndex < _tabs.Count)
                        RequestCloseTabAt(_activeTabIndex);
                    return;

                case GlfwKey.Tab:
                    if (_tabs.Count > 1)
                    {
                        if (_isPlayLive)
                        {
                            StopPlayLiveToInspect();
                        }
                        int n = _tabs.Count;
                        _activeTabIndex = ((_activeTabIndex + (shift ? -1 : +1)) % n + n) % n;
                        _scriptEditorPanel.DismissCompletionPopup();
                        ReevaluateCursorStateIfNeeded();
                    }
                    return;

                case GlfwKey.Equal:
                case GlfwKey.KpAdd:
                    _scriptEditorPanel.AdjustZoom(+0.1f);
                    return;

                case GlfwKey.Minus:
                case GlfwKey.KpSubtract:
                    _scriptEditorPanel.AdjustZoom(-0.1f);
                    return;

                case (GlfwKey)48:
                case GlfwKey.Kp0:
                    _scriptEditorPanel.ResetZoom();
                    return;
            }
        }

        if (alt && !ctrl)
        {
            if (shift && key == GlfwKey.F)
            {
                FormatActiveScript();
                return;
            }

            if (key == GlfwKey.Up)
            {
                if (tab.MoveLinesVertical(-1))
                    MarkTabEdited(tab);
                return;
            }

            if (key == GlfwKey.Down)
            {
                if (shift)
                {
                    tab.DuplicateLineOrSelection();
                    MarkTabEdited(tab);
                }
                else if (tab.MoveLinesVertical(+1))
                {
                    MarkTabEdited(tab);
                }
                return;
            }
        }

        var backwardNavKind = isRepeat ? PreviewEvaluationKind.RepeatedNavigation : PreviewEvaluationKind.PassiveSync;
        var forwardNavKind = isRepeat ? PreviewEvaluationKind.RepeatedNavigation : PreviewEvaluationKind.ForwardStep;

        switch (key)
        {
            case GlfwKey.Up:
                _scriptEditorPanel.DismissCompletionPopup();
                if (_scriptEditorPanel.MoveCursorVertical(tab, -1, _settings.EditorWordWrap, extendSelection: shift))
                    ReevaluateCursorStateIfNeeded(kind: backwardNavKind);
                break;

            case GlfwKey.Down:
                _scriptEditorPanel.DismissCompletionPopup();
                if (_scriptEditorPanel.MoveCursorVertical(tab, +1, _settings.EditorWordWrap, extendSelection: shift))
                    ReevaluateCursorStateIfNeeded(kind: forwardNavKind);
                break;

            case GlfwKey.PageUp:
                _scriptEditorPanel.DismissCompletionPopup();
                for (int i = 0; i < 15; i++)
                    _scriptEditorPanel.MoveCursorVertical(tab, -1, _settings.EditorWordWrap, extendSelection: shift);
                ReevaluateCursorStateIfNeeded(kind: backwardNavKind);
                break;

            case GlfwKey.PageDown:
                _scriptEditorPanel.DismissCompletionPopup();
                for (int i = 0; i < 15; i++)
                    _scriptEditorPanel.MoveCursorVertical(tab, +1, _settings.EditorWordWrap, extendSelection: shift);
                ReevaluateCursorStateIfNeeded(kind: forwardNavKind);
                break;

            case GlfwKey.Left:
                _scriptEditorPanel.DismissCompletionPopup();
                if (ctrl)
                    tab.MoveCursorWordLeft(extendSelection: shift);
                else
                    tab.MoveCursorLeft(extendSelection: shift);
                ReevaluateCursorStateIfNeeded(kind: backwardNavKind);
                break;

            case GlfwKey.Right:
                _scriptEditorPanel.DismissCompletionPopup();
                if (ctrl)
                    tab.MoveCursorWordRight(extendSelection: shift);
                else
                    tab.MoveCursorRight(extendSelection: shift);
                ReevaluateCursorStateIfNeeded(kind: forwardNavKind);
                break;

            case GlfwKey.Home:
                _scriptEditorPanel.DismissCompletionPopup();
                if (ctrl)
                {
                    if (shift)
                        tab.StartSelectionIfNone();
                    else
                        tab.ClearSelection();
                    tab.CursorLine = 0;
                    tab.CursorCol = 0;
                }
                else
                {
                    tab.MoveCursorHome(extendSelection: shift);
                }
                ReevaluateCursorStateIfNeeded(kind: PreviewEvaluationKind.PassiveSync);
                break;

            case GlfwKey.End:
                _scriptEditorPanel.DismissCompletionPopup();
                if (ctrl)
                {
                    if (shift)
                        tab.StartSelectionIfNone();
                    else
                        tab.ClearSelection();
                    tab.CursorLine = tab.Lines.Count - 1;
                    tab.CursorCol = tab.Lines[tab.CursorLine].Length;
                }
                else
                {
                    tab.MoveCursorEnd(extendSelection: shift);
                }
                ReevaluateCursorStateIfNeeded(kind: PreviewEvaluationKind.PassiveSync);
                break;

            case GlfwKey.Escape:
                tab.ClearSelection();
                break;

            case GlfwKey.Enter:
            case GlfwKey.KpEnter:
                tab.SplitLineAtCursor();
                MarkTabEdited(tab, refreshCompletions: false, evalKind: PreviewEvaluationKind.PassiveSync);
                break;

            case GlfwKey.Backspace:
                if (tab.BackspaceAtCursor(wordMode: ctrl, autoClosingPairs: _settings.EditorAutoClosingPairs))
                    MarkTabEdited(tab, refreshCompletions: !ctrl, evalKind: PreviewEvaluationKind.TextEdit);
                break;

            case GlfwKey.Delete:
                if (tab.DeleteAtCursor(wordMode: ctrl))
                    MarkTabEdited(tab, refreshCompletions: false, evalKind: PreviewEvaluationKind.TextEdit);
                break;

            case GlfwKey.Tab:
                if (tab.IndentOrUnindentLines(unindent: shift))
                    MarkTabEdited(tab, refreshCompletions: false, evalKind: PreviewEvaluationKind.PassiveSync);
                break;
        }
    }

    private void MarkTabEdited(OpenScriptTab tab) =>
        MarkTabEdited(tab, refreshCompletions: false, evalKind: PreviewEvaluationKind.PassiveSync);

    private void MarkTabEdited(
        OpenScriptTab tab,
        bool refreshCompletions,
        PreviewEvaluationKind evalKind = PreviewEvaluationKind.PassiveSync)
    {
        _documentRevision++;
        ReparseTab(tab);
        ReevaluateCursorStateIfNeeded(force: true, kind: evalKind);
        if (refreshCompletions)
            _scriptEditorPanel.RefreshCompletions(tab, _project, _settings.EditorQuickSuggestions, scriptIndex: _scriptIndex);
        else
            _scriptEditorPanel.DismissCompletionPopup();
    }

    private void OnOsFilesDropped(GlfwWindowHandle* window, int pathCount, byte** paths)
    {
        if (pathCount <= 0 || paths == null)
            return;

        var droppedList = new List<string>(pathCount);
        for (int i = 0; i < pathCount; i++)
        {
            if (paths[i] == null)
                continue;

            var utf8Span = Utf8.GetNullTerminatedSpan(paths[i]);
            droppedList.Add(Encoding.UTF8.GetString(utf8Span));
        }

        SimulateFilesDropped(droppedList);
    }

    public int SimulateFilesDropped(IReadOnlyList<string> filePaths)
    {
        int copiedCount = 0;
        string lastCopiedName = string.Empty;

        foreach (string sourcePath in filePaths)
        {
            if (File.Exists(sourcePath))
            {
                try
                {
                    string dest = _project.CopyExternalFileIntoProject(sourcePath, _selectedDirectoryRelative);
                    lastCopiedName = Path.GetFileName(dest);
                    copiedCount++;
                }
                catch
                {
                    // Ignore failed copy
                }
            }
        }

        if (copiedCount > 0)
        {
            _fileInspectorPanel.ResetCache();
            _renderer.PruneStaleFileTextures();
            _audio.PruneStaleCache(_project);
            RebuildScriptIndexAndRefreshOpenTabs();
            _documentRevision++;
            ReevaluateCursorStateIfNeeded(force: true, preserveActiveAudition: true);
            _statusMessage = $"Copied {copiedCount} dropped file(s) into '{_selectedDirectoryRelative}/' (latest: {lastCopiedName}).";
        }

        return copiedCount;
    }

    private (bool Found, MuteGpuTexture Texture) TryGetEngineIconTexture(string iconFileName)
    {
        string fullPath = Path.Combine(_engineAssetsDirectory, iconFileName);
        bool ok = _renderer.TryGetOrLoadTexture(fullPath, out var texture);
        return (ok, texture);
    }

    private static string ResolveEngineAssetsDirectory()
    {
        string baseAssets = Path.Combine(AppContext.BaseDirectory, "assets");
        if (Directory.Exists(baseAssets))
            return baseAssets;

        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            string candidate = Path.Combine(dir, "assets");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "icon_file.webp")))
                return candidate;

            dir = Directory.GetParent(dir)?.FullName;
        }

        return Path.Combine(Environment.CurrentDirectory, "assets");
    }

    private (bool Success, string FolderPath) TryPickFolderWithNativeDialog()
    {
        if (!_nfdInitialized)
            return (false, string.Empty);

        try
        {
            string defaultDir = Directory.Exists(_project.RootDirectory) ? _project.RootDirectory : Environment.CurrentDirectory;
            string picked = NativeFileDialog.OpenDialog(new FolderDialogInfo { DefaultPath = defaultDir }, out var res);
            if (res == NativeFileDialog.Result.Okay && !string.IsNullOrWhiteSpace(picked))
            {
                return (true, picked);
            }
        }
        catch
        {
            // Fallback to modal text input if native dialog fails
        }
        return (false, string.Empty);
    }

    public void Dispose()
    {
        if (_hasLoadedInitialProject)
        {
            PersistCurrentProjectSession();
        }

        _artStudioPanel.ReleaseAllGpuTextures(_renderer);
        _tabletInput.Dispose();

        if (_nfdInitialized)
        {
            try
            {
                NativeFileDialog.Shutdown();
            }
            catch
            {
                // Ignore NFD shutdown error
            }
        }

        if (_window != null)
        {
            _window.OnKey -= OnWindowKey;
            _window.OnChar -= OnWindowChar;
        }
    }
}
