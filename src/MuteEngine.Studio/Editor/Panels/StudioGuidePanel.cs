using System.Text;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Scripting;
using MuteEngine.Runtime.Rendering;

namespace MuteEngine.Studio.Editor.Panels;

public sealed class StudioGuideSection
{
    public required string Id { get; init; }
    public required string FilePath { get; init; }
    public required string Title { get; init; }
    public required string RawMarkdown { get; init; }
    public required List<StudioGuideBlock> Blocks { get; init; }
}

public enum StudioGuideBlockKind
{
    Subheading,
    Paragraph,
    Bullet,
    CodeBlock,
    Table
}

public readonly record struct StudioGuideInlineToken(
    string Text,
    bool IsCode,
    bool IsBold,
    bool IsSpace);

public sealed class StudioGuideBlock
{
    public required StudioGuideBlockKind Kind { get; init; }
    public string Text { get; init; } = string.Empty;
    public string Language { get; init; } = string.Empty;
    public List<StudioGuideInlineToken> InlineTokens { get; init; } = new();
    public List<string> CodeLines { get; init; } = new();
    public List<string> DisplayCodeLines { get; init; } = new();
    public List<List<MuteToken>> TokenizedCodeLines { get; init; } = new();
    public string JoinedCodeSnippet { get; init; } = string.Empty;
    public List<string[]> TableRows { get; init; } = new();
    public List<List<StudioGuideInlineToken>[]> TableRowTokens { get; init; } = new();
}

public sealed class StudioGuidePanel
{
    private const double HotReloadCheckIntervalSeconds = 1.0;
    private const double CopyFeedbackDurationSeconds = 1.6;

    private readonly string _guideDirectory;
    private readonly List<StudioGuideSection> _sections = new();
    private readonly List<int> _matchingSectionIndices = new();
    private readonly ImInputString _filterImBuffer = new(96, ""u8);
    private readonly MuteParsedScript _syntaxPreviewContext;

    private string _filterQuery = string.Empty;
    private int _selectedSectionIndex;
    private bool _isOpen;
    private bool _isPinned;
    private bool _openedThisFrame;
    private bool _hasInitializedPlacement;
    private bool _applyPlacementNextFrame;
    private bool _draggingHeader;
    private double _nextHotReloadCheckTime;
    private long _lastDirectoryFingerprint;
    private string? _lastCopiedBlockKey;
    private double _copiedFeedbackUntilSeconds;

    private float2 _windowPos;
    private float2 _windowSize = new(760.0f, 480.0f);
    private float2 _lastPinBtnMin;
    private float2 _lastPinBtnMax;
    private float2 _lastCloseBtnMin;
    private float2 _lastCloseBtnMax;
    private float2 _lastFirstCopyBtnMin;
    private float2 _lastFirstCopyBtnMax;

    public bool IsOpen => _isOpen;
    public bool IsPinned
    {
        get => _isPinned;
        set => _isPinned = value;
    }

    public int SelectedSectionIndex
    {
        get => _selectedSectionIndex;
        set => _selectedSectionIndex = _sections.Count == 0 ? 0 : Math.Clamp(value, 0, _sections.Count - 1);
    }

    public string FilterQuery
    {
        get => _filterQuery;
        set
        {
            _filterQuery = value ?? string.Empty;
            _filterImBuffer.Value16 = _filterQuery;
        }
    }

    public IReadOnlyList<StudioGuideSection> Sections => _sections;
    public string GuideDirectory => _guideDirectory;
    public float2 LastWindowMin => _windowPos;
    public float2 LastWindowMax => _windowPos + _windowSize;
    public float2 LastWindowSize => _windowSize;
    public float2 LastPinButtonCenter => (_lastPinBtnMin + _lastPinBtnMax) * 0.5f;
    public float2 LastCloseButtonCenter => (_lastCloseBtnMin + _lastCloseBtnMax) * 0.5f;
    public float2 LastFirstCopyButtonCenter => (_lastFirstCopyBtnMin + _lastFirstCopyBtnMax) * 0.5f;
    public string? LastCopiedBlockKey => _lastCopiedBlockKey;
    public double CopiedFeedbackUntilSeconds => _copiedFeedbackUntilSeconds;

    public bool IsBlockShowingCopiedFeedback(string sectionId, int blockIndex, double currentTimeSeconds) =>
        !string.IsNullOrEmpty(_lastCopiedBlockKey) &&
        currentTimeSeconds < _copiedFeedbackUntilSeconds &&
        string.Equals(_lastCopiedBlockKey, $"{sectionId}_{blockIndex}", StringComparison.Ordinal);

    public StudioGuidePanel(string? customGuideDirectory = null)
    {
        _guideDirectory = !string.IsNullOrWhiteSpace(customGuideDirectory)
            ? Path.GetFullPath(customGuideDirectory)
            : ResolveDefaultGuideDirectory();

        _syntaxPreviewContext = BuildSyntaxPreviewContext();
        ReloadSectionsIfChanged(force: true);
    }

    public void Open()
    {
        ReloadSectionsIfChanged(force: true);
        if (!_isOpen)
        {
            _isOpen = true;
            _openedThisFrame = true;
            if (!_hasInitializedPlacement)
                _applyPlacementNextFrame = true;
        }
    }

    public void Close()
    {
        _isOpen = false;
        _draggingHeader = false;
    }

    public void Toggle()
    {
        if (_isOpen)
            Close();
        else
            Open();
    }

    public void SetWindowBounds(float2 pos, float2 size)
    {
        _windowPos = pos;
        _windowSize = new float2(MathF.Max(460.0f, size.X), MathF.Max(260.0f, size.Y));
        _hasInitializedPlacement = true;
        _applyPlacementNextFrame = true;
    }

    public bool IsPointInsideOpenWindow(float2 point, float padding = 0.0f)
    {
        if (!_isOpen)
            return false;

        return point.X >= _windowPos.X - padding &&
               point.X <= _windowPos.X + _windowSize.X + padding &&
               point.Y >= _windowPos.Y - padding &&
               point.Y <= _windowPos.Y + _windowSize.Y + padding;
    }

    public void ReloadSectionsIfChanged(bool force = false)
    {
        long fp = ComputeDirectoryFingerprint(_guideDirectory);
        if (!force && fp == _lastDirectoryFingerprint && _sections.Count > 0)
            return;

        _lastDirectoryFingerprint = fp;
        string? previousSelectedId = (_selectedSectionIndex >= 0 && _selectedSectionIndex < _sections.Count)
            ? _sections[_selectedSectionIndex].Id
            : null;

        _sections.Clear();
        if (Directory.Exists(_guideDirectory))
        {
            string[] files = Directory.GetFiles(_guideDirectory, "*.md", SearchOption.TopDirectoryOnly);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            foreach (string filePath in files)
            {
                try
                {
                    string raw = File.ReadAllText(filePath);
                    var section = ParseMarkdownSection(filePath, raw);
                    _sections.Add(section);
                }
                catch
                {
                    // Skip unreadable file
                }
            }
        }

        if (_sections.Count == 0)
        {
            _selectedSectionIndex = 0;
            return;
        }

        if (previousSelectedId != null)
        {
            int idx = _sections.FindIndex(s => string.Equals(s.Id, previousSelectedId, StringComparison.OrdinalIgnoreCase));
            _selectedSectionIndex = idx >= 0 ? idx : 0;
        }
        else
        {
            _selectedSectionIndex = Math.Clamp(_selectedSectionIndex, 0, _sections.Count - 1);
        }
    }

    public void Draw(
        float2 displaySize,
        float topBarHeight,
        double currentTimeSeconds,
        float2 guideButtonMin,
        float2 guideButtonMax,
        Action<string>? onCopyToClipboard,
        Action<string>? onStatusMessage,
        Func<string, (bool Found, MuteGpuTexture Texture)>? tryGetEngineIcon = null)
    {
        if (!_isOpen)
        {
            _openedThisFrame = false;
            _draggingHeader = false;
            return;
        }

        if (currentTimeSeconds >= _nextHotReloadCheckTime)
        {
            _nextHotReloadCheckTime = currentTimeSeconds + HotReloadCheckIntervalSeconds;
            ReloadSectionsIfChanged(force: false);
        }

        float minW = MathF.Min(460.0f, MathF.Max(280.0f, displaySize.X - 20.0f));
        float minH = MathF.Min(260.0f, MathF.Max(180.0f, displaySize.Y - topBarHeight - 20.0f));
        float maxW = MathF.Max(minW, displaySize.X - 16.0f);
        float maxH = MathF.Max(minH, displaySize.Y - topBarHeight - 12.0f);

        if (!_hasInitializedPlacement)
        {
            float defaultW = Math.Clamp(760.0f, minW, maxW);
            float defaultH = Math.Clamp(490.0f, minH, maxH);
            float anchorX = guideButtonMax.X > guideButtonMin.X
                ? Math.Clamp(guideButtonMax.X - defaultW, 8.0f, MathF.Max(8.0f, displaySize.X - defaultW - 8.0f))
                : MathF.Max(8.0f, displaySize.X - defaultW - 12.0f);
            float anchorY = topBarHeight + 4.0f;

            _windowPos = new float2(MathF.Round(anchorX), MathF.Round(anchorY));
            _windowSize = new float2(MathF.Round(defaultW), MathF.Round(defaultH));
            _hasInitializedPlacement = true;
            _applyPlacementNextFrame = true;
        }

        var io = ImGui.GetIO();
        float2 mp = io.MousePos;

        // Auto-close when unpinned and clicking outside the Guide popover (ignoring the toolbar Guide button itself)
        if (!_openedThisFrame &&
            !_isPinned &&
            !_draggingHeader &&
            (ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsMouseClicked(ImGuiMouseButton.Right)))
        {
            bool insideGuide = IsPointInsideOpenWindow(mp, padding: 6.0f);
            bool insideToolbarBtn = mp.X >= guideButtonMin.X && mp.X <= guideButtonMax.X &&
                                    mp.Y >= guideButtonMin.Y && mp.Y <= guideButtonMax.Y;
            if (!insideGuide && !insideToolbarBtn)
            {
                Close();
                return;
            }
        }

        if (_applyPlacementNextFrame)
        {
            ImGui.SetNextWindowPos(_windowPos, ImGuiCond.Always);
            ImGui.SetNextWindowSize(_windowSize, ImGuiCond.Always);
            _applyPlacementNextFrame = false;
        }

        ImGui.SetNextWindowSizeConstraints(new float2(minW, minH), new float2(maxW, maxH));

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(10.0f, 8.0f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 6.0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1.0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new float4(0.11f, 0.12f, 0.145f, 0.985f));
        ImGui.PushStyleColor(ImGuiCol.Border, new float4(0.28f, 0.33f, 0.42f, 0.95f));

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings;
        bool open = ImGui.Begin("Studio Guide##MuteStudioGuidePopover", flags);

        if (open)
        {
            _windowPos = ImGui.GetWindowPos();
            _windowSize = ImGui.GetWindowSize();

            DrawGuideHeaderBar(io, tryGetEngineIcon);
            ImGui.Separator();

            DrawGuideSplitBody(currentTimeSeconds, onCopyToClipboard, onStatusMessage, tryGetEngineIcon);
        }
        ImGui.End();

        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(3);

        _openedThisFrame = false;
    }

    private void DrawGuideHeaderBar(
        ImGuiIOPtr io,
        Func<string, (bool Found, MuteGpuTexture Texture)>? tryGetEngineIcon)
    {
        float availW = ImGui.GetContentRegionAvail().X;
        const float iconSize = 14.0f;
        const float iconGap = 5.0f;
        string pinLabel = _isPinned ? "Pinned" : "Pin";
        string pinIconFile = _isPinned ? "icon_pinned.webp" : "icon_pin.webp";

        var (foundSearchIcon, searchTex) = tryGetEngineIcon?.Invoke("icon_search.webp") ?? (false, default);
        var (foundPinIcon, pinTex) = tryGetEngineIcon?.Invoke(pinIconFile) ?? (false, default);

        float searchIconLeadW = foundSearchIcon ? (iconSize + 5.0f) : 0.0f;
        float pinBtnW = ImGui.CalcTextSize(pinLabel).X + 18.0f + (foundPinIcon ? (iconSize + iconGap) : 0.0f);
        float closeBtnW = ImGui.CalcTextSize("X"u8).X + 16.0f;
        float filterW = Math.Clamp(availW * 0.32f, 115.0f, 220.0f);
        float rightControlsW = searchIconLeadW + filterW + 6.0f + pinBtnW + 4.0f + closeBtnW;
        float titleDragW = MathF.Max(80.0f, availW - rightControlsW - 8.0f);

        float2 headerStart = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##GuideHeaderDragZone"u8, new float2(titleDragW, 24.0f));
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 1.0f))
        {
            _draggingHeader = true;
            _windowPos += io.MouseDelta;
            _applyPlacementNextFrame = true;
        }
        else if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            _draggingHeader = false;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        }

        var dl = ImGui.GetWindowDrawList();
        dl.AddText(
            new float2(headerStart.X + 2.0f, headerStart.Y + 3.0f),
            MuteStudioTheme.PackCol(232, 238, 248, 255),
            "Mute Studio Guide");
        float titleTextW = ImGui.CalcTextSize("Mute Studio Guide"u8).X;
        if (titleDragW > titleTextW + 76.0f)
        {
            dl.AddText(
                new float2(headerStart.X + titleTextW + 10.0f, headerStart.Y + 3.0f),
                MuteStudioTheme.PackCol(135, 145, 162, 255),
                "(F1)");
        }

        ImGui.SameLine(0.0f, 6.0f);
        if (foundSearchIcon)
        {
            float2 curScreen = ImGui.GetCursorScreenPos();
            float frameH = ImGui.GetFrameHeight();
            float iconY = MathF.Round(curScreen.Y + (frameH - iconSize) * 0.5f);
            dl.AddImage(
                searchTex.TextureRef,
                new float2(curScreen.X, iconY),
                new float2(curScreen.X + iconSize, iconY + iconSize),
                new float2(0.0f, 0.0f),
                new float2(1.0f, 1.0f),
                MuteStudioTheme.PackCol(185, 198, 218, 235));
            ImGui.Dummy(new float2(iconSize, frameH));
            ImGui.SameLine(0.0f, 5.0f);
        }

        if (!ImGui.IsAnyItemActive() && _filterImBuffer.ToString() != _filterQuery)
        {
            _filterImBuffer.Value16 = _filterQuery;
        }

        ImGui.SetNextItemWidth(filterW);
        if (ImGui.InputTextWithHint("##GuideSectionFilter"u8, "Filter guide..."u8, _filterImBuffer))
        {
            _filterQuery = _filterImBuffer.ToString();
        }

        ImGui.SameLine(0.0f, 6.0f);
        float pinBtnH = ImGui.GetFrameHeight();
        bool pinClicked = ImGui.InvisibleButton("##GuidePinToggleBtn"u8, new float2(pinBtnW, pinBtnH));
        bool pinHovered = ImGui.IsItemHovered();
        bool pinActive = ImGui.IsItemActive();
        if (pinClicked)
        {
            _isPinned = !_isPinned;
        }
        _lastPinBtnMin = ImGui.GetItemRectMin();
        _lastPinBtnMax = ImGui.GetItemRectMax();

        var style = ImGui.GetStyle();
        float4 pinBg;
        if (_isPinned)
        {
            pinBg = pinActive
                ? new float4(0.15f, 0.38f, 0.60f, 1.0f)
                : (pinHovered ? new float4(0.24f, 0.52f, 0.78f, 1.0f) : new float4(0.18f, 0.44f, 0.68f, 1.0f));
        }
        else
        {
            var colKind = pinActive ? ImGuiCol.ButtonActive : (pinHovered ? ImGuiCol.ButtonHovered : ImGuiCol.Button);
            pinBg = style.Colors[(int)colKind];
        }

        float pinRounding = MathF.Max(3.0f, style.FrameRounding);
        dl.AddRectFilled(_lastPinBtnMin, _lastPinBtnMax, ImGui.ColorConvertFloat4ToU32(pinBg), pinRounding);
        if (_isPinned)
        {
            dl.AddRect(_lastPinBtnMin, _lastPinBtnMax, MuteStudioTheme.PackCol(92, 168, 238, 225), pinRounding);
        }

        float2 pinTextSz = ImGui.CalcTextSize(pinLabel);
        float totalPinContentW = (foundPinIcon ? (iconSize + iconGap) : 0.0f) + pinTextSz.X;
        float pinContentX = MathF.Round(_lastPinBtnMin.X + (pinBtnW - totalPinContentW) * 0.5f);
        float pinCenterY = (_lastPinBtnMin.Y + _lastPinBtnMax.Y) * 0.5f;

        if (foundPinIcon)
        {
            float2 pMin = new(pinContentX, MathF.Round(pinCenterY - iconSize * 0.5f));
            float2 pMax = new(pMin.X + iconSize, pMin.Y + iconSize);
            dl.AddImage(
                pinTex.TextureRef,
                pMin,
                pMax,
                new float2(0.0f, 0.0f),
                new float2(1.0f, 1.0f),
                MuteStudioTheme.PackCol(240, 246, 255, 255));
            pinContentX += iconSize + iconGap;
        }

        dl.AddText(
            new float2(pinContentX, MathF.Round(pinCenterY - pinTextSz.Y * 0.5f)),
            MuteStudioTheme.PackCol(238, 244, 255, 255),
            pinLabel);

        if (pinHovered)
        {
            ImGui.SetTooltip(_isPinned
                ? "Pinned: stays open while editing scripts"
                : "Pin window to keep it open while editing");
        }

        ImGui.SameLine(0.0f, 4.0f);
        if (ImGui.Button("X##GuideCloseBtn"u8))
        {
            Close();
        }
        _lastCloseBtnMin = ImGui.GetItemRectMin();
        _lastCloseBtnMax = ImGui.GetItemRectMax();
    }

    private void DrawGuideSplitBody(
        double currentTimeSeconds,
        Action<string>? onCopyToClipboard,
        Action<string>? onStatusMessage,
        Func<string, (bool Found, MuteGpuTexture Texture)>? tryGetEngineIcon)
    {
        float2 avail = ImGui.GetContentRegionAvail();
        float bodyH = MathF.Max(60.0f, avail.Y);
        float sidebarW = Math.Clamp(avail.X * 0.27f, 155.0f, 220.0f);

        if (_sections.Count == 0)
        {
            ImGui.TextDisabled($"No guide markdown files found in: {_guideDirectory}");
            return;
        }

        string trimmedFilter = _filterQuery.Trim();
        _matchingSectionIndices.Clear();
        for (int i = 0; i < _sections.Count; i++)
        {
            if (SectionMatchesFilter(_sections[i], trimmedFilter))
                _matchingSectionIndices.Add(i);
        }

        if (_matchingSectionIndices.Count > 0 && !_matchingSectionIndices.Contains(_selectedSectionIndex))
        {
            _selectedSectionIndex = _matchingSectionIndices[0];
        }

        // Left Sidebar: Sections List
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new float4(0.085f, 0.092f, 0.112f, 1.0f));
        if (ImGui.BeginChild("##GuideSidebarPane", new float2(sidebarW, bodyH), ImGuiChildFlags.Borders))
        {
            if (_matchingSectionIndices.Count == 0)
            {
                ImGui.TextDisabled("No matching sections."u8);
            }
            else
            {
                foreach (int secIdx in _matchingSectionIndices)
                {
                    var sec = _sections[secIdx];
                    bool selected = secIdx == _selectedSectionIndex;
                    if (selected)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Header, new float4(0.20f, 0.38f, 0.58f, 0.90f));
                        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, new float4(0.24f, 0.44f, 0.66f, 0.95f));
                    }

                    if (ImGui.Selectable($"{sec.Title}##GuideSec_{sec.Id}", selected))
                    {
                        _selectedSectionIndex = secIdx;
                    }

                    if (selected)
                    {
                        ImGui.PopStyleColor(2);
                    }
                }
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();

        ImGui.SameLine(0.0f, 8.0f);

        // Right Content Pane: Concise Markdown Reader
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new float4(0.105f, 0.112f, 0.132f, 1.0f));
        if (ImGui.BeginChild("##GuideContentPane", new float2(0.0f, bodyH), ImGuiChildFlags.Borders))
        {
            if (_matchingSectionIndices.Count == 0)
            {
                ImGui.TextDisabled($"No guide content matched \"{trimmedFilter}\".");
            }
            else
            {
                int safeIdx = Math.Clamp(_selectedSectionIndex, 0, _sections.Count - 1);
                DrawSectionMarkdown(_sections[safeIdx], currentTimeSeconds, onCopyToClipboard, onStatusMessage, tryGetEngineIcon);
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();
    }

    private void DrawSectionMarkdown(
        StudioGuideSection section,
        double currentTimeSeconds,
        Action<string>? onCopyToClipboard,
        Action<string>? onStatusMessage,
        Func<string, (bool Found, MuteGpuTexture Texture)>? tryGetEngineIcon)
    {
        var dl = ImGui.GetWindowDrawList();
        bool recordedFirstCopyBtn = false;

        // Section H1 Title
        ImGui.PushStyleColor(ImGuiCol.Text, new float4(0.94f, 0.96f, 1.0f, 1.0f));
        ImGui.Text(section.Title);
        ImGui.PopStyleColor();

        float2 lineStart = ImGui.GetCursorScreenPos();
        float contentW = MathF.Max(40.0f, ImGui.GetContentRegionAvail().X);
        dl.AddLine(
            lineStart,
            new float2(lineStart.X + contentW, lineStart.Y),
            MuteStudioTheme.PackCol(72, 130, 195, 190),
            1.5f);
        ImGui.Dummy(new float2(0.0f, 4.0f));

        for (int bIdx = 0; bIdx < section.Blocks.Count; bIdx++)
        {
            var block = section.Blocks[bIdx];
            switch (block.Kind)
            {
                case StudioGuideBlockKind.Subheading:
                    ImGui.Dummy(new float2(0.0f, 4.0f));
                    ImGui.PushStyleColor(ImGuiCol.Text, new float4(0.52f, 0.78f, 0.98f, 1.0f));
                    ImGui.Text(block.Text);
                    ImGui.PopStyleColor();
                    ImGui.Separator();
                    break;

                case StudioGuideBlockKind.Paragraph:
                    DrawRichInlineTokens(dl, block.InlineTokens, indentX: 0.0f, bullet: false);
                    ImGui.Dummy(new float2(0.0f, 2.0f));
                    break;

                case StudioGuideBlockKind.Bullet:
                    DrawRichInlineTokens(dl, block.InlineTokens, indentX: 14.0f, bullet: true);
                    break;

                case StudioGuideBlockKind.CodeBlock:
                    DrawFencedCodeBlock(
                        dl,
                        section.Id,
                        bIdx,
                        block,
                        currentTimeSeconds,
                        onCopyToClipboard,
                        onStatusMessage,
                        tryGetEngineIcon,
                        ref recordedFirstCopyBtn);
                    ImGui.Dummy(new float2(0.0f, 3.0f));
                    break;

                case StudioGuideBlockKind.Table:
                    DrawMarkdownTable(dl, section.Id, bIdx, block);
                    ImGui.Dummy(new float2(0.0f, 3.0f));
                    break;
            }
        }
    }

    private static void DrawRichInlineTokens(
        ImDrawListPtr dl,
        List<StudioGuideInlineToken> tokens,
        float indentX,
        bool bullet)
    {
        float availW = MathF.Max(60.0f, ImGui.GetContentRegionAvail().X);
        float2 origin = ImGui.GetCursorScreenPos();
        float lineH = ImGui.GetTextLineHeightWithSpacing();

        if (bullet)
        {
            float dotY = origin.Y + ImGui.GetTextLineHeight() * 0.5f;
            dl.AddCircleFilled(new float2(origin.X + 5.0f, dotY), 2.3f, MuteStudioTheme.PackCol(125, 190, 245, 255));
        }

        float startX = origin.X + indentX;
        float maxX = origin.X + availW;
        float curX = startX;
        float curY = origin.Y;
        float spaceW = ImGui.CalcTextSize(" "u8).X;

        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.IsSpace)
            {
                if (curX > startX && curX + spaceW <= maxX)
                    curX += spaceW;
                continue;
            }

            if (token.IsCode)
            {
                float2 sz = ImGui.CalcTextSize(token.Text);
                float chipW = sz.X + 8.0f;
                if (curX > startX && curX + chipW > maxX)
                {
                    curX = startX;
                    curY += lineH;
                }

                float2 chipMin = new(curX, curY);
                float2 chipMax = new(curX + chipW, curY + ImGui.GetTextLineHeight() + 2.0f);
                dl.AddRectFilled(chipMin, chipMax, MuteStudioTheme.PackCol(38, 44, 56, 255), 3.0f);
                dl.AddRect(chipMin, chipMax, MuteStudioTheme.PackCol(68, 78, 98, 220), 3.0f);
                dl.AddText(
                    new float2(curX + 4.0f, curY + 1.0f),
                    MuteStudioTheme.PackCol(135, 218, 250, 255),
                    token.Text);
                curX += chipW + 2.0f;
            }
            else
            {
                uint col = token.IsBold
                    ? MuteStudioTheme.PackCol(245, 248, 255, 255)
                    : MuteStudioTheme.PackCol(212, 218, 228, 255);

                float wordW = ImGui.CalcTextSize(token.Text).X;
                if (curX > startX && curX + wordW > maxX)
                {
                    curX = startX;
                    curY += lineH;
                }

                dl.AddText(new float2(curX, curY), col, token.Text);
                curX += wordW;
            }
        }

        float totalH = (curY - origin.Y) + lineH;
        ImGui.Dummy(new float2(availW, totalH));
    }

    private void DrawFencedCodeBlock(
        ImDrawListPtr dl,
        string sectionId,
        int blockIndex,
        StudioGuideBlock block,
        double currentTimeSeconds,
        Action<string>? onCopyToClipboard,
        Action<string>? onStatusMessage,
        Func<string, (bool Found, MuteGpuTexture Texture)>? tryGetEngineIcon,
        ref bool recordedFirstCopyBtn)
    {
        float availW = MathF.Max(80.0f, ImGui.GetContentRegionAvail().X);
        float lineH = ImGui.GetTextLineHeight() + 3.0f;
        const float padX = 10.0f;
        const float padY = 8.0f;
        int lineCount = Math.Max(1, block.DisplayCodeLines.Count);
        float boxH = padY * 2.0f + lineCount * lineH;

        float2 boxMin = ImGui.GetCursorScreenPos();
        float2 boxMax = new(boxMin.X + availW, boxMin.Y + boxH);

        dl.AddRectFilled(boxMin, boxMax, MuteStudioTheme.PackCol(18, 20, 25, 255), 4.0f);
        dl.AddRect(boxMin, boxMax, MuteStudioTheme.PackCol(55, 62, 76, 255), 4.0f);

        bool isMscript = block.TokenizedCodeLines.Count == block.DisplayCodeLines.Count &&
                         (string.IsNullOrEmpty(block.Language) ||
                          string.Equals(block.Language, "mscript", StringComparison.OrdinalIgnoreCase));

        string blockKey = $"{sectionId}_{blockIndex}";
        bool isCopiedActive = IsBlockShowingCopiedFeedback(sectionId, blockIndex, currentTimeSeconds);
        string copyLabel = isCopiedActive ? "Copied" : "Copy";
        string copyIconFile = isCopiedActive ? "icon_copied.webp" : "icon_copy.webp";
        var (foundCopyIcon, copyTex) = tryGetEngineIcon?.Invoke(copyIconFile) ?? (false, default);

        const float copyIconSize = 13.0f;
        const float copyIconGap = 4.0f;
        float2 copyTextSz = ImGui.CalcTextSize(copyLabel);
        float copyBtnW = (foundCopyIcon ? (copyIconSize + copyIconGap) : 0.0f) + copyTextSz.X + 12.0f;
        float copyBtnH = ImGui.GetTextLineHeight() + 4.0f;

        dl.PushClipRect(boxMin, new float2(boxMax.X - copyBtnW - 8.0f, boxMax.Y), true);

        for (int lineIdx = 0; lineIdx < block.DisplayCodeLines.Count; lineIdx++)
        {
            string displayLine = block.DisplayCodeLines[lineIdx];
            float y = boxMin.Y + padY + lineIdx * lineH;

            if (isMscript)
            {
                var tokens = block.TokenizedCodeLines[lineIdx];
                float x = boxMin.X + padX;
                for (int t = 0; t < tokens.Count; t++)
                {
                    var tok = tokens[t];
                    if (tok.Kind == MuteTokenKind.Whitespace)
                    {
                        x += ImGui.CalcTextSize(tok.Text).X;
                        continue;
                    }

                    uint tokColor = MuteStudioTheme.GetColorForToken(tok, _syntaxPreviewContext);
                    dl.AddText(new float2(x, y), tokColor, tok.Text);
                    x += ImGui.CalcTextSize(tok.Text).X;
                }
            }
            else
            {
                uint lineCol = displayLine.AsSpan().TrimStart().StartsWith("#", StringComparison.Ordinal)
                    ? MuteStudioTheme.PackCol(110, 155, 100, 255)
                    : MuteStudioTheme.PackCol(210, 218, 230, 255);
                dl.AddText(new float2(boxMin.X + padX, y), lineCol, displayLine);
            }
        }

        dl.PopClipRect();

        // Top-right Copy button inside the code block
        ImGui.SetCursorScreenPos(new float2(boxMax.X - copyBtnW - 5.0f, boxMin.Y + 4.0f));
        bool copyClicked = ImGui.InvisibleButton($"##GuideCopy_{blockKey}", new float2(copyBtnW, copyBtnH));
        bool copyHovered = ImGui.IsItemHovered();
        bool copyActive = ImGui.IsItemActive();
        float2 cMin = ImGui.GetItemRectMin();
        float2 cMax = ImGui.GetItemRectMax();

        if (!recordedFirstCopyBtn)
        {
            _lastFirstCopyBtnMin = cMin;
            _lastFirstCopyBtnMax = cMax;
            recordedFirstCopyBtn = true;
        }

        if (copyClicked)
        {
            _lastCopiedBlockKey = blockKey;
            _copiedFeedbackUntilSeconds = currentTimeSeconds + CopyFeedbackDurationSeconds;
            onCopyToClipboard?.Invoke(block.JoinedCodeSnippet);
            onStatusMessage?.Invoke("Copied guide snippet to clipboard.");
            isCopiedActive = true;
        }

        var style = ImGui.GetStyle();
        float4 copyBg;
        if (isCopiedActive)
        {
            copyBg = copyActive
                ? new float4(0.14f, 0.44f, 0.28f, 1.0f)
                : (copyHovered ? new float4(0.20f, 0.56f, 0.36f, 1.0f) : new float4(0.16f, 0.48f, 0.31f, 0.96f));
        }
        else
        {
            var colKind = copyActive ? ImGuiCol.ButtonActive : (copyHovered ? ImGuiCol.ButtonHovered : ImGuiCol.Button);
            copyBg = style.Colors[(int)colKind];
        }

        float copyRounding = MathF.Max(3.0f, style.FrameRounding);
        dl.AddRectFilled(cMin, cMax, ImGui.ColorConvertFloat4ToU32(copyBg), copyRounding);
        if (isCopiedActive)
        {
            dl.AddRect(cMin, cMax, MuteStudioTheme.PackCol(85, 210, 140, 225), copyRounding);
        }

        float totalCopyInnerW = (foundCopyIcon ? (copyIconSize + copyIconGap) : 0.0f) + copyTextSz.X;
        float copyInnerX = MathF.Round(cMin.X + (copyBtnW - totalCopyInnerW) * 0.5f);
        float copyCenterY = (cMin.Y + cMax.Y) * 0.5f;

        if (foundCopyIcon)
        {
            float2 ciMin = new(copyInnerX, MathF.Round(copyCenterY - copyIconSize * 0.5f));
            float2 ciMax = new(ciMin.X + copyIconSize, ciMin.Y + copyIconSize);
            dl.AddImage(
                copyTex.TextureRef,
                ciMin,
                ciMax,
                new float2(0.0f, 0.0f),
                new float2(1.0f, 1.0f),
                MuteStudioTheme.PackCol(240, 248, 255, 255));
            copyInnerX += copyIconSize + copyIconGap;
        }

        dl.AddText(
            new float2(copyInnerX, MathF.Round(copyCenterY - copyTextSz.Y * 0.5f)),
            MuteStudioTheme.PackCol(238, 245, 255, 255),
            copyLabel);

        if (copyHovered)
        {
            ImGui.SetTooltip(isCopiedActive ? "Copied to clipboard!"u8 : "Copy code snippet to clipboard"u8);
        }

        ImGui.SetCursorScreenPos(new float2(boxMin.X, boxMax.Y));
        ImGui.Dummy(new float2(availW, 1.0f));
    }

    private static readonly List<StudioGuideInlineToken> EmptyInlineTokens = new();

    private static void DrawMarkdownTable(
        ImDrawListPtr dl,
        string sectionId,
        int blockIndex,
        StudioGuideBlock block)
    {
        if (block.TableRows.Count == 0)
            return;

        int colCount = 0;
        foreach (var row in block.TableRows)
            colCount = Math.Max(colCount, row.Length);

        if (colCount <= 0)
            return;

        var tableFlags = ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.BordersOuter |
                         ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp;

        if (ImGui.BeginTable($"##GuideTbl_{sectionId}_{blockIndex}", colCount, tableFlags))
        {
            for (int c = 0; c < colCount; c++)
            {
                float weight = c == 0 ? 0.38f : (0.62f / Math.Max(1, colCount - 1));
                string hdr = c < block.TableRows[0].Length ? block.TableRows[0][c] : string.Empty;
                ImGui.TableSetupColumn(hdr, ImGuiTableColumnFlags.WidthStretch, weight);
            }

            ImGui.TableHeadersRow();

            for (int r = 1; r < block.TableRows.Count; r++)
            {
                ImGui.TableNextRow();
                var rowTokens = r < block.TableRowTokens.Count ? block.TableRowTokens[r] : [];
                for (int c = 0; c < colCount; c++)
                {
                    ImGui.TableSetColumnIndex(c);
                    var cellTokens = c < rowTokens.Length ? rowTokens[c] : EmptyInlineTokens;
                    DrawRichInlineTokens(dl, cellTokens, indentX: 0.0f, bullet: false);
                }
            }

            ImGui.EndTable();
        }
    }

    private static bool SectionMatchesFilter(StudioGuideSection section, string filter)
    {
        if (string.IsNullOrEmpty(filter))
            return true;

        return section.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               section.RawMarkdown.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private static List<StudioGuideInlineToken> TokenizeInlineMarkdown(string line)
    {
        var list = new List<StudioGuideInlineToken>();
        if (string.IsNullOrEmpty(line))
            return list;

        int i = 0;
        int n = line.Length;
        var plain = new StringBuilder();

        void AppendWordTokens(string segment, bool isBold)
        {
            int idx = 0;
            int len = segment.Length;
            while (idx < len)
            {
                if (segment[idx] == ' ')
                {
                    list.Add(new StudioGuideInlineToken(" ", IsCode: false, IsBold: isBold, IsSpace: true));
                    idx++;
                    continue;
                }

                int wordStart = idx;
                while (idx < len && segment[idx] != ' ')
                    idx++;

                list.Add(new StudioGuideInlineToken(segment[wordStart..idx], IsCode: false, IsBold: isBold, IsSpace: false));
            }
        }

        void FlushPlain()
        {
            if (plain.Length > 0)
            {
                AppendWordTokens(plain.ToString(), isBold: false);
                plain.Clear();
            }
        }

        while (i < n)
        {
            if (line[i] == '`')
            {
                int close = line.IndexOf('`', i + 1);
                if (close > i)
                {
                    FlushPlain();
                    list.Add(new StudioGuideInlineToken(line[(i + 1)..close], IsCode: true, IsBold: false, IsSpace: false));
                    i = close + 1;
                    continue;
                }
            }

            if (i + 1 < n && line[i] == '*' && line[i + 1] == '*')
            {
                int close = line.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (close > i + 1)
                {
                    FlushPlain();
                    AppendWordTokens(line[(i + 2)..close], isBold: true);
                    i = close + 2;
                    continue;
                }
            }

            plain.Append(line[i]);
            i++;
        }

        FlushPlain();
        return list;
    }

    public static StudioGuideSection ParseMarkdownSection(string filePath, string rawMarkdown)
    {
        string id = Path.GetFileNameWithoutExtension(filePath);
        string title = HumanizeSectionId(id);
        var blocks = new List<StudioGuideBlock>();

        string normalized = rawMarkdown.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');

        int i = 0;
        bool consumedMainTitle = false;

        while (i < lines.Length)
        {
            string line = lines[i];
            string trimmed = line.Trim();

            if (trimmed.Length == 0)
            {
                i++;
                continue;
            }

            // Fenced code block ```lang
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                string lang = trimmed[3..].Trim();
                bool isMscript = string.IsNullOrEmpty(lang) ||
                                 string.Equals(lang, "mscript", StringComparison.OrdinalIgnoreCase);
                i++;
                var codeLines = new List<string>();
                var displayCodeLines = new List<string>();
                var tokenizedCodeLines = new List<List<MuteToken>>();
                while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    string rawCodeLine = lines[i];
                    string displayLine = rawCodeLine.Replace("\t", "  ");
                    codeLines.Add(rawCodeLine);
                    displayCodeLines.Add(displayLine);
                    if (isMscript)
                    {
                        tokenizedCodeLines.Add(MuteLexer.TokenizeLine(displayLine, codeLines.Count - 1));
                    }
                    i++;
                }
                if (i < lines.Length)
                    i++; // closing ```

                blocks.Add(new StudioGuideBlock
                {
                    Kind = StudioGuideBlockKind.CodeBlock,
                    Language = lang,
                    CodeLines = codeLines,
                    DisplayCodeLines = displayCodeLines,
                    TokenizedCodeLines = tokenizedCodeLines,
                    JoinedCodeSnippet = string.Join("\n", codeLines)
                });
                continue;
            }

            // Markdown Heading
            if (trimmed.StartsWith("# ", StringComparison.Ordinal) && !consumedMainTitle)
            {
                title = trimmed[2..].Trim();
                consumedMainTitle = true;
                i++;
                continue;
            }

            if (trimmed.StartsWith("## ", StringComparison.Ordinal))
            {
                blocks.Add(new StudioGuideBlock
                {
                    Kind = StudioGuideBlockKind.Subheading,
                    Text = trimmed[3..].Trim()
                });
                i++;
                continue;
            }

            if (trimmed.StartsWith("### ", StringComparison.Ordinal))
            {
                blocks.Add(new StudioGuideBlock
                {
                    Kind = StudioGuideBlockKind.Subheading,
                    Text = trimmed[4..].Trim()
                });
                i++;
                continue;
            }

            // Markdown Table (must be at least 2 characters, e.g. "||" or "| a |")
            if (trimmed.Length >= 2 && trimmed.StartsWith('|') && trimmed.EndsWith('|'))
            {
                var tableRows = new List<string[]>();
                var tableRowTokens = new List<List<StudioGuideInlineToken>[]>();
                while (i < lines.Length)
                {
                    string tLine = lines[i].Trim();
                    if (tLine.Length < 2 || !tLine.StartsWith('|') || !tLine.EndsWith('|'))
                        break;

                    if (!IsTableSeparatorRow(tLine))
                    {
                        string[] cells = SplitMarkdownTableRow(tLine);
                        var cellTokens = new List<StudioGuideInlineToken>[cells.Length];
                        for (int c = 0; c < cells.Length; c++)
                        {
                            cellTokens[c] = TokenizeInlineMarkdown(cells[c]);
                        }
                        tableRows.Add(cells);
                        tableRowTokens.Add(cellTokens);
                    }
                    i++;
                }

                if (tableRows.Count > 0)
                {
                    blocks.Add(new StudioGuideBlock
                    {
                        Kind = StudioGuideBlockKind.Table,
                        TableRows = tableRows,
                        TableRowTokens = tableRowTokens
                    });
                }
                continue;
            }

            // Bullet item
            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                string bulletText = trimmed[2..].Trim();
                blocks.Add(new StudioGuideBlock
                {
                    Kind = StudioGuideBlockKind.Bullet,
                    Text = bulletText,
                    InlineTokens = TokenizeInlineMarkdown(bulletText)
                });
                i++;
                continue;
            }

            // Paragraph
            blocks.Add(new StudioGuideBlock
            {
                Kind = StudioGuideBlockKind.Paragraph,
                Text = trimmed,
                InlineTokens = TokenizeInlineMarkdown(trimmed)
            });
            i++;
        }

        return new StudioGuideSection
        {
            Id = id,
            FilePath = filePath,
            Title = title,
            RawMarkdown = rawMarkdown,
            Blocks = blocks
        };
    }

    private static bool IsTableSeparatorRow(string trimmedRow)
    {
        for (int i = 0; i < trimmedRow.Length; i++)
        {
            char c = trimmedRow[i];
            if (c is not '|' and not '-' and not ':' and not ' ' and not '\t')
                return false;
        }
        return trimmedRow.Contains('-');
    }

    private static string[] SplitMarkdownTableRow(string trimmedRow)
    {
        if (trimmedRow.Length < 2)
            return [];

        string inner = trimmedRow[1..^1];
        var cells = new List<string>();
        var current = new StringBuilder();

        for (int i = 0; i < inner.Length; i++)
        {
            if (inner[i] == '\\' && i + 1 < inner.Length && inner[i + 1] == '|')
            {
                current.Append('|');
                i++;
                continue;
            }

            if (inner[i] == '|')
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }

            current.Append(inner[i]);
        }

        cells.Add(current.ToString().Trim());
        return cells.ToArray();
    }

    private static string HumanizeSectionId(string id)
    {
        int dash = id.IndexOf('-');
        if (dash > 0 && int.TryParse(id[..dash], out _))
            id = id[(dash + 1)..];

        return id.Replace('-', ' ').Replace('_', ' ');
    }

    private static MuteParsedScript BuildSyntaxPreviewContext()
    {
        return MuteParser.Parse(
        [
            "global char mute = \"Mute\"",
            "global char unknown = \"???\"",
            "global char user = \"Anon\"",
            "char mina = \"Mina\"",
            "char stranger = \"Stranger\"",
            "score = 0",
            "attempts = 0",
            "escape = \"\"",
            "decision = \"\"",
            "greeting = \"\"",
            "ready = true",
            "has_key = true",
            "failed = false",
            "x = \"\""
        ], "guide_preview.mscript");
    }

    private static long ComputeDirectoryFingerprint(string dirPath)
    {
        if (!Directory.Exists(dirPath))
            return 0;

        long hash = 17;
        try
        {
            string[] files = Directory.GetFiles(dirPath, "*.md", SearchOption.TopDirectoryOnly);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string f in files)
            {
                var info = new FileInfo(f);
                hash = unchecked(hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(info.Name));
                hash = unchecked(hash * 31 + info.Length);
                hash = unchecked(hash * 31 + info.LastWriteTimeUtc.Ticks);
            }
        }
        catch
        {
            return 0;
        }
        return hash;
    }

    private static string ResolveDefaultGuideDirectory()
    {
        string baseGuide = Path.Combine(AppContext.BaseDirectory, "docs", "guide");
        if (Directory.Exists(baseGuide))
            return baseGuide;

        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            string candidate = Path.Combine(dir, "docs", "guide");
            if (Directory.Exists(candidate))
                return candidate;

            dir = Directory.GetParent(dir)?.FullName;
        }

        return Path.Combine(Environment.CurrentDirectory, "docs", "guide");
    }
}
