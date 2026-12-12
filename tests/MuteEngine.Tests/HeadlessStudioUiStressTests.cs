using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Studio.Assets;
using MuteEngine.Runtime.Audio;
using MuteEngine.Studio.Editor;
using MuteEngine.Studio.Editor.Panels;
using MuteEngine.Runtime.Rendering;
using MuteEngine.Studio.Settings;

namespace MuteEngine.Tests;

internal sealed class HeadlessMockRenderer : IMuteRenderer
{
    private MuteDrawStageCallback? _pendingStageCallback;
    private int2 _pendingStageSize;

    public string BackendName => "HeadlessMock";
    public int2 FramebufferSize { get; set; } = new(1440, 840);
    public int2 LastOffscreenStageSize { get; private set; }
    public int OffscreenStageRenderCount { get; private set; }
    public Dictionary<string, int2> CustomTextureDimensions { get; } = new(StringComparer.OrdinalIgnoreCase);

    public MuteStageRenderTarget AcquireStageRenderTarget(int width, int height, MuteDrawStageCallback drawStageCallback)
    {
        int targetW = Math.Clamp(width, 16, 4096);
        int targetH = Math.Clamp(height, 16, 4096);
        _pendingStageCallback = drawStageCallback;
        _pendingStageSize = new int2(targetW, targetH);
        LastOffscreenStageSize = _pendingStageSize;

        return new MuteStageRenderTarget(
            IsValid: true,
            TextureRef: new ImTextureRef { _TexID = new ImTextureID(2) },
            Width: targetW,
            Height: targetH,
            Uv0: new float2(0.0f, 0.0f),
            Uv1: new float2(1.0f, 1.0f));
    }

    public bool TryGetOrLoadTexture(string fullPath, out MuteGpuTexture texture)
    {
        if (File.Exists(fullPath))
        {
            int w = 300;
            int h = 480;
            string norm = Path.GetFullPath(fullPath);
            if (CustomTextureDimensions.TryGetValue(norm, out var dims))
            {
                w = dims.X;
                h = dims.Y;
            }
            texture = new MuteGpuTexture(
                new ImTextureRef { _TexID = new ImTextureID(1) },
                w,
                h,
                File.GetLastWriteTimeUtc(fullPath));
            return true;
        }
        texture = default;
        return false;
    }

    public int DynamicRegionUploadCount { get; private set; }
    public int4 LastDynamicUploadRegion { get; private set; }
    public Dictionary<string, int4> LastDynamicUploadRegionByKey { get; } = new(StringComparer.Ordinal);
    public int InvalidatedTextureCount { get; private set; }

    public bool TryUpdateDynamicTexture(string key, int width, int height, ReadOnlySpan<byte> rgbaPixels, out MuteGpuTexture texture) =>
        TryUpdateDynamicTextureRegion(key, width, height, rgbaPixels, 0, 0, width, height, out texture);

    public bool TryUpdateDynamicTextureRegion(
        string key,
        int fullWidth,
        int fullHeight,
        ReadOnlySpan<byte> fullRgbaPixels,
        int dirtyX,
        int dirtyY,
        int dirtyWidth,
        int dirtyHeight,
        out MuteGpuTexture texture)
    {
        if (string.IsNullOrEmpty(key) || fullWidth <= 0 || fullHeight <= 0 || fullRgbaPixels.Length < fullWidth * fullHeight * 4)
        {
            texture = default;
            return false;
        }

        CustomTextureDimensions["__dyn__:" + key] = new int2(fullWidth, fullHeight);
        DynamicRegionUploadCount++;
        var region = new int4(dirtyX, dirtyY, dirtyWidth, dirtyHeight);
        LastDynamicUploadRegion = region;
        LastDynamicUploadRegionByKey[key] = region;
        texture = new MuteGpuTexture(
            new ImTextureRef { _TexID = new ImTextureID(3) },
            fullWidth,
            fullHeight,
            DateTime.UtcNow);
        return true;
    }

    public void RemoveDynamicTexture(string key)
    {
        if (!string.IsNullOrEmpty(key))
            CustomTextureDimensions.Remove("__dyn__:" + key);
    }

    public void InvalidateTexture(string fullPath)
    {
        if (!string.IsNullOrWhiteSpace(fullPath))
            InvalidatedTextureCount++;
    }

    public int PrunedTextureCacheCount { get; private set; }
    public void PruneStaleFileTextures() => PrunedTextureCacheCount++;

    public int ClearedTextureCacheCount { get; private set; }
    public void ClearTextureCache() => ClearedTextureCacheCount++;

    public void RenderFrame(Action buildImGuiAction)
    {
        _pendingStageCallback = null;
        _pendingStageSize = default;

        var io = ImGui.GetIO();
        io.DisplaySize = new float2(Math.Max(0, FramebufferSize.X), Math.Max(0, FramebufferSize.Y));
        io.DeltaTime = 1.0f / 60.0f;

        ImGui.NewFrame();
        ImString.SharedStorage.Reset();

        buildImGuiAction();

        if (_pendingStageCallback != null && _pendingStageSize.X > 0 && _pendingStageSize.Y > 0)
        {
            MuteImGuiRenderHost.RecordOffscreenStageWindow(
                _pendingStageSize.X,
                _pendingStageSize.Y,
                default,
                _pendingStageCallback);
            OffscreenStageRenderCount++;
        }

        ImGui.Render();
    }

    public void Dispose() { }
}

[Collection("HeadlessImGui")]
public sealed class HeadlessStudioUiStressTests
{
    [Fact]
    public void HeadlessUi_TypingAsterisksDirectivesAutocompleteAndBackspacingToEmpty_NeverCrashes()
    {
        RunInHeadlessStudio((app, _) =>
        {
            // Step 2 warmup frames so ImGui settles window layout
            app.StepFrame();
            app.StepFrame();

            // 1. Type '*' directly on a fresh line (exact user crash scenario)
            app.EnqueueKey(GlfwKey.End);
            app.EnqueueKey(GlfwKey.Enter);
            app.EnqueueChar('*');
            app.StepFrame();

            // 2. Accept autocomplete via Tab, close '*', add quote, type second '*'
            app.EnqueueKey(GlfwKey.Tab);
            app.StepFrame();
            app.EnqueueText("annoyed* \"Live headless test.\" *");
            app.StepFrame();
            app.EnqueueChar('*');
            app.StepFrame();

            // 3. Scrub up and down across the whole document
            for (int i = 0; i < 25; i++)
            {
                app.EnqueueKey(GlfwKey.Up);
                app.StepFrame();
            }
            for (int i = 0; i < 25; i++)
            {
                app.EnqueueKey(GlfwKey.Down);
                app.StepFrame();
            }

            // 4. Backspace & Delete the entire file down to an empty single line and type '*' again
            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("a");
            tab.CursorLine = 0;
            tab.CursorCol = 1;
            app.EnqueueKey(GlfwKey.Backspace);
            app.StepFrame();
            app.EnqueueKey(GlfwKey.Backspace);
            app.EnqueueKey(GlfwKey.Delete);
            app.EnqueueChar('*');
            app.StepFrame();

            Assert.Equal("**", app.ActiveTab!.GetFullText());
        });
    }

    [Fact]
    public void HeadlessUi_ScriptEditorScrollbars_OnlyActivateWhenContentOverflowsAndAutoScrollWithCursor()
    {
        RunInHeadlessStudio((app, _) =>
        {
            app.Settings.EditorWordWrap = false;
            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            tab.Lines.Add("mina \"Short line.\"");
            tab.CursorLine = 0;
            tab.CursorCol = 0;

            // Step 3 frames so ImGui updates child window ContentSize and ScrollMax
            app.StepFrame();
            app.StepFrame();
            app.StepFrame();

            Assert.Equal(0.0f, app.ScriptEditor.LastScrollMaxX);
            Assert.Equal(0.0f, app.ScriptEditor.LastScrollMaxY);

            // Now add 80 lines and a 200-char line to force both vertical and horizontal overflow
            for (int i = 0; i < 80; i++)
            {
                tab.Lines.Add($"mina \"Line {i} dialogue text.\"");
            }
            tab.Lines.Add("mina \"" + new string('W', 200) + "\"");

            app.StepFrame();
            app.StepFrame();

            Assert.True(app.ScriptEditor.LastScrollMaxX > 0.0f);
            Assert.True(app.ScriptEditor.LastScrollMaxY > 0.0f);

            // Move cursor to the last line and end of the 200-char line
            tab.CursorLine = tab.Lines.Count - 1;
            app.EnqueueKey(GlfwKey.End);
            app.StepFrame();
            app.StepFrame();

            Assert.True(app.ScriptEditor.LastScrollY > 0.0f);
            Assert.True(app.ScriptEditor.LastScrollX > 0.0f);

            // Pressing Home should snap horizontal scroll back to 0
            app.EnqueueKey(GlfwKey.Home);
            app.StepFrame();
            app.StepFrame();

            Assert.Equal(0.0f, app.ScriptEditor.LastScrollX);
        });
    }

    [Fact]
    public void HeadlessUi_WordWrap_WrapsLongLinesIntoVisualRowsAndNavigatesVertically()
    {
        RunInHeadlessStudio((app, _) =>
        {
            app.Settings.EditorWordWrap = true;
            app.Settings.DiagnosticsWordWrap = true;

            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            tab.Lines.Add("\tmina \"" + string.Join(" ", Enumerable.Repeat("wrapped_dialogue_segment", 12)) + "\"");
            tab.Lines.Add("\tmina \"Next logical line.\"");
            tab.CursorLine = 1;
            tab.CursorCol = 1; // At 'm' of mina (visual column 2 due to leading '\t')

            app.StepFrame();
            app.StepFrame();

            // Horizontal scrollbar must remain inactive when Word Wrap is enabled
            Assert.Equal(0.0f, app.ScriptEditor.LastScrollMaxX);

            // Logical line 1 (300+ chars, indented by 1 tab = 2 visual cols) should wrap into multiple visual sub-rows with hanging indent
            var line1SubRows = app.ScriptEditor.LastVisualRows.Where(r => r.LogicalLine == 1).ToList();
            Assert.True(line1SubRows.Count >= 3);
            Assert.True(line1SubRows[0].IsFirstSubRow);
            Assert.Equal(0, line1SubRows[0].WrapIndentVisualCols);
            Assert.Equal(1, line1SubRows[0].IndentLevel);
            Assert.False(line1SubRows[1].IsFirstSubRow);
            Assert.Equal(ScriptEditorPanel.EditorTabSize, line1SubRows[1].WrapIndentVisualCols);
            Assert.Equal(1, line1SubRows[1].IndentLevel);
            Assert.True(line1SubRows[^1].IsLastSubRow);

            // Pressing Down from col 1 (screen visual col 2) should land on StartCol of sub-row 1 (which is also at screen visual col 2 due to hanging indent!)
            app.EnqueueKey(GlfwKey.Down);
            app.StepFrame();

            Assert.Equal(1, tab.CursorLine);
            Assert.Equal(line1SubRows[1].StartCol, tab.CursorCol);

            // Pressing Up should return to col 1 (screen visual col 2) on sub-row 0 of LogicalLine 1
            app.EnqueueKey(GlfwKey.Up);
            app.StepFrame();

            Assert.Equal(1, tab.CursorLine);
            Assert.Equal(1, tab.CursorCol);

            // Also verify opening the Studio Settings modal works cleanly
            app.TriggerStudioSettingsModal();
            app.StepFrame();
            app.StepFrame();
        });
    }

    [Fact]
    public void HeadlessUi_Selection_CopyCutPaste_UndoRedo_WordJump_AndLineUtilities()
    {
        RunInHeadlessStudio((app, _) =>
        {
            string clipboardBuffer = string.Empty;
            app.ClipboardProvider = () => clipboardBuffer;
            app.ClipboardSetter = text => clipboardBuffer = text;

            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            tab.Lines.Add("mina \"First line.\"");
            tab.Lines.Add("mina \"Second line.\"");
            tab.CursorLine = 0;
            tab.CursorCol = 0;
            tab.ClearSelection();

            app.StepFrame();

            // 1. Word jump (Ctrl+Right) past "char " to "mina", then select "mina" with Ctrl+Shift+Right
            app.EnqueueKey(GlfwKey.Right, GlfwModifier.Control);
            app.EnqueueKey(GlfwKey.Right, GlfwModifier.Control | GlfwModifier.Shift);
            app.StepFrame();

            Assert.True(tab.HasSelection);
            Assert.Equal("mina", tab.GetSelectedText().TrimEnd());

            // 2. Copy selection (Ctrl+C)
            tab.SelectionAnchorLine = 0;
            tab.SelectionAnchorCol = 5;
            tab.CursorLine = 0;
            tab.CursorCol = 9;
            app.EnqueueKey(GlfwKey.C, GlfwModifier.Control);
            app.StepFrame();
            Assert.Equal("mina", clipboardBuffer);

            // 3. Smart wrap selection with '*'
            app.EnqueueChar('*');
            app.StepFrame();
            Assert.Equal("char *mina* = \"Mina\"", tab.Lines[0]);

            // 4. Undo (Ctrl+Z) restores "char mina = \"Mina\"", Redo (Ctrl+Y) reapplies "*mina*"
            app.EnqueueKey(GlfwKey.Z, GlfwModifier.Control);
            app.StepFrame();
            Assert.Equal("char mina = \"Mina\"", tab.Lines[0]);

            app.EnqueueKey(GlfwKey.Y, GlfwModifier.Control);
            app.StepFrame();
            Assert.Equal("char *mina* = \"Mina\"", tab.Lines[0]);

            app.EnqueueKey(GlfwKey.Z, GlfwModifier.Control);
            app.StepFrame();

            // 5. Toggle line comment (Ctrl+/) on and off
            tab.ClearSelection();
            tab.CursorLine = 1;
            tab.CursorCol = 0;
            app.EnqueueKey(GlfwKey.Slash, GlfwModifier.Control);
            app.StepFrame();
            Assert.Equal("// mina \"First line.\"", tab.Lines[1]);

            app.EnqueueKey(GlfwKey.Slash, GlfwModifier.Control);
            app.StepFrame();
            Assert.Equal("mina \"First line.\"", tab.Lines[1]);

            // 6. Move line down (Alt+Down) and back up (Alt+Up)
            app.EnqueueKey(GlfwKey.Down, GlfwModifier.Alt);
            app.StepFrame();
            Assert.Equal("mina \"Second line.\"", tab.Lines[1]);
            Assert.Equal("mina \"First line.\"", tab.Lines[2]);

            app.EnqueueKey(GlfwKey.Up, GlfwModifier.Alt);
            app.StepFrame();
            Assert.Equal("mina \"First line.\"", tab.Lines[1]);
            Assert.Equal("mina \"Second line.\"", tab.Lines[2]);

            // 7. Duplicate line (Ctrl+D)
            app.EnqueueKey(GlfwKey.D, GlfwModifier.Control);
            app.StepFrame();
            Assert.Equal(4, tab.Lines.Count);
            Assert.Equal("mina \"First line.\"", tab.Lines[2]);

            // 8. Indent and unindent (Tab / Shift+Tab uses 2-space rendered '\t')
            tab.SelectWordAt(2, 0);
            app.EnqueueKey(GlfwKey.Tab);
            app.StepFrame();
            Assert.StartsWith("\tmina", tab.Lines[2]);

            app.EnqueueKey(GlfwKey.Tab, GlfwModifier.Shift);
            app.StepFrame();
            Assert.Equal("mina \"First line.\"", tab.Lines[2]);

            // 9. Select All (Ctrl+A), Cut (Ctrl+X), and Paste (Ctrl+V)
            app.EnqueueKey(GlfwKey.A, GlfwModifier.Control);
            app.EnqueueKey(GlfwKey.X, GlfwModifier.Control);
            app.StepFrame();
            Assert.Single(tab.Lines);
            Assert.Equal(string.Empty, tab.Lines[0]);
            Assert.Contains("First line.", clipboardBuffer);

            app.EnqueueKey(GlfwKey.V, GlfwModifier.Control);
            app.StepFrame();
            Assert.Equal(4, tab.Lines.Count);
        });
    }

    [Fact]
    public void CompletionProvider_TriggerZones_SpeakerFiltering_AndAliases_WorkAccurately()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_completion_unit_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var proj = MuteProject.LoadOrCreate(tempDir);
            MuteEngine.Studio.Assets.MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(proj);

            // Add a distinct sprite expression only for 'mute' so we can verify speaker-scoped filtering
            File.WriteAllBytes(Path.Combine(proj.SpritesDirectory, "mute_stoic.png"), [1, 2, 3, 4]);
            proj.RefreshAssetRegistry();

            string script = string.Join("\n",
            [
                "char mina = \"Mina\"",
                "char mute = \"Mute\"",
                "// mina *expression.",
                "mina \"Hello *expression.annoyed\"",
                "mina *expression.",
                "mute *expression.",
                "*",
                "mina *"
            ]);

            var parsed = MuteParserAndLinter.ParseAndLint(script, Path.Combine(proj.ScriptsDirectory, "main.mute"), proj);
            string[] lines = script.Split('\n');

            // 1. Inside comment (line 2): must stay completely silent
            var commentItems = MuteCompletionProvider.GetCompletions(parsed, lines, 2, lines[2].Length, proj);
            Assert.Empty(commentItems);

            // 2. Inside dialogue string "..." (line 3): must stay completely silent
            var stringItems = MuteCompletionProvider.GetCompletions(parsed, lines, 3, lines[3].Length - 1, proj);
            Assert.Empty(stringItems);

            // 3. Speaker-scoped expressions for 'mina' (line 4: `mina *expression.`)
            var minaExprs = MuteCompletionProvider.GetCompletions(parsed, lines, 4, lines[4].Length, proj);
            Assert.NotEmpty(minaExprs);
            Assert.Contains(minaExprs, x => x.Label == "annoyed");
            Assert.Contains(minaExprs, x => x.Label == "smirk");
            Assert.DoesNotContain(minaExprs, x => x.Label == "stoic");

            // 4. Speaker-scoped expressions for 'mute' (line 5: `mute *expression.`)
            var muteExprs = MuteCompletionProvider.GetCompletions(parsed, lines, 5, lines[5].Length, proj);
            Assert.Contains(muteExprs, x => x.Label == "stoic");
            Assert.DoesNotContain(muteExprs, x => x.Label == "smirk");

            // 5. Stage-first priority when line has NO speaker (line 6: `*` after blank/speakerless context)
            // Note: line 6 immediately follows line 5, let's test a speakerless line after a blank line
            string[] stageLines = ["char mina = \"Mina\"", "", "*", "mina *"];
            var stageParsed = MuteParserAndLinter.ParseAndLint(string.Join("\n", stageLines), "main.mute", proj);

            var noSpeakerCats = MuteCompletionProvider.GetCompletions(stageParsed, stageLines, 2, 1, proj);
            Assert.NotEmpty(noSpeakerCats);
            Assert.Equal("bg.", noSpeakerCats[0].Label);

            var withSpeakerCats = MuteCompletionProvider.GetCompletions(stageParsed, stageLines, 3, stageLines[3].Length, proj);
            Assert.NotEmpty(withSpeakerCats);
            Assert.Equal("expression.", withSpeakerCats[0].Label);

            // 6. Space-separated directive chaining inside *...* and illegal space after '.' suppression
            string[] spaceLines = ["char mina = \"Mina\"", "mina *expression.annoyed ", "mina *expression. "];
            var spaceParsed = MuteParserAndLinter.ParseAndLint(string.Join("\n", spaceLines), "main.mute", proj);

            var nextDirectiveCats = MuteCompletionProvider.GetCompletions(spaceParsed, spaceLines, 1, spaceLines[1].Length, proj);
            Assert.NotEmpty(nextDirectiveCats);
            Assert.Equal("expression.", nextDirectiveCats[0].Label);

            var illegalSpaceAfterDot = MuteCompletionProvider.GetCompletions(spaceParsed, spaceLines, 2, spaceLines[2].Length, proj);
            Assert.Empty(illegalSpaceAfterDot);

            // 7. Post-directive speaker completions (`*show.mina* mu`), `show.<char>` expression scoping, and indentation continuation
            string[] newSyntaxLines =
            [
                "char mina = \"Mina\"",
                "char mute = \"Mute\"",
                "*show.mina* mu",
                "*show.mina expression.",
                "mina \"Hello\"",
                "  *",
                "*"
            ];
            var newSyntaxParsed = MuteParserAndLinter.ParseAndLint(string.Join("\n", newSyntaxLines), "main.mute", proj);

            var postDirSpeaker = MuteCompletionProvider.GetCompletions(newSyntaxParsed, newSyntaxLines, 2, newSyntaxLines[2].Length, proj);
            Assert.Contains(postDirSpeaker, x => x.Label == "mute");
            Assert.DoesNotContain(postDirSpeaker, x => x.Label == "char");

            var showScopedExprs = MuteCompletionProvider.GetCompletions(newSyntaxParsed, newSyntaxLines, 3, newSyntaxLines[3].Length, proj);
            Assert.Contains(showScopedExprs, x => x.Label == "annoyed");
            Assert.DoesNotContain(showScopedExprs, x => x.Label == "stoic");

            var indentedContinuationCats = MuteCompletionProvider.GetCompletions(newSyntaxParsed, newSyntaxLines, 5, newSyntaxLines[5].Length, proj);
            Assert.Equal("expression.", indentedContinuationCats[0].Label);

            var unindentedResetCats = MuteCompletionProvider.GetCompletions(newSyntaxParsed, newSyntaxLines, 6, newSyntaxLines[6].Length, proj);
            Assert.Equal("bg.", unindentedResetCats[0].Label);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void HeadlessUi_IntelliSensePopup_ChainsCategoryToTarget_NavigatesWithTabShiftTabAndArrows_AndAcceptsOnEnter()
    {
        RunInHeadlessStudio((app, _) =>
        {
            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            tab.Lines.Add("char mute = \"Mute\"");
            tab.Lines.Add("");
            tab.CursorLine = 2;
            tab.CursorCol = 0;
            tab.ClearSelection();

            app.StepFrame();

            // 1. Type "mi" at start of line 2 -> popup suggests "mina"
            app.EnqueueText("mi");
            app.StepFrame();

            Assert.True(app.ScriptEditor.IsCompletionPopupOpen);
            Assert.Equal("mina", app.ScriptEditor.ActiveCompletions[0].Label);

            // Accept "mina " via Enter -> popup closes automatically
            app.EnqueueKey(GlfwKey.Enter);
            app.StepFrame();

            Assert.Equal("mina ", tab.Lines[2]);
            Assert.False(app.ScriptEditor.IsCompletionPopupOpen);

            // 2. Type "*" -> popup opens with "expression." first (since 'mina' is the active speaker)
            app.EnqueueChar('*');
            app.StepFrame();

            Assert.True(app.ScriptEditor.IsCompletionPopupOpen);
            Assert.Equal("expression.", app.ScriptEditor.ActiveCompletions[0].Label);
            Assert.Equal(0, app.ScriptEditor.SelectedCompletionIndex);

            // Navigate suggestions with Tab (+1) and Shift+Tab (-1)
            app.EnqueueKey(GlfwKey.Tab);
            app.StepFrame();
            Assert.Equal(1, app.ScriptEditor.SelectedCompletionIndex);

            app.EnqueueKey(GlfwKey.Tab, GlfwModifier.Shift);
            app.StepFrame();
            Assert.Equal(0, app.ScriptEditor.SelectedCompletionIndex);

            // 3. Accept "expression." via Enter -> chains immediately into mina's expressions ("annoyed", "neutral", "smirk") inside auto-closed *...*!
            app.EnqueueKey(GlfwKey.Enter);
            app.StepFrame();

            Assert.Equal("mina *expression.*", tab.Lines[2]);
            Assert.True(app.ScriptEditor.IsCompletionPopupOpen);
            Assert.Equal("annoyed", app.ScriptEditor.ActiveCompletions[0].Label);

            // 4. Navigate with Tab (+1), Down (+1 wraps around to 0), Up (-1 wraps back to 1) without moving CursorLine, then accept with Enter
            app.EnqueueKey(GlfwKey.Tab);
            app.StepFrame();
            Assert.Equal(1, app.ScriptEditor.SelectedCompletionIndex);

            app.EnqueueKey(GlfwKey.Down);
            app.StepFrame();
            Assert.Equal(0, app.ScriptEditor.SelectedCompletionIndex);

            app.EnqueueKey(GlfwKey.Up);
            app.StepFrame();
            Assert.Equal(1, app.ScriptEditor.SelectedCompletionIndex);
            Assert.Equal(2, tab.CursorLine);

            string chosenExpr = app.ScriptEditor.ActiveCompletions[1].Label;
            app.EnqueueKey(GlfwKey.Enter);
            app.StepFrame();

            Assert.Equal($"mina *expression.{chosenExpr}*", tab.Lines[2]);
            Assert.False(app.ScriptEditor.IsCompletionPopupOpen);

            // 5. Chain a second directive inside the same *...* block with a space: type " pos" -> Enter -> Enter
            app.EnqueueText(" pos");
            app.StepFrame();
            Assert.True(app.ScriptEditor.IsCompletionPopupOpen);
            Assert.Equal("position.", app.ScriptEditor.ActiveCompletions[0].Label);

            app.EnqueueKey(GlfwKey.Enter); // chains into left, center, right...
            app.StepFrame();
            Assert.True(app.ScriptEditor.IsCompletionPopupOpen);
            Assert.Equal("left", app.ScriptEditor.ActiveCompletions[0].Label);

            app.EnqueueKey(GlfwKey.Enter); // accepts "left"
            app.StepFrame();
            Assert.Equal($"mina *expression.{chosenExpr} position.left*", tab.Lines[2]);
            Assert.False(app.ScriptEditor.IsCompletionPopupOpen);

            // 6. Type-over closing '*' & quotes, press Enter at end of finished line (creates a new line since popup is closed)
            app.EnqueueText("* \"Dialogue text.\"");
            app.StepFrame();
            Assert.Equal($"mina *expression.{chosenExpr} position.left* \"Dialogue text.\"", tab.Lines[2]);
            Assert.False(app.ScriptEditor.IsCompletionPopupOpen);

            int linesBeforeEnter = tab.Lines.Count;
            app.EnqueueKey(GlfwKey.Enter);
            app.StepFrame();
            Assert.Equal(linesBeforeEnter + 1, tab.Lines.Count);

            // 7. Type '*' on the new line -> popup opens; Escape closes it; Ctrl+Space re-opens it; Escape + Enter splits line
            app.EnqueueChar('*');
            app.StepFrame();
            Assert.True(app.ScriptEditor.IsCompletionPopupOpen);

            app.EnqueueKey(GlfwKey.Escape);
            app.StepFrame();
            Assert.False(app.ScriptEditor.IsCompletionPopupOpen);

            app.EnqueueKey(GlfwKey.Space, GlfwModifier.Control);
            app.StepFrame();
            Assert.True(app.ScriptEditor.IsCompletionPopupOpen);

            app.EnqueueKey(GlfwKey.Escape);
            app.EnqueueKey(GlfwKey.Enter);
            app.StepFrame();
            Assert.Equal(linesBeforeEnter + 2, tab.Lines.Count);
        });
    }

    [Fact]
    public void HeadlessUi_HoldingUpDownPrioritizesCaretMovementWithoutPopupInterferenceOrSpuriousScroll_AndSelectionShortcutsWork()
    {
        RunInHeadlessStudio((app, _) =>
        {
            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            tab.Lines.Add("mina *expression.annoyed position.left* \"Line 1\"");
            tab.Lines.Add("mina *expression.smirk position.center* \"Line 2\"");
            tab.Lines.Add("mina *expression.annoyed position.right* \"Line 3\"");
            tab.Lines.Add("mina \"Line 4\"");
            tab.CursorLine = 0;
            tab.CursorCol = 10; // Mid-line so moving Down lands right inside '*expression.annoyed*'
            tab.ClearSelection();

            app.StepFrame();
            app.StepFrame();

            // 1. Holding/pressing Down & Up across directive lines must move CursorLine on every press,
            //    never pop open IntelliSense, and never scroll the canvas when lines fit in the viewport.
            for (int expectedLine = 1; expectedLine <= 4; expectedLine++)
            {
                app.EnqueueKey(GlfwKey.Down);
                app.StepFrame();
                Assert.Equal(expectedLine, tab.CursorLine);
                Assert.False(app.ScriptEditor.IsCompletionPopupOpen);
                Assert.Equal(0.0f, app.ScriptEditor.LastScrollY);
            }

            for (int expectedLine = 3; expectedLine >= 0; expectedLine--)
            {
                app.EnqueueKey(GlfwKey.Up);
                app.StepFrame();
                Assert.Equal(expectedLine, tab.CursorLine);
                Assert.False(app.ScriptEditor.IsCompletionPopupOpen);
                Assert.Equal(0.0f, app.ScriptEditor.LastScrollY);
            }

            // 2. Even if SelectionAnchor matches Cursor (zero-length anchor), pressing Left or Right without Shift
            //    must clear the anchor and move the caret without creating an accidental selection.
            tab.CursorLine = 1;
            tab.CursorCol = 5;
            tab.SelectionAnchorLine = 1;
            tab.SelectionAnchorCol = 5;

            app.EnqueueKey(GlfwKey.Right);
            app.StepFrame();
            Assert.False(tab.HasSelection);
            Assert.Equal(-1, tab.SelectionAnchorLine);
            Assert.Equal(6, tab.CursorCol);

            app.EnqueueKey(GlfwKey.Left);
            app.StepFrame();
            Assert.False(tab.HasSelection);
            Assert.Equal(-1, tab.SelectionAnchorLine);
            Assert.Equal(5, tab.CursorCol);

            // 3. Shift + Right / Shift + Down extends selection across lines
            app.EnqueueKey(GlfwKey.Right, GlfwModifier.Shift);
            app.EnqueueKey(GlfwKey.Right, GlfwModifier.Shift);
            app.StepFrame();
            Assert.True(tab.HasSelection);
            Assert.Equal("*e", tab.GetSelectedText());

            app.EnqueueKey(GlfwKey.Down, GlfwModifier.Shift);
            app.StepFrame();
            Assert.True(tab.HasSelection);
            Assert.Contains("\n", tab.GetSelectedText());

            // Pressing Right without Shift collapses selection to its end
            app.EnqueueKey(GlfwKey.Right);
            app.StepFrame();
            Assert.False(tab.HasSelection);
            Assert.Equal(2, tab.CursorLine);

            // 4. Ctrl+L selects the full current line; SelectLineRange selects a multi-line range
            app.EnqueueKey(GlfwKey.L, GlfwModifier.Control);
            app.StepFrame();
            Assert.True(tab.HasSelection);
            Assert.Equal("mina *expression.smirk position.center* \"Line 2\"", tab.GetSelectedText());

            tab.SelectLineRange(1, 2);
            Assert.True(tab.HasSelection);
            Assert.Equal(
                "mina *expression.annoyed position.left* \"Line 1\"\nmina *expression.smirk position.center* \"Line 2\"",
                tab.GetSelectedText());

            // 5. Ctrl+Shift+K deletes the current line and supports Undo (Ctrl+Z)
            tab.ClearSelection();
            tab.CursorLine = 2;
            tab.CursorCol = 4;
            int countBeforeDelete = tab.Lines.Count;

            app.EnqueueKey(GlfwKey.K, GlfwModifier.Control | GlfwModifier.Shift);
            app.StepFrame();
            Assert.Equal(countBeforeDelete - 1, tab.Lines.Count);
            Assert.Equal("mina *expression.annoyed position.right* \"Line 3\"", tab.Lines[2]);

            app.EnqueueKey(GlfwKey.Z, GlfwModifier.Control);
            app.StepFrame();
            Assert.Equal(countBeforeDelete, tab.Lines.Count);
            Assert.Equal("mina *expression.smirk position.center* \"Line 2\"", tab.Lines[2]);
        });
    }

    [Fact]
    public void HeadlessUi_MouseClickAndDragMultiLineSelection_FindBar_WordAndDelimiterHighlights_AndStylizedTabsWork()
    {
        RunInHeadlessStudio((app, _) =>
        {
            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            tab.Lines.Add("mina *expression.annoyed position.left* \"Line 1\"");
            tab.Lines.Add("mina *expression.smirk position.center* \"Line 2\"");
            tab.Lines.Add("mina *expression.annoyed position.right* \"Line 3\"");
            tab.CursorLine = 0;
            tab.CursorCol = 0;
            tab.ClearSelection();

            app.StepFrame();
            app.StepFrame();

            // 1. Simulate real multi-frame mouse click-and-drag across characters and down across lines!
            //    Use LastCaretScreenPos from line 0 col 0 as our exact screen anchor inside ##ScriptEditorCanvas.
            float2 line0Col0Pos = app.ScriptEditor.LastCaretScreenPos;
            var io = ImGui.GetIO();

            // Frame A: Move mouse to (line 0, col 5) and press Left Mouse Button
            float2 clickStart = new(line0Col0Pos.X + 40.0f, line0Col0Pos.Y + 4.0f);
            io.AddMousePosEvent(clickStart.X, clickStart.Y);
            io.AddMouseButtonEvent(0, true);
            app.StepFrame();

            Assert.True(app.ScriptEditor.IsMouseSelecting);
            Assert.False(tab.HasSelection); // Single click without drag has no selection yet

            // Frame B: Drag right on the same line (multi-character drag selection)
            float2 dragSameLine = new(line0Col0Pos.X + 110.0f, line0Col0Pos.Y + 4.0f);
            io.AddMousePosEvent(dragSameLine.X, dragSameLine.Y);
            app.StepFrame();

            Assert.True(tab.HasSelection);
            Assert.Equal(0, tab.SelectionAnchorLine);
            Assert.Equal(0, tab.CursorLine);
            Assert.True(tab.GetSelectedText().Length >= 4);

            // Frame C: Continue dragging down across multiple lines (lines 0 -> 2)
            float2 dragMultiLine = new(line0Col0Pos.X + 140.0f, line0Col0Pos.Y + 42.0f);
            io.AddMousePosEvent(dragMultiLine.X, dragMultiLine.Y);
            app.StepFrame();

            Assert.True(tab.HasSelection);
            Assert.Equal(0, tab.SelectionAnchorLine);
            Assert.True(tab.CursorLine >= 1);
            Assert.Contains("\n", tab.GetSelectedText());

            // Frame D: Release Left Mouse Button
            io.AddMouseButtonEvent(0, false);
            app.StepFrame();
            Assert.False(app.ScriptEditor.IsMouseSelecting);
            Assert.True(tab.HasSelection);

            // 2. Test Word / Occurrence Highlighting and Matching *...* / "..." Delimiter Highlighting
            tab.ClearSelection();
            tab.CursorLine = 1;
            tab.CursorCol = 2; // Inside 'mina'
            app.StepFrame();
            Assert.Equal("mina", app.ScriptEditor.ActiveHighlightWord);

            tab.CursorCol = 5; // On opening '*' of '*expression.annoyed position.left*'
            app.StepFrame();
            Assert.NotNull(app.ScriptEditor.ActiveDelimiterMatch);
            Assert.Equal(1, app.ScriptEditor.ActiveDelimiterMatch!.Value.Line);
            Assert.Equal(5, app.ScriptEditor.ActiveDelimiterMatch!.Value.OpenCol);
            Assert.Equal(38, app.ScriptEditor.ActiveDelimiterMatch!.Value.CloseCol);

            // 3. Test Inline Find Bar (Ctrl+F -> type "Line" -> Enter / Shift+Enter -> Escape)
            app.EnqueueKey(GlfwKey.F, GlfwModifier.Control);
            app.StepFrame();
            Assert.True(app.ScriptEditor.IsFindBarOpen);
            Assert.True(app.ScriptEditor.IsFindBarFocused);

            app.EnqueueText("Line");
            app.StepFrame();
            Assert.Equal("Line", app.ScriptEditor.FindQuery);
            Assert.Equal(3, app.ScriptEditor.FindMatches.Count);
            Assert.Equal(0, app.ScriptEditor.CurrentFindMatchIndex);
            Assert.Equal(1, tab.CursorLine);

            // Press Enter to jump to next match (line 2)
            app.EnqueueKey(GlfwKey.Enter);
            app.StepFrame();
            Assert.Equal(1, app.ScriptEditor.CurrentFindMatchIndex);
            Assert.Equal(2, tab.CursorLine);

            // Press Shift+Enter to jump back to previous match (line 1)
            app.EnqueueKey(GlfwKey.Enter, GlfwModifier.Shift);
            app.StepFrame();
            Assert.Equal(0, app.ScriptEditor.CurrentFindMatchIndex);
            Assert.Equal(1, tab.CursorLine);

            // Press Escape to close Find Bar
            app.EnqueueKey(GlfwKey.Escape);
            app.StepFrame();
            Assert.False(app.ScriptEditor.IsFindBarOpen);

            // 4. Test Stylized Tabs, Ctrl+Tab / Ctrl+Shift+Tab cycling, Ctrl+W close, and Zoom shortcuts
            string secondScript = Path.Combine(app.Project.ScriptsDirectory, "scene_2.mscript");
            File.WriteAllText(secondScript, "char mina = \"Mina\"\nmina \"Scene 2\"\n");
            app.OpenOrFocusScriptTab(secondScript);
            app.StepFrame();
            Assert.Equal(2, app.Tabs.Count);
            Assert.Equal("scene_2.mscript", app.ActiveTab!.FileName);

            app.EnqueueKey(GlfwKey.Tab, GlfwModifier.Control);
            app.StepFrame();
            Assert.Equal("main.mscript", app.ActiveTab!.FileName);

            app.EnqueueKey(GlfwKey.Tab, GlfwModifier.Control | GlfwModifier.Shift);
            app.StepFrame();
            Assert.Equal("scene_2.mscript", app.ActiveTab!.FileName);

            app.EnqueueKey(GlfwKey.Equal, GlfwModifier.Control);
            app.StepFrame();
            Assert.True(app.ScriptEditor.ZoomScale > 1.0f);

            app.EnqueueKey(GlfwKey.Kp0, GlfwModifier.Control);
            app.StepFrame();
            Assert.Equal(1.0f, app.ScriptEditor.ZoomScale);

            app.EnqueueKey(GlfwKey.W, GlfwModifier.Control);
            app.StepFrame();
            Assert.Single(app.Tabs);
            Assert.Equal("main.mscript", app.ActiveTab!.FileName);
        });
    }

    [Fact]
    public void CloseTabAt_ClosingEarlierBackgroundTab_PreservesActiveTabIdentity()
    {
        RunInHeadlessStudio((app, _) =>
        {
            string scriptB = Path.Combine(app.Project.ScriptsDirectory, "chapter1.mscript");
            string scriptC = Path.Combine(app.Project.ScriptsDirectory, "chapter2.mscript");
            File.WriteAllText(scriptB, "char mina = \"Mina\"\nmina \"Chapter 1\"\n");
            File.WriteAllText(scriptC, "char mina = \"Mina\"\nmina \"Chapter 2\"\n");

            app.OpenOrFocusScriptTab(scriptB);
            app.OpenOrFocusScriptTab(scriptC);
            app.OpenOrFocusScriptTab(scriptB); // Tabs: [main.mscript (0), chapter1.mscript (1), chapter2.mscript (2)], active = 1

            Assert.Equal(3, app.Tabs.Count);
            Assert.Equal("chapter1.mscript", app.ActiveTab!.FileName);

            // Close background Tab 0 ("main.mscript"): active tab MUST remain "chapter1.mscript" (now at index 0)
            app.CloseTabAt(0);
            app.StepFrame();

            Assert.Equal(2, app.Tabs.Count);
            Assert.Equal("chapter1.mscript", app.ActiveTab!.FileName);
        });
    }

    [Fact]
    public void OpenScriptTab_UndoToBaselineClearsDirtyFlag_AndNoOpUnindentPreservesRedoStack()
    {
        var tab = new OpenScriptTab
        {
            FullPath = "test.mute",
            FileName = "test.mute"
        };
        tab.Lines.Add("mina \"Original line.\"");
        tab.MarkSaved();

        Assert.False(tab.IsDirty);
        Assert.Equal(0, tab.UndoCount);

        // 1. Edit marks tab dirty
        tab.CursorLine = 0;
        tab.CursorCol = tab.Lines[0].Length;
        tab.InsertTextAtCursor(" \"Added beat.\"");
        Assert.True(tab.IsDirty);
        Assert.Equal(1, tab.UndoCount);

        // 2. Undo back to saved baseline clears IsDirty automatically
        Assert.True(tab.Undo());
        Assert.False(tab.IsDirty);
        Assert.Equal(0, tab.UndoCount);
        Assert.Equal(1, tab.RedoCount);

        // 3. Shift+Tab unindent on an unindented line is a no-op and MUST NOT wipe Redo stack or push Undo snapshot
        bool unindented = tab.IndentOrUnindentLines(unindent: true);
        Assert.False(unindented);
        Assert.False(tab.IsDirty);
        Assert.Equal(0, tab.UndoCount);
        Assert.Equal(1, tab.RedoCount);

        // 4. Redo still restores the edit and marks tab dirty again; saving updates baseline so Undo becomes dirty
        Assert.True(tab.Redo());
        Assert.True(tab.IsDirty);
        Assert.Contains("Added beat.", tab.Lines[0]);

        tab.MarkSaved();
        Assert.False(tab.IsDirty);
        Assert.True(tab.Undo());
        Assert.True(tab.IsDirty);
        Assert.True(tab.Redo());
        Assert.False(tab.IsDirty);
    }

    [Fact]
    public void OpenScriptTab_GetSelectedCharCountMatchesGetSelectedText_AndBackwardMultiLineInsertReplacesCleanly()
    {
        var tab = new OpenScriptTab
        {
            FullPath = "multiline_sel.mute",
            FileName = "multiline_sel.mute"
        };
        tab.Lines.AddRange(
        [
            "Line 0",
            "Line 1: prefix target",
            "Line 2: middle",
            "Line 3: suffix end"
        ]);

        // 1. Forward multi-line selection
        tab.SelectionAnchorLine = 1;
        tab.SelectionAnchorCol = 8;
        tab.CursorLine = 3;
        tab.CursorCol = 8;
        Assert.Equal(tab.GetSelectedText().Length, tab.GetSelectedCharCount());

        // 2. Backward multi-line selection (Cursor < Anchor)
        tab.SelectionAnchorLine = 3;
        tab.SelectionAnchorCol = 8;
        tab.CursorLine = 1;
        tab.CursorCol = 8;
        Assert.Equal(tab.GetSelectedText().Length, tab.GetSelectedCharCount());

        // 3. Replace backward multi-line selection with multi-line text
        tab.InsertTextAtCursor("REPLACED\nNEW_LINE");
        Assert.False(tab.HasSelection);
        Assert.Equal(3, tab.Lines.Count);
        Assert.Equal("Line 0", tab.Lines[0]);
        Assert.Equal("Line 1: REPLACED", tab.Lines[1]);
        Assert.Equal("NEW_LINEsuffix end", tab.Lines[2]);
        Assert.Equal(2, tab.CursorLine);
        Assert.Equal(8, tab.CursorCol);
    }

    [Fact]
    public void CompletionProvider_MatchesMuteKeywordsCanonicalSets_AndRespectsManualVsAutoTriggerOnCompleteTarget()
    {
        string[] lines =
        [
            "char mina = \"Mina\"",
            "*transition.",
            "mina *position.",
            "mina *position.center"
        ];
        var parsed = MuteParserAndLinter.ParseAndLint(string.Join("\n", lines), "main.mute");

        // 1. Transition completions match MuteKeywords.ValidTransitions exactly
        var transItems = MuteCompletionProvider.GetCompletions(parsed, lines, 1, lines[1].Length, project: null);
        Assert.Equal(
            MuteKeywords.ValidTransitions.OrderBy(x => x, StringComparer.OrdinalIgnoreCase),
            transItems.Select(x => x.Label).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));

        // 2. Position completions match MuteKeywords.ValidPositions exactly
        var posItems = MuteCompletionProvider.GetCompletions(parsed, lines, 2, lines[2].Length, project: null);
        Assert.Equal(
            MuteKeywords.ValidPositions.OrderBy(x => x, StringComparer.OrdinalIgnoreCase),
            posItems.Select(x => x.Label).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));

        // 3. On a finished target ('mina *position.center'), auto-trigger dismisses while manual Ctrl+Space resurfaces
        var autoItems = MuteCompletionProvider.GetCompletions(parsed, lines, 3, lines[3].Length, project: null, isManualTrigger: false);
        Assert.Empty(autoItems);

        var manualItems = MuteCompletionProvider.GetCompletions(parsed, lines, 3, lines[3].Length, project: null, isManualTrigger: true);
        Assert.Single(manualItems);
        Assert.Equal("center", manualItems[0].Label);
    }

    [Fact]
    public void UserSettings_PersistReloadAndResetToBuiltInDefaults()
    {
        string tempSettingsDir = Path.Combine(Path.GetTempPath(), "mute_settings_test_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(tempSettingsDir);
            string userFile = Path.Combine(tempSettingsDir, "user-settings.json");

            File.WriteAllText(userFile, "{\n  \"diagnostics.wordWrap\": false\n}\n");

            var settings = MuteStudioSettings.Load(tempSettingsDir);

            // Unspecified keys use built-in defaults; saved keys override them
            Assert.True(settings.EditorWordWrap);
            Assert.False(settings.DiagnosticsWordWrap);

            // Toggle EditorWordWrap to false and save user-settings.json
            settings.EditorWordWrap = false;
            settings.SaveUserSettings();

            var reloaded = MuteStudioSettings.Load(tempSettingsDir);
            Assert.False(reloaded.EditorWordWrap);
            Assert.False(reloaded.DiagnosticsWordWrap);

            // Resetting to defaults restores built-in values
            reloaded.ResetToDefaults();
            var afterReset = MuteStudioSettings.Load(tempSettingsDir);
            Assert.True(afterReset.EditorWordWrap);
            Assert.True(afterReset.DiagnosticsWordWrap);
        }
        finally
        {
            if (Directory.Exists(tempSettingsDir))
                Directory.Delete(tempSettingsDir, recursive: true);
        }
    }

    [Fact]
    public void MalformedUserSettingsJson_PreservesBackupFileAndRecordsLoadErrorWithoutDataLoss()
    {
        string tempSettingsDir = Path.Combine(Path.GetTempPath(), "mute_bad_settings_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(tempSettingsDir);
            string userFile = Path.Combine(tempSettingsDir, "user-settings.json");
            const string brokenJson = "{\n  \"editor.wordWrap\": invalid_json_value\n}\n";
            File.WriteAllText(userFile, brokenJson);

            var settings = MuteStudioSettings.Load(tempSettingsDir);

            // Falls back cleanly to defaults, records LastLoadError, and writes .bak backup
            Assert.True(settings.EditorWordWrap);
            Assert.False(string.IsNullOrWhiteSpace(settings.LastLoadError));
            Assert.True(File.Exists(settings.UserSettingsBackupPath));
            Assert.Equal(brokenJson, File.ReadAllText(settings.UserSettingsBackupPath));

            // Even after saving clean user settings, the original malformed text remains preserved in .bak
            settings.EditorWordWrap = false;
            settings.SaveUserSettings();
            Assert.Equal(brokenJson, File.ReadAllText(settings.UserSettingsBackupPath));
        }
        finally
        {
            if (Directory.Exists(tempSettingsDir))
                Directory.Delete(tempSettingsDir, recursive: true);
        }
    }

    [Fact]
    public void HeadlessUi_LargeDocumentViewportSlicing_UpdatesOffScreenCaretCoordWhenScrolledAway()
    {
        RunInHeadlessStudio((app, _) =>
        {
            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            for (int i = 1; i <= 250; i++)
            {
                tab.Lines.Add($"mina \"Line {i} dialogue text.\"");
            }
            tab.Lines.Add("mina *position.");
            tab.CursorLine = 0;
            tab.CursorCol = 0;
            tab.ClearSelection();

            // Step 2 warmup frames so ImGui computes child window ContentSize / ScrollMaxY from ImGui.Dummy
            app.StepFrame();
            app.StepFrame();

            // Jump to end of document (line 251) via Ctrl+End -> editor auto-scrolls down to line 251
            app.EnqueueKey(GlfwKey.End, GlfwModifier.Control);
            app.StepFrame();
            app.StepFrame();

            float scrolledDownCaretY = app.ScriptEditor.LastCaretScreenPos.Y;
            Assert.True(app.ScriptEditor.LastScrollY > 500.0f);

            // Trigger manual completion at line 251 while visible
            app.EnqueueKey(GlfwKey.Space, GlfwModifier.Control);
            app.StepFrame();
            Assert.True(app.ScriptEditor.IsCompletionPopupOpen);

            // Now scroll the viewport via mouse wheel upward while keeping CursorLine at 251 (off-screen below viewport)
            var io = ImGui.GetIO();
            io.AddMousePosEvent(app.ScriptEditor.LastCaretScreenPos.X + 40.0f, 180.0f);
            io.AddMouseWheelEvent(0.0f, 30.0f);
            app.StepFrame();
            app.StepFrame();

            // LastCaretScreenPos.Y must update unconditionally even when cursorVisRowIdx is culled outside [firstVis, lastVis)
            Assert.True(app.ScriptEditor.LastCaretScreenPos.Y > scrolledDownCaretY);
        });
    }

    [Fact]
    public void HeadlessUi_GutterMouseClickAndDrag_SelectsFullMultiLineRanges()
    {
        RunInHeadlessStudio((app, _) =>
        {
            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            tab.Lines.Add("mina \"Gutter Line 1\"");
            tab.Lines.Add("mina \"Gutter Line 2\"");
            tab.Lines.Add("mina \"Gutter Line 3\"");
            tab.CursorLine = 0;
            tab.CursorCol = 0;
            tab.ClearSelection();

            app.StepFrame();
            app.StepFrame();

            // LastCaretScreenPos is at (winPos.X + gutterWidth + 6, row0Y); X - 25 lands squarely inside the line-number gutter
            float2 row0Caret = app.ScriptEditor.LastCaretScreenPos;
            float gutterX = row0Caret.X - 25.0f;
            float line1Y = row0Caret.Y + 22.0f;
            float line3Y = row0Caret.Y + 60.0f;

            var io = ImGui.GetIO();

            // Click in gutter on Line 1 -> selects full Line 1
            io.AddMousePosEvent(gutterX, line1Y);
            io.AddMouseButtonEvent(0, true);
            app.StepFrame();

            Assert.True(tab.HasSelection);
            Assert.Equal("mina \"Gutter Line 1\"", tab.GetSelectedText());

            // Drag down in gutter to Line 3 -> extends selection across Lines 1..3
            io.AddMousePosEvent(gutterX, line3Y);
            app.StepFrame();

            Assert.True(tab.HasSelection);
            Assert.Contains("Gutter Line 1", tab.GetSelectedText());
            Assert.Contains("Gutter Line 2", tab.GetSelectedText());

            io.AddMouseButtonEvent(0, false);
            app.StepFrame();
            Assert.False(app.ScriptEditor.IsMouseSelecting);
        });
    }

    [Fact]
    public void OpenScriptTab_UndoHistoryCapsAt200_NewEditClearsRedo_AndSmartHomeTogglesIndentation()
    {
        var tab = new OpenScriptTab
        {
            FullPath = "cap_and_home.mute",
            FileName = "cap_and_home.mute"
        };
        tab.Lines.Add("    mina \"Indented line.\"");
        tab.MarkSaved();

        // 1. Smart Home toggles between first non-whitespace column (4) and column 0
        tab.CursorLine = 0;
        tab.CursorCol = 12;
        tab.MoveCursorHome();
        Assert.Equal(4, tab.CursorCol);

        tab.MoveCursorHome();
        Assert.Equal(0, tab.CursorCol);

        tab.MoveCursorHome();
        Assert.Equal(4, tab.CursorCol);

        // 2. Pushing 250 edits clamps UndoCount cleanly at 200; Undo + new edit clears Redo stack
        for (int i = 0; i < 250; i++)
        {
            tab.InsertTextAtCursor("x");
        }

        Assert.Equal(200, tab.UndoCount);
        Assert.Equal(0, tab.RedoCount);

        Assert.True(tab.Undo());
        Assert.Equal(199, tab.UndoCount);
        Assert.Equal(1, tab.RedoCount);

        tab.InsertTextAtCursor("y");
        Assert.Equal(200, tab.UndoCount);
        Assert.Equal(0, tab.RedoCount);
        Assert.False(tab.Redo());
    }

    [Fact]
    public void LivePreviewAudio_SfxPlaysOnceOnTypeAndForwardDownOnly_NeverSpamsOnSubsequentTypingOrUpOrHeldRepeat()
    {
        RunInHeadlessStudio((app, _) =>
        {
            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            tab.Lines.Add("mina \"Opening line.\"");
            tab.Lines.Add("");
            tab.CursorLine = 2;
            tab.CursorCol = 0;
            tab.ClearSelection();

            app.StepFrame();
            app.StepFrame();

            int baseSfxCount = app.Audio.SfxPlayCount;

            // 1. Type "mina *sfx.chair" -> plays "chair" ONCE upon completing the valid asset key
            app.EnqueueText("mina *sfx.chair");
            app.StepFrame();
            Assert.Equal(baseSfxCount + 1, app.Audio.SfxPlayCount);
            Assert.Equal("chair", app.Audio.LastPlayedSfxKey);

            // 2. Continue typing "* \"Stand up!\"", Backspace, Left/Right, Enter onto blank lines, and more dialogue:
            //    MUST NOT replay "chair" on any of these keystrokes!
            app.EnqueueText("* \"Stand up!\"");
            app.StepFrame();
            Assert.Equal(baseSfxCount + 1, app.Audio.SfxPlayCount);

            app.EnqueueKey(GlfwKey.Backspace);
            app.EnqueueChar('"');
            app.EnqueueKey(GlfwKey.Left);
            app.EnqueueKey(GlfwKey.Right);
            app.StepFrame();
            Assert.Equal(baseSfxCount + 1, app.Audio.SfxPlayCount);

            app.EnqueueKey(GlfwKey.Enter);
            app.EnqueueKey(GlfwKey.Enter);
            app.EnqueueText("mina \"Line below blank line.\"");
            app.StepFrame();
            Assert.Equal(baseSfxCount + 1, app.Audio.SfxPlayCount);
            Assert.Null(app.CurrentStageState.LastSfx); // Blank & subsequent non-sfx lines never inherit LastSfx

            // 3. Rewinding upward with Up across line 2 ("*sfx.chair*") up to line 1 MUST stay silent!
            while (tab.CursorLine > 1)
            {
                app.EnqueueKey(GlfwKey.Up);
                app.StepFrame();
            }
            Assert.Equal(1, tab.CursorLine);
            Assert.Equal(baseSfxCount + 1, app.Audio.SfxPlayCount);

            // 4. Discrete Down step (Up -> Down forward progression) onto line 2 plays "chair" ONCE!
            app.EnqueueKey(GlfwKey.Down, isRepeat: false);
            app.StepFrame();
            Assert.Equal(2, tab.CursorLine);
            Assert.Equal(baseSfxCount + 2, app.Audio.SfxPlayCount);

            // 5. Rewind to line 1 again (silent), then fast-scroll across line 2 with held Down (isRepeat: true):
            //    held key-repeat MUST NOT machine-gun SFX!
            app.EnqueueKey(GlfwKey.Up);
            app.StepFrame();
            Assert.Equal(1, tab.CursorLine);
            Assert.Equal(baseSfxCount + 2, app.Audio.SfxPlayCount);

            app.EnqueueKey(GlfwKey.Down, isRepeat: true);
            app.EnqueueKey(GlfwKey.Down, isRepeat: true);
            app.StepFrame();
            Assert.True(tab.CursorLine >= 3);
            Assert.Equal(baseSfxCount + 2, app.Audio.SfxPlayCount);
        });
    }

    [Fact]
    public void LivePreviewAudio_BgmMaintainsSceneTruth_AndDebouncesIntermediateTracksDuringHeldKeyRepeat()
    {
        RunInHeadlessStudio((app, _) =>
        {
            double virtualClock = 10.0;
            app.ClockSeconds = () => virtualClock;

            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            tab.Lines.Add("*bgm.rain_loop*");
            tab.Lines.Add("mina \"Scene 1\"");
            tab.Lines.Add("*bgm.stop*");
            tab.Lines.Add("mina \"Silence in middle\"");
            tab.Lines.Add("*bgm.rain_loop*");
            tab.Lines.Add("mina \"Scene 3\"");
            tab.CursorLine = 1;
            tab.CursorCol = 0;
            tab.ClearSelection();

            app.EnqueueKey(GlfwKey.Home); // Trigger clean passive sync on line 1
            app.StepFrame();

            // Reparse via a quick no-op save/sync so tab.Parsed matches the new lines
            app.SaveActiveProject();
            app.StepFrame();

            Assert.Equal("rain_loop", app.Audio.CurrentBgmKey);
            int switchesBeforeHold = app.Audio.BgmSwitchCount;

            // Hold Down (isRepeat: true) rapidly across "*bgm.stop*" (line 3) all the way to line 6 ("*bgm.rain_loop*")
            for (int step = 0; step < 5; step++)
            {
                virtualClock += 0.03; // 30ms repeat interval (< 150ms settle window)
                app.EnqueueKey(GlfwKey.Down, isRepeat: true);
                app.StepFrame();
            }

            Assert.Equal(6, tab.CursorLine);
            // Intermediate "*bgm.stop*" was debounced and never switched the audio track!
            Assert.Equal(switchesBeforeHold, app.Audio.BgmSwitchCount);
            Assert.Equal("rain_loop", app.Audio.CurrentBgmKey);

            // Now hold Up (isRepeat: true) onto line 4 (inside "*bgm.stop*" zone) and let 160ms settle
            virtualClock += 0.03;
            app.EnqueueKey(GlfwKey.Up, isRepeat: true);
            app.EnqueueKey(GlfwKey.Up, isRepeat: true);
            app.StepFrame();
            Assert.Equal(4, tab.CursorLine);
            Assert.Equal(switchesBeforeHold, app.Audio.BgmSwitchCount); // Still waiting for settle

            virtualClock += 0.16; // Settle window elapsed -> BGM smoothly syncs to scene truth (null / stopped)
            app.StepFrame();
            Assert.Null(app.Audio.CurrentBgmKey);
            Assert.Equal(switchesBeforeHold + 1, app.Audio.BgmSwitchCount);
        });
    }

    [Fact]
    public void HeadlessUi_InlineTagSyntaxHighlighting_AndStageBeforeSpeakerLiveScrubbing_RenderCleanly()
    {
        RunInHeadlessStudio((app, _) =>
        {
            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            tab.Lines.Add("char mute = \"Mute\"");
            tab.Lines.Add("mina \"Are you an idiot?\"");
            tab.Lines.Add("  \"Well?\"");
            tab.Lines.Add("  \"Are./p You./p=1000 An./p Idiot?/s ANSWER.\"");
            tab.Lines.Add("\"I just don't know what to say.\"");
            tab.Lines.Add("*show.mina position.left expression.annoyed* mute \"Are you okay?\"");
            tab.CursorLine = 2;
            tab.CursorCol = 0;
            tab.ClearSelection();

            app.SaveActiveProject();
            app.StepFrame();
            app.StepFrame();

            Assert.Equal("Mina", app.CurrentStageState.ActiveSpeakerDisplayName);
            Assert.Equal("Are you an idiot?", app.CurrentStageState.DialogueText);

            // Step Down to indented line 3 ("  \"Well?\"") -> fresh box, still Mina
            app.EnqueueKey(GlfwKey.Down);
            app.StepFrame();
            Assert.Equal("Mina", app.CurrentStageState.ActiveSpeakerDisplayName);
            Assert.Equal("Well?", app.CurrentStageState.DialogueText);

            // Step Down to indented line 4 ("  \"Are./p You./p=1000 An./p Idiot?/s ANSWER.\"") -> stripped display text
            app.EnqueueKey(GlfwKey.Down);
            app.StepFrame();
            Assert.Equal("Mina", app.CurrentStageState.ActiveSpeakerDisplayName);
            Assert.Equal("Are. You. An. Idiot? ANSWER.", app.CurrentStageState.DialogueText);

            // Step Down to unindented line 5 ("\"I just don't know what to say.\"") -> speaker resets to empty
            app.EnqueueKey(GlfwKey.Down);
            app.StepFrame();
            Assert.Equal(string.Empty, app.CurrentStageState.ActiveSpeakerDisplayName);
            Assert.Equal("I just don't know what to say.", app.CurrentStageState.DialogueText);

            // Step Down to line 6 ("*show.mina position.left expression.annoyed* mute \"Are you okay?\"")
            app.EnqueueKey(GlfwKey.Down);
            app.StepFrame();
            Assert.Equal("Mute", app.CurrentStageState.ActiveSpeakerDisplayName);
            Assert.Equal("Are you okay?", app.CurrentStageState.DialogueText);
            Assert.True(app.CurrentStageState.Sprites["mina"].Visible);
            Assert.Equal("annoyed", app.CurrentStageState.Sprites["mina"].Expression);
        });
    }

    [Fact]
    public void LivePreviewAudio_StopsBgmOnMissingAssetSwitch_AndStopsBgmWhenLastTabIsClosed()
    {
        RunInHeadlessStudio((app, _) =>
        {
            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            tab.Lines.Add("*bgm.rain_loop*");
            tab.Lines.Add("mina \"In rain scene.\"");
            tab.Lines.Add("*bgm.missing_forest_track*");
            tab.Lines.Add("mina \"In placeholder forest scene.\"");
            tab.CursorLine = 1;
            tab.CursorCol = 0;
            tab.ClearSelection();

            app.SaveActiveProject();
            app.StepFrame();

            // 1. Valid BGM asset is actively playing
            Assert.Equal("rain_loop", app.Audio.CurrentBgmKey);
            Assert.True(app.Audio.IsBgmPlaying);

            // 2. Step Down onto unresolved "*bgm.missing_forest_track*" -> MUST stop prior BGM playback immediately
            app.EnqueueKey(GlfwKey.Down);
            app.EnqueueKey(GlfwKey.Down);
            app.StepFrame();
            Assert.Equal(3, tab.CursorLine);
            Assert.Equal("missing_forest_track", app.Audio.CurrentBgmKey);
            Assert.False(app.Audio.IsBgmPlaying);

            // 3. Step back Up to "*bgm.rain_loop*" -> resumes playing rain_loop
            app.EnqueueKey(GlfwKey.Up);
            app.EnqueueKey(GlfwKey.Up);
            app.StepFrame();
            Assert.Equal("rain_loop", app.Audio.CurrentBgmKey);
            Assert.True(app.Audio.IsBgmPlaying);

            // 4. Close the final open script tab -> MUST stop active BGM so audio never loops with 0 tabs open
            while (app.Tabs.Count > 0)
                app.CloseTabAt(0);

            app.StepFrame();
            Assert.Null(app.Audio.CurrentBgmKey);
            Assert.False(app.Audio.IsBgmPlaying);
        });
    }

    [Fact]
    public void LivePreviewAudio_SameLineMultiBeatScrubbing_PlaysBeatsIncrementalAndFiresSfxForwardOnly()
    {
        RunInHeadlessStudio((app, _) =>
        {
            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            tab.Lines.Add("mina \"Before.\"");
            tab.Lines.Add("mina \"Hold on.\" *sfx.chair* \"Stand up!\"");
            tab.CursorLine = 1;
            tab.CursorCol = 0;
            tab.ClearSelection();

            app.SaveActiveProject();
            app.StepFrame();

            int baseSfx = app.Audio.SfxPlayCount;

            // 1. Step Down at Col 0 onto multi-beat line 2 -> plays full line and triggers sfx.chair once
            app.EnqueueKey(GlfwKey.Down);
            app.StepFrame();
            Assert.Equal(2, tab.CursorLine);
            Assert.Equal(0, tab.CursorCol);
            Assert.Equal("Hold on. Stand up!", app.CurrentStageState.DialogueText);
            Assert.Equal(baseSfx + 1, app.Audio.SfxPlayCount);

            // 2. Move Right to Col 1 (inside Beat 0: "Hold on.") -> plays Beat 0 only; backward beat shift stays silent
            app.EnqueueKey(GlfwKey.Right);
            app.StepFrame();
            Assert.Equal(1, tab.CursorCol);
            Assert.Equal("Hold on.", app.CurrentStageState.DialogueText);
            Assert.Null(app.CurrentStageState.LastSfx);
            Assert.Equal(baseSfx + 1, app.Audio.SfxPlayCount);

            // 3. Advance Right across Beat 1 ("*sfx.chair* \"Stand up!\"") to end of line -> triggers sfx.chair ONCE upon crossing Beat 1's end
            int lineLen = tab.Lines[2].Length;
            while (tab.CursorCol < lineLen)
            {
                app.EnqueueKey(GlfwKey.Right);
                app.StepFrame();
            }

            Assert.Equal("Hold on. Stand up!", app.CurrentStageState.DialogueText);
            Assert.Equal("chair", app.CurrentStageState.LastSfx);
            Assert.Equal(baseSfx + 2, app.Audio.SfxPlayCount);
        });
    }

    [Fact]
    public void HeadlessUi_ZeroOpenTabs_Modals_MinimizedWindow_AndFileDrop_NeverCrashes()
    {
        RunInHeadlessStudio((app, renderer) =>
        {
            app.StepFrame();

            // 1. Close all tabs and send keys while 0 tabs are open
            while (app.Tabs.Count > 0)
                app.CloseTabAt(0);

            app.EnqueueChar('*');
            app.EnqueueKey(GlfwKey.Enter);
            app.EnqueueKey(GlfwKey.Backspace);
            app.EnqueueKey(GlfwKey.Up);
            app.EnqueueKey(GlfwKey.Down);
            app.StepFrame();

            // 2. Re-open main.mscript
            app.OpenOrFocusScriptTab(Path.Combine(app.Project.ScriptsDirectory, "main.mscript"));
            app.StepFrame();

            // 3. Test minimized (0x0), tiny (2x2), and 4K (3840x2160) window sizes + splitter extremes
            renderer.FramebufferSize = new int2(0, 0);
            app.StepFrame();

            renderer.FramebufferSize = new int2(2, 2);
            app.StepFrame();

            renderer.FramebufferSize = new int2(3840, 2160);
            app.SetSplitterRatios(0.22f, 0.25f, 0.85f);
            app.StepFrame();

            app.SetSplitterRatios(0.78f, 0.85f, 0.25f);
            app.StepFrame();

            // 4. Open Project Settings & New Project modals while queueing '*' keys
            renderer.FramebufferSize = new int2(1440, 840);
            app.TriggerProjectSettingsModal();
            app.EnqueueChar('*');
            app.StepFrame();
            app.StepFrame();

            // 5. Simulate external Explorer drag-and-drop file copy
            string droppedScript = Path.Combine(Path.GetTempPath(), "dropped_scene_" + Guid.NewGuid().ToString("N")[..6] + ".mscript");
            try
            {
                File.WriteAllText(droppedScript, "char mina = \"Mina\"\nmina \"Dropped script works.\"\n");
                int copied = app.SimulateFilesDropped([droppedScript]);
                Assert.Equal(1, copied);
                app.StepFrame();
            }
            finally
            {
                if (File.Exists(droppedScript))
                    File.Delete(droppedScript);
            }
        });
    }

    [Fact]
    public void WebpIconAssets_DecodeTo16x16Rgba32Cleanly()
    {
        string assetsDir = Path.Combine(AppContext.BaseDirectory, "assets");
        if (!Directory.Exists(assetsDir))
        {
            string? cur = AppContext.BaseDirectory;
            while (!string.IsNullOrEmpty(cur))
            {
                string cand = Path.Combine(cur, "assets");
                if (Directory.Exists(cand) && File.Exists(Path.Combine(cand, "icon_file.webp")))
                {
                    assetsDir = cand;
                    break;
                }
                cur = Directory.GetParent(cur)?.FullName;
            }
        }

        string[] icons =
        [
            "icon_file.webp",
            "icon_audio.webp",
            "icon_image.webp",
            "icon_folder.webp",
            "icon_script.webp",
            "icon_refresh.webp",
            "icon_mute.webp",
            "icon_settings.webp",
            "icon_play.webp",
            "icon_pause.webp",
            "icon_fullscreen.webp",
            "icon_screen.webp",
            "icon_new_folder.webp",
            "icon_new_script.webp",
            "icon_delete.webp",
            "icon_copy.webp",
            "icon_copied.webp",
            "icon_search.webp",
            "icon_pin.webp",
            "icon_pinned.webp",
            "icon_app.webp"
        ];

        Assert.Empty(Directory.GetFiles(assetsDir, "*.png"));
        Assert.Empty(Directory.GetFiles(assetsDir, "*.jxl"));

        foreach (string icon in icons)
        {
            string fullPath = Path.Combine(assetsDir, icon);
            Assert.True(File.Exists(fullPath), $"Missing icon file: {fullPath}");
            bool decoded = MuteImageDecoder.TryDecodeRgba32(fullPath, out byte[] rgba, out int w, out int h);
            Assert.True(decoded, $"Failed to decode WebP icon: {fullPath}");
            Assert.Equal(16, w);
            Assert.Equal(16, h);
            Assert.Equal(16 * 16 * 4, rgba.Length);
        }
    }

    [Fact]
    public void DirtyGuardModal_TabCloseProjectSwitchAndAppQuit_SaveDiscardAndCancelBehaveDeterministically()
    {
        RunInHeadlessStudio((app, _) =>
        {
            var tab = app.ActiveTab!;
            string originalDiskText = File.ReadAllText(tab.FullPath);

            // 1. Clean tab closes immediately without dirty prompt
            string secondScriptPath = Path.Combine(app.Project.ScriptsDirectory, "clean_temp.mscript");
            File.WriteAllText(secondScriptPath, "char mina = \"Mina\"\nmina \"Clean file.\"\n");
            app.OpenOrFocusScriptTab(secondScriptPath);
            Assert.Equal(2, app.Tabs.Count);
            app.RequestCloseTabAt(1);
            Assert.False(app.HasPendingDirtyConfirmation);
            Assert.Single(app.Tabs);

            // 2. Make active tab dirty and request tab close -> prompts dirty confirmation
            tab = app.ActiveTab!;
            tab.InsertTextAtCursor("\n// Dirty edit 1");
            Assert.True(tab.IsDirty);
            Assert.True(app.HasUnsavedChanges);

            app.RequestCloseTabAt(0);
            Assert.True(app.HasPendingDirtyConfirmation);
            Assert.Contains(tab.FileName, app.PendingDirtyPrompt);
            Assert.Single(app.Tabs);

            // Step a frame so the modal renders in headless ImGui without error
            app.StepFrame();

            // Cancel -> tab stays open and dirty
            app.ResolvePendingDirtyConfirmation(MuteEngine.Studio.Editor.Modals.DirtyModalResolution.Cancel);
            Assert.False(app.HasPendingDirtyConfirmation);
            Assert.Single(app.Tabs);
            Assert.True(tab.IsDirty);

            // Request close again and Discard -> closes tab without writing dirty edit to disk
            app.OpenOrFocusScriptTab(secondScriptPath);
            Assert.Equal(2, app.Tabs.Count);
            app.RequestCloseTabAt(0);
            Assert.True(app.HasPendingDirtyConfirmation);
            app.ResolvePendingDirtyConfirmation(MuteEngine.Studio.Editor.Modals.DirtyModalResolution.Discard);
            Assert.False(app.HasPendingDirtyConfirmation);
            Assert.Single(app.Tabs);
            Assert.Equal(originalDiskText, File.ReadAllText(tab.FullPath));

            // 3. Re-open main.mscript, make it dirty, and test RequestCloseApplication (Cancel -> SaveAndContinue)
            app.OpenOrFocusScriptTab(tab.FullPath);
            var reopened = app.ActiveTab!;
            reopened.InsertTextAtCursor("\n// Saved on app quit");
            Assert.True(reopened.IsDirty);

            app.RequestCloseApplication();
            Assert.True(app.HasPendingDirtyConfirmation);
            Assert.False(app.IsQuitRequested);

            app.ResolvePendingDirtyConfirmation(MuteEngine.Studio.Editor.Modals.DirtyModalResolution.Cancel);
            Assert.False(app.IsQuitRequested);
            Assert.True(reopened.IsDirty);

            app.RequestCloseApplication();
            Assert.True(app.HasPendingDirtyConfirmation);
            app.ResolvePendingDirtyConfirmation(MuteEngine.Studio.Editor.Modals.DirtyModalResolution.SaveAndContinue);
            Assert.True(app.IsQuitRequested);
            Assert.False(reopened.IsDirty);
            Assert.Contains("// Saved on app quit", File.ReadAllText(reopened.FullPath));
        });
    }

    [Fact]
    public void WorkspaceLayoutSettings_PersistSplitterRatiosInspectorAndGuidePin_AndResetToDefaults()
    {
        string tempSettingsDir = Path.Combine(Path.GetTempPath(), "mute_layout_settings_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var settings = MuteStudioSettings.Load(tempSettingsDir);
            Assert.Equal(0.48f, settings.WorkspaceLeftPanelRatio, 3);
            Assert.Equal(0.48f, settings.WorkspaceLeftTopRatio, 3);
            Assert.Equal(0.44f, settings.WorkspaceLeftInspectorRatio, 3);
            Assert.Equal(0.72f, settings.WorkspaceRightTopRatio, 3);
            Assert.True(settings.WorkspaceInspectorExpanded);
            Assert.False(settings.WorkspaceGuidePinned);

            settings.WorkspaceLeftPanelRatio = 0.36f;
            settings.WorkspaceLeftTopRatio = 0.55f;
            settings.WorkspaceLeftInspectorRatio = 0.32f;
            settings.WorkspaceRightTopRatio = 0.64f;
            settings.WorkspaceInspectorExpanded = false;
            settings.WorkspaceGuidePinned = true;
            settings.SaveUserSettings();

            var reloaded = MuteStudioSettings.Load(tempSettingsDir);
            Assert.Equal(0.36f, reloaded.WorkspaceLeftPanelRatio, 3);
            Assert.Equal(0.55f, reloaded.WorkspaceLeftTopRatio, 3);
            Assert.Equal(0.32f, reloaded.WorkspaceLeftInspectorRatio, 3);
            Assert.Equal(0.64f, reloaded.WorkspaceRightTopRatio, 3);
            Assert.False(reloaded.WorkspaceInspectorExpanded);
            Assert.True(reloaded.WorkspaceGuidePinned);

            reloaded.ResetToDefaults();
            var reset = MuteStudioSettings.Load(tempSettingsDir);
            Assert.Equal(0.48f, reset.WorkspaceLeftPanelRatio, 3);
            Assert.Equal(0.48f, reset.WorkspaceLeftTopRatio, 3);
            Assert.Equal(0.44f, reset.WorkspaceLeftInspectorRatio, 3);
            Assert.Equal(0.72f, reset.WorkspaceRightTopRatio, 3);
            Assert.True(reset.WorkspaceInspectorExpanded);
            Assert.False(reset.WorkspaceGuidePinned);
        }
        finally
        {
            if (Directory.Exists(tempSettingsDir))
                Directory.Delete(tempSettingsDir, recursive: true);
        }
    }

    [Fact]
    public void ProductionSettingsPathAndCrashLogger_WriteCleanlyToIsolatedTargetDirectory()
    {
        string tempCrashDir = Path.Combine(Path.GetTempPath(), "mute_crash_test_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string prodDir = MuteStudioSettings.GetProductionUserDataDirectory();
            Assert.Contains("Mute Note Studios", prodDir);
            Assert.Contains("Mute Engine", prodDir);

            var testEx = new InvalidOperationException("Simulated production crash test.");
            string logPath = MuteEngine.Studio.Program.WriteCrashReport(testEx, tempCrashDir);
            Assert.True(File.Exists(logPath));

            string logText = File.ReadAllText(logPath);
            Assert.Contains("Mute Engine Studio Crash Report", logText);
            Assert.Contains("Simulated production crash test.", logText);
        }
        finally
        {
            if (Directory.Exists(tempCrashDir))
                Directory.Delete(tempCrashDir, recursive: true);
        }
    }

    [Fact]
    public void MultiTabDirtyState_SaveTabAtAndProjectSwitchConfirmation_IsolateFileWrites()
    {
        RunInHeadlessStudio((app, _) =>
        {
            string secondScriptPath = Path.Combine(app.Project.RootDirectory, "scripts", "second_scene.mscript");
            File.WriteAllText(secondScriptPath, "storyline \"second\" {\n\t\"Initial second scene.\"\n}\n");
            app.Project.RefreshAssetRegistry();

            var tab0 = app.Tabs[0];
            app.OpenOrFocusScriptTab(secondScriptPath);
            var tab1 = app.ActiveTab!;

            tab0.InsertTextAtCursor("// Tab 0 dirty edit\n");
            tab1.InsertTextAtCursor("// Tab 1 dirty edit\n");
            Assert.True(tab0.IsDirty);
            Assert.True(tab1.IsDirty);

            // Save only tab 0 via SaveTabAt(0)
            app.SaveTabAt(0);
            Assert.False(tab0.IsDirty);
            Assert.True(tab1.IsDirty);
            Assert.Contains("// Tab 0 dirty edit", File.ReadAllText(tab0.FullPath));
            Assert.DoesNotContain("// Tab 1 dirty edit", File.ReadAllText(tab1.FullPath));

            // Request project switch while tab 1 is still dirty
            string secondProjDir = Path.Combine(Path.GetTempPath(), "mute_switch_proj_" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                var projectB = MuteProject.CreateNew(secondProjDir, "Second Project");
                app.RequestLoadProject(projectB);
                Assert.True(app.HasPendingDirtyConfirmation);

                app.ResolvePendingDirtyConfirmation(MuteEngine.Studio.Editor.Modals.DirtyModalResolution.SaveAndContinue);
                Assert.False(app.HasPendingDirtyConfirmation);
                Assert.Equal("Second Project", app.Project.Settings.Title);
                Assert.Contains("// Tab 1 dirty edit", File.ReadAllText(secondScriptPath));
            }
            finally
            {
                if (Directory.Exists(secondProjDir))
                    Directory.Delete(secondProjDir, recursive: true);
            }
        });
    }

    [Fact]
    public void WorkspaceLayoutSettings_OutOfBoundsRatiosClamp_AndResetSyncsLiveAudio()
    {
        string tempSettingsDir = Path.Combine(Path.GetTempPath(), "mute_clamp_settings_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(tempSettingsDir);
            File.WriteAllText(
                Path.Combine(tempSettingsDir, "user-settings.json"),
                "{\n  \"workspace.leftPanelRatio\": -5.0,\n  \"workspace.leftTopRatio\": 99.0,\n  \"workspace.leftInspectorRatio\": 0.01,\n  \"workspace.rightTopRatio\": 12.0\n}\n");

            var settings = MuteStudioSettings.Load(tempSettingsDir);
            Assert.Equal(0.22f, settings.WorkspaceLeftPanelRatio, 3);
            Assert.Equal(0.80f, settings.WorkspaceLeftTopRatio, 3);
            Assert.Equal(0.20f, settings.WorkspaceLeftInspectorRatio, 3);
            Assert.Equal(0.85f, settings.WorkspaceRightTopRatio, 3);
        }
        finally
        {
            if (Directory.Exists(tempSettingsDir))
                Directory.Delete(tempSettingsDir, recursive: true);
        }

        RunInHeadlessStudio((app, _) =>
        {
            app.Settings.AudioVolume = 0.75f;
            app.Settings.AudioMuted = true;
            app.ApplyLayoutFromSettings();

            app.Settings.ResetToDefaults();
            app.ApplyLayoutFromSettings();
            Assert.Equal(MuteStudioSettings.BuiltInDefaultAudioVolume, app.Settings.AudioVolume, 3);
            Assert.False(app.Settings.AudioMuted);
        });
    }

    private static void RunInHeadlessStudio(Action<MuteStudioApp, HeadlessMockRenderer> testBody)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_headless_ui_" + Guid.NewGuid().ToString("N")[..8]);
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

            app.ClipboardProvider = () => "mina *expression.annoyed* \"Pasted line.\"";

            testBody(app, renderer);
        }
        finally
        {
            ImGui.DestroyContext(ctx);
            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup failure
            }
        }
    }
}
