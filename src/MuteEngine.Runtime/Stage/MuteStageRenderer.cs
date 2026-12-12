using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Runtime.Rendering;

namespace MuteEngine.Runtime.Stage;

/// <summary>
/// Shared visual-novel stage presentation renderer consumed by both Mute Studio
/// (<c>StagePreviewPanel</c>) and Standalone Player (<c>MutePlayerApp</c>) so backgrounds,
/// sprites, transitions, 3-row pre-wrapped rich-text dialogue boxes, choices, and drop-in
/// <c>assets/ui/</c> skins render identically with zero visual drift.
/// </summary>
public sealed class MuteStageRenderer
{
    private readonly List<string> _wrappedLinesScratch = new();
    private readonly List<MuteRichTextRow> _wrappedStyledRowsScratch = new();
    private readonly List<MuteRichTextRun> _choiceRunsScratch = new();
    private readonly Dictionary<string, (float2 Min, float2 Max)> _lastRenderedSpriteBounds = new(StringComparer.OrdinalIgnoreCase);

    private string? _lastWrappedDialogueText;
    private float _lastWrappedMaxWidth = -1.0f;
    private float _lastWrappedFontSize = -1.0f;
    private ImFontPtr _lastWrappedFont;

    public MuteResolvedDialogueLayout LastResolvedDialogueLayout { get; private set; }
    public bool LastDialogueWasTruncated { get; private set; }
    public IReadOnlyList<string> LastRenderedDialogueRows => _wrappedLinesScratch;
    public IReadOnlyList<MuteRichTextRow> LastRenderedStyledDialogueRows => _wrappedStyledRowsScratch;
    public IReadOnlyDictionary<string, (float2 Min, float2 Max)> LastRenderedSpriteBounds => _lastRenderedSpriteBounds;

    public static (float2 StageMin, float2 StageMax) ComputeAspectFittedRect(
        float2 viewportMin,
        float2 viewportMax,
        int baseWidth,
        int baseHeight)
    {
        float availW = MathF.Max(1.0f, viewportMax.X - viewportMin.X);
        float availH = MathF.Max(1.0f, viewportMax.Y - viewportMin.Y);
        float targetAspect = (float)Math.Max(1, baseWidth) / Math.Max(1, baseHeight);

        float stageW = availW;
        float stageH = stageW / targetAspect;
        if (stageH > availH)
        {
            stageH = availH;
            stageW = stageH * targetAspect;
        }

        float stageX = viewportMin.X + (availW - stageW) * 0.5f;
        float stageY = viewportMin.Y + (availH - stageH) * 0.5f;
        return (new float2(stageX, stageY), new float2(stageX + stageW, stageY + stageH));
    }

    public static bool ShouldShowDialogueUi(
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

    public static MuteFontFamily ResolveStageFontFamily(IMuteRenderer renderer, ImFontPtr fallbackRegular)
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

    public void DrawStageContent(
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
        IMuteRenderer renderer,
        MuteStageVisualStyle? style = null)
    {
        var effectiveStyle = style ?? MuteStageVisualStyle.Default;
        float stageW = MathF.Max(1.0f, stageMax.X - stageMin.X);
        float stageH = MathF.Max(1.0f, stageMax.Y - stageMin.Y);
        float scaleX = stageW / MuteDialogueStyle.VirtualWidth;
        float scaleY = stageH / MuteDialogueStyle.VirtualHeight;

        dl.PushClipRect(stageMin, stageMax, true);

        // Base stage clear
        dl.AddRectFilled(stageMin, stageMax, MuteStageTheme.PackCol(20, 22, 28, 255));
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
                dl.AddRectFilled(stageMin, stageMax, MuteStageTheme.PackCol(0, 0, 0, blackAlpha));
            }
            else
            {
                DrawStageBackgroundAndSprites(dl, stageMin, stageMax, project, stageState, renderer, alphaMultiplier: 1.0f);
                float fadeIn = (1.0f - transProgress) * 2.0f;
                byte blackAlpha = (byte)Math.Clamp(fadeIn * 255.0f, 0.0f, 255.0f);
                dl.AddRectFilled(stageMin, stageMax, MuteStageTheme.PackCol(0, 0, 0, blackAlpha));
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

        // 3. Formalized 3-Row Dialogue Box & Speaker Nameplate (when rendered in target)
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
                isPlayLive,
                renderer,
                effectiveStyle);
        }

        dl.PopClipRect();
    }

    public void DrawStageBackgroundAndSprites(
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

        uint imageTint = MuteStageTheme.PackCol(255, 255, 255, alphaByte);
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
            dl.AddRectFilled(stageMin, stageMax, MuteStageTheme.PackCol(28, 32, 42, alphaByte));
            dl.AddText(
                new float2(stageMin.X + 12.0f, stageMin.Y + 12.0f),
                MuteStageTheme.PackCol(220, 180, 100, alphaByte),
                $"[BG: {stageState.ActiveBackground}]");
        }

        // 2. Character Sprites Layer (scaled to 100% viewport height, bottom-aligned, preserving aspect ratio)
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
                dl.AddRectFilled(sprMin, sprMax, MuteStageTheme.PackCol(50, 55, 70, boxAlpha));
                dl.AddRect(sprMin, sprMax, MuteStageTheme.PackCol(180, 185, 200, alphaByte));
                dl.AddText(
                    new float2(sprMin.X + 8.0f, sprMin.Y + 10.0f),
                    MuteStageTheme.PackCol(255, 255, 255, alphaByte),
                    $"{sprite.CharId}\n[{sprite.Expression}]");
            }
        }
    }

    public void DrawFormalizedDialogueBox(
        ImDrawListPtr dl,
        float2 stageMin,
        float2 stageMax,
        float referenceResolutionHeight,
        MuteFontFamily stageFonts,
        double currentTimeSeconds,
        MuteStageState stageState,
        MuteLivePlayer? livePlayer,
        bool isPlayLive,
        IMuteRenderer? renderer = null,
        MuteStageVisualStyle? style = null)
    {
        var effectiveStyle = style ?? MuteStageVisualStyle.Default;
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
        LastResolvedDialogueLayout = layout;

        float boxLeft = MathF.Round(stageMin.X + layout.BoxHorizontalMargin);
        float boxRight = MathF.Round(stageMax.X - layout.BoxHorizontalMargin);
        if (boxRight - boxLeft < 48.0f)
            boxRight = boxLeft + 48.0f;
        float boxBottom = MathF.Round(stageMax.Y - layout.BoxBottomMargin);
        float boxTop = MathF.Round(boxBottom - layout.BoxHeight);

        float2 boxMin = new(boxLeft, boxTop);
        float2 boxMax = new(boxRight, boxBottom);
        float rounding = layout.BoxCornerRounding;

        // Drop-in UI skin override (`assets/ui/textbox.*`) or crisp vector dialogue panel
        if (renderer != null &&
            !string.IsNullOrEmpty(effectiveStyle.TextboxTexturePath) &&
            renderer.TryGetOrLoadTexture(effectiveStyle.TextboxTexturePath, out var textboxTex))
        {
            dl.AddImage(textboxTex.TextureRef, boxMin, boxMax, new float2(0, 0), new float2(1, 1), MuteStageTheme.PackCol(255, 255, 255, 255));
        }
        else
        {
            float shadowOffset = MathF.Max(1.0f, MathF.Round(4.0f * scaleY));
            dl.AddRectFilled(
                new float2(boxMin.X + shadowOffset, boxMin.Y + shadowOffset),
                new float2(boxMax.X + shadowOffset, boxMax.Y + shadowOffset),
                MuteStageTheme.PackCol(0, 0, 0, 110),
                rounding);

            dl.AddRectFilled(boxMin, boxMax, effectiveStyle.DialogueBoxBgColor, rounding);
            dl.AddLine(
                new float2(boxMin.X + rounding, boxMin.Y + 1.0f),
                new float2(boxMax.X - rounding, boxMin.Y + 1.0f),
                effectiveStyle.AccentColor,
                MathF.Max(1.0f, MathF.Round(1.5f * scaleY)));
            dl.AddRect(
                boxMin,
                boxMax,
                effectiveStyle.DialogueBoxBorderColor,
                rounding,
                ImDrawFlags.None,
                MathF.Max(1.0f, MathF.Round(1.0f * scaleY)));
        }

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

            if (renderer != null &&
                !string.IsNullOrEmpty(effectiveStyle.NameboxTexturePath) &&
                renderer.TryGetOrLoadTexture(effectiveStyle.NameboxTexturePath, out var nameboxTex))
            {
                dl.AddImage(nameboxTex.TextureRef, plateMin, plateMax, new float2(0, 0), new float2(1, 1), MuteStageTheme.PackCol(255, 255, 255, 255));
            }
            else
            {
                dl.AddRectFilled(plateMin, plateMax, effectiveStyle.NameplateBgColor, plateRounding);
                dl.AddRectFilled(
                    plateMin,
                    new float2(plateMin.X + MathF.Max(2.0f, MathF.Round(3.5f * scaleX)), plateMax.Y),
                    effectiveStyle.NameplateAccentColor,
                    plateRounding);
                dl.AddRect(
                    plateMin,
                    plateMax,
                    effectiveStyle.NameplateBorderColor,
                    plateRounding,
                    ImDrawFlags.None,
                    MathF.Max(1.0f, MathF.Round(1.0f * scaleY)));
            }

            float nameX = MathF.Round(plateMin.X + (plateW - nameTextSize.X) * 0.5f + MathF.Round(1.5f * scaleX));
            float nameY = MathF.Round(plateMin.Y + (plateH - nameTextSize.Y) * 0.5f);
            dl.AddText(new float2(nameX, nameY), effectiveStyle.NameplateTextColor, stageState.ActiveSpeakerDisplayName);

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
                LastDialogueWasTruncated = MuteRichText.WrapStyledDialogueBoxRows(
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
                    effectiveStyle.DialogueTextColor,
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
            LastDialogueWasTruncated = false;
        }

        // Pulsing Click-to-Continue Indicator in Play Live
        if (isPlayLive && livePlayer is { IsWaitingForAnyClick: true })
        {
            float pulse = 0.55f + 0.45f * MathF.Sin((float)(currentTimeSeconds * 6.0));
            byte pulseAlpha = (byte)Math.Clamp(pulse * 255.0f, 90.0f, 255.0f);
            uint indicatorCol = livePlayer.WaitingForInlineStopClick
                ? MuteStageTheme.PackCol(245, 200, 95, pulseAlpha)
                : MuteStageTheme.PackCol(110, 200, 255, pulseAlpha);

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

    public void DrawSingleLineRichLabel(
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

    public static string TruncateTextWithEllipsis(string text, float maxWidth, out bool wasTruncated)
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
                low = mid;
            else
                high = mid - 1;
        }

        wasTruncated = true;
        if (low <= 0)
            return ellipsis;

        return text[..low].TrimEnd() + ellipsis;
    }

    public static int DrawRichTextRowRuns(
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
                    dl.AddText(font, fontSize, new float2(cursorX, lineY), col, visibleSlice);
                else
                    dl.AddText(new float2(cursorX, lineY), col, visibleSlice);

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
                dl.AddLine(new float2(runStartX, underlineY), new float2(cursorX, underlineY), col, lineThickness);
            if (isStrike && cursorX > runStartX)
                dl.AddLine(new float2(runStartX, strikeY), new float2(cursorX, strikeY), col, lineThickness);

            if (pushedFont)
                ImGui.PopFont();
        }

        return totalConsumed;
    }

    private static readonly string[] AsciiCharStrings = CreateAsciiCharStrings();

    private static string[] CreateAsciiCharStrings()
    {
        var table = new string[128];
        for (int i = 0; i < table.Length; i++)
            table[i] = ((char)i).ToString();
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
            dy += MathF.Sin(timeSeconds * 7.5f + glyphIndex * 0.65f) * waveAmp;

        if (isShake)
        {
            float phase = timeSeconds * 28.0f + glyphIndex * 13.37f;
            dx += MathF.Sin(phase) * shakeAmp;
            dy += MathF.Cos(phase * 1.31f) * shakeAmp;
        }

        return (dx, dy);
    }
}
