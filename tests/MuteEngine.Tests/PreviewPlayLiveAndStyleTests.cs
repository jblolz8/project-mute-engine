using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Studio.Assets;
using MuteEngine.Runtime.Audio;
using MuteEngine.Studio.Editor;
using MuteEngine.Studio.Editor.Panels;
using MuteEngine.Studio.Settings;

namespace MuteEngine.Tests;

[Collection("HeadlessImGui")]
public sealed class PreviewPlayLiveAndStyleTests
{
    [Fact]
    public void ScriptExtension_IsMscript_AndCreatesDefaultEntryScriptCleanly()
    {
        Assert.Equal(".mscript", MuteAssetTypes.ScriptExtension);
        Assert.True(MuteAssetTypes.IsScriptFile("chapter_01.mscript"));
        Assert.False(MuteAssetTypes.IsScriptFile("chapter_01.mute"));

        string tempDir = Path.Combine(Path.GetTempPath(), "mute_mscript_new_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var proj = MuteProject.CreateNew(tempDir, "New Project Test");
            Assert.Equal("scripts/main.mscript", proj.Settings.EntryScript);
            Assert.True(File.Exists(Path.Combine(proj.ScriptsDirectory, "main.mscript")));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void DialogueLengthLinter_IgnoresInlinePauseAndStopTags_WarnsAbove180Chars_SameLineAccumulation_AndAbove3Rows()
    {
        // 1. 175 visible characters + heavy /p=1000 and /s tags (raw length > 220, visible = 175 <= 180, 3 rows) -> NO warning!
        string seg60 = new string('a', 55);
        string underLimitWithTags = $"char mina = \"Mina\"\nmina \"{seg60}/p=1000 {seg60}/s {seg60}\"";
        var okParsed = MuteParserAndLinter.ParseAndLint(underLimitWithTags, "ok.mscript");
        Assert.DoesNotContain(okParsed.Diagnostics, d => d.Code == "MUTE053");

        // 2. Single string with 190 visible characters -> triggers MUTE053 warning!
        string overCharsScript = $"char mina = \"Mina\"\nmina \"{string.Join(" ", Enumerable.Repeat("word_token", 20))}\"";
        var overCharsParsed = MuteParserAndLinter.ParseAndLint(overCharsScript, "over_chars.mscript");
        Assert.Contains(overCharsParsed.Diagnostics, d => d.Code == "MUTE053" && d.Severity == MuteDiagnosticSeverity.Warning && d.Line == 1);

        // 3. Same-line multi-beat box continuation exceeding 180 combined visible characters -> triggers MUTE053 on second beat!
        string partA = string.Join(" ", Enumerable.Repeat("alpha", 17)); // 101 chars
        string partB = string.Join(" ", Enumerable.Repeat("bravo", 17)); // 101 chars -> combined 203 chars in 1 box
        string multiBeatLine = $"char mina = \"Mina\"\nmina *expression.annoyed* \"{partA}\" *expression.smirk* \"{partB}\"";
        var multiBeatParsed = MuteParserAndLinter.ParseAndLint(multiBeatLine, "multibeat.mscript");
        Assert.Contains(multiBeatParsed.Diagnostics, d => d.Code == "MUTE053" && d.Line == 1);

        // 4. Short text (< 40 chars) with 4 explicit \n rows -> triggers MUTE053 3-row overflow warning!
        const string fourRowScript = "char mina = \"Mina\"\nmina \"Row one.\\nRow two.\\nRow three.\\nRow four.\"";
        var fourRowParsed = MuteParserAndLinter.ParseAndLint(fourRowScript, "four_rows.mscript");
        Assert.Contains(fourRowParsed.Diagnostics, d => d.Code == "MUTE053" && d.Line == 1);
    }

    [Fact]
    public void StagePauseAndWaitDirectives_LintAutocompleteAndControlAutoContinueVsWaitInLivePlayer()
    {
        const string validScript =
            """
            char mina = "Mina"
            *bg.classroom sfx.chair*
            mina "Auto-continued after pure stage!"
            *bg.classroom pause.1.5*
            mina "After timed stage pause!"
            *clear bg.classroom wait*
            mina "After explicit stage wait!"
            """;

        var parsed = MuteParserAndLinter.ParseAndLint(validScript, "stage_flow.mscript");
        Assert.Empty(parsed.Diagnostics);

        // Invalid pause target reports MUTE054
        var invalidPause = MuteParserAndLinter.ParseAndLint("*pause.invalid*", "bad_pause.mscript");
        Assert.Contains(invalidPause.Diagnostics, d => d.Code == "MUTE054" && d.Severity == MuteDiagnosticSeverity.Error);

        // Autocomplete suggests pause. and wait inside *...*, and durations after *pause.
        var catItems = MuteCompletionProvider.GetCompletions(parsed, ["*pa"], 0, 3);
        Assert.Contains(catItems, c => c.Label == "pause.");
        var durItems = MuteCompletionProvider.GetCompletions(parsed, ["*pause."], 0, 7);
        Assert.Contains(durItems, c => c.Label == "1.5");

        // LivePlayer verification:
        // 1. Line 1 (*bg.classroom sfx.chair*) has no pause/wait -> auto-continues immediately onto Line 2 while preserving sfx.chair!
        var player = new MuteLivePlayer { CharsPerSecond = 100.0 };
        player.Start(parsed, startLine: 0);

        Assert.Equal(2, player.CurrentLine);
        Assert.Equal("classroom", player.CurrentStage.ActiveBackground);
        Assert.Equal("chair", player.ConsumePendingSfx());
        Assert.True(player.IsTypewriting);

        // Finish typing Line 2 and click to advance onto Line 3 (*bg.classroom pause.1.5*)
        player.Update(2.0);
        Assert.True(player.WaitingForBeatClick);
        player.AdvanceOrSkip();

        // Now on Line 3 (*bg.classroom pause.1.5*): holds for 1.5s, then auto-continues to Line 4!
        Assert.Equal(3, player.CurrentLine);
        Assert.True(player.IsInStagePause);

        player.Update(1.0);
        Assert.Equal(3, player.CurrentLine);
        Assert.True(player.IsInStagePause);

        player.Update(0.6); // crosses 1.5s -> auto-advances into Line 4!
        Assert.Equal(4, player.CurrentLine);

        // Skip typing Line 4 and advance onto Line 5 (*clear bg.classroom wait*)
        player.AdvanceOrSkip(); // finishes typewriter on Line 4
        Assert.True(player.WaitingForBeatClick);
        player.AdvanceOrSkip(); // enters Line 5 (*clear bg.classroom wait*)

        Assert.Equal(5, player.CurrentLine);
        Assert.Equal(string.Empty, player.CurrentStage.DialogueText);
        Assert.True(player.WaitingForBeatClick);

        // Passing 10 seconds does NOT auto-advance past *wait*
        player.Update(10.0);
        Assert.Equal(5, player.CurrentLine);
        Assert.True(player.WaitingForBeatClick);

        // Clicking advances from *wait* onto Line 6!
        player.AdvanceOrSkip();
        Assert.Equal(6, player.CurrentLine);
    }

    [Fact]
    public void LivePlayer_Typewriter_InlinePause_InlineStop_SkipToStop_AndFastForwardSkip_WorkAccurately()
    {
        const string script =
            """
            char mina = "Mina"
            *bg.classroom transition.dissolve*
            mina "Wait./p=500 Are you listening?/s ANSWER ME!"
            mina "Good."
            """;

        var parsed = MuteParserAndLinter.ParseAndLint(script, "typewriter.mscript");
        Assert.Empty(parsed.Diagnostics);

        var player = new MuteLivePlayer { CharsPerSecond = 20.0 };
        player.Start(parsed, startLine: 1);

        // Starts on Line 1 (*bg.classroom transition.dissolve* = 0.45s transition)
        Assert.Equal(1, player.CurrentLine);
        Assert.True(player.IsInTransition);
        Assert.Equal("dissolve", player.ActiveTransitionKind);

        // Clicking during pure-stage dissolve skips the transition and auto-flows straight into Line 2!
        player.AdvanceOrSkip();
        Assert.Equal(2, player.CurrentLine);
        Assert.True(player.IsTypewriting);

        // Type first 3 chars of "Wait." (3 / 20s = 0.15s)
        player.Update(0.16);
        Assert.Equal("Wai", player.CurrentStage.DialogueText);

        // Finish "Wait." (remaining ~2 chars = 0.10s) -> enters /p=500ms inline pause!
        player.Update(0.15);
        Assert.Equal("Wait.", player.CurrentStage.DialogueText);
        Assert.True(player.IsInInlinePause);

        // Clicking mid-animation BEFORE '/s' skips ONLY up to '/s', stopping at "Wait. Are you listening?"!
        player.AdvanceOrSkip();
        Assert.Equal("Wait. Are you listening?", player.CurrentStage.DialogueText);
        Assert.True(player.WaitingForInlineStopClick);
        Assert.False(player.WaitingForBeatClick);

        // Next click resumes typing after '/s' (" ANSWER ME!")
        player.AdvanceOrSkip();
        Assert.True(player.IsTypewriting);

        // Next click finishes " ANSWER ME!" and lands on WaitingForBeatClick
        player.AdvanceOrSkip();
        Assert.Equal("Wait. Are you listening? ANSWER ME!", player.CurrentStage.DialogueText);
        Assert.True(player.WaitingForBeatClick);

        // Fast-forward skip (`isSkipping: true`) advances through remaining beats to EOF cleanly
        player.Update(0.5, isSkipping: true);
        Assert.True(player.IsFinished);
        Assert.Equal("Good.", player.CurrentStage.DialogueText);
    }

    [Fact]
    public void StudioIntegration_HoverAudioSlider_PreviewClickPlayLive_EditorClickInspect_AndFullscreenEsc_WorkCleanly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_studio_live_ui_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            double fakeClock = 10.0;
            var proj = MuteProject.LoadOrCreate(tempDir);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(proj);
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

            app.ClockSeconds = () => fakeClock;

            // Warmup layout frames
            app.StepFrame();
            fakeClock += 0.016;
            app.StepFrame();

            Assert.False(app.IsPlayLive);
            Assert.False(app.IsFullscreen);
            Assert.False(app.StagePreview.IsAudioSliderOpen);

            // 1. Hover over the Audio button -> Audio Volume Slider opens automatically!
            io.MousePos = app.StagePreview.LastAudioButtonCenter;
            fakeClock += 0.016;
            app.StepFrame();
            Assert.True(app.StagePreview.IsAudioSliderOpen);

            // Move mouse far away and advance past hover grace deadline -> Audio Slider closes cleanly!
            io.MousePos = new float2(20, 20);
            fakeClock += 0.50;
            app.StepFrame();
            Assert.False(app.StagePreview.IsAudioSliderOpen);

            // Verify Volume + Mute persistence
            audio.Volume = 0.42f;
            audio.IsMuted = true;
            settings.AudioVolume = audio.Volume;
            settings.AudioMuted = audio.IsMuted;
            settings.SaveUserSettings();

            var reloadedSettings = MuteStudioSettings.Load(tempDir);
            Assert.Equal(0.42f, reloadedSettings.AudioVolume, 2);
            Assert.True(reloadedSettings.AudioMuted);

            // 2. Click on the Preview Stage Canvas while in Code Inspect -> automatically enters Play Live!
            var tab = app.ActiveTab!;
            tab.CursorLine = 8; // "The rain hasn't stopped since morning."
            tab.CursorCol = 0;
            fakeClock += 0.016;
            app.StepFrame();

            float2 stageCenter = (app.StagePreview.LastStageMin + app.StagePreview.LastStageMax) * 0.5f;
            io.MousePos = stageCenter;
            io.MouseDown[0] = true;
            fakeClock += 0.016;
            app.StepFrame();
            io.MouseDown[0] = false;
            fakeClock += 0.016;
            app.StepFrame();

            Assert.True(app.IsPlayLive);
            Assert.Equal(8, app.LivePlayer.CurrentLine);

            // Advance Play Live via Space key:
            // Space 1 finishes typing line 8; Space 2 advances to line 9 and syncs editor CursorLine!
            app.EnqueueKey(GlfwKey.Space);
            fakeClock += 0.016;
            app.StepFrame();
            Assert.True(app.LivePlayer.WaitingForBeatClick);

            app.EnqueueKey(GlfwKey.Space);
            fakeClock += 0.016;
            app.StepFrame();
            Assert.Equal(9, app.LivePlayer.CurrentLine);
            Assert.Equal(9, tab.CursorLine);

            // 3. Click inside the Script Editor (Right Panel) -> automatically switches back to Code Inspect!
            io.MousePos = app.ScriptEditor.LastCaretScreenPos + new float2(30.0f, 4.0f);
            io.MouseDown[0] = true;
            fakeClock += 0.016;
            app.StepFrame();
            io.MouseDown[0] = false;
            fakeClock += 0.016;
            app.StepFrame();

            Assert.False(app.IsPlayLive);

            // 4. Enter Fullscreen -> automatically starts Play Live in Fullscreen, and Esc exits to Code Inspect!
            app.EnterFullscreenPlayLive();
            fakeClock += 0.016;
            app.StepFrame();

            Assert.True(app.IsFullscreen);
            Assert.True(app.IsPlayLive);

            app.EnqueueKey(GlfwKey.Escape);
            fakeClock += 0.016;
            app.StepFrame();

            Assert.False(app.IsFullscreen);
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
    public void PreviewDebugResolution_DefaultsTo720pAndFit_RendersOffscreenAtExactTargetPixels_TogglesOneToOne_AndPreservesResolutionInFullscreen()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_preview_res_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.LoadOrCreate(tempDir);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(proj);
            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(2560, 1440) };
            using var app = new MuteStudioApp(
                window: null,
                renderer: renderer,
                audio: audio,
                initialProject: proj,
                enableNativeDialogs: false,
                settings: settings);

            // 1. Project Base defaults to 720p (1280x720) and Studio Preview defaults to 720p + Fit to Panel!
            Assert.Equal(1280, proj.Settings.BaseWidth);
            Assert.Equal(720, proj.Settings.BaseHeight);
            Assert.Equal(MutePreviewResolution.P720, app.Settings.PreviewResolution);
            Assert.Equal(MutePreviewScaleMode.Fit, app.Settings.PreviewScaleMode);

            app.StepFrame();
            app.StepFrame();

            Assert.Equal(new int2(1280, 720), renderer.LastOffscreenStageSize);
            Assert.Equal(new int2(1280, 720), app.StagePreview.LastStageRenderSize);
            float2 fitDisplaySizeAt720 = app.StagePreview.LastStageMax - app.StagePreview.LastStageMin;
            Assert.True(fitDisplaySizeAt720.Y > 600.0f);
            Assert.Equal(16.0f / 9.0f, fitDisplaySizeAt720.X / fitDisplaySizeAt720.Y, 2);

            // 2. In Fit to Panel mode, switching between 360p / 480p / 1080p changes the TRUE offscreen render target
            //    while keeping the displayed viewport size steady so resolutions can be directly compared!
            app.SetPreviewResolution(MutePreviewResolution.P360);
            app.StepFrame();

            Assert.Equal(new int2(640, 360), renderer.LastOffscreenStageSize);
            float2 fitDisplaySizeAt360 = app.StagePreview.LastStageMax - app.StagePreview.LastStageMin;
            Assert.Equal(fitDisplaySizeAt720.X, fitDisplaySizeAt360.X, 1);
            Assert.Equal(fitDisplaySizeAt720.Y, fitDisplaySizeAt360.Y, 1);

            app.SetPreviewResolution(MutePreviewResolution.P1080);
            app.StepFrame();
            Assert.Equal(new int2(1920, 1080), renderer.LastOffscreenStageSize);
            float2 fitDisplaySizeAt1080 = app.StagePreview.LastStageMax - app.StagePreview.LastStageMin;
            Assert.Equal(fitDisplaySizeAt720.X, fitDisplaySizeAt1080.X, 1);
            Assert.Equal(fitDisplaySizeAt720.Y, fitDisplaySizeAt1080.Y, 1);

            // 3. Click the "Fit" -> "1:1" header button to switch to 1:1 Pixel Size mode & verify persistence!
            app.SetPreviewResolution(MutePreviewResolution.P360);
            app.StepFrame();

            io.MousePos = app.StagePreview.LastScaleModeButtonCenter;
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();

            Assert.Equal(MutePreviewScaleMode.OneToOne, app.Settings.PreviewScaleMode);
            var reloadedAfterOneToOne = MuteStudioSettings.Load(tempDir);
            Assert.Equal(MutePreviewScaleMode.OneToOne, reloadedAfterOneToOne.PreviewScaleMode);
            Assert.Equal(MutePreviewResolution.P360, reloadedAfterOneToOne.PreviewResolution);

            // At 360p in 1:1 mode inside a roomy 2560x1440 workspace: exact 640x360 display, no scrollbars
            float2 oneToOne360 = app.StagePreview.LastStageMax - app.StagePreview.LastStageMin;
            Assert.Equal(640.0f, oneToOne360.X, 1);
            Assert.Equal(360.0f, oneToOne360.Y, 1);
            Assert.False(app.StagePreview.LastOneToOneHasScrollbars);

            // Switch to 480p in 1:1 mode -> exact 854x480 render target & 854x480 display rect!
            app.SetPreviewResolution(MutePreviewResolution.P480);
            app.StepFrame();
            Assert.Equal(new int2(854, 480), renderer.LastOffscreenStageSize);
            float2 oneToOne480 = app.StagePreview.LastStageMax - app.StagePreview.LastStageMin;
            Assert.Equal(854.0f, oneToOne480.X, 1);
            Assert.Equal(480.0f, oneToOne480.Y, 1);

            // Switch to 1080p in 1:1 mode inside a compact 1440x840 workspace -> exact 1920x1080 stage with scrollbars!
            renderer.FramebufferSize = new int2(1440, 840);
            app.SetPreviewResolution(MutePreviewResolution.P1080);
            app.StepFrame();
            app.StepFrame();
            Assert.Equal(new int2(1920, 1080), renderer.LastOffscreenStageSize);
            float2 oneToOne1080 = app.StagePreview.LastStageMax - app.StagePreview.LastStageMin;
            Assert.Equal(1920.0f, oneToOne1080.X, 1);
            Assert.Equal(1080.0f, oneToOne1080.Y, 1);
            Assert.True(app.StagePreview.LastOneToOneHasScrollbars);

            // Click "1:1" -> switches back to "Fit"
            io.MousePos = app.StagePreview.LastScaleModeButtonCenter;
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();
            Assert.Equal(MutePreviewScaleMode.Fit, app.Settings.PreviewScaleMode);

            // 4. Custom Project Base (e.g. 960x720 4:3) works cleanly with both ProjectBase and 360p (480x360)
            proj.Settings.BaseWidth = 960;
            proj.Settings.BaseHeight = 720;
            app.SetPreviewResolution(MutePreviewResolution.ProjectBase);
            app.StepFrame();
            Assert.Equal(new int2(960, 720), renderer.LastOffscreenStageSize);

            app.SetPreviewResolution(MutePreviewResolution.P360);
            app.StepFrame();
            Assert.Equal(new int2(480, 360), renderer.LastOffscreenStageSize);

            proj.Settings.BaseWidth = 1280;
            proj.Settings.BaseHeight = 720;
            app.StepFrame();

            // 5. Clicking the Debug Resolution icon button (icon_screen.webp) opens the resolution dropdown popup
            io.MousePos = app.StagePreview.LastResolutionButtonCenter;
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();

            Assert.True(app.StagePreview.IsResolutionPopupOpen);

            // Close popup cleanly by clicking outside it
            io.MousePos = new float2(10.0f, 10.0f);
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();
            Assert.False(app.StagePreview.IsResolutionPopupOpen);

            // 6. While on 360p, entering Fullscreen on a 1920x1200 (16:10) display renders offscreen at 640x360
            //    and smoothly upscales to 1920x1080 with 60px top/bottom black bars!
            renderer.FramebufferSize = new int2(1920, 1200);
            app.SetPreviewResolution(MutePreviewResolution.P360);
            app.EnterFullscreenPlayLive();
            app.StepFrame();

            Assert.True(app.IsFullscreen);
            Assert.True(app.IsPlayLive);
            Assert.Equal(new int2(640, 360), renderer.LastOffscreenStageSize);
            float2 fullStageMin = app.StagePreview.LastStageMin;
            float2 fullStageMax = app.StagePreview.LastStageMax;
            Assert.Equal(0.0f, fullStageMin.X, 1);
            Assert.Equal(60.0f, fullStageMin.Y, 1);
            Assert.Equal(1920.0f, fullStageMax.X - fullStageMin.X, 1);
            Assert.Equal(1080.0f, fullStageMax.Y - fullStageMin.Y, 1);

            // Exiting Fullscreen via Esc restores docked Fit to Panel viewport in Code Inspect while keeping 360p render target!
            app.EnqueueKey(GlfwKey.Escape);
            app.StepFrame();
            app.StepFrame();

            Assert.False(app.IsFullscreen);
            Assert.False(app.IsPlayLive);
            Assert.Equal(new int2(640, 360), renderer.LastOffscreenStageSize);

            // 7. Ctrl+Tab while in Play Live cleanly exits Play Live and switches tabs without corrupting target tab's cursor!
            string tab2Path = Path.Combine(proj.ScriptsDirectory, "chapter_2.mscript");
            File.WriteAllText(tab2Path, "char mina = \"Mina\"\nmina \"Line one.\"\nmina \"Line two.\"\n");
            app.OpenOrFocusScriptTab(tab2Path);
            app.ActiveTab!.CursorLine = 1;
            app.OpenOrFocusScriptTab(Path.Combine(proj.ScriptsDirectory, "main.mscript"));
            app.ActiveTab!.CursorLine = 10;

            app.StartPlayLive();
            Assert.True(app.IsPlayLive);

            app.EnqueueKey(GlfwKey.Tab, GlfwModifier.Control);
            app.StepFrame();

            Assert.False(app.IsPlayLive);
            Assert.Equal("chapter_2.mscript", app.ActiveTab!.FileName);
            Assert.Equal(1, app.ActiveTab!.CursorLine);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AlphaWeightedMipChain_DownsamplesTo1x1_AndPreventsTransparentBlackFringingOnSprites()
    {
        // 2x2 texel block: 1 opaque bright coral pixel (240, 180, 160, 255) + 3 transparent black pixels (0, 0, 0, 0)
        byte[] baseRgba =
        [
            240, 180, 160, 255,
              0,   0,   0,   0,
              0,   0,   0,   0,
              0,   0,   0,   0
        ];

        var mips = MuteEngine.Runtime.Rendering.MuteImageDecoder.BuildAlphaWeightedMipChain(baseRgba, 2, 2);
        Assert.Equal(2, mips.Count);
        Assert.Equal(1, mips[1].Width);
        Assert.Equal(1, mips[1].Height);

        // Alpha-weighted RGB preserves (240, 180, 160) instead of bleeding black to (60, 45, 40)!
        Assert.Equal((byte)240, mips[1].Rgba[0]);
        Assert.Equal((byte)180, mips[1].Rgba[1]);
        Assert.Equal((byte)160, mips[1].Rgba[2]);
        Assert.Equal((byte)64, mips[1].Rgba[3]);
    }

    [Fact]
    public void LivePlayer_StartMidLineOnSecondBeat_PreservesFirstBeatPrefixAndExpressionWithoutRetyping()
    {
        const string script =
            """
            char mina = "Mina"
            mina *expression.neutral* "Part 1." *expression.smirk* "Part 2."
            """;

        var parsed = MuteParserAndLinter.ParseAndLint(script, "midline_start.mscript");
        Assert.Equal(2, parsed.Beats.Count);

        var player = new MuteLivePlayer { CharsPerSecond = 20.0 };
        int secondBeatCol = parsed.Beats[1].StartCol + 2;
        player.Start(parsed, startLine: 1, startCol: secondBeatCol);

        Assert.Equal(1, player.CurrentBeatIndex);
        Assert.Equal("smirk", player.CurrentStage.Sprites["mina"].Expression);
        Assert.Equal("Part 1.", player.CurrentStage.DialogueText);
        Assert.True(player.IsTypewriting);

        // Completing the typewriter appends " Part 2." cleanly onto the preserved "Part 1." prefix
        player.Update(2.0);
        Assert.Equal("Part 1. Part 2.", player.CurrentStage.DialogueText);
        Assert.True(player.WaitingForBeatClick);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.5)]
    [InlineData(double.NaN)]
    public void LivePlayer_SkipModeWithInvalidInterval_TerminatesCleanlyWithoutInfiniteLoop(double badInterval)
    {
        var lines = new List<string> { "char mina = \"Mina\"" };
        for (int i = 0; i < 80; i++)
        {
            lines.Add($"mina \"Beat {i}\"");
        }

        var parsed = MuteParserAndLinter.ParseAndLint(string.Join("\n", lines), "skip_safety.mscript");
        var player = new MuteLivePlayer { SkipBeatIntervalSeconds = badInterval };
        player.Start(parsed, startLine: 1);

        // Must enforce floor interval & iteration cap without hanging
        player.Update(deltaTimeSeconds: 0.50, isSkipping: true);
        Assert.True(player.CurrentBeatIndex > 1);
    }

    [Fact]
    public void DialogueStyle_WrapTextToWidth_EstimateWrappedRowCount_AndLinterTransitionList_RespectBoundaries()
    {
        // 1. Unbroken overlong token splits cleanly at character boundaries without dropping or duplicating characters
        var wrapped = new List<string>();
        MuteDialogueStyle.WrapTextToWidth(
            "Alpha WWWWWWWWWWWWWWWWWWWW Omega",
            maxWidth: 50.0f,
            measureWidth: s => s.Length * 5.0f, // max 10 chars per line
            wrapped);

        Assert.Equal(["Alpha", "WWWWWWWWWW", "WWWWWWWWWW", "Omega"], wrapped);
        Assert.All(wrapped, line => Assert.True(line.Length <= 10));

        // 2. Consecutive \n\n breaks and exact 60-char row boundaries
        Assert.Equal(3, MuteDialogueStyle.EstimateWrappedRowCount("First\n\nThird", maxCharsPerRow: 60));
        Assert.Equal(2, MuteDialogueStyle.EstimateWrappedRowCount(new string('x', 60) + " next", maxCharsPerRow: 60));

        // 3. MUTE042 transition diagnostic dynamically reflects OrderedTransitions (including vpunch and hpunch)
        var badTransParsed = MuteParserAndLinter.ParseAndLint("*transition.unknown_fx*", "trans_diag.mscript");
        var diag = Assert.Single(badTransParsed.Diagnostics, d => d.Code == "MUTE042");
        Assert.Contains("vpunch", diag.Message);
        Assert.Contains("hpunch", diag.Message);
    }

    [Fact]
    public void CorruptSettingsAndProjectJson_CreateBackupFiles_RecordLoadError_AndPreserveDefaults()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_corrupt_json_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(tempDir);

            // 1. Corrupt user-settings.json -> writes .bak and falls back to 720p, Fit & 0.85 volume
            string userSettingsPath = Path.Combine(tempDir, "user-settings.json");
            const string brokenUserJson = "{ \"preview.resolution\": INVALID_JSON";
            File.WriteAllText(userSettingsPath, brokenUserJson);

            var settings = MuteStudioSettings.Load(tempDir);
            Assert.NotNull(settings.LastLoadError);
            Assert.True(File.Exists(settings.UserSettingsBackupPath));
            Assert.Equal(brokenUserJson, File.ReadAllText(settings.UserSettingsBackupPath));
            Assert.Equal(MutePreviewResolution.P720, settings.PreviewResolution);
            Assert.Equal(MutePreviewScaleMode.Fit, settings.PreviewScaleMode);
            Assert.True(settings.PreviewCrispUi);
            Assert.Equal(0.20f, settings.AudioVolume, 2);

            // 2. Corrupt project.mute.json -> writes project.mute.json.bak and records LastLoadError without overwriting original
            string projFilePath = Path.Combine(tempDir, MuteProject.ProjectFileName);
            const string brokenProjJson = "{ \"title\": \"My Broken Story\", BROKEN";
            File.WriteAllText(projFilePath, brokenProjJson);

            var proj = MuteProject.LoadOrCreate(tempDir);
            Assert.NotNull(proj.LastLoadError);
            Assert.True(File.Exists(proj.ProjectBackupFilePath));
            Assert.Equal(brokenProjJson, File.ReadAllText(proj.ProjectBackupFilePath));
            Assert.Equal("scripts/main.mscript", proj.Settings.EntryScript);
            Assert.Equal(1280, proj.Settings.BaseWidth);
            Assert.Equal(720, proj.Settings.BaseHeight);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ResponsiveDialogueLayout_AnchorsAt720p_AdaptsWidthAndFontFor480pAnd360p_SnapsToIntegerPixels_AndStrictlyFitsOnly3Rows()
    {
        Assert.Equal(1280.0f, MuteDialogueStyle.VirtualWidth);
        Assert.Equal(720.0f, MuteDialogueStyle.VirtualHeight);

        var p720 = MuteDialogueStyle.ComputeResponsiveLayout(1280.0f, 720.0f, hasSpeaker: true);
        var p720Narration = MuteDialogueStyle.ComputeResponsiveLayout(1280.0f, 720.0f, hasSpeaker: false);
        var p1080 = MuteDialogueStyle.ComputeResponsiveLayout(1920.0f, 1080.0f, hasSpeaker: true);
        var p480 = MuteDialogueStyle.ComputeResponsiveLayout(854.0f, 480.0f, hasSpeaker: true);
        var p360 = MuteDialogueStyle.ComputeResponsiveLayout(640.0f, 360.0f, hasSpeaker: true);
        var p360Classic4By3 = MuteDialogueStyle.ComputeResponsiveLayout(480.0f, 360.0f, hasSpeaker: true);

        // 1. Canonical 720p (1.0x) and 1080p (1.5x) use centered ~63.75% box width and calibrated 60-char/row font sizes (30px @ 720p, 45px @ 1080p)
        Assert.Equal(0.0f, p720.CompactFactor, 3);
        Assert.Equal(232.0f, p720.BoxHorizontalMargin);
        Assert.Equal(816.0f, p720.BoxWidth);
        Assert.Equal(132.0f, p720.BoxHeight);
        Assert.Equal(p720Narration.BoxHeight, p720.BoxHeight); // Zero height jump between narration and spoken lines
        Assert.Equal(30.0f, p720.DialogueFontSize);
        Assert.Equal(36.0f, p720.DialogueLineHeight);
        Assert.Equal(26.0f, p720.NameplateFontSize);

        Assert.Equal(0.0f, p1080.CompactFactor, 3);
        Assert.Equal(348.0f, p1080.BoxHorizontalMargin);
        Assert.Equal(1224.0f, p1080.BoxWidth);
        Assert.Equal(197.0f, p1080.BoxHeight);
        Assert.Equal(45.0f, p1080.DialogueFontSize);
        Assert.Equal(54.0f, p1080.DialogueLineHeight);
        Assert.Equal(39.0f, p1080.NameplateFontSize);

        // 2. Low-res tiers (480p and 360p) progressively widen horizontal box fill to 84.5% / 95.0% while holding exact 60-char/row ratio (27px @ 480p, 23px @ 360p)
        Assert.True(p480.BoxWidth / 854.0f > 0.82f);
        Assert.Equal(27.0f, p480.DialogueFontSize);

        Assert.Equal(1.0f, p360.CompactFactor, 3);
        Assert.Equal(16.0f, p360.BoxHorizontalMargin);
        Assert.Equal(608.0f, p360.BoxWidth);     // 95% of 640px
        Assert.Equal(103.0f, p360.BoxHeight);
        Assert.Equal(23.0f, p360.DialogueFontSize); // 23px integer font holding identical 60-char/row ratio!

        // 3. Every tier preserves the invariant ~25.47 innerWidth/fontSize ratio, fits 3 rows cleanly, and CANNOT fit a 4th row!
        foreach (var layout in new[] { p720, p1080, p480, p360, p360Classic4By3 })
        {
            float ratio = layout.InnerTextWidth / layout.DialogueFontSize;
            Assert.InRange(ratio, MuteDialogueStyle.CanonicalInnerWidthPerFontPx - 0.8f, MuteDialogueStyle.CanonicalInnerWidthPerFontPx + 0.8f);

            float threeRowBottom = layout.BoxPaddingTop + 2.0f * layout.DialogueLineHeight + layout.DialogueFontSize + layout.BoxPaddingBottom;
            float fourthRowBottom = layout.BoxPaddingTop + 3.0f * layout.DialogueLineHeight + layout.DialogueFontSize;
            Assert.Equal(threeRowBottom, layout.BoxHeight);
            Assert.True(fourthRowBottom > layout.BoxHeight, "A 4th row must never fit vertically inside BoxHeight.");

            // Integer pixel snapping on all core coordinates & font sizes
            Assert.Equal(MathF.Floor(layout.BoxHorizontalMargin), layout.BoxHorizontalMargin);
            Assert.Equal(MathF.Floor(layout.BoxBottomMargin), layout.BoxBottomMargin);
            Assert.Equal(MathF.Floor(layout.BoxWidth), layout.BoxWidth);
            Assert.Equal(MathF.Floor(layout.BoxHeight), layout.BoxHeight);
            Assert.Equal(MathF.Floor(layout.DialogueFontSize), layout.DialogueFontSize);
            Assert.Equal(MathF.Floor(layout.DialogueLineHeight), layout.DialogueLineHeight);
            Assert.Equal(MathF.Floor(layout.NameplateFontSize), layout.NameplateFontSize);
        }
    }

    [Fact]
    public void PreviewCrispUi_DefaultsToTrue_OverlaysResponsiveNativeVectorUi_AndHardCaps391CharOverflowAtThreeRowsWithEllipsis()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_crisp_ui_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.LoadOrCreate(tempDir);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(proj);
            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1920, 1080) };
            using var app = new MuteStudioApp(
                window: null,
                renderer: renderer,
                audio: audio,
                initialProject: proj,
                enableNativeDialogs: false,
                settings: settings);

            Assert.True(app.Settings.PreviewCrispUi);

            // Position cursor on a valid short dialogue beat
            app.ActiveTab!.CursorLine = 8;
            app.ActiveTab.CursorCol = 0;

            // 1. In Docked Fit mode with CrispUi = true: switching from 720p to 360p keeps native overlay crispness
            //    while visibly adapting the box layout to the 360p responsive tier (CompactFactor = 1.0, wider box & boosted relative font)!
            app.SetPreviewResolution(MutePreviewResolution.P720);
            app.StepFrame();
            app.StepFrame();
            Assert.True(app.StagePreview.LastDialogueRenderedAsOverlay);
            Assert.False(app.StagePreview.LastDialogueWasTruncated);
            var fitOverlay720 = app.StagePreview.LastResolvedDialogueLayout;
            Assert.Equal(0.0f, fitOverlay720.CompactFactor, 3);

            app.SetPreviewResolution(MutePreviewResolution.P360);
            app.StepFrame();
            Assert.True(app.StagePreview.LastDialogueRenderedAsOverlay);
            var fitOverlay360 = app.StagePreview.LastResolvedDialogueLayout;
            Assert.Equal(1.0f, fitOverlay360.CompactFactor, 3);
            Assert.True(fitOverlay360.BoxWidth > fitOverlay720.BoxWidth * 1.35f);
            Assert.True(fitOverlay360.DialogueFontSize > fitOverlay720.DialogueFontSize * 1.35f);

            // 2. Toggle CrispUi = false -> persists to user-settings.json and bakes exact 640x360 (23px font, 608px box, 103px 3-row height) UI into offscreen target!
            app.SetPreviewCrispUi(false);
            app.StepFrame();

            Assert.False(app.Settings.PreviewCrispUi);
            Assert.False(app.StagePreview.LastDialogueRenderedAsOverlay);
            var reloaded = MuteStudioSettings.Load(tempDir);
            Assert.False(reloaded.PreviewCrispUi);

            var baked360 = app.StagePreview.LastResolvedDialogueLayout;
            Assert.Equal(608.0f, baked360.BoxWidth);
            Assert.Equal(103.0f, baked360.BoxHeight);
            Assert.Equal(23.0f, baked360.DialogueFontSize);

            // 3. Exact 391-character overflow regression test:
            //    Typing a 391-character dialogue line emits MUTE053 warning AND hard-caps StagePreview at strictly 3 rows (<=60 chars/row) ending with "..."!
            string overlong391 = new string('x', 0) +
                "The rain has not stopped since morning, and the quiet classroom feels unusually cold today. " +
                "Nobody has spoken a single word since the bell rang across the courtyard, and even the hallway outside stays silent. " +
                "Mina stood beside the tall window watching droplets race down the glass while tapping her fingers impatiently against the wooden desk edge, wondering when anyone would finally speak!";
            Assert.Equal(391, overlong391.Length);

            string overflowScriptPath = Path.Combine(proj.ScriptsDirectory, "overflow_391.mscript");
            File.WriteAllText(overflowScriptPath, $"char mina = \"Mina\"\nmina \"{overlong391}\"\n");
            app.OpenOrFocusScriptTab(overflowScriptPath);
            app.ActiveTab!.CursorLine = 1;
            app.ActiveTab.CursorCol = 0;
            app.SetPreviewCrispUi(true);
            app.StepFrame();
            app.StepFrame();

            Assert.Contains(app.ActiveTab.Parsed.Diagnostics, d => d.Code == "MUTE053" && d.Severity == MuteDiagnosticSeverity.Warning);
            Assert.True(app.StagePreview.LastDialogueWasTruncated);
            Assert.Equal(3, app.StagePreview.LastRenderedDialogueRows.Count);
            Assert.All(app.StagePreview.LastRenderedDialogueRows, row => Assert.True(row.Length <= MuteDialogueStyle.DefaultMaxCharsPerRow));
            Assert.EndsWith("...", app.StagePreview.LastRenderedDialogueRows[2]);

            // 4. Direct unit check on WrapStyledDialogueBoxRows for:
            //    (a) Valid 3-row (~174 chars) prose -> 3 rows, NOT truncated
            //    (b) 4 explicit '\n' lines -> capped at 3 rows with "..."
            //    (c) 240 narrow 'i' characters -> capped at <=60 chars/row and 3 rows with "..."
            var styledRows = new List<MuteRichTextRow>();
            const string validThreeRows =
                "The rain hasn't stopped since morning, and the room is cold.\n" +
                "Wait right there! Nobody gave you permission to walk inside!\n" +
                "Mina crossed both arms, watching clouds drift over the town.";
            bool validTrunc = MuteRichText.WrapStyledDialogueBoxRows(
                validThreeRows,
                maxWidth: 764.0f,
                measureWidth: (s, _) => s.Length * 10.5f,
                styledRows);
            Assert.False(validTrunc);
            Assert.Equal(3, styledRows.Count);

            bool fourNewlineTrunc = MuteRichText.WrapStyledDialogueBoxRows(
                "Row one\nRow two\nRow three\nRow four",
                maxWidth: 764.0f,
                measureWidth: (s, _) => s.Length * 10.5f,
                styledRows);
            Assert.True(fourNewlineTrunc);
            Assert.Equal(["Row one", "Row two", "Row three..."], styledRows.Select(r => r.PlainText).ToList());

            bool narrow240Trunc = MuteRichText.WrapStyledDialogueBoxRows(
                new string('i', 240),
                maxWidth: 764.0f,
                measureWidth: (s, _) => s.Length * 3.0f, // narrow pixel width: 240 * 3 = 720px < 764px, yet must STILL wrap at 60 chars/row & cap at 3 rows!
                styledRows);
            Assert.True(narrow240Trunc);
            Assert.Equal(3, styledRows.Count);
            Assert.Equal(60, styledRows[0].PlainText.Length);
            Assert.Equal(60, styledRows[1].PlainText.Length);
            Assert.Equal(60, styledRows[2].PlainText.Length);
            Assert.EndsWith("...", styledRows[2].PlainText);

            // 5. In 1920x1080 Fullscreen at 360p with CrispUi = true: stage art renders at 640x360 while overlay UI renders
            //    exact 3x crisp vector geometry (1824px box width = 3 * 608px, 68px font = round(1740 / 25.47))!
            app.OpenOrFocusScriptTab(Path.Combine(proj.ScriptsDirectory, "main.mscript"));
            app.ActiveTab!.CursorLine = 8;
            app.EnterFullscreenPlayLive();
            app.StepFrame();
            app.LivePlayer.AdvanceOrSkip();
            app.StepFrame();

            Assert.True(app.IsFullscreen);
            Assert.Equal(new int2(640, 360), renderer.LastOffscreenStageSize);
            Assert.True(app.StagePreview.LastDialogueRenderedAsOverlay);
            var fullscreenCrisp360 = app.StagePreview.LastResolvedDialogueLayout;
            Assert.Equal(1824.0f, fullscreenCrisp360.BoxWidth);
            Assert.Equal(68.0f, fullscreenCrisp360.DialogueFontSize);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void RichText_ParseRuns_StripTags_PreWrappedTypewriterNoWordJump_AndPlayLiveBacklogHistory_WorkCleanly()
    {
        // 1. Rich Text Run Parsing, Nesting, Color Parsing, Reset [/], and Escaped Brackets \[ \] via ParseDialogueToken
        var segScratch = new List<MuteDialogueSegment>();
        var spanScratch = new List<MuteInlineTagSpan>();
        string sample = MuteInlineDialogue.ParseDialogueToken(
            "\"Normal [b]Bold [i]Both [u]Under [s]Strike [color=#ff5577]Hex[/color] [color=gold]Gold[/color] [wave]Wave[/wave] [shake]Shake[/shake][/] Reset \\[literal\\]\"",
            tokenLineStartCol: 0,
            segments: segScratch,
            tagSpans: spanScratch);
        Assert.All(spanScratch, s => Assert.True(s.IsValid));
        string stripped = MuteRichText.StripRichTextTags(sample);
        Assert.Equal("Normal Bold Both Under Strike Hex Gold Wave Shake Reset [literal]", stripped);
        Assert.Equal(stripped.Length, MuteRichText.CountVisibleCharacters(sample));

        var runs = new List<MuteRichTextRun>();
        MuteRichText.ParseRuns(sample, runs);
        Assert.Equal("Normal ", runs[0].Text);
        Assert.Equal(MuteTextStyleFlags.None, runs[0].Style);

        Assert.Equal("Bold ", runs[1].Text);
        Assert.Equal(MuteTextStyleFlags.Bold, runs[1].Style);

        Assert.Equal("Both ", runs[2].Text);
        Assert.Equal(MuteTextStyleFlags.Bold | MuteTextStyleFlags.Italic, runs[2].Style);

        Assert.Contains(runs, r => r.Text == "Hex" && r.ColorAbgr.HasValue && (r.Style & MuteTextStyleFlags.Strikethrough) != 0);
        Assert.Contains(runs, r => r.Text == "Gold" && r.ColorAbgr.HasValue);
        Assert.Contains(runs, r => r.Text == "Wave" && (r.Style & MuteTextStyleFlags.Wave) != 0);
        Assert.Contains(runs, r => r.Text == "Shake" && (r.Style & MuteTextStyleFlags.Shake) != 0);
        Assert.Equal(" Reset [literal]", runs[^1].Text);
        Assert.Equal(MuteTextStyleFlags.None, runs[^1].Style);
        Assert.Null(runs[^1].ColorAbgr);

        // 2. Invalid bracket tag (e.g., [color=invalid_color] or [/unknown]) emits MUTE036 while prose brackets like [ok] and valid tags emit 0 diagnostics
        var validParsed = MuteParser.Parse("char mina = \"Mina\"\nmina \"[b]Hello[/b] [color=#112233]world[/color] [prose] \\[escaped\\]!\"", "test.mscript");
        Assert.DoesNotContain(validParsed.Diagnostics, d => d.Code == "MUTE036");

        var invalidParsed = MuteParser.Parse("char mina = \"Mina\"\nmina \"[color=not_a_color]Hello[/unknown_style]\"", "test.mscript");
        Assert.Contains(invalidParsed.Diagnostics, d => d.Code == "MUTE036");

        // Choice label with only rich text tags and no visible text emits MUTE089 warning
        var emptyChoiceParsed = MuteParser.Parse("input_choice picked [\n\t\"opt1\": \"[b][/b]\"\n]", "test.mscript");
        Assert.Contains(emptyChoiceParsed.Diagnostics, d => d.Code == "MUTE089");

        // 3. Pre-Wrapped Typewriter Animation:
        //    Verify that a word near the right boundary wraps onto row 2 from the VERY FIRST character of that word,
        //    so an incomplete word NEVER starts on row 1 and jumps to row 2 mid-word!
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_richtext_typewriter_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.LoadOrCreate(tempDir);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(proj);
            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1920, 1080) };
            using var app = new MuteStudioApp(
                window: null,
                renderer: renderer,
                audio: audio,
                initialProject: proj,
                enableNativeDialogs: false,
                settings: settings);

            // Construct a line where a 51-char prefix fits on Row 1, followed by a 15-char word "extraordinarily"
            // that exceeds the 60-char/row limit when complete (51 + 1 + 15 = 67 > 60), even though "extra" (51 + 1 + 5 = 57 <= 60)
            // would have fit on Row 1 if naive post-slice wrapping were used!
            string prefix51 = "The quiet afternoon breeze drifted across the empty"; // 51 chars
            string boundaryWord = "extraordinarily"; // 15 chars -> 51 + 1 + 15 = 67 chars > 60
            string scriptContent =
                "char mina = \"Mina\"\n" +
                $"mina \"[b]{prefix51}[/b] [color=gold]{boundaryWord}[/color] calm.\"\n" +
                "input_choice picked [\n" +
                "\t\"rain\": \"[i]Ask about the rain[/i]\"\n" +
                "]\n" +
                "mina \"It started at dawn.\"\n";

            string scriptPath = Path.Combine(proj.ScriptsDirectory, "wrap_test.mscript");
            File.WriteAllText(scriptPath, scriptContent);
            app.OpenOrFocusScriptTab(scriptPath);
            app.ActiveTab!.CursorLine = 1;
            app.ActiveTab.CursorCol = 0;

            double fakeClock = 100.0;
            app.ClockSeconds = () => fakeClock;
            app.StepFrame();

            // Start Play Live at line 1
            app.TogglePlayLive();
            Assert.True(app.IsPlayLive);

            // Advance clock in 0.1s steps so exactly prefix51.Length + 2 characters ("The quiet ... empty e") are visible:
            // Only 'e' of "extraordinarily" is typed so far!
            int targetVisible = prefix51.Length + 2; // 51 + space + 'e' = 53 visible chars
            double neededSeconds = (targetVisible + 0.2) / app.LivePlayer.CharsPerSecond;
            double remaining = neededSeconds;
            while (remaining > 0.0001)
            {
                double step = Math.Min(0.1, remaining);
                fakeClock += step;
                remaining -= step;
                app.StepFrame();
            }

            Assert.Equal(targetVisible, app.LivePlayer.VisibleDialogueCharCount);
            // FullBoxDialogueText is already pre-wrapped into 2 rows, and Row 0 NEVER contains the partial word "e"!
            var fullWrappedRows = new List<MuteRichTextRow>();
            MuteRichText.WrapStyledDialogueBoxRows(
                app.LivePlayer.FullBoxDialogueText,
                maxWidth: 764.0f,
                measureWidth: (txt, _) => txt.Length * 10.5f,
                fullWrappedRows);
            Assert.Equal(2, fullWrappedRows.Count);
            Assert.Equal(prefix51, fullWrappedRows[0].PlainText);
            Assert.StartsWith("extraordinarily", fullWrappedRows[1].PlainText);

            // Finish typing line 1 and advance into input_choice -> logs line 1 into Play Live History!
            app.EnqueueKey(GlfwKey.Space); // finish typewriter
            fakeClock += 0.016;
            app.StepFrame();
            Assert.Single(app.LivePlayer.History);
            Assert.Equal(MuteHistoryEntryKind.Dialogue, app.LivePlayer.History[0].Kind);
            Assert.Equal("Mina", app.LivePlayer.History[0].SpeakerDisplayName);

            app.EnqueueKey(GlfwKey.Space); // advance to input_choice
            fakeClock += 0.016;
            app.StepFrame();
            Assert.True(app.LivePlayer.WaitingForChoiceInput);

            // Press 'H' in Play Live to open Backlog Overlay, then press 'Escape' to close Backlog WITHOUT exiting Play Live!
            Assert.False(app.StagePreview.IsBacklogOpen);
            app.EnqueueKey(GlfwKey.H);
            fakeClock += 0.016;
            app.StepFrame();
            Assert.True(app.StagePreview.IsBacklogOpen);
            Assert.True(app.IsPlayLive);

            app.EnqueueKey(GlfwKey.Escape);
            fakeClock += 0.016;
            app.StepFrame();
            Assert.False(app.StagePreview.IsBacklogOpen);
            Assert.True(app.IsPlayLive); // Still in Play Live!

            // Select choice 1 -> logs Choice into History and advances to "It started at dawn."
            app.EnqueueKey(GlfwKey.Enter);
            fakeClock += 0.016;
            app.StepFrame();
            Assert.Contains(app.LivePlayer.History, h => h.Kind == MuteHistoryEntryKind.Choice && h.PlainText == "Ask about the rain");
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void RichText_AnimationIntensity_WaveAndShake_ParseNestSliceWrapValidateAndScaleOffsetsCleanly()
    {
        // 1. Default [wave] / [shake] keep 1.0f intensity; [wave=0.2], [shake=0.35], nested intensities, and [/] reset work cleanly
        var segScratch = new List<MuteDialogueSegment>();
        var spanScratch = new List<MuteInlineTagSpan>();
        string sample = MuteInlineDialogue.ParseDialogueToken(
            "\"[wave]FullWave[/wave] [wave=0.2]Soft [wave=2.5]Strong[/wave] SoftAgain[/wave] [shake=0.35]GentleShake[/shake] [wave=0.4][shake=1.8]Combo[/]Plain\"",
            tokenLineStartCol: 0,
            segments: segScratch,
            tagSpans: spanScratch);

        Assert.All(spanScratch, s => Assert.True(s.IsValid, s.ErrorMessage ?? "Expected valid span"));
        string stripped = MuteRichText.StripRichTextTags(sample);
        Assert.Equal("FullWave Soft Strong SoftAgain GentleShake ComboPlain", stripped);
        Assert.Equal(stripped.Length, MuteRichText.CountVisibleCharacters(sample));

        var runs = new List<MuteRichTextRun>();
        MuteRichText.ParseRuns(sample, runs);

        var fullWave = Assert.Single(runs, r => r.Text == "FullWave");
        Assert.True((fullWave.Style & MuteTextStyleFlags.Wave) != 0);
        Assert.Equal(1.0f, fullWave.WaveIntensity, 4);

        var soft1 = Assert.Single(runs, r => r.Text == "Soft ");
        Assert.True((soft1.Style & MuteTextStyleFlags.Wave) != 0);
        Assert.Equal(0.2f, soft1.WaveIntensity, 4);

        var strong = Assert.Single(runs, r => r.Text == "Strong");
        Assert.True((strong.Style & MuteTextStyleFlags.Wave) != 0);
        Assert.Equal(2.5f, strong.WaveIntensity, 4);

        var soft2 = Assert.Single(runs, r => r.Text == " SoftAgain");
        Assert.True((soft2.Style & MuteTextStyleFlags.Wave) != 0);
        Assert.Equal(0.2f, soft2.WaveIntensity, 4);

        var gentleShake = Assert.Single(runs, r => r.Text == "GentleShake");
        Assert.True((gentleShake.Style & MuteTextStyleFlags.Shake) != 0);
        Assert.Equal(0.35f, gentleShake.ShakeIntensity, 4);

        var combo = Assert.Single(runs, r => r.Text == "Combo");
        Assert.Equal(MuteTextStyleFlags.Wave | MuteTextStyleFlags.Shake, combo.Style);
        Assert.Equal(0.4f, combo.WaveIntensity, 4);
        Assert.Equal(1.8f, combo.ShakeIntensity, 4);

        var plain = Assert.Single(runs, r => r.Text == "Plain");
        Assert.Equal(MuteTextStyleFlags.None, plain.Style);

        // 2. Visible-char slicing never cuts mid-parameterized tag and preserves exact intensity
        string sliced = MuteRichText.SliceRichTextByVisibleChars("[wave=0.2]Hello[/wave] world", 3);
        Assert.Equal("[wave=0.2]Hel", sliced);
        var slicedRuns = new List<MuteRichTextRun>();
        MuteRichText.ParseRuns(sliced, slicedRuns);
        Assert.Single(slicedRuns);
        Assert.Equal("Hel", slicedRuns[0].Text);
        Assert.Equal(0.2f, slicedRuns[0].WaveIntensity, 4);

        // 3. Pre-wrapped dialogue rows preserve distinct wave/shake intensities across and within rows
        var wrappedRows = new List<MuteRichTextRow>();
        MuteRichText.WrapStyledDialogueBoxRows(
            "[wave=0.2]Gentle breeze[/wave] [wave=1.5]rolling waves[/wave] [shake=0.25]tiny tremor[/shake]",
            maxWidth: 180.0f,
            measureWidth: (txt, _) => txt.Length * 10.0f,
            wrappedRows);
        Assert.True(wrappedRows.Count >= 2);
        var allRowRuns = wrappedRows.SelectMany(r => r.Runs).ToList();
        Assert.Contains(allRowRuns, r => r.Text.Contains("Gentle") && MathF.Abs(r.WaveIntensity - 0.2f) < 0.0001f);
        Assert.Contains(allRowRuns, r => r.Text.Contains("rolling") && MathF.Abs(r.WaveIntensity - 1.5f) < 0.0001f);
        Assert.Contains(allRowRuns, r => r.Text.Contains("tremor") && MathF.Abs(r.ShakeIntensity - 0.25f) < 0.0001f);

        // 4. Linter validation: valid intensities pass with 0 MUTE036 diagnostics; malformed intensities report MUTE036
        var validScript = MuteParser.Parse(
            "char mina = \"Mina\"\nmina \"[wave=0.2]Calm[/wave] [shake=0.0]Still[/shake] [wave = 1.25]Breezy[/wave]\"",
            "valid_intensity.mscript");
        Assert.DoesNotContain(validScript.Diagnostics, d => d.Code == "MUTE036");

        foreach (string badTag in new[] { "[wave=]", "[wave=-0.2]", "[wave=abc]", "[shake=99.0]", "[wave 0.2]" })
        {
            var invalidScript = MuteParser.Parse(
                $"char mina = \"Mina\"\nmina \"{badTag}Oops[/wave]\"",
                "invalid_intensity.mscript");
            Assert.Contains(invalidScript.Diagnostics, d => d.Code == "MUTE036");
        }

        // 5. Glyph offset scaling: 0.2 intensity produces exactly 20% of 1.0 displacement, and 0.0 produces zero displacement
        float baseAmp = 3.0f;
        var fullWaveOffset = MuteEngine.Studio.Editor.Panels.StagePreviewPanel.ComputeGlyphAnimationOffset(
            isWave: true, waveAmp: baseAmp * 1.25f * 1.0f, isShake: false, shakeAmp: 0f, timeSeconds: 0.37f, glyphIndex: 2);
        var lowWaveOffset = MuteEngine.Studio.Editor.Panels.StagePreviewPanel.ComputeGlyphAnimationOffset(
            isWave: true, waveAmp: baseAmp * 1.25f * 0.2f, isShake: false, shakeAmp: 0f, timeSeconds: 0.37f, glyphIndex: 2);
        var zeroWaveOffset = MuteEngine.Studio.Editor.Panels.StagePreviewPanel.ComputeGlyphAnimationOffset(
            isWave: true, waveAmp: baseAmp * 1.25f * 0.0f, isShake: false, shakeAmp: 0f, timeSeconds: 0.37f, glyphIndex: 2);

        Assert.True(MathF.Abs(fullWaveOffset.Dy) > 0.5f);
        Assert.Equal(fullWaveOffset.Dy * 0.2f, lowWaveOffset.Dy, 4);
        Assert.Equal(0.0f, zeroWaveOffset.Dy, 5);

        var fullShakeOffset = MuteEngine.Studio.Editor.Panels.StagePreviewPanel.ComputeGlyphAnimationOffset(
            isWave: false, waveAmp: 0f, isShake: true, shakeAmp: baseAmp * 1.0f, timeSeconds: 0.37f, glyphIndex: 4);
        var lowShakeOffset = MuteEngine.Studio.Editor.Panels.StagePreviewPanel.ComputeGlyphAnimationOffset(
            isWave: false, waveAmp: 0f, isShake: true, shakeAmp: baseAmp * 0.2f, timeSeconds: 0.37f, glyphIndex: 4);
        Assert.Equal(fullShakeOffset.Dx * 0.2f, lowShakeOffset.Dx, 4);
        Assert.Equal(fullShakeOffset.Dy * 0.2f, lowShakeOffset.Dy, 4);

        // 6. Editor WrapOrUnwrapSelection unwraps parameterized [wave=0.2]...[/wave] cleanly
        var tab = new MuteEngine.Studio.Editor.OpenScriptTab { FullPath = "unwrap.mscript", FileName = "unwrap.mscript" };
        tab.Lines.Add("mina \"[wave=0.2]Hello[/wave]\"");
        tab.SelectionAnchorLine = 0;
        tab.SelectionAnchorCol = 16; // "Hello" start
        tab.CursorLine = 0;
        tab.CursorCol = 21;          // "Hello" end
        Assert.True(tab.WrapOrUnwrapSelection("[wave]", "[/wave]"));
        Assert.Equal("mina \"Hello\"", tab.Lines[0]);
    }

    [Fact]
    public void RichText_ColorSwatch_RendersInScriptEditor_OpensColorPickerOnClick_AndUpdatesHexWithCoalescedUndo()
    {
        // 1. Direct inspection of hex, alpha hex, and named colors
        Assert.True(MuteRichText.TryInspectColorOpenTag("[color=#ff5577]", out int eqOff1, out int argOff1, out int argLen1, out uint abgr1));
        Assert.Equal(6, eqOff1);
        Assert.Equal(7, argOff1);
        Assert.Equal(7, argLen1);
        Assert.Equal("#ff5577", MuteRichText.FormatColorHex(abgr1));

        Assert.True(MuteRichText.TryInspectColorOpenTag("[color = gold ]", out int eqOff2, out int argOff2, out int argLen2, out uint abgr2));
        Assert.Equal(7, eqOff2);
        Assert.Equal(9, argOff2);
        Assert.Equal(4, argLen2);
        Assert.Equal("#ffcc33", MuteRichText.FormatColorHex(abgr2));

        Assert.True(MuteRichText.TryInspectColorOpenTag("[color=#11223380]", out _, out _, out _, out uint abgrAlpha));
        Assert.Equal("#11223380", MuteRichText.FormatColorHex(abgrAlpha));

        // 2. Headless Studio UI: render inline swatches, click a swatch to open the Color Picker popup, drag/tweak color, and verify single-step Undo!
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_colorswatch_test_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.LoadOrCreate(tempDir);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(proj);
            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1920, 1080) };
            using var app = new MuteStudioApp(
                window: null,
                renderer: renderer,
                audio: audio,
                initialProject: proj,
                enableNativeDialogs: false,
                settings: settings);

            string scriptPath = Path.Combine(proj.ScriptsDirectory, "swatch_test.mscript");
            File.WriteAllText(scriptPath, "char mina = \"Mina\"\nmina \"Look at [color=#ff5577]crimson[/color] and [color=gold]sunlight[/color]!\"\n");
            app.OpenOrFocusScriptTab(scriptPath);
            var activeTab = app.ActiveTab!;
            activeTab.CursorLine = 1;
            activeTab.CursorCol = 0;

            double fakeClock = 50.0;
            app.ClockSeconds = () => fakeClock;
            app.StepFrame();

            // Both [color=#ff5577] and [color=gold] emit clickable inline swatch hit regions on line 1
            Assert.Equal(2, app.ScriptEditor.VisibleColorSwatches.Count);
            var firstSwatch = app.ScriptEditor.VisibleColorSwatches[0];
            var secondSwatch = app.ScriptEditor.VisibleColorSwatches[1];
            Assert.Equal("#ff5577", MuteRichText.FormatColorHex(firstSwatch.PackedAbgr));
            Assert.Equal("#ffcc33", MuteRichText.FormatColorHex(secondSwatch.PackedAbgr));

            // Click directly on the second swatch ([color=gold]) -> opens the Color Picker popup without moving/corrupting selection!
            float2 swatchCenter = (secondSwatch.RectMin + secondSwatch.RectMax) * 0.5f;
            io.MousePos = swatchCenter;
            io.MouseDown[0] = true;
            fakeClock += 0.016;
            app.StepFrame();

            io.MouseDown[0] = false;
            fakeClock += 0.016;
            app.StepFrame();

            Assert.True(app.ScriptEditor.IsColorPickerPopupOpen);

            // Simulate dragging through multiple colors during the same picker session:
            // First drag step replaces "gold" (4 chars) -> "#33ccff" (7 chars) and records 1 Undo snapshot;
            // Second drag step replaces "#33ccff" -> "#22dd8880" (9 chars with alpha) WITHOUT spamming extra Undo entries!
            int undoBefore = activeTab.UndoCount;
            Assert.True(app.ScriptEditor.ApplyColorPickerSelection(activeTab, new float4(0x33 / 255f, 0xCC / 255f, 0xFF / 255f, 1.0f)));
            Assert.Equal("mina \"Look at [color=#ff5577]crimson[/color] and [color=#33ccff]sunlight[/color]!\"", activeTab.Lines[1]);
            Assert.Equal(undoBefore + 1, activeTab.UndoCount);

            Assert.True(app.ScriptEditor.ApplyColorPickerSelection(activeTab, new float4(0x22 / 255f, 0xDD / 255f, 0x88 / 255f, 0x80 / 255f)));
            Assert.Equal("mina \"Look at [color=#ff5577]crimson[/color] and [color=#22dd8880]sunlight[/color]!\"", activeTab.Lines[1]);
            Assert.Equal(undoBefore + 1, activeTab.UndoCount);

            // A single Undo restores the original [color=gold] cleanly!
            Assert.True(activeTab.Undo());
            Assert.Equal("mina \"Look at [color=#ff5577]crimson[/color] and [color=gold]sunlight[/color]!\"", activeTab.Lines[1]);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void InputChoiceAndInputText_ScaleResponsivelyWithDialogueBoxState_ResolutionTier_Fullscreen_AndCrispUiModes()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_responsive_input_test_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.LoadOrCreate(tempDir);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(proj);
            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1920, 1080) };
            using var app = new MuteStudioApp(
                window: null,
                renderer: renderer,
                audio: audio,
                initialProject: proj,
                enableNativeDialogs: false,
                settings: settings);

            string scriptPath = Path.Combine(proj.ScriptsDirectory, "responsive_inputs.mscript");
            File.WriteAllText(
                scriptPath,
                """
                char mina = "Mina"
                char hero = "Anon"
                mina "Tell me your name first."
                input_text hero
                clear
                input_text hero
                mina "Which door should we open?"
                input_choice route [
                	"left": "Open the [b]left[/b] oak door.",
                	"right": "Open the [i]right[/i] iron door."
                ]
                clear
                input_choice route [
                	"up": "Climb the spiral stairs.",
                	"down": "Descend to the cellar."
                ]
                mina "Chosen: {route}, Hero: {hero}"
                """);
            app.OpenOrFocusScriptTab(scriptPath);
            app.SetPreviewResolution(MutePreviewResolution.P720);
            app.SetPreviewCrispUi(true);
            app.StepFrame();

            // 1. Code Inspect on `input_text hero` (line 3): displays responsive INPUT PREVIEW card cleanly above Mina's nameplate!
            app.OpenScriptTabAtLine(scriptPath, lineIndex: 3);
            app.StepFrame();
            app.StepFrame();

            Assert.True(app.StagePreview.IsInputPreviewVisible);
            Assert.False(app.StagePreview.IsInputPromptVisible);
            Assert.True(app.StagePreview.LastDialogueUiVisible);
            Assert.True(app.StagePreview.LastInputPromptMax.Y < app.StagePreview.LastOverlayDialogueTopEdgeY);

            // 2. Play Live on `input_text hero` with Dialogue Box visible (line 3):
            //    Compare 720p vs 360p tier, CrispUi=false (offscreen baked dialogue), and 1920x1080 Fullscreen scaling!
            app.StartPlayLive(restartFromBeginning: true);
            app.LivePlayer.AdvanceOrSkip(); // complete "Tell me your name first." typewriter
            app.LivePlayer.AdvanceOrSkip(); // step onto first `input_text hero` (with Mina dialogue visible)
            app.StepFrame();
            app.StepFrame();

            Assert.True(app.StagePreview.IsInputPromptVisible);
            Assert.True(app.StagePreview.LastDialogueUiVisible);
            float docked720InputW = app.StagePreview.LastInputPromptMax.X - app.StagePreview.LastInputPromptMin.X;
            float docked720InputH = app.StagePreview.LastInputPromptMax.Y - app.StagePreview.LastInputPromptMin.Y;
            float docked720InputFont = app.StagePreview.LastInputFontSize;
            float docked720VisibleCenterY = (app.StagePreview.LastInputPromptMin.Y + app.StagePreview.LastInputPromptMax.Y) * 0.5f;
            Assert.True(app.StagePreview.LastInputPromptMax.Y <= app.StagePreview.LastOverlayDialogueTopEdgeY);

            // Switch to 360p tier -> wider responsive box proportion & larger relative font size, still never overlapping nameplate!
            app.SetPreviewResolution(MutePreviewResolution.P360);
            app.StepFrame();
            float docked360InputW = app.StagePreview.LastInputPromptMax.X - app.StagePreview.LastInputPromptMin.X;
            float docked360InputFont = app.StagePreview.LastInputFontSize;
            Assert.True(docked360InputW > docked720InputW * 1.25f);
            Assert.True(docked360InputFont > docked720InputFont * 1.20f);
            Assert.True(app.StagePreview.LastInputPromptMax.Y <= app.StagePreview.LastOverlayDialogueTopEdgeY);

            // Toggle CrispUi = false -> offscreen target renders at 640x360, yet on-screen overlay envelope MUST remain identical!
            app.SetPreviewCrispUi(false);
            app.StepFrame();
            float baked360InputW = app.StagePreview.LastInputPromptMax.X - app.StagePreview.LastInputPromptMin.X;
            float baked360TopEdge = app.StagePreview.LastOverlayDialogueTopEdgeY;
            Assert.Equal(docked360InputW, baked360InputW, 1);
            Assert.True(app.StagePreview.LastInputPromptMax.Y <= baked360TopEdge);

            // Enter 1920x1080 Fullscreen at 720p -> input card width, height, and font scale up substantially to match the fullscreen stage!
            app.SetPreviewCrispUi(true);
            app.SetPreviewResolution(MutePreviewResolution.P720);
            app.EnterFullscreenPlayLive();
            app.StepFrame();
            float fs720InputW = app.StagePreview.LastInputPromptMax.X - app.StagePreview.LastInputPromptMin.X;
            float fs720InputH = app.StagePreview.LastInputPromptMax.Y - app.StagePreview.LastInputPromptMin.Y;
            float fs720InputFont = app.StagePreview.LastInputFontSize;
            Assert.True(fs720InputW > docked720InputW * 1.35f);
            Assert.True(fs720InputH > docked720InputH * 1.25f);
            Assert.True(fs720InputFont > docked720InputFont * 1.35f);
            Assert.True(app.StagePreview.LastInputPromptMax.Y <= app.StagePreview.LastOverlayDialogueTopEdgeY);

            // Exit Fullscreen back to Docked 720p, restart Play Live at first `input_text`, and submit -> advances past `clear` onto second `input_text` (Dialogue Box hidden!)
            app.ExitFullscreenToInspect();
            app.StartPlayLive(restartFromBeginning: true);
            app.LivePlayer.AdvanceOrSkip(); // complete "Tell me your name first." typewriter
            app.LivePlayer.AdvanceOrSkip(); // step onto first `input_text hero`
            app.StepFrame();
            app.StepFrame();
            app.StagePreview.LiveInputText = "Kai";
            io.MousePos = app.StagePreview.LastInputConfirmButtonCenter;
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();
            app.StepFrame();

            // 3. Second `input_text` after `clear` (`LastDialogueUiVisible == false`):
            //    Prompt shifts downward to center comfortably in the full open stage instead of crowding the upper region!
            Assert.True(app.StagePreview.IsInputPromptVisible);
            Assert.False(app.StagePreview.LastDialogueUiVisible);
            float docked720ClearedInputCenterY = (app.StagePreview.LastInputPromptMin.Y + app.StagePreview.LastInputPromptMax.Y) * 0.5f;
            float stageCenterY = (app.StagePreview.LastStageMin.Y + app.StagePreview.LastStageMax.Y) * 0.5f;
            Assert.True(docked720ClearedInputCenterY > docked720VisibleCenterY + 15.0f);
            Assert.True(MathF.Abs(docked720ClearedInputCenterY - stageCenterY) < 25.0f);

            // Submit blank (keeps "Kai") -> advances onto "Which door should we open?" -> step onto first `input_choice` (Dialogue Box visible!)
            io.MousePos = app.StagePreview.LastInputConfirmButtonCenter;
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();
            app.LivePlayer.AdvanceOrSkip(); // finish "Which door should we open?" typewriter
            app.LivePlayer.AdvanceOrSkip(); // step onto first `input_choice`
            app.StepFrame();
            app.StepFrame();

            // 4. First `input_choice` with Dialogue Box + Speaker Nameplate visible:
            //    Verify 720p vs 360p vs Fullscreen scaling and strict non-overlap with nameplate!
            Assert.True(app.StagePreview.IsChoicePromptVisible);
            Assert.True(app.StagePreview.LastDialogueUiVisible);
            Assert.Equal(2, app.StagePreview.LastChoiceButtonRects.Count);
            var choice0Docked720 = app.StagePreview.LastChoiceButtonRects[0];
            var choice1Docked720 = app.StagePreview.LastChoiceButtonRects[1];
            float docked720ChoiceW = choice0Docked720.Max.X - choice0Docked720.Min.X;
            float docked720ChoiceH = choice0Docked720.Max.Y - choice0Docked720.Min.Y;
            float docked720ChoiceFont = app.StagePreview.LastChoiceFontSize;
            float docked720ChoiceStackCenterY = (choice0Docked720.Min.Y + choice1Docked720.Max.Y) * 0.5f;
            Assert.True(choice1Docked720.Max.Y <= app.StagePreview.LastOverlayDialogueTopEdgeY);

            app.SetPreviewResolution(MutePreviewResolution.P360);
            app.StepFrame();
            float docked360ChoiceW = app.StagePreview.LastChoiceButtonRects[0].Max.X - app.StagePreview.LastChoiceButtonRects[0].Min.X;
            Assert.True(docked360ChoiceW > docked720ChoiceW * 1.25f);
            Assert.True(app.StagePreview.LastChoiceButtonRects[1].Max.Y <= app.StagePreview.LastOverlayDialogueTopEdgeY);

            app.SetPreviewResolution(MutePreviewResolution.P720);
            app.EnterFullscreenPlayLive();
            app.StepFrame();
            var fsChoice0 = app.StagePreview.LastChoiceButtonRects[0];
            var fsChoice1 = app.StagePreview.LastChoiceButtonRects[1];
            float fs720ChoiceW = fsChoice0.Max.X - fsChoice0.Min.X;
            float fs720ChoiceH = fsChoice0.Max.Y - fsChoice0.Min.Y;
            Assert.True(fs720ChoiceW > docked720ChoiceW * 1.35f);
            Assert.True(fs720ChoiceH > docked720ChoiceH * 1.35f);
            Assert.True(app.StagePreview.LastChoiceFontSize > docked720ChoiceFont * 1.35f);
            Assert.True(fsChoice1.Max.Y <= app.StagePreview.LastOverlayDialogueTopEdgeY);

            // Exit Fullscreen back to Docked 720p, resume Play Live at first `input_choice`, and click choice #1 ("right") -> advances past `clear` onto second `input_choice` (Dialogue Box hidden!)
            app.ExitFullscreenToInspect();
            app.OpenScriptTabAtLine(scriptPath, lineIndex: 7);
            app.StartPlayLive(restartFromBeginning: false);
            app.StepFrame();
            app.StepFrame();
            io.MousePos = app.StagePreview.GetChoiceButtonCenter(1);
            io.MouseDown[0] = true;
            app.StepFrame();
            io.MouseDown[0] = false;
            app.StepFrame();
            app.StepFrame();

            // 5. Second `input_choice` after `clear` (`LastDialogueUiVisible == false`):
            //    Choice stack centers comfortably on the full stage instead of floating high above an invisible box!
            Assert.True(app.StagePreview.IsChoicePromptVisible);
            Assert.False(app.StagePreview.LastDialogueUiVisible);
            var clearedChoice0 = app.StagePreview.LastChoiceButtonRects[0];
            var clearedChoice1 = app.StagePreview.LastChoiceButtonRects[1];
            float clearedChoiceStackCenterY = (clearedChoice0.Min.Y + clearedChoice1.Max.Y) * 0.5f;
            Assert.True(clearedChoiceStackCenterY > docked720ChoiceStackCenterY + 15.0f);
            Assert.True(MathF.Abs(clearedChoiceStackCenterY - stageCenterY) < 25.0f);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void MuteRichText_StatelessTagScanningSurrogateGlyphsAndPresetColors_IsolateStateAndPreserveCodePoints()
    {
        // 1. Repeated & concurrent unclosed parameterized tag scans/slices must never leak state or contaminate ParseRuns
        System.Threading.Tasks.Parallel.For(0, 256, i =>
        {
            string unclosed = "[wave=0.25][shake=0.4][color=#ff5577]Hello world";
            Assert.Equal("[wave=0.25][shake=0.4][color=#ff5577]Hel", MuteRichText.SliceRichTextByVisibleChars(unclosed, 3));
            Assert.Equal(11, MuteRichText.CountVisibleCharacters(unclosed));
            Assert.Equal("Hello world", MuteRichText.StripRichTextTags(unclosed));

            var localRuns = new List<MuteRichTextRun>();
            MuteRichText.ParseRuns(unclosed, localRuns);
            Assert.Single(localRuns);
            Assert.Equal(0.25f, localRuns[0].WaveIntensity, 3);
            Assert.Equal(0.4f, localRuns[0].ShakeIntensity, 3);
            Assert.Equal(MuteRichText.PackAbgr(0xFF, 0x55, 0x77, 0xFF), localRuns[0].ColorAbgr);

            // Immediately parse plain text and unparameterized [wave] on the same thread -> zero residual stack contamination!
            MuteRichText.ParseRuns("Plain fast-path line", localRuns);
            Assert.Single(localRuns);
            Assert.Equal("Plain fast-path line", localRuns[0].Text);
            Assert.Equal(MuteTextStyleFlags.None, localRuns[0].Style);
            Assert.Null(localRuns[0].ColorAbgr);
            Assert.Equal(MuteRichText.DefaultAnimationIntensity, localRuns[0].WaveIntensity);

            MuteRichText.ParseRuns("[wave]Fresh[/wave]", localRuns);
            Assert.Single(localRuns);
            Assert.Equal(MuteRichText.DefaultAnimationIntensity, localRuns[0].WaveIntensity);
            Assert.Null(localRuns[0].ColorAbgr);
        });

        // 2. Shared MuteRichText.PresetColors matches TryParseColorAbgr (plus "grey" alias)
        Assert.True(MuteRichText.PresetColors.Count >= 10);
        foreach (var (name, abgr) in MuteRichText.PresetColors)
        {
            Assert.True(MuteRichText.TryParseColorAbgr(name, out uint parsed));
            Assert.Equal(abgr, parsed);
        }
        Assert.True(MuteRichText.TryParseColorAbgr("grey", out uint greyAbgr));
        Assert.True(MuteRichText.TryParseColorAbgr("gray", out uint grayAbgr));
        Assert.Equal(grayAbgr, greyAbgr);

        // 3. StagePreviewPanel.GetAnimatedGlyphString keeps UTF-16 surrogate pairs (e.g. 🌟) intact and caches ASCII strings
        string sampleWithAstral = "A🌟B";
        string g0 = StagePreviewPanel.GetAnimatedGlyphString(sampleWithAstral, 0, out int len0);
        string g0Repeat = StagePreviewPanel.GetAnimatedGlyphString("Another A", 0, out _);
        Assert.Equal(1, len0);
        Assert.Equal("A", g0);
        Assert.Same(g0, g0Repeat);

        string g1 = StagePreviewPanel.GetAnimatedGlyphString(sampleWithAstral, 1, out int len1);
        Assert.Equal(2, len1);
        Assert.Equal("🌟", g1);
        Assert.True(char.IsSurrogatePair(g1, 0));

        string g2 = StagePreviewPanel.GetAnimatedGlyphString(sampleWithAstral, 1 + len1, out int len2);
        Assert.Equal(1, len2);
        Assert.Equal("B", g2);
    }

    [Fact]
    public void ScriptEditorPanel_ColorPickerMidSessionUndoAndExternalEdit_ResyncsSpanOrAbortsSafelyWithoutCorruption()
    {
        string scriptPath = Path.Combine(Path.GetTempPath(), "color_undo_sync_" + Guid.NewGuid().ToString("N")[..8] + ".mscript");
        string initialLine = "\"Hello [color=red]world[/color]!\"";
        var tab = new OpenScriptTab
        {
            FullPath = scriptPath,
            FileName = Path.GetFileName(scriptPath),
            Parsed = MuteParser.Parse(initialLine, scriptPath)
        };
        tab.Lines.Add(initialLine);
        var editor = new ScriptEditorPanel();

        int argStart = initialLine.IndexOf("red", StringComparison.Ordinal);
        Assert.True(MuteRichText.TryParseColorAbgr("red", out uint redAbgr));

        editor.OpenColorPickerForTag(tab, line: 0, argStartCol: argStart, argLength: 3, packedAbgr: redAbgr, screenAnchorPos: float2.Zero);

        // 1. Drag picker to #ff0000 -> expands 3-char "red" to 7-char "#ff0000" (records 1st undo snapshot)
        Assert.True(editor.ApplyColorPickerSelection(tab, new float4(1.0f, 0.0f, 0.0f, 1.0f)));
        Assert.Equal("\"Hello [color=#ff0000]world[/color]!\"", tab.Lines[0]);

        // Second drag event within same session coalesces into same undo step
        Assert.True(editor.ApplyColorPickerSelection(tab, new float4(1.0f, 0.2f, 0.0f, 1.0f)));
        Assert.Equal("\"Hello [color=#ff3300]world[/color]!\"", tab.Lines[0]);

        // 2. Mid-session Undo reverts line back to 3-char "red" while picker popup remains open!
        Assert.True(tab.Undo());
        Assert.Equal(initialLine, tab.Lines[0]);

        // 3. Picking #00ff88 after mid-session Undo re-syncs argLength=3 instead of eating "]world" with stale length=7!
        Assert.True(editor.ApplyColorPickerSelection(tab, new float4(0.0f, 1.0f, 0.53333336f, 1.0f)));
        Assert.Equal("\"Hello [color=#00ff88]world[/color]!\"", tab.Lines[0]);

        // And it started a clean post-undo session so Undo reverts #00ff88 cleanly back to "red"
        Assert.True(tab.Undo());
        Assert.Equal(initialLine, tab.Lines[0]);

        // 4. External edit that removes/shifts the [color=...] tag aborts ApplyColorPickerSelection safely without corrupting text
        tab.ReplaceSpanOnLine(0, 0, tab.Lines[0].Length, "\"Plain line with no color tag\"", recordUndo: true);
        Assert.False(editor.ApplyColorPickerSelection(tab, new float4(0.2f, 0.4f, 0.8f, 1.0f)));
        Assert.Equal("\"Plain line with no color tag\"", tab.Lines[0]);
    }

    [Fact]
    public void MuteRichText_SurrogatePairs_CountSliceAndWrapAtomicallyWithoutLoneSurrogates()
    {
        static void AssertNoLoneSurrogates(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]))
                {
                    Assert.True(i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]), $"Lone high surrogate at index {i} in '{s}'.");
                    i++;
                }
                else
                {
                    Assert.False(char.IsLowSurrogate(s[i]), $"Lone low surrogate at index {i} in '{s}'.");
                }
            }
        }

        // 1. CountVisibleCharacters treats astral surrogate pairs (🌟 = U+1F31F) as 1 visible glyph
        const string styledAstral = "[wave]A🌟B[/wave]";
        Assert.Equal(3, MuteRichText.CountVisibleCharacters(styledAstral));

        // 2. SliceRichTextByVisibleChars and SlicePlainTextByVisibleScalars step atomically over surrogate pairs
        Assert.Equal("[wave]A", MuteRichText.SliceRichTextByVisibleChars(styledAstral, 1));
        Assert.Equal("[wave]A🌟", MuteRichText.SliceRichTextByVisibleChars(styledAstral, 2));
        Assert.Equal("[wave]A🌟B[/wave]", MuteRichText.SliceRichTextByVisibleChars(styledAstral, 3));
        Assert.Equal("[wave]A🌟[/wave]", MuteRichText.SliceRichTextByVisibleChars("[wave]A🌟[/wave]", 2));

        string slicedPlain = MuteRichText.SlicePlainTextByVisibleScalars("A🌟B🚀C", 4, out int consumedScalars);
        Assert.Equal(4, consumedScalars);
        Assert.Equal("A🌟B🚀", slicedPlain);
        AssertNoLoneSurrogates(slicedPlain);

        // 3. WrapStyledDialogueBoxRows breaks long emoji runs by maxCharsPerRow, pixel maxWidth, and maxTotalChars without splitting pairs
        string emojiBurst = "[color=#ffcc00][wave]🌟🚀🎭🔥💎🌈⚡🎵🍀🦊🌙☀️🍎🎲🎯[/wave][/color]";
        var rows = new List<MuteRichTextRow>();
        bool truncated = MuteRichText.WrapStyledDialogueBoxRows(
            emojiBurst,
            maxWidth: 64.0f,
            measureWidth: (str, _) =>
            {
                AssertNoLoneSurrogates(str);
                return MuteRichText.CountVisibleCharacters(str) * 14.0f;
            },
            outputRows: rows,
            maxCharsPerRow: 10,
            maxRows: 3,
            maxTotalChars: 12);

        Assert.True(truncated);
        Assert.Equal(3, rows.Count);

        int totalRowScalars = 0;
        foreach (var row in rows)
        {
            AssertNoLoneSurrogates(row.PlainText);
            Assert.Equal(MuteRichText.CountVisibleCharacters(row.PlainText), row.VisibleCharCount);
            totalRowScalars += row.VisibleCharCount;

            for (int r = 0; r < row.Runs.Count; r++)
            {
                string runText = row.Runs[r].Text;
                AssertNoLoneSurrogates(runText);

                // Simulate StagePreviewPanel typewriter partial slicing across every visible scalar boundary
                for (int reveal = 0; reveal <= row.VisibleCharCount; reveal++)
                {
                    string partial = MuteRichText.SlicePlainTextByVisibleScalars(runText, reveal, out _);
                    AssertNoLoneSurrogates(partial);
                }
            }
        }

        Assert.Equal(12, totalRowScalars);
    }
}
