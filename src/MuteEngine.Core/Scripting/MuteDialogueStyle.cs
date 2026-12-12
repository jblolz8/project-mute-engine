using System.Text;

namespace MuteEngine.Core.Scripting;

/// <summary>
/// Resolved pixel-snapped layout metrics for the 3-row dialogue box and speaker nameplate
/// at a target canvas size and reference resolution tier.
/// </summary>
public readonly record struct MuteResolvedDialogueLayout(
    float CompactFactor,
    float BoxHorizontalMargin,
    float BoxBottomMargin,
    float BoxWidth,
    float BoxHeight,
    float BoxPaddingX,
    float BoxPaddingTop,
    float BoxPaddingBottom,
    float BoxCornerRounding,
    float InnerTextWidth,
    float DialogueFontSize,
    float DialogueLineHeight,
    float NameplateFontSize,
    float NameplateHeight,
    float NameplateMinWidth,
    float NameplatePaddingX,
    float NameplateOffsetX,
    float NameplateCornerRounding);

/// <summary>
/// Formalized canonical 1280x720 (720p) layout metrics, responsive low-resolution adaptation,
/// and 3-row script limits shared between the script linter and stage renderer.
/// </summary>
public static class MuteDialogueStyle
{
    // Canonical virtual canvas (720p 1.0x reference coordinates; scales 1.5x to 1080p and adaptively down to 480p/360p)
    public const float VirtualWidth = 1280.0f;
    public const float VirtualHeight = 720.0f;
    public const float LowResReferenceHeight = 360.0f;

    // Formalized 3-row dialogue limits for editor linting (MUTE053) and stage rendering
    public const int DefaultMaxDialogueRows = 3;
    public const int DefaultMaxCharsPerRow = 60;
    public const int DefaultMaxDialogueChars = DefaultMaxDialogueRows * DefaultMaxCharsPerRow; // 180

    // 3-row Dialogue Box metrics (in canonical 1280x720 units, calibrated to 60 chars/row x 3 rows in Segoe UI / Arial)
    // Note: Dear ImGui (stb_truetype) scales fontSize by full (ascent - descent) cell height (~1.33x CSS em in Segoe UI),
    // where 60 mixed-case chars span ~20.5-22.0x fontSize and 60 ALL-CAPS chars span ~25.4x fontSize.
    public const float BoxHorizontalMargin = 232.0f; // 18.125% per side -> 816px box width (63.75% of 1280)
    public const float BoxBottomMargin = 24.0f;
    public const float BoxHeight = 132.0f;           // Strictly 3 rows: 15px top + (2 * 36 + 30)px text + 15px bottom
    public const float BoxPaddingX = 26.0f;          // 764px inner text width (25.47x of 30px font)
    public const float BoxPaddingTop = 15.0f;
    public const float BoxPaddingBottom = 15.0f;
    public const float BoxCornerRounding = 6.0f;

    // Typography metrics (in canonical 1280x720 Dear ImGui cell-height units: 30px ~= 22.5px CSS; 45px @ 1080p ~= 34px CSS)
    public const float DialogueFontSize = 30.0f;
    public const float DialogueLineHeight = 36.0f;   // 3 rows occupy 2 * 36 + 30 = 102px inside 132px box height

    // Speaker Nameplate metrics (in canonical 1280x720 units)
    public const float NameplateFontSize = 26.0f;
    public const float NameplateHeight = 34.0f;
    public const float NameplateMinWidth = 104.0f;
    public const float NameplatePaddingX = 16.0f;
    public const float NameplateOffsetX = 14.0f;
    public const float NameplateCornerRounding = 4.0f;

    // Resolution-invariant 60-char/row typography ratio & low-res (360p/480p) box-width expansion curve
    public const float CanonicalMarginRatio = BoxHorizontalMargin / VirtualWidth; // 0.18125 (63.75% box width at >=720p)
    public const float LowResMarginRatio = 0.025f;                                // 0.025   (95.0% box width at 360p -> 608px @ 640x360)

    // Canonical horizontal stage slot anchors (normalized 0..1 across stage width)
    public const float SlotFarLeftX = 0.12f;
    public const float SlotLeftX = 0.25f;
    public const float SlotCenterX = 0.50f;
    public const float SlotRightX = 0.75f;
    public const float SlotFarRightX = 0.88f;

    public static ReadOnlySpan<float> NonCenterSlotNormalizedXs => [SlotFarLeftX, SlotLeftX, SlotRightX, SlotFarRightX];

    public static float GetSlotNormalizedX(string? slot) => (slot ?? string.Empty).ToLowerInvariant() switch
    {
        "far_left" => SlotFarLeftX,
        "left" => SlotLeftX,
        "center" => SlotCenterX,
        "right" => SlotRightX,
        "far_right" => SlotFarRightX,
        _ => SlotCenterX
    };
    public const float CanonicalInnerWidthPerFontPx = (VirtualWidth - BoxHorizontalMargin * 2.0f - BoxPaddingX * 2.0f) / DialogueFontSize;

    private const float LowResBottomMarginAt720Scale = 14.0f; // -> 7px bottom margin at 360p
    private const float LowResPaddingXAt720Scale = 28.0f;     // -> 14px side padding at 360p (580px inner width -> 23px font)

    /// <summary>
    /// Computes pixel-snapped, resolution-responsive layout metrics for the strict 3-row (60 chars/row, 180 chars max) dialogue box.
    /// Holds <see cref="CanonicalInnerWidthPerFontPx"/> (~25.47) invariant across all resolutions so every resolution wraps at the
    /// exact same word boundaries while widening the box from ~64% at >=720p (30px @ 720p, 45px @ 1080p) to 95% at 360p (23px @ 360p),
    /// and sizes <see cref="MuteResolvedDialogueLayout.BoxHeight"/> strictly for 3 rows so a 4th row cannot fit.
    /// </summary>
    public static MuteResolvedDialogueLayout ComputeResponsiveLayout(
        float canvasWidth,
        float canvasHeight,
        bool hasSpeaker,
        float? referenceResolutionHeight = null)
    {
        float safeW = MathF.Max(64.0f, canvasWidth);
        float safeH = MathF.Max(36.0f, canvasHeight);
        float scaleY = safeH / VirtualHeight;
        float refH = MathF.Max(36.0f, referenceResolutionHeight ?? safeH);

        float compactT = Math.Clamp((VirtualHeight - refH) / (VirtualHeight - LowResReferenceHeight), 0.0f, 1.0f);

        // Tighten horizontal margins on narrower-than-16:9 canvases (e.g. 4:3) so widescreen side margins aren't doubled
        float aspect = safeW / safeH;
        const float widescreenAspect = 16.0f / 9.0f;
        const float classicAspect = 4.0f / 3.0f;
        float aspectCompactT = Math.Clamp((widescreenAspect - aspect) / (widescreenAspect - classicAspect), 0.0f, 1.0f);
        float marginCompactT = MathF.Max(compactT, aspectCompactT * 0.70f);

        float marginRatio = Lerp(CanonicalMarginRatio, LowResMarginRatio, marginCompactT);
        float marginX = MathF.Max(4.0f, MathF.Round(safeW * marginRatio));
        float boxWidth = MathF.Max(48.0f, safeW - marginX * 2.0f);

        float bottomMargin = MathF.Max(4.0f, MathF.Round(Lerp(BoxBottomMargin, LowResBottomMarginAt720Scale, compactT) * scaleY));
        float padX = MathF.Max(6.0f, MathF.Round(Lerp(BoxPaddingX, LowResPaddingXAt720Scale, compactT) * scaleY));
        float innerTextWidth = MathF.Max(32.0f, boxWidth - padX * 2.0f);

        // Derive font size directly from innerTextWidth so 60 chars/row fills the exact same proportion at every resolution
        float dialogueFontSize = MathF.Max(6.0f, MathF.Round(innerTextWidth / CanonicalInnerWidthPerFontPx));

        float rowStep = MathF.Max(
            dialogueFontSize + 2.0f,
            MathF.Round(dialogueFontSize * (DialogueLineHeight / DialogueFontSize)));

        // Strictly 3 rows: (DefaultMaxDialogueRows - 1) * rowStep + dialogueFontSize + constant vertical padding
        float threeRowTextBlockHeight = (DefaultMaxDialogueRows - 1) * rowStep + dialogueFontSize;
        float halfVerticalPad = MathF.Max(4.0f, MathF.Round(dialogueFontSize * (BoxPaddingTop / DialogueFontSize)));
        float totalVerticalPad = halfVerticalPad * 2.0f;
        float speakerShift = hasSpeaker ? MathF.Max(1.0f, MathF.Round(dialogueFontSize * 0.10f)) : 0.0f;
        float topPad = halfVerticalPad + speakerShift;
        float bottomPad = MathF.Max(3.0f, totalVerticalPad - topPad);

        float boxHeight = MathF.Min(safeH - bottomMargin - 4.0f, threeRowTextBlockHeight + topPad + bottomPad);
        boxHeight = MathF.Max(24.0f, MathF.Round(boxHeight));

        float boxRounding = MathF.Max(2.0f, MathF.Round(BoxCornerRounding * scaleY));

        float nameplateFontSize = MathF.Max(6.0f, MathF.Round(dialogueFontSize * (NameplateFontSize / DialogueFontSize)));
        float nameplateHeight = MathF.Max(nameplateFontSize + 4.0f, MathF.Round(nameplateFontSize * (NameplateHeight / NameplateFontSize)));
        float nameplatePaddingX = MathF.Max(6.0f, MathF.Round(padX * (NameplatePaddingX / BoxPaddingX)));
        float nameplateMinWidth = MathF.Max(36.0f, MathF.Round(nameplateHeight * (NameplateMinWidth / NameplateHeight)));
        float nameplateOffsetX = MathF.Max(4.0f, MathF.Round(padX * (NameplateOffsetX / BoxPaddingX)));
        float nameplateRounding = MathF.Max(2.0f, MathF.Round(NameplateCornerRounding * scaleY));

        return new MuteResolvedDialogueLayout(
            CompactFactor: compactT,
            BoxHorizontalMargin: marginX,
            BoxBottomMargin: bottomMargin,
            BoxWidth: boxWidth,
            BoxHeight: boxHeight,
            BoxPaddingX: padX,
            BoxPaddingTop: topPad,
            BoxPaddingBottom: bottomPad,
            BoxCornerRounding: boxRounding,
            InnerTextWidth: innerTextWidth,
            DialogueFontSize: dialogueFontSize,
            DialogueLineHeight: rowStep,
            NameplateFontSize: nameplateFontSize,
            NameplateHeight: nameplateHeight,
            NameplateMinWidth: nameplateMinWidth,
            NameplatePaddingX: nameplatePaddingX,
            NameplateOffsetX: nameplateOffsetX,
            NameplateCornerRounding: nameplateRounding);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    /// <summary>
    /// Joins same-line multi-beat dialogue into a single box using identical whitespace rules
    /// across both runtime evaluation and static linter length validation.
    /// </summary>
    public static string AppendBeatDialogue(string existing, string addition)
    {
        if (string.IsNullOrEmpty(existing))
            return addition ?? string.Empty;
        if (string.IsNullOrEmpty(addition))
            return existing;

        bool needsSpace = !existing.EndsWith(' ') &&
                          !existing.EndsWith('\n') &&
                          !addition.StartsWith(' ');
        return needsSpace
            ? $"{existing} {addition}"
            : $"{existing}{addition}";
    }

    /// <summary>
    /// Counts visible characters in already-stripped dialogue text (excluding \r and \n control characters and rich text tags).
    /// Inline tags (/p, /p=..., /s) are stripped prior to this check by <see cref="MuteInlineDialogue"/>.
    /// </summary>
    public static int CountVisibleDialogueCharacters(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return 0;

        string stripped = MuteRichText.StripRichTextTags(text);
        int count = 0;
        for (int i = 0; i < stripped.Length; i++)
        {
            char c = stripped[i];
            if (c is not '\r' and not '\n')
                count++;
        }
        return count;
    }

    /// <summary>
    /// Estimates how many rows the stripped dialogue text occupies in a standard 3-row box
    /// (accounting for explicit \n line breaks and word wrapping at <paramref name="maxCharsPerRow"/>).
    /// </summary>
    public static int EstimateWrappedRowCount(string? text, int maxCharsPerRow = DefaultMaxCharsPerRow)
    {
        if (string.IsNullOrEmpty(text))
            return 0;

        string stripped = MuteRichText.StripRichTextTags(text);
        if (string.IsNullOrEmpty(stripped))
            return 0;

        int safeMax = Math.Max(10, maxCharsPerRow);
        string[] paragraphs = stripped.Replace("\r\n", "\n").Split('\n');
        int totalRows = 0;

        for (int p = 0; p < paragraphs.Length; p++)
        {
            string para = paragraphs[p];
            if (para.Length == 0)
            {
                totalRows++;
                continue;
            }

            string[] words = para.Split(' ');
            int currentLen = 0;
            int paraRows = 1;

            for (int w = 0; w < words.Length; w++)
            {
                string word = words[w];
                int wordLen = word.Length;

                if (currentLen == 0)
                {
                    while (wordLen > safeMax)
                    {
                        paraRows++;
                        wordLen -= safeMax;
                    }
                    currentLen = wordLen;
                }
                else if (currentLen + 1 + wordLen <= safeMax)
                {
                    currentLen += 1 + wordLen;
                }
                else
                {
                    paraRows++;
                    while (wordLen > safeMax)
                    {
                        paraRows++;
                        wordLen -= safeMax;
                    }
                    currentLen = wordLen;
                }
            }

            totalRows += paraRows;
        }

        return totalRows;
    }

    /// <summary>
    /// Wraps dialogue text into lines constrained to <paramref name="maxWidth"/> using the provided pixel width measurer.
    /// Long unbroken words exceeding <paramref name="maxWidth"/> are broken cleanly by character so text never clips outside the box.
    /// </summary>
    public static void WrapTextToWidth(
        string? text,
        float maxWidth,
        Func<string, float> measureWidth,
        List<string> outputLines)
    {
        outputLines.Clear();
        if (string.IsNullOrEmpty(text))
            return;

        float safeMaxW = MathF.Max(24.0f, maxWidth);
        string[] paragraphs = text.Replace("\r\n", "\n").Split('\n');
        var lineBuilder = new StringBuilder();

        foreach (string para in paragraphs)
        {
            if (para.Length == 0)
            {
                outputLines.Add(string.Empty);
                continue;
            }

            string[] words = para.Split(' ');
            lineBuilder.Clear();

            for (int i = 0; i < words.Length; i++)
            {
                string word = words[i];
                string candidate = lineBuilder.Length == 0 ? word : $"{lineBuilder} {word}";

                if (measureWidth(candidate) <= safeMaxW)
                {
                    lineBuilder.Clear();
                    lineBuilder.Append(candidate);
                    continue;
                }

                if (lineBuilder.Length > 0)
                {
                    outputLines.Add(lineBuilder.ToString());
                    lineBuilder.Clear();
                }

                if (measureWidth(word) <= safeMaxW)
                {
                    lineBuilder.Append(word);
                }
                else
                {
                    // Break ultra-long unbroken word by character
                    for (int c = 0; c < word.Length; c++)
                    {
                        lineBuilder.Append(word[c]);
                        if (lineBuilder.Length > 1 && measureWidth(lineBuilder.ToString()) > safeMaxW)
                        {
                            char overflowChar = lineBuilder[^1];
                            lineBuilder.Length -= 1;
                            outputLines.Add(lineBuilder.ToString());
                            lineBuilder.Clear();
                            lineBuilder.Append(overflowChar);
                        }
                    }
                }
            }

            if (lineBuilder.Length > 0)
            {
                outputLines.Add(lineBuilder.ToString());
                lineBuilder.Clear();
            }
        }
    }

}
