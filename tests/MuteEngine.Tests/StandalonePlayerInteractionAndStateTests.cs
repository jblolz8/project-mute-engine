using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Persistence;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Player;
using MuteEngine.Runtime.Audio;
using MuteEngine.Runtime.Stage;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MuteEngine.Tests;

[Collection("HeadlessImGui")]
public sealed class StandalonePlayerInteractionAndStateTests
{
    private static string CreateTempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), prefix + "_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WriteSolidPng(string path, int w, int h, byte r, byte g, byte b, byte a = 255)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var img = new Image<Rgba32>(w, h, new Rgba32(r, g, b, a));
        img.SaveAsPng(path);
    }

    private static void WriteSilentWav(string path, int sampleRate = 22050, double seconds = 0.25)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        int totalSamples = Math.Max(1, (int)(sampleRate * seconds));
        int dataBytes = totalSamples * 2;
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs);
        bw.Write("RIFF"u8.ToArray());
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8.ToArray());
        bw.Write("fmt "u8.ToArray());
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8.ToArray());
        bw.Write(dataBytes);
        bw.Write(new byte[dataBytes]);
    }

    private static MuteProject CreateScriptProject(
        string rootDir,
        string title,
        string scriptBody,
        int baseWidth = 1280,
        int baseHeight = 720,
        string passphrase = "interaction-test-key")
    {
        var project = MuteProject.CreateNew(rootDir, title);
        project.Settings.BaseWidth = baseWidth;
        project.Settings.BaseHeight = baseHeight;
        project.Settings.ArchivePassphrase = passphrase;
        project.SaveProjectMetadata();

        string mainScriptPath = Path.Combine(project.RootDirectory, project.Settings.EntryScript.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(mainScriptPath)!);
        File.WriteAllText(mainScriptPath, scriptBody);

        project.RefreshAssetRegistry();
        return project;
    }

    private static ImGuiContextPtr CreateHeadlessImGuiContext()
    {
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);
        var io = ImGui.GetIO();
        io.IniFilename = null;
        io.DisplaySize = new float2(1280.0f, 720.0f);
        io.DeltaTime = 1.0f / 60.0f;
        io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;
        io.Fonts.AddFontDefault(default);
        return ctx;
    }

    private static void AssertValidStageRect(MutePlayerApp app, int fbW, int fbH)
    {
        Assert.True(float.IsFinite(app.LastStageMin.X) && float.IsFinite(app.LastStageMin.Y));
        Assert.True(float.IsFinite(app.LastStageMax.X) && float.IsFinite(app.LastStageMax.Y));
        Assert.True(app.LastStageMax.X > app.LastStageMin.X, $"Expected positive stage width, got {app.LastStageMin.X}..{app.LastStageMax.X}");
        Assert.True(app.LastStageMax.Y > app.LastStageMin.Y, $"Expected positive stage height, got {app.LastStageMin.Y}..{app.LastStageMax.Y}");
        Assert.True(app.LastStageMin.X >= -0.01f && app.LastStageMin.Y >= -0.01f);
        Assert.True(app.LastStageMax.X <= fbW + 0.01f && app.LastStageMax.Y <= fbH + 0.01f);
    }

    private static void ClickRectViaImGui(ImGuiIOPtr io, (float2 Min, float2 Max) rect, ref double clock, MutePlayerApp app)
    {
        float2 center = (rect.Min + rect.Max) * 0.5f;
        io.AddMousePosEvent(center.X, center.Y);
        clock += 0.016;
        app.StepFrame();

        io.AddMouseButtonEvent(0, true);
        clock += 0.016;
        app.StepFrame();

        io.AddMouseButtonEvent(0, false);
        clock += 0.016;
        app.StepFrame();
    }

    [Fact]
    public void MutePlayerApp_InteractiveGuards_GraceCutoff_MouseClickDuringGrace_EscStack_HideUi_AndEmptyScriptEof()
    {
        string tempRoot = CreateTempDir("mute_player_guards");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            // Part A: Empty script (0 playable beats) must return immediately to Title and not strand on blank Playing
            string emptyProjDir = Path.Combine(tempRoot, "empty_proj");
            var emptyProj = CreateScriptProject(
                emptyProjDir,
                "Empty Script Game",
                "// comment only\nchar mina = \"Mina\"");
            var emptyIndex = MuteProjectScriptIndex.Build(emptyProj);

            string emptyDataDir = Path.Combine(tempRoot, "empty_data");
            using (var emptyAudio = new MuteAudioService(enableHardwareAudio: false))
            using (var emptyRenderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) })
            using (var emptyApp = new MutePlayerApp(
                window: null,
                renderer: emptyRenderer,
                audio: emptyAudio,
                project: emptyProj,
                scriptIndex: emptyIndex,
                saveStore: new MuteSaveStore(Path.Combine(emptyDataDir, "saves")),
                persistentStore: MutePersistentStore.LoadFromDirectory(emptyDataDir),
                preferences: MutePlayerPreferences.Load(emptyDataDir),
                clockSeconds: () => 1.0))
            {
                emptyApp.StepFrame();
                emptyApp.StartNewGame();
                Assert.Equal(MutePlayerScreen.Title, emptyApp.Screen);
                Assert.False(emptyApp.LivePlayer.IsActive);
            }

            // Part B: Interactive guards on a packed .mpak project
            string srcProjDir = Path.Combine(tempRoot, "partb_src");
            const string scriptBody = """
                char mina = "Mina"
                route = ""
                hero = ""

                *bg.cabin bgm.train_hum*
                mina "First beat."
                "Second beat."

                input_choice route [
                  "window": "Look out"
                  "corridor": "Walk hall"
                ]

                if route == "window" {
                  "Window branch."
                } else {
                  "Corridor branch."
                }

                input_text hero
                "Final beat {hero}."
                """;
            var srcProj = CreateScriptProject(srcProjDir, "Guards Test VN", scriptBody, 1280, 720, "guards-key");
            WriteSolidPng(Path.Combine(srcProj.BackgroundsDirectory, "cabin.png"), 64, 36, 45, 35, 30);
            WriteSilentWav(Path.Combine(srcProj.BgmDirectory, "train_hum.wav"));
            srcProj.RefreshAssetRegistry();

            string mpakPath = Path.Combine(tempRoot, "guards.mpak");
            MuteArchivePacker.PackProject(srcProj, mpakPath);
            Directory.Delete(srcProjDir, recursive: true);

            string dataDir = Path.Combine(tempRoot, "partb_data");
            string savesDir = Path.Combine(dataDir, "saves");

            using var provider = MpakMuteAssetProvider.Open(mpakPath, "guards-key");
            var project = MuteProject.LoadFromAssetProvider(provider);
            var scriptIndex = MuteProjectScriptIndex.Build(project);
            var saveStore = new MuteSaveStore(savesDir);
            var persistentStore = MutePersistentStore.LoadFromDirectory(dataDir);
            var prefs = MutePlayerPreferences.Load(dataDir);

            double clock = 1.0;
            bool fullscreenState = false;
            int fullscreenCallbacks = 0;

            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            using var playerApp = new MutePlayerApp(
                window: null,
                renderer: renderer,
                audio: audio,
                project: project,
                scriptIndex: scriptIndex,
                saveStore: saveStore,
                persistentStore: persistentStore,
                preferences: prefs,
                clockSeconds: () => clock,
                onSetFullscreen: fs =>
                {
                    fullscreenState = fs;
                    fullscreenCallbacks++;
                });

            // Title screen save guards
            playerApp.StepFrame();
            Assert.Equal(MutePlayerScreen.Title, playerApp.Screen);
            Assert.False(playerApp.QuickSave());
            Assert.False(playerApp.SaveToSlot("slot_1"));
            Assert.Empty(saveStore.ListSlots());

            // Start new game -> Beat 0 guards
            playerApp.StartNewGame();
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerScreen.Playing, playerApp.Screen);
            Assert.Contains("First beat.", playerApp.LivePlayer.FullBoxDialogueText);
            Assert.False(playerApp.LivePlayer.CanRollback);

            Assert.False(playerApp.QuickLoad());
            Assert.Contains("No Quick Save found", playerApp.LastToastMessage ?? string.Empty);
            Assert.Contains("First beat.", playerApp.LivePlayer.FullBoxDialogueText);

            var io = ImGui.GetIO();
            float2 stageCenter = (playerApp.LastStageMin + playerApp.LastStageMax) * 0.5f;
            io.AddMousePosEvent(stageCenter.X, stageCenter.Y);
            clock += 0.016;
            playerApp.StepFrame();

            playerApp.EnqueueKey(GlfwKey.PageUp);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Contains("First beat.", playerApp.LivePlayer.FullBoxDialogueText);

            io.AddMouseWheelEvent(0.0f, 0.05f);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Contains("First beat.", playerApp.LivePlayer.FullBoxDialogueText);

            io.AddMouseWheelEvent(0.0f, 1.0f);
            clock += 0.016;
            playerApp.StepFrame();
            io.AddMouseWheelEvent(0.0f, 0.0f);
            Assert.Contains("First beat.", playerApp.LivePlayer.FullBoxDialogueText);

            // Hide-UI safe unhide via Space and Right-Click
            playerApp.EnqueueKey(GlfwKey.Tab);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.IsUiHidden);

            playerApp.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.False(playerApp.IsUiHidden);
            Assert.Contains("First beat.", playerApp.LivePlayer.FullBoxDialogueText);

            playerApp.EnqueueKey(GlfwKey.Tab);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.IsUiHidden);

            io.AddMousePosEvent(stageCenter.X, stageCenter.Y);
            io.AddMouseButtonEvent(1, true);
            clock += 0.016;
            playerApp.StepFrame();
            io.AddMouseButtonEvent(1, false);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.False(playerApp.IsUiHidden);
            Assert.Equal(MutePlayerOverlay.None, playerApp.Overlay);

            // Esc 4-level unwind stack: PendingOverwrite -> SaveGrid -> HideUI -> PauseMenu
            Assert.True(playerApp.SaveToSlot("slot_1"));
            playerApp.OpenOverlay(MutePlayerOverlay.SaveGrid);
            playerApp.RequestSaveToSlotWithOverwriteGuard("slot_1");
            Assert.Equal("slot_1", playerApp.PendingOverwriteSlotId);
            Assert.Equal(MutePlayerOverlay.SaveGrid, playerApp.Overlay);

            playerApp.EnqueueKey(GlfwKey.Escape);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Null(playerApp.PendingOverwriteSlotId);
            Assert.Equal(MutePlayerOverlay.SaveGrid, playerApp.Overlay);

            playerApp.EnqueueKey(GlfwKey.Escape);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerOverlay.None, playerApp.Overlay);

            playerApp.EnqueueKey(GlfwKey.Tab);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.IsUiHidden);

            playerApp.EnqueueKey(GlfwKey.Escape);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.False(playerApp.IsUiHidden);
            Assert.Equal(MutePlayerOverlay.None, playerApp.Overlay);

            playerApp.EnqueueKey(GlfwKey.Escape);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerOverlay.PauseMenu, playerApp.Overlay);

            playerApp.CloseOverlay();
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerOverlay.None, playerApp.Overlay);

            // Advance to Beat 1 and finish its typewriter
            if (playerApp.LivePlayer.IsAnimating)
            {
                playerApp.EnqueueKey(GlfwKey.Space);
                clock += 0.016;
                playerApp.StepFrame();
            }
            playerApp.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Contains("Second beat.", playerApp.LivePlayer.FullBoxDialogueText);

            if (playerApp.LivePlayer.IsAnimating)
            {
                playerApp.EnqueueKey(GlfwKey.Space);
                clock += 0.016;
                playerApp.StepFrame();
            }
            Assert.True(playerApp.LivePlayer.WaitingForBeatClick);

            // At clock = 10.0, double Space advances into input_choice and absorbs 2nd Space under 250ms grace
            clock = 10.0;
            playerApp.EnqueueKey(GlfwKey.Space);
            playerApp.EnqueueKey(GlfwKey.Space);
            playerApp.StepFrame();

            Assert.True(playerApp.LivePlayer.WaitingForChoiceInput);
            Assert.True(playerApp.IsChoiceKeyboardConfirmLocked);
            Assert.Equal(2, playerApp.LastChoiceButtonRects.Count);

            // At clock = 10.249 (< 0.250): confirm keys, out-of-range digits, and Tab are all blocked
            clock = 10.249;
            Assert.True(playerApp.IsChoiceKeyboardConfirmLocked);
            playerApp.EnqueueKey(GlfwKey.Space);
            playerApp.EnqueueKey(GlfwKey.Enter);
            playerApp.EnqueueKey(GlfwKey.KpEnter);
            playerApp.EnqueueKey((GlfwKey)'0');
            playerApp.EnqueueKey((GlfwKey)'3');
            playerApp.EnqueueKey((GlfwKey)'9');
            playerApp.EnqueueKey(GlfwKey.Kp9);
            playerApp.EnqueueKey(GlfwKey.Tab);
            playerApp.StepFrame();

            Assert.True(playerApp.LivePlayer.WaitingForChoiceInput);
            Assert.True(playerApp.IsChoiceKeyboardConfirmLocked);
            Assert.False(playerApp.IsUiHidden);

            // Mouse click on choice[1] during < 250ms grace submits immediately with zero click-bleed
            float2 choice1Center = (playerApp.LastChoiceButtonRects[1].Min + playerApp.LastChoiceButtonRects[1].Max) * 0.5f;
            io.AddMousePosEvent(choice1Center.X, choice1Center.Y);
            clock = 10.2491;
            playerApp.StepFrame();

            io.AddMouseButtonEvent(0, true);
            clock = 10.2492;
            playerApp.StepFrame();

            io.AddMouseButtonEvent(0, false);
            clock = 10.2493;
            playerApp.StepFrame();

            Assert.False(playerApp.LivePlayer.WaitingForChoiceInput);
            Assert.False(playerApp.LivePlayer.WaitingForTextInput);
            Assert.Contains("Corridor branch.", playerApp.LivePlayer.FullBoxDialogueText);

            // Roll back onto input_choice, advance +1.0, cycle PageUp/PageDown to verify grace re-arm, Up wrap, +0.250 unlock, KpEnter
            playerApp.EnqueueKey(GlfwKey.PageUp);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.LivePlayer.WaitingForChoiceInput);

            clock += 1.0;
            playerApp.StepFrame();
            Assert.False(playerApp.IsChoiceKeyboardConfirmLocked);

            playerApp.EnqueueKey(GlfwKey.PageUp);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.False(playerApp.LivePlayer.WaitingForChoiceInput);

            io.AddMousePosEvent(playerApp.LastStageMin.X + 10.0f, playerApp.LastStageMin.Y + 10.0f);
            playerApp.EnqueueKey(GlfwKey.PageDown);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.LivePlayer.WaitingForChoiceInput);
            Assert.True(playerApp.IsChoiceKeyboardConfirmLocked);

            playerApp.EnqueueKey(GlfwKey.Up); // wraps choice index 0 -> 1
            clock += 0.016;
            playerApp.StepFrame();

            clock += MutePlayerApp.ChoiceConfirmGraceSeconds;
            playerApp.StepFrame();
            Assert.False(playerApp.IsChoiceKeyboardConfirmLocked);

            playerApp.EnqueueKey(GlfwKey.KpEnter);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.False(playerApp.LivePlayer.WaitingForChoiceInput);
            Assert.Contains("Corridor branch.", playerApp.LivePlayer.FullBoxDialogueText);

            // Advance into input_text
            if (playerApp.LivePlayer.IsAnimating)
            {
                playerApp.EnqueueKey(GlfwKey.Space);
                clock += 0.016;
                playerApp.StepFrame();
            }
            playerApp.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.LivePlayer.WaitingForTextInput);

            // On open prompt: Backspace when empty must not throw, Tab must not hide UI
            playerApp.EnqueueKey(GlfwKey.Backspace);
            playerApp.EnqueueKey(GlfwKey.Tab);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.LivePlayer.WaitingForTextInput);
            Assert.False(playerApp.IsUiHidden);

            // Cycle PauseMenu so ImGui releases InputText WantTextInput, allowing MutePlayerApp queue path to consume 30 chars + Enter
            playerApp.EnqueueKey(GlfwKey.Escape);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerOverlay.PauseMenu, playerApp.Overlay);

            playerApp.EnqueueKey(GlfwKey.Escape);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerOverlay.None, playerApp.Overlay);
            Assert.False(io.WantTextInput);

            for (int i = 0; i < 30; i++)
                playerApp.EnqueueChar('x');
            playerApp.EnqueueKey(GlfwKey.Enter);
            clock += 0.016;
            playerApp.StepFrame();

            string expectedHero = new string('x', MuteStoryEvaluator.MaxSubmittedInputLength);
            Assert.False(playerApp.LivePlayer.WaitingForTextInput);
            Assert.Contains($"Final beat {expectedHero}.", playerApp.LivePlayer.FullBoxDialogueText);
            Assert.Equal(expectedHero, playerApp.LivePlayer.CurrentStage.Variables["hero"].StringValue);

            // F11 fullscreen toggle persists Preferences.Fullscreen and invokes onSetFullscreen
            playerApp.EnqueueKey(GlfwKey.F11);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.IsFullscreen);
            Assert.True(fullscreenState);
            Assert.Equal(1, fullscreenCallbacks);
            Assert.True(playerApp.Preferences.Fullscreen);

            var reloadedPrefs = MutePlayerPreferences.Load(dataDir);
            Assert.True(reloadedPrefs.Fullscreen);

            // Dispose twice to verify idempotency and persistent store flush
            persistentStore.SetValue("dispose_flush_probe", MuteValue.FromBool(true));
            playerApp.Dispose();
            playerApp.Dispose();

            var reloadedPersistent = MutePersistentStore.LoadFromDirectory(dataDir);
            Assert.True(reloadedPersistent.TryGetValue("dispose_flush_probe", out var probeVal));
            Assert.True(probeVal.BoolValue);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void MutePlayerApp_BranchingRollback_RearmsChoiceGrace_ResetsAudio_TruncatesBacklog_AndGuardsUnseenSkip()
    {
        string tempRoot = CreateTempDir("mute_player_branch");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            string srcProjDir = Path.Combine(tempRoot, "branch_src");
            const string scriptBody = """
                route = ""
                *bgm.train_hum sfx.bell* "Boarding the train."

                input_choice route [
                  "a": "Route A",
                  "b": "Route B"
                ]

                if route == "a" {
                  *bgm.theme_a sfx.sfx_a* "On route A."
                  "Route A end."
                  "Unseen epilogue."
                } else {
                  *bgm.theme_b sfx.sfx_b* "On route B."
                  "Route B end."
                }
                """;
            var srcProj = CreateScriptProject(srcProjDir, "Branching Rollback VN", scriptBody, 1280, 720, "branch-key");
            WriteSilentWav(Path.Combine(srcProj.BgmDirectory, "train_hum.wav"));
            WriteSilentWav(Path.Combine(srcProj.BgmDirectory, "theme_a.wav"));
            WriteSilentWav(Path.Combine(srcProj.BgmDirectory, "theme_b.wav"));
            WriteSilentWav(Path.Combine(srcProj.SfxDirectory, "bell.wav"));
            WriteSilentWav(Path.Combine(srcProj.SfxDirectory, "sfx_a.wav"));
            WriteSilentWav(Path.Combine(srcProj.SfxDirectory, "sfx_b.wav"));
            srcProj.RefreshAssetRegistry();

            string mpakPath = Path.Combine(tempRoot, "branch.mpak");
            MuteArchivePacker.PackProject(srcProj, mpakPath);
            Directory.Delete(srcProjDir, recursive: true);

            string dataDir = Path.Combine(tempRoot, "branch_data");
            string savesDir = Path.Combine(dataDir, "saves");

            using var provider = MpakMuteAssetProvider.Open(mpakPath, "branch-key");
            var project = MuteProject.LoadFromAssetProvider(provider);
            var scriptIndex = MuteProjectScriptIndex.Build(project);
            var saveStore = new MuteSaveStore(savesDir);
            var persistentStore = MutePersistentStore.LoadFromDirectory(dataDir);
            var prefs = MutePlayerPreferences.Load(dataDir);
            prefs.SkipUnseenText = false;

            double clock = 20.0;
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            using var playerApp = new MutePlayerApp(
                window: null,
                renderer: renderer,
                audio: audio,
                project: project,
                scriptIndex: scriptIndex,
                saveStore: saveStore,
                persistentStore: persistentStore,
                preferences: prefs,
                clockSeconds: () => clock);

            playerApp.StepFrame();
            playerApp.StartNewGame();
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Contains("Boarding the train.", playerApp.LivePlayer.FullBoxDialogueText);
            Assert.Equal("train_hum", audio.CurrentBgmKey);
            Assert.Equal("bell", audio.LastPlayedSfxKey);

            // Advance past Beat 0 to input_choice
            if (playerApp.LivePlayer.IsAnimating)
            {
                playerApp.EnqueueKey(GlfwKey.Space);
                clock += 0.016;
                playerApp.StepFrame();
            }
            playerApp.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.LivePlayer.WaitingForChoiceInput);

            // Wait past grace and choose "a"
            clock += 0.30;
            playerApp.StepFrame();
            playerApp.EnqueueKey(GlfwKey.Enter);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Contains("On route A.", playerApp.LivePlayer.FullBoxDialogueText);
            Assert.Equal("theme_a", audio.CurrentBgmKey);
            Assert.Equal("sfx_a", audio.LastPlayedSfxKey);

            // Advance to "Route A end." (do not advance to "Unseen epilogue.")
            if (playerApp.LivePlayer.IsAnimating)
            {
                playerApp.EnqueueKey(GlfwKey.Space);
                clock += 0.016;
                playerApp.StepFrame();
            }
            playerApp.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Contains("Route A end.", playerApp.LivePlayer.FullBoxDialogueText);

            // Enable Auto
            playerApp.EnqueueKey(GlfwKey.A);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.LivePlayer.AutoReadEnabled);

            int sfxCountBeforeRollback = audio.SfxPlayCount;

            // Roll back twice through "On route A." onto input_choice
            playerApp.EnqueueKey(GlfwKey.PageUp);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Contains("On route A.", playerApp.LivePlayer.FullBoxDialogueText);

            playerApp.EnqueueKey(GlfwKey.PageUp);
            clock += 0.016;
            playerApp.StepFrame();

            Assert.False(playerApp.LivePlayer.AutoReadEnabled);
            Assert.False(playerApp.IsSkipToggled);
            Assert.True(playerApp.LivePlayer.WaitingForChoiceInput);
            Assert.True(playerApp.LivePlayer.CanRollForward);
            Assert.Equal("train_hum", audio.CurrentBgmKey);
            Assert.Equal(sfxCountBeforeRollback, audio.SfxPlayCount);
            Assert.True(playerApp.IsChoiceKeyboardConfirmLocked);

            // Grace lock re-armed on rollback: Space + Enter at +0.05s must not commit
            clock += 0.05;
            playerApp.EnqueueKey(GlfwKey.Space);
            playerApp.EnqueueKey(GlfwKey.Enter);
            playerApp.StepFrame();
            Assert.True(playerApp.LivePlayer.WaitingForChoiceInput);
            Assert.True(playerApp.IsChoiceKeyboardConfirmLocked);

            // Advance +0.25s, select Down + Enter -> commits "b" ("Route B"), truncates future Route A
            clock += 0.25;
            playerApp.StepFrame();
            Assert.False(playerApp.IsChoiceKeyboardConfirmLocked);

            playerApp.EnqueueKey(GlfwKey.Down);
            playerApp.EnqueueKey(GlfwKey.Enter);
            clock += 0.016;
            playerApp.StepFrame();

            Assert.False(playerApp.LivePlayer.CanRollForward);
            Assert.Equal("theme_b", audio.CurrentBgmKey);
            Assert.Equal("sfx_b", audio.LastPlayedSfxKey);
            Assert.Contains("On route B.", playerApp.LivePlayer.FullBoxDialogueText);
            Assert.Contains(playerApp.LivePlayer.History, h => h.Kind == MuteHistoryEntryKind.Choice && h.PlainText.Contains("Route B"));
            Assert.DoesNotContain(playerApp.LivePlayer.History, h =>
                h.PlainText.Contains("Route A") ||
                h.PlainText.Contains("On route A.") ||
                h.PlainText.Contains("Route A end."));

            // Backlog open/close via H / Esc
            playerApp.EnqueueKey(GlfwKey.H);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerOverlay.Backlog, playerApp.Overlay);

            playerApp.EnqueueKey(GlfwKey.Escape);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerOverlay.None, playerApp.Overlay);

            // Return to Title, Start New Game, test Auto/Skip mutual exclusion via HUD click and Skip-Seen-Only guard
            playerApp.ReturnToTitle();
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerScreen.Title, playerApp.Screen);

            playerApp.StartNewGame();
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Contains("Boarding the train.", playerApp.LivePlayer.FullBoxDialogueText);

            playerApp.EnqueueKey(GlfwKey.A);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.LivePlayer.AutoReadEnabled);

            Assert.True(playerApp.LastHudButtonRects.TryGetValue("Skip", out var skipRect));
            var io = ImGui.GetIO();
            ClickRectViaImGui(io, skipRect, ref clock, playerApp);

            Assert.True(playerApp.IsSkipToggled);
            Assert.False(playerApp.LivePlayer.AutoReadEnabled);
            Assert.Contains("Boarding the train.", playerApp.LivePlayer.FullBoxDialogueText);

            // Step 15 frames: skips seen Beat 0 and stops cleanly at input_choice
            for (int i = 0; i < 15; i++)
            {
                clock += 0.10;
                playerApp.StepFrame();
            }
            Assert.True(playerApp.LivePlayer.WaitingForChoiceInput);

            // Choose "a" with Skip still active: fast-forwards across seen beats ("On route A.", "Route A end.")
            // and stops cleanly ON unseen "Unseen epilogue." without blowing past it!
            clock += 0.30;
            playerApp.StepFrame();
            playerApp.EnqueueKey(GlfwKey.Enter);
            clock += 0.016;
            playerApp.StepFrame();

            for (int i = 0; i < 15; i++)
            {
                clock += 0.10;
                playerApp.StepFrame();
            }

            Assert.Equal(MutePlayerScreen.Playing, playerApp.Screen);
            Assert.Contains("Unseen epilogue.", playerApp.LivePlayer.FullBoxDialogueText);
            Assert.False(playerApp.LivePlayer.CanSkipCurrentBeat);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void MutePlayerApp_TextInputDraftState_ClearsAcrossTitleResetAndSlotLoad()
    {
        string tempRoot = CreateTempDir("mute_player_input_draft");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            string projDir = Path.Combine(tempRoot, "proj");
            const string scriptBody = """
                input_text hero
                char mina = "Mina"
                mina "Hello, {hero}."
                """;
            var project = CreateScriptProject(projDir, "Input Draft Reset VN", scriptBody);
            var scriptIndex = MuteProjectScriptIndex.Build(project);

            string dataDir = Path.Combine(tempRoot, "data");
            string savesDir = Path.Combine(dataDir, "saves");
            double clock = 1.0;

            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            using var playerApp = new MutePlayerApp(
                window: null,
                renderer: renderer,
                audio: audio,
                project: project,
                scriptIndex: scriptIndex,
                saveStore: new MuteSaveStore(savesDir),
                persistentStore: MutePersistentStore.LoadFromDirectory(dataDir),
                preferences: MutePlayerPreferences.Load(dataDir),
                clockSeconds: () => clock);

            playerApp.StartNewGame();
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.LivePlayer.WaitingForTextInput);

            // Step one frame so InputText takes ImGui keyboard focus, then type uncommitted draft "Old" via ImGui
            clock += 0.016;
            playerApp.StepFrame();
            var io = ImGui.GetIO();
            io.AddInputCharacter('O');
            io.AddInputCharacter('l');
            io.AddInputCharacter('d');
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.LivePlayer.WaitingForTextInput);

            Assert.True(playerApp.SaveToSlot("slot_1"));
            playerApp.ReturnToTitle();
            // Step 2 Title frames so ImGui clears WantTextInput cleanly before returning to Playing
            clock += 0.016;
            playerApp.StepFrame();
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerScreen.Title, playerApp.Screen);
            Assert.False(ImGui.GetIO().WantTextInput);

            // Load slot_1, immediately queue 'N' + Enter: draft must be clean ("Hello, N.", NOT "Hello, OldN.")
            Assert.True(playerApp.LoadFromSlot("slot_1"));
            playerApp.EnqueueChar('N');
            playerApp.EnqueueKey(GlfwKey.Enter);
            clock += 0.016;
            playerApp.StepFrame();

            Assert.False(playerApp.LivePlayer.WaitingForTextInput);
            Assert.Contains("Hello, N.", playerApp.LivePlayer.FullBoxDialogueText);

            // ReturnToTitle -> StartNewGame, immediately queue 'Z' + Enter: draft must be clean ("Hello, Z.")
            playerApp.ReturnToTitle();
            clock += 0.016;
            playerApp.StepFrame();
            clock += 0.016;
            playerApp.StepFrame();

            playerApp.StartNewGame();
            playerApp.EnqueueChar('Z');
            playerApp.EnqueueKey(GlfwKey.Enter);
            clock += 0.016;
            playerApp.StepFrame();

            Assert.False(playerApp.LivePlayer.WaitingForTextInput);
            Assert.Contains("Hello, Z.", playerApp.LivePlayer.FullBoxDialogueText);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void MutePlayerApp_NarrowViewportOnTitleScreen_DoesNotThrowClampException()
    {
        string tempRoot = CreateTempDir("mute_player_narrow_title");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            string projDir = Path.Combine(tempRoot, "proj");
            var project = CreateScriptProject(projDir, "Narrow Title VN", "\"Hello.\"", baseWidth: 1280, baseHeight: 720);
            var scriptIndex = MuteProjectScriptIndex.Build(project);
            string dataDir = Path.Combine(tempRoot, "data");
            double clock = 1.0;

            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            using var playerApp = new MutePlayerApp(
                window: null,
                renderer: renderer,
                audio: audio,
                project: project,
                scriptIndex: scriptIndex,
                saveStore: new MuteSaveStore(Path.Combine(dataDir, "saves")),
                persistentStore: MutePersistentStore.LoadFromDirectory(dataDir),
                preferences: MutePlayerPreferences.Load(dataDir),
                clockSeconds: () => clock);

            int2[] narrowSizes = [new int2(240, 180), new int2(200, 150), new int2(5, 5)];
            foreach (var size in narrowSizes)
            {
                renderer.FramebufferSize = size;
                clock += 0.016;
                playerApp.StepFrame();
                Assert.Equal(MutePlayerScreen.Title, playerApp.Screen);
                AssertValidStageRect(playerApp, size.X, size.Y);
            }
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void MutePlayerApp_NarrowViewportOnTextInputOverlay_DoesNotThrowClampException()
    {
        string tempRoot = CreateTempDir("mute_player_narrow_input");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            string projDir = Path.Combine(tempRoot, "proj");
            const string scriptBody = """
                input_text hero
                "Hi {hero}."
                """;
            var project = CreateScriptProject(projDir, "Narrow Input VN", scriptBody, baseWidth: 1280, baseHeight: 720);
            var scriptIndex = MuteProjectScriptIndex.Build(project);
            string dataDir = Path.Combine(tempRoot, "data");
            double clock = 1.0;

            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            using var playerApp = new MutePlayerApp(
                window: null,
                renderer: renderer,
                audio: audio,
                project: project,
                scriptIndex: scriptIndex,
                saveStore: new MuteSaveStore(Path.Combine(dataDir, "saves")),
                persistentStore: MutePersistentStore.LoadFromDirectory(dataDir),
                preferences: MutePlayerPreferences.Load(dataDir),
                clockSeconds: () => clock);

            playerApp.StartNewGame();
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.LivePlayer.WaitingForTextInput);

            int2[] narrowSizes = [new int2(200, 150), new int2(5, 5)];
            foreach (var size in narrowSizes)
            {
                renderer.FramebufferSize = size;
                clock += 0.016;
                playerApp.StepFrame();
                AssertValidStageRect(playerApp, size.X, size.Y);
            }
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData(0, 0, 1280, 720, true)]
    [InlineData(4, 4, 1280, 720, true)]
    [InlineData(1080, 1920, 0, -720, false)]
    [InlineData(3840, 1080, 1280, 720, false)]
    public void MutePlayerApp_MinimizedAndExtremeValidViewports_FitAspectSafely(
        int fbWidth,
        int fbHeight,
        int baseWidth,
        int baseHeight,
        bool expectMinimizedEarlyReturn)
    {
        string tempRoot = CreateTempDir("mute_player_viewports");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            string projDir = Path.Combine(tempRoot, "proj");
            const string scriptBody = """
                route = ""
                "Opening dialogue beat."

                input_choice route [
                  "a": "Option A"
                  "b": "Option B"
                ]

                "Done."
                """;
            var project = CreateScriptProject(projDir, "Viewport Aspect VN", scriptBody, baseWidth, baseHeight);
            var scriptIndex = MuteProjectScriptIndex.Build(project);
            string dataDir = Path.Combine(tempRoot, "data");
            double clock = 1.0;

            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(fbWidth, fbHeight) };
            using var playerApp = new MutePlayerApp(
                window: null,
                renderer: renderer,
                audio: audio,
                project: project,
                scriptIndex: scriptIndex,
                saveStore: new MuteSaveStore(Path.Combine(dataDir, "saves")),
                persistentStore: MutePersistentStore.LoadFromDirectory(dataDir),
                preferences: MutePlayerPreferences.Load(dataDir),
                clockSeconds: () => clock);

            // Title frame
            playerApp.StepFrame();
            Assert.Equal(MutePlayerScreen.Title, playerApp.Screen);
            if (!expectMinimizedEarlyReturn)
                AssertValidStageRect(playerApp, fbWidth, fbHeight);

            // Playing frame (dialogue)
            playerApp.StartNewGame();
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerScreen.Playing, playerApp.Screen);
            if (!expectMinimizedEarlyReturn)
                AssertValidStageRect(playerApp, fbWidth, fbHeight);

            // Playing frame (choice overlay)
            if (playerApp.LivePlayer.IsAnimating)
            {
                playerApp.EnqueueKey(GlfwKey.Space);
                clock += 0.016;
                playerApp.StepFrame();
            }
            playerApp.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.LivePlayer.WaitingForChoiceInput);
            if (!expectMinimizedEarlyReturn)
            {
                AssertValidStageRect(playerApp, fbWidth, fbHeight);
                if (fbWidth == 3840 && fbHeight == 1080)
                {
                    Assert.True(playerApp.LastStageMin.X > 900.0f);
                    Assert.True(playerApp.LastStageMax.X < 2940.0f);
                }
            }
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
