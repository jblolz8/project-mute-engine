using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Runtime.Audio;
using MuteEngine.Studio.Editor;
using MuteEngine.Studio.Editor.Panels;
using MuteEngine.Runtime.Rendering;
using MuteEngine.Studio.Settings;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;

namespace MuteEngine.Tests;

[Collection("HeadlessImGui")]
public sealed class StorylinesChoicesConfigAndPreviewUiTests
{
    [Fact]
    public void DefaultPreviewVolume_Is20Percent_AcrossAudioServiceSettingsAndUnmuteFallback()
    {
        Assert.Equal(0.20f, MuteAudioService.DefaultVolume, 3);
        Assert.Equal(0.20f, MuteStudioSettings.BuiltInDefaultAudioVolume, 3);

        using var audio = new MuteAudioService(enableHardwareAudio: false);
        Assert.Equal(0.20f, audio.Volume, 3);

        string tempDir = Path.Combine(Path.GetTempPath(), "mute_vol20_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            Directory.CreateDirectory(tempDir);
            var settings = MuteStudioSettings.Load(tempDir);
            Assert.Equal(0.20f, settings.AudioVolume, 3);

            var proj = MuteProject.CreateNew(Path.Combine(tempDir, "Proj"), "Volume Test");
            using var renderer = new HeadlessMockRenderer();
            using var app = new MuteStudioApp(null, renderer, audio, proj, enableNativeDialogs: false, settings: settings);

            app.StepFrame();
            Assert.Equal(0.20f, app.Audio.Volume, 3);

            // Mute at 0% volume and click the header Mute/Unmute button -> restores 20% default volume!
            app.Audio.Volume = 0.0f;
            app.Audio.IsMuted = true;
            app.StepFrame();

            io.MousePos = app.StagePreview.LastAudioButtonCenter;
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();

            Assert.False(app.Audio.IsMuted);
            Assert.Equal(0.20f, app.Audio.Volume, 3);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void PreviewHeaderBar_TruncatesLongTextWithEllipsis_PreventsRightOverflow_AndMergesPlayInspectModePill()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_hdr_ui_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.CreateNew(tempDir, "Header Truncation Test");
            string longBgmName = "fabian_measures_did_you_know_curiouser_and_curiouser_extended_mix";
            File.WriteAllBytes(Path.Combine(proj.BgmDirectory, longBgmName + ".mp3"), [1, 2, 3]);
            File.WriteAllText(
                Path.Combine(proj.ScriptsDirectory, "main.mscript"),
                $"*bgm.{longBgmName}* \"Testing long header BGM truncation.\"\n\"Second beat.\"");
            proj.RefreshAssetRegistry();

            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(960, 720) };
            using var app = new MuteStudioApp(null, renderer, audio, proj, enableNativeDialogs: false, settings: settings);
            app.SetSplitterRatios(leftPanelRatio: 0.34f, leftTopRatio: 0.48f, rightTopRatio: 0.72f);

            app.StepFrame();
            app.StepFrame();

            // 1. Left header text truncates cleanly with "..." and right-most Audio button NEVER overflows panel right edge
            Assert.Contains(longBgmName, app.StagePreview.LastHeaderFullLeftText);
            Assert.True(app.StagePreview.LastHeaderWasTruncated);
            Assert.EndsWith("...", app.StagePreview.LastHeaderDisplayedLeftText);
            Assert.True(app.StagePreview.LastAudioButtonMax.X <= app.StagePreview.LastHeaderWindowRightX + 0.5f);

            // 2. Code Inspect pill state: slate-gray fill + Inspect/CODE INSPECT label
            Assert.False(app.IsPlayLive);
            Assert.Contains("inspect", app.StagePreview.LastPlayToggleModeLabel, StringComparison.OrdinalIgnoreCase);
            float4 inspectBg = app.StagePreview.LastPlayToggleBgColor;
            Assert.InRange(inspectBg.X, 0.20f, 0.30f);
            Assert.InRange(inspectBg.Y, 0.20f, 0.30f);

            // 3. Click merged Play/Inspect pill -> enters Play Live with emerald green background!
            io.MousePos = app.StagePreview.LastPlayButtonCenter;
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();
            app.StepFrame();

            Assert.True(app.IsPlayLive);
            Assert.Contains("live", app.StagePreview.LastPlayToggleModeLabel, StringComparison.OrdinalIgnoreCase);
            float4 liveBg = app.StagePreview.LastPlayToggleBgColor;
            Assert.True(liveBg.Y > liveBg.X + 0.20f); // Distinct emerald green!
            Assert.True(app.StagePreview.LastAudioButtonMax.X <= app.StagePreview.LastHeaderWindowRightX + 0.5f);

            // 4. Holding Ctrl skip switches pill to amber/gold SKIPPING state
            app.ForceSkipHeldForTesting = true;
            app.StepFrame();
            Assert.Contains("skip", app.StagePreview.LastPlayToggleModeLabel, StringComparison.OrdinalIgnoreCase);
            float4 skipBg = app.StagePreview.LastPlayToggleBgColor;
            Assert.True(skipBg.X > skipBg.Z + 0.30f);
            app.ForceSkipHeldForTesting = false;

            // 5. Click merged pill again -> pauses back to Code Inspect
            io.MousePos = app.StagePreview.LastPlayButtonCenter;
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();
            app.StepFrame();
            Assert.False(app.IsPlayLive);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ConfigAndMuteIgnoreEditing_LintCodes_SafeAutoClosing_CommentToggle_Formatting_AndSaveReload()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_cfg_edit_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.CreateNew(tempDir, "Config Edit Test");
            File.WriteAllBytes(Path.Combine(proj.BackgroundsDirectory, "draft_art.xcf"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(proj.BackgroundsDirectory, "temp_sketch.psd"), [4, 5, 6]);
            proj.RefreshAssetRegistry();

            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer();
            using var app = new MuteStudioApp(null, renderer, audio, proj, enableNativeDialogs: false, settings: settings);
            app.StepFrame();

            // 1. Select .muteignore in Project Directory and click "Open in Text Editor" in File Inspector
            string dropDir = app.SelectedDirectoryRelative;
            app.ProjectDirectory.SelectSingle(proj, MuteProject.MuteIgnoreFileName, ref dropDir);
            app.StepFrame();
            app.StepFrame();

            io.MousePos = app.FileInspector.LastOpenInTextEditorButtonCenter;
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();

            var ignoreTab = app.ActiveTab!;
            Assert.Equal(MuteProject.MuteIgnoreFileName, ignoreTab.FileName);
            Assert.Equal(MuteDocumentKind.MuteIgnore, ignoreTab.DocumentKind);

            // 2. Typing '*' or '"' in .muteignore MUST NOT auto-close to '**' or '""'!
            ignoreTab.Lines.Clear();
            ignoreTab.Lines.Add(string.Empty);
            ignoreTab.CursorLine = 0;
            ignoreTab.CursorCol = 0;
            app.EnqueueText("*.custom_wip");
            app.StepFrame();
            Assert.Equal("*.custom_wip", ignoreTab.Lines[0]);

            // Ctrl+/ toggles '# ' comment in .muteignore
            ignoreTab.ToggleLineComment();
            Assert.Equal("# *.custom_wip", ignoreTab.Lines[0]);
            ignoreTab.ToggleLineComment();
            Assert.Equal("*.custom_wip", ignoreTab.Lines[0]);

            // 3. Validate .muteignore diagnostics (IGN001-IGN005)
            var badIgnoreDiags = MuteConfigValidator.ParseAndValidateMuteIgnore(
            [
                "project.mute.json",
                "scripts/main.mscript",
                "!unmatched_file.png",
                "*.kra",
                "*.kra",
                "trailing_escape\\"
            ], proj.MuteIgnoreFilePath, proj).Diagnostics;

            Assert.Contains(badIgnoreDiags, d => d.Code == "IGN004"); // project.mute.json cannot be ignored
            Assert.Contains(badIgnoreDiags, d => d.Code == "IGN005"); // active entryScript ignored
            Assert.Contains(badIgnoreDiags, d => d.Code == "IGN002"); // dead negation
            Assert.Contains(badIgnoreDiags, d => d.Code == "IGN003"); // duplicate pattern
            Assert.Contains(badIgnoreDiags, d => d.Code == "IGN001"); // invalid trailing backslash

            // 4. Open project.mute.json in editor, verify CFG diagnostics, formatting, and live reload on SaveActiveProject!
            app.OpenOrFocusScriptTab(proj.ProjectFilePath);
            var jsonTab = app.ActiveTab!;
            Assert.Equal(MuteDocumentKind.ProjectJson, jsonTab.DocumentKind);

            // Typing '*' inside JSON must NOT auto-close to '**'; Ctrl+/ is a safe no-op
            int lineCountBefore = jsonTab.Lines.Count;
            jsonTab.ToggleLineComment();
            Assert.Equal(lineCountBefore, jsonTab.Lines.Count);

            var badJsonDiags = MuteConfigValidator.ParseAndValidateProjectJson(
            [
                "{",
                "  \"title\": \"\",",
                "  \"baseWidth\": 100,",
                "  \"entryScript\": \"scripts/missing.mscript\",",
                "  \"entryStoryline\": \"nonexistent_route\",",
                "  \"archivePassphrase\": \"\",",
                "  \"unknownProp\": 123",
                "}"
            ], proj.ProjectFilePath, proj, app.ScriptIndex).Diagnostics;

            Assert.Contains(badJsonDiags, d => d.Code == "CFG003"); // unknown property
            Assert.Contains(badJsonDiags, d => d.Code == "CFG006"); // empty title
            Assert.Contains(badJsonDiags, d => d.Code == "CFG005"); // out-of-range baseWidth
            Assert.Contains(badJsonDiags, d => d.Code == "CFG009"); // missing entryScript on disk
            Assert.Contains(badJsonDiags, d => d.Code == "CFG011"); // missing entryStoryline
            Assert.Contains(badJsonDiags, d => d.Code == "CFG007"); // empty archivePassphrase

            // Edit project.mute.json + .muteignore in tabs, format JSON, and press Ctrl+S -> updates live project metadata & ignore rules!
            File.WriteAllBytes(Path.Combine(proj.BackgroundsDirectory, "sketch_backup.custom_wip"), [7, 8, 9]);
            proj.RefreshAssetRegistry();
            Assert.Contains(proj.Entries, e => e.FileName == "sketch_backup.custom_wip" && !e.IsIgnored);

            jsonTab.Lines.Clear();
            jsonTab.Lines.Add("{\"title\":\"Edited Via JSON Tab\",\"author\":\"Mute Dev\",\"baseWidth\":1920,\"baseHeight\":1080,\"entryScript\":\"scripts/main.mscript\",\"entryStoryline\":\"\",\"archivePassphrase\":\"secret-key\"}");
            jsonTab.CursorLine = 0;
            jsonTab.CursorCol = 0;
            Assert.True(app.FormatActiveScript());
            Assert.True(jsonTab.Lines.Count >= 8);

            app.SaveActiveProject();

            Assert.Equal("Edited Via JSON Tab", proj.Settings.Title);
            Assert.Equal(1920, proj.Settings.BaseWidth);
            Assert.Equal(1080, proj.Settings.BaseHeight);
            Assert.Contains(proj.Entries, e => e.FileName == "sketch_backup.custom_wip" && e.IsIgnored);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Storylines_CrossScriptJump_GlobalState_LocalIsolation_EntryStoryline_AndNoFallthrough()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_storylines_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.CreateNew(tempDir, "Storylines Test");
            string mainPath = Path.Combine(proj.ScriptsDirectory, "main.mscript");
            string routesPath = Path.Combine(proj.ScriptsDirectory, "routes.mscript");

            File.WriteAllText(
                mainPath,
                """
                global char user = "Anon"
                global char mina = "Mina"
                global trust = 10

                storyline "intro" {
                	trust += 5
                	mina "Welcome, {user}. Trust is {trust}."
                	jump "hallway_run"
                }

                storyline "never_fallen_into" {
                	mina "ERROR: Should never fall through here!"
                }
                """);

            File.WriteAllText(
                routesPath,
                """
                char stranger = "Stranger"

                storyline "hallway_run" {
                	stranger "Psst, {user}! Mina's trust is {trust}."
                	return
                	stranger "Unreachable after return."
                }

                storyline "isolated_ending" {
                	mina "Reached isolated ending."
                }
                """);

            proj.RefreshAssetRegistry();

            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer();
            using var app = new MuteStudioApp(null, renderer, audio, proj, enableNativeDialogs: false, settings: settings);
            app.StepFrame();

            // Zero diagnostics across the entire project (routes.mscript sees global `user`, `mina`, and `trust`!)
            Assert.Empty(app.ProjectDiagnostics);

            // 1. Play Live from beginning enters first storyline ("intro"), increments global `trust` to 15,
            //    and on next advance jumps across files into `routes.mscript` ("hallway_run"), switching ActiveTab!
            app.StartPlayLive(restartFromBeginning: true);
            app.LivePlayer.AdvanceOrSkip(); // finish typewriter on "Welcome, Anon. Trust is 15."
            Assert.Equal("Welcome, Anon. Trust is 15.", app.LivePlayer.CurrentStage.DialogueText);
            Assert.Equal("main.mscript", app.ActiveTab?.FileName);

            app.LivePlayer.AdvanceOrSkip(); // execute `jump "hallway_run"` -> lands in routes.mscript!
            app.LivePlayer.AdvanceOrSkip(); // finish typewriter
            app.SyncAndStepForTest();

            Assert.Equal("routes.mscript", app.ActiveTab?.FileName);
            Assert.Equal("Stranger", app.LivePlayer.CurrentStage.ActiveSpeakerDisplayName);
            Assert.Equal("Psst, Anon! Mina's trust is 15.", app.LivePlayer.CurrentStage.DialogueText);

            // Next advance hits `return` -> finishes cleanly WITHOUT running "Unreachable after return" or falling into "isolated_ending"!
            app.LivePlayer.AdvanceOrSkip();
            Assert.True(app.LivePlayer.IsFinished);
            Assert.NotEqual("Reached isolated ending.", app.LivePlayer.CurrentStage.DialogueText);

            // 2. Custom `entryStoryline` in project.mute.json starts directly at "isolated_ending" when entryScript = scripts/routes.mscript!
            proj.Settings.EntryScript = "scripts/routes.mscript";
            proj.Settings.EntryStoryline = "isolated_ending";
            proj.SaveProjectMetadata();
            app.LoadProjectIntoWorkspace(proj);
            app.StepFrame();

            app.StartPlayLive(restartFromBeginning: true);
            app.LivePlayer.AdvanceOrSkip();
            Assert.Equal("Reached isolated ending.", app.LivePlayer.CurrentStage.DialogueText);

            // Next click reaches closing `}` of "isolated_ending" and halts cleanly
            app.LivePlayer.AdvanceOrSkip();
            Assert.True(app.LivePlayer.IsFinished);

            // 3. NavigateToStoryline jumps editor tab & cursor across scripts
            Assert.True(app.NavigateToStoryline("intro"));
            Assert.Equal("main.mscript", app.ActiveTab?.FileName);
            Assert.Equal(4, app.ActiveTab?.CursorLine);

            // 4. Nested storylines emit MUTE080; unknown jump emits MUTE082
            var badStoryline = MuteParserAndLinter.ParseAndLint(
                """
                storyline "outer" {
                	storyline "inner" {
                		"Bad"
                	}
                	jump "ghost_target"
                }
                """,
                "bad_storyline.mscript");
            Assert.Contains(badStoryline.Diagnostics, d => d.Code == "MUTE080");
            Assert.Contains(badStoryline.Diagnostics, d => d.Code == "MUTE082");
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void InputChoice_SwitchCase_ConditionalGuards_Mute090Validation_AndPlayLiveChoiceCards_WorkEndToEnd()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_choices_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.CreateNew(tempDir, "Choices & Switch Test");
            File.WriteAllBytes(Path.Combine(proj.BackgroundsDirectory, "hall.png"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(proj.BackgroundsDirectory, "stairs.png"), [4, 5, 6]);

            string mainPath = Path.Combine(proj.ScriptsDirectory, "main.mscript");
            File.WriteAllText(
                mainPath,
                """
                char mina = "Mina"
                has_key = false

                storyline "intro" {
                	mina "Where should we hide?"
                	input_choice escape [
                		"hallway": "Head down the hallway.",
                		"stairs": "Head upstairs.",
                		"vault": "Unlock the vault." if has_key
                	]

                	switch escape {
                		case "hallway": *bg.hall* mina "Sprinting down the hallway!"
                		case "stairs":
                			*bg.stairs*
                			jump "stairs_route"
                		default: jump "secret_fallback"
                	}
                }

                storyline "stairs_route" {
                	mina "Made it upstairs!"
                }

                storyline "secret_fallback" {
                	mina "How did you get here?"
                }
                """);
            proj.RefreshAssetRegistry();

            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer();
            using var app = new MuteStudioApp(null, renderer, audio, proj, enableNativeDialogs: false, settings: settings);
            app.StepFrame();

            Assert.Empty(app.ProjectDiagnostics);

            // 1. Code Inspect: placing cursor on `input_choice` previews all 3 options, marking "vault" disabled (`IsEnabled == false`)
            app.OpenScriptTabAtLine(mainPath, lineIndex: 6);
            app.StepFrame();
            app.StepFrame();

            Assert.True(app.StagePreview.IsChoicePreviewVisible);
            Assert.Equal(3, app.CurrentStageState.PreviewChoices.Count);
            Assert.True(app.CurrentStageState.PreviewChoices[0].IsEnabled);
            Assert.True(app.CurrentStageState.PreviewChoices[1].IsEnabled);
            Assert.False(app.CurrentStageState.PreviewChoices[2].IsEnabled);
            Assert.Equal("Where should we hide?", app.CurrentStageState.DialogueText); // Speaker prompt stays visible!

            // 2. Code Inspect: placing cursor inside `case "hallway":` previews that inline directive beat!
            int hallwayCaseLine = app.ActiveTab!.Lines
                .Select((t, idx) => (t, idx))
                .First(x => x.t.Contains("case \"hallway\":", StringComparison.Ordinal)).idx;
            app.OpenScriptTabAtLine(mainPath, hallwayCaseLine);
            app.StepFrame();
            Assert.Equal("hall", app.CurrentStageState.ActiveBackground);
            Assert.Equal("Sprinting down the hallway!", app.CurrentStageState.DialogueText);

            // 3. Play Live: Ctrl skip halts on `input_choice`, shows only the 2 enabled choices, keeps prompt visible,
            //    and clicking choice card #2 ("stairs") routes through `switch` -> `jump "stairs_route"`!
            app.StartPlayLive(restartFromBeginning: true);
            app.ForceSkipHeldForTesting = true;
            for (int i = 0; i < 8; i++)
                app.StepFrame();

            Assert.True(app.LivePlayer.WaitingForChoiceInput);
            Assert.Equal(2, app.LivePlayer.ActiveChoices.Count); // "vault" filtered out because has_key == false!
            Assert.True(app.StagePreview.IsChoicePromptVisible);
            Assert.Equal("Where should we hide?", app.LivePlayer.CurrentStage.DialogueText);
            app.ForceSkipHeldForTesting = false;

            // Click Choice Card #2 ("Head upstairs.")
            float2 secondChoiceCenter = app.StagePreview.GetChoiceButtonCenter(1);
            Assert.True(secondChoiceCenter.X > 0.0f);
            io.MousePos = secondChoiceCenter;
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            for (int i = 0; i < 60; i++)
                app.StepFrame();

            Assert.False(app.LivePlayer.WaitingForChoiceInput);
            Assert.Equal("stairs", app.LivePlayer.CurrentStage.ActiveBackground);
            Assert.Equal("Made it upstairs!", app.LivePlayer.CurrentStage.DialogueText);

            // 4. Restart and select Choice #1 using keyboard key '1' -> executes inline `case "hallway":` WITHOUT falling through to "stairs"!
            app.StartPlayLive(restartFromBeginning: true);
            app.LivePlayer.AdvanceOrSkip(); // finish typewriter
            app.LivePlayer.AdvanceOrSkip(); // step onto `input_choice`
            app.StepFrame();
            Assert.True(app.LivePlayer.WaitingForChoiceInput);

            app.EnqueueKey((GlfwKey)'1');
            app.StepFrame();
            app.LivePlayer.AdvanceOrSkip(); // finish hallway typewriter
            Assert.Equal("hall", app.LivePlayer.CurrentStage.ActiveBackground);
            Assert.Equal("Sprinting down the hallway!", app.LivePlayer.CurrentStage.DialogueText);
            app.LivePlayer.AdvanceOrSkip(); // end of storyline (must NOT fall into case "stairs"!)
            Assert.True(app.LivePlayer.IsFinished);

            // 5. Static choice key validation MUTE090 catches misspelled keys in both `if` and `switch`
            var typoParsed = MuteParserAndLinter.ParseAndLint(
                """
                input_choice decision [
                	"yes": "Agree.",
                	"no": "Refuse."
                ]
                if decision equals "yess" {
                	"Typo in if!"
                }
                switch decision {
                	case "nope": "Typo in switch!"
                }
                """,
                "choice_typo.mscript");
            Assert.Equal(2, typoParsed.Diagnostics.Count(d => d.Code == "MUTE090"));
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void RenamedBuiltInFunctions_InputTextHardCutover_WhileLoops_AndDiagnosticsScopeToggle_WorkCleanly()
    {
        // 1. Renamed built-ins evaluate accurately
        var fnParsed = MuteParserAndLinter.ParseAndLint(
            """
            raw = "  Mute Engine  "
            a = lowercase(trim(raw))
            b = uppercase("wow")
            n = length(a)
            "{a} | {b} | {n}"
            """,
            "builtins.mscript");
        Assert.Empty(fnParsed.Diagnostics);
        var snap = MuteStoryEvaluator.EvaluateAtCursor(fnParsed, cursorLine: 4, cursorColumn: 10);
        Assert.Equal("mute engine | WOW | 11", snap.DialogueText);

        // 2. Legacy `lower`, `upper`, `len`, and `input` emit clear migration errors MUTE074 & MUTE075
        var legacyParsed = MuteParserAndLinter.ParseAndLint(
            """
            char user = "Anon"
            input user
            a = lower(user)
            b = upper(user)
            c = len(user)
            "{a}{b}{c}"
            """,
            "legacy.mscript");
        Assert.Contains(legacyParsed.Diagnostics, d => d.Code == "MUTE075" && d.Message.Contains("input_text"));
        Assert.Equal(3, legacyParsed.Diagnostics.Count(d => d.Code == "MUTE074"));

        // 3. `while` loop with `continue`, `switch`, and nested `break` (exiting the enclosing `while` loop!)
        var loopParsed = MuteParserAndLinter.ParseAndLint(
            """
            i = 0
            total = 0
            while i less_than 10 {
            	i += 1
            	if i equals 2 {
            		continue
            	}
            	switch i {
            		case 5: break
            		default: total += i
            	}
            }
            "i={i}, total={total}"
            """,
            "while_loop.mscript");
        Assert.Empty(loopParsed.Diagnostics);

        // Iterates i=1 (total=1), i=2 (continue), i=3 (total=4), i=4 (total=8), i=5 (break out of while!)
        var loopSnap = MuteStoryEvaluator.EvaluateAtCursor(loopParsed, cursorLine: 12, cursorColumn: 10);
        Assert.Equal("i=5, total=8", loopSnap.DialogueText);

        var player = new MuteLivePlayer();
        player.Start(loopParsed, 0, 0, restartFromBeginning: true);
        player.AdvanceOrSkip();
        Assert.Equal("i=5, total=8", player.CurrentStage.DialogueText);

        // 4. Infinite `while true` is safely capped at 64 iterations in Code Inspect and 8,192 steps in Play Live!
        var infParsed = MuteParserAndLinter.ParseAndLint(
            """
            spins = 0
            while true {
            	spins += 1
            }
            "Spins: {spins}"
            """,
            "infinite.mscript");
        var infInspect = MuteStoryEvaluator.EvaluateAtCursor(infParsed, cursorLine: 4, cursorColumn: 5);
        Assert.Equal("Spins: 64", infInspect.DialogueText);

        var infPlayer = new MuteLivePlayer();
        infPlayer.Start(infParsed, 0, 0, restartFromBeginning: true);
        Assert.True(infPlayer.HaltedByLoopLimit);
        Assert.True(infPlayer.IsFinished);

        // 5. `break` inside `switch` outside any `while` loop emits MUTE091
        var badBreak = MuteParserAndLinter.ParseAndLint(
            """
            x = "a"
            switch x {
            	case "a": break
            }
            """,
            "bad_break.mscript");
        Assert.Contains(badBreak.Diagnostics, d => d.Code == "MUTE091");

        // 6. Cross-file Diagnostics navigation opens offending unopened file at exact line/column
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_proj_diags_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);
        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.CreateNew(tempDir, "Project Diags Test");
            string brokenChapter = Path.Combine(proj.ScriptsDirectory, "chapter2.mscript");
            File.WriteAllText(brokenChapter, "// Header\njump \"missing_storyline_target\"\n");
            proj.RefreshAssetRegistry();

            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer();
            using var app = new MuteStudioApp(null, renderer, audio, proj, enableNativeDialogs: false, settings: settings);
            DiagnosticsPanel.ShowEntireProject = true;
            app.StepFrame();

            var crossDiag = Assert.Single(app.ProjectDiagnostics, d => d.Code == "MUTE082");
            app.ActivateDiagnostic(crossDiag);
            Assert.Equal("chapter2.mscript", app.ActiveTab?.FileName);
            Assert.Equal(1, app.ActiveTab?.CursorLine);
        }
        finally
        {
            DiagnosticsPanel.ShowEntireProject = false;
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AnimatedSprites_Gif_Apng_AndWebp_RegisterLintDecodeAndLoopCleanly()
    {
        // 1. Verify sample project's real `hamster_fat.gif` registers as `dev` expression `hamster_fat`,
        //    lints cleanly on `dev *expression.hamster_fat wait*`, and decodes all 120 looping frames!
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string sampleDir = Path.Combine(repoRoot, "samples", "MuteSampleProject");
        var sampleProj = MuteProject.LoadExisting(sampleDir);

        Assert.True(sampleProj.CharacterExpressions.TryGetValue("dev", out var devExprs));
        Assert.Contains("hamster_fat", devExprs);
        Assert.True(sampleProj.ResolvedAssetPaths.TryGetValue("sprite.dev.hamster_fat", out string? hamsterGifPath));
        Assert.EndsWith("hamster_fat.gif", hamsterGifPath!, StringComparison.OrdinalIgnoreCase);

        string introPath = Path.Combine(sampleProj.ScriptsDirectory, "introduction.mscript");
        var introScript = MuteParserAndLinter.ParseAndLint(File.ReadAllText(introPath), introPath, sampleProj);
        Assert.Empty(introScript.Diagnostics);

        Assert.True(MuteImageDecoder.TryDecodeImage(hamsterGifPath!, out var hamsterAnim));
        Assert.True(hamsterAnim.IsAnimated);
        Assert.Equal(294, hamsterAnim.Width);
        Assert.Equal(314, hamsterAnim.Height);
        Assert.Equal(120, hamsterAnim.Frames.Length);
        Assert.Equal(10010, hamsterAnim.TotalDurationMs);

        Assert.Equal(0, hamsterAnim.GetFrameIndexAt(0));
        Assert.Equal(1, hamsterAnim.GetFrameIndexAt(80));
        Assert.Equal(119, hamsterAnim.GetFrameIndexAt(10009));
        Assert.Equal(0, hamsterAnim.GetFrameIndexAt(10010)); // Seamless loop wrap-around!
        Assert.Equal(1, hamsterAnim.GetFrameIndexAt(10010 + 85));

        // Verify in-place mip chain update updates level 0 & downsampled mips cleanly
        var mipChain = MuteImageDecoder.BuildAlphaWeightedMipChain(hamsterAnim.Frames[0].Rgba, hamsterAnim.Width, hamsterAnim.Height);
        Assert.True(mipChain.Count >= 8);
        MuteImageDecoder.UpdateAlphaWeightedMipChainInPlace(hamsterAnim.Frames[60].Rgba, mipChain);
        Assert.Same(hamsterAnim.Frames[60].Rgba, mipChain[0].Rgba);

        // 2. Verify Animated PNG (.png with acTL + .apng) and Animated WebP (.webp) sprites decode & loop accurately
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_anim_fmt_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var proj = MuteProject.CreateNew(tempDir, "Animated Formats Test");
            string charDir = Path.Combine(proj.SpritesDirectory, "mina");
            Directory.CreateDirectory(charDir);

            string apngAsPngPath = Path.Combine(charDir, "blink.png");
            string apngExtPath = Path.Combine(charDir, "wink.apng");
            string staticPngPath = Path.Combine(charDir, "still.png");
            string animWebpPath = Path.Combine(charDir, "bounce.webp");

            // Create 3-frame animated PNG (saved both as .png and .apng): Red (120ms) -> Green (240ms) -> Blue (180ms)
            using (var apng = new Image<Rgba32>(8, 8, new Rgba32(255, 0, 0, 255)))
            {
                apng.Frames.RootFrame.Metadata.GetPngMetadata().FrameDelay = new Rational(12, 100);

                using var f1 = new Image<Rgba32>(8, 8, new Rgba32(0, 255, 0, 255));
                f1.Frames.RootFrame.Metadata.GetPngMetadata().FrameDelay = new Rational(24, 100);
                apng.Frames.AddFrame(f1.Frames.RootFrame);

                using var f2 = new Image<Rgba32>(8, 8, new Rgba32(0, 0, 255, 255));
                f2.Frames.RootFrame.Metadata.GetPngMetadata().FrameDelay = new Rational(18, 100);
                apng.Frames.AddFrame(f2.Frames.RootFrame);

                apng.SaveAsPng(apngAsPngPath);
                using var fsApng = File.Create(apngExtPath);
                apng.Save(fsApng, new PngEncoder());
            }

            // Static PNG must NOT report an acTL chunk
            using (var still = new Image<Rgba32>(8, 8, new Rgba32(200, 200, 200, 255)))
            {
                still.SaveAsPng(staticPngPath);
            }

            // Create 3-frame animated WebP (lossless RGBA): Red (150ms) -> Green (250ms) -> Blue (200ms)
            using (var webp = new Image<Rgba32>(8, 8, new Rgba32(255, 0, 0, 255)))
            {
                webp.Frames.RootFrame.Metadata.GetWebpMetadata().FrameDelay = 150;

                using var w1 = new Image<Rgba32>(8, 8, new Rgba32(0, 255, 0, 255));
                w1.Frames.RootFrame.Metadata.GetWebpMetadata().FrameDelay = 250;
                webp.Frames.AddFrame(w1.Frames.RootFrame);

                using var w2 = new Image<Rgba32>(8, 8, new Rgba32(0, 0, 255, 255));
                w2.Frames.RootFrame.Metadata.GetWebpMetadata().FrameDelay = 200;
                webp.Frames.AddFrame(w2.Frames.RootFrame);

                webp.SaveAsWebp(animWebpPath, new WebpEncoder { FileFormat = WebpFileFormatType.Lossless });
            }

            proj.RefreshAssetRegistry();
            Assert.True(proj.CharacterExpressions.TryGetValue("mina", out var minaExprs));
            Assert.Contains("blink", minaExprs);
            Assert.Contains("wink", minaExprs);
            Assert.Contains("still", minaExprs);
            Assert.Contains("bounce", minaExprs);

            Assert.True(MuteImageDecoder.TryDecodeImage(staticPngPath, out var decodedStaticPng));
            Assert.False(decodedStaticPng.IsAnimated);
            Assert.Single(decodedStaticPng.Frames);

            Assert.True(MuteImageDecoder.TryDecodeImage(apngAsPngPath, out var decodedApng));
            Assert.True(decodedApng.IsAnimated, $"LastDecodeError={MuteImageDecoder.LastDecodeError}, Frames={decodedApng.Frames.Length}");
            Assert.Equal(3, decodedApng.Frames.Length);
            Assert.Equal(540, decodedApng.TotalDurationMs);
            Assert.Equal(255, decodedApng.Frames[0].Rgba[0]); // Frame 0 Red
            Assert.Equal(255, decodedApng.Frames[1].Rgba[1]); // Frame 1 Green
            Assert.Equal(255, decodedApng.Frames[2].Rgba[2]); // Frame 2 Blue
            Assert.Equal(0, decodedApng.GetFrameIndexAt(540)); // Loops back to Frame 0

            Assert.True(MuteImageDecoder.TryDecodeImage(apngExtPath, out var decodedApngExt));
            Assert.True(decodedApngExt.IsAnimated);
            Assert.Equal(3, decodedApngExt.Frames.Length);

            Assert.True(MuteImageDecoder.TryDecodeImage(animWebpPath, out var decodedWebp));
            Assert.True(decodedWebp.IsAnimated);
            Assert.Equal(3, decodedWebp.Frames.Length);
            Assert.Equal(600, decodedWebp.TotalDurationMs);
            Assert.Equal(0, decodedWebp.GetFrameIndexAt(149));
            Assert.Equal(1, decodedWebp.GetFrameIndexAt(150));
            Assert.Equal(2, decodedWebp.GetFrameIndexAt(400));
            Assert.Equal(0, decodedWebp.GetFrameIndexAt(600)); // Loops back to Frame 0
            Assert.Equal(255, decodedWebp.Frames[1].Rgba[1]); // Frame 1 Green
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void MuteIgnore_DirectoryNegation_AndEscapedTrailingSpace_ValidateAndFormatWithoutFalsePositives()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_ignore_edges_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var proj = MuteProject.CreateNew(tempDir, "MuteIgnore Edge Cases");
            proj.RefreshAssetRegistry();

            // 1. Directory negation `!assets/sprites/` and escaped trailing space `folder\ ` produce ZERO diagnostics!
            string ignorePath = proj.MuteIgnoreFilePath;
            string[] cleanLines =
            [
                "# Un-ignore sprites directory and ignore literal trailing-space folder",
                "assets/*",
                "!assets/sprites/",
                @"folder\ "
            ];

            var cleanParsed = MuteConfigValidator.ParseAndValidateMuteIgnore(cleanLines, ignorePath, proj);
            Assert.Empty(cleanParsed.Diagnostics);

            // Formatting preserves `\ ` intact while keeping rules clean
            var formattedClean = MuteConfigValidator.FormatMuteIgnoreLines(cleanLines);
            Assert.Contains(@"folder\ ", formattedClean);

            var filter = MuteIgnoreFilter.FromLines(formattedClean);
            Assert.True(filter.IsIgnored("folder /secret.png", isDirectory: false));
            Assert.False(filter.IsIgnored("assets/sprites", isDirectory: true));

            // 2. Unescaped trailing space, extra spaces after `\ `, dangling `\`, and dead directory negation emit expected warnings
            string[] warnLines =
            [
                "unescaped_space ",
                @"escaped_plus_extra\   ",
                @"dangling_slash\",
                "!nonexistent_dir/"
            ];

            var warnParsed = MuteConfigValidator.ParseAndValidateMuteIgnore(warnLines, ignorePath, proj);
            Assert.Equal(3, warnParsed.Diagnostics.Count(d => d.Code == "IGN001"));
            Assert.Contains(warnParsed.Diagnostics, d => d.Code == "IGN002" && d.Line == 3);

            var formattedWarn = MuteConfigValidator.FormatMuteIgnoreLines(warnLines);
            Assert.Equal("unescaped_space", formattedWarn[0]);
            Assert.Equal(@"escaped_plus_extra\ ", formattedWarn[1]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void CrossFileSymbolConflicts_DuplicateStorylineMute081_AndGlobalCollisionsMute084_PlusIncrementalIndexCaching()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_cross_conflicts_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var proj = MuteProject.CreateNew(tempDir, "Cross File Conflicts");
            string mainPath = Path.Combine(proj.ScriptsDirectory, "main.mscript");
            string secondPath = Path.Combine(proj.ScriptsDirectory, "second.mscript");

            // Also drop an asset with spaces in its stem so we verify LintEntireProject emits MUTE061 only ONCE
            File.WriteAllBytes(Path.Combine(proj.BackgroundsDirectory, "bad name.png"), [1, 2, 3]);

            File.WriteAllText(
                mainPath,
                """
                global char hero = "Hero"
                global score = 10

                storyline "shared_scene" {
                	hero "From main: {score}"
                }
                """);

            File.WriteAllText(
                secondPath,
                """
                global hero = "Impostor variable colliding with global char"
                global score = 99

                storyline "shared_scene" {
                	"Duplicate storyline across files!"
                }
                """);

            proj.RefreshAssetRegistry();

            var index1 = MuteProjectScriptIndex.Build(proj);
            var diags1 = index1.LintEntireProject();

            // Duplicate storyline across files -> MUTE081
            Assert.Single(diags1, d => d.Code == "MUTE081" && d.Message.Contains("shared_scene"));

            // Global variable colliding with global char + duplicate global variable -> two MUTE084 errors
            Assert.Equal(2, diags1.Count(d => d.Code == "MUTE084"));

            // Invalid asset filename `bad name.png` reported once across entire project (not duplicated per script!)
            Assert.Single(diags1, d => d.Code == "MUTE061");

            // Simulate editor typing in `main.mscript` while `second.mscript` stays closed on disk, reusing `index1`
            var openOverrides = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
            {
                [mainPath] =
                [
                    "global char hero = \"Hero\"",
                    "global score = 10",
                    "",
                    "storyline \"shared_scene\" {",
                    "\thero \"Edited live in open tab: {score}\"",
                    "}"
                ]
            };

            var index2 = MuteProjectScriptIndex.Build(proj, openOverrides, previousIndex: index1);
            // Parse open tab with includeAssetDiagnostics: true (just like ReparseTabCore in Studio) BEFORE LintEntireProject()
            var openParsed = index2.ParseAndLintScript(openOverrides[mainPath], mainPath, includeAssetDiagnostics: true);
            Assert.Single(openParsed.Diagnostics, d => d.Code == "MUTE061");

            var diags2 = index2.LintEntireProject();
            Assert.Single(diags2, d => d.Code == "MUTE081");
            Assert.Equal(2, diags2.Count(d => d.Code == "MUTE084"));
            Assert.Single(diags2, d => d.Code == "MUTE061"); // Still emitted exactly once!
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void MuteLivePlayer_AllChoicesDisabledFallback_EntryStorylineStart_AndUnresolvedJumpStorylineDiagnostic()
    {
        // 1. All-choices-disabled `input_choice` assigns "" and advances directly into `switch { default: ... }` without soft-locking
        var disabledChoicesScript = MuteParser.Parse(
            """
            has_sword = false
            has_magic = false

            storyline "intro" {
            	input_choice action [
            		"slash": "Swing sword" if has_sword,
            		"cast": "Cast spell" if has_magic
            	]

            	switch action {
            		case "slash": "Swung sword!"
            		case "cast": "Cast spell!"
            		default: "Fallback taken (action='{action}')"
            	}
            }

            storyline "act_two" {
            	"Entered Act Two directly!"
            	jump "nonexistent_storyline"
            }
            """,
            "choices_fallback.mscript");

        var player = new MuteLivePlayer();
        player.StartFromBeginning(disabledChoicesScript);
        Assert.False(player.WaitingForChoiceInput);
        player.AdvanceOrSkip(); // Finish typewriter on fallback beat
        Assert.Equal("Fallback taken (action='')", player.CurrentStage.DialogueText);
        Assert.Null(player.UnresolvedJumpStoryline);

        // 2. Calling Start(..., entryStoryline: "act_two") without explicitly passing restartFromBeginning: true still enters "act_two"!
        player.Start(disabledChoicesScript, startLine: 0, startCol: 0, entryStoryline: "act_two");
        player.AdvanceOrSkip(); // Finish typewriter on "Entered Act Two directly!"
        Assert.Equal("Entered Act Two directly!", player.CurrentStage.DialogueText);
        Assert.False(player.IsFinished);

        // 3. Advancing onto `jump "nonexistent_storyline"` halts cleanly AND populates UnresolvedJumpStoryline
        player.AdvanceOrSkip();
        Assert.True(player.IsFinished);
        Assert.Equal("nonexistent_storyline", player.UnresolvedJumpStoryline);

        player.Stop();
        Assert.Null(player.UnresolvedJumpStoryline);
    }

    [Fact]
    public void MuteConfigValidator_MalformedJsonPreservation_RootArrayCfg002_AndPropertyTypeErrorsCfg004()
    {
        const string jsonPath = "project.mute.json";

        // 1. Empty JSON -> CFG001
        var emptyParsed = MuteConfigValidator.ParseAndValidateProjectJson([""], jsonPath);
        Assert.Contains(emptyParsed.Diagnostics, d => d.Code == "CFG001");

        // 2. Malformed JSON -> CFG001, and FormatProjectJsonLines returns succeeded == false while preserving original lines verbatim
        string[] malformedLines =
        [
            "{",
            "  \"title\": \"Broken JSON\",",
            "  \"baseWidth\": 1280,"
        ];
        var malformedParsed = MuteConfigValidator.ParseAndValidateProjectJson(malformedLines, jsonPath);
        Assert.Contains(malformedParsed.Diagnostics, d => d.Code == "CFG001");

        var formattedMalformed = MuteConfigValidator.FormatProjectJsonLines(malformedLines, out bool formatSucceeded);
        Assert.False(formatSucceeded);
        Assert.Equal(malformedLines, formattedMalformed);

        // 3. Root JSON array -> CFG002
        var rootArrayParsed = MuteConfigValidator.ParseAndValidateProjectJson(["[\"not\", \"an\", \"object\"]"], jsonPath);
        Assert.Single(rootArrayParsed.Diagnostics, d => d.Code == "CFG002");

        // 4. Wrong property value types -> CFG004 on each invalid property
        string[] wrongTypesLines =
        [
            "{",
            "  \"title\": 123,",
            "  \"author\": false,",
            "  \"baseWidth\": \"wide\",",
            "  \"baseHeight\": 720.5,",
            "  \"entryScript\": 999,",
            "  \"entryStoryline\": [],",
            "  \"archivePassphrase\": 42",
            "}"
        ];
        var wrongTypesParsed = MuteConfigValidator.ParseAndValidateProjectJson(wrongTypesLines, jsonPath);
        Assert.Equal(7, wrongTypesParsed.Diagnostics.Count(d => d.Code == "CFG004"));
    }
}

internal static class MuteStudioAppTestExtensions
{
    public static void SyncAndStepForTest(this MuteStudioApp app)
    {
        app.StepFrame();
        app.StepFrame();
    }
}
