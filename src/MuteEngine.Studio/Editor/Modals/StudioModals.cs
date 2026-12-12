using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Project;
using MuteEngine.Runtime.Rendering;
using MuteEngine.Studio.Settings;

namespace MuteEngine.Studio.Editor.Modals;

public enum DirtyModalResolution
{
    SaveAndContinue,
    Discard,
    Cancel
}

public enum MuteWorkspaceTab
{
    FullPreview,
    StoryWriting,
    ArtStudio
}

public sealed class StudioModals
{
    private bool _openNewProjectModal;
    private bool _openSaveAsProjectModal;
    private bool _openProjectModal;
    private bool _openProjectSettingsModal;
    private bool _openStudioSettingsModal;
    private bool _openNewScriptModal;
    private bool _openUnsavedChangesModal;
    private bool _openExportReleaseModal;
    private string _modalPathBuffer = string.Empty;
    private string _exportOutputDirBuffer = string.Empty;
    private string _exportPlayerTemplateDirBuffer = string.Empty;
    private string? _exportModalErrorMessage;
    private bool _exportPortableSaves;
    private bool _exportStartFullscreen;
    private string _newScriptNameBuffer = "episode_2.mscript";
    private readonly Dictionary<string, ImInputString> _inputBuffers = new(StringComparer.Ordinal);

    public float2 LastGuideButtonMin { get; private set; }
    public float2 LastGuideButtonMax { get; private set; }
    public float2 LastGuideButtonCenter => (LastGuideButtonMin + LastGuideButtonMax) * 0.5f;

    public float2 LastFullPreviewTabMin { get; private set; }
    public float2 LastFullPreviewTabMax { get; private set; }
    public float2 LastFullPreviewTabCenter => (LastFullPreviewTabMin + LastFullPreviewTabMax) * 0.5f;

    public float2 LastStoryWritingTabMin { get; private set; }
    public float2 LastStoryWritingTabMax { get; private set; }
    public float2 LastStoryWritingTabCenter => (LastStoryWritingTabMin + LastStoryWritingTabMax) * 0.5f;

    public float2 LastArtStudioTabMin { get; private set; }
    public float2 LastArtStudioTabMax { get; private set; }
    public float2 LastArtStudioTabCenter => (LastArtStudioTabMin + LastArtStudioTabMax) * 0.5f;

    public void TriggerUnsavedChangesModal()
    {
        _openUnsavedChangesModal = true;
    }

    public void TriggerNewProjectModal(string defaultPath)
    {
        _modalPathBuffer = defaultPath;
        _openNewProjectModal = true;
    }

    public void TriggerProjectSettingsModal()
    {
        _openProjectSettingsModal = true;
    }

    public void TriggerStudioSettingsModal()
    {
        _openStudioSettingsModal = true;
    }

    public void TriggerNewScriptModal(string defaultFileName)
    {
        _newScriptNameBuffer = defaultFileName;
        _openNewScriptModal = true;
    }

    public void TriggerExportReleaseModal(MuteProject project, string? defaultPlayerTemplateDir)
    {
        _exportOutputDirBuffer = MuteReleaseExporter.GetDefaultReleaseOutputDirectory(project);
        _exportPlayerTemplateDirBuffer = defaultPlayerTemplateDir ?? string.Empty;
        _exportModalErrorMessage = null;
        _openExportReleaseModal = true;
    }

    public void DrawTopToolbar(
        float width,
        float height,
        MuteProject project,
        string backendName,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        Action onSaveProject,
        Action<MuteProject> onLoadProject,
        Action<string> onSetStatusMessage,
        Func<(bool Success, string FolderPath)> tryPickFolder,
        Action? onFormatActiveScript = null,
        MuteStudioSettings? studioSettings = null,
        bool isGuideOpen = false,
        Action? onToggleGuide = null,
        MuteWorkspaceTab activeWorkspaceTab = MuteWorkspaceTab.StoryWriting,
        Action<MuteWorkspaceTab>? onSelectWorkspaceTab = null,
        Func<string?>? resolveDefaultPlayerTemplateDir = null,
        Action? onTestPackedBuild = null)
    {
        ImGui.SetNextWindowPos(new float2(0, 0), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, height), ImGuiCond.Always);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings |
                    ImGuiWindowFlags.NoBringToFrontOnFocus;

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(8.0f, 4.0f));
        bool toolbarOpen = ImGui.Begin("##MuteTopToolbar", flags);
        ImGui.PopStyleVar();

        if (toolbarOpen)
        {
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(8.0f, 3.0f));
            bool fileClicked = ImGui.Button("File"u8);
            ImGui.PopStyleVar();

            if (fileClicked)
            {
                ImGui.OpenPopup("MuteFileMenuPopup"u8);
            }

            float2 fileBtnMin = ImGui.GetItemRectMin();
            float2 fileBtnMax = ImGui.GetItemRectMax();
            ImGui.SetNextWindowPos(new float2(fileBtnMin.X, fileBtnMax.Y), ImGuiCond.Appearing);

            if (ImGui.BeginPopup("MuteFileMenuPopup"u8))
            {
                if (ImGui.MenuItem("New Project"u8))
                {
                    _modalPathBuffer = Path.Combine(Path.GetDirectoryName(project.RootDirectory) ?? project.RootDirectory, "NewMuteVNProject");
                    _openNewProjectModal = true;
                }

                if (ImGui.MenuItem("Save Project (Ctrl+S)"u8))
                {
                    onSaveProject();
                }

                if (onFormatActiveScript != null && ImGui.MenuItem("Format Active Script (Shift+Alt+F)"u8))
                {
                    onFormatActiveScript();
                }

                if (ImGui.MenuItem("Save as New Project"u8))
                {
                    _modalPathBuffer = project.RootDirectory + "_Copy";
                    _openSaveAsProjectModal = true;
                }

                if (ImGui.MenuItem("Open Project"u8))
                {
                    var (pickedOk, pickedDir) = tryPickFolder();
                    if (!pickedOk)
                    {
                        _modalPathBuffer = project.RootDirectory;
                        _openProjectModal = true;
                    }
                    else
                    {
                        onLoadProject(MuteProject.LoadExisting(pickedDir));
                    }
                }

                if (ImGui.BeginMenu("Open Recent"u8))
                {
                    bool anyShown = false;
                    if (studioSettings != null)
                    {
                        foreach (string recentPath in studioSettings.RecentProjects.ToArray())
                        {
                            if (!Directory.Exists(recentPath))
                                continue;
                            anyShown = true;
                            string folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(recentPath));
                            string itemLabel = $"{folderName}  ({recentPath})##Recent_{recentPath}";
                            if (ImGui.MenuItem(itemLabel))
                            {
                                onLoadProject(MuteProject.LoadExisting(recentPath));
                            }
                        }
                    }

                    if (!anyShown)
                    {
                        ImGui.BeginDisabled();
                        ImGui.MenuItem("No recent projects"u8);
                        ImGui.EndDisabled();
                    }

                    ImGui.EndMenu();
                }

                ImGui.Separator();

                if (ImGui.MenuItem("Project Settings"u8))
                {
                    _openProjectSettingsModal = true;
                }

                if (ImGui.MenuItem("Settings"u8))
                {
                    _openStudioSettingsModal = true;
                }

                ImGui.Separator();

                if (ImGui.MenuItem("Export Release..."u8))
                {
                    TriggerExportReleaseModal(project, resolveDefaultPlayerTemplateDir?.Invoke());
                }

                if (ImGui.MenuItem("Test Packed Build"u8))
                {
                    onTestPackedBuild?.Invoke();
                }

                ImGui.EndPopup();
            }

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("|"u8);
            ImGui.SameLine();
            ImGui.Text($"Project: {project.Settings.Title}");
            ImGui.SameLine();
            ImGui.TextDisabled($"[{backendName}]");

            float iconSize = 16.0f;
            float2 iconDim = new(iconSize, iconSize);

            // Top-bar Workspace Mode Tabs: Full Preview | Story Writing | Art Studio
            ImGui.SameLine(0.0f, 10.0f);
            ImGui.TextDisabled("|"u8);
            ImGui.SameLine(0.0f, 8.0f);

            DrawWorkspaceTabButton(
                "Full Preview",
                "##TopTabFullPreview",
                "tab_play_preview.webp",
                activeWorkspaceTab == MuteWorkspaceTab.FullPreview,
                tryGetEngineIcon,
                iconDim,
                out var fpMin,
                out var fpMax,
                () => onSelectWorkspaceTab?.Invoke(MuteWorkspaceTab.FullPreview));
            LastFullPreviewTabMin = fpMin;
            LastFullPreviewTabMax = fpMax;

            ImGui.SameLine(0.0f, 4.0f);
            DrawWorkspaceTabButton(
                "Story Writing",
                "##TopTabStoryWriting",
                "tab_story_writing.webp",
                activeWorkspaceTab == MuteWorkspaceTab.StoryWriting,
                tryGetEngineIcon,
                iconDim,
                out var swMin,
                out var swMax,
                () => onSelectWorkspaceTab?.Invoke(MuteWorkspaceTab.StoryWriting));
            LastStoryWritingTabMin = swMin;
            LastStoryWritingTabMax = swMax;

            ImGui.SameLine(0.0f, 4.0f);
            DrawWorkspaceTabButton(
                "Art Studio",
                "##TopTabArtStudio",
                "tab_art_studio.webp",
                activeWorkspaceTab == MuteWorkspaceTab.ArtStudio,
                tryGetEngineIcon,
                iconDim,
                out var asMin,
                out var asMax,
                () => onSelectWorkspaceTab?.Invoke(MuteWorkspaceTab.ArtStudio));
            LastArtStudioTabMin = asMin;
            LastArtStudioTabMax = asMax;

            var (foundSettingsIcon, settingsTex) = tryGetEngineIcon("icon_settings.webp");

            const float rightSpacing = 6.0f;
            float guideBtnWidth = ImGui.CalcTextSize("Guide"u8).X + 16.0f;
            float settingsBtnWidth = foundSettingsIcon
                ? (iconSize + 8.0f)
                : (ImGui.CalcTextSize("Settings"u8).X + 16.0f);
            float totalRightWidth = guideBtnWidth + rightSpacing + settingsBtnWidth;

            ImGui.SameLine();
            float rightEdgeX = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - totalRightWidth;
            if (rightEdgeX > ImGui.GetCursorPosX())
                ImGui.SetCursorPosX(rightEdgeX);

            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(8.0f, 2.0f));
            if (isGuideOpen)
            {
                ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.18f, 0.42f, 0.65f, 1.0f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.24f, 0.50f, 0.75f, 1.0f));
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.15f, 0.36f, 0.56f, 1.0f));
            }

            if (ImGui.Button("Guide##TopGuideBtn"u8))
            {
                onToggleGuide?.Invoke();
            }
            LastGuideButtonMin = ImGui.GetItemRectMin();
            LastGuideButtonMax = ImGui.GetItemRectMax();

            if (isGuideOpen)
            {
                ImGui.PopStyleColor(3);
            }
            ImGui.PopStyleVar();

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("Quick Scripting & Studio Guide (F1)"u8);
            }

            ImGui.SameLine(0.0f, rightSpacing);
            if (foundSettingsIcon)
            {
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(4.0f, 2.0f));
                if (ImGui.ImageButton("##TopSettingsBtn"u8, settingsTex.TextureRef, iconDim))
                {
                    _openStudioSettingsModal = true;
                }
                ImGui.PopStyleVar();
            }
            else
            {
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(8.0f, 2.0f));
                if (ImGui.Button("Settings##TopSettingsBtn"u8))
                {
                    _openStudioSettingsModal = true;
                }
                ImGui.PopStyleVar();
            }
        }
        ImGui.End();
    }

    public void DrawModals(
        MuteProject project,
        MuteStudioSettings studioSettings,
        bool nfdInitialized,
        Action onSaveProject,
        Action<MuteProject> onLoadProject,
        Action<string> onOpenScriptTab,
        Action<string> onSetStatusMessage,
        Func<(bool Success, string FolderPath)> tryPickFolder,
        Action? onProjectSettingsSaved = null,
        Action? onStudioSettingsReset = null,
        bool hasPendingDirtyConfirmation = false,
        string pendingDirtyPrompt = "",
        Action<DirtyModalResolution>? onResolveDirtyConfirmation = null,
        Action? onRestoreDefaultBrushPresets = null,
        Func<string, string?, bool, bool, MuteReleaseExportResult>? onExportReleaseBundle = null,
        Func<string?, MuteReleaseExportResult>? onTestPackedBuild = null,
        Func<MuteReleaseExportResult>? onPackMpakOnly = null)
    {
        if (_openNewProjectModal)
        {
            ImGui.OpenPopup("New Project##Modal"u8);
            _openNewProjectModal = false;
        }
        if (ImGui.BeginPopupModal("New Project##Modal"u8))
        {
            ImGui.Text("Create a new Mute Visual Novel project folder:"u8);
            DrawTextInput("Folder Path##NewProjPath", ref _modalPathBuffer, 512);
            if (nfdInitialized && ImGui.Button("Browse..."u8))
            {
                var (ok, picked) = tryPickFolder();
                if (ok)
                    _modalPathBuffer = picked;
            }
            ImGui.Separator();
            if (ImGui.Button("Create Project"u8))
            {
                if (!string.IsNullOrWhiteSpace(_modalPathBuffer))
                {
                    var newProj = MuteProject.CreateNew(_modalPathBuffer);
                    onLoadProject(newProj);
                }
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("Cancel"u8))
                ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openSaveAsProjectModal)
        {
            ImGui.OpenPopup("Save as New Project##Modal"u8);
            _openSaveAsProjectModal = false;
        }
        if (ImGui.BeginPopupModal("Save as New Project##Modal"u8))
        {
            ImGui.Text("Copy current project to a new directory:"u8);
            DrawTextInput("Target Folder##SaveAsPath", ref _modalPathBuffer, 512);
            if (nfdInitialized && ImGui.Button("Browse..."u8))
            {
                var (ok, picked) = tryPickFolder();
                if (ok)
                    _modalPathBuffer = picked;
            }
            ImGui.Separator();
            if (ImGui.Button("Save Copy"u8))
            {
                if (!string.IsNullOrWhiteSpace(_modalPathBuffer))
                {
                    onSaveProject();
                    project.SaveAsNewProject(_modalPathBuffer);
                    onLoadProject(project);
                }
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("Cancel"u8))
                ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openProjectModal)
        {
            ImGui.OpenPopup("Open Project##Modal"u8);
            _openProjectModal = false;
        }
        if (ImGui.BeginPopupModal("Open Project##Modal"u8))
        {
            ImGui.Text("Enter path to an existing Mute project directory:"u8);
            DrawTextInput("Project Directory##OpenProjPath", ref _modalPathBuffer, 512);
            ImGui.Separator();
            if (ImGui.Button("Open"u8))
            {
                if (!string.IsNullOrWhiteSpace(_modalPathBuffer))
                {
                    string candidate = _modalPathBuffer.Trim();
                    if (Directory.Exists(candidate))
                    {
                        onLoadProject(MuteProject.LoadExisting(candidate));
                        ImGui.CloseCurrentPopup();
                    }
                    else
                    {
                        onSetStatusMessage($"Cannot open project: directory does not exist ('{candidate}').");
                    }
                }
                else
                {
                    ImGui.CloseCurrentPopup();
                }
            }
            ImGui.SameLine();
            if (ImGui.Button("Cancel"u8))
                ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openProjectSettingsModal)
        {
            ImGui.OpenPopup("Project Settings##Modal"u8);
            _openProjectSettingsModal = false;
        }
        if (ImGui.BeginPopupModal("Project Settings##Modal"u8))
        {
            string title = project.Settings.Title;
            if (DrawTextInput("Project Title", ref title, 256))
                project.Settings.Title = title;

            string author = project.Settings.Author;
            if (DrawTextInput("Author / Studio", ref author, 256))
                project.Settings.Author = author;

            int w = project.Settings.BaseWidth;
            if (ImGui.InputInt("Base Width"u8, ref w))
                project.Settings.BaseWidth = Math.Clamp(w, 640, 3840);

            int h = project.Settings.BaseHeight;
            if (ImGui.InputInt("Base Height"u8, ref h))
                project.Settings.BaseHeight = Math.Clamp(h, 360, 2160);

            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("Presets:"u8);
            ImGui.SameLine();
            if (ImGui.SmallButton("720p (Default)"u8))
            {
                project.Settings.BaseWidth = 1280;
                project.Settings.BaseHeight = 720;
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("1080p"u8))
            {
                project.Settings.BaseWidth = 1920;
                project.Settings.BaseHeight = 1080;
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("480p"u8))
            {
                project.Settings.BaseWidth = 854;
                project.Settings.BaseHeight = 480;
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("360p"u8))
            {
                project.Settings.BaseWidth = 640;
                project.Settings.BaseHeight = 360;
            }
            ImGui.TextDisabled("Defines the game's default output resolution & stage aspect ratio."u8);

            string entry = project.Settings.EntryScript;
            if (DrawTextInput("Entry Script", ref entry, 256))
                project.Settings.EntryScript = entry;

            string entryStoryline = project.Settings.EntryStoryline ?? string.Empty;
            if (DrawTextInput("Entry Storyline (optional)", ref entryStoryline, 256))
                project.Settings.EntryStoryline = entryStoryline.Trim();

            string key = project.Settings.ArchivePassphrase;
            if (DrawTextInput("Archive Passphrase (.mpak)", ref key, 256))
                project.Settings.ArchivePassphrase = key;

            ImGui.Spacing();
            ImGui.AlignTextToFramePadding();
            ImGui.Text("Art Companion Export Format (.mart):"u8);
            ImGui.SameLine();
            if (ImGui.RadioButton("PNG (.png)"u8, project.Settings.ArtExportFormat == MuteArtExportFormat.Png))
                project.Settings.ArtExportFormat = MuteArtExportFormat.Png;
            ImGui.SameLine();
            if (ImGui.RadioButton("WebP (.webp)"u8, project.Settings.ArtExportFormat == MuteArtExportFormat.Webp))
                project.Settings.ArtExportFormat = MuteArtExportFormat.Webp;
            ImGui.TextDisabled("When saving a .mart file in Art Studio, this image format is automatically saved/updated alongside it."u8);

            ImGui.Separator();
            if (ImGui.Button("Save Settings"u8))
            {
                project.SaveProjectMetadata();
                onProjectSettingsSaved?.Invoke();
                onSetStatusMessage("Saved Project Settings to project.mute.json.");
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("Close"u8))
                ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openStudioSettingsModal)
        {
            ImGui.OpenPopup("Settings##Modal"u8);
            _openStudioSettingsModal = false;
        }
        if (ImGui.BeginPopupModal("Settings##Modal"u8))
        {
            ImGui.Text("Text Editor"u8);
            bool editorWrap = studioSettings.EditorWordWrap;
            if (ImGui.Checkbox("Word Wrap (editor.wordWrap)"u8, ref editorWrap))
            {
                studioSettings.EditorWordWrap = editorWrap;
                studioSettings.SaveUserSettings();
                onSetStatusMessage($"Updated editor.wordWrap = {editorWrap.ToString().ToLowerInvariant()} in user-settings.json.");
            }

            bool quickSuggestions = studioSettings.EditorQuickSuggestions;
            if (ImGui.Checkbox("Quick Suggestions / IntelliSense (editor.quickSuggestions)"u8, ref quickSuggestions))
            {
                studioSettings.EditorQuickSuggestions = quickSuggestions;
                studioSettings.SaveUserSettings();
                onSetStatusMessage($"Updated editor.quickSuggestions = {quickSuggestions.ToString().ToLowerInvariant()} in user-settings.json.");
            }

            bool acceptOnEnter = studioSettings.EditorAcceptSuggestionOnEnter;
            if (ImGui.Checkbox("Accept Suggestion on Enter (editor.acceptSuggestionOnEnter)"u8, ref acceptOnEnter))
            {
                studioSettings.EditorAcceptSuggestionOnEnter = acceptOnEnter;
                studioSettings.SaveUserSettings();
                onSetStatusMessage($"Updated editor.acceptSuggestionOnEnter = {acceptOnEnter.ToString().ToLowerInvariant()} in user-settings.json.");
            }

            bool autoClosingPairs = studioSettings.EditorAutoClosingPairs;
            if (ImGui.Checkbox("Auto-Close Dialogue (\") & Directive (*) Pairs (editor.autoClosingPairs)"u8, ref autoClosingPairs))
            {
                studioSettings.EditorAutoClosingPairs = autoClosingPairs;
                studioSettings.SaveUserSettings();
                onSetStatusMessage($"Updated editor.autoClosingPairs = {autoClosingPairs.ToString().ToLowerInvariant()} in user-settings.json.");
            }

            bool formatOnSave = studioSettings.EditorFormatOnSave;
            if (ImGui.Checkbox("Format .mscript on Save (editor.formatOnSave)"u8, ref formatOnSave))
            {
                studioSettings.EditorFormatOnSave = formatOnSave;
                studioSettings.SaveUserSettings();
                onSetStatusMessage($"Updated editor.formatOnSave = {formatOnSave.ToString().ToLowerInvariant()} in user-settings.json.");
            }

            ImGui.Separator();
            ImGui.Text("Errors & Warnings Panel"u8);
            bool diagWrap = studioSettings.DiagnosticsWordWrap;
            if (ImGui.Checkbox("Word Wrap (diagnostics.wordWrap)"u8, ref diagWrap))
            {
                studioSettings.DiagnosticsWordWrap = diagWrap;
                studioSettings.SaveUserSettings();
                onSetStatusMessage($"Updated diagnostics.wordWrap = {diagWrap.ToString().ToLowerInvariant()} in user-settings.json.");
            }

            ImGui.Separator();
            ImGui.Text("Stage Preview"u8);
            bool crispUi = studioSettings.PreviewCrispUi;
            if (ImGui.Checkbox("Crisp Native-Res Vector UI & Text Overlay (preview.crispUi)"u8, ref crispUi))
            {
                studioSettings.PreviewCrispUi = crispUi;
                studioSettings.SaveUserSettings();
                onSetStatusMessage($"Updated preview.crispUi = {crispUi.ToString().ToLowerInvariant()} in user-settings.json.");
            }
            ImGui.TextDisabled("When enabled, stage art renders at the debug resolution while dialogue UI renders crisply at display pixels."u8);

            ImGui.Separator();
            ImGui.Text("Art Studio / Tablet Input API"u8);
            bool useWinInk = studioSettings.ArtTabletInputApi == MuteTabletInputApi.WindowsInk;
            if (ImGui.RadioButton("Windows 8+ Pointer Input (Windows Ink)##TabletWinInk"u8, useWinInk))
            {
                studioSettings.ArtTabletInputApi = MuteTabletInputApi.WindowsInk;
                studioSettings.SaveUserSettings();
                onSetStatusMessage("Updated art.tabletInputApi = windowsInk in user-settings.json.");
            }
            ImGui.SameLine();
            if (ImGui.RadioButton("WinTab (wintab32.dll)##TabletWinTab"u8, !useWinInk))
            {
                studioSettings.ArtTabletInputApi = MuteTabletInputApi.WinTab;
                studioSettings.SaveUserSettings();
                onSetStatusMessage("Updated art.tabletInputApi = wintab in user-settings.json.");
            }
            ImGui.TextDisabled("Choose Windows Ink for modern pen drivers, or WinTab if Windows Ink is disabled in your tablet driver."u8);

            ImGui.Spacing();
            ImGui.Text("Art Studio / Brush Presets"u8);
            if (ImGui.Button("Restore Default Brush Presets##SettingsRestoreBrushes"u8))
            {
                studioSettings.ResetBrushPresetsToDefaults(saveImmediately: true);
                onRestoreDefaultBrushPresets?.Invoke();
                onSetStatusMessage("Restored default Art Studio brush presets in user-settings.json.");
            }
            ImGui.SameLine();
            ImGui.TextDisabled(studioSettings.HasCustomBrushPresets
                ? "(Custom brush preset overrides active in user-settings.json)"
                : "(Using built-in default brush presets)");

            ImGui.Separator();
            ImGui.TextDisabled($"Settings File: {studioSettings.UserSettingsPath}");

            ImGui.Separator();
            if (ImGui.Button("Reset to Defaults"u8))
            {
                studioSettings.ResetToDefaults();
                onStudioSettingsReset?.Invoke();
                onSetStatusMessage("Reset user-settings.json to built-in default values.");
            }
            ImGui.SameLine();
            if (ImGui.Button("Close"u8))
            {
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }

        if (_openUnsavedChangesModal || hasPendingDirtyConfirmation)
        {
            if (_openUnsavedChangesModal)
            {
                ImGui.OpenPopup("Unsaved Changes##Modal"u8);
                _openUnsavedChangesModal = false;
            }
        }
        if (ImGui.BeginPopupModal("Unsaved Changes##Modal"u8))
        {
            string promptText = !string.IsNullOrWhiteSpace(pendingDirtyPrompt)
                ? pendingDirtyPrompt
                : "You have unsaved changes. Save before continuing?";
            ImGui.TextWrapped(promptText);
            ImGui.Separator();
            if (ImGui.Button("Save & Continue"u8))
            {
                onResolveDirtyConfirmation?.Invoke(DirtyModalResolution.SaveAndContinue);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("Discard Changes"u8))
            {
                onResolveDirtyConfirmation?.Invoke(DirtyModalResolution.Discard);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("Cancel"u8))
            {
                onResolveDirtyConfirmation?.Invoke(DirtyModalResolution.Cancel);
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }

        if (_openNewScriptModal)
        {
            ImGui.OpenPopup("New Script File##Modal"u8);
            _openNewScriptModal = false;
        }
        if (ImGui.BeginPopupModal("New Script File##Modal"u8))
        {
            DrawTextInput("Script Filename", ref _newScriptNameBuffer, 128);
            ImGui.Separator();
            if (ImGui.Button("Create"u8))
            {
                var (_, fullPath) = MuteProjectFileOperations.CreateNewScript(project, "scripts", _newScriptNameBuffer);
                onOpenScriptTab(fullPath);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("Cancel"u8))
                ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        if (_openExportReleaseModal)
        {
            ImGui.OpenPopup("Export Release##Modal"u8);
            _openExportReleaseModal = false;
        }
        if (ImGui.BeginPopupModal("Export Release##Modal"u8))
        {
            ImGui.Text("Export a standalone Release Bundle (<GameTitle>.exe + game.mpak + release.mute.json)"u8);
            ImGui.TextDisabled("Or pack a standalone .mpak archive / cold-boot Test Packed Build."u8);
            ImGui.Separator();

            DrawTextInput("Output Folder##ExportReleaseOut", ref _exportOutputDirBuffer, 512);
            if (nfdInitialized)
            {
                ImGui.SameLine();
                if (ImGui.Button("Browse...##ExportOutBrowse"u8))
                {
                    var (ok, picked) = tryPickFolder();
                    if (ok)
                        _exportOutputDirBuffer = picked;
                }
            }

            DrawTextInput("Player Template Folder##ExportTemplateDir", ref _exportPlayerTemplateDirBuffer, 512);
            if (nfdInitialized)
            {
                ImGui.SameLine();
                if (ImGui.Button("Browse...##ExportTplBrowse"u8))
                {
                    var (ok, picked) = tryPickFolder();
                    if (ok)
                        _exportPlayerTemplateDirBuffer = picked;
                }
            }

            bool templateValid = MuteReleaseExporter.TryValidatePlayerTemplateDirectory(_exportPlayerTemplateDirBuffer, out string templateHint);
            if (templateValid)
            {
                ImGui.TextDisabled("Player runtime template verified (zero .NET SDK required on export)."u8);
            }
            else
            {
                ImGui.PushStyleColor(ImGuiCol.Text, MuteStudioTheme.WarningTextColor);
                ImGui.TextWrapped(templateHint);
                ImGui.PopStyleColor();
            }

            ImGui.Checkbox("Portable Saves (./saves/ beside executable)##ExportPortable"u8, ref _exportPortableSaves);
            ImGui.Checkbox("Start Fullscreen by default##ExportFullscreen"u8, ref _exportStartFullscreen);

            if (!string.IsNullOrEmpty(_exportModalErrorMessage))
            {
                ImGui.Spacing();
                ImGui.PushStyleColor(ImGuiCol.Text, MuteStudioTheme.ErrorTextColor);
                ImGui.TextWrapped(_exportModalErrorMessage);
                ImGui.PopStyleColor();
            }

            ImGui.Separator();

            if (ImGui.Button("Export Release Bundle"u8))
            {
                if (onExportReleaseBundle != null)
                {
                    var res = onExportReleaseBundle(
                        _exportOutputDirBuffer,
                        _exportPlayerTemplateDirBuffer,
                        _exportPortableSaves,
                        _exportStartFullscreen);
                    if (res.Succeeded)
                    {
                        _exportModalErrorMessage = null;
                        ImGui.CloseCurrentPopup();
                    }
                    else
                    {
                        _exportModalErrorMessage = res.ErrorMessage ?? "Release Bundle export failed.";
                    }
                }
            }

            ImGui.SameLine();
            if (ImGui.Button("Pack .mpak Only"u8))
            {
                if (onPackMpakOnly != null)
                {
                    var res = onPackMpakOnly();
                    if (res.Succeeded)
                    {
                        _exportModalErrorMessage = null;
                        ImGui.CloseCurrentPopup();
                    }
                    else
                    {
                        _exportModalErrorMessage = res.ErrorMessage ?? "Failed to pack .mpak archive.";
                    }
                }
                else
                {
                    try
                    {
                        onSaveProject();
                        string buildDir = Path.Combine(project.RootDirectory, "build");
                        string mpakOut = Path.Combine(buildDir, $"{MuteReleaseExporter.SanitizeExecutableBaseName(project.Settings.Title)}.mpak");
                        int count = MuteArchivePacker.PackProject(project, mpakOut, excludeDirectory: buildDir);
                        onSetStatusMessage($"Packed {count} files into obfuscated archive: {mpakOut}");
                        _exportModalErrorMessage = null;
                        ImGui.CloseCurrentPopup();
                    }
                    catch (Exception ex)
                    {
                        _exportModalErrorMessage = $"Failed to pack .mpak archive: {ex.Message}";
                        onSetStatusMessage(_exportModalErrorMessage);
                    }
                }
            }

            ImGui.SameLine();
            if (ImGui.Button("Test Packed Build"u8))
            {
                if (onTestPackedBuild != null)
                {
                    var res = onTestPackedBuild(_exportPlayerTemplateDirBuffer);
                    if (res.Succeeded)
                    {
                        _exportModalErrorMessage = null;
                        ImGui.CloseCurrentPopup();
                    }
                    else
                    {
                        _exportModalErrorMessage = res.ErrorMessage ?? "Test Packed Build failed.";
                    }
                }
            }

            ImGui.SameLine();
            if (ImGui.Button("Close##ExportReleaseClose"u8))
            {
                _exportModalErrorMessage = null;
                ImGui.CloseCurrentPopup();
            }

            ImGui.EndPopup();
        }
    }

    private static void DrawWorkspaceTabButton(
        string label,
        string id,
        string iconName,
        bool isActive,
        Func<string, (bool Found, MuteGpuTexture Texture)> tryGetEngineIcon,
        float2 iconDim,
        out float2 rectMin,
        out float2 rectMax,
        Action onClick)
    {
        var (foundIcon, iconTex) = tryGetEngineIcon(iconName);
        float2 textSize = ImGui.CalcTextSize(label);
        float padX = 8.0f;
        float iconGap = foundIcon ? (iconDim.X + 5.0f) : 0.0f;
        float btnW = padX * 2.0f + iconGap + textSize.X;
        float btnH = 20.0f;

        if (isActive)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.20f, 0.44f, 0.68f, 1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.25f, 0.50f, 0.76f, 1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.16f, 0.38f, 0.60f, 1.0f));
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.16f, 0.18f, 0.22f, 0.85f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new float4(0.22f, 0.25f, 0.31f, 1.0f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new float4(0.18f, 0.36f, 0.56f, 1.0f));
        }

        bool clicked = ImGui.Button(id, new float2(btnW, btnH));
        rectMin = ImGui.GetItemRectMin();
        rectMax = ImGui.GetItemRectMax();
        ImGui.PopStyleColor(3);

        var dl = ImGui.GetWindowDrawList();
        float curX = rectMin.X + padX;
        float centerY = (rectMin.Y + rectMax.Y) * 0.5f;

        if (foundIcon)
        {
            float2 iMin = new(curX, MathF.Floor(centerY - iconDim.Y * 0.5f));
            dl.AddImage(iconTex.TextureRef, iMin, iMin + iconDim);
            curX += iconDim.X + 5.0f;
        }

        uint textCol = isActive
            ? ImGui.ColorConvertFloat4ToU32(new float4(1.0f, 1.0f, 1.0f, 1.0f))
            : ImGui.ColorConvertFloat4ToU32(new float4(0.80f, 0.83f, 0.88f, 1.0f));
        dl.AddText(new float2(curX, MathF.Floor(centerY - textSize.Y * 0.5f)), textCol, label);

        if (isActive)
        {
            uint accentCol = ImGui.ColorConvertFloat4ToU32(new float4(0.38f, 0.72f, 1.0f, 1.0f));
            dl.AddLine(new float2(rectMin.X + 2.0f, rectMax.Y - 1.0f), new float2(rectMax.X - 2.0f, rectMax.Y - 1.0f), accentCol, 2.0f);
        }

        if (clicked)
        {
            onClick();
        }
    }

    private bool DrawTextInput(string label, ref string value, int capacity)
    {
        string safeValue = value ?? string.Empty;
        if (safeValue.Length >= capacity - 1)
            safeValue = safeValue[..(capacity - 2)];

        if (!_inputBuffers.TryGetValue(label, out var buf))
        {
            buf = new ImInputString(capacity, ""u8);
            buf.Value16 = safeValue;
            _inputBuffers[label] = buf;
        }
        else if (!ImGui.IsAnyItemActive() && buf.ToString() != safeValue)
        {
            buf.Value16 = safeValue;
        }

        if (ImGui.InputText(label, buf))
        {
            value = buf.ToString();
            return true;
        }
        return false;
    }

    public static string SanitizeFileName(string name)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');
        return name.Replace(' ', '_').ToLowerInvariant();
    }
}
