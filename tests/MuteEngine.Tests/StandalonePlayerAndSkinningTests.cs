using System.Reflection;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Persistence;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Player;
using MuteEngine.Runtime.Rendering;
using MuteEngine.Runtime.Stage;
using MuteEngine.Studio.Assets;
using MuteEngine.Runtime.Audio;
using MuteEngine.Studio.Editor;
using MuteEngine.Studio.Settings;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MuteEngine.Tests;

[Collection("HeadlessImGui")]
public sealed class StandalonePlayerAndSkinningTests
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
        bw.Write((short)1); // PCM
        bw.Write((short)1); // mono
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8.ToArray());
        bw.Write(dataBytes);
        bw.Write(new byte[dataBytes]);
    }

    private static MuteProject CreateRichTestProject(string rootDir, string? scriptBody = null)
    {
        var project = MuteProject.CreateNew(rootDir, "Night Train VN");
        project.Settings.BaseWidth = 854;
        project.Settings.BaseHeight = 480;
        project.Settings.ArchivePassphrase = "slice3-test-key";
        project.Settings.Player = new MutePlayerThemeSettings
        {
            TitleBackground = "station_cover",
            TitleBgm = "title_theme",
            DialogueFont = "story_sans",
            DialogueBoxBgHex = "#101824EE",
            DialogueBoxBorderHex = "#6699CC",
            AccentHex = "#FFAA33",
            NameplateTextHex = "#FFE699",
            WindowIcon = "app_icon"
        };
        project.SaveProjectMetadata();

        WriteSolidPng(Path.Combine(project.BackgroundsDirectory, "station_cover.png"), 64, 36, 30, 40, 70);
        WriteSolidPng(Path.Combine(project.BackgroundsDirectory, "cabin.png"), 64, 36, 45, 35, 30);
        WriteSolidPng(Path.Combine(project.SpritesDirectory, "mina", "neutral.png"), 32, 64, 200, 180, 170);
        WriteSolidPng(Path.Combine(project.AssetsDirectory, "ui", "textbox.png"), 64, 16, 15, 20, 35);
        WriteSolidPng(Path.Combine(project.AssetsDirectory, "ui", "namebox.png"), 32, 12, 25, 35, 55);
        WriteSolidPng(Path.Combine(project.AssetsDirectory, "ui", "choice_idle.png"), 48, 12, 20, 28, 42);
        WriteSolidPng(Path.Combine(project.AssetsDirectory, "ui", "choice_hover.png"), 48, 12, 48, 72, 110);
        WriteSolidPng(Path.Combine(project.AssetsDirectory, "ui", "title_bg.png"), 64, 36, 12, 18, 28);
        WriteSolidPng(Path.Combine(project.AssetsDirectory, "ui", "app_icon.png"), 16, 16, 255, 170, 50);

        Directory.CreateDirectory(Path.Combine(project.AssetsDirectory, "fonts"));
        File.WriteAllBytes(Path.Combine(project.AssetsDirectory, "fonts", "story_sans.ttf"), [0x00, 0x01, 0x00, 0x00, 0x4D, 0x55, 0x54, 0x45]);
        File.WriteAllBytes(Path.Combine(project.AssetsDirectory, "fonts", "display_serif.otf"), [0x4F, 0x54, 0x54, 0x4F, 0x01, 0x02, 0x03, 0x04]);

        WriteSilentWav(Path.Combine(project.BgmDirectory, "title_theme.wav"));
        WriteSilentWav(Path.Combine(project.BgmDirectory, "train_hum.wav"));
        WriteSilentWav(Path.Combine(project.SfxDirectory, "bell.wav"));

        string script = scriptBody ?? """
            char mina = "Mina"
            route = ""

            *bg.cabin bgm.train_hum*
            mina *expression.neutral position.center* "First beat on the night train."
            "Second beat before the choice."

            input_choice route [
              "window": "Look out the window"
              "corridor": "Walk down the corridor"
            ]

            if route == "window" {
              "The city lights blur past."
            } else {
              "The corridor is quiet."
            }
            "Final beat before ending."
            """;

        string mainScriptPath = Path.Combine(project.RootDirectory, project.Settings.EntryScript.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(mainScriptPath)!);
        File.WriteAllText(mainScriptPath, script);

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

    [Fact]
    public void LayerPurity_CoreRuntimeStudioPlayer_AssemblyDependenciesStayStrictlyDecoupled()
    {
        Assembly coreAsm = typeof(MuteProject).Assembly;
        Assembly runtimeAsm = typeof(MuteStageTheme).Assembly;
        Assembly studioAsm = typeof(MuteStudioApp).Assembly;
        Assembly playerAsm = typeof(MutePlayerApp).Assembly;

        string[] coreRefs = coreAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        string[] runtimeRefs = runtimeAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        string[] studioRefs = studioAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
        string[] playerRefs = playerAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();

        // 1. MuteEngine.Core must stay 100% GPU-free and ImGui-free
        Assert.DoesNotContain(coreRefs, r => r.Contains("ImGui", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(coreRefs, r => r.Contains("Vulkan", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(coreRefs, r => r.Contains("OpenGl", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(coreRefs, r => r.Contains("Glfw", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(coreRefs, r => r.Equals("MuteEngine.Runtime", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(coreRefs, r => r.Equals("MuteEngine.Studio", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(coreRefs, r => r.Equals("MuteEngine.Player", StringComparison.OrdinalIgnoreCase));

        // 2. MuteEngine.Runtime must have ZERO editor/Studio dependencies
        Assert.Contains("MuteEngine.Core", runtimeRefs);
        Assert.DoesNotContain(runtimeRefs, r => r.Contains("NativeFileDialog", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(runtimeRefs, r => r.Equals("MuteEngine.Studio", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(runtimeRefs, r => r.Equals("MuteEngine.Player", StringComparison.OrdinalIgnoreCase));

        // 3. MuteEngine.Player consumes MuteEngine.Core + MuteEngine.Runtime, NEVER Studio or NativeFileDialog
        Assert.Contains("MuteEngine.Core", playerRefs);
        Assert.Contains("MuteEngine.Runtime", playerRefs);
        Assert.DoesNotContain(playerRefs, r => r.Equals("MuteEngine.Studio", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(playerRefs, r => r.Contains("NativeFileDialog", StringComparison.OrdinalIgnoreCase));

        // 4. MuteEngine.Studio consumes MuteEngine.Runtime and shares StageBacklogOverlay + rendering/audio types
        Assert.Contains("MuteEngine.Runtime", studioRefs);
        Assert.Equal(runtimeAsm, typeof(MuteAudioService).Assembly);
    }

    [Fact]
    public void DropInUiAndFontsDiscovery_AndPlayerThemeValidation_WorkAcrossDiskAndMpak()
    {
        string tempRoot = CreateTempDir("mute_s3_skin");
        string mpakPath = Path.Combine(tempRoot, "game.mpak");
        try
        {
            string projDir = Path.Combine(tempRoot, "proj");
            var diskProj = CreateRichTestProject(projDir);

            // Add an ignored UI image & font to confirm .muteignore is respected
            File.AppendAllText(diskProj.MuteIgnoreFilePath, "\nassets/ui/ignored_wip.png\nassets/fonts/ignored_wip.ttf\n");
            WriteSolidPng(Path.Combine(diskProj.AssetsDirectory, "ui", "ignored_wip.png"), 8, 8, 255, 0, 0);
            File.WriteAllBytes(Path.Combine(diskProj.AssetsDirectory, "fonts", "ignored_wip.ttf"), [0, 1, 0, 0]);
            diskProj.RefreshAssetRegistry();

            // 1. Disk discovery
            Assert.Contains("textbox", diskProj.UiKeys);
            Assert.Contains("namebox", diskProj.UiKeys);
            Assert.Contains("choice_idle", diskProj.UiKeys);
            Assert.Contains("choice_hover", diskProj.UiKeys);
            Assert.Contains("title_bg", diskProj.UiKeys);
            Assert.DoesNotContain("ignored_wip", diskProj.UiKeys);
            Assert.True(diskProj.ResolvedAssetPaths.ContainsKey("ui.textbox"));
            Assert.True(diskProj.ResolvedAssetPaths.ContainsKey("ui.choice_hover"));

            Assert.Contains("story_sans", diskProj.FontKeys);
            Assert.Contains("display_serif", diskProj.FontKeys);
            Assert.DoesNotContain("ignored_wip", diskProj.FontKeys);
            Assert.True(diskProj.ResolvedAssetPaths.ContainsKey("font.story_sans"));
            Assert.True(diskProj.ResolvedAssetPaths.ContainsKey("font.display_serif"));

            // 2. .mpak v2 discovery mirrors Disk identically
            MuteArchivePacker.PackProject(diskProj, mpakPath);
            using var mpakProvider = MpakMuteAssetProvider.Open(mpakPath, diskProj.Settings.ArchivePassphrase);
            var mpakProj = MuteProject.LoadFromAssetProvider(mpakProvider);

            Assert.Equal(diskProj.UiKeys.OrderBy(x => x), mpakProj.UiKeys.OrderBy(x => x));
            Assert.Equal(diskProj.FontKeys.OrderBy(x => x), mpakProj.FontKeys.OrderBy(x => x));
            Assert.StartsWith("mpak://", mpakProj.ResolvedAssetPaths["ui.textbox"]);
            Assert.StartsWith("mpak://", mpakProj.ResolvedAssetPaths["font.story_sans"]);

            // 3. Config validator: omitted "player" -> 0 warnings, 0 errors
            string[] omittedPlayerJson =
            [
                "{",
                "  \"title\": \"No Theme Game\",",
                "  \"entryScript\": \"scripts/main.mscript\"",
                "}"
            ];
            var omittedRes = MuteConfigValidator.ParseAndValidateProjectJson(omittedPlayerJson, "project.mute.json", diskProj);
            Assert.Empty(omittedRes.Diagnostics);

            // 4. Config validator: valid "player" -> 0 warnings, 0 errors
            string[] validPlayerJson = File.ReadAllLines(diskProj.ProjectFilePath);
            var validRes = MuteConfigValidator.ParseAndValidateProjectJson(validPlayerJson, diskProj.ProjectFilePath, diskProj);
            Assert.Empty(validRes.Diagnostics);

            // 5. Config validator: malformed hex colors, unknown prop, missing asset refs -> clear CFG diagnostics
            string[] badPlayerJson =
            [
                "{",
                "  \"title\": \"Bad Theme\",",
                "  \"entryScript\": \"scripts/main.mscript\",",
                "  \"player\": {",
                "    \"titleBackground\": \"missing_bg\",",
                "    \"titleBgm\": \"missing_bgm\",",
                "    \"dialogueFont\": \"missing_font\",",
                "    \"dialogueBoxBgHex\": \"not-a-hex\",",
                "    \"accentHex\": \"#12\",",
                "    \"unknownThemeProp\": \"oops\"",
                "  }",
                "}"
            ];
            var badRes = MuteConfigValidator.ParseAndValidateProjectJson(badPlayerJson, "project.mute.json", diskProj);
            Assert.Contains(badRes.Diagnostics, d => d.Code.StartsWith("CFG", StringComparison.Ordinal) && d.Message.Contains("dialogueBoxBgHex", StringComparison.Ordinal));
            Assert.Contains(badRes.Diagnostics, d => d.Code.StartsWith("CFG", StringComparison.Ordinal) && d.Message.Contains("accentHex", StringComparison.Ordinal));
            Assert.Contains(badRes.Diagnostics, d => d.Code == "CFG003" && d.Message.Contains("unknownThemeProp", StringComparison.Ordinal));
            Assert.Contains(badRes.Diagnostics, d => d.Code.StartsWith("CFG", StringComparison.Ordinal) && d.Message.Contains("missing_bg", StringComparison.Ordinal));

            // 6. MutePlayerSkin resolves overrides & degrades malformed hex safely to built-in defaults
            var skin = MutePlayerSkin.Resolve(mpakProj);
            Assert.Equal(mpakProj.ResolvedAssetPaths["ui.textbox"], skin.StageStyle.TextboxTexturePath);
            Assert.Equal(mpakProj.ResolvedAssetPaths["ui.namebox"], skin.StageStyle.NameboxTexturePath);
            Assert.Equal(mpakProj.ResolvedAssetPaths["ui.choice_idle"], skin.StageStyle.ChoiceIdleTexturePath);
            Assert.Equal(mpakProj.ResolvedAssetPaths["ui.choice_hover"], skin.StageStyle.ChoiceHoverTexturePath);
            Assert.Equal(mpakProj.ResolvedAssetPaths["bg.station_cover"], skin.TitleBackgroundPath);
            Assert.Equal("title_theme", skin.TitleBgmKey);
            Assert.Equal(mpakProj.ResolvedAssetPaths["font.story_sans"], skin.DialogueFontPath);
            Assert.Equal(MuteStageTheme.PackCol(0x10, 0x18, 0x24, 0xEE), skin.StageStyle.DialogueBoxBgColor);
            Assert.Equal(MuteStageTheme.PackCol(0xFF, 0xAA, 0x33, 0xFF), skin.StageStyle.AccentColor);
            Assert.True(skin.TryReadDialogueFontBytes(mpakProj, out byte[] fontBytes));
            Assert.Equal(8, fontBytes.Length);

            mpakProj.Settings.Player!.DialogueBoxBgHex = "GARBAGE";
            mpakProj.Settings.Player!.AccentHex = "#ZZZ";
            var fallbackSkin = MutePlayerSkin.Resolve(mpakProj);
            Assert.Equal(MuteStageTheme.StageDialogueBoxBgColor, fallbackSkin.StageStyle.DialogueBoxBgColor);
            Assert.Equal(MuteStageTheme.StageDialogueBoxTopAccentColor, fallbackSkin.StageStyle.AccentColor);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void LaunchConfig_ReleaseManifestCliArgs_AndPreferencesBackupRecovery_WorkCleanly()
    {
        string tempRoot = CreateTempDir("mute_s3_launch");
        try
        {
            string releaseDir = Path.Combine(tempRoot, "release");
            Directory.CreateDirectory(releaseDir);
            string releaseMpak = Path.Combine(releaseDir, "game.mpak");

            // Pack a real project into release/game.mpak and write release.mute.json
            string srcProjDir = Path.Combine(tempRoot, "src_proj");
            var srcProj = CreateRichTestProject(srcProjDir);
            srcProj.Settings.ArchivePassphrase = "manifest-secret-key";
            srcProj.SaveProjectMetadata();
            MuteArchivePacker.PackProject(srcProj, releaseMpak);

            File.WriteAllText(
                Path.Combine(releaseDir, "release.mute.json"),
                """
                {
                  "title": "Manifest Game Title",
                  "archivePath": "game.mpak",
                  "passphrase": "manifest-secret-key",
                  "gameId": "night_train_vn",
                  "portableSaves": true,
                  "fullscreen": true
                }
                """);

            // 1. Auto-discover release.mute.json beside exe with 0 CLI args
            var cfgManifest = MutePlayerLaunchConfig.Parse([], baseDirectory: releaseDir);
            Assert.True(cfgManifest.IsArchive);
            Assert.Equal(Path.GetFullPath(releaseMpak), cfgManifest.TargetPath);
            Assert.Equal("manifest-secret-key", cfgManifest.Passphrase);
            Assert.True(cfgManifest.PortableSaves);
            Assert.True(cfgManifest.StartFullscreen);

            var (portableDataDir, portableSavesDir) = cfgManifest.ResolveStoragePaths("night_train_vn");
            Assert.Equal(Path.Combine(releaseDir, "saves"), portableDataDir);
            Assert.Equal(Path.Combine(releaseDir, "saves"), portableSavesDir);

            // 2. CLI overrides: direct .mpak + --passphrase + --opengl + --save-dir
            string customSaveDir = Path.Combine(tempRoot, "custom_saves");
            var cfgCli = MutePlayerLaunchConfig.Parse(
                [releaseMpak, "--passphrase", "manifest-secret-key", "--opengl", "--save-dir", customSaveDir],
                baseDirectory: tempRoot);
            Assert.True(cfgCli.IsArchive);
            Assert.True(cfgCli.ForceOpenGl);
            Assert.Equal(Path.GetFullPath(customSaveDir), cfgCli.SaveDirOverride);

            var (openedProvider, openedProject, openedIndex) = cfgCli.OpenProject();
            using (openedProvider)
            {
                Assert.True(openedProject.IsArchiveBacked);
                Assert.Equal("Night Train VN", openedProject.Settings.Title);
                Assert.NotEmpty(openedIndex.ScriptFullPaths);
            }

            // 3. Preferences persistence & corrupt JSON .bak recovery
            string prefsDir = Path.Combine(tempRoot, "prefs_test");
            var prefs = MutePlayerPreferences.Load(prefsDir);
            prefs.MasterVolume = 0.42f;
            prefs.TextSpeedCharsPerSecond = 85.0;
            prefs.AutoReadDelaySeconds = 2.25;
            prefs.SkipUnseenText = true;
            prefs.Fullscreen = true;
            prefs.Save();

            var reloaded = MutePlayerPreferences.Load(prefsDir);
            Assert.Equal(0.42f, reloaded.MasterVolume, 3);
            Assert.Equal(85.0, reloaded.TextSpeedCharsPerSecond, 3);
            Assert.Equal(2.25, reloaded.AutoReadDelaySeconds, 3);
            Assert.True(reloaded.SkipUnseenText);
            Assert.True(reloaded.Fullscreen);

            // Corrupt player-prefs.json -> must back up to .bak and recover defaults cleanly
            File.WriteAllText(reloaded.FilePath, "{ broken json !!!");
            var recovered = MutePlayerPreferences.Load(prefsDir);
            Assert.NotNull(recovered.LastLoadError);
            Assert.True(File.Exists(recovered.BackupFilePath));
            Assert.False(recovered.SkipUnseenText);
            Assert.False(recovered.Fullscreen);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void StandalonePlayer_MpakBoot_NativeResAspectFit_TitleContinue_QuickHudZeroBleed_ChoiceGrace_SaveLoad_AndEndOfScript()
    {
        string tempRoot = CreateTempDir("mute_s3_player");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            string projDir = Path.Combine(tempRoot, "src_proj");
            var srcProj = CreateRichTestProject(projDir);
            string mpakPath = Path.Combine(tempRoot, "game.mpak");
            MuteArchivePacker.PackProject(srcProj, mpakPath);

            // Delete unpacked project directory to PROVE zero unpacked disk assets are needed!
            Directory.Delete(projDir, recursive: true);
            Assert.False(Directory.Exists(projDir));

            string dataDir = Path.Combine(tempRoot, "player_data");
            string savesDir = Path.Combine(dataDir, "saves");

            using var provider = MpakMuteAssetProvider.Open(mpakPath, "slice3-test-key");
            var project = MuteProject.LoadFromAssetProvider(provider);
            var scriptIndex = MuteProjectScriptIndex.Build(project);
            var saveStore = new MuteSaveStore(savesDir);
            var persistentStore = MutePersistentStore.LoadFromDirectory(dataDir);
            var prefs = MutePlayerPreferences.Load(dataDir);

            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer
            {
                FramebufferSize = new int2(1920, 1080)
            };

            double clock = 10.0;
            bool fullscreenState = false;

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
                onSetFullscreen: fs => fullscreenState = fs);

            // 1. Boots onto Title Screen, plays titleBgm, renders at NATIVE 1920x1080 (NOT offscreen 480p!)
            playerApp.StepFrame();
            Assert.Equal(MutePlayerScreen.Title, playerApp.Screen);
            Assert.Equal("title_theme", audio.CurrentBgmKey);
            Assert.Equal(0, renderer.OffscreenStageRenderCount);
            float stageW = playerApp.LastStageMax.X - playerApp.LastStageMin.X;
            float stageH = playerApp.LastStageMax.Y - playerApp.LastStageMin.Y;
            Assert.InRange(stageW, 1915.0f, 1925.0f);
            Assert.InRange(stageH, 1075.0f, 1085.0f);

            // Verify pillarboxing on ultrawide 2560x1080 (project base is 854x480 ~ 16:9)
            renderer.FramebufferSize = new int2(2560, 1080);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.LastStageMin.X > 300.0f);
            Assert.InRange(playerApp.LastStageMax.Y - playerApp.LastStageMin.Y, 1078.0f, 1082.0f);

            // Verify letterboxing on 4:3 (1024x768)
            renderer.FramebufferSize = new int2(1024, 768);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.LastStageMin.Y > 80.0f);
            Assert.InRange(playerApp.LastStageMax.X - playerApp.LastStageMin.X, 1022.0f, 1026.0f);

            // Reset to 1280x720 for interactive UX verification
            renderer.FramebufferSize = new int2(1280, 720);
            clock += 0.016;
            playerApp.StepFrame();

            // Continue must return false when 0 saves exist
            Assert.False(playerApp.ContinueMostRecentSave());
            Assert.Equal(MutePlayerScreen.Title, playerApp.Screen);

            // 2. Start new game -> switches BGM to train_hum, enters beat 0
            playerApp.StartNewGame();
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerScreen.Playing, playerApp.Screen);
            Assert.Equal("train_hum", audio.CurrentBgmKey);
            Assert.Contains("First beat", playerApp.LivePlayer.FullBoxDialogueText);

            // Complete typewriter on beat 0 & advance to beat 1
            playerApp.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            playerApp.StepFrame();
            playerApp.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Contains("Second beat", playerApp.LivePlayer.FullBoxDialogueText);

            // 3. Quick HUD zero click-bleed: click HUD "Auto" button directly via ImGui mouse -> toggles Auto WITHOUT advancing beat!
            Assert.True(playerApp.LastHudButtonRects.TryGetValue("Auto", out var autoRect));
            float2 autoCenter = (autoRect.Min + autoRect.Max) * 0.5f;
            var io = ImGui.GetIO();
            io.AddMousePosEvent(autoCenter.X, autoCenter.Y);
            clock += 0.016;
            playerApp.StepFrame();
            io.AddMouseButtonEvent(0, true);
            clock += 0.016;
            playerApp.StepFrame();
            io.AddMouseButtonEvent(0, false);
            clock += 0.016;
            playerApp.StepFrame();

            Assert.True(playerApp.LivePlayer.AutoReadEnabled);
            Assert.Contains("Second beat", playerApp.LivePlayer.FullBoxDialogueText); // ZERO bleed!

            // Turn Auto off with 'A' key
            playerApp.EnqueueKey(GlfwKey.A);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.False(playerApp.LivePlayer.AutoReadEnabled);

            // 4. Rollback (PageUp) & Roll-Forward (Scroll Down)
            playerApp.EnqueueKey(GlfwKey.PageUp);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Contains("First beat", playerApp.LivePlayer.FullBoxDialogueText);
            Assert.True(playerApp.LivePlayer.CanRollForward);

            io.AddMousePosEvent(640.0f, 360.0f);
            clock += 0.016;
            playerApp.StepFrame();
            io.AddMouseWheelEvent(0.0f, -1.0f);
            clock += 0.016;
            playerApp.StepFrame();
            io.AddMouseWheelEvent(0.0f, 0.0f);
            Assert.Contains("Second beat", playerApp.LivePlayer.FullBoxDialogueText);

            // 5. Backlog ('H') & Pause Menu ('Esc') & Hide-UI ('Tab') & Fullscreen ('F11')
            playerApp.EnqueueKey(GlfwKey.H);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerOverlay.Backlog, playerApp.Overlay);

            playerApp.EnqueueKey(GlfwKey.Escape);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerOverlay.None, playerApp.Overlay);

            playerApp.EnqueueKey(GlfwKey.Escape);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerOverlay.PauseMenu, playerApp.Overlay);

            playerApp.EnqueueKey(GlfwKey.Escape);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerOverlay.None, playerApp.Overlay);

            playerApp.EnqueueKey(GlfwKey.Tab);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.IsUiHidden);
            playerApp.EnqueueKey(GlfwKey.Tab);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.False(playerApp.IsUiHidden);

            playerApp.EnqueueKey(GlfwKey.F11);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(fullscreenState);
            Assert.True(playerApp.IsFullscreen);

            // 6. Quick Save (F5) & Overwrite guard on numbered slot_1
            playerApp.EnqueueKey(GlfwKey.F5);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(saveStore.SlotExists(MuteSaveStore.QuickSlotId));
            Assert.Contains("Quick Saved", playerApp.LastToastMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);

            Assert.True(playerApp.SaveToSlot("slot_1"));
            playerApp.RequestSaveToSlotWithOverwriteGuard("slot_1");
            Assert.Equal("slot_1", playerApp.PendingOverwriteSlotId);
            Assert.True(playerApp.ConfirmPendingOverwrite());
            Assert.Null(playerApp.PendingOverwriteSlotId);

            // 7. Advance into input_choice -> 250ms Choice Input Grace Lock!
            playerApp.EnqueueKey(GlfwKey.Space); // finish typewriter on beat 1 if needed
            clock += 0.016;
            playerApp.StepFrame();
            if (!playerApp.LivePlayer.WaitingForChoiceInput)
            {
                playerApp.EnqueueKey(GlfwKey.Space);
                clock += 0.016;
                playerApp.StepFrame();
            }
            Assert.True(playerApp.LivePlayer.WaitingForChoiceInput);
            Assert.True(playerApp.IsChoiceKeyboardConfirmLocked);

            // Pressing Space/Enter within 100ms MUST NOT submit option 0!
            clock += 0.10;
            playerApp.EnqueueKey(GlfwKey.Space);
            playerApp.EnqueueKey(GlfwKey.Enter);
            playerApp.StepFrame();
            Assert.True(playerApp.LivePlayer.WaitingForChoiceInput);
            Assert.True(playerApp.IsChoiceKeyboardConfirmLocked);

            // After >= 250ms, keyboard Enter unlocks and submits cleanly!
            clock += 0.20;
            playerApp.StepFrame();
            Assert.False(playerApp.IsChoiceKeyboardConfirmLocked);

            playerApp.EnqueueKey(GlfwKey.Enter);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.False(playerApp.LivePlayer.WaitingForChoiceInput);
            Assert.Contains("city lights", playerApp.LivePlayer.FullBoxDialogueText);

            // 8. Quick Load (F9) restores back to Beat 1 before choice!
            playerApp.EnqueueKey(GlfwKey.F9);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Contains("Second beat", playerApp.LivePlayer.FullBoxDialogueText);
            Assert.Contains("Quick Loaded", playerApp.LastToastMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);

            // 9. Number key '2' stays immediately responsive even during 250ms grace lock!
            playerApp.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            playerApp.StepFrame();
            if (!playerApp.LivePlayer.WaitingForChoiceInput)
            {
                playerApp.EnqueueKey(GlfwKey.Space);
                clock += 0.016;
                playerApp.StepFrame();
            }
            Assert.True(playerApp.LivePlayer.WaitingForChoiceInput);
            Assert.True(playerApp.IsChoiceKeyboardConfirmLocked);
            playerApp.EnqueueKey((GlfwKey)'2');
            clock += 0.016;
            playerApp.StepFrame();
            Assert.False(playerApp.LivePlayer.WaitingForChoiceInput);
            Assert.Contains("corridor is quiet", playerApp.LivePlayer.FullBoxDialogueText);

            // 10. Advance to End of Script (EOF) -> returns cleanly to Title Screen & restores titleBgm!
            for (int step = 0; step < 8 && playerApp.Screen == MutePlayerScreen.Playing; step++)
            {
                playerApp.EnqueueKey(GlfwKey.Space);
                clock += 0.05;
                playerApp.StepFrame();
            }
            Assert.Equal(MutePlayerScreen.Title, playerApp.Screen);
            Assert.Equal("title_theme", audio.CurrentBgmKey);

            // 11. Continue from Title Screen loads the most recent save cleanly!
            Assert.True(playerApp.ContinueMostRecentSave());
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerScreen.Playing, playerApp.Screen);
            Assert.Equal("train_hum", audio.CurrentBgmKey);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void StudioPlayLive_ScrollUpAndPageUpRollback_ScrollDownRollForward_AndHBacklogWorkCleanly()
    {
        string tempDir = CreateTempDir("mute_s3_studio_rb");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            var project = MuteProject.CreateNew(tempDir, "Studio Rollback Test");
            string mainScript = Path.Combine(project.ScriptsDirectory, "main.mscript");
            File.WriteAllText(mainScript, """
                "Line one."
                "Line two."
                "Line three."
                """);
            project.RefreshAssetRegistry();

            var settings = MuteStudioSettings.Load(tempDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer();
            double clock = 1.0;

            using var app = new MuteStudioApp(
                window: null,
                renderer: renderer,
                audio: audio,
                initialProject: project,
                enableNativeDialogs: false,
                settings: settings);
            app.ClockSeconds = () => clock;

            app.StartPlayLive(restartFromBeginning: true);
            clock += 0.016;
            app.StepFrame();
            Assert.Contains("Line one.", app.LivePlayer.FullBoxDialogueText);

            // Advance to Line two, then Line three
            app.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            app.StepFrame();
            app.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            app.StepFrame();
            Assert.Contains("Line two.", app.LivePlayer.FullBoxDialogueText);

            app.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            app.StepFrame();
            app.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            app.StepFrame();
            Assert.Contains("Line three.", app.LivePlayer.FullBoxDialogueText);

            // Scroll Up over stage -> Rollback to Line two (NOT Backlog!)
            float2 stageCenter = (app.StagePreview.LastStageMin + app.StagePreview.LastStageMax) * 0.5f;
            var io = ImGui.GetIO();
            io.AddMousePosEvent(stageCenter.X, stageCenter.Y);
            clock += 0.016;
            app.StepFrame();
            io.AddMouseWheelEvent(0.0f, 1.0f);
            clock += 0.016;
            app.StepFrame();
            io.AddMouseWheelEvent(0.0f, 0.0f);

            Assert.False(app.StagePreview.IsBacklogOpen);
            Assert.Contains("Line two.", app.LivePlayer.FullBoxDialogueText);

            // PageUp -> Rollback to Line one
            app.EnqueueKey(GlfwKey.PageUp);
            clock += 0.016;
            app.StepFrame();
            Assert.Contains("Line one.", app.LivePlayer.FullBoxDialogueText);

            // Scroll Down -> Roll-Forward back to Line two
            io.AddMouseWheelEvent(0.0f, -1.0f);
            clock += 0.016;
            app.StepFrame();
            io.AddMouseWheelEvent(0.0f, 0.0f);
            Assert.Contains("Line two.", app.LivePlayer.FullBoxDialogueText);

            // 'H' still opens Backlog cleanly
            app.EnqueueKey(GlfwKey.H);
            clock += 0.016;
            app.StepFrame();
            Assert.True(app.StagePreview.IsBacklogOpen);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void StandalonePlayer_PackedSampleProject_SkipSeenOnly_RightClickPause_ChoiceMouseClickDuringGrace_AndNoSkinFallback()
    {
        string tempRoot = CreateTempDir("mute_s3_sample_mpak");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            // Locate real samples/MuteSampleProject in repository
            string? repoRoot = AppContext.BaseDirectory;
            while (!string.IsNullOrEmpty(repoRoot) && !File.Exists(Path.Combine(repoRoot, "ProjectMuteEngine.sln")))
                repoRoot = Directory.GetParent(repoRoot)?.FullName;
            Assert.NotNull(repoRoot);

            string sampleDir = Path.Combine(repoRoot!, "samples", "MuteSampleProject");
            Assert.True(Directory.Exists(sampleDir));

            var sampleDiskProj = MuteProject.LoadExisting(sampleDir);
            string sampleMpak = Path.Combine(tempRoot, "sample_game.mpak");
            int packedCount = MuteArchivePacker.PackProject(sampleDiskProj, sampleMpak);
            Assert.True(packedCount > 0);

            string dataDir = Path.Combine(tempRoot, "sample_data");
            string savesDir = Path.Combine(dataDir, "saves");

            using var provider = MpakMuteAssetProvider.Open(sampleMpak, sampleDiskProj.Settings.ArchivePassphrase);
            var mpakProj = MuteProject.LoadFromAssetProvider(provider);
            var scriptIndex = MuteProjectScriptIndex.Build(mpakProj);

            // Sample project has no assets/ui/ or player theme -> skin falls back seamlessly to vector defaults
            var skin = MutePlayerSkin.Resolve(mpakProj);
            Assert.Null(skin.StageStyle.TextboxTexturePath);
            Assert.Null(skin.StageStyle.NameboxTexturePath);
            Assert.Null(skin.StageStyle.ChoiceIdleTexturePath);
            Assert.Null(skin.StageStyle.ChoiceHoverTexturePath);
            Assert.Equal(MuteStageTheme.StageDialogueBoxBgColor, skin.StageStyle.DialogueBoxBgColor);

            var saveStore = new MuteSaveStore(savesDir);
            var persistentStore = MutePersistentStore.LoadFromDirectory(dataDir);
            var prefs = MutePlayerPreferences.Load(dataDir);
            prefs.SkipUnseenText = false;

            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            double clock = 50.0;

            using var playerApp = new MutePlayerApp(
                window: null,
                renderer: renderer,
                audio: audio,
                project: mpakProj,
                scriptIndex: scriptIndex,
                saveStore: saveStore,
                persistentStore: persistentStore,
                preferences: prefs,
                clockSeconds: () => clock);

            playerApp.StepFrame();
            Assert.Equal(MutePlayerScreen.Title, playerApp.Screen);

            playerApp.StartNewGame();
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerScreen.Playing, playerApp.Screen);
            Assert.False(playerApp.LivePlayer.IsFinished);
            Assert.Equal(0, renderer.OffscreenStageRenderCount);

            // SkipUnseenText == false -> first playthrough beat 0 is unseen so CanSkipCurrentBeat is false
            Assert.False(playerApp.LivePlayer.CanSkipCurrentBeat);

            // Right-click on stage opens Pause Drawer cleanly
            var io = ImGui.GetIO();
            io.AddMousePosEvent(640.0f, 360.0f);
            clock += 0.016;
            playerApp.StepFrame();
            io.AddMouseButtonEvent(1, true);
            clock += 0.016;
            playerApp.StepFrame();
            io.AddMouseButtonEvent(1, false);
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerOverlay.PauseMenu, playerApp.Overlay);

            playerApp.CloseOverlay();
            clock += 0.016;
            playerApp.StepFrame();
            Assert.Equal(MutePlayerOverlay.None, playerApp.Overlay);

            // Return to title saves persistentStore; starting a 2nd playthrough marks beat 0 as previously seen -> skippable!
            playerApp.ReturnToTitle();
            Assert.True(File.Exists(persistentStore.FilePath));
            playerApp.StartNewGame();
            clock += 0.016;
            playerApp.StepFrame();
            Assert.True(playerApp.LivePlayer.CanSkipCurrentBeat);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void StandalonePlayer_HideUiRollbackOntoInteractivePrompts_UnhidesCleanlyAndPreventsBlindSubmit()
    {
        string tempRoot = CreateTempDir("mute_s3_hideui_prompt");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            string projDir = Path.Combine(tempRoot, "proj");
            const string script = """
                route = ""
                hero = ""
                "Before prompts."
                input_choice route [
                  "a": "Option A"
                  "b": "Option B"
                ]
                input_text hero
                "After prompts: {route} / {hero}."
                """;
            var project = CreateRichTestProject(projDir, script);
            var scriptIndex = MuteProjectScriptIndex.Build(project);
            string dataDir = Path.Combine(tempRoot, "data");
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            double clock = 10.0;

            using var app = new MutePlayerApp(
                window: null,
                renderer: renderer,
                audio: audio,
                project: project,
                scriptIndex: scriptIndex,
                saveStore: new MuteSaveStore(Path.Combine(dataDir, "saves")),
                persistentStore: MutePersistentStore.LoadFromDirectory(dataDir),
                preferences: MutePlayerPreferences.Load(dataDir),
                clockSeconds: () => clock);

            app.StartNewGame();
            clock += 0.016;
            app.StepFrame();

            // Advance through beat 0 -> input_choice -> pick "a" -> input_text -> submit "Mina" -> beat "After prompts"
            app.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            app.StepFrame();
            app.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            app.StepFrame();
            Assert.True(app.LivePlayer.WaitingForChoiceInput);

            app.EnqueueKey((GlfwKey)'1');
            clock += 0.016;
            app.StepFrame();
            Assert.True(app.LivePlayer.WaitingForTextInput);

            app.EnqueueChar('M');
            app.EnqueueKey(GlfwKey.Enter);
            clock += 0.016;
            app.StepFrame();
            Assert.Contains("After prompts: a / M.", app.LivePlayer.FullBoxDialogueText);

            // Hide UI with Tab, then roll back onto input_text -> UI MUST automatically unhide!
            app.EnqueueKey(GlfwKey.Tab);
            clock += 0.016;
            app.StepFrame();
            Assert.True(app.IsUiHidden);

            app.EnqueueKey(GlfwKey.PageUp);
            clock += 0.016;
            app.StepFrame();
            Assert.True(app.LivePlayer.WaitingForTextInput);
            Assert.False(app.IsUiHidden);

            // Roll back one more beat onto input_choice -> UI stays visible and choice prompt is shown
            app.EnqueueKey(GlfwKey.PageUp);
            clock += 0.016;
            app.StepFrame();
            Assert.True(app.LivePlayer.WaitingForChoiceInput);
            Assert.False(app.IsUiHidden);
            Assert.Equal(2, app.LastChoiceButtonRects.Count);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void LaunchConfig_SessionFullscreenOverrideAndManifestDefault_PreservePersistedPlayerPrefs()
    {
        string tempRoot = CreateTempDir("mute_s3_fs_prefs");
        try
        {
            string releaseDir = Path.Combine(tempRoot, "release");
            Directory.CreateDirectory(releaseDir);
            File.WriteAllText(
                Path.Combine(releaseDir, "release.mute.json"),
                """
                {
                  "title": "FS Prefs Test",
                  "archivePath": "game.mpak",
                  "fullscreen": true
                }
                """);

            string dataDir = Path.Combine(tempRoot, "data");

            // 1. First run (no player-prefs.json yet): manifest "fullscreen": true becomes session initial default
            var cfgManifest = MutePlayerLaunchConfig.Parse([], baseDirectory: releaseDir);
            var firstRunPrefs = MutePlayerPreferences.Load(dataDir);
            Assert.False(firstRunPrefs.LoadedFromExistingFile);
            Assert.True(cfgManifest.ResolveInitialSessionFullscreen(firstRunPrefs));
            Assert.False(firstRunPrefs.Fullscreen); // Does NOT mutate prefs object silently

            // 2. Existing player-prefs.json with fullscreen: false -> manifest default does NOT override user choice
            firstRunPrefs.Fullscreen = false;
            firstRunPrefs.Save();

            var existingPrefs = MutePlayerPreferences.Load(dataDir);
            Assert.True(existingPrefs.LoadedFromExistingFile);
            Assert.False(cfgManifest.ResolveInitialSessionFullscreen(existingPrefs));

            // 3. CLI --fullscreen applies for the session only, leaving player-prefs.json untouched
            var cfgCliFs = MutePlayerLaunchConfig.Parse(["--fullscreen"], baseDirectory: releaseDir);
            Assert.True(cfgCliFs.CliFullscreen);
            Assert.True(cfgCliFs.ResolveInitialSessionFullscreen(existingPrefs));
            Assert.False(existingPrefs.Fullscreen);
            var rereadPrefs = MutePlayerPreferences.Load(dataDir);
            Assert.False(rereadPrefs.Fullscreen);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ImGuiRenderHost_CustomDialogueFontMagicGuard_AndNativeBufferDispose_WorkSafely()
    {
        // 1. Truncated & bogus bytes must fall back cleanly without crashing
        byte[][] invalidPayloads = [[], [0x00, 0x01], "NOT-A-TTF-AT-ALL"u8.ToArray()];
        foreach (byte[] bad in invalidPayloads)
        {
            var host = new MuteImGuiRenderHost();
            host.InitializeDualContexts(
                initStageBackend: static () => { },
                initMainBackend: static () => { },
                customDialogueFontTtf: bad);
            host.DisposeDualContexts(
                disposeStageBackend: static () => { },
                disposeMainBackend: static () => { });
        }

        // 2. Valid TTF bytes (when a system font exists on the machine) load cleanly and dispose native buffer without leak
        string[] candidateFonts =
        [
            @"C:\Windows\Fonts\segoeui.ttf",
            @"C:\Windows\Fonts\arial.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"
        ];
        string? realFont = candidateFonts.FirstOrDefault(File.Exists);
        if (realFont != null)
        {
            byte[] ttfBytes = File.ReadAllBytes(realFont);
            var host = new MuteImGuiRenderHost();
            host.InitializeDualContexts(
                initStageBackend: static () => { },
                initMainBackend: static () => { },
                customDialogueFontTtf: ttfBytes);
            Assert.False(host.MainDialogueFonts.Regular.IsNull());
            Assert.False(host.StageContextDialogueFonts.Regular.IsNull());
            host.DisposeDualContexts(
                disposeStageBackend: static () => { },
                disposeMainBackend: static () => { });
        }
    }

    [Fact]
    public void StandalonePlayer_OverwriteCancel_CorruptSlotRecovery_AndPreferencesDeferredSave_WorkCleanly()
    {
        string tempRoot = CreateTempDir("mute_s3_corrupt_slot");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            string projDir = Path.Combine(tempRoot, "proj");
            var project = CreateRichTestProject(projDir);
            var scriptIndex = MuteProjectScriptIndex.Build(project);
            string dataDir = Path.Combine(tempRoot, "data");
            var saveStore = new MuteSaveStore(Path.Combine(dataDir, "saves"));
            var prefs = MutePlayerPreferences.Load(dataDir);

            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            double clock = 20.0;

            using var app = new MutePlayerApp(
                window: null,
                renderer: renderer,
                audio: audio,
                project: project,
                scriptIndex: scriptIndex,
                saveStore: saveStore,
                persistentStore: MutePersistentStore.LoadFromDirectory(dataDir),
                preferences: prefs,
                clockSeconds: () => clock);

            app.StartNewGame();
            clock += 0.016;
            app.StepFrame();
            Assert.True(app.SaveToSlot("slot_1"));
            string originalJson = File.ReadAllText(saveStore.GetSlotFilePath("slot_1"));

            // Advance to beat 1, trigger overwrite guard, then Cancel -> original slot_1 must be preserved verbatim!
            app.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            app.StepFrame();
            app.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            app.StepFrame();
            Assert.Contains("Second beat", app.LivePlayer.FullBoxDialogueText);

            app.RequestSaveToSlotWithOverwriteGuard("slot_1");
            Assert.Equal("slot_1", app.PendingOverwriteSlotId);
            app.CancelPendingOverwrite();
            Assert.Null(app.PendingOverwriteSlotId);
            Assert.Equal(originalJson, File.ReadAllText(saveStore.GetSlotFilePath("slot_1")));

            // Corrupt slot_2 on disk -> LoadFromSlot returns false, shows toast, backs up .bak, and keeps live state intact!
            string corruptSlotPath = saveStore.GetSlotFilePath("slot_2");
            Directory.CreateDirectory(Path.GetDirectoryName(corruptSlotPath)!);
            File.WriteAllText(corruptSlotPath, "{ not valid json");
            Assert.False(app.LoadFromSlot("slot_2"));
            Assert.NotNull(app.LastToastMessage);
            Assert.True(File.Exists(saveStore.GetSlotBackupPath("slot_2")));
            Assert.Equal(MutePlayerScreen.Playing, app.Screen);
            Assert.Contains("Second beat", app.LivePlayer.FullBoxDialogueText);

            // Opening and closing Preferences overlay without editing does NOT write player-prefs.json unnecessarily
            Assert.False(File.Exists(prefs.FilePath));
            app.OpenOverlay(MutePlayerOverlay.Preferences);
            clock += 0.016;
            app.StepFrame();
            app.CloseOverlay();
            Assert.False(File.Exists(prefs.FilePath));
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void WrongCategoryPlayerThemeAsset_EmitsCfg013AndIsRejectedBySkin_AndStudioPlayLivePageDownAndInputPromptHotkeysWork()
    {
        string tempRoot = CreateTempDir("mute_s3_cfg_studio_keys");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            string projDir = Path.Combine(tempRoot, "proj");
            const string script = """
                hero = ""
                "Opening line."
                input_text hero
                "Greeting {hero}."
                """;
            var project = CreateRichTestProject(projDir, script);

            // 1. Wrong-category asset path: pointing dialogueFont to a .png must emit CFG013 AND be rejected by MuteStageSkin!
            string[] badFontJson =
            [
                "{",
                "  \"title\": \"Night Train VN\",",
                "  \"entryScript\": \"scripts/main.mscript\",",
                "  \"player\": {",
                "    \"dialogueFont\": \"assets/bg/cabin.png\",",
                "    \"titleBackground\": \"assets/fonts/story_sans.ttf\"",
                "  }",
                "}"
            ];
            var parsedCfg = MuteConfigValidator.ParseAndValidateProjectJson(badFontJson, "project.mute.json", project);
            Assert.Contains(parsedCfg.Diagnostics, d => d.Code == "CFG013" && d.Message.Contains("dialogueFont", StringComparison.Ordinal));
            Assert.Contains(parsedCfg.Diagnostics, d => d.Code == "CFG013" && d.Message.Contains("titleBackground", StringComparison.Ordinal));

            Assert.False(MutePlayerThemeSettings.TryResolveDialogueFontPath(project, "assets/bg/cabin.png", out _));
            Assert.False(MutePlayerThemeSettings.TryResolveTitleBackgroundPath(project, "assets/fonts/story_sans.ttf", out _));

            // 2. Studio Play Live: H (Backlog), PageUp (Rollback), and PageDown (Roll-Forward) work even while WaitingForTextInput when !imguiWantsText!
            var settings = MuteStudioSettings.Load(tempRoot);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer();
            double clock = 1.0;

            using var studio = new MuteStudioApp(
                window: null,
                renderer: renderer,
                audio: audio,
                initialProject: project,
                enableNativeDialogs: false,
                settings: settings);
            studio.ClockSeconds = () => clock;
            studio.StagePreview.AutoFocusLiveInputWidget = false;

            studio.StartPlayLive(restartFromBeginning: true);
            clock += 0.016;
            studio.StepFrame();
            Assert.Contains("Opening line.", studio.LivePlayer.FullBoxDialogueText);

            // Advance into input_text
            studio.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            studio.StepFrame();
            studio.EnqueueKey(GlfwKey.Space);
            clock += 0.016;
            studio.StepFrame();
            Assert.True(studio.LivePlayer.WaitingForTextInput);

            // 'H' opens Backlog during input_text when !imguiWantsText
            studio.EnqueueKey(GlfwKey.H);
            clock += 0.016;
            studio.StepFrame();
            Assert.True(studio.StagePreview.IsBacklogOpen);
            studio.EnqueueKey(GlfwKey.Escape);
            clock += 0.016;
            studio.StepFrame();
            Assert.False(studio.StagePreview.IsBacklogOpen);

            // PageUp rolls back from input_text to "Opening line.", then PageDown rolls forward back to input_text!
            studio.EnqueueKey(GlfwKey.PageUp);
            clock += 0.016;
            studio.StepFrame();
            Assert.False(studio.LivePlayer.WaitingForTextInput);
            Assert.Contains("Opening line.", studio.LivePlayer.FullBoxDialogueText);

            studio.EnqueueKey(GlfwKey.PageDown);
            clock += 0.016;
            studio.StepFrame();
            Assert.True(studio.LivePlayer.WaitingForTextInput);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void DirectPlayerThemePaths_RejectIgnoredAndWrongCategorySameExtFiles_AndBacklogInvalidatesMiddleBranch_AndDisposeFlushesDirtyPrefs()
    {
        string tempRoot = CreateTempDir("mute_s3_gate_fixes");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            string projDir = Path.Combine(tempRoot, "proj");
            const string script = """
                "Shared intro."
                input_choice branch [
                  "left": "Go left"
                  "right": "Go right"
                ]
                if branch equals "left" {
                  "Left-only middle line."
                } else {
                  "Right-only middle line."
                }
                "Shared ending."
                """;
            var project = CreateRichTestProject(projDir, script);

            // 1. Add a .muteignore-d UI image and verify both ignored files and wrong-category same-extension files are rejected
            File.AppendAllText(project.MuteIgnoreFilePath, "\nignored_cover.png\n");
            File.Copy(
                Path.Combine(project.BackgroundsDirectory, "cabin.png"),
                Path.Combine(project.RootDirectory, "assets", "ui", "ignored_cover.png"),
                overwrite: true);
            project.RefreshAssetRegistry();

            Assert.False(MutePlayerThemeSettings.TryResolveTitleBackgroundPath(project, "assets/ui/ignored_cover.png", out _));
            Assert.False(MutePlayerThemeSettings.TryResolveWindowIconPath(project, "assets/bg/cabin.png", out _));
            Assert.False(MutePlayerThemeSettings.TryResolveTitleBackgroundPath(project, "assets/sprites/mina/neutral.png", out _));
            Assert.True(MutePlayerThemeSettings.TryResolveTitleBackgroundPath(project, "assets/bg/cabin.png", out _));

            // 2. StageBacklogOverlay middle-history invalidation after rollback + alternate branch with matching first & last lines
            var scriptIndex = MuteProjectScriptIndex.Build(project);
            var player = new MuteLivePlayer();
            player.StartFromBeginning(scriptIndex.ParseAndLintScript(File.ReadAllLines(Path.Combine(projDir, "scripts", "main.mscript")), Path.Combine(projDir, "scripts", "main.mscript")), scriptIndex);

            // Advance down "left" branch to "Shared ending."
            player.AdvanceOrSkip();
            player.AdvanceOrSkip();
            Assert.True(player.WaitingForChoiceInput);
            Assert.True(player.SubmitChoiceKey("left"));
            player.AdvanceOrSkip();
            player.AdvanceOrSkip();
            Assert.Contains("Shared ending.", player.FullBoxDialogueText);
            player.AdvanceOrSkip(); // settle final beat into History

            var backlog = new StageBacklogOverlay();
            var io = ImGui.GetIO();
            io.DisplaySize = new float2(1280, 720);
            io.DeltaTime = 1.0f / 60.0f;
            ImGui.NewFrame();
            backlog.Draw(ImGui.GetForegroundDrawList(), float2.Zero, new float2(1280, 720), 1.0, player, default);
            ImGui.Render();

            // Roll back to choice, take "right" branch to "Shared ending." (same count, same [0] & [^1], different middle!)
            Assert.True(player.TryRollback());
            Assert.True(player.TryRollback());
            Assert.True(player.WaitingForChoiceInput);
            Assert.True(player.SubmitChoiceKey("right"));
            player.AdvanceOrSkip();
            player.AdvanceOrSkip();
            Assert.Contains("Shared ending.", player.FullBoxDialogueText);
            player.AdvanceOrSkip();

            Assert.Contains(player.History, h => h.PlainText.Contains("Right-only middle line.", StringComparison.Ordinal));
            ImGui.NewFrame();
            backlog.Draw(ImGui.GetForegroundDrawList(), float2.Zero, new float2(1280, 720), 2.0, player, default);
            ImGui.Render();

            // 3. Unsaved dirty preferences flushed on Dispose() even if Preferences overlay stayed open
            string dataDir = Path.Combine(tempRoot, "data");
            var prefs = MutePlayerPreferences.Load(dataDir);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            double clock = 5.0;

            var app = new MutePlayerApp(
                window: null,
                renderer: renderer,
                audio: audio,
                project: project,
                scriptIndex: scriptIndex,
                saveStore: new MuteSaveStore(Path.Combine(dataDir, "saves")),
                persistentStore: MutePersistentStore.LoadFromDirectory(dataDir),
                preferences: prefs,
                clockSeconds: () => clock);

            app.OpenOverlay(MutePlayerOverlay.Preferences);
            // Simulate a live preference slider mutation while overlay remains open, then Dispose directly (Alt+F4 path)
            prefs.MasterVolume = 0.42f;
            typeof(MutePlayerApp)
                .GetField("_prefsDirtyPendingSave", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(app, true);
            Assert.False(File.Exists(prefs.FilePath));
            app.Dispose();

            Assert.True(File.Exists(prefs.FilePath));
            var reloadedPrefs = MutePlayerPreferences.Load(dataDir);
            Assert.Equal(0.42f, reloadedPrefs.MasterVolume, 2);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
