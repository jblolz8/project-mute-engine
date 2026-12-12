using MuteEngine.Core.Scripting;

namespace MuteEngine.Tests;

public sealed class CursorScrubberAndEvaluatorTests
{
    private const string InlineReferenceScript =
        """
        char mina = "Mina"
        *bg.classroom transition.dissolve bgm.rain_loop*

        "The rain hasn't stopped since morning." "Everyone in the room looks half-asleep."

        mina *expression.annoyed position.left* "You smell like garbage and motor oil." *expression.smirk* "What a promising career."
        """;

    [Fact]
    public void BlankLineAfterNarration_HoldsExtendedNarrationAndSceneState()
    {
        var parsed = MuteParserAndLinter.ParseAndLint(InlineReferenceScript, "test.mute");
        var state = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 4, cursorColumn: 0);

        Assert.Equal("classroom", state.ActiveBackground);
        Assert.Equal("dissolve", state.ActiveTransition);
        Assert.Equal("rain_loop", state.ActiveBgm);
        Assert.Equal(string.Empty, state.ActiveSpeakerDisplayName);
        Assert.Equal("The rain hasn't stopped since morning. Everyone in the room looks half-asleep.", state.DialogueText);
    }

    [Fact]
    public void MidLineCursorBetweenBeats_PlaysFirstBeatOnlyUntilCursorPassesSecondBeat()
    {
        var parsed = MuteParserAndLinter.ParseAndLint(InlineReferenceScript, "test.mute");

        // Cursor right after `"You smell like garbage and motor oil."` (col 79)
        var midState = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 5, cursorColumn: 79);
        Assert.Equal("Mina", midState.ActiveSpeakerDisplayName);
        Assert.Equal("You smell like garbage and motor oil.", midState.DialogueText);
        Assert.True(midState.Sprites["mina"].Visible);
        Assert.Equal("annoyed", midState.Sprites["mina"].Expression);
        Assert.Equal("left", midState.Sprites["mina"].PositionSlot);

        // Cursor past the end of the second beat -> plays smirk + extended dialogue
        var endState = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 5, cursorColumn: 130);
        Assert.Equal("smirk", endState.Sprites["mina"].Expression);
        Assert.Equal("You smell like garbage and motor oil. What a promising career.", endState.DialogueText);
    }

    [Fact]
    public void ColumnZeroOnMultiBeatLine_PlaysEntireLine()
    {
        var parsed = MuteParserAndLinter.ParseAndLint(InlineReferenceScript, "test.mute");
        var colZeroState = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 5, cursorColumn: 0);

        Assert.Equal("smirk", colZeroState.Sprites["mina"].Expression);
        Assert.Equal("You smell like garbage and motor oil. What a promising career.", colZeroState.DialogueText);
    }

    [Fact]
    public void MultiLineDownArrowScrubbing_CreatesFreshBoxPerLineWithIndentedSpeakerContinuation_AndHandlesStandaloneSpeaker()
    {
        const string multiLineScript =
            """
            char mina = "Mina"
            mina *expression.annoyed position.left* "You smell like garbage and motor oil."
              *expression.smirk* "What a promising career."
              "Touchy."

            *hide.mina*
            mina
              "Idiot."
            """;

        var parsed = MuteParserAndLinter.ParseAndLint(multiLineScript, "multiline.mute");
        Assert.DoesNotContain(parsed.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);

        var s1 = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 1, cursorColumn: 0);
        Assert.Equal("Mina", s1.ActiveSpeakerDisplayName);
        Assert.Equal("You smell like garbage and motor oil.", s1.DialogueText);
        Assert.Equal("annoyed", s1.Sprites["mina"].Expression);
        Assert.True(s1.Sprites["mina"].Visible);

        var s2 = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 2, cursorColumn: 0);
        Assert.Equal("Mina", s2.ActiveSpeakerDisplayName);
        Assert.Equal("What a promising career.", s2.DialogueText);
        Assert.Equal("smirk", s2.Sprites["mina"].Expression);

        var s3 = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 3, cursorColumn: 0);
        Assert.Equal("Mina", s3.ActiveSpeakerDisplayName);
        Assert.Equal("Touchy.", s3.DialogueText);

        var s5 = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 5, cursorColumn: 0);
        Assert.False(s5.Sprites["mina"].Visible);

        var s7 = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 7, cursorColumn: 0);
        Assert.Equal("Mina", s7.ActiveSpeakerDisplayName);
        Assert.Equal("Idiot.", s7.DialogueText);
        Assert.False(s7.Sprites["mina"].Visible);
    }

    [Fact]
    public void StageBeforeSpeaker_AndShowCharacterBlockScoping_WorkCleanly()
    {
        const string script =
            """
            char mina = "Mina"
            char mute = "Mute"

            "What was that?"

            *show.mina position.right expression.annoyed* mute *expression.neutral position.left* "Are you okay?"
            """;

        var parsed = MuteParserAndLinter.ParseAndLint(script, "stage_before_speaker.mute");
        Assert.Empty(parsed.Diagnostics);

        var narrationState = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 3, cursorColumn: 0);
        Assert.Equal(string.Empty, narrationState.ActiveSpeakerDisplayName);
        Assert.Equal("What was that?", narrationState.DialogueText);
        Assert.False(narrationState.Sprites["mina"].Visible);

        var reactionState = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 5, cursorColumn: 0);
        Assert.Equal("Mute", reactionState.ActiveSpeakerDisplayName);
        Assert.Equal("Are you okay?", reactionState.DialogueText);

        // Mina was scoped inside '*show.mina position.right expression.annoyed*'
        Assert.True(reactionState.Sprites["mina"].Visible);
        Assert.Equal("right", reactionState.Sprites["mina"].PositionSlot);
        Assert.Equal("annoyed", reactionState.Sprites["mina"].Expression);

        // Mute was scoped by speaker 'mute *expression.neutral position.left*'
        Assert.True(reactionState.Sprites["mute"].Visible);
        Assert.Equal("left", reactionState.Sprites["mute"].PositionSlot);
        Assert.Equal("neutral", reactionState.Sprites["mute"].Expression);
    }

    [Fact]
    public void IndentedContinuation_ColumnZeroThoughtReset_AndInlinePauseAndStopTags_WorkAccurately()
    {
        const string script =
            """
            char mina = "Mina"
            mina "Are you an idiot?"
              "Well?"
              "Are./p You./p=1000 An./p Idiot?/s ANSWER."
            "I just don't know what to say."
            """;

        var parsed = MuteParserAndLinter.ParseAndLint(script, "indentation_and_tags.mute");
        Assert.Empty(parsed.Diagnostics);

        // Line 1: mina "Are you an idiot?"
        var s1 = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 1, cursorColumn: 0);
        Assert.Equal("Mina", s1.ActiveSpeakerDisplayName);
        Assert.Equal("Are you an idiot?", s1.DialogueText);

        // Line 2:   "Well?" -> indented continuation keeps Mina, fresh dialogue box!
        var s2 = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 2, cursorColumn: 0);
        Assert.Equal("Mina", s2.ActiveSpeakerDisplayName);
        Assert.Equal("Well?", s2.DialogueText);

        // Line 3:   "Are./p You./p=1000 An./p Idiot?/s ANSWER."
        var beat3 = parsed.Beats[parsed.LineToBeatIndices[3][0]];
        Assert.Equal(5, beat3.DialogueSegments.Count);
        Assert.Equal("Are.", beat3.DialogueSegments[0].Text);
        Assert.Equal(200, beat3.DialogueSegments[0].PauseAfterMs);
        Assert.Equal(" You.", beat3.DialogueSegments[1].Text);
        Assert.Equal(1000, beat3.DialogueSegments[1].PauseAfterMs);
        Assert.Equal(" An.", beat3.DialogueSegments[2].Text);
        Assert.Equal(200, beat3.DialogueSegments[2].PauseAfterMs);
        Assert.Equal(" Idiot?", beat3.DialogueSegments[3].Text);
        Assert.True(beat3.DialogueSegments[3].WaitForClickAfter);
        Assert.Equal(" ANSWER.", beat3.DialogueSegments[4].Text);

        // Stepping onto Line 3 at column 0 shows stripped full line
        var s3Full = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 3, cursorColumn: 0);
        Assert.Equal("Mina", s3Full.ActiveSpeakerDisplayName);
        Assert.Equal("Are. You. An. Idiot? ANSWER.", s3Full.DialogueText);

        // Mid-line cursor BEFORE '/s' stops preview right at "Are. You. An. Idiot?"
        int colBeforeStop = beat3.DialogueSegments[3].RawLineEndCol - 1;
        var s3BeforeStop = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 3, cursorColumn: colBeforeStop);
        Assert.Equal("Are. You. An. Idiot?", s3BeforeStop.DialogueText);

        // Mid-line cursor AFTER '/s' reveals "Are. You. An. Idiot? ANSWER."
        int colAfterStop = beat3.DialogueSegments[3].RawLineEndCol + 1;
        var s3AfterStop = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 3, cursorColumn: colAfterStop);
        Assert.Equal("Are. You. An. Idiot? ANSWER.", s3AfterStop.DialogueText);

        // Line 4: "I just don't know what to say." at Column 0 -> resets speaker to empty (thought/narration) without needing a blank line!
        var s4 = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 4, cursorColumn: 0);
        Assert.Equal(string.Empty, s4.ActiveSpeakerDisplayName);
        Assert.Equal("I just don't know what to say.", s4.DialogueText);

        // Relative speaker continuation inside a block (e.g. unformatted storyline where speaker is at col 0 and continuation is 1 tab '\t')
        const string unformattedStoryline =
            """
            char unknown = "???"
            storyline "continuation" {
            *bgm.kate_kody_butterfly*
            unknown "This is going to be a new beginning."
            	"Where we make stuff for ourselves."
            	"No more opinions of others on how to make it!"
            "Unindented narration resets speaker."
            }
            """;

        var storyParsed = MuteParserAndLinter.ParseAndLint(unformattedStoryline, "continuation.mscript");
        Assert.DoesNotContain(storyParsed.Diagnostics, d => d.Code == "MUTE022");

        var stLine3 = MuteStoryEvaluator.EvaluateAtCursor(storyParsed, cursorLine: 3, cursorColumn: 0);
        Assert.Equal("???", stLine3.ActiveSpeakerDisplayName);
        Assert.Equal("This is going to be a new beginning.", stLine3.DialogueText);

        var stLine4 = MuteStoryEvaluator.EvaluateAtCursor(storyParsed, cursorLine: 4, cursorColumn: 0);
        Assert.Equal("???", stLine4.ActiveSpeakerDisplayName);
        Assert.Equal("Where we make stuff for ourselves.", stLine4.DialogueText);

        var stLine5 = MuteStoryEvaluator.EvaluateAtCursor(storyParsed, cursorLine: 5, cursorColumn: 0);
        Assert.Equal("???", stLine5.ActiveSpeakerDisplayName);
        Assert.Equal("No more opinions of others on how to make it!", stLine5.DialogueText);

        var stLine6 = MuteStoryEvaluator.EvaluateAtCursor(storyParsed, cursorLine: 6, cursorColumn: 0);
        Assert.Equal(string.Empty, stLine6.ActiveSpeakerDisplayName);
        Assert.Equal("Unindented narration resets speaker.", stLine6.DialogueText);
    }

    [Fact]
    public void InlineDialogueTags_ProtectProseSlashes_AllowEscapedSlash_AndFlagInvalidPauseValues()
    {
        const string proseScript =
            """
            "Pronouns like he/she, paths like /page or /start, and escaped 30 m\/s stay untouched."
            """;

        var validParsed = MuteParserAndLinter.ParseAndLint(proseScript, "prose_slashes.mute");
        Assert.Empty(validParsed.Diagnostics);
        var state = MuteStoryEvaluator.EvaluateAtCursor(validParsed, cursorLine: 0, cursorColumn: 0);
        Assert.Equal("Pronouns like he/she, paths like /page or /start, and escaped 30 m/s stay untouched.", state.DialogueText);

        var orphanIndentParsed = MuteParserAndLinter.ParseAndLint("  \"Orphan indented line.\"", "orphan.mute");
        Assert.Contains(orphanIndentParsed.Diagnostics, d => d.Code == "MUTE022");

        var badPauseParsed = MuteParserAndLinter.ParseAndLint("\"Wait./p=abc What?\"", "bad_pause.mute");
        Assert.Contains(badPauseParsed.Diagnostics, d => d.Code == "MUTE036");
    }

    [Fact]
    public void InlineDialogueTags_BackToBackPauseAndStopChaining_CoalescesCleanly()
    {
        var segments = new List<MuteDialogueSegment>();
        var tagSpans = new List<MuteInlineTagSpan>();

        string display = MuteInlineDialogue.ParseDialogueToken("\"Wait./p=500/s Go!\"", 0, segments, tagSpans);

        Assert.Equal("Wait. Go!", display);
        Assert.Equal(2, tagSpans.Count);
        Assert.True(tagSpans[0].IsValid);
        Assert.Equal(MuteInlineTagKind.Pause, tagSpans[0].Kind);
        Assert.Equal(500, tagSpans[0].PauseMs);
        Assert.True(tagSpans[1].IsValid);
        Assert.Equal(MuteInlineTagKind.Stop, tagSpans[1].Kind);

        Assert.Equal(2, segments.Count);
        Assert.Equal("Wait.", segments[0].Text);
        Assert.Equal(500, segments[0].PauseAfterMs);
        Assert.True(segments[0].WaitForClickAfter);

        Assert.Equal(" Go!", segments[1].Text);
        Assert.Equal(0, segments[1].PauseAfterMs);
        Assert.False(segments[1].WaitForClickAfter);
    }

    [Fact]
    public void InlineDialogueTags_ProseBoundaryVsEscapedSlashContract_IsDeterministic()
    {
        var segments = new List<MuteDialogueSegment>();
        var tagSpans = new List<MuteInlineTagSpan>();

        // 1. Word continuation after '/s' ("he/she") -> 0 tag spans
        string heShe = MuteInlineDialogue.ParseDialogueToken("\"Pronoun he/she here.\"", 0, segments, tagSpans);
        Assert.Equal("Pronoun he/she here.", heShe);
        Assert.Empty(tagSpans);
        Assert.Single(segments);

        // 2. Escaped slash ("50 km\/s") -> unescapes to literal "50 km/s" with 0 tag spans
        string escapedSpeed = MuteInlineDialogue.ParseDialogueToken("\"Cruising at 50 km\\/s in orbit.\"", 0, segments, tagSpans);
        Assert.Equal("Cruising at 50 km/s in orbit.", escapedSpeed);
        Assert.Empty(tagSpans);
        Assert.Single(segments);

        // 3. Unescaped "/s " followed by whitespace ("Wait/s Go") -> valid Stop boundary
        string unescapedStop = MuteInlineDialogue.ParseDialogueToken("\"Wait/s Go\"", 0, segments, tagSpans);
        Assert.Equal("Wait Go", unescapedStop);
        Assert.Single(tagSpans);
        Assert.Equal(MuteInlineTagKind.Stop, tagSpans[0].Kind);
        Assert.Equal(2, segments.Count);
        Assert.True(segments[0].WaitForClickAfter);
    }

    [Fact]
    public void SilentCharacterDirectives_DoNotOverwriteSpeakerNameplate_UntilDialogueOrStandaloneHeader()
    {
        const string scriptText =
            """
            char mute = "Mute"
            char dev = "Dev"

            storyline "intro" {
            	mute *position.left expression.smile*
            	dev *position.right expression.count* "An in-studio art program. Maybe even a-"
            	mute *expression.note*

            	input_choice interrupt [
            		"work": "Work on it next week."
            	]

            	mute *expression.write*
            		"Now I speak on an indented continuation."
            	"And unindented narration resets the speaker."
            	mute *hide*
            }
            """;

        var parsed = MuteParserAndLinter.ParseAndLint(scriptText, "silent_directives.mscript");
        Assert.DoesNotContain(parsed.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);

        // 4. Silent character-directive beat at script start (before any dialogue):
        // updates the character sprite while keeping ActiveSpeakerId/ActiveSpeakerDisplayName empty
        var sStart = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 4, cursorColumn: 0);
        Assert.Null(sStart.ActiveSpeakerId);
        Assert.Equal(string.Empty, sStart.ActiveSpeakerDisplayName);
        Assert.True(sStart.Sprites["mute"].Visible);
        Assert.Equal("smile", sStart.Sprites["mute"].Expression);
        Assert.Equal("left", sStart.Sprites["mute"].PositionSlot);

        // 1. Silent beat after another speaker's dialogue (`dev` speaks -> `mute *expression.note*` -> `input_choice`):
        // preserves Dev's nameplate and dialogue while updating Mute's expression
        var sSilent = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 6, cursorColumn: 0);
        Assert.Equal("dev", sSilent.ActiveSpeakerId);
        Assert.Equal("Dev", sSilent.ActiveSpeakerDisplayName);
        Assert.Equal("An in-studio art program. Maybe even a-", sSilent.DialogueText);
        Assert.Equal("note", sSilent.Sprites["mute"].Expression);

        var sChoice = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 8, cursorColumn: 0);
        Assert.Equal("dev", sChoice.ActiveSpeakerId);
        Assert.Equal("Dev", sChoice.ActiveSpeakerDisplayName);
        Assert.Equal("An in-studio art program. Maybe even a-", sChoice.DialogueText);
        Assert.Equal("note", sChoice.Sprites["mute"].Expression);

        // Also verify in MuteLivePlayer when paused on input_choice
        var live = new MuteLivePlayer();
        live.StartFromBeginning(parsed);
        live.Update(10.0); // finishes typewriter on dev's line
        live.AdvanceOrSkip(); // advances past dev's line, executes `mute *expression.note*`, pauses on `input_choice`
        Assert.True(live.WaitingForChoiceInput);
        Assert.Equal("dev", live.CurrentStage.ActiveSpeakerId);
        Assert.Equal("Dev", live.CurrentStage.ActiveSpeakerDisplayName);
        Assert.Equal("An in-studio art program. Maybe even a-", live.CurrentStage.DialogueText);
        Assert.Equal("note", live.CurrentStage.Sprites["mute"].Expression);

        // 2. Indented continuation underneath a silent character-directive beat:
        // transfers ActiveSpeakerId to "mute" and ActiveSpeakerDisplayName to "Mute" when the continuation dialogue runs
        var sPreCont = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 12, cursorColumn: 0);
        Assert.Equal("dev", sPreCont.ActiveSpeakerId);
        Assert.Equal("Dev", sPreCont.ActiveSpeakerDisplayName);
        Assert.Equal("write", sPreCont.Sprites["mute"].Expression);

        var sCont = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 13, cursorColumn: 0);
        Assert.Equal("mute", sCont.ActiveSpeakerId);
        Assert.Equal("Mute", sCont.ActiveSpeakerDisplayName);
        Assert.Equal("Now I speak on an indented continuation.", sCont.DialogueText);

        // 3. Unindented narration after a silent/continued beat resets speaker to empty, and target-less `mute *hide*` hides mute
        var sNarration = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 14, cursorColumn: 0);
        Assert.Null(sNarration.ActiveSpeakerId);
        Assert.Equal(string.Empty, sNarration.ActiveSpeakerDisplayName);
        Assert.Equal("And unindented narration resets the speaker.", sNarration.DialogueText);

        var sHideMute = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 15, cursorColumn: 0);
        Assert.False(sHideMute.Sprites["mute"].Visible);
        Assert.True(sHideMute.Sprites["dev"].Visible);
    }

    [Fact]
    public void StandaloneSpeakerHeader_WithIntermediateDirectiveLine_PreservesSpeakerNameplateAndCompletions()
    {
        const string scriptText = """
            char mina = "Mina"

            mina
            *expression.smile*
            "Good morning!"
            "And this line is narration."
            """;

        var lines = scriptText.Replace("\r\n", "\n").Split('\n');
        var parsed = MuteParserAndLinter.ParseAndLint(lines, "standalone_directive.mscript");
        Assert.DoesNotContain(parsed.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);

        var sDialogue = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 4, cursorColumn: 0);
        Assert.Equal("mina", sDialogue.ActiveSpeakerId);
        Assert.Equal("Mina", sDialogue.ActiveSpeakerDisplayName);
        Assert.Equal("Good morning!", sDialogue.DialogueText);
        Assert.Equal("smile", sDialogue.Sprites["mina"].Expression);

        var sNarration = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 5, cursorColumn: 0);
        Assert.Null(sNarration.ActiveSpeakerId);
        Assert.Equal(string.Empty, sNarration.ActiveSpeakerDisplayName);
        Assert.Equal("And this line is narration.", sNarration.DialogueText);

        Assert.Equal("mina", MuteCompletionProvider.ResolveActiveSpeakerAtPosition(parsed, lines, cursorLine: 3, cursorCol: 1));
        Assert.Equal("mina", MuteCompletionProvider.ResolveActiveSpeakerAtPosition(parsed, lines, cursorLine: 4, cursorCol: 1));
    }

    [Fact]
    public void BlockIndentedSpeaker_SameIndentNarrationResetsSpeaker_AndCompletionProviderAgrees()
    {
        const string scriptText = """
            char mina = "Mina"

            storyline "intro" {
            		mina "Spoken at two tabs."
            			"Continued at three tabs."
            		"Narration back at two tabs."
            }
            """;

        var lines = scriptText.Replace("\r\n", "\n").Split('\n');
        var parsed = MuteParserAndLinter.ParseAndLint(lines, "block_indent.mscript");
        Assert.DoesNotContain(parsed.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);

        var sSpoken = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 3, cursorColumn: 0);
        Assert.Equal("mina", sSpoken.ActiveSpeakerId);
        Assert.Equal("Mina", sSpoken.ActiveSpeakerDisplayName);

        var sCont = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 4, cursorColumn: 0);
        Assert.Equal("mina", sCont.ActiveSpeakerId);
        Assert.Equal("Mina", sCont.ActiveSpeakerDisplayName);
        Assert.Contains("Continued at three tabs.", sCont.DialogueText);

        var sNarration = MuteStoryEvaluator.EvaluateAtCursor(parsed, cursorLine: 5, cursorColumn: 0);
        Assert.Null(sNarration.ActiveSpeakerId);
        Assert.Equal(string.Empty, sNarration.ActiveSpeakerDisplayName);
        Assert.Equal("Narration back at two tabs.", sNarration.DialogueText);

        Assert.Equal("mina", MuteCompletionProvider.ResolveActiveSpeakerAtPosition(parsed, lines, cursorLine: 4, cursorCol: 3));
        Assert.Null(MuteCompletionProvider.ResolveActiveSpeakerAtPosition(parsed, lines, cursorLine: 5, cursorCol: 2));
    }
}
