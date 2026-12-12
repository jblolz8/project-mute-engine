using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Runtime.Audio;
using MuteEngine.Runtime.Rendering;
using MuteEngine.Runtime.Stage;
using MuteEngine.Studio.Settings;

namespace MuteEngine.Studio.Editor.Panels;

public sealed class StagePreviewPanel
{
    private const double AudioHoverGraceSeconds = 0.22;

    private readonly MuteStageRenderer _stageRenderer = new();
    private readonly MuteStagePromptRenderer _promptRenderer = new();
    private readonly StageBacklogOverlay _backlogOverlay = new();
    private MuteProject? _cachedSkinProject;
    private int _cachedSkinRegistryVersion = -1;
    private MutePlayerThemeSettings? _cachedSkinThemeSettings;
    private MuteStageVisualStyle _cachedStageStyle = MuteStageVisualStyle.Default;
    private bool _audioSliderOpen;
    private double _audioHoverGraceDeadline;
    private float2 _lastAudioOverlayMin;
    private float2 _lastAudioOverlayMax;
    private float2 _lastStageMin;
    private float2 _lastStageMax;
    private int2 _lastStageRenderSize;
    private bool _lastDialogueRenderedAsOverlay;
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
    private bool _suppressStageClickUntilMouseUp;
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
    public MuteResolvedDialogueLayout LastResolvedDialogueLayout => _stageRenderer.LastResolvedDialogueLayout;
    public bool LastDialogueRenderedAsOverlay => _lastDialogueRenderedAsOverlay;
    public bool LastDialogueUiVisible { get; private set; }
    public bool LastDialogueWasTruncated => _stageRenderer.LastDialogueWasTruncated;
    public IReadOnlyList<string> LastRenderedDialogueRows => _stageRenderer.LastRenderedDialogueRows;
    public IReadOnlyList<MuteRichTextRow> LastRenderedStyledDialogueRows => _stageRenderer.LastRenderedStyledDialogueRows;
    public IReadOnlyDictionary<string, (float2 Min, float2 Max)> LastRenderedSpriteBounds => _stageRenderer.LastRenderedSpriteBounds;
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
    public bool IsInputPromptVisible => _promptRenderer.IsInputPromptVisible;
    public bool IsInputPreviewVisible => _promptRenderer.IsInputPreviewVisible;
    public bool IsLiveInputWidgetActive => _promptRenderer.IsLiveInputWidgetActive;
    public bool AutoFocusLiveInputWidget
    {
        get => _promptRenderer.AutoFocusLiveInputWidget;
        set => _promptRenderer.AutoFocusLiveInputWidget = value;
    }
    public float2 LastInputPromptMin => _promptRenderer.LastInputPromptMin;
    public float2 LastInputPromptMax => _promptRenderer.LastInputPromptMax;
    public float2 LastInputConfirmButtonCenter => _promptRenderer.LastInputConfirmButtonCenter;
    public float LastOverlayDialogueTopEdgeY => _promptRenderer.LastOverlayDialogueTopEdgeY;
    public float LastChoiceFontSize => _promptRenderer.LastChoiceFontSize;
    public float LastInputFontSize => _promptRenderer.LastInputFontSize;
    public bool IsChoicePromptVisible => _promptRenderer.IsChoicePromptVisible;
    public bool IsChoicePreviewVisible => _promptRenderer.IsChoicePreviewVisible;
    public IReadOnlyList<(float2 Min, float2 Max)> LastChoiceButtonRects => _promptRenderer.LastChoiceButtonRects;
    public int SelectedChoiceIndex
    {
        get => _promptRenderer.SelectedChoiceIndex;
        set => _promptRenderer.SelectedChoiceIndex = value;
    }

    public float2 GetChoiceButtonCenter(int index) => _promptRenderer.GetChoiceButtonCenter(index);

    public string LiveInputText
    {
        get => _promptRenderer.LiveInputText;
        set => _promptRenderer.LiveInputText = value;
    }

    public MuteStageVisualStyle ResolveVisualStyleForProject(MuteProject project)
    {
        if (!ReferenceEquals(_cachedSkinProject, project) ||
            _cachedSkinRegistryVersion != project.AssetRegistryVersion ||
            !ReferenceEquals(_cachedSkinThemeSettings, project.Settings.Player))
        {
            _cachedSkinProject = project;
            _cachedSkinRegistryVersion = project.AssetRegistryVersion;
            _cachedSkinThemeSettings = project.Settings.Player;
            _cachedStageStyle = MuteStageSkin.Resolve(project).StageStyle;
        }
        return _cachedStageStyle;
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
        Action<int>? onSubmitLiveChoice = null,
        Action? onPlayLiveRollback = null,
        Action? onPlayLiveRollForward = null,
        MuteCreditsOverlay? creditsOverlay = null)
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

        _promptRenderer.ClearVisibleFlagsIfNotLive(isPlayLive, livePlayer);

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
            // Skip offscreen GPU render when scrolling credits opaquely cover the entire stage.
            bool creditsActive = isPlayLive && creditsOverlay is { IsActive: true };
            bool renderDialogueInOffscreenTarget = !previewCrispUi;
            MuteStageRenderTarget stageTarget = creditsActive
                ? default
                : renderer.AcquireStageRenderTarget(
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
                    onSubmitLiveChoice,
                    onPlayLiveRollback,
                    onPlayLiveRollForward,
                    creditsOverlay);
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
                    onSubmitLiveChoice,
                    onPlayLiveRollback,
                    onPlayLiveRollForward,
                    creditsOverlay);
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
        Action<int>? onSubmitLiveChoice,
        Action? onPlayLiveRollback,
        Action? onPlayLiveRollForward,
        MuteCreditsOverlay? creditsOverlay)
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
                onSubmitLiveChoice,
                onPlayLiveRollback,
                onPlayLiveRollForward,
                creditsOverlay);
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
                onSubmitLiveChoice,
                onPlayLiveRollback,
                onPlayLiveRollForward,
                creditsOverlay);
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
        Action<int>? onSubmitLiveChoice = null,
        Action? onPlayLiveRollback = null,
        Action? onPlayLiveRollForward = null,
        MuteCreditsOverlay? creditsOverlay = null)
    {
        _audioSliderOpen = false;
        IsResolutionPopupOpen = false;
        _lastAudioOverlayMin = default;
        _lastAudioOverlayMax = default;
        _lastOneToOneHasScrollbars = false;
        _promptRenderer.ClearVisibleFlagsIfNotLive(isPlayLive: true, livePlayer);

        int baseW = Math.Max(1, project.Settings.BaseWidth);
        int baseH = Math.Max(1, project.Settings.BaseHeight);
        float targetAspect = (float)baseW / baseH;
        var (renderW, renderH) = ComputePresetPixelSize(previewResolution, baseW, baseH);
        _lastStageRenderSize = new int2(renderW, renderH);

        // Render the game stage at the active debug resolution even in Fullscreen so 360p/480p/720p/1080p can be compared fullscreen
        // Skip offscreen GPU render when scrolling credits opaquely cover the entire stage.
        bool creditsActive = creditsOverlay is { IsActive: true };
        bool renderDialogueInOffscreenTarget = !previewCrispUi;
        MuteStageRenderTarget stageTarget = creditsActive
            ? default
            : renderer.AcquireStageRenderTarget(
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
                onSubmitLiveChoice,
                onPlayLiveRollback,
                onPlayLiveRollForward,
                creditsOverlay);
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
        Action<int>? onSubmitLiveChoice,
        Action? onPlayLiveRollback,
        Action? onPlayLiveRollForward,
        MuteCreditsOverlay? creditsOverlay)
    {
        float stageW = MathF.Max(1.0f, stageMax.X - stageMin.X);
        float stageH = MathF.Max(1.0f, stageMax.Y - stageMin.Y);
        UpdateStageClickSuppressionGuard();
        bool creditsActive = isPlayLive && creditsOverlay is { IsActive: true };
        bool waitingForInput = isPlayLive &&
                               !creditsActive &&
                               (livePlayer is { WaitingForTextInput: true } or { WaitingForChoiceInput: true } || _isBacklogOpen);

        var mp = ImGui.GetIO().MousePos;
        bool insideAudioOverlay = _audioSliderOpen &&
                                  mp.X >= _lastAudioOverlayMin.X && mp.X <= _lastAudioOverlayMax.X &&
                                  mp.Y >= _lastAudioOverlayMin.Y && mp.Y <= _lastAudioOverlayMax.Y;
        bool anyPopupOpen = ImGui.IsPopupOpen(""u8, ImGuiPopupFlags.AnyPopupId);
        bool pointerInsideStage = mp.X >= stageMin.X && mp.X <= stageMax.X &&
                                  mp.Y >= stageMin.Y && mp.Y <= stageMax.Y;

        if (!waitingForInput)
        {
            ImGui.SetCursorScreenPos(stageMin);
            ImGui.InvisibleButton("##PreviewStageCanvasBtn"u8, new float2(stageW, stageH));
            bool stageHovered = ImGui.IsItemHovered();
            bool stageClicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);

            if (stageHovered && !insideAudioOverlay && !anyPopupOpen)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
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

        // Ren'Py-style Play Live Rollback / Roll-Forward on Scroll Up / Scroll Down when Backlog is closed
        if (isPlayLive && !creditsActive && livePlayer is { IsActive: true } && !_isBacklogOpen &&
            pointerInsideStage && !insideAudioOverlay && !anyPopupOpen)
        {
            float wheel = ImGui.GetIO().MouseWheel;
            if (wheel > 0.1f)
            {
                if (onPlayLiveRollback != null)
                    onPlayLiveRollback();
                else
                    livePlayer.TryRollback();
            }
            else if (wheel < -0.1f)
            {
                if (onPlayLiveRollForward != null)
                    onPlayLiveRollForward();
                else
                    livePlayer.TryRollForward();
            }
        }

        var stageStyle = ResolveVisualStyleForProject(project);
        if (creditsActive && creditsOverlay != null)
        {
            MuteFontFamily stageFonts = ResolveStageFontFamily(renderer, renderer.StageDialogueFont);
            creditsOverlay.Draw(
                dl,
                stageMin,
                stageMax,
                currentTimeSeconds,
                project,
                renderer,
                stageFonts,
                stageStyle,
                allowClickSkip: false);
        }
        else
        {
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
                renderer,
                stageStyle);

            if (!_isBacklogOpen)
            {
                dl.PushClipRect(badgeBoundsMin, badgeBoundsMax, true);
                if (_promptRenderer.UpdateAndDrawLiveTextInputOverlay(
                        dl,
                        stageMin,
                        stageMax,
                        badgeBoundsMin,
                        badgeBoundsMax,
                        renderH,
                        stageState,
                        livePlayer,
                        isPlayLive,
                        LastDialogueUiVisible,
                        renderer,
                        stageStyle,
                        onSubmitLiveInput,
                        widgetIdPrefix: "##LiveStage"))
                {
                    _suppressStageClickUntilMouseUp = true;
                }

                if (_promptRenderer.UpdateAndDrawChoiceOverlay(
                        dl,
                        _stageRenderer,
                        stageMin,
                        stageMax,
                        badgeBoundsMin,
                        badgeBoundsMax,
                        renderH,
                        currentTimeSeconds,
                        stageState,
                        livePlayer,
                        isPlayLive,
                        LastDialogueUiVisible,
                        renderer,
                        stageStyle,
                        onSubmitLiveChoice,
                        blockClickOnOpenFrame: true,
                        widgetIdPrefix: "##LiveChoiceCard_"))
                {
                    _suppressStageClickUntilMouseUp = true;
                }
                dl.PopClipRect();
            }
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

    private void DrawBacklogButtonAndOverlayIfActive(
        ImDrawListPtr dl,
        float2 boundsMin,
        float2 boundsMax,
        double currentTimeSeconds,
        MuteLivePlayer? livePlayer,
        bool isPlayLive,
        IMuteRenderer renderer,
        MuteStageVisualStyle stageStyle)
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
                stageFonts,
                stageStyle);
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

    private static string TruncateTextWithEllipsis(string text, float maxWidth, out bool wasTruncated) =>
        MuteStageRenderer.TruncateTextWithEllipsis(text, maxWidth, out wasTruncated);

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
                        project,
                        stageState,
                        livePlayer,
                        isPlayLive,
                        renderer);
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
        bool isPlayLive) =>
        MuteStageRenderer.ShouldShowDialogueUi(stageState, livePlayer, isPlayLive);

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
        IMuteRenderer renderer) =>
        _stageRenderer.DrawStageContent(
            dl,
            stageMin,
            stageMax,
            stageDialogueFont,
            currentTimeSeconds,
            project,
            stageState,
            livePlayer,
            isPlayLive,
            renderDialogueInTarget,
            renderer,
            ResolveVisualStyleForProject(project));

    private static MuteFontFamily ResolveStageFontFamily(IMuteRenderer renderer, ImFontPtr fallbackRegular) =>
        MuteStageRenderer.ResolveStageFontFamily(renderer, fallbackRegular);

    private void DrawFormalizedDialogueBox(
        ImDrawListPtr dl,
        float2 stageMin,
        float2 stageMax,
        float referenceResolutionHeight,
        MuteFontFamily stageFonts,
        double currentTimeSeconds,
        MuteProject project,
        MuteStageState stageState,
        MuteLivePlayer? livePlayer,
        bool isPlayLive,
        IMuteRenderer renderer) =>
        _stageRenderer.DrawFormalizedDialogueBox(
            dl,
            stageMin,
            stageMax,
            referenceResolutionHeight,
            stageFonts,
            currentTimeSeconds,
            stageState,
            livePlayer,
            isPlayLive,
            renderer,
            ResolveVisualStyleForProject(project));

    internal static int DrawRichTextRowRuns(
        ImDrawListPtr dl,
        float2 lineStartPos,
        float fontSize,
        MuteFontFamily stageFonts,
        MuteRichTextRow row,
        uint defaultTextColor,
        double currentTimeSeconds,
        int maxVisibleChars,
        int globalGlyphIndexSeed) =>
        MuteStageRenderer.DrawRichTextRowRuns(
            dl,
            lineStartPos,
            fontSize,
            stageFonts,
            row,
            defaultTextColor,
            currentTimeSeconds,
            maxVisibleChars,
            globalGlyphIndexSeed);

    public static string GetAnimatedGlyphString(string text, int index, out int utf16Length) =>
        MuteStageRenderer.GetAnimatedGlyphString(text, index, out utf16Length);

    public static (float Dx, float Dy) ComputeGlyphAnimationOffset(
        bool isWave,
        float waveAmp,
        bool isShake,
        float shakeAmp,
        float timeSeconds,
        int glyphIndex) =>
        MuteStageRenderer.ComputeGlyphAnimationOffset(isWave, waveAmp, isShake, shakeAmp, timeSeconds, glyphIndex);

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
