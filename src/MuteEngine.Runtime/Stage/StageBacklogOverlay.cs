using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Scripting;
using MuteEngine.Runtime.Rendering;

namespace MuteEngine.Runtime.Stage;

/// <summary>
/// Renders the Play Live Dialogue History / Backlog overlay over the stage viewport.
/// Displays previously spoken lines, submitted player choices, and submitted text inputs
/// with rich text formatting and scrollable history.
/// </summary>
public sealed class StageBacklogOverlay
{
    private readonly record struct CachedBacklogCard(
        MuteHistoryEntry Entry,
        MuteRichTextRow[] Rows,
        bool HasHeader,
        float HeaderLineH,
        float CardHeight);

    private readonly List<MuteRichTextRow> _entryRowsScratch = new();
    private readonly List<CachedBacklogCard> _cachedCards = new();
    private float _cachedInnerTextW = -1.0f;
    private float _cachedFontSize = -1.0f;
    private float _cachedTextH = -1.0f;
    private MuteFontFamily _cachedStageFonts;
    private ImFontPtr _cachedFallbackFont;
    private float _cachedTotalContentH;
    private float _scrollOffsetPx;
    private int _lastHistoryCount = -1;
    private float2 _lastCloseBtnMin;
    private float2 _lastCloseBtnMax;
    private float2 _lastPanelMin;
    private float2 _lastPanelMax;

    public float2 LastCloseButtonCenter => (_lastCloseBtnMin + _lastCloseBtnMax) * 0.5f;
    public float2 LastPanelMin => _lastPanelMin;
    public float2 LastPanelMax => _lastPanelMax;

    public void ResetScroll()
    {
        _scrollOffsetPx = 0.0f;
        _lastHistoryCount = -1;
    }

    /// <summary>
    /// Draws the backlog overlay inside <paramref name="boundsMin"/>..<paramref name="boundsMax"/>.
    /// Returns true if the user requested to close the backlog via the Close button or clicking outside the card.
    /// </summary>
    public bool Draw(
        ImDrawListPtr dl,
        float2 boundsMin,
        float2 boundsMax,
        double currentTimeSeconds,
        MuteLivePlayer livePlayer,
        MuteFontFamily stageFonts,
        MuteStageVisualStyle? style = null)
    {
        var effectiveStyle = style ?? MuteStageVisualStyle.Default;
        float boundsW = MathF.Max(160.0f, boundsMax.X - boundsMin.X);
        float boundsH = MathF.Max(120.0f, boundsMax.Y - boundsMin.Y);

        // Full-stage dim backdrop
        dl.AddRectFilled(boundsMin, boundsMax, MuteStageTheme.PackCol(8, 10, 14, 212));

        float marginX = MathF.Round(Math.Clamp(boundsW * 0.07f, 12.0f, 56.0f));
        float marginY = MathF.Round(Math.Clamp(boundsH * 0.07f, 10.0f, 42.0f));
        float2 panelMin = new(boundsMin.X + marginX, boundsMin.Y + marginY);
        float2 panelMax = new(boundsMax.X - marginX, boundsMax.Y - marginY);
        if (panelMax.X - panelMin.X < 140.0f)
        {
            panelMin.X = boundsMin.X + 6.0f;
            panelMax.X = boundsMax.X - 6.0f;
        }
        if (panelMax.Y - panelMin.Y < 96.0f)
        {
            panelMin.Y = boundsMin.Y + 6.0f;
            panelMax.Y = boundsMax.Y - 6.0f;
        }

        _lastPanelMin = panelMin;
        _lastPanelMax = panelMax;

        float panelW = panelMax.X - panelMin.X;
        float panelH = panelMax.Y - panelMin.Y;

        // Panel frame
        dl.AddRectFilled(
            new float2(panelMin.X + 4.0f, panelMin.Y + 4.0f),
            new float2(panelMax.X + 4.0f, panelMax.Y + 4.0f),
            MuteStageTheme.PackCol(0, 0, 0, 140),
            6.0f);
        dl.AddRectFilled(panelMin, panelMax, MuteStageTheme.PackCol(18, 20, 28, 248), 6.0f);
        dl.AddLine(
            new float2(panelMin.X + 6.0f, panelMin.Y + 1.0f),
            new float2(panelMax.X - 6.0f, panelMin.Y + 1.0f),
            effectiveStyle.AccentColor,
            1.5f);
        dl.AddRect(panelMin, panelMax, effectiveStyle.DialogueBoxBorderColor, 6.0f, ImDrawFlags.None, 1.2f);

        // Header bar
        const float headerH = 32.0f;
        float2 headerMax = new(panelMax.X, panelMin.Y + headerH);
        dl.AddRectFilled(panelMin, headerMax, MuteStageTheme.PackCol(24, 28, 38, 255), 6.0f, ImDrawFlags.RoundCornersTop);
        dl.AddLine(
            new float2(panelMin.X + 1.0f, headerMax.Y),
            new float2(panelMax.X - 1.0f, headerMax.Y),
            MuteStageTheme.PackCol(65, 75, 95, 190),
            1.0f);

        string title = $"DIALOGUE HISTORY ({livePlayer.History.Count})";
        float textH = ImGui.GetTextLineHeight();
        dl.AddText(
            new float2(panelMin.X + 14.0f, MathF.Round(panelMin.Y + (headerH - textH) * 0.5f)),
            effectiveStyle.NameplateTextColor,
            title);

        const string closeLabel = "Close (H / Esc)";
        float closeBtnW = ImGui.CalcTextSize(closeLabel).X + 18.0f;
        float closeBtnH = 22.0f;
        float2 closeMin = new(MathF.Round(panelMax.X - closeBtnW - 8.0f), MathF.Round(panelMin.Y + (headerH - closeBtnH) * 0.5f));
        float2 closeMax = new(closeMin.X + closeBtnW, closeMin.Y + closeBtnH);
        _lastCloseBtnMin = closeMin;
        _lastCloseBtnMax = closeMax;

        ImGui.SetCursorScreenPos(closeMin);
        bool closeClicked = ImGui.InvisibleButton("##BacklogCloseBtn"u8, new float2(closeBtnW, closeBtnH));
        bool closeHovered = ImGui.IsItemHovered();

        dl.AddRectFilled(
            closeMin,
            closeMax,
            closeHovered ? MuteStageTheme.PackCol(58, 68, 90, 245) : MuteStageTheme.PackCol(36, 42, 56, 235),
            4.0f);
        dl.AddRect(
            closeMin,
            closeMax,
            closeHovered ? effectiveStyle.NameplateAccentColor : effectiveStyle.DialogueBoxBorderColor,
            4.0f);
        dl.AddText(
            new float2(MathF.Round(closeMin.X + 9.0f), MathF.Round(closeMin.Y + (closeBtnH - textH) * 0.5f)),
            effectiveStyle.DialogueTextColor,
            closeLabel);

        // Scrollable body area
        float2 bodyMin = new(panelMin.X + 10.0f, headerMax.Y + 6.0f);
        float2 bodyMax = new(panelMax.X - 10.0f, panelMax.Y - 8.0f);
        float bodyW = MathF.Max(60.0f, bodyMax.X - bodyMin.X - 10.0f);
        float bodyH = MathF.Max(32.0f, bodyMax.Y - bodyMin.Y);

        var history = livePlayer.History;
        if (history.Count == 0)
        {
            const string emptyMsg = "No dialogue history recorded yet in this playthrough.";
            float2 empSz = ImGui.CalcTextSize(emptyMsg);
            dl.AddText(
                new float2(MathF.Round(bodyMin.X + (bodyW - empSz.X) * 0.5f), MathF.Round(bodyMin.Y + (bodyH - empSz.Y) * 0.5f)),
                MuteStageTheme.PackCol(150, 160, 178, 210),
                emptyMsg);
            return closeClicked;
        }

        float fontSize = ImGui.GetFontSize();
        float lineStep = MathF.Max(fontSize + 3.0f, MathF.Round(fontSize * 1.25f));
        const float entryGap = 8.0f;
        const float entryPadY = 6.0f;
        const float entryPadX = 10.0f;
        float innerTextW = MathF.Max(48.0f, bodyW - entryPadX * 2.0f);
        ImFontPtr activeFont = ImGui.GetFont();

        // Cache wrapped rows and card heights per history entry, recomputing only on layout or history change
        bool metricsChanged = MathF.Abs(_cachedInnerTextW - innerTextW) > 0.1f ||
                              MathF.Abs(_cachedFontSize - fontSize) > 0.05f ||
                              MathF.Abs(_cachedTextH - textH) > 0.05f ||
                              !_cachedStageFonts.Equals(stageFonts) ||
                              !_cachedFallbackFont.Equals(activeFont);

        if (metricsChanged || _cachedCards.Count > history.Count)
        {
            _cachedCards.Clear();
            _cachedTotalContentH = 0.0f;
        }
        else if (_cachedCards.Count > 0)
        {
            // Verify entire cached prefix matches history so rollback + branching never leaves stale middle cards
            bool prefixMatches = true;
            for (int i = 0; i < _cachedCards.Count; i++)
            {
                if (_cachedCards[i].Entry != history[i])
                {
                    prefixMatches = false;
                    break;
                }
            }

            if (!prefixMatches)
            {
                _cachedCards.Clear();
                _cachedTotalContentH = 0.0f;
            }
        }

        if (_cachedCards.Count < history.Count)
        {
            for (int i = _cachedCards.Count; i < history.Count; i++)
            {
                var entry = history[i];
                MuteRichText.WrapStyledDialogueBoxRows(
                    entry.RichText,
                    innerTextW,
                    (s, style) =>
                    {
                        var f = stageFonts.Resolve(
                            (style & MuteTextStyleFlags.Bold) != 0,
                            (style & MuteTextStyleFlags.Italic) != 0);
                        if (!f.IsNull())
                        {
                            ImGui.PushFont(f, fontSize);
                            float w = ImGui.CalcTextSize(s).X;
                            ImGui.PopFont();
                            return w;
                        }
                        return ImGui.CalcTextSize(s).X;
                    },
                    _entryRowsScratch,
                    maxCharsPerRow: 120,
                    maxRows: 8,
                    maxTotalChars: 512);

                var rowsCopy = _entryRowsScratch.ToArray();
                int rowCount = Math.Max(1, rowsCopy.Length);
                bool hasHeader = entry.Kind != MuteHistoryEntryKind.Dialogue || !string.IsNullOrEmpty(entry.SpeakerDisplayName);
                float headerLineH = hasHeader ? (textH + 3.0f) : 0.0f;
                float cardH = entryPadY * 2.0f + headerLineH + rowCount * lineStep;

                if (_cachedCards.Count > 0)
                    _cachedTotalContentH += entryGap;
                _cachedTotalContentH += cardH;
                _cachedCards.Add(new CachedBacklogCard(entry, rowsCopy, hasHeader, headerLineH, cardH));
            }

            _cachedInnerTextW = innerTextW;
            _cachedFontSize = fontSize;
            _cachedTextH = textH;
            _cachedStageFonts = stageFonts;
            _cachedFallbackFont = activeFont;
        }

        float totalContentH = _cachedTotalContentH;
        float maxScroll = MathF.Max(0.0f, totalContentH - bodyH);
        if (_lastHistoryCount != history.Count)
        {
            _scrollOffsetPx = maxScroll;
            _lastHistoryCount = history.Count;
        }

        var io = ImGui.GetIO();
        bool mouseInsidePanel = io.MousePos.X >= panelMin.X && io.MousePos.X <= panelMax.X &&
                                io.MousePos.Y >= panelMin.Y && io.MousePos.Y <= panelMax.Y;
        if (mouseInsidePanel && MathF.Abs(io.MouseWheel) > 0.001f)
        {
            _scrollOffsetPx = Math.Clamp(_scrollOffsetPx - io.MouseWheel * (lineStep * 2.2f), 0.0f, maxScroll);
        }
        _scrollOffsetPx = Math.Clamp(_scrollOffsetPx, 0.0f, maxScroll);

        dl.PushClipRect(bodyMin, bodyMax, true);

        float curY = MathF.Round(bodyMin.Y - _scrollOffsetPx);
        for (int i = 0; i < _cachedCards.Count; i++)
        {
            var card = _cachedCards[i];
            float cardH = card.CardHeight;

            if (curY + cardH >= bodyMin.Y && curY <= bodyMax.Y)
            {
                var entry = card.Entry;
                float2 cMin = new(bodyMin.X, curY);
                float2 cMax = new(bodyMin.X + bodyW, curY + cardH);

                uint cardBg = entry.Kind switch
                {
                    MuteHistoryEntryKind.Choice => MuteStageTheme.PackCol(28, 38, 56, 225),
                    MuteHistoryEntryKind.TextInput => MuteStageTheme.PackCol(26, 44, 42, 225),
                    _ => MuteStageTheme.PackCol(24, 27, 36, 215)
                };
                uint accentCol = entry.Kind switch
                {
                    MuteHistoryEntryKind.Choice => effectiveStyle.NameplateAccentColor,
                    MuteHistoryEntryKind.TextInput => MuteStageTheme.PackCol(90, 215, 165, 255),
                    _ => MuteStageTheme.PackCol(80, 95, 125, 200)
                };

                dl.AddRectFilled(cMin, cMax, cardBg, 4.0f);
                dl.AddRectFilled(cMin, new float2(cMin.X + 3.0f, cMax.Y), accentCol, 2.0f);

                float rowStartY = curY + entryPadY;
                if (card.HasHeader)
                {
                    string badge = entry.Kind switch
                    {
                        MuteHistoryEntryKind.Choice => $"[Choice: {entry.SpeakerDisplayName ?? "choice"}]",
                        MuteHistoryEntryKind.TextInput => $"[Input: {entry.SpeakerDisplayName ?? "input"}]",
                        _ => entry.SpeakerDisplayName ?? string.Empty
                    };
                    uint badgeCol = entry.Kind == MuteHistoryEntryKind.Dialogue
                        ? effectiveStyle.NameplateTextColor
                        : accentCol;
                    dl.AddText(new float2(cMin.X + entryPadX, rowStartY), badgeCol, badge);
                    rowStartY += card.HeaderLineH;
                }

                for (int r = 0; r < card.Rows.Length; r++)
                {
                    float lineY = MathF.Round(rowStartY + r * lineStep);
                    MuteStageRenderer.DrawRichTextRowRuns(
                        dl,
                        new float2(cMin.X + entryPadX, lineY),
                        fontSize,
                        stageFonts,
                        card.Rows[r],
                        effectiveStyle.DialogueTextColor,
                        currentTimeSeconds,
                        maxVisibleChars: int.MaxValue,
                        globalGlyphIndexSeed: i * 128 + r * 32);
                }
            }

            curY += cardH + entryGap;
        }

        dl.PopClipRect();

        // Scrollbar thumb when content overflows
        if (maxScroll > 0.5f)
        {
            float trackX = panelMax.X - 7.0f;
            float trackH = bodyH;
            float thumbH = MathF.Max(18.0f, trackH * (bodyH / MathF.Max(1.0f, totalContentH)));
            float thumbT = _scrollOffsetPx / maxScroll;
            float thumbY = bodyMin.Y + (trackH - thumbH) * thumbT;
            dl.AddRectFilled(
                new float2(trackX, bodyMin.Y),
                new float2(trackX + 4.0f, bodyMax.Y),
                MuteStageTheme.PackCol(12, 14, 20, 180),
                2.0f);
            dl.AddRectFilled(
                new float2(trackX, thumbY),
                new float2(trackX + 4.0f, thumbY + thumbH),
                effectiveStyle.NameplateAccentColor,
                2.0f);
        }

        return closeClicked;
    }
}
