using System.Buffers.Binary;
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
public sealed class EditorErgonomicsAndFileInspectorTests
{
    [Fact]
    public void EnterIndentation_TabWidth2_AndMuteScriptFormatter_WorkAsExpected()
    {
        // 1. Direct formatter unit checks
        string messy =
            "  char   mina=\"Mina\"   \n\n\n\n" +
            " mina   *expression.neutral,position.center*   \"Hello!\"   //greeting  \n" +
            "    \"Indented 4 spaces continuation.\"   \n" +
            "  \"Indented 2 spaces continuation.\"\n\n\n";

        string formatted = MuteScriptFormatter.Format(messy);
        string[] fLines = formatted.Split('\n');

        Assert.Equal("char mina = \"Mina\"", fLines[0]);
        Assert.Equal(string.Empty, fLines[1]);
        Assert.Equal("mina *expression.neutral position.center* \"Hello!\"  // greeting", fLines[2]);
        Assert.Equal("\t\"Indented 4 spaces continuation.\"", fLines[3]);
        Assert.Equal("\t\"Indented 2 spaces continuation.\"", fLines[4]);

        // 2. Visual column 2-space tab math checks
        Assert.Equal(2, ScriptEditorPanel.EditorTabSize);
        Assert.Equal(0, ScriptEditorPanel.GetVisualColumn("\t\"Hello\"", 0));
        Assert.Equal(2, ScriptEditorPanel.GetVisualColumn("\t\"Hello\"", 1));
        Assert.Equal(3, ScriptEditorPanel.GetVisualColumn("\t\"Hello\"", 2));
        Assert.Equal(0, ScriptEditorPanel.MapVisualOffsetToLogicalCol("\t\"Hello\"", 0, 8, 0.4f));
        Assert.Equal(1, ScriptEditorPanel.MapVisualOffsetToLogicalCol("\t\"Hello\"", 0, 8, 1.8f));
        Assert.Equal(2, ScriptEditorPanel.MapVisualOffsetToLogicalCol("\t\"Hello\"", 0, 8, 3.0f));

        // 3. Headless Studio Enter auto-indent, Tab/Shift+Tab, and Shift+Alt+F Prettifier + Undo
        RunInHeadlessStudio(app =>
        {
            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            tab.Lines.Add("mina");
            tab.CursorLine = 1;
            tab.CursorCol = 4;
            app.StepFrame();

            // Pressing Enter on unindented speaker header stays at col 0 until user explicitly indents
            app.EnqueueKey(GlfwKey.Enter);
            app.StepFrame();
            Assert.Equal(2, tab.CursorLine);
            Assert.Equal(0, tab.CursorCol);
            Assert.Equal(string.Empty, tab.Lines[2]);

            // User explicitly presses Tab -> inserts '\t' (rendered as 2 spaces)
            app.EnqueueKey(GlfwKey.Tab);
            app.EnqueueText("\"First continuation\"");
            app.StepFrame();
            Assert.Equal("\t\"First continuation\"", tab.Lines[2]);

            // Pressing Enter on an already tab-indented line preserves '\t'
            app.EnqueueKey(GlfwKey.Enter);
            app.StepFrame();
            Assert.Equal(3, tab.CursorLine);
            Assert.Equal(1, tab.CursorCol);
            Assert.Equal("\t", tab.Lines[3]);

            app.EnqueueText("\"Second continuation\"");
            app.StepFrame();
            Assert.Equal("\t\"Second continuation\"", tab.Lines[3]);

            // Shift+Tab unindents the '\t' cleanly back to col 0
            app.EnqueueKey(GlfwKey.Tab, GlfwModifier.Shift);
            app.StepFrame();
            Assert.Equal("\"Second continuation\"", tab.Lines[3]);

            // Two-space indented line also preserves its 2-space indent on Enter, and Shift+Alt+F normalizes it to '\t'
            tab.Lines[3] = "  \"Two space line\"";
            tab.CursorLine = 3;
            tab.CursorCol = tab.Lines[3].Length;
            app.EnqueueKey(GlfwKey.Enter);
            app.StepFrame();
            Assert.Equal("  ", tab.Lines[4]);
            Assert.Equal(2, tab.CursorCol);

            app.EnqueueText("\"Third line\"");
            app.StepFrame();
            Assert.Equal("  \"Third line\"", tab.Lines[4]);

            // Trigger Shift+Alt+F shortcut -> normalizes 2-space continuation lines to '\t'
            app.EnqueueKey(GlfwKey.F, GlfwModifier.Shift | GlfwModifier.Alt);
            app.StepFrame();
            Assert.Equal("\t\"Two space line\"", tab.Lines[3]);
            Assert.Equal("\t\"Third line\"", tab.Lines[4]);

            // Ctrl+Z undoes the format operation cleanly in a single step
            app.EnqueueKey(GlfwKey.Z, GlfwModifier.Control);
            app.StepFrame();
            Assert.Equal("  \"Two space line\"", tab.Lines[3]);
            Assert.Equal("  \"Third line\"", tab.Lines[4]);
        });
    }

    [Fact]
    public void AutoClosingQuotesAndDirectives_TypeOver_BackspacePair_Wrap_AndContextGuards_WorkCleanly()
    {
        RunInHeadlessStudio(app =>
        {
            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char mina = \"Mina\"");
            tab.Lines.Add(string.Empty);
            tab.CursorLine = 1;
            tab.CursorCol = 0;
            app.StepFrame();

            // 1. Typing '*' auto-closes '**' with cursor between; paired Backspace removes both
            app.EnqueueChar('*');
            app.StepFrame();
            Assert.Equal("**", tab.Lines[1]);
            Assert.Equal(1, tab.CursorCol);

            app.EnqueueKey(GlfwKey.Backspace);
            app.StepFrame();
            Assert.Equal(string.Empty, tab.Lines[1]);
            Assert.Equal(0, tab.CursorCol);

            // 2. Typing '"' auto-closes '""' with cursor between; paired Backspace removes both
            app.EnqueueChar('"');
            app.StepFrame();
            Assert.Equal("\"\"", tab.Lines[1]);
            Assert.Equal(1, tab.CursorCol);

            app.EnqueueKey(GlfwKey.Backspace);
            app.StepFrame();
            Assert.Equal(string.Empty, tab.Lines[1]);

            // 3. Full natural typing flow with '*' inside dialogue string + type-over closing '*' and '"'
            app.EnqueueText("mina *bg.classroom* \"Wait *what* is that?\"");
            app.StepFrame();
            Assert.Equal("mina *bg.classroom* \"Wait *what* is that?\"", tab.Lines[1]);

            // 4. Escaped quote '\"' inside dialogue string does NOT prematurely type-over closing quote
            tab.Lines.Add(string.Empty);
            tab.CursorLine = 2;
            tab.CursorCol = 0;
            app.EnqueueText("mina \"She said \\\"hi\\\"!\"");
            app.StepFrame();
            Assert.Equal("mina \"She said \\\"hi\\\"!\"", tab.Lines[2]);

            // 5. Unclosed string & unclosed directive only insert a single closing delimiter instead of doubling
            tab.Lines.Add("mina \"Unclosed text");
            tab.CursorLine = 3;
            tab.CursorCol = tab.Lines[3].Length;
            app.EnqueueChar('"');
            app.StepFrame();
            Assert.Equal("mina \"Unclosed text\"", tab.Lines[3]);

            tab.Lines.Add("mina *bg.classroom");
            tab.CursorLine = 4;
            tab.CursorCol = tab.Lines[4].Length;
            app.EnqueueChar('*');
            app.StepFrame();
            Assert.Equal("mina *bg.classroom*", tab.Lines[4]);

            // 6. Comments suppress auto-closing
            tab.Lines.Add("// note ");
            tab.CursorLine = 5;
            tab.CursorCol = tab.Lines[5].Length;
            app.EnqueueChar('"');
            app.EnqueueChar('*');
            app.StepFrame();
            Assert.Equal("// note \"*", tab.Lines[5]);

            // 7. Selection wrapping for '"' and '*'
            tab.Lines.Add("hello");
            tab.CursorLine = 6;
            tab.SelectionAnchorLine = 6;
            tab.SelectionAnchorCol = 0;
            tab.CursorCol = 5;
            app.EnqueueChar('"');
            app.StepFrame();
            Assert.Equal("\"hello\"", tab.Lines[6]);

            // 8. Disabling editor.autoClosingPairs turns off auto-closing & paired backspace
            app.Settings.EditorAutoClosingPairs = false;
            tab.ClearSelection();
            tab.Lines.Add(string.Empty);
            tab.CursorLine = 7;
            tab.CursorCol = 0;
            app.EnqueueChar('"');
            app.StepFrame();
            Assert.Equal("\"", tab.Lines[7]);
            app.Settings.EditorAutoClosingPairs = true;

            // 9. Rich Text & Escaped Quotations wrapping/unwrapping shortcuts (Ctrl+B, Ctrl+I, Ctrl+U, Ctrl+Shift+S, Ctrl+Shift+')
            tab.Lines[1] = "mina \"Hello world\"";
            // Select "world" (cols 12..17) inside the dialogue string
            tab.SelectionAnchorLine = 1;
            tab.SelectionAnchorCol = 12;
            tab.CursorLine = 1;
            tab.CursorCol = 17;

            // Ctrl+B wraps "world" in [b]world[/b] and keeps "world" selected
            app.EnqueueKey(GlfwKey.B, GlfwModifier.Control);
            app.StepFrame();
            Assert.Equal("mina \"Hello [b]world[/b]\"", tab.Lines[1]);
            Assert.Equal("world", tab.GetSelectedText());

            // Pressing Ctrl+B again unwraps [b]...[/b] cleanly!
            app.EnqueueKey(GlfwKey.B, GlfwModifier.Control);
            app.StepFrame();
            Assert.Equal("mina \"Hello world\"", tab.Lines[1]);
            Assert.Equal("world", tab.GetSelectedText());

            // Ctrl+I, Ctrl+U, and Ctrl+Shift+S wrap Italic, Underline, and Strikethrough
            app.EnqueueKey(GlfwKey.I, GlfwModifier.Control);
            app.StepFrame();
            Assert.Equal("mina \"Hello [i]world[/i]\"", tab.Lines[1]);

            app.EnqueueKey(GlfwKey.I, GlfwModifier.Control);
            app.EnqueueKey(GlfwKey.U, GlfwModifier.Control);
            app.StepFrame();
            Assert.Equal("mina \"Hello [u]world[/u]\"", tab.Lines[1]);

            app.EnqueueKey(GlfwKey.U, GlfwModifier.Control);
            app.EnqueueKey(GlfwKey.S, GlfwModifier.Control | GlfwModifier.Shift);
            app.StepFrame();
            Assert.Equal("mina \"Hello [s]world[/s]\"", tab.Lines[1]);

            // Unwrap [s] and press Ctrl+Shift+' (Quotations) inside a dialogue string -> wraps with escaped quotes \"world\"!
            app.EnqueueKey(GlfwKey.S, GlfwModifier.Control | GlfwModifier.Shift);
            app.EnqueueKey(GlfwKey.Apostrophe, GlfwModifier.Control | GlfwModifier.Shift);
            app.StepFrame();
            Assert.Equal("mina \"Hello \\\"world\\\"\"", tab.Lines[1]);
            Assert.Equal("world", tab.GetSelectedText());

            // Pressing Ctrl+Shift+' again unwraps \"world\" back to world!
            app.EnqueueKey(GlfwKey.Apostrophe, GlfwModifier.Control | GlfwModifier.Shift);
            app.StepFrame();
            Assert.Equal("mina \"Hello world\"", tab.Lines[1]);
        });
    }

    [Fact]
    public void AutoClosingCurlyBraces_BlockHeader_DialogueInterpolation_Wrap_AndThreeLineEnterSplit_WorkCleanly()
    {
        RunInHeadlessStudio(app =>
        {
            var tab = app.ActiveTab!;
            tab.Lines.Clear();
            tab.Lines.Add("char user = \"Anon\"");
            tab.Lines.Add(string.Empty);
            tab.CursorLine = 1;
            tab.CursorCol = 0;
            app.StepFrame();

            // 1. Storyline block header: typing 'storyline "intro" {' auto-closes to 'storyline "intro" {}' with cursor between
            app.EnqueueText("storyline \"intro\" ");
            app.EnqueueChar('{');
            app.StepFrame();
            Assert.Equal("storyline \"intro\" {}", tab.Lines[1]);
            Assert.Equal(19, tab.CursorCol);

            // 2. Pressing Enter between '{|}' expands into 3 lines: header, indented body line (with cursor), and outer closing '}'
            app.EnqueueKey(GlfwKey.Enter);
            app.StepFrame();
            Assert.Equal("storyline \"intro\" {", tab.Lines[1]);
            Assert.Equal("\t", tab.Lines[2]);
            Assert.Equal("}", tab.Lines[3]);
            Assert.Equal(2, tab.CursorLine);
            Assert.Equal(1, tab.CursorCol);

            // 3. Dialogue string variable interpolation: typing '{' inside "..." auto-closes '{}', and typing '}' types over closing brace
            app.EnqueueChar('"');
            app.EnqueueText("Hello, ");
            app.EnqueueChar('{');
            app.StepFrame();
            Assert.Equal("\t\"Hello, {}\"", tab.Lines[2]);

            // Paired backspace inside empty '{}' removes both '{' and '}'
            app.EnqueueKey(GlfwKey.Backspace);
            app.StepFrame();
            Assert.Equal("\t\"Hello, \"", tab.Lines[2]);

            // Re-type '{user}!' using type-over on '}' and '"'
            app.EnqueueChar('{');
            app.EnqueueText("user");
            app.EnqueueChar('}');
            app.EnqueueChar('!');
            app.EnqueueChar('"');
            app.StepFrame();
            Assert.Equal("\t\"Hello, {user}!\"", tab.Lines[2]);

            // 4. Selection wrapping with '{' wraps selected text asymmetrically with '{' and '}'
            tab.Lines.Insert(3, "\t\"Welcome player\"");
            tab.SelectionAnchorLine = 3;
            tab.SelectionAnchorCol = 10; // 'p' of player
            tab.CursorLine = 3;
            tab.CursorCol = 16; // end of player
            app.EnqueueChar('{');
            app.StepFrame();
            Assert.Equal("\t\"Welcome {player}\"", tab.Lines[3]);
            Assert.Equal("player", tab.GetSelectedText());
        });
    }

    [Fact]
    public void IndentGuides_ComputeLineIndentLevels_PreservesContinuousGuidesAcrossBlankLinesAndWrappedSubRows()
    {
        var lines = new List<string>
        {
            "char mute = \"Mute\"",
            "",
            "storyline \"intro\" {",
            "",
            "\t\"First line\"",
            "",
            "\tif true {",
            "\t\t\"Nested line\"",
            "",
            "\t}",
            "",
            "}"
        };

        var levels = new List<int>();
        ScriptEditorPanel.ComputeLineIndentLevels(lines, levels);

        Assert.Equal(lines.Count, levels.Count);
        Assert.Equal(0, levels[0]); // char mute = "Mute"
        Assert.Equal(0, levels[1]); // blank line at top level
        Assert.Equal(0, levels[2]); // storyline "intro" {
        Assert.Equal(1, levels[3]); // blank line right after '{' inherits level 1
        Assert.Equal(1, levels[4]); // \t"First line"
        Assert.Equal(1, levels[5]); // blank line between level-1 lines
        Assert.Equal(1, levels[6]); // \tif true {
        Assert.Equal(2, levels[7]); // \t\t"Nested line"
        Assert.Equal(2, levels[8]); // blank line before inner '}' inherits level 2
        Assert.Equal(1, levels[9]); // \t}
        Assert.Equal(1, levels[10]); // blank line before outer '}' inherits level 1
        Assert.Equal(0, levels[11]); // }
    }

    [Fact]
    public void WorkspaceRelocation_CollapsibleFileInspector_ImageScriptAndAudioWaveformScrubbing_WorkCleanly()
    {
        RunInHeadlessStudio(app =>
        {
            double fakeClock = 10.0;
            app.ClockSeconds = () => fakeClock;

            app.StepFrame();
            app.StepFrame();

            var io = ImGui.GetIO();
            float splitX = MathF.Floor(io.DisplaySize.X * 0.48f);

            // 1. Verify Panel Relocation:
            // Left Column (X < splitX): StagePreview (top), ProjectDirectory (middle), FileInspector (bottom)
            // Right Column (X >= splitX): ScriptEditor (top), Errors & Warnings (bottom)
            Assert.True(app.StagePreview.LastStageMin.X < splitX);
            Assert.Equal(0.0f, app.FileInspector.LastPanelPos.X);
            Assert.Equal(splitX, app.FileInspector.LastPanelSize.X);
            Assert.True(app.ScriptEditor.LastCaretScreenPos.X > splitX);

            Assert.True(app.ProjectDirectory.TryGetRowScreenCenter("assets", out float2 topDirRowCenter));
            Assert.True(topDirRowCenter.X < splitX);
            Assert.True(topDirRowCenter.Y > app.StagePreview.LastStageMax.Y);
            Assert.True(topDirRowCenter.Y < app.FileInspector.LastPanelPos.Y);

            // 2. Inspect Image asset -> Image Viewer populates dimensions & mode
            string dropDir = app.SelectedDirectoryRelative;
            app.ProjectDirectory.SelectSingle(app.Project, "assets/bg/classroom.png", ref dropDir);
            app.SelectedDirectoryRelative = dropDir;
            fakeClock += 0.016;
            app.StepFrame();

            Assert.Equal(MuteInspectorMode.Image, app.FileInspector.ActiveMode);
            Assert.Equal("assets/bg/classroom.png", app.FileInspector.InspectedRelativePath);
            Assert.True(app.FileInspector.LastInspectedImageDimensions.X > 0);
            Assert.True(app.FileInspector.LastInspectedImageDimensions.Y > 0);

            // 3. Inspect Script -> Script Viewer populates line & beat counts
            app.ProjectDirectory.SelectSingle(app.Project, "scripts/main.mscript", ref dropDir);
            app.SelectedDirectoryRelative = dropDir;
            fakeClock += 0.016;
            app.StepFrame();

            Assert.Equal(MuteInspectorMode.Script, app.FileInspector.ActiveMode);
            Assert.True(app.FileInspector.LastInspectedScriptLineCount > 5);
            Assert.True(app.FileInspector.LastInspectedScriptBeatCount > 1);

            // 4. Inspect Audio asset -> Waveform decodes real WAV peaks WITHOUT auto-playing
            app.ProjectDirectory.SelectSingle(app.Project, "assets/bgm/rain_loop.wav", ref dropDir);
            app.SelectedDirectoryRelative = dropDir;
            fakeClock += 0.016;
            app.StepFrame();

            Assert.Equal(MuteInspectorMode.Audio, app.FileInspector.ActiveMode);
            Assert.False(app.Audio.IsAuditioning);
            Assert.NotNull(app.FileInspector.LastWaveformData);
            Assert.Equal(MuteAudioWaveformCache.DefaultBucketCount, app.FileInspector.LastWaveformData!.MaxPeaks.Length);
            Assert.True(app.FileInspector.LastWaveformData.MaxAbsPeak > 0.01f);
            Assert.True(app.FileInspector.LastWaveformData.DurationSeconds > 0.1);

            double duration = app.FileInspector.LastWaveformData.DurationSeconds;
            string rainFullPath = Path.Combine(app.Project.RootDirectory, "assets", "bgm", "rain_loop.wav");

            // Click Play button in File Inspector -> starts playback & advances needle with clock
            SimulateClick(app, io, ref fakeClock, app.FileInspector.LastAudioPlayPauseButtonCenter);
            Assert.True(app.Audio.IsAuditionActivelyPlaying);

            fakeClock += 0.10;
            app.StepFrame();
            double posAfterPlay = app.Audio.GetAuditionPositionSeconds(rainFullPath, duration);
            Assert.True(posAfterPlay >= 0.08);

            // Click & drag on Waveform to scrub to 50% then 80% of track duration
            float2 wMin = app.FileInspector.LastWaveformRectMin;
            float2 wMax = app.FileInspector.LastWaveformRectMax;
            Assert.True(wMax.X - wMin.X > 100.0f);

            float midY = (wMin.Y + wMax.Y) * 0.5f;
            float x50 = wMin.X + (wMax.X - wMin.X) * 0.50f;
            float x80 = wMin.X + (wMax.X - wMin.X) * 0.80f;

            io.AddMousePosEvent(x50, midY);
            fakeClock += 0.016;
            app.StepFrame();
            io.AddMouseButtonEvent((int)ImGuiMouseButton.Left, true);
            fakeClock += 0.016;
            app.StepFrame();

            double scrubbed50 = app.Audio.GetAuditionPositionSeconds(rainFullPath, duration);
            Assert.InRange(scrubbed50, duration * 0.42, duration * 0.58);

            io.AddMousePosEvent(x80, midY);
            fakeClock += 0.016;
            app.StepFrame();
            double scrubbed80 = app.Audio.GetAuditionPositionSeconds(rainFullPath, duration);
            Assert.InRange(scrubbed80, duration * 0.72, duration * 0.88);

            io.AddMouseButtonEvent((int)ImGuiMouseButton.Left, false);
            fakeClock += 0.016;
            app.StepFrame();

            // Click Stop button -> resets audition
            SimulateClick(app, io, ref fakeClock, app.FileInspector.LastAudioStopButtonCenter);
            Assert.False(app.Audio.IsAuditioning);

            // 5. Collapse File Inspector via header toggle -> shrinks to CollapsedHeaderHeight (28px), then expand back
            float expandedHeight = app.FileInspector.LastPanelSize.Y;
            Assert.True(expandedHeight > 80.0f);

            SimulateClick(app, io, ref fakeClock, app.FileInspector.LastHeaderToggleCenter);
            Assert.False(app.FileInspector.IsExpanded);
            fakeClock += 0.016;
            app.StepFrame();
            Assert.Equal(FileInspectorPanel.CollapsedHeaderHeight, app.FileInspector.LastPanelSize.Y);

            SimulateClick(app, io, ref fakeClock, app.FileInspector.LastHeaderToggleCenter);
            Assert.True(app.FileInspector.IsExpanded);
            fakeClock += 0.016;
            app.StepFrame();
            Assert.Equal(expandedHeight, app.FileInspector.LastPanelSize.Y);
        });
    }

    [Fact]
    public void Formatter_WipUnclosedTokens_AndFormatDocument_NoOpUndoAndBlankLineCursorRemap()
    {
        // 1. WIP unclosed string/directive preservation & comment spacing normalization
        string[] wipInput =
        [
            "mina \"Unclosed dialogue string at EOF",
            "  mina *bg.classroom",
            "//comment without space",
            "\t//indented continuation comment"
        ];

        var formattedWip = MuteScriptFormatter.FormatLines(wipInput);
        Assert.Equal("mina \"Unclosed dialogue string at EOF", formattedWip[0]);
        Assert.Equal("\tmina *bg.classroom", formattedWip[1]);
        Assert.Equal("// comment without space", formattedWip[2]);
        Assert.Equal("\t// indented continuation comment", formattedWip[3]);

        // 2. FormatDocument no-op guard: clean document must return false without pushing undo or marking dirty
        var cleanTab = new OpenScriptTab
        {
            FullPath = Path.GetFullPath("scripts/clean.mscript"),
            FileName = "clean.mscript"
        };
        cleanTab.Lines.AddRange(["char mina = \"Mina\"", "", "mina \"Hello.\""]);
        cleanTab.MarkSaved();

        Assert.False(cleanTab.IsDirty);
        Assert.Equal(0, cleanTab.UndoCount);
        Assert.False(cleanTab.FormatDocument());
        Assert.False(cleanTab.IsDirty);
        Assert.Equal(0, cleanTab.UndoCount);

        // 3. Collapsing 5 blank lines remaps CursorLine accurately & round-trips via Undo
        var gapTab = new OpenScriptTab
        {
            FullPath = Path.GetFullPath("scripts/gaps.mscript"),
            FileName = "gaps.mscript"
        };
        gapTab.Lines.AddRange([
            "char mina = \"Mina\"",
            "",
            "",
            "",
            "",
            "",
            "  \"Continuation line.\""
        ]);
        gapTab.MarkSaved();
        gapTab.CursorLine = 6;
        gapTab.CursorCol = 4;

        Assert.True(gapTab.FormatDocument());
        Assert.True(gapTab.IsDirty);
        Assert.Equal(1, gapTab.UndoCount);
        Assert.Equal(3, gapTab.Lines.Count);
        Assert.Equal("\t\"Continuation line.\"", gapTab.Lines[2]);
        Assert.Equal(2, gapTab.CursorLine);

        Assert.True(gapTab.Undo());
        Assert.Equal(7, gapTab.Lines.Count);
        Assert.Equal(6, gapTab.CursorLine);
        Assert.False(gapTab.IsDirty);
    }

    [Fact]
    public void WaveformCache_NegativeDecodeCaching_AndInMemoryRiffWavStreamBitDepths_WorkAsExpected()
    {
        // 1. Negative decode caching prevents per-frame stream thrashing on corrupt/unsupported files
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_wave_test_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            string badFile = Path.Combine(tempDir, "corrupt.wav");
            File.WriteAllBytes(badFile, [0x01, 0x02, 0x03, 0x04, 0x05]);

            var cache = new MuteAudioWaveformCache();
            for (int frame = 0; frame < 60; frame++)
            {
                Assert.False(cache.TryGetOrDecode(badFile, sdlMixerInitialized: false, out var wf));
                Assert.Null(wf);
            }
            Assert.Equal(1, cache.DecodeAttemptCount);

            // Updating file contents + LastWriteTimeUtc allows fresh decode
            using var valid16 = BuildWavMemoryStream(audioFormat: 1, bitsPerSample: 16, channels: 1, sampleRate: 22050, includeOddJunkChunk: false);
            File.WriteAllBytes(badFile, valid16.ToArray());
            File.SetLastWriteTimeUtc(badFile, DateTime.UtcNow.AddSeconds(5));

            Assert.True(cache.TryGetOrDecode(badFile, sdlMixerInitialized: false, out var decodedWf));
            Assert.NotNull(decodedWf);
            Assert.Equal(2, cache.DecodeAttemptCount);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }

        // 2. Direct Stream decoding across 8-bit unsigned, 24-bit signed (with odd JUNK chunk padding), 32-bit IEEE float, and truncated header
        using var wav8 = BuildWavMemoryStream(audioFormat: 1, bitsPerSample: 8, channels: 1, sampleRate: 11025, includeOddJunkChunk: false);
        Assert.True(MuteAudioWaveformCache.TryDecodeRiffWav(wav8, DateTime.UtcNow, out var data8));
        Assert.True(data8.MaxAbsPeak > 0.4f);

        using var wav24OddChunk = BuildWavMemoryStream(audioFormat: 1, bitsPerSample: 24, channels: 2, sampleRate: 44100, includeOddJunkChunk: true);
        Assert.True(MuteAudioWaveformCache.TryDecodeRiffWav(wav24OddChunk, DateTime.UtcNow, out var data24));
        Assert.Equal(2, data24.Channels);
        Assert.True(data24.MaxAbsPeak > 0.4f);

        using var wav32Float = BuildWavMemoryStream(audioFormat: 3, bitsPerSample: 32, channels: 1, sampleRate: 48000, includeOddJunkChunk: false);
        Assert.True(MuteAudioWaveformCache.TryDecodeRiffWav(wav32Float, DateTime.UtcNow, out var data32f));
        Assert.True(data32f.MaxAbsPeak > 0.7f);

        using var truncated = new MemoryStream("RIFF\x10\0\0\0WAVEfmt "u8.ToArray());
        Assert.False(MuteAudioWaveformCache.TryDecodeRiffWav(truncated, DateTime.UtcNow, out _));
    }

    private static MemoryStream BuildWavMemoryStream(
        ushort audioFormat,
        ushort bitsPerSample,
        ushort channels,
        int sampleRate,
        bool includeOddJunkChunk)
    {
        int bytesPerSample = bitsPerSample / 8;
        ushort blockAlign = (ushort)(channels * bytesPerSample);
        int byteRate = sampleRate * blockAlign;
        int frameCount = 512;
        int dataSize = frameCount * blockAlign;

        var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true);

        int junkPayloadLen = includeOddJunkChunk ? 5 : 0; // odd size requires 1 pad byte in RIFF
        int junkTotalBytes = includeOddJunkChunk ? (8 + junkPayloadLen + 1) : 0;
        int riffSize = 4 + (8 + 16) + junkTotalBytes + (8 + dataSize);

        bw.Write("RIFF"u8);
        bw.Write(riffSize);
        bw.Write("WAVE"u8);

        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write(audioFormat);
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(byteRate);
        bw.Write(blockAlign);
        bw.Write(bitsPerSample);

        if (includeOddJunkChunk)
        {
            bw.Write("JUNK"u8);
            bw.Write(junkPayloadLen);
            bw.Write(new byte[junkPayloadLen]);
            bw.Write((byte)0); // RIFF even-byte alignment pad
        }

        bw.Write("data"u8);
        bw.Write(dataSize);

        Span<byte> sampleBytes = stackalloc byte[4];
        for (int f = 0; f < frameCount; f++)
        {
            float amp = MathF.Sin((f / 32.0f) * MathF.Tau) * 0.8f;
            for (int ch = 0; ch < channels; ch++)
            {
                if (audioFormat == 3 && bitsPerSample == 32)
                {
                    BinaryPrimitives.WriteSingleLittleEndian(sampleBytes, amp);
                    bw.Write(sampleBytes[..4]);
                }
                else if (bitsPerSample == 8)
                {
                    byte u8 = (byte)Math.Clamp((int)MathF.Round(128.0f + amp * 127.0f), 0, 255);
                    bw.Write(u8);
                }
                else if (bitsPerSample == 16)
                {
                    short s16 = (short)Math.Clamp((int)MathF.Round(amp * 32767.0f), short.MinValue, short.MaxValue);
                    BinaryPrimitives.WriteInt16LittleEndian(sampleBytes[..2], s16);
                    bw.Write(sampleBytes[..2]);
                }
                else if (bitsPerSample == 24)
                {
                    int s24 = Math.Clamp((int)MathF.Round(amp * 8388607.0f), -8388608, 8388607);
                    bw.Write((byte)(s24 & 0xFF));
                    bw.Write((byte)((s24 >> 8) & 0xFF));
                    bw.Write((byte)((s24 >> 16) & 0xFF));
                }
            }
        }

        bw.Flush();
        ms.Position = 0;
        return ms;
    }

    private static void SimulateClick(MuteStudioApp app, ImGuiIOPtr io, ref double fakeClock, float2 pos)
    {
        io.AddMousePosEvent(pos.X, pos.Y);
        fakeClock += 0.016;
        app.StepFrame();
        io.AddMouseButtonEvent((int)ImGuiMouseButton.Left, true);
        fakeClock += 0.016;
        app.StepFrame();
        io.AddMouseButtonEvent((int)ImGuiMouseButton.Left, false);
        fakeClock += 0.016;
        app.StepFrame();
    }

    private static void RunInHeadlessStudio(Action<MuteStudioApp> testBody)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_ergonomics_insp_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);

        ImGuiContextPtr ctx = ImGui.CreateContext();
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

            testBody(app);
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
