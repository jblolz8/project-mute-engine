using System.Text;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Persistence;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Player;
using MuteEngine.Runtime.Audio;
using MuteEngine.Runtime.Rendering;
using MuteEngine.Runtime.Stage;
using MuteEngine.Studio.Editor;
using MuteEngine.Studio.Settings;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MuteEngine.Tests;

[Collection("HeadlessImGui")]
public sealed class CreditsOverlayPlayerAndStudioTests
{
    private const ImGuiWindowFlags HeadlessHostWindowFlags =
        ImGuiWindowFlags.NoTitleBar |
        ImGuiWindowFlags.NoResize |
        ImGuiWindowFlags.NoMove |
        ImGuiWindowFlags.NoScrollbar |
        ImGuiWindowFlags.NoScrollWithMouse |
        ImGuiWindowFlags.NoSavedSettings |
        ImGuiWindowFlags.NoBackground |
        ImGuiWindowFlags.NoInputs;

    [Fact]
    public void MuteCreditsOverlay_NonFiniteDeltasZeroAreaAndClickBounds_And800LineMultiResSoak_AreDeterministic()
    {
        string tempRoot = CreateTempDir("mute_credits_overlay");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            var proj = MuteProject.CreateNew(Path.Combine(tempRoot, "proj"), "Overlay Stress VN");
            WriteSolidPng(Path.Combine(proj.BackgroundsDirectory, "night_stars.png"), 64, 36, 12, 16, 36);
            WriteSolidPng(Path.Combine(proj.UiDirectory, "emblem.png"), 32, 32, 220, 180, 70);
            proj.RefreshAssetRegistry();

            using var renderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            MuteFontFamily stageFonts = MuteStageRenderer.ResolveStageFontFamily(renderer, ((IMuteRenderer)renderer).StageDialogueFont);

            // Part A: Non-finite deltas, zero-area Draw safety, letterboxed click bounds, and finish clamp
            var docA = MuteCreditsParser.Parse(
                "*speed.100*\n# Title\nRole: Name",
                Path.Combine(proj.ScriptsDirectory, "credits.mcredits"),
                proj);
            Assert.Empty(docA.Diagnostics);

            var overlay = new MuteCreditsOverlay();
            overlay.Start(docA, "credits");

            Assert.False(overlay.Update(-5.0));
            Assert.False(overlay.Update(double.NaN));
            Assert.False(overlay.Update(double.PositiveInfinity));
            Assert.False(overlay.Update(double.NegativeInfinity));
            Assert.Equal(0.0f, overlay.ScrollOffsetVirtualPx);
            Assert.True(overlay.IsActive);
            Assert.False(overlay.IsCompleted);

            // Zero-area stage bounds must render cleanly without throwing
            bool zeroAreaResult = DrawCreditsFrame(
                overlay,
                stageMin: new float2(100.0f, 100.0f),
                stageMax: new float2(100.0f, 100.0f),
                timeSeconds: 0.0,
                proj,
                renderer,
                stageFonts,
                allowClickSkip: true,
                mousePos: new float2(100.0f, 100.0f),
                mouseDown: false);
            Assert.False(zeroAreaResult);

            float2 letterboxMin = new(160.0f, 0.0f);
            float2 letterboxMax = new(1120.0f, 720.0f);

            // Release -> left-click outside stage at (20, 360) must return false
            Assert.False(DrawCreditsFrame(overlay, letterboxMin, letterboxMax, 0.016, proj, renderer, stageFonts, allowClickSkip: true, mousePos: new float2(20.0f, 360.0f), mouseDown: false));
            Assert.False(DrawCreditsFrame(overlay, letterboxMin, letterboxMax, 0.032, proj, renderer, stageFonts, allowClickSkip: true, mousePos: new float2(20.0f, 360.0f), mouseDown: true));

            // Release -> left-click inside stage at (640, 360) with allowClickSkip: false must return false
            Assert.False(DrawCreditsFrame(overlay, letterboxMin, letterboxMax, 0.048, proj, renderer, stageFonts, allowClickSkip: false, mousePos: new float2(640.0f, 360.0f), mouseDown: false));
            Assert.False(DrawCreditsFrame(overlay, letterboxMin, letterboxMax, 0.064, proj, renderer, stageFonts, allowClickSkip: false, mousePos: new float2(640.0f, 360.0f), mouseDown: true));

            // Release -> left-click inside stage at (640, 360) with allowClickSkip: true must return true
            Assert.False(DrawCreditsFrame(overlay, letterboxMin, letterboxMax, 0.080, proj, renderer, stageFonts, allowClickSkip: true, mousePos: new float2(640.0f, 360.0f), mouseDown: false));
            Assert.True(DrawCreditsFrame(overlay, letterboxMin, letterboxMax, 0.096, proj, renderer, stageFonts, allowClickSkip: true, mousePos: new float2(640.0f, 360.0f), mouseDown: true));

            // Release mouse state cleanly before soak
            DrawCreditsFrame(overlay, letterboxMin, letterboxMax, 0.112, proj, renderer, stageFonts, allowClickSkip: false, mousePos: new float2(0.0f, 0.0f), mouseDown: false);

            // Massive dt clamps cleanly to exact finish distance; subsequent Update stays completed without advancing
            float expectedFinishA = 720.0f + overlay.TotalContentHeightVirtualPx + 28.0f;
            Assert.True(overlay.Update(10000.0));
            Assert.Equal(expectedFinishA, overlay.ScrollOffsetVirtualPx);
            Assert.False(overlay.IsActive);
            Assert.True(overlay.IsCompleted);

            Assert.True(overlay.Update(1.0));
            Assert.Equal(expectedFinishA, overlay.ScrollOffsetVirtualPx);

            // Part B: 800-line .mcredits spanning all 6 MuteCreditsItemKind kinds + multi-res dual-run soak
            var lines800 = new List<string>(800)
            {
                "*bg.night_stars speed.10*"
            };
            for (int block = 0; block < 133; block++)
            {
                lines800.Add($"# Section {block}");
                lines800.Add($"## Team {block}");
                lines800.Add($"Role {block}: Contributor {block}");
                lines800.Add($"Special thanks to [b]Supporter {block}[/b] for testing!");
                lines800.Add("*image.emblem*");
                lines800.Add(string.Empty);
            }
            lines800.Add("# FIN");
            Assert.Equal(800, lines800.Count);

            var soakDoc = MuteCreditsParser.Parse(lines800, Path.Combine(proj.ScriptsDirectory, "soak.mcredits"), proj);
            Assert.Empty(soakDoc.Diagnostics);
            Assert.Contains(soakDoc.Items, i => i.Kind == MuteCreditsItemKind.Heading);
            Assert.Contains(soakDoc.Items, i => i.Kind == MuteCreditsItemKind.Subheading);
            Assert.Contains(soakDoc.Items, i => i.Kind == MuteCreditsItemKind.RoleEntry);
            Assert.Contains(soakDoc.Items, i => i.Kind == MuteCreditsItemKind.Text);
            Assert.Contains(soakDoc.Items, i => i.Kind == MuteCreditsItemKind.Image);
            Assert.Contains(soakDoc.Items, i => i.Kind == MuteCreditsItemKind.Spacer);

            var overlayA = new MuteCreditsOverlay();
            var overlayB = new MuteCreditsOverlay();
            overlayA.Start(soakDoc, "soak");
            overlayB.Start(soakDoc, "soak");
            Assert.True(overlayA.TotalContentHeightVirtualPx > 25_000.0f);
            Assert.Equal(overlayA.TotalContentHeightVirtualPx, overlayB.TotalContentHeightVirtualPx);

            double[] dtSchedule = [1.0 / 120.0, 1.0 / 60.0, 1.0 / 30.0];
            var rng = new Random(1337);
            double expectedVirtualPx = 0.0;

            (float2 Min, float2 Max, float2 DisplaySize)[] multiResViewports =
            [
                (new float2(0.0f, 0.0f), new float2(640.0f, 360.0f), new float2(640.0f, 360.0f)),
                (new float2(0.0f, 0.0f), new float2(1280.0f, 720.0f), new float2(1280.0f, 720.0f)),
                (new float2(0.0f, 0.0f), new float2(3840.0f, 2160.0f), new float2(3840.0f, 2160.0f))
            ];

            for (int step = 0; step < 1500; step++)
            {
                double dt = dtSchedule[rng.Next(dtSchedule.Length)];
                bool fastForward = (step % 7) < 3;
                float effectiveSpeed = soakDoc.ScrollSpeedPxPerSec * (fastForward ? MuteCreditsOverlay.FastForwardMultiplier : 1.0f);
                expectedVirtualPx += effectiveSpeed * dt;

                float prevA = overlayA.ScrollOffsetVirtualPx;
                bool doneA = overlayA.Update(dt, fastForward);
                bool doneB = overlayB.Update(dt, fastForward);

                Assert.False(doneA);
                Assert.Equal(doneA, doneB);
                Assert.True(float.IsFinite(overlayA.ScrollOffsetVirtualPx));
                Assert.True(overlayA.ScrollOffsetVirtualPx > prevA);
                Assert.True(Math.Abs(overlayA.ScrollOffsetVirtualPx - expectedVirtualPx) < 0.5);
                Assert.Equal(
                    BitConverter.SingleToInt32Bits(overlayA.ScrollOffsetVirtualPx),
                    BitConverter.SingleToInt32Bits(overlayB.ScrollOffsetVirtualPx));

                if (step % 300 == 0)
                {
                    foreach (var vp in multiResViewports)
                    {
                        bool clicked = DrawCreditsFrame(
                            overlayA,
                            vp.Min,
                            vp.Max,
                            step * 0.016,
                            proj,
                            renderer,
                            stageFonts,
                            allowClickSkip: false,
                            mousePos: new float2(0.0f, 0.0f),
                            mouseDown: false,
                            displaySize: vp.DisplaySize);
                        Assert.False(clicked);
                    }
                }
            }

            int completionStepA = -1;
            int completionStepB = -1;
            for (int pump = 0; pump < 10_000 && (!overlayA.IsCompleted || !overlayB.IsCompleted); pump++)
            {
                bool doneA = overlayA.Update(0.5, fastForward: true);
                bool doneB = overlayB.Update(0.5, fastForward: true);

                if (doneA && completionStepA < 0)
                    completionStepA = pump;
                if (doneB && completionStepB < 0)
                    completionStepB = pump;

                Assert.Equal(
                    BitConverter.SingleToInt32Bits(overlayA.ScrollOffsetVirtualPx),
                    BitConverter.SingleToInt32Bits(overlayB.ScrollOffsetVirtualPx));
            }

            Assert.True(completionStepA >= 0);
            Assert.Equal(completionStepA, completionStepB);
            Assert.True(overlayA.IsCompleted);
            Assert.True(overlayB.IsCompleted);
            Assert.False(overlayA.IsActive);
            Assert.False(overlayB.IsActive);

            float expectedFinish = 720.0f + overlayA.TotalContentHeightVirtualPx + 28.0f;
            Assert.Equal(BitConverter.SingleToInt32Bits(expectedFinish), BitConverter.SingleToInt32Bits(overlayA.ScrollOffsetVirtualPx));
            Assert.Equal(BitConverter.SingleToInt32Bits(expectedFinish), BitConverter.SingleToInt32Bits(overlayB.ScrollOffsetVirtualPx));
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void MutePlayerApp_MissingTitleButtonMissingTargetFallbackAndBgmStop_HandleEdgeFlowsCleanly()
    {
        string tempRoot = CreateTempDir("mute_player_credits_edges");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            // Project 1: has title_bgm, story_bgm, silent_credits (*bgm.stop*), NO credits.mcredits, and a missing target in main.mscript
            string projDir = Path.Combine(tempRoot, "proj1");
            var proj = MuteProject.CreateNew(projDir, "Credits Edge VN");
            proj.Settings.Player = new MutePlayerThemeSettings { TitleBgm = "title_bgm" };
            proj.SaveProjectMetadata();

            WriteSilentWav(Path.Combine(proj.BgmDirectory, "title_bgm.wav"));
            WriteSilentWav(Path.Combine(proj.BgmDirectory, "story_bgm.wav"));
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "silent_credits.mcredits"), "*bgm.stop speed.120*\n# Silent End\n");
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "main.mscript"), """
                *bgm.story_bgm*
                "Beat 1"
                credits "silent_credits"
                "Beat 2"
                credits "missing_credits"
                "Beat 3"
                """);
            proj.RefreshAssetRegistry();

            var scriptIndex = MuteProjectScriptIndex.Build(proj);
            string dataDir = Path.Combine(tempRoot, "data1");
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
            Assert.False(app.LastTitleButtonRects.ContainsKey("Credits"));
            Assert.False(app.StartTitleCredits());
            Assert.Equal(MutePlayerScreen.Title, app.Screen);
            Assert.False(app.CreditsOverlay.IsActive);
            Assert.Equal("title_bgm", audio.CurrentBgmKey);

            // StartNewGame -> Beat 1 -> credits "silent_credits" (*bgm.stop*)
            app.StartNewGame();
            clock += 1.0 / 60.0;
            app.StepFrame();
            Assert.Equal(MutePlayerScreen.Playing, app.Screen);
            Assert.Equal("Beat 1", app.LivePlayer.FullBoxDialogueText);

            AdvancePlayerBeatIntoNext(app, ref clock);
            Assert.Equal(MutePlayerScreen.Credits, app.Screen);
            Assert.True(app.CreditsOverlay.IsActive);
            Assert.True(app.CreditsOverlay.ExplicitBgmStop);
            Assert.Null(audio.CurrentBgmKey);

            // Save operations must be blocked while rolling credits
            Assert.False(app.QuickSave());
            Assert.False(app.SaveToSlot("slot_1"));

            // Skip credits with Esc -> resumes Beat 2 and restores story_bgm
            app.EnqueueKey(GlfwKey.Escape);
            clock += 1.0 / 60.0;
            app.StepFrame();

            Assert.Equal(MutePlayerScreen.Playing, app.Screen);
            Assert.False(app.CreditsOverlay.IsActive);
            Assert.Equal("Beat 2", app.LivePlayer.FullBoxDialogueText);
            Assert.Equal("story_bgm", audio.CurrentBgmKey);

            // Advance past Beat 2 into credits "missing_credits" -> toast fallback, never stranded on Credits, lands on Beat 3
            AdvancePlayerBeatIntoNext(app, ref clock);
            Assert.Equal(MutePlayerScreen.Playing, app.Screen);
            Assert.False(app.CreditsOverlay.IsActive);
            Assert.False(app.LivePlayer.WaitingForCredits);
            Assert.NotNull(app.LastToastMessage);
            Assert.Contains("missing_credits.mcredits", app.LastToastMessage);
            Assert.Equal("Beat 3", app.LivePlayer.FullBoxDialogueText);

            // Project 2: beatless script containing ONLY credits "missing_only"
            string proj2Dir = Path.Combine(tempRoot, "proj2");
            var proj2 = MuteProject.CreateNew(proj2Dir, "Beatless Missing Credits VN");
            proj2.Settings.Player = new MutePlayerThemeSettings { TitleBgm = "title_bgm" };
            proj2.SaveProjectMetadata();

            WriteSilentWav(Path.Combine(proj2.BgmDirectory, "title_bgm.wav"));
            File.WriteAllText(Path.Combine(proj2.ScriptsDirectory, "main.mscript"), "credits \"missing_only\"\n");
            proj2.RefreshAssetRegistry();

            var scriptIndex2 = MuteProjectScriptIndex.Build(proj2);
            string dataDir2 = Path.Combine(tempRoot, "data2");
            double clock2 = 1.0;
            using var audio2 = new MuteAudioService(enableHardwareAudio: false);
            using var renderer2 = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            using var app2 = new MutePlayerApp(
                window: null,
                renderer: renderer2,
                audio: audio2,
                project: proj2,
                scriptIndex: scriptIndex2,
                saveStore: new MuteSaveStore(Path.Combine(dataDir2, "saves")),
                persistentStore: MutePersistentStore.LoadFromDirectory(dataDir2),
                preferences: MutePlayerPreferences.Load(dataDir2),
                clockSeconds: () => clock2);

            app2.StepFrame();
            Assert.Equal(MutePlayerScreen.Title, app2.Screen);
            Assert.Equal("title_bgm", audio2.CurrentBgmKey);

            app2.StartNewGame();
            Assert.Equal(MutePlayerScreen.Title, app2.Screen);
            Assert.False(app2.CreditsOverlay.IsActive);
            Assert.NotNull(app2.LastToastMessage);
            Assert.Contains("missing_only.mcredits", app2.LastToastMessage);
            Assert.Equal("title_bgm", audio2.CurrentBgmKey);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void MutePlayerApp_TitleAndStoryCreditsAlternationAndAudioState_DeterministicSoak()
    {
        string tempRoot = CreateTempDir("mute_player_credits_soak");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            string projDir = Path.Combine(tempRoot, "proj");
            var proj = MuteProject.CreateNew(projDir, "Credits Soak VN");
            proj.Settings.Player = new MutePlayerThemeSettings { TitleBgm = "title_bgm" };
            proj.SaveProjectMetadata();

            WriteSilentWav(Path.Combine(proj.BgmDirectory, "title_bgm.wav"));
            WriteSilentWav(Path.Combine(proj.BgmDirectory, "story_bgm.wav"));
            WriteSilentWav(Path.Combine(proj.BgmDirectory, "credits_bgm.wav"));

            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "credits.mcredits"), "*bgm.stop speed.400*\n# Title Credits\n");
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "story_credits.mcredits"), "*bgm.credits_bgm speed.400*\n# Story Credits\n");
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "main.mscript"), """
                *bgm.story_bgm*
                "Final beat."
                credits "story_credits"
                credits "credits"
                "Post."
                """);
            proj.RefreshAssetRegistry();

            var scriptIndex = MuteProjectScriptIndex.Build(proj);
            string dataDirA = Path.Combine(tempRoot, "data_a");
            string dataDirB = Path.Combine(tempRoot, "data_b");
            double clockA = 1.0;
            double clockB = 1.0;
            const double fixedDt = 1.0 / 60.0;

            using var audioA = new MuteAudioService(enableHardwareAudio: false);
            using var audioB = new MuteAudioService(enableHardwareAudio: false);
            using var rendererA = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            using var rendererB = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            using var appA = new MutePlayerApp(
                window: null,
                renderer: rendererA,
                audio: audioA,
                project: proj,
                scriptIndex: scriptIndex,
                saveStore: new MuteSaveStore(Path.Combine(dataDirA, "saves")),
                persistentStore: MutePersistentStore.LoadFromDirectory(dataDirA),
                preferences: MutePlayerPreferences.Load(dataDirA),
                clockSeconds: () => clockA);
            using var appB = new MutePlayerApp(
                window: null,
                renderer: rendererB,
                audio: audioB,
                project: proj,
                scriptIndex: scriptIndex,
                saveStore: new MuteSaveStore(Path.Combine(dataDirB, "saves")),
                persistentStore: MutePersistentStore.LoadFromDirectory(dataDirB),
                preferences: MutePlayerPreferences.Load(dataDirB),
                clockSeconds: () => clockB);

            void StepBothAndAssertParity()
            {
                clockA += fixedDt;
                clockB += fixedDt;
                appA.StepFrame();
                appB.StepFrame();

                Assert.Equal(appA.Screen, appB.Screen);
                Assert.Equal(appA.CreditsOverlay.IsActive, appB.CreditsOverlay.IsActive);
                Assert.Equal(
                    BitConverter.SingleToInt32Bits(appA.CreditsOverlay.ScrollOffsetVirtualPx),
                    BitConverter.SingleToInt32Bits(appB.CreditsOverlay.ScrollOffsetVirtualPx));
                Assert.Equal(audioA.CurrentBgmKey, audioB.CurrentBgmKey);
            }

            StepBothAndAssertParity();
            Assert.Equal(MutePlayerScreen.Title, appA.Screen);
            Assert.Equal("title_bgm", audioA.CurrentBgmKey);
            Assert.True(appA.LastTitleButtonRects.ContainsKey("Credits"));
            Assert.Equal(appA.LastTitleButtonRects["Credits"], appB.LastTitleButtonRects["Credits"]);

            for (int cycle = 0; cycle < 10; cycle++)
            {
                int mode = cycle % 3;
                if (mode == 0)
                {
                    // StartTitleCredits -> scroll briefly -> Esc -> Title
                    Assert.True(appA.StartTitleCredits());
                    Assert.True(appB.StartTitleCredits());
                    Assert.Null(audioA.CurrentBgmKey);
                    Assert.Null(audioB.CurrentBgmKey);

                    for (int f = 0; f < 5; f++)
                        StepBothAndAssertParity();

                    Assert.Equal(MutePlayerScreen.Credits, appA.Screen);
                    Assert.True(appA.CreditsOverlay.IsActive);
                    Assert.True(appA.CreditsOverlay.ScrollOffsetVirtualPx > 0.0f);

                    appA.EnqueueKey(GlfwKey.Escape);
                    appB.EnqueueKey(GlfwKey.Escape);
                    StepBothAndAssertParity();
                }
                else if (mode == 1)
                {
                    // StartTitleCredits -> natural completion -> Title
                    Assert.True(appA.StartTitleCredits());
                    Assert.True(appB.StartTitleCredits());
                    Assert.Null(audioA.CurrentBgmKey);
                    Assert.Null(audioB.CurrentBgmKey);

                    for (int f = 0; f < 300 && appA.Screen == MutePlayerScreen.Credits; f++)
                        StepBothAndAssertParity();
                }
                else
                {
                    // StartNewGame -> advance -> story_credits (credits_bgm) -> credits (bgm.stop -> null) -> ReturnToTitle (title_bgm)
                    appA.StartNewGame();
                    appB.StartNewGame();
                    StepBothAndAssertParity();
                    Assert.Equal(MutePlayerScreen.Playing, appA.Screen);
                    Assert.Equal("story_bgm", audioA.CurrentBgmKey);

                    appA.EnqueueKey(GlfwKey.Space);
                    appB.EnqueueKey(GlfwKey.Space);
                    StepBothAndAssertParity();

                    appA.EnqueueKey(GlfwKey.Space);
                    appB.EnqueueKey(GlfwKey.Space);
                    StepBothAndAssertParity();

                    Assert.Equal(MutePlayerScreen.Credits, appA.Screen);
                    Assert.Equal("story_credits", appA.CreditsOverlay.ActiveCreditsKey);
                    Assert.Equal("credits_bgm", audioA.CurrentBgmKey);

                    // Let story_credits complete naturally -> chains directly into credits ("credits" with *bgm.stop*)
                    for (int f = 0; f < 300 && appA.CreditsOverlay.ActiveCreditsKey == "story_credits"; f++)
                        StepBothAndAssertParity();

                    Assert.Equal(MutePlayerScreen.Credits, appA.Screen);
                    Assert.True(appA.CreditsOverlay.IsActive);
                    Assert.Equal("credits", appA.CreditsOverlay.ActiveCreditsKey);
                    Assert.True(appA.CreditsOverlay.ExplicitBgmStop);
                    Assert.Null(audioA.CurrentBgmKey);

                    // Complete second credits -> lands on "Post." with story_bgm restored -> ReturnToTitle
                    appA.EnqueueKey(GlfwKey.Escape);
                    appB.EnqueueKey(GlfwKey.Escape);
                    StepBothAndAssertParity();

                    Assert.Equal(MutePlayerScreen.Playing, appA.Screen);
                    Assert.Equal("Post.", appA.LivePlayer.FullBoxDialogueText);
                    Assert.Equal("story_bgm", audioA.CurrentBgmKey);

                    appA.ReturnToTitle();
                    appB.ReturnToTitle();
                    StepBothAndAssertParity();
                }

                // Cycle boundary parity & zero leaked state on Title
                Assert.Equal(MutePlayerScreen.Title, appA.Screen);
                Assert.Equal(appA.Screen, appB.Screen);
                Assert.False(appA.CreditsOverlay.IsActive);
                Assert.False(appB.CreditsOverlay.IsActive);
                Assert.False(appA.CreditsOverlay.IsCompleted);
                Assert.Null(appA.CreditsOverlay.Document);
                Assert.False(appA.LivePlayer.IsActive);
                Assert.False(appB.LivePlayer.IsActive);
                Assert.Equal(
                    BitConverter.SingleToInt32Bits(appA.CreditsOverlay.ScrollOffsetVirtualPx),
                    BitConverter.SingleToInt32Bits(appB.CreditsOverlay.ScrollOffsetVirtualPx));
                Assert.Equal("title_bgm", audioA.CurrentBgmKey);
                Assert.Equal(audioA.CurrentBgmKey, audioB.CurrentBgmKey);
                Assert.True(appA.LastTitleButtonRects.ContainsKey("Credits"));
                Assert.Equal(appA.LastTitleButtonRects["Credits"], appB.LastTitleButtonRects["Credits"]);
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
    public void MuteStudioApp_PlayLiveCredits_UsesUnsavedCreditsTabAndRestoresAudioOnEscAndStop()
    {
        string tempRoot = CreateTempDir("mute_studio_credits_unsaved");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            var proj = MuteProject.CreateNew(Path.Combine(tempRoot, "proj"), "Studio Unsaved Credits VN");
            WriteSilentWav(Path.Combine(proj.BgmDirectory, "story_bgm.wav"));
            WriteSilentWav(Path.Combine(proj.BgmDirectory, "credits_bgm.wav"));

            string endingCreditsPath = Path.Combine(proj.ScriptsDirectory, "ending.mcredits");
            File.WriteAllText(endingCreditsPath, "*bgm.credits_bgm speed.120*\n# Disk Heading\n");

            string mainScriptPath = Path.Combine(proj.ScriptsDirectory, "main.mscript");
            File.WriteAllText(mainScriptPath, """
                *bgm.story_bgm*
                "Before credits."
                credits "ending"
                "After credits."
                """);
            proj.RefreshAssetRegistry();

            var studioSettings = MuteStudioSettings.Load(Path.Combine(tempRoot, "studio_settings.json"));
            using var studioAudio = new MuteAudioService(enableHardwareAudio: false);
            using var studioRenderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            using var studioApp = new MuteStudioApp(
                window: null,
                renderer: studioRenderer,
                audio: studioAudio,
                initialProject: proj,
                enableNativeDialogs: false,
                settings: studioSettings);

            // Open ending.mcredits and mutate in memory without saving
            studioApp.OpenOrFocusScriptTab(endingCreditsPath);
            Assert.NotNull(studioApp.ActiveTab);
            Assert.Equal(MuteDocumentKind.MuteCredits, studioApp.ActiveTab!.DocumentKind);
            studioApp.ActiveTab.PushUndoSnapshot();
            studioApp.ActiveTab.Lines.Clear();
            studioApp.ActiveTab.Lines.AddRange(["*bgm.credits_bgm speed.200*", "# Unsaved Live Edit"]);
            Assert.True(studioApp.ActiveTab.IsDirty);

            // Switch to main.mscript and launch Play Live
            studioApp.OpenOrFocusScriptTab(mainScriptPath);
            studioApp.StartPlayLive(restartFromBeginning: true);
            studioApp.StepFrame();
            Assert.True(studioApp.IsPlayLive);
            Assert.Equal("story_bgm", studioAudio.CurrentBgmKey);

            // Advance past "Before credits." into credits "ending"
            studioApp.HandleStageCanvasClick();
            studioApp.HandleStageCanvasClick();
            studioApp.StepFrame();

            Assert.True(studioApp.CreditsOverlay.IsActive);
            Assert.NotNull(studioApp.CreditsOverlay.Document);
            Assert.Equal(200.0f, studioApp.CreditsOverlay.Document!.ScrollSpeedPxPerSec);
            Assert.Contains(
                studioApp.CreditsOverlay.Document.Items,
                i => i.Kind == MuteCreditsItemKind.Heading && i.PrimaryText == "Unsaved Live Edit");
            Assert.Equal("credits_bgm", studioAudio.CurrentBgmKey);

            // Esc during Play Live credits skips to post-credits beat and restores story_bgm
            studioApp.EnqueueKey(GlfwKey.Escape);
            studioApp.StepFrame();
            Assert.True(studioApp.IsPlayLive);
            Assert.False(studioApp.CreditsOverlay.IsActive);
            Assert.Equal("After credits.", studioApp.LivePlayer.FullBoxDialogueText);
            Assert.Equal("story_bgm", studioAudio.CurrentBgmKey);

            // Re-enter credits and verify StopPlayLiveToInspect stops both Play Live and overlay cleanly
            studioApp.StopPlayLiveToInspect();
            studioApp.StartPlayLive(restartFromBeginning: true);
            studioApp.StepFrame();
            studioApp.HandleStageCanvasClick();
            studioApp.HandleStageCanvasClick();
            studioApp.StepFrame();
            Assert.True(studioApp.CreditsOverlay.IsActive);

            studioApp.StopPlayLiveToInspect();
            Assert.False(studioApp.IsPlayLive);
            Assert.False(studioApp.CreditsOverlay.IsActive);
            Assert.Equal("story_bgm", studioAudio.CurrentBgmKey);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void MuteStudioApp_PlayLiveRollbackDuringCredits_PreservesOverlayAndLivePlayerSync()
    {
        string tempRoot = CreateTempDir("mute_studio_credits_rollback");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            var proj = MuteProject.CreateNew(Path.Combine(tempRoot, "proj"), "Studio Credits Rollback Probe");
            WriteSilentWav(Path.Combine(proj.BgmDirectory, "story_bgm.wav"));
            WriteSilentWav(Path.Combine(proj.BgmDirectory, "credits_bgm.wav"));

            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "ending.mcredits"), "*bgm.credits_bgm speed.120*\n# Disk Heading\n");
            string mainScriptPath = Path.Combine(proj.ScriptsDirectory, "main.mscript");
            File.WriteAllText(mainScriptPath, """
                *bgm.story_bgm*
                "Before credits."
                credits "ending"
                "After credits."
                """);
            proj.RefreshAssetRegistry();

            var studioSettings = MuteStudioSettings.Load(Path.Combine(tempRoot, "studio_settings.json"));
            using var studioAudio = new MuteAudioService(enableHardwareAudio: false);
            using var studioRenderer = new HeadlessMockRenderer { FramebufferSize = new int2(1280, 720) };
            using var studioApp = new MuteStudioApp(
                window: null,
                renderer: studioRenderer,
                audio: studioAudio,
                initialProject: proj,
                enableNativeDialogs: false,
                settings: studioSettings);

            studioApp.OpenOrFocusScriptTab(mainScriptPath);
            studioApp.StartPlayLive(restartFromBeginning: true);
            studioApp.StepFrame();
            studioApp.HandleStageCanvasClick();
            studioApp.HandleStageCanvasClick();
            studioApp.StepFrame();

            Assert.True(studioApp.IsPlayLive);
            Assert.True(studioApp.CreditsOverlay.IsActive);
            Assert.True(studioApp.LivePlayer.WaitingForCredits);
            Assert.Equal("credits_bgm", studioAudio.CurrentBgmKey);

            studioApp.HandlePlayLiveRollback();
            studioApp.StepFrame();

            // Coupled-state invariant: LivePlayer.WaitingForCredits and CreditsOverlay.IsActive must never desync
            Assert.Equal(studioApp.LivePlayer.WaitingForCredits, studioApp.CreditsOverlay.IsActive);

            if (!studioApp.CreditsOverlay.IsActive)
            {
                Assert.Equal("Before credits.", studioApp.LivePlayer.FullBoxDialogueText);
                Assert.Equal("story_bgm", studioAudio.CurrentBgmKey);
            }
            else
            {
                Assert.True(studioApp.LivePlayer.WaitingForCredits);
                Assert.Equal("credits_bgm", studioAudio.CurrentBgmKey);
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
    public void MutePlayerApp_StartNewGameAndLoadFromSlotDuringCredits_StopCreditsOverlayCleanly()
    {
        string tempRoot = CreateTempDir("mute_player_credits_interrupt");
        var ctx = CreateHeadlessImGuiContext();
        try
        {
            var proj = MuteProject.CreateNew(Path.Combine(tempRoot, "proj"), "Player Credits Interrupt Probe");
            proj.Settings.Player = new MutePlayerThemeSettings { TitleBgm = "title_bgm" };
            proj.SaveProjectMetadata();

            WriteSilentWav(Path.Combine(proj.BgmDirectory, "title_bgm.wav"));
            WriteSilentWav(Path.Combine(proj.BgmDirectory, "story_bgm.wav"));
            WriteSilentWav(Path.Combine(proj.BgmDirectory, "credits_bgm.wav"));
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "credits.mcredits"), "*bgm.credits_bgm speed.120*\n# Title Credits\n");
            File.WriteAllText(Path.Combine(proj.ScriptsDirectory, "main.mscript"), """
                *bgm.story_bgm*
                "Act 1 line."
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

            app.StepFrame();
            Assert.Equal(MutePlayerScreen.Title, app.Screen);

            // Part A: StartNewGame while Title Credits are active
            Assert.True(app.StartTitleCredits());
            clock += 1.0 / 60.0;
            app.StepFrame();
            Assert.Equal(MutePlayerScreen.Credits, app.Screen);
            Assert.True(app.CreditsOverlay.IsActive);

            app.StartNewGame();
            clock += 1.0 / 60.0;
            app.StepFrame();

            Assert.Equal(MutePlayerScreen.Playing, app.Screen);
            Assert.False(app.CreditsOverlay.IsActive);
            Assert.Equal("story_bgm", audio.CurrentBgmKey);

            // Part B: LoadFromSlot while Title Credits are active
            Assert.True(app.QuickSave());
            app.ReturnToTitle();
            clock += 1.0 / 60.0;
            app.StepFrame();

            Assert.True(app.StartTitleCredits());
            clock += 1.0 / 60.0;
            app.StepFrame();
            Assert.Equal(MutePlayerScreen.Credits, app.Screen);
            Assert.True(app.CreditsOverlay.IsActive);

            Assert.True(app.LoadFromSlot(MuteSaveStore.QuickSlotId));
            clock += 1.0 / 60.0;
            app.StepFrame();

            Assert.Equal(MutePlayerScreen.Playing, app.Screen);
            Assert.False(app.CreditsOverlay.IsActive);
            Assert.Equal("Act 1 line.", app.LivePlayer.FullBoxDialogueText);
            Assert.Equal("story_bgm", audio.CurrentBgmKey);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static bool DrawCreditsFrame(
        MuteCreditsOverlay overlay,
        float2 stageMin,
        float2 stageMax,
        double timeSeconds,
        MuteProject project,
        IMuteRenderer renderer,
        MuteFontFamily stageFonts,
        bool allowClickSkip,
        float2 mousePos,
        bool mouseDown,
        float2? displaySize = null)
    {
        float2 hostSize = displaySize ?? new float2(1280.0f, 720.0f);
        var io = ImGui.GetIO();
        io.DisplaySize = hostSize;
        io.DeltaTime = 1.0f / 60.0f;
        io.AddMousePosEvent(mousePos.X, mousePos.Y);
        io.AddMouseButtonEvent((int)ImGuiMouseButton.Left, mouseDown);

        ImGui.NewFrame();
        bool clicked = false;
        try
        {
            ImGui.SetNextWindowPos(new float2(0.0f, 0.0f), ImGuiCond.Always);
            ImGui.SetNextWindowSize(hostSize, ImGuiCond.Always);
            if (ImGui.Begin("##HeadlessCreditsHost"u8, HeadlessHostWindowFlags))
            {
                var dl = ImGui.GetWindowDrawList();
                clicked = overlay.Draw(
                    dl,
                    stageMin,
                    stageMax,
                    timeSeconds,
                    project,
                    renderer,
                    stageFonts,
                    style: null,
                    allowClickSkip: allowClickSkip);
            }
        }
        finally
        {
            ImGui.End();
            ImGui.Render();
        }

        return clicked;
    }

    private static void AdvancePlayerBeatIntoNext(MutePlayerApp app, ref double clock)
    {
        if (app.LivePlayer.IsTypewriting || app.LivePlayer.IsAnimating)
        {
            app.EnqueueKey(GlfwKey.Space);
            clock += 1.0 / 60.0;
            app.StepFrame();
        }

        app.EnqueueKey(GlfwKey.Space);
        clock += 1.0 / 60.0;
        app.StepFrame();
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
}
