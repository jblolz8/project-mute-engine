using System.Diagnostics;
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
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace MuteEngine.Tests;

[Collection("HeadlessImGui")]
public sealed class RuntimeStageBacklogAndPlayerSoakTests
{
    [Fact]
    public void MuteStageRenderer_MpakTextureCacheSeam_AllTransitions_AndSpriteBounds_WorkWithZeroDiskFiles()
    {
        string tempRoot = CreateTempDirectory();
        ImGuiContextPtr ctx = default;

        try
        {
            string sourceDir = Path.Combine(tempRoot, "source_proj");
            string mpakPath = Path.Combine(tempRoot, "release.mpak");

            var diskProject = MuteProject.CreateNew(sourceDir, "ZeroDiskStageTest");
            Directory.CreateDirectory(diskProject.UiDirectory);
            Directory.CreateDirectory(Path.Combine(diskProject.SpritesDirectory, "mina"));

            WriteSolidPng(Path.Combine(diskProject.BackgroundsDirectory, "cabin.png"), 64, 36, new Rgba32(42, 68, 96, 255));
            WriteSolidPng(Path.Combine(diskProject.SpritesDirectory, "mina", "neutral.png"), 32, 64, new Rgba32(220, 120, 140, 255));
            WriteSolidPng(Path.Combine(diskProject.UiDirectory, "title_bg.png"), 64, 36, new Rgba32(24, 28, 42, 255));
            WriteSolidPng(Path.Combine(diskProject.UiDirectory, "textbox.png"), 64, 16, new Rgba32(16, 20, 32, 230));
            WriteSolidPng(Path.Combine(diskProject.UiDirectory, "namebox.png"), 32, 12, new Rgba32(36, 44, 68, 240));
            WriteSolidPng(Path.Combine(diskProject.UiDirectory, "choice_idle.png"), 48, 12, new Rgba32(28, 34, 52, 230));
            WriteSolidPng(Path.Combine(diskProject.UiDirectory, "choice_hover.png"), 48, 12, new Rgba32(58, 84, 128, 245));

            string scriptText =
                """
                char mina = "Mina"
                char alice = "Alice"
                char bob = "Bob"
                char caro = "Caro"
                char dave = "Dave"

                *bg.cabin transition.dissolve show.mina expression.neutral position.far_left show.alice position.left show.bob position.center show.caro position.right show.dave position.far_right*
                mina "Transition dissolve with all five stage slots."

                *transition.fade*
                alice "Transition fade across cabin."

                *transition.wipe*
                bob "Transition wipe across cabin."

                *transition.shake*
                caro "Transition shake across cabin."

                *transition.hpunch*
                dave "Transition hpunch across cabin."

                *transition.vpunch*
                mina "Transition vpunch across cabin."
                """;
            File.WriteAllText(Path.Combine(diskProject.ScriptsDirectory, "main.mscript"), scriptText, Encoding.UTF8);

            int packedCount = MuteArchivePacker.PackProject(diskProject, mpakPath);
            Assert.True(packedCount >= 9);

            Directory.Delete(sourceDir, recursive: true);
            Assert.False(Directory.Exists(sourceDir));

            using var mpakProvider = MpakMuteAssetProvider.Open(mpakPath, diskProject.Settings.ArchivePassphrase);
            var project = MuteProject.LoadFromAssetProvider(mpakProvider);
            Assert.True(project.IsArchiveBacked);

            // Seam A: MuteRendererTextureCache<int> loading all 7 mpak:// assets with zero disk files
            var fakeBackend = new FakeTextureCacheBackend();
            var cache = new MuteRendererTextureCache<int>(fakeBackend, assetProvider: mpakProvider);

            string[] expectedAssetKeys =
            [
                "ui.title_bg",
                "bg.cabin",
                "sprite.mina.neutral",
                "ui.textbox",
                "ui.namebox",
                "ui.choice_idle",
                "ui.choice_hover"
            ];

            var decodedTextures = new Dictionary<string, MuteGpuTexture>(StringComparer.Ordinal);
            foreach (string key in expectedAssetKeys)
            {
                Assert.True(project.ResolvedAssetPaths.TryGetValue(key, out string? mpakAssetPath));
                Assert.StartsWith("mpak://", mpakAssetPath, StringComparison.Ordinal);
                Assert.True(cache.TryGetOrLoadTexture(mpakAssetPath!, out var tex), $"Expected cache load to succeed for '{key}' ({mpakAssetPath}).");
                decodedTextures[key] = tex;
            }

            Assert.Equal(7, cache.CachedCount);
            Assert.Equal(64, decodedTextures["bg.cabin"].Width);
            Assert.Equal(36, decodedTextures["bg.cabin"].Height);
            Assert.Equal(32, decodedTextures["sprite.mina.neutral"].Width);
            Assert.Equal(64, decodedTextures["sprite.mina.neutral"].Height);

            // Seam B: MuteStageRenderer.DrawStageContent through all 6 transitions
            ctx = CreateHeadlessImGuiContext(1280.0f, 720.0f);
            using var headlessRenderer = new HeadlessMockRenderer();
            var cacheBackedRenderer = new CacheBackedStageRenderer(cache);
            var skin = MutePlayerSkin.Resolve(project);

            var scriptIndex = MuteProjectScriptIndex.Build(project);
            Assert.True(scriptIndex.TryResolveScriptByRelativePath(project.Settings.EntryScript, out var parsedScript));

            var livePlayer = new MuteLivePlayer();
            livePlayer.StartFromBeginning(parsedScript, scriptIndex);

            var stageRenderer = new MuteStageRenderer();
            float2 stageMin = new(0.0f, 0.0f);
            float2 stageMax = new(1280.0f, 720.0f);
            string[] expectedChars = ["mina", "alice", "bob", "caro", "dave"];

            void DrawAndVerifyCurrentTransition(string expectedTransition, double timeSec, bool expectExactMinaAspect)
            {
                Assert.True(livePlayer.IsInTransition, $"Expected transition '{expectedTransition}' to be active.");
                Assert.Equal(expectedTransition, livePlayer.ActiveTransitionKind);

                void RenderPass(IMuteRenderer targetRenderer, MuteStageVisualStyle? style, bool requireExactAspect)
                {
                    headlessRenderer.RenderFrame(() =>
                    {
                        ImGui.SetNextWindowPos(float2.Zero, ImGuiCond.Always);
                        ImGui.SetNextWindowSize(stageMax, ImGuiCond.Always);
                        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoSavedSettings;
                        if (ImGui.Begin("##StageSeamB"u8, flags))
                        {
                            var dl = ImGui.GetWindowDrawList();
                            ImFontPtr font = !targetRenderer.StageDialogueFont.IsNull()
                                ? targetRenderer.StageDialogueFont
                                : ImGui.GetFont();

                            stageRenderer.DrawStageContent(
                                dl,
                                stageMin,
                                stageMax,
                                font,
                                timeSec,
                                project,
                                livePlayer.CurrentStage,
                                livePlayer,
                                isPlayLive: true,
                                renderDialogueInTarget: true,
                                renderer: targetRenderer,
                                style: style);
                        }
                        ImGui.End();
                    });

                    Assert.Equal(5, stageRenderer.LastRenderedSpriteBounds.Count);
                    foreach (string ch in expectedChars)
                    {
                        Assert.True(stageRenderer.LastRenderedSpriteBounds.TryGetValue(ch, out var bounds), $"Missing sprite bounds for '{ch}' during '{expectedTransition}'.");
                        Assert.True(float.IsFinite(bounds.Min.X) && float.IsFinite(bounds.Min.Y));
                        Assert.True(float.IsFinite(bounds.Max.X) && float.IsFinite(bounds.Max.Y));
                        float w = bounds.Max.X - bounds.Min.X;
                        float h = bounds.Max.Y - bounds.Min.Y;
                        Assert.True(w > 0.0f && h > 0.0f);
                        if (requireExactAspect && ch == "mina")
                        {
                            Assert.InRange(MathF.Abs((w / h) - 0.5f), 0.0f, 1e-4f);
                        }
                    }
                }

                // Cache-backed renderer verifies real 32x64 mpak texture bounds & skin overrides
                RenderPass(cacheBackedRenderer, null, expectExactMinaAspect);
                RenderPass(cacheBackedRenderer, skin.StageStyle, expectExactMinaAspect);
                // Also exercise HeadlessMockRenderer directly as IMuteRenderer
                RenderPass(headlessRenderer, skin.StageStyle, requireExactAspect: false);
            }

            // 1. dissolve
            livePlayer.Update(0.20);
            DrawAndVerifyCurrentTransition("dissolve", 1.0, expectExactMinaAspect: true);

            // 2. fade (< 0.5 and >= 0.5)
            AdvanceToTransition(livePlayer, "fade");
            livePlayer.Update(0.15);
            Assert.True(livePlayer.TransitionProgress < 0.5f);
            DrawAndVerifyCurrentTransition("fade", 2.0, expectExactMinaAspect: true);

            livePlayer.Update(0.40);
            Assert.True(livePlayer.TransitionProgress >= 0.5f);
            DrawAndVerifyCurrentTransition("fade", 2.40, expectExactMinaAspect: true);

            // 3. wipe
            AdvanceToTransition(livePlayer, "wipe");
            livePlayer.Update(0.20);
            DrawAndVerifyCurrentTransition("wipe", 3.0, expectExactMinaAspect: true);

            // 4. shake
            AdvanceToTransition(livePlayer, "shake");
            livePlayer.Update(0.10);
            DrawAndVerifyCurrentTransition("shake", 4.0, expectExactMinaAspect: true);

            // 5. hpunch
            AdvanceToTransition(livePlayer, "hpunch");
            livePlayer.Update(0.10);
            DrawAndVerifyCurrentTransition("hpunch", 5.0, expectExactMinaAspect: true);

            // 6. vpunch
            AdvanceToTransition(livePlayer, "vpunch");
            livePlayer.Update(0.10);
            DrawAndVerifyCurrentTransition("vpunch", 6.0, expectExactMinaAspect: true);
        }
        finally
        {
            DestroyImGuiContextSafe(ctx);
            DeleteDirectorySafe(tempRoot);
        }
    }

    [Fact]
    public void MuteStageRenderer_AspectFitLayoutAndGlyphAnimationSweep_PreservesBoundsAndStability()
    {
        // 1. Aspect-fit sweep: canonical + 1px perturbations + degenerate + seeded up to 512 total
        var aspectCases = new List<(float2 Min, float2 Max, int BaseW, int BaseH)>
        {
            (new float2(100, 50), new float2(1380, 770), 1280, 720),
            (new float2(0, 0), new float2(2560, 1080), 1280, 720),
            (new float2(0, 0), new float2(1024, 768), 1280, 720),
            (new float2(0, 0), new float2(5120, 1440), 1920, 1080),
            (new float2(0, 0), new float2(1080, 1920), 1280, 720),
            (new float2(0, 0), new float2(7680, 4320), 1280, 720),
            (new float2(0, 0), new float2(1281, 720), 1280, 720),
            (new float2(0, 0), new float2(1279, 720), 1280, 720),
            (new float2(0, 0), new float2(1280, 721), 1280, 720),
            (new float2(0, 0), new float2(1280, 719), 1280, 720),
            (new float2(10, 10), new float2(5, 5), 0, -720),
            (new float2(0, 0), new float2(400, 300), 0, 720),
            (new float2(0, 0), new float2(400, 300), 1280, 0)
        };

        var rng = new Random(2026);
        while (aspectCases.Count < 512)
        {
            float vx = rng.Next(-400, 400);
            float vy = rng.Next(-400, 400);
            float vw = rng.Next(1, 7681);
            float vh = rng.Next(1, 4321);
            int bw = rng.Next(0, 20) == 0 ? rng.Next(-720, 1) : rng.Next(64, 3841);
            int bh = rng.Next(0, 20) == 0 ? rng.Next(-720, 1) : rng.Next(64, 2161);
            aspectCases.Add((new float2(vx, vy), new float2(vx + vw, vy + vh), bw, bh));
        }

        foreach (var (vpMin, vpMax, baseW, baseH) in aspectCases)
        {
            var (stageMin, stageMax) = MuteStageRenderer.ComputeAspectFittedRect(vpMin, vpMax, baseW, baseH);

            Assert.True(float.IsFinite(stageMin.X) && float.IsFinite(stageMin.Y));
            Assert.True(float.IsFinite(stageMax.X) && float.IsFinite(stageMax.Y));
            Assert.True(stageMax.X >= stageMin.X && stageMax.Y >= stageMin.Y);

            float availW = vpMax.X - vpMin.X;
            float availH = vpMax.Y - vpMin.Y;
            if (availW >= 1.0f && availH >= 1.0f)
            {
                Assert.True(stageMin.X >= vpMin.X - 1e-3f && stageMax.X <= vpMax.X + 1e-3f);
                Assert.True(stageMin.Y >= vpMin.Y - 1e-3f && stageMax.Y <= vpMax.Y + 1e-3f);

                float leftGap = stageMin.X - vpMin.X;
                float rightGap = vpMax.X - stageMax.X;
                float topGap = stageMin.Y - vpMin.Y;
                float bottomGap = vpMax.Y - stageMax.Y;
                Assert.InRange(MathF.Abs(leftGap - rightGap), 0.0f, 1e-3f);
                Assert.InRange(MathF.Abs(topGap - bottomGap), 0.0f, 1e-3f);

                if (availW >= 32.0f && availH >= 32.0f && baseW > 0 && baseH > 0)
                {
                    float targetAspect = (float)baseW / baseH;
                    float actualAspect = (stageMax.X - stageMin.X) / (stageMax.Y - stageMin.Y);
                    Assert.InRange(MathF.Abs(actualAspect - targetAspect), 0.0f, 1e-3f);
                }
            }
        }

        // 2. Responsive layout sweep across canonical resolutions
        (float W, float H)[] resolutions =
        [
            (480f, 360f),
            (640f, 360f),
            (854f, 480f),
            (1024f, 768f),
            (1280f, 720f),
            (1920f, 1080f),
            (3840f, 2160f)
        ];

        foreach (var (w, h) in resolutions)
        {
            foreach (bool hasSpeaker in new[] { false, true })
            {
                var layout = MuteDialogueStyle.ComputeResponsiveLayout(w, h, hasSpeaker);

                AssertIntegerSnapped(layout.BoxHorizontalMargin);
                AssertIntegerSnapped(layout.BoxBottomMargin);
                AssertIntegerSnapped(layout.BoxWidth);
                AssertIntegerSnapped(layout.BoxHeight);
                AssertIntegerSnapped(layout.BoxPaddingX);
                AssertIntegerSnapped(layout.BoxPaddingTop);
                AssertIntegerSnapped(layout.BoxPaddingBottom);
                AssertIntegerSnapped(layout.BoxCornerRounding);
                AssertIntegerSnapped(layout.InnerTextWidth);
                AssertIntegerSnapped(layout.DialogueFontSize);
                AssertIntegerSnapped(layout.DialogueLineHeight);
                AssertIntegerSnapped(layout.NameplateFontSize);
                AssertIntegerSnapped(layout.NameplateHeight);
                AssertIntegerSnapped(layout.NameplateMinWidth);
                AssertIntegerSnapped(layout.NameplatePaddingX);
                AssertIntegerSnapped(layout.NameplateOffsetX);
                AssertIntegerSnapped(layout.NameplateCornerRounding);

                float threeRowsH = (3 - 1) * layout.DialogueLineHeight + layout.DialogueFontSize + layout.BoxPaddingTop + layout.BoxPaddingBottom;
                float fourRowsH = (4 - 1) * layout.DialogueLineHeight + layout.DialogueFontSize + layout.BoxPaddingTop + layout.BoxPaddingBottom;
                Assert.True(threeRowsH <= layout.BoxHeight + 1.0f, $"3 rows ({threeRowsH}) exceeded BoxHeight ({layout.BoxHeight}) at {w}x{h}");
                Assert.True(fourRowsH > layout.BoxHeight, $"4 rows ({fourRowsH}) unexpectedly fit inside BoxHeight ({layout.BoxHeight}) at {w}x{h}");
            }
        }

        // 3. Glyph animation offset sweep up to 86,400s (24h) and glyphIndex 0..512
        float[] timeSamples = [0.0f, 0.016f, 1.5f, 60.0f, 3600.0f, 43_200.0f, 86_400.0f];
        const float waveAmp = 4.5f;
        const float shakeAmp = 3.2f;
        foreach (float t in timeSamples)
        {
            for (int glyphIdx = 0; glyphIdx <= 512; glyphIdx++)
            {
                var (dxNone, dyNone) = MuteStageRenderer.ComputeGlyphAnimationOffset(false, waveAmp, false, shakeAmp, t, glyphIdx);
                Assert.Equal(0.0f, dxNone);
                Assert.Equal(0.0f, dyNone);

                var (dxWave, dyWave) = MuteStageRenderer.ComputeGlyphAnimationOffset(true, waveAmp, false, 0.0f, t, glyphIdx);
                Assert.True(float.IsFinite(dxWave) && float.IsFinite(dyWave));
                Assert.Equal(0.0f, dxWave);
                Assert.True(MathF.Abs(dyWave) <= waveAmp + 1e-4f);

                var (dxShake, dyShake) = MuteStageRenderer.ComputeGlyphAnimationOffset(false, 0.0f, true, shakeAmp, t, glyphIdx);
                Assert.True(float.IsFinite(dxShake) && float.IsFinite(dyShake));
                Assert.True(MathF.Abs(dxShake) <= shakeAmp + 1e-4f);
                Assert.True(MathF.Abs(dyShake) <= shakeAmp + 1e-4f);

                var (dxBoth, dyBoth) = MuteStageRenderer.ComputeGlyphAnimationOffset(true, waveAmp, true, shakeAmp, t, glyphIdx);
                Assert.True(float.IsFinite(dxBoth) && float.IsFinite(dyBoth));
                Assert.True(MathF.Abs(dxBoth) <= shakeAmp + 1e-4f);
                Assert.True(MathF.Abs(dyBoth) <= waveAmp + shakeAmp + 1e-4f);
            }
        }

        // 4. ASCII TruncateTextWithEllipsis inside headless ImGui frame
        ImGuiContextPtr ctx = default;
        try
        {
            ctx = CreateHeadlessImGuiContext(1280.0f, 720.0f);
            using var renderer = new HeadlessMockRenderer();
            renderer.RenderFrame(() =>
            {
                string emptyRes = MuteStageRenderer.TruncateTextWithEllipsis(string.Empty, 100.0f, out bool emptyTrunc);
                Assert.Equal(string.Empty, emptyRes);
                Assert.False(emptyTrunc);

                string narrowTwoRes = MuteStageRenderer.TruncateTextWithEllipsis("Hello", 2.0f, out bool narrowTwoTrunc);
                Assert.Equal(string.Empty, narrowTwoRes);
                Assert.True(narrowTwoTrunc);

                string zeroRes = MuteStageRenderer.TruncateTextWithEllipsis("Hello", 0.0f, out bool zeroTrunc);
                Assert.Equal(string.Empty, zeroRes);
                Assert.True(zeroTrunc);

                const string sample = "The midnight express departs on time";
                float ellipsisWidth = ImGui.CalcTextSize("...").X;
                float fullWidth = ImGui.CalcTextSize(sample).X;

                for (int step = 0; step < 40; step++)
                {
                    float maxWidth = step * (400.0f / 39.0f);
                    string res = MuteStageRenderer.TruncateTextWithEllipsis(sample, maxWidth, out bool wasTruncated);

                    if (maxWidth <= 2.0f || ellipsisWidth > maxWidth)
                    {
                        Assert.Equal(string.Empty, res);
                        Assert.True(wasTruncated);
                    }
                    else if (fullWidth <= maxWidth)
                    {
                        Assert.Equal(sample, res);
                        Assert.False(wasTruncated);
                    }
                    else
                    {
                        Assert.True(wasTruncated);
                        Assert.EndsWith("...", res, StringComparison.Ordinal);
                        Assert.True(ImGui.CalcTextSize(res).X <= maxWidth + 0.01f, $"Truncated text '{res}' exceeded maxWidth={maxWidth}.");
                    }
                }
            });
        }
        finally
        {
            DestroyImGuiContextSafe(ctx);
        }
    }

    [Fact]
    public void MuteStageRenderer_TruncateTextWithEllipsis_PreservesUtf16SurrogatePairs()
    {
        ImGuiContextPtr ctx = default;
        try
        {
            ctx = CreateHeadlessImGuiContext(1280.0f, 720.0f);
            using var renderer = new HeadlessMockRenderer();
            const string input = "Hi 🌟🌟🌟🌟🌟";

            renderer.RenderFrame(() =>
            {
                for (float width = 120.0f; width >= 8.0f - 0.001f; width -= 1.5f)
                {
                    string s = MuteStageRenderer.TruncateTextWithEllipsis(input, width, out _);
                    for (int i = 0; i < s.Length; i++)
                    {
                        char ch = s[i];
                        if (char.IsHighSurrogate(ch))
                        {
                            Assert.True(
                                i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]),
                                $"Lone UTF-16 high surrogate at index {i} for width={width:F1}: '{s}'");
                            i++;
                        }
                        else
                        {
                            Assert.False(
                                char.IsLowSurrogate(ch),
                                $"Lone UTF-16 low surrogate at index {i} for width={width:F1}: '{s}'");
                        }
                    }
                }
            });
        }
        finally
        {
            DestroyImGuiContextSafe(ctx);
        }
    }

    [Fact]
    public void StageBacklogOverlay_EmptyCloseAndLargeHistoryScrollSoak_BoundsScrollAndDeterminism()
    {
        // Part A: Empty history & Close button click
        ImGuiContextPtr partACtx = default;
        try
        {
            partACtx = CreateHeadlessImGuiContext(1280.0f, 720.0f);
            using var renderer = new HeadlessMockRenderer();
            var emptyPlayer = new MuteLivePlayer();
            var overlay = new StageBacklogOverlay();
            var stageFonts = MuteStageRenderer.ResolveStageFontFamily(renderer, ((IMuteRenderer)renderer).StageDialogueFont);
            float2 boundsMin = new(0.0f, 0.0f);
            float2 boundsMax = new(1280.0f, 720.0f);

            bool DrawPartAFrame(double t)
            {
                bool closed = false;
                renderer.RenderFrame(() =>
                {
                    ImGui.SetNextWindowPos(boundsMin, ImGuiCond.Always);
                    ImGui.SetNextWindowSize(boundsMax, ImGuiCond.Always);
                    ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, float2.Zero);
                    var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                                ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoSavedSettings;
                    if (ImGui.Begin("##BacklogPartA"u8, flags))
                    {
                        closed = overlay.Draw(ImGui.GetWindowDrawList(), boundsMin, boundsMax, t, emptyPlayer, stageFonts);
                    }
                    ImGui.End();
                    ImGui.PopStyleVar();
                });
                return closed;
            }

            bool initialClosed = DrawPartAFrame(0.0);
            Assert.False(initialClosed);

            float2 closeCenter = overlay.LastCloseButtonCenter;
            Assert.True(float.IsFinite(closeCenter.X) && float.IsFinite(closeCenter.Y));

            var io = ImGui.GetIO();
            io.AddMousePosEvent(closeCenter.X, closeCenter.Y);
            bool hoveredClosed = DrawPartAFrame(1.0 / 60.0);
            Assert.False(hoveredClosed);

            io.AddMouseButtonEvent(0, true);
            bool pressClosed = DrawPartAFrame(2.0 / 60.0);

            io.AddMouseButtonEvent(0, false);
            bool releaseClosed = DrawPartAFrame(3.0 / 60.0);

            Assert.True(pressClosed || releaseClosed);
        }
        finally
        {
            DestroyImGuiContextSafe(partACtx);
        }

        // Part B: 256-entry x 120-frame seeded dual-run determinism soak
        var soakScriptSb = new StringBuilder();
        soakScriptSb.AppendLine("char mina = \"Mina\"");
        soakScriptSb.AppendLine("char user = \"Anon\"");
        soakScriptSb.AppendLine("idx = 0");
        soakScriptSb.AppendLine("while idx < 66 {");
        soakScriptSb.AppendLine("    if idx % 16 == 0 {");
        soakScriptSb.AppendLine("        mina \"[b]Entry {idx}:[/b] [color=#FFAA33]Long archive dispatch[/color] with [wave=0.4]drifting waves[/wave] and [shake=0.6]sharp tremors[/shake] stretching well beyond two hundred characters to thoroughly stress rich-text wrapping and vertical scroll clamping across viewports.\"");
        soakScriptSb.AppendLine("    } else {");
        soakScriptSb.AppendLine("        mina \"[b]Beat {idx}:[/b] [color=#FFAA33]Log[/color] [wave=0.4]wave[/wave] [shake=0.6]shake[/shake] note.\"");
        soakScriptSb.AppendLine("    }");
        soakScriptSb.AppendLine("    \"[i]Narrator {idx}[/i]: [color=#FFAA33]Observation[/color] logged.\"");
        soakScriptSb.AppendLine("    input_choice branch [");
        soakScriptSb.AppendLine("        \"alpha\": \"[b]Inspect [color=#FFAA33]bridge[/color][/b]\"");
        soakScriptSb.AppendLine("        \"beta\": \"[i]Check [wave=0.4]signal[/wave][/i]\"");
        soakScriptSb.AppendLine("    ]");
        soakScriptSb.AppendLine("    input_text user");
        soakScriptSb.AppendLine("    idx += 1");
        soakScriptSb.AppendLine("}");
        soakScriptSb.AppendLine("\"Soak complete.\"");

        var parsedSoakScript = MuteParser.Parse(soakScriptSb.ToString(), "scripts/backlog_soak.mscript");
        Assert.DoesNotContain(parsedSoakScript.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);

        var populatedPlayer = new MuteLivePlayer();
        populatedPlayer.StartFromBeginning(parsedSoakScript);
        int safety = 0;
        while (!populatedPlayer.IsFinished && populatedPlayer.History.Count < 256 && safety++ < 2500)
        {
            if (populatedPlayer.WaitingForChoiceInput)
                populatedPlayer.SubmitChoiceInput(safety % populatedPlayer.ActiveChoices.Count);
            else if (populatedPlayer.WaitingForTextInput)
                populatedPlayer.SubmitTextInput($"Note_{safety}");
            else
                populatedPlayer.AdvanceOrSkip();
        }

        Assert.True(populatedPlayer.History.Count >= 256, $"Expected >=256 history entries, got {populatedPlayer.History.Count}");
        Assert.Contains(populatedPlayer.History, e => e.Kind == MuteHistoryEntryKind.Dialogue);
        Assert.Contains(populatedPlayer.History, e => e.Kind == MuteHistoryEntryKind.Choice);
        Assert.Contains(populatedPlayer.History, e => e.Kind == MuteHistoryEntryKind.TextInput);

        (float2 Min, float2 Max)[] boundsTable =
        [
            (new float2(0f, 0f), new float2(1920f, 1080f)),
            (new float2(0f, 0f), new float2(1280f, 720f)),
            (new float2(0f, 0f), new float2(640f, 360f)),
            (new float2(0f, 0f), new float2(120f, 90f))
        ];

        List<(int PMinX, int PMinY, int PMaxX, int PMaxY, int CloseX, int CloseY)> RunBacklogSoakPass()
        {
            var trace = new List<(int, int, int, int, int, int)>(40);
            ImGuiContextPtr ctx = default;
            try
            {
                ctx = CreateHeadlessImGuiContext(1920.0f, 1080.0f);
                using var renderer = new HeadlessMockRenderer();
                var overlay = new StageBacklogOverlay();
                var stageFonts = MuteStageRenderer.ResolveStageFontFamily(renderer, ((IMuteRenderer)renderer).StageDialogueFont);
                var rng = new Random(777);

                for (int frame = 0; frame < 40; frame++)
                {
                    if (frame == 20)
                        overlay.ResetScroll();

                    var (bMin, bMax) = boundsTable[(frame + rng.Next(4)) % boundsTable.Length];
                    float wheel = rng.Next(8) switch
                    {
                        0 => -1000.0f,
                        1 => +1000.0f,
                        _ => (float)(rng.NextDouble() * 10.0 - 5.0)
                    };

                    float2 displaySz = new(MathF.Max(160.0f, bMax.X), MathF.Max(120.0f, bMax.Y));
                    SetRendererDisplaySize(renderer, (int)displaySz.X, (int)displaySz.Y);

                    var io = ImGui.GetIO();
                    float2 insidePanel = (bMin + bMax) * 0.5f;
                    io.AddMousePosEvent(insidePanel.X, insidePanel.Y);
                    io.AddMouseWheelEvent(0.0f, wheel);

                    renderer.RenderFrame(() =>
                    {
                        ImGui.SetNextWindowPos(float2.Zero, ImGuiCond.Always);
                        ImGui.SetNextWindowSize(displaySz, ImGuiCond.Always);
                        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, float2.Zero);
                        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoSavedSettings;
                        if (ImGui.Begin("##BacklogSoak"u8, flags))
                        {
                            overlay.Draw(
                                ImGui.GetWindowDrawList(),
                                bMin,
                                bMax,
                                frame * (1.0 / 60.0),
                                populatedPlayer,
                                stageFonts);
                        }
                        ImGui.End();
                        ImGui.PopStyleVar();
                    });

                    float2 pMin = overlay.LastPanelMin;
                    float2 pMax = overlay.LastPanelMax;
                    float2 cBtn = overlay.LastCloseButtonCenter;

                    Assert.True(float.IsFinite(pMin.X) && float.IsFinite(pMin.Y));
                    Assert.True(float.IsFinite(pMax.X) && float.IsFinite(pMax.Y));
                    Assert.True(float.IsFinite(cBtn.X) && float.IsFinite(cBtn.Y));
                    Assert.True(pMax.X >= pMin.X && pMax.Y >= pMin.Y);

                    if ((bMax.X - bMin.X) >= 160.0f && (bMax.Y - bMin.Y) >= 120.0f)
                    {
                        Assert.True(pMin.X >= bMin.X && pMin.Y >= bMin.Y);
                        Assert.True(pMax.X <= bMax.X && pMax.Y <= bMax.Y);
                        Assert.True(cBtn.X >= bMin.X && cBtn.X <= bMax.X);
                        Assert.True(cBtn.Y >= bMin.Y && cBtn.Y <= bMax.Y);
                    }

                    trace.Add((
                        BitConverter.SingleToInt32Bits(pMin.X),
                        BitConverter.SingleToInt32Bits(pMin.Y),
                        BitConverter.SingleToInt32Bits(pMax.X),
                        BitConverter.SingleToInt32Bits(pMax.Y),
                        BitConverter.SingleToInt32Bits(cBtn.X),
                        BitConverter.SingleToInt32Bits(cBtn.Y)));
                }
            }
            finally
            {
                DestroyImGuiContextSafe(ctx);
            }

            return trace;
        }

        var sw = Stopwatch.StartNew();
        var runA = RunBacklogSoakPass();
        var runB = RunBacklogSoakPass();
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 2500, $"Backlog 256-entry dual-run soak took {sw.ElapsedMilliseconds}ms (>= 2500ms budget).");
        Assert.Equal(runA.Count, runB.Count);
        for (int i = 0; i < runA.Count; i++)
        {
            Assert.Equal(runA[i], runB[i]);
        }
    }

    [Fact]
    public void MutePlayerApp_SeededMultiBranchSoak_AndFrameDeltaClamp_IsBitIdenticalAcrossRuns()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string sourceDir = Path.Combine(tempRoot, "source_game");
            string mpakPath = Path.Combine(tempRoot, "game.mpak");

            var diskProject = MuteProject.CreateNew(sourceDir, "SoakChronicle");
            Directory.CreateDirectory(diskProject.UiDirectory);
            Directory.CreateDirectory(Path.Combine(diskProject.SpritesDirectory, "mina"));

            WriteSolidPng(Path.Combine(diskProject.BackgroundsDirectory, "street.png"), 32, 18, new Rgba32(34, 46, 70, 255));
            WriteSolidPng(Path.Combine(diskProject.SpritesDirectory, "mina", "neutral.png"), 16, 32, new Rgba32(200, 110, 130, 255));
            WriteSolidPng(Path.Combine(diskProject.SpritesDirectory, "mina", "smile.png"), 16, 32, new Rgba32(235, 160, 140, 255));
            WriteSolidPng(Path.Combine(diskProject.UiDirectory, "title_bg.png"), 32, 18, new Rgba32(18, 22, 34, 255));
            WriteSolidPng(Path.Combine(diskProject.UiDirectory, "textbox.png"), 32, 12, new Rgba32(14, 18, 28, 235));
            WriteSolidPng(Path.Combine(diskProject.UiDirectory, "namebox.png"), 20, 8, new Rgba32(30, 38, 58, 240));
            WriteSolidPng(Path.Combine(diskProject.UiDirectory, "choice_idle.png"), 24, 8, new Rgba32(22, 28, 44, 230));
            WriteSolidPng(Path.Combine(diskProject.UiDirectory, "choice_hover.png"), 24, 8, new Rgba32(52, 74, 112, 245));
            WriteMinimalWav(Path.Combine(diskProject.BgmDirectory, "theme.wav"), 22050, 64);
            WriteMinimalWav(Path.Combine(diskProject.SfxDirectory, "chime.wav"), 22050, 64);

            string script =
                """
                char mina = "Mina"
                char user = "Hero"

                *bg.street transition.dissolve bgm.theme show.mina expression.neutral position.center*
                mina "[wave=0.4]Welcome aboard the midnight coastal express.[/wave] [shake=0.7]Hold your lantern steady while crossing the iron harbor trestle.[/shake]"
                *sfx.chime*
                mina *expression.smile* "Fog drifts over the granite seawall and signal lamps flicker down the wet cobbles."
                "Select your destination before the station bell finishes."

                input_choice route [
                    "harbor": "[b]Walk to the harbor[/b]"
                    "tower": "[i]Climb the signal tower[/i]"
                ]

                if route == "harbor" {
                    mina "You step down onto the lantern-lit pier."
                } else {
                    mina "You ascend the iron stairs of the watchtower."
                }

                input_text user
                mina "Safe passage, {user}."
                "The train glides past quiet salt marshes and whitewashed cottages."
                "Distant waves break against the outer breakwater stone."
                "Dawn gathers softly behind the eastern lighthouse."
                """;
            File.WriteAllText(Path.Combine(diskProject.ScriptsDirectory, "main.mscript"), script, Encoding.UTF8);

            MuteArchivePacker.PackProject(diskProject, mpakPath);
            Directory.Delete(sourceDir, recursive: true);

            PlayerRunSnapshot RunPlayerSoak(string runSubDir)
            {
                string runDir = Path.Combine(tempRoot, runSubDir);
                Directory.CreateDirectory(runDir);
                ImGuiContextPtr ctx = default;

                try
                {
                    ctx = CreateHeadlessImGuiContext(1280.0f, 720.0f);

                    using var mpakProvider = MpakMuteAssetProvider.Open(mpakPath, diskProject.Settings.ArchivePassphrase);
                    var project = MuteProject.LoadFromAssetProvider(mpakProvider);
                    var scriptIndex = MuteProjectScriptIndex.Build(project);
                    var saveStore = new MuteSaveStore(Path.Combine(runDir, "saves"));
                    var persistentStore = MutePersistentStore.LoadFromDirectory(runDir);
                    var preferences = MutePlayerPreferences.Load(runDir);
                    preferences.AutoReadDelaySeconds = 0.25;

                    double simTimeSeconds = 100.0;
                    using var renderer = new HeadlessMockRenderer();
                    using var audio = new MuteAudioService(enableHardwareAudio: false);
                    using var app = new MutePlayerApp(
                        window: null,
                        renderer,
                        audio,
                        project,
                        scriptIndex,
                        saveStore,
                        persistentStore,
                        preferences,
                        clockSeconds: () => simTimeSeconds);

                    var rng = new Random(1337);
                    var checkpoints = new List<PlayerCheckpoint>(16);

                    bool verifiedStallClamp = false;
                    bool verifiedAudio = false;
                    bool verifiedBacklog = false;
                    bool verifiedRollbackAndQuickSave = false;
                    bool verifiedAutoRead = false;
                    bool verifiedGraceProbe = false;
                    bool verifiedTextInput = false;
                    bool verifiedSaves = false;
                    bool verifiedEofContinue = false;

                    int backlogSubStep = 0;
                    int rollbackSubStep = 0;
                    int autoReadSubStep = 0;
                    int autoReadWaitFrames = 0;
                    string autoReadStartDialogue = "";
                    int graceSubStep = 0;
                    double graceOpenedAt = 0.0;
                    int textInputSubStep = 0;
                    int nextSlotToSave = 8;
                    bool savedQuickAfterSlots = false;

                    // Frame 0 starts on Title, verify Title skin resolution, then launch New Game
                    app.StepFrame();
                    Assert.Equal(MutePlayerScreen.Title, app.Screen);
                    app.StartNewGame();
                    Assert.Equal(MutePlayerScreen.Playing, app.Screen);

                    for (int frame = 0; frame < 240; frame++)
                    {
                        bool allowResizeThisFrame = frame > 0 && frame % 13 == 0;
                        if (allowResizeThisFrame)
                        {
                            int w = rng.Next(640, 3841);
                            int h = rng.Next(360, 2161);
                            SetRendererDisplaySize(renderer, w, h);
                        }

                        if (!verifiedStallClamp)
                        {
                            if (!app.LivePlayer.IsInTransition && app.LivePlayer.IsTypewriting && app.LivePlayer.VisibleDialogueCharCount >= 4)
                            {
                                if (app.LastToastMessage != "Quick Saved")
                                {
                                    simTimeSeconds += 1.0 / 60.0;
                                    app.EnqueueKey(GlfwKey.F5);
                                    app.StepFrame();
                                }
                                else
                                {
                                    double toastBefore = app.ToastRemainingSeconds;
                                    int charsBefore = app.LivePlayer.VisibleDialogueCharCount;
                                    simTimeSeconds += 0.50;
                                    app.StepFrame();

                                    Assert.InRange(Math.Abs((toastBefore - app.ToastRemainingSeconds) - 0.50), 0.0, 1e-6);
                                    int maxClampedChars = (int)Math.Ceiling(0.10 * app.LivePlayer.CharsPerSecond) + 1;
                                    Assert.InRange(app.LivePlayer.VisibleDialogueCharCount - charsBefore, 0, maxClampedChars);
                                    verifiedStallClamp = true;
                                }
                            }
                            else
                            {
                                simTimeSeconds += 1.0 / 60.0;
                                app.StepFrame();
                            }
                        }
                        else if (!verifiedAudio || !verifiedRollbackAndQuickSave)
                        {
                            simTimeSeconds += 1.0 / 60.0;
                            if (!verifiedAudio)
                            {
                                if (app.LivePlayer.CurrentStage.ActiveBgm == "theme" && audio.CurrentBgmKey == "theme")
                                {
                                    if (audio.SfxPlayCount >= 1)
                                    {
                                        verifiedAudio = true;
                                    }
                                    else
                                    {
                                        app.EnqueueKey(GlfwKey.Space);
                                    }
                                }
                                else
                                {
                                    app.EnqueueKey(GlfwKey.Space);
                                }
                                app.StepFrame();
                            }
                            else
                            {
                                // Exercise PageUp (Rollback), PageDown (RollForward), F5 (QuickSave), F9 (QuickLoad)
                                switch (rollbackSubStep)
                                {
                                    case 0:
                                        app.EnqueueKey(GlfwKey.Space);
                                        app.StepFrame();
                                        if (!app.LivePlayer.IsAnimating)
                                            rollbackSubStep++;
                                        break;
                                    case 1:
                                        app.EnqueueKey(GlfwKey.PageUp);
                                        app.StepFrame();
                                        rollbackSubStep++;
                                        break;
                                    case 2:
                                        app.EnqueueKey(GlfwKey.PageDown);
                                        app.StepFrame();
                                        rollbackSubStep++;
                                        break;
                                    case 3:
                                        app.EnqueueKey(GlfwKey.F5);
                                        app.StepFrame();
                                        rollbackSubStep++;
                                        break;
                                    default:
                                        app.EnqueueKey(GlfwKey.F9);
                                        app.StepFrame();
                                        verifiedRollbackAndQuickSave = true;
                                        break;
                                }
                            }
                        }
                        else if (!verifiedBacklog)
                        {
                            simTimeSeconds += 1.0 / 60.0;
                            if (backlogSubStep == 0)
                            {
                                app.EnqueueKey(GlfwKey.H);
                                app.StepFrame();
                                Assert.Equal(MutePlayerOverlay.Backlog, app.Overlay);
                                backlogSubStep++;
                            }
                            else if (backlogSubStep <= 2)
                            {
                                var io = ImGui.GetIO();
                                io.AddMousePosEvent(app.LastStageMin.X + 100.0f, app.LastStageMin.Y + 100.0f);
                                io.AddMouseWheelEvent(0.0f, backlogSubStep == 1 ? 2.0f : -2.0f);
                                app.StepFrame();
                                backlogSubStep++;
                            }
                            else
                            {
                                app.EnqueueKey(GlfwKey.H);
                                app.StepFrame();
                                Assert.Equal(MutePlayerOverlay.None, app.Overlay);
                                verifiedBacklog = true;
                            }
                        }
                        else if (!verifiedAutoRead)
                        {
                            simTimeSeconds += 1.0 / 60.0;
                            if (autoReadSubStep == 0)
                            {
                                Assert.False(app.LivePlayer.WaitingForChoiceInput);
                                autoReadStartDialogue = app.LivePlayer.FullBoxDialogueText;
                                app.EnqueueKey(GlfwKey.A);
                                app.StepFrame();
                                Assert.True(app.LivePlayer.AutoReadEnabled);
                                autoReadSubStep = 1;
                            }
                            else if (autoReadSubStep == 1)
                            {
                                simTimeSeconds += 0.03;
                                app.StepFrame();
                                autoReadWaitFrames++;
                                if (app.LivePlayer.FullBoxDialogueText != autoReadStartDialogue
                                    || app.LivePlayer.WaitingForChoiceInput
                                    || autoReadWaitFrames >= 40)
                                {
                                    autoReadSubStep = 2;
                                }
                            }
                            else
                            {
                                app.EnqueueKey(GlfwKey.A);
                                app.StepFrame();
                                Assert.False(app.LivePlayer.AutoReadEnabled);
                                Assert.False(app.LivePlayer.WaitingForChoiceInput);
                                verifiedAutoRead = true;
                            }
                        }
                        else if (!verifiedGraceProbe)
                        {
                            if (graceSubStep == 0)
                            {
                                simTimeSeconds += 1.0 / 60.0;
                                if (!app.LivePlayer.WaitingForChoiceInput)
                                    app.EnqueueKey(GlfwKey.Space);
                                app.StepFrame();
                                if (app.LivePlayer.WaitingForChoiceInput)
                                {
                                    Assert.True(app.IsChoiceKeyboardConfirmLocked);
                                    graceOpenedAt = simTimeSeconds;
                                    graceSubStep = 1;
                                }
                            }
                            else if (graceSubStep == 1)
                            {
                                // Probe 0.249s: Enter MUST remain locked!
                                simTimeSeconds = graceOpenedAt + 0.249;
                                app.EnqueueKey(GlfwKey.Enter);
                                app.StepFrame();
                                Assert.True(app.LivePlayer.WaitingForChoiceInput);
                                Assert.True(app.IsChoiceKeyboardConfirmLocked);
                                graceSubStep = 2;
                            }
                            else
                            {
                                // Probe 0.251s: Enter MUST confirm choice!
                                simTimeSeconds = graceOpenedAt + 0.251;
                                app.EnqueueKey(GlfwKey.Enter);
                                app.StepFrame();
                                Assert.False(app.LivePlayer.WaitingForChoiceInput);
                                Assert.False(app.IsChoiceKeyboardConfirmLocked);
                                verifiedGraceProbe = true;
                            }
                        }
                        else if (!verifiedTextInput)
                        {
                            simTimeSeconds += 1.0 / 60.0;
                            if (!app.LivePlayer.WaitingForTextInput)
                            {
                                app.EnqueueKey(GlfwKey.Space);
                                app.StepFrame();
                            }
                            else if (textInputSubStep == 0)
                            {
                                app.StepFrame();
                                textInputSubStep = 1;
                            }
                            else if (textInputSubStep == 1)
                            {
                                var io = ImGui.GetIO();
                                if (io.WantTextInput)
                                {
                                    io.AddInputCharacter((uint)'S');
                                    io.AddInputCharacter((uint)'k');
                                    io.AddInputCharacter((uint)'y');
                                }
                                else
                                {
                                    app.EnqueueChar('S');
                                    app.EnqueueChar('k');
                                    app.EnqueueChar('y');
                                }
                                app.StepFrame();
                                textInputSubStep = 2;
                            }
                            else if (textInputSubStep == 2)
                            {
                                var io = ImGui.GetIO();
                                if (io.WantTextInput)
                                    io.AddKeyEvent(ImGuiKey.Enter, true);
                                else
                                    app.EnqueueKey(GlfwKey.Enter);
                                app.StepFrame();
                                io.AddKeyEvent(ImGuiKey.Enter, false);
                                if (!app.LivePlayer.WaitingForTextInput)
                                    verifiedTextInput = true;
                                else
                                    textInputSubStep = 3;
                            }
                            else
                            {
                                var io = ImGui.GetIO();
                                io.AddKeyEvent(ImGuiKey.Enter, false);
                                if (app.LivePlayer.WaitingForTextInput)
                                    app.EnqueueKey(GlfwKey.Enter);
                                app.StepFrame();
                                if (!app.LivePlayer.WaitingForTextInput)
                                    verifiedTextInput = true;
                            }
                        }
                        else if (!verifiedSaves)
                        {
                            simTimeSeconds += 1.0 / 60.0;
                            if (nextSlotToSave >= 1)
                            {
                                Assert.True(app.SaveToSlot($"slot_{nextSlotToSave}"));
                                nextSlotToSave--;
                            }
                            else if (!savedQuickAfterSlots)
                            {
                                app.EnqueueKey(GlfwKey.F5);
                                savedQuickAfterSlots = true;
                            }
                            app.StepFrame();

                            if (nextSlotToSave < 1 && savedQuickAfterSlots)
                            {
                                verifiedSaves = true;
                            }
                        }
                        else if (!verifiedEofContinue)
                        {
                            simTimeSeconds += 1.0 / 60.0;
                            app.EnqueueKey(GlfwKey.Space);
                            app.StepFrame();
                            if (app.Screen == MutePlayerScreen.Title)
                            {
                                Assert.True(app.ContinueMostRecentSave());
                                Assert.Equal(MutePlayerScreen.Playing, app.Screen);
                                verifiedEofContinue = true;
                            }
                        }
                        else
                        {
                            // Deterministic seeded activity for remaining frames up to 240
                            simTimeSeconds += 1.0 / 60.0;
                            switch (rng.Next(6))
                            {
                                case 0 when app.LivePlayer.CanRollback && app.Overlay == MutePlayerOverlay.None:
                                    app.EnqueueKey(GlfwKey.PageUp);
                                    break;
                                case 1 when app.LivePlayer.CanRollForward && app.Overlay == MutePlayerOverlay.None:
                                    app.EnqueueKey(GlfwKey.PageDown);
                                    break;
                                case 2 when app.Overlay == MutePlayerOverlay.None || app.Overlay == MutePlayerOverlay.Backlog:
                                    app.EnqueueKey(GlfwKey.H);
                                    break;
                                case 3 when app.Overlay == MutePlayerOverlay.None && !app.LivePlayer.IsWaitingForInteractivePrompt:
                                    app.EnqueueKey(GlfwKey.A);
                                    break;
                            }
                            app.StepFrame();
                        }

                        if (frame % 20 == 0 || frame == 239)
                        {
                            checkpoints.Add(CaptureCheckpoint(frame, app, audio, saveStore));
                        }
                    }

                    Assert.True(verifiedStallClamp, "Expected 0.50s frame stall clamp check to execute.");
                    Assert.True(verifiedAudio, "Expected BGM/SFX verification to execute.");
                    Assert.True(verifiedRollbackAndQuickSave, "Expected PageUp/PageDown + F5/F9 verification to execute.");
                    Assert.True(verifiedBacklog, "Expected H Backlog verification to execute.");
                    Assert.True(verifiedAutoRead, "Expected A Auto-Read verification to execute.");
                    Assert.True(verifiedGraceProbe, "Expected 0.249s vs 0.251s choice grace verification to execute.");
                    Assert.True(verifiedTextInput, "Expected text input verification to execute.");
                    Assert.True(verifiedSaves, "Expected slot_1..slot_8 + quick save verification to execute.");
                    Assert.True(verifiedEofContinue, "Expected EOF -> Title -> ContinueMostRecentSave verification to execute.");

                    string[] expectedSlots = ["quick", "slot_1", "slot_2", "slot_3", "slot_4", "slot_5", "slot_6", "slot_7", "slot_8"];
                    Assert.Equal(expectedSlots, saveStore.ListSlots().Select(s => s.SlotId).ToArray());

                    return new PlayerRunSnapshot(checkpoints, CaptureCheckpoint(240, app, audio, saveStore));
                }
                finally
                {
                    DestroyImGuiContextSafe(ctx);
                }
            }

            var runA = RunPlayerSoak("run_a");
            var runB = RunPlayerSoak("run_b");

            Assert.Equal(runA.Checkpoints.Count, runB.Checkpoints.Count);
            for (int i = 0; i < runA.Checkpoints.Count; i++)
            {
                Assert.Equal(runA.Checkpoints[i], runB.Checkpoints[i]);
            }
            Assert.Equal(runA.FinalState, runB.FinalState);
        }
        finally
        {
            DeleteDirectorySafe(tempRoot);
        }
    }

    private readonly record struct PlayerCheckpoint(
        int Frame,
        MutePlayerScreen Screen,
        MutePlayerOverlay Overlay,
        bool IsChoiceKeyboardConfirmLocked,
        int StageMinXBits,
        int StageMinYBits,
        int StageMaxXBits,
        int StageMaxYBits,
        string FullBoxDialogueText,
        int VisibleDialogueCharCount,
        int HistoryCount,
        string? CurrentBgmKey,
        long ToastRemainingBits,
        string SlotOrderKey);

    private sealed record PlayerRunSnapshot(
        List<PlayerCheckpoint> Checkpoints,
        PlayerCheckpoint FinalState);

    private static PlayerCheckpoint CaptureCheckpoint(int frame, MutePlayerApp app, MuteAudioService audio, MuteSaveStore saveStore) =>
        new(
            Frame: frame,
            Screen: app.Screen,
            Overlay: app.Overlay,
            IsChoiceKeyboardConfirmLocked: app.IsChoiceKeyboardConfirmLocked,
            StageMinXBits: BitConverter.SingleToInt32Bits(app.LastStageMin.X),
            StageMinYBits: BitConverter.SingleToInt32Bits(app.LastStageMin.Y),
            StageMaxXBits: BitConverter.SingleToInt32Bits(app.LastStageMax.X),
            StageMaxYBits: BitConverter.SingleToInt32Bits(app.LastStageMax.Y),
            FullBoxDialogueText: app.LivePlayer.FullBoxDialogueText,
            VisibleDialogueCharCount: app.LivePlayer.VisibleDialogueCharCount,
            HistoryCount: app.LivePlayer.History.Count,
            CurrentBgmKey: audio.CurrentBgmKey,
            ToastRemainingBits: BitConverter.DoubleToInt64Bits(app.ToastRemainingSeconds),
            SlotOrderKey: string.Join(",", saveStore.ListSlots().Select(s => s.SlotId)));

    private static void AdvanceToTransition(MuteLivePlayer player, string expectedTransition)
    {
        for (int attempt = 0; attempt < 16 && !player.IsFinished; attempt++)
        {
            player.AdvanceOrSkip();
            if (player.IsInTransition &&
                string.Equals(player.ActiveTransitionKind, expectedTransition, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }
    }

    private static void AssertIntegerSnapped(float value)
    {
        Assert.True(float.IsFinite(value), $"Expected finite metric, got {value}.");
        Assert.Equal(MathF.Floor(value), value);
    }

    private static ImGuiContextPtr CreateHeadlessImGuiContext(float displayWidth, float displayHeight)
    {
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);
        var io = ImGui.GetIO();
        io.IniFilename = null;
        io.ConfigFlags &= ~ImGuiConfigFlags.NavEnableKeyboard;
        io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;
        io.DisplaySize = new float2(displayWidth, displayHeight);
        io.DisplayFramebufferScale = new float2(1.0f, 1.0f);
        io.DeltaTime = 1.0f / 60.0f;
        io.Fonts.AddFontDefault(default);
        return ctx;
    }

    private static void SetRendererDisplaySize(HeadlessMockRenderer renderer, int width, int height)
    {
        ImGui.GetIO().DisplaySize = new float2(width, height);
        renderer.FramebufferSize = new int2(width, height);
    }

    private static void DestroyImGuiContextSafe(ImGuiContextPtr ctx)
    {
        if (!ctx.Equals(default))
        {
            ImGui.SetCurrentContext(ctx);
            ImGui.DestroyContext(ctx);
        }
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "mute_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteDirectorySafe(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup
        }
    }

    private static void WriteSolidPng(string path, int width, int height, Rgba32 color)
    {
        var pixels = new Rgba32[width * height];
        Array.Fill(pixels, color);
        using var img = Image.LoadPixelData<Rgba32>(pixels, width, height);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        img.Save(fs, new PngEncoder
        {
            ColorType = PngColorType.RgbWithAlpha,
            CompressionLevel = PngCompressionLevel.BestSpeed
        });
    }

    private static void WriteMinimalWav(string path, int sampleRate, int sampleCount)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);

        int dataBytes = sampleCount * sizeof(short);
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataBytes);
        for (int i = 0; i < sampleCount; i++)
        {
            bw.Write((short)((i % 16) * 200));
        }
    }

    private sealed class FakeTextureCacheBackend : IMuteTextureCacheBackend<int>
    {
        private int _nextHandle;

        public bool TryCreateFileTexture(
            IReadOnlyList<MuteMipLevel> mipChain,
            out int handle,
            out ImTextureRef textureRef)
        {
            if (mipChain.Count == 0)
            {
                handle = 0;
                textureRef = default;
                return false;
            }

            handle = ++_nextHandle;
            textureRef = new ImTextureRef { _TexID = new ImTextureID((nint)handle) };
            return true;
        }

        public void UpdateFileTextureMipChain(int handle, IReadOnlyList<MuteMipLevel> mipChain)
        {
        }

        public bool TryCreateDynamicTexture(
            int width,
            int height,
            ReadOnlySpan<byte> rgbaPixels,
            out int handle,
            out ImTextureRef textureRef)
        {
            handle = ++_nextHandle;
            textureRef = new ImTextureRef { _TexID = new ImTextureID((nint)handle) };
            return true;
        }

        public void UpdateDynamicTextureRegion(
            int handle,
            int fullWidth,
            int fullHeight,
            ReadOnlySpan<byte> fullRgbaPixels,
            int dirtyX,
            int dirtyY,
            int dirtyWidth,
            int dirtyHeight)
        {
        }

        public void RetireTexture(int handle, bool isBuildingRenderFrame, bool gpuAlreadyIdle)
        {
        }
    }

    private sealed class CacheBackedStageRenderer : IMuteRenderer
    {
        private readonly MuteRendererTextureCache<int> _cache;

        public CacheBackedStageRenderer(MuteRendererTextureCache<int> cache)
        {
            _cache = cache;
        }

        public string BackendName => "CacheBackedHeadless";
        public int2 FramebufferSize => new(1280, 720);

        public MuteStageRenderTarget AcquireStageRenderTarget(int width, int height, MuteDrawStageCallback drawStageCallback) =>
            default;

        public bool TryGetOrLoadTexture(string fullPath, out MuteGpuTexture texture) =>
            _cache.TryGetOrLoadTexture(fullPath, out texture);

        public bool TryUpdateDynamicTexture(string key, int width, int height, ReadOnlySpan<byte> rgbaPixels, out MuteGpuTexture texture) =>
            _cache.TryUpdateDynamicTexture(key, width, height, rgbaPixels, out texture);

        public void RemoveDynamicTexture(string key) => _cache.RemoveDynamicTexture(key);

        public void InvalidateTexture(string fullPath) => _cache.InvalidateTexture(fullPath);

        public void ClearTextureCache() => _cache.ClearTextureCache();

        public void SetAssetProvider(IMuteAssetProvider? assetProvider) => _cache.SetAssetProvider(assetProvider);

        public void RenderFrame(Action buildImGuiAction) => buildImGuiAction();

        public void Dispose()
        {
        }
    }
}
