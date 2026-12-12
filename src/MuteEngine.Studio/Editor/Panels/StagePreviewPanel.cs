using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Studio.Audio;
using MuteEngine.Studio.Rendering;
using MuteEngine.Studio.Settings;

namespace MuteEngine.Studio.Editor.Panels;

public sealed class StagePreviewPanel
{
    private const double AudioHoverGraceSeconds = 0.22;

    private readonly List<string> _wrappedLinesScratch = new();
    private readonly List<MuteRichTextRow> _wrappedStyledRowsScratch = new();
    private readonly List<MuteRichTextRun> _choiceRunsScratch = new();
    private readonly StageBacklogOverlay _backlogOverlay = new();
    private string? _lastWrappedDialogueText;
    private float _lastWrappedMaxWidth = -1.0f;
    private float _lastWrappedFontSize = -1.0f;
    private ImFontPtr _lastWrappedFont;
    private bool _audioSliderOpen;
    private double _audioHoverGraceDeadline;
    private float2 _lastAudioOverlayMin;
    private float2 _lastAudioOverlayMax;
    private float2 _lastStageMin;
    private float2 _lastStageMax;
    private int2 _lastStageRenderSize;
    private MuteResolvedDialogueLayout _lastResolvedDialogueLayout;
    private bool _lastDialogueRenderedAsOverlay;
    private bool _lastDialogueWasTruncated;
    private bool _lastOneToOneHasScrollbars;
    private int2 _lastOneToOneAutoScrollRes;
    private float2 _lastAudioBtnMin;
    private float2 _lastAudioBtnMax;
    private float2 _lastPlayBtnMin;
    private float2 _lastPlayBtnMax;
    private float2 _lastScaleModeBtnMin;
    private float2 _lastScaleModeBtnMax;
    private float2 _lastResolutionBtnMin;
    private float2 _lastResolutionBtnMax;
    private float2 _lastFullscreenBtnMin;
    private float2 _lastFullscreenBtnMax;
    private float2 _lastBacklogToggleBtnMin;
    private float2 _lastBacklogToggleBtnMax;
    private readonly Dictionary<string, (float2 Min, float2 Max)> _lastRenderedSpriteBounds = new(StringComparer.OrdinalIgnoreCase);
    private readonly ImInputString _liveInputImBuffer = new(64, ""u8);
    private string _liveInputValue = string.Empty;
    private bool _wasWaitingForInputLastFrame;
    private string? _lastPendingInputVar;
    private bool _focusLiveInputNextFrame;
    private bool _liveInputWasActiveLastFrame;
    private bool _confirmPressedManual;
    private bool _suppressStageClickUntilMouseUp;
    private float2 _lastInputPromptMin;
    private float2 _lastInputPromptMax;
    private float2 _lastInputConfirmBtnMin;
    private float2 _lastInputConfirmBtnMax;
    private readonly List<(float2 Min, float2 Max)> _lastChoiceBtnRects = new();
    private bool _wasWaitingForChoiceLastFrame;
    private string? _lastPendingChoiceVar;
    private int _selectedChoiceIndex;
    private bool _isBacklogOpen;

    public bool IsBacklogOpen
    {
        get => _isBacklogOpen;
        set
        {
            if (_isBacklogOpen != value)
            {
                _isBacklogOpen = value;
                if (value)
                    _backlogOverlay.ResetScroll();
            }
        }
    }

    public StageBacklogOverlay BacklogOverlay => _backlogOverlay;
    public float2 LastBacklogToggleButtonCenter => (_lastBacklogToggleBtnMin + _lastBacklogToggleBtnMax) * 0.5f;
    public bool IsAudioSliderOpen => _audioSliderOpen;
    public bool IsResolutionPopupOpen { get; private set; }
    public float2 LastStageMin => _lastStageMin;
    public float2 LastStageMax => _lastStageMax;
    public int2 LastStageRenderSize => _lastStageRenderSize;
    public MuteResolvedDialogueLayout LastResolvedDialogueLayout => _lastResolvedDialogueLayout;
    public bool LastDialogueRenderedAsOverlay => _lastDialogueRenderedAsOverlay;
    public bool LastDialogueUiVisible { get; private set; }
    public bool LastDialogueWasTruncated => _lastDialogueWasTruncated;
    public IReadOnlyList<string> LastRenderedDialogueRows => _wrappedLinesScratch;
    public IReadOnlyList<MuteRichTextRow> LastRenderedStyledDialogueRows => _wrappedStyledRowsScratch;
    public IReadOnlyDictionary<string, (float2 Min, float2 Max)> LastRenderedSpriteBounds => _lastRenderedSpriteBounds;
    public bool LastOneToOneHasScrollbars => _lastOneToOneHasScrollbars;
    public float2 LastAudioButtonCenter => (_lastAudioBtnMin + _lastAudioBtnMax) * 0.5f;
    public float2 LastAudioButtonMax => _lastAudioBtnMax;
    public float2 LastPlayButtonMin => _lastPlayBtnMin;
    public float2 LastPlayButtonMax => _lastPlayBtnMax;
    public float2 LastPlayButtonCenter => (_lastPlayBtnMin + _lastPlayBtnMax) * 0.5f;
    public float2 LastScaleModeButtonCenter => (_lastScaleModeBtnMin + _lastScaleModeBtnMax) * 0.5f;
    public float2 LastResolutionButtonCenter => (_lastResolutionBtnMin + _lastResolutionBtnMax) * 0.5f;
    public float2 LastFullscreenButtonCenter => (_lastFullscreenBtnMin + _lastFullscreenBtnMax) * 0.5f;
    public string LastHeaderFullLeftText { get; private set; } = string.Empty;
    public string LastHeaderDisplayedLeftText { get; private set; } = string.Empty;
    public bool LastHeaderWasTruncated { get; private set; }
    public string LastPlayToggleModeLabel { get; private set; } = string.Empty;
    public float4 LastPlayToggleBgColor { get; private set; }
    public float LastHeaderWindowRightX { get; private set; }
    public bool IsInputPromptVisible { get; private set; }
    public bool IsInputPreviewVisible { get; private set; }
    public bool IsLiveInputWidgetActive => _liveInputWasActiveLastFrame;
    public bool AutoFocusLiveInputWidget { get; set; } = true;
    public float2 LastInputPromptMin => _lastInputPromptMin;
    public float2 LastInputPromptMax => _lastInputPromptMax;
    public float2 LastInputConfirmButtonCenter => (_lastInputConfirmBtnMin + _lastInputConfirmBtnMax) * 0.5f;
    public float LastOverlayDialogueTopEdgeY { get; private set; }
    public float LastChoiceFontSize { get; private set; }
    public float LastInputFontSize { get; private set; }
    public bool IsChoicePromptVisible { get; private set; }
    public bool IsChoicePreviewVisible { get; private set; }
    public IReadOnlyList<(float2 Min, float2 Max)> LastChoiceButtonRects => _lastChoiceBtnRects;
    public int SelectedChoiceIndex
    {
        get => _selectedChoiceIndex;
        set => _selectedChoiceIndex = Math.Max(0, value);
    }

    public float2 GetChoiceButtonCenter(int index)
    {
        if (index < 0 || index >= _lastChoiceBtnRects.Count)
            return default;
        var (min, max) = _lastChoiceBtnRects[index];
        return (min + max) * 0.5f;
    }

    public string LiveInputText
    {
        get => _liveInputValue;
        set
        {
            _liveInputValue = TruncateLiveInput(value);
            _liveInputImBuffer.Value16 = _liveInputValue;
        }
    }

    private static string TruncateLiveInput(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;
        return raw.Length > MuteStoryEvaluator.MaxSubmittedInputLength
            ? raw[..MuteStoryEvaluator.MaxSubmittedInputLength]
            : raw;
    }

    public void DrawDocked(
        float x,
        float y,
        float width,
        float height,
        double currentTimeSeconds,
        MuteProject project,
        MuteStageState stageState,
        MuteLivePlayer? livePlayer,
        bool isPlayLive,
        bool isSkipping,
        MutePreviewResolution previewResolution,
        MutePreviewScaleMode previewScaleMode,
        bool previewCrispUi,
        MuteAudioService audio,
        IMuteRenderer renderer,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action onTogglePlayLive,
        Action onTogglePreviewScaleMode,
        Action<MutePreviewResolution> onSelectPreviewResolution,
        Action<bool> onSetPreviewCrispUi,
        Action onEnterFullscreenPlayLive,
        Action onStageClicked,
        Action onAudioSettingsChanged,
        Action<string>? onSubmitLiveInput = null,
        Action<int>? onSubmitLiveChoice = null)
    {
        ImGui.SetNextWindowPos(new float2(x, y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, height), ImGuiCond.Always);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoSavedSettings |
                    ImGuiWindowFlags.NoBringToFrontOnFocus;

        float2 audioBtnMin = default;
        float2 audioBtnMax = default;
        bool audioBtnHovered = false;

        if (!isPlayLive)
        {
            _isBacklogOpen = false;
            _lastBacklogToggleBtnMin = default;
            _lastBacklogToggleBtnMax = default;
        }

        if (!isPlayLive || livePlayer is not { WaitingForTextInput: true })
        {
            IsInputPromptVisible = false;
        }

        if (!isPlayLive || livePlayer is not { WaitingForChoiceInput: true })
        {
            IsChoicePromptVisible = false;
        }
        IsChoicePreviewVisible = false;

        if (ImGui.Begin("##RightTopPreviewPanel", flags))
        {
            int baseW = Math.Max(1, project.Settings.BaseWidth);
            int baseH = Math.Max(1, project.Settings.BaseHeight);
            float targetAspect = (float)baseW / baseH;
            var (renderW, renderH) = ComputePresetPixelSize(previewResolution, baseW, baseH);
            _lastStageRenderSize = new int2(renderW, renderH);

            DrawPreviewHeaderBar(
                project,
                stageState,
                isPlayLive,
                isSkipping,
                previewResolution,
                previewScaleMode,
                previewCrispUi,
                renderW,
                renderH,
                audio,
                tryGetEngineIcon,
                onTogglePlayLive,
                () =>
                {
                    onTogglePreviewScaleMode();
                    previewScaleMode = previewScaleMode == MutePreviewScaleMode.Fit
                        ? MutePreviewScaleMode.OneToOne
                        : MutePreviewScaleMode.Fit;
                },
                selectedPreset =>
                {
                    onSelectPreviewResolution(selectedPreset);
                    previewResolution = selectedPreset;
                    (renderW, renderH) = ComputePresetPixelSize(previewResolution, baseW, baseH);
                    _lastStageRenderSize = new int2(renderW, renderH);
                },
                newCrispUi =>
                {
                    onSetPreviewCrispUi(newCrispUi);
                    previewCrispUi = newCrispUi;
                },
                onEnterFullscreenPlayLive,
                onAudioSettingsChanged,
                out audioBtnMin,
                out audioBtnMax,
                out audioBtnHovered);

            ImGui.Separator();

            // Render the game stage into a true offscreen render target at exact (renderW x renderH) pixels.
            // When previewCrispUi is enabled, stage art renders at (renderW x renderH) while responsive UI renders at native viewport pixels.
            bool renderDialogueInOffscreenTarget = !previewCrispUi;
            var stageTarget = renderer.AcquireStageRenderTarget(
                renderW,
                renderH,
                (stageDl, offMin, offMax, stageFont) => DrawStageOffscreenContent(
                    stageDl,
                    offMin,
                    offMax,
                    stageFont,
                    currentTimeSeconds,
                    project,
                    stageState,
                    livePlayer,
                    isPlayLive,
                    renderDialogueInOffscreenTarget,
                    renderer));

            float2 avail = ImGui.GetContentRegionAvail();
            float availW = MathF.Max(32.0f, avail.X);
            float availH = MathF.Max(32.0f, avail.Y);

            if (previewScaleMode == MutePreviewScaleMode.OneToOne)
            {
                DrawDockedOneToOneStage(
                    availW,
                    availH,
                    renderW,
                    renderH,
                    currentTimeSeconds,
                    project,
                    stageState,
                    livePlayer,
                    isPlayLive,
                    isSkipping,
                    previewResolution,
                    previewCrispUi,
                    stageTarget,
                    renderer,
                    onStageClicked,
                    onSubmitLiveInput,
                    onSubmitLiveChoice);
            }
            else
            {
                _lastOneToOneHasScrollbars = false;
                _lastOneToOneAutoScrollRes = default;

                float stageW = availW;
                float stageH = stageW / targetAspect;
                if (stageH > availH)
                {
                    stageH = availH;
                    stageW = stageH * targetAspect;
                }

                float2 cursorScreen = ImGui.GetCursorScreenPos();
                float stageX = cursorScreen.X + (availW - stageW) * 0.5f;
                float stageY = cursorScreen.Y + (availH - stageH) * 0.5f;
                float2 stageMin = new(stageX, stageY);
                float2 stageMax = new(stageX + stageW, stageY + stageH);
                _lastStageMin = stageMin;
                _lastStageMax = stageMax;

                HandleStageHitboxAndComposite(
                    ImGui.GetWindowDrawList(),
                    stageMin,
                    stageMax,
                    stageMin,
                    stageMax,
                    currentTimeSeconds,
                    project,
                    stageState,
                    livePlayer,
                    isPlayLive,
                    isSkipping,
                    isFullscreen: false,
                    fullscreenElapsedSeconds: 0.0,
                    previewResolution,
                    previewCrispUi,
                    renderW,
                    renderH,
                    stageTarget,
                    renderer,
                    onStageClicked,
                    onSubmitLiveInput,
                    onSubmitLiveChoice);
            }
        }
        ImGui.End();

        DrawAudioHoverSliderIfActive(
            currentTimeSeconds,
            audioBtnMin,
            audioBtnMax,
            audioBtnHovered,
            audio,
            onAudioSettingsChanged);
    }

    private void DrawDockedOneToOneStage(
        float availW,
        float availH,
        int renderW,
        int renderH,
        double currentTimeSeconds,
        MuteProject project,
        MuteStageState stageState,
        MuteLivePlayer? livePlayer,
        bool isPlayLive,
        bool isSkipping,
        MutePreviewResolution previewResolution,
        bool previewCrispUi,
        MuteStageRenderTarget stageTarget,
        IMuteRenderer renderer,
        Action onStageClicked,
        Action<string>? onSubmitLiveInput,
        Action<int>? onSubmitLiveChoice)
    {
        var fbScale = ImGui.GetIO().DisplayFramebufferScale;
        float dpiX = fbScale.X > 0.01f ? fbScale.X : 1.0f;
        float dpiY = fbScale.Y > 0.01f ? fbScale.Y : 1.0f;

        float stageW = MathF.Max(16.0f, renderW / dpiX);
        float stageH = MathF.Max(16.0f, renderH / dpiY);
        bool overflows = stageW > availW + 0.5f || stageH > availH + 0.5f;
        _lastOneToOneHasScrollbars = overflows;

        if (!overflows)
        {
            _lastOneToOneAutoScrollRes = default;
            float2 cursorScreen = ImGui.GetCursorScreenPos();
            float stageX = cursorScreen.X + MathF.Floor((availW - stageW) * 0.5f);
            float stageY = cursorScreen.Y + MathF.Floor((availH - stageH) * 0.5f);
            float2 stageMin = new(stageX, stageY);
            float2 stageMax = new(stageX + stageW, stageY + stageH);
            _lastStageMin = stageMin;
            _lastStageMax = stageMax;

            HandleStageHitboxAndComposite(
                ImGui.GetWindowDrawList(),
                stageMin,
                stageMax,
                stageMin,
                stageMax,
                currentTimeSeconds,
                project,
                stageState,
                livePlayer,
                isPlayLive,
                isSkipping,
                isFullscreen: false,
                fullscreenElapsedSeconds: 0.0,
                previewResolution,
                previewCrispUi,
                renderW,
                renderH,
                stageTarget,
                renderer,
                onStageClicked,
                onSubmitLiveInput,
                onSubmitLiveChoice);
            return;
        }

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0.0f, 0.0f));
        bool childOpen = ImGui.BeginChild(
            "##PreviewOneToOneScrollViewport"u8,
            new float2(availW, availH),
            ImGuiChildFlags.None,
            ImGuiWindowFlags.HorizontalScrollbar);
        ImGui.PopStyleVar();

        if (childOpen)
        {
            float2 innerAvail = ImGui.GetContentRegionAvail();
            int2 resKey = new(renderW, renderH);
            if (_lastOneToOneAutoScrollRes.X != resKey.X || _lastOneToOneAutoScrollRes.Y != resKey.Y)
            {
                _lastOneToOneAutoScrollRes = resKey;
                if (stageW > innerAvail.X)
                    ImGui.SetScrollX(MathF.Floor((stageW - innerAvail.X) * 0.5f));
                if (stageH > innerAvail.Y)
                    ImGui.SetScrollY(MathF.Max(0.0f, stageH - innerAvail.Y));
            }

            float padX = stageW < innerAvail.X ? MathF.Floor((innerAvail.X - stageW) * 0.5f) : 0.0f;
            float padY = stageH < innerAvail.Y ? MathF.Floor((innerAvail.Y - stageH) * 0.5f) : 0.0f;
            if (padX > 0.0f || padY > 0.0f)
            {
                float2 cur = ImGui.GetCursorPos();
                ImGui.SetCursorPos(new float2(cur.X + padX, cur.Y + padY));
            }

            float2 stageMin = ImGui.GetCursorScreenPos();
            float2 stageMax = new(stageMin.X + stageW, stageMin.Y + stageH);
            _lastStageMin = stageMin;
            _lastStageMax = stageMax;

            float2 winPos = ImGui.GetWindowPos();
            float2 visMin = new(MathF.Max(stageMin.X, winPos.X), MathF.Max(stageMin.Y, winPos.Y));
            float2 visMax = new(
                MathF.Min(stageMax.X, winPos.X + MathF.Max(1.0f, innerAvail.X)),
                MathF.Min(stageMax.Y, winPos.Y + MathF.Max(1.0f, innerAvail.Y)));

            HandleStageHitboxAndComposite(
                ImGui.GetWindowDrawList(),
                stageMin,
                stageMax,
                visMin,
                visMax,
                currentTimeSeconds,
                project,
                stageState,
                livePlayer,
                isPlayLive,
                isSkipping,
                isFullscreen: false,
                fullscreenElapsedSeconds: 0.0,
                previewResolution,
                previewCrispUi,
                renderW,
                renderH,
                stageTarget,
                renderer,
                onStageClicked,
                onSubmitLiveInput,
                onSubmitLiveChoice);
        }
        ImGui.EndChild();
    }

    public void DrawFullscreen(
        float2 displaySize,
        double currentTimeSeconds,
        double fullscreenEnteredAtSeconds,
        MuteProject project,
        MuteStageState stageState,
        MuteLivePlayer livePlayer,
        bool isSkipping,
        MutePreviewResolution previewResolution,
        bool previewCrispUi,
        IMuteRenderer renderer,
        Action onStageClicked,
        Action<string>? onSubmitLiveInput = null,
        Action<int>? onSubmitLiveChoice = null)
    {
        _audioSliderOpen = false;
        IsResolutionPopupOpen = false;
        _lastAudioOverlayMin = default;
        _lastAudioOverlayMax = default;
        _lastOneToOneHasScrollbars = false;
        IsChoicePreviewVisible = false;
        IsInputPreviewVisible = false;

        int baseW = Math.Max(1, project.Settings.BaseWidth);
        int baseH = Math.Max(1, project.Settings.BaseHeight);
        float targetAspect = (float)baseW / baseH;
        var (renderW, renderH) = ComputePresetPixelSize(previewResolution, baseW, baseH);
        _lastStageRenderSize = new int2(renderW, renderH);

        // Render the game stage at the active debug resolution even in Fullscreen so 360p/480p/720p/1080p can be compared fullscreen
        bool renderDialogueInOffscreenTarget = !previewCrispUi;
        var stageTarget = renderer.AcquireStageRenderTarget(
            renderW,
            renderH,
            (stageDl, offMin, offMax, stageFont) => DrawStageOffscreenContent(
                stageDl,
                offMin,
                offMax,
                stageFont,
                currentTimeSeconds,
                project,
                stageState,
                livePlayer,
                isPlayLive: true,
                renderDialogueInOffscreenTarget,
                renderer));

        ImGui.SetNextWindowPos(new float2(0, 0), ImGuiCond.Always);
        ImGui.SetNextWindowSize(displaySize, ImGuiCond.Always);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings;

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0.0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new float4(0.0f, 0.0f, 0.0f, 1.0f));

        if (ImGui.Begin("##FullscreenPlayLiveViewport", flags))
        {
            float stageW = displaySize.X;
            float stageH = stageW / targetAspect;
            if (stageH > displaySize.Y)
            {
                stageH = displaySize.Y;
                stageW = stageH * targetAspect;
            }

            float stageX = (displaySize.X - stageW) * 0.5f;
            float stageY = (displaySize.Y - stageH) * 0.5f;
            float2 stageMin = new(stageX, stageY);
            float2 stageMax = new(stageX + stageW, stageY + stageH);
            _lastStageMin = stageMin;
            _lastStageMax = stageMax;

            var dl = ImGui.GetWindowDrawList();
            HandleStageHitboxAndComposite(
                dl,
                stageMin,
                stageMax,
                badgeBoundsMin: stageMin,
                badgeBoundsMax: stageMax,
                currentTimeSeconds,
                project,
                stageState,
                livePlayer,
                isPlayLive: true,
                isSkipping: isSkipping,
                isFullscreen: true,
                fullscreenElapsedSeconds: Math.Max(0.0, currentTimeSeconds - fullscreenEnteredAtSeconds),
                previewResolution,
                previewCrispUi,
                renderW,
                renderH,
                stageTarget,
                renderer,
                onStageClicked,
                onSubmitLiveInput,
                onSubmitLiveChoice);
        }
        ImGui.End();

        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
    }

    private void HandleStageHitboxAndComposite(
        ImDrawListPtr dl,
        float2 stageMin,
        float2 stageMax,
        float2 badgeBoundsMin,
        float2 badgeBoundsMax,
        double currentTimeSeconds,
        MuteProject project,
        MuteStageState stageState,
        MuteLivePlayer? livePlayer,
        bool isPlayLive,
        bool isSkipping,
        bool isFullscreen,
        double fullscreenElapsedSeconds,
        MutePreviewResolution previewResolution,
        bool previewCrispUi,
        int renderW,
        int renderH,
        MuteStageRenderTarget stageTarget,
        IMuteRenderer renderer,
        Action onStageClicked,
        Action<string>? onSubmitLiveInput,
        Action<int>? onSubmitLiveChoice)
    {
        float stageW = MathF.Max(1.0f, stageMax.X - stageMin.X);
        float stageH = MathF.Max(1.0f, stageMax.Y - stageMin.Y);
        UpdateStageClickSuppressionGuard();
        bool waitingForInput = isPlayLive &&
                               (livePlayer is { WaitingForTextInput: true } or { WaitingForChoiceInput: true } || _isBacklogOpen);

        if (!waitingForInput)
        {
            ImGui.SetCursorScreenPos(stageMin);
            ImGui.InvisibleButton("##PreviewStageCanvasBtn"u8, new float2(stageW, stageH));
            bool stageHovered = ImGui.IsItemHovered();
            bool stageClicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);

            var mp = ImGui.GetIO().MousePos;
            bool insideAudioOverlay = _audioSliderOpen &&
                                      mp.X >= _lastAudioOverlayMin.X && mp.X <= _lastAudioOverlayMax.X &&
                                      mp.Y >= _lastAudioOverlayMin.Y && mp.Y <= _lastAudioOverlayMax.Y;
            bool anyPopupOpen = ImGui.IsPopupOpen(""u8, ImGuiPopupFlags.AnyPopupId);

            if (stageHovered && !insideAudioOverlay && !anyPopupOpen)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (isPlayLive && livePlayer is { IsActive: true } && ImGui.GetIO().MouseWheel > 0.1f)
                {
                    IsBacklogOpen = true;
                }
            }

            if (stageClicked && !_suppressStageClickUntilMouseUp && !insideAudioOverlay && !anyPopupOpen)
            {
                onStageClicked();
            }
        }
        else
        {
            ImGui.SetCursorScreenPos(stageMin);
            ImGui.Dummy(new float2(stageW, stageH));
        }

        CompositeStageTargetOrFallback(
            dl,
            stageMin,
            stageMax,
            currentTimeSeconds,
            project,
            stageState,
            livePlayer,
            isPlayLive,
            previewCrispUi,
            renderH,
            stageTarget,
            renderer);

        float badgeScaleY = MathF.Max(1.0f, badgeBoundsMax.Y - badgeBoundsMin.Y) / MuteDialogueStyle.VirtualHeight;
        dl.PushClipRect(stageMin, stageMax, true);
        DrawPlayLiveStageBadges(
            dl,
            badgeBoundsMin,
            badgeBoundsMax,
            badgeScaleY,
            livePlayer,
            isPlayLive,
            isSkipping,
            isFullscreen,
            fullscreenElapsedSeconds,
            previewResolution,
            renderW,
            renderH);
        dl.PopClipRect();

        DrawBacklogButtonAndOverlayIfActive(
            dl,
            badgeBoundsMin,
            badgeBoundsMax,
            currentTimeSeconds,
            livePlayer,
            isPlayLive,
            renderer);

        if (!_isBacklogOpen)
        {
            dl.PushClipRect(badgeBoundsMin, badgeBoundsMax, true);
            UpdateAndDrawLiveTextInputOverlay(
                dl,
                stageMin,
                stageMax,
                badgeBoundsMin,
                badgeBoundsMax,
                renderH,
                stageState,
                livePlayer,
                isPlayLive,
                renderer,
                onSubmitLiveInput);

            UpdateAndDrawChoiceOverlay(
                dl,
                stageMin,
                stageMax,
                badgeBoundsMin,
                badgeBoundsMax,
                renderH,
                currentTimeSeconds,
                stageState,
                livePlayer,
                isPlayLive,
                renderer,
                onSubmitLiveChoice);
            dl.PopClipRect();
        }

        if (!isFullscreen)
        {
            dl.AddRect(stageMin, stageMax, MuteStudioTheme.PackCol(80, 80, 85, 255));
        }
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

    private readonly record struct StageOverlayEnvelope(
        MuteResolvedDialogueLayout UiLayout,
        float StageScaleY,
        float BoundsLeft,
        float BoundsRight,
        float BoundsWidth,
        float TopSafeY,
        float BottomSafeY,
        float AvailHeight,
        float DialogueTopEdgeY,
        bool DialogueVisible);

    private StageOverlayEnvelope ComputeStageOverlayEnvelope(
        float2 stageMin,
        float2 stageMax,
        float2 boundsMin,
        float2 boundsMax,
        int renderH,
        MuteStageState stageState)
    {
        float stageW = MathF.Max(64.0f, stageMax.X - stageMin.X);
        float stageH = MathF.Max(36.0f, stageMax.Y - stageMin.Y);
        float stageScaleY = stageH / MuteDialogueStyle.VirtualHeight;

        bool hasSpeaker = !string.IsNullOrEmpty(stageState.ActiveSpeakerDisplayName);
        var uiLayout = MuteDialogueStyle.ComputeResponsiveLayout(
            stageW,
            stageH,
            hasSpeaker,
            referenceResolutionHeight: renderH);

        float marginX = MathF.Max(6.0f, MathF.Round(10.0f * stageScaleY));
        float marginY = MathF.Max(6.0f, MathF.Round(10.0f * stageScaleY));
        float gapAboveDialogue = MathF.Max(6.0f, MathF.Round(12.0f * stageScaleY));

        float boundsLeft = boundsMin.X + marginX;
        float boundsRight = MathF.Max(boundsLeft + 48.0f, boundsMax.X - marginX);
        float boundsWidth = boundsRight - boundsLeft;

        float topSafeY = boundsMin.Y + marginY;
        float dialogueTopEdgeY = stageMax.Y;
        float bottomSafeY;

        if (LastDialogueUiVisible)
        {
            float boxBottom = MathF.Round(stageMax.Y - uiLayout.BoxBottomMargin);
            float boxTop = MathF.Round(boxBottom - uiLayout.BoxHeight);
            dialogueTopEdgeY = hasSpeaker
                ? MathF.Round(boxTop - uiLayout.NameplateHeight * 0.68f)
                : boxTop;
            bottomSafeY = MathF.Min(boundsMax.Y - marginY, dialogueTopEdgeY - gapAboveDialogue);
        }
        else
        {
            bottomSafeY = boundsMax.Y - marginY;
        }

        bottomSafeY = MathF.Max(topSafeY + 32.0f, bottomSafeY);
        LastOverlayDialogueTopEdgeY = dialogueTopEdgeY;

        return new StageOverlayEnvelope(
            UiLayout: uiLayout,
            StageScaleY: stageScaleY,
            BoundsLeft: boundsLeft,
            BoundsRight: boundsRight,
            BoundsWidth: boundsWidth,
            TopSafeY: topSafeY,
            BottomSafeY: bottomSafeY,
            AvailHeight: MathF.Max(32.0f, bottomSafeY - topSafeY),
            DialogueTopEdgeY: dialogueTopEdgeY,
            DialogueVisible: LastDialogueUiVisible);
    }

    private static float LerpOverlay(float a, float b, float t) => a + (b - a) * t;

    private static float ResolveCenteredOverlayCardX(
        float2 stageMin,
        float2 stageMax,
        in StageOverlayEnvelope env,
        float cardWidth)
    {
        float stageCenterX = (stageMin.X + stageMax.X) * 0.5f;
        float idealX = stageCenterX - cardWidth * 0.5f;
        float maxLeft = MathF.Max(env.BoundsLeft, env.BoundsRight - cardWidth);
        return MathF.Round(Math.Clamp(idealX, env.BoundsLeft, maxLeft));
    }

    private void UpdateAndDrawLiveTextInputOverlay(
        ImDrawListPtr dl,
        float2 stageMin,
        float2 stageMax,
        float2 boundsMin,
        float2 boundsMax,
        int renderH,
        MuteStageState stageState,
        MuteLivePlayer? livePlayer,
        bool isPlayLive,
        IMuteRenderer renderer,
        Action<string>? onSubmitLiveInput)
    {
        bool waitingLive = isPlayLive && livePlayer is { WaitingForTextInput: true };
        bool previewInspect = !isPlayLive && !string.IsNullOrEmpty(stageState.PreviewInputVariable);

        if (!waitingLive)
        {
            IsInputPromptVisible = false;
            _wasWaitingForInputLastFrame = false;
            _liveInputWasActiveLastFrame = false;
            _confirmPressedManual = false;
            _lastPendingInputVar = null;
            _lastInputConfirmBtnMin = default;
            _lastInputConfirmBtnMax = default;

            if (!previewInspect)
            {
                IsInputPreviewVisible = false;
                LastInputFontSize = 0.0f;
                _lastInputPromptMin = default;
                _lastInputPromptMax = default;
                return;
            }
        }
        else
        {
            IsInputPreviewVisible = false;
        }

        MuteFontFamily stageFonts = ResolveStageFontFamily(renderer, renderer.StageDialogueFont);
        ImFontPtr stageFont = !stageFonts.Regular.IsNull() ? stageFonts.Regular : ImGui.GetFont();
        var env = ComputeStageOverlayEnvelope(stageMin, stageMax, boundsMin, boundsMax, renderH, stageState);
        var uiLayout = env.UiLayout;

        float widthScale = LerpOverlay(0.76f, 0.92f, uiLayout.CompactFactor);
        float targetCardW = MathF.Round(uiLayout.BoxWidth * widthScale);
        float cardW = Math.Clamp(targetCardW, MathF.Min(140.0f, env.BoundsWidth), env.BoundsWidth);

        float headerFontSize = MathF.Max(8.0f, MathF.Round(uiLayout.NameplateFontSize * 0.85f));
        float inputFontSize = MathF.Max(9.0f, MathF.Round(uiLayout.DialogueFontSize * 0.85f));
        float padX = MathF.Max(8.0f, MathF.Round(uiLayout.BoxPaddingX * 0.72f));
        float padY = MathF.Max(6.0f, MathF.Round(inputFontSize * 0.45f));
        float headerGap = MathF.Max(4.0f, MathF.Round(inputFontSize * 0.32f));
        float framePadX = MathF.Max(5.0f, MathF.Round(inputFontSize * 0.36f));
        float framePadY = MathF.Max(3.0f, MathF.Round(inputFontSize * 0.28f));
        float inputRowH = MathF.Round(inputFontSize + framePadY * 2.0f);
        float cardH = MathF.Round(padY + headerFontSize + headerGap + inputRowH + padY);

        if (cardH > env.AvailHeight)
        {
            float shrink = Math.Clamp(env.AvailHeight / MathF.Max(1.0f, cardH), 0.45f, 1.0f);
            headerFontSize = MathF.Max(7.0f, MathF.Round(headerFontSize * shrink));
            inputFontSize = MathF.Max(8.0f, MathF.Round(inputFontSize * shrink));
            padX = MathF.Max(6.0f, MathF.Round(padX * shrink));
            padY = MathF.Max(4.0f, MathF.Round(padY * shrink));
            headerGap = MathF.Max(2.0f, MathF.Round(headerGap * shrink));
            framePadX = MathF.Max(4.0f, MathF.Round(framePadX * shrink));
            framePadY = MathF.Max(2.0f, MathF.Round(framePadY * shrink));
            inputRowH = MathF.Round(inputFontSize + framePadY * 2.0f);
            cardH = MathF.Round(padY + headerFontSize + headerGap + inputRowH + padY);
        }

        LastInputFontSize = inputFontSize;

        float freeV = MathF.Max(0.0f, env.AvailHeight - cardH);
        float verticalBias = env.DialogueVisible ? 0.56f : 0.48f;
        float cardX = ResolveCenteredOverlayCardX(stageMin, stageMax, env, cardW);
        float cardY = MathF.Round(Math.Clamp(
            env.TopSafeY + freeV * verticalBias,
            env.TopSafeY,
            MathF.Max(env.TopSafeY, env.BottomSafeY - cardH)));

        float2 cardMin = new(cardX, cardY);
        float2 cardMax = new(cardX + cardW, cardY + cardH);
        _lastInputPromptMin = cardMin;
        _lastInputPromptMax = cardMax;

        float rounding = uiLayout.BoxCornerRounding;
        float shadowOff = MathF.Max(1.0f, MathF.Round(3.0f * env.StageScaleY));
        float borderThick = MathF.Max(1.0f, MathF.Round(1.2f * env.StageScaleY));
        float accentThick = MathF.Max(1.0f, MathF.Round(1.5f * env.StageScaleY));

        if (previewInspect)
        {
            IsInputPreviewVisible = true;
            dl.AddRectFilled(
                new float2(cardMin.X + shadowOff, cardMin.Y + shadowOff),
                new float2(cardMax.X + shadowOff, cardMax.Y + shadowOff),
                MuteStudioTheme.PackCol(0, 0, 0, 110),
                rounding);
            dl.AddRectFilled(cardMin, cardMax, MuteStudioTheme.PackCol(18, 22, 32, 225), rounding);
            dl.AddLine(
                new float2(cardMin.X + rounding, cardMin.Y + 1.0f),
                new float2(cardMax.X - rounding, cardMin.Y + 1.0f),
                MuteStudioTheme.StageDialogueBoxTopAccentColor,
                accentThick);
            dl.AddRect(cardMin, cardMax, MuteStudioTheme.StageDialogueBoxBorderColor, rounding, ImDrawFlags.None, borderThick);

            string previewHeader = !string.IsNullOrEmpty(stageState.PreviewInputPlaceholder)
                ? $"INPUT PREVIEW: {stageState.PreviewInputVariable} (Default: {stageState.PreviewInputPlaceholder})"
                : $"INPUT PREVIEW: {stageState.PreviewInputVariable}";

            ImGui.PushFont(stageFont, headerFontSize);
            string shownHeader = TruncateTextWithEllipsis(previewHeader, MathF.Max(24.0f, cardW - padX * 2.0f), out _);
            dl.AddText(
                stageFont,
                headerFontSize,
                new float2(cardMin.X + padX, cardMin.Y + padY),
                MuteStudioTheme.PackCol(185, 200, 225, 225),
                shownHeader);
            ImGui.PopFont();

            ImGui.PushFont(stageFont, inputFontSize);
            float confirmTextW = ImGui.CalcTextSize("Confirm"u8).X;
            float spacingPrev = MathF.Max(4.0f, MathF.Round(inputFontSize * 0.35f));
            float confirmBtnWPrev = MathF.Ceiling(confirmTextW + framePadX * 2.4f);
            float inputWPrev = MathF.Max(48.0f, cardW - padX * 2.0f - confirmBtnWPrev - spacingPrev);
            float rowTopY = MathF.Round(cardMin.Y + padY + headerFontSize + headerGap);
            float fieldRounding = MathF.Max(2.0f, MathF.Round(rounding * 0.75f));

            float2 fieldMin = new(cardMin.X + padX, rowTopY);
            float2 fieldMax = new(fieldMin.X + inputWPrev, rowTopY + inputRowH);
            dl.AddRectFilled(fieldMin, fieldMax, MuteStudioTheme.PackCol(10, 12, 18, 235), fieldRounding);
            dl.AddRect(fieldMin, fieldMax, MuteStudioTheme.StageDialogueBoxBorderColor, fieldRounding, ImDrawFlags.None, MathF.Max(1.0f, borderThick * 0.85f));

            string placeholderSample = !string.IsNullOrEmpty(stageState.PreviewInputPlaceholder)
                ? stageState.PreviewInputPlaceholder
                : "Type text...";
            string shownSample = TruncateTextWithEllipsis(placeholderSample, MathF.Max(16.0f, inputWPrev - framePadX * 2.0f), out _);
            dl.AddText(
                stageFont,
                inputFontSize,
                new float2(fieldMin.X + framePadX, MathF.Round(rowTopY + (inputRowH - inputFontSize) * 0.5f)),
                MuteStudioTheme.PackCol(150, 160, 180, 195),
                shownSample);

            float2 btnMin = new(fieldMax.X + spacingPrev, rowTopY);
            float2 btnMax = new(btnMin.X + confirmBtnWPrev, rowTopY + inputRowH);
            dl.AddRectFilled(btnMin, btnMax, MuteStudioTheme.PackCol(34, 48, 72, 220), fieldRounding);
            dl.AddRect(btnMin, btnMax, MuteStudioTheme.StageNameplateBorderColor, fieldRounding, ImDrawFlags.None, MathF.Max(1.0f, borderThick * 0.85f));
            dl.AddText(
                stageFont,
                inputFontSize,
                new float2(MathF.Round(btnMin.X + (confirmBtnWPrev - confirmTextW) * 0.5f), MathF.Round(rowTopY + (inputRowH - inputFontSize) * 0.5f)),
                MuteStudioTheme.StageNameplateTextColor,
                "Confirm");
            ImGui.PopFont();
            return;
        }

        if (livePlayer == null)
            return;

        bool justOpenedPrompt = !_wasWaitingForInputLastFrame ||
                                !string.Equals(_lastPendingInputVar, livePlayer.PendingInputVariable, StringComparison.Ordinal);
        if (justOpenedPrompt)
        {
            _wasWaitingForInputLastFrame = true;
            _lastPendingInputVar = livePlayer.PendingInputVariable;
            _liveInputValue = string.Empty;
            _liveInputImBuffer.Value16 = string.Empty;
            _focusLiveInputNextFrame = true;
            _liveInputWasActiveLastFrame = false;
            _confirmPressedManual = false;
        }

        IsInputPromptVisible = true;

        // Subtle backdrop shadow + card frame matching the VN dialogue style
        dl.AddRectFilled(
            new float2(cardMin.X + shadowOff, cardMin.Y + shadowOff),
            new float2(cardMax.X + shadowOff, cardMax.Y + shadowOff),
            MuteStudioTheme.PackCol(0, 0, 0, 125),
            rounding);
        dl.AddRectFilled(cardMin, cardMax, MuteStudioTheme.StageDialogueBoxBgColor, rounding);
        dl.AddLine(
            new float2(cardMin.X + rounding, cardMin.Y + 1.0f),
            new float2(cardMax.X - rounding, cardMin.Y + 1.0f),
            MuteStudioTheme.StageDialogueBoxTopAccentColor,
            accentThick);
        dl.AddRect(cardMin, cardMax, MuteStudioTheme.StageDialogueBoxBorderColor, rounding, ImDrawFlags.None, borderThick);

        string headerText = !string.IsNullOrEmpty(livePlayer.PendingInputPlaceholder)
            ? $"Enter input (Default: {livePlayer.PendingInputPlaceholder})"
            : "Enter input:";

        ImGui.PushFont(stageFont, headerFontSize);
        string clampedHeader = TruncateTextWithEllipsis(headerText, MathF.Max(24.0f, cardW - padX * 2.0f), out _);
        dl.AddText(
            stageFont,
            headerFontSize,
            new float2(cardMin.X + padX, cardMin.Y + padY),
            MuteStudioTheme.StageNameplateTextColor,
            clampedHeader);
        ImGui.PopFont();

        ImGui.PushFont(stageFont, inputFontSize);
        float fieldRoundingLive = MathF.Max(2.0f, MathF.Round(rounding * 0.75f));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(framePadX, framePadY));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, fieldRoundingLive);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, MathF.Max(1.0f, MathF.Round(env.StageScaleY)));
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new float4(0.04f, 0.05f, 0.08f, 0.94f));
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, new float4(0.07f, 0.09f, 0.14f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, new float4(0.09f, 0.12f, 0.19f, 0.98f));
        ImGui.PushStyleColor(ImGuiCol.Border, new float4(0.47f, 0.52f, 0.61f, 0.85f));
        ImGui.PushStyleColor(ImGuiCol.Text, new float4(0.95f, 0.96f, 0.98f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.13f, 0.19f, 0.28f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.19f, 0.28f, 0.42f, 0.98f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.24f, 0.35f, 0.52f, 1.0f));

        float spacing = MathF.Max(4.0f, MathF.Round(inputFontSize * 0.35f));
        float confirmBtnW = MathF.Ceiling(ImGui.CalcTextSize("Confirm"u8).X + framePadX * 2.4f);
        float inputW = MathF.Max(48.0f, cardW - padX * 2.0f - confirmBtnW - spacing);
        float inputRowY = MathF.Round(cardMin.Y + padY + headerFontSize + headerGap);

        ImGui.SetCursorScreenPos(new float2(cardMin.X + padX, inputRowY));
        if (!ImGui.IsAnyItemActive() && _liveInputImBuffer.ToString() != _liveInputValue)
        {
            _liveInputImBuffer.Value16 = _liveInputValue;
        }

        if (_focusLiveInputNextFrame)
        {
            if (AutoFocusLiveInputWidget)
            {
                ImGui.SetWindowFocus();
                ImGui.SetKeyboardFocusHere();
            }
            _focusLiveInputNextFrame = false;
        }

        ImGui.SetNextItemWidth(inputW);
        // Do NOT pass EnterReturnsTrue: Dear ImGui reverts uncommitted text back to InitialTextA when
        // InputText loses focus on a click outside (e.g. clicking the Confirm button).
        bool textEdited = ImGui.InputText("##LiveStageTextInput"u8, _liveInputImBuffer);
        bool isInputActive = ImGui.IsItemActive();
        bool isInputDeactivated = ImGui.IsItemDeactivated();

        if (textEdited || isInputActive || isInputDeactivated)
        {
            string currentBuf = _liveInputImBuffer.ToString();
            if (currentBuf.Length > MuteStoryEvaluator.MaxSubmittedInputLength)
            {
                currentBuf = currentBuf[..MuteStoryEvaluator.MaxSubmittedInputLength];
                _liveInputImBuffer.Value16 = currentBuf;
            }
            _liveInputValue = currentBuf;
        }

        bool enterPressed = !justOpenedPrompt &&
                            (isInputActive || isInputDeactivated || _liveInputWasActiveLastFrame) &&
                            (ImGui.IsKeyPressed(ImGuiKey.Enter, repeat: false) ||
                             ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, repeat: false));

        _liveInputWasActiveLastFrame = isInputActive;

        ImGui.SameLine(0.0f, spacing);
        bool confirmClicked = ImGui.Button("Confirm##LiveInputConfirmBtn"u8, new float2(confirmBtnW, inputRowH));
        _lastInputConfirmBtnMin = ImGui.GetItemRectMin();
        _lastInputConfirmBtnMax = ImGui.GetItemRectMax();

        ImGui.PopStyleColor(8);
        ImGui.PopStyleVar(3);
        ImGui.PopFont();

        // Ensure clicking Confirm on the exact frame InputText deactivates still registers reliably
        float2 mp = ImGui.GetIO().MousePos;
        bool mouseOverConfirm = mp.X >= _lastInputConfirmBtnMin.X && mp.X <= _lastInputConfirmBtnMax.X &&
                                mp.Y >= _lastInputConfirmBtnMin.Y && mp.Y <= _lastInputConfirmBtnMax.Y;
        if (!justOpenedPrompt && mouseOverConfirm && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            _confirmPressedManual = true;
        }

        if (_confirmPressedManual)
        {
            if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            {
                if (mouseOverConfirm)
                    confirmClicked = true;
                _confirmPressedManual = false;
            }
            else if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                _confirmPressedManual = false;
            }
        }

        if ((enterPressed || confirmClicked) && onSubmitLiveInput != null)
        {
            string submitted = _liveInputValue;
            _liveInputValue = string.Empty;
            _liveInputImBuffer.Value16 = string.Empty;
            _liveInputWasActiveLastFrame = false;
            _confirmPressedManual = false;
            if (confirmClicked)
            {
                _suppressStageClickUntilMouseUp = true;
            }
            onSubmitLiveInput(submitted);
        }
    }

    private void DrawBacklogButtonAndOverlayIfActive(
        ImDrawListPtr dl,
        float2 boundsMin,
        float2 boundsMax,
        double currentTimeSeconds,
        MuteLivePlayer? livePlayer,
        bool isPlayLive,
        IMuteRenderer renderer)
    {
        if (!isPlayLive || livePlayer == null || !livePlayer.IsActive)
        {
            _isBacklogOpen = false;
            _lastBacklogToggleBtnMin = default;
            _lastBacklogToggleBtnMax = default;
            return;
        }

        MuteFontFamily stageFonts = ResolveStageFontFamily(renderer, renderer.StageDialogueFont);

        if (_isBacklogOpen)
        {
            _lastBacklogToggleBtnMin = default;
            _lastBacklogToggleBtnMax = default;
            bool closeRequested = _backlogOverlay.Draw(
                dl,
                boundsMin,
                boundsMax,
                currentTimeSeconds,
                livePlayer,
                stageFonts);
            if (closeRequested)
            {
                _isBacklogOpen = false;
                _suppressStageClickUntilMouseUp = true;
            }
            return;
        }

        // Subtle "History (H)" pill button in top-right corner of the stage during Play Live
        string histLabel = livePlayer.History.Count > 0
            ? $"History ({livePlayer.History.Count}) [H]"
            : "History [H]";
        float2 labelSz = ImGui.CalcTextSize(histLabel);
        float btnW = MathF.Ceiling(labelSz.X + 16.0f);
        float btnH = MathF.Ceiling(labelSz.Y + 8.0f);
        float2 btnMin = new(MathF.Round(boundsMax.X - btnW - 8.0f), MathF.Round(boundsMin.Y + 8.0f));
        float2 btnMax = new(btnMin.X + btnW, btnMin.Y + btnH);
        _lastBacklogToggleBtnMin = btnMin;
        _lastBacklogToggleBtnMax = btnMax;

        ImGui.SetCursorScreenPos(btnMin);
        bool clicked = ImGui.InvisibleButton("##PlayLiveHistoryToggleBtn"u8, new float2(btnW, btnH));
        bool hovered = ImGui.IsItemHovered();

        dl.AddRectFilled(
            btnMin,
            btnMax,
            hovered ? MuteStudioTheme.PackCol(34, 46, 68, 235) : MuteStudioTheme.PackCol(18, 22, 32, 195),
            4.0f);
        dl.AddRect(
            btnMin,
            btnMax,
            hovered ? MuteStudioTheme.StageNameplateAccentColor : MuteStudioTheme.StageDialogueBoxBorderColor,
            4.0f);
        dl.AddText(
            new float2(MathF.Round(btnMin.X + 8.0f), MathF.Round(btnMin.Y + (btnH - labelSz.Y) * 0.5f)),
            hovered ? MuteStudioTheme.StageNameplateTextColor : MuteStudioTheme.PackCol(205, 215, 232, 230),
            histLabel);

        if (clicked)
        {
            IsBacklogOpen = true;
            _suppressStageClickUntilMouseUp = true;
        }
    }

    private void UpdateAndDrawChoiceOverlay(
        ImDrawListPtr dl,
        float2 stageMin,
        float2 stageMax,
        float2 boundsMin,
        float2 boundsMax,
        int renderH,
        double currentTimeSeconds,
        MuteStageState stageState,
        MuteLivePlayer? livePlayer,
        bool isPlayLive,
        IMuteRenderer renderer,
        Action<int>? onSubmitLiveChoice)
    {
        _lastChoiceBtnRects.Clear();
        MuteFontFamily stageFonts = ResolveStageFontFamily(renderer, renderer.StageDialogueFont);
        ImFontPtr stageFont = !stageFonts.Regular.IsNull() ? stageFonts.Regular : ImGui.GetFont();

        var env = ComputeStageOverlayEnvelope(stageMin, stageMax, boundsMin, boundsMax, renderH, stageState);
        var uiLayout = env.UiLayout;

        float widthScale = LerpOverlay(0.84f, 0.95f, uiLayout.CompactFactor);
        float targetCardW = MathF.Round(uiLayout.BoxWidth * widthScale);
        float cardW = Math.Clamp(targetCardW, MathF.Min(150.0f, env.BoundsWidth), env.BoundsWidth);
        float cardX = ResolveCenteredOverlayCardX(stageMin, stageMax, env, cardW);

        float rounding = MathF.Max(2.0f, MathF.Round(uiLayout.BoxCornerRounding * 0.90f));
        float shadowOff = MathF.Max(1.0f, MathF.Round(2.5f * env.StageScaleY));

        if (isPlayLive && livePlayer is { WaitingForChoiceInput: true } && livePlayer.ActiveChoices.Count > 0)
        {
            bool justOpened = !_wasWaitingForChoiceLastFrame ||
                              !string.Equals(_lastPendingChoiceVar, livePlayer.PendingChoiceVariable, StringComparison.Ordinal);
            if (justOpened)
            {
                _wasWaitingForChoiceLastFrame = true;
                _lastPendingChoiceVar = livePlayer.PendingChoiceVariable;
                _selectedChoiceIndex = 0;
            }

            int count = livePlayer.ActiveChoices.Count;
            _selectedChoiceIndex = Math.Clamp(_selectedChoiceIndex, 0, count - 1);
            IsChoicePromptVisible = true;
            IsChoicePreviewVisible = false;

            float baseFontSize = MathF.Max(8.0f, MathF.Round(uiLayout.DialogueFontSize * 0.86f));
            float rowH = MathF.Max(18.0f, MathF.Round(baseFontSize * 1.82f));
            float gap = MathF.Max(3.0f, MathF.Round(baseFontSize * 0.24f));
            float totalStackH = count * rowH + Math.Max(0, count - 1) * gap;

            if (totalStackH > env.AvailHeight && count > 0)
            {
                gap = MathF.Max(2.0f, MathF.Round(gap * 0.65f));
                rowH = MathF.Max(14.0f, MathF.Floor((env.AvailHeight - Math.Max(0, count - 1) * gap) / count));
                totalStackH = count * rowH + Math.Max(0, count - 1) * gap;
            }

            float choiceFontSize = MathF.Min(baseFontSize, MathF.Max(7.0f, MathF.Round(rowH * 0.56f)));
            LastChoiceFontSize = choiceFontSize;

            float freeV = MathF.Max(0.0f, env.AvailHeight - totalStackH);
            float verticalBias = env.DialogueVisible ? 0.60f : 0.48f;
            float startY = MathF.Round(Math.Clamp(
                env.TopSafeY + freeV * verticalBias,
                env.TopSafeY,
                MathF.Max(env.TopSafeY, env.BottomSafeY - totalStackH)));

            float padLeft = MathF.Max(8.0f, MathF.Round(choiceFontSize * 0.55f));
            float padRight = MathF.Max(8.0f, MathF.Round(choiceFontSize * 0.50f));
            float badgeSlotW = MathF.Max(16.0f, MathF.Round(choiceFontSize * 1.25f));
            float accentBarLeft = MathF.Max(2.0f, MathF.Round(2.5f * env.StageScaleY));
            float accentBarW = MathF.Max(2.0f, MathF.Round(3.5f * env.StageScaleY));
            float accentInsetY = MathF.Max(3.0f, MathF.Round(rowH * 0.14f));
            float normalBorder = MathF.Max(1.0f, MathF.Round(1.1f * env.StageScaleY));
            float hiBorder = MathF.Max(1.2f, MathF.Round(1.6f * env.StageScaleY));

            var io = ImGui.GetIO();
            bool mouseMoved = MathF.Abs(io.MouseDelta.X) > 0.01f || MathF.Abs(io.MouseDelta.Y) > 0.01f;

            for (int i = 0; i < count; i++)
            {
                var option = livePlayer.ActiveChoices[i];
                float rowY = MathF.Round(startY + i * (rowH + gap));
                float2 rowMin = new(cardX, rowY);
                float2 rowMax = new(cardX + cardW, rowY + rowH);

                ImGui.SetCursorScreenPos(rowMin);
                bool clicked = ImGui.InvisibleButton($"##LiveChoiceCard_{i}", new float2(cardW, rowH));
                _lastChoiceBtnRects.Add((ImGui.GetItemRectMin(), ImGui.GetItemRectMax()));

                bool hovered = ImGui.IsItemHovered();
                if (hovered && mouseMoved)
                {
                    _selectedChoiceIndex = i;
                }

                bool highlighted = hovered || i == _selectedChoiceIndex;
                dl.AddRectFilled(
                    new float2(rowMin.X + shadowOff, rowMin.Y + shadowOff),
                    new float2(rowMax.X + shadowOff, rowMax.Y + shadowOff),
                    MuteStudioTheme.PackCol(0, 0, 0, 120),
                    rounding);
                dl.AddRectFilled(
                    rowMin,
                    rowMax,
                    highlighted
                        ? MuteStudioTheme.PackCol(34, 48, 72, 244)
                        : MuteStudioTheme.StageDialogueBoxBgColor,
                    rounding);
                dl.AddRect(
                    rowMin,
                    rowMax,
                    highlighted
                        ? MuteStudioTheme.StageNameplateAccentColor
                        : MuteStudioTheme.StageDialogueBoxBorderColor,
                    rounding,
                    ImDrawFlags.None,
                    highlighted ? hiBorder : normalBorder);

                if (highlighted)
                {
                    dl.AddRectFilled(
                        new float2(rowMin.X + accentBarLeft, rowMin.Y + accentInsetY),
                        new float2(rowMin.X + accentBarLeft + accentBarW, rowMax.Y - accentInsetY),
                        MuteStudioTheme.StageNameplateAccentColor,
                        MathF.Max(1.5f, rounding * 0.45f));
                }

                string badgeText = i < 9 ? $"{i + 1}." : "•";
                float textY = MathF.Round(rowMin.Y + (rowH - choiceFontSize) * 0.5f);
                float badgeX = rowMin.X + padLeft;

                dl.AddText(stageFont, choiceFontSize, new float2(badgeX, textY), MuteStudioTheme.StageNameplateTextColor, badgeText);

                float labelX = badgeX + badgeSlotW;
                float maxLabelW = MathF.Max(24.0f, rowMax.X - labelX - padRight);
                DrawSingleLineRichLabel(
                    dl,
                    new float2(labelX, textY),
                    maxLabelW,
                    choiceFontSize,
                    stageFonts,
                    option.DisplayLabel,
                    MuteStudioTheme.StageDialogueTextColor,
                    currentTimeSeconds,
                    globalGlyphIndexSeed: (i + 1) * 64);

                if (clicked && !justOpened && onSubmitLiveChoice != null)
                {
                    _suppressStageClickUntilMouseUp = true;
                    _wasWaitingForChoiceLastFrame = false;
                    onSubmitLiveChoice(i);
                    break;
                }
            }
            return;
        }

        _wasWaitingForChoiceLastFrame = false;
        _lastPendingChoiceVar = null;
        IsChoicePromptVisible = false;

        if (!isPlayLive && stageState.PreviewChoices.Count > 0)
        {
            IsChoicePreviewVisible = true;
            int count = stageState.PreviewChoices.Count;

            float baseFontSize = MathF.Max(8.0f, MathF.Round(uiLayout.DialogueFontSize * 0.82f));
            float headerFontSize = MathF.Max(7.5f, MathF.Round(uiLayout.NameplateFontSize * 0.78f));
            float headerH = MathF.Round(headerFontSize * 1.45f);
            float rowH = MathF.Max(16.0f, MathF.Round(baseFontSize * 1.72f));
            float gap = MathF.Max(2.5f, MathF.Round(baseFontSize * 0.22f));
            float totalStackH = headerH + count * rowH + Math.Max(0, count - 1) * gap;

            if (totalStackH > env.AvailHeight && count > 0)
            {
                gap = MathF.Max(2.0f, MathF.Round(gap * 0.65f));
                headerFontSize = MathF.Max(7.0f, MathF.Round(headerFontSize * 0.85f));
                headerH = MathF.Round(headerFontSize * 1.35f);
                rowH = MathF.Max(14.0f, MathF.Floor((env.AvailHeight - headerH - Math.Max(0, count - 1) * gap) / count));
                totalStackH = headerH + count * rowH + Math.Max(0, count - 1) * gap;
            }

            float choiceFontSize = MathF.Min(baseFontSize, MathF.Max(7.0f, MathF.Round(rowH * 0.56f)));
            LastChoiceFontSize = choiceFontSize;

            float freeV = MathF.Max(0.0f, env.AvailHeight - totalStackH);
            float verticalBias = env.DialogueVisible ? 0.60f : 0.48f;
            float startY = MathF.Round(Math.Clamp(
                env.TopSafeY + freeV * verticalBias,
                env.TopSafeY,
                MathF.Max(env.TopSafeY, env.BottomSafeY - totalStackH)));

            string headerLabel = $"CHOICE PREVIEW: {stageState.PreviewChoiceVariable ?? "choice"}";
            ImGui.PushFont(stageFont, headerFontSize);
            string shownHeader = TruncateTextWithEllipsis(headerLabel, cardW, out _);
            float2 hSz = ImGui.CalcTextSize(shownHeader);
            dl.AddText(
                stageFont,
                headerFontSize,
                new float2(MathF.Round(cardX + (cardW - hSz.X) * 0.5f), startY),
                MuteStudioTheme.PackCol(185, 200, 225, 215),
                shownHeader);
            ImGui.PopFont();

            float padLeft = MathF.Max(8.0f, MathF.Round(choiceFontSize * 0.55f));
            float padRight = MathF.Max(8.0f, MathF.Round(choiceFontSize * 0.50f));
            float badgeSlotW = MathF.Max(16.0f, MathF.Round(choiceFontSize * 1.25f));
            float tagFontSize = MathF.Max(7.0f, MathF.Round(choiceFontSize * 0.85f));
            float borderThick = MathF.Max(1.0f, MathF.Round(1.0f * env.StageScaleY));

            ImGui.PushFont(stageFont, tagFontSize);
            float disabledTagWidth = ImGui.CalcTextSize("[if false]"u8).X;
            ImGui.PopFont();

            float rowsStartY = startY + headerH;
            for (int i = 0; i < count; i++)
            {
                var item = stageState.PreviewChoices[i];
                float rowY = MathF.Round(rowsStartY + i * (rowH + gap));
                float2 rowMin = new(cardX, rowY);
                float2 rowMax = new(cardX + cardW, rowY + rowH);
                _lastChoiceBtnRects.Add((rowMin, rowMax));

                byte alpha = item.IsEnabled ? (byte)220 : (byte)115;
                dl.AddRectFilled(
                    rowMin,
                    rowMax,
                    item.IsEnabled
                        ? MuteStudioTheme.PackCol(20, 24, 34, alpha)
                        : MuteStudioTheme.PackCol(18, 18, 22, alpha),
                    rounding);
                dl.AddRect(
                    rowMin,
                    rowMax,
                    item.IsEnabled
                        ? MuteStudioTheme.StageDialogueBoxBorderColor
                        : MuteStudioTheme.PackCol(95, 95, 105, alpha),
                    rounding,
                    ImDrawFlags.None,
                    borderThick);

                float textY = MathF.Round(rowMin.Y + (rowH - choiceFontSize) * 0.5f);
                string badgeText = i < 9 ? $"{i + 1}." : "•";
                dl.AddText(
                    stageFont,
                    choiceFontSize,
                    new float2(rowMin.X + padLeft, textY),
                    item.IsEnabled ? MuteStudioTheme.StageNameplateTextColor : MuteStudioTheme.PackCol(135, 135, 145, alpha),
                    badgeText);

                float rightReserve = item.IsEnabled ? padRight : (disabledTagWidth + padRight * 1.8f);
                float labelX = rowMin.X + padLeft + badgeSlotW;
                float maxLabelW = MathF.Max(24.0f, rowMax.X - labelX - rightReserve);
                uint baseLabelCol = item.IsEnabled
                    ? MuteStudioTheme.StageDialogueTextColor
                    : MuteStudioTheme.PackCol(150, 150, 160, alpha);
                DrawSingleLineRichLabel(
                    dl,
                    new float2(labelX, textY),
                    maxLabelW,
                    choiceFontSize,
                    stageFonts,
                    item.DisplayLabel,
                    baseLabelCol,
                    currentTimeSeconds,
                    globalGlyphIndexSeed: (i + 1) * 64);

                if (!item.IsEnabled)
                {
                    const string disabledTag = "[if false]";
                    float tagY = MathF.Round(rowMin.Y + (rowH - tagFontSize) * 0.5f);
                    dl.AddText(
                        stageFont,
                        tagFontSize,
                        new float2(MathF.Round(rowMax.X - disabledTagWidth - padRight), tagY),
                        MuteStudioTheme.PackCol(215, 155, 85, 195),
                        disabledTag);
                }
            }
        }
        else
        {
            IsChoicePreviewVisible = false;
            LastChoiceFontSize = 0.0f;
        }
    }

    private void DrawSingleLineRichLabel(
        ImDrawListPtr dl,
        float2 pos,
        float maxWidth,
        float fontSize,
        MuteFontFamily stageFonts,
        string richLabel,
        uint defaultColor,
        double currentTimeSeconds,
        int globalGlyphIndexSeed)
    {
        if (string.IsNullOrEmpty(richLabel) || maxWidth <= 2.0f)
            return;

        string stripped = MuteRichText.StripRichTextTags(richLabel);
        ImFontPtr baseFont = stageFonts.Resolve(false, false);
        bool pushedFont = false;
        if (!baseFont.IsNull())
        {
            ImGui.PushFont(baseFont, fontSize);
            pushedFont = true;
        }

        string shownPlain = TruncateTextWithEllipsis(stripped, maxWidth, out bool wasTruncated);
        if (pushedFont)
        {
            ImGui.PopFont();
        }

        if (wasTruncated)
        {
            if (!baseFont.IsNull())
                dl.AddText(baseFont, fontSize, pos, defaultColor, shownPlain);
            else
                dl.AddText(pos, defaultColor, shownPlain);
            return;
        }

        MuteRichText.ParseRuns(richLabel, _choiceRunsScratch);
        var row = new MuteRichTextRow(_choiceRunsScratch, stripped, stripped.Length);
        DrawRichTextRowRuns(
            dl,
            pos,
            fontSize,
            stageFonts,
            row,
            defaultColor,
            currentTimeSeconds,
            maxVisibleChars: int.MaxValue,
            globalGlyphIndexSeed: globalGlyphIndexSeed);
    }

    private static string TruncateTextWithEllipsis(string text, float maxWidth, out bool wasTruncated)
    {
        if (string.IsNullOrEmpty(text))
        {
            wasTruncated = false;
            return string.Empty;
        }

        if (maxWidth <= 2.0f)
        {
            wasTruncated = true;
            return string.Empty;
        }

        if (ImGui.CalcTextSize(text).X <= maxWidth)
        {
            wasTruncated = false;
            return text;
        }

        const string ellipsis = "...";
        float ellipsisW = ImGui.CalcTextSize(ellipsis).X;
        if (ellipsisW > maxWidth)
        {
            wasTruncated = true;
            return string.Empty;
        }

        int low = 0;
        int high = text.Length;
        while (low < high)
        {
            int mid = (low + high + 1) / 2;
            string candidate = string.Concat(text.AsSpan(0, mid), ellipsis);
            if (ImGui.CalcTextSize(candidate).X <= maxWidth)
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }

        wasTruncated = true;
        if (low <= 0)
            return ellipsis;

        return text[..low].TrimEnd() + ellipsis;
    }

    private void CompositeStageTargetOrFallback(
        ImDrawListPtr dl,
        float2 stageMin,
        float2 stageMax,
        double currentTimeSeconds,
        MuteProject project,
        MuteStageState stageState,
        MuteLivePlayer? livePlayer,
        bool isPlayLive,
        bool previewCrispUi,
        int renderH,
        MuteStageRenderTarget stageTarget,
        IMuteRenderer renderer)
    {
        LastDialogueUiVisible = ShouldShowDialogueUi(stageState, livePlayer, isPlayLive);
        if (stageTarget.IsValid)
        {
            dl.AddImage(
                stageTarget.TextureRef,
                stageMin,
                stageMax,
                stageTarget.Uv0,
                stageTarget.Uv1,
                MuteStudioTheme.PackCol(255, 255, 255, 255));

            if (previewCrispUi)
            {
                _lastDialogueRenderedAsOverlay = true;
                if (LastDialogueUiVisible)
                {
                    ImFontPtr overlayFont = !renderer.StageDialogueFont.IsNull()
                        ? renderer.StageDialogueFont
                        : ImGui.GetFont();
                    MuteFontFamily overlayFonts = ResolveStageFontFamily(renderer, overlayFont);
                    dl.PushClipRect(stageMin, stageMax, true);
                    DrawFormalizedDialogueBox(
                        dl,
                        stageMin,
                        stageMax,
                        referenceResolutionHeight: renderH,
                        overlayFonts,
                        currentTimeSeconds,
                        stageState,
                        livePlayer,
                        isPlayLive);
                    dl.PopClipRect();
                }
            }
            else
            {
                _lastDialogueRenderedAsOverlay = false;
            }
        }
        else
        {
            _lastDialogueRenderedAsOverlay = false;
            ImFontPtr fallbackFont = !renderer.StageDialogueFont.IsNull()
                ? renderer.StageDialogueFont
                : ImGui.GetFont();
            DrawStageOffscreenContent(
                dl,
                stageMin,
                stageMax,
                fallbackFont,
                currentTimeSeconds,
                project,
                stageState,
                livePlayer,
                isPlayLive,
                renderDialogueInTarget: true,
                renderer);
        }
    }

    private void DrawPreviewHeaderBar(
        MuteProject project,
        MuteStageState stageState,
        bool isPlayLive,
        bool isSkipping,
        MutePreviewResolution previewResolution,
        MutePreviewScaleMode previewScaleMode,
        bool previewCrispUi,
        int curResW,
        int curResH,
        MuteAudioService audio,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action onTogglePlayLive,
        Action onTogglePreviewScaleMode,
        Action<MutePreviewResolution> onSelectPreviewResolution,
        Action<bool> onSetPreviewCrispUi,
        Action onEnterFullscreenPlayLive,
        Action onAudioSettingsChanged,
        out float2 audioBtnMin,
        out float2 audioBtnMax,
        out bool audioBtnHovered)
    {
        string bgmLabel = string.IsNullOrEmpty(stageState.ActiveBgm) ? "None" : stageState.ActiveBgm;
        string resHeaderBadge = previewResolution == MutePreviewResolution.ProjectBase
            ? $"Base {curResW}x{curResH}"
            : previewResolution.ToShortLabel();

        string fullLeftText = $"PREVIEW ({resHeaderBadge})  |  BGM: {bgmLabel}";
        LastHeaderFullLeftText = fullLeftText;
        LastHeaderWindowRightX = ImGui.GetWindowPos().X + ImGui.GetWindowSize().X;

        const float iconSize = 16.0f;
        float2 iconDim = new(iconSize, iconSize);
        var style = ImGui.GetStyle();
        float padX = style.FramePadding.X;
        float padY = style.FramePadding.Y;
        float singleBtnW = iconSize + padX * 2.0f;
        float singleBtnH = iconSize + padY * 2.0f;
        float scaleBtnW = MathF.Ceiling(MathF.Max(ImGui.CalcTextSize("Fit"u8).X, ImGui.CalcTextSize("1:1"u8).X)) + padX * 2.0f + 6.0f;
        float spacing = 4.0f;

        string playToggleIcon = isPlayLive ? "icon_pause.webp" : "icon_play.webp";
        var (foundPlayIcon, playTex) = tryGetEngineIcon(playToggleIcon);
        var (foundScreenIcon, screenTex) = tryGetEngineIcon("icon_screen.webp");
        var (foundFullIcon, fullTex) = tryGetEngineIcon("icon_fullscreen.webp");
        bool effectivelyMuted = audio.IsMuted || audio.Volume <= 0.0001f;
        string muteIconFile = effectivelyMuted ? "icon_mute.webp" : "icon_audio.webp";
        var (foundMuteIcon, muteTex) = tryGetEngineIcon(muteIconFile);

        float resBtnW = foundScreenIcon ? singleBtnW : MathF.Max(singleBtnW, MathF.Ceiling(ImGui.CalcTextSize("Res"u8).X) + padX * 2.0f);
        float fullBtnW = foundFullIcon ? singleBtnW : MathF.Max(singleBtnW, MathF.Ceiling(ImGui.CalcTextSize("Full"u8).X) + padX * 2.0f);
        string fallbackMuteLabel = effectivelyMuted ? "Unmute" : "Mute";
        float muteBtnW = foundMuteIcon ? singleBtnW : MathF.Max(singleBtnW, MathF.Ceiling(ImGui.CalcTextSize(fallbackMuteLabel).X) + padX * 2.0f);

        float otherButtonsW = scaleBtnW + resBtnW + fullBtnW + muteBtnW + spacing * 4.0f;

        string fullModeLabel;
        string compactModeLabel;
        float4 pillBg;
        float4 pillBgHover;
        float4 pillBgActive;
        float4 pillBorder;
        float4 pillTextCol;

        if (isPlayLive && isSkipping)
        {
            fullModeLabel = "SKIPPING >>";
            compactModeLabel = "Skip >>";
            pillBg = new float4(0.68f, 0.48f, 0.12f, 0.96f);
            pillBgHover = new float4(0.78f, 0.56f, 0.16f, 1.0f);
            pillBgActive = new float4(0.58f, 0.40f, 0.10f, 1.0f);
            pillBorder = new float4(0.98f, 0.80f, 0.30f, 0.95f);
            pillTextCol = new float4(1.0f, 0.96f, 0.82f, 1.0f);
        }
        else if (isPlayLive)
        {
            fullModeLabel = "PLAY LIVE";
            compactModeLabel = "Live";
            pillBg = new float4(0.15f, 0.52f, 0.32f, 0.96f);
            pillBgHover = new float4(0.20f, 0.62f, 0.38f, 1.0f);
            pillBgActive = new float4(0.12f, 0.44f, 0.27f, 1.0f);
            pillBorder = new float4(0.36f, 0.86f, 0.58f, 0.95f);
            pillTextCol = new float4(0.93f, 1.0f, 0.96f, 1.0f);
        }
        else
        {
            fullModeLabel = "CODE INSPECT";
            compactModeLabel = "Inspect";
            pillBg = new float4(0.24f, 0.25f, 0.29f, 0.96f);
            pillBgHover = new float4(0.32f, 0.31f, 0.25f, 1.0f);
            pillBgActive = new float4(0.20f, 0.20f, 0.22f, 1.0f);
            pillBorder = new float4(0.86f, 0.70f, 0.28f, 0.88f);
            pillTextCol = new float4(0.96f, 0.84f, 0.44f, 1.0f);
        }

        const float pillIconSlotW = 14.0f;
        const float pillInnerGap = 6.0f;
        float pillPadX = MathF.Max(8.0f, padX + 3.0f);

        float fullPillW = MathF.Ceiling(pillPadX * 2.0f + pillIconSlotW + pillInnerGap + ImGui.CalcTextSize(fullModeLabel).X);
        float compactPillW = MathF.Ceiling(pillPadX * 2.0f + pillIconSlotW + pillInnerGap + ImGui.CalcTextSize(compactModeLabel).X);

        float startCursorX = ImGui.GetCursorPosX();
        float headerAvailW = ImGui.GetContentRegionAvail().X;

        string displayedPillLabel;
        float playBtnW;
        if (otherButtonsW + fullPillW <= headerAvailW - 72.0f)
        {
            displayedPillLabel = fullModeLabel;
            playBtnW = fullPillW;
        }
        else if (otherButtonsW + compactPillW <= headerAvailW - 28.0f)
        {
            displayedPillLabel = compactModeLabel;
            playBtnW = compactPillW;
        }
        else
        {
            displayedPillLabel = string.Empty;
            playBtnW = singleBtnW;
        }

        LastPlayToggleModeLabel = string.IsNullOrEmpty(displayedPillLabel) ? compactModeLabel : displayedPillLabel;
        LastPlayToggleBgColor = pillBg;

        float totalButtonsW = playBtnW + otherButtonsW;
        float maxLeftTextW = MathF.Max(0.0f, headerAvailW - totalButtonsW - 8.0f);
        string displayedLeftText = TruncateTextWithEllipsis(fullLeftText, maxLeftTextW, out bool leftWasTruncated);
        LastHeaderDisplayedLeftText = displayedLeftText;
        LastHeaderWasTruncated = leftWasTruncated;

        ImGui.AlignTextToFramePadding();
        if (!string.IsNullOrEmpty(displayedLeftText))
        {
            ImGui.Text(displayedLeftText);
            if (leftWasTruncated && ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(fullLeftText);
            }
            ImGui.SameLine(0.0f, 0.0f);
        }

        float rightStart = MathF.Max(startCursorX, startCursorX + headerAvailW - totalButtonsW);
        if (rightStart > ImGui.GetCursorPosX())
        {
            ImGui.SetCursorPosX(rightStart);
        }

        // 1. Merged Play Live / Code Inspect (Pause) Mode Pill Button
        bool playToggleClicked = ImGui.InvisibleButton("##PreviewPlayToggleBtn"u8, new float2(playBtnW, singleBtnH));
        bool playHovered = ImGui.IsItemHovered();
        bool playActive = ImGui.IsItemActive();
        _lastPlayBtnMin = ImGui.GetItemRectMin();
        _lastPlayBtnMax = ImGui.GetItemRectMax();

        var headerDl = ImGui.GetWindowDrawList();
        float4 activePillBg = playActive ? pillBgActive : (playHovered ? pillBgHover : pillBg);
        float rounding = MathF.Max(4.0f, style.FrameRounding);
        headerDl.AddRectFilled(_lastPlayBtnMin, _lastPlayBtnMax, ImGui.ColorConvertFloat4ToU32(activePillBg), rounding);
        headerDl.AddRect(_lastPlayBtnMin, _lastPlayBtnMax, ImGui.ColorConvertFloat4ToU32(pillBorder), rounding, ImDrawFlags.None, 1.2f);

        uint pillFgU32 = ImGui.ColorConvertFloat4ToU32(pillTextCol);
        float btnCenterY = (_lastPlayBtnMin.Y + _lastPlayBtnMax.Y) * 0.5f;
        float iconAnchorX = string.IsNullOrEmpty(displayedPillLabel)
            ? (_lastPlayBtnMin.X + _lastPlayBtnMax.X - pillIconSlotW) * 0.5f
            : _lastPlayBtnMin.X + pillPadX;

        if (foundPlayIcon)
        {
            float2 iMin = new(MathF.Round(iconAnchorX), MathF.Round(btnCenterY - pillIconSlotW * 0.5f));
            float2 iMax = new(iMin.X + pillIconSlotW, iMin.Y + pillIconSlotW);
            headerDl.AddImage(playTex.TextureRef, iMin, iMax, new float2(0.0f, 0.0f), new float2(1.0f, 1.0f), pillFgU32);
        }
        else if (isPlayLive)
        {
            // Vector pause bars fallback
            float barW = 3.0f;
            float barH = 10.0f;
            float bx = MathF.Round(iconAnchorX + 2.0f);
            float by = MathF.Round(btnCenterY - barH * 0.5f);
            headerDl.AddRectFilled(new float2(bx, by), new float2(bx + barW, by + barH), pillFgU32, 1.0f);
            headerDl.AddRectFilled(new float2(bx + barW + 3.0f, by), new float2(bx + barW * 2.0f + 3.0f, by + barH), pillFgU32, 1.0f);
        }
        else
        {
            // Vector play triangle fallback
            float tx = MathF.Round(iconAnchorX + 2.0f);
            float ty = MathF.Round(btnCenterY);
            headerDl.AddTriangleFilled(
                new float2(tx, ty - 5.5f),
                new float2(tx, ty + 5.5f),
                new float2(tx + 9.5f, ty),
                pillFgU32);
        }

        if (!string.IsNullOrEmpty(displayedPillLabel))
        {
            float textY = MathF.Round(btnCenterY - ImGui.GetTextLineHeight() * 0.5f);
            float textX = MathF.Round(iconAnchorX + pillIconSlotW + pillInnerGap);
            headerDl.AddText(new float2(textX, textY), pillFgU32, displayedPillLabel);
        }

        if (playHovered)
        {
            ImGui.SetTooltip(isPlayLive
                ? "Playing Live — Click to Pause & Return to Code Inspect (Space / F5)"u8
                : "Code Inspect Mode — Click to Play Live from Cursor (F5)"u8);
        }
        if (playToggleClicked)
        {
            onTogglePlayLive();
        }

        ImGui.SameLine(0.0f, spacing);

        // 2. Display Scale Mode Toggle Button ("Fit" vs "1:1")
        string scaleBtnLabel = $"{previewScaleMode.ToButtonLabel()}##PreviewScaleModeBtn";
        bool scaleModeClicked = ImGui.Button(scaleBtnLabel, new float2(scaleBtnW, singleBtnH));
        _lastScaleModeBtnMin = ImGui.GetItemRectMin();
        _lastScaleModeBtnMax = ImGui.GetItemRectMax();
        if (ImGui.IsItemHovered())
        {
            int dispW = Math.Max(1, (int)MathF.Round(_lastStageMax.X - _lastStageMin.X));
            int dispH = Math.Max(1, (int)MathF.Round(_lastStageMax.Y - _lastStageMin.Y));
            string modeDesc = previewScaleMode == MutePreviewScaleMode.Fit
                ? "Fit to Panel (Linear Smooth Upscale) — Click to switch to 1:1"
                : "1:1 Pixel Size — Click to switch to Fit to Panel";
            ImGui.SetTooltip($"{modeDesc}\nRender Target: {curResW}x{curResH}  |  Display Size: {dispW}x{dispH}");
        }
        if (scaleModeClicked)
        {
            onTogglePreviewScaleMode();
        }

        ImGui.SameLine(0.0f, spacing);

        // 3. Debug Render Resolution Dropdown Button (icon_screen.webp)
        bool resBtnClicked;
        if (foundScreenIcon)
        {
            resBtnClicked = ImGui.ImageButton("##PreviewResolutionBtn"u8, screenTex.TextureRef, iconDim);
        }
        else
        {
            resBtnClicked = ImGui.Button("Res##PreviewResolutionBtn"u8, new float2(resBtnW, singleBtnH));
        }
        _lastResolutionBtnMin = ImGui.GetItemRectMin();
        _lastResolutionBtnMax = ImGui.GetItemRectMax();

        if (ImGui.IsItemHovered())
        {
            string uiModeDesc = previewCrispUi ? "Crisp Native Vector UI" : "Baked into Render Target";
            ImGui.SetTooltip($"Debug Render Resolution: {previewResolution.ToShortLabel()} ({curResW}x{curResH})\nUI Layer: {uiModeDesc}");
        }
        if (resBtnClicked)
        {
            ImGui.OpenPopup("##PreviewResolutionPopup"u8);
        }

        ImGui.SetNextWindowPos(new float2(_lastResolutionBtnMin.X, _lastResolutionBtnMax.Y + 2.0f), ImGuiCond.Appearing);
        IsResolutionPopupOpen = ImGui.BeginPopup("##PreviewResolutionPopup"u8);
        if (IsResolutionPopupOpen)
        {
            int baseW = Math.Max(1, project.Settings.BaseWidth);
            int baseH = Math.Max(1, project.Settings.BaseHeight);

            ImGui.TextDisabled("Debug Render Resolution"u8);
            ImGui.Separator();

            string baseOptionLabel = $"Project Base ({baseW}x{baseH})";
            if (ImGui.MenuItem(baseOptionLabel, ""u8, previewResolution == MutePreviewResolution.ProjectBase))
            {
                onSelectPreviewResolution(MutePreviewResolution.ProjectBase);
            }

            ImGui.Separator();

            MutePreviewResolution[] fixedPresets =
            [
                MutePreviewResolution.P360,
                MutePreviewResolution.P480,
                MutePreviewResolution.P720,
                MutePreviewResolution.P1080
            ];

            foreach (var preset in fixedPresets)
            {
                var (pw, ph) = ComputePresetPixelSize(preset, baseW, baseH);
                string defaultTag = (pw == baseW && ph == baseH) ? " [Base]" : string.Empty;
                string optionLabel = $"{preset.ToShortLabel()} ({pw}x{ph}){defaultTag}";
                if (ImGui.MenuItem(optionLabel, ""u8, preset == previewResolution))
                {
                    onSelectPreviewResolution(preset);
                }
            }

            ImGui.Separator();
            ImGui.TextDisabled("UI & Typography"u8);
            if (ImGui.MenuItem("Crisp Vector UI & Text"u8, ""u8, previewCrispUi))
            {
                onSetPreviewCrispUi(!previewCrispUi);
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("Render responsive dialogue UI at native display pixels while keeping stage art at debug resolution.\nUncheck to bake UI directly into the low-res framebuffer."u8);
            }

            ImGui.EndPopup();
        }

        ImGui.SameLine(0.0f, spacing);

        // 4. Fullscreen Play Live Button
        bool fullscreenClicked;
        if (foundFullIcon)
        {
            fullscreenClicked = ImGui.ImageButton("##PreviewFullscreenBtn"u8, fullTex.TextureRef, iconDim);
        }
        else
        {
            fullscreenClicked = ImGui.Button("Full##PreviewFullscreenBtn"u8, new float2(fullBtnW, singleBtnH));
        }
        _lastFullscreenBtnMin = ImGui.GetItemRectMin();
        _lastFullscreenBtnMax = ImGui.GetItemRectMax();
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip($"Play Live in Fullscreen at {previewResolution.ToShortLabel()} ({curResW}x{curResH}) — Esc to exit");
        }
        if (fullscreenClicked)
        {
            onEnterFullscreenPlayLive();
        }

        ImGui.SameLine(0.0f, spacing);

        // 5. Audio Button (Click = Mute/Unmute, Hover = Volume Slider)
        bool muteClicked;
        if (foundMuteIcon)
        {
            muteClicked = ImGui.ImageButton("##PreviewMuteToggleBtn"u8, muteTex.TextureRef, iconDim);
        }
        else
        {
            muteClicked = ImGui.Button($"{fallbackMuteLabel}##PreviewMuteToggleBtn", new float2(muteBtnW, singleBtnH));
        }

        audioBtnMin = ImGui.GetItemRectMin();
        audioBtnMax = ImGui.GetItemRectMax();
        _lastAudioBtnMin = audioBtnMin;
        _lastAudioBtnMax = audioBtnMax;
        audioBtnHovered = ImGui.IsItemHovered();

        if (muteClicked)
        {
            if (audio.IsMuted && audio.Volume <= 0.0001f)
            {
                audio.Volume = MuteAudioService.DefaultVolume;
            }
            audio.IsMuted = !audio.IsMuted;
            onAudioSettingsChanged();
        }
    }

    private void DrawAudioHoverSliderIfActive(
        double currentTimeSeconds,
        float2 audioBtnMin,
        float2 audioBtnMax,
        bool audioBtnHovered,
        MuteAudioService audio,
        Action onAudioSettingsChanged)
    {
        if (audioBtnHovered)
        {
            _audioSliderOpen = true;
            _audioHoverGraceDeadline = currentTimeSeconds + AudioHoverGraceSeconds;
        }

        if (!_audioSliderOpen)
        {
            _lastAudioOverlayMin = default;
            _lastAudioOverlayMax = default;
            return;
        }

        var io = ImGui.GetIO();
        const float overlayWidth = 176.0f;
        const float overlayHeight = 52.0f;

        float posX = Math.Clamp(audioBtnMax.X - overlayWidth, 4.0f, MathF.Max(4.0f, io.DisplaySize.X - overlayWidth - 4.0f));
        float posY = audioBtnMax.Y + 3.0f;

        ImGui.SetNextWindowPos(new float2(posX, posY), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(overlayWidth, overlayHeight), ImGuiCond.Always);

        var overlayFlags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                           ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
                           ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing;

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(8.0f, 6.0f));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new float4(0.11f, 0.12f, 0.16f, 0.97f));
        ImGui.PushStyleColor(ImGuiCol.Border, new float4(0.42f, 0.48f, 0.60f, 0.95f));

        bool sliderActive = false;
        bool overlayHovered = false;

        if (ImGui.Begin("##PreviewAudioHoverOverlay", overlayFlags))
        {
            _lastAudioOverlayMin = ImGui.GetWindowPos();
            _lastAudioOverlayMax = _lastAudioOverlayMin + ImGui.GetWindowSize();
            overlayHovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);

            int pct = (int)MathF.Round(audio.Volume * 100.0f);
            string label = audio.IsMuted ? $"Volume: Muted ({pct}%)" : $"Volume: {pct}%";
            ImGui.Text(label);

            float volPct = audio.Volume * 100.0f;
            ImGui.SetNextItemWidth(-1.0f);
            if (ImGui.SliderFloat("##PreviewAudioVolumeSlider"u8, ref volPct, 0.0f, 100.0f, "%.0f%%"u8))
            {
                audio.Volume = Math.Clamp(volPct / 100.0f, 0.0f, 1.0f);
                if (audio.IsMuted && audio.Volume > 0.005f)
                {
                    audio.IsMuted = false;
                }
                onAudioSettingsChanged();
            }

            sliderActive = ImGui.IsItemActive();
            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                onAudioSettingsChanged();
            }
        }
        ImGui.End();

        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar();

        // Bridge region between the Audio button and the overlay directly below it
        float2 mp = io.MousePos;
        bool inBridgeGap = mp.X >= MathF.Min(audioBtnMin.X, _lastAudioOverlayMin.X) &&
                           mp.X <= MathF.Max(audioBtnMax.X, _lastAudioOverlayMax.X) &&
                           mp.Y >= audioBtnMin.Y &&
                           mp.Y <= _lastAudioOverlayMax.Y;

        if (audioBtnHovered || overlayHovered || sliderActive || inBridgeGap)
        {
            _audioHoverGraceDeadline = currentTimeSeconds + AudioHoverGraceSeconds;
        }
        else if (currentTimeSeconds > _audioHoverGraceDeadline)
        {
            _audioSliderOpen = false;
            _lastAudioOverlayMin = default;
            _lastAudioOverlayMax = default;
        }
    }

    private static bool ShouldShowDialogueUi(
        MuteStageState stageState,
        MuteLivePlayer? livePlayer,
        bool isPlayLive)
    {
        bool hideBoxForIntro = isPlayLive && livePlayer is { HideFreshDialogueDuringStageIntro: true };
        return !hideBoxForIntro &&
               (!string.IsNullOrEmpty(stageState.DialogueText) ||
                !string.IsNullOrEmpty(stageState.ActiveSpeakerDisplayName) ||
                (isPlayLive && livePlayer is { IsTypewriting: true }));
    }

    private void DrawStageOffscreenContent(
        ImDrawListPtr dl,
        float2 stageMin,
        float2 stageMax,
        ImFontPtr stageDialogueFont,
        double currentTimeSeconds,
        MuteProject project,
        MuteStageState stageState,
        MuteLivePlayer? livePlayer,
        bool isPlayLive,
        bool renderDialogueInTarget,
        IMuteRenderer renderer)
    {
        float stageW = MathF.Max(1.0f, stageMax.X - stageMin.X);
        float stageH = MathF.Max(1.0f, stageMax.Y - stageMin.Y);
        float scaleX = stageW / MuteDialogueStyle.VirtualWidth;
        float scaleY = stageH / MuteDialogueStyle.VirtualHeight;

        dl.PushClipRect(stageMin, stageMax, true);

        // Base stage clear
        dl.AddRectFilled(stageMin, stageMax, MuteStudioTheme.PackCol(20, 22, 28, 255));
        _lastRenderedSpriteBounds.Clear();

        float2 cameraOffset = default;
        bool isTransitioning = isPlayLive && livePlayer is { IsInTransition: true };
        string? transKind = isTransitioning ? livePlayer!.ActiveTransitionKind : null;
        float transProgress = isTransitioning ? livePlayer!.TransitionProgress : 1.0f;

        if (isTransitioning && transKind is "shake" or "hpunch" or "vpunch")
        {
            float damper = 1.0f - transProgress;
            float waveX = MathF.Sin(transProgress * MathF.PI * 10.0f) * damper * (15.0f * scaleX);
            float waveY = MathF.Cos(transProgress * MathF.PI * 12.0f) * damper * (11.0f * scaleY);
            cameraOffset = transKind switch
            {
                "hpunch" => new float2(waveX, 0.0f),
                "vpunch" => new float2(0.0f, waveY),
                _ => new float2(waveX, waveY * 0.7f)
            };
        }

        // 1 & 2. Background & Character Sprites (with live transition compositing)
        if (isTransitioning && transKind == "dissolve" && livePlayer!.PreviousStage != null)
        {
            DrawStageBackgroundAndSprites(dl, stageMin, stageMax, project, livePlayer.PreviousStage, renderer, alphaMultiplier: 1.0f);
            DrawStageBackgroundAndSprites(dl, stageMin, stageMax, project, stageState, renderer, alphaMultiplier: transProgress);
        }
        else if (isTransitioning && transKind == "fade")
        {
            if (transProgress < 0.5f && livePlayer!.PreviousStage != null)
            {
                DrawStageBackgroundAndSprites(dl, stageMin, stageMax, project, livePlayer.PreviousStage, renderer, alphaMultiplier: 1.0f);
                byte blackAlpha = (byte)Math.Clamp(transProgress * 2.0f * 255.0f, 0.0f, 255.0f);
                dl.AddRectFilled(stageMin, stageMax, MuteStudioTheme.PackCol(0, 0, 0, blackAlpha));
            }
            else
            {
                DrawStageBackgroundAndSprites(dl, stageMin, stageMax, project, stageState, renderer, alphaMultiplier: 1.0f);
                float fadeIn = (1.0f - transProgress) * 2.0f;
                byte blackAlpha = (byte)Math.Clamp(fadeIn * 255.0f, 0.0f, 255.0f);
                dl.AddRectFilled(stageMin, stageMax, MuteStudioTheme.PackCol(0, 0, 0, blackAlpha));
            }
        }
        else if (isTransitioning && transKind == "wipe" && livePlayer!.PreviousStage != null)
        {
            DrawStageBackgroundAndSprites(dl, stageMin, stageMax, project, livePlayer.PreviousStage, renderer, alphaMultiplier: 1.0f);
            float wipeX = stageMin.X + stageW * transProgress;
            dl.PushClipRect(stageMin, new float2(wipeX, stageMax.Y), true);
            DrawStageBackgroundAndSprites(dl, stageMin, stageMax, project, stageState, renderer, alphaMultiplier: 1.0f);
            dl.PopClipRect();
        }
        else
        {
            DrawStageBackgroundAndSprites(
                dl,
                stageMin + cameraOffset,
                stageMax + cameraOffset,
                project,
                stageState,
                renderer,
                alphaMultiplier: 1.0f);
        }

        // 3. Formalized 3-Row Dialogue Box & Speaker Nameplate (when rendered into offscreen target)
        if (renderDialogueInTarget && ShouldShowDialogueUi(stageState, livePlayer, isPlayLive))
        {
            MuteFontFamily targetFonts = ResolveStageFontFamily(renderer, stageDialogueFont);
            DrawFormalizedDialogueBox(
                dl,
                stageMin,
                stageMax,
                referenceResolutionHeight: stageH,
                targetFonts,
                currentTimeSeconds,
                stageState,
                livePlayer,
                isPlayLive);
        }

        dl.PopClipRect();
    }

    private void DrawStageBackgroundAndSprites(
        ImDrawListPtr dl,
        float2 stageMin,
        float2 stageMax,
        MuteProject project,
        MuteStageState stageState,
        IMuteRenderer renderer,
        float alphaMultiplier)
    {
        byte alphaByte = (byte)Math.Clamp(alphaMultiplier * 255.0f, 0.0f, 255.0f);
        if (alphaByte == 0)
            return;

        uint imageTint = MuteStudioTheme.PackCol(255, 255, 255, alphaByte);
        float stageW = stageMax.X - stageMin.X;
        float stageH = stageMax.Y - stageMin.Y;

        // 1. Background Layer
        if (!string.IsNullOrEmpty(stageState.ActiveBackground) &&
            project.ResolvedAssetPaths.TryGetValue($"bg.{stageState.ActiveBackground}", out var bgPath) &&
            renderer.TryGetOrLoadTexture(bgPath, out var bgTex))
        {
            dl.AddImage(bgTex.TextureRef, stageMin, stageMax, new float2(0, 0), new float2(1, 1), imageTint);
        }
        else if (!string.IsNullOrEmpty(stageState.ActiveBackground))
        {
            dl.AddRectFilled(stageMin, stageMax, MuteStudioTheme.PackCol(28, 32, 42, alphaByte));
            dl.AddText(
                new float2(stageMin.X + 12.0f, stageMin.Y + 12.0f),
                MuteStudioTheme.PackCol(220, 180, 100, alphaByte),
                $"[BG: {stageState.ActiveBackground}]");
        }

        // 2. Character Sprites Layer (always scaled to 100% viewport height, bottom-aligned, preserving aspect ratio)
        foreach (var sprite in stageState.Sprites.Values)
        {
            if (!sprite.Visible)
                continue;

            float normX = MuteDialogueStyle.GetSlotNormalizedX(sprite.PositionSlot);

            string spriteLookup = $"sprite.{sprite.CharId}.{sprite.Expression}";
            MuteGpuTexture sprTex = default;
            bool hasTex = project.ResolvedAssetPaths.TryGetValue(spriteLookup, out var sprPath) &&
                          renderer.TryGetOrLoadTexture(sprPath!, out sprTex);

            float sprH = stageH;
            float aspect = (hasTex && sprTex.Height > 0)
                ? ((float)sprTex.Width / sprTex.Height)
                : (300.0f / 480.0f);
            float sprW = sprH * aspect;
            float centerX = stageMin.X + stageW * normX;
            float topY = stageMax.Y - sprH;

            float2 sprMin = new(centerX - sprW * 0.5f, topY);
            float2 sprMax = new(centerX + sprW * 0.5f, stageMax.Y);
            _lastRenderedSpriteBounds[sprite.CharId] = (sprMin, sprMax);

            if (hasTex)
            {
                dl.AddImage(sprTex.TextureRef, sprMin, sprMax, new float2(0, 0), new float2(1, 1), imageTint);
            }
            else
            {
                byte boxAlpha = (byte)Math.Clamp(alphaMultiplier * 220.0f, 0.0f, 220.0f);
                dl.AddRectFilled(sprMin, sprMax, MuteStudioTheme.PackCol(50, 55, 70, boxAlpha));
                dl.AddRect(sprMin, sprMax, MuteStudioTheme.PackCol(180, 185, 200, alphaByte));
                dl.AddText(
                    new float2(sprMin.X + 8.0f, sprMin.Y + 10.0f),
                    MuteStudioTheme.PackCol(255, 255, 255, alphaByte),
                    $"{sprite.CharId}\n[{sprite.Expression}]");
            }
        }
    }

    private static MuteFontFamily ResolveStageFontFamily(IMuteRenderer renderer, ImFontPtr fallbackRegular)
    {
        var fam = renderer.StageDialogueFonts;
        ImFontPtr reg = !fam.Regular.IsNull()
            ? fam.Regular
            : (!fallbackRegular.IsNull() ? fallbackRegular : ImGui.GetFont());
        return new MuteFontFamily(
            Regular: reg,
            Bold: !fam.Bold.IsNull() ? fam.Bold : reg,
            Italic: !fam.Italic.IsNull() ? fam.Italic : reg,
            BoldItalic: !fam.BoldItalic.IsNull() ? fam.BoldItalic : (!fam.Bold.IsNull() ? fam.Bold : reg));
    }

    private void DrawFormalizedDialogueBox(
        ImDrawListPtr dl,
        float2 stageMin,
        float2 stageMax,
        float referenceResolutionHeight,
        MuteFontFamily stageFonts,
        double currentTimeSeconds,
        MuteStageState stageState,
        MuteLivePlayer? livePlayer,
        bool isPlayLive)
    {
        float stageW = MathF.Max(1.0f, stageMax.X - stageMin.X);
        float stageH = MathF.Max(1.0f, stageMax.Y - stageMin.Y);
        float scaleX = stageW / MuteDialogueStyle.VirtualWidth;
        float scaleY = stageH / MuteDialogueStyle.VirtualHeight;

        bool hasSpeaker = !string.IsNullOrEmpty(stageState.ActiveSpeakerDisplayName);
        var layout = MuteDialogueStyle.ComputeResponsiveLayout(
            stageW,
            stageH,
            hasSpeaker,
            referenceResolutionHeight);
        _lastResolvedDialogueLayout = layout;

        float boxLeft = MathF.Round(stageMin.X + layout.BoxHorizontalMargin);
        float boxRight = MathF.Round(stageMax.X - layout.BoxHorizontalMargin);
        if (boxRight - boxLeft < 48.0f)
            boxRight = boxLeft + 48.0f;
        float boxBottom = MathF.Round(stageMax.Y - layout.BoxBottomMargin);
        float boxTop = MathF.Round(boxBottom - layout.BoxHeight);

        float2 boxMin = new(boxLeft, boxTop);
        float2 boxMax = new(boxRight, boxBottom);
        float rounding = layout.BoxCornerRounding;

        // Soft drop shadow + main 3-row dialogue panel (pixel-snapped)
        float shadowOffset = MathF.Max(1.0f, MathF.Round(4.0f * scaleY));
        dl.AddRectFilled(
            new float2(boxMin.X + shadowOffset, boxMin.Y + shadowOffset),
            new float2(boxMax.X + shadowOffset, boxMax.Y + shadowOffset),
            MuteStudioTheme.PackCol(0, 0, 0, 110),
            rounding);

        dl.AddRectFilled(boxMin, boxMax, MuteStudioTheme.StageDialogueBoxBgColor, rounding);
        dl.AddLine(
            new float2(boxMin.X + rounding, boxMin.Y + 1.0f),
            new float2(boxMax.X - rounding, boxMin.Y + 1.0f),
            MuteStudioTheme.StageDialogueBoxTopAccentColor,
            MathF.Max(1.0f, MathF.Round(1.5f * scaleY)));
        dl.AddRect(
            boxMin,
            boxMax,
            MuteStudioTheme.StageDialogueBoxBorderColor,
            rounding,
            ImDrawFlags.None,
            MathF.Max(1.0f, MathF.Round(1.0f * scaleY)));

        ImFontPtr stageFont = !stageFonts.Regular.IsNull()
            ? stageFonts.Regular
            : ImGui.GetFont();

        // Speaker Nameplate (anchored cleanly to top-left rim of dialogue box, pixel-snapped)
        if (hasSpeaker)
        {
            float nameFontSize = layout.NameplateFontSize;
            ImGui.PushFont(stageFont, nameFontSize);

            float2 nameTextSize = ImGui.CalcTextSize(stageState.ActiveSpeakerDisplayName);
            float plateW = MathF.Round(MathF.Max(layout.NameplateMinWidth, nameTextSize.X + layout.NameplatePaddingX * 2.0f));
            float plateH = layout.NameplateHeight;
            float plateRounding = layout.NameplateCornerRounding;

            float plateLeft = MathF.Round(boxMin.X + layout.NameplateOffsetX);
            float plateTop = MathF.Round(boxMin.Y - plateH * 0.68f);
            float2 plateMin = new(plateLeft, plateTop);
            float2 plateMax = new(plateLeft + plateW, plateTop + plateH);

            dl.AddRectFilled(plateMin, plateMax, MuteStudioTheme.StageNameplateBgColor, plateRounding);
            dl.AddRectFilled(
                plateMin,
                new float2(plateMin.X + MathF.Max(2.0f, MathF.Round(3.5f * scaleX)), plateMax.Y),
                MuteStudioTheme.StageNameplateAccentColor,
                plateRounding);
            dl.AddRect(
                plateMin,
                plateMax,
                MuteStudioTheme.StageNameplateBorderColor,
                plateRounding,
                ImDrawFlags.None,
                MathF.Max(1.0f, MathF.Round(1.0f * scaleY)));

            float nameX = MathF.Round(plateMin.X + (plateW - nameTextSize.X) * 0.5f + MathF.Round(1.5f * scaleX));
            float nameY = MathF.Round(plateMin.Y + (plateH - nameTextSize.Y) * 0.5f);
            dl.AddText(new float2(nameX, nameY), MuteStudioTheme.StageNameplateTextColor, stageState.ActiveSpeakerDisplayName);

            ImGui.PopFont();
        }

        // 3-Row Pre-Wrapped Proportional Rich Text Dialogue
        string fullTargetText = isPlayLive && livePlayer is { IsActive: true } && !string.IsNullOrEmpty(livePlayer.FullBoxDialogueText)
            ? livePlayer.FullBoxDialogueText
            : stageState.DialogueText;

        bool hasDialogueToWrap = !string.IsNullOrEmpty(fullTargetText) &&
                                 (!string.IsNullOrEmpty(stageState.DialogueText) || (isPlayLive && livePlayer is { IsTypewriting: true }));

        if (hasDialogueToWrap)
        {
            float dialogueFontSize = layout.DialogueFontSize;
            float rowStep = layout.DialogueLineHeight;
            float padX = layout.BoxPaddingX;
            float topPad = layout.BoxPaddingTop;

            float textStartX = MathF.Round(boxMin.X + padX);
            float textStartY = MathF.Round(boxMin.Y + topPad);
            float maxTextWidth = MathF.Max(32.0f, (boxMax.X - boxMin.X) - padX * 2.0f);

            ImGui.PushFont(stageFont, dialogueFontSize);

            if (!string.Equals(_lastWrappedDialogueText, fullTargetText, StringComparison.Ordinal) ||
                MathF.Abs(_lastWrappedMaxWidth - maxTextWidth) > 0.1f ||
                MathF.Abs(_lastWrappedFontSize - dialogueFontSize) > 0.05f ||
                !_lastWrappedFont.Equals(stageFont))
            {
                _lastDialogueWasTruncated = MuteRichText.WrapStyledDialogueBoxRows(
                    fullTargetText,
                    maxTextWidth,
                    (s, styleFlags) =>
                    {
                        bool isBold = (styleFlags & MuteTextStyleFlags.Bold) != 0;
                        bool isItalic = (styleFlags & MuteTextStyleFlags.Italic) != 0;
                        var f = stageFonts.Resolve(isBold, isItalic);
                        if (!f.IsNull() && !f.Equals(stageFont))
                        {
                            ImGui.PushFont(f, dialogueFontSize);
                            float w = ImGui.CalcTextSize(s).X;
                            ImGui.PopFont();
                            return w;
                        }
                        return ImGui.CalcTextSize(s).X;
                    },
                    _wrappedStyledRowsScratch);

                _lastWrappedDialogueText = fullTargetText;
                _lastWrappedMaxWidth = maxTextWidth;
                _lastWrappedFontSize = dialogueFontSize;
                _lastWrappedFont = stageFont;
            }

            // Compute visible character budget for typewriter reveal on pre-wrapped rows
            bool usePartialBudget = isPlayLive &&
                                    livePlayer is { IsActive: true } &&
                                    !string.Equals(stageState.DialogueText, fullTargetText, StringComparison.Ordinal);
            int visibleBudget = usePartialBudget
                ? livePlayer!.VisibleDialogueCharCount
                : int.MaxValue;

            // Populate _wrappedLinesScratch with the currently revealed plain text per row
            _wrappedLinesScratch.Clear();
            int remainingForScratch = visibleBudget;
            for (int i = 0; i < _wrappedStyledRowsScratch.Count; i++)
            {
                var row = _wrappedStyledRowsScratch[i];
                if (remainingForScratch >= row.VisibleCharCount)
                {
                    _wrappedLinesScratch.Add(row.PlainText);
                    remainingForScratch -= row.VisibleCharCount;
                }
                else if (remainingForScratch > 0)
                {
                    _wrappedLinesScratch.Add(MuteRichText.SlicePlainTextByVisibleScalars(row.PlainText, remainingForScratch, out _));
                    remainingForScratch = 0;
                }
                else if (!usePartialBudget)
                {
                    _wrappedLinesScratch.Add(row.PlainText);
                }
            }

            float clipInsetX = MathF.Max(2.0f, MathF.Round(3.0f * scaleX));
            float clipInsetY = MathF.Max(2.0f, MathF.Round(3.0f * scaleY));
            float2 textClipMin = new(boxMin.X + clipInsetX, boxMin.Y + clipInsetY);
            float2 textClipMax = new(boxMax.X - clipInsetX, boxMax.Y - clipInsetY);
            dl.PushClipRect(textClipMin, textClipMax, true);

            int rowsToRender = Math.Min(_wrappedStyledRowsScratch.Count, MuteDialogueStyle.DefaultMaxDialogueRows);
            int remainingBudget = visibleBudget;
            int glyphSeed = 0;
            for (int i = 0; i < rowsToRender && remainingBudget > 0; i++)
            {
                var styledRow = _wrappedStyledRowsScratch[i];
                float lineY = MathF.Round(textStartY + i * rowStep);
                int consumed = DrawRichTextRowRuns(
                    dl,
                    new float2(textStartX, lineY),
                    dialogueFontSize,
                    stageFonts,
                    styledRow,
                    MuteStudioTheme.StageDialogueTextColor,
                    currentTimeSeconds,
                    remainingBudget,
                    glyphSeed);
                remainingBudget -= consumed;
                glyphSeed += styledRow.VisibleCharCount;
            }

            dl.PopClipRect();
            ImGui.PopFont();
        }
        else
        {
            _wrappedLinesScratch.Clear();
            _wrappedStyledRowsScratch.Clear();
            _lastWrappedDialogueText = string.Empty;
            _lastDialogueWasTruncated = false;
        }

        // Pulsing Click-to-Continue Indicator in Play Live
        if (isPlayLive && livePlayer is { IsWaitingForAnyClick: true })
        {
            float pulse = 0.55f + 0.45f * MathF.Sin((float)(currentTimeSeconds * 6.0));
            byte pulseAlpha = (byte)Math.Clamp(pulse * 255.0f, 90.0f, 255.0f);
            uint indicatorCol = livePlayer.WaitingForInlineStopClick
                ? MuteStudioTheme.PackCol(245, 200, 95, pulseAlpha)
                : MuteStudioTheme.PackCol(110, 200, 255, pulseAlpha);

            float triSize = MathF.Max(3.0f, MathF.Round(6.0f * scaleY));
            float cx = MathF.Round(boxMax.X - MathF.Max(10.0f, 16.0f * scaleX));
            float cy = MathF.Round(boxMax.Y - MathF.Max(8.0f, 12.0f * scaleY) + MathF.Sin((float)(currentTimeSeconds * 6.0)) * (2.0f * scaleY));

            dl.AddTriangleFilled(
                new float2(cx - triSize, cy - triSize * 0.55f),
                new float2(cx + triSize, cy - triSize * 0.55f),
                new float2(cx, cy + triSize * 0.65f),
                indicatorCol);
        }
    }

    internal static int DrawRichTextRowRuns(
        ImDrawListPtr dl,
        float2 lineStartPos,
        float fontSize,
        MuteFontFamily stageFonts,
        MuteRichTextRow row,
        uint defaultTextColor,
        double currentTimeSeconds,
        int maxVisibleChars,
        int globalGlyphIndexSeed)
    {
        if (maxVisibleChars <= 0 || row.Runs.Count == 0)
            return 0;

        float cursorX = lineStartPos.X;
        float lineY = lineStartPos.Y;
        int totalConsumed = 0;
        int glyphIndex = globalGlyphIndexSeed;
        float lineThickness = MathF.Max(1.0f, MathF.Round(fontSize * 0.06f));
        float underlineY = MathF.Round(lineY + fontSize * 0.90f);
        float strikeY = MathF.Round(lineY + fontSize * 0.52f);

        for (int r = 0; r < row.Runs.Count && totalConsumed < maxVisibleChars; r++)
        {
            var run = row.Runs[r];
            if (string.IsNullOrEmpty(run.Text))
                continue;

            int maxScalarsForRun = maxVisibleChars - totalConsumed;
            string visibleSlice = MuteRichText.SlicePlainTextByVisibleScalars(run.Text, maxScalarsForRun, out int consumedScalars);
            totalConsumed += consumedScalars;

            bool isBold = (run.Style & MuteTextStyleFlags.Bold) != 0;
            bool isItalic = (run.Style & MuteTextStyleFlags.Italic) != 0;
            bool isUnderline = (run.Style & MuteTextStyleFlags.Underline) != 0;
            bool isStrike = (run.Style & MuteTextStyleFlags.Strikethrough) != 0;
            bool isShake = (run.Style & MuteTextStyleFlags.Shake) != 0;
            bool isWave = (run.Style & MuteTextStyleFlags.Wave) != 0;

            uint col = run.ColorAbgr ?? defaultTextColor;
            ImFontPtr font = stageFonts.Resolve(isBold, isItalic);
            bool pushedFont = false;
            if (!font.IsNull())
            {
                ImGui.PushFont(font, fontSize);
                pushedFont = true;
            }

            float runStartX = cursorX;

            if (!isShake && !isWave)
            {
                float runW = ImGui.CalcTextSize(visibleSlice).X;
                if (!font.IsNull())
                {
                    dl.AddText(font, fontSize, new float2(cursorX, lineY), col, visibleSlice);
                }
                else
                {
                    dl.AddText(new float2(cursorX, lineY), col, visibleSlice);
                }
                // Synthesize faux bold if Bold font fallback is identical to Regular
                if (isBold && stageFonts.Bold.Equals(stageFonts.Regular))
                {
                    float boldShift = MathF.Max(1.0f, MathF.Round(fontSize * 0.035f));
                    if (!font.IsNull())
                        dl.AddText(font, fontSize, new float2(cursorX + boldShift, lineY), col, visibleSlice);
                    else
                        dl.AddText(new float2(cursorX + boldShift, lineY), col, visibleSlice);
                }
                cursorX += runW;
                glyphIndex += consumedScalars;
            }
            else
            {
                float amp = MathF.Max(1.0f, fontSize * 0.085f);
                float waveAmp = amp * 1.25f * Math.Clamp(run.WaveIntensity, MuteRichText.MinAnimationIntensity, MuteRichText.MaxAnimationIntensity);
                float shakeAmp = amp * Math.Clamp(run.ShakeIntensity, MuteRichText.MinAnimationIntensity, MuteRichText.MaxAnimationIntensity);
                float t = (float)currentTimeSeconds;
                for (int c = 0; c < visibleSlice.Length; c++)
                {
                    string chStr = GetAnimatedGlyphString(visibleSlice, c, out int utf16Len);
                    float chW = ImGui.CalcTextSize(chStr).X;
                    var (dx, dy) = ComputeGlyphAnimationOffset(isWave, waveAmp, isShake, shakeAmp, t, glyphIndex);

                    // Preserve subpixel motion at gentle intensities (e.g., [wave=0.2]) while snapping full-strength motion cleanly
                    float posX = (isShake && run.ShakeIntensity < 1.0f) ? (cursorX + dx) : MathF.Round(cursorX + dx);
                    float posY = ((isWave && run.WaveIntensity < 1.0f) || (isShake && run.ShakeIntensity < 1.0f))
                        ? (lineY + dy)
                        : MathF.Round(lineY + dy);
                    float2 glyphPos = new(posX, posY);
                    if (!font.IsNull())
                        dl.AddText(font, fontSize, glyphPos, col, chStr);
                    else
                        dl.AddText(glyphPos, col, chStr);

                    cursorX += chW;
                    glyphIndex++;
                    c += utf16Len - 1;
                }
            }

            if (isUnderline && cursorX > runStartX)
            {
                dl.AddLine(new float2(runStartX, underlineY), new float2(cursorX, underlineY), col, lineThickness);
            }
            if (isStrike && cursorX > runStartX)
            {
                dl.AddLine(new float2(runStartX, strikeY), new float2(cursorX, strikeY), col, lineThickness);
            }

            if (pushedFont)
            {
                ImGui.PopFont();
            }
        }

        return totalConsumed;
    }

    private static readonly string[] AsciiCharStrings = CreateAsciiCharStrings();

    private static string[] CreateAsciiCharStrings()
    {
        var table = new string[128];
        for (int i = 0; i < table.Length; i++)
        {
            table[i] = ((char)i).ToString();
        }
        return table;
    }

    public static string GetAnimatedGlyphString(string text, int index, out int utf16Length)
    {
        if (char.IsSurrogatePair(text, index))
        {
            utf16Length = 2;
            return text.Substring(index, 2);
        }

        utf16Length = 1;
        char ch = text[index];
        return ch < 128 ? AsciiCharStrings[ch] : text.Substring(index, 1);
    }

    public static (float Dx, float Dy) ComputeGlyphAnimationOffset(
        bool isWave,
        float waveAmp,
        bool isShake,
        float shakeAmp,
        float timeSeconds,
        int glyphIndex)
    {
        float dx = 0.0f;
        float dy = 0.0f;

        if (isWave)
        {
            dy += MathF.Sin(timeSeconds * 7.5f + glyphIndex * 0.65f) * waveAmp;
        }

        if (isShake)
        {
            float phase = timeSeconds * 28.0f + glyphIndex * 13.37f;
            dx += MathF.Sin(phase) * shakeAmp;
            dy += MathF.Cos(phase * 1.31f) * shakeAmp;
        }

        return (dx, dy);
    }

    private static void DrawPlayLiveStageBadges(
        ImDrawListPtr dl,
        float2 stageMin,
        float2 stageMax,
        float scaleY,
        MuteLivePlayer? livePlayer,
        bool isPlayLive,
        bool isSkipping,
        bool isFullscreen,
        double fullscreenElapsedSeconds,
        MutePreviewResolution previewResolution,
        int renderW,
        int renderH)
    {
        if (!isPlayLive)
            return;

        if (livePlayer is { HaltedByLoopLimit: true })
        {
            const string loopMsg = "LOOP LIMIT REACHED (8,192 steps)  —  Check while condition  |  Esc to Inspect";
            float2 sz = ImGui.CalcTextSize(loopMsg);
            float cx = (stageMin.X + stageMax.X) * 0.5f;
            float topY = stageMin.Y + MathF.Max(10.0f, 18.0f * scaleY);
            float2 bMin = new(cx - sz.X * 0.5f - 12.0f, topY);
            float2 bMax = new(cx + sz.X * 0.5f + 12.0f, topY + sz.Y + 10.0f);
            dl.AddRectFilled(bMin, bMax, MuteStudioTheme.PackCol(48, 18, 18, 238), 4.0f);
            dl.AddRect(bMin, bMax, MuteStudioTheme.PackCol(245, 92, 92, 255), 4.0f);
            dl.AddText(new float2(cx - sz.X * 0.5f, topY + 5.0f), MuteStudioTheme.PackCol(255, 210, 210, 255), loopMsg);
            return;
        }

        if (livePlayer != null && !string.IsNullOrEmpty(livePlayer.UnresolvedJumpStoryline))
        {
            string jumpMsg = $"MISSING STORYLINE \"{livePlayer.UnresolvedJumpStoryline}\"  —  Check jump target  |  Esc to Inspect";
            float2 sz = ImGui.CalcTextSize(jumpMsg);
            float cx = (stageMin.X + stageMax.X) * 0.5f;
            float topY = stageMin.Y + MathF.Max(10.0f, 18.0f * scaleY);
            float2 bMin = new(cx - sz.X * 0.5f - 12.0f, topY);
            float2 bMax = new(cx + sz.X * 0.5f + 12.0f, topY + sz.Y + 10.0f);
            dl.AddRectFilled(bMin, bMax, MuteStudioTheme.PackCol(48, 18, 18, 238), 4.0f);
            dl.AddRect(bMin, bMax, MuteStudioTheme.PackCol(245, 92, 92, 255), 4.0f);
            dl.AddText(new float2(cx - sz.X * 0.5f, topY + 5.0f), MuteStudioTheme.PackCol(255, 210, 210, 255), jumpMsg);
            return;
        }

        if (livePlayer is { IsFinished: true })
        {
            const string eofMsg = "END OF SCRIPT  —  Click Stage to Replay  |  Esc to Inspect";
            float2 sz = ImGui.CalcTextSize(eofMsg);
            float cx = (stageMin.X + stageMax.X) * 0.5f;
            float topY = stageMin.Y + MathF.Max(10.0f, 18.0f * scaleY);
            float2 bMin = new(cx - sz.X * 0.5f - 12.0f, topY);
            float2 bMax = new(cx + sz.X * 0.5f + 12.0f, topY + sz.Y + 10.0f);
            dl.AddRectFilled(bMin, bMax, MuteStudioTheme.PackCol(18, 22, 30, 230), 4.0f);
            dl.AddRect(bMin, bMax, MuteStudioTheme.StageNameplateAccentColor, 4.0f);
            dl.AddText(new float2(cx - sz.X * 0.5f, topY + 5.0f), MuteStudioTheme.StageNameplateTextColor, eofMsg);
            return;
        }

        if (isSkipping)
        {
            const string skipMsg = "FAST-FORWARD SKIP >>";
            float2 sz = ImGui.CalcTextSize(skipMsg);
            float2 bMin = new(stageMax.X - sz.X - 28.0f, stageMin.Y + 12.0f);
            float2 bMax = new(stageMax.X - 8.0f, stageMin.Y + sz.Y + 20.0f);
            dl.AddRectFilled(bMin, bMax, MuteStudioTheme.PackCol(35, 30, 16, 220), 4.0f);
            dl.AddRect(bMin, bMax, MuteStudioTheme.StageNameplateAccentColor, 4.0f);
            dl.AddText(new float2(bMin.X + 10.0f, bMin.Y + 4.0f), MuteStudioTheme.StageNameplateTextColor, skipMsg);
        }

        if (isFullscreen && fullscreenElapsedSeconds < 2.8)
        {
            float fade = fullscreenElapsedSeconds < 2.0
                ? 1.0f
                : (float)Math.Clamp((2.8 - fullscreenElapsedSeconds) / 0.8, 0.0, 1.0);
            byte alpha = (byte)Math.Clamp(fade * 210.0f, 0.0f, 210.0f);
            if (alpha > 8)
            {
                string hint = $"Fullscreen Play Live ({previewResolution.ToShortLabel()} — {renderW}x{renderH})  |  Click / Space: Advance  |  Hold Ctrl: Skip  |  Esc: Exit";
                float2 sz = ImGui.CalcTextSize(hint);
                float2 hMin = new(stageMin.X + 14.0f, stageMin.Y + 14.0f);
                float2 hMax = new(hMin.X + sz.X + 18.0f, hMin.Y + sz.Y + 10.0f);
                dl.AddRectFilled(hMin, hMax, MuteStudioTheme.PackCol(14, 16, 22, alpha), 4.0f);
                dl.AddText(new float2(hMin.X + 9.0f, hMin.Y + 5.0f), MuteStudioTheme.PackCol(230, 235, 245, alpha), hint);
            }
        }
    }

    public static (int Width, int Height) ComputePresetPixelSize(MutePreviewResolution preset, int baseWidth, int baseHeight)
    {
        int safeBaseW = Math.Max(1, baseWidth);
        int safeBaseH = Math.Max(1, baseHeight);
        if (preset == MutePreviewResolution.ProjectBase)
        {
            return (safeBaseW, safeBaseH);
        }

        float targetAspect = (float)safeBaseW / safeBaseH;
        return ComputePresetPixelSize(preset, targetAspect, safeBaseH);
    }

    public static (int Width, int Height) ComputePresetPixelSize(MutePreviewResolution preset, float targetAspect, int baseHeight = 720)
    {
        int h = preset.GetTargetHeight(baseHeight);
        if (preset == MutePreviewResolution.P480 && MathF.Abs(targetAspect - (16.0f / 9.0f)) < 0.01f)
        {
            return (854, 480);
        }
        int w = Math.Max(1, (int)MathF.Round(h * targetAspect));
        return (w, h);
    }
}
