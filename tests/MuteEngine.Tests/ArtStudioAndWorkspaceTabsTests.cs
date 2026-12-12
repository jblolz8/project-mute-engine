using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Art;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Project;
using MuteEngine.Studio.Assets;
using MuteEngine.Runtime.Audio;
using MuteEngine.Studio.Editor;
using MuteEngine.Studio.Editor.Modals;
using MuteEngine.Studio.Editor.Panels.ArtStudio;
using MuteEngine.Studio.Input;
using MuteEngine.Runtime.Rendering;
using MuteEngine.Studio.Rendering;
using MuteEngine.Studio.Settings;

namespace MuteEngine.Tests;

[Collection("HeadlessImGui")]
public sealed class ArtStudioAndWorkspaceTabsTests
{
    [Fact]
    public void MartDocument_BinarySaveLoadRoundTrip_PreservesHierarchyClippingMaskAndPixelBuffers()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_mart_roundtrip_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(tempDir);
            string martPath = Path.Combine(tempDir, "hero_sprite.mart");

            var doc = new MuteArtDocument(64, 48, createDefaultLayer: true, initialFillColor: new MuteArtDocument.byte4(10, 20, 30, 255));
            var baseLayer = doc.GetActiveLayer()!;
            baseLayer.Name = "Base Silhouette";

            var group = doc.AddNewGroup("Shading Group");
            var clipLayer = doc.AddNewLayer("Rim Light", parentGroupId: group.Id);
            clipLayer.InheritAlpha = true;
            clipLayer.BlendMode = MuteArtBlendMode.Add;
            clipLayer.Opacity = 0.85f;

            // Paint a specific test pixel in the clipping layer
            int testIdx = (12 * 64 + 18) * 4;
            clipLayer.PixelsRgba[testIdx] = 250;
            clipLayer.PixelsRgba[testIdx + 1] = 120;
            clipLayer.PixelsRgba[testIdx + 2] = 40;
            clipLayer.PixelsRgba[testIdx + 3] = 200;

            doc.Save(martPath);
            Assert.True(File.Exists(martPath));

            var loaded = MuteArtDocument.Load(martPath);
            Assert.Equal(64, loaded.Width);
            Assert.Equal(48, loaded.Height);
            Assert.Equal(3, loaded.Layers.Count);

            var loadedBase = loaded.GetLayerById(baseLayer.Id);
            var loadedGroup = loaded.GetLayerById(group.Id);
            var loadedClip = loaded.GetLayerById(clipLayer.Id);

            Assert.NotNull(loadedBase);
            Assert.NotNull(loadedGroup);
            Assert.NotNull(loadedClip);
            Assert.True(loadedGroup!.IsGroup);
            Assert.Equal(group.Id, loadedClip!.ParentGroupId);
            Assert.True(loadedClip.InheritAlpha);
            Assert.Equal(MuteArtBlendMode.Add, loadedClip.BlendMode);
            Assert.Equal(0.85f, loadedClip.Opacity, 3);
            Assert.Equal(250, loadedClip.PixelsRgba[testIdx]);
            Assert.Equal(120, loadedClip.PixelsRgba[testIdx + 1]);
            Assert.Equal(40, loadedClip.PixelsRgba[testIdx + 2]);
            Assert.Equal(200, loadedClip.PixelsRgba[testIdx + 3]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ArtCompositor_InheritAlphaClippingMask_ClipsUpperLayerToNonClippedBaseAlphaInSiblingStack()
    {
        var doc = new MuteArtDocument(16, 16, createDefaultLayer: true);
        var baseLayer = doc.GetActiveLayer()!;
        baseLayer.Name = "Character Base";

        // Base layer only has opaque pixels at (4, 4), while (10, 10) is completely transparent
        int insideIdx = (4 * 16 + 4) * 4;
        baseLayer.PixelsRgba[insideIdx] = 0;
        baseLayer.PixelsRgba[insideIdx + 1] = 0;
        baseLayer.PixelsRgba[insideIdx + 2] = 255; // Blue base
        baseLayer.PixelsRgba[insideIdx + 3] = 255; // Opaque

        var clippedOverlay = doc.AddNewLayer("Clipped Blush");
        clippedOverlay.InheritAlpha = true;

        // Paint solid red across BOTH (4, 4) (inside base) and (10, 10) (outside base)
        int outsideIdx = (10 * 16 + 10) * 4;
        clippedOverlay.PixelsRgba[insideIdx] = 255;
        clippedOverlay.PixelsRgba[insideIdx + 1] = 0;
        clippedOverlay.PixelsRgba[insideIdx + 2] = 0;
        clippedOverlay.PixelsRgba[insideIdx + 3] = 255;

        clippedOverlay.PixelsRgba[outsideIdx] = 255;
        clippedOverlay.PixelsRgba[outsideIdx + 1] = 0;
        clippedOverlay.PixelsRgba[outsideIdx + 2] = 0;
        clippedOverlay.PixelsRgba[outsideIdx + 3] = 255;

        byte[] composite = MuteArtCompositor.Composite(doc);

        // Inside base at (4, 4): red overlay is visible and opaque
        Assert.Equal(255, composite[insideIdx]);
        Assert.Equal(0, composite[insideIdx + 1]);
        Assert.Equal(0, composite[insideIdx + 2]);
        Assert.Equal(255, composite[insideIdx + 3]);

        // Outside base at (10, 10): clipped to 0 alpha because base layer is transparent there!
        Assert.Equal(0, composite[outsideIdx + 3]);
    }

    [Fact]
    public void MuteIgnoreAndMpakBuilder_AutomaticallyIgnoresMartFiles_WhileCompanionExportIsPackaged()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_mart_ignore_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var project = MuteProject.CreateNew(tempDir, "Mart Ignore Test");
            project.Settings.ArtExportFormat = MuteArtExportFormat.Png;
            project.SaveProjectMetadata();

            string martPath = Path.Combine(tempDir, "assets", "bg", "painted_sky.mart");
            var doc = new MuteArtDocument(32, 32, createDefaultLayer: true, initialFillColor: new MuteArtDocument.byte4(40, 120, 220, 255));
            doc.Save(martPath);

            string companionPng = MuteArtCompanionExporter.ExportCompanionImage(doc, martPath, project.Settings.ArtExportFormat);
            Assert.True(File.Exists(companionPng));
            Assert.EndsWith(".png", companionPng, StringComparison.OrdinalIgnoreCase);

            project.RefreshAssetRegistry();

            // .mart file must be marked IsIgnored in project entries and excluded from ResolvedAssetPaths
            var martEntry = project.Entries.FirstOrDefault(e => e.RelativePath.EndsWith("painted_sky.mart", StringComparison.OrdinalIgnoreCase));
            var pngEntry = project.Entries.FirstOrDefault(e => e.RelativePath.EndsWith("painted_sky.png", StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(martEntry);
            Assert.True(martEntry!.IsIgnored);
            Assert.NotNull(pngEntry);
            Assert.False(pngEntry!.IsIgnored);
            Assert.True(project.ResolvedAssetPaths.ContainsKey("bg.painted_sky"));

            // Package into .mpak and verify .mart is excluded while .png is included
            string mpakPath = Path.Combine(tempDir, "release.mpak");
            MuteArchivePacker.PackProject(project, mpakPath);
            var unpacked = MuteArchivePacker.UnpackArchiveToMemory(mpakPath, project.Settings.ArchivePassphrase);
            Assert.False(unpacked.ContainsKey("assets/bg/painted_sky.mart"));
            Assert.True(unpacked.ContainsKey("assets/bg/painted_sky.png"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ArtRasterizer_DefaultBrushesStabilizerFloodFillSelectionAndResamplers_WorkDeterministically()
    {
        var presets = MuteBrushPreset.CreateDefaultPresets();
        Assert.Equal(14, presets.Count);
        Assert.Contains(presets, p => p.Name == "Pixel Brush" && p.DefaultSize == 4.0f && !p.UsesPressureSize && !p.UsesPressureOpacity);
        Assert.Contains(presets, p => p.Name == "Pixel Pressure Brush" && p.DefaultSize == 8.0f && p.UsesPressureSize);
        Assert.Contains(presets, p => p.Name == "Hard Round Brush" && p.DefaultSize == 8.0f && p.UsesPressureOpacity && !p.UsesPressureSize);
        Assert.Contains(presets, p => p.Name == "Soft Round Brush" && p.DefaultSize == 8.0f && p.UsesPressureOpacity && !p.UsesPressureSize);
        Assert.Contains(presets, p => p.Name == "Bristle Lineart" && p.DefaultSize == 8.0f && p.TipMask == MuteBrushTipMaskKind.SoftBristleCluster);
        Assert.Contains(presets, p => p.Name == "Pencil" && p.DefaultSize == 8.0f && p.GrainKind == MuteBrushGrainKind.TorchonPaper);
        Assert.Contains(presets, p => p.Name == "Pencil (Hue Jitter)" && p.DefaultSize == 8.0f && p.HueJitter > 0.0f && p.SaturationJitter > 0.0f);
        Assert.Contains(presets, p => p.Name == "Sketch Pencil 2B" && p.GrainPressureTooth);
        Assert.Contains(presets, p => p.Name == "Airbrush" && p.UsesPressureOpacity && !p.UsesPressureSize);
        Assert.Contains(presets, p => p.Name == "Glazing Round" && p.AccumulationMode == MuteBrushAccumulationMode.Wash);
        Assert.Contains(presets, p => p.Name == "Bristle Flat Glaze" && p.TipMask == MuteBrushTipMaskKind.FlatBristle);
        Assert.Contains(presets, p => p.Name == "Charcoal / Dry Canvas" && p.TipMask == MuteBrushTipMaskKind.ChalkDry);
        Assert.Contains(presets, p => p.Name == "Texture Sponge" && p.TipMask == MuteBrushTipMaskKind.SpongeCells);
        Assert.Contains(presets, p => p.Name == "Splatter / Speckles" && p.TipMask == MuteBrushTipMaskKind.SplatterSpeckles);

        // Stamp & stroke a Pixel Brush onto a 32x32 buffer
        byte[] layer = new byte[32 * 32 * 4];
        var pixelBrush = presets[0];
        pixelBrush.Size = 6.0f;
        MuteArtRasterizer.StampBrushDab(layer, 32, 32, 16, 16, pixelBrush, 1.0f, 255, 64, 32, isEraser: false);
        int centerIdx = (16 * 32 + 16) * 4;
        Assert.Equal(255, layer[centerIdx]);
        Assert.Equal(64, layer[centerIdx + 1]);
        Assert.Equal(32, layer[centerIdx + 2]);
        Assert.Equal(255, layer[centerIdx + 3]);

        // Test G reset brush size
        pixelBrush.ResetSizeToDefault();
        Assert.Equal(pixelBrush.DefaultSize, pixelBrush.Size);

        // Test Rectangular Selection + Flood Fill confined inside selection
        byte[] selMask = new byte[32 * 32];
        MuteArtRasterizer.ApplyRectangularSelection(selMask, 32, 32, 0, 0, 7, 7, MuteSelectionCombineMode.Replace);
        byte[] fillLayer = new byte[32 * 32 * 4];
        MuteArtRasterizer.FloodFill(fillLayer, fillLayer, 32, 32, 2, 2, 10, 200, 50, 1.0f, 10, isEraser: false, selMask);
        Assert.Equal(200, fillLayer[(2 * 32 + 2) * 4 + 1]); // Inside selection filled
        Assert.Equal(0, fillLayer[(20 * 32 + 20) * 4 + 3]); // Outside selection untouched

        // Test Lanczos3, Bilinear, and NearestNeighbor resampling
        foreach (var filter in new[] { MuteResampleFilter.NearestNeighbor, MuteResampleFilter.Bilinear, MuteResampleFilter.Lanczos3 })
        {
            byte[] scaled = MuteArtRasterizer.ResampleRgba(layer, 32, 32, 16, 16, filter);
            Assert.Equal(16 * 16 * 4, scaled.Length);
            Assert.True(scaled[(8 * 16 + 8) * 4 + 3] > 0);
        }
    }

    [Fact]
    public void HeadlessUi_WorkspaceTabsFullPreviewEscAndArtStudioToolsAndShortcuts_WorkSeamlessly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_art_studio_ui_" + Guid.NewGuid().ToString("N")[..8]);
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
            using var renderer = new HeadlessMockRenderer();
            using var app = new MuteStudioApp(
                window: null,
                renderer: renderer,
                audio: audio,
                initialProject: proj,
                enableNativeDialogs: false,
                settings: settings);

            app.StepFrame();
            app.StepFrame();

            // Default workspace tab is Story Writing
            Assert.Equal(MuteWorkspaceTab.StoryWriting, app.ActiveWorkspaceTab);
            Assert.True(app.Modals.LastFullPreviewTabCenter.X > 0.0f);
            Assert.True(app.Modals.LastStoryWritingTabCenter.X > 0.0f);
            Assert.True(app.Modals.LastArtStudioTabCenter.X > 0.0f);

            // Switch to Full Preview tab -> pressing Esc switches back to Story Writing
            app.SwitchWorkspaceTab(MuteWorkspaceTab.FullPreview);
            app.StepFrame();
            Assert.Equal(MuteWorkspaceTab.FullPreview, app.ActiveWorkspaceTab);

            app.EnqueueKey(GlfwKey.Escape);
            app.StepFrame();
            Assert.Equal(MuteWorkspaceTab.StoryWriting, app.ActiveWorkspaceTab);

            // Switch to Art Studio tab and create a new .mart document
            app.SwitchWorkspaceTab(MuteWorkspaceTab.ArtStudio);
            var artTab = app.ArtStudio.CreateNewArtTab(proj, "assets/sprites/mina_test.mart", 128, 128, transparentBackground: true);
            app.StepFrame();
            app.StepFrame();

            Assert.Equal(MuteWorkspaceTab.ArtStudio, app.ActiveWorkspaceTab);
            Assert.Same(artTab, app.ArtStudio.ActiveTab);

            // Verify Krita keyboard shortcuts in Art Studio:
            // E toggles Eraser
            Assert.False(app.ArtStudio.IsEraserMode);
            app.EnqueueKey(GlfwKey.E);
            app.StepFrame();
            Assert.True(app.ArtStudio.IsEraserMode);
            app.EnqueueKey(GlfwKey.E);
            app.StepFrame();
            Assert.False(app.ArtStudio.IsEraserMode);

            // Shift+X -> Freehand Selection Tool
            app.EnqueueKey(GlfwKey.X, GlfwModifier.Shift);
            app.StepFrame();
            Assert.Equal(MuteArtTool.FreehandSelection, app.ArtStudio.SelectedTool);

            // Shift+S -> Rectangular Selection Tool
            app.EnqueueKey(GlfwKey.S, GlfwModifier.Shift);
            app.StepFrame();
            Assert.Equal(MuteArtTool.RectangularSelection, app.ArtStudio.SelectedTool);

            // Shift+F -> Transform Tool
            app.EnqueueKey(GlfwKey.F, GlfwModifier.Shift);
            app.StepFrame();
            Assert.Equal(MuteArtTool.Transform, app.ArtStudio.SelectedTool);

            // B -> Brush Tool, G -> Reset brush size
            app.ArtStudio.ActiveBrushPreset.Size = 99.0f;
            app.EnqueueKey(GlfwKey.B);
            app.EnqueueKey(GlfwKey.G);
            app.StepFrame();
            Assert.Equal(MuteArtTool.Brush, app.ArtStudio.SelectedTool);
            Assert.Equal(app.ArtStudio.ActiveBrushPreset.DefaultSize, app.ArtStudio.ActiveBrushPreset.Size);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ZoomAtPivot_KeepsCanvasPointUnderCursorStationary()
    {
        float2 viewCenter = new(500.0f, 400.0f);
        float2 pivotScreen = new(620.0f, 310.0f);
        int docW = 256;
        int docH = 256;
        float oldZoom = 1.25f;
        float2 oldPan = new(30.0f, -20.0f);

        // Compute canvas coordinate under pivotScreen BEFORE zoom
        float2 oldCanvasMin = new(
            viewCenter.X - (docW * oldZoom) * 0.5f + oldPan.X,
            viewCenter.Y - (docH * oldZoom) * 0.5f + oldPan.Y);
        float2 expectedCanvasCoord = (pivotScreen - oldCanvasMin) / oldZoom;

        var (newZoom, newPan) = OpenArtTab.CalculateZoomAtPivot(
            oldZoom,
            oldPan,
            viewCenter,
            pivotScreen,
            zoomFactor: 2.0f);

        // Compute canvas coordinate under pivotScreen AFTER zoom
        float2 newCanvasMin = new(
            viewCenter.X - (docW * newZoom) * 0.5f + newPan.X,
            viewCenter.Y - (docH * newZoom) * 0.5f + newPan.Y);
        float2 actualCanvasCoord = (pivotScreen - newCanvasMin) / newZoom;

        Assert.Equal(2.5f, newZoom, 4);
        Assert.Equal(expectedCanvasCoord.X, actualCanvasCoord.X, 3);
        Assert.Equal(expectedCanvasCoord.Y, actualCanvasCoord.Y, 3);
    }

    [Fact]
    public void TransformSelectionHandoffAndAll8Handles_DiscardOldSelectionMaskAndScaleFromEachSideAndCorner()
    {
        var doc = new MuteArtDocument(64, 64, createDefaultLayer: true);
        var tab = new OpenArtTab("test.mart", doc);
        var layer = doc.GetActiveLayer()!;

        // Paint a 10x10 opaque red square at (10, 10)..(19, 19)
        for (int y = 10; y < 20; y++)
        {
            for (int x = 10; x < 20; x++)
            {
                int idx = (y * 64 + x) * 4;
                layer.PixelsRgba[idx] = 255;
                layer.PixelsRgba[idx + 3] = 255;
            }
        }

        // Also paint a stationary blue pixel outside the selection at (2, 2)
        int outsideIdx = (2 * 64 + 2) * 4;
        layer.PixelsRgba[outsideIdx + 2] = 255;
        layer.PixelsRgba[outsideIdx + 3] = 255;

        MuteArtRasterizer.ApplyRectangularSelection(tab.SelectionMask, 64, 64, 10, 10, 19, 19, MuteSelectionCombineMode.Replace);
        tab.RefreshHasActiveSelection();
        Assert.True(tab.HasActiveSelection);

        // Entering transform mode must discard the old selection mask while carrying the selected pixels into TransformSourcePixels
        tab.BeginTransform();
        Assert.True(tab.IsTransforming);
        Assert.False(tab.HasActiveSelection);
        Assert.Equal(new float2(10, 10), tab.TransformDestPos);
        Assert.Equal(new float2(10, 10), tab.TransformDestSize);

        // Verify all 8 resize handles + Move math
        float2 origPos = new(10, 10);
        float2 origSize = new(10, 10);

        OpenArtTab.ApplyTransformHandleDrag(MuteTransformHandle.TopLeft, origPos, origSize, new float2(-4, -3), out var tlPos, out var tlSize);
        Assert.Equal(new float2(6, 7), tlPos);
        Assert.Equal(new float2(14, 13), tlSize);

        OpenArtTab.ApplyTransformHandleDrag(MuteTransformHandle.Top, origPos, origSize, new float2(5, -2), out var tPos, out var tSize);
        Assert.Equal(new float2(10, 8), tPos);
        Assert.Equal(new float2(10, 12), tSize);

        OpenArtTab.ApplyTransformHandleDrag(MuteTransformHandle.TopRight, origPos, origSize, new float2(6, -4), out var trPos, out var trSize);
        Assert.Equal(new float2(10, 6), trPos);
        Assert.Equal(new float2(16, 14), trSize);

        OpenArtTab.ApplyTransformHandleDrag(MuteTransformHandle.Right, origPos, origSize, new float2(8, 5), out var rPos, out var rSize);
        Assert.Equal(new float2(10, 10), rPos);
        Assert.Equal(new float2(18, 10), rSize);

        OpenArtTab.ApplyTransformHandleDrag(MuteTransformHandle.BottomRight, origPos, origSize, new float2(5, 7), out var brPos, out var brSize);
        Assert.Equal(new float2(10, 10), brPos);
        Assert.Equal(new float2(15, 17), brSize);

        OpenArtTab.ApplyTransformHandleDrag(MuteTransformHandle.Bottom, origPos, origSize, new float2(3, 6), out var bPos, out var bSize);
        Assert.Equal(new float2(10, 10), bPos);
        Assert.Equal(new float2(10, 16), bSize);

        OpenArtTab.ApplyTransformHandleDrag(MuteTransformHandle.BottomLeft, origPos, origSize, new float2(-3, 5), out var blPos, out var blSize);
        Assert.Equal(new float2(7, 10), blPos);
        Assert.Equal(new float2(13, 15), blSize);

        OpenArtTab.ApplyTransformHandleDrag(MuteTransformHandle.Left, origPos, origSize, new float2(-5, 4), out var lPos, out var lSize);
        Assert.Equal(new float2(5, 10), lPos);
        Assert.Equal(new float2(15, 10), lSize);

        // Move floating selection to (30, 30) and commit: original (10, 10) area must remain erased while (2, 2) stays intact
        tab.TransformDestPos = new float2(30, 30);
        tab.UpdateTransformPreview(MuteResampleFilter.NearestNeighbor);
        tab.CommitTransform(MuteResampleFilter.NearestNeighbor);

        Assert.Equal(0, layer.PixelsRgba[(12 * 64 + 12) * 4 + 3]);   // Old selection area cleared
        Assert.Equal(255, layer.PixelsRgba[(32 * 64 + 32) * 4]);     // New transformed area painted red
        Assert.Equal(255, layer.PixelsRgba[outsideIdx + 2]);         // Outside stationary pixel preserved
    }

    [Fact]
    public void CopyCutPasteDeleteUndoRedoAndIsolatedLayerThumbnails_WorkOnActiveTabAndLayer()
    {
        using var renderer = new HeadlessMockRenderer();
        var doc = new MuteArtDocument(32, 32, createDefaultLayer: true);
        var tab = new OpenArtTab("clip.mart", doc);
        var layer = doc.GetActiveLayer()!;

        // Paint a 4x4 green block at (4, 4)..(7, 7)
        for (int y = 4; y < 8; y++)
        {
            for (int x = 4; x < 8; x++)
            {
                int idx = (y * 32 + x) * 4;
                layer.PixelsRgba[idx + 1] = 220;
                layer.PixelsRgba[idx + 3] = 255;
            }
        }
        tab.MarkEdited();

        // Isolated layer thumbnail should generate a 28x20 texture for the paint layer
        var thumbTex = tab.GetOrUpdateLayerThumbnail(layer, renderer);
        Assert.Equal(OpenArtTab.LayerThumbWidth, thumbTex.Width);
        Assert.Equal(OpenArtTab.LayerThumbHeight, thumbTex.Height);

        // Select the 4x4 block and Cut (Ctrl+X)
        MuteArtRasterizer.ApplyRectangularSelection(tab.SelectionMask, 32, 32, 4, 4, 7, 7, MuteSelectionCombineMode.Replace);
        tab.RefreshHasActiveSelection();
        Assert.True(tab.CutSelectionToClipboard());
        Assert.Equal(0, layer.PixelsRgba[(5 * 32 + 5) * 4 + 3]); // Erased by Cut

        // Undo (Ctrl+Z) restores the cut pixels, Redo (Ctrl+Y / Y) re-applies the cut
        Assert.True(tab.Undo());
        Assert.Equal(220, doc.GetActiveLayer()!.PixelsRgba[(5 * 32 + 5) * 4 + 1]);
        Assert.True(tab.Redo());
        Assert.Equal(0, doc.GetActiveLayer()!.PixelsRgba[(5 * 32 + 5) * 4 + 3]);

        // Paste (Ctrl+V) enters floating Transform mode with the cut 4x4 block
        Assert.True(tab.PasteFromClipboard(MuteResampleFilter.NearestNeighbor));
        Assert.True(tab.IsTransforming);
        Assert.False(tab.HasActiveSelection);
        Assert.Equal(new float2(4, 4), tab.TransformDestSize);
        tab.CommitTransform(MuteResampleFilter.NearestNeighbor);
        Assert.Equal(220, doc.GetActiveLayer()!.PixelsRgba[(5 * 32 + 5) * 4 + 1]);

        // Select and Delete removes only the selected pixels
        MuteArtRasterizer.ApplyRectangularSelection(tab.SelectionMask, 32, 32, 4, 4, 5, 5, MuteSelectionCombineMode.Replace);
        tab.RefreshHasActiveSelection();
        Assert.True(tab.DeleteSelectionPixels());
        Assert.Equal(0, doc.GetActiveLayer()!.PixelsRgba[(4 * 32 + 4) * 4 + 3]);
        Assert.Equal(220, doc.GetActiveLayer()!.PixelsRgba[(7 * 32 + 7) * 4 + 1]);
    }

    [Fact]
    public void BrushPressure_StationaryAndMicroMovementWithIncreasingPressure_ImmediatelyExpandsDabSizeWithoutRequiringDistanceTravel()
    {
        var presets = MuteBrushPreset.CreateDefaultPresets();
        var pixelPressureBrush = presets.First(p => p.Kind == MuteBrushKind.PixelPressure);
        pixelPressureBrush.Size = 20.0f;

        byte[] layer = new byte[64 * 64 * 4];
        float2 pos = new(32.0f, 32.0f);

        // Initial touch at very light pressure (0.10f -> diameter = 2px, radius = 1px)
        MuteArtRasterizer.StampBrushDab(layer, 64, 64, pos.X, pos.Y, pixelPressureBrush, 0.10f, 255, 50, 50, isEraser: false);
        // Pixel at (32 + 7, 32) is 7px away from center -> must be untouched at 0.10f pressure
        Assert.Equal(0, layer[(32 * 64 + 39) * 4 + 3]);

        // Now press harder (pressure = 0.90f -> diameter = 18px, radius = 9px) at the EXACT SAME position (dist = 0)
        MuteArtRasterizer.StrokeSegment(
            layer,
            64,
            64,
            pos,
            pressure0: 0.10f,
            pos,
            pressure1: 0.90f,
            carryDistance: 0.0f,
            pixelPressureBrush,
            255,
            50,
            50,
            isEraser: false);

        // Without moving the cursor at all, pixel at (39, 32) (7px from center) is now painted!
        Assert.Equal(255, layer[(32 * 64 + 39) * 4]);
        Assert.Equal(255, layer[(32 * 64 + 39) * 4 + 3]);

        // Also test micro-movement (< stepDist, e.g. 0.25px) while pressing even harder (1.0f -> diameter = 20px, radius = 10px)
        byte[] layer2 = new byte[64 * 64 * 4];
        MuteArtRasterizer.StampBrushDab(layer2, 64, 64, pos.X, pos.Y, pixelPressureBrush, 0.10f, 50, 200, 255, isEraser: false);
        Assert.Equal(0, layer2[(32 * 64 + 40) * 4 + 3]); // 8px from center is initially empty

        MuteArtRasterizer.StrokeSegment(
            layer2,
            64,
            64,
            pos,
            pressure0: 0.10f,
            pos + new float2(0.25f, 0.0f),
            pressure1: 1.0f,
            carryDistance: 0.0f,
            pixelPressureBrush,
            50,
            200,
            255,
            isEraser: false);

        // Even though 0.25px is much smaller than stepDist (~2px), increasing pressure immediately stamps the full-size dab!
        Assert.Equal(255, layer2[(32 * 64 + 40) * 4 + 3]);
    }

    [Fact]
    public void FloatingTransform_LayerSwitchBeforeDeleteOrCancel_NeverCorruptsNewlySelectedLayer()
    {
        var doc = new MuteArtDocument(32, 32, createDefaultLayer: true);
        var tab = new OpenArtTab("transform_switch.mart", doc);
        var layer1 = doc.GetActiveLayer()!;
        layer1.Name = "Layer 1 (Red)";

        // Paint a 4x4 red block at (4, 4)..(7, 7) on Layer 1
        for (int y = 4; y < 8; y++)
        {
            for (int x = 4; x < 8; x++)
            {
                int idx = (y * 32 + x) * 4;
                layer1.PixelsRgba[idx] = 250;
                layer1.PixelsRgba[idx + 3] = 255;
            }
        }

        // Create Layer 2 and paint a 4x4 green block at (4, 4)..(7, 7) on Layer 2
        var layer2 = doc.AddNewLayer("Layer 2 (Green)");
        for (int y = 4; y < 8; y++)
        {
            for (int x = 4; x < 8; x++)
            {
                int idx = (y * 32 + x) * 4;
                layer2.PixelsRgba[idx + 1] = 200;
                layer2.PixelsRgba[idx + 3] = 255;
            }
        }

        // Select Layer 1, select (4, 4)..(7, 7), and start floating Transform
        doc.ActiveLayerId = layer1.Id;
        MuteArtRasterizer.ApplyRectangularSelection(tab.SelectionMask, 32, 32, 4, 4, 7, 7, MuteSelectionCombineMode.Replace);
        tab.RefreshHasActiveSelection();
        tab.BeginTransform();
        Assert.True(tab.IsTransforming);
        Assert.Equal(layer1.Id, tab.TransformLayerId);

        // User switches ActiveLayerId to Layer 2 while Transform is active, then presses Delete
        doc.ActiveLayerId = layer2.Id;
        Assert.True(tab.DeleteSelectionPixels());
        Assert.False(tab.IsTransforming);

        // Layer 2's green pixels must be 100% untouched!
        int testIdx = (5 * 32 + 5) * 4;
        Assert.Equal(0, layer2.PixelsRgba[testIdx]);
        Assert.Equal(200, layer2.PixelsRgba[testIdx + 1]);
        Assert.Equal(255, layer2.PixelsRgba[testIdx + 3]);

        // Layer 1's transformed selection region was deleted
        Assert.Equal(0, layer1.PixelsRgba[testIdx + 3]);

        // Undo restores Layer 1's original red pixels while keeping Layer 2's green pixels intact
        Assert.True(tab.Undo());
        var restoredL1 = doc.GetLayerById(layer1.Id)!;
        var restoredL2 = doc.GetLayerById(layer2.Id)!;
        Assert.Equal(250, restoredL1.PixelsRgba[testIdx]);
        Assert.Equal(200, restoredL2.PixelsRgba[testIdx + 1]);
    }

    [Fact]
    public void LayerHierarchy_AddLayerUnderSelectedGroupAndDeleteGroupReparenting_PreserveHierarchyInvariants()
    {
        var doc = new MuteArtDocument(16, 16, createDefaultLayer: true);
        var rootGroup = doc.AddNewGroup("Root Group");
        Assert.Equal(rootGroup.Id, doc.ActiveLayerId);
        Assert.Equal(-1, rootGroup.ParentGroupId);

        // Adding a sub-group while rootGroup is selected nests it inside rootGroup
        var subGroup = doc.AddNewGroup("Sub Group");
        Assert.Equal(rootGroup.Id, subGroup.ParentGroupId);

        // Adding a paint layer while subGroup is selected nests it inside subGroup
        var childLayer = doc.AddNewLayer("Child Paint Layer");
        Assert.Equal(subGroup.Id, childLayer.ParentGroupId);

        // Deleting subGroup reparents childLayer up to rootGroup without deleting childLayer
        Assert.True(doc.DeleteLayer(subGroup.Id));
        Assert.Null(doc.GetLayerById(subGroup.Id));
        Assert.Equal(rootGroup.Id, childLayer.ParentGroupId);
    }

    [Fact]
    public void MergeLayerDown_WithMultiplyBlendModeAndAlphaInheritance_MatchesCompositorOutput()
    {
        var doc = new MuteArtDocument(16, 16, createDefaultLayer: true);
        var baseLayer = doc.GetActiveLayer()!;

        // Paint (4, 4) opaque white-ish (200, 200, 200, 255) on baseLayer, leave (10, 10) transparent
        int insideIdx = (4 * 16 + 4) * 4;
        int outsideIdx = (10 * 16 + 10) * 4;
        baseLayer.PixelsRgba[insideIdx] = 200;
        baseLayer.PixelsRgba[insideIdx + 1] = 200;
        baseLayer.PixelsRgba[insideIdx + 2] = 200;
        baseLayer.PixelsRgba[insideIdx + 3] = 255;

        var topLayer = doc.AddNewLayer("Top Multiply Clipped");
        topLayer.BlendMode = MuteArtBlendMode.Multiply;
        topLayer.Opacity = 0.75f;
        topLayer.InheritAlpha = true;

        // Paint (100, 150, 200, 255) at both (4, 4) and (10, 10)
        foreach (int idx in new[] { insideIdx, outsideIdx })
        {
            topLayer.PixelsRgba[idx] = 100;
            topLayer.PixelsRgba[idx + 1] = 150;
            topLayer.PixelsRgba[idx + 2] = 200;
            topLayer.PixelsRgba[idx + 3] = 255;
        }

        byte[] preMergeComposite = MuteArtCompositor.Composite(doc);

        Assert.True(doc.MergeLayerDown(topLayer.Id));
        Assert.Single(doc.Layers);

        byte[] postMergeComposite = MuteArtCompositor.Composite(doc);
        Assert.Equal(preMergeComposite[insideIdx], postMergeComposite[insideIdx]);
        Assert.Equal(preMergeComposite[insideIdx + 1], postMergeComposite[insideIdx + 1]);
        Assert.Equal(preMergeComposite[insideIdx + 2], postMergeComposite[insideIdx + 2]);
        Assert.Equal(255, postMergeComposite[insideIdx + 3]);
        Assert.Equal(0, postMergeComposite[outsideIdx + 3]);
    }

    [Fact]
    public void FreehandPolygonLasso_ConcavePolygonAndCombineModes_SelectAndMaskAccurately()
    {
        byte[] mask = new byte[32 * 32];

        // Concave U-shaped polygon spanning X=4..20, Y=4..20 with an empty interior notch at X=8..16, Y=4..14
        List<float2> uPolygon =
        [
            new float2(4, 4),
            new float2(8, 4),
            new float2(8, 14),
            new float2(16, 14),
            new float2(16, 4),
            new float2(20, 4),
            new float2(20, 20),
            new float2(4, 20)
        ];

        MuteArtRasterizer.ApplyFreehandPolygonSelection(mask, 32, 32, uPolygon, MuteSelectionCombineMode.Replace);

        // Left arm (6, 8) and bottom base (12, 17) are inside the U-shape
        Assert.Equal(255, mask[8 * 32 + 6]);
        Assert.Equal(255, mask[17 * 32 + 12]);
        // Concave notch (12, 8) is outside the U-shape
        Assert.Equal(0, mask[8 * 32 + 12]);

        // Subtract a box covering the bottom base (10..14, 15..19)
        List<float2> subBox =
        [
            new float2(10, 15),
            new float2(15, 15),
            new float2(15, 19),
            new float2(10, 19)
        ];
        MuteArtRasterizer.ApplyFreehandPolygonSelection(mask, 32, 32, subBox, MuteSelectionCombineMode.Subtract);
        Assert.Equal(0, mask[17 * 32 + 12]);   // Subtracted
        Assert.Equal(255, mask[8 * 32 + 6]);   // Left arm remains selected

        // Intersect with a box around the left arm (4..9, 4..12)
        List<float2> intersectBox =
        [
            new float2(4, 4),
            new float2(9, 4),
            new float2(9, 12),
            new float2(4, 12)
        ];
        MuteArtRasterizer.ApplyFreehandPolygonSelection(mask, 32, 32, intersectBox, MuteSelectionCombineMode.Intersect);
        Assert.Equal(255, mask[8 * 32 + 6]);   // Inside intersection
        Assert.Equal(0, mask[17 * 32 + 6]);    // Outside intersection box (cleared)
    }

    [Fact]
    public void CompositeRegionInto_MatchesFullCompositeAcrossGroupsBlendModesAndClippingMasks()
    {
        // Use 256x256 (65,536 pixels) so both the parallel row-strip path and sub-region paths are exercised
        const int w = 256;
        const int h = 256;
        var doc = new MuteArtDocument(w, h, createDefaultLayer: true, initialFillColor: new MuteArtDocument.byte4(40, 60, 90, 255));
        var baseLayer = doc.GetActiveLayer()!;

        // Punch a transparent hole in baseLayer to verify InheritAlpha clipping behavior
        for (int y = 20; y < 80; y++)
        {
            for (int x = 20; x < 80; x++)
            {
                int idx = (y * w + x) * 4;
                baseLayer.PixelsRgba[idx] = 0;
                baseLayer.PixelsRgba[idx + 1] = 0;
                baseLayer.PixelsRgba[idx + 2] = 0;
                baseLayer.PixelsRgba[idx + 3] = 0;
            }
        }

        var multiplyClipped = doc.AddNewLayer("Multiply Clipped");
        multiplyClipped.BlendMode = MuteArtBlendMode.Multiply;
        multiplyClipped.Opacity = 0.8f;
        multiplyClipped.InheritAlpha = true;
        MuteArtRasterizer.DrawRectangleShape(
            multiplyClipped.PixelsRgba,
            w,
            h,
            new float2(10, 10),
            new float2(150, 150),
            MuteShapeDrawMode.FillOnly,
            1.0f,
            180,
            90,
            220,
            1.0f,
            isEraser: false);

        var group = doc.AddNewGroup("FX Group");
        group.BlendMode = MuteArtBlendMode.Screen;
        group.Opacity = 0.7f;

        var groupChild1 = doc.AddNewLayer("Overlay Base", parentGroupId: group.Id);
        groupChild1.BlendMode = MuteArtBlendMode.Overlay;
        MuteArtRasterizer.DrawEllipseShape(
            groupChild1.PixelsRgba,
            w,
            h,
            new float2(50, 50),
            new float2(220, 220),
            MuteShapeDrawMode.FillOnly,
            2.0f,
            230,
            160,
            50,
            0.9f,
            isEraser: false);

        var groupChild2 = doc.AddNewLayer("Additive Rim", parentGroupId: group.Id);
        groupChild2.BlendMode = MuteArtBlendMode.Add;
        groupChild2.InheritAlpha = true;
        MuteArtRasterizer.DrawRectangleShape(
            groupChild2.PixelsRgba,
            w,
            h,
            new float2(30, 90),
            new float2(240, 180),
            MuteShapeDrawMode.FillOnly,
            1.0f,
            60,
            140,
            255,
            0.65f,
            isEraser: false);

        // Full reference composite (exercises parallel threshold at 256x256)
        byte[] expectedFull = MuteArtCompositor.Composite(doc);

        // Tile across non-uniform dirty sub-rectangles and verify exact byte-for-byte identity
        byte[] tiled = new byte[w * h * 4];
        Array.Fill(tiled, (byte)0xAA); // Sentinel garbage to verify every pixel in each region is cleanly written

        int[] xSplits = [0, 37, 113, 199, w];
        int[] ySplits = [0, 29, 128, 211, h];
        for (int yi = 0; yi < ySplits.Length - 1; yi++)
        {
            for (int xi = 0; xi < xSplits.Length - 1; xi++)
            {
                var region = new MuteArtIntRect(
                    xSplits[xi],
                    ySplits[yi],
                    xSplits[xi + 1] - xSplits[xi],
                    ySplits[yi + 1] - ySplits[yi]);
                MuteArtCompositor.CompositeRegionInto(doc, tiled, region);
            }
        }

        Assert.Equal(expectedFull, tiled);
    }

    [Fact]
    public void OpenArtTab_CopyOnWriteUndoRedo_SharesUnmodifiedLayerBuffersAndIsolatesEdits()
    {
        var doc = new MuteArtDocument(64, 64, createDefaultLayer: true, initialFillColor: new MuteArtDocument.byte4(10, 20, 30, 255));
        var layer1 = doc.GetActiveLayer()!;
        var layer2 = doc.AddNewLayer("Ink Layer");
        byte[] originalLayer1Buffer = layer1.PixelsRgba;
        byte[] originalLayer2Buffer = layer2.PixelsRgba;

        var tab = new OpenArtTab(Path.Combine(Path.GetTempPath(), "cow_test.mart"), doc);

        // Record COW snapshot targeting ONLY layer2 -> layer1's pixel buffer must remain zero-copy shared!
        tab.RecordUndoSnapshotForLayer(layer2.Id);
        Assert.Same(originalLayer1Buffer, doc.GetLayerById(layer1.Id)!.PixelsRgba);
        Assert.NotSame(originalLayer2Buffer, layer2.PixelsRgba);

        // Paint on layer2 without corrupting the undo snapshot's originalLayer2Buffer
        int pIdx = (16 * 64 + 16) * 4;
        layer2.PixelsRgba[pIdx] = 255;
        layer2.PixelsRgba[pIdx + 1] = 40;
        layer2.PixelsRgba[pIdx + 2] = 80;
        layer2.PixelsRgba[pIdx + 3] = 255;
        Assert.Equal(0, originalLayer2Buffer[pIdx + 3]);

        // Structural snapshot (e.g., adding a 3rd layer) shares both existing buffers zero-copy
        byte[] paintedLayer2Buffer = layer2.PixelsRgba;
        tab.RecordUndoSnapshotStructural();
        var layer3 = doc.AddNewLayer("Highlight Layer");
        Assert.Same(originalLayer1Buffer, doc.GetLayerById(layer1.Id)!.PixelsRgba);
        Assert.Same(paintedLayer2Buffer, doc.GetLayerById(layer2.Id)!.PixelsRgba);
        Assert.Equal(3, doc.Layers.Count);

        // Undo structural add -> back to 2 layers with painted layer2
        Assert.True(tab.Undo());
        Assert.Equal(2, doc.Layers.Count);
        Assert.Equal(255, doc.GetLayerById(layer2.Id)!.PixelsRgba[pIdx]);

        // Undo paint on layer2 -> back to transparent layer2 and intact layer1
        Assert.True(tab.Undo());
        Assert.Equal(0, doc.GetLayerById(layer2.Id)!.PixelsRgba[pIdx + 3]);
        Assert.Equal(10, doc.GetLayerById(layer1.Id)!.PixelsRgba[0]);

        // Redo both steps -> restores painted layer2 and layer3
        Assert.True(tab.Redo());
        Assert.Equal(255, doc.GetLayerById(layer2.Id)!.PixelsRgba[pIdx]);
        Assert.True(tab.Redo());
        Assert.Equal(3, doc.Layers.Count);
        Assert.NotNull(doc.GetLayerById(layer3.Id));
    }

    [Fact]
    public void DirtyRegionTrackingAndSelectiveSaveInvalidation_UploadsOnlyTouchedSubRectAndPreservesIconCache()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_art_dirty_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.LoadOrCreate(tempDir);
            using var renderer = new HeadlessMockRenderer();
            var panel = new ArtStudioPanel();
            var tab = panel.CreateNewArtTab(proj, "assets/sprites/dirty_test.mart", 256, 256, transparentBackground: true, saveImmediately: false);

            // Initial state consumes full 256x256 rect
            tab.RecompositeIfNeeded();
            var initialUpload = tab.ConsumePendingGpuUploadRect();
            Assert.Equal(new MuteArtIntRect(0, 0, 256, 256), initialUpload);

            // Stamp a small 6px brush dab at (100, 120) -> dirty rect must tightly bound the dab, not 256x256
            var layer = tab.Document.GetActiveLayer()!;
            var preset = new MuteBrushPreset { Name = "Small Hard", Kind = MuteBrushKind.HardRound, Size = 6.0f };
            var dabBounds = MuteArtRasterizer.StampBrushDabWithBounds(
                layer.PixelsRgba,
                256,
                256,
                100.5f,
                120.5f,
                preset,
                1.0f,
                255,
                128,
                64,
                isEraser: false);

            Assert.False(dabBounds.IsEmpty);
            Assert.True(dabBounds.Width <= 10 && dabBounds.Height <= 10);

            tab.MarkEditedRegion(dabBounds, layer.Id, dirtyThumbnail: false);
            tab.RecompositeIfNeeded();
            var partialUpload = tab.ConsumePendingGpuUploadRect();
            Assert.Equal(dabBounds, partialUpload);

            // Render Art Studio viewport and verify HeadlessMockRenderer uploads cleanly, then SaveArtTab selectively invalidates
            tab.CachedCanvasTexture = new MuteGpuTexture(new ImTextureRef { _TexID = new ImTextureID(3) }, 256, 256, DateTime.UtcNow);
            tab.MarkEditedRegion(dabBounds, layer.Id, dirtyThumbnail: false);

            using var tablet = new MuteTabletInputService(window: null);
            var settings = MuteStudioSettings.Load(tempDir);
            renderer.RenderFrame(() =>
            {
                panel.DrawCenterAndRightColumns(
                    0, 0, 900, 900, 320, 720, 240, 240, 240,
                    1.0,
                    proj,
                    renderer,
                    tablet,
                    settings,
                    "assets/sprites",
                    _ => (false, default),
                    () => { },
                    _ => { });
            });

            Assert.Equal(new int4(dabBounds.X, dabBounds.Y, dabBounds.Width, dabBounds.Height), renderer.LastDynamicUploadRegionByKey[tab.DynamicTextureKey]);

            // A second mid-stroke dab (dirtyThumbnail: false) uploads ONLY the canvas dirty rect and skips thumbnail re-upload
            int uploadsBeforeSecondDab = renderer.DynamicRegionUploadCount;
            var secondDab = MuteArtRasterizer.StampBrushDabWithBounds(
                layer.PixelsRgba, 256, 256, 140.5f, 150.5f, preset, 1.0f, 255, 128, 64, isEraser: false);
            tab.MarkEditedRegion(secondDab, layer.Id, dirtyThumbnail: false);

            renderer.RenderFrame(() =>
            {
                panel.DrawCenterAndRightColumns(
                    0, 0, 900, 900, 320, 720, 240, 240, 240,
                    1.016,
                    proj,
                    renderer,
                    tablet,
                    settings,
                    "assets/sprites",
                    _ => (false, default),
                    () => { },
                    _ => { });
            });

            Assert.Equal(uploadsBeforeSecondDab + 1, renderer.DynamicRegionUploadCount);
            Assert.Equal(new int4(secondDab.X, secondDab.Y, secondDab.Width, secondDab.Height), renderer.LastDynamicUploadRegion);

            bool saved = panel.SaveArtTab(tab, proj, renderer, () => { }, _ => { });
            Assert.True(saved);
            Assert.Equal(1, renderer.InvalidatedTextureCount);
            Assert.Equal(0, renderer.ClearedTextureCacheCount);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void StrokeQuadraticCurveAndDtNormalizedStabilizer_ProduceContinuousLowLatencyStrokes()
    {
        // 1. Verify Basic smoothing converges rapidly with minimal lag while filtering micro-jitter
        var settings = new MuteBrushStabilizerSettings { Mode = MuteBrushSmoothingMode.Basic };
        var state = new MuteStrokeStabilizerState();
        state.Reset(new float2(10.0f, 10.0f), 1.0f, 0.0);

        var (basicStep, _) = state.Step(new float2(30.0f, 10.0f), 1.0f, 1.0 / 60.0, 1.0f, settings);
        // At 60Hz (~16.7ms) with tau=4.5ms, alpha ~ 0.975 -> Basic tracks >90% of the step on the very same frame
        Assert.True(basicStep.X > 28.0f);

        // 2. Verify Stabilizer mode is dt-normalized: ten 1ms sub-frame steps match the ballistics of one 10ms step closely
        var stabSettings = new MuteBrushStabilizerSettings
        {
            Mode = MuteBrushSmoothingMode.Stabilizer,
            DistanceMinSpeed = 20.0f,
            DistanceMaxSpeed = 60.0f
        };

        var subFrameState = new MuteStrokeStabilizerState();
        subFrameState.Reset(new float2(0.0f, 0.0f), 0.2f, 0.0);
        float2 subPos = default;
        for (int i = 1; i <= 10; i++)
        {
            (subPos, _) = subFrameState.Step(new float2(50.0f, 0.0f), 1.0f, i * 0.001, 1.0f, stabSettings);
        }
        // Should smoothly advance without jumping all the way to 50px in just 10ms
        Assert.InRange(subPos.X, 2.0f, 42.0f);

        // 3. Verify StrokeQuadraticCurveWithBounds paints along the curved arc near the control point midpoint
        byte[] rgba = new byte[64 * 64 * 4];
        var preset = new MuteBrushPreset { Name = "Curve Ink", Kind = MuteBrushKind.Pixel, Size = 3.0f, SpacingRatio = 0.1f };
        MuteArtRasterizer.StrokeQuadraticCurveWithBounds(
            rgba,
            64,
            64,
            new float2(8.0f, 32.0f),
            1.0f,
            new float2(32.0f, 4.0f),
            1.0f,
            new float2(56.0f, 32.0f),
            1.0f,
            0.0f,
            preset,
            255,
            0,
            0,
            isEraser: false,
            out var curveBounds);

        Assert.False(curveBounds.IsEmpty);
        // At t=0.5 on quadratic Bezier: B(0.5) = 0.25*(8,32) + 0.5*(32,4) + 0.25*(56,32) = (32, 18)
        int apexIdx = (18 * 64 + 32) * 4;
        int chordMidIdx = (32 * 64 + 32) * 4;
        Assert.Equal(255, rgba[apexIdx + 3]);     // Painted through curved apex
        Assert.Equal(0, rgba[chordMidIdx + 3]);   // Straight chord midpoint was bypassed!
    }

    [Fact]
    public void ScanlineFloodFillAndSeparableLanczosResample_HandleComplexRegionsAccurately()
    {
        // 1. Scanline FloodFill around an enclosed island barrier
        const int w = 48;
        const int h = 48;
        byte[] rgba = new byte[w * h * 4];

        // Draw a hollow closed border from (12,12) to (36,36)
        MuteArtRasterizer.DrawRectangleShape(
            rgba,
            w,
            h,
            new float2(12, 12),
            new float2(36, 36),
            MuteShapeDrawMode.StrokeOnly,
            2.0f,
            255,
            255,
            255,
            1.0f,
            isEraser: false);

        // Flood fill the exterior starting at (2, 2)
        var fillBounds = MuteArtRasterizer.FloodFillWithBounds(
            rgba,
            rgba,
            w,
            h,
            2,
            2,
            40,
            180,
            90,
            1.0f,
            tolerance: 5,
            isEraser: false);

        Assert.Equal(new MuteArtIntRect(0, 0, w, h), fillBounds);
        Assert.Equal(180, rgba[(2 * w + 2) * 4 + 1]);     // Exterior filled
        Assert.Equal(0, rgba[(24 * w + 24) * 4 + 3]);     // Interior of closed box untouched!

        // 2. Separable Lanczos3 & Bilinear resampling preserve opaque solid color and flip symmetry
        byte[] src = new byte[16 * 16 * 4];
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                int idx = (y * 16 + x) * 4;
                src[idx] = (byte)(x < 8 ? 220 : 30);
                src[idx + 1] = 110;
                src[idx + 2] = 60;
                src[idx + 3] = 255;
            }
        }

        byte[] flippedIdentity = MuteArtRasterizer.ResampleRgba(src, 16, 16, 16, 16, MuteResampleFilter.Lanczos3, flipHorizontal: true);
        Assert.Equal(30, flippedIdentity[0]);
        Assert.Equal(220, flippedIdentity[(0 * 16 + 15) * 4]);

        byte[] upscaledLanczos = MuteArtRasterizer.ResampleRgba(src, 16, 16, 32, 32, MuteResampleFilter.Lanczos3);
        Assert.Equal(220, upscaledLanczos[(16 * 32 + 2) * 4]);
        Assert.Equal(30, upscaledLanczos[(16 * 32 + 29) * 4]);
        Assert.Equal(255, upscaledLanczos[(16 * 32 + 16) * 4 + 3]);
    }

    [Fact]
    public void ShapeShiftSnappingTransformAspectLockAndBracketShortcuts_BehaveDeterministically()
    {
        // 1. Shift-Line snaps to 45-degree increments while preserving length
        float2 snappedDiag = ArtStudioPanel.SnapShapeDragEndpoint(
            MuteArtTool.Line,
            new float2(10, 10),
            new float2(30, 27),
            shiftHeld: true);
        float dx = snappedDiag.X - 10.0f;
        float dy = snappedDiag.Y - 10.0f;
        Assert.True(MathF.Abs(dx - dy) < 0.01f);

        // 2. Shift-Circle / Rectangle locks 1:1 aspect ratio preserving quadrant sign
        float2 snappedSquare = ArtStudioPanel.SnapShapeDragEndpoint(
            MuteArtTool.Circle,
            new float2(50, 50),
            new float2(20, 62),
            shiftHeld: true);
        Assert.Equal(new float2(20, 80), snappedSquare);

        // 3. Transform corner handle with preserveAspectRatio keeps original 2:1 aspect ratio
        OpenArtTab.ApplyTransformHandleDrag(
            MuteTransformHandle.BottomRight,
            origPos: new float2(10, 10),
            origSize: new float2(100, 50),
            canvasDelta: new float2(40, 5),
            out var lockedPos,
            out var lockedSize,
            preserveAspectRatio: true);
        Assert.Equal(new float2(10, 10), lockedPos);
        Assert.True(MathF.Abs((lockedSize.X / lockedSize.Y) - 2.0f) < 0.001f);

        // 4. Cached selection bounds + InvertSelection
        var doc = new MuteArtDocument(32, 32, createDefaultLayer: true);
        var tab = new OpenArtTab(Path.Combine(Path.GetTempPath(), "sel_bounds.mart"), doc);
        MuteArtRasterizer.ApplyRectangularSelection(tab.SelectionMask, 32, 32, 5, 7, 14, 18, MuteSelectionCombineMode.Replace);
        tab.RefreshHasActiveSelection();
        Assert.True(tab.TryGetSelectionBounds(out int sx, out int sy, out int sw, out int sh));
        Assert.Equal((5, 7, 10, 12), (sx, sy, sw, sh));

        tab.InvertSelection();
        Assert.True(tab.TryGetSelectionBounds(out int ix, out int iy, out int iw, out int ih));
        Assert.Equal((0, 0, 32, 32), (ix, iy, iw, ih));

        // 5. '[' and ']' keyboard shortcuts step brush size and shape stroke width
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_bracket_keys_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var proj = MuteProject.LoadOrCreate(tempDir);
            using var renderer = new HeadlessMockRenderer();
            var panel = new ArtStudioPanel();
            panel.SelectedTool = MuteArtTool.Brush;
            panel.ActiveBrushPreset.Size = 16.0f;

            panel.ProcessKey(GlfwKey.RightBracket, 0, proj, renderer, () => { }, _ => { });
            Assert.Equal(18.0f, panel.ActiveBrushPreset.Size);
            panel.ProcessKey(GlfwKey.LeftBracket, 0, proj, renderer, () => { }, _ => { });
            Assert.Equal(16.0f, panel.ActiveBrushPreset.Size);

            panel.SelectedTool = MuteArtTool.Line;
            panel.ShapeStrokeThickness = 4.0f;
            panel.ProcessKey(GlfwKey.RightBracket, 0, proj, renderer, () => { }, _ => { });
            Assert.Equal(5.0f, panel.ShapeStrokeThickness);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void HeadlessUi_ArtStudioShortcutsAndFullPreview_NeverLeakTypedCharactersOrCommandsIntoStoryWritingEditor()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_shortcut_leak_" + Guid.NewGuid().ToString("N")[..8]);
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
            using var renderer = new HeadlessMockRenderer();
            using var app = new MuteStudioApp(
                window: null,
                renderer: renderer,
                audio: audio,
                initialProject: proj,
                enableNativeDialogs: false,
                settings: settings);

            app.StepFrame();
            app.StepFrame();

            app.FocusScriptEditor();
            Assert.True(app.EditorHasFocus);
            var scriptTab = app.ActiveTab!;
            string originalScriptText = scriptTab.GetFullText();
            int originalRevision = scriptTab.Revision;

            // Switch to Art Studio while EditorHasFocus was true
            app.SwitchWorkspaceTab(MuteWorkspaceTab.ArtStudio);
            Assert.False(app.EditorHasFocus);

            app.ArtStudio.CreateNewArtTab(proj, "assets/sprites/leak_guard.mart", 64, 64, transparentBackground: true);
            app.StepFrame();

            // Simulate exact GLFW sequence: every key press emits both OnWindowKey and OnWindowChar!
            (GlfwKey Key, GlfwModifier Mods, char Ch)[] artShortcutStream =
            [
                (GlfwKey.E, 0, 'e'),
                (GlfwKey.RightBracket, 0, ']'),
                (GlfwKey.LeftBracket, 0, '['),
                (GlfwKey.X, GlfwModifier.Shift, 'X'),
                (GlfwKey.S, GlfwModifier.Shift, 'S'),
                (GlfwKey.F, GlfwModifier.Shift, 'F'),
                (GlfwKey.L, 0, 'l'),
                (GlfwKey.U, 0, 'u'),
                (GlfwKey.O, 0, 'o'),
                (GlfwKey.F, 0, 'f'),
                (GlfwKey.I, 0, 'i'),
                (GlfwKey.H, 0, 'h'),
                (GlfwKey.Z, 0, 'z'),
                (GlfwKey.B, 0, 'b'),
                (GlfwKey.G, 0, 'g')
            ];

            foreach (var (key, mods, ch) in artShortcutStream)
            {
                app.EnqueueKey(key, mods);
                app.EnqueueChar(ch);
                app.StepFrame();
            }

            // Also verify FullPreview tab blocks stray key & char events from leaking into StoryWriting
            app.SwitchWorkspaceTab(MuteWorkspaceTab.FullPreview);
            app.EnqueueKey(GlfwKey.B);
            app.EnqueueChar('b');
            app.EnqueueKey(GlfwKey.Backspace);
            app.StepFrame();

            // Return to Story Writing and assert zero characters or edits leaked into the .mscript document
            app.SwitchWorkspaceTab(MuteWorkspaceTab.StoryWriting);
            app.StepFrame();

            Assert.Equal(originalScriptText, scriptTab.GetFullText());
            Assert.Equal(originalRevision, scriptTab.Revision);
            Assert.False(scriptTab.IsDirty);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AudioLoopPreservation_SavingMartAddingFilesOrRefreshingAssets_NeverResetsActiveBgmOrAuditionLoops()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_audio_preserve_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.LoadOrCreate(tempDir);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(proj);
            proj.RefreshAssetRegistry();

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

            app.StepFrame();
            app.StepFrame();

            // Starter script already sets *bgm.rain_loop* on its opening beat!
            string bgmAssetKey = "rain_loop";
            string bgmFullPath = proj.ResolvedAssetPaths[$"bgm.{bgmAssetKey}"];

            var scriptTab = app.ActiveTab!;
            scriptTab.CursorLine = 8;
            app.EnqueueKey(GlfwKey.Down);
            app.StepFrame();

            Assert.True(audio.IsBgmPlaying);
            Assert.Equal(bgmAssetKey, audio.CurrentBgmKey);
            int bgmSwitchCountAfterStart = audio.BgmSwitchCount;
            int clearedTexBefore = renderer.ClearedTextureCacheCount;

            // 1. Create and save a .mart file -> Stage BGM loop must NOT reset, texture cache must prune selectively
            app.SwitchWorkspaceTab(MuteWorkspaceTab.ArtStudio);
            var artTab = app.ArtStudio.CreateNewArtTab(proj, "assets/sprites/bgm_safe.mart", 32, 32, transparentBackground: true);
            artTab.Document.GetActiveLayer()!.PixelsRgba[0] = 255;
            artTab.Document.GetActiveLayer()!.PixelsRgba[3] = 255;
            artTab.MarkEdited();
            Assert.True(app.ArtStudio.SaveArtTab(
                artTab,
                proj,
                renderer,
                () => app.SimulateFilesDropped([]),
                _ => { }));

            // Also trigger full project save + external file drop into assets/sprites
            string externalPng = Path.Combine(Path.GetTempPath(), "drop_test_" + Guid.NewGuid().ToString("N")[..6] + ".txt");
            File.WriteAllText(externalPng, "note");
            try
            {
                app.SelectedDirectoryRelative = "assets/sprites";
                Assert.Equal(1, app.SimulateFilesDropped([externalPng]));
                app.SaveActiveProject();
            }
            finally
            {
                if (File.Exists(externalPng))
                    File.Delete(externalPng);
            }

            Assert.True(audio.IsBgmPlaying);
            Assert.Equal(bgmSwitchCountAfterStart, audio.BgmSwitchCount);
            Assert.Equal(clearedTexBefore, renderer.ClearedTextureCacheCount);
            Assert.True(renderer.PrunedTextureCacheCount > 0);

            // 2. Start a looping File Inspector / Directory audio audition -> saving .mart / project must NOT kill or reset audition
            audio.AuditionLoop = true;
            audio.PlayAudition(bgmFullPath);
            Assert.True(audio.IsAuditionActivelyPlaying);
            int auditionPlayCount = audio.AuditionPlayCount;

            artTab.MarkEdited();
            app.SaveActiveProject();

            Assert.True(audio.IsAuditionActivelyPlaying);
            Assert.Equal(auditionPlayCount, audio.AuditionPlayCount);

            // 3. Modifying the auditioned / BGM file on disk MUST properly invalidate & stop stale playback on prune
            File.AppendAllBytes(bgmFullPath, [0, 0, 0, 0]);
            audio.PruneStaleCache(proj);
            Assert.False(audio.IsAuditioning);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void CropToSelectionOrTransform_CtrlShiftX_CropsAllLayersAnchorsCameraAndSupportsCowUndoRedo()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_crop_canvas_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var proj = MuteProject.LoadOrCreate(tempDir);
            using var renderer = new HeadlessMockRenderer();
            var panel = new ArtStudioPanel();
            var tab = panel.CreateNewArtTab(proj, "assets/bg/crop_test.mart", 64, 48, transparentBackground: false, saveImmediately: false);

            var baseLayer = tab.Document.GetActiveLayer()!;
            var inkLayer = tab.Document.AddNewLayer("Foreground Ink");

            // Paint unique marker at (20, 18) on both layers (inside crop rect 16..39, 12..31)
            int preCropIdx = (18 * 64 + 20) * 4;
            baseLayer.PixelsRgba[preCropIdx] = 42;
            baseLayer.PixelsRgba[preCropIdx + 1] = 84;
            baseLayer.PixelsRgba[preCropIdx + 2] = 126;
            baseLayer.PixelsRgba[preCropIdx + 3] = 255;

            inkLayer.PixelsRgba[preCropIdx] = 210;
            inkLayer.PixelsRgba[preCropIdx + 1] = 110;
            inkLayer.PixelsRgba[preCropIdx + 2] = 55;
            inkLayer.PixelsRgba[preCropIdx + 3] = 255;

            // Also paint an outside marker at (2, 2) to verify Undo restores cropped-out border pixels
            int outsideIdx = (2 * 64 + 2) * 4;
            inkLayer.PixelsRgba[outsideIdx] = 99;
            inkLayer.PixelsRgba[outsideIdx + 3] = 255;

            tab.CameraInitialized = true;
            tab.CameraZoom = 2.0f;
            tab.CameraPan = new float2(14.0f, -8.0f);
            float2 viewCenter = new(500.0f, 360.0f);

            // Screen position of pixel (20, 18) BEFORE crop
            float2 preCanvasScreenMin = new(
                viewCenter.X - (tab.Document.Width * tab.CameraZoom) * 0.5f + tab.CameraPan.X,
                viewCenter.Y - (tab.Document.Height * tab.CameraZoom) * 0.5f + tab.CameraPan.Y);
            float2 prePixelScreenPos = preCanvasScreenMin + new float2(20.0f, 18.0f) * tab.CameraZoom;

            // Select 24x20 box from (16, 12) to (39, 31) inclusive and press Ctrl+Shift+X
            MuteArtRasterizer.ApplyRectangularSelection(tab.SelectionMask, 64, 48, 16, 12, 39, 31, MuteSelectionCombineMode.Replace);
            tab.RefreshHasActiveSelection();

            panel.ProcessKey(GlfwKey.X, GlfwModifier.Control | GlfwModifier.Shift, proj, renderer, () => { }, _ => { });

            Assert.Equal(24, tab.Document.Width);
            Assert.Equal(20, tab.Document.Height);
            Assert.False(tab.HasActiveSelection);
            Assert.Equal(24 * 20, tab.SelectionMask.Length);

            // Pixel (20, 18) is now at (4, 6) in both layers AND at the exact same screen coordinate!
            int postCropIdx = (6 * 24 + 4) * 4;
            Assert.Equal(42, tab.Document.GetLayerById(baseLayer.Id)!.PixelsRgba[postCropIdx]);
            Assert.Equal(210, tab.Document.GetLayerById(inkLayer.Id)!.PixelsRgba[postCropIdx]);

            float2 postCanvasScreenMin = new(
                viewCenter.X - (tab.Document.Width * tab.CameraZoom) * 0.5f + tab.CameraPan.X,
                viewCenter.Y - (tab.Document.Height * tab.CameraZoom) * 0.5f + tab.CameraPan.Y);
            float2 postPixelScreenPos = postCanvasScreenMin + new float2(4.0f, 6.0f) * tab.CameraZoom;
            Assert.Equal(prePixelScreenPos.X, postPixelScreenPos.X, 3);
            Assert.Equal(prePixelScreenPos.Y, postPixelScreenPos.Y, 3);

            tab.RecompositeIfNeeded();
            Assert.Equal(24 * 20 * 4, tab.CompositeBuffer.Length);

            // Undo (Ctrl+Z) restores 64x48 dimensions, all layers, and outside (2, 2) pixel with valid compositor stride
            Assert.True(tab.Undo());
            Assert.Equal(64, tab.Document.Width);
            Assert.Equal(48, tab.Document.Height);
            Assert.Equal(99, tab.Document.GetLayerById(inkLayer.Id)!.PixelsRgba[outsideIdx]);
            tab.RecompositeIfNeeded();
            Assert.Equal(64 * 48 * 4, tab.CompositeBuffer.Length);

            // Redo (Ctrl+Y) re-applies the 24x20 crop cleanly
            Assert.True(tab.Redo());
            Assert.Equal(24, tab.Document.Width);
            Assert.Equal(20, tab.Document.Height);

            // Also verify Ctrl+Shift+X works directly from an active floating Transform destination box
            MuteArtRasterizer.ApplyRectangularSelection(tab.SelectionMask, 24, 20, 2, 2, 11, 9, MuteSelectionCombineMode.Replace);
            tab.RefreshHasActiveSelection();
            Assert.True(tab.BeginTransform());
            tab.TransformDestPos = new float2(4, 3);
            tab.TransformDestSize = new float2(12, 10);
            tab.UpdateTransformPreview(MuteResampleFilter.NearestNeighbor);

            panel.ProcessKey(GlfwKey.X, GlfwModifier.Control | GlfwModifier.Shift, proj, renderer, () => { }, _ => { });
            Assert.False(tab.IsTransforming);
            Assert.Equal(12, tab.Document.Width);
            Assert.Equal(10, tab.Document.Height);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void TransformImmediatePlantingAndEscapeSemantics_PlantsWithoutEnterAndEscapeOnlyRemovesSelection()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_transform_plant_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var proj = MuteProject.LoadOrCreate(tempDir);
            using var renderer = new HeadlessMockRenderer();
            var panel = new ArtStudioPanel { TransformFilter = MuteResampleFilter.NearestNeighbor };
            var tab = panel.CreateNewArtTab(proj, "assets/sprites/plant_test.mart", 64, 64, transparentBackground: true, saveImmediately: false);
            var layer = tab.Document.GetActiveLayer()!;

            // Paint a 8x8 red square at (8, 8)..(15, 15)
            for (int y = 8; y < 16; y++)
            {
                for (int x = 8; x < 16; x++)
                {
                    int idx = (y * 64 + x) * 4;
                    layer.PixelsRgba[idx] = 250;
                    layer.PixelsRgba[idx + 3] = 255;
                }
            }
            tab.IsDirty = false;

            // 1. Entering Transform and immediately pressing Escape WITHOUT moving leaves zero bogus undo entries
            MuteArtRasterizer.ApplyRectangularSelection(tab.SelectionMask, 64, 64, 8, 8, 15, 15, MuteSelectionCombineMode.Replace);
            tab.RefreshHasActiveSelection();
            panel.ProcessKey(GlfwKey.F, GlfwModifier.Shift, proj, renderer, () => { }, _ => { });
            Assert.True(tab.IsTransforming);
            Assert.False(tab.HasTransformModification);

            panel.ProcessKey(GlfwKey.Escape, 0, proj, renderer, () => { }, _ => { });
            Assert.False(tab.IsTransforming);
            Assert.False(tab.HasActiveSelection);
            Assert.False(tab.Undo());
            Assert.Equal(250, tab.Document.GetActiveLayer()!.PixelsRgba[(10 * 64 + 10) * 4]);

            // 2. Select (8, 8)..(15, 15), Shift+F, plant selection at (30, 24), then press Escape (NO Enter!)
            MuteArtRasterizer.ApplyRectangularSelection(tab.SelectionMask, 64, 64, 8, 8, 15, 15, MuteSelectionCombineMode.Replace);
            tab.RefreshHasActiveSelection();
            panel.ProcessKey(GlfwKey.F, GlfwModifier.Shift, proj, renderer, () => { }, _ => { });
            Assert.True(tab.IsTransforming);

            tab.TransformDestPos = new float2(30, 24);
            tab.UpdateTransformPreview(MuteResampleFilter.NearestNeighbor, interactiveDrag: false);
            Assert.True(tab.HasTransformModification);
            // Change is already live on canvas before any commit key:
            Assert.Equal(250, tab.Document.GetActiveLayer()!.PixelsRgba[(26 * 64 + 32) * 4]);

            // Escape removes selection/gizmo while KEEPING the planted edit!
            panel.ProcessKey(GlfwKey.Escape, 0, proj, renderer, () => { }, _ => { });
            Assert.False(tab.IsTransforming);
            Assert.False(tab.HasActiveSelection);
            Assert.Equal(0, tab.Document.GetActiveLayer()!.PixelsRgba[(10 * 64 + 10) * 4 + 3]);
            Assert.Equal(250, tab.Document.GetActiveLayer()!.PixelsRgba[(26 * 64 + 32) * 4]);

            // Ctrl+Z undoes the planted transform, and Ctrl+Y redoes it
            panel.ProcessKey(GlfwKey.Z, GlfwModifier.Control, proj, renderer, () => { }, _ => { });
            Assert.Equal(250, tab.Document.GetActiveLayer()!.PixelsRgba[(10 * 64 + 10) * 4]);
            Assert.Equal(0, tab.Document.GetActiveLayer()!.PixelsRgba[(26 * 64 + 32) * 4 + 3]);

            panel.ProcessKey(GlfwKey.Y, GlfwModifier.Control, proj, renderer, () => { }, _ => { });
            Assert.Equal(250, tab.Document.GetActiveLayer()!.PixelsRgba[(26 * 64 + 32) * 4]);

            // 3. Switching tools (e.g. pressing B for Brush) while Transform is active also plants immediately
            MuteArtRasterizer.ApplyRectangularSelection(tab.SelectionMask, 64, 64, 30, 24, 37, 31, MuteSelectionCombineMode.Replace);
            tab.RefreshHasActiveSelection();
            panel.ProcessKey(GlfwKey.F, GlfwModifier.Shift, proj, renderer, () => { }, _ => { });
            tab.TransformDestPos = new float2(44, 40);
            tab.UpdateTransformPreview(MuteResampleFilter.NearestNeighbor, interactiveDrag: false);

            panel.ProcessKey(GlfwKey.B, 0, proj, renderer, () => { }, _ => { });
            Assert.Equal(MuteArtTool.Brush, panel.SelectedTool);
            Assert.False(tab.IsTransforming);
            Assert.Equal(250, tab.Document.GetActiveLayer()!.PixelsRgba[(42 * 64 + 46) * 4]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void BrushResetShortcutG_ResetsSizeToDefaultAndExitsEraserMode()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_reset_g_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var proj = MuteProject.LoadOrCreate(tempDir);
            using var renderer = new HeadlessMockRenderer();
            var panel = new ArtStudioPanel();
            panel.ActiveBrushPreset.Size = 92.0f;
            panel.IsEraserMode = true;

            panel.ProcessKey(GlfwKey.G, 0, proj, renderer, () => { }, _ => { });

            Assert.Equal(panel.ActiveBrushPreset.DefaultSize, panel.ActiveBrushPreset.Size);
            Assert.False(panel.IsEraserMode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void BrushPresetDynamicStrokePreview_RendersTaperedStrokeAndMaintainsLeakFreeGpuTextures()
    {
        const int previewW = ArtBottomTabsPanel.BrushPreviewWidth;
        const int previewH = ArtBottomTabsPanel.BrushPreviewHeight;
        byte[] buf = new byte[previewW * previewH * 4];

        foreach (var preset in MuteBrushPreset.CreateDefaultPresets())
        {
            MuteArtRasterizer.RenderBrushStrokePreview(buf, previewW, previewH, preset);

            int nonZeroAlphaPixels = 0;
            for (int i = 3; i < buf.Length; i += 4)
            {
                if (buf[i] > 0)
                    nonZeroAlphaPixels++;
            }
            Assert.True(nonZeroAlphaPixels > 20, $"Preset '{preset.Name}' produced empty stroke thumbnail.");

            if (preset.UsesPressureSize)
            {
                var larger = preset.Clone("Taper Check");
                larger.Size = 14.0f;
                MuteArtRasterizer.RenderBrushStrokePreview(buf, previewW, previewH, larger);

                int CountLitRowsInCol(int colX)
                {
                    int lit = 0;
                    for (int y = 0; y < previewH; y++)
                    {
                        if (buf[(y * previewW + colX) * 4 + 3] > 32)
                            lit++;
                    }
                    return lit;
                }

                int tipHeight = CountLitRowsInCol(10);
                int midHeight = CountLitRowsInCol(previewW / 2);
                Assert.True(midHeight > tipHeight, "Pressure-size brush preview should taper from thin tips to a thicker midpoint.");
            }
        }

        // Verify UI rendering caches stable slot keys and cleans up tail slots & disposal cleanly
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_brush_thumbs_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);
        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.LoadOrCreate(tempDir);
            var settings = MuteStudioSettings.Load(tempDir);
            using var renderer = new HeadlessMockRenderer();
            using var tablet = new MuteTabletInputService(window: null);
            var panel = new ArtStudioPanel();
            panel.CreateNewArtTab(proj, "assets/sprites/thumb_ui.mart", 64, 64);

            renderer.RenderFrame(() =>
            {
                panel.DrawCenterAndRightColumns(
                    0, 0, 800, 800, 320, 720, 220, 220, 280,
                    1.0, proj, renderer, tablet, settings, "assets/sprites",
                    _ => (false, default), () => { }, _ => { });
            });

            for (int i = 0; i < panel.BrushPresets.Count; i++)
            {
                Assert.Equal(new int2(previewW, previewH), renderer.CustomTextureDimensions[$"__dyn__:art_brush_preset_thumb_{i}"]);
            }

            // Resizing active brush updates its existing slot in-place without allocating extra dynamic texture keys
            panel.ActiveBrushPreset.Size = 28.0f;
            renderer.RenderFrame(() =>
            {
                panel.DrawCenterAndRightColumns(
                    0, 0, 800, 800, 320, 720, 220, 220, 280,
                    1.016, proj, renderer, tablet, settings, "assets/sprites",
                    _ => (false, default), () => { }, _ => { });
            });
            Assert.False(renderer.CustomTextureDimensions.ContainsKey("__dyn__:art_brush_preset_thumb_14"));

            // Releasing all GPU textures removes every cached brush preview texture key
            panel.ReleaseAllGpuTextures(renderer);
            for (int i = 0; i < panel.BrushPresets.Count; i++)
            {
                Assert.False(renderer.CustomTextureDimensions.ContainsKey($"__dyn__:art_brush_preset_thumb_{i}"));
            }
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ProjectSessionPersistence_RemembersScriptTabsLineColArtTabsZoomPanActiveLayerWorkspaceTabAndFolderAcrossReopenAndProjectSwitch()
    {
        string rootTemp = Path.Combine(Path.GetTempPath(), "mute_proj_session_" + Guid.NewGuid().ToString("N")[..8]);
        string settingsDir = Path.Combine(rootTemp, "settings");
        string projADir = Path.Combine(rootTemp, "ProjectA");
        string projBDir = Path.Combine(rootTemp, "ProjectB");
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var projA = MuteProject.LoadOrCreate(projADir);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(projA);
            string ch2Path = Path.Combine(projA.ScriptsDirectory, "chapter_02.mscript");
            File.WriteAllText(
                ch2Path,
                "char mina = \"Mina\"\n\nstoryline \"ch2\" {\n\tmina \"Welcome to Chapter Two!\"\n\tmina \"Second beat here.\"\n}\n");
            projA.RefreshAssetRegistry();

            var projB = MuteProject.LoadOrCreate(projBDir);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(projB);

            // Session 1: Open Project A, arrange script tabs + line/col, Art Studio .mart tabs + layer/zoom/pan, then switch to Project B
            {
                var settings1 = MuteStudioSettings.Load(settingsDir);
                using var audio1 = new MuteAudioService(enableHardwareAudio: false);
                using var renderer1 = new HeadlessMockRenderer();
                using var app1 = new MuteStudioApp(
                    window: null,
                    renderer: renderer1,
                    audio: audio1,
                    initialProject: projA,
                    enableNativeDialogs: false,
                    settings: settings1);

                // Configure main.mscript cursor
                var mainTab = app1.ActiveTab!;
                mainTab.CursorLine = 12;
                mainTab.CursorCol = 4;

                // Open chapter_02.mscript and project.mute.json, then make chapter_02.mscript the active script tab
                app1.OpenOrFocusScriptTab(ch2Path);
                app1.ActiveTab!.CursorLine = 4;
                app1.ActiveTab.CursorCol = 6;

                app1.OpenOrFocusScriptTab(projA.ProjectFilePath);
                app1.ActiveTab!.CursorLine = 1;
                app1.ActiveTab.CursorCol = 2;

                app1.OpenOrFocusScriptTab(ch2Path);
                Assert.Equal(3, app1.Tabs.Count);
                Assert.Equal("chapter_02.mscript", app1.ActiveTab!.FileName);

                // Switch to Art Studio, create two .mart files, add & select a second layer, and customize zoom/pan
                app1.SwitchWorkspaceTab(MuteWorkspaceTab.ArtStudio);
                var bgArt = app1.ArtStudio.CreateNewArtTab(projA, "assets/bg/sunset_sky.mart", 128, 72, transparentBackground: false);
                bgArt.CameraInitialized = true;
                bgArt.CameraZoom = 1.5f;
                bgArt.CameraPan = new float2(12.0f, -6.0f);

                var spriteArt = app1.ArtStudio.CreateNewArtTab(projA, "assets/sprites/mina/happy.mart", 64, 96, transparentBackground: true);
                var lineartLayer = spriteArt.Document.AddNewLayer("Lineart");
                spriteArt.Document.ActiveLayerId = lineartLayer.Id;
                spriteArt.SaveIfNeededForTest(projA);
                spriteArt.CameraInitialized = true;
                spriteArt.CameraZoom = 3.25f;
                spriteArt.CameraPan = new float2(-42.0f, 18.0f);

                app1.SelectedDirectoryRelative = "assets/sprites/mina";
                Assert.Equal(2, app1.ArtStudio.Tabs.Count);
                Assert.Same(spriteArt, app1.ArtStudio.ActiveTab);

                // Switch to Project B -> automatically snapshots Project A's full session!
                app1.LoadProjectIntoWorkspace(projB);
                Assert.Equal(MuteWorkspaceTab.StoryWriting, app1.ActiveWorkspaceTab);
                Assert.Single(app1.Tabs);
                Assert.Empty(app1.ArtStudio.Tabs);

                app1.ActiveTab!.CursorLine = 15;
                app1.ActiveTab.CursorCol = 3;
                // Dispose flushes Project B's session to user-settings.json
            }

            // Session 2: Reload settings fresh from disk and reopen Project A -> every tab, cursor, layer, zoom/pan, folder & workspace tab is restored!
            var reloadedSettings = MuteStudioSettings.Load(settingsDir);
            var reopenedProjA = MuteProject.LoadExisting(projADir);
            var reopenedProjB = MuteProject.LoadExisting(projBDir);

            using var audio2 = new MuteAudioService(enableHardwareAudio: false);
            using var renderer2 = new HeadlessMockRenderer();
            using var app2 = new MuteStudioApp(
                window: null,
                renderer: renderer2,
                audio: audio2,
                initialProject: reopenedProjA,
                enableNativeDialogs: false,
                settings: reloadedSettings);

            // Verify zero extra session files polluted Project A's directory
            Assert.False(Directory.Exists(Path.Combine(projADir, ".mute")));
            Assert.False(File.Exists(Path.Combine(projADir, "user-settings.json")));

            // Workspace tab & selected directory restored
            Assert.Equal(MuteWorkspaceTab.ArtStudio, app2.ActiveWorkspaceTab);
            Assert.Equal("assets/sprites/mina", app2.SelectedDirectoryRelative);

            // Script tabs order, active tab, and per-tab line/column restored
            Assert.Equal(3, app2.Tabs.Count);
            Assert.Equal("main.mscript", app2.Tabs[0].FileName);
            Assert.Equal(12, app2.Tabs[0].CursorLine);
            Assert.Equal(4, app2.Tabs[0].CursorCol);

            Assert.Equal("chapter_02.mscript", app2.Tabs[1].FileName);
            Assert.Equal(4, app2.Tabs[1].CursorLine);
            Assert.Equal(6, app2.Tabs[1].CursorCol);

            Assert.Equal(MuteProject.ProjectFileName, app2.Tabs[2].FileName);
            Assert.Equal(1, app2.Tabs[2].CursorLine);
            Assert.Equal(2, app2.Tabs[2].CursorCol);

            Assert.Same(app2.Tabs[1], app2.ActiveTab);

            // Art Studio .mart tabs order, active tab, active layer, and camera zoom/pan restored
            Assert.Equal(2, app2.ArtStudio.Tabs.Count);
            Assert.Equal("sunset_sky.mart", app2.ArtStudio.Tabs[0].FileName);
            Assert.True(app2.ArtStudio.Tabs[0].CameraInitialized);
            Assert.Equal(1.5f, app2.ArtStudio.Tabs[0].CameraZoom, 3);
            Assert.Equal(new float2(12.0f, -6.0f), app2.ArtStudio.Tabs[0].CameraPan);

            var restoredSpriteArt = app2.ArtStudio.Tabs[1];
            Assert.Equal("happy.mart", restoredSpriteArt.FileName);
            Assert.Same(restoredSpriteArt, app2.ArtStudio.ActiveTab);
            Assert.Equal("Lineart", restoredSpriteArt.Document.GetActiveLayer()!.Name);
            Assert.True(restoredSpriteArt.CameraInitialized);
            Assert.Equal(3.25f, restoredSpriteArt.CameraZoom, 3);
            Assert.Equal(new float2(-42.0f, 18.0f), restoredSpriteArt.CameraPan);

            // Switching to Project B restores Project B's independent session!
            app2.LoadProjectIntoWorkspace(reopenedProjB);
            Assert.Equal(MuteWorkspaceTab.StoryWriting, app2.ActiveWorkspaceTab);
            Assert.Single(app2.Tabs);
            Assert.Equal(15, app2.ActiveTab!.CursorLine);
            Assert.Equal(3, app2.ActiveTab.CursorCol);
            Assert.Empty(app2.ArtStudio.Tabs);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(rootTemp))
                Directory.Delete(rootTemp, recursive: true);
        }
    }

    [Fact]
    public void ProjectSessionPersistence_RespectsEmptyTabsFallbackOnDeletedFilesAndDebouncedAutosave()
    {
        string rootTemp = Path.Combine(Path.GetTempPath(), "mute_proj_edge_" + Guid.NewGuid().ToString("N")[..8]);
        string settingsDir = Path.Combine(rootTemp, "settings");
        string emptyTabsProjDir = Path.Combine(rootTemp, "EmptyTabsProj");
        string deletedFilesProjDir = Path.Combine(rootTemp, "DeletedFilesProj");
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            // 1. Intentionally closing all script tabs is respected on next open
            var projEmpty = MuteProject.LoadOrCreate(emptyTabsProjDir);
            {
                var s1 = MuteStudioSettings.Load(settingsDir);
                using var a1 = new MuteAudioService(enableHardwareAudio: false);
                using var r1 = new HeadlessMockRenderer();
                using var app = new MuteStudioApp(null, r1, a1, projEmpty, enableNativeDialogs: false, settings: s1);
                Assert.Single(app.Tabs);
                app.CloseTabAt(0);
                Assert.Empty(app.Tabs);
            }
            {
                var s2 = MuteStudioSettings.Load(settingsDir);
                using var a2 = new MuteAudioService(enableHardwareAudio: false);
                using var r2 = new HeadlessMockRenderer();
                using var appReopened = new MuteStudioApp(null, r2, a2, MuteProject.LoadExisting(emptyTabsProjDir), enableNativeDialogs: false, settings: s2);
                Assert.Empty(appReopened.Tabs);
            }

            // 2. Debounced autosave persists cursor changes without explicit Save/Dispose, AND external deletion of all remembered scripts falls back to EntryScript
            var projDel = MuteProject.LoadOrCreate(deletedFilesProjDir);
            string tempScript = Path.Combine(projDel.ScriptsDirectory, "ephemeral.mscript");
            File.WriteAllText(tempScript, "\"Line zero.\"\n\"Line one.\"\n\"Line two.\"\n\"Line three.\"\n");
            projDel.RefreshAssetRegistry();

            using (var a3 = new MuteAudioService(enableHardwareAudio: false))
            using (var r3 = new HeadlessMockRenderer())
            {
                var s3 = MuteStudioSettings.Load(settingsDir);
                double fakeNow = 10.0;
                using var app = new MuteStudioApp(null, r3, a3, projDel, enableNativeDialogs: false, settings: s3);
                app.ClockSeconds = () => fakeNow;
                app.StepFrame();

                // Open ephemeral.mscript, close main.mscript, move cursor to line 3
                app.OpenOrFocusScriptTab(tempScript);
                app.CloseTabAt(0); // closes main.mscript, leaving only ephemeral.mscript
                app.ActiveTab!.CursorLine = 3;
                app.ActiveTab.CursorCol = 5;

                fakeNow += 0.2;
                app.StepFrame(); // schedules autosave deadline

                fakeNow += 1.5;
                app.StepFrame(); // crosses 1.25s debounce -> writes to user-settings.json while app is still running!

                var midRunReloaded = MuteStudioSettings.Load(settingsDir);
                Assert.True(midRunReloaded.TryGetProjectSession(deletedFilesProjDir, out var liveSaved));
                Assert.Single(liveSaved.ScriptTabs!);
                Assert.Equal("scripts/ephemeral.mscript", liveSaved.ScriptTabs![0].Path);
                Assert.Equal(3, liveSaved.ScriptTabs[0].CursorLine);
                Assert.Equal(5, liveSaved.ScriptTabs[0].CursorCol);
            }

            // Delete ephemeral.mscript externally on disk -> reopening falls back to EntryScript (scripts/main.mscript)
            File.Delete(tempScript);
            {
                var s4 = MuteStudioSettings.Load(settingsDir);
                using var a4 = new MuteAudioService(enableHardwareAudio: false);
                using var r4 = new HeadlessMockRenderer();
                using var appFallback = new MuteStudioApp(null, r4, a4, MuteProject.LoadExisting(deletedFilesProjDir), enableNativeDialogs: false, settings: s4);
                Assert.Single(appFallback.Tabs);
                Assert.Equal("main.mscript", appFallback.ActiveTab!.FileName);
            }
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(rootTemp))
                Directory.Delete(rootTemp, recursive: true);
        }
    }

    [Fact]
    public void OpenArtTab_CommitTransformZeroCopyCowAndOffCanvasCrop_PreservesUndoRedoAndShiftsCameraPan()
    {
        var doc = new MuteArtDocument(200, 200, createDefaultLayer: true);
        var baseLayer = doc.GetActiveLayer()!;
        var bgLayer = doc.AddNewLayer("Untouched Layer");
        doc.ActiveLayerId = baseLayer.Id;

        // Paint a solid crimson block in (0..99, 0..99) on baseLayer
        for (int y = 0; y < 100; y++)
        {
            for (int x = 0; x < 100; x++)
            {
                int idx = (y * 200 + x) * 4;
                baseLayer.PixelsRgba[idx] = 220;
                baseLayer.PixelsRgba[idx + 1] = 40;
                baseLayer.PixelsRgba[idx + 2] = 60;
                baseLayer.PixelsRgba[idx + 3] = 255;
            }
        }

        byte[] preTransformSnapshotCopy = (byte[])baseLayer.PixelsRgba.Clone();
        byte[] untouchedBgBuffer = bgLayer.PixelsRgba;

        var tab = new OpenArtTab(Path.Combine(Path.GetTempPath(), "transform_crop_cow.mart"), doc)
        {
            CameraInitialized = true,
            CameraZoom = 2.0f,
            CameraPan = new float2(10.0f, 20.0f)
        };

        MuteArtRasterizer.ApplyRectangularSelection(tab.SelectionMask, 200, 200, 0, 0, 99, 99, MuteSelectionCombineMode.Replace);
        tab.RefreshHasActiveSelection();

        Assert.True(tab.BeginTransform());
        tab.TransformDestPos = new float2(-50.0f, 20.0f);
        tab.TransformDestSize = new float2(100.0f, 100.0f);
        tab.UpdateTransformPreview(MuteResampleFilter.NearestNeighbor);

        // Crop while transforming partially off-canvas (-50, 20, 100, 100) on 200x200 -> commits transform & clamps crop to (0, 20, 50, 100)
        Assert.True(tab.CropToSelectionOrTransform(MuteResampleFilter.NearestNeighbor));
        Assert.False(tab.IsTransforming);
        Assert.Equal(50, tab.Document.Width);
        Assert.Equal(100, tab.Document.Height);
        // Center shifted from (100, 100) to (25, 70) -> delta (-75, -30) * zoom 2.0 = (-150, -60)
        Assert.Equal(new float2(-140.0f, -40.0f), tab.CameraPan);
        Assert.Equal(220, tab.Document.GetLayerById(baseLayer.Id)!.PixelsRgba[(10 * 50 + 10) * 4]);

        // Undo #1 -> restores 200x200 post-transform state (block shifted to x=0..49, y=20..119; y=5 is transparent)
        Assert.True(tab.Undo());
        Assert.Equal(200, tab.Document.Width);
        Assert.Equal(200, tab.Document.Height);
        Assert.Same(untouchedBgBuffer, tab.Document.GetLayerById(bgLayer.Id)!.PixelsRgba);
        Assert.Equal(0, tab.Document.GetLayerById(baseLayer.Id)!.PixelsRgba[(5 * 200 + 10) * 4 + 3]);
        Assert.Equal(220, tab.Document.GetLayerById(baseLayer.Id)!.PixelsRgba[(30 * 200 + 10) * 4]);

        // Undo #2 -> restores exact pre-transform 200x200 pixels via zero-clone COW snapshot
        Assert.True(tab.Undo());
        Assert.Equal(preTransformSnapshotCopy, tab.Document.GetLayerById(baseLayer.Id)!.PixelsRgba);

        // Detach and mutate active layer after Undo -> must NOT alias or corrupt Redo stack!
        var activeAfterUndo = tab.Document.GetLayerById(baseLayer.Id)!;
        tab.EnsureLayerWritable(activeAfterUndo);
        activeAfterUndo.PixelsRgba[0] = 7;

        // Redo #1 & Redo #2 -> cleanly restores transformed 200x200 and cropped 50x100
        Assert.True(tab.Redo());
        Assert.Equal(200, tab.Document.Width);
        Assert.Equal(220, tab.Document.GetLayerById(baseLayer.Id)!.PixelsRgba[(30 * 200 + 10) * 4]);

        Assert.True(tab.Redo());
        Assert.Equal(50, tab.Document.Width);
        Assert.Equal(100, tab.Document.Height);
    }

    [Fact]
    public void MuteStudioSettings_SetProjectSessionWithPinnedProjects_StaysBoundedAt24AndEvictsUnpinnedFirst()
    {
        string tempSettingsDir = Path.Combine(Path.GetTempPath(), "mute_session_cap_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var settings = MuteStudioSettings.Load(tempSettingsDir);

            // Pin 23 projects in RecentProjects + 1 in LastProjectPath (24 pinned total)
            string pinnedLast = MuteStudioSettings.NormalizeProjectKey(Path.Combine(tempSettingsDir, "pinned_last"));
            settings.LastProjectPath = pinnedLast;
            for (int i = 0; i < 23; i++)
            {
                settings.RecentProjects.Add(MuteStudioSettings.NormalizeProjectKey(Path.Combine(tempSettingsDir, $"pinned_recent_{i:00}")));
            }

            // Insert 2 unpinned sessions first, then all 24 pinned sessions (26 total > MaxStoredProjectSessions=24)
            string unpinnedOld = MuteStudioSettings.NormalizeProjectKey(Path.Combine(tempSettingsDir, "unpinned_old"));
            string unpinnedMid = MuteStudioSettings.NormalizeProjectKey(Path.Combine(tempSettingsDir, "unpinned_mid"));
            settings.SetProjectSession(unpinnedOld, new MuteProjectSessionDto { ActiveWorkspaceTab = "storyWriting" }, saveImmediately: false);
            settings.SetProjectSession(unpinnedMid, new MuteProjectSessionDto { ActiveWorkspaceTab = "storyWriting" }, saveImmediately: false);

            settings.SetProjectSession(pinnedLast, new MuteProjectSessionDto { ActiveWorkspaceTab = "artStudio" }, saveImmediately: false);
            foreach (string recent in settings.RecentProjects)
            {
                settings.SetProjectSession(recent, new MuteProjectSessionDto { ActiveWorkspaceTab = "storyWriting" }, saveImmediately: false);
            }

            Assert.Equal(MuteStudioSettings.MaxStoredProjectSessions, settings.ProjectSessions.Count);
            Assert.False(settings.TryGetProjectSession(unpinnedOld, out _));
            Assert.False(settings.TryGetProjectSession(unpinnedMid, out _));
            Assert.True(settings.TryGetProjectSession(pinnedLast, out _));

            // Even when ALL stored sessions + a newly added 25th session are pinned in RecentProjects, cap remains strictly 24 (no infinite loop!)
            string extraPinned = MuteStudioSettings.NormalizeProjectKey(Path.Combine(tempSettingsDir, "pinned_extra_25"));
            settings.RecentProjects.Add(extraPinned);
            settings.SetProjectSession(extraPinned, new MuteProjectSessionDto { ActiveWorkspaceTab = "artStudio" }, saveImmediately: true);

            Assert.Equal(MuteStudioSettings.MaxStoredProjectSessions, settings.ProjectSessions.Count);
            Assert.True(settings.TryGetProjectSession(extraPinned, out _));

            var reloaded = MuteStudioSettings.Load(tempSettingsDir);
            Assert.Equal(MuteStudioSettings.MaxStoredProjectSessions, reloaded.ProjectSessions.Count);
        }
        finally
        {
            if (Directory.Exists(tempSettingsDir))
                Directory.Delete(tempSettingsDir, recursive: true);
        }
    }

    [Fact]
    public void BrushEngine_WashGlazingCeilingPaperGrainToothTipMasksAndHueJitter_BehaveDeterministically()
    {
        const int w = 64, h = 64;

        // 1. Wash (Glaze) vs Build-Up opacity ceiling in a single overlapping stroke + multi-stroke glazing
        var washBrush = new MuteBrushPreset
        {
            Name = "Glaze Test",
            Kind = MuteBrushKind.HardRound,
            DefaultSize = 18.0f,
            Size = 18.0f,
            Opacity = 0.40f,
            Flow = 1.0f,
            SpacingRatio = 0.06f,
            UsesPressureSize = false,
            UsesPressureOpacity = false,
            AccumulationMode = MuteBrushAccumulationMode.Wash
        };
        var buildUpBrush = washBrush.Clone("BuildUp Test");
        buildUpBrush.AccumulationMode = MuteBrushAccumulationMode.BuildUp;

        byte[] washLayer = new byte[w * h * 4];
        byte[] buildLayer = new byte[w * h * 4];
        var washCtx = new MuteBrushStrokeContext();
        washCtx.BeginStroke(washBrush, w, h, 40, 120, 240, preStrokeLayerRgba: null, fallbackCurrentLayerRgba: washLayer, explicitSeed: 42u);

        // Stamp 12 overlapping dabs along the exact same line inside a single stroke
        MuteArtRasterizer.StampBrushDabWithBounds(washLayer, w, h, 20, 32, washBrush, 1.0f, 40, 120, 240, false, default, washCtx);
        MuteArtRasterizer.StrokeSegmentWithBounds(washLayer, w, h, new float2(20, 32), 1.0f, new float2(44, 32), 1.0f, 0.0f, washBrush, 40, 120, 240, false, out _, default, washCtx);

        MuteArtRasterizer.StampBrushDabWithBounds(buildLayer, w, h, 20, 32, buildUpBrush, 1.0f, 40, 120, 240, false);
        MuteArtRasterizer.StrokeSegmentWithBounds(buildLayer, w, h, new float2(20, 32), 1.0f, new float2(44, 32), 1.0f, 0.0f, buildUpBrush, 40, 120, 240, false, out _);

        int midIdx = (32 * w + 32) * 4;
        int expectedCeiling = (int)MathF.Round(0.40f * 255.0f); // ~102
        Assert.InRange(washLayer[midIdx + 3], expectedCeiling - 1, expectedCeiling + 1);
        Assert.True(buildLayer[midIdx + 3] > 235, "Build-Up overlapping dabs should accumulate well past 40% ceiling.");

        // Second separate Wash stroke over the first Wash stroke glazes on top of pre-stroke state (~64% combined alpha)
        byte[] preStrokeSnapshot = (byte[])washLayer.Clone();
        washCtx.BeginStroke(washBrush, w, h, 240, 90, 40, preStrokeLayerRgba: preStrokeSnapshot, explicitSeed: 99u);
        MuteArtRasterizer.StampBrushDabWithBounds(washLayer, w, h, 32, 20, washBrush, 1.0f, 240, 90, 40, false, default, washCtx);
        MuteArtRasterizer.StrokeSegmentWithBounds(washLayer, w, h, new float2(32, 20), 1.0f, new float2(32, 44), 1.0f, 0.0f, washBrush, 240, 90, 40, false, out _, default, washCtx);

        Assert.InRange(washLayer[midIdx + 3], 160, 168);
        Assert.True(washLayer[midIdx] > 100 && washLayer[midIdx + 2] > 100, "Second glaze stroke should mix warm orange over cool blue.");

        // 2. Paper Grain + Inverse-Pressure Tooth (light pressure leaves porous paper valleys; full pressure fills valleys)
        var toothBrush = new MuteBrushPreset
        {
            Name = "Tooth Check",
            Kind = MuteBrushKind.HardRound,
            DefaultSize = 24.0f,
            Size = 24.0f,
            Opacity = 1.0f,
            Flow = 1.0f,
            UsesPressureSize = false,
            UsesPressureOpacity = false,
            GrainKind = MuteBrushGrainKind.CanvasWeave,
            GrainScale = 1.0f,
            GrainStrength = 0.85f,
            GrainRandomOffset = false,
            GrainPressureTooth = true
        };
        byte[] lightToothBuf = new byte[w * h * 4];
        byte[] heavyToothBuf = new byte[w * h * 4];
        MuteArtRasterizer.StampBrushDabWithBounds(lightToothBuf, w, h, 32, 32, toothBrush, pressure: 0.12f, 255, 255, 255, false);
        MuteArtRasterizer.StampBrushDabWithBounds(heavyToothBuf, w, h, 32, 32, toothBrush, pressure: 1.0f, 255, 255, 255, false);

        long lightAlphaSum = 0, heavyAlphaSum = 0;
        for (int i = 3; i < lightToothBuf.Length; i += 4)
        {
            lightAlphaSum += lightToothBuf[i];
            heavyAlphaSum += heavyToothBuf[i];
        }
        Assert.True(lightAlphaSum > 0);
        Assert.True(heavyAlphaSum > lightAlphaSum + 5000, "Firm pressure with GrainPressureTooth should fill significantly more paper valleys than light pressure.");

        // 3. Per-Stroke HSV Jitter produces consistent color within a stroke and distinct subtle hues across strokes
        var jitterPencil = MuteBrushPreset.CreateDefaultPresets().First(p => p.Name == "Pencil (Hue Jitter)");
        var strokeColors = new HashSet<(byte R, byte G, byte B)>();
        var jitCtx = new MuteBrushStrokeContext();
        for (uint s = 1; s <= 12; s++)
        {
            jitCtx.BeginStroke(jitterPencil, w, h, 64, 156, 235, explicitSeed: s * 0x9E3779B9u);
            strokeColors.Add((jitCtx.StrokeR, jitCtx.StrokeG, jitCtx.StrokeB));
        }
        Assert.True(strokeColors.Count >= 4, "Pencil (Hue Jitter) should vary stroke RGB subtly across different stroke seeds.");

        // 4. ComputePreviewHash invalidates on any advanced parameter edit, and Clone() preserves all fields
        var cloned = jitterPencil.Clone("My Cloned Pencil");
        Assert.True(cloned.IsCustom);
        Assert.Equal(jitterPencil.GrainKind, cloned.GrainKind);
        Assert.Equal(jitterPencil.TipAspect, cloned.TipAspect);
        Assert.Equal(jitterPencil.HueJitter, cloned.HueJitter);

        int h0 = cloned.ComputePreviewHash();
        cloned.GrainKind = MuteBrushGrainKind.RockGrain;
        int h1 = cloned.ComputePreviewHash();
        cloned.TipMask = MuteBrushTipMaskKind.ChalkDry;
        int h2 = cloned.ComputePreviewHash();
        Assert.NotEqual(h0, h1);
        Assert.NotEqual(h1, h2);
    }

    [Fact]
    public void BrushPresets_ModalOverwriteSaveNewDeleteAnyPersistenceAndRestoreDefaults_WorkEndToEnd()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_brush_persist_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.LoadOrCreate(tempDir);
            var settings = MuteStudioSettings.Load(tempDir);
            using var renderer = new HeadlessMockRenderer();
            using var tablet = new MuteTabletInputService(window: null);
            var panel = new ArtStudioPanel();
            panel.ApplyBrushPresetsFromSettings(settings, renderer);

            // 1. Default active preset is Hard Round Brush at 8px among 14 presets, and user-settings.json omits art.brushPresets when unmodified
            Assert.Equal(14, panel.BrushPresets.Count);
            Assert.Equal("Hard Round Brush", panel.ActiveBrushPreset.Name);
            Assert.Equal(8.0f, panel.ActiveBrushPreset.DefaultSize);
            Assert.False(settings.HasCustomBrushPresets);
            settings.SaveUserSettings();
            Assert.DoesNotContain("art.brushPresets", File.ReadAllText(settings.UserSettingsPath));

            // 2. Open Brush Settings modal in headless UI, verify live multi-stroke preview texture renders & cleans up
            panel.BrushSettingsModal.Open(panel.ActiveBrushPreset);
            renderer.RenderFrame(() =>
            {
                panel.DrawCenterAndRightColumns(
                    0, 0, 800, 800, 320, 720, 220, 220, 280,
                    1.0, proj, renderer, tablet, settings, "assets/sprites",
                    _ => (false, default), () => { }, _ => { });
            });
            Assert.True(renderer.CustomTextureDimensions.ContainsKey($"__dyn__:{ArtBrushSettingsModal.LivePreviewTextureKey}"));

            // 3. Overwrite Hard Round Brush with custom Textured Wash settings
            var draft = panel.BrushSettingsModal.WorkingDraft;
            draft.Name = "Hard Round Glaze Custom";
            draft.DefaultSize = 14.0f;
            draft.Size = 14.0f;
            draft.AccumulationMode = MuteBrushAccumulationMode.Wash;
            draft.GrainKind = MuteBrushGrainKind.TorchonPaper;
            draft.GrainStrength = 0.45f;
            panel.OverwriteActiveBrushPreset(draft, settings);

            Assert.Equal("Hard Round Glaze Custom", panel.ActiveBrushPreset.Name);
            Assert.Equal(14.0f, panel.ActiveBrushPreset.DefaultSize);
            Assert.True(settings.HasCustomBrushPresets);
            Assert.Contains("art.brushPresets", File.ReadAllText(settings.UserSettingsPath));

            // 4. Save as New Preset appends a 15th preset and selects it
            var newDraft = draft.Clone("Speckled Ink");
            newDraft.DefaultSize = 22.0f;
            newDraft.TipMask = MuteBrushTipMaskKind.SplatterSpeckles;
            newDraft.Scatter = 0.40f;
            int newIndex = panel.SaveNewBrushPreset(newDraft, settings);
            Assert.Equal(14, newIndex);
            Assert.Equal(15, panel.BrushPresets.Count);
            Assert.Equal("Speckled Ink", panel.ActiveBrushPreset.Name);

            // 5. Reload settings into a fresh ArtStudioPanel -> exact 15 presets and all custom attributes round-trip
            var reloadedSettings = MuteStudioSettings.Load(tempDir);
            var reloadedPanel = new ArtStudioPanel();
            reloadedPanel.ApplyBrushPresetsFromSettings(reloadedSettings);
            Assert.Equal(15, reloadedPanel.BrushPresets.Count);
            Assert.Contains(reloadedPanel.BrushPresets, p => p.Name == "Hard Round Glaze Custom" && p.DefaultSize == 14.0f && p.GrainKind == MuteBrushGrainKind.TorchonPaper);
            Assert.Contains(reloadedPanel.BrushPresets, p => p.Name == "Speckled Ink" && p.TipMask == MuteBrushTipMaskKind.SplatterSpeckles && MathF.Abs(p.Scatter - 0.40f) < 0.01f);

            // 6. User can delete ANY preset (including built-in presets), down to a minimum of 1 remaining preset
            while (reloadedPanel.BrushPresets.Count > 1)
            {
                Assert.True(reloadedPanel.TryDeleteActiveBrushPreset(reloadedSettings, renderer));
            }
            Assert.Single(reloadedPanel.BrushPresets);
            Assert.False(reloadedPanel.TryDeleteActiveBrushPreset(reloadedSettings, renderer));
            Assert.Single(reloadedPanel.BrushPresets);

            // 7. RestoreDefaultBrushPresets restores all 14 defaults, selects Hard Round Brush (8px), and clears art.brushPresets from user-settings.json
            reloadedPanel.RestoreDefaultBrushPresets(renderer, reloadedSettings);
            Assert.Equal(14, reloadedPanel.BrushPresets.Count);
            Assert.Equal("Hard Round Brush", reloadedPanel.ActiveBrushPreset.Name);
            Assert.Equal(8.0f, reloadedPanel.ActiveBrushPreset.Size);
            Assert.False(reloadedSettings.HasCustomBrushPresets);
            Assert.DoesNotContain("art.brushPresets", File.ReadAllText(reloadedSettings.UserSettingsPath));

            panel.ReleaseAllGpuTextures(renderer);
            Assert.False(renderer.CustomTextureDimensions.ContainsKey($"__dyn__:{ArtBrushSettingsModal.LivePreviewTextureKey}"));
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void MuteBrushStrokeContext_EndStrokeAndConsecutiveWashBuildUpTransitions_ReleaseBaseLayerAndClearTouchedWashBounds()
    {
        const int w = 64;
        const int h = 64;
        byte[] layerRgba = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            int idx = i * 4;
            layerRgba[idx] = 240;
            layerRgba[idx + 1] = 240;
            layerRgba[idx + 2] = 240;
            layerRgba[idx + 3] = 255;
        }

        var washPreset = new MuteBrushPreset
        {
            Name = "Glaze Test",
            Kind = MuteBrushKind.HardRound,
            DefaultSize = 14.0f,
            Size = 14.0f,
            Opacity = 0.40f,
            Flow = 1.0f,
            UsesPressureSize = false,
            UsesPressureOpacity = false,
            AccumulationMode = MuteBrushAccumulationMode.Wash
        };

        var buildUpPreset = new MuteBrushPreset
        {
            Name = "Ink Test",
            Kind = MuteBrushKind.HardRound,
            DefaultSize = 10.0f,
            Size = 10.0f,
            Opacity = 1.0f,
            Flow = 1.0f,
            UsesPressureSize = false,
            UsesPressureOpacity = false,
            AccumulationMode = MuteBrushAccumulationMode.BuildUp
        };

        var ctx = new MuteBrushStrokeContext();

        // Stroke 1: Wash stroke at (20, 20)
        byte[] preStroke1 = (byte[])layerRgba.Clone();
        ctx.BeginStroke(washPreset, w, h, 20, 80, 200, preStrokeLayerRgba: preStroke1, explicitSeed: 101u);
        Assert.Same(preStroke1, ctx.BaseLayerRgba);
        Assert.NotNull(ctx.WashAlphaAccumulator);
        byte[] warmWashBuffer = ctx.WashAlphaAccumulator!;

        for (int i = 0; i < 4; i++)
        {
            MuteArtRasterizer.StampBrushDabWithBounds(layerRgba, w, h, 20.0f, 20.0f, washPreset, 1.0f, 20, 80, 200, isEraser: false, strokeContext: ctx);
        }

        Assert.False(ctx.TouchedWashBounds.IsEmpty);
        Assert.True(ctx.WashAlphaAccumulator![20 * w + 20] > 0);
        byte stroke1R = layerRgba[(20 * w + 20) * 4];
        Assert.InRange(stroke1R, 145, 160); // ~60% of 240 + 40% of 20 = 152

        // Pen-up must immediately release external LOH BaseLayerRgba reference while keeping WashAlphaAccumulator warm
        ctx.EndStroke();
        Assert.Null(ctx.BaseLayerRgba);
        Assert.Same(warmWashBuffer, ctx.WashAlphaAccumulator);

        // Stroke 2: Intervening BuildUp stroke elsewhere at (46, 46)
        ctx.BeginStroke(buildUpPreset, w, h, 200, 40, 40, explicitSeed: 202u);
        Assert.Null(ctx.BaseLayerRgba);
        MuteArtRasterizer.StampBrushDabWithBounds(layerRgba, w, h, 46.0f, 46.0f, buildUpPreset, 1.0f, 200, 40, 40, isEraser: false, strokeContext: ctx);
        ctx.EndStroke();

        // Stroke 3: Subsequent Wash stroke must scrub prior TouchedWashBounds cleanly even after an intervening BuildUp stroke
        washPreset.Opacity = 0.50f;
        byte[] preStroke3 = (byte[])layerRgba.Clone();
        ctx.BeginStroke(washPreset, w, h, 20, 80, 200, preStrokeLayerRgba: preStroke3, explicitSeed: 303u);
        Assert.Same(warmWashBuffer, ctx.WashAlphaAccumulator);
        Assert.True(ctx.TouchedWashBounds.IsEmpty);
        Assert.Equal(0, ctx.WashAlphaAccumulator![20 * w + 20]);

        for (int i = 0; i < 4; i++)
        {
            MuteArtRasterizer.StampBrushDabWithBounds(layerRgba, w, h, 20.0f, 20.0f, washPreset, 1.0f, 20, 80, 200, isEraser: false, strokeContext: ctx);
        }

        byte stroke3R = layerRgba[(20 * w + 20) * 4];
        int expectedStroke3R = (stroke1R + 20) / 2;
        Assert.InRange(stroke3R, expectedStroke3R - 3, expectedStroke3R + 3);

        ctx.ResetBuffers();
        Assert.Null(ctx.BaseLayerRgba);
        Assert.Null(ctx.WashAlphaAccumulator);
        Assert.True(ctx.TouchedWashBounds.IsEmpty);
        Assert.Equal(0, ctx.CanvasWidth);
        Assert.Equal(0, ctx.CanvasHeight);
    }

    [Fact]
    public void MuteArtColor_ApplyStrokeHsvJitter_GrayscaleNeutralityAndZeroJitterIdentity()
    {
        // 1. Zero jitter is bit-identical across arbitrary RGB inputs and seeds
        for (uint seed = 1; seed <= 25; seed++)
        {
            MuteArtColor.ApplyStrokeHsvJitter(47, 139, 211, 0.0f, 0.0f, seed, out byte zr, out byte zg, out byte zb);
            Assert.Equal((byte)47, zr);
            Assert.Equal((byte)139, zg);
            Assert.Equal((byte)211, zb);
        }

        // 2. Pure gray with hueJitter > 0 and saturationJitter == 0 stays strictly neutral (no phantom tint)
        for (uint seed = 1; seed <= 50; seed++)
        {
            MuteArtColor.ApplyStrokeHsvJitter(128, 128, 128, hueJitter: 0.50f, saturationJitter: 0.0f, seed, out byte gr, out byte gg, out byte gb);
            Assert.Equal((byte)128, gr);
            Assert.Equal((byte)128, gg);
            Assert.Equal((byte)128, gb);
        }

        // 3. Pure gray with saturationJitter > 0 deterministically tints when uS pushes saturation > 0
        bool sawChromaticTint = false;
        for (uint seed = 1; seed <= 50; seed++)
        {
            MuteArtColor.ApplyStrokeHsvJitter(160, 160, 160, hueJitter: 0.50f, saturationJitter: 0.45f, seed, out byte r1, out byte g1, out byte b1);
            MuteArtColor.ApplyStrokeHsvJitter(160, 160, 160, hueJitter: 0.50f, saturationJitter: 0.45f, seed, out byte r2, out byte g2, out byte b2);
            Assert.Equal((r1, g1, b1), (r2, g2, b2));
            if (r1 != g1 || g1 != b1)
            {
                sawChromaticTint = true;
            }
        }
        Assert.True(sawChromaticTint);
    }

    [Fact]
    public void MuteBrushPreset_ComputePreviewHashIncludesDefaultSize_AndDtoClampsMalformedInputs()
    {
        var preset = new MuteBrushPreset
        {
            Name = "Textured Wash Roundtrip",
            Kind = MuteBrushKind.SoftRound,
            DefaultSize = 24.0f,
            Size = 24.0f,
            Opacity = 0.65f,
            Flow = 0.45f,
            SpacingRatio = 0.14f,
            IsCustom = true,
            UsesPressureSize = true,
            UsesPressureOpacity = true,
            AccumulationMode = MuteBrushAccumulationMode.Wash,
            TipMask = MuteBrushTipMaskKind.FlatBristle,
            TipAspect = 0.38f,
            TipAngleDegrees = -25.0f,
            TipSharpness = 0.40f,
            TipRotation = MuteBrushTipRotationMode.StrokeAngle,
            Scatter = 0.22f,
            GrainKind = MuteBrushGrainKind.TorchonPaper,
            GrainScale = 1.35f,
            GrainStrength = 0.58f,
            GrainRandomOffset = false,
            GrainPressureTooth = true,
            HueJitter = 0.08f,
            SaturationJitter = 0.12f
        };

        int hash24 = preset.ComputePreviewHash();
        preset.DefaultSize = 48.0f;
        int hash48 = preset.ComputePreviewHash();
        Assert.NotEqual(hash24, hash48);

        preset.Size = 48.0f;
        string serializedJson = System.Text.Json.JsonSerializer.Serialize(preset, MuteStudioSettings.JsonOptions);
        var roundTripped = System.Text.Json.JsonSerializer.Deserialize<MuteBrushPreset>(serializedJson, MuteStudioSettings.JsonOptions)!;
        roundTripped.Sanitize("Brush", syncSizeToDefault: true);
        Assert.True(preset.DefinitionEquals(roundTripped));

        const string malformedJson = """
            {
              "Name": "   ",
              "Kind": "AlienBrush",
              "DefaultSize": -5.0,
              "Opacity": 9.0,
              "Flow": 1.0,
              "SpacingRatio": 0.0,
              "AccumulationMode": "Turbo",
              "TipMask": "MysteryTip",
              "TipAspect": 0.0,
              "TipAngleDegrees": -999.0,
              "TipSharpness": 5.0,
              "TipRotation": "SpinCycle",
              "Scatter": 99.0,
              "GrainKind": "Sandpaper",
              "GrainScale": 0.01,
              "GrainStrength": -2.0,
              "HueJitter": -0.5,
              "SaturationJitter": -1.0
            }
            """;

        var sanitized = System.Text.Json.JsonSerializer.Deserialize<MuteBrushPreset>(malformedJson, MuteStudioSettings.JsonOptions)!;
        sanitized.Flow = float.NaN;
        sanitized.SaturationJitter = float.PositiveInfinity;
        sanitized.Sanitize("Brush", syncSizeToDefault: true);
        Assert.Equal("Brush", sanitized.Name);
        Assert.Equal(MuteBrushKind.HardRound, sanitized.Kind);
        Assert.Equal(1.0f, sanitized.DefaultSize);
        Assert.Equal(1.0f, sanitized.Size);
        Assert.Equal(1.0f, sanitized.Opacity);
        Assert.Equal(1.0f, sanitized.Flow);
        Assert.Equal(0.03f, sanitized.SpacingRatio);
        Assert.Equal(MuteBrushAccumulationMode.BuildUp, sanitized.AccumulationMode);
        Assert.Equal(MuteBrushTipMaskKind.None, sanitized.TipMask);
        Assert.Equal(0.10f, sanitized.TipAspect);
        Assert.Equal(-180.0f, sanitized.TipAngleDegrees);
        Assert.Equal(1.0f, sanitized.TipSharpness);
        Assert.Equal(MuteBrushTipRotationMode.Fixed, sanitized.TipRotation);
        Assert.Equal(2.0f, sanitized.Scatter);
        Assert.Equal(MuteBrushGrainKind.None, sanitized.GrainKind);
        Assert.Equal(0.15f, sanitized.GrainScale);
        Assert.Equal(0.0f, sanitized.GrainStrength);
        Assert.Equal(0.0f, sanitized.HueJitter);
        Assert.Equal(0.0f, sanitized.SaturationJitter);
    }

    [Fact]
    public void ArtStudio_TabCloseIndexStabilityDirtyModalAndMidStrokeCancellation_PreserveActiveTabAndReleaseBaseBuffer()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_art_tabclose_stroke_" + Guid.NewGuid().ToString("N")[..8]);
        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);

        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

            var proj = MuteProject.LoadOrCreate(tempDir);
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

            app.SwitchWorkspaceTab(MuteWorkspaceTab.ArtStudio);

            // 1. Open 4 .mart tabs [T0, T1, T2, T3], select T2 (index 2), close T0 (index 0) -> ActiveTab remains T2 at index 1
            var t0 = app.ArtStudio.CreateNewArtTab(proj, "assets/sprites/t0.mart", 32, 32, transparentBackground: true);
            var t1 = app.ArtStudio.CreateNewArtTab(proj, "assets/sprites/t1.mart", 32, 32, transparentBackground: true);
            var t2 = app.ArtStudio.CreateNewArtTab(proj, "assets/sprites/t2.mart", 32, 32, transparentBackground: true);
            var t3 = app.ArtStudio.CreateNewArtTab(proj, "assets/sprites/t3.mart", 32, 32, transparentBackground: true);
            Assert.Equal(4, app.ArtStudio.Tabs.Count);

            app.ArtStudio.ActiveTabIndex = 2;
            Assert.Same(t2, app.ArtStudio.ActiveTab);

            app.ArtStudio.CloseArtTabAt(0, renderer);
            Assert.Equal(3, app.ArtStudio.Tabs.Count);
            Assert.Equal(1, app.ArtStudio.ActiveTabIndex);
            Assert.Same(t2, app.ArtStudio.ActiveTab);
            Assert.Same(t1, app.ArtStudio.Tabs[0]);
            Assert.Same(t3, app.ArtStudio.Tabs[2]);

            // 2. Closing a dirty .mart tab via RequestCloseArtTabAt prompts unsaved changes modal instead of silent discard
            t1.MarkEdited();
            Assert.True(t1.IsDirty);
            app.RequestCloseArtTabAt(0);
            Assert.True(app.HasPendingDirtyConfirmation);
            Assert.Equal(3, app.ArtStudio.Tabs.Count);

            // Cancel keeps dirty tab open
            app.ResolvePendingDirtyConfirmation(DirtyModalResolution.Cancel);
            Assert.False(app.HasPendingDirtyConfirmation);
            Assert.Equal(3, app.ArtStudio.Tabs.Count);
            Assert.Same(t1, app.ArtStudio.Tabs[0]);

            // Ctrl+W on dirty active tab (t2) also routes through dirty confirmation; SaveAndContinue exports & closes
            t2.MarkEdited();
            string t2Companion = Path.ChangeExtension(t2.FullPath, ".png");
            if (File.Exists(t2Companion))
                File.Delete(t2Companion);

            app.ArtStudio.ProcessKey(
                GlfwKey.W,
                GlfwModifier.Control,
                proj,
                renderer,
                onAssetsChanged: () => { },
                onStatusMessage: _ => { },
                onRequestCloseTab: app.RequestCloseArtTabAt);
            Assert.True(app.HasPendingDirtyConfirmation);
            Assert.Contains(t2, app.ArtStudio.Tabs);

            app.ResolvePendingDirtyConfirmation(DirtyModalResolution.SaveAndContinue);
            Assert.False(app.HasPendingDirtyConfirmation);
            Assert.DoesNotContain(t2, app.ArtStudio.Tabs);
            Assert.True(File.Exists(t2Companion));

            // Discard closes dirty tab t1 without saving
            app.RequestCloseArtTabAt(0);
            Assert.True(app.HasPendingDirtyConfirmation);
            app.ResolvePendingDirtyConfirmation(DirtyModalResolution.Discard);
            Assert.Single(app.ArtStudio.Tabs);
            Assert.Same(t3, app.ArtStudio.ActiveTab);

            // 3. Mid-stroke cancellation across tab switch, tool switch, workspace switch, and Ctrl+Z Undo
            var t4 = app.ArtStudio.CreateNewArtTab(proj, "assets/sprites/t4.mart", 32, 32, transparentBackground: true);
            int washIdx = -1;
            for (int i = 0; i < app.ArtStudio.BrushPresets.Count; i++)
            {
                if (app.ArtStudio.BrushPresets[i].AccumulationMode == MuteBrushAccumulationMode.Wash)
                {
                    washIdx = i;
                    break;
                }
            }
            Assert.True(washIdx >= 0);
            app.ArtStudio.ActivePresetIndex = washIdx;
            app.ArtStudio.SelectedTool = MuteArtTool.Brush;

            // (a) Tab switch mid-stroke cancels stroke & clears BaseLayerRgba
            Assert.True(app.ArtStudio.BeginBrushStrokeAtCanvas(t4, new float2(16, 16)));
            Assert.True(app.ArtStudio.IsStrokeActive);
            Assert.NotNull(app.ArtStudio.ActiveStrokeBaseLayerRgba);
            app.ArtStudio.ActiveTabIndex = 0;
            Assert.False(app.ArtStudio.IsStrokeActive);
            Assert.Null(app.ArtStudio.ActiveStrokeBaseLayerRgba);

            // (b) Tool switch mid-stroke cancels stroke & clears BaseLayerRgba
            Assert.True(app.ArtStudio.BeginBrushStrokeAtCanvas(t3, new float2(16, 16)));
            Assert.True(app.ArtStudio.IsStrokeActive);
            Assert.NotNull(app.ArtStudio.ActiveStrokeBaseLayerRgba);
            app.ArtStudio.SelectedTool = MuteArtTool.Fill;
            Assert.False(app.ArtStudio.IsStrokeActive);
            Assert.Null(app.ArtStudio.ActiveStrokeBaseLayerRgba);

            // (c) Ctrl+Z Undo mid-stroke cancels stroke & clears BaseLayerRgba
            app.ArtStudio.SelectedTool = MuteArtTool.Brush;
            Assert.True(app.ArtStudio.BeginBrushStrokeAtCanvas(t3, new float2(16, 16)));
            Assert.True(app.ArtStudio.IsStrokeActive);
            Assert.NotNull(app.ArtStudio.ActiveStrokeBaseLayerRgba);
            app.ArtStudio.ProcessKey(
                GlfwKey.Z,
                GlfwModifier.Control,
                proj,
                renderer,
                onAssetsChanged: () => { },
                onStatusMessage: _ => { });
            Assert.False(app.ArtStudio.IsStrokeActive);
            Assert.Null(app.ArtStudio.ActiveStrokeBaseLayerRgba);

            // (d) Workspace tab switch mid-stroke cancels stroke & clears BaseLayerRgba
            Assert.True(app.ArtStudio.BeginBrushStrokeAtCanvas(t3, new float2(16, 16)));
            Assert.True(app.ArtStudio.IsStrokeActive);
            Assert.NotNull(app.ArtStudio.ActiveStrokeBaseLayerRgba);
            app.SwitchWorkspaceTab(MuteWorkspaceTab.StoryWriting);
            Assert.False(app.ArtStudio.IsStrokeActive);
            Assert.Null(app.ArtStudio.ActiveStrokeBaseLayerRgba);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ArtLayersPanel_StructuralActionsDuringFloatingTransform_AutoCommitMovedPixelsInsteadOfMergingHole()
    {
        static OpenArtTab CreateTabWithFloatingMovedSquare(out MuteArtLayer baseLayer, out MuteArtLayer topLayer)
        {
            var doc = new MuteArtDocument(32, 32, createDefaultLayer: true);
            baseLayer = doc.GetActiveLayer()!;
            topLayer = doc.AddNewLayer("Floating Top");
            var tab = new OpenArtTab("floating_transform_test.mart", doc);

            // Paint a solid green 4x4 square at (2, 2)..(5, 5) on topLayer
            for (int y = 2; y <= 5; y++)
            {
                for (int x = 2; x <= 5; x++)
                {
                    int idx = (y * 32 + x) * 4;
                    topLayer.PixelsRgba[idx] = 20;
                    topLayer.PixelsRgba[idx + 1] = 220;
                    topLayer.PixelsRgba[idx + 2] = 60;
                    topLayer.PixelsRgba[idx + 3] = 255;
                }
            }

            // Select (2, 2)..(5, 5), begin transform, and move floating buffer to (18, 18)..(21, 21)
            MuteArtRasterizer.ApplyRectangularSelection(tab.SelectionMask, 32, 32, 2, 2, 5, 5, MuteSelectionCombineMode.Replace);
            tab.RefreshHasActiveSelection();
            Assert.True(tab.BeginTransform());
            Assert.True(tab.IsTransforming);

            tab.TransformDestPos = new float2(18.0f, 18.0f);
            tab.UpdateTransformPreview(MuteResampleFilter.NearestNeighbor);
            return tab;
        }

        // 1. Merge Down while transforming commits moved pixels onto topLayer BEFORE merging into baseLayer
        {
            var tab = CreateTabWithFloatingMovedSquare(out var baseLayer, out _);
            Assert.True(ArtLayersPanel.TryMergeActiveLayerDown(tab, transformFilter: MuteResampleFilter.NearestNeighbor));
            Assert.False(tab.IsTransforming);
            Assert.Single(tab.Document.Layers);

            int movedIdx = (19 * 32 + 19) * 4;
            int oldHoleIdx = (3 * 32 + 3) * 4;
            Assert.Equal(220, baseLayer.PixelsRgba[movedIdx + 1]);
            Assert.Equal(255, baseLayer.PixelsRgba[movedIdx + 3]);
            Assert.Equal(0, baseLayer.PixelsRgba[oldHoleIdx + 3]);
        }

        // 2. Add Paint Layer while transforming commits transform cleanly
        {
            var tab = CreateTabWithFloatingMovedSquare(out _, out var topLayer);
            var added = ArtLayersPanel.AddPaintLayer(tab, MuteResampleFilter.NearestNeighbor);
            Assert.False(tab.IsTransforming);
            Assert.Equal(added.Id, tab.Document.ActiveLayerId);
            Assert.Equal(255, topLayer.PixelsRgba[(19 * 32 + 19) * 4 + 3]);
        }

        // 3. Add Layer Group while transforming commits transform cleanly
        {
            var tab = CreateTabWithFloatingMovedSquare(out _, out var topLayer);
            var grp = ArtLayersPanel.AddLayerGroup(tab, MuteResampleFilter.NearestNeighbor);
            Assert.False(tab.IsTransforming);
            Assert.True(grp.IsGroup);
            Assert.Equal(255, topLayer.PixelsRgba[(19 * 32 + 19) * 4 + 3]);
        }

        // 4. Delete Active Layer while transforming commits/clears transform so no dangling TransformLayerId remains
        {
            var tab = CreateTabWithFloatingMovedSquare(out var baseLayer, out _);
            Assert.True(ArtLayersPanel.TryDeleteActiveLayer(tab, transformFilter: MuteResampleFilter.NearestNeighbor));
            Assert.False(tab.IsTransforming);
            Assert.Equal(-1, tab.TransformLayerId);
            Assert.Single(tab.Document.Layers);
            Assert.Equal(baseLayer.Id, tab.Document.ActiveLayerId);
        }
    }

    [Fact]
    public void MuteBrushStrokeContext_EndStrokeClearsJitterColorAndWashEraserCapsAtCeiling()
    {
        // Part 1: Reused MuteBrushStrokeContext after EndStroke() must not bleed jittered RGB onto standalone dabs
        var ctx = new MuteBrushStrokeContext();
        var jitterPreset = new MuteBrushPreset
        {
            Name = "Jitter Test",
            Kind = MuteBrushKind.HardRound,
            DefaultSize = 10.0f,
            Size = 10.0f,
            Opacity = 1.0f,
            Flow = 1.0f,
            HueJitter = 0.50f,
            SaturationJitter = 0.50f
        };

        byte[] strokeBuf = new byte[32 * 32 * 4];
        ctx.BeginStroke(jitterPreset, 32, 32, r: 30, g: 100, b: 220, explicitSeed: 42u);
        Assert.True(ctx.HasStrokeColor);
        MuteArtRasterizer.StampBrushDabWithBounds(
            strokeBuf, 32, 32, 16, 16, jitterPreset, 1.0f,
            r: 30, g: 100, b: 220, isEraser: false, selectionMask: default, strokeContext: ctx);

        ctx.EndStroke();
        Assert.False(ctx.HasStrokeColor);

        // Standalone dab with pure red (255, 0, 0) using a non-jitter preset and passing strokeContext: ctx without BeginStroke
        var cleanPreset = new MuteBrushPreset
        {
            Name = "Clean Hard Round",
            Kind = MuteBrushKind.HardRound,
            DefaultSize = 10.0f,
            Size = 10.0f,
            Opacity = 1.0f,
            Flow = 1.0f
        };
        byte[] standaloneBuf = new byte[32 * 32 * 4];
        MuteArtRasterizer.StampBrushDabWithBounds(
            standaloneBuf, 32, 32, 16, 16, cleanPreset, 1.0f,
            r: 255, g: 0, b: 0, isEraser: false, selectionMask: default, strokeContext: ctx);

        int centerIdx = (16 * 32 + 16) * 4;
        Assert.Equal(255, standaloneBuf[centerIdx]);
        Assert.Equal(0, standaloneBuf[centerIdx + 1]);
        Assert.Equal(0, standaloneBuf[centerIdx + 2]);
        Assert.Equal(255, standaloneBuf[centerIdx + 3]);

        // Part 2: Wash mode + isEraser=true caps alpha removal at stroke Opacity ceiling instead of compounding to 0
        byte[] washEraseBuf = new byte[32 * 32 * 4];
        for (int i = 0; i < washEraseBuf.Length; i += 4)
        {
            washEraseBuf[i] = 80;
            washEraseBuf[i + 1] = 140;
            washEraseBuf[i + 2] = 220;
            washEraseBuf[i + 3] = 200; // Initial alpha = 200
        }

        var washPreset = new MuteBrushPreset
        {
            Name = "Wash Eraser",
            Kind = MuteBrushKind.HardRound,
            DefaultSize = 12.0f,
            Size = 12.0f,
            Opacity = 0.40f,
            Flow = 1.0f,
            AccumulationMode = MuteBrushAccumulationMode.Wash
        };

        byte[] preStrokeSnapshot = (byte[])washEraseBuf.Clone();
        ctx.BeginStroke(washPreset, 32, 32, r: 0, g: 0, b: 0, preStrokeLayerRgba: preStrokeSnapshot);
        for (int dab = 0; dab < 10; dab++)
        {
            MuteArtRasterizer.StampBrushDabWithBounds(
                washEraseBuf, 32, 32, 16, 16, washPreset, 1.0f,
                r: 0, g: 0, b: 0, isEraser: true, selectionMask: default, strokeContext: ctx);
        }
        ctx.EndStroke();

        // 200 * (1 - 0.40) = 120; must hold steady around 120 rather than compounding down toward 0!
        byte resultingAlpha = washEraseBuf[centerIdx + 3];
        Assert.InRange(resultingAlpha, (byte)116, (byte)124);
    }
}

file static class OpenArtTabTestExtensions
{
    public static void SaveIfNeededForTest(this OpenArtTab tab, MuteProject project)
    {
        tab.Document.Save(tab.FullPath);
        MuteArtCompanionExporter.ExportCompanionImage(tab.Document, tab.FullPath, project.Settings.ArtExportFormat);
        tab.IsDirty = false;
        project.RefreshAssetRegistry();
    }
}
