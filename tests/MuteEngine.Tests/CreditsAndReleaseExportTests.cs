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
using MuteEngine.Studio.Editor;
using MuteEngine.Studio.Settings;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MuteEngine.Tests;

[Collection("HeadlessImGui")]
public sealed class CreditsAndReleaseExportTests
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

    private static void WriteSilentWav(string path, int sampleRate = 22050, double seconds = 0.20)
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

    private static string CreateFakePlayerTemplateDir(string parentDir)
    {
        string templateDir = Path.Combine(parentDir, "fake_player_template");
        Directory.CreateDirectory(templateDir);
        File.WriteAllBytes(Path.Combine(templateDir, "MuteEngine.Player.exe"), "MZ_FAKE_PLAYER_EXE"u8.ToArray());
        File.WriteAllBytes(Path.Combine(templateDir, "MuteEngine.Player.dll"), "FAKE_PLAYER_DLL"u8.ToArray());
        File.WriteAllText(Path.Combine(templateDir, "MuteEngine.Player.runtimeconfig.json"), "{}");
        File.WriteAllText(Path.Combine(templateDir, "MuteEngine.Player.deps.json"), "{}");
        File.WriteAllText(Path.Combine(templateDir, "MuteEngine.Core.dll"), "FAKE_CORE_DLL");

        // Stale / dev clutter that MUST NOT be copied into Release Bundles
        File.WriteAllText(Path.Combine(templateDir, "MuteEngine.Player.pdb"), "DEV_PDB");
        File.WriteAllText(Path.Combine(templateDir, "MuteEngine.Core.xml"), "<doc/>");
        File.WriteAllText(Path.Combine(templateDir, "stale.tmp"), "TMP");
        File.WriteAllText(Path.Combine(templateDir, "player-prefs.json"), "{}");
        Directory.CreateDirectory(Path.Combine(templateDir, "saves"));
        File.WriteAllText(Path.Combine(templateDir, "saves", "slot_1.json"), "{}");
        Directory.CreateDirectory(Path.Combine(templateDir, "runtimes", "win-x64", "native"));
        File.WriteAllBytes(Path.Combine(templateDir, "runtimes", "win-x64", "native", "SDL3.dll"), [1, 2, 3, 4]);
        return templateDir;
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
    public void CreditsAssetDiscovery_WorksAcrossDiskAndMpakProviders_RespectsMuteIgnore()
    {
        string tempRoot = CreateTempDir("mute_credits_vfs");
        try
        {
            string projDir = Path.Combine(tempRoot, "proj");
            var proj = MuteProject.CreateNew(projDir, "Credits Discovery VN");
            File.AppendAllText(proj.MuteIgnoreFilePath, "\nscripts/ignored_credits.mcredits\n");

            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "credits.mcredits"), "# Default Credits\n");
            Directory.CreateDirectory(Path.Combine(proj.ScriptsDirectory, "endings"));
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "endings", "true_end.mcredits"), "# True Ending\n");
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "ignored_credits.mcredits"), "# Ignored\n");

            proj.RefreshAssetRegistry();

            Assert.True(MuteAssetTypes.IsCreditsFile("scripts/credits.mcredits"));
            Assert.True(MuteAssetTypes.IsCreditsFile("TRUE_END.MCREDITS"));
            Assert.False(MuteAssetTypes.IsCreditsFile("scripts/main.mscript"));

            Assert.Contains("credits", proj.CreditsKeys);
            Assert.Contains("true_end", proj.CreditsKeys);
            Assert.DoesNotContain("ignored_credits", proj.CreditsKeys);
            Assert.True(proj.ResolvedAssetPaths.ContainsKey("credits.credits"));
            Assert.True(proj.ResolvedAssetPaths.ContainsKey("credits.true_end"));
            Assert.False(proj.ResolvedAssetPaths.ContainsKey("credits.ignored_credits"));

            string mpakPath = Path.Combine(tempRoot, "credits_discovery.mpak");
            MuteArchivePacker.PackProject(proj, mpakPath);

            using var mpakProvider = MpakMuteAssetProvider.Open(mpakPath, proj.Settings.ArchivePassphrase);
            var packedProject = MuteProject.LoadFromAssetProvider(mpakProvider);

            Assert.Contains("credits", packedProject.CreditsKeys);
            Assert.Contains("true_end", packedProject.CreditsKeys);
            Assert.DoesNotContain("ignored_credits", packedProject.CreditsKeys);
            Assert.True(MuteCreditsParser.TryLoadFromProject(packedProject, "true_end", out var loadedDoc));
            Assert.NotNull(loadedDoc);
            Assert.Contains(loadedDoc.Items, i => i.Kind == MuteCreditsItemKind.Heading && i.PrimaryText == "True Ending");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void MuteCreditsParser_ParsesDeclarativeElements_ClampsSpeed_AndEmitsNonThrowingDiagnostics()
    {
        string tempRoot = CreateTempDir("mute_credits_parse");
        try
        {
            var proj = MuteProject.CreateNew(Path.Combine(tempRoot, "proj"), "Credits Parser VN");
            WriteSolidPng(Path.Combine(proj.BackgroundsDirectory, "night_sky.png"), 32, 32, 10, 15, 30);
            WriteSolidPng(Path.Combine(proj.UiDirectory, "studio_logo.png"), 32, 32, 220, 200, 100);
            WriteSilentWav(Path.Combine(proj.BgmDirectory, "ending_theme.wav"));
            proj.RefreshAssetRegistry();

            string validCredits = """
                // Closing credits
                *bg.night_sky bgm.ending_theme speed.80*

                # PROJECT MUTE ENGINE
                ## Core Team

                Director: Alex Vance
                [b]Lead Artist[/b]: [color=gold]Mina[/color]
                Visit https://example.com for soundtrack notes.

                *image.studio_logo*
                Thank you for [i]playing[/i]!
                """;

            var doc = MuteCreditsParser.Parse(validCredits, "scripts/ending.mcredits", proj);
            Assert.Empty(doc.Diagnostics);
            Assert.Equal("night_sky", doc.BackgroundKey);
            Assert.Equal("ending_theme", doc.BgmKey);
            Assert.Equal(80.0f, doc.ScrollSpeedPxPerSec);

            Assert.Contains(doc.Items, i => i.Kind == MuteCreditsItemKind.Heading && i.PrimaryText == "PROJECT MUTE ENGINE");
            Assert.Contains(doc.Items, i => i.Kind == MuteCreditsItemKind.Subheading && i.PrimaryText == "Core Team");
            Assert.Contains(doc.Items, i => i.Kind == MuteCreditsItemKind.RoleEntry && i.PrimaryText == "Director" && i.SecondaryText == "Alex Vance");
            Assert.Contains(doc.Items, i => i.Kind == MuteCreditsItemKind.RoleEntry && i.PrimaryText == "[b]Lead Artist[/b]" && i.SecondaryText == "[color=gold]Mina[/color]");
            Assert.Contains(doc.Items, i => i.Kind == MuteCreditsItemKind.Text && i.PrimaryText.Contains("https://example.com"));
            Assert.Contains(doc.Items, i => i.Kind == MuteCreditsItemKind.Image && i.PrimaryText == "studio_logo");
            Assert.Contains(doc.Items, i => i.Kind == MuteCreditsItemKind.Spacer);

            // Clamped speed + unknown asset + malformed directives must NEVER throw and must emit clear diagnostics
            string badCredits = """
                *bg.missing_bg bgm.missing_bgm speed.99999*
                *image.missing_logo*
                *unclosed_directive
                *speed.not_a_number*
                [color=notacolor]Bad color[/color]
                """;

            var badDoc = MuteCreditsParser.Parse(badCredits, "scripts/bad.mcredits", proj);
            Assert.Equal(MuteCreditsDocument.MaxScrollSpeedPxPerSec, badDoc.ScrollSpeedPxPerSec);
            Assert.True(badDoc.Diagnostics.Count >= 5, $"Expected diagnostics for bad bg/bgm/speed/image/unclosed/color, got {badDoc.Diagnostics.Count}");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void CreditsScriptStatement_LexesParsesFormatsAutocompletesLints_AndPreservesLivePlayerRollbackAndSaveLoad()
    {
        string tempRoot = CreateTempDir("mute_credits_mscript");
        try
        {
            var proj = MuteProject.CreateNew(Path.Combine(tempRoot, "proj"), "Credits Script VN");
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "credits.mcredits"), "# Default Credits\n");
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "ending.mcredits"), "# True Ending Credits\n");
            proj.RefreshAssetRegistry();

            string script = """
                char mina = "Mina"
                route = ""
                storyline "main" {
                  mina "Before choice."
                  input_choice route [
                    "good": "Good end"
                  ]
                  mina "Before credits."
                  credits   "ending"
                  mina "Post-credits epilogue."
                  credits
                }
                """;

            var parsed = MuteParserAndLinter.ParseAndLint(script, Path.Combine(proj.ScriptsDirectory, "main.mscript"), proj);
            Assert.Empty(parsed.Diagnostics);

            // Formatter normalizes spacing cleanly
            string formatted = MuteScriptFormatter.Format(script);
            Assert.Contains("\tcredits \"ending\"", formatted);
            Assert.Contains("\tcredits\n", formatted + "\n");

            // Autocomplete suggests credits keys inside quotes and keyword at line start
            string[] compLines = ["credits \""];
            var compParsed = MuteParser.Parse(compLines, "scripts/test.mscript");
            var quoteCompletions = MuteCompletionProvider.GetCompletions(compParsed, compLines, 0, compLines[0].Length, proj, isManualTrigger: true);
            Assert.Contains(quoteCompletions, c => c.Label == "ending");
            Assert.Contains(quoteCompletions, c => c.Label == "credits");

            string[] kwLines = ["cre"];
            var kwParsed = MuteParser.Parse(kwLines, "scripts/test.mscript");
            var kwCompletions = MuteCompletionProvider.GetCompletions(kwParsed, kwLines, 0, kwLines[0].Length, proj, isManualTrigger: true);
            Assert.Contains(kwCompletions, c => c.Label == "credits");

            // Linter warns when target .mcredits does not exist & errors on malformed credits statements
            string missingAndMalformed = """
                credits "does_not_exist"
                credits ""
                credits bare_unquoted
                credits "ending" "extra"
                """;
            var lintedBad = MuteParserAndLinter.ParseAndLint(missingAndMalformed, Path.Combine(proj.ScriptsDirectory, "bad.mscript"), proj);
            Assert.Contains(lintedBad.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Warning && d.Message.Contains("does_not_exist"));
            Assert.True(lintedBad.Diagnostics.Count(d => d.Severity == MuteDiagnosticSeverity.Error) >= 3);

            // LivePlayer execution + Rollback + Save/Load determinism around credits ops
            var player = new MuteLivePlayer { CharsPerSecond = 10_000.0 };
            player.StartFromBeginning(parsed);
            Assert.Contains("Before choice.", player.FullBoxDialogueText);

            player.AdvanceOrSkip(); // reveal
            player.AdvanceOrSkip(); // -> input_choice
            Assert.True(player.WaitingForChoiceInput);
            Assert.True(player.SubmitChoiceKey("good"));
            Assert.Contains("Before credits.", player.FullBoxDialogueText);

            var saveBeforeCredits = player.CaptureSaveData("slot_before");

            player.AdvanceOrSkip(); // reveal
            player.AdvanceOrSkip(); // -> credits "ending"
            Assert.True(player.WaitingForCredits);
            Assert.Equal("ending", player.PendingCreditsKey);
            Assert.False(player.IsFinished);

            // Rolling back while WaitingForCredits must restore "Before credits." cleanly!
            Assert.True(player.TryRollback());
            Assert.False(player.WaitingForCredits);
            Assert.Null(player.PendingCreditsKey);
            Assert.Contains("Before credits.", player.FullBoxDialogueText);

            // Re-enter credits "ending" and complete it -> resumes "Post-credits epilogue."
            player.AdvanceOrSkip(); // advance past already-settled beat -> credits "ending"
            Assert.True(player.WaitingForCredits);
            Assert.Equal("ending", player.PendingCreditsKey);

            Assert.True(player.CompleteCredits());
            Assert.False(player.WaitingForCredits);
            Assert.Contains("Post-credits epilogue.", player.FullBoxDialogueText);

            var saveAfterCredits = player.CaptureSaveData("slot_after");

            // Rollback from post-credits beat lands cleanly on pre-credits beat!
            Assert.True(player.TryRollback());
            Assert.Contains("Before credits.", player.FullBoxDialogueText);
            Assert.True(player.TryRollForward());
            Assert.Contains("Post-credits epilogue.", player.FullBoxDialogueText);

            // Advance into trailing bare `credits` (defaults to "credits") -> complete -> IsFinished!
            player.AdvanceOrSkip();
            Assert.True(player.WaitingForCredits);
            Assert.Equal("credits", player.PendingCreditsKey);
            Assert.True(player.CompleteCredits());
            Assert.True(player.IsFinished);

            // Save/Load FastPath (before and after credits)
            var loadedFast = new MuteLivePlayer { CharsPerSecond = 10_000.0 };
            Assert.True(loadedFast.TryLoadSaveData(saveAfterCredits, parsed, null, out var fastRes));
            Assert.Equal(MuteSaveLoadMode.SnapshotFastPath, fastRes.Mode);
            Assert.Contains("Post-credits epilogue.", loadedFast.FullBoxDialogueText);

            // Save/Load DecisionJournalReplay on patched script with an inserted beat before credits
            string patchedScript = """
                char mina = "Mina"
                route = ""
                storyline "main" {
                  mina "Inserted intro beat."
                  mina "Before choice."
                  input_choice route [
                    "good": "Good end"
                  ]
                  mina "Before credits."
                  credits "ending"
                  mina "Post-credits epilogue."
                  credits
                }
                """;
            var patchedParsed = MuteParser.Parse(patchedScript, parsed.FilePath);
            var loadedReplay = new MuteLivePlayer { CharsPerSecond = 10_000.0 };
            Assert.True(loadedReplay.TryLoadSaveData(saveAfterCredits, patchedParsed, null, out var replayRes));
            Assert.Equal(MuteSaveLoadMode.DecisionJournalReplay, replayRes.Mode);
            Assert.Contains("Post-credits epilogue.", loadedReplay.FullBoxDialogueText);

            Assert.True(loadedReplay.TryLoadSaveData(saveBeforeCredits, patchedParsed, null, out _));
            Assert.Contains("Before credits.", loadedReplay.FullBoxDialogueText);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void CreditsOverlay_AndStandalonePlayer_ScrollFastForwardSkip_AndTitleCreditsButton()
    {
        string tempRoot = CreateTempDir("mute_credits_player");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            string projDir = Path.Combine(tempRoot, "proj");
            var proj = MuteProject.CreateNew(projDir, "Credits Player VN");
            WriteSolidPng(Path.Combine(proj.BackgroundsDirectory, "stars.png"), 64, 36, 12, 16, 36);
            WriteSolidPng(Path.Combine(proj.UiDirectory, "badge.png"), 32, 32, 220, 180, 70);
            WriteSilentWav(Path.Combine(proj.BgmDirectory, "credits_song.wav"));

            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "credits.mcredits"), """
                *bg.stars bgm.credits_song speed.120*
                # CREDITS
                Director: Mute Note
                *image.badge*
                [b]Thanks for playing![/b]
                """);

            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "main.mscript"), """
                "The final line."
                credits "credits"
                """);

            proj.RefreshAssetRegistry();
            var scriptIndex = MuteProjectScriptIndex.Build(proj);

            // 1. Deterministic MuteCreditsOverlay speed & 3x fast-forward test
            Assert.True(MuteCreditsParser.TryLoadFromProject(proj, "credits", out var creditsDoc));
            var overlay = new MuteCreditsOverlay();
            overlay.Start(creditsDoc, "credits");
            Assert.True(overlay.IsActive);
            Assert.False(overlay.IsCompleted);

            overlay.Update(0.5, fastForward: false);
            float normalScroll = overlay.ScrollOffsetVirtualPx;
            Assert.InRange(normalScroll, 59.9f, 60.1f); // 120 px/s * 0.5s = 60

            overlay.Update(0.5, fastForward: true);
            float deltaFast = overlay.ScrollOffsetVirtualPx - normalScroll;
            Assert.InRange(deltaFast, 179.9f, 180.1f); // 120 * 3 * 0.5 = 180

            // Pump until natural completion
            for (int i = 0; i < 200 && !overlay.IsCompleted; i++)
                overlay.Update(0.1, fastForward: true);
            Assert.True(overlay.IsCompleted);
            Assert.False(overlay.IsActive);

            // 2. MutePlayerApp end-to-end: Title Credits button + Story credits -> Title
            string dataDir = Path.Combine(tempRoot, "data");
            double clock = 1.0;
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            using var app = new MutePlayerApp(
                window: null,
                renderer: renderer,
                audio: audio,
                project: proj,
                scriptIndex: scriptIndex,
                saveStore: new MuteSaveStore(Path.Combine(dataDir, "saves")),
                persistentStore: MutePersistentStore.LoadFromDirectory(dataDir),
                preferences: MutePlayerPreferences.Load(dataDir),
                clockSeconds: () => clock);

            app.StepFrame();
            Assert.Equal(MutePlayerScreen.Title, app.Screen);
            Assert.True(app.LastTitleButtonRects.ContainsKey("Credits"), "Title Screen must show 'Credits' button when credits.mcredits exists.");

            // Launch Credits from Title Screen, render frames, then skip with Esc -> returns to Title
            app.StartTitleCredits();
            clock += 0.05;
            app.StepFrame();
            Assert.Equal(MutePlayerScreen.Credits, app.Screen);
            Assert.True(app.CreditsOverlay.IsActive);
            Assert.Equal("credits_song", audio.CurrentBgmKey);

            app.EnqueueKey(GlfwKey.Escape);
            clock += 0.05;
            app.StepFrame();
            Assert.Equal(MutePlayerScreen.Title, app.Screen);
            Assert.False(app.CreditsOverlay.IsActive);

            // Launch story -> advance past final line -> rolls credits -> completes naturally -> returns to Title
            app.StartNewGame();
            clock += 0.05;
            app.StepFrame();
            Assert.Equal(MutePlayerScreen.Playing, app.Screen);

            app.EnqueueKey(GlfwKey.Space); // reveal line
            clock += 0.05;
            app.StepFrame();
            app.EnqueueKey(GlfwKey.Space); // advance into credits "credits"
            clock += 0.05;
            app.StepFrame();
            Assert.Equal(MutePlayerScreen.Credits, app.Screen);
            Assert.True(app.CreditsOverlay.IsActive);

            for (int f = 0; f < 300 && app.Screen == MutePlayerScreen.Credits; f++)
            {
                clock += 0.08;
                app.StepFrame();
            }

            Assert.Equal(MutePlayerScreen.Title, app.Screen);
            Assert.False(app.CreditsOverlay.IsActive);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ReleaseExporter_AndStudio1ClickTestPackedBuild_ProducePlayableBundle_AndValidateErrors()
    {
        string tempRoot = CreateTempDir("mute_release_export");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            string projDir = Path.Combine(tempRoot, "my_vn_project");
            var proj = MuteProject.CreateNew(projDir, "Starlight: Echoes / Demo");
            proj.Settings.ArchivePassphrase = "release-secret-2026";
            proj.SaveProjectMetadata();

            WriteSolidPng(Path.Combine(proj.BackgroundsDirectory, "bg_intro.png"), 32, 32, 20, 40, 80);
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "credits.mcredits"), "# Starlight Credits\nDev: Team\n");
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "main.mscript"), """
                *bg.bg_intro*
                "Welcome to Starlight."
                credits "credits"
                """);
            proj.RefreshAssetRegistry();

            string fakeTemplateDir = CreateFakePlayerTemplateDir(tempRoot);

            // 1. Missing or invalid template directory returns actionable diagnostic (no throw, no partial crash)
            var badTemplateRes = MuteReleaseExporter.ExportReleaseBundle(proj, new MuteReleaseExportOptions
            {
                OutputDirectory = Path.Combine(tempRoot, "bad_out"),
                PlayerTemplateDirectory = Path.Combine(tempRoot, "does_not_exist")
            });
            Assert.False(badTemplateRes.Succeeded);
            Assert.False(string.IsNullOrWhiteSpace(badTemplateRes.ErrorMessage));

            // 2. Full Release Bundle export
            string exportDir = Path.Combine(tempRoot, "release_bundle");
            var exportRes = MuteReleaseExporter.ExportReleaseBundle(proj, new MuteReleaseExportOptions
            {
                OutputDirectory = exportDir,
                PlayerTemplateDirectory = fakeTemplateDir,
                PortableSaves = true,
                StartFullscreen = false
            });

            Assert.True(exportRes.Succeeded, exportRes.ErrorMessage);
            Assert.True(File.Exists(exportRes.ArchivePath));
            Assert.True(File.Exists(exportRes.ManifestPath));
            Assert.True(File.Exists(exportRes.ExecutablePath));
            Assert.False(File.Exists(Path.Combine(exportDir, "MuteEngine.Player.exe"))); // renamed cleanly
            Assert.EndsWith(".exe", exportRes.ExecutablePath, StringComparison.OrdinalIgnoreCase);
            Assert.False(Path.GetFileName(exportRes.ExecutablePath).Contains(':'));
            Assert.False(Path.GetFileName(exportRes.ExecutablePath).Contains('/'));

            // Dev clutter stripped, native runtime preserved
            Assert.False(File.Exists(Path.Combine(exportDir, "MuteEngine.Player.pdb")));
            Assert.False(File.Exists(Path.Combine(exportDir, "MuteEngine.Core.xml")));
            Assert.False(File.Exists(Path.Combine(exportDir, "stale.tmp")));
            Assert.False(File.Exists(Path.Combine(exportDir, "player-prefs.json")));
            Assert.False(Directory.Exists(Path.Combine(exportDir, "saves")));
            Assert.True(File.Exists(Path.Combine(exportDir, "runtimes", "win-x64", "native", "SDL3.dll")));

            // Verify game.mpak magic is MPAK200\0 and release.mute.json boots via MutePlayerLaunchConfig!
            byte[] magic = new byte[8];
            using (var fs = File.OpenRead(exportRes.ArchivePath))
                fs.ReadExactly(magic);
            Assert.Equal("MPAK200\0"u8.ToArray(), magic);

            var launchConfig = MutePlayerLaunchConfig.Parse([], baseDirectory: exportDir);
            Assert.True(launchConfig.IsArchive);
            Assert.Equal(Path.GetFullPath(exportRes.ArchivePath), Path.GetFullPath(launchConfig.TargetPath!));
            Assert.Equal("release-secret-2026", launchConfig.Passphrase);
            Assert.True(launchConfig.PortableSaves);

            var (openedProvider, openedProject, openedIndex) = launchConfig.OpenProject();
            using (openedProvider)
            {
                Assert.Equal("Starlight: Echoes / Demo", openedProject.Settings.Title);
                Assert.Contains("credits", openedProject.CreditsKeys);
                Assert.NotEmpty(openedIndex.ScriptFullPaths);
            }

            // 3. Studio .mcredits editing + Play Live credits preview + 1-Click Test Packed Build with mock launcher
            string settingsPath = Path.Combine(tempRoot, "studio_user_settings.json");
            var studioSettings = MuteStudioSettings.Load(settingsPath);
            using var studioAudio = new MuteAudioService(enableHardwareAudio: false);
            using var studioRenderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            using var studioApp = new MuteStudioApp(
                window: null,
                renderer: studioRenderer,
                audio: studioAudio,
                initialProject: proj,
                enableNativeDialogs: false,
                settings: studioSettings);

            // Open .mcredits tab in Studio
            string creditsPath = Path.Combine(proj.ScriptsDirectory, "credits.mcredits");
            studioApp.OpenOrFocusScriptTab(creditsPath);
            Assert.NotNull(studioApp.ActiveTab);
            Assert.Equal(MuteDocumentKind.MuteCredits, studioApp.ActiveTab!.DocumentKind);

            // Switch back to main.mscript and preview credits in Play Live
            studioApp.OpenOrFocusScriptTab(Path.Combine(proj.ScriptsDirectory, "main.mscript"));
            studioApp.StartPlayLive(restartFromBeginning: true);
            studioApp.StepFrame();
            studioApp.HandleStageCanvasClick(); // reveal
            studioApp.HandleStageCanvasClick(); // enter credits
            studioApp.StepFrame();
            Assert.True(studioApp.CreditsOverlay.IsActive);

            // 1-Click Test Packed Build stages <project>/build/_test_release/ and invokes mock launcher
            MutePackedBuildLaunchRequest? capturedLaunch = null;
            studioApp.PlayerTemplateDirectoryOverride = fakeTemplateDir;
            studioApp.PackedBuildProcessLauncher = req =>
            {
                capturedLaunch = req;
                return true;
            };

            var testBuildResult = studioApp.TestPackedBuild();
            Assert.True(testBuildResult.Succeeded, testBuildResult.ErrorMessage);
            Assert.NotNull(capturedLaunch);
            string expectedTestReleaseDir = Path.GetFullPath(Path.Combine(proj.RootDirectory, "build", "_test_release"));
            Assert.Equal(expectedTestReleaseDir, Path.GetFullPath(capturedLaunch!.WorkingDirectory));
            Assert.True(File.Exists(capturedLaunch.ExecutablePath));
            Assert.True(File.Exists(capturedLaunch.ArchivePath));
            Assert.True(File.Exists(capturedLaunch.ManifestPath));
            Assert.Contains("release.mute.json", capturedLaunch.Arguments, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void MuteStudioApp_PlayLiveCredits_SpaceAndHDoNotSkipOrOpenBacklog_WhileEscSkipsCleanly()
    {
        string tempRoot = CreateTempDir("mute_studio_credits_keys");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            var proj = MuteProject.CreateNew(Path.Combine(tempRoot, "proj"), "Studio Credits Keys VN");
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "ending.mcredits"), "*speed.60*\n# Credits\nDev: Team\n");
            string mainPath = Path.Combine(proj.ScriptsDirectory, "main.mscript");
            File.WriteAllText(mainPath, """
                "Before credits."
                credits "ending"
                "After credits."
                """);
            proj.RefreshAssetRegistry();

            var settings = MuteStudioSettings.Load(Path.Combine(tempRoot, "settings.json"));
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            using var studioApp = new MuteStudioApp(
                window: null,
                renderer: renderer,
                audio: audio,
                initialProject: proj,
                enableNativeDialogs: false,
                settings: settings);

            studioApp.OpenOrFocusScriptTab(mainPath);
            studioApp.StartPlayLive(restartFromBeginning: true);
            studioApp.StepFrame();
            studioApp.HandleStageCanvasClick(); // reveal
            studioApp.HandleStageCanvasClick(); // enter credits
            studioApp.StepFrame();

            Assert.True(studioApp.CreditsOverlay.IsActive);
            Assert.False(studioApp.StagePreview.IsBacklogOpen);

            // Space & H must NOT skip credits or open Backlog behind credits
            studioApp.EnqueueKey(GlfwKey.Space);
            studioApp.EnqueueKey(GlfwKey.H);
            studioApp.StepFrame();

            Assert.True(studioApp.CreditsOverlay.IsActive);
            Assert.True(studioApp.LivePlayer.WaitingForCredits);
            Assert.False(studioApp.StagePreview.IsBacklogOpen);

            // Esc skips credits cleanly into the post-credits beat
            studioApp.EnqueueKey(GlfwKey.Escape);
            studioApp.StepFrame();

            Assert.False(studioApp.CreditsOverlay.IsActive);
            Assert.False(studioApp.LivePlayer.WaitingForCredits);
            Assert.Contains("After credits.", studioApp.LivePlayer.FullBoxDialogueText);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ReleaseExporterAndStudioPack_HandleTrailingSeparatorsRootCleanGuardReservedTitlesAndBuildExclusion()
    {
        string tempRoot = CreateTempDir("mute_export_guards");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            var proj = MuteProject.CreateNew(Path.Combine(tempRoot, "proj"), "CON");
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "main.mscript"), "\"Hello.\"\n");
            // Delete .muteignore so build/ exclusion depends on explicit excludeDirectory guard
            if (File.Exists(proj.MuteIgnoreFilePath))
                File.Delete(proj.MuteIgnoreFilePath);
            Directory.CreateDirectory(Path.Combine(proj.RootDirectory, "build", "_test_release"));
            File.WriteAllText(Path.Combine(proj.RootDirectory, "build", "_test_release", "stale_artifact.txt"), "DO_NOT_PACK");
            proj.RefreshAssetRegistry();

            string fakeTemplateDir = CreateFakePlayerTemplateDir(tempRoot);

            // 1. CleanOutputDirectory targeting drive root MUST be rejected cleanly
            string driveRoot = Path.GetPathRoot(tempRoot)!;
            var rootCleanRes = MuteReleaseExporter.ExportReleaseBundle(proj, new MuteReleaseExportOptions
            {
                OutputDirectory = driveRoot,
                PlayerTemplateDirectory = fakeTemplateDir,
                CleanOutputDirectory = true
            });
            Assert.False(rootCleanRes.Succeeded);
            Assert.False(string.IsNullOrWhiteSpace(rootCleanRes.ErrorMessage));

            // 2. OutputDirectory with trailing separator exports all runtime files cleanly
            string outWithSep = Path.Combine(tempRoot, "sep_out") + Path.DirectorySeparatorChar;
            var sepRes = MuteReleaseExporter.ExportReleaseBundle(proj, new MuteReleaseExportOptions
            {
                OutputDirectory = outWithSep,
                PlayerTemplateDirectory = fakeTemplateDir + Path.DirectorySeparatorChar
            });
            Assert.True(sepRes.Succeeded, sepRes.ErrorMessage);
            Assert.True(sepRes.CopiedRuntimeFileCount >= 5);
            Assert.Equal("MuteGame.exe", Path.GetFileName(sepRes.ExecutablePath));
            Assert.True(File.Exists(sepRes.ExecutablePath));

            // 3. MuteStudioApp.PackObfuscatedArchive sanitizes reserved/empty titles and excludes build/
            var settings = MuteStudioSettings.Load(Path.Combine(tempRoot, "settings.json"));
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            using var studioApp = new MuteStudioApp(
                window: null,
                renderer: renderer,
                audio: audio,
                initialProject: proj,
                enableNativeDialogs: false,
                settings: settings);

            var packRes = studioApp.PackObfuscatedArchive();
            Assert.True(packRes.Succeeded, packRes.ErrorMessage);
            Assert.Equal("MuteGame.mpak", Path.GetFileName(packRes.ArchivePath));
            Assert.True(File.Exists(packRes.ArchivePath));

            using var reader = MuteArchiveReader.Open(packRes.ArchivePath, proj.Settings.ArchivePassphrase);
            Assert.DoesNotContain(reader.Entries, e => e.RelativePath.StartsWith("build/", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ReleaseBundleMpakBoot_PlaysTitleAndStoryCreditsWithBackgroundAndInlineImageCleanly()
    {
        string tempRoot = CreateTempDir("mute_bundle_credits_e2e");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            string projDir = Path.Combine(tempRoot, "proj");
            var proj = MuteProject.CreateNew(projDir, "Bundle Credits E2E");
            WriteSolidPng(Path.Combine(proj.BackgroundsDirectory, "starfield.png"), 64, 36, 15, 20, 45);
            WriteSolidPng(Path.Combine(proj.UiDirectory, "crest.png"), 32, 32, 240, 210, 90);
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "credits.mcredits"), """
                *bg.starfield speed.200*
                # STARFIELD CREDITS
                Director: Studio
                *image.crest*
                [b]The End[/b]
                """);
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "main.mscript"), """
                "Farewell."
                credits "credits"
                """);
            proj.RefreshAssetRegistry();

            string templateDir = CreateFakePlayerTemplateDir(tempRoot);
            string exportDir = Path.Combine(tempRoot, "exported_bundle");
            var exportRes = MuteReleaseExporter.ExportReleaseBundle(proj, new MuteReleaseExportOptions
            {
                OutputDirectory = exportDir,
                PlayerTemplateDirectory = templateDir,
                PortableSaves = true
            });
            Assert.True(exportRes.Succeeded, exportRes.ErrorMessage);

            var launchCfg = MutePlayerLaunchConfig.Parse([], baseDirectory: exportDir);
            var (provider, loadedProj, scriptIndex) = launchCfg.OpenProject();
            using (provider)
            {
                string dataDir = Path.Combine(tempRoot, "data");
                double clock = 1.0;
                using var audio = new MuteAudioService(enableHardwareAudio: false);
                using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
                using var app = new MutePlayerApp(
                    window: null,
                    renderer: renderer,
                    audio: audio,
                    project: loadedProj,
                    scriptIndex: scriptIndex,
                    saveStore: new MuteSaveStore(Path.Combine(dataDir, "saves")),
                    persistentStore: MutePersistentStore.LoadFromDirectory(dataDir),
                    preferences: MutePlayerPreferences.Load(dataDir),
                    clockSeconds: () => clock);

                app.StepFrame();
                Assert.True(app.StartTitleCredits());
                for (int i = 0; i < 6; i++)
                {
                    clock += 0.05;
                    app.StepFrame();
                }
                Assert.Equal(MutePlayerScreen.Credits, app.Screen);
                app.EnqueueKey(GlfwKey.Escape);
                clock += 0.05;
                app.StepFrame();
                Assert.Equal(MutePlayerScreen.Title, app.Screen);

                // In-story credits from .mpak -> completes naturally back to Title
                app.StartNewGame();
                clock += 0.05;
                app.StepFrame();
                app.EnqueueKey(GlfwKey.Space);
                clock += 0.05;
                app.StepFrame();
                app.EnqueueKey(GlfwKey.Space);
                clock += 0.05;
                app.StepFrame();
                Assert.Equal(MutePlayerScreen.Credits, app.Screen);

                for (int f = 0; f < 200 && app.Screen == MutePlayerScreen.Credits; f++)
                {
                    clock += 0.08;
                    app.StepFrame();
                }
                Assert.Equal(MutePlayerScreen.Title, app.Screen);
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
    public void MutePlayerApp_OmittedCreditsBgmPreservesActiveTrack_AndConsecutiveMissingCreditsRecoverCleanly()
    {
        string tempRoot = CreateTempDir("mute_credits_bgm_and_missing");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            var proj = MuteProject.CreateNew(Path.Combine(tempRoot, "proj"), "Bgm And Missing Credits VN");
            WriteSilentWav(Path.Combine(proj.BgmDirectory, "story_theme.wav"));
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "silent_header.mcredits"), """
                *speed.120*
                # No BGM Override
                """);
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "main.mscript"), """
                *bgm.story_theme*
                "Opening line."
                credits "silent_header"
                credits "missing_a"
                credits "missing_b"
                "Recovered after consecutive missing credits."
                """);
            proj.RefreshAssetRegistry();

            var scriptIndex = MuteProjectScriptIndex.Build(proj);
            string dataDir = Path.Combine(tempRoot, "data");
            double clock = 1.0;
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            using var app = new MutePlayerApp(
                window: null,
                renderer: renderer,
                audio: audio,
                project: proj,
                scriptIndex: scriptIndex,
                saveStore: new MuteSaveStore(Path.Combine(dataDir, "saves")),
                persistentStore: MutePersistentStore.LoadFromDirectory(dataDir),
                preferences: MutePlayerPreferences.Load(dataDir),
                clockSeconds: () => clock);

            app.StartNewGame();
            clock += 0.05;
            app.StepFrame();
            Assert.Equal("story_theme", audio.CurrentBgmKey);

            // Enter silent_header.mcredits (omits *bgm.*) -> must preserve story_theme!
            app.EnqueueKey(GlfwKey.Space);
            clock += 0.05;
            app.StepFrame();
            app.EnqueueKey(GlfwKey.Space);
            clock += 0.05;
            app.StepFrame();

            Assert.Equal(MutePlayerScreen.Credits, app.Screen);
            Assert.Equal("story_theme", audio.CurrentBgmKey);

            // Skip silent_header -> consecutively hits missing_a & missing_b -> immediately recovers onto dialogue beat!
            app.EnqueueKey(GlfwKey.Escape);
            clock += 0.05;
            app.StepFrame();

            Assert.Equal(MutePlayerScreen.Playing, app.Screen);
            Assert.False(app.LivePlayer.WaitingForCredits);
            Assert.Contains("missing_b.mcredits", app.LastToastMessage ?? string.Empty);
            Assert.Contains("Recovered after consecutive missing credits.", app.LivePlayer.FullBoxDialogueText);
            Assert.Equal("story_theme", audio.CurrentBgmKey);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void MuteStudioApp_MissingEntryScriptFallback_SkipsAlphabeticallyEarlierCreditsFileAndStartsPlayLiveOnMscript()
    {
        string tempRoot = CreateTempDir("mute_studio_fallback_mscript");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            string projDir = Path.Combine(tempRoot, "proj");
            var proj = MuteProject.CreateNew(projDir, "Fallback Script VN");
            // Delete scripts/main.mscript, add scripts/credits.mcredits (alphabetically BEFORE scripts/scene_1.mscript)
            File.Delete(Path.Combine(proj.ScriptsDirectory, "main.mscript"));
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "credits.mcredits"), "# Credits\nAuthor: Dev\n");
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "scene_1.mscript"), "\"Playable scene one.\"\n");
            proj.Settings.EntryScript = "scripts/missing_entry.mscript";
            proj.SaveProjectMetadata();
            proj.RefreshAssetRegistry();

            var settings = MuteStudioSettings.Load(Path.Combine(tempRoot, "settings"));
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            using var renderer = new HeadlessMockRenderer();
            double clock = 1.0;

            using var studio = new MuteStudioApp(
                window: null,
                renderer: renderer,
                audio: audio,
                initialProject: proj,
                enableNativeDialogs: false,
                settings: settings);
            studio.ClockSeconds = () => clock;

            // 1. OpenDefaultProjectEntryScript must open scene_1.mscript, NOT credits.mcredits
            Assert.NotNull(studio.ActiveTab);
            Assert.Equal(MuteDocumentKind.MuteScript, studio.ActiveTab!.DocumentKind);
            Assert.EndsWith("scene_1.mscript", studio.ActiveTab.FullPath, StringComparison.OrdinalIgnoreCase);

            // 2. Even if the user switches active tab to credits.mcredits, StartPlayLive fallback must jump to scene_1.mscript and start!
            studio.OpenOrFocusScriptTab(Path.Combine(proj.ScriptsDirectory, "credits.mcredits"));
            Assert.Equal(MuteDocumentKind.MuteCredits, studio.ActiveTab!.DocumentKind);

            studio.StartPlayLive(restartFromBeginning: true);
            clock += 0.016;
            studio.StepFrame();

            Assert.True(studio.IsPlayLive);
            Assert.Equal(MuteDocumentKind.MuteScript, studio.ActiveTab!.DocumentKind);
            Assert.Contains("Playable scene one.", studio.LivePlayer.FullBoxDialogueText);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
