using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Scripting;
using MuteEngine.Runtime.Rendering;

namespace MuteEngine.Runtime.Stage;

/// <summary>
/// Shared visual-novel interactive prompt renderer (<c>input_text</c> and <c>input_choice</c> cards,
/// plus Code Inspect previews) consumed by both Mute Studio (<c>StagePreviewPanel</c>) and Standalone
/// Player (<c>MutePlayerApp</c>) so prompt visuals, drop-in choice textures, narrow-viewport clamping,
/// and ImGui focus/release handling stay 100% unified with zero drift.
/// </summary>
public sealed class MuteStagePromptRenderer
{
    public readonly record struct StageOverlayEnvelope(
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

    private readonly ImInputString _liveInputImBuffer = new(64, ""u8);
    private string _liveInputValue = string.Empty;
    private bool _wasWaitingForInputLastFrame;
    private string? _lastPendingInputVar;
    private bool _focusLiveInputNextFrame;
    private bool _liveInputWasActiveLastFrame;
    private bool _confirmPressedManual;
    private float2 _lastInputPromptMin;
    private float2 _lastInputPromptMax;
    private float2 _lastInputConfirmBtnMin;
    private float2 _lastInputConfirmBtnMax;

    private readonly List<(float2 Min, float2 Max)> _lastChoiceBtnRects = new();
    private bool _wasWaitingForChoiceLastFrame;
    private string? _lastPendingChoiceVar;
    private int _selectedChoiceIndex;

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

    public string LiveInputText
    {
        get => _liveInputValue;
        set
        {
            _liveInputValue = TruncateLiveInput(value);
            _liveInputImBuffer.Value16 = _liveInputValue;
        }
    }

    public float2 GetChoiceButtonCenter(int index)
    {
        if (index < 0 || index >= _lastChoiceBtnRects.Count)
            return default;
        var (min, max) = _lastChoiceBtnRects[index];
        return (min + max) * 0.5f;
    }

    public void ResetLiveTextInputDraft()
    {
        _liveInputValue = string.Empty;
        _liveInputImBuffer.Value16 = string.Empty;
        _wasWaitingForInputLastFrame = false;
        _lastPendingInputVar = null;
        _focusLiveInputNextFrame = false;
        _liveInputWasActiveLastFrame = false;
        _confirmPressedManual = false;
    }

    public void ResetChoiceSelection()
    {
        _wasWaitingForChoiceLastFrame = false;
        _lastPendingChoiceVar = null;
        _selectedChoiceIndex = 0;
        _lastChoiceBtnRects.Clear();
    }

    public void ClearVisibleFlagsIfNotLive(bool isPlayLive, MuteLivePlayer? livePlayer)
    {
        if (!isPlayLive || livePlayer is not { WaitingForTextInput: true })
            IsInputPromptVisible = false;
        if (!isPlayLive || livePlayer is not { WaitingForChoiceInput: true })
            IsChoicePromptVisible = false;
        IsChoicePreviewVisible = false;
    }

    public StageOverlayEnvelope ComputeStageOverlayEnvelope(
        float2 stageMin,
        float2 stageMax,
        float2 boundsMin,
        float2 boundsMax,
        float referenceResolutionHeight,
        MuteStageState stageState,
        bool dialogueUiVisible)
    {
        float stageW = MathF.Max(64.0f, stageMax.X - stageMin.X);
        float stageH = MathF.Max(36.0f, stageMax.Y - stageMin.Y);
        float stageScaleY = stageH / MuteDialogueStyle.VirtualHeight;

        bool hasSpeaker = !string.IsNullOrEmpty(stageState.ActiveSpeakerDisplayName);
        var uiLayout = MuteDialogueStyle.ComputeResponsiveLayout(
            stageW,
            stageH,
            hasSpeaker,
            referenceResolutionHeight);

        float marginX = MathF.Max(6.0f, MathF.Round(10.0f * stageScaleY));
        float marginY = MathF.Max(6.0f, MathF.Round(10.0f * stageScaleY));
        float gapAboveDialogue = MathF.Max(6.0f, MathF.Round(12.0f * stageScaleY));

        float boundsLeft = boundsMin.X + marginX;
        float boundsRight = MathF.Max(boundsLeft + 48.0f, boundsMax.X - marginX);
        float boundsWidth = boundsRight - boundsLeft;

        float topSafeY = boundsMin.Y + marginY;
        float dialogueTopEdgeY = stageMax.Y;
        float bottomSafeY;

        if (dialogueUiVisible)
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
            DialogueVisible: dialogueUiVisible);
    }

    public bool UpdateAndDrawLiveTextInputOverlay(
        ImDrawListPtr dl,
        float2 stageMin,
        float2 stageMax,
        float2 boundsMin,
        float2 boundsMax,
        float referenceResolutionHeight,
        MuteStageState stageState,
        MuteLivePlayer? livePlayer,
        bool isPlayLive,
        bool dialogueUiVisible,
        IMuteRenderer renderer,
        MuteStageVisualStyle? style,
        Action<string>? onSubmitLiveInput,
        string widgetIdPrefix = "##LiveStage")
    {
        var effectiveStyle = style ?? MuteStageVisualStyle.Default;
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
                return false;
            }
        }
        else
        {
            IsInputPreviewVisible = false;
        }

        MuteFontFamily stageFonts = MuteStageRenderer.ResolveStageFontFamily(renderer, renderer.StageDialogueFont);
        ImFontPtr stageFont = !stageFonts.Regular.IsNull() ? stageFonts.Regular : ImGui.GetFont();
        var env = ComputeStageOverlayEnvelope(stageMin, stageMax, boundsMin, boundsMax, referenceResolutionHeight, stageState, dialogueUiVisible);
        var uiLayout = env.UiLayout;

        float widthScale = LerpOverlay(0.76f, 0.92f, uiLayout.CompactFactor);
        float targetCardW = MathF.Round(uiLayout.BoxWidth * widthScale);
        float maxCardW = MathF.Max(40.0f, env.BoundsWidth);
        float minCardW = MathF.Min(140.0f, maxCardW);
        float cardW = Math.Clamp(targetCardW, minCardW, maxCardW);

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
                MuteStageTheme.PackCol(0, 0, 0, 110),
                rounding);
            dl.AddRectFilled(cardMin, cardMax, MuteStageTheme.PackCol(18, 22, 32, 225), rounding);
            dl.AddLine(
                new float2(cardMin.X + rounding, cardMin.Y + 1.0f),
                new float2(cardMax.X - rounding, cardMin.Y + 1.0f),
                effectiveStyle.AccentColor,
                accentThick);
            dl.AddRect(cardMin, cardMax, effectiveStyle.DialogueBoxBorderColor, rounding, ImDrawFlags.None, borderThick);

            string previewHeader = !string.IsNullOrEmpty(stageState.PreviewInputPlaceholder)
                ? $"INPUT PREVIEW: {stageState.PreviewInputVariable} (Default: {stageState.PreviewInputPlaceholder})"
                : $"INPUT PREVIEW: {stageState.PreviewInputVariable}";

            ImGui.PushFont(stageFont, headerFontSize);
            string shownHeader = MuteStageRenderer.TruncateTextWithEllipsis(previewHeader, MathF.Max(24.0f, cardW - padX * 2.0f), out _);
            dl.AddText(
                stageFont,
                headerFontSize,
                new float2(cardMin.X + padX, cardMin.Y + padY),
                MuteStageTheme.PackCol(185, 200, 225, 225),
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
            dl.AddRectFilled(fieldMin, fieldMax, MuteStageTheme.PackCol(10, 12, 18, 235), fieldRounding);
            dl.AddRect(fieldMin, fieldMax, effectiveStyle.DialogueBoxBorderColor, fieldRounding, ImDrawFlags.None, MathF.Max(1.0f, borderThick * 0.85f));

            string placeholderSample = !string.IsNullOrEmpty(stageState.PreviewInputPlaceholder)
                ? stageState.PreviewInputPlaceholder
                : "Type text...";
            string shownSample = MuteStageRenderer.TruncateTextWithEllipsis(placeholderSample, MathF.Max(16.0f, inputWPrev - framePadX * 2.0f), out _);
            dl.AddText(
                stageFont,
                inputFontSize,
                new float2(fieldMin.X + framePadX, MathF.Round(rowTopY + (inputRowH - inputFontSize) * 0.5f)),
                MuteStageTheme.PackCol(150, 160, 180, 195),
                shownSample);

            float2 btnMin = new(fieldMax.X + spacingPrev, rowTopY);
            float2 btnMax = new(btnMin.X + confirmBtnWPrev, rowTopY + inputRowH);
            dl.AddRectFilled(btnMin, btnMax, MuteStageTheme.PackCol(34, 48, 72, 220), fieldRounding);
            dl.AddRect(btnMin, btnMax, effectiveStyle.NameplateBorderColor, fieldRounding, ImDrawFlags.None, MathF.Max(1.0f, borderThick * 0.85f));
            dl.AddText(
                stageFont,
                inputFontSize,
                new float2(MathF.Round(btnMin.X + (confirmBtnWPrev - confirmTextW) * 0.5f), MathF.Round(rowTopY + (inputRowH - inputFontSize) * 0.5f)),
                effectiveStyle.NameplateTextColor,
                "Confirm");
            ImGui.PopFont();
            return false;
        }

        if (livePlayer == null)
            return false;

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
            MuteStageTheme.PackCol(0, 0, 0, 125),
            rounding);
        dl.AddRectFilled(cardMin, cardMax, effectiveStyle.DialogueBoxBgColor, rounding);
        dl.AddLine(
            new float2(cardMin.X + rounding, cardMin.Y + 1.0f),
            new float2(cardMax.X - rounding, cardMin.Y + 1.0f),
            effectiveStyle.AccentColor,
            accentThick);
        dl.AddRect(cardMin, cardMax, effectiveStyle.DialogueBoxBorderColor, rounding, ImDrawFlags.None, borderThick);

        string headerText = !string.IsNullOrEmpty(livePlayer.PendingInputPlaceholder)
            ? $"Enter input (Default: {livePlayer.PendingInputPlaceholder})"
            : "Enter input:";

        ImGui.PushFont(stageFont, headerFontSize);
        string clampedHeader = MuteStageRenderer.TruncateTextWithEllipsis(headerText, MathF.Max(24.0f, cardW - padX * 2.0f), out _);
        dl.AddText(
            stageFont,
            headerFontSize,
            new float2(cardMin.X + padX, cardMin.Y + padY),
            effectiveStyle.NameplateTextColor,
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
        bool textEdited = ImGui.InputText($"{widgetIdPrefix}TextInput", _liveInputImBuffer);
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
        bool confirmClicked = ImGui.Button($"Confirm{widgetIdPrefix}ConfirmBtn", new float2(confirmBtnW, inputRowH));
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
            ResetLiveTextInputDraft();
            onSubmitLiveInput(submitted);
            return confirmClicked;
        }

        return false;
    }

    public bool UpdateAndDrawChoiceOverlay(
        ImDrawListPtr dl,
        MuteStageRenderer stageRenderer,
        float2 stageMin,
        float2 stageMax,
        float2 boundsMin,
        float2 boundsMax,
        float referenceResolutionHeight,
        double currentTimeSeconds,
        MuteStageState stageState,
        MuteLivePlayer? livePlayer,
        bool isPlayLive,
        bool dialogueUiVisible,
        IMuteRenderer renderer,
        MuteStageVisualStyle? style,
        Action<int>? onSubmitLiveChoice,
        bool blockClickOnOpenFrame = true,
        string widgetIdPrefix = "##LiveChoiceCard_")
    {
        var effectiveStyle = style ?? MuteStageVisualStyle.Default;
        _lastChoiceBtnRects.Clear();
        MuteFontFamily stageFonts = MuteStageRenderer.ResolveStageFontFamily(renderer, renderer.StageDialogueFont);
        ImFontPtr stageFont = !stageFonts.Regular.IsNull() ? stageFonts.Regular : ImGui.GetFont();

        var env = ComputeStageOverlayEnvelope(stageMin, stageMax, boundsMin, boundsMax, referenceResolutionHeight, stageState, dialogueUiVisible);
        var uiLayout = env.UiLayout;

        float widthScale = LerpOverlay(0.84f, 0.95f, uiLayout.CompactFactor);
        float targetCardW = MathF.Round(uiLayout.BoxWidth * widthScale);
        float maxCardW = MathF.Max(48.0f, env.BoundsWidth);
        float minCardW = MathF.Min(150.0f, maxCardW);
        float cardW = Math.Clamp(targetCardW, minCardW, maxCardW);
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

            MuteGpuTexture idleTex = default;
            bool hasIdleTex = !string.IsNullOrEmpty(effectiveStyle.ChoiceIdleTexturePath) &&
                              renderer.TryGetOrLoadTexture(effectiveStyle.ChoiceIdleTexturePath, out idleTex);
            MuteGpuTexture hoverTex = default;
            bool hasHoverTex = !string.IsNullOrEmpty(effectiveStyle.ChoiceHoverTexturePath) &&
                               renderer.TryGetOrLoadTexture(effectiveStyle.ChoiceHoverTexturePath, out hoverTex);

            var io = ImGui.GetIO();
            bool mouseMoved = MathF.Abs(io.MouseDelta.X) > 0.01f || MathF.Abs(io.MouseDelta.Y) > 0.01f;

            for (int i = 0; i < count; i++)
            {
                var option = livePlayer.ActiveChoices[i];
                float rowY = MathF.Round(startY + i * (rowH + gap));
                float2 rowMin = new(cardX, rowY);
                float2 rowMax = new(cardX + cardW, rowY + rowH);

                ImGui.SetCursorScreenPos(rowMin);
                bool clicked = ImGui.InvisibleButton($"{widgetIdPrefix}{i}", new float2(cardW, rowH));
                _lastChoiceBtnRects.Add((ImGui.GetItemRectMin(), ImGui.GetItemRectMax()));

                bool hovered = ImGui.IsItemHovered();
                if (hovered && mouseMoved)
                {
                    _selectedChoiceIndex = i;
                }

                bool highlighted = hovered || i == _selectedChoiceIndex;
                if (highlighted && hasHoverTex)
                {
                    dl.AddImage(hoverTex.TextureRef, rowMin, rowMax, new float2(0, 0), new float2(1, 1), MuteStageTheme.PackCol(255, 255, 255, 255));
                }
                else if (!highlighted && hasIdleTex)
                {
                    dl.AddImage(idleTex.TextureRef, rowMin, rowMax, new float2(0, 0), new float2(1, 1), MuteStageTheme.PackCol(255, 255, 255, 255));
                }
                else
                {
                    dl.AddRectFilled(
                        new float2(rowMin.X + shadowOff, rowMin.Y + shadowOff),
                        new float2(rowMax.X + shadowOff, rowMax.Y + shadowOff),
                        MuteStageTheme.PackCol(0, 0, 0, 120),
                        rounding);
                    dl.AddRectFilled(
                        rowMin,
                        rowMax,
                        highlighted
                            ? MuteStageTheme.PackCol(34, 48, 72, 244)
                            : effectiveStyle.DialogueBoxBgColor,
                        rounding);
                    dl.AddRect(
                        rowMin,
                        rowMax,
                        highlighted
                            ? effectiveStyle.NameplateAccentColor
                            : effectiveStyle.DialogueBoxBorderColor,
                        rounding,
                        ImDrawFlags.None,
                        highlighted ? hiBorder : normalBorder);

                    if (highlighted)
                    {
                        dl.AddRectFilled(
                            new float2(rowMin.X + accentBarLeft, rowMin.Y + accentInsetY),
                            new float2(rowMin.X + accentBarLeft + accentBarW, rowMax.Y - accentInsetY),
                            effectiveStyle.NameplateAccentColor,
                            MathF.Max(1.5f, rounding * 0.45f));
                    }
                }

                string badgeText = i < 9 ? $"{i + 1}." : "•";
                float textY = MathF.Round(rowMin.Y + (rowH - choiceFontSize) * 0.5f);
                float badgeX = rowMin.X + padLeft;

                dl.AddText(stageFont, choiceFontSize, new float2(badgeX, textY), effectiveStyle.NameplateTextColor, badgeText);

                float labelX = badgeX + badgeSlotW;
                float maxLabelW = MathF.Max(24.0f, rowMax.X - labelX - padRight);
                stageRenderer.DrawSingleLineRichLabel(
                    dl,
                    new float2(labelX, textY),
                    maxLabelW,
                    choiceFontSize,
                    stageFonts,
                    option.DisplayLabel,
                    effectiveStyle.DialogueTextColor,
                    currentTimeSeconds,
                    globalGlyphIndexSeed: (i + 1) * 64);

                if (clicked && (!blockClickOnOpenFrame || !justOpened) && onSubmitLiveChoice != null)
                {
                    _wasWaitingForChoiceLastFrame = false;
                    onSubmitLiveChoice(i);
                    return true;
                }
            }
            return false;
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
            string shownHeader = MuteStageRenderer.TruncateTextWithEllipsis(headerLabel, cardW, out _);
            float2 hSz = ImGui.CalcTextSize(shownHeader);
            dl.AddText(
                stageFont,
                headerFontSize,
                new float2(MathF.Round(cardX + (cardW - hSz.X) * 0.5f), startY),
                MuteStageTheme.PackCol(185, 200, 225, 215),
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

            MuteGpuTexture idleTex = default;
            bool hasIdleTex = !string.IsNullOrEmpty(effectiveStyle.ChoiceIdleTexturePath) &&
                              renderer.TryGetOrLoadTexture(effectiveStyle.ChoiceIdleTexturePath, out idleTex);

            float rowsStartY = startY + headerH;
            for (int i = 0; i < count; i++)
            {
                var item = stageState.PreviewChoices[i];
                float rowY = MathF.Round(rowsStartY + i * (rowH + gap));
                float2 rowMin = new(cardX, rowY);
                float2 rowMax = new(cardX + cardW, rowY + rowH);
                _lastChoiceBtnRects.Add((rowMin, rowMax));

                byte alpha = item.IsEnabled ? (byte)220 : (byte)115;
                if (item.IsEnabled && hasIdleTex)
                {
                    dl.AddImage(idleTex.TextureRef, rowMin, rowMax, new float2(0, 0), new float2(1, 1), MuteStageTheme.PackCol(255, 255, 255, alpha));
                }
                else
                {
                    dl.AddRectFilled(
                        rowMin,
                        rowMax,
                        item.IsEnabled
                            ? MuteStageTheme.PackCol(20, 24, 34, alpha)
                            : MuteStageTheme.PackCol(18, 18, 22, alpha),
                        rounding);
                    dl.AddRect(
                        rowMin,
                        rowMax,
                        item.IsEnabled
                            ? effectiveStyle.DialogueBoxBorderColor
                            : MuteStageTheme.PackCol(95, 95, 105, alpha),
                        rounding,
                        ImDrawFlags.None,
                        borderThick);
                }

                float textY = MathF.Round(rowMin.Y + (rowH - choiceFontSize) * 0.5f);
                string badgeText = i < 9 ? $"{i + 1}." : "•";
                dl.AddText(
                    stageFont,
                    choiceFontSize,
                    new float2(rowMin.X + padLeft, textY),
                    item.IsEnabled ? effectiveStyle.NameplateTextColor : MuteStageTheme.PackCol(135, 135, 145, alpha),
                    badgeText);

                float rightReserve = item.IsEnabled ? padRight : (disabledTagWidth + padRight * 1.8f);
                float labelX = rowMin.X + padLeft + badgeSlotW;
                float maxLabelW = MathF.Max(24.0f, rowMax.X - labelX - rightReserve);
                uint baseLabelCol = item.IsEnabled
                    ? effectiveStyle.DialogueTextColor
                    : MuteStageTheme.PackCol(150, 150, 160, alpha);
                stageRenderer.DrawSingleLineRichLabel(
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
                        MuteStageTheme.PackCol(215, 155, 85, 195),
                        disabledTag);
                }
            }
        }
        else
        {
            IsChoicePreviewVisible = false;
            LastChoiceFontSize = 0.0f;
        }

        return false;
    }

    private static string TruncateLiveInput(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;
        return raw.Length > MuteStoryEvaluator.MaxSubmittedInputLength
            ? raw[..MuteStoryEvaluator.MaxSubmittedInputLength]
            : raw;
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
}
