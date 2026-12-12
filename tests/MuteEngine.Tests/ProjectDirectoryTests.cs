using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Studio.Assets;
using MuteEngine.Runtime.Audio;
using MuteEngine.Studio.Editor;
using MuteEngine.Studio.Settings;

namespace MuteEngine.Tests;

[Collection("HeadlessImGui")]
public sealed class ProjectDirectoryTests
{
    [Fact]
    public void FileOperations_CreateRenameMoveCopyDuplicateAndProtectedGuards_WorkCleanly()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "mute_projdir_ops_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var project = MuteProject.LoadOrCreate(tempRoot);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(project);

            // 1. Core project paths must be protected
            Assert.True(MuteProjectFileOperations.IsProtectedRelativePath(""));
            Assert.True(MuteProjectFileOperations.IsProtectedRelativePath("project.mute.json"));
            Assert.True(MuteProjectFileOperations.IsProtectedRelativePath("scripts"));
            Assert.True(MuteProjectFileOperations.IsProtectedRelativePath("assets"));
            Assert.True(MuteProjectFileOperations.IsProtectedRelativePath("assets/bg"));
            Assert.True(MuteProjectFileOperations.IsProtectedRelativePath("assets/sprites"));
            Assert.True(MuteProjectFileOperations.IsProtectedRelativePath("assets/bgm"));
            Assert.True(MuteProjectFileOperations.IsProtectedRelativePath("assets/sfx"));
            Assert.False(MuteProjectFileOperations.IsProtectedRelativePath("scripts/main.mscript"));

            Assert.False(MuteProjectFileOperations.TryRenameEntry(project, "assets/bg", "backgrounds", out _, out _));
            Assert.Empty(MuteProjectFileOperations.DeleteEntries(project, ["scripts", "assets/bg", "project.mute.json"]));
            Assert.Empty(MuteProjectFileOperations.DuplicateEntries(project, ["scripts", "project.mute.json"]));

            // 2. Create folders & scripts with automatic collision-free snake_case naming
            var f1 = MuteProjectFileOperations.CreateNewFolder(project, "scripts", "Act 1 - Opening");
            var f2 = MuteProjectFileOperations.CreateNewFolder(project, "scripts", "Act 1 - Opening");
            Assert.Equal("scripts/act_1_opening", f1.RelativePath);
            Assert.Equal("scripts/act_1_opening_2", f2.RelativePath);

            var s1 = MuteProjectFileOperations.CreateNewScript(project, f1.RelativePath, "Scene 1");
            var s2 = MuteProjectFileOperations.CreateNewScript(project, f1.RelativePath, "Scene 1");
            Assert.Equal("scripts/act_1_opening/scene_1.mscript", s1.RelativePath);
            Assert.Equal("scripts/act_1_opening/scene_1_2.mscript", s2.RelativePath);

            // 3. Cannot move a folder into itself or a descendant
            var subFolder = MuteProjectFileOperations.CreateNewFolder(project, f1.RelativePath, "nested");
            Assert.False(MuteProjectFileOperations.CanMoveEntryToFolder(project, f1.RelativePath, f1.RelativePath));
            Assert.False(MuteProjectFileOperations.CanMoveEntryToFolder(project, f1.RelativePath, subFolder.RelativePath));

            // 4. Duplicate assets with sequential snake_case suffixes that satisfy MUTE061
            var dup1 = MuteProjectFileOperations.DuplicateEntries(project, ["assets/bg/classroom.png"]);
            Assert.Single(dup1);
            Assert.Equal("assets/bg/classroom_2.png", dup1[0]);

            var dup2 = MuteProjectFileOperations.DuplicateEntries(project, ["assets/bg/classroom_2.png"]);
            Assert.Single(dup2);
            Assert.Equal("assets/bg/classroom_3.png", dup2[0]);

            var lintCheck = MuteParserAndLinter.ParseAndLint(MuteProject.GetDefaultStarterScript(), "main.mscript", project);
            Assert.DoesNotContain(lintCheck.Diagnostics, d => d.Code is "MUTE060" or "MUTE061");

            // 5. Rename EntryScript and verify project.mute.json is updated automatically
            Assert.True(MuteProjectFileOperations.TryRenameEntry(project, "scripts/main.mscript", "Prologue Intro", out var renameMove, out _));
            Assert.Equal("scripts/prologue_intro.mscript", renameMove.NewRelativePath);
            Assert.Equal("scripts/prologue_intro.mscript", project.Settings.EntryScript);

            // 6. Move EntryScript into subfolder and verify EntryScript follows it
            var moved = MuteProjectFileOperations.MoveEntries(project, ["scripts/prologue_intro.mscript"], f1.RelativePath);
            Assert.Single(moved);
            Assert.Equal("scripts/act_1_opening/prologue_intro.mscript", project.Settings.EntryScript);

            // 7. Copy folder into another folder
            var copied = MuteProjectFileOperations.CopyEntries(project, [f1.RelativePath], f2.RelativePath);
            Assert.Single(copied);
            Assert.Equal("scripts/act_1_opening_2/act_1_opening", copied[0]);
            Assert.True(File.Exists(Path.Combine(tempRoot, "scripts", "act_1_opening_2", "act_1_opening", "prologue_intro.mscript")));
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public void DslHelpers_GenerateTokensAndSmartContextInsertions_ForAllAssetCategories()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "mute_projdir_dsl_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var project = MuteProject.LoadOrCreate(tempRoot);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(project);

            // Add an underscore-style sprite as well
            string flatSprite = Path.Combine(project.SpritesDirectory, "mute_calm.png");
            File.WriteAllBytes(flatSprite, File.ReadAllBytes(Path.Combine(project.BackgroundsDirectory, "classroom.png")));
            project.RefreshAssetRegistry();

            var bgEntry = project.Entries.Single(e => e.RelativePath == "assets/bg/classroom.png");
            Assert.True(MuteProjectFileOperations.TryGetDslInfo(project, bgEntry, out string bgBare, out string bgWrapped));
            Assert.Equal("bg.classroom", bgBare);
            Assert.Equal("*bg.classroom*", bgWrapped);

            var bgmEntry = project.Entries.Single(e => e.RelativePath == "assets/bgm/rain_loop.wav");
            Assert.True(MuteProjectFileOperations.TryGetDslInfo(project, bgmEntry, out string bgmBare, out string bgmWrapped));
            Assert.Equal("bgm.rain_loop", bgmBare);
            Assert.Equal("*bgm.rain_loop*", bgmWrapped);

            var sfxEntry = project.Entries.Single(e => e.RelativePath == "assets/sfx/chair.wav");
            Assert.True(MuteProjectFileOperations.TryGetDslInfo(project, sfxEntry, out string sfxBare, out string sfxWrapped));
            Assert.Equal("sfx.chair", sfxBare);
            Assert.Equal("*sfx.chair*", sfxWrapped);

            var nestedSprite = project.Entries.Single(e => e.RelativePath == "assets/sprites/mina/smirk.png");
            Assert.True(MuteProjectFileOperations.TryGetDslInfo(project, nestedSprite, out string spBare, out string spWrapped));
            Assert.Equal("show.mina expression.smirk", spBare);
            Assert.Equal("*show.mina expression.smirk*", spWrapped);

            var flatSpriteEntry = project.Entries.Single(e => e.RelativePath == "assets/sprites/mute_calm.png");
            Assert.True(MuteProjectFileOperations.TryGetDslInfo(project, flatSpriteEntry, out string flatBare, out _));
            Assert.Equal("show.mute expression.calm", flatBare);

            // Smart insertion outside vs inside *...* directive blocks
            Assert.Equal("*bg.classroom*", MuteProjectFileOperations.FormatDslInsertionForLine("", 0, ["bg.classroom"]));
            Assert.Equal(" *sfx.chair* ", MuteProjectFileOperations.FormatDslInsertionForLine("mina\"Hello.\"", 4, ["sfx.chair"]));
            Assert.Equal(" bgm.rain_loop", MuteProjectFileOperations.FormatDslInsertionForLine("*bg.classroom*", 13, ["bgm.rain_loop"]));
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public void HeadlessUi_ProjectDirectory_InlineRename_SyncsOpenDirtyTabUndoHistoryAndEntryScript()
    {
        RunInHeadlessStudio(app =>
        {
            app.StepFrame();

            // Edit open main.mscript so it is dirty and has undo history
            var tab = app.ActiveTab!;
            Assert.Equal("main.mscript", tab.FileName);
            tab.CursorLine = tab.Lines.Count - 1;
            tab.CursorCol = tab.Lines[tab.CursorLine].Length;
            tab.InsertTextAtCursor("\n\"Unsaved line before rename.\"");
            Assert.True(tab.IsDirty);
            int undoBeforeRename = tab.UndoCount;
            Assert.True(undoBeforeRename > 0);

            // Select scripts/main.mscript in Project Directory and trigger F2 Inline Rename
            string selectedDir = app.SelectedDirectoryRelative;
            app.ProjectDirectory.SelectSingle(app.Project, "scripts/main.mscript", ref selectedDir);
            app.SelectedDirectoryRelative = selectedDir;
            app.FocusProjectDirectory();

            app.EnqueueKey(GlfwKey.F2);
            app.StepFrame();

            Assert.True(app.ProjectDirectory.IsInlineRenaming);
            Assert.Equal("scripts/main.mscript", app.ProjectDirectory.RenamingRelativePath);

            // Commit rename to "Episode 01 - Rain"
            app.ProjectDirectory.SetInlineRenameBufferForTesting("Episode 01 - Rain");
            selectedDir = app.SelectedDirectoryRelative;
            bool renamed = app.ProjectDirectory.CommitInlineRename(
                app.Project,
                ref selectedDir,
                app.HandleProjectPathsMovedOrRenamed,
                _ => { });
            app.SelectedDirectoryRelative = selectedDir;
            app.StepFrame();

            Assert.True(renamed);
            Assert.False(app.ProjectDirectory.IsInlineRenaming);
            Assert.Equal("episode_01_rain.mscript", tab.FileName);
            Assert.EndsWith(Path.Combine("scripts", "episode_01_rain.mscript"), tab.FullPath, StringComparison.OrdinalIgnoreCase);
            Assert.True(tab.IsDirty, "Dirty state must be preserved across script file rename.");
            Assert.Equal(undoBeforeRename, tab.UndoCount);
            Assert.Equal("scripts/episode_01_rain.mscript", app.Project.Settings.EntryScript);

            // Verify Undo still works cleanly on the renamed open tab!
            Assert.True(tab.Undo());
            Assert.DoesNotContain("Unsaved line before rename.", tab.GetFullText());
        });
    }

    [Fact]
    public void HeadlessUi_ProjectDirectory_Shortcuts_CutCopyPasteDuplicateFilterCollapseExplorerAndTrashModal()
    {
        RunInHeadlessStudio(app =>
        {
            var trashedPaths = new List<string>();
            string? revealedExplorerPath = null;
            string? systemClipboard = null;

            // Redirect Trash & Explorer in tests so real OS Recycle Bin and Explorer windows are never touched
            app.ProjectDirectory.TrashHandler = (fullPath, isDir) =>
            {
                trashedPaths.Add(fullPath);
                if (isDir)
                    Directory.Delete(fullPath, recursive: true);
                else
                    File.Delete(fullPath);
                return true;
            };
            app.ProjectDirectory.FileExplorerLauncher = p => revealedExplorerPath = p;
            app.ClipboardSetter = text => systemClipboard = text;

            app.StepFrame();
            app.FocusProjectDirectory();

            // 1. Select scripts/ folder and press Ctrl+Shift+N to create a new subfolder
            string selDir = app.SelectedDirectoryRelative;
            app.ProjectDirectory.SelectSingle(app.Project, "scripts", ref selDir);
            app.SelectedDirectoryRelative = selDir;

            app.EnqueueKey(GlfwKey.N, GlfwModifier.Control | GlfwModifier.Shift);
            app.StepFrame();
            app.ProjectDirectory.CancelInlineRename(); // keep default 'new_folder'
            app.StepFrame(); // let ImGui clear WantTextInput after inline rename closes
            Assert.True(Directory.Exists(Path.Combine(app.Project.ScriptsDirectory, "new_folder")));

            // 2. Select scripts/ root, create a second script via Ctrl+N, then Cut & Paste it into scripts/new_folder
            selDir = app.SelectedDirectoryRelative;
            app.ProjectDirectory.SelectSingle(app.Project, "scripts", ref selDir);
            app.SelectedDirectoryRelative = selDir;

            app.EnqueueKey(GlfwKey.N, GlfwModifier.Control);
            app.StepFrame();
            app.ProjectDirectory.CancelInlineRename();
            app.StepFrame();
            Assert.Equal(2, app.Tabs.Count);
            Assert.True(File.Exists(Path.Combine(app.Project.ScriptsDirectory, "new_script.mscript")));

            selDir = app.SelectedDirectoryRelative;
            app.ProjectDirectory.SelectSingle(app.Project, "scripts/new_script.mscript", ref selDir);
            app.SelectedDirectoryRelative = selDir;
            app.FocusProjectDirectory();

            app.EnqueueKey(GlfwKey.X, GlfwModifier.Control);
            app.StepFrame();
            Assert.True(app.ProjectDirectory.IsClipboardCut);

            selDir = app.SelectedDirectoryRelative;
            app.ProjectDirectory.SelectSingle(app.Project, "scripts/new_folder", ref selDir);
            app.SelectedDirectoryRelative = selDir;
            app.EnqueueKey(GlfwKey.V, GlfwModifier.Control);
            app.StepFrame();

            string movedFull = Path.Combine(app.Project.ScriptsDirectory, "new_folder", "new_script.mscript");
            Assert.True(File.Exists(movedFull));
            Assert.Contains(app.Tabs, t => string.Equals(t.FullPath, movedFull, StringComparison.OrdinalIgnoreCase));

            // 3. Copy DSL via Ctrl+C & Duplicate via Ctrl+D on an image asset
            selDir = app.SelectedDirectoryRelative;
            app.ProjectDirectory.SelectSingle(app.Project, "assets/bg/classroom.png", ref selDir);
            app.SelectedDirectoryRelative = selDir;
            app.EnqueueKey(GlfwKey.C, GlfwModifier.Control);
            app.EnqueueKey(GlfwKey.D, GlfwModifier.Control);
            app.StepFrame();

            Assert.Equal("*bg.classroom*", systemClipboard);
            Assert.True(File.Exists(Path.Combine(app.Project.BackgroundsDirectory, "classroom_2.png")));

            // 4. CollapseAll / ExpandAll & Quick Filter narrowing
            app.ProjectDirectory.CollapseAll(app.Project);
            app.StepFrame();
            Assert.All(app.ProjectDirectory.VisibleEntries, e => Assert.DoesNotContain('/', e.RelativePath));

            app.ProjectDirectory.SetFilterQuery("smirk");
            app.StepFrame();
            Assert.Contains(app.ProjectDirectory.VisibleEntries, e => e.RelativePath == "assets/sprites/mina/smirk.png");
            Assert.Contains(app.ProjectDirectory.VisibleEntries, e => e.RelativePath == "assets/sprites/mina");
            Assert.DoesNotContain(app.ProjectDirectory.VisibleEntries, e => e.RelativePath == "assets/bgm/rain_loop.wav");

            app.ProjectDirectory.SetFilterQuery(string.Empty);
            app.ProjectDirectory.ExpandAll();
            app.StepFrame();

            // 5. Open File Location
            selDir = app.SelectedDirectoryRelative;
            app.ProjectDirectory.SelectSingle(app.Project, "assets/sfx/chair.wav", ref selDir);
            app.SelectedDirectoryRelative = selDir;
            app.ProjectDirectory.OpenSelectedFileLocation(app.Project, app.SelectedDirectoryRelative, _ => { });
            Assert.Equal(Path.GetFullPath(Path.Combine(app.Project.SfxDirectory, "chair.wav")), revealedExplorerPath);

            // 6. Delete key opens Confirmation Modal -> Confirm moves folder to Trash and closes open tab inside it!
            selDir = app.SelectedDirectoryRelative;
            app.ProjectDirectory.SelectSingle(app.Project, "scripts/new_folder", ref selDir);
            app.SelectedDirectoryRelative = selDir;
            app.FocusProjectDirectory();

            app.EnqueueKey(GlfwKey.Delete);
            app.StepFrame();
            app.StepFrame();
            Assert.True(app.ProjectDirectory.IsDeleteModalOpen);

            selDir = app.SelectedDirectoryRelative;
            int deletedCount = app.ProjectDirectory.ConfirmPendingDeleteImmediately(
                app.Project,
                ref selDir,
                app.HandleProjectPathsDeleted,
                _ => { });
            app.SelectedDirectoryRelative = selDir;
            app.StepFrame();

            Assert.Equal(1, deletedCount);
            Assert.Single(trashedPaths);
            Assert.False(Directory.Exists(Path.Combine(app.Project.ScriptsDirectory, "new_folder")));
            Assert.Single(app.Tabs); // new_script.mscript tab inside deleted folder was cleanly closed!
        });
    }

    [Fact]
    public void HeadlessUi_ProjectDirectory_HoverThumbnail_AudioAudition_InternalDragMove_AndDragAssetToEditor()
    {
        RunInHeadlessStudio(app =>
        {
            // Expand Project Directory panel space on Left Column so plenty of tree rows are visible without scrolling
            app.SetSplitterRatios(0.48f, 0.25f, 0.72f, 0.25f);
            app.StepFrame();
            app.StepFrame();

            var io = ImGui.GetIO();

            // 1. Hover over assets/bg/classroom.png -> verify Image Hover Thumbnail renders
            Assert.True(app.ProjectDirectory.TryGetRowScreenCenter("assets/bg/classroom.png", out float2 bgRowCenter));
            io.AddMousePosEvent(bgRowCenter.X, bgRowCenter.Y);
            app.StepFrame();
            Assert.True(app.ProjectDirectory.IsImageThumbnailVisible);
            Assert.Equal("assets/bg/classroom.png", app.ProjectDirectory.LastThumbnailRelativePath);

            // 2. Double-click assets/bgm/rain_loop.wav -> verify Audio Audition toggles Play then Stop
            Assert.True(app.ProjectDirectory.TryGetRowScreenCenter("assets/bgm/rain_loop.wav", out float2 bgmRowCenter));
            SimulateDoubleClick(app, io, bgmRowCenter);
            Assert.True(app.Audio.IsAuditioning);
            Assert.Equal(1, app.Audio.AuditionPlayCount);

            // Wait slightly in ImGui time so next double-click registers cleanly, then double-click again to stop
            for (int i = 0; i < 30; i++)
                app.StepFrame();
            SimulateDoubleClick(app, io, bgmRowCenter);
            Assert.False(app.Audio.IsAuditioning);

            // 3. Drag assets/bg/classroom.png from Project Directory and drop onto Script Editor -> inserts *bg.classroom*
            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            tab.Lines.Add("");
            tab.CursorLine = 1;
            tab.CursorCol = 0;
            app.StepFrame();

            Assert.True(app.ProjectDirectory.TryGetRowScreenCenter("assets/bg/classroom.png", out bgRowCenter));
            float2 editorTarget = app.ScriptEditor.LastCaretScreenPos + new float2(30.0f, 4.0f);

            io.AddMousePosEvent(bgRowCenter.X, bgRowCenter.Y);
            app.StepFrame();
            io.AddMouseButtonEvent((int)ImGuiMouseButton.Left, true);
            app.StepFrame();

            // Move past drag threshold and hover over Script Editor
            io.AddMousePosEvent(bgRowCenter.X - 20.0f, bgRowCenter.Y - 20.0f);
            app.StepFrame();
            Assert.True(app.ProjectDirectory.IsDragging);

            io.AddMousePosEvent(editorTarget.X, editorTarget.Y);
            app.StepFrame();
            Assert.NotNull(app.ProjectDirectory.DragExternalOverlayHint);
            Assert.Contains("*bg.classroom*", app.ProjectDirectory.DragExternalOverlayHint);

            // Release LMB on Script Editor to complete drop
            io.AddMouseButtonEvent((int)ImGuiMouseButton.Left, false);
            app.StepFrame();

            Assert.False(app.ProjectDirectory.IsDragging);
            Assert.Contains("*bg.classroom*", tab.GetFullText());

            // 4. Internal Drag-and-Drop inside Project Directory to rearrange a script into a subfolder
            var subFolder = MuteProjectFileOperations.CreateNewFolder(app.Project, "scripts", "act_2");
            var sceneScript = MuteProjectFileOperations.CreateNewScript(app.Project, "scripts", "cutscene.mscript");
            app.StepFrame();
            app.StepFrame();

            Assert.True(app.ProjectDirectory.TryGetRowScreenCenter(sceneScript.RelativePath, out float2 srcCenter));
            Assert.True(app.ProjectDirectory.TryGetRowScreenCenter(subFolder.RelativePath, out float2 dstFolderCenter));

            io.AddMousePosEvent(srcCenter.X, srcCenter.Y);
            app.StepFrame();
            io.AddMouseButtonEvent((int)ImGuiMouseButton.Left, true);
            app.StepFrame();
            io.AddMousePosEvent(srcCenter.X + 12.0f, srcCenter.Y);
            app.StepFrame();
            Assert.True(app.ProjectDirectory.IsDragging);

            io.AddMousePosEvent(dstFolderCenter.X, dstFolderCenter.Y);
            app.StepFrame();
            io.AddMouseButtonEvent((int)ImGuiMouseButton.Left, false);
            app.StepFrame();

            Assert.True(File.Exists(Path.Combine(app.Project.ScriptsDirectory, "act_2", "cutscene.mscript")));
            Assert.False(File.Exists(sceneScript.FullPath));
        });
    }

    [Fact]
    public void CrossProjectLoad_ClearsSelectionAndClipboard_AndCaseOnlyInlineRename_UpdatesOpenTabPath()
    {
        string projBDir = Path.Combine(Path.GetTempPath(), "mute_projdir_b_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            RunInHeadlessStudio(app =>
            {
                // Ensure Project A has a background file and cut it to clipboard
                string projAClassroom = Path.Combine(app.Project.BackgroundsDirectory, "classroom.png");
                File.WriteAllBytes(projAClassroom, [1, 2, 3, 4]);
                app.Project.RefreshAssetRegistry();

                string dropDir = "assets/bg";
                app.ProjectDirectory.SelectSingle(app.Project, "assets/bg/classroom.png", ref dropDir);
                Assert.Equal(1, app.ProjectDirectory.CutSelected(_ => { }));
                Assert.True(app.ProjectDirectory.IsClipboardCut);
                Assert.Single(app.ProjectDirectory.ClipboardPaths);

                // Create Project B with an identically-named asset and a subfolder
                var projB = MuteProject.LoadOrCreate(projBDir);
                string projBClassroom = Path.Combine(projB.BackgroundsDirectory, "classroom.png");
                File.WriteAllBytes(projBClassroom, [9, 9, 9, 9]);
                MuteProjectFileOperations.CreateNewFolder(projB, "assets/bg", "sub");
                projB.RefreshAssetRegistry();

                // Load Project B -> selection & cut clipboard from Project A MUST be cleared
                app.LoadProjectIntoWorkspace(projB);
                Assert.Empty(app.ProjectDirectory.SelectedPaths);
                Assert.Empty(app.ProjectDirectory.ClipboardPaths);
                Assert.False(app.ProjectDirectory.IsClipboardCut);

                string targetSub = "assets/bg/sub";
                int pasted = app.ProjectDirectory.PasteIntoDirectory(
                    app.Project,
                    ref targetSub,
                    app.HandleProjectPathsMovedOrRenamed,
                    () => { },
                    _ => { });
                Assert.Equal(0, pasted);
                Assert.True(File.Exists(projBClassroom));

                // Case-only inline rename: UpperScene.mscript -> upperscene.mscript updates OpenScriptTab.FileName & FullPath
                string upperPath = Path.Combine(projB.ScriptsDirectory, "UpperScene.mscript");
                File.WriteAllText(upperPath, "char mina = \"Mina\"\nmina \"Hi.\"\n");
                projB.RefreshAssetRegistry();
                app.OpenOrFocusScriptTab(upperPath);
                Assert.Equal("UpperScene.mscript", app.ActiveTab!.FileName);

                Assert.True(app.ProjectDirectory.BeginInlineRename("scripts/UpperScene.mscript"));
                app.ProjectDirectory.SetInlineRenameBufferForTesting("upperscene.mscript");
                string selDir = "scripts";
                Assert.True(app.ProjectDirectory.CommitInlineRename(
                    app.Project,
                    ref selDir,
                    app.HandleProjectPathsMovedOrRenamed,
                    _ => { }));

                Assert.Equal("upperscene.mscript", app.ActiveTab!.FileName);
                Assert.EndsWith("upperscene.mscript", app.ActiveTab.FullPath, StringComparison.Ordinal);
            });
        }
        finally
        {
            TryDeleteDir(projBDir);
        }
    }

    [Fact]
    public void BatchDeleteAndMove_PartialFailure_StillSyncsCompletedItemsWithoutThrowing()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_batch_resilience_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var proj = MuteProject.LoadOrCreate(tempDir);
            var s1 = MuteProjectFileOperations.CreateNewScript(proj, "scripts", "entry_move.mscript");
            var s2 = MuteProjectFileOperations.CreateNewScript(proj, "scripts", "locked_second.mscript");
            var s3 = MuteProjectFileOperations.CreateNewScript(proj, "scripts", "third_ok.mscript");
            var chapterFolder = MuteProjectFileOperations.CreateNewFolder(proj, "scripts", "act_1");

            proj.Settings.EntryScript = s1.RelativePath;
            proj.SaveProjectMetadata();

            // 1. MoveEntries when 2nd item is exclusively locked -> 1st & 3rd still move, EntryScript updates, no crash!
            using (var exclusiveLock = new FileStream(s2.FullPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var moved = MuteProjectFileOperations.MoveEntries(
                    proj,
                    [s1.RelativePath, s2.RelativePath, s3.RelativePath],
                    chapterFolder.RelativePath);

                Assert.Equal(2, moved.Count);
                Assert.Equal("scripts/act_1/entry_move.mscript", proj.Settings.EntryScript);
                Assert.Contains(proj.Entries, e => e.RelativePath == "scripts/act_1/entry_move.mscript");
                Assert.Contains(proj.Entries, e => e.RelativePath == "scripts/act_1/third_ok.mscript");
                Assert.Contains(proj.Entries, e => e.RelativePath == "scripts/locked_second.mscript");
            }

            // 2. DeleteEntries when customTrashHandler throws on 1st item -> remaining item still trashed & registry synced
            var deleted = MuteProjectFileOperations.DeleteEntries(
                proj,
                ["scripts/locked_second.mscript", "scripts/act_1/third_ok.mscript"],
                (full, _) =>
                {
                    if (full.EndsWith("locked_second.mscript", StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Simulated trash lock failure");
                    File.Delete(full);
                    return true;
                });

            Assert.Single(deleted);
            Assert.Equal("scripts/act_1/third_ok.mscript", deleted[0].RelativePath);
            Assert.DoesNotContain(proj.Entries, e => e.RelativePath == "scripts/act_1/third_ok.mscript");
            Assert.Contains(proj.Entries, e => e.RelativePath == "scripts/locked_second.mscript");
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void HierarchyPruning_AndEscapedBackslashDirectiveInsertion_WorkAsExpected()
    {
        // 1. FilterTopLevelRelativePaths prunes nested descendants & duplicates
        var pruned = MuteProjectFileOperations.FilterTopLevelRelativePaths([
            "scripts/act_1",
            "scripts",
            "scripts/act_1/scene_1.mscript",
            "assets/bg/classroom.png",
            "assets/bg",
            "scripts/"
        ]);
        Assert.Equal(["scripts", "assets/bg"], pruned);

        // 2. SanitizeSnakeCaseName degenerate & default .mscript extension preservation
        Assert.Equal(string.Empty, MuteProjectFileOperations.SanitizeSnakeCaseName("  ---***...___  ", isDirectory: false));
        Assert.Equal("prologue.mscript", MuteProjectFileOperations.SanitizeSnakeCaseName("Prologue", isDirectory: false, preserveExtensionIfMissing: ".mscript"));

        // 3. Even-backslash string before directive does NOT confuse IsColumnInsideDirectiveBlock / FormatDslInsertionForLine
        string lineWithTrailingBackslash = "mina \"C:\\\\\" *bg.classroom*";
        int colInsideDirective = lineWithTrailingBackslash.IndexOf("classroom", StringComparison.Ordinal);
        int colAfterDirective = lineWithTrailingBackslash.Length;

        Assert.True(MuteProjectFileOperations.IsColumnInsideDirectiveBlock(lineWithTrailingBackslash, colInsideDirective));
        Assert.False(MuteProjectFileOperations.IsColumnInsideDirectiveBlock(lineWithTrailingBackslash, colAfterDirective));

        string insertedInside = MuteProjectFileOperations.FormatDslInsertionForLine(lineWithTrailingBackslash, colAfterDirective - 1, ["bgm.rain_loop"]);
        Assert.DoesNotContain("*", insertedInside);

        string insertedOutside = MuteProjectFileOperations.FormatDslInsertionForLine("mina \"C:\\\\\"", 11, ["bg.classroom"]);
        Assert.Equal(" *bg.classroom*", insertedOutside);
    }

    private static void SimulateDoubleClick(MuteStudioApp app, ImGuiIOPtr io, float2 pos)
    {
        io.AddMousePosEvent(pos.X, pos.Y);
        app.StepFrame();
        io.AddMouseButtonEvent((int)ImGuiMouseButton.Left, true);
        app.StepFrame();
        io.AddMouseButtonEvent((int)ImGuiMouseButton.Left, false);
        app.StepFrame();
        io.AddMouseButtonEvent((int)ImGuiMouseButton.Left, true);
        app.StepFrame();
        io.AddMouseButtonEvent((int)ImGuiMouseButton.Left, false);
        app.StepFrame();
    }

    private static void RunInHeadlessStudio(Action<MuteStudioApp> testBody)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_projdir_ui_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.LoadOrCreate(tempDir);
            MuteEngine.Studio.Assets.MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(proj);
            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer();
            using var app = new MuteStudioApp(
                window: null,
                renderer: renderer,
                audio: audio,
                initialProject: proj,
                enableNativeDialogs: false,
                settings: settings);

            testBody(app);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            TryDeleteDir(tempDir);
        }
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup failure
        }
    }
}
