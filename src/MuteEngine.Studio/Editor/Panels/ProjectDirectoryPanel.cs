using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Project;
using MuteEngine.Runtime.Audio;
using MuteEngine.Runtime.Rendering;

namespace MuteEngine.Studio.Editor.Panels;

public sealed class ProjectDirectoryPanel
{
    private const float DragThresholdPixels = 4.5f;
    private const double AutoExpandHoverSeconds = 0.45;

    private readonly HashSet<string> _selectedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _collapsedFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<MuteAssetEntry> _visibleEntries = new();
    private readonly Dictionary<string, (float2 Min, float2 Max)> _lastRowScreenBounds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte> _lastRenderedEntryAlphas = new(StringComparer.OrdinalIgnoreCase);

    private string? _primarySelectedPath;
    private string? _rangeAnchorPath;
    private int _pendingScrollToVisibleIndex = -1;
    private int _collapseRevision;
    private string _cachedVisibleProjectRoot = string.Empty;
    private int _cachedVisibleRegistryVersion = -1;
    private int _cachedVisibleCollapseRevision = -1;
    private string _cachedVisibleFilter = "\0";
    private bool _cachedArtStudioScopeOnly;

    // Quick filter search bar state
    private readonly ImInputString _filterInputBuffer = new(128, ""u8);
    private string _filterQuery = string.Empty;

    // Inline row rename state
    private readonly ImInputString _renameInputBuffer = new(192, ""u8);
    private string? _renamingRelativePath;
    private bool _focusRenameInputNextFrame;
    private bool _renameHadActiveFocus;

    // Internal Cut / Copy clipboard state
    private readonly List<string> _clipboardPaths = new();
    private bool _clipboardIsCut;

    // Internal Drag-and-Drop state (shared across ProjectDirectoryPanel & ScriptEditorPanel)
    private string? _dragCandidatePath;
    private float2 _dragPressPos;
    private bool _pendingPlainSelectOnRelease;
    private bool _isDragging;
    private readonly List<string> _draggedRelativePaths = new();
    private string? _hoveredDropFolderRelative;
    private bool _hoveredDropFolderValid;
    private string? _autoExpandHoverFolder;
    private double _autoExpandHoverStartSeconds;
    private bool _externalDropConsumed;

    // Context menu & Delete confirmation modal state
    private bool _openContextPopupNextFrame;
    private bool _openDeleteModalNextFrame;
    private readonly List<string> _pendingDeletePaths = new();

    // Header button bounds & hover thumbnail state (exposed for UI & headless verification)
    private float2 _lastNewScriptBtnMin;
    private float2 _lastNewScriptBtnMax;
    private float2 _lastNewFolderBtnMin;
    private float2 _lastNewFolderBtnMax;
    private float2 _lastDeleteBtnMin;
    private float2 _lastDeleteBtnMax;
    private float2 _lastRefreshBtnMin;
    private float2 _lastRefreshBtnMax;

    public Func<string, bool, bool> TrashHandler { get; set; } = OsShellIntegration.MoveToRecycleBin;
    public Action<string> FileExplorerLauncher { get; set; } = path => _ = OsShellIntegration.RevealInFileExplorer(path);

    public IReadOnlyCollection<string> SelectedPaths => _selectedPaths;
    public string? PrimarySelectedPath => _primarySelectedPath;
    public int SelectionRevision { get; private set; }
    public IReadOnlyList<MuteAssetEntry> VisibleEntries => _visibleEntries;
    public string FilterQuery => _filterQuery;
    public bool IsInlineRenaming => !string.IsNullOrEmpty(_renamingRelativePath);
    public string? RenamingRelativePath => _renamingRelativePath;
    public IReadOnlyList<string> ClipboardPaths => _clipboardPaths;
    public bool IsClipboardCut => _clipboardIsCut;
    public bool IsDragging => _isDragging;
    public IReadOnlyList<string> DraggedRelativePaths => _draggedRelativePaths;
    public string? DragExternalOverlayHint { get; set; }
    public bool IsDeleteModalOpen { get; private set; }
    public bool IsImageThumbnailVisible { get; private set; }
    public string? LastThumbnailRelativePath { get; private set; }
    public IReadOnlyDictionary<string, byte> LastRenderedEntryAlphas => _lastRenderedEntryAlphas;

    public float2 LastNewScriptButtonCenter => (_lastNewScriptBtnMin + _lastNewScriptBtnMax) * 0.5f;
    public float2 LastNewFolderButtonCenter => (_lastNewFolderBtnMin + _lastNewFolderBtnMax) * 0.5f;
    public float2 LastDeleteButtonCenter => (_lastDeleteBtnMin + _lastDeleteBtnMax) * 0.5f;
    public float2 LastRefreshButtonCenter => (_lastRefreshBtnMin + _lastRefreshBtnMax) * 0.5f;

    public bool TryGetRowScreenCenter(string relativePath, out float2 center)
    {
        string norm = MuteProjectFileOperations.NormalizeRelativePath(relativePath);
        if (_lastRowScreenBounds.TryGetValue(norm, out var bounds))
        {
            center = (bounds.Min + bounds.Max) * 0.5f;
            return true;
        }
        center = default;
        return false;
    }

    public bool IsFolderCollapsed(string relativePath) =>
        _collapsedFolders.Contains(MuteProjectFileOperations.NormalizeRelativePath(relativePath));

    public void SetFolderCollapsed(string relativePath, bool collapsed)
    {
        string norm = MuteProjectFileOperations.NormalizeRelativePath(relativePath);
        if (string.IsNullOrEmpty(norm))
            return;
        bool changed = collapsed
            ? _collapsedFolders.Add(norm)
            : _collapsedFolders.Remove(norm);
        if (changed)
            _collapseRevision++;
    }

    public void ExpandAll()
    {
        if (_collapsedFolders.Count > 0)
        {
            _collapsedFolders.Clear();
            _collapseRevision++;
        }
    }

    public void CollapseAll(MuteProject project)
    {
        _collapsedFolders.Clear();
        foreach (var entry in project.Entries)
        {
            if (entry.IsDirectory)
                _collapsedFolders.Add(entry.RelativePath);
        }
        _collapseRevision++;
    }

    public void SetFilterQuery(string? query)
    {
        _filterQuery = (query ?? string.Empty).Trim();
        _filterInputBuffer.Value16 = _filterQuery;
    }

    public void ResetWorkspaceState()
    {
        _selectedPaths.Clear();
        _primarySelectedPath = null;
        _rangeAnchorPath = null;
        SelectionRevision++;

        _collapsedFolders.Clear();
        _collapseRevision++;

        _clipboardPaths.Clear();
        _clipboardIsCut = false;

        _pendingDeletePaths.Clear();
        _openDeleteModalNextFrame = false;
        _openContextPopupNextFrame = false;
        IsDeleteModalOpen = false;

        _visibleEntries.Clear();
        _lastRowScreenBounds.Clear();
        _pendingScrollToVisibleIndex = -1;
        _cachedVisibleProjectRoot = string.Empty;
        _cachedVisibleRegistryVersion = -1;
        _cachedVisibleCollapseRevision = -1;
        _cachedVisibleFilter = "\0";

        IsImageThumbnailVisible = false;
        LastThumbnailRelativePath = null;

        SetFilterQuery(string.Empty);
        CancelInlineRename();
        CancelDrag();
    }

    public void SelectSingle(MuteProject project, string relativePath, ref string selectedDirectoryRelative)
    {
        string norm = MuteProjectFileOperations.NormalizeRelativePath(relativePath);
        _selectedPaths.Clear();
        if (!string.IsNullOrEmpty(norm))
        {
            _selectedPaths.Add(norm);
            _primarySelectedPath = norm;
            _rangeAnchorPath = norm;
            SyncSelectedDropDirectory(project, norm, ref selectedDirectoryRelative);
        }
        else
        {
            _primarySelectedPath = null;
            _rangeAnchorPath = null;
        }
        SelectionRevision++;
    }

    public void SetSelection(MuteProject project, IEnumerable<string> relativePaths, ref string selectedDirectoryRelative)
    {
        _selectedPaths.Clear();
        string? last = null;
        foreach (string raw in relativePaths)
        {
            string norm = MuteProjectFileOperations.NormalizeRelativePath(raw);
            if (!string.IsNullOrEmpty(norm))
            {
                _selectedPaths.Add(norm);
                last = norm;
            }
        }
        _primarySelectedPath = last;
        _rangeAnchorPath = last;
        SelectionRevision++;
        if (last != null)
            SyncSelectedDropDirectory(project, last, ref selectedDirectoryRelative);
    }

    public bool BeginInlineRename(string relativePath, Action<string>? onStatusMessage = null)
    {
        string norm = MuteProjectFileOperations.NormalizeRelativePath(relativePath);
        if (string.IsNullOrEmpty(norm) || MuteProjectFileOperations.IsProtectedRelativePath(norm))
        {
            onStatusMessage?.Invoke($"Cannot rename core project path '{norm}'.");
            return false;
        }

        string fileName = Path.GetFileName(norm.Replace('/', Path.DirectorySeparatorChar));
        _renamingRelativePath = norm;
        _renameInputBuffer.Value16 = fileName;
        _focusRenameInputNextFrame = true;
        _renameHadActiveFocus = false;
        return true;
    }

    public void SetInlineRenameBufferForTesting(string newName)
    {
        _renameInputBuffer.Value16 = newName ?? string.Empty;
    }

    public void CancelInlineRename()
    {
        _renamingRelativePath = null;
        _focusRenameInputNextFrame = false;
        _renameHadActiveFocus = false;
    }

    public bool CommitInlineRename(
        MuteProject project,
        ref string selectedDirectoryRelative,
        Action<IReadOnlyList<MutePathMoveRecord>> onPathsMovedOrRenamed,
        Action<string> onStatusMessage)
    {
        if (string.IsNullOrEmpty(_renamingRelativePath))
            return false;

        string targetRel = _renamingRelativePath;
        string proposedName = _renameInputBuffer.ToString().Trim();
        CancelInlineRename();

        if (string.IsNullOrWhiteSpace(proposedName))
            return false;

        if (!MuteProjectFileOperations.TryRenameEntry(project, targetRel, proposedName, out var moveRecord, out string err))
        {
            onStatusMessage(err);
            return false;
        }

        if (!string.Equals(moveRecord.OldRelativePath, moveRecord.NewRelativePath, StringComparison.Ordinal))
        {
            ReplacePathInSelectionAndClipboard(moveRecord);
            SyncSelectedDropDirectory(project, moveRecord.NewRelativePath, ref selectedDirectoryRelative);
            onPathsMovedOrRenamed([moveRecord]);
            onStatusMessage($"Renamed '{moveRecord.OldRelativePath}' -> '{moveRecord.NewRelativePath}'.");
        }

        return true;
    }

    public void CompleteExternalDrop()
    {
        ResetDragState();
        _externalDropConsumed = true;
    }

    public void CancelDrag()
    {
        ResetDragState();
        _externalDropConsumed = false;
    }

    private void ResetDragState()
    {
        _dragCandidatePath = null;
        _pendingPlainSelectOnRelease = false;
        _isDragging = false;
        _draggedRelativePaths.Clear();
        _hoveredDropFolderRelative = null;
        _hoveredDropFolderValid = false;
        _autoExpandHoverFolder = null;
        DragExternalOverlayHint = null;
    }

    public void RequestDeleteSelected(Action<string>? onStatusMessage = null)
    {
        var deletable = GetDeletableSelectedPaths();
        if (deletable.Count == 0)
        {
            onStatusMessage?.Invoke("Select a non-protected file or folder to move to the Recycle Bin.");
            return;
        }

        _pendingDeletePaths.Clear();
        _pendingDeletePaths.AddRange(deletable);
        _openDeleteModalNextFrame = true;
    }

    public int ConfirmPendingDeleteImmediately(
        MuteProject project,
        ref string selectedDirectoryRelative,
        Action<IReadOnlyList<MuteDeletedEntryRecord>> onPathsDeleted,
        Action<string> onStatusMessage)
    {
        if (_pendingDeletePaths.Count == 0)
        {
            var deletable = GetDeletableSelectedPaths();
            _pendingDeletePaths.AddRange(deletable);
        }

        if (_pendingDeletePaths.Count == 0)
            return 0;

        int requestedCount = _pendingDeletePaths.Count;
        var deleted = MuteProjectFileOperations.DeleteEntries(project, _pendingDeletePaths, TrashHandler);
        _pendingDeletePaths.Clear();
        _openDeleteModalNextFrame = false;

        if (deleted.Count > 0)
        {
            foreach (var d in deleted)
            {
                RemoveDeletedPathFromState(d.RelativePath, d.IsDirectory);
            }

            EnsureValidDropDirectory(project, ref selectedDirectoryRelative);
            onPathsDeleted(deleted);
            if (deleted.Count < requestedCount)
            {
                onStatusMessage($"Moved {deleted.Count} of {requestedCount} item(s) to the Recycle Bin (some items could not be moved).");
            }
            else
            {
                onStatusMessage(deleted.Count == 1
                    ? $"Moved '{deleted[0].RelativePath}' to the Recycle Bin."
                    : $"Moved {deleted.Count} items to the Recycle Bin.");
            }
        }
        else
        {
            onStatusMessage("Failed to move selected item(s) to the Recycle Bin.");
        }

        return deleted.Count;
    }

    public (string RelativePath, string FullPath) CreateNewFolderInteractive(
        MuteProject project,
        ref string selectedDirectoryRelative,
        bool startInlineRename,
        Action<string> onStatusMessage)
    {
        string parentRel = string.IsNullOrWhiteSpace(selectedDirectoryRelative) ? "assets" : selectedDirectoryRelative;
        SetFolderCollapsed(parentRel, collapsed: false);
        ExpandAncestors(parentRel);

        var created = MuteProjectFileOperations.CreateNewFolder(project, parentRel, "new_folder");
        SelectSingle(project, created.RelativePath, ref selectedDirectoryRelative);
        if (startInlineRename)
            BeginInlineRename(created.RelativePath);

        onStatusMessage($"Created folder '{created.RelativePath}/'.");
        return created;
    }

    public (string RelativePath, string FullPath) CreateNewScriptInteractive(
        MuteProject project,
        ref string selectedDirectoryRelative,
        bool openInEditor,
        bool startInlineRename,
        Action<string> onOpenScript,
        Action<string> onStatusMessage)
    {
        string targetParent = (selectedDirectoryRelative.Equals("scripts", StringComparison.OrdinalIgnoreCase) ||
                               selectedDirectoryRelative.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase))
            ? selectedDirectoryRelative
            : "scripts";

        SetFolderCollapsed("scripts", collapsed: false);
        ExpandAncestors(targetParent);
        SetFolderCollapsed(targetParent, collapsed: false);

        var created = MuteProjectFileOperations.CreateNewScript(project, targetParent, "new_script.mscript");
        if (openInEditor)
            onOpenScript(created.FullPath);

        SelectSingle(project, created.RelativePath, ref selectedDirectoryRelative);
        if (startInlineRename)
            BeginInlineRename(created.RelativePath);

        onStatusMessage($"Created script '{created.RelativePath}'.");
        return created;
    }

    public int CutSelected(Action<string> onStatusMessage)
    {
        var movable = _selectedPaths
            .Where(p => !MuteProjectFileOperations.IsProtectedRelativePath(p))
            .ToList();
        var topLevel = MuteProjectFileOperations.FilterTopLevelRelativePaths(movable);
        if (topLevel.Count == 0)
        {
            onStatusMessage("Cannot cut protected core project folders or project.mute.json.");
            return 0;
        }

        _clipboardPaths.Clear();
        _clipboardPaths.AddRange(topLevel);
        _clipboardIsCut = true;
        onStatusMessage(topLevel.Count == 1
            ? $"Cut '{topLevel[0]}' — select destination folder and press Ctrl+V."
            : $"Cut {topLevel.Count} items — select destination folder and press Ctrl+V.");
        return topLevel.Count;
    }

    public int CopySelected(Action<string> onStatusMessage)
    {
        var copyable = _selectedPaths
            .Where(p => !string.Equals(p, MuteProject.ProjectFileName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var topLevel = MuteProjectFileOperations.FilterTopLevelRelativePaths(copyable);
        if (topLevel.Count == 0)
        {
            onStatusMessage("Select a file or folder to copy.");
            return 0;
        }

        _clipboardPaths.Clear();
        _clipboardPaths.AddRange(topLevel);
        _clipboardIsCut = false;
        onStatusMessage(topLevel.Count == 1
            ? $"Copied '{topLevel[0]}' to project clipboard."
            : $"Copied {topLevel.Count} items to project clipboard.");
        return topLevel.Count;
    }

    public int PasteIntoDirectory(
        MuteProject project,
        ref string selectedDirectoryRelative,
        Action<IReadOnlyList<MutePathMoveRecord>> onPathsMovedOrRenamed,
        Action onAssetsChanged,
        Action<string> onStatusMessage)
    {
        if (_clipboardPaths.Count == 0)
            return 0;

        EnsureValidDropDirectory(project, ref selectedDirectoryRelative);
        string targetFolderRel = selectedDirectoryRelative;
        ExpandAncestors(targetFolderRel);
        SetFolderCollapsed(targetFolderRel, collapsed: false);

        if (_clipboardIsCut)
        {
            var moved = MuteProjectFileOperations.MoveEntries(project, _clipboardPaths, targetFolderRel);
            _clipboardPaths.Clear();
            _clipboardIsCut = false;

            if (moved.Count > 0)
            {
                SetSelection(project, moved.Select(m => m.NewRelativePath), ref selectedDirectoryRelative);
                onPathsMovedOrRenamed(moved);
                onStatusMessage(moved.Count == 1
                    ? $"Moved '{moved[0].OldRelativePath}' -> '{moved[0].NewRelativePath}'."
                    : $"Moved {moved.Count} items into '{targetFolderRel}/'.");
            }
            else
            {
                onStatusMessage($"Nothing moved (items may already be in '{targetFolderRel}/' or target is invalid).");
            }
            return moved.Count;
        }
        else
        {
            var copiedRels = MuteProjectFileOperations.CopyEntries(project, _clipboardPaths, targetFolderRel);
            if (copiedRels.Count > 0)
            {
                SetSelection(project, copiedRels, ref selectedDirectoryRelative);
                onAssetsChanged();
                onStatusMessage(copiedRels.Count == 1
                    ? $"Pasted '{copiedRels[0]}'."
                    : $"Pasted {copiedRels.Count} items into '{targetFolderRel}/'.");
            }
            return copiedRels.Count;
        }
    }

    public int DuplicateSelected(
        MuteProject project,
        ref string selectedDirectoryRelative,
        Action onAssetsChanged,
        Action<string> onStatusMessage)
    {
        var targets = MuteProjectFileOperations.FilterTopLevelRelativePaths(
            _selectedPaths.Where(p => !MuteProjectFileOperations.IsProtectedRelativePath(p)));
        if (targets.Count == 0)
        {
            onStatusMessage("Select a non-protected file or folder to duplicate (Ctrl+D).");
            return 0;
        }

        var createdRels = MuteProjectFileOperations.DuplicateEntries(project, targets);
        if (createdRels.Count > 0)
        {
            SetSelection(project, createdRels, ref selectedDirectoryRelative);
            onAssetsChanged();
            onStatusMessage(createdRels.Count == 1
                ? $"Duplicated -> '{createdRels[0]}'."
                : $"Duplicated {createdRels.Count} items.");
        }
        return createdRels.Count;
    }

    public void OpenSelectedFileLocation(MuteProject project, string selectedDirectoryRelative, Action<string> onStatusMessage)
    {
        string targetFullPath = project.RootDirectory;
        if (!string.IsNullOrEmpty(_primarySelectedPath))
        {
            try
            {
                targetFullPath = MuteProjectFileOperations.ResolveSafeFullPath(project, _primarySelectedPath);
            }
            catch
            {
                targetFullPath = project.RootDirectory;
            }
        }
        else if (!string.IsNullOrEmpty(selectedDirectoryRelative))
        {
            try
            {
                targetFullPath = MuteProjectFileOperations.ResolveSafeFullPath(project, selectedDirectoryRelative);
            }
            catch
            {
                targetFullPath = project.RootDirectory;
            }
        }

        FileExplorerLauncher(targetFullPath);
        string relLabel = Path.GetRelativePath(project.RootDirectory, targetFullPath).Replace('\\', '/');
        if (relLabel == ".")
            relLabel = project.RootDirectory;
        onStatusMessage($"Opened file location in System Explorer: {relLabel}");
    }

    public void ProcessKey(
        GlfwKey key,
        GlfwModifier mods,
        MuteProject project,
        MuteAudioService audio,
        ref string selectedDirectoryRelative,
        ref bool projectDirectoryHasFocus,
        ref bool editorHasFocus,
        Action onRefresh,
        Action<string> onOpenScript,
        Action<IReadOnlyList<MutePathMoveRecord>> onPathsMovedOrRenamed,
        Action<IReadOnlyList<MuteDeletedEntryRecord>> onPathsDeleted,
        Action onAssetsChanged,
        Action<string> onCopyToSystemClipboard,
        Action<string> onStatusMessage,
        bool artStudioScopeOnly = false,
        Action<string>? onOpenArtFile = null,
        Action? onCreateNewArtFile = null)
    {
        RebuildVisibleEntries(project, artStudioScopeOnly);

        bool ctrl = (mods & GlfwModifier.Control) != 0;
        bool shift = (mods & GlfwModifier.Shift) != 0;
        bool alt = (mods & GlfwModifier.Alt) != 0;

        if (ctrl && !alt)
        {
            switch (key)
            {
                case GlfwKey.A:
                    SetSelection(project, _visibleEntries.Select(e => e.RelativePath), ref selectedDirectoryRelative);
                    return;

                case GlfwKey.C:
                    if (CopySelected(onStatusMessage) > 0 && !string.IsNullOrEmpty(_primarySelectedPath))
                    {
                        var primaryEntry = FindEntryByRelativePath(project, _primarySelectedPath);
                        if (primaryEntry != null && MuteProjectFileOperations.TryGetDslInfo(project, primaryEntry, out _, out string wrappedDsl))
                            onCopyToSystemClipboard(wrappedDsl);
                        else
                            onCopyToSystemClipboard(_primarySelectedPath);
                    }
                    return;

                case GlfwKey.X:
                    CutSelected(onStatusMessage);
                    return;

                case GlfwKey.V:
                    PasteIntoDirectory(project, ref selectedDirectoryRelative, onPathsMovedOrRenamed, onAssetsChanged, onStatusMessage);
                    return;

                case GlfwKey.D:
                    DuplicateSelected(project, ref selectedDirectoryRelative, onAssetsChanged, onStatusMessage);
                    return;

                case GlfwKey.N:
                    if (shift)
                    {
                        CreateNewFolderInteractive(project, ref selectedDirectoryRelative, startInlineRename: true, onStatusMessage);
                    }
                    else if (artStudioScopeOnly && onCreateNewArtFile != null)
                    {
                        onCreateNewArtFile();
                    }
                    else
                    {
                        CreateNewScriptInteractive(
                            project,
                            ref selectedDirectoryRelative,
                            openInEditor: true,
                            startInlineRename: true,
                            onOpenScript,
                            onStatusMessage);
                        projectDirectoryHasFocus = true;
                        editorHasFocus = false;
                    }
                    return;
            }
        }

        if (alt)
            return;

        switch (key)
        {
            case GlfwKey.Up:
                MoveTreeSelectionByDelta(project, -1, extendRange: shift, ref selectedDirectoryRelative);
                break;

            case GlfwKey.Down:
                MoveTreeSelectionByDelta(project, +1, extendRange: shift, ref selectedDirectoryRelative);
                break;

            case GlfwKey.Left:
            {
                if (string.IsNullOrEmpty(_primarySelectedPath))
                    break;
                var cur = FindEntryByRelativePath(project, _primarySelectedPath);
                if (cur != null && cur.IsDirectory && !IsFolderCollapsed(cur.RelativePath))
                {
                    SetFolderCollapsed(cur.RelativePath, collapsed: true);
                }
                else
                {
                    string parentRel = MuteProjectFileOperations.GetParentRelativePath(_primarySelectedPath);
                    if (!string.IsNullOrEmpty(parentRel))
                        SelectSingle(project, parentRel, ref selectedDirectoryRelative);
                }
                break;
            }

            case GlfwKey.Right:
            {
                if (string.IsNullOrEmpty(_primarySelectedPath))
                    break;
                var cur = FindEntryByRelativePath(project, _primarySelectedPath);
                if (cur != null && cur.IsDirectory && IsFolderCollapsed(cur.RelativePath))
                {
                    SetFolderCollapsed(cur.RelativePath, collapsed: false);
                }
                break;
            }

            case GlfwKey.Enter:
            case GlfwKey.KpEnter:
            {
                if (string.IsNullOrEmpty(_primarySelectedPath))
                    break;
                var entry = FindEntryByRelativePath(project, _primarySelectedPath);
                if (entry != null)
                {
                    ActivateEntryPrimaryAction(
                        project,
                        entry,
                        audio,
                        ref projectDirectoryHasFocus,
                        ref editorHasFocus,
                        onOpenScript,
                        onStatusMessage,
                        onOpenArtFile);
                }
                break;
            }

            case GlfwKey.F2:
                if (!string.IsNullOrEmpty(_primarySelectedPath))
                    BeginInlineRename(_primarySelectedPath, onStatusMessage);
                break;

            case GlfwKey.Delete:
                RequestDeleteSelected(onStatusMessage);
                break;

            case GlfwKey.F5:
                onRefresh();
                onStatusMessage("Refreshed Project Directory asset registry.");
                break;

            case GlfwKey.Escape:
                if (_isDragging)
                {
                    ResetDragState();
                }
                else if (_clipboardIsCut)
                {
                    _clipboardPaths.Clear();
                    _clipboardIsCut = false;
                    onStatusMessage("Cleared pending Cut selection.");
                }
                break;
        }
    }

    public void Draw(
        float x,
        float y,
        float width,
        float height,
        double currentTimeSeconds,
        MuteProject project,
        IReadOnlyList<OpenScriptTab> openTabs,
        MuteAudioService audio,
        IMuteRenderer renderer,
        ref string selectedDirectoryRelative,
        ref bool projectDirectoryHasFocus,
        ref bool editorHasFocus,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action onRefresh,
        Action<string> onOpenScript,
        Action<IReadOnlyList<MutePathMoveRecord>> onPathsMovedOrRenamed,
        Action<IReadOnlyList<MuteDeletedEntryRecord>> onPathsDeleted,
        Action onAssetsChanged,
        Action<string> onCopyToSystemClipboard,
        Action<string> onStatusMessage,
        bool artStudioScopeOnly = false,
        Action<string>? onOpenArtFile = null,
        Action? onCreateNewArtFile = null)
    {
        IsImageThumbnailVisible = false;
        LastThumbnailRelativePath = null;
        _lastRowScreenBounds.Clear();

        EnsureValidDropDirectory(project, ref selectedDirectoryRelative, artStudioScopeOnly);

        ImGui.SetNextWindowPos(new float2(x, y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, height), ImGuiCond.Always);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings |
                    ImGuiWindowFlags.NoBringToFrontOnFocus;

        MuteAssetEntry? hoveredImageEntry = null;

        if (ImGui.Begin("##RightBottomProjectDirectoryPanel", flags))
        {
            DrawHeaderBar(
                project,
                ref selectedDirectoryRelative,
                ref projectDirectoryHasFocus,
                ref editorHasFocus,
                tryGetEngineIcon,
                onRefresh,
                onOpenScript,
                onStatusMessage,
                artStudioScopeOnly,
                onCreateNewArtFile);

            ImGui.Separator();

            DrawQuickFilterBar(ref projectDirectoryHasFocus, ref editorHasFocus);

            RebuildVisibleEntries(project, artStudioScopeOnly);

            if (ImGui.BeginChild("##ProjectFolderTreeChild", new float2(0, 0), ImGuiChildFlags.None, ImGuiWindowFlags.HorizontalScrollbar))
            {
                DrawTreeRows(
                    currentTimeSeconds,
                    project,
                    audio,
                    ref selectedDirectoryRelative,
                    ref projectDirectoryHasFocus,
                    ref editorHasFocus,
                    tryGetEngineIcon,
                    onOpenScript,
                    onPathsMovedOrRenamed,
                    onStatusMessage,
                    out hoveredImageEntry,
                    onOpenArtFile);

                DrawContextMenuPopup(
                    project,
                    audio,
                    ref selectedDirectoryRelative,
                    ref projectDirectoryHasFocus,
                    ref editorHasFocus,
                    onRefresh,
                    onOpenScript,
                    onPathsMovedOrRenamed,
                    onAssetsChanged,
                    onCopyToSystemClipboard,
                    onStatusMessage,
                    artStudioScopeOnly,
                    onOpenArtFile,
                    onCreateNewArtFile);
            }
            ImGui.EndChild();

            DrawDeleteConfirmationModal(
                project,
                openTabs,
                ref selectedDirectoryRelative,
                onPathsDeleted,
                onStatusMessage);
        }
        ImGui.End();

        // Finalize internal drag-and-drop if mouse released this frame
        if (_dragCandidatePath != null && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            if (_isDragging && !_externalDropConsumed)
            {
                if (_hoveredDropFolderRelative != null && _hoveredDropFolderValid)
                {
                    string targetFolder = _hoveredDropFolderRelative;
                    var moved = MuteProjectFileOperations.MoveEntries(project, _draggedRelativePaths, targetFolder);
                    if (moved.Count > 0)
                    {
                        SetFolderCollapsed(targetFolder, collapsed: false);
                        SetSelection(project, moved.Select(m => m.NewRelativePath), ref selectedDirectoryRelative);
                        onPathsMovedOrRenamed(moved);
                        string folderDisplay = string.IsNullOrEmpty(targetFolder) ? "/" : $"{targetFolder}/";
                        onStatusMessage(moved.Count == 1
                            ? $"Moved '{moved[0].OldRelativePath}' -> '{moved[0].NewRelativePath}'."
                            : $"Moved {moved.Count} items into '{folderDisplay}'.");
                    }
                }
            }
            else if (!_isDragging && _pendingPlainSelectOnRelease && !string.IsNullOrEmpty(_dragCandidatePath))
            {
                SelectSingle(project, _dragCandidatePath, ref selectedDirectoryRelative);
            }

            ResetDragState();
        }

        _externalDropConsumed = false;

        if (_isDragging)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Escape))
            {
                ResetDragState();
            }
            else
            {
                DrawForegroundDragPreviewPill(project, tryGetEngineIcon);
            }
        }
        else if (hoveredImageEntry != null && !ImGui.IsPopupOpen(""u8, ImGuiPopupFlags.AnyPopupId))
        {
            DrawForegroundImageHoverThumbnail(project, hoveredImageEntry, renderer);
        }
    }

    private void DrawHeaderBar(
        MuteProject project,
        ref string selectedDirectoryRelative,
        ref bool projectDirectoryHasFocus,
        ref bool editorHasFocus,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action onRefresh,
        Action<string> onOpenScript,
        Action<string> onStatusMessage,
        bool artStudioScopeOnly = false,
        Action? onCreateNewArtFile = null)
    {
        const float iconSize = 16.0f;
        float2 iconDim = new(iconSize, iconSize);
        var style = ImGui.GetStyle();
        float singleBtnW = iconSize + style.FramePadding.X * 2.0f;
        const float spacing = 4.0f;
        float totalButtonsW = singleBtnW * 4.0f + spacing * 3.0f;

        ImGui.AlignTextToFramePadding();
        string dropLabel = string.IsNullOrEmpty(selectedDirectoryRelative) ? "/" : $"{selectedDirectoryRelative}/";
        float availBeforeButtons = MathF.Max(40.0f, ImGui.GetContentRegionAvail().X - totalButtonsW - 8.0f);
        string fullHeader = artStudioScopeOnly
            ? $"ART DIRECTORY ({dropLabel})"
            : $"PROJECT DIRECTORY ({dropLabel})";
        if (ImGui.CalcTextSize(fullHeader).X <= availBeforeButtons)
            ImGui.Text(fullHeader);
        else
            ImGui.Text(artStudioScopeOnly ? "ART DIRECTORY"u8 : "PROJECT DIRECTORY"u8);

        float rightStart = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - totalButtonsW;
        ImGui.SameLine();
        if (rightStart > ImGui.GetCursorPosX())
            ImGui.SetCursorPosX(rightStart);

        // 1. New Script / New Art button
        bool newPrimaryClicked;
        string primaryIconName = artStudioScopeOnly ? "tab_art_studio.webp" : "icon_new_script.webp";
        var (foundNewPrimary, newPrimaryTex) = tryGetEngineIcon(primaryIconName);
        if (foundNewPrimary)
            newPrimaryClicked = ImGui.ImageButton("##ProjNewScriptBtn"u8, newPrimaryTex.TextureRef, iconDim);
        else
            newPrimaryClicked = ImGui.Button(artStudioScopeOnly ? "+A##ProjNewScriptBtn"u8 : "+S##ProjNewScriptBtn"u8);
        _lastNewScriptBtnMin = ImGui.GetItemRectMin();
        _lastNewScriptBtnMax = ImGui.GetItemRectMax();
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(artStudioScopeOnly
                ? $"New Mute Art (.mart) in '{dropLabel}' (Ctrl+N)"
                : "New Script (.mscript) in scripts/ (Ctrl+N)");
        }
        if (newPrimaryClicked)
        {
            projectDirectoryHasFocus = true;
            if (artStudioScopeOnly && onCreateNewArtFile != null)
            {
                onCreateNewArtFile();
            }
            else
            {
                CreateNewScriptInteractive(
                    project,
                    ref selectedDirectoryRelative,
                    openInEditor: true,
                    startInlineRename: true,
                    onOpenScript,
                    onStatusMessage);
            }
            editorHasFocus = false;
        }

        ImGui.SameLine(0.0f, spacing);

        // 2. New Folder button (icon_new_folder.webp)
        bool newFolderClicked;
        var (foundNewFolder, newFolderTex) = tryGetEngineIcon("icon_new_folder.webp");
        if (foundNewFolder)
            newFolderClicked = ImGui.ImageButton("##ProjNewFolderBtn"u8, newFolderTex.TextureRef, iconDim);
        else
            newFolderClicked = ImGui.Button("+F##ProjNewFolderBtn"u8);
        _lastNewFolderBtnMin = ImGui.GetItemRectMin();
        _lastNewFolderBtnMax = ImGui.GetItemRectMax();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"New Folder inside '{dropLabel}' (Ctrl+Shift+N)");
        if (newFolderClicked)
        {
            projectDirectoryHasFocus = true;
            editorHasFocus = false;
            CreateNewFolderInteractive(project, ref selectedDirectoryRelative, startInlineRename: true, onStatusMessage);
        }

        ImGui.SameLine(0.0f, spacing);

        // 3. Delete Selected button (icon_delete.webp)
        bool canDelete = HasDeletableSelection();
        float4 deleteTint = canDelete
            ? new float4(1.0f, 1.0f, 1.0f, 1.0f)
            : new float4(0.55f, 0.58f, 0.65f, 0.42f);
        bool deleteClicked;
        var (foundDelete, deleteTex) = tryGetEngineIcon("icon_delete.webp");
        if (foundDelete)
        {
            deleteClicked = ImGui.ImageButton(
                "##ProjDeleteBtn"u8,
                deleteTex.TextureRef,
                iconDim,
                new float2(0.0f, 0.0f),
                new float2(1.0f, 1.0f),
                new float4(0.0f, 0.0f, 0.0f, 0.0f),
                deleteTint);
        }
        else
        {
            deleteClicked = ImGui.Button("Del##ProjDeleteBtn"u8);
        }
        _lastDeleteBtnMin = ImGui.GetItemRectMin();
        _lastDeleteBtnMax = ImGui.GetItemRectMax();
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(canDelete
                ? "Delete Selected — Move to Recycle Bin (Del)"u8
                : "Select a file or custom subfolder to delete (core project folders are protected)"u8);
        }
        if (deleteClicked)
        {
            projectDirectoryHasFocus = true;
            editorHasFocus = false;
            RequestDeleteSelected(onStatusMessage);
        }

        ImGui.SameLine(0.0f, spacing);

        // 4. Refresh Asset Registry button (icon_refresh.webp)
        bool refreshClicked;
        var (foundRefresh, refreshTex) = tryGetEngineIcon("icon_refresh.webp");
        if (foundRefresh)
            refreshClicked = ImGui.ImageButton("##ProjectRefreshBtn"u8, refreshTex.TextureRef, iconDim);
        else
            refreshClicked = ImGui.Button("Refresh##ProjectRefreshBtn"u8);
        _lastRefreshBtnMin = ImGui.GetItemRectMin();
        _lastRefreshBtnMax = ImGui.GetItemRectMax();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Refresh Asset Registry (F5)"u8);
        if (refreshClicked)
        {
            onRefresh();
            onStatusMessage("Refreshed Project Directory asset registry.");
        }
    }

    private void DrawQuickFilterBar(ref bool projectDirectoryHasFocus, ref bool editorHasFocus)
    {
        bool hasQuery = !string.IsNullOrEmpty(_filterQuery);
        float availW = ImGui.GetContentRegionAvail().X;
        float clearBtnW = hasQuery ? 24.0f : 0.0f;
        float inputW = MathF.Max(48.0f, availW - (hasQuery ? clearBtnW + 4.0f : 0.0f));

        if (!ImGui.IsAnyItemActive() && _filterInputBuffer.ToString() != _filterQuery)
        {
            _filterInputBuffer.Value16 = _filterQuery;
        }

        ImGui.SetNextItemWidth(inputW);
        if (ImGui.InputText("##ProjFilterInput"u8, _filterInputBuffer))
        {
            _filterQuery = _filterInputBuffer.ToString().Trim();
        }

        float2 inputMin = ImGui.GetItemRectMin();
        bool inputActive = ImGui.IsItemActive();
        if (inputActive)
        {
            projectDirectoryHasFocus = true;
            editorHasFocus = false;
            if (ImGui.IsKeyPressed(ImGuiKey.Escape) && !string.IsNullOrEmpty(_filterQuery))
            {
                SetFilterQuery(string.Empty);
            }
        }

        if (string.IsNullOrEmpty(_filterQuery) && !inputActive)
        {
            var dl = ImGui.GetWindowDrawList();
            float padX = ImGui.GetStyle().FramePadding.X + 2.0f;
            float padY = ImGui.GetStyle().FramePadding.Y;
            dl.AddText(
                new float2(inputMin.X + padX, inputMin.Y + padY),
                MuteStudioTheme.PackCol(130, 138, 152, 185),
                "Filter files & assets...");
        }

        if (hasQuery)
        {
            ImGui.SameLine(0.0f, 4.0f);
            if (ImGui.Button("X##ClearProjFilterBtn"u8, new float2(clearBtnW, 0.0f)))
            {
                SetFilterQuery(string.Empty);
                projectDirectoryHasFocus = true;
                editorHasFocus = false;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Clear Filter"u8);
        }

        ImGui.Spacing();
    }

    private void DrawTreeRows(
        double currentTimeSeconds,
        MuteProject project,
        MuteAudioService audio,
        ref string selectedDirectoryRelative,
        ref bool projectDirectoryHasFocus,
        ref bool editorHasFocus,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action<string> onOpenScript,
        Action<IReadOnlyList<MutePathMoveRecord>> onPathsMovedOrRenamed,
        Action<string> onStatusMessage,
        out MuteAssetEntry? hoveredImageEntry,
        Action<string>? onOpenArtFile = null)
    {
        hoveredImageEntry = null;

        var dl = ImGui.GetWindowDrawList();
        var io = ImGui.GetIO();
        float2 mp = io.MousePos;
        const float iconSize = 16.0f;
        const float chevronWidth = 14.0f;
        float rowHeight = MathF.Max(20.0f, ImGui.GetTextLineHeight() + 5.0f);

        bool windowHovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        bool anyPopupOpen = ImGui.IsPopupOpen(""u8, ImGuiPopupFlags.AnyPopupId);
        _lastRenderedEntryAlphas.Clear();
        _hoveredDropFolderRelative = null;
        _hoveredDropFolderValid = false;

        if (_visibleEntries.Count == 0 && !string.IsNullOrEmpty(_filterQuery))
        {
            ImGui.TextDisabled($"No files matching '{_filterQuery}'.");
            return;
        }

        string entryScriptNorm = MuteProjectFileOperations.NormalizeRelativePath(project.Settings.EntryScript);

        for (int visIdx = 0; visIdx < _visibleEntries.Count; visIdx++)
        {
            var entry = _visibleEntries[visIdx];
            int depth = entry.RelativePath.Count(c => c == '/');
            float indentOffset = depth * 16.0f;

            bool isSelected = _selectedPaths.Contains(entry.RelativePath);
            bool isCutPending = _clipboardIsCut &&
                                _clipboardPaths.Any(c =>
                                    string.Equals(c, entry.RelativePath, StringComparison.OrdinalIgnoreCase) ||
                                    entry.RelativePath.StartsWith(c + "/", StringComparison.OrdinalIgnoreCase));
            bool isAuditioning = !entry.IsDirectory &&
                                 audio.IsAuditioning &&
                                 string.Equals(audio.AuditioningFilePath, entry.FullPath, StringComparison.OrdinalIgnoreCase);
            bool isEntryScript = !entry.IsDirectory &&
                                 string.Equals(entryScriptNorm, entry.RelativePath, StringComparison.OrdinalIgnoreCase);

            string iconName = GetProjectEntryIconName(entry);
            var (foundEntryIcon, entryIconTex) = tryGetEngineIcon(iconName);

            // Inline Row Rename Mode
            if (!string.IsNullOrEmpty(_renamingRelativePath) &&
                string.Equals(_renamingRelativePath, entry.RelativePath, StringComparison.OrdinalIgnoreCase))
            {
                DrawInlineRenameRow(
                    dl,
                    entry,
                    indentOffset,
                    chevronWidth,
                    iconSize,
                    rowHeight,
                    foundEntryIcon,
                    entryIconTex,
                    project,
                    ref selectedDirectoryRelative,
                    ref projectDirectoryHasFocus,
                    ref editorHasFocus,
                    onPathsMovedOrRenamed,
                    onStatusMessage);
                continue;
            }

            if (_pendingScrollToVisibleIndex == visIdx)
            {
                ImGui.SetScrollHereY();
                _pendingScrollToVisibleIndex = -1;
            }

            string rowId = entry.IsDirectory
                ? $"##Dir_{entry.RelativePath}"
                : $"##File_{entry.RelativePath}";

            // Full-width selectable row so background highlight spans nicely
            ImGui.Selectable(
                rowId,
                isSelected,
                ImGuiSelectableFlags.AllowDoubleClick,
                new float2(0.0f, rowHeight));

            float2 rowMin = ImGui.GetItemRectMin();
            float2 rowMax = ImGui.GetItemRectMax();
            _lastRowScreenBounds[entry.RelativePath] = (rowMin, rowMax);

            bool rowHovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
            float contentX = rowMin.X + 4.0f + indentOffset;
            float chevronMinX = contentX;
            float chevronMaxX = contentX + chevronWidth;

            // Draw expand/collapse vector chevron for directories
            if (entry.IsDirectory)
            {
                bool isCollapsed = string.IsNullOrEmpty(_filterQuery) && IsFolderCollapsed(entry.RelativePath);
                float cx = contentX + chevronWidth * 0.5f - 1.0f;
                float cy = rowMin.Y + rowHeight * 0.5f;
                uint chevCol = rowHovered
                    ? MuteStudioTheme.PackCol(235, 240, 250, 245)
                    : MuteStudioTheme.PackCol(160, 168, 185, 220);

                if (isCollapsed)
                {
                    dl.AddTriangleFilled(
                        new float2(cx - 2.5f, cy - 4.0f),
                        new float2(cx + 3.0f, cy),
                        new float2(cx - 2.5f, cy + 4.0f),
                        chevCol);
                }
                else
                {
                    dl.AddTriangleFilled(
                        new float2(cx - 4.0f, cy - 2.2f),
                        new float2(cx + 4.0f, cy - 2.2f),
                        new float2(cx, cy + 3.2f),
                        chevCol);
                }
            }
            contentX += chevronWidth;

            // Draw entry icon (ignored entries from .muteignore are dimmed by 50% opacity)
            byte alpha = entry.IsIgnored
                ? (isCutPending ? (byte)90 : (byte)128)
                : (isCutPending ? (byte)120 : (byte)255);
            _lastRenderedEntryAlphas[entry.RelativePath] = alpha;
            if (foundEntryIcon)
            {
                float iconY = rowMin.Y + (rowHeight - iconSize) * 0.5f;
                dl.AddImage(
                    entryIconTex.TextureRef,
                    new float2(contentX, iconY),
                    new float2(contentX + iconSize, iconY + iconSize),
                    new float2(0.0f, 0.0f),
                    new float2(1.0f, 1.0f),
                    MuteStudioTheme.PackCol(255, 255, 255, alpha));
                contentX += iconSize + 6.0f;
            }
            else
            {
                contentX += 2.0f;
            }

            // Draw filename label + contextual badges ([cut], [playing], [entry], [ignored])
            string displayLabel = entry.IsDirectory ? $"{entry.FileName}/" : entry.FileName;
            uint textCol = isAuditioning
                ? MuteStudioTheme.LivePlayGutterNumberColor
                : MuteStudioTheme.PackCol(235, 238, 245, alpha);
            float textY = rowMin.Y + (rowHeight - ImGui.GetTextLineHeight()) * 0.5f;
            dl.AddText(new float2(contentX, textY), textCol, displayLabel);

            string? rightBadge = isAuditioning
                ? "[playing]"
                : isCutPending
                    ? "[cut]"
                    : isEntryScript
                        ? "[entry]"
                        : entry.IsIgnored
                            ? "[ignored]"
                            : null;
            if (rightBadge != null)
            {
                uint badgeCol = isAuditioning
                    ? MuteStudioTheme.LivePlayLineAccentColor
                    : isCutPending
                        ? MuteStudioTheme.PackCol(240, 190, 85, 210)
                        : isEntryScript
                            ? MuteStudioTheme.PackCol(130, 175, 235, 195)
                            : MuteStudioTheme.PackCol(150, 158, 175, 130);
                float badgeW = ImGui.CalcTextSize(rightBadge).X;
                float badgeX = rowMax.X - badgeW - 8.0f;
                if (badgeX > contentX + ImGui.CalcTextSize(displayLabel).X + 8.0f)
                {
                    dl.AddText(new float2(badgeX, textY), badgeCol, rightBadge);
                }
            }

            if (rowHovered && entry.IsIgnored && !_isDragging && !anyPopupOpen)
            {
                ImGui.SetTooltip("Ignored by .muteignore (excluded from asset linter & .mpak build export)"u8);
            }

            // Mouse interactions on row
            bool clickedChevron = entry.IsDirectory &&
                                  string.IsNullOrEmpty(_filterQuery) &&
                                  mp.X >= chevronMinX - 2.0f && mp.X <= chevronMaxX + 2.0f;

            if (rowHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                projectDirectoryHasFocus = true;
                editorHasFocus = false;

                if (clickedChevron)
                {
                    SetFolderCollapsed(entry.RelativePath, !IsFolderCollapsed(entry.RelativePath));
                }
                else if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                {
                    ResetDragState();
                    SelectSingle(project, entry.RelativePath, ref selectedDirectoryRelative);
                    ActivateEntryPrimaryAction(
                        project,
                        entry,
                        audio,
                        ref projectDirectoryHasFocus,
                        ref editorHasFocus,
                        onOpenScript,
                        onStatusMessage,
                        onOpenArtFile);
                }
                else
                {
                    HandleRowSinglePressSelection(project, entry, io.KeyCtrl, io.KeyShift, mp, ref selectedDirectoryRelative);
                }
            }

            if (rowHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                projectDirectoryHasFocus = true;
                editorHasFocus = false;
                if (!_selectedPaths.Contains(entry.RelativePath))
                {
                    SelectSingle(project, entry.RelativePath, ref selectedDirectoryRelative);
                }
                else
                {
                    _primarySelectedPath = entry.RelativePath;
                    SyncSelectedDropDirectory(project, entry.RelativePath, ref selectedDirectoryRelative);
                }
                _openContextPopupNextFrame = true;
            }

            // Start drag threshold check
            if (_dragCandidatePath != null &&
                !_isDragging &&
                ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                float dx = mp.X - _dragPressPos.X;
                float dy = mp.Y - _dragPressPos.Y;
                if ((dx * dx + dy * dy) >= DragThresholdPixels * DragThresholdPixels)
                {
                    TryBeginInternalDrag();
                }
            }

            // Highlight drop target folder when dragging
            if (_isDragging && windowHovered && rowHovered)
            {
                string candidateFolder = entry.IsDirectory
                    ? entry.RelativePath
                    : MuteProjectFileOperations.GetParentRelativePath(entry.RelativePath);

                bool canMoveAny = _draggedRelativePaths.Any(src =>
                    MuteProjectFileOperations.CanMoveEntryToFolder(project, src, candidateFolder));

                _hoveredDropFolderRelative = candidateFolder;
                _hoveredDropFolderValid = canMoveAny;

                if (entry.IsDirectory)
                {
                    uint fillCol = canMoveAny
                        ? MuteStudioTheme.PackCol(86, 175, 255, 55)
                        : MuteStudioTheme.PackCol(235, 85, 85, 42);
                    uint borderCol = canMoveAny
                        ? MuteStudioTheme.TabActiveAccentColor
                        : MuteStudioTheme.PackCol(235, 95, 95, 200);
                    dl.AddRectFilled(rowMin, rowMax, fillCol, 3.0f);
                    dl.AddRect(rowMin, rowMax, borderCol, 3.0f, ImDrawFlags.None, 1.5f);

                    // Auto-expand collapsed folder when hovering during drag
                    if (IsFolderCollapsed(entry.RelativePath))
                    {
                        if (!string.Equals(_autoExpandHoverFolder, entry.RelativePath, StringComparison.OrdinalIgnoreCase))
                        {
                            _autoExpandHoverFolder = entry.RelativePath;
                            _autoExpandHoverStartSeconds = currentTimeSeconds;
                        }
                        else if (currentTimeSeconds - _autoExpandHoverStartSeconds >= AutoExpandHoverSeconds)
                        {
                            SetFolderCollapsed(entry.RelativePath, collapsed: false);
                            _autoExpandHoverFolder = null;
                        }
                    }
                }
            }

            if (rowHovered && !_isDragging && !entry.IsDirectory && MuteAssetTypes.IsImageFile(entry.FileName))
            {
                hoveredImageEntry = entry;
            }
        }

        // Empty tree space interactions (click to focus / right-click context menu / drop into root folder)
        float2 availRest = ImGui.GetContentRegionAvail();
        if (availRest.Y > 6.0f)
        {
            ImGui.InvisibleButton("##ProjTreeEmptyAreaHitbox"u8, new float2(MathF.Max(16.0f, availRest.X), availRest.Y));
            if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
            {
                projectDirectoryHasFocus = true;
                editorHasFocus = false;
                _selectedPaths.Clear();
                _primarySelectedPath = null;
                SelectionRevision++;
            }
            else if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            {
                projectDirectoryHasFocus = true;
                editorHasFocus = false;
                _openContextPopupNextFrame = true;
            }

            if (_isDragging && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem))
            {
                string fallbackFolder = selectedDirectoryRelative;
                bool canMoveAny = _draggedRelativePaths.Any(src =>
                    MuteProjectFileOperations.CanMoveEntryToFolder(project, src, fallbackFolder));
                _hoveredDropFolderRelative = fallbackFolder;
                _hoveredDropFolderValid = canMoveAny;
            }
        }
    }

    private void DrawInlineRenameRow(
        ImDrawListPtr dl,
        MuteAssetEntry entry,
        float indentOffset,
        float chevronWidth,
        float iconSize,
        float rowHeight,
        bool foundEntryIcon,
        MuteGpuTexture entryIconTex,
        MuteProject project,
        ref string selectedDirectoryRelative,
        ref bool projectDirectoryHasFocus,
        ref bool editorHasFocus,
        Action<IReadOnlyList<MutePathMoveRecord>> onPathsMovedOrRenamed,
        Action<string> onStatusMessage)
    {
        float2 rowStart = ImGui.GetCursorScreenPos();
        float availW = ImGui.GetContentRegionAvail().X;
        float contentX = rowStart.X + 4.0f + indentOffset + chevronWidth;

        if (foundEntryIcon)
        {
            float iconY = rowStart.Y + (rowHeight - iconSize) * 0.5f;
            dl.AddImage(
                entryIconTex.TextureRef,
                new float2(contentX, iconY),
                new float2(contentX + iconSize, iconY + iconSize));
            contentX += iconSize + 6.0f;
        }

        ImGui.SetCursorScreenPos(new float2(contentX, rowStart.Y));
        float inputWidth = MathF.Max(64.0f, (rowStart.X + availW) - contentX - 4.0f);
        ImGui.SetNextItemWidth(inputWidth);

        if (_focusRenameInputNextFrame)
        {
            ImGui.SetKeyboardFocusHere();
            _focusRenameInputNextFrame = false;
        }

        bool enterCommitted = ImGui.InputText(
            "##ProjInlineRenameInput"u8,
            _renameInputBuffer,
            ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);

        float2 inputMax = ImGui.GetItemRectMax();
        _lastRowScreenBounds[entry.RelativePath] = (rowStart, new float2(rowStart.X + availW, MathF.Max(rowStart.Y + rowHeight, inputMax.Y)));

        bool isActive = ImGui.IsItemActive();
        if (isActive)
        {
            _renameHadActiveFocus = true;
            projectDirectoryHasFocus = true;
            editorHasFocus = false;
        }

        if (ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            CancelInlineRename();
            onStatusMessage("Canceled rename.");
        }
        else if (enterCommitted || (_renameHadActiveFocus && !isActive))
        {
            CommitInlineRename(project, ref selectedDirectoryRelative, onPathsMovedOrRenamed, onStatusMessage);
        }
    }

    private void DrawContextMenuPopup(
        MuteProject project,
        MuteAudioService audio,
        ref string selectedDirectoryRelative,
        ref bool projectDirectoryHasFocus,
        ref bool editorHasFocus,
        Action onRefresh,
        Action<string> onOpenScript,
        Action<IReadOnlyList<MutePathMoveRecord>> onPathsMovedOrRenamed,
        Action onAssetsChanged,
        Action<string> onCopyToSystemClipboard,
        Action<string> onStatusMessage,
        bool artStudioScopeOnly = false,
        Action<string>? onOpenArtFile = null,
        Action? onCreateNewArtFile = null)
    {
        if (_openContextPopupNextFrame)
        {
            ImGui.OpenPopup("##ProjDirContextPopup"u8);
            _openContextPopupNextFrame = false;
        }

        if (!ImGui.BeginPopup("##ProjDirContextPopup"u8))
            return;

        MuteAssetEntry? primaryEntry = !string.IsNullOrEmpty(_primarySelectedPath)
            ? FindEntryByRelativePath(project, _primarySelectedPath)
            : null;

        if (primaryEntry != null && !primaryEntry.IsDirectory)
        {
            if (MuteAssetTypes.IsArtFile(primaryEntry.FileName) && onOpenArtFile != null)
            {
                if (ImGui.MenuItem("Open in Art Studio (.mart)"u8))
                {
                    onOpenArtFile(primaryEntry.FullPath);
                    projectDirectoryHasFocus = false;
                    editorHasFocus = true;
                }
                ImGui.Separator();
            }
            else if (MuteAssetTypes.IsImageFile(primaryEntry.FileName) && onOpenArtFile != null)
            {
                if (ImGui.MenuItem("Open / Convert in Art Studio (.mart)"u8))
                {
                    onOpenArtFile(primaryEntry.FullPath);
                    projectDirectoryHasFocus = false;
                    editorHasFocus = true;
                }
                ImGui.Separator();
            }
            else if (MuteAssetTypes.IsScriptFile(primaryEntry.FileName) || MuteAssetTypes.IsCreditsFile(primaryEntry.FileName))
            {
                if (ImGui.MenuItem(MuteAssetTypes.IsCreditsFile(primaryEntry.FileName) ? "Open Credits"u8 : "Open Script"u8))
                {
                    onOpenScript(primaryEntry.FullPath);
                    projectDirectoryHasFocus = false;
                    editorHasFocus = true;
                }
                ImGui.Separator();
            }
            else if (OpenScriptTab.IsEditableTextFile(primaryEntry.FileName))
            {
                if (ImGui.MenuItem("Open in Text Editor"u8))
                {
                    onOpenScript(primaryEntry.FullPath);
                    projectDirectoryHasFocus = false;
                    editorHasFocus = true;
                }
                ImGui.Separator();
            }
            else if (MuteAssetTypes.IsAudioFile(primaryEntry.FileName))
            {
                bool isThisPlaying = audio.IsAuditioning &&
                                     string.Equals(audio.AuditioningFilePath, primaryEntry.FullPath, StringComparison.OrdinalIgnoreCase);
                if (ImGui.MenuItem(isThisPlaying ? "Stop Audio Preview"u8 : "Preview Audio"u8))
                {
                    bool playing = audio.ToggleAuditionFile(primaryEntry.FullPath);
                    onStatusMessage(playing
                        ? $"Auditioning audio: {primaryEntry.RelativePath} (double-click again to stop)"
                        : "Stopped audio preview.");
                }
                ImGui.Separator();
            }
        }

        if (artStudioScopeOnly && onCreateNewArtFile != null)
        {
            if (ImGui.MenuItem("New Art File (.mart)"u8, "Ctrl+N"u8))
            {
                onCreateNewArtFile();
                projectDirectoryHasFocus = true;
                editorHasFocus = false;
            }
        }
        else if (ImGui.MenuItem("New Script"u8, "Ctrl+N"u8))
        {
            CreateNewScriptInteractive(
                project,
                ref selectedDirectoryRelative,
                openInEditor: true,
                startInlineRename: true,
                onOpenScript,
                onStatusMessage);
            projectDirectoryHasFocus = true;
            editorHasFocus = false;
        }

        if (ImGui.MenuItem("New Folder"u8, "Ctrl+Shift+N"u8))
        {
            CreateNewFolderInteractive(project, ref selectedDirectoryRelative, startInlineRename: true, onStatusMessage);
            projectDirectoryHasFocus = true;
            editorHasFocus = false;
        }

        ImGui.Separator();

        bool canCutOrDup = HasDeletableSelection();
        bool canCopy = _selectedPaths.Any(p => !string.Equals(p, MuteProject.ProjectFileName, StringComparison.OrdinalIgnoreCase));
        bool canPaste = _clipboardPaths.Count > 0;
        string pasteDest = string.IsNullOrEmpty(selectedDirectoryRelative) ? "/" : $"{selectedDirectoryRelative}/";

        if (ImGui.MenuItem("Cut"u8, "Ctrl+X"u8, false, canCutOrDup))
            CutSelected(onStatusMessage);

        if (ImGui.MenuItem("Copy"u8, "Ctrl+C"u8, false, canCopy))
            CopySelected(onStatusMessage);

        if (ImGui.MenuItem($"Paste into {pasteDest}##CtxPaste", "Ctrl+V", false, canPaste))
            PasteIntoDirectory(project, ref selectedDirectoryRelative, onPathsMovedOrRenamed, onAssetsChanged, onStatusMessage);

        if (ImGui.MenuItem("Duplicate"u8, "Ctrl+D"u8, false, canCutOrDup))
            DuplicateSelected(project, ref selectedDirectoryRelative, onAssetsChanged, onStatusMessage);

        ImGui.Separator();

        bool canRename = primaryEntry != null && !MuteProjectFileOperations.IsProtectedRelativePath(primaryEntry.RelativePath);
        if (ImGui.MenuItem("Rename"u8, "F2"u8, false, canRename) && primaryEntry != null)
            BeginInlineRename(primaryEntry.RelativePath, onStatusMessage);

        if (ImGui.MenuItem("Delete (Move to Recycle Bin)"u8, "Del"u8, false, canCutOrDup))
            RequestDeleteSelected(onStatusMessage);

        ImGui.Separator();

        if (primaryEntry != null && MuteProjectFileOperations.TryGetDslInfo(project, primaryEntry, out string bareToken, out string wrappedDirective))
        {
            if (ImGui.MenuItem($"Copy DSL Directive ({wrappedDirective})##CtxCopyDslBlock"))
            {
                onCopyToSystemClipboard(wrappedDirective);
                onStatusMessage($"Copied DSL directive to clipboard: {wrappedDirective}");
            }

            if (ImGui.MenuItem($"Copy DSL Token ({bareToken})##CtxCopyDslBare"))
            {
                onCopyToSystemClipboard(bareToken);
                onStatusMessage($"Copied DSL token to clipboard: {bareToken}");
            }
        }

        if (primaryEntry != null && ImGui.MenuItem("Copy Relative Path"u8))
        {
            onCopyToSystemClipboard(primaryEntry.RelativePath);
            onStatusMessage($"Copied relative path: {primaryEntry.RelativePath}");
        }

        ImGui.Separator();

        if (ImGui.MenuItem("Expand All"u8))
            ExpandAll();

        if (ImGui.MenuItem("Collapse All"u8))
            CollapseAll(project);

        if (ImGui.MenuItem("Refresh"u8, "F5"u8))
        {
            onRefresh();
            onStatusMessage("Refreshed Project Directory asset registry.");
        }

        ImGui.Separator();

        if (ImGui.MenuItem("Open File Location"u8))
        {
            OpenSelectedFileLocation(project, selectedDirectoryRelative, onStatusMessage);
        }

        ImGui.EndPopup();
    }

    private void DrawDeleteConfirmationModal(
        MuteProject project,
        IReadOnlyList<OpenScriptTab> openTabs,
        ref string selectedDirectoryRelative,
        Action<IReadOnlyList<MuteDeletedEntryRecord>> onPathsDeleted,
        Action<string> onStatusMessage)
    {
        if (_openDeleteModalNextFrame)
        {
            ImGui.OpenPopup("Move to Recycle Bin?##ProjDeleteModal"u8);
            _openDeleteModalNextFrame = false;
        }

        IsDeleteModalOpen = false;
        if (!ImGui.BeginPopupModal("Move to Recycle Bin?##ProjDeleteModal"u8))
            return;

        IsDeleteModalOpen = true;
        ImGui.Text("Move the following project item(s) to the OS Recycle Bin?"u8);
        ImGui.Spacing();

        int maxShown = Math.Min(8, _pendingDeletePaths.Count);
        for (int i = 0; i < maxShown; i++)
        {
            string rel = _pendingDeletePaths[i];
            var entry = FindEntryByRelativePath(project, rel);
            string suffix = entry?.IsDirectory == true ? "/  (Folder & contents)" : string.Empty;
            ImGui.BulletText($"{rel}{suffix}");
        }
        if (_pendingDeletePaths.Count > maxShown)
        {
            ImGui.TextDisabled($"...and {_pendingDeletePaths.Count - maxShown} more item(s).");
        }

        int affectedTabs = CountOpenTabsAffectedByPaths(project, openTabs, _pendingDeletePaths);
        if (affectedTabs > 0)
        {
            ImGui.Spacing();
            ImGui.PushStyleColor(ImGuiCol.Text, MuteStudioTheme.WarningTextColor);
            ImGui.Text($"Note: {affectedTabs} open script tab(s) will be closed.");
            ImGui.PopStyleColor();
        }

        ImGui.Spacing();
        ImGui.Separator();

        ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.68f, 0.20f, 0.22f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.82f, 0.26f, 0.28f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.56f, 0.16f, 0.18f, 1.0f));
        bool confirmClicked = ImGui.Button("Move to Recycle Bin"u8) || ImGui.IsKeyPressed(ImGuiKey.Enter);
        ImGui.PopStyleColor(3);

        ImGui.SameLine();
        bool cancelClicked = ImGui.Button("Cancel"u8) || ImGui.IsKeyPressed(ImGuiKey.Escape);

        if (confirmClicked)
        {
            ConfirmPendingDeleteImmediately(project, ref selectedDirectoryRelative, onPathsDeleted, onStatusMessage);
            ImGui.CloseCurrentPopup();
            IsDeleteModalOpen = false;
        }
        else if (cancelClicked)
        {
            _pendingDeletePaths.Clear();
            ImGui.CloseCurrentPopup();
            IsDeleteModalOpen = false;
        }

        ImGui.EndPopup();
    }

    private void DrawForegroundDragPreviewPill(
        MuteProject project,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon)
    {
        if (_draggedRelativePaths.Count == 0)
            return;

        var fgDl = ImGui.GetForegroundDrawList();
        var io = ImGui.GetIO();
        float2 mp = io.MousePos;

        var firstEntry = FindEntryByRelativePath(project, _draggedRelativePaths[0]);
        string iconName = firstEntry != null ? GetProjectEntryIconName(firstEntry) : "icon_file.webp";
        var (hasIcon, iconTex) = tryGetEngineIcon(iconName);

        string title = _draggedRelativePaths.Count == 1
            ? Path.GetFileName(_draggedRelativePaths[0])
            : $"{_draggedRelativePaths.Count} items";

        string subtitle;
        uint subtitleCol;
        if (!string.IsNullOrEmpty(DragExternalOverlayHint))
        {
            subtitle = DragExternalOverlayHint!;
            subtitleCol = MuteStudioTheme.LivePlayLineAccentColor;
        }
        else if (_hoveredDropFolderRelative != null)
        {
            string folderDisplay = string.IsNullOrEmpty(_hoveredDropFolderRelative) ? "/" : $"{_hoveredDropFolderRelative}/";
            subtitle = _hoveredDropFolderValid
                ? $"Move to {folderDisplay}"
                : $"Cannot move to {folderDisplay}";
            subtitleCol = _hoveredDropFolderValid
                ? MuteStudioTheme.InlineDialogueTagColor
                : MuteStudioTheme.PackCol(245, 115, 115, 255);
        }
        else
        {
            subtitle = "Drop on folder to move, or Script Editor to insert";
            subtitleCol = MuteStudioTheme.PackCol(165, 172, 188, 240);
        }

        float2 titleSize = ImGui.CalcTextSize(title);
        float2 subSize = ImGui.CalcTextSize(subtitle);
        float pillW = MathF.Max(titleSize.X + (hasIcon ? 22.0f : 0.0f), subSize.X) + 18.0f;
        float pillH = titleSize.Y + subSize.Y + 14.0f;

        float px = Math.Clamp(mp.X + 14.0f, 4.0f, MathF.Max(4.0f, io.DisplaySize.X - pillW - 4.0f));
        float py = Math.Clamp(mp.Y + 14.0f, 4.0f, MathF.Max(4.0f, io.DisplaySize.Y - pillH - 4.0f));
        float2 pMin = new(px, py);
        float2 pMax = new(px + pillW, py + pillH);

        fgDl.AddRectFilled(pMin, pMax, MuteStudioTheme.CompletionPopupBgColor, 5.0f);
        fgDl.AddRect(pMin, pMax, MuteStudioTheme.CompletionPopupBorderColor, 5.0f);

        float tx = pMin.X + 8.0f;
        float ty = pMin.Y + 5.0f;
        if (hasIcon)
        {
            fgDl.AddImage(iconTex.TextureRef, new float2(tx, ty), new float2(tx + 16.0f, ty + 16.0f));
            tx += 21.0f;
        }
        fgDl.AddText(new float2(tx, ty), MuteStudioTheme.PackCol(242, 245, 252, 255), title);
        fgDl.AddText(new float2(pMin.X + 8.0f, ty + titleSize.Y + 3.0f), subtitleCol, subtitle);
    }

    private void DrawForegroundImageHoverThumbnail(
        MuteProject project,
        MuteAssetEntry entry,
        IMuteRenderer renderer)
    {
        if (!renderer.TryGetOrLoadTexture(entry.FullPath, out var tex) || tex.Width <= 0 || tex.Height <= 0)
            return;

        IsImageThumbnailVisible = true;
        LastThumbnailRelativePath = entry.RelativePath;

        var fgDl = ImGui.GetForegroundDrawList();
        var io = ImGui.GetIO();
        float2 mp = io.MousePos;

        const float maxThumbW = 192.0f;
        const float maxThumbH = 124.0f;
        float aspect = (float)tex.Width / Math.Max(1, tex.Height);
        float drawW = maxThumbW;
        float drawH = drawW / aspect;
        if (drawH > maxThumbH)
        {
            drawH = maxThumbH;
            drawW = drawH * aspect;
        }
        drawW = MathF.Max(24.0f, MathF.Round(drawW));
        drawH = MathF.Max(24.0f, MathF.Round(drawH));

        string headerText = $"{entry.FileName}  ({tex.Width}x{tex.Height})";
        bool hasDsl = MuteProjectFileOperations.TryGetDslInfo(project, entry, out _, out string wrappedDsl);
        string footerText = hasDsl ? $"DSL: {wrappedDsl}" : entry.RelativePath;

        float2 headerSize = ImGui.CalcTextSize(headerText);
        float2 footerSize = ImGui.CalcTextSize(footerText);
        float cardW = MathF.Max(MathF.Max(drawW, headerSize.X), footerSize.X) + 20.0f;
        float cardH = headerSize.Y + drawH + footerSize.Y + 24.0f;

        // Place card cleanly to the left/above mouse so it doesn't obscure the tree below
        float cx = mp.X - cardW - 14.0f;
        if (cx < 6.0f)
            cx = mp.X + 16.0f;
        cx = Math.Clamp(cx, 6.0f, MathF.Max(6.0f, io.DisplaySize.X - cardW - 6.0f));
        float cy = Math.Clamp(mp.Y - cardH * 0.5f, 6.0f, MathF.Max(6.0f, io.DisplaySize.Y - cardH - 6.0f));

        float2 cMin = new(cx, cy);
        float2 cMax = new(cx + cardW, cy + cardH);

        fgDl.AddRectFilled(cMin, cMax, MuteStudioTheme.CompletionPopupBgColor, 6.0f);
        fgDl.AddRect(cMin, cMax, MuteStudioTheme.CompletionPopupBorderColor, 6.0f);

        float curY = cMin.Y + 7.0f;
        fgDl.AddText(new float2(cMin.X + 10.0f, curY), MuteStudioTheme.PackCol(240, 243, 250, 255), headerText);
        curY += headerSize.Y + 5.0f;

        float imgX = cMin.X + MathF.Floor((cardW - drawW) * 0.5f);
        float2 imgMin = new(imgX, curY);
        float2 imgMax = new(imgX + drawW, curY + drawH);
        fgDl.AddRectFilled(imgMin, imgMax, MuteStudioTheme.PackCol(16, 18, 24, 255), 3.0f);
        fgDl.AddImage(tex.TextureRef, imgMin, imgMax);
        fgDl.AddRect(imgMin, imgMax, MuteStudioTheme.PackCol(75, 82, 98, 220), 3.0f);
        curY += drawH + 5.0f;

        uint dslCol = hasDsl
            ? MuteStudioTheme.InlineDialogueTagColor
            : MuteStudioTheme.PackCol(165, 172, 188, 255);
        fgDl.AddText(new float2(cMin.X + 10.0f, curY), dslCol, footerText);
    }

    private void HandleRowSinglePressSelection(
        MuteProject project,
        MuteAssetEntry entry,
        bool ctrlHeld,
        bool shiftHeld,
        float2 mousePos,
        ref string selectedDirectoryRelative)
    {
        _dragPressPos = mousePos;
        _dragCandidatePath = entry.RelativePath;
        _pendingPlainSelectOnRelease = false;

        if (shiftHeld && !string.IsNullOrEmpty(_rangeAnchorPath))
        {
            int anchorIdx = FindVisibleIndex(_rangeAnchorPath);
            int targetIdx = FindVisibleIndex(entry.RelativePath);
            if (anchorIdx >= 0 && targetIdx >= 0)
            {
                if (!ctrlHeld)
                    _selectedPaths.Clear();

                int lo = Math.Min(anchorIdx, targetIdx);
                int hi = Math.Max(anchorIdx, targetIdx);
                for (int i = lo; i <= hi; i++)
                    _selectedPaths.Add(_visibleEntries[i].RelativePath);

                _primarySelectedPath = entry.RelativePath;
                SelectionRevision++;
                SyncSelectedDropDirectory(project, entry.RelativePath, ref selectedDirectoryRelative);
                return;
            }
        }

        if (ctrlHeld)
        {
            if (!_selectedPaths.Remove(entry.RelativePath))
            {
                _selectedPaths.Add(entry.RelativePath);
                _primarySelectedPath = entry.RelativePath;
                _rangeAnchorPath = entry.RelativePath;
                SyncSelectedDropDirectory(project, entry.RelativePath, ref selectedDirectoryRelative);
            }
            else
            {
                _primarySelectedPath = _selectedPaths.FirstOrDefault();
            }
            SelectionRevision++;
            return;
        }

        // Plain click: if already part of a multi-selection, preserve multi-selection on press so multi-drag works!
        if (_selectedPaths.Count > 1 && _selectedPaths.Contains(entry.RelativePath))
        {
            _primarySelectedPath = entry.RelativePath;
            _pendingPlainSelectOnRelease = true;
            SyncSelectedDropDirectory(project, entry.RelativePath, ref selectedDirectoryRelative);
        }
        else
        {
            SelectSingle(project, entry.RelativePath, ref selectedDirectoryRelative);
        }
    }

    private void TryBeginInternalDrag()
    {
        if (string.IsNullOrEmpty(_dragCandidatePath))
            return;

        var candidates = _selectedPaths.Contains(_dragCandidatePath)
            ? _selectedPaths.ToList()
            : [_dragCandidatePath];

        var topLevel = MuteProjectFileOperations.FilterTopLevelRelativePaths(
            candidates.Where(p => !string.Equals(p, MuteProject.ProjectFileName, StringComparison.OrdinalIgnoreCase)));

        if (topLevel.Count == 0)
            return;

        _draggedRelativePaths.Clear();
        _draggedRelativePaths.AddRange(topLevel);
        _isDragging = true;
        _pendingPlainSelectOnRelease = false;
    }

    private void ActivateEntryPrimaryAction(
        MuteProject project,
        MuteAssetEntry entry,
        MuteAudioService audio,
        ref bool projectDirectoryHasFocus,
        ref bool editorHasFocus,
        Action<string> onOpenScript,
        Action<string> onStatusMessage,
        Action<string>? onOpenArtFile = null)
    {
        if (entry.IsDirectory)
        {
            SetFolderCollapsed(entry.RelativePath, !IsFolderCollapsed(entry.RelativePath));
            return;
        }

        if (MuteAssetTypes.IsArtFile(entry.FileName) && onOpenArtFile != null)
        {
            onOpenArtFile(entry.FullPath);
            projectDirectoryHasFocus = false;
            editorHasFocus = true;
            return;
        }

        if (MuteAssetTypes.IsImageFile(entry.FileName) && onOpenArtFile != null)
        {
            onOpenArtFile(entry.FullPath);
            projectDirectoryHasFocus = false;
            editorHasFocus = true;
            return;
        }

        if (OpenScriptTab.IsEditableTextFile(entry.FileName))
        {
            onOpenScript(entry.FullPath);
            projectDirectoryHasFocus = false;
            editorHasFocus = true;
            return;
        }

        if (MuteAssetTypes.IsAudioFile(entry.FileName))
        {
            bool playing = audio.ToggleAuditionFile(entry.FullPath);
            onStatusMessage(playing
                ? $"Auditioning audio: {entry.RelativePath} (double-click again to stop)"
                : "Stopped audio preview.");
            return;
        }

        if (MuteProjectFileOperations.TryGetDslInfo(project, entry, out _, out string wrapped))
        {
            onStatusMessage($"Selected '{entry.RelativePath}' — DSL: {wrapped} (drag onto Script Editor to insert)");
        }
    }

    private void MoveTreeSelectionByDelta(
        MuteProject project,
        int delta,
        bool extendRange,
        ref string selectedDirectoryRelative)
    {
        if (_visibleEntries.Count == 0)
            return;

        int curIdx = !string.IsNullOrEmpty(_primarySelectedPath)
            ? FindVisibleIndex(_primarySelectedPath)
            : -1;

        int nextIdx = curIdx < 0
            ? (delta > 0 ? 0 : _visibleEntries.Count - 1)
            : Math.Clamp(curIdx + delta, 0, _visibleEntries.Count - 1);

        string nextRel = _visibleEntries[nextIdx].RelativePath;
        _pendingScrollToVisibleIndex = nextIdx;

        if (extendRange && !string.IsNullOrEmpty(_rangeAnchorPath))
        {
            int anchorIdx = FindVisibleIndex(_rangeAnchorPath);
            if (anchorIdx < 0)
                anchorIdx = curIdx >= 0 ? curIdx : nextIdx;

            _selectedPaths.Clear();
            int lo = Math.Min(anchorIdx, nextIdx);
            int hi = Math.Max(anchorIdx, nextIdx);
            for (int i = lo; i <= hi; i++)
                _selectedPaths.Add(_visibleEntries[i].RelativePath);

            _primarySelectedPath = nextRel;
            SelectionRevision++;
            SyncSelectedDropDirectory(project, nextRel, ref selectedDirectoryRelative);
        }
        else
        {
            SelectSingle(project, nextRel, ref selectedDirectoryRelative);
        }
    }

    private static bool IsEntryInArtStudioScope(MuteAssetEntry entry)
    {
        string rel = entry.RelativePath;
        if (string.Equals(rel, "assets", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rel, "assets/bg", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rel, "assets/sprites", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return rel.StartsWith("assets/bg/", StringComparison.OrdinalIgnoreCase) ||
               rel.StartsWith("assets/sprites/", StringComparison.OrdinalIgnoreCase);
    }

    private void RebuildVisibleEntries(MuteProject project, bool artStudioScopeOnly = false)
    {
        if (string.Equals(_cachedVisibleProjectRoot, project.RootDirectory, StringComparison.OrdinalIgnoreCase) &&
            _cachedVisibleRegistryVersion == project.AssetRegistryVersion &&
            _cachedVisibleCollapseRevision == _collapseRevision &&
            string.Equals(_cachedVisibleFilter, _filterQuery, StringComparison.Ordinal) &&
            _cachedArtStudioScopeOnly == artStudioScopeOnly)
        {
            return;
        }

        _cachedVisibleProjectRoot = project.RootDirectory;
        _cachedVisibleRegistryVersion = project.AssetRegistryVersion;
        _cachedVisibleCollapseRevision = _collapseRevision;
        _cachedVisibleFilter = _filterQuery;
        _cachedArtStudioScopeOnly = artStudioScopeOnly;

        _visibleEntries.Clear();
        bool hasFilter = !string.IsNullOrEmpty(_filterQuery);

        HashSet<string>? matchingOrAncestorFolders = null;
        if (hasFilter)
        {
            matchingOrAncestorFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in project.Entries)
            {
                if (artStudioScopeOnly && !IsEntryInArtStudioScope(entry))
                    continue;

                if (EntryMatchesFilter(entry, _filterQuery))
                {
                    string ancestor = MuteProjectFileOperations.GetParentRelativePath(entry.RelativePath);
                    while (!string.IsNullOrEmpty(ancestor))
                    {
                        matchingOrAncestorFolders.Add(ancestor);
                        ancestor = MuteProjectFileOperations.GetParentRelativePath(ancestor);
                    }
                }
            }
        }

        foreach (var entry in project.Entries)
        {
            if (artStudioScopeOnly && !IsEntryInArtStudioScope(entry))
                continue;

            if (hasFilter)
            {
                bool matchesSelf = EntryMatchesFilter(entry, _filterQuery);
                bool isAncestorOfMatch = entry.IsDirectory && matchingOrAncestorFolders!.Contains(entry.RelativePath);
                if (!matchesSelf && !isAncestorOfMatch)
                    continue;

                _visibleEntries.Add(entry);
            }
            else
            {
                if (HasCollapsedAncestor(entry.RelativePath))
                    continue;

                _visibleEntries.Add(entry);
            }
        }
    }

    private static bool EntryMatchesFilter(MuteAssetEntry entry, string query) =>
        entry.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        entry.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        entry.AssetKey.Contains(query, StringComparison.OrdinalIgnoreCase);

    private bool HasCollapsedAncestor(string relativePath)
    {
        if (_collapsedFolders.Count == 0)
            return false;

        string parent = MuteProjectFileOperations.GetParentRelativePath(relativePath);
        while (!string.IsNullOrEmpty(parent))
        {
            if (_collapsedFolders.Contains(parent))
                return true;
            parent = MuteProjectFileOperations.GetParentRelativePath(parent);
        }
        return false;
    }

    private void ExpandAncestors(string? relativePath)
    {
        bool changed = false;
        string parent = MuteProjectFileOperations.GetParentRelativePath(relativePath);
        while (!string.IsNullOrEmpty(parent))
        {
            if (_collapsedFolders.Remove(parent))
                changed = true;
            parent = MuteProjectFileOperations.GetParentRelativePath(parent);
        }
        if (changed)
            _collapseRevision++;
    }

    private int FindVisibleIndex(string relativePath)
    {
        for (int i = 0; i < _visibleEntries.Count; i++)
        {
            if (string.Equals(_visibleEntries[i].RelativePath, relativePath, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private static MuteAssetEntry? FindEntryByRelativePath(MuteProject project, string relativePath)
    {
        string norm = MuteProjectFileOperations.NormalizeRelativePath(relativePath);
        foreach (var e in project.Entries)
        {
            if (string.Equals(e.RelativePath, norm, StringComparison.OrdinalIgnoreCase))
                return e;
        }
        return null;
    }

    private bool HasDeletableSelection() =>
        _selectedPaths.Any(p => !MuteProjectFileOperations.IsProtectedRelativePath(p));

    private List<string> GetDeletableSelectedPaths() =>
        MuteProjectFileOperations.FilterTopLevelRelativePaths(
            _selectedPaths.Where(p => !MuteProjectFileOperations.IsProtectedRelativePath(p)));

    private static int CountOpenTabsAffectedByPaths(
        MuteProject project,
        IReadOnlyList<OpenScriptTab> openTabs,
        IReadOnlyList<string> targetRelativePaths)
    {
        if (openTabs.Count == 0 || targetRelativePaths.Count == 0)
            return 0;

        int count = 0;
        foreach (var tab in openTabs)
        {
            string tabFull = Path.GetFullPath(tab.FullPath);
            foreach (string rel in targetRelativePaths)
            {
                string targetFull;
                try
                {
                    targetFull = MuteProjectFileOperations.ResolveSafeFullPath(project, rel);
                }
                catch
                {
                    continue;
                }

                string dirPrefix = targetFull + Path.DirectorySeparatorChar;
                if (string.Equals(tabFull, targetFull, StringComparison.OrdinalIgnoreCase) ||
                    tabFull.StartsWith(dirPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                    break;
                }
            }
        }
        return count;
    }

    private void ReplacePathInSelectionAndClipboard(MutePathMoveRecord move)
    {
        static string RemapIfNeeded(string existing, MutePathMoveRecord m)
        {
            if (string.Equals(existing, m.OldRelativePath, StringComparison.OrdinalIgnoreCase))
                return m.NewRelativePath;
            if (m.IsDirectory && existing.StartsWith(m.OldRelativePath + "/", StringComparison.OrdinalIgnoreCase))
                return m.NewRelativePath + existing[m.OldRelativePath.Length..];
            return existing;
        }

        var remappedSel = _selectedPaths.Select(p => RemapIfNeeded(p, move)).ToList();
        _selectedPaths.Clear();
        foreach (string p in remappedSel)
            _selectedPaths.Add(p);

        if (_primarySelectedPath != null)
            _primarySelectedPath = RemapIfNeeded(_primarySelectedPath, move);
        if (_rangeAnchorPath != null)
            _rangeAnchorPath = RemapIfNeeded(_rangeAnchorPath, move);

        for (int i = 0; i < _clipboardPaths.Count; i++)
            _clipboardPaths[i] = RemapIfNeeded(_clipboardPaths[i], move);

        SelectionRevision++;
        if (move.IsDirectory && _collapsedFolders.Remove(move.OldRelativePath))
        {
            _collapsedFolders.Add(move.NewRelativePath);
            _collapseRevision++;
        }
    }

    private void RemoveDeletedPathFromState(string deletedRel, bool isDirectory)
    {
        bool MatchesOrChild(string p) =>
            string.Equals(p, deletedRel, StringComparison.OrdinalIgnoreCase) ||
            (isDirectory && p.StartsWith(deletedRel + "/", StringComparison.OrdinalIgnoreCase));

        if (_selectedPaths.RemoveWhere(MatchesOrChild) > 0)
            SelectionRevision++;
        if (_primarySelectedPath != null && MatchesOrChild(_primarySelectedPath))
            _primarySelectedPath = _selectedPaths.FirstOrDefault();
        if (_rangeAnchorPath != null && MatchesOrChild(_rangeAnchorPath))
            _rangeAnchorPath = _primarySelectedPath;

        _clipboardPaths.RemoveAll(MatchesOrChild);
        if (_clipboardPaths.Count == 0)
            _clipboardIsCut = false;

        if (_collapsedFolders.RemoveWhere(MatchesOrChild) > 0)
            _collapseRevision++;
    }

    private static void SyncSelectedDropDirectory(MuteProject project, string selectedRel, ref string selectedDirectoryRelative)
    {
        var entry = FindEntryByRelativePath(project, selectedRel);
        if (entry != null)
        {
            if (entry.IsDirectory)
            {
                selectedDirectoryRelative = entry.RelativePath;
            }
            else
            {
                string parent = MuteProjectFileOperations.GetParentRelativePath(entry.RelativePath);
                if (!string.IsNullOrEmpty(parent))
                    selectedDirectoryRelative = parent;
            }
        }
    }

    private static void EnsureValidDropDirectory(MuteProject project, ref string selectedDirectoryRelative, bool artStudioScopeOnly = false)
    {
        string norm = MuteProjectFileOperations.NormalizeRelativePath(selectedDirectoryRelative);
        if (string.IsNullOrEmpty(norm))
        {
            selectedDirectoryRelative = "assets/bg";
            return;
        }

        if (artStudioScopeOnly &&
            !string.Equals(norm, "assets/bg", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(norm, "assets/sprites", StringComparison.OrdinalIgnoreCase) &&
            !norm.StartsWith("assets/bg/", StringComparison.OrdinalIgnoreCase) &&
            !norm.StartsWith("assets/sprites/", StringComparison.OrdinalIgnoreCase))
        {
            selectedDirectoryRelative = "assets/bg";
            return;
        }

        try
        {
            string full = MuteProjectFileOperations.ResolveSafeFullPath(project, norm);
            if (Directory.Exists(full))
            {
                selectedDirectoryRelative = norm;
                return;
            }
        }
        catch
        {
            // Fallback below
        }

        selectedDirectoryRelative = "assets/bg";
    }

    public static string GetProjectEntryIconName(MuteAssetEntry entry)
    {
        if (entry.IsDirectory)
            return "icon_folder.webp";
        if (MuteAssetTypes.IsScriptFile(entry.FileName) || MuteAssetTypes.IsCreditsFile(entry.FileName))
            return "icon_script.webp";
        if (MuteAssetTypes.IsArtFile(entry.FileName))
            return "tab_art_studio.webp";
        if (MuteAssetTypes.IsImageFile(entry.FileName))
            return "icon_image.webp";
        if (MuteAssetTypes.IsAudioFile(entry.FileName))
            return "icon_audio.webp";
        return "icon_file.webp";
    }
}
