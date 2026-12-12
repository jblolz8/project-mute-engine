using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Runtime.Audio;
using MuteEngine.Runtime.Rendering;

namespace MuteEngine.Runtime.Stage;

/// <summary>
/// Reusable scrolling credits renderer shared between Standalone Player (<c>MutePlayerApp</c>)
/// and Mute Studio Play Live (<c>StagePreviewPanel</c>).
/// Renders optional background, headings, <c>Role: Name</c> rows, rich-text lines, and inline images,
/// scaling scroll speed cleanly to stage height, supporting 3x fast-forward and deterministic auto-completion.
/// </summary>
public sealed class MuteCreditsOverlay
{
    public const float FastForwardMultiplier = 3.0f;

    private const float HeadingHeightVirtualPx = 56.0f;
    private const float SubheadingHeightVirtualPx = 42.0f;
    private const float RoleRowHeightVirtualPx = 34.0f;
    private const float TextRowHeightVirtualPx = 32.0f;
    private const float SpacerHeightVirtualPx = 24.0f;
    private const float ImageHeightVirtualPx = 156.0f;
    private const float ExitMarginVirtualPx = 28.0f;

    private sealed record PreparedCreditsBlock(
        MuteCreditsItem Item,
        float VirtualTopY,
        float VirtualHeight,
        MuteRichTextRow PrimaryRow,
        MuteRichTextRow? SecondaryRow);

    private readonly List<PreparedCreditsBlock> _blocks = new();
    private MuteProject? _cachedAssetProject;
    private int _cachedAssetRegistryVersion = -1;
    private string? _cachedBackgroundAssetPath;
    private string?[] _cachedImagePaths = Array.Empty<string?>();
    private float _cachedMeasureScaleY = -1.0f;
    private MuteFontFamily _cachedMeasureFonts;
    private float[] _cachedPrimaryWidths = Array.Empty<float>();

    public bool IsActive { get; private set; }
    public bool IsCompleted { get; private set; }
    public MuteCreditsDocument? Document { get; private set; }
    public string? ActiveCreditsKey { get; private set; }
    public float ScrollOffsetVirtualPx { get; private set; }
    public float TotalContentHeightVirtualPx { get; private set; }
    public bool IsFastForwarding { get; private set; }

    public string? RequestedBgmKey => IsActive ? Document?.BgmKey : null;
    public bool ExplicitBgmStop => IsActive && Document is { ExplicitBgmStop: true };

    public void Start(MuteCreditsDocument document, string? creditsKey = null)
    {
        ArgumentNullException.ThrowIfNull(document);

        Document = document;
        ActiveCreditsKey = creditsKey;
        IsActive = true;
        IsCompleted = false;
        ScrollOffsetVirtualPx = 0.0f;
        IsFastForwarding = false;

        PrepareLayoutBlocks(document);
        InvalidateDrawCaches();
    }

    public void SyncAudio(MuteAudioService audio, MuteProject project)
    {
        if (!IsActive || audio == null || project == null)
            return;

        if (ExplicitBgmStop)
        {
            audio.SyncStageAudio(project, null, triggerSfxKey: null);
        }
        else if (!string.IsNullOrEmpty(RequestedBgmKey))
        {
            audio.SyncStageAudio(project, RequestedBgmKey, triggerSfxKey: null);
        }
    }

    public static bool IsFastForwardInputHeld(GlfwWindow? window)
    {
        if (window != null)
        {
            return window.GetKey(GlfwKey.Space) == GlfwKeyAction.Press ||
                   window.GetKey(GlfwKey.Down) == GlfwKeyAction.Press;
        }

        return !ImGui.GetCurrentContext().IsNull() &&
               (ImGui.IsKeyDown(ImGuiKey.Space) || ImGui.IsKeyDown(ImGuiKey.DownArrow));
    }

    public void Skip()
    {
        if (!IsActive)
            return;

        IsActive = false;
        IsCompleted = true;
        IsFastForwarding = false;
    }

    public void Stop()
    {
        IsActive = false;
        IsCompleted = false;
        Document = null;
        ActiveCreditsKey = null;
        ScrollOffsetVirtualPx = 0.0f;
        TotalContentHeightVirtualPx = 0.0f;
        IsFastForwarding = false;
        _blocks.Clear();
        InvalidateDrawCaches();
    }

    /// <summary>
    /// Advances the credits scroll deterministically in virtual 720p pixels.
    /// Returns <see langword="true"/> once the credits have scrolled past the top edge and completed.
    /// </summary>
    public bool Update(double deltaTimeSeconds, bool fastForward = false)
    {
        if (!IsActive || Document == null)
            return IsCompleted;

        double dt = double.IsFinite(deltaTimeSeconds) ? Math.Max(0.0, deltaTimeSeconds) : 0.0;
        IsFastForwarding = fastForward;

        float baseSpeed = float.IsFinite(Document.ScrollSpeedPxPerSec) && Document.ScrollSpeedPxPerSec > 0.0f
            ? Document.ScrollSpeedPxPerSec
            : MuteCreditsDocument.DefaultScrollSpeedPxPerSec;

        float effectiveSpeed = baseSpeed * (fastForward ? FastForwardMultiplier : 1.0f);
        ScrollOffsetVirtualPx += (float)(effectiveSpeed * dt);

        float finishDistance = MuteDialogueStyle.VirtualHeight + TotalContentHeightVirtualPx + ExitMarginVirtualPx;
        if (ScrollOffsetVirtualPx >= finishDistance)
        {
            ScrollOffsetVirtualPx = finishDistance;
            IsActive = false;
            IsCompleted = true;
            IsFastForwarding = false;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Draws the scrolling credits inside <paramref name="stageMin"/>..<paramref name="stageMax"/>.
    /// Returns <see langword="true"/> if the user left-clicked the credits stage to skip.
    /// </summary>
    public bool Draw(
        ImDrawListPtr dl,
        float2 stageMin,
        float2 stageMax,
        double currentTimeSeconds,
        MuteProject project,
        IMuteRenderer renderer,
        MuteFontFamily stageFonts,
        MuteStageVisualStyle? style = null,
        bool allowClickSkip = true)
    {
        if (!IsActive || Document == null)
            return false;

        var effectiveStyle = style ?? MuteStageVisualStyle.Default;
        float stageW = MathF.Max(1.0f, stageMax.X - stageMin.X);
        float stageH = MathF.Max(1.0f, stageMax.Y - stageMin.Y);
        float scaleY = stageH / MuteDialogueStyle.VirtualHeight;

        dl.PushClipRect(stageMin, stageMax, true);

        EnsureAssetPathCache(project);
        float headingFontSize = Math.Clamp(MathF.Round(34.0f * scaleY), 16.0f, 64.0f);
        float subheadingFontSize = Math.Clamp(MathF.Round(25.0f * scaleY), 13.0f, 48.0f);
        float bodyFontSize = Math.Clamp(MathF.Round(21.0f * scaleY), 11.0f, 38.0f);
        EnsureRowWidthCache(scaleY, headingFontSize, subheadingFontSize, bodyFontSize, stageFonts);

        // 1. Background (optional *bg.<key>* + readability dim veil)
        if (!string.IsNullOrEmpty(_cachedBackgroundAssetPath) &&
            renderer.TryGetOrLoadTexture(_cachedBackgroundAssetPath, out var bgTex))
        {
            dl.AddImage(bgTex.TextureRef, stageMin, stageMax, new float2(0, 0), new float2(1, 1), MuteStageTheme.PackCol(255, 255, 255, 255));
            dl.AddRectFilled(stageMin, stageMax, MuteStageTheme.PackCol(8, 10, 16, 150));
        }
        else
        {
            dl.AddRectFilled(stageMin, stageMax, MuteStageTheme.PackCol(10, 12, 18, 255));
        }

        float centerX = stageMin.X + stageW * 0.5f;
        float roleGapPx = MathF.Round(18.0f * scaleY);

        uint headingColor = effectiveStyle.NameplateTextColor;
        uint subheadingColor = effectiveStyle.AccentColor;
        uint roleLabelColor = MuteStageTheme.PackCol(182, 194, 214, 240);
        uint bodyColor = effectiveStyle.DialogueTextColor;

        // 2. Scroll items from below stageMax.Y upward past stageMin.Y
        for (int i = 0; i < _blocks.Count; i++)
        {
            var block = _blocks[i];
            if (block.Item.Kind == MuteCreditsItemKind.Spacer)
                continue;

            float itemTopY = stageMax.Y + (block.VirtualTopY - ScrollOffsetVirtualPx) * scaleY;
            float itemH = block.VirtualHeight * scaleY;
            if (itemTopY + itemH < stageMin.Y - 12.0f || itemTopY > stageMax.Y + 12.0f)
                continue;

            switch (block.Item.Kind)
            {
                case MuteCreditsItemKind.Heading:
                {
                    float rowW = _cachedPrimaryWidths[i];
                    float drawX = MathF.Round(centerX - rowW * 0.5f);
                    float drawY = MathF.Round(itemTopY + (itemH - headingFontSize) * 0.5f);
                    MuteStageRenderer.DrawRichTextRowRuns(
                        dl,
                        new float2(drawX + 1.5f, drawY + 1.5f),
                        headingFontSize,
                        stageFonts,
                        block.PrimaryRow,
                        MuteStageTheme.PackCol(0, 0, 0, 165),
                        currentTimeSeconds,
                        int.MaxValue,
                        i * 64);
                    MuteStageRenderer.DrawRichTextRowRuns(
                        dl,
                        new float2(drawX, drawY),
                        headingFontSize,
                        stageFonts,
                        block.PrimaryRow,
                        headingColor,
                        currentTimeSeconds,
                        int.MaxValue,
                        i * 64);
                    break;
                }

                case MuteCreditsItemKind.Subheading:
                {
                    float rowW = _cachedPrimaryWidths[i];
                    float drawX = MathF.Round(centerX - rowW * 0.5f);
                    float drawY = MathF.Round(itemTopY + (itemH - subheadingFontSize) * 0.5f);
                    MuteStageRenderer.DrawRichTextRowRuns(
                        dl,
                        new float2(drawX, drawY),
                        subheadingFontSize,
                        stageFonts,
                        block.PrimaryRow,
                        subheadingColor,
                        currentTimeSeconds,
                        int.MaxValue,
                        i * 64);
                    break;
                }

                case MuteCreditsItemKind.RoleEntry:
                {
                    float drawY = MathF.Round(itemTopY + (itemH - bodyFontSize) * 0.5f);
                    float roleW = _cachedPrimaryWidths[i];
                    float roleX = MathF.Round(centerX - roleGapPx * 0.5f - roleW);
                    float nameX = MathF.Round(centerX + roleGapPx * 0.5f);

                    MuteStageRenderer.DrawRichTextRowRuns(
                        dl,
                        new float2(roleX, drawY),
                        bodyFontSize,
                        stageFonts,
                        block.PrimaryRow,
                        roleLabelColor,
                        currentTimeSeconds,
                        int.MaxValue,
                        i * 64);

                    if (block.SecondaryRow is { } nameRow)
                    {
                        MuteStageRenderer.DrawRichTextRowRuns(
                            dl,
                            new float2(nameX, drawY),
                            bodyFontSize,
                            stageFonts,
                            nameRow,
                            bodyColor,
                            currentTimeSeconds,
                            int.MaxValue,
                            i * 64 + 32);
                    }
                    break;
                }

                case MuteCreditsItemKind.Text:
                {
                    float rowW = _cachedPrimaryWidths[i];
                    float drawX = MathF.Round(centerX - rowW * 0.5f);
                    float drawY = MathF.Round(itemTopY + (itemH - bodyFontSize) * 0.5f);
                    MuteStageRenderer.DrawRichTextRowRuns(
                        dl,
                        new float2(drawX, drawY),
                        bodyFontSize,
                        stageFonts,
                        block.PrimaryRow,
                        bodyColor,
                        currentTimeSeconds,
                        int.MaxValue,
                        i * 64);
                    break;
                }

                case MuteCreditsItemKind.Image:
                {
                    float padY = MathF.Round(10.0f * scaleY);
                    float maxImgH = MathF.Max(24.0f, itemH - padY * 2.0f);
                    float maxImgW = MathF.Max(48.0f, stageW * 0.58f);
                    string? imgPath = i < _cachedImagePaths.Length ? _cachedImagePaths[i] : null;
                    if (!string.IsNullOrEmpty(imgPath) &&
                        renderer.TryGetOrLoadTexture(imgPath, out var tex) &&
                        tex.Width > 0 &&
                        tex.Height > 0)
                    {
                        float aspect = (float)tex.Width / tex.Height;
                        float drawH = maxImgH;
                        float drawW = drawH * aspect;
                        if (drawW > maxImgW)
                        {
                            drawW = maxImgW;
                            drawH = drawW / aspect;
                        }

                        float2 imgMin = new(MathF.Round(centerX - drawW * 0.5f), MathF.Round(itemTopY + (itemH - drawH) * 0.5f));
                        float2 imgMax = new(imgMin.X + MathF.Round(drawW), imgMin.Y + MathF.Round(drawH));
                        dl.AddImage(tex.TextureRef, imgMin, imgMax, new float2(0, 0), new float2(1, 1), MuteStageTheme.PackCol(255, 255, 255, 255));
                    }
                    else
                    {
                        float boxW = MathF.Min(maxImgW, MathF.Round(180.0f * scaleY));
                        float boxH = MathF.Min(maxImgH, MathF.Round(64.0f * scaleY));
                        float2 bMin = new(MathF.Round(centerX - boxW * 0.5f), MathF.Round(itemTopY + (itemH - boxH) * 0.5f));
                        float2 bMax = new(bMin.X + boxW, bMin.Y + boxH);
                        dl.AddRectFilled(bMin, bMax, MuteStageTheme.PackCol(24, 28, 40, 210), 4.0f);
                        dl.AddRect(bMin, bMax, effectiveStyle.DialogueBoxBorderColor, 4.0f);
                        string fallback = $"[Image: {block.Item.PrimaryText}]";
                        float2 fSz = ImGui.CalcTextSize(fallback);
                        dl.AddText(
                            new float2(MathF.Round(centerX - fSz.X * 0.5f), MathF.Round(bMin.Y + (boxH - fSz.Y) * 0.5f)),
                            roleLabelColor,
                            fallback);
                    }
                    break;
                }
            }
        }

        // 3. Subtle bottom-right controls hint / fast-forward indicator
        string hint = IsFastForwarding
            ? "FAST FORWARD 3x >>   |   Click / Esc: Skip"
            : "Hold Space / Down: 3x   |   Click / Esc: Skip";
        float hintFontSize = Math.Clamp(MathF.Round(13.0f * scaleY), 11.0f, 18.0f);
        ImFontPtr hintFont = !stageFonts.Regular.IsNull() ? stageFonts.Regular : ImGui.GetFont();
        ImGui.PushFont(hintFont, hintFontSize);
        float2 hintSz = ImGui.CalcTextSize(hint);
        float2 hintPos = new(
            MathF.Round(stageMax.X - hintSz.X - 14.0f * scaleY),
            MathF.Round(stageMax.Y - hintSz.Y - 10.0f * scaleY));
        dl.AddRectFilled(
            new float2(hintPos.X - 8.0f, hintPos.Y - 4.0f),
            new float2(hintPos.X + hintSz.X + 8.0f, hintPos.Y + hintSz.Y + 4.0f),
            MuteStageTheme.PackCol(12, 15, 22, 185),
            4.0f);
        dl.AddText(
            hintFont,
            hintFontSize,
            hintPos,
            IsFastForwarding ? effectiveStyle.NameplateTextColor : MuteStageTheme.PackCol(185, 194, 210, 210),
            hint);
        ImGui.PopFont();

        dl.PopClipRect();

        if (!allowClickSkip)
            return false;

        var io = ImGui.GetIO();
        float2 mp = io.MousePos;
        bool inside = mp.X >= stageMin.X && mp.X <= stageMax.X &&
                      mp.Y >= stageMin.Y && mp.Y <= stageMax.Y;
        return inside && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
    }

    private void PrepareLayoutBlocks(MuteCreditsDocument document)
    {
        _blocks.Clear();
        var runsScratch = new List<MuteRichTextRun>();
        float y = 0.0f;

        for (int i = 0; i < document.Items.Count; i++)
        {
            var item = document.Items[i];
            float h = item.Kind switch
            {
                MuteCreditsItemKind.Heading => HeadingHeightVirtualPx,
                MuteCreditsItemKind.Subheading => SubheadingHeightVirtualPx,
                MuteCreditsItemKind.RoleEntry => RoleRowHeightVirtualPx,
                MuteCreditsItemKind.Text => TextRowHeightVirtualPx,
                MuteCreditsItemKind.Image => ImageHeightVirtualPx,
                _ => SpacerHeightVirtualPx
            };

            MuteRichTextRow primaryRow = BuildRow(item.PrimaryText, runsScratch);
            MuteRichTextRow? secondaryRow = item.SecondaryText != null
                ? BuildRow(item.SecondaryText, runsScratch)
                : null;

            _blocks.Add(new PreparedCreditsBlock(item, y, h, primaryRow, secondaryRow));
            y += h;
        }

        TotalContentHeightVirtualPx = y;
    }

    private void InvalidateDrawCaches()
    {
        _cachedAssetProject = null;
        _cachedAssetRegistryVersion = -1;
        _cachedBackgroundAssetPath = null;
        _cachedImagePaths = Array.Empty<string?>();
        _cachedMeasureScaleY = -1.0f;
        _cachedMeasureFonts = default;
        _cachedPrimaryWidths = Array.Empty<float>();
    }

    private void EnsureAssetPathCache(MuteProject project)
    {
        if (ReferenceEquals(_cachedAssetProject, project) &&
            _cachedAssetRegistryVersion == project.AssetRegistryVersion &&
            _cachedImagePaths.Length == _blocks.Count)
        {
            return;
        }

        _cachedAssetProject = project;
        _cachedAssetRegistryVersion = project.AssetRegistryVersion;
        _cachedBackgroundAssetPath = Document != null &&
            !string.IsNullOrEmpty(Document.BackgroundKey) &&
            MuteCreditsParser.TryResolveImageAssetPath(project, Document.BackgroundKey, out var bgPath)
            ? bgPath
            : null;

        if (_cachedImagePaths.Length != _blocks.Count)
            _cachedImagePaths = new string?[_blocks.Count];

        for (int i = 0; i < _blocks.Count; i++)
        {
            var item = _blocks[i].Item;
            _cachedImagePaths[i] = item.Kind == MuteCreditsItemKind.Image &&
                MuteCreditsParser.TryResolveImageAssetPath(project, item.PrimaryText, out var imgPath)
                ? imgPath
                : null;
        }
    }

    private void EnsureRowWidthCache(
        float scaleY,
        float headingFontSize,
        float subheadingFontSize,
        float bodyFontSize,
        MuteFontFamily stageFonts)
    {
        if (MathF.Abs(_cachedMeasureScaleY - scaleY) < 0.0005f &&
            _cachedMeasureFonts.Equals(stageFonts) &&
            _cachedPrimaryWidths.Length == _blocks.Count)
        {
            return;
        }

        _cachedMeasureScaleY = scaleY;
        _cachedMeasureFonts = stageFonts;
        if (_cachedPrimaryWidths.Length != _blocks.Count)
            _cachedPrimaryWidths = new float[_blocks.Count];

        for (int i = 0; i < _blocks.Count; i++)
        {
            var block = _blocks[i];
            float fontSize = block.Item.Kind switch
            {
                MuteCreditsItemKind.Heading => headingFontSize,
                MuteCreditsItemKind.Subheading => subheadingFontSize,
                MuteCreditsItemKind.RoleEntry or MuteCreditsItemKind.Text => bodyFontSize,
                _ => 0.0f
            };
            _cachedPrimaryWidths[i] = fontSize > 0.0f
                ? MeasureRowWidth(block.PrimaryRow, fontSize, stageFonts)
                : 0.0f;
        }
    }

    private static MuteRichTextRow BuildRow(string? text, List<MuteRichTextRun> scratch)
    {
        if (string.IsNullOrEmpty(text))
            return new MuteRichTextRow(Array.Empty<MuteRichTextRun>(), string.Empty, 0);

        MuteRichText.ParseRuns(text, scratch);
        var runsCopy = scratch.Count == 0 ? Array.Empty<MuteRichTextRun>() : scratch.ToArray();
        string plain = MuteRichText.StripRichTextTags(text);
        int visible = MuteRichText.CountVisibleCharacters(text, includeNewlines: false);
        return new MuteRichTextRow(runsCopy, plain, visible);
    }

    private static float MeasureRowWidth(in MuteRichTextRow row, float fontSize, MuteFontFamily stageFonts)
    {
        float width = 0.0f;
        for (int r = 0; r < row.Runs.Count; r++)
        {
            var run = row.Runs[r];
            if (string.IsNullOrEmpty(run.Text))
                continue;

            bool isBold = (run.Style & MuteTextStyleFlags.Bold) != 0;
            bool isItalic = (run.Style & MuteTextStyleFlags.Italic) != 0;
            ImFontPtr font = stageFonts.Resolve(isBold, isItalic);
            if (!font.IsNull())
            {
                ImGui.PushFont(font, fontSize);
                width += ImGui.CalcTextSize(run.Text).X;
                ImGui.PopFont();
            }
            else
            {
                width += ImGui.CalcTextSize(run.Text).X;
            }
        }
        return width;
    }
}
