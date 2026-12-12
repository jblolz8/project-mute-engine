using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Art;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Runtime.Audio;
using MuteEngine.Runtime.Rendering;

namespace MuteEngine.Studio.Editor.Panels;

public enum MuteInspectorMode
{
    None = 0,
    MultiSelect = 1,
    Folder = 2,
    ProjectConfig = 3,
    Image = 4,
    Script = 5,
    Audio = 6,
    OtherFile = 7,
    Art = 8
}

public sealed class FileInspectorPanel
{
    public const float CollapsedHeaderHeight = 28.0f;

    private string _cachedScriptFullPath = string.Empty;
    private DateTime _cachedScriptWriteUtc = DateTime.MinValue;
    private string[] _cachedScriptLines = [];
    private MuteParsedScript? _cachedScriptParsed;
    private int _cachedScriptMaxVisCols = 1;

    private string _cachedTabScriptFullPath = string.Empty;
    private int _cachedTabRevision = -1;
    private int _cachedTabMaxVisCols = 1;

    private string _cachedSingleStatProjectRoot = string.Empty;
    private int _cachedSingleStatRegistryVersion = -1;
    private string _cachedSingleStatFullPath = string.Empty;
    private bool _cachedSingleStatExists;
    private long _cachedSingleStatBytes;

    private string _cachedFolderProjectRoot = string.Empty;
    private int _cachedFolderRegistryVersion = -1;
    private string _cachedFolderRelativePath = "\0";
    private int _cachedFolderFiles;
    private int _cachedFolderSubfolders;
    private long _cachedFolderTotalBytes;
    private bool _cachedFolderExistsOnDisk;

    private string _cachedMultiProjectRoot = string.Empty;
    private int _cachedMultiRegistryVersion = -1;
    private int _cachedMultiSelectionRevision = -1;
    private int _cachedMultiFileCount;
    private int _cachedMultiFolderCount;
    private long _cachedMultiTotalBytes;

    private bool _isScrubbingWaveform;
    private string _scrubbingFilePath = string.Empty;

    public void ResetCache()
    {
        _cachedScriptFullPath = string.Empty;
        _cachedScriptWriteUtc = DateTime.MinValue;
        _cachedScriptLines = [];
        _cachedScriptParsed = null;
        _cachedScriptMaxVisCols = 1;

        _cachedTabScriptFullPath = string.Empty;
        _cachedTabRevision = -1;
        _cachedTabMaxVisCols = 1;

        _cachedSingleStatProjectRoot = string.Empty;
        _cachedSingleStatRegistryVersion = -1;
        _cachedSingleStatFullPath = string.Empty;
        _cachedSingleStatExists = false;
        _cachedSingleStatBytes = 0;

        _cachedFolderProjectRoot = string.Empty;
        _cachedFolderRegistryVersion = -1;
        _cachedFolderRelativePath = "\0";
        _cachedFolderFiles = 0;
        _cachedFolderSubfolders = 0;
        _cachedFolderTotalBytes = 0;
        _cachedFolderExistsOnDisk = false;

        _cachedMultiProjectRoot = string.Empty;
        _cachedMultiRegistryVersion = -1;
        _cachedMultiSelectionRevision = -1;
        _cachedMultiFileCount = 0;
        _cachedMultiFolderCount = 0;
        _cachedMultiTotalBytes = 0;

        _isScrubbingWaveform = false;
        _scrubbingFilePath = string.Empty;
        LastWaveformData = null;
    }

    public bool IsExpanded { get; set; } = true;
    public bool ImageFitToPanel { get; set; } = true;
    public bool ShowSafeZoneGuides { get; set; } = false;

    // Telemetry & hit-test rects exposed for workspace & headless tests
    public MuteInspectorMode ActiveMode { get; private set; }
    public string? InspectedRelativePath { get; private set; }
    public float2 LastPanelPos { get; private set; }
    public float2 LastPanelSize { get; private set; }
    public float2 LastHeaderToggleCenter { get; private set; }
    public int2 LastInspectedImageDimensions { get; private set; }
    public float2 LastGuidesButtonCenter { get; private set; }
    public float LastDrawnSafeZoneDialogueTopY { get; private set; }
    public float2 LastDrawnImageMin { get; private set; }
    public float2 LastDrawnImageMax { get; private set; }
    public int LastInspectedScriptLineCount { get; private set; }
    public int LastInspectedScriptBeatCount { get; private set; }
    public MuteAudioWaveformData? LastWaveformData { get; private set; }
    public float2 LastWaveformRectMin { get; private set; }
    public float2 LastWaveformRectMax { get; private set; }
    public float2 LastAudioPlayPauseButtonCenter { get; private set; }
    public float2 LastAudioStopButtonCenter { get; private set; }
    public float2 LastAudioLoopButtonCenter { get; private set; }
    public float2 LastOpenInTextEditorButtonCenter { get; private set; }
    public float2 LastOpenInArtStudioButtonCenter { get; private set; }

    public void Draw(
        float x,
        float y,
        float width,
        float height,
        MuteProject project,
        ProjectDirectoryPanel projectDirectory,
        IReadOnlyList<OpenScriptTab> openTabs,
        IMuteRenderer renderer,
        MuteAudioService audio,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action<string> onOpenScript,
        Action<string, int> onOpenScriptAtLine,
        Action onOpenProjectSettings,
        Action<string> onCopyToClipboard,
        Action<string> onStatusMessage,
        Action<string>? onOpenArtFile = null)
    {
        LastPanelPos = new float2(x, y);
        LastPanelSize = new float2(width, height);
        LastWaveformRectMin = default;
        LastWaveformRectMax = default;
        LastAudioPlayPauseButtonCenter = default;
        LastAudioStopButtonCenter = default;
        LastAudioLoopButtonCenter = default;
        LastOpenInArtStudioButtonCenter = default;

        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            _isScrubbingWaveform = false;
            _scrubbingFilePath = string.Empty;
        }

        ResolveTargetSelection(
            project,
            projectDirectory,
            out var mode,
            out string? primaryRel,
            out string? primaryFullPath,
            out MuteAssetEntry? primaryEntry);

        ActiveMode = mode;
        InspectedRelativePath = primaryRel;

        ImGui.SetNextWindowPos(new float2(x, y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, height), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(6.0f, 4.0f));

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings |
                    ImGuiWindowFlags.NoBringToFrontOnFocus;

        if (ImGui.Begin("##LeftBottomFileInspectorPanel"u8, flags))
        {
            DrawCollapsibleHeader(
                project,
                projectDirectory,
                mode,
                primaryRel,
                primaryFullPath,
                primaryEntry,
                onOpenScript,
                onCopyToClipboard,
                onStatusMessage,
                onOpenArtFile);

            if (IsExpanded && height > CollapsedHeaderHeight + 12.0f)
            {
                ImGui.Separator();
                if (primaryEntry is { IsIgnored: true } && mode != MuteInspectorMode.Art)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, MuteStudioTheme.WarningTextColor);
                    ImGui.Text("Ignored by .muteignore (excluded from linter & .mpak build)"u8);
                    ImGui.PopStyleColor();
                }

                switch (mode)
                {
                    case MuteInspectorMode.None:
                        DrawEmptyState();
                        break;

                    case MuteInspectorMode.MultiSelect:
                        DrawMultiSelectSummary(project, projectDirectory);
                        break;

                    case MuteInspectorMode.ProjectConfig:
                        DrawProjectConfigSummary(project, primaryFullPath!, onOpenProjectSettings, onOpenScript);
                        break;

                    case MuteInspectorMode.Folder:
                        DrawFolderSummary(project, primaryRel!, primaryFullPath!, tryGetEngineIcon);
                        break;

                    case MuteInspectorMode.Image:
                        DrawImageInspector(project, primaryRel!, primaryFullPath!, primaryEntry, renderer, tryGetEngineIcon, onOpenArtFile);
                        break;

                    case MuteInspectorMode.Art:
                        DrawArtInspector(project, primaryRel!, primaryFullPath!, renderer, tryGetEngineIcon, onOpenArtFile);
                        break;

                    case MuteInspectorMode.Script:
                        DrawScriptInspector(project, primaryRel!, primaryFullPath!, openTabs, tryGetEngineIcon, onOpenScript, onOpenScriptAtLine);
                        break;

                    case MuteInspectorMode.Audio:
                        DrawAudioInspector(project, primaryRel!, primaryFullPath!, primaryEntry, audio, tryGetEngineIcon, onStatusMessage);
                        break;

                    default:
                        DrawGenericFileSummary(project, primaryRel!, primaryFullPath!, tryGetEngineIcon, onOpenScript);
                        break;
                }
            }
        }
        ImGui.End();
        ImGui.PopStyleVar();
    }

    private void DrawCollapsibleHeader(
        MuteProject project,
        ProjectDirectoryPanel projectDirectory,
        MuteInspectorMode mode,
        string? primaryRel,
        string? primaryFullPath,
        MuteAssetEntry? primaryEntry,
        Action<string> onOpenScript,
        Action<string> onCopyToClipboard,
        Action<string> onStatusMessage,
        Action<string>? onOpenArtFile = null)
    {
        string arrow = IsExpanded ? "v" : ">";
        string toggleLabel = $"{arrow} File Inspector##ToggleInspector";

        ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.16f, 0.18f, 0.23f, 0.85f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.24f, 0.27f, 0.35f, 1.0f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.20f, 0.23f, 0.30f, 1.0f));
        if (ImGui.SmallButton(toggleLabel))
        {
            IsExpanded = !IsExpanded;
        }
        ImGui.PopStyleColor(3);

        LastHeaderToggleCenter = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(IsExpanded ? "Collapse File Inspector"u8 : "Expand File Inspector"u8);
        }

        string summaryBadge = mode switch
        {
            MuteInspectorMode.MultiSelect => $"{projectDirectory.SelectedPaths.Count} items",
            MuteInspectorMode.None => "No selection",
            _ when !string.IsNullOrEmpty(primaryRel) => Path.GetFileName(primaryRel),
            _ => string.Empty
        };

        if (!string.IsNullOrEmpty(summaryBadge))
        {
            ImGui.SameLine(0.0f, 8.0f);
            ImGui.TextDisabled(summaryBadge);
        }

        // Quick action buttons on right side of header when a single item exists
        if (mode is not (MuteInspectorMode.None or MuteInspectorMode.MultiSelect) && !string.IsNullOrEmpty(primaryFullPath))
        {
            bool hasOpenBtn = mode == MuteInspectorMode.Script || OpenScriptTab.IsEditableTextFile(primaryFullPath) ||
                              (mode == MuteInspectorMode.Art && onOpenArtFile != null);
            bool hasDslBtn = primaryEntry != null && MuteProjectFileOperations.TryGetDslInfo(project, primaryEntry, out _, out _);
            bool hasRevealBtn = primaryEntry != null || GetCachedSinglePathStats(project, primaryFullPath).Exists;

            float rightNeeded = 0.0f;
            if (hasOpenBtn)
                rightNeeded += ImGui.CalcTextSize("Open"u8).X + 14.0f;
            if (hasDslBtn)
                rightNeeded += ImGui.CalcTextSize("DSL"u8).X + 14.0f;
            if (hasRevealBtn)
                rightNeeded += ImGui.CalcTextSize("Reveal"u8).X + 14.0f;

            float targetX = ImGui.GetWindowWidth() - rightNeeded - 6.0f;
            float afterTextX = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + 8.0f;
            if (targetX >= afterTextX)
            {
                ImGui.SameLine(targetX);

                if (hasOpenBtn)
                {
                    if (ImGui.SmallButton("Open##InspOpen"u8))
                    {
                        if (mode == MuteInspectorMode.Art && onOpenArtFile != null)
                            onOpenArtFile(primaryFullPath);
                        else
                            onOpenScript(primaryFullPath);
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(mode == MuteInspectorMode.Art ? "Open in Art Studio"u8 : "Open script in Script Editor"u8);
                    if (hasDslBtn || hasRevealBtn)
                        ImGui.SameLine(0.0f, 4.0f);
                }

                if (hasDslBtn && primaryEntry != null &&
                    MuteProjectFileOperations.TryGetDslInfo(project, primaryEntry, out _, out string wrappedDsl))
                {
                    if (ImGui.SmallButton("DSL##InspDsl"u8))
                    {
                        onCopyToClipboard(wrappedDsl);
                        onStatusMessage($"Copied DSL directive '{wrappedDsl}' to clipboard.");
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"Copy {wrappedDsl} to clipboard");
                    if (hasRevealBtn)
                        ImGui.SameLine(0.0f, 4.0f);
                }

                if (hasRevealBtn)
                {
                    if (ImGui.SmallButton("Reveal##InspReveal"u8))
                    {
                        projectDirectory.FileExplorerLauncher(primaryFullPath);
                        onStatusMessage($"Revealed '{primaryRel}' in system File Explorer.");
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Open File Location in system File Explorer"u8);
                }
            }
        }
    }

    private static void DrawEmptyState()
    {
        ImGui.Spacing();
        ImGui.TextDisabled("Select a file in Project Directory to inspect its contents."u8);
    }

    private void DrawMultiSelectSummary(MuteProject project, ProjectDirectoryPanel projectDirectory)
    {
        if (!string.Equals(_cachedMultiProjectRoot, project.RootDirectory, StringComparison.OrdinalIgnoreCase) ||
            _cachedMultiRegistryVersion != project.AssetRegistryVersion ||
            _cachedMultiSelectionRevision != projectDirectory.SelectionRevision)
        {
            int folderCount = 0;
            int fileCount = 0;
            long totalBytes = 0;

            foreach (string rel in projectDirectory.SelectedPaths)
            {
                try
                {
                    string full = MuteProjectFileOperations.ResolveSafeFullPath(project, rel);
                    if (Directory.Exists(full))
                    {
                        folderCount++;
                    }
                    else if (File.Exists(full))
                    {
                        fileCount++;
                        totalBytes += new FileInfo(full).Length;
                    }
                }
                catch
                {
                    // Ignore invalid or inaccessible path
                }
            }

            _cachedMultiProjectRoot = project.RootDirectory;
            _cachedMultiRegistryVersion = project.AssetRegistryVersion;
            _cachedMultiSelectionRevision = projectDirectory.SelectionRevision;
            _cachedMultiFileCount = fileCount;
            _cachedMultiFolderCount = folderCount;
            _cachedMultiTotalBytes = totalBytes;
        }

        ImGui.Spacing();
        ImGui.Text($"{projectDirectory.SelectedPaths.Count} items selected");
        ImGui.TextDisabled($"Files: {_cachedMultiFileCount}  |  Folders: {_cachedMultiFolderCount}  |  Selected File Size: {FormatByteSize(_cachedMultiTotalBytes)}");
    }

    private void DrawProjectConfigSummary(
        MuteProject project,
        string fullPath,
        Action onOpenProjectSettings,
        Action<string> onOpenScript)
    {
        long bytes = GetCachedSinglePathStats(project, fullPath).Bytes;
        int scriptCount = project.Entries.Count(e => !e.IsDirectory && e.Category == "scripts");
        int assetCount = project.Entries.Count(e => !e.IsDirectory && e.Category != "scripts");

        ImGui.Text($"{MuteProject.ProjectFileName}  ({FormatByteSize(bytes)})");
        ImGui.TextDisabled($"Title: {project.Settings.Title}  |  Author: {project.Settings.Author}");
        string entryInfo = string.IsNullOrWhiteSpace(project.Settings.EntryStoryline)
            ? project.Settings.EntryScript
            : $"{project.Settings.EntryScript} -> storyline \"{project.Settings.EntryStoryline}\"";
        ImGui.TextDisabled($"Base Stage: {project.Settings.BaseWidth}x{project.Settings.BaseHeight}  |  Entry: {entryInfo}");
        ImGui.TextDisabled($"Registered Scripts: {scriptCount}  |  Assets: {assetCount}");
        ImGui.Spacing();
        if (ImGui.SmallButton("Edit Project Settings..."u8))
        {
            onOpenProjectSettings();
        }
        ImGui.SameLine(0.0f, 6.0f);
        if (ImGui.SmallButton("Open in Text Editor##OpenProjJson"u8))
        {
            onOpenScript(fullPath);
        }
        LastOpenInTextEditorButtonCenter = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;
    }

    private void DrawFolderSummary(
        MuteProject project,
        string relativePath,
        string fullPath,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon)
    {
        DrawEntryTitleLine("icon_folder.webp", $"{Path.GetFileName(relativePath)}/", relativePath, null, tryGetEngineIcon);

        if (!string.Equals(_cachedFolderProjectRoot, project.RootDirectory, StringComparison.OrdinalIgnoreCase) ||
            _cachedFolderRegistryVersion != project.AssetRegistryVersion ||
            !string.Equals(_cachedFolderRelativePath, relativePath, StringComparison.OrdinalIgnoreCase))
        {
            string prefix = relativePath + "/";
            int subFolders = 0;
            int files = 0;
            long totalBytes = 0;

            foreach (var e in project.Entries)
            {
                if (!e.RelativePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (e.IsDirectory)
                {
                    subFolders++;
                }
                else
                {
                    files++;
                    if (File.Exists(e.FullPath))
                    {
                        try { totalBytes += new FileInfo(e.FullPath).Length; } catch { }
                    }
                }
            }

            _cachedFolderProjectRoot = project.RootDirectory;
            _cachedFolderRegistryVersion = project.AssetRegistryVersion;
            _cachedFolderRelativePath = relativePath;
            _cachedFolderFiles = files;
            _cachedFolderSubfolders = subFolders;
            _cachedFolderTotalBytes = totalBytes;
            _cachedFolderExistsOnDisk = Directory.Exists(fullPath);
        }

        ImGui.TextDisabled($"Contains {_cachedFolderFiles} file(s), {_cachedFolderSubfolders} subfolder(s)  •  Total: {FormatByteSize(_cachedFolderTotalBytes)}");
        if (_cachedFolderExistsOnDisk)
        {
            ImGui.TextDisabled("Tip: Drag files onto this folder in Project Directory to move them here."u8);
        }
    }

    private void DrawGenericFileSummary(
        MuteProject project,
        string relativePath,
        string fullPath,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action<string> onOpenScript)
    {
        long bytes = GetCachedSinglePathStats(project, fullPath).Bytes;
        DrawEntryTitleLine("icon_file.webp", Path.GetFileName(relativePath), relativePath, FormatByteSize(bytes), tryGetEngineIcon);

        if (string.Equals(Path.GetFileName(fullPath), MuteProject.MuteIgnoreFileName, StringComparison.OrdinalIgnoreCase))
        {
            ImGui.TextDisabled($"Active Ignore Rules: {project.IgnoreFilter.RuleCount}  •  Excluded files remain dimmed in Studio.");
        }

        if (OpenScriptTab.IsEditableTextFile(fullPath))
        {
            ImGui.Spacing();
            if (ImGui.SmallButton("Open in Text Editor##OpenGenericText"u8))
            {
                onOpenScript(fullPath);
            }
            LastOpenInTextEditorButtonCenter = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;
        }
    }

    private (bool Exists, long Bytes) GetCachedSinglePathStats(MuteProject project, string fullPath)
    {
        if (!string.Equals(_cachedSingleStatProjectRoot, project.RootDirectory, StringComparison.OrdinalIgnoreCase) ||
            _cachedSingleStatRegistryVersion != project.AssetRegistryVersion ||
            !string.Equals(_cachedSingleStatFullPath, fullPath, StringComparison.OrdinalIgnoreCase))
        {
            bool exists = false;
            long bytes = 0;
            try
            {
                if (File.Exists(fullPath))
                {
                    exists = true;
                    bytes = new FileInfo(fullPath).Length;
                }
                else if (Directory.Exists(fullPath))
                {
                    exists = true;
                }
            }
            catch
            {
                exists = false;
                bytes = 0;
            }

            _cachedSingleStatProjectRoot = project.RootDirectory;
            _cachedSingleStatRegistryVersion = project.AssetRegistryVersion;
            _cachedSingleStatFullPath = fullPath;
            _cachedSingleStatExists = exists;
            _cachedSingleStatBytes = bytes;
        }

        return (_cachedSingleStatExists, _cachedSingleStatBytes);
    }

    private void DrawImageInspector(
        MuteProject project,
        string relativePath,
        string fullPath,
        MuteAssetEntry? entry,
        IMuteRenderer renderer,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action<string>? onOpenArtFile = null)
    {
        long fileBytes = GetCachedSinglePathStats(project, fullPath).Bytes;
        bool loaded = renderer.TryGetOrLoadTexture(fullPath, out var tex) && tex.Width > 0 && tex.Height > 0;
        LastInspectedImageDimensions = loaded ? new int2(tex.Width, tex.Height) : default;

        string sizeInfo = loaded
            ? tex.IsAnimated
                ? $"{tex.Width}x{tex.Height} px • {tex.FrameCount} frames ({tex.TotalDurationMs / 1000.0:0.0#}s loop) • {FormatByteSize(fileBytes)}"
                : $"{tex.Width}x{tex.Height} px • {FormatByteSize(fileBytes)}"
            : FormatByteSize(fileBytes);

        DrawEntryTitleLine("icon_image.webp", Path.GetFileName(relativePath), relativePath, sizeInfo, tryGetEngineIcon);

        // Second compact toolbar line: DSL token + Fit / 1:1 toggle
        if (entry != null && MuteProjectFileOperations.TryGetDslInfo(project, entry, out _, out string wrappedDsl))
        {
            ImGui.PushStyleColor(ImGuiCol.Text, MuteStudioTheme.InlineDialogueTagColor);
            ImGui.Text($"DSL: {wrappedDsl}");
            ImGui.PopStyleColor();
            ImGui.SameLine(0.0f, 10.0f);
        }

        string modeBtn = ImageFitToPanel ? "Scale: Fit" : "Scale: 1:1";
        if (ImGui.SmallButton($"{modeBtn}##InspImgScale"))
        {
            ImageFitToPanel = !ImageFitToPanel;
        }
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Toggle between Fit-to-Inspector and 1:1 native pixel zoom"u8);
        }

        ImGui.SameLine(0.0f, 6.0f);
        string guidesBtn = ShowSafeZoneGuides ? "Guides: On" : "Guides: Off";
        if (ImGui.SmallButton($"{guidesBtn}##InspImgGuides"))
        {
            ShowSafeZoneGuides = !ShowSafeZoneGuides;
        }
        LastGuidesButtonCenter = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Overlay stage safe-zone & dialogue occlusion guide lines (100% height sprite framing)"u8);
        }

        if (onOpenArtFile != null &&
            (relativePath.StartsWith("assets/bg/", StringComparison.OrdinalIgnoreCase) ||
             relativePath.StartsWith("assets/sprites/", StringComparison.OrdinalIgnoreCase)))
        {
            ImGui.SameLine(0.0f, 6.0f);
            if (ImGui.SmallButton("Edit in Art Studio##InspImgOpenArt"u8))
            {
                onOpenArtFile(fullPath);
            }
            LastOpenInArtStudioButtonCenter = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;
        }

        LastDrawnSafeZoneDialogueTopY = 0.0f;
        LastDrawnImageMin = default;
        LastDrawnImageMax = default;

        if (!loaded)
        {
            ImGui.TextDisabled("Unable to decode image preview."u8);
            return;
        }

        float availH = MathF.Max(36.0f, ImGui.GetContentRegionAvail().Y - 2.0f);
        var childFlags = ImageFitToPanel
            ? (ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
            : ImGuiWindowFlags.HorizontalScrollbar;

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(4.0f, 4.0f));
        if (ImGui.BeginChild("##InspectorImageCanvas"u8, new float2(0.0f, availH), ImGuiChildFlags.Borders, childFlags))
        {
            var dl = ImGui.GetWindowDrawList();
            float2 canvasPos = ImGui.GetWindowPos();
            float2 canvasSize = ImGui.GetWindowSize();

            float2 imgMin;
            float2 imgMax;
            if (ImageFitToPanel)
            {
                float pad = 8.0f;
                float maxW = MathF.Max(16.0f, canvasSize.X - pad * 2.0f);
                float maxH = MathF.Max(16.0f, canvasSize.Y - pad * 2.0f);
                float scale = MathF.Min(maxW / tex.Width, maxH / tex.Height);
                scale = MathF.Min(scale, 4.0f);

                float drawW = MathF.Max(1.0f, MathF.Round(tex.Width * scale));
                float drawH = MathF.Max(1.0f, MathF.Round(tex.Height * scale));
                float ix = canvasPos.X + MathF.Floor((canvasSize.X - drawW) * 0.5f);
                float iy = canvasPos.Y + MathF.Floor((canvasSize.Y - drawH) * 0.5f);

                imgMin = new float2(ix, iy);
                imgMax = new float2(ix + drawW, iy + drawH);
                DrawCheckerboardRect(dl, imgMin, imgMax, 10.0f);
                dl.AddImage(tex.TextureRef, imgMin, imgMax);
            }
            else
            {
                float drawW = tex.Width;
                float drawH = tex.Height;
                ImGui.Dummy(new float2(drawW + 8.0f, drawH + 8.0f));

                float scrollX = ImGui.GetScrollX();
                float scrollY = ImGui.GetScrollY();
                float ix = canvasPos.X + 4.0f - scrollX;
                float iy = canvasPos.Y + 4.0f - scrollY;
                if (drawW + 8.0f < canvasSize.X)
                    ix = canvasPos.X + MathF.Floor((canvasSize.X - drawW) * 0.5f);
                if (drawH + 8.0f < canvasSize.Y)
                    iy = canvasPos.Y + MathF.Floor((canvasSize.Y - drawH) * 0.5f);

                imgMin = new float2(ix, iy);
                imgMax = new float2(ix + drawW, iy + drawH);

                // Intersect checkerboard with visible canvas rect so large 4K 1:1 textures draw minimal quads
                float2 visMin = new(MathF.Max(imgMin.X, canvasPos.X), MathF.Max(imgMin.Y, canvasPos.Y));
                float2 visMax = new(MathF.Min(imgMax.X, canvasPos.X + canvasSize.X), MathF.Min(imgMax.Y, canvasPos.Y + canvasSize.Y));
                if (visMax.X > visMin.X && visMax.Y > visMin.Y)
                {
                    DrawCheckerboardRect(dl, visMin, visMax, 10.0f);
                }

                dl.AddImage(tex.TextureRef, imgMin, imgMax);
            }

            LastDrawnImageMin = imgMin;
            LastDrawnImageMax = imgMax;

            if (ShowSafeZoneGuides)
            {
                DrawSafeZoneGuidesOverlay(dl, project, entry, imgMin, imgMax);
            }

            dl.AddRect(imgMin, imgMax, MuteStudioTheme.PackCol(80, 88, 106, 220));
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    private void DrawSafeZoneGuidesOverlay(
        ImDrawListPtr dl,
        MuteProject project,
        MuteAssetEntry? entry,
        float2 imgMin,
        float2 imgMax)
    {
        float drawW = imgMax.X - imgMin.X;
        float drawH = imgMax.Y - imgMin.Y;
        if (drawW < 12.0f || drawH < 12.0f)
            return;

        int baseW = Math.Max(1, project.Settings.BaseWidth);
        int baseH = Math.Max(1, project.Settings.BaseHeight);
        var layout = MuteDialogueStyle.ComputeResponsiveLayout(
            baseW,
            baseH,
            hasSpeaker: true,
            referenceResolutionHeight: baseH);

        float boxBottomRatio = (baseH - layout.BoxBottomMargin) / baseH;
        float boxTopRatio = (baseH - layout.BoxBottomMargin - layout.BoxHeight) / baseH;
        float nameplateTopRatio = (baseH - layout.BoxBottomMargin - layout.BoxHeight - layout.NameplateHeight) / baseH;

        float boxTopY = imgMin.Y + drawH * Math.Clamp(boxTopRatio, 0.0f, 1.0f);
        float boxBottomY = imgMin.Y + drawH * Math.Clamp(boxBottomRatio, 0.0f, 1.0f);
        float nameplateTopY = imgMin.Y + drawH * Math.Clamp(nameplateTopRatio, 0.0f, 1.0f);
        LastDrawnSafeZoneDialogueTopY = boxTopY;

        dl.PushClipRect(imgMin, imgMax, true);

        // Shaded dialogue occlusion zone (the exact lower sprite region covered by the dialogue box when scaled to 100% stage height)
        dl.AddRectFilled(
            new float2(imgMin.X, boxTopY),
            new float2(imgMax.X, boxBottomY),
            MuteStudioTheme.PackCol(18, 22, 34, 115));

        // Dialogue box top line (amber) & nameplate top line (cyan)
        uint boxGuideCol = MuteStudioTheme.PackCol(250, 200, 85, 220);
        uint plateGuideCol = MuteStudioTheme.PackCol(115, 205, 255, 185);
        uint centerGuideCol = MuteStudioTheme.PackCol(160, 235, 175, 145);

        dl.AddLine(new float2(imgMin.X, boxTopY), new float2(imgMax.X, boxTopY), boxGuideCol, 1.5f);
        dl.AddLine(new float2(imgMin.X, nameplateTopY), new float2(imgMax.X, nameplateTopY), plateGuideCol, 1.0f);

        // Vertical center axis (sprites anchor horizontally around their center X at bottom Y = 100% stage height)
        float centerX = imgMin.X + drawW * MuteDialogueStyle.SlotCenterX;
        dl.AddLine(new float2(centerX, imgMin.Y), new float2(centerX, imgMax.Y), centerGuideCol, 1.0f);

        // For background images, also show the 5 horizontal stage slot anchors (far_left, left, center, right, far_right)
        if (entry?.Category == "bg")
        {
            uint slotCol = MuteStudioTheme.PackCol(160, 235, 175, 85);
            foreach (float s in MuteDialogueStyle.NonCenterSlotNormalizedXs)
            {
                float sx = imgMin.X + drawW * s;
                dl.AddLine(new float2(sx, imgMin.Y), new float2(sx, imgMax.Y), slotCol, 1.0f);
            }
        }

        if (drawW >= 95.0f && drawH >= 60.0f)
        {
            dl.AddText(new float2(imgMin.X + 4.0f, boxTopY + 2.0f), boxGuideCol, "Dialogue Occlusion");
        }

        dl.PopClipRect();
    }

    private void DrawScriptInspector(
        MuteProject project,
        string relativePath,
        string fullPath,
        IReadOnlyList<OpenScriptTab> openTabs,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action<string> onOpenScript,
        Action<string, int> onOpenScriptAtLine)
    {
        ResolveInspectedScriptContent(fullPath, openTabs, out var lines, out var parsed, out bool isOpenInTab, out bool isDirty, out int maxVisCols);

        LastInspectedScriptLineCount = lines.Count;
        LastInspectedScriptBeatCount = parsed.Beats.Count;

        string entryNormalized = MuteProjectFileOperations.NormalizeRelativePath(project.Settings.EntryScript);
        bool isEntryScript = string.Equals(relativePath, entryNormalized, StringComparison.OrdinalIgnoreCase);

        string meta = $"{lines.Count} ln • {parsed.Beats.Count} beats • {parsed.Characters.Count} chars";
        if (parsed.Storylines.Count > 0)
            meta += $" • {parsed.Storylines.Count} storylines";
        if (isDirty)
            meta += " • Modified";
        if (isEntryScript)
            meta += " • [Entry]";

        DrawEntryTitleLine("icon_script.webp", Path.GetFileName(relativePath), relativePath, meta, tryGetEngineIcon);

        if (parsed.Storylines.Count > 0)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("Storylines:"u8);
            float maxX = ImGui.GetWindowPos().X + ImGui.GetWindowWidth() - 8.0f;
            int sIdx = 0;
            foreach (var sl in parsed.Storylines.Values)
            {
                string pillLabel = $"{sl.Name}##InspStoryline_{sIdx}";
                float pillW = ImGui.CalcTextSize(sl.Name).X + 12.0f;
                float nextRight = ImGui.GetItemRectMax().X + 4.0f + pillW;
                if (sIdx == 0 || nextRight <= maxX)
                {
                    ImGui.SameLine(0.0f, 4.0f);
                }
                if (ImGui.SmallButton(pillLabel))
                {
                    onOpenScriptAtLine(fullPath, sl.StartLine);
                }
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip($"Jump to storyline \"{sl.Name}\" (Ln {sl.StartLine + 1})");
                }
                sIdx++;
            }
        }

        float availH = MathF.Max(36.0f, ImGui.GetContentRegionAvail().Y - 2.0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0.0f, 0.0f));
        if (ImGui.BeginChild(
                "##InspectorScriptCanvas"u8,
                new float2(0.0f, availH),
                ImGuiChildFlags.Borders,
                ImGuiWindowFlags.HorizontalScrollbar))
        {
            var dl = ImGui.GetWindowDrawList();
            float2 winPos = ImGui.GetWindowPos();
            float2 winSize = ImGui.GetWindowSize();
            float2 charSample = ImGui.CalcTextSize("M"u8);
            float charW = MathF.Max(5.0f, charSample.X);
            float lineH = MathF.Max(14.0f, charSample.Y + 3.0f);
            float gutterW = 36.0f;

            float contentW = gutterW + 8.0f + (maxVisCols + 2) * charW;
            float contentH = 4.0f + Math.Max(1, lines.Count) * lineH + 4.0f;
            ImGui.Dummy(new float2(contentW, contentH));

            float scrollX = ImGui.GetScrollX();
            float scrollY = ImGui.GetScrollY();
            float originX = winPos.X - scrollX;
            float originY = winPos.Y - scrollY;

            int firstLine = Math.Clamp((int)MathF.Floor((scrollY - 2.0f) / lineH), 0, lines.Count);
            int lastLine = Math.Clamp((int)MathF.Ceiling((scrollY + winSize.Y) / lineH) + 1, 0, lines.Count);

            // Double-click any row in Script Viewer to jump straight to that line in the main Script Editor
            if (ImGui.IsWindowHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            {
                float relY = ImGui.GetIO().MousePos.Y - originY - 2.0f;
                int targetLine = Math.Clamp((int)MathF.Floor(relY / lineH), 0, Math.Max(0, lines.Count - 1));
                onOpenScriptAtLine(fullPath, targetLine);
            }
            else if (ImGui.IsWindowHovered() && !isOpenInTab)
            {
                ImGui.SetTooltip("Double-click any line to open in Script Editor"u8);
            }

            // 1. Code tokens
            dl.PushClipRect(new float2(winPos.X + gutterW + 1.0f, winPos.Y), new float2(winPos.X + winSize.X, winPos.Y + winSize.Y), true);
            float textStartX = originX + gutterW + 6.0f;
            for (int lineIdx = firstLine; lineIdx < lastLine; lineIdx++)
            {
                float rowY = originY + 2.0f + lineIdx * lineH;
                string lineStr = lines[lineIdx] ?? string.Empty;
                if (lineIdx < parsed.LineTokens.Count)
                {
                    var tokens = parsed.LineTokens[lineIdx];
                    foreach (var tok in tokens)
                    {
                        if (tok.Kind == MuteTokenKind.Whitespace || string.IsNullOrEmpty(tok.Text))
                            continue;

                        uint tokCol = MuteStudioTheme.GetColorForToken(tok, parsed);
                        ScriptEditorPanel.DrawTextWithTabExpansion(
                            dl,
                            lineStr,
                            tok.StartCol,
                            tok.Text.Length,
                            0,
                            textStartX,
                            rowY + 1.0f,
                            charW,
                            tokCol);
                    }
                }
            }
            dl.PopClipRect();

            // 2. Line-number gutter
            dl.PushClipRect(winPos, new float2(winPos.X + gutterW, winPos.Y + winSize.Y), true);
            dl.AddRectFilled(winPos, new float2(winPos.X + gutterW, winPos.Y + winSize.Y), MuteStudioTheme.GutterBackgroundColor);
            for (int lineIdx = firstLine; lineIdx < lastLine; lineIdx++)
            {
                float rowY = originY + 2.0f + lineIdx * lineH;
                dl.AddText(new float2(winPos.X + 4.0f, rowY + 1.0f), MuteStudioTheme.DefaultLineNumberColor, $"{lineIdx + 1,3}");
            }
            dl.PopClipRect();

            dl.AddLine(
                new float2(winPos.X + gutterW, winPos.Y),
                new float2(winPos.X + gutterW, winPos.Y + winSize.Y),
                MuteStudioTheme.GutterSeparatorColor);
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    private void DrawAudioInspector(
        MuteProject project,
        string relativePath,
        string fullPath,
        MuteAssetEntry? entry,
        MuteAudioService audio,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action<string> onStatusMessage)
    {
        long fileBytes = GetCachedSinglePathStats(project, fullPath).Bytes;
        bool hasWaveform = audio.Waveforms.TryGetOrDecode(fullPath, audio.IsHardwareInitialized, out var wf) && wf != null;
        LastWaveformData = wf;

        string meta = wf != null
            ? $"{wf.FormatSummary} • {FormatByteSize(fileBytes)}"
            : FormatByteSize(fileBytes);

        DrawEntryTitleLine("icon_audio.webp", Path.GetFileName(relativePath), relativePath, meta, tryGetEngineIcon);

        double durationSec = wf?.DurationSeconds ?? 0.0;
        string normalizedFull = Path.GetFullPath(fullPath);
        bool isThisAuditioning = audio.IsAuditioning &&
                                 string.Equals(audio.AuditioningFilePath, normalizedFull, StringComparison.OrdinalIgnoreCase);
        bool isActivelyPlaying = isThisAuditioning && !audio.IsAuditionPaused;
        double currentPosSec = isThisAuditioning ? audio.GetAuditionPositionSeconds(normalizedFull, durationSec) : 0.0;

        // Transport Controls Row: [Play/Pause] [Stop] [Loop]   0:00.0 / 0:02.5
        string playIconName = isActivelyPlaying ? "icon_pause.webp" : "icon_play.webp";
        var (hasPlayIcon, playTex) = tryGetEngineIcon(playIconName);
        if (hasPlayIcon && playTex.Width > 0)
        {
            ImGui.Image(playTex.TextureRef, new float2(14.0f, 14.0f));
            ImGui.SameLine(0.0f, 3.0f);
        }

        string playBtnLabel = isActivelyPlaying ? "Pause##InspAudPlay" : "Play##InspAudPlay";
        if (ImGui.SmallButton(playBtnLabel))
        {
            bool nowPlaying = audio.TogglePlayPauseAudition(normalizedFull);
            onStatusMessage(nowPlaying
                ? $"Playing '{relativePath}' in File Inspector."
                : $"Paused '{relativePath}'.");
        }
        LastAudioPlayPauseButtonCenter = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;

        ImGui.SameLine(0.0f, 4.0f);
        if (ImGui.SmallButton("Stop##InspAudStop"u8))
        {
            if (isThisAuditioning)
            {
                audio.StopAudition();
                onStatusMessage("Stopped audio preview.");
            }
        }
        LastAudioStopButtonCenter = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;

        ImGui.SameLine(0.0f, 4.0f);
        bool loopActive = audio.AuditionLoop;
        if (loopActive)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.18f, 0.44f, 0.62f, 1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.22f, 0.52f, 0.72f, 1.0f));
        }
        if (ImGui.SmallButton("Loop##InspAudLoop"u8))
        {
            audio.AuditionLoop = !loopActive;
        }
        if (loopActive)
        {
            ImGui.PopStyleColor(2);
        }
        LastAudioLoopButtonCenter = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Loop audio playback in File Inspector"u8);
        }

        string timeStr = $"{FormatSeconds(currentPosSec)} / {FormatSeconds(durationSec)}";
        float timeW = ImGui.CalcTextSize(timeStr).X;
        float rightTimeX = ImGui.GetWindowWidth() - timeW - 8.0f;
        if (rightTimeX > ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + 8.0f)
        {
            ImGui.SameLine(rightTimeX);
            ImGui.TextDisabled(timeStr);
        }

        // Interactive Waveform Canvas
        float waveH = MathF.Max(48.0f, ImGui.GetContentRegionAvail().Y - 2.0f);
        float waveW = MathF.Max(40.0f, ImGui.GetContentRegionAvail().X);
        float2 waveMin = ImGui.GetCursorScreenPos();
        float2 waveMax = new(waveMin.X + waveW, waveMin.Y + waveH);
        LastWaveformRectMin = waveMin;
        LastWaveformRectMax = waveMax;

        ImGui.InvisibleButton("##InspectorWaveformScrub"u8, new float2(waveW, waveH));
        bool waveHovered = ImGui.IsItemHovered();
        var io = ImGui.GetIO();

        if (waveHovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                _isScrubbingWaveform = true;
                _scrubbingFilePath = normalizedFull;
            }
        }

        if (_isScrubbingWaveform &&
            ImGui.IsMouseDown(ImGuiMouseButton.Left) &&
            string.Equals(_scrubbingFilePath, normalizedFull, StringComparison.OrdinalIgnoreCase))
        {
            float rel01 = (io.MousePos.X - waveMin.X) / MathF.Max(1.0f, waveW);
            audio.SeekAuditionNormalized(normalizedFull, Math.Clamp(rel01, 0.0f, 1.0f), durationSec);
            isThisAuditioning = audio.IsAuditioning &&
                                string.Equals(audio.AuditioningFilePath, normalizedFull, StringComparison.OrdinalIgnoreCase);
            currentPosSec = isThisAuditioning ? audio.GetAuditionPositionSeconds(normalizedFull, durationSec) : 0.0;
        }

        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(waveMin, waveMax, true);

        dl.AddRectFilled(waveMin, waveMax, MuteStudioTheme.PackCol(18, 20, 27, 255), 4.0f);

        float midY = (waveMin.Y + waveMax.Y) * 0.5f;
        float halfAmpH = MathF.Max(8.0f, (waveH - 10.0f) * 0.5f);

        // Zero-crossing centerline
        dl.AddLine(
            new float2(waveMin.X + 4.0f, midY),
            new float2(waveMax.X - 4.0f, midY),
            MuteStudioTheme.PackCol(48, 54, 68, 220));

        float playhead01 = (durationSec > 0.0001 && isThisAuditioning)
            ? (float)Math.Clamp(currentPosSec / durationSec, 0.0, 1.0)
            : 0.0f;

        if (hasWaveform && wf != null && wf.MaxPeaks.Length > 0)
        {
            int buckets = wf.MaxPeaks.Length;
            float innerPad = 4.0f;
            float innerW = MathF.Max(8.0f, waveW - innerPad * 2.0f);
            float normGain = wf.MaxAbsPeak > 0.001f
                ? Math.Clamp(0.92f / wf.MaxAbsPeak, 1.0f, 5.0f)
                : 1.0f;

            uint playedCol = MuteStudioTheme.PackCol(84, 198, 252, 245);
            uint unplayedCol = MuteStudioTheme.PackCol(92, 108, 138, 215);

            // Group buckets if panel is narrower than bucket count so bars stay crisp
            int drawBars = Math.Clamp((int)MathF.Floor(innerW / 2.5f), 24, buckets);
            float stepX = innerW / drawBars;
            float barThickness = MathF.Max(1.2f, stepX - 1.0f);

            for (int b = 0; b < drawBars; b++)
            {
                int src0 = (b * buckets) / drawBars;
                int src1 = Math.Max(src0 + 1, ((b + 1) * buckets) / drawBars);
                src1 = Math.Min(src1, buckets);

                float bMin = 0.0f;
                float bMax = 0.0f;
                for (int k = src0; k < src1; k++)
                {
                    if (wf.MinPeaks[k] < bMin)
                        bMin = wf.MinPeaks[k];
                    if (wf.MaxPeaks[k] > bMax)
                        bMax = wf.MaxPeaks[k];
                }

                float topAmp = Math.Clamp(bMax * normGain, 0.0f, 1.0f);
                float botAmp = Math.Clamp(-bMin * normGain, 0.0f, 1.0f);
                float y0 = midY - MathF.Max(1.0f, topAmp * halfAmpH);
                float y1 = midY + MathF.Max(1.0f, botAmp * halfAmpH);
                float bx = waveMin.X + innerPad + b * stepX;

                float barProgress = (b + 0.5f) / drawBars;
                uint col = (isThisAuditioning && barProgress <= playhead01) ? playedCol : unplayedCol;
                dl.AddRectFilled(new float2(bx, y0), new float2(bx + barThickness, y1), col, 1.0f);
            }

            // Hover scrub preview guide
            if (waveHovered && !_isScrubbingWaveform)
            {
                float hoverX = Math.Clamp(io.MousePos.X, waveMin.X + innerPad, waveMax.X - innerPad);
                dl.AddLine(
                    new float2(hoverX, waveMin.Y + 2.0f),
                    new float2(hoverX, waveMax.Y - 2.0f),
                    MuteStudioTheme.PackCol(255, 255, 255, 70),
                    1.0f);
            }

            // Live playhead needle
            if (isThisAuditioning)
            {
                float needleX = waveMin.X + innerPad + playhead01 * innerW;
                uint needleCol = MuteStudioTheme.PackCol(255, 214, 102, 255);
                dl.AddLine(
                    new float2(needleX, waveMin.Y + 2.0f),
                    new float2(needleX, waveMax.Y - 2.0f),
                    needleCol,
                    2.0f);
                dl.AddTriangleFilled(
                    new float2(needleX - 4.0f, waveMin.Y + 1.0f),
                    new float2(needleX + 4.0f, waveMin.Y + 1.0f),
                    new float2(needleX, waveMin.Y + 6.5f),
                    needleCol);
            }
        }
        else
        {
            ImGui.SetCursorScreenPos(new float2(waveMin.X + 10.0f, midY - 7.0f));
            ImGui.TextDisabled(audio.IsHardwareInitialized
                ? "Waveform unavailable for this audio format."
                : "Audio hardware disabled — WAV waveform preview ready when supported.");
        }

        dl.AddRect(waveMin, waveMax, MuteStudioTheme.PackCol(68, 76, 94, 230), 4.0f);
        dl.PopClipRect();
    }

    private void ResolveInspectedScriptContent(
        string fullPath,
        IReadOnlyList<OpenScriptTab> openTabs,
        out IReadOnlyList<string> lines,
        out MuteParsedScript parsed,
        out bool isOpenInTab,
        out bool isDirty,
        out int maxVisCols)
    {
        string normalized = Path.GetFullPath(fullPath);
        for (int i = 0; i < openTabs.Count; i++)
        {
            if (string.Equals(openTabs[i].FullPath, normalized, StringComparison.OrdinalIgnoreCase))
            {
                lines = openTabs[i].Lines;
                parsed = openTabs[i].Parsed;
                isOpenInTab = true;
                isDirty = openTabs[i].IsDirty;

                if (!string.Equals(_cachedTabScriptFullPath, normalized, StringComparison.OrdinalIgnoreCase) ||
                    _cachedTabRevision != openTabs[i].Revision)
                {
                    _cachedTabScriptFullPath = normalized;
                    _cachedTabRevision = openTabs[i].Revision;
                    _cachedTabMaxVisCols = ComputeMaxVisualColumns(lines);
                }

                maxVisCols = _cachedTabMaxVisCols;
                return;
            }
        }

        isOpenInTab = false;
        isDirty = false;

        DateTime writeUtc;
        try
        {
            writeUtc = File.Exists(normalized)
                ? File.GetLastWriteTimeUtc(normalized)
                : DateTime.MinValue;
        }
        catch
        {
            writeUtc = DateTime.MinValue;
        }

        if (!string.Equals(_cachedScriptFullPath, normalized, StringComparison.OrdinalIgnoreCase) ||
            _cachedScriptWriteUtc != writeUtc ||
            _cachedScriptParsed == null)
        {
            try
            {
                string raw = File.Exists(normalized) ? File.ReadAllText(normalized) : string.Empty;
                string normalizedText = raw.Replace("\r\n", "\n").Replace('\r', '\n');
                _cachedScriptLines = normalizedText.Split('\n');
                if (_cachedScriptLines.Length == 0)
                    _cachedScriptLines = [string.Empty];
            }
            catch
            {
                _cachedScriptLines = ["// Unable to read script file (locked or inaccessible)."];
            }

            _cachedScriptParsed = MuteParser.Parse(_cachedScriptLines, normalized);
            _cachedScriptMaxVisCols = ComputeMaxVisualColumns(_cachedScriptLines);
            _cachedScriptFullPath = normalized;
            _cachedScriptWriteUtc = writeUtc;
        }

        lines = _cachedScriptLines;
        parsed = _cachedScriptParsed;
        maxVisCols = _cachedScriptMaxVisCols;
    }

    private static int ComputeMaxVisualColumns(IReadOnlyList<string> lines)
    {
        int maxVisCols = 1;
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i] ?? string.Empty;
            int vc = ScriptEditorPanel.GetVisualColumn(line, line.Length, 0);
            if (vc > maxVisCols)
                maxVisCols = vc;
        }
        return maxVisCols;
    }

    private static void ResolveTargetSelection(
        MuteProject project,
        ProjectDirectoryPanel projectDirectory,
        out MuteInspectorMode mode,
        out string? primaryRel,
        out string? primaryFullPath,
        out MuteAssetEntry? primaryEntry)
    {
        mode = MuteInspectorMode.None;
        primaryRel = null;
        primaryFullPath = null;
        primaryEntry = null;

        if (projectDirectory.SelectedPaths.Count > 1)
        {
            mode = MuteInspectorMode.MultiSelect;
            primaryRel = projectDirectory.PrimarySelectedPath;
            return;
        }

        string? sel = projectDirectory.PrimarySelectedPath;
        if (string.IsNullOrWhiteSpace(sel) && projectDirectory.SelectedPaths.Count == 1)
        {
            sel = projectDirectory.SelectedPaths.FirstOrDefault();
        }

        if (string.IsNullOrWhiteSpace(sel))
            return;

        string norm = MuteProjectFileOperations.NormalizeRelativePath(sel);
        primaryRel = norm;

        if (string.Equals(norm, MuteProject.ProjectFileName, StringComparison.OrdinalIgnoreCase))
        {
            primaryFullPath = project.ProjectFilePath;
            mode = MuteInspectorMode.ProjectConfig;
            return;
        }

        foreach (var e in project.Entries)
        {
            if (string.Equals(e.RelativePath, norm, StringComparison.OrdinalIgnoreCase))
            {
                primaryEntry = e;
                break;
            }
        }

        try
        {
            primaryFullPath = primaryEntry?.FullPath ?? MuteProjectFileOperations.ResolveSafeFullPath(project, norm);
        }
        catch
        {
            mode = MuteInspectorMode.None;
            return;
        }

        if ((primaryEntry?.IsDirectory == true) || Directory.Exists(primaryFullPath))
        {
            mode = MuteInspectorMode.Folder;
            return;
        }

        string fileName = Path.GetFileName(norm);
        if (MuteAssetTypes.IsArtFile(fileName))
            mode = MuteInspectorMode.Art;
        else if (MuteAssetTypes.IsImageFile(fileName))
            mode = MuteInspectorMode.Image;
        else if (MuteAssetTypes.IsScriptFile(fileName))
            mode = MuteInspectorMode.Script;
        else if (MuteAssetTypes.IsAudioFile(fileName))
            mode = MuteInspectorMode.Audio;
        else
            mode = MuteInspectorMode.OtherFile;
    }

    private void DrawArtInspector(
        MuteProject project,
        string relativePath,
        string fullPath,
        IMuteRenderer renderer,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action<string>? onOpenArtFile)
    {
        long fileBytes = GetCachedSinglePathStats(project, fullPath).Bytes;
        DrawEntryTitleLine("tab_art_studio.webp", Path.GetFileName(relativePath), relativePath, FormatByteSize(fileBytes), tryGetEngineIcon);

        ImGui.TextDisabled($"Mute Art Document (.mart)  •  Companion Format: {project.Settings.ArtExportFormat.ToDisplayName()}");
        ImGui.TextDisabled("Automatically excluded from .mpak release builds via .muteignore.");

        if (onOpenArtFile != null)
        {
            if (ImGui.SmallButton("Open in Art Studio##InspArtOpenBtn"u8))
            {
                onOpenArtFile(fullPath);
            }
            LastOpenInArtStudioButtonCenter = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;
        }

        // If a companion exported image exists next to the .mart file, show its live thumbnail preview
        string companionExt = project.Settings.ArtExportFormat.ToExtension();
        string companionPath = Path.ChangeExtension(fullPath, companionExt);
        if (!File.Exists(companionPath))
        {
            foreach (string ext in new[] { ".png", ".webp" })
            {
                string cand = Path.ChangeExtension(fullPath, ext);
                if (File.Exists(cand))
                {
                    companionPath = cand;
                    break;
                }
            }
        }

        if (File.Exists(companionPath) && renderer.TryGetOrLoadTexture(companionPath, out var tex) && tex.Width > 0 && tex.Height > 0)
        {
            LastInspectedImageDimensions = new int2(tex.Width, tex.Height);
            ImGui.SameLine(0.0f, 8.0f);
            ImGui.TextDisabled($"Companion: {Path.GetFileName(companionPath)} ({tex.Width}x{tex.Height})");

            float availH = MathF.Max(36.0f, ImGui.GetContentRegionAvail().Y - 2.0f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(4.0f, 4.0f));
            if (ImGui.BeginChild("##InspectorArtCompanionCanvas"u8, new float2(0.0f, availH), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar))
            {
                var dl = ImGui.GetWindowDrawList();
                float2 canvasPos = ImGui.GetWindowPos();
                float2 canvasSize = ImGui.GetWindowSize();
                float pad = 8.0f;
                float maxW = MathF.Max(16.0f, canvasSize.X - pad * 2.0f);
                float maxH = MathF.Max(16.0f, canvasSize.Y - pad * 2.0f);
                float scale = MathF.Min(MathF.Min(maxW / tex.Width, maxH / tex.Height), 4.0f);
                float drawW = MathF.Max(1.0f, MathF.Round(tex.Width * scale));
                float drawH = MathF.Max(1.0f, MathF.Round(tex.Height * scale));
                float ix = canvasPos.X + MathF.Floor((canvasSize.X - drawW) * 0.5f);
                float iy = canvasPos.Y + MathF.Floor((canvasSize.Y - drawH) * 0.5f);
                float2 imgMin = new(ix, iy);
                float2 imgMax = new(ix + drawW, iy + drawH);
                DrawCheckerboardRect(dl, imgMin, imgMax, 10.0f);
                dl.AddImage(tex.TextureRef, imgMin, imgMax);
                dl.AddRect(imgMin, imgMax, MuteStudioTheme.PackCol(80, 88, 106, 220));
            }
            ImGui.EndChild();
            ImGui.PopStyleVar();
        }
    }

    private static void DrawEntryTitleLine(
        string iconName,
        string displayName,
        string relativePath,
        string? rightDetail,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon)
    {
        var (hasIcon, iconTex) = tryGetEngineIcon(iconName);
        if (hasIcon && iconTex.Width > 0)
        {
            ImGui.Image(iconTex.TextureRef, new float2(15.0f, 15.0f));
            ImGui.SameLine(0.0f, 5.0f);
        }

        ImGui.Text(displayName);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(relativePath);
        }

        if (!string.IsNullOrEmpty(rightDetail))
        {
            float detailW = ImGui.CalcTextSize(rightDetail).X;
            float rightX = ImGui.GetWindowWidth() - detailW - 8.0f;
            if (rightX > ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + 10.0f)
            {
                ImGui.SameLine(rightX);
                ImGui.TextDisabled(rightDetail);
            }
        }
    }

    private static void DrawCheckerboardRect(ImDrawListPtr dl, float2 min, float2 max, float tileSize)
    {
        uint light = MuteStudioTheme.PackCol(54, 58, 68, 255);
        uint dark = MuteStudioTheme.PackCol(34, 37, 45, 255);
        dl.AddRectFilled(min, max, dark);

        dl.PushClipRect(min, max, true);
        int cols = Math.Min(256, (int)MathF.Ceiling((max.X - min.X) / tileSize));
        int rows = Math.Min(256, (int)MathF.Ceiling((max.Y - min.Y) / tileSize));
        for (int r = 0; r < rows; r++)
        {
            float y0 = min.Y + r * tileSize;
            float y1 = MathF.Min(max.Y, y0 + tileSize);
            for (int c = (r & 1); c < cols; c += 2)
            {
                float x0 = min.X + c * tileSize;
                float x1 = MathF.Min(max.X, x0 + tileSize);
                dl.AddRectFilled(new float2(x0, y0), new float2(x1, y1), light);
            }
        }
        dl.PopClipRect();
    }

    private static string FormatSeconds(double seconds)
    {
        if (seconds <= 0.0 || double.IsNaN(seconds) || double.IsInfinity(seconds))
            return "0:00.0";

        int mins = (int)(seconds / 60.0);
        double secs = seconds - mins * 60.0;
        return $"{mins}:{secs:00.0}";
    }

    private static string FormatByteSize(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes / (1024.0 * 1024.0):0.##} MB";
    }
}
