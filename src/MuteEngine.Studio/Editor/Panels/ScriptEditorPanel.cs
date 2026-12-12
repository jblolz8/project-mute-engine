using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Runtime.Rendering;

namespace MuteEngine.Studio.Editor.Panels;

public readonly record struct EditorVisualRow(
    int LogicalLine,
    int StartCol,
    int EndCol,
    bool IsFirstSubRow,
    bool IsLastSubRow,
    int WrapIndentVisualCols = 0,
    int IndentLevel = 0);

public readonly record struct EditorColorSwatchHitRegion(
    int Line,
    int TagStartCol,
    int TagLength,
    int ArgStartCol,
    int ArgLength,
    uint PackedAbgr,
    float2 RectMin,
    float2 RectMax);

public sealed class ScriptEditorPanel
{
    public const int EditorTabSize = MuteScriptFormatter.TabSpaceWidth;

    private float2 _editorContentScreenOrigin;
    private float _editorLineHeight = 18.0f;
    private float _editorCharWidth = 7.0f;
    private float _editorGutterWidth = 44.0f;
    private int _lastWrapCols = 80;

    private readonly List<EditorVisualRow> _visualRows = new();
    private readonly List<int> _lineIndentLevelsScratch = new();
    private OpenScriptTab? _lastRebuiltTab;
    private int _lastRebuiltRevision = -1;
    private bool _lastRebuiltWordWrap;
    private int _lastRebuiltWrapCols = -1;
    private int _lastRebuiltLinesCount = -1;
    private string? _lastRebuiltFirstLine;
    private string? _lastRebuiltLastLine;
    private int _cachedMaxCols = 1;

    private readonly Dictionary<int, MuteDiagnostic> _diagByLine = new();
    private MuteParsedScript? _lastDiagParsed;
    private string _lastDiagTabPath = string.Empty;
    private readonly List<MuteInlineTagSpan> _inlineTagSpansScratch = new();

    private readonly List<MuteCompletionItem> _completions = new();
    private int _selectedCompletionIndex;
    private bool _completionDismissed;
    private bool _manualCompletionRequested;
    private string _lastCompletionSignature = string.Empty;
    private float2 _lastPopupMin;
    private float2 _lastPopupMax;

    private readonly List<(int Line, int StartCol, int Length)> _findMatches = new();
    private string _findQuery = string.Empty;
    private int _currentFindMatchIndex = -1;
    private OpenScriptTab? _lastFindTab;
    private int _lastFindRevision = -1;
    private string _lastFindQuery = string.Empty;
    private int _lastFindLinesCount = -1;
    private float2 _lastFindBarMin;
    private float2 _lastFindBarMax;

    private string _lastTrackedTabPath = string.Empty;
    private int _lastTrackedCursorLine = -1;
    private int _lastTrackedCursorCol = -1;
    private int _lastTrackedLineCount = -1;
    private bool _scrollToCursorRequested;
    private bool _isMouseSelecting;
    private bool _isMouseGutterSelecting;
    private int _mouseDragStartLine = -1;
    private int _mouseDragStartCol = -1;
    private int _gutterAnchorLine = -1;
    private double _lastDoubleClickTime = -10.0;
    private int _lastDoubleClickLine = -1;
    private bool _openContextPopupNextFrame;

    private readonly List<EditorColorSwatchHitRegion> _visibleColorSwatches = new();
    private bool _openColorPickerPopupNextFrame;
    private float2 _colorPickerPopupAnchorPos;
    private string _colorPickerTabPath = string.Empty;
    private int _colorPickerLine = -1;
    private int _colorPickerTagOpenCol = -1;
    private int _colorPickerArgStartCol = -1;
    private int _colorPickerArgLength;
    private int _colorPickerExpectedRevision = -1;
    private float4 _colorPickerRgba = new(1.0f, 0.333f, 0.467f, 1.0f);
    private bool _colorPickerUndoRecordedForSession;

    public float LastScrollX { get; private set; }
    public float LastScrollY { get; private set; }
    public float LastScrollMaxX { get; private set; }
    public float LastScrollMaxY { get; private set; }
    public float2 LastCaretScreenPos { get; private set; }
    public IReadOnlyList<EditorVisualRow> LastVisualRows => _visualRows;
    public IReadOnlyList<EditorColorSwatchHitRegion> VisibleColorSwatches => _visibleColorSwatches;
    public bool IsColorPickerPopupOpen { get; private set; }

    public bool IsMouseSelecting => _isMouseSelecting || _isMouseGutterSelecting;
    public float ZoomScale { get; private set; } = 1.0f;
    public string ActiveHighlightWord { get; private set; } = string.Empty;
    public (int Line, int OpenCol, int CloseCol)? ActiveDelimiterMatch { get; private set; }

    public bool IsFindBarOpen { get; private set; }
    public bool IsFindBarFocused { get; set; }
    public string FindQuery => _findQuery;
    public IReadOnlyList<(int Line, int StartCol, int Length)> FindMatches => _findMatches;
    public int CurrentFindMatchIndex => _currentFindMatchIndex;

    public bool IsCompletionPopupOpen => _completions.Count > 0 && !_completionDismissed;
    public IReadOnlyList<MuteCompletionItem> ActiveCompletions => IsCompletionPopupOpen ? _completions : [];
    public int SelectedCompletionIndex => _selectedCompletionIndex;

    public void RequestScrollToCursor()
    {
        _scrollToCursorRequested = true;
    }

    public void AdjustZoom(float delta)
    {
        ZoomScale = MathF.Round(Math.Clamp(ZoomScale + delta, 0.75f, 2.0f) * 20.0f) / 20.0f;
    }

    public void ResetZoom()
    {
        ZoomScale = 1.0f;
    }

    public void OpenFindBar(OpenScriptTab? tab)
    {
        IsFindBarOpen = true;
        IsFindBarFocused = true;
        DismissCompletionPopup();

        if (tab != null && tab.HasSelection)
        {
            var (sLine, sCol, eLine, eCol) = tab.GetOrderedSelection();
            if (sLine == eLine && eCol > sCol && (eCol - sCol) <= 64)
            {
                _findQuery = tab.Lines[sLine].Substring(sCol, eCol - sCol);
            }
        }

        RebuildFindMatches(tab, jumpToNearest: false);
    }

    public void CloseFindBar()
    {
        IsFindBarOpen = false;
        IsFindBarFocused = false;
        _findMatches.Clear();
        _currentFindMatchIndex = -1;
        _lastFindBarMin = default;
        _lastFindBarMax = default;
    }

    public void SetFindQuery(OpenScriptTab? tab, string query, bool jumpToNearest = true)
    {
        _findQuery = query ?? string.Empty;
        RebuildFindMatches(tab, jumpToNearest);
    }

    public void BackspaceFindQuery(OpenScriptTab? tab, bool clearAll = false)
    {
        if (string.IsNullOrEmpty(_findQuery))
            return;

        _findQuery = clearAll ? string.Empty : _findQuery[..^1];
        RebuildFindMatches(tab, jumpToNearest: true);
    }

    public bool FindNext(OpenScriptTab? tab, bool forward = true)
    {
        if (tab == null)
            return false;

        EnsureFindMatchesUpToDate(tab);
        if (_findMatches.Count == 0)
            return false;

        if (_currentFindMatchIndex < 0 || _currentFindMatchIndex >= _findMatches.Count)
        {
            _currentFindMatchIndex = FindNearestMatchIndex(tab.CursorLine, tab.CursorCol, forward);
        }
        else
        {
            int n = _findMatches.Count;
            _currentFindMatchIndex = ((_currentFindMatchIndex + (forward ? 1 : -1)) % n + n) % n;
        }

        var match = _findMatches[_currentFindMatchIndex];
        tab.SelectionAnchorLine = match.Line;
        tab.SelectionAnchorCol = match.StartCol;
        tab.CursorLine = match.Line;
        tab.CursorCol = match.StartCol + match.Length;
        RequestScrollToCursor();
        return true;
    }

    private void EnsureFindMatchesUpToDate(OpenScriptTab tab)
    {
        if (!ReferenceEquals(_lastFindTab, tab) ||
            _lastFindRevision != tab.Revision ||
            !string.Equals(_lastFindQuery, _findQuery, StringComparison.Ordinal) ||
            _lastFindLinesCount != tab.Lines.Count)
        {
            RebuildFindMatches(tab, jumpToNearest: false);
        }
    }

    private void RebuildFindMatches(OpenScriptTab? tab, bool jumpToNearest)
    {
        _lastFindTab = tab;
        _lastFindRevision = tab?.Revision ?? -1;
        _lastFindQuery = _findQuery;
        _lastFindLinesCount = tab?.Lines.Count ?? -1;

        _findMatches.Clear();
        if (tab == null || string.IsNullOrEmpty(_findQuery))
        {
            _currentFindMatchIndex = -1;
            return;
        }

        int qLen = _findQuery.Length;
        for (int lineIdx = 0; lineIdx < tab.Lines.Count; lineIdx++)
        {
            string line = tab.Lines[lineIdx] ?? string.Empty;
            int searchFrom = 0;
            while (searchFrom <= line.Length - qLen)
            {
                int found = line.IndexOf(_findQuery, searchFrom, StringComparison.OrdinalIgnoreCase);
                if (found < 0)
                    break;

                _findMatches.Add((lineIdx, found, qLen));
                searchFrom = found + Math.Max(1, qLen);
            }
        }

        if (_findMatches.Count == 0)
        {
            _currentFindMatchIndex = -1;
            return;
        }

        if (jumpToNearest)
        {
            int startLine = tab.HasSelection ? tab.GetOrderedSelection().StartLine : tab.CursorLine;
            int startCol = tab.HasSelection ? tab.GetOrderedSelection().StartCol : tab.CursorCol;
            _currentFindMatchIndex = FindNearestMatchIndex(startLine, startCol, forward: true);
            var match = _findMatches[_currentFindMatchIndex];
            tab.SelectionAnchorLine = match.Line;
            tab.SelectionAnchorCol = match.StartCol;
            tab.CursorLine = match.Line;
            tab.CursorCol = match.StartCol + match.Length;
            RequestScrollToCursor();
        }
        else
        {
            _currentFindMatchIndex = Math.Clamp(_currentFindMatchIndex, 0, _findMatches.Count - 1);
        }
    }

    private int FindNearestMatchIndex(int line, int col, bool forward)
    {
        if (_findMatches.Count == 0)
            return -1;

        if (forward)
        {
            for (int i = 0; i < _findMatches.Count; i++)
            {
                var m = _findMatches[i];
                if (m.Line > line || (m.Line == line && m.StartCol >= col))
                    return i;
            }
            return 0;
        }
        else
        {
            for (int i = _findMatches.Count - 1; i >= 0; i--)
            {
                var m = _findMatches[i];
                if (m.Line < line || (m.Line == line && m.StartCol <= col))
                    return i;
            }
            return _findMatches.Count - 1;
        }
    }

    public void DismissCompletionPopup()
    {
        _completionDismissed = true;
        _manualCompletionRequested = false;
        _completions.Clear();
        _selectedCompletionIndex = 0;
    }

    public void MoveCompletionSelection(int delta)
    {
        if (_completions.Count == 0)
            return;

        int n = _completions.Count;
        _selectedCompletionIndex = ((_selectedCompletionIndex + delta) % n + n) % n;
    }

    public void RefreshCompletions(
        OpenScriptTab? tab,
        MuteProject project,
        bool quickSuggestions,
        bool forceManual = false,
        MuteProjectScriptIndex? scriptIndex = null)
    {
        if (tab == null || tab.DocumentKind != MuteDocumentKind.MuteScript)
        {
            _completions.Clear();
            _selectedCompletionIndex = 0;
            return;
        }

        tab.EnsureValidCursor();
        string curLineText = tab.Lines[tab.CursorLine] ?? string.Empty;
        string sig = $"{tab.FullPath}:{tab.CursorLine}:{tab.CursorCol}:{curLineText}";

        if (forceManual)
        {
            _manualCompletionRequested = true;
            _completionDismissed = false;
        }
        else if (!string.Equals(sig, _lastCompletionSignature, StringComparison.Ordinal))
        {
            _completionDismissed = false;
            _manualCompletionRequested = false;
        }

        _lastCompletionSignature = sig;

        if (_completionDismissed || tab.HasSelection || (!quickSuggestions && !_manualCompletionRequested))
        {
            _completions.Clear();
            _selectedCompletionIndex = 0;
            return;
        }

        var items = MuteCompletionProvider.GetCompletions(
            tab.Parsed,
            tab.Lines,
            tab.CursorLine,
            tab.CursorCol,
            project,
            isManualTrigger: _manualCompletionRequested,
            scriptIndex: scriptIndex);

        _completions.Clear();
        _completions.AddRange(items);
        _selectedCompletionIndex = _completions.Count > 0
            ? Math.Clamp(_selectedCompletionIndex, 0, _completions.Count - 1)
            : 0;
    }

    public bool AcceptSelectedCompletion(
        OpenScriptTab tab,
        MuteProject project,
        bool quickSuggestions,
        Action<OpenScriptTab> onTabEdited,
        MuteProjectScriptIndex? scriptIndex = null)
    {
        if (!IsCompletionPopupOpen || _selectedCompletionIndex < 0 || _selectedCompletionIndex >= _completions.Count)
            return false;

        var item = _completions[_selectedCompletionIndex];
        _selectedCompletionIndex = 0;
        _completionDismissed = false;
        _manualCompletionRequested = false;
        _lastCompletionSignature = string.Empty;

        tab.ApplyCompletion(item.ReplaceStartCol, item.ReplaceLength, item.InsertText);
        onTabEdited(tab);

        if (item.ChainsIntoTarget && quickSuggestions)
        {
            RefreshCompletions(tab, project, quickSuggestions: true, forceManual: false, scriptIndex: scriptIndex);
        }
        else
        {
            _completions.Clear();
            _completionDismissed = true;
        }

        RequestScrollToCursor();
        return true;
    }

    public bool MoveCursorVertical(OpenScriptTab tab, int direction, bool wordWrap, bool extendSelection = false)
    {
        tab.EnsureValidCursor();
        if (!wordWrap)
        {
            int targetLine = tab.CursorLine + (direction < 0 ? -1 : 1);
            if (targetLine < 0 || targetLine >= tab.Lines.Count)
            {
                if (!extendSelection)
                    tab.ClearSelection();
                return false;
            }

            if (extendSelection)
                tab.StartSelectionIfNone();
            else
                tab.ClearSelection();

            string srcLineText = tab.Lines[tab.CursorLine] ?? string.Empty;
            string dstLineText = tab.Lines[targetLine] ?? string.Empty;
            int desiredVisCol = GetVisualColumn(srcLineText, tab.CursorCol, 0);

            tab.CursorLine = targetLine;
            tab.CursorCol = MapVisualOffsetToLogicalCol(dstLineText, 0, dstLineText.Length, desiredVisCol);
            return true;
        }

        if (extendSelection)
            tab.StartSelectionIfNone();
        else
            tab.ClearSelection();

        EnsureVisualRowsUpToDate(tab, wordWrap: true, Math.Max(8, _lastWrapCols));
        if (_visualRows.Count == 0)
        {
            return direction < 0
                ? tab.MoveCursorUp(extendSelection)
                : tab.MoveCursorDown(extendSelection);
        }

        int curVisIdx = FindVisualRowForCursor(tab.CursorLine, tab.CursorCol);
        int targetVisIdx = curVisIdx + (direction < 0 ? -1 : 1);
        if (targetVisIdx < 0 || targetVisIdx >= _visualRows.Count)
            return false;

        var curRow = _visualRows[curVisIdx];
        var targetRow = _visualRows[targetVisIdx];
        string curLineStr = tab.Lines[curRow.LogicalLine] ?? string.Empty;
        string targetLineStr = tab.Lines[targetRow.LogicalLine] ?? string.Empty;
        int screenVisCol = curRow.WrapIndentVisualCols + GetVisualColumn(curLineStr, tab.CursorCol, curRow.StartCol);
        int targetVisCol = Math.Max(0, screenVisCol - targetRow.WrapIndentVisualCols);
        int maxTargetCol = targetRow.IsLastSubRow
            ? targetRow.EndCol
            : Math.Max(targetRow.StartCol, targetRow.EndCol - 1);

        tab.CursorLine = targetRow.LogicalLine;
        tab.CursorCol = MapVisualOffsetToLogicalCol(targetLineStr, targetRow.StartCol, maxTargetCol, targetVisCol);
        return true;
    }

    public void Draw(
        float x,
        float y,
        float width,
        float height,
        IReadOnlyList<OpenScriptTab> tabs,
        ref int activeTabIndex,
        ref bool editorHasFocus,
        bool wordWrap,
        bool quickSuggestions,
        MuteProject project,
        Action<int> onCloseTab,
        Action onRequestNewScriptModal,
        Action onCursorClicked,
        Action<OpenScriptTab> onTabEdited,
        Func<string, (bool Found, MuteGpuTexture Texture)>? tryGetIconTexture = null,
        int? livePlayLine = null,
        ProjectDirectoryPanel? projectDirectory = null,
        Action<string>? onOpenDroppedScript = null,
        Action<string>? onStatusMessage = null,
        Action? onFormatRequested = null,
        MuteProjectScriptIndex? scriptIndex = null,
        Func<string, bool>? onNavigateStoryline = null,
        Action<string>? copyToClipboard = null,
        Func<string?>? pasteFromClipboard = null)
    {
        if (projectDirectory != null)
        {
            projectDirectory.DragExternalOverlayHint = null;
        }

        ImGui.SetNextWindowPos(new float2(x, y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, height), ImGuiCond.Always);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings |
                    ImGuiWindowFlags.NoBringToFrontOnFocus;

        if (ImGui.Begin("##LeftTopScriptEditorPanel", flags))
        {
            DrawTabBar(tabs, ref activeTabIndex, ref editorHasFocus, onCloseTab, onRequestNewScriptModal, onCursorClicked, tryGetIconTexture);

            OpenScriptTab? activeTab = (activeTabIndex >= 0 && activeTabIndex < tabs.Count)
                ? tabs[activeTabIndex]
                : null;

            if (activeTab == null)
            {
                _completions.Clear();
                ImGui.TextDisabled("No script open. Double-click a .mscript file in Project Directory or press '+'."u8);

                if (projectDirectory is { IsDragging: true } && onOpenDroppedScript != null)
                {
                    var mp = ImGui.GetIO().MousePos;
                    if (mp.X >= x && mp.X <= x + width && mp.Y >= y && mp.Y <= y + height)
                    {
                        var (_, scriptFullPaths) = CollectDraggedDslAndScripts(project, projectDirectory.DraggedRelativePaths);
                        if (scriptFullPaths.Count > 0)
                        {
                            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                            {
                                projectDirectory.DragExternalOverlayHint = $"Open '{Path.GetFileName(scriptFullPaths[0])}' in Script Editor";
                            }
                            else
                            {
                                foreach (string sPath in scriptFullPaths)
                                    onOpenDroppedScript(sPath);
                                editorHasFocus = true;
                                projectDirectory.CompleteExternalDrop();
                            }
                        }
                    }
                }
            }
            else
            {
                if (IsCompletionPopupOpen && (activeTab.HasSelection || (!quickSuggestions && !_manualCompletionRequested)))
                {
                    DismissCompletionPopup();
                }

                const float bottomBarHeight = 26.0f;
                float editorBodyHeight = MathF.Max(32.0f, ImGui.GetContentRegionAvail().Y - bottomBarHeight - 4.0f);

                var canvasFlags = ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove |
                                  (wordWrap ? ImGuiWindowFlags.None : ImGuiWindowFlags.HorizontalScrollbar);

                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0.0f, 0.0f));
                bool canvasOpen = ImGui.BeginChild(
                    "##ScriptEditorCanvas",
                    new float2(0, editorBodyHeight),
                    ImGuiChildFlags.Borders,
                    canvasFlags);
                ImGui.PopStyleVar();

                if (canvasOpen)
                {
                    DrawCustomColorCodedScriptEditor(
                        activeTab,
                        project,
                        wordWrap,
                        quickSuggestions,
                        ref editorHasFocus,
                        onCursorClicked,
                        onTabEdited,
                        livePlayLine,
                        projectDirectory,
                        onOpenDroppedScript,
                        onStatusMessage,
                        scriptIndex,
                        onNavigateStoryline,
                        copyToClipboard,
                        pasteFromClipboard);
                }
                ImGui.EndChild();

                DrawEditorBottomBar(activeTab, bottomBarHeight, livePlayLine, onFormatRequested);
            }
        }
        ImGui.End();
    }

    private static void DrawTabBar(
        IReadOnlyList<OpenScriptTab> tabs,
        ref int activeTabIndex,
        ref bool editorHasFocus,
        Action<int> onCloseTab,
        Action onRequestNewScriptModal,
        Action onCursorClicked,
        Func<string, (bool Found, MuteGpuTexture Texture)>? tryGetIconTexture)
    {
        const float tabBarHeight = 28.0f;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0.0f, 0.0f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(0.0f, 0.0f));

        bool barOpen = ImGui.BeginChild(
            "##ScriptTabsScrollBar",
            new float2(0, tabBarHeight),
            ImGuiChildFlags.Borders,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoNav);

        if (barOpen)
        {
            var dl = ImGui.GetWindowDrawList();
            var io = ImGui.GetIO();
            float2 barPos = ImGui.GetWindowPos();
            float2 barSize = ImGui.GetWindowSize();

            dl.AddRectFilled(barPos, new float2(barPos.X + barSize.X, barPos.Y + barSize.Y), MuteStudioTheme.TabStripBgColor);

            if (ImGui.IsWindowHovered() && MathF.Abs(io.MouseWheel) > 0.001f)
            {
                ImGui.SetScrollX(MathF.Max(0.0f, ImGui.GetScrollX() - io.MouseWheel * 40.0f));
            }

            var (hasScriptIcon, scriptIconTex) = tryGetIconTexture != null
                ? tryGetIconTexture("icon_script.webp")
                : (false, default);

            int tabToClose = -1;
            float2 mp = io.MousePos;

            for (int i = 0; i < tabs.Count; i++)
            {
                var tab = tabs[i];
                bool isActive = (i == activeTabIndex);

                float2 textSize = ImGui.CalcTextSize(tab.FileName);
                float iconOffset = hasScriptIcon ? 16.0f : 0.0f;
                float dirtyOffset = tab.IsDirty ? 10.0f : 0.0f;
                float tabWidth = Math.Clamp(10.0f + iconOffset + textSize.X + dirtyOffset + 24.0f, 92.0f, 220.0f);

                float2 tabMin = ImGui.GetCursorScreenPos();
                float2 tabMax = new(tabMin.X + tabWidth, tabMin.Y + tabBarHeight);

                ImGui.InvisibleButton($"##TabCell_{i}", new float2(tabWidth, tabBarHeight));
                bool tabHovered = ImGui.IsItemHovered();

                float2 closeCenter = new(tabMax.X - 12.0f, (tabMin.Y + tabMax.Y) * 0.5f);
                float2 closeMin = new(closeCenter.X - 7.0f, closeCenter.Y - 7.0f);
                float2 closeMax = new(closeCenter.X + 7.0f, closeCenter.Y + 7.0f);
                bool closeHovered = tabHovered &&
                                    mp.X >= closeMin.X && mp.X <= closeMax.X &&
                                    mp.Y >= closeMin.Y && mp.Y <= closeMax.Y;

                if (tabHovered)
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                }

                if (ImGui.IsItemClicked(ImGuiMouseButton.Middle) ||
                    (closeHovered && ImGui.IsItemClicked(ImGuiMouseButton.Left)))
                {
                    tabToClose = i;
                }
                else if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
                {
                    activeTabIndex = i;
                    editorHasFocus = true;
                    onCursorClicked();
                }

                uint bgCol = isActive
                    ? MuteStudioTheme.TabActiveBgColor
                    : (tabHovered ? MuteStudioTheme.TabHoverBgColor : MuteStudioTheme.TabInactiveBgColor);
                dl.AddRectFilled(tabMin, tabMax, bgCol);

                if (isActive)
                {
                    dl.AddRectFilled(
                        tabMin,
                        new float2(tabMax.X, tabMin.Y + 2.0f),
                        MuteStudioTheme.TabActiveAccentColor);
                }
                else
                {
                    dl.AddLine(
                        new float2(tabMin.X, tabMax.Y - 1.0f),
                        new float2(tabMax.X, tabMax.Y - 1.0f),
                        MuteStudioTheme.GutterSeparatorColor);
                }

                // Right divider between tabs
                dl.AddLine(
                    new float2(tabMax.X - 1.0f, tabMin.Y + 3.0f),
                    new float2(tabMax.X - 1.0f, tabMax.Y - 3.0f),
                    MuteStudioTheme.GutterSeparatorColor);

                float contentX = tabMin.X + 8.0f;
                float centerY = (tabMin.Y + tabMax.Y) * 0.5f;

                if (hasScriptIcon)
                {
                    uint iconTint = isActive
                        ? MuteStudioTheme.PackCol(255, 255, 255, 245)
                        : MuteStudioTheme.PackCol(180, 190, 205, 195);
                    dl.AddImage(
                        scriptIconTex.TextureRef,
                        new float2(contentX, centerY - 6.0f),
                        new float2(contentX + 12.0f, centerY + 6.0f),
                        new float2(0, 0),
                        new float2(1, 1),
                        iconTint);
                    contentX += 16.0f;
                }

                uint textCol = isActive ? MuteStudioTheme.TabActiveTextColor : MuteStudioTheme.TabInactiveTextColor;
                float textClipMaxX = MathF.Max(contentX + 8.0f, (tab.IsDirty ? closeMin.X - 12.0f : closeMin.X - 4.0f));
                dl.PushClipRect(new float2(contentX, tabMin.Y), new float2(textClipMaxX, tabMax.Y), true);
                dl.AddText(new float2(contentX, centerY - textSize.Y * 0.5f), textCol, tab.FileName);
                dl.PopClipRect();

                if (tab.IsDirty)
                {
                    float dotX = closeMin.X - 6.0f;
                    dl.AddCircleFilled(new float2(dotX, centerY), 3.2f, MuteStudioTheme.TabDirtyDotColor);
                }

                if (closeHovered)
                {
                    dl.AddRectFilled(closeMin, closeMax, MuteStudioTheme.TabCloseHoverBgColor, 3.0f);
                }

                if (isActive || tabHovered)
                {
                    uint xCol = closeHovered
                        ? MuteStudioTheme.PackCol(255, 255, 255, 255)
                        : MuteStudioTheme.TabInactiveTextColor;
                    const float r = 3.5f;
                    dl.AddLine(
                        new float2(closeCenter.X - r, closeCenter.Y - r),
                        new float2(closeCenter.X + r, closeCenter.Y + r),
                        xCol,
                        1.4f);
                    dl.AddLine(
                        new float2(closeCenter.X + r, closeCenter.Y - r),
                        new float2(closeCenter.X - r, closeCenter.Y + r),
                        xCol,
                        1.4f);
                }

                ImGui.SameLine();
            }

            // Compact '+' New Script button at the right of the tabs
            float2 plusMin = ImGui.GetCursorScreenPos();
            float2 plusMax = new(plusMin.X + 28.0f, plusMin.Y + tabBarHeight);
            ImGui.InvisibleButton("##NewScriptTabBtn"u8, new float2(28.0f, tabBarHeight));
            bool plusHovered = ImGui.IsItemHovered();
            if (plusHovered)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                dl.AddRectFilled(
                    new float2(plusMin.X + 3.0f, plusMin.Y + 3.0f),
                    new float2(plusMax.X - 3.0f, plusMax.Y - 3.0f),
                    MuteStudioTheme.TabHoverBgColor,
                    3.0f);
            }

            if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
            {
                onRequestNewScriptModal();
            }

            float2 plusCenter = new((plusMin.X + plusMax.X) * 0.5f, (plusMin.Y + plusMax.Y) * 0.5f);
            uint plusCol = plusHovered ? MuteStudioTheme.TabActiveTextColor : MuteStudioTheme.TabInactiveTextColor;
            dl.AddLine(new float2(plusCenter.X - 4.5f, plusCenter.Y), new float2(plusCenter.X + 4.5f, plusCenter.Y), plusCol, 1.5f);
            dl.AddLine(new float2(plusCenter.X, plusCenter.Y - 4.5f), new float2(plusCenter.X, plusCenter.Y + 4.5f), plusCol, 1.5f);

            if (tabToClose >= 0)
            {
                onCloseTab(tabToClose);
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleVar(2);
    }

    private void DrawCustomColorCodedScriptEditor(
        OpenScriptTab tab,
        MuteProject project,
        bool wordWrap,
        bool quickSuggestions,
        ref bool editorHasFocus,
        Action onCursorClicked,
        Action<OpenScriptTab> onTabEdited,
        int? livePlayLine = null,
        ProjectDirectoryPanel? projectDirectory = null,
        Action<string>? onOpenDroppedScript = null,
        Action<string>? onStatusMessage = null,
        MuteProjectScriptIndex? scriptIndex = null,
        Func<string, bool>? onNavigateStoryline = null,
        Action<string>? copyToClipboard = null,
        Func<string?>? pasteFromClipboard = null)
    {
        tab.EnsureValidCursor();

        var dl = ImGui.GetWindowDrawList();
        var io = ImGui.GetIO();
        float2 winPos = ImGui.GetWindowPos();
        float2 winSize = ImGui.GetWindowSize();

        if (ImGui.IsWindowHovered() && io.KeyCtrl && MathF.Abs(io.MouseWheel) > 0.001f)
        {
            AdjustZoom(io.MouseWheel * 0.1f);
        }

        float2 charSample = ImGui.CalcTextSize("M"u8);
        _editorCharWidth = MathF.Max(5.0f, charSample.X * ZoomScale);
        _editorLineHeight = MathF.Max(14.0f, (charSample.Y + 4.0f) * ZoomScale);
        _editorGutterWidth = MathF.Round(44.0f * Math.Clamp(ZoomScale, 0.9f, 1.4f));

        float scrollbarSize = ImGui.GetStyle().ScrollbarSize;
        float innerWidth = MathF.Max(0.0f, winSize.X - (ImGui.GetScrollMaxY() > 0.0f ? scrollbarSize : 0.0f));
        float innerHeight = MathF.Max(0.0f, winSize.Y - (!wordWrap && ImGui.GetScrollMaxX() > 0.0f ? scrollbarSize : 0.0f));

        float codeViewportWidth = MathF.Max(32.0f, innerWidth - _editorGutterWidth - 1.0f);
        _lastWrapCols = Math.Max(8, (int)MathF.Floor((codeViewportWidth - 12.0f) / _editorCharWidth));

        EnsureVisualRowsUpToDate(tab, wordWrap, _lastWrapCols);
        int maxCols = wordWrap ? 1 : _cachedMaxCols;

        // Exact content size so scrollbars only appear when lines or columns exceed the viewport
        float totalContentWidth = wordWrap
            ? 0.0f
            : _editorGutterWidth + 6.0f + (maxCols + 1) * _editorCharWidth + 6.0f;
        float totalContentHeight = 4.0f + Math.Max(1, _visualRows.Count) * _editorLineHeight + 4.0f;
        ImGui.Dummy(new float2(totalContentWidth, totalContentHeight));

        float scrollX = wordWrap ? 0.0f : ImGui.GetScrollX();
        if (wordWrap && ImGui.GetScrollX() > 0.0f)
        {
            ImGui.SetScrollX(0.0f);
        }
        float scrollY = ImGui.GetScrollY();

        int cursorVisRowIdx = FindVisualRowForCursor(tab.CursorLine, tab.CursorCol);
        string cursorLineText = tab.Lines[tab.CursorLine] ?? string.Empty;
        int cursorVisCol = _visualRows.Count > 0
            ? GetVisualColumn(cursorLineText, tab.CursorCol, _visualRows[cursorVisRowIdx].StartCol)
            : GetVisualColumn(cursorLineText, tab.CursorCol, 0);

        bool tabSwitched = !string.Equals(_lastTrackedTabPath, tab.FullPath, StringComparison.OrdinalIgnoreCase);
        bool cursorChanged = !tabSwitched &&
                             (_lastTrackedCursorLine != tab.CursorLine ||
                              _lastTrackedCursorCol != tab.CursorCol ||
                              _lastTrackedLineCount != tab.Lines.Count);

        if (_scrollToCursorRequested || cursorChanged)
        {
            float cursorTop = 2.0f + cursorVisRowIdx * _editorLineHeight;
            float cursorBottom = cursorTop + _editorLineHeight + 2.0f;
            if (cursorTop < scrollY)
            {
                scrollY = MathF.Max(0.0f, cursorTop - 2.0f);
                ImGui.SetScrollY(scrollY);
            }
            else if (innerHeight > _editorLineHeight && cursorBottom > scrollY + innerHeight)
            {
                scrollY = MathF.Max(0.0f, cursorBottom - innerHeight);
                ImGui.SetScrollY(scrollY);
            }

            if (!wordWrap)
            {
                float cursorX = 6.0f + cursorVisCol * _editorCharWidth;
                float cursorRight = cursorX + _editorCharWidth + 6.0f;
                if (cursorVisCol == 0 && scrollX > 0.0f)
                {
                    scrollX = 0.0f;
                    ImGui.SetScrollX(0.0f);
                }
                else if (cursorX < scrollX)
                {
                    scrollX = MathF.Max(0.0f, cursorX - 6.0f);
                    ImGui.SetScrollX(scrollX);
                }
                else if (cursorRight > scrollX + codeViewportWidth)
                {
                    scrollX = MathF.Max(0.0f, cursorRight - codeViewportWidth);
                    ImGui.SetScrollX(scrollX);
                }
            }

            _scrollToCursorRequested = false;
        }

        _lastTrackedTabPath = tab.FullPath;
        _lastTrackedCursorLine = tab.CursorLine;
        _lastTrackedCursorCol = tab.CursorCol;
        _lastTrackedLineCount = tab.Lines.Count;

        LastScrollX = scrollX;
        LastScrollY = scrollY;
        LastScrollMaxX = wordWrap ? 0.0f : ImGui.GetScrollMaxX();
        LastScrollMaxY = ImGui.GetScrollMaxY();

        _editorContentScreenOrigin = new float2(winPos.X - scrollX, winPos.Y - scrollY);

        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            _isMouseSelecting = false;
            _isMouseGutterSelecting = false;
        }

        bool anyPopupOpen = ImGui.IsPopupOpen(""u8, ImGuiPopupFlags.AnyPopupId);
        bool isProjectAssetDragging = projectDirectory is { IsDragging: true };
        int? ghostDropVisRowIdx = null;
        int ghostDropVisCol = 0;

        if (_visualRows.Count > 0 && !anyPopupOpen && isProjectAssetDragging && projectDirectory != null)
        {
            float2 mp = io.MousePos;
            bool overEditorBounds = mp.X >= winPos.X && mp.X < (winPos.X + innerWidth) &&
                                    mp.Y >= winPos.Y && mp.Y < (winPos.Y + innerHeight);
            if (overEditorBounds)
            {
                var (dropLine, dropCol) = ResolveMousePositionToLogical(tab, mp, winPos);
                var (bareTokens, scriptFullPaths) = CollectDraggedDslAndScripts(project, projectDirectory.DraggedRelativePaths);

                if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                {
                    if (bareTokens.Count > 0)
                    {
                        string preview = MuteProjectFileOperations.FormatDslInsertionForLine(tab.Lines[dropLine], dropCol, bareTokens).Trim();
                        projectDirectory.DragExternalOverlayHint = $"Insert {preview} at Ln {dropLine + 1}, Col {dropCol + 1}";
                        int gVis = FindVisualRowForCursor(dropLine, dropCol);
                        ghostDropVisRowIdx = gVis;
                        ghostDropVisCol = GetVisualColumn(tab.Lines[dropLine] ?? string.Empty, dropCol, _visualRows[gVis].StartCol);
                    }
                    else if (scriptFullPaths.Count > 0)
                    {
                        projectDirectory.DragExternalOverlayHint = $"Open '{Path.GetFileName(scriptFullPaths[0])}' in Script Editor";
                    }
                }
                else
                {
                    if (bareTokens.Count > 0)
                    {
                        string insertion = MuteProjectFileOperations.FormatDslInsertionForLine(tab.Lines[dropLine], dropCol, bareTokens);
                        tab.ClearSelection();
                        tab.CursorLine = dropLine;
                        tab.CursorCol = dropCol;
                        tab.InsertTextAtCursor(insertion);
                        editorHasFocus = true;
                        IsFindBarFocused = false;
                        DismissCompletionPopup();
                        _lastTrackedCursorLine = tab.CursorLine;
                        _lastTrackedCursorCol = tab.CursorCol;
                        EnsureVisualRowsUpToDate(tab, wordWrap, _lastWrapCols);
                        cursorVisRowIdx = FindVisualRowForCursor(tab.CursorLine, tab.CursorCol);
                        cursorVisCol = GetVisualColumn(tab.Lines[tab.CursorLine] ?? string.Empty, tab.CursorCol, _visualRows[cursorVisRowIdx].StartCol);
                        onTabEdited(tab);
                        onStatusMessage?.Invoke($"Inserted '{insertion.Trim()}' into '{tab.FileName}' at line {dropLine + 1}.");
                        projectDirectory.CompleteExternalDrop();
                    }
                    else if (scriptFullPaths.Count > 0 && onOpenDroppedScript != null)
                    {
                        foreach (string sPath in scriptFullPaths)
                            onOpenDroppedScript(sPath);
                        editorHasFocus = true;
                        projectDirectory.CompleteExternalDrop();
                    }
                }
            }
        }

        int firstVis = Math.Clamp(
            (int)MathF.Floor((winPos.Y - _editorContentScreenOrigin.Y - 2.0f) / _editorLineHeight),
            0,
            _visualRows.Count);
        int lastVis = Math.Clamp(
            (int)MathF.Ceiling((winPos.Y + innerHeight - _editorContentScreenOrigin.Y - 2.0f) / _editorLineHeight) + 1,
            0,
            _visualRows.Count);

        RebuildVisibleColorSwatches(tab, firstVis, lastVis, winPos, innerWidth, innerHeight);
        int swatchBuiltRevision = tab.Revision;
        int swatchBuiltFirstVis = firstVis;
        int swatchBuiltLastVis = lastVis;
        float2 swatchBuiltOrigin = _editorContentScreenOrigin;

        if (_visualRows.Count > 0 && !anyPopupOpen && !isProjectAssetDragging)
        {
            float2 mp = io.MousePos;
            bool insideCompletionPopup = IsCompletionPopupOpen &&
                                         mp.X >= _lastPopupMin.X && mp.X <= _lastPopupMax.X &&
                                         mp.Y >= _lastPopupMin.Y && mp.Y <= _lastPopupMax.Y;
            bool insideFindBar = IsFindBarOpen &&
                                 mp.X >= _lastFindBarMin.X && mp.X <= _lastFindBarMax.X &&
                                 mp.Y >= _lastFindBarMin.Y && mp.Y <= _lastFindBarMax.Y;
            bool insideViewport = !insideCompletionPopup && !insideFindBar &&
                                  mp.X >= winPos.X && mp.X < (winPos.X + innerWidth - 2.0f) &&
                                  mp.Y >= winPos.Y && mp.Y < (winPos.Y + innerHeight - 2.0f);
            bool inGutter = mp.X >= winPos.X && mp.X < (winPos.X + _editorGutterWidth);
            double now = ImGui.GetTime();

            EditorColorSwatchHitRegion? hoveredSwatch = null;
            string? ctrlHoverJumpTarget = null;
            if (ImGui.IsWindowHovered() && insideViewport)
            {
                if (!inGutter)
                {
                    for (int s = 0; s < _visibleColorSwatches.Count; s++)
                    {
                        var sw = _visibleColorSwatches[s];
                        if (mp.X >= sw.RectMin.X && mp.X <= sw.RectMax.X &&
                            mp.Y >= sw.RectMin.Y && mp.Y <= sw.RectMax.Y)
                        {
                            hoveredSwatch = sw;
                            break;
                        }
                    }
                }

                if (hoveredSwatch == null && !inGutter && io.KeyCtrl && onNavigateStoryline != null)
                {
                    var (hoverLine, hoverCol) = ResolveMousePositionToLogical(tab, mp, winPos);
                    if (TryExtractJumpTargetAt(tab, hoverLine, hoverCol, out string jumpName))
                    {
                        ctrlHoverJumpTarget = jumpName;
                    }
                }

                if (hoveredSwatch is { } hSwatch)
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    ImGui.SetTooltip($"Click to choose color ({MuteRichText.FormatColorHex(hSwatch.PackedAbgr)})");
                }
                else if (ctrlHoverJumpTarget != null)
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    ImGui.SetTooltip($"Ctrl+Click to jump to storyline \"{ctrlHoverJumpTarget}\"");
                }
                else
                {
                    ImGui.SetMouseCursor(inGutter ? ImGuiMouseCursor.Arrow : ImGuiMouseCursor.TextInput);
                }
            }

            if (ImGui.IsWindowHovered() && insideViewport && hoveredSwatch is { } clickedSwatch && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                editorHasFocus = true;
                IsFindBarFocused = false;
                DismissCompletionPopup();
                _isMouseSelecting = false;
                _isMouseGutterSelecting = false;
                OpenColorPickerForTag(
                    tab,
                    clickedSwatch.Line,
                    clickedSwatch.ArgStartCol,
                    clickedSwatch.ArgLength,
                    clickedSwatch.PackedAbgr,
                    new float2(clickedSwatch.RectMin.X, clickedSwatch.RectMax.Y + 4.0f));
                onCursorClicked();
            }
            else if (ImGui.IsWindowHovered() && insideViewport && ctrlHoverJumpTarget != null && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                editorHasFocus = true;
                IsFindBarFocused = false;
                DismissCompletionPopup();
                _isMouseSelecting = false;
                _isMouseGutterSelecting = false;
                onNavigateStoryline?.Invoke(ctrlHoverJumpTarget);
            }
            else if (ImGui.IsWindowHovered() && insideViewport && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            {
                editorHasFocus = true;
                IsFindBarFocused = false;
                DismissCompletionPopup();
                var (clickedLine, clickedCol) = ResolveMousePositionToLogical(tab, mp, winPos);
                if (inGutter)
                    tab.SelectLine(clickedLine);
                else
                    tab.SelectWordAt(clickedLine, clickedCol);

                _lastDoubleClickTime = now;
                _lastDoubleClickLine = clickedLine;
                _isMouseSelecting = false;
                _isMouseGutterSelecting = false;
                _lastTrackedCursorLine = tab.CursorLine;
                _lastTrackedCursorCol = tab.CursorCol;
                cursorVisRowIdx = FindVisualRowForCursor(tab.CursorLine, tab.CursorCol);
                cursorVisCol = GetVisualColumn(tab.Lines[tab.CursorLine] ?? string.Empty, tab.CursorCol, _visualRows[cursorVisRowIdx].StartCol);
                onCursorClicked();
            }
            else if (ImGui.IsWindowHovered() && insideViewport && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                editorHasFocus = true;
                IsFindBarFocused = false;
                DismissCompletionPopup();
                var (clickedLine, clickedCol) = ResolveMousePositionToLogical(tab, mp, winPos);

                if (!inGutter && clickedLine == _lastDoubleClickLine && (now - _lastDoubleClickTime) <= 0.35)
                {
                    tab.SelectLine(clickedLine);
                    _lastDoubleClickTime = -10.0;
                    _isMouseSelecting = false;
                    _isMouseGutterSelecting = true;
                    _gutterAnchorLine = clickedLine;
                }
                else if (inGutter)
                {
                    if (io.KeyShift && tab.SelectionAnchorLine >= 0)
                    {
                        tab.SelectLineRange(tab.SelectionAnchorLine, clickedLine);
                        _gutterAnchorLine = tab.SelectionAnchorLine;
                    }
                    else
                    {
                        tab.SelectLine(clickedLine);
                        _gutterAnchorLine = clickedLine;
                    }

                    _isMouseGutterSelecting = true;
                    _isMouseSelecting = false;
                }
                else if (io.KeyShift)
                {
                    tab.StartSelectionIfNone();
                    tab.CursorLine = clickedLine;
                    tab.CursorCol = clickedCol;
                    _mouseDragStartLine = tab.SelectionAnchorLine;
                    _mouseDragStartCol = tab.SelectionAnchorCol;
                    _isMouseSelecting = true;
                    _isMouseGutterSelecting = false;
                }
                else
                {
                    tab.ClearSelection();
                    tab.CursorLine = clickedLine;
                    tab.CursorCol = clickedCol;
                    _mouseDragStartLine = clickedLine;
                    _mouseDragStartCol = clickedCol;
                    _isMouseSelecting = true;
                    _isMouseGutterSelecting = false;
                }

                _lastTrackedCursorLine = tab.CursorLine;
                _lastTrackedCursorCol = tab.CursorCol;
                cursorVisRowIdx = FindVisualRowForCursor(tab.CursorLine, tab.CursorCol);
                cursorVisCol = GetVisualColumn(tab.Lines[tab.CursorLine] ?? string.Empty, tab.CursorCol, _visualRows[cursorVisRowIdx].StartCol);
                onCursorClicked();
            }
            else if ((_isMouseSelecting || _isMouseGutterSelecting) && ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                ImGui.SetMouseCursor(_isMouseGutterSelecting ? ImGuiMouseCursor.Arrow : ImGuiMouseCursor.TextInput);

                if (mp.Y < winPos.Y + 8.0f && scrollY > 0.0f)
                {
                    scrollY = MathF.Max(0.0f, scrollY - _editorLineHeight);
                    ImGui.SetScrollY(scrollY);
                    LastScrollY = scrollY;
                    _editorContentScreenOrigin.Y = winPos.Y - scrollY;
                }
                else if (mp.Y > winPos.Y + innerHeight - 8.0f && scrollY < ImGui.GetScrollMaxY())
                {
                    scrollY = MathF.Min(ImGui.GetScrollMaxY(), scrollY + _editorLineHeight);
                    ImGui.SetScrollY(scrollY);
                    LastScrollY = scrollY;
                    _editorContentScreenOrigin.Y = winPos.Y - scrollY;
                }

                if (!wordWrap)
                {
                    if (mp.X < winPos.X + _editorGutterWidth + 8.0f && scrollX > 0.0f)
                    {
                        scrollX = MathF.Max(0.0f, scrollX - _editorCharWidth * 2.0f);
                        ImGui.SetScrollX(scrollX);
                        LastScrollY = scrollY;
                        LastScrollX = scrollX;
                        _editorContentScreenOrigin.X = winPos.X - scrollX;
                    }
                    else if (mp.X > winPos.X + innerWidth - 8.0f && scrollX < ImGui.GetScrollMaxX())
                    {
                        scrollX = MathF.Min(ImGui.GetScrollMaxX(), scrollX + _editorCharWidth * 2.0f);
                        ImGui.SetScrollX(scrollX);
                        LastScrollX = scrollX;
                        _editorContentScreenOrigin.X = winPos.X - scrollX;
                    }
                }

                var (dragLine, dragCol) = ResolveMousePositionToLogical(tab, mp, winPos);
                if (_isMouseGutterSelecting)
                {
                    tab.SelectLineRange(_gutterAnchorLine, dragLine);
                    _lastTrackedCursorLine = tab.CursorLine;
                    _lastTrackedCursorCol = tab.CursorCol;
                    cursorVisRowIdx = FindVisualRowForCursor(tab.CursorLine, tab.CursorCol);
                    cursorVisCol = GetVisualColumn(tab.Lines[tab.CursorLine] ?? string.Empty, tab.CursorCol, _visualRows[cursorVisRowIdx].StartCol);
                    onCursorClicked();
                }
                else if (_isMouseSelecting)
                {
                    if (dragLine != _mouseDragStartLine || dragCol != _mouseDragStartCol)
                    {
                        if (tab.SelectionAnchorLine < 0)
                        {
                            tab.SelectionAnchorLine = _mouseDragStartLine;
                            tab.SelectionAnchorCol = _mouseDragStartCol;
                        }

                        if (dragLine != tab.CursorLine || dragCol != tab.CursorCol)
                        {
                            tab.CursorLine = dragLine;
                            tab.CursorCol = dragCol;
                            _lastTrackedCursorLine = dragLine;
                            _lastTrackedCursorCol = dragCol;
                            cursorVisRowIdx = FindVisualRowForCursor(dragLine, dragCol);
                            cursorVisCol = GetVisualColumn(tab.Lines[dragLine] ?? string.Empty, dragCol, _visualRows[cursorVisRowIdx].StartCol);
                            onCursorClicked();
                        }
                    }
                    else if (tab.HasSelection)
                    {
                        tab.ClearSelection();
                        tab.CursorLine = _mouseDragStartLine;
                        tab.CursorCol = _mouseDragStartCol;
                        _lastTrackedCursorLine = tab.CursorLine;
                        _lastTrackedCursorCol = tab.CursorCol;
                        cursorVisRowIdx = FindVisualRowForCursor(tab.CursorLine, tab.CursorCol);
                        cursorVisCol = GetVisualColumn(tab.Lines[tab.CursorLine] ?? string.Empty, tab.CursorCol, _visualRows[cursorVisRowIdx].StartCol);
                        onCursorClicked();
                    }
                }
            }
            else if (ImGui.IsWindowHovered() && insideViewport && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                editorHasFocus = true;
                IsFindBarFocused = false;
                DismissCompletionPopup();
                _isMouseSelecting = false;
                _isMouseGutterSelecting = false;

                var (clickedLine, clickedCol) = ResolveMousePositionToLogical(tab, mp, winPos);
                bool insideSelection = false;
                if (tab.HasSelection)
                {
                    var (sLine, sCol, eLine, eCol) = tab.GetOrderedSelection();
                    if ((clickedLine > sLine || (clickedLine == sLine && clickedCol >= sCol)) &&
                        (clickedLine < eLine || (clickedLine == eLine && clickedCol <= eCol)))
                    {
                        insideSelection = true;
                    }
                }

                if (!insideSelection && !inGutter)
                {
                    tab.ClearSelection();
                    tab.CursorLine = clickedLine;
                    tab.CursorCol = clickedCol;
                    _lastTrackedCursorLine = tab.CursorLine;
                    _lastTrackedCursorCol = tab.CursorCol;
                    cursorVisRowIdx = FindVisualRowForCursor(tab.CursorLine, tab.CursorCol);
                    cursorVisCol = GetVisualColumn(tab.Lines[tab.CursorLine] ?? string.Empty, tab.CursorCol, _visualRows[cursorVisRowIdx].StartCol);
                    onCursorClicked();
                }

                _openContextPopupNextFrame = true;
            }
        }

        UpdateEditorContextualHighlights(tab);
        if (IsFindBarOpen)
        {
            EnsureFindMatchesUpToDate(tab);
        }

        if (!ReferenceEquals(_lastDiagParsed, tab.Parsed) ||
            !string.Equals(_lastDiagTabPath, tab.FullPath, StringComparison.OrdinalIgnoreCase))
        {
            _lastDiagParsed = tab.Parsed;
            _lastDiagTabPath = tab.FullPath;
            _diagByLine.Clear();
            foreach (var d in tab.Parsed.Diagnostics)
            {
                if (string.Equals(d.FilePath, tab.FullPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (!_diagByLine.ContainsKey(d.Line) || d.Severity == MuteDiagnosticSeverity.Error)
                        _diagByLine[d.Line] = d;
                }
            }
        }

        // 1. Draw Code Area (clipped to right of gutter so horizontal scroll never bleeds over line numbers)
        float2 codeClipMin = new(winPos.X + _editorGutterWidth + 1.0f, winPos.Y);
        float2 codeClipMax = new(winPos.X + innerWidth, winPos.Y + innerHeight);
        dl.PushClipRect(codeClipMin, codeClipMax, true);

        float textStartX = _editorContentScreenOrigin.X + _editorGutterWidth + 6.0f;
        int cursorWrapIndentCols = _visualRows.Count > 0 ? _visualRows[cursorVisRowIdx].WrapIndentVisualCols : 0;
        float caretScreenX = textStartX + (cursorVisCol + cursorWrapIndentCols) * _editorCharWidth;
        float caretScreenY = _editorContentScreenOrigin.Y + 2.0f + cursorVisRowIdx * _editorLineHeight;
        LastCaretScreenPos = new float2(caretScreenX, caretScreenY);
        bool caretVisibleVertically =
            (caretScreenY + _editorLineHeight >= winPos.Y) &&
            (caretScreenY <= winPos.Y + innerHeight);

        firstVis = Math.Clamp(
            (int)MathF.Floor((winPos.Y - _editorContentScreenOrigin.Y - 2.0f) / _editorLineHeight),
            0,
            _visualRows.Count);
        lastVis = Math.Clamp(
            (int)MathF.Ceiling((winPos.Y + innerHeight - _editorContentScreenOrigin.Y - 2.0f) / _editorLineHeight) + 1,
            0,
            _visualRows.Count);

        if (tab.Revision != swatchBuiltRevision ||
            firstVis != swatchBuiltFirstVis ||
            lastVis != swatchBuiltLastVis ||
            _editorContentScreenOrigin.X != swatchBuiltOrigin.X ||
            _editorContentScreenOrigin.Y != swatchBuiltOrigin.Y)
        {
            RebuildVisibleColorSwatches(tab, firstVis, lastVis, winPos, innerWidth, innerHeight);
        }

        bool hasSelection = tab.HasSelection;
        var (selStartLine, selStartCol, selEndLine, selEndCol) = hasSelection
            ? tab.GetOrderedSelection()
            : (0, 0, 0, 0);

        for (int visIdx = firstVis; visIdx < lastVis; visIdx++)
        {
            float rowY = _editorContentScreenOrigin.Y + 2.0f + visIdx * _editorLineHeight;
            if (rowY + _editorLineHeight < winPos.Y || rowY > winPos.Y + innerHeight)
                continue;

            var vRow = _visualRows[visIdx];
            int lineIdx = vRow.LogicalLine;
            bool isLivePlayLine = (livePlayLine.HasValue && lineIdx == livePlayLine.Value);
            bool isCursorLine = (lineIdx == tab.CursorLine);

            if (isLivePlayLine)
            {
                dl.AddRectFilled(
                    new float2(winPos.X + _editorGutterWidth + 1.0f, rowY),
                    new float2(winPos.X + innerWidth, rowY + _editorLineHeight),
                    MuteStudioTheme.LivePlayLineHighlightColor);
                dl.AddRectFilled(
                    new float2(winPos.X + _editorGutterWidth + 1.0f, rowY),
                    new float2(winPos.X + _editorGutterWidth + 4.0f, rowY + _editorLineHeight),
                    MuteStudioTheme.LivePlayLineAccentColor);
            }
            else if (isCursorLine)
            {
                dl.AddRectFilled(
                    new float2(winPos.X + _editorGutterWidth + 1.0f, rowY),
                    new float2(winPos.X + innerWidth, rowY + _editorLineHeight),
                    MuteStudioTheme.CursorLineHighlightColor);
            }

            // Continuous vertical indentation guide lines across the full row height
            for (int lvl = 0; lvl < vRow.IndentLevel; lvl++)
            {
                float guideX = MathF.Floor(textStartX + (lvl * EditorTabSize * _editorCharWidth));
                dl.AddLine(
                    new float2(guideX, rowY),
                    new float2(guideX, rowY + _editorLineHeight),
                    MuteStudioTheme.IndentGuideColor,
                    1.0f);
            }

            float rowTextStartX = textStartX + vRow.WrapIndentVisualCols * _editorCharWidth;
            string lineStr = tab.Lines[lineIdx] ?? string.Empty;

            // Highlight whole-word occurrences of ActiveHighlightWord across visible rows
            if (!string.IsNullOrEmpty(ActiveHighlightWord))
            {
                int wLen = ActiveHighlightWord.Length;
                int searchFrom = 0;
                while (searchFrom <= lineStr.Length - wLen)
                {
                    int found = lineStr.IndexOf(ActiveHighlightWord, searchFrom, StringComparison.Ordinal);
                    if (found < 0)
                        break;

                    bool leftBoundary = (found == 0) || !IsIdentifierChar(lineStr[found - 1]);
                    bool rightBoundary = (found + wLen >= lineStr.Length) || !IsIdentifierChar(lineStr[found + wLen]);
                    if (leftBoundary && rightBoundary)
                    {
                        int oStart = Math.Max(found, vRow.StartCol);
                        int oEnd = Math.Min(found + wLen, vRow.EndCol);
                        if (oEnd > oStart)
                        {
                            float ox0 = rowTextStartX + GetVisualColumn(lineStr, oStart, vRow.StartCol) * _editorCharWidth;
                            float ox1 = rowTextStartX + GetVisualColumn(lineStr, oEnd, vRow.StartCol) * _editorCharWidth;
                            dl.AddRectFilled(new float2(ox0, rowY + 1.0f), new float2(ox1, rowY + _editorLineHeight - 1.0f), MuteStudioTheme.WordOccurrenceHighlightColor, 2.0f);
                            dl.AddRect(new float2(ox0, rowY + 1.0f), new float2(ox1, rowY + _editorLineHeight - 1.0f), MuteStudioTheme.WordOccurrenceBorderColor, 2.0f);
                        }
                    }

                    searchFrom = found + wLen;
                }
            }

            // Highlight Find matches
            if (IsFindBarOpen && _findMatches.Count > 0)
            {
                for (int mIdx = 0; mIdx < _findMatches.Count; mIdx++)
                {
                    var m = _findMatches[mIdx];
                    if (m.Line != lineIdx)
                        continue;

                    int mStart = Math.Max(m.StartCol, vRow.StartCol);
                    int mEnd = Math.Min(m.StartCol + m.Length, vRow.EndCol);
                    if (mEnd > mStart)
                    {
                        float mx0 = rowTextStartX + GetVisualColumn(lineStr, mStart, vRow.StartCol) * _editorCharWidth;
                        float mx1 = rowTextStartX + GetVisualColumn(lineStr, mEnd, vRow.StartCol) * _editorCharWidth;
                        uint mCol = (mIdx == _currentFindMatchIndex)
                            ? MuteStudioTheme.FindActiveMatchHighlightColor
                            : MuteStudioTheme.FindMatchHighlightColor;
                        dl.AddRectFilled(new float2(mx0, rowY + 1.0f), new float2(mx1, rowY + _editorLineHeight - 1.0f), mCol, 2.0f);
                    }
                }
            }

            // Highlight matching *...* or "..." delimiters on the cursor line
            if (ActiveDelimiterMatch is { } delim && delim.Line == lineIdx)
            {
                ReadOnlySpan<int> delimCols = [delim.OpenCol, delim.CloseCol];
                foreach (int dCol in delimCols)
                {
                    if (dCol >= vRow.StartCol && dCol < vRow.EndCol)
                    {
                        float dx0 = rowTextStartX + GetVisualColumn(lineStr, dCol, vRow.StartCol) * _editorCharWidth;
                        float dx1 = rowTextStartX + GetVisualColumn(lineStr, dCol + 1, vRow.StartCol) * _editorCharWidth;
                        dl.AddRectFilled(new float2(dx0, rowY + 1.0f), new float2(dx1, rowY + _editorLineHeight - 1.0f), MuteStudioTheme.DelimiterMatchHighlightColor, 2.0f);
                        dl.AddRect(new float2(dx0, rowY + 1.0f), new float2(dx1, rowY + _editorLineHeight - 1.0f), MuteStudioTheme.DelimiterMatchBorderColor, 2.0f);
                    }
                }
            }

            if (hasSelection && lineIdx >= selStartLine && lineIdx <= selEndLine)
            {
                int lineSelStart = (lineIdx == selStartLine) ? selStartCol : 0;
                int lineSelEnd = (lineIdx == selEndLine) ? selEndCol : lineStr.Length + 1;
                int rowMaxCol = vRow.IsLastSubRow ? vRow.EndCol + 1 : vRow.EndCol;

                int overlapSelStart = Math.Max(lineSelStart, vRow.StartCol);
                int overlapSelEnd = Math.Min(lineSelEnd, rowMaxCol);
                if (overlapSelEnd > overlapSelStart)
                {
                    float selX0 = rowTextStartX + GetVisualColumn(lineStr, overlapSelStart, vRow.StartCol) * _editorCharWidth;
                    float selX1 = rowTextStartX + GetVisualColumn(lineStr, overlapSelEnd, vRow.StartCol) * _editorCharWidth;
                    dl.AddRectFilled(
                        new float2(selX0, rowY),
                        new float2(selX1, rowY + _editorLineHeight),
                        MuteStudioTheme.SelectionHighlightColor);
                }
            }

            if (lineIdx < tab.Parsed.LineTokens.Count)
            {
                var tokens = tab.Parsed.LineTokens[lineIdx];
                foreach (var tok in tokens)
                {
                    if (tok.Kind == MuteTokenKind.Whitespace || string.IsNullOrEmpty(tok.Text))
                        continue;

                    int tokStart = tok.StartCol;
                    int tokEnd = tok.StartCol + tok.Text.Length;
                    int overlapStart = Math.Max(tokStart, vRow.StartCol);
                    int overlapEnd = Math.Min(tokEnd, vRow.EndCol);
                    if (overlapEnd <= overlapStart)
                        continue;

                    uint tokColor = MuteStudioTheme.GetColorForToken(tok, tab.Parsed);
                    if (tab.DocumentKind == MuteDocumentKind.MuteScript &&
                        (tok.Kind is MuteTokenKind.DialogueString or MuteTokenKind.UnclosedString) &&
                        (tok.Text.Contains('/') || tok.Text.Contains('{') || tok.Text.Contains('[')))
                    {
                        MuteInlineDialogue.ScanTagSpans(tok.Text, _inlineTagSpansScratch);
                        if (_inlineTagSpansScratch.Count > 0)
                        {
                            DrawDialogueTokenWithInlineTagColors(
                                dl,
                                lineStr,
                                tok,
                                tab.Parsed,
                                _inlineTagSpansScratch,
                                overlapStart,
                                overlapEnd,
                                vRow.StartCol,
                                rowTextStartX,
                                rowY + 1.0f,
                                tokColor);
                            continue;
                        }
                    }

                    DrawTextWithTabExpansion(
                        dl,
                        lineStr,
                        overlapStart,
                        overlapEnd - overlapStart,
                        vRow.StartCol,
                        rowTextStartX,
                        rowY + 1.0f,
                        _editorCharWidth,
                        tokColor);
                }
            }

            if (_diagByLine.TryGetValue(lineIdx, out var underlineDiag))
            {
                int dStart = underlineDiag.Column;
                int dEnd = Math.Max(underlineDiag.Column + 3, lineStr.Length);
                int rowEndLimit = Math.Max(vRow.StartCol + (vRow.IsFirstSubRow ? 3 : 0), vRow.EndCol);
                int uStart = Math.Max(dStart, vRow.StartCol);
                int uEnd = Math.Min(dEnd, rowEndLimit);

                if (uEnd > uStart)
                {
                    float uStartX = rowTextStartX + GetVisualColumn(lineStr, uStart, vRow.StartCol) * _editorCharWidth;
                    float uEndX = rowTextStartX + GetVisualColumn(lineStr, uEnd, vRow.StartCol) * _editorCharWidth;
                    uint uCol = underlineDiag.Severity == MuteDiagnosticSeverity.Error
                        ? MuteStudioTheme.ErrorUnderlineColor
                        : MuteStudioTheme.WarningUnderlineColor;
                    dl.AddLine(
                        new float2(uStartX, rowY + _editorLineHeight - 1.0f),
                        new float2(uEndX, rowY + _editorLineHeight - 1.0f),
                        uCol,
                        1.5f);
                }
            }

            if (visIdx == cursorVisRowIdx && editorHasFocus)
            {
                float caretX = rowTextStartX + cursorVisCol * _editorCharWidth;
                dl.AddLine(
                    new float2(caretX, rowY + 1.0f),
                    new float2(caretX, rowY + _editorLineHeight - 1.0f),
                    MuteStudioTheme.CaretColor,
                    2.0f);
            }

            if (ghostDropVisRowIdx.HasValue && visIdx == ghostDropVisRowIdx.Value)
            {
                float dropCaretX = rowTextStartX + ghostDropVisCol * _editorCharWidth;
                dl.AddLine(
                    new float2(dropCaretX, rowY),
                    new float2(dropCaretX, rowY + _editorLineHeight),
                    MuteStudioTheme.LivePlayLineAccentColor,
                    2.5f);
            }
        }

        // Draw inline clickable color swatches for visible [color=...] tags
        DrawVisibleColorSwatches(dl, io.MousePos);

        dl.PopClipRect();

        // 2. Draw Line-Number Gutter (opaque background + clipped to gutter width)
        float2 gutterClipMin = winPos;
        float2 gutterClipMax = new(winPos.X + _editorGutterWidth, winPos.Y + innerHeight);
        dl.PushClipRect(gutterClipMin, gutterClipMax, true);

        dl.AddRectFilled(gutterClipMin, gutterClipMax, MuteStudioTheme.GutterBackgroundColor);

        for (int visIdx = firstVis; visIdx < lastVis; visIdx++)
        {
            float rowY = _editorContentScreenOrigin.Y + 2.0f + visIdx * _editorLineHeight;
            if (rowY + _editorLineHeight < winPos.Y || rowY > winPos.Y + innerHeight)
                continue;

            var vRow = _visualRows[visIdx];
            if (!vRow.IsFirstSubRow)
                continue;

            bool isLivePlayLine = (livePlayLine.HasValue && vRow.LogicalLine == livePlayLine.Value);
            bool isCursorLine = (vRow.LogicalLine == tab.CursorLine);
            if (isLivePlayLine)
            {
                dl.AddRectFilled(
                    new float2(winPos.X, rowY),
                    new float2(winPos.X + _editorGutterWidth, rowY + _editorLineHeight),
                    MuteStudioTheme.LivePlayLineHighlightColor);
                float midY = rowY + _editorLineHeight * 0.5f;
                dl.AddTriangleFilled(
                    new float2(winPos.X + 3.0f, midY - 4.0f),
                    new float2(winPos.X + 8.5f, midY),
                    new float2(winPos.X + 3.0f, midY + 4.0f),
                    MuteStudioTheme.LivePlayLineAccentColor);
                dl.AddText(
                    new float2(winPos.X + 10.0f, rowY + 1.0f),
                    MuteStudioTheme.LivePlayGutterNumberColor,
                    $"{vRow.LogicalLine + 1,3}");
            }
            else
            {
                uint lineNumCol = isCursorLine
                    ? MuteStudioTheme.CursorLineNumberColor
                    : MuteStudioTheme.DefaultLineNumberColor;
                dl.AddText(new float2(winPos.X + 6.0f, rowY + 1.0f), lineNumCol, $"{vRow.LogicalLine + 1,3}");
            }
        }

        dl.PopClipRect();

        // 3. Gutter Separator Line
        dl.AddLine(
            new float2(winPos.X + _editorGutterWidth, winPos.Y),
            new float2(winPos.X + _editorGutterWidth, winPos.Y + innerHeight),
            MuteStudioTheme.GutterSeparatorColor);

        // 4. Floating Inline Find Bar (Ctrl+F)
        if (IsFindBarOpen)
        {
            DrawFloatingFindBar(tab, winPos, innerWidth, onCursorClicked);
        }
        else
        {
            _lastFindBarMin = default;
            _lastFindBarMax = default;
        }

        // 5. Floating Caret-Anchored IntelliSense / Completion Popup
        if (IsCompletionPopupOpen && editorHasFocus && caretVisibleVertically)
        {
            DrawFloatingCompletionPopup(
                tab,
                project,
                quickSuggestions,
                winPos,
                innerWidth,
                innerHeight,
                onTabEdited,
                scriptIndex);
        }
        else
        {
            _lastPopupMin = default;
            _lastPopupMax = default;
        }

        // 6. Right-Click Context Menu (Rich Text Styling, Quotations, & Clipboard)
        DrawEditorContextMenuPopup(tab, ref editorHasFocus, onTabEdited, copyToClipboard, pasteFromClipboard);

        // 7. Rich Text Inline Color Picker Popup (for [color=...] swatch clicks & context menu)
        DrawColorPickerPopup(tab, ref editorHasFocus, onTabEdited);
    }

    private void DrawEditorContextMenuPopup(
        OpenScriptTab tab,
        ref bool editorHasFocus,
        Action<OpenScriptTab> onTabEdited,
        Action<string>? copyToClipboard,
        Func<string?>? pasteFromClipboard)
    {
        if (_openContextPopupNextFrame)
        {
            ImGui.OpenPopup("##ScriptEditorContextMenu"u8);
            _openContextPopupNextFrame = false;
        }

        if (!ImGui.BeginPopup("##ScriptEditorContextMenu"u8))
            return;

        if (ImGui.MenuItem("Quotations (\\\"...\\\")"u8, "Ctrl+Shift+'"u8))
        {
            if (tab.WrapOrUnwrapSelectionEscapedQuotes())
            {
                editorHasFocus = true;
                onTabEdited(tab);
            }
        }

        ImGui.Separator();

        if (ImGui.MenuItem("Bold ([b])"u8, "Ctrl+B"u8))
        {
            if (tab.WrapOrUnwrapSelection("[b]", "[/b]"))
            {
                editorHasFocus = true;
                onTabEdited(tab);
            }
        }

        if (ImGui.MenuItem("Italic ([i])"u8, "Ctrl+I"u8))
        {
            if (tab.WrapOrUnwrapSelection("[i]", "[/i]"))
            {
                editorHasFocus = true;
                onTabEdited(tab);
            }
        }

        if (ImGui.MenuItem("Underline ([u])"u8, "Ctrl+U"u8))
        {
            if (tab.WrapOrUnwrapSelection("[u]", "[/u]"))
            {
                editorHasFocus = true;
                onTabEdited(tab);
            }
        }

        if (ImGui.MenuItem("Strikethrough ([s])"u8, "Ctrl+Shift+S"u8))
        {
            if (tab.WrapOrUnwrapSelection("[s]", "[/s]"))
            {
                editorHasFocus = true;
                onTabEdited(tab);
            }
        }

        if (TryFindColorTagAtCursor(tab, out int ctxLine, out int ctxArgStart, out int ctxArgLen, out uint ctxAbgr))
        {
            if (ImGui.MenuItem("Pick Color for [color=...]..."u8))
            {
                OpenColorPickerForTag(
                    tab,
                    ctxLine,
                    ctxArgStart,
                    ctxArgLen,
                    ctxAbgr,
                    new float2(LastCaretScreenPos.X, LastCaretScreenPos.Y + _editorLineHeight + 4.0f));
                editorHasFocus = true;
            }
        }

        if (ImGui.MenuItem("Text Color ([color=#...])"u8))
        {
            if (tab.WrapOrUnwrapSelection("[color=#ff5577]", "[/color]"))
            {
                editorHasFocus = true;
                onTabEdited(tab);
                if (TryFindColorTagNearCursorOrSelection(tab, out int newLine, out int newArgStart, out int newArgLen, out uint newAbgr))
                {
                    OpenColorPickerForTag(
                        tab,
                        newLine,
                        newArgStart,
                        newArgLen,
                        newAbgr,
                        new float2(LastCaretScreenPos.X, LastCaretScreenPos.Y + _editorLineHeight + 4.0f));
                }
            }
        }

        if (ImGui.MenuItem("Wave Effect ([wave])"u8))
        {
            if (tab.WrapOrUnwrapSelection("[wave]", "[/wave]"))
            {
                editorHasFocus = true;
                onTabEdited(tab);
            }
        }

        if (ImGui.MenuItem("Shake Effect ([shake])"u8))
        {
            if (tab.WrapOrUnwrapSelection("[shake]", "[/shake]"))
            {
                editorHasFocus = true;
                onTabEdited(tab);
            }
        }

        ImGui.Separator();

        if (ImGui.MenuItem("Cut"u8, "Ctrl+X"u8))
        {
            if (tab.HasSelection)
            {
                copyToClipboard?.Invoke(tab.GetSelectedText());
                tab.DeleteSelection(recordUndo: true);
                editorHasFocus = true;
                onTabEdited(tab);
            }
            else if (tab.CutCurrentLine(out string cutLine))
            {
                copyToClipboard?.Invoke(cutLine);
                editorHasFocus = true;
                onTabEdited(tab);
            }
        }

        if (ImGui.MenuItem("Copy"u8, "Ctrl+C"u8))
        {
            string toCopy = tab.HasSelection
                ? tab.GetSelectedText()
                : (tab.Lines[tab.CursorLine] + "\n");
            copyToClipboard?.Invoke(toCopy);
            editorHasFocus = true;
        }

        if (ImGui.MenuItem("Paste"u8, "Ctrl+V"u8))
        {
            string? clip = pasteFromClipboard?.Invoke();
            if (!string.IsNullOrEmpty(clip))
            {
                tab.InsertTextAtCursor(clip.Replace("\r\n", "\n").Replace('\r', '\n'));
                editorHasFocus = true;
                onTabEdited(tab);
            }
        }

        ImGui.EndPopup();
    }

    public void OpenColorPickerForTag(
        OpenScriptTab tab,
        int line,
        int argStartCol,
        int argLength,
        uint packedAbgr,
        float2 screenAnchorPos)
    {
        MuteRichText.UnpackAbgr(packedAbgr, out byte r, out byte g, out byte b, out byte a);
        _colorPickerTabPath = tab.FullPath;
        _colorPickerLine = line;
        _colorPickerTagOpenCol = FindEnclosingTagOpenBracketCol(tab, line, argStartCol);
        _colorPickerArgStartCol = argStartCol;
        _colorPickerArgLength = argLength;
        _colorPickerExpectedRevision = tab.Revision;
        _colorPickerRgba = new float4(r / 255.0f, g / 255.0f, b / 255.0f, a / 255.0f);
        _colorPickerPopupAnchorPos = screenAnchorPos;
        _colorPickerUndoRecordedForSession = false;
        _openColorPickerPopupNextFrame = true;
    }

    private static int FindEnclosingTagOpenBracketCol(OpenScriptTab tab, int line, int argStartCol)
    {
        if (line < 0 || line >= tab.Lines.Count || argStartCol <= 0)
            return -1;

        string lineStr = tab.Lines[line] ?? string.Empty;
        int start = Math.Min(argStartCol, lineStr.Length) - 1;
        for (int k = start; k >= 0; k--)
        {
            char c = lineStr[k];
            if (c == ']')
                return -1;
            if (c == '[')
                return k;
        }

        return -1;
    }

    private bool TrySyncColorPickerTargetWithTab(OpenScriptTab tab)
    {
        if (!string.Equals(_colorPickerTabPath, tab.FullPath, StringComparison.OrdinalIgnoreCase) ||
            _colorPickerLine < 0 ||
            _colorPickerLine >= tab.Lines.Count)
        {
            return false;
        }

        if (tab.Revision == _colorPickerExpectedRevision)
            return true;

        if (_colorPickerTagOpenCol < 0)
            return false;

        string lineStr = tab.Lines[_colorPickerLine] ?? string.Empty;
        if (_colorPickerTagOpenCol >= lineStr.Length || lineStr[_colorPickerTagOpenCol] != '[')
            return false;

        int closeIdx = -1;
        for (int k = _colorPickerTagOpenCol + 1; k < lineStr.Length; k++)
        {
            char c = lineStr[k];
            if (c is '[' or '\r' or '\n')
                break;
            if (c == ']')
            {
                closeIdx = k;
                break;
            }
        }

        if (closeIdx < 0)
            return false;

        ReadOnlySpan<char> tagSlice = lineStr.AsSpan(_colorPickerTagOpenCol, closeIdx - _colorPickerTagOpenCol + 1);
        if (!MuteRichText.TryInspectColorOpenTag(tagSlice, out _, out int argOffset, out int argLen, out uint syncedAbgr) ||
            _colorPickerTagOpenCol + argOffset != _colorPickerArgStartCol)
        {
            return false;
        }

        MuteRichText.UnpackAbgr(syncedAbgr, out byte r, out byte g, out byte b, out byte a);
        _colorPickerRgba = new float4(r / 255.0f, g / 255.0f, b / 255.0f, a / 255.0f);
        _colorPickerArgLength = argLen;
        _colorPickerExpectedRevision = tab.Revision;
        _colorPickerUndoRecordedForSession = false;
        return true;
    }

    private void RebuildVisibleColorSwatches(
        OpenScriptTab tab,
        int firstVis,
        int lastVis,
        float2 winPos,
        float innerWidth,
        float innerHeight)
    {
        _visibleColorSwatches.Clear();
        if (tab.DocumentKind != MuteDocumentKind.MuteScript || tab.Parsed.LineTokens.Count == 0)
            return;

        float textStartX = _editorContentScreenOrigin.X + _editorGutterWidth + 6.0f;
        float codeMinX = winPos.X + _editorGutterWidth + 1.0f;
        float codeMaxX = winPos.X + innerWidth;
        float swatchSize = Math.Clamp(_editorLineHeight - 6.0f, 9.0f, 14.0f);

        for (int visIdx = firstVis; visIdx < lastVis; visIdx++)
        {
            float rowY = _editorContentScreenOrigin.Y + 2.0f + visIdx * _editorLineHeight;
            if (rowY + _editorLineHeight < winPos.Y || rowY > winPos.Y + innerHeight)
                continue;

            var vRow = _visualRows[visIdx];
            int lineIdx = vRow.LogicalLine;
            if (lineIdx < 0 || lineIdx >= tab.Parsed.LineTokens.Count || lineIdx >= tab.Lines.Count)
                continue;

            string lineStr = tab.Lines[lineIdx] ?? string.Empty;
            float rowTextStartX = textStartX + vRow.WrapIndentVisualCols * _editorCharWidth;
            var tokens = tab.Parsed.LineTokens[lineIdx];

            for (int t = 0; t < tokens.Count; t++)
            {
                var tok = tokens[t];
                if (tok.Kind is not (MuteTokenKind.DialogueString or MuteTokenKind.UnclosedString) ||
                    string.IsNullOrEmpty(tok.Text) ||
                    !tok.Text.Contains('['))
                {
                    continue;
                }

                MuteInlineDialogue.ScanTagSpans(tok.Text, _inlineTagSpansScratch);
                for (int s = 0; s < _inlineTagSpansScratch.Count; s++)
                {
                    var span = _inlineTagSpansScratch[s];
                    if (!span.IsValid || span.Kind != MuteInlineTagKind.RichTextStyle)
                        continue;

                    ReadOnlySpan<char> rawSlice = tok.Text.AsSpan(span.RawTokenOffset, span.RawTokenLength);
                    if (!MuteRichText.TryInspectColorOpenTag(rawSlice, out int eqOffset, out int argOffset, out int argLen, out uint abgr))
                        continue;

                    int tagStartCol = tok.StartCol + span.RawTokenOffset;
                    int eqCol = tagStartCol + eqOffset;
                    if (eqCol < vRow.StartCol || eqCol >= vRow.EndCol)
                        continue;

                    float eqStartX = rowTextStartX + GetVisualColumn(lineStr, eqCol, vRow.StartCol) * _editorCharWidth;
                    float eqCenterX = eqStartX + _editorCharWidth * 0.5f;
                    float centerY = rowY + _editorLineHeight * 0.5f;

                    float2 sMin = new(MathF.Round(eqCenterX - swatchSize * 0.5f), MathF.Round(centerY - swatchSize * 0.5f));
                    float2 sMax = new(sMin.X + swatchSize, sMin.Y + swatchSize);

                    if (sMax.X < codeMinX || sMin.X > codeMaxX)
                        continue;

                    _visibleColorSwatches.Add(new EditorColorSwatchHitRegion(
                        Line: lineIdx,
                        TagStartCol: tagStartCol,
                        TagLength: span.RawTokenLength,
                        ArgStartCol: tagStartCol + argOffset,
                        ArgLength: argLen,
                        PackedAbgr: abgr,
                        RectMin: sMin,
                        RectMax: sMax));
                }
            }
        }
    }

    private void DrawVisibleColorSwatches(ImDrawListPtr dl, float2 mousePos)
    {
        for (int i = 0; i < _visibleColorSwatches.Count; i++)
        {
            var sw = _visibleColorSwatches[i];
            bool hovered = mousePos.X >= sw.RectMin.X && mousePos.X <= sw.RectMax.X &&
                           mousePos.Y >= sw.RectMin.Y && mousePos.Y <= sw.RectMax.Y;

            MuteRichText.UnpackAbgr(sw.PackedAbgr, out byte r, out byte g, out byte b, out byte a);
            if (a < 255)
            {
                float midX = (sw.RectMin.X + sw.RectMax.X) * 0.5f;
                float midY = (sw.RectMin.Y + sw.RectMax.Y) * 0.5f;
                uint checkerDark = MuteStudioTheme.PackCol(70, 74, 86, 255);
                uint checkerLight = MuteStudioTheme.PackCol(150, 156, 170, 255);
                dl.AddRectFilled(sw.RectMin, new float2(midX, midY), checkerLight, 2.0f);
                dl.AddRectFilled(new float2(midX, sw.RectMin.Y), new float2(sw.RectMax.X, midY), checkerDark, 2.0f);
                dl.AddRectFilled(new float2(sw.RectMin.X, midY), new float2(midX, sw.RectMax.Y), checkerDark, 2.0f);
                dl.AddRectFilled(new float2(midX, midY), sw.RectMax, checkerLight, 2.0f);
            }

            dl.AddRectFilled(sw.RectMin, sw.RectMax, MuteRichText.PackAbgr(r, g, b, a), 2.5f);
            uint borderCol = hovered
                ? MuteStudioTheme.PackCol(255, 255, 255, 255)
                : MuteStudioTheme.PackCol(220, 226, 240, 210);
            dl.AddRect(sw.RectMin, sw.RectMax, borderCol, 2.5f, ImDrawFlags.None, hovered ? 1.5f : 1.0f);
        }
    }

    private void DrawColorPickerPopup(
        OpenScriptTab tab,
        ref bool editorHasFocus,
        Action<OpenScriptTab> onTabEdited)
    {
        if (_openColorPickerPopupNextFrame)
        {
            ImGui.SetNextWindowPos(_colorPickerPopupAnchorPos, ImGuiCond.Appearing);
            ImGui.OpenPopup("##RichTextColorPickerPopup"u8);
            _openColorPickerPopupNextFrame = false;
        }

        IsColorPickerPopupOpen = ImGui.BeginPopup("##RichTextColorPickerPopup"u8);
        if (!IsColorPickerPopupOpen)
            return;

        if (!TrySyncColorPickerTargetWithTab(tab))
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            IsColorPickerPopupOpen = false;
            return;
        }

        ImGui.Text("Rich Text Color ([color=...])"u8);
        ImGui.Separator();

        var pickerFlags = ImGuiColorEditFlags.AlphaBar |
                          ImGuiColorEditFlags.AlphaPreviewHalf |
                          ImGuiColorEditFlags.DisplayHex |
                          ImGuiColorEditFlags.DisplayRGB |
                          ImGuiColorEditFlags.PickerHueWheel;

        float4 colorVal = _colorPickerRgba;
        ImGui.SetNextItemWidth(220.0f);
        if (ImGui.ColorPicker4("##RichTextColorWheel"u8, ref colorVal, pickerFlags))
        {
            ApplyColorPickerSelection(tab, colorVal, onTabEdited);
        }

        ImGui.Spacing();
        ImGui.TextDisabled("Named Presets:"u8);
        var presets = MuteRichText.PresetColors;
        for (int i = 0; i < presets.Count; i++)
        {
            var (presetName, presetAbgr) = presets[i];
            MuteRichText.UnpackAbgr(presetAbgr, out byte pr, out byte pg, out byte pb, out byte pa);
            float4 presetVec = new(pr / 255.0f, pg / 255.0f, pb / 255.0f, pa / 255.0f);

            ImGui.PushID(i);
            if (ImGui.ColorButton("##PresetSwatch"u8, presetVec, ImGuiColorEditFlags.NoTooltip, new float2(19.0f, 19.0f)))
            {
                ApplyColorPickerSelection(tab, presetVec, onTabEdited);
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"{presetName} ({MuteRichText.FormatColorHex(presetAbgr)})");
            }
            ImGui.PopID();

            if (i < presets.Count - 1)
                ImGui.SameLine(0.0f, 4.0f);
        }

        ImGui.Spacing();
        if (ImGui.Button("Done"u8, new float2(-1.0f, 0.0f)))
        {
            editorHasFocus = true;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    public bool ApplyColorPickerSelection(OpenScriptTab tab, float4 rgba01, Action<OpenScriptTab>? onTabEdited = null)
    {
        if (!TrySyncColorPickerTargetWithTab(tab))
        {
            return false;
        }

        _colorPickerRgba = rgba01;
        byte r = (byte)Math.Clamp((int)MathF.Round(rgba01.X * 255.0f), 0, 255);
        byte g = (byte)Math.Clamp((int)MathF.Round(rgba01.Y * 255.0f), 0, 255);
        byte b = (byte)Math.Clamp((int)MathF.Round(rgba01.Z * 255.0f), 0, 255);
        byte a = (byte)Math.Clamp((int)MathF.Round(rgba01.W * 255.0f), 0, 255);
        string newHex = MuteRichText.FormatColorHex(MuteRichText.PackAbgr(r, g, b, a));

        bool recordUndo = !_colorPickerUndoRecordedForSession;
        if (tab.ReplaceSpanOnLine(_colorPickerLine, _colorPickerArgStartCol, _colorPickerArgLength, newHex, recordUndo))
        {
            _colorPickerUndoRecordedForSession = true;
            _colorPickerArgLength = newHex.Length;
            _colorPickerExpectedRevision = tab.Revision;
            onTabEdited?.Invoke(tab);
            return true;
        }

        return false;
    }

    private bool TryFindColorTagAtCursor(
        OpenScriptTab tab,
        out int outLine,
        out int outArgStartCol,
        out int outArgLength,
        out uint outAbgr)
    {
        return TryFindColorTagOnLineContainingCol(
            tab,
            tab.CursorLine,
            tab.CursorCol,
            out outLine,
            out outArgStartCol,
            out outArgLength,
            out outAbgr);
    }

    private bool TryFindColorTagNearCursorOrSelection(
        OpenScriptTab tab,
        out int outLine,
        out int outArgStartCol,
        out int outArgLength,
        out uint outAbgr)
    {
        if (tab.HasSelection)
        {
            var (sLine, sCol, _, _) = tab.GetOrderedSelection();
            if (sCol > 0 && TryFindColorTagOnLineContainingCol(tab, sLine, sCol - 1, out outLine, out outArgStartCol, out outArgLength, out outAbgr))
                return true;
        }

        if (tab.CursorCol > 0 &&
            TryFindColorTagOnLineContainingCol(tab, tab.CursorLine, tab.CursorCol - 1, out outLine, out outArgStartCol, out outArgLength, out outAbgr))
        {
            return true;
        }

        return TryFindColorTagAtCursor(tab, out outLine, out outArgStartCol, out outArgLength, out outAbgr);
    }

    private bool TryFindColorTagOnLineContainingCol(
        OpenScriptTab tab,
        int lineIdx,
        int col,
        out int outLine,
        out int outArgStartCol,
        out int outArgLength,
        out uint outAbgr)
    {
        outLine = -1;
        outArgStartCol = -1;
        outArgLength = 0;
        outAbgr = 0;

        if (tab.DocumentKind != MuteDocumentKind.MuteScript ||
            lineIdx < 0 ||
            lineIdx >= tab.Parsed.LineTokens.Count)
        {
            return false;
        }

        var tokens = tab.Parsed.LineTokens[lineIdx];
        for (int t = 0; t < tokens.Count; t++)
        {
            var tok = tokens[t];
            if (tok.Kind is not (MuteTokenKind.DialogueString or MuteTokenKind.UnclosedString) ||
                string.IsNullOrEmpty(tok.Text) ||
                !tok.Text.Contains('['))
            {
                continue;
            }

            MuteInlineDialogue.ScanTagSpans(tok.Text, _inlineTagSpansScratch);
            for (int s = 0; s < _inlineTagSpansScratch.Count; s++)
            {
                var span = _inlineTagSpansScratch[s];
                if (!span.IsValid || span.Kind != MuteInlineTagKind.RichTextStyle)
                    continue;

                int tagStart = tok.StartCol + span.RawTokenOffset;
                int tagEnd = tagStart + span.RawTokenLength;
                if (col < tagStart || col > tagEnd)
                    continue;

                ReadOnlySpan<char> rawSlice = tok.Text.AsSpan(span.RawTokenOffset, span.RawTokenLength);
                if (MuteRichText.TryInspectColorOpenTag(rawSlice, out _, out int argOffset, out int argLen, out uint abgr))
                {
                    outLine = lineIdx;
                    outArgStartCol = tagStart + argOffset;
                    outArgLength = argLen;
                    outAbgr = abgr;
                    return true;
                }
            }
        }

        return false;
    }

    private void DrawFloatingFindBar(
        OpenScriptTab tab,
        float2 winPos,
        float innerWidth,
        Action onCursorClicked)
    {
        float barWidth = Math.Clamp(innerWidth - _editorGutterWidth - 20.0f, 190.0f, 320.0f);
        const float barHeight = 26.0f;

        float2 barMin = new(winPos.X + innerWidth - barWidth - 8.0f, winPos.Y + 6.0f);
        float2 barMax = new(barMin.X + barWidth, barMin.Y + barHeight);
        _lastFindBarMin = barMin;
        _lastFindBarMax = barMax;

        var fgDl = ImGui.GetForegroundDrawList();
        fgDl.PushClipRect(barMin, barMax, false);

        fgDl.AddRectFilled(barMin, barMax, MuteStudioTheme.FindBarBgColor, 3.0f);
        uint borderCol = IsFindBarFocused
            ? MuteStudioTheme.TabActiveAccentColor
            : MuteStudioTheme.FindBarBorderColor;
        fgDl.AddRect(barMin, barMax, borderCol, 3.0f);

        var io = ImGui.GetIO();
        float2 mp = io.MousePos;
        bool mouseClicked = ImGui.IsMouseClicked(ImGuiMouseButton.Left);

        float btnW = 20.0f;
        float closeMinX = barMax.X - btnW - 4.0f;
        float nextMinX = closeMinX - btnW - 2.0f;
        float prevMinX = nextMinX - btnW - 2.0f;

        float2 prevMin = new(prevMinX, barMin.Y + 3.0f);
        float2 prevMax = new(prevMinX + btnW, barMax.Y - 3.0f);
        float2 nextMin = new(nextMinX, barMin.Y + 3.0f);
        float2 nextMax = new(nextMinX + btnW, barMax.Y - 3.0f);
        float2 closeMin = new(closeMinX, barMin.Y + 3.0f);
        float2 closeMax = new(closeMinX + btnW, barMax.Y - 3.0f);

        bool hoverBar = mp.X >= barMin.X && mp.X <= barMax.X && mp.Y >= barMin.Y && mp.Y <= barMax.Y;
        bool hoverPrev = hoverBar && mp.X >= prevMin.X && mp.X <= prevMax.X && mp.Y >= prevMin.Y && mp.Y <= prevMax.Y;
        bool hoverNext = hoverBar && mp.X >= nextMin.X && mp.X <= nextMax.X && mp.Y >= nextMin.Y && mp.Y <= nextMax.Y;
        bool hoverClose = hoverBar && mp.X >= closeMin.X && mp.X <= closeMax.X && mp.Y >= closeMin.Y && mp.Y <= closeMax.Y;

        if (hoverBar)
        {
            ImGui.SetMouseCursor((hoverPrev || hoverNext || hoverClose) ? ImGuiMouseCursor.Hand : ImGuiMouseCursor.TextInput);
        }

        if (hoverPrev)
            fgDl.AddRectFilled(prevMin, prevMax, MuteStudioTheme.TabHoverBgColor, 2.0f);
        if (hoverNext)
            fgDl.AddRectFilled(nextMin, nextMax, MuteStudioTheme.TabHoverBgColor, 2.0f);
        if (hoverClose)
            fgDl.AddRectFilled(closeMin, closeMax, MuteStudioTheme.TabCloseHoverBgColor, 2.0f);

        string countStr = _findMatches.Count > 0
            ? $"{Math.Clamp(_currentFindMatchIndex + 1, 1, _findMatches.Count)}/{_findMatches.Count}"
            : "0/0";
        float countWidth = ImGui.CalcTextSize(countStr).X;
        float countX = prevMinX - countWidth - 8.0f;

        float textY = barMin.Y + 5.0f;
        uint textCol = MuteStudioTheme.TabActiveTextColor;
        uint mutedCol = MuteStudioTheme.TabInactiveTextColor;

        string displayQuery = string.IsNullOrEmpty(_findQuery)
            ? "Find..."
            : (IsFindBarFocused ? _findQuery + "|" : _findQuery);
        uint queryCol = string.IsNullOrEmpty(_findQuery) && !IsFindBarFocused ? mutedCol : textCol;

        fgDl.PushClipRect(new float2(barMin.X + 6.0f, barMin.Y), new float2(MathF.Max(barMin.X + 20.0f, countX - 4.0f), barMax.Y), true);
        fgDl.AddText(new float2(barMin.X + 8.0f, textY), queryCol, displayQuery);
        fgDl.PopClipRect();

        fgDl.AddText(new float2(countX, textY), _findMatches.Count > 0 ? mutedCol : MuteStudioTheme.PackCol(235, 110, 110, 255), countStr);
        fgDl.AddText(new float2(prevMin.X + 6.0f, textY), hoverPrev ? textCol : mutedCol, "<"u8);
        fgDl.AddText(new float2(nextMin.X + 6.0f, textY), hoverNext ? textCol : mutedCol, ">"u8);
        fgDl.AddText(new float2(closeMin.X + 6.0f, textY), hoverClose ? textCol : mutedCol, "x"u8);

        fgDl.PopClipRect();

        if (mouseClicked && hoverBar)
        {
            if (hoverClose)
            {
                CloseFindBar();
            }
            else if (hoverPrev)
            {
                FindNext(tab, forward: false);
                onCursorClicked();
            }
            else if (hoverNext)
            {
                FindNext(tab, forward: true);
                onCursorClicked();
            }
            else
            {
                IsFindBarFocused = true;
            }
        }
    }

    private void UpdateEditorContextualHighlights(OpenScriptTab tab)
    {
        ActiveHighlightWord = string.Empty;
        ActiveDelimiterMatch = null;

        if (tab.CursorLine < 0 || tab.CursorLine >= tab.Lines.Count)
            return;

        string curLine = tab.Lines[tab.CursorLine] ?? string.Empty;

        // 1. Word / Occurrence Highlighting
        if (tab.HasSelection)
        {
            var (sLine, sCol, eLine, eCol) = tab.GetOrderedSelection();
            if (sLine == eLine && (eCol - sCol) is >= 2 and <= 64)
            {
                string selected = tab.Lines[sLine].Substring(sCol, eCol - sCol);
                bool allIdent = true;
                for (int i = 0; i < selected.Length; i++)
                {
                    if (!IsIdentifierChar(selected[i]))
                    {
                        allIdent = false;
                        break;
                    }
                }

                if (allIdent)
                {
                    ActiveHighlightWord = selected;
                }
            }
        }
        else if (curLine.Length > 0)
        {
            int probeCol = -1;
            if (tab.CursorCol < curLine.Length && IsIdentifierChar(curLine[tab.CursorCol]))
                probeCol = tab.CursorCol;
            else if (tab.CursorCol > 0 && tab.CursorCol <= curLine.Length && IsIdentifierChar(curLine[tab.CursorCol - 1]))
                probeCol = tab.CursorCol - 1;

            if (probeCol >= 0)
            {
                int wStart = probeCol;
                while (wStart > 0 && IsIdentifierChar(curLine[wStart - 1]))
                    wStart--;

                int wEnd = probeCol + 1;
                while (wEnd < curLine.Length && IsIdentifierChar(curLine[wEnd]))
                    wEnd++;

                if (wEnd - wStart >= 2)
                {
                    string word = curLine.Substring(wStart, wEnd - wStart);
                    if (!string.Equals(word, "char", StringComparison.Ordinal))
                    {
                        ActiveHighlightWord = word;
                    }
                }
            }
        }

        // 2. Matching *...* Directive and "..." Quote Delimiter Highlighting
        int openStarCol = -1;
        int openQuoteCol = -1;
        for (int c = 0; c < curLine.Length; c++)
        {
            char ch = curLine[c];
            if (openQuoteCol >= 0)
            {
                if (ch == '\\' && c + 1 < curLine.Length)
                {
                    c++;
                    continue;
                }

                if (ch == '"')
                {
                    int closeQuoteCol = c;
                    if (tab.CursorCol == openQuoteCol || tab.CursorCol == openQuoteCol + 1 ||
                        tab.CursorCol == closeQuoteCol || tab.CursorCol == closeQuoteCol + 1)
                    {
                        ActiveDelimiterMatch = (tab.CursorLine, openQuoteCol, closeQuoteCol);
                        return;
                    }
                    openQuoteCol = -1;
                }
                continue;
            }

            if (ch == '/' && c + 1 < curLine.Length && curLine[c + 1] == '/')
                break;

            if (ch == '"')
            {
                openQuoteCol = c;
            }
            else if (ch == '*')
            {
                if (openStarCol < 0)
                {
                    openStarCol = c;
                }
                else
                {
                    int closeStarCol = c;
                    if (tab.CursorCol == openStarCol || tab.CursorCol == openStarCol + 1 ||
                        tab.CursorCol == closeStarCol || tab.CursorCol == closeStarCol + 1)
                    {
                        ActiveDelimiterMatch = (tab.CursorLine, openStarCol, closeStarCol);
                        return;
                    }
                    openStarCol = -1;
                }
            }
        }
    }

    private void DrawDialogueTokenWithInlineTagColors(
        ImDrawListPtr dl,
        string fullLine,
        in MuteToken tok,
        MuteParsedScript parsed,
        List<MuteInlineTagSpan> tagSpans,
        int overlapStart,
        int overlapEnd,
        int rowStartCol,
        float textStartX,
        float textY,
        uint baseTextColor)
    {
        int tokStart = tok.StartCol;
        int curCol = overlapStart;

        for (int i = 0; i < tagSpans.Count && curCol < overlapEnd; i++)
        {
            var span = tagSpans[i];
            int tagStartCol = tokStart + span.RawTokenOffset;
            int tagEndCol = tagStartCol + span.RawTokenLength;

            if (tagEndCol <= curCol)
                continue;

            // Plain dialogue text before this tag
            if (tagStartCol > curCol)
            {
                int plainEnd = Math.Min(tagStartCol, overlapEnd);
                DrawTextWithTabExpansion(dl, fullLine, curCol, plainEnd - curCol, rowStartCol, textStartX, textY, _editorCharWidth, baseTextColor);
                curCol = plainEnd;
            }

            // Highlighted inline tag (/p, /p=1000, /s, {var})
            if (curCol < overlapEnd && curCol < tagEndCol)
            {
                int visTagEnd = Math.Min(tagEndCol, overlapEnd);
                uint tagColor;
                if (!span.IsValid)
                {
                    tagColor = MuteStudioTheme.InvalidInlineTagColor;
                }
                else if (span.Kind == MuteInlineTagKind.Interpolation)
                {
                    string varName = tok.Text.Substring(span.RawTokenOffset + 1, Math.Max(0, span.RawTokenLength - 2)).Trim();
                    tagColor = (parsed.DeclaredVariables.Contains(varName) || parsed.Characters.ContainsKey(varName))
                        ? MuteStudioTheme.InterpolationTagColor
                        : MuteStudioTheme.InvalidInlineTagColor;
                }
                else if (span.Kind == MuteInlineTagKind.RichTextStyle)
                {
                    if (MuteRichText.TryInspectColorOpenTag(
                            tok.Text.AsSpan(span.RawTokenOffset, span.RawTokenLength),
                            out int eqOffset,
                            out int argOffset,
                            out int argLen,
                            out uint parsedAbgr))
                    {
                        int argStartCol = tagStartCol + argOffset;
                        int argEndCol = argStartCol + argLen;
                        int eqCol = tagStartCol + eqOffset;
                        MuteRichText.UnpackAbgr(parsedAbgr, out byte cr, out byte cg, out byte cb, out _);
                        // Ensure dark colors stay readable against the dark code editor background while showing true tint
                        byte readableR = (byte)Math.Max((int)cr, 52);
                        byte readableG = (byte)Math.Max((int)cg, 52);
                        byte readableB = (byte)Math.Max((int)cb, 62);
                        uint valueTintCol = MuteRichText.PackAbgr(readableR, readableG, readableB, 255);

                        // Draw "[color" up to '=' (leaving '=' slot clear for the inline color swatch)
                        int beforeEqEnd = Math.Min(eqCol, visTagEnd);
                        if (beforeEqEnd > curCol)
                        {
                            DrawTextWithTabExpansion(dl, fullLine, curCol, beforeEqEnd - curCol, rowStartCol, textStartX, textY, _editorCharWidth, MuteStudioTheme.RichTextStyleTagColor);
                            curCol = beforeEqEnd;
                        }

                        // Skip drawing '=' character itself since the clickable color swatch renders cleanly over its cell
                        int afterEqCol = Math.Min(eqCol + 1, visTagEnd);
                        if (afterEqCol > curCol)
                        {
                            curCol = afterEqCol;
                        }

                        // Any whitespace between '=' and color argument
                        int prefixEnd = Math.Min(argStartCol, visTagEnd);
                        if (prefixEnd > curCol)
                        {
                            DrawTextWithTabExpansion(dl, fullLine, curCol, prefixEnd - curCol, rowStartCol, textStartX, textY, _editorCharWidth, MuteStudioTheme.RichTextStyleTagColor);
                            curCol = prefixEnd;
                        }

                        int argVisEnd = Math.Min(argEndCol, visTagEnd);
                        if (argVisEnd > curCol)
                        {
                            DrawTextWithTabExpansion(dl, fullLine, curCol, argVisEnd - curCol, rowStartCol, textStartX, textY, _editorCharWidth, valueTintCol);
                            curCol = argVisEnd;
                        }

                        if (visTagEnd > curCol)
                        {
                            DrawTextWithTabExpansion(dl, fullLine, curCol, visTagEnd - curCol, rowStartCol, textStartX, textY, _editorCharWidth, MuteStudioTheme.RichTextStyleTagColor);
                            curCol = visTagEnd;
                        }
                        continue;
                    }

                    tagColor = MuteStudioTheme.RichTextStyleTagColor;
                }
                else
                {
                    tagColor = MuteStudioTheme.InlineDialogueTagColor;
                }
                DrawTextWithTabExpansion(dl, fullLine, curCol, visTagEnd - curCol, rowStartCol, textStartX, textY, _editorCharWidth, tagColor);
                curCol = visTagEnd;
            }
        }

        // Remaining plain dialogue text after the last tag
        if (curCol < overlapEnd)
        {
            DrawTextWithTabExpansion(dl, fullLine, curCol, overlapEnd - curCol, rowStartCol, textStartX, textY, _editorCharWidth, baseTextColor);
        }
    }

    public static int GetVisualColumn(string line, int logicalCol, int startLogicalCol = 0)
    {
        if (string.IsNullOrEmpty(line))
            return Math.Max(0, logicalCol - startLogicalCol);

        if (!line.Contains('\t'))
            return Math.Max(0, logicalCol - startLogicalCol);

        int clampedStart = Math.Clamp(startLogicalCol, 0, line.Length);
        int absStartVis = 0;
        for (int i = 0; i < clampedStart; i++)
        {
            absStartVis += (line[i] == '\t')
                ? (EditorTabSize - (absStartVis % EditorTabSize))
                : 1;
        }

        int clampedEnd = Math.Clamp(logicalCol, clampedStart, line.Length);
        int absEndVis = absStartVis;
        for (int i = clampedStart; i < clampedEnd; i++)
        {
            absEndVis += (line[i] == '\t')
                ? (EditorTabSize - (absEndVis % EditorTabSize))
                : 1;
        }

        if (logicalCol > line.Length)
        {
            absEndVis += (logicalCol - line.Length);
        }

        return Math.Max(0, absEndVis - absStartVis);
    }

    public static int MapVisualOffsetToLogicalCol(string line, int startLogicalCol, int maxLogicalCol, float visualOffsetCols)
    {
        int safeStart = Math.Max(0, startLogicalCol);
        int safeMax = Math.Max(safeStart, maxLogicalCol);
        if (visualOffsetCols <= 0.0f || string.IsNullOrEmpty(line))
            return safeStart;

        if (!line.Contains('\t'))
        {
            int raw = safeStart + (int)MathF.Round(visualOffsetCols);
            return Math.Clamp(raw, safeStart, safeMax);
        }

        int absStartVis = GetVisualColumn(line, safeStart, 0);
        float targetAbsVis = absStartVis + visualOffsetCols;

        int curAbsVis = absStartVis;
        int limit = Math.Min(safeMax, line.Length);
        for (int i = safeStart; i < limit; i++)
        {
            int charWidth = (line[i] == '\t')
                ? (EditorTabSize - (curAbsVis % EditorTabSize))
                : 1;
            float midPoint = curAbsVis + charWidth * 0.5f;
            if (targetAbsVis < midPoint)
                return i;
            curAbsVis += charWidth;
        }

        return limit;
    }

    public static void DrawTextWithTabExpansion(
        ImDrawListPtr dl,
        string fullLine,
        int sliceStartLogicalCol,
        int sliceLength,
        int rowStartLogicalCol,
        float textStartX,
        float textY,
        float charWidth,
        uint color)
    {
        if (sliceLength <= 0 || sliceStartLogicalCol >= fullLine.Length)
            return;

        int endCol = Math.Min(fullLine.Length, sliceStartLogicalCol + sliceLength);
        int segStart = sliceStartLogicalCol;
        while (segStart < endCol)
        {
            if (fullLine[segStart] == '\t')
            {
                segStart++;
                continue;
            }

            int segEnd = segStart + 1;
            while (segEnd < endCol && fullLine[segEnd] != '\t')
                segEnd++;

            float segX = textStartX + GetVisualColumn(fullLine, segStart, rowStartLogicalCol) * charWidth;
            string sub = fullLine.Substring(segStart, segEnd - segStart);
            dl.AddText(new float2(segX, textY), color, sub);
            segStart = segEnd;
        }
    }

    private static bool IsIdentifierChar(char c) =>
        char.IsLetterOrDigit(c) || c == '_';

    private void DrawFloatingCompletionPopup(
        OpenScriptTab tab,
        MuteProject project,
        bool quickSuggestions,
        float2 winPos,
        float innerWidth,
        float innerHeight,
        Action<OpenScriptTab> onTabEdited,
        MuteProjectScriptIndex? scriptIndex = null)
    {
        const int maxVisibleRows = 7;
        int totalItems = _completions.Count;
        int visibleCount = Math.Min(maxVisibleRows, totalItems);
        if (visibleCount <= 0)
            return;

        float rowHeight = _editorLineHeight + 2.0f;
        float popupWidth = Math.Clamp(innerWidth - _editorGutterWidth - 16.0f, 220.0f, 360.0f);
        float popupHeight = visibleCount * rowHeight + 8.0f;

        float minX = winPos.X + _editorGutterWidth + 4.0f;
        float maxX = MathF.Max(minX, winPos.X + innerWidth - popupWidth - 4.0f);
        float popupX = Math.Clamp(LastCaretScreenPos.X, minX, maxX);

        float popupY = LastCaretScreenPos.Y + _editorLineHeight + 3.0f;
        if (popupY + popupHeight > winPos.Y + innerHeight &&
            LastCaretScreenPos.Y - popupHeight - 3.0f >= winPos.Y)
        {
            popupY = LastCaretScreenPos.Y - popupHeight - 3.0f;
        }

        _lastPopupMin = new float2(popupX, popupY);
        _lastPopupMax = new float2(popupX + popupWidth, popupY + popupHeight);

        var fgDl = ImGui.GetForegroundDrawList();
        fgDl.PushClipRect(_lastPopupMin, _lastPopupMax, false);

        fgDl.AddRectFilled(_lastPopupMin, _lastPopupMax, MuteStudioTheme.CompletionPopupBgColor);
        fgDl.AddRect(_lastPopupMin, _lastPopupMax, MuteStudioTheme.CompletionPopupBorderColor);

        // Compute visible window around _selectedCompletionIndex
        int startIndex = 0;
        if (_selectedCompletionIndex >= visibleCount)
        {
            startIndex = Math.Min(_selectedCompletionIndex - visibleCount + 1, totalItems - visibleCount);
        }

        var io = ImGui.GetIO();
        float2 mp = io.MousePos;
        bool mouseClicked = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        int clickedRowIndex = -1;

        uint labelCol = MuteStudioTheme.PackCol(240, 242, 248, 255);
        uint detailCol = MuteStudioTheme.PackCol(145, 152, 168, 255);

        for (int i = 0; i < visibleCount; i++)
        {
            int itemIdx = startIndex + i;
            var item = _completions[itemIdx];

            float rowTop = popupY + 4.0f + i * rowHeight;
            float2 rowMin = new(popupX + 2.0f, rowTop);
            float2 rowMax = new(popupX + popupWidth - 2.0f, rowTop + rowHeight);

            bool isHovered = mp.X >= rowMin.X && mp.X <= rowMax.X &&
                             mp.Y >= rowMin.Y && mp.Y <= rowMax.Y;
            bool isSelected = (itemIdx == _selectedCompletionIndex);

            if (isSelected)
            {
                fgDl.AddRectFilled(rowMin, rowMax, MuteStudioTheme.CompletionSelectedRowColor);
            }
            else if (isHovered)
            {
                fgDl.AddRectFilled(rowMin, rowMax, MuteStudioTheme.CompletionHoverRowColor);
            }

            if (isHovered && mouseClicked)
            {
                clickedRowIndex = itemIdx;
            }

            uint badgeCol = MuteStudioTheme.GetColorForCompletionKind(item.Kind);
            float textY = rowTop + 2.0f;
            fgDl.AddText(new float2(rowMin.X + 6.0f, textY), badgeCol, item.Badge);

            float labelX = rowMin.X + 6.0f + 7 * _editorCharWidth;
            fgDl.AddText(new float2(labelX, textY), labelCol, item.Label);

            if (!string.IsNullOrEmpty(item.Detail))
            {
                float detailWidth = ImGui.CalcTextSize(item.Detail).X;
                float detailX = rowMax.X - detailWidth - 8.0f;
                float minDetailX = labelX + (item.Label.Length + 2) * _editorCharWidth;
                if (detailX >= minDetailX)
                {
                    fgDl.AddText(new float2(detailX, textY), detailCol, item.Detail);
                }
            }
        }

        fgDl.PopClipRect();

        if (clickedRowIndex >= 0)
        {
            _selectedCompletionIndex = clickedRowIndex;
            AcceptSelectedCompletion(tab, project, quickSuggestions, onTabEdited, scriptIndex);
        }
    }

    private void EnsureVisualRowsUpToDate(OpenScriptTab tab, bool wordWrap, int wrapCols)
    {
        int safeWrapCols = Math.Max(8, wrapCols);
        string? firstLine = tab.Lines.Count > 0 ? tab.Lines[0] : null;
        string? lastLine = tab.Lines.Count > 0 ? tab.Lines[^1] : null;

        if (ReferenceEquals(_lastRebuiltTab, tab) &&
            _lastRebuiltRevision == tab.Revision &&
            _lastRebuiltWordWrap == wordWrap &&
            _lastRebuiltWrapCols == safeWrapCols &&
            _lastRebuiltLinesCount == tab.Lines.Count &&
            ReferenceEquals(_lastRebuiltFirstLine, firstLine) &&
            ReferenceEquals(_lastRebuiltLastLine, lastLine) &&
            _visualRows.Count > 0)
        {
            return;
        }

        RebuildVisualRows(tab, wordWrap, safeWrapCols);
        _lastRebuiltTab = tab;
        _lastRebuiltRevision = tab.Revision;
        _lastRebuiltWordWrap = wordWrap;
        _lastRebuiltWrapCols = safeWrapCols;
        _lastRebuiltLinesCount = tab.Lines.Count;
        _lastRebuiltFirstLine = firstLine;
        _lastRebuiltLastLine = lastLine;
    }

    public static int CalculateLineIndentVisualCols(string line, int tabSize = EditorTabSize)
    {
        if (string.IsNullOrEmpty(line))
            return 0;

        int safeTabSize = Math.Max(1, tabSize);
        int visCols = 0;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\t')
            {
                visCols += safeTabSize - (visCols % safeTabSize);
            }
            else if (c == ' ')
            {
                visCols++;
            }
            else
            {
                break;
            }
        }

        return visCols;
    }

    public static void ComputeLineIndentLevels(
        IReadOnlyList<string> lines,
        List<int> outIndentLevels,
        int tabSize = EditorTabSize)
    {
        outIndentLevels.Clear();
        int count = lines.Count;
        if (count == 0)
            return;

        int safeTabSize = Math.Max(1, tabSize);
        for (int i = 0; i < count; i++)
        {
            string line = lines[i] ?? string.Empty;
            if (string.IsNullOrWhiteSpace(line))
            {
                outIndentLevels.Add(-1);
            }
            else
            {
                outIndentLevels.Add(CalculateLineIndentVisualCols(line, safeTabSize) / safeTabSize);
            }
        }

        for (int i = 0; i < count; i++)
        {
            if (outIndentLevels[i] >= 0)
                continue;

            int prevIdx = i - 1;
            while (prevIdx >= 0 && outIndentLevels[prevIdx] < 0)
                prevIdx--;

            int nextIdx = i + 1;
            while (nextIdx < count && outIndentLevels[nextIdx] < 0)
                nextIdx++;

            int prevLevel = prevIdx >= 0 ? outIndentLevels[prevIdx] : 0;
            int nextLevel = nextIdx < count ? outIndentLevels[nextIdx] : 0;

            int effectiveFromPrev = prevLevel;
            if (prevIdx >= 0)
            {
                string prevTrimmed = (lines[prevIdx] ?? string.Empty).TrimEnd();
                if (prevTrimmed.EndsWith('{') || prevTrimmed.EndsWith('[') || prevTrimmed.EndsWith(':'))
                {
                    effectiveFromPrev = prevLevel + 1;
                }
            }

            int effectiveFromNext = nextLevel;
            if (nextIdx < count)
            {
                string nextTrimmed = (lines[nextIdx] ?? string.Empty).TrimStart();
                if (nextTrimmed.StartsWith('}') || nextTrimmed.StartsWith(']'))
                {
                    effectiveFromNext = nextLevel + 1;
                }
            }

            int inherited = (prevIdx >= 0 && nextIdx < count)
                ? Math.Max(effectiveFromPrev, effectiveFromNext)
                : (prevIdx >= 0 ? effectiveFromPrev : effectiveFromNext);

            for (int k = i; k < nextIdx && k < count; k++)
            {
                outIndentLevels[k] = Math.Max(0, inherited);
            }
            i = Math.Max(i, nextIdx - 1);
        }
    }

    private void RebuildVisualRows(OpenScriptTab tab, bool wordWrap, int wrapCols)
    {
        _visualRows.Clear();
        int safeWrapCols = Math.Max(8, wrapCols);
        int maxCols = 1;

        ComputeLineIndentLevels(tab.Lines, _lineIndentLevelsScratch, EditorTabSize);

        for (int lineIdx = 0; lineIdx < tab.Lines.Count; lineIdx++)
        {
            string line = tab.Lines[lineIdx] ?? string.Empty;
            int indentLevel = lineIdx < _lineIndentLevelsScratch.Count ? _lineIndentLevelsScratch[lineIdx] : 0;
            int totalVisCols = GetVisualColumn(line, line.Length, 0);
            if (totalVisCols > maxCols)
                maxCols = totalVisCols;

            if (!wordWrap || totalVisCols <= safeWrapCols)
            {
                _visualRows.Add(new EditorVisualRow(
                    lineIdx,
                    0,
                    line.Length,
                    IsFirstSubRow: true,
                    IsLastSubRow: true,
                    WrapIndentVisualCols: 0,
                    IndentLevel: indentLevel));
                continue;
            }

            int baseHangCols = CalculateLineIndentVisualCols(line, EditorTabSize);
            int hangCols = Math.Clamp(baseHangCols, 0, Math.Max(0, safeWrapCols - 8));

            int start = 0;
            bool first = true;
            while (start < line.Length)
            {
                int rowWrapIndent = first ? 0 : hangCols;
                int availCols = Math.Max(8, safeWrapCols - rowWrapIndent);
                int remVis = GetVisualColumn(line, line.Length, start);
                if (remVis <= availCols)
                {
                    _visualRows.Add(new EditorVisualRow(
                        lineIdx,
                        start,
                        line.Length,
                        first,
                        IsLastSubRow: true,
                        WrapIndentVisualCols: rowWrapIndent,
                        IndentLevel: indentLevel));
                    break;
                }

                // Advance logical index until sub-row visual width reaches availCols
                int absVis = GetVisualColumn(line, start, 0);
                int rowVis = 0;
                int maxEnd = start;
                while (maxEnd < line.Length)
                {
                    int cw = (line[maxEnd] == '\t')
                        ? (EditorTabSize - (absVis % EditorTabSize))
                        : 1;
                    if (rowVis + cw > availCols && maxEnd > start)
                        break;
                    rowVis += cw;
                    absVis += cw;
                    maxEnd++;
                }

                int breakAt = -1;
                for (int k = maxEnd - 1; k > start; k--)
                {
                    if (line[k] == ' ' || line[k] == '\t')
                    {
                        breakAt = k + 1;
                        break;
                    }
                }

                if (breakAt <= start)
                {
                    breakAt = Math.Max(start + 1, maxEnd);
                }

                _visualRows.Add(new EditorVisualRow(
                    lineIdx,
                    start,
                    breakAt,
                    first,
                    IsLastSubRow: false,
                    WrapIndentVisualCols: rowWrapIndent,
                    IndentLevel: indentLevel));
                start = breakAt;
                first = false;
            }
        }

        if (_visualRows.Count == 0)
        {
            _visualRows.Add(new EditorVisualRow(0, 0, 0, IsFirstSubRow: true, IsLastSubRow: true));
        }

        _cachedMaxCols = maxCols;
    }

    private int FindVisualRowForCursor(int cursorLine, int cursorCol)
    {
        for (int i = 0; i < _visualRows.Count; i++)
        {
            var r = _visualRows[i];
            if (r.LogicalLine != cursorLine)
                continue;

            if (r.IsLastSubRow)
            {
                if (cursorCol >= r.StartCol && cursorCol <= r.EndCol)
                    return i;
            }
            else
            {
                if (cursorCol >= r.StartCol && cursorCol < r.EndCol)
                    return i;
            }
        }

        return 0;
    }

    private (int Line, int Col) ResolveMousePositionToLogical(OpenScriptTab tab, float2 mp, float2 winPos)
    {
        int rawVisRow = (int)MathF.Floor((mp.Y - _editorContentScreenOrigin.Y - 2.0f) / _editorLineHeight);
        if (rawVisRow < 0)
        {
            return (0, 0);
        }

        if (rawVisRow >= _visualRows.Count)
        {
            var lastRow = _visualRows[^1];
            return (lastRow.LogicalLine, lastRow.EndCol);
        }

        var vRow = _visualRows[rawVisRow];
        int clickedLine = vRow.LogicalLine;
        int clickedCol = vRow.StartCol;

        if (mp.X >= winPos.X + _editorGutterWidth)
        {
            float relX = mp.X - (_editorContentScreenOrigin.X + _editorGutterWidth + 6.0f);
            float visOffsetCols = MathF.Max(0.0f, (relX / _editorCharWidth) - vRow.WrapIndentVisualCols);
            int maxColOnSubRow = vRow.IsLastSubRow
                ? vRow.EndCol
                : Math.Max(vRow.StartCol, vRow.EndCol - 1);
            string lineStr = (clickedLine >= 0 && clickedLine < tab.Lines.Count)
                ? (tab.Lines[clickedLine] ?? string.Empty)
                : string.Empty;
            clickedCol = MapVisualOffsetToLogicalCol(lineStr, vRow.StartCol, maxColOnSubRow, visOffsetCols);
        }

        return (clickedLine, clickedCol);
    }

    private static bool TryExtractJumpTargetAt(OpenScriptTab tab, int line, int col, out string storylineName)
    {
        storylineName = string.Empty;
        if (tab.DocumentKind != MuteDocumentKind.MuteScript || line < 0 || line >= tab.Parsed.LineTokens.Count)
            return false;

        var tokens = tab.Parsed.LineTokens[line];
        for (int i = 0; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            if (tok.Kind != MuteTokenKind.KeywordJump)
                continue;

            for (int j = i + 1; j < tokens.Count; j++)
            {
                var next = tokens[j];
                if (next.Kind == MuteTokenKind.Whitespace)
                    continue;

                if (next.Kind == MuteTokenKind.DialogueString && next.Text.Length >= 2)
                {
                    int spanStart = tok.StartCol;
                    int spanEnd = next.StartCol + next.Text.Length;
                    if (col >= spanStart && col <= spanEnd)
                    {
                        string inner = next.Text[1..^1].Trim();
                        if (!string.IsNullOrEmpty(inner))
                        {
                            storylineName = inner;
                            return true;
                        }
                    }
                }
                break;
            }
        }

        return false;
    }

    private static (List<string> BareTokens, List<string> ScriptFullPaths) CollectDraggedDslAndScripts(
        MuteProject project,
        IReadOnlyList<string> draggedRelativePaths)
    {
        var bareTokens = new List<string>();
        var scriptFullPaths = new List<string>();

        foreach (string rel in draggedRelativePaths)
        {
            string norm = MuteProjectFileOperations.NormalizeRelativePath(rel);
            var entry = project.Entries.FirstOrDefault(e => string.Equals(e.RelativePath, norm, StringComparison.OrdinalIgnoreCase));
            if (entry == null || entry.IsDirectory)
                continue;

            if (OpenScriptTab.IsEditableTextFile(entry.FileName))
            {
                scriptFullPaths.Add(entry.FullPath);
            }
            else if (MuteProjectFileOperations.TryGetDslInfo(project, entry, out string bare, out _))
            {
                bareTokens.Add(bare);
            }
        }

        return (bareTokens, scriptFullPaths);
    }

    private void DrawEditorBottomBar(OpenScriptTab tab, float height, int? livePlayLine = null, Action? onFormatRequested = null)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(8.0f, 4.0f));
        bool open = ImGui.BeginChild(
            "##EditorBottomBar",
            new float2(0, height),
            ImGuiChildFlags.Borders,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (open)
        {
            string curLineStr = (tab.CursorLine >= 0 && tab.CursorLine < tab.Lines.Count)
                ? (tab.Lines[tab.CursorLine] ?? string.Empty)
                : string.Empty;
            int visCol = GetVisualColumn(curLineStr, tab.CursorCol, 0);

            string info = livePlayLine.HasValue
                ? $"PLAY LIVE: Ln {livePlayLine.Value + 1}  |  Cursor: Ln {tab.CursorLine + 1}, Col {visCol + 1}"
                : $"Ln {tab.CursorLine + 1}, Col {visCol + 1}  |  Tab: {EditorTabSize}";
            if (tab.HasSelection)
            {
                int selLen = tab.GetSelectedCharCount();
                info += $"  |  Selected: {selLen} chars";
            }

            if (IsFindBarOpen && !string.IsNullOrEmpty(_findQuery))
            {
                info += $"  |  Matches: {_findMatches.Count}";
            }

            if (MathF.Abs(ZoomScale - 1.0f) > 0.01f)
            {
                info += $"  |  Zoom: {(int)MathF.Round(ZoomScale * 100.0f)}%";
            }

            ImGui.Text(info);

            if (onFormatRequested != null)
            {
                float btnWidth = ImGui.CalcTextSize("Format"u8).X + 14.0f;
                float rightX = ImGui.GetWindowWidth() - btnWidth - 8.0f;
                if (rightX > ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + 12.0f)
                {
                    ImGui.SameLine(rightX);
                    if (ImGui.SmallButton("Format"u8))
                    {
                        onFormatRequested();
                    }
                    if (ImGui.IsItemHovered())
                    {
                        string fmtTip = tab.DocumentKind switch
                        {
                            MuteDocumentKind.ProjectJson => "Format project.mute.json (Shift+Alt+F)",
                            MuteDocumentKind.MuteIgnore => "Format .muteignore Rules (Shift+Alt+F)",
                            MuteDocumentKind.MuteCredits => "Trim .mcredits Trailing Whitespace (Shift+Alt+F)",
                            _ => "Format .mscript Document (Shift+Alt+F)"
                        };
                        ImGui.SetTooltip(fmtTip);
                    }
                }
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }
}
