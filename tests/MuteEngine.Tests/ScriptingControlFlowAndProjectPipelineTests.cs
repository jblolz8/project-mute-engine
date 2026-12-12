using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Runtime.Audio;
using MuteEngine.Studio.Editor;
using MuteEngine.Studio.Editor.Panels;
using MuteEngine.Studio.Settings;

namespace MuteEngine.Tests;

[Collection("HeadlessImGui")]
public sealed class ScriptingControlFlowAndProjectPipelineTests
{
    [Fact]
    public void MuteSampleProject_LoadsWithoutStarterPollution_IgnoresKraAndBackupFiles_AndLintsCleanly()
    {
        string repoRoot = FindRepositoryRoot();
        string legacyStarterDir = Path.Combine(repoRoot, "samples", "StarterVNProject");
        string sampleProjectDir = Path.Combine(repoRoot, "samples", "MuteSampleProject");

        Assert.False(Directory.Exists(legacyStarterDir));
        Assert.True(Directory.Exists(sampleProjectDir));

        var proj = MuteProject.LoadExisting(sampleProjectDir);
        Assert.Equal("Mute Sample Project", proj.Settings.Title);
        Assert.Equal(854, proj.Settings.BaseWidth);
        Assert.Equal(480, proj.Settings.BaseHeight);
        Assert.Equal("scripts/introduction.mscript", proj.Settings.EntryScript);
        Assert.Equal(MuteArtExportFormat.Webp, proj.Settings.ArtExportFormat);

        // Lean sample ships zero .kra / .mart source art, ignores CREDITS.md, and resolves reorganized .webp / audio assets
        Assert.DoesNotContain(proj.Entries, e => !e.IsDirectory && (e.RelativePath.EndsWith(".kra", StringComparison.OrdinalIgnoreCase) || e.RelativePath.EndsWith(".mart", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(proj.Entries, e => e.RelativePath == "CREDITS.md" && e.IsIgnored);
        Assert.Contains(proj.Entries, e => e.RelativePath == "assets/bg/intro/classroom.webp" && !e.IsIgnored);
        Assert.Contains(proj.Entries, e => e.RelativePath == "assets/bg/cg/intro/mute_hi_mom_heart.webp" && !e.IsIgnored);
        Assert.Contains(proj.Entries, e => e.RelativePath == "assets/sprites/mute/smile.webp" && !e.IsIgnored);
        Assert.Contains(proj.Entries, e => e.RelativePath == "scripts/stories/spooky_story.mscript" && !e.IsIgnored);

        Assert.True(proj.ResolvedAssetPaths.ContainsKey("bg.classroom"));
        Assert.True(proj.ResolvedAssetPaths.ContainsKey("bg.mute_hi_mom_heart"));
        Assert.True(proj.ResolvedAssetPaths.ContainsKey("sprite.mute.smile"));
        Assert.True(proj.ResolvedAssetPaths.ContainsKey("sfx.scribble"));
        Assert.True(proj.ResolvedAssetPaths.ContainsKey("sfx.spooky_footsteps"));

        var scriptIndex = MuteProjectScriptIndex.Build(proj);
        foreach (string scriptPath in scriptIndex.ScriptFullPaths)
        {
            string scriptText = File.ReadAllText(scriptPath);
            var parsed = MuteParserAndLinter.ParseAndLint(scriptText, scriptPath, proj, scriptIndex: scriptIndex);
            Assert.Empty(parsed.Diagnostics);
        }

        // Verify .kra / .mart / backup ignore rules directly in an isolated temp project
        string tempIgnoreDir = Path.Combine(Path.GetTempPath(), "mute_ignore_check_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var tempProj = MuteProject.CreateNew(tempIgnoreDir, "Ignore Check");
            File.WriteAllBytes(Path.Combine(tempProj.BackgroundsDirectory, "room.kra"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(tempProj.BackgroundsDirectory, "room.mart"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(tempProj.BackgroundsDirectory, "room.kra~"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(tempProj.BackgroundsDirectory, "room.webp"), [1, 2, 3]);
            tempProj.RefreshAssetRegistry();

            Assert.Contains(tempProj.Entries, e => e.RelativePath == "assets/bg/room.kra" && e.IsIgnored);
            Assert.Contains(tempProj.Entries, e => e.RelativePath == "assets/bg/room.mart" && e.IsIgnored);
            Assert.Contains(tempProj.Entries, e => e.RelativePath == "assets/bg/room.kra~" && e.IsIgnored);
            Assert.Contains(tempProj.Entries, e => e.RelativePath == "assets/bg/room.webp" && !e.IsIgnored);
        }
        finally
        {
            if (Directory.Exists(tempIgnoreDir))
                Directory.Delete(tempIgnoreDir, recursive: true);
        }
    }

    [Fact]
    public void OpeningExistingOrNewProjectInStudio_NeverPortsDefaultMinaAssets_AndPersistsLastProjectPath()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "mute_no_port_" + Guid.NewGuid().ToString("N")[..8]);
        string settingsDir = Path.Combine(tempRoot, "settings");
        string projADir = Path.Combine(tempRoot, "ProjectAlpha");
        string projBDir = Path.Combine(tempRoot, "ProjectBeta");

        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            // ProjectAlpha is created via CreateNew (clean template, no Mina/rain_loop/chair)
            var projA = MuteProject.CreateNew(projADir, "Project Alpha");
            Assert.True(File.Exists(Path.Combine(projADir, MuteProject.MuteIgnoreFileName)));
            Assert.False(File.Exists(Path.Combine(projADir, "assets", "bgm", "rain_loop.wav")));
            Assert.False(File.Exists(Path.Combine(projADir, "assets", "sfx", "chair.wav")));
            Assert.False(Directory.Exists(Path.Combine(projADir, "assets", "sprites", "mina")));

            // ProjectBeta is a pre-existing custom project with its own custom script name (no main.mscript)
            Directory.CreateDirectory(Path.Combine(projBDir, "scripts"));
            File.WriteAllText(
                Path.Combine(projBDir, "project.mute.json"),
                "{\n  \"title\": \"Project Beta\",\n  \"entryScript\": \"scripts/prologue.mscript\"\n}\n");
            File.WriteAllText(
                Path.Combine(projBDir, "scripts", "prologue.mscript"),
                "char hero = \"Hero\"\nhero \"Ready.\"\n");

            var settings = MuteStudioSettings.Load(settingsDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer();
            using var app = new MuteStudioApp(
                window: null,
                renderer: renderer,
                audio: audio,
                initialProject: projA,
                enableNativeDialogs: false,
                settings: settings);

            app.StepFrame();

            // Switch to ProjectBeta via LoadExisting -> must NOT create main.mscript or Mina sample assets!
            var projB = MuteProject.LoadExisting(projBDir);
            app.LoadProjectIntoWorkspace(projB);
            app.StepFrame();

            Assert.False(File.Exists(Path.Combine(projBDir, "scripts", "main.mscript")));
            Assert.False(File.Exists(Path.Combine(projBDir, "assets", "bg", "classroom.png")));
            Assert.False(File.Exists(Path.Combine(projBDir, "assets", "bgm", "rain_loop.wav")));
            Assert.False(File.Exists(Path.Combine(projBDir, "assets", "sfx", "chair.wav")));
            Assert.False(Directory.Exists(Path.Combine(projBDir, "assets", "sprites", "mina")));
            Assert.Equal("prologue.mscript", app.ActiveTab?.FileName);

            // Verify workspace.lastProjectPath & workspace.recentProjects persistence across reload and ResetToDefaults
            var reloadedSettings = MuteStudioSettings.Load(settingsDir);
            Assert.Equal(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(projBDir)),
                reloadedSettings.LastProjectPath);
            Assert.Equal(2, reloadedSettings.RecentProjects.Count);
            Assert.Equal(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(projBDir)),
                reloadedSettings.RecentProjects[0]);
            Assert.Equal(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(projADir)),
                reloadedSettings.RecentProjects[1]);

            reloadedSettings.ResetToDefaults();
            var afterReset = MuteStudioSettings.Load(settingsDir);
            Assert.Equal(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(projBDir)),
                afterReset.LastProjectPath);
            Assert.Equal(2, afterReset.RecentProjects.Count);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void MuteIgnore_DimsEntriesAt50PercentOpacityInProjectDirectory_AndExcludesFromLinterAndMpak()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_ignore_test_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.CreateNew(tempDir, "Ignore Test");
            File.WriteAllText(
                Path.Combine(tempDir, MuteProject.MuteIgnoreFileName),
                """
                # Ignore Krita & build folder, but un-ignore special_keep.kra
                build/
                *.kra
                !special_keep.kra
                /root_notes.txt
                """);

            File.WriteAllBytes(Path.Combine(tempDir, "assets", "bg", "room.png"), [1, 2, 3, 4]);
            // Filename with uppercase & spaces that WOULD fail asset linting if not ignored!
            File.WriteAllBytes(Path.Combine(tempDir, "assets", "bg", "WIP Sketch.kra"), [5, 6, 7]);
            File.WriteAllBytes(Path.Combine(tempDir, "assets", "bg", "special_keep.kra"), [8, 9]);
            Directory.CreateDirectory(Path.Combine(tempDir, "build"));
            File.WriteAllBytes(Path.Combine(tempDir, "build", "game.mpak"), [9, 9, 9]);
            File.WriteAllText(Path.Combine(tempDir, "root_notes.txt"), "draft notes");

            proj.RefreshAssetRegistry();

            var wipKra = Assert.Single(proj.Entries, e => e.RelativePath == "assets/bg/WIP Sketch.kra");
            var keptKra = Assert.Single(proj.Entries, e => e.RelativePath == "assets/bg/special_keep.kra");
            var roomPng = Assert.Single(proj.Entries, e => e.RelativePath == "assets/bg/room.png");
            var buildDir = Assert.Single(proj.Entries, e => e.RelativePath == "build");
            var rootNotes = Assert.Single(proj.Entries, e => e.RelativePath == "root_notes.txt");

            Assert.True(wipKra.IsIgnored);
            Assert.False(keptKra.IsIgnored);
            Assert.False(roomPng.IsIgnored);
            Assert.True(buildDir.IsIgnored);
            Assert.True(rootNotes.IsIgnored);

            // Linter must NOT flag "WIP Sketch.kra" because it is ignored by .muteignore
            var parsed = MuteParserAndLinter.ParseAndLint("*bg.room* \"Clean.\"", Path.Combine(proj.ScriptsDirectory, "main.mscript"), proj);
            Assert.DoesNotContain(parsed.Diagnostics, d => d.Message.Contains("WIP Sketch", StringComparison.OrdinalIgnoreCase));

            // .mpak packer must exclude ignored files AND .muteignore itself
            string mpakOut = Path.Combine(tempDir, "build", "export.mpak");
            MuteArchivePacker.PackProject(proj, mpakOut);
            var unpacked = MuteArchivePacker.UnpackArchiveToMemory(mpakOut, proj.Settings.ArchivePassphrase);
            Assert.True(unpacked.ContainsKey("assets/bg/room.png"));
            Assert.True(unpacked.ContainsKey("assets/bg/special_keep.kra"));
            Assert.False(unpacked.ContainsKey("assets/bg/WIP Sketch.kra"));
            Assert.False(unpacked.ContainsKey(".muteignore"));
            Assert.False(unpacked.ContainsKey("root_notes.txt"));
            Assert.False(unpacked.ContainsKey("build/game.mpak"));

            // Headless UI check: ProjectDirectoryPanel renders ignored entries dimmed at 50% opacity (alpha == 128 vs 255)
            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer();
            using var app = new MuteStudioApp(null, renderer, audio, proj, enableNativeDialogs: false, settings: settings);
            app.ProjectDirectory.ExpandAll();
            app.StepFrame();
            app.StepFrame();

            Assert.Equal((byte)255, app.ProjectDirectory.LastRenderedEntryAlphas["assets/bg/room.png"]);
            Assert.Equal((byte)128, app.ProjectDirectory.LastRenderedEntryAlphas["assets/bg/WIP Sketch.kra"]);
            Assert.Equal((byte)128, app.ProjectDirectory.LastRenderedEntryAlphas["build"]);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void UserInput_Variables_Interpolation_IfElseChains_NestedBlocks_AndOperators_WorkEndToEnd()
    {
        const string script = """
            char mute = "Mute"
            char user = "Anon"

            score = 2 * 3 + 4
            score += 5
            score -= 3
            bonus = true

            input_text temp_var
            if trim(temp_var) not_equals "" {
            	user = trim(temp_var)
            }

            if normalized(user) match_in ("egg", "eggy", "omelettepony") and bonus equals true {
            	rank = "easter_egg"
            	if score greater_or_equal 12 {
            		mute "Secret {rank} unlocked for {user}! Score: {score} \{100%\}"
            	} else {
            		mute "Low score."
            	}
            } else if length(user) greater_than 6 or score == 99 {
            	rank = "long_name"
            	mute "Nice long name, {user}!"
            } else if normalized(user) not_match_in ("anon", "guest") && !false {
            	rank = "custom"
            	mute "Hello {user}!"
            } else {
            	rank = "default"
            	user "I'm still {user}."
            }
            """;

        var parsed = MuteParserAndLinter.ParseAndLint(script, "test.mscript");
        Assert.Empty(parsed.Diagnostics);

        // 1. Play Live: blank input into fresh variable `temp_var` -> "" -> keeps `user = "Anon"` -> hits final `else`
        var player = new MuteLivePlayer();
        player.Start(parsed, startLine: 0, startCol: 0, restartFromBeginning: true);
        Assert.True(player.WaitingForTextInput);
        Assert.Equal("temp_var", player.PendingInputVariable);
        Assert.Equal(string.Empty, player.PendingInputPlaceholder);

        // Ctrl skip and AdvanceOrSkip must NOT bypass WaitingForTextInput
        player.Update(1.0, isSkipping: true);
        player.AdvanceOrSkip();
        Assert.True(player.WaitingForTextInput);

        Assert.True(player.SubmitTextInput("   "));
        Assert.False(player.WaitingForTextInput);
        player.Update(5.0, isSkipping: false);
        Assert.Equal("Anon", player.CurrentStage.ActiveSpeakerDisplayName);
        Assert.Equal("I'm still Anon.", player.CurrentStage.DialogueText);

        // 2. Play Live: "  OmelettePony  " -> normalized matches "omelettepony", score == 12 -> nested inner `if`!
        player.Start(parsed, startLine: 0, startCol: 0, restartFromBeginning: true);
        Assert.True(player.SubmitTextInput("  OmelettePony  "));
        player.Update(5.0, isSkipping: false);
        Assert.Equal("Mute", player.CurrentStage.ActiveSpeakerDisplayName);
        Assert.Equal("Secret easter_egg unlocked for OmelettePony! Score: 12 {100%}", player.CurrentStage.DialogueText);

        // 3. Branch-aware Code Inspect cursor scrubbing: placing cursor on line inside `else if len(user) greater_than 6`
        //    forces that branch path even though default `user = "Anon"` has length 4!
        int longNameBeatLine = script.Replace("\r\n", "\n").Split('\n')
            .Select((text, idx) => (text, idx))
            .First(x => x.text.Contains("Nice long name", StringComparison.Ordinal)).idx;
        var scrubbed = MuteStoryEvaluator.EvaluateAtCursor(parsed, longNameBeatLine, 0);
        Assert.Equal("Nice long name, Anon!", scrubbed.DialogueText);
    }

    [Fact]
    public void PlayLiveUi_TextInputOverlay_SubmitsOnEnterAndConfirmClick_UpdatesSpeakerNameplate_AndCaps24Chars()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_live_input_ui_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.CreateNew(tempDir, "Input UI Test");
            string scriptPath = Path.Combine(proj.ScriptsDirectory, "main.mscript");
            File.WriteAllText(
                scriptPath,
                """
                char mute = "Mute"
                char user = "Anon"

                mute "What's your name?"
                input_text user
                if normalized(user) match_in ("egg", "eggy", "omelettepony") {
                	mute "Hi Eggy ({user})!"
                } else {
                	user "My name is {user}."
                }
                """);
            proj.RefreshAssetRegistry();

            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer();
            using var app = new MuteStudioApp(null, renderer, audio, proj, enableNativeDialogs: false, settings: settings);

            app.StepFrame();
            app.StartPlayLive(restartFromBeginning: true);
            app.ForceSkipHeldForTesting = true;

            // Fast-forward skip advances through beat 0 ("What's your name?") and halts cleanly on `input user`!
            for (int i = 0; i < 6; i++)
                app.StepFrame();

            Assert.True(app.LivePlayer.WaitingForTextInput);
            Assert.Equal("Anon", app.LivePlayer.PendingInputPlaceholder);
            Assert.True(app.StagePreview.IsInputPromptVisible);

            // Stage canvas clicks and Ctrl skip do nothing while waiting for input
            app.HandleStageCanvasClick();
            app.StepFrame();
            Assert.True(app.LivePlayer.WaitingForTextInput);

            app.ForceSkipHeldForTesting = false;

            // Type "EGGY\n" via keyboard queue -> submits and jumps into the `match_in` branch!
            app.EnqueueText("EGGY\n");
            app.StepFrame();
            for (int i = 0; i < 60; i++)
                app.StepFrame();

            Assert.False(app.LivePlayer.WaitingForTextInput);
            Assert.False(app.StagePreview.IsInputPromptVisible);
            Assert.Equal("Hi Eggy (EGGY)!", app.LivePlayer.CurrentStage.DialogueText);

            // Restart and test >24 character input + clicking the Confirm button -> updates `user` speaker nameplate!
            app.StartPlayLive(restartFromBeginning: true);
            app.LivePlayer.AdvanceOrSkip(); // finish typewriter
            app.LivePlayer.AdvanceOrSkip(); // step onto `input user`
            app.StepFrame();
            app.StepFrame();
            Assert.True(app.StagePreview.IsInputPromptVisible);

            app.EnqueueText("SuperCalifragilisticExpialidociousName");
            app.StepFrame();
            Assert.Equal(24, app.StagePreview.LiveInputText.Length);

            // Click Confirm button on stage overlay
            io.MousePos = app.StagePreview.LastInputConfirmButtonCenter;
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            for (int i = 0; i < 80; i++)
                app.StepFrame();

            Assert.False(app.LivePlayer.WaitingForTextInput);
            Assert.Equal("SuperCalifragilisticExpi", app.LivePlayer.CurrentStage.ActiveSpeakerDisplayName);
            Assert.Equal("My name is SuperCalifragilisticExpi.", app.LivePlayer.CurrentStage.DialogueText);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Linter_RejectsElifWithMute070_CatchesOrPrecedenceTrapWithMute076_AndFlagsUnassignedVariables()
    {
        // 1. `elif` is strictly rejected with MUTE070 suggesting `else if`
        var elifParsed = MuteParserAndLinter.ParseAndLint(
            """
            x = 1
            if x == 1 {
            	"One"
            } elif x == 2 {
            	"Two"
            }
            """,
            "elif_test.mscript");
        var elifDiag = Assert.Single(elifParsed.Diagnostics, d => d.Code == "MUTE070");
        Assert.Contains("else if", elifDiag.Message);

        // 2. `if normalized(user) equals "egg" or "eggy"` is caught with MUTE076 suggesting `match_in`
        var trapParsed = MuteParserAndLinter.ParseAndLint(
            """
            char user = "Anon"
            if normalized(user) equals "egg" or "eggy" {
            	"Trap!"
            }
            """,
            "trap_test.mscript");
        var trapDiag = Assert.Single(trapParsed.Diagnostics, d => d.Code == "MUTE076");
        Assert.Contains("match_in", trapDiag.Message);

        // 3. Reading unassigned variable in `{ghost}` or expression emits MUTE077 error; partial branch assignment emits MUTE078 warning
        var varParsed = MuteParserAndLinter.ParseAndLint(
            """
            flag = true
            if flag {
            	partial_var = "set"
            }
            "Partial: {partial_var}"
            "Missing: {never_set}"
            """,
            "var_test.mscript");
        Assert.Contains(varParsed.Diagnostics, d => d.Code == "MUTE078" && d.Severity == MuteDiagnosticSeverity.Warning);
        Assert.Contains(varParsed.Diagnostics, d => d.Code == "MUTE077" && d.Severity == MuteDiagnosticSeverity.Error);
    }

    [Fact]
    public void SpriteRendering_ScalesTo100PercentViewportHeightPreservingAspectRatio_AndGuidesOverlayDraws()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_sprite_aspect_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.CreateNew(tempDir, "Sprite Sizing Test");
            string muteDir = Path.Combine(proj.SpritesDirectory, "mute");
            string tallDir = Path.Combine(proj.SpritesDirectory, "tall");
            Directory.CreateDirectory(muteDir);
            Directory.CreateDirectory(tallDir);

            string squareSpritePath = Path.Combine(muteDir, "smile.png");
            string tallSpritePath = Path.Combine(tallDir, "stand.png");
            File.WriteAllBytes(squareSpritePath, [1, 2, 3, 4]);
            File.WriteAllBytes(tallSpritePath, [1, 2, 3, 4]);

            File.WriteAllText(
                Path.Combine(proj.ScriptsDirectory, "main.mscript"),
                """
                char mute = "Mute"
                char tall = "Tall"
                *show.mute expression.smile position.left show.tall expression.stand position.right* "Height check."
                """);
            proj.RefreshAssetRegistry();

            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer();
            renderer.CustomTextureDimensions[Path.GetFullPath(squareSpritePath)] = new int2(500, 500);
            renderer.CustomTextureDimensions[Path.GetFullPath(tallSpritePath)] = new int2(600, 1200);

            using var app = new MuteStudioApp(null, renderer, audio, proj, enableNativeDialogs: false, settings: settings);
            app.StepFrame();
            app.StepFrame();

            float stageH = renderer.LastOffscreenStageSize.Y;
            Assert.True(stageH > 100.0f);

            var muteBounds = app.StagePreview.LastRenderedSpriteBounds["mute"];
            var tallBounds = app.StagePreview.LastRenderedSpriteBounds["tall"];

            // Both sprites expand to 100% of stage height and meet the exact bottom of the viewport
            float muteH = muteBounds.Max.Y - muteBounds.Min.Y;
            float muteW = muteBounds.Max.X - muteBounds.Min.X;
            Assert.Equal(stageH, muteH, 2);
            Assert.Equal(stageH, muteBounds.Max.Y, 2);
            Assert.Equal(1.0f, muteW / muteH, 3); // 500x500 -> 1:1 square aspect preserved!

            float tallH = tallBounds.Max.Y - tallBounds.Min.Y;
            float tallW = tallBounds.Max.X - tallBounds.Min.X;
            Assert.Equal(stageH, tallH, 2);
            Assert.Equal(stageH, tallBounds.Max.Y, 2);
            Assert.Equal(0.5f, tallW / tallH, 3); // 600x1200 -> 1:2 aspect preserved!

            // Select sprite in Project Directory and toggle File Inspector Safe-Zone Guides
            string dropDir = app.SelectedDirectoryRelative;
            app.ProjectDirectory.SelectSingle(proj, "assets/sprites/mute/smile.png", ref dropDir);
            app.FileInspector.ShowSafeZoneGuides = true;
            app.StepFrame();
            app.StepFrame();

            Assert.Equal(MuteEngine.Studio.Editor.Panels.MuteInspectorMode.Image, app.FileInspector.ActiveMode);
            Assert.True(app.FileInspector.LastDrawnSafeZoneDialogueTopY > app.FileInspector.LastDrawnImageMin.Y);
            Assert.True(app.FileInspector.LastDrawnSafeZoneDialogueTopY < app.FileInspector.LastDrawnImageMax.Y);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AudioService_BgmAndAuditionLooping_PersistLoopCountAndWrapPlayback()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_audio_loop_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var proj = MuteProject.CreateNew(tempDir, "Audio Loop Test");
            string bgmFile = Path.Combine(proj.BgmDirectory, "theme.wav");
            WriteMinimalOneSecondMonoWav(bgmFile);
            proj.RefreshAssetRegistry();

            using var audio = new MuteAudioService(enableHardwareAudio: false);

            // 1. Stage BGM always configures infinite loop (-1)
            audio.SyncStageAudio(proj, desiredBgmKey: "theme", triggerSfxKey: null);
            Assert.True(audio.IsBgmPlaying);
            Assert.Equal(-1, audio.LastEffectiveBgmLoops);

            // 2. File Inspector Audition with Loop = true BEFORE PlayAudition keeps LastEffectiveAuditionLoops == -1
            //    and continues looping past 1.0s duration!
            audio.AuditionLoop = true;
            Assert.True(audio.PlayAudition(bgmFile));
            Assert.Equal(-1, audio.LastEffectiveAuditionLoops);

            audio.Update(0.75);
            Assert.True(audio.IsAuditionActivelyPlaying);
            audio.Update(0.75); // 1.5s elapsed > 1.0s duration -> wraps to ~0.5s instead of stopping!
            Assert.True(audio.IsAuditionActivelyPlaying);
            double wrappedPos = audio.GetAuditionPositionSeconds(bgmFile, 1.0);
            Assert.InRange(wrappedPos, 0.45, 0.55);

            // Turning loop off allows track to stop at end
            audio.AuditionLoop = false;
            Assert.Equal(0, audio.LastEffectiveAuditionLoops);
            audio.Update(0.60);
            Assert.False(audio.IsAuditioning);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ScriptFormatter_AndEditorTyping_FormatNestedBlocksAndAllowMultiplicationStar()
    {
        const string unformatted = """
            char mute="Mute"
            score=2*3
            if score equals 6 {
            mute "Six!"
              "Continuation!"
            } else {
            mute "Other"
            }
            """;

        string formatted = MuteScriptFormatter.Format(unformatted);
        string expected = string.Join("\n",
        [
            "char mute = \"Mute\"",
            "score = 2 * 3",
            "if score equals 6 {",
            "\tmute \"Six!\"",
            "\t\t\"Continuation!\"",
            "} else {",
            "\tmute \"Other\"",
            "}"
        ]);
        Assert.Equal(expected, formatted);

        // Typing '*' on an assignment/expression line inserts single '*' (multiplication), NOT '**' directive pair!
        var tab = new OpenScriptTab { FullPath = "test.mscript", FileName = "test.mscript" };
        tab.Lines.Add("total = price ");
        tab.CursorLine = 0;
        tab.CursorCol = tab.Lines[0].Length;
        tab.InsertTypedCharacter("*", autoClosingPairs: true);
        Assert.Equal("total = price *", tab.Lines[0]);
    }

    [Fact]
    public void LiveTextInput_ActiveImGuiWidget_ConfirmClickAndEnterKey_CommitTypedValueWithoutBleed()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_confirm_input_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.CreateNew(tempDir, "Confirm Button Regression");
            File.WriteAllText(
                Path.Combine(proj.ScriptsDirectory, "main.mscript"),
                """
                char unknown = "???"
                char user = "Anon"

                unknown "\"What's your name?\""
                input_text user
                if normalized(user) match_in ("egg", "eggy", "omelettepony") {
                	*pause.1.0* clear
                	"Her eyes light up!"
                	*wait* clear
                }
                unknown "Nice to meet you, {user}."
                """);
            proj.RefreshAssetRegistry();

            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer();
            using var app = new MuteStudioApp(null, renderer, audio, proj, enableNativeDialogs: false, settings: settings);

            // Enable real windowed auto-focus so ImGui.InputText holds ActiveId when typing & clicking Confirm!
            app.StagePreview.AutoFocusLiveInputWidget = true;

            app.StepFrame();
            app.StartPlayLive(restartFromBeginning: true);
            app.LivePlayer.AdvanceOrSkip(); // complete typewriter
            app.LivePlayer.AdvanceOrSkip(); // step onto `input user`
            app.StepFrame();
            app.StepFrame();
            app.StepFrame();

            Assert.True(app.LivePlayer.WaitingForTextInput);
            Assert.True(app.StagePreview.IsInputPromptVisible);
            Assert.True(app.StagePreview.IsLiveInputWidgetActive);
            Assert.True(io.WantTextInput); // ImGui.InputText is actively focused!

            // Type "egg" through real ImGui character input events (exact GLFW -> ImGui path)
            io.AddInputCharacter('e');
            io.AddInputCharacter('g');
            io.AddInputCharacter('g');
            app.StepFrame();

            Assert.Equal("egg", app.StagePreview.LiveInputText);

            // Click Confirm button while InputText is actively focused (2-frame press + release, then render post-submit frame)
            io.MousePos = app.StagePreview.LastInputConfirmButtonCenter;
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();
            app.StepFrame();

            // Must have submitted "egg" (NOT reverted to "" / "Anon") and paused on `*pause.1.0* clear`
            // with BOTH dialogue text and speaker nameplate hidden!
            Assert.False(app.LivePlayer.WaitingForTextInput);
            Assert.Equal("egg", app.LivePlayer.CurrentStage.Variables["user"].ToDisplayString());
            Assert.Equal(string.Empty, app.LivePlayer.CurrentStage.DialogueText);
            Assert.Equal(string.Empty, app.LivePlayer.CurrentStage.ActiveSpeakerDisplayName);
            Assert.True(app.LivePlayer.IsInStagePause);
            Assert.False(app.StagePreview.LastDialogueUiVisible);

            // Advance past pause + scribble + wait* clear into `unknown "Nice to meet you, {user}."`
            app.LivePlayer.Update(1.05, isSkipping: false); // finish pause.1.0 -> enters "Her eyes light up!" typewriter
            app.LivePlayer.AdvanceOrSkip(); // finish typewriter
            app.LivePlayer.AdvanceOrSkip(); // step onto `*wait* clear`
            app.StepFrame();
            Assert.True(app.LivePlayer.WaitingForBeatClick);
            Assert.False(app.StagePreview.LastDialogueUiVisible);

            app.LivePlayer.AdvanceOrSkip(); // click past `*wait* clear` -> "Nice to meet you, {user}."
            app.LivePlayer.AdvanceOrSkip(); // finish typewriter
            Assert.Equal("???", app.LivePlayer.CurrentStage.ActiveSpeakerDisplayName);
            Assert.Equal("Nice to meet you, egg.", app.LivePlayer.CurrentStage.DialogueText);

            // Also verify pressing Enter inside active InputText works cleanly without prompt-open bleed
            app.StartPlayLive(restartFromBeginning: true);
            app.LivePlayer.AdvanceOrSkip(); // finish typewriter
            app.LivePlayer.AdvanceOrSkip(); // step onto `input user`
            app.StepFrame();
            app.StepFrame();
            app.StepFrame();
            Assert.True(app.LivePlayer.WaitingForTextInput);
            Assert.True(app.StagePreview.IsLiveInputWidgetActive);
            Assert.True(io.WantTextInput);

            io.AddInputCharacter('O');
            io.AddInputCharacter('m');
            io.AddInputCharacter('e');
            io.AddInputCharacter('l');
            io.AddInputCharacter('e');
            io.AddInputCharacter('t');
            io.AddInputCharacter('t');
            io.AddInputCharacter('e');
            io.AddInputCharacter('P');
            io.AddInputCharacter('o');
            io.AddInputCharacter('n');
            io.AddInputCharacter('y');
            app.StepFrame();

            io.AddKeyEvent(ImGuiKey.Enter, true);
            app.StepFrame();
            io.AddKeyEvent(ImGuiKey.Enter, false);
            app.StepFrame();
            app.StepFrame();

            Assert.False(app.LivePlayer.WaitingForTextInput);
            Assert.Equal("OmelettePony", app.LivePlayer.CurrentStage.Variables["user"].ToDisplayString());
            Assert.True(app.LivePlayer.IsInStagePause);
            Assert.False(app.StagePreview.LastDialogueUiVisible);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ClearKeyword_InsideAndOutsideDirectiveBlocks_HidesDialogueAndNameplate_AndFormatsCleanly()
    {
        const string scriptText = """
            char unknown = "???"
            char mute = "Mute"

            unknown "First spoken line."
            *pause.1.0* clear
            unknown "Second spoken line."
            *pause.0.5 clear*
            mute "Third spoken line."
            clear
            """;

        string[] lines = scriptText.Replace("\r\n", "\n").Split('\n');
        var parsed = MuteParserAndLinter.ParseAndLint(lines, "clear_test.mscript");
        Assert.Empty(parsed.Diagnostics);

        // Line 3: `unknown "First spoken line."` -> both text and "???" nameplate present
        var s3 = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 3, cursorColumn: 0);
        Assert.Equal("First spoken line.", s3.DialogueText);
        Assert.Equal("???", s3.ActiveSpeakerDisplayName);

        // Line 4: `*pause.1.0* clear` (outside *...*) -> clears BOTH dialogue text AND "???" nameplate!
        var s4 = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 4, cursorColumn: 0);
        Assert.Equal(string.Empty, s4.DialogueText);
        Assert.Equal(string.Empty, s4.ActiveSpeakerDisplayName);
        Assert.Null(s4.ActiveSpeakerId);

        // Line 6: `*pause.0.5 clear*` (inside *...*) -> also clears BOTH dialogue text AND "???" nameplate!
        var s6 = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 6, cursorColumn: 0);
        Assert.Equal(string.Empty, s6.DialogueText);
        Assert.Equal(string.Empty, s6.ActiveSpeakerDisplayName);
        Assert.Null(s6.ActiveSpeakerId);

        // Line 8: standalone `clear` -> clears BOTH dialogue text AND "Mute" nameplate!
        var s8 = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 8, cursorColumn: 0);
        Assert.Equal(string.Empty, s8.DialogueText);
        Assert.Equal(string.Empty, s8.ActiveSpeakerDisplayName);
        Assert.Null(s8.ActiveSpeakerId);

        // Formatter preserves both forms cleanly
        string messy = "if true {\n*bg.shock   pause.1.0*    clear\n   clear  \n*bg.heart  wait   clear*\n}";
        string formatted = MuteScriptFormatter.Format(messy);
        Assert.Equal("if true {\n\t*bg.shock pause.1.0* clear\n\tclear\n\t*bg.heart wait clear*\n}", formatted);

        // Autocomplete right after `*bg.shock wait* cl` suggests `clear`
        string[] compLines = ["*wait* cl"];
        var compParsed = MuteParser.Parse(compLines, "comp.mscript");
        var completions = MuteCompletionProvider.GetCompletions(compParsed, compLines, 0, compLines[0].Length);
        Assert.Contains(completions, c => c.Label == "clear" && c.Kind == MuteCompletionKind.Keyword);
    }

    [Fact]
    public void StudioGuidePanel_LoadsMarkdownSections_FiltersResizesPinsAndAutoClosesWhenUnpinned()
    {
        string repoRoot = FindRepositoryRoot();
        string guideDir = Path.Combine(repoRoot, "docs", "guide");
        Assert.True(Directory.Exists(guideDir));

        string tempDir = Path.Combine(Path.GetTempPath(), "mute_guide_ui_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.CreateNew(tempDir, "Guide UI Test");
            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer();
            using var app = new MuteStudioApp(null, renderer, audio, proj, enableNativeDialogs: false, settings: settings);

            double fakeClock = 10.0;
            app.ClockSeconds = () => fakeClock;
            string? lastCopiedSnippet = null;
            app.ClipboardSetter = text => lastCopiedSnippet = text;

            Assert.True(app.Guide.Sections.Count >= 7);
            Assert.Contains(app.Guide.Sections, s => s.Title == "Dialogue & Flow");
            Assert.Contains(app.Guide.Sections, s => s.Title == "Conditions (if / else)");

            app.StepFrame();
            Assert.False(app.Guide.IsOpen);
            Assert.True(app.Modals.LastGuideButtonCenter.X > 0.0f);

            // 1. Click top toolbar `Guide` button (left of Settings icon) -> opens unpinned Guide popover
            io.MousePos = app.Modals.LastGuideButtonCenter;
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();

            Assert.True(app.Guide.IsOpen);
            Assert.False(app.Guide.IsPinned);

            // 2. Click the first code block Copy button -> copies snippet and activates temporary "Copied" icon state
            Assert.True(app.Guide.LastFirstCopyButtonCenter.X > 0.0f);
            io.MousePos = app.Guide.LastFirstCopyButtonCenter;
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();

            Assert.False(string.IsNullOrEmpty(lastCopiedSnippet));
            Assert.False(string.IsNullOrEmpty(app.Guide.LastCopiedBlockKey));
            Assert.True(fakeClock < app.Guide.CopiedFeedbackUntilSeconds);

            // Advance clock past feedback window -> reverts from "Copied" back to "Copy"
            fakeClock += 2.0;
            app.StepFrame();
            Assert.True(fakeClock >= app.Guide.CopiedFeedbackUntilSeconds);

            // 3. Filter sections by keyword ("match_in") -> selects Conditions section
            app.Guide.FilterQuery = "match_in";
            app.StepFrame();
            Assert.Equal("Conditions (if / else)", app.Guide.Sections[app.Guide.SelectedSectionIndex].Title);
            app.Guide.FilterQuery = string.Empty;
            app.StepFrame();

            // 4. Resize Guide window and verify new bounds apply
            app.Guide.SetWindowBounds(new float2(220.0f, 36.0f), new float2(640.0f, 420.0f));
            app.StepFrame();
            Assert.Equal(640.0f, app.Guide.LastWindowSize.X, 1);
            Assert.Equal(420.0f, app.Guide.LastWindowSize.Y, 1);

            // 5. Unpinned: clicking outside the Guide window automatically closes it
            io.MousePos = new float2(40.0f, 300.0f);
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();
            Assert.False(app.Guide.IsOpen);

            // 6. Press F1 to reopen, click `Pin` -> stays open when clicking outside in the workspace!
            app.EnqueueKey(GlfwKey.F1);
            app.StepFrame();
            app.StepFrame();
            Assert.True(app.Guide.IsOpen);

            io.MousePos = app.Guide.LastPinButtonCenter;
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();
            Assert.True(app.Guide.IsPinned);

            // Click outside the pinned Guide window -> stays open!
            io.MousePos = new float2(40.0f, 300.0f);
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();
            Assert.True(app.Guide.IsOpen);
            Assert.True(app.Guide.IsPinned);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AllmanStyleIfElseChains_IntermediateClosingBraceAndGapLines_PreserveBranchStageSnapshot()
    {
        string[] lines =
        [
            "char mute = \"Mute\"",
            "*bg.lobby*",
            "flag = true",
            "if flag equals true {",         // line 3
            "\t*bg.secret_garden*",          // line 4
            "\tmute \"Found the garden!\"",  // line 5
            "}",                             // line 6 (standalone intermediate closing brace)
            "",                              // line 7 (blank line between '}' and 'else')
            "else {",                        // line 8
            "\t*bg.corridor*",               // line 9
            "\tmute \"In the corridor.\"",   // line 10
            "}",                             // line 11 (final closing brace)
            "mute \"After chain.\""          // line 12
        ];

        var parsed = MuteParser.Parse(lines, "allman.mscript");
        Assert.DoesNotContain(parsed.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);

        // Cursor on standalone '}' (line 6) must preview the preceding 'if' branch rather than dropping back to lobby
        var snapAtIntermediateBrace = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 6, cursorColumn: 1);
        Assert.Equal("secret_garden", snapAtIntermediateBrace.ActiveBackground);
        Assert.Equal("Found the garden!", snapAtIntermediateBrace.DialogueText);

        // Cursor on the blank gap line (line 7) between '}' and 'else' evaluates the chain dynamically (flag == true -> secret_garden)
        var snapAtGapLine = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 7, cursorColumn: 0);
        Assert.Equal("secret_garden", snapAtGapLine.ActiveBackground);

        // Cursor inside 'else' branch (line 10) previews the 'else' branch even though flag == true
        var snapInsideElse = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 10, cursorColumn: 10);
        Assert.Equal("corridor", snapInsideElse.ActiveBackground);
        Assert.Equal("In the corridor.", snapInsideElse.DialogueText);

        // Cursor on final '}' (line 11) evaluates the chain dynamically using flag == true -> secret_garden
        var snapAtFinalBrace = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 11, cursorColumn: 1);
        Assert.Equal("secret_garden", snapAtFinalBrace.ActiveBackground);
    }

    [Fact]
    public void LeadingClearBeforeDirectiveBlock_EmitsUnifiedSingleBeat_AndScrubsCleanlyAcrossCursorColumns()
    {
        string[] lines =
        [
            "char mute = \"Mute\"",
            "*bg.classroom*",
            "mute \"Hello there!\"",
            "clear *bg.rooftop transition.dissolve*",
            "clear *show.mute expression.smile* mute \"Hi again!\"",
            "\"One\" clear"
        ];

        var parsed = MuteParser.Parse(lines, "leading_clear.mscript");
        Assert.DoesNotContain(parsed.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);

        // Line 3: `clear *bg.rooftop transition.dissolve*` must be 1 unified beat with clear + bg + transition
        var line3BeatIndices = parsed.LineToBeatIndices[3];
        Assert.Single(line3BeatIndices);
        var line3Beat = parsed.Beats[line3BeatIndices[0]];
        Assert.Equal(3, line3Beat.Directives.Count);
        Assert.Equal("clear", line3Beat.Directives[0].Category);
        Assert.Equal("bg", line3Beat.Directives[1].Category);

        // Scrubbing across columns 0, 8, and 35 on line 3 keeps dialogue cleared and transitions bg cleanly
        var snapCol0 = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 3, cursorColumn: 0);
        Assert.Equal(string.Empty, snapCol0.DialogueText);
        Assert.Null(snapCol0.ActiveSpeakerId);

        var snapCol35 = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 3, cursorColumn: 35);
        Assert.Equal("rooftop", snapCol35.ActiveBackground);
        Assert.Equal(string.Empty, snapCol35.DialogueText);
        Assert.Null(snapCol35.ActiveSpeakerId);

        // Line 4: `clear *show.mute expression.smile* mute "Hi again!"` -> unified beat with speaker + dialogue
        var snapLine4 = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 4, cursorColumn: 52);
        Assert.Equal("Mute", snapLine4.ActiveSpeakerDisplayName);
        Assert.Equal("Hi again!", snapLine4.DialogueText);

        // Line 5: `"One" clear` -> 2 beats (dialogue beat followed by clear beat)
        Assert.Equal(2, parsed.LineToBeatIndices[5].Count);
    }

    [Fact]
    public void InterpolationSinglePassGuard_EscapedBackslashBrace_AndDefaultMuteValueDisplay()
    {
        // Default uninitialized MuteValue never returns null
        MuteValue uninitialized = default;
        Assert.Equal(string.Empty, uninitialized.ToDisplayString());

        // Single-pass template injection guard: user typing "{secret}" must NOT expand variable `secret`
        string[] lines =
        [
            "secret = \"TOP_SECRET_CODE\"",
            "user = \"{secret}\"",
            "\"Welcome, {user}!\"",
            "\"Path: C:\\\\{user}\""
        ];

        var parsed = MuteParser.Parse(lines, "interp_guard.mscript");
        Assert.DoesNotContain(parsed.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);

        var snapWelcome = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 2, cursorColumn: 20);
        Assert.Equal("Welcome, {secret}!", snapWelcome.DialogueText);

        // Escaped backslash before `{user}` (`"Path: C:\\{user}"`) interpolates `{user}` while keeping a single `\`
        var snapPath = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 3, cursorColumn: 25);
        Assert.Equal("Path: C:\\{secret}", snapPath.DialogueText);
    }

    [Fact]
    public void GuideMarkdownBoundaryCases_LoadExistingMissingDirectoryGuard_AndHeadlessAuditionBgmReset()
    {
        // 1. StudioGuidePanel.ParseMarkdownSection handles standalone `|`, escaped `\|`, and unclosed ``` fences safely
        string trickyMarkdown = string.Join("\n",
        [
            "# Tricky Guide",
            "|",
            "| Operator | Meaning |",
            "| --- | --- |",
            "| `a \\| b` | Pipe **inside** cell |",
            "|",
            "- Bullet with `inline` and **bold text**",
            "```mscript",
            "\tclear *bg.classroom*"
        ]);

        var section = StudioGuidePanel.ParseMarkdownSection("99-tricky.md", trickyMarkdown);
        Assert.Equal("Tricky Guide", section.Title);
        Assert.Contains(section.Blocks, b => b.Kind == StudioGuideBlockKind.Table && b.TableRows.Count == 2 && b.TableRows[1][0] == "`a | b`");
        Assert.Contains(section.Blocks, b => b.Kind == StudioGuideBlockKind.CodeBlock && b.DisplayCodeLines.Count == 1 && b.TokenizedCodeLines.Count == 1);
        Assert.Contains(section.Blocks, b => b.Kind == StudioGuideBlockKind.Bullet && b.InlineTokens.Count > 0);

        // 2. MuteProject.LoadExisting throws DirectoryNotFoundException without creating directories on disk
        string missingDir = Path.Combine(Path.GetTempPath(), "mute_nonexistent_dir_" + Guid.NewGuid().ToString("N"));
        Assert.False(Directory.Exists(missingDir));
        Assert.Throws<DirectoryNotFoundException>(() => MuteProject.LoadExisting(missingDir));
        Assert.False(Directory.Exists(missingDir));

        // 3. Headless MuteAudioService.PlayAudition & SeekAuditionNormalized clear BGM state consistently
        string tempAudioDir = Path.Combine(Path.GetTempPath(), "mute_headless_aud_" + Guid.NewGuid().ToString("N"));
        try
        {
            var proj = MuteProject.CreateNew(tempAudioDir, "Headless Audio Test");
            string bgmWav = Path.Combine(proj.RootDirectory, "assets", "bgm", "theme.wav");
            string audWav = Path.Combine(proj.RootDirectory, "assets", "sfx", "aud.wav");
            Directory.CreateDirectory(Path.GetDirectoryName(bgmWav)!);
            Directory.CreateDirectory(Path.GetDirectoryName(audWav)!);
            WriteMinimalOneSecondMonoWav(bgmWav);
            WriteMinimalOneSecondMonoWav(audWav);
            proj.RefreshAssetRegistry();

            using var audio = new MuteAudioService(enableHardwareAudio: false);
            audio.SyncStageAudio(proj, desiredBgmKey: "theme", triggerSfxKey: null);
            Assert.True(audio.IsBgmPlaying);
            Assert.Equal("theme", audio.CurrentBgmKey);

            audio.PlayAudition(audWav);
            Assert.False(audio.IsBgmPlaying);
            Assert.Null(audio.CurrentBgmKey);
            Assert.True(audio.IsAuditionActivelyPlaying);
        }
        finally
        {
            if (Directory.Exists(tempAudioDir))
                Directory.Delete(tempAudioDir, recursive: true);
        }
    }

    [Fact]
    public void MuteIgnoreRootAnchoredAndNegatedGlobs_AndZeroOrSubEpsilonDivisorsReturnZeroSafely()
    {
        var filter = MuteIgnoreFilter.Parse(string.Join("\n",
        [
            "# Root-anchored vs recursive rules",
            "/root_notes.txt",
            "cache/",
            "**/*.tmp",
            "!assets/keep.tmp"
        ]));

        Assert.True(filter.IsIgnored("root_notes.txt", isDirectory: false));
        Assert.False(filter.IsIgnored("docs/root_notes.txt", isDirectory: false));
        Assert.True(filter.IsIgnored("cache", isDirectory: true));
        Assert.True(filter.IsIgnored("nested/cache/item.bin", isDirectory: false));
        Assert.True(filter.IsIgnored("assets/scratch.tmp", isDirectory: false));
        Assert.False(filter.IsIgnored("assets/keep.tmp", isDirectory: false));

        // Zero and sub-epsilon divisors return 0 cleanly without NaN or Infinity
        string[] mathLines =
        [
            "a = 10 / 0",
            "b = 10 % 0",
            "c = 10 / 0.0000000000001",
            "\"a={a}, b={b}, c={c}\""
        ];

        var parsed = MuteParser.Parse(mathLines, "div_zero.mscript");
        var snap = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 3, cursorColumn: 25);
        Assert.Equal("a=0, b=0, c=0", snap.DialogueText);
    }

    private static void WriteMinimalOneSecondMonoWav(string path)
    {
        const int sampleRate = 8000;
        const short bitsPerSample = 16;
        const short channels = 1;
        int dataBytes = sampleRate * channels * (bitsPerSample / 8);

        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * (bitsPerSample / 8));
        bw.Write((short)(channels * (bitsPerSample / 8)));
        bw.Write(bitsPerSample);
        bw.Write("data"u8);
        bw.Write(dataBytes);
        bw.Write(new byte[dataBytes]);
    }

    private static string FindRepositoryRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "ProjectMuteEngine.sln")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new InvalidOperationException("Could not locate repository root.");
    }
}
