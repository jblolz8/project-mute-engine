using MuteEngine.Core.Persistence;
using MuteEngine.Core.Scripting;

namespace MuteEngine.Tests;

public sealed class LivePlayerReplayAndBugProbeTests
{
    private const string ThreeBeatDialogueScript = """
        char mina = "Mina"
        storyline "s" {
          mina "B0."
          mina "B1."
          mina "B2."
        }
        """;

    [Fact]
    public void CaptureSaveData_MidTypewriterSameBoxAndPureStageWait_SettlesSnapshotWithoutMutatingLiveState()
    {
        // Arrange
        const string scriptText = """
            char mina = "Mina"
            storyline "stage" {
              *bg.studio bgm.chill*
              *bg.alley transition.fade wait*
              mina *expression.neutral* "Part A." *expression.smirk* "Part B."
            }
            """;

        var script = ParseValid(scriptText);
        var player = new MuteLivePlayer
        {
            CharsPerSecond = 20.0,
            PersistentStore = null
        };

        player.StartFromBeginning(script, entryStoryline: "stage");

        // Non-playable *bg.studio bgm.chill* must not consume ordinal 0
        Assert.Equal("stage", player.CurrentStorylineName);
        Assert.Equal(0, player.CurrentBeatOrdinalInStoryline);

        // Act 1: Capture save while pure stage wait/transition beat is active
        var waitSave = player.CaptureSaveData("wait_slot");

        var waitRestored = new MuteLivePlayer { PersistentStore = null };
        bool waitLoaded = waitRestored.TryLoadSaveData(waitSave, script, scriptIndex: null, out var waitResult);

        // Assert 1: Restored wait snapshot is settled and intact
        Assert.True(waitLoaded);
        Assert.True(waitResult.Succeeded);
        Assert.Equal(MuteSaveLoadMode.SnapshotFastPath, waitResult.Mode);
        Assert.Equal(0, waitRestored.CurrentBeatOrdinalInStoryline);
        Assert.True(waitRestored.WaitingForBeatClick);
        Assert.Equal("alley", waitRestored.CurrentStage.ActiveBackground);
        Assert.Equal("chill", waitRestored.CurrentStage.ActiveBgm);

        // Act 2: Advance live player past *wait* beat, complete "Part A.", then advance into mid-typewriter "Part B."
        player.AdvanceOrSkip(); // Complete fade transition on *wait* beat
        player.AdvanceOrSkip(); // Advance to "Part A."
        Assert.Equal(1, player.CurrentBeatOrdinalInStoryline);

        player.AdvanceOrSkip(); // Complete "Part A."
        Assert.Single(player.History);
        Assert.Equal("Part A.", player.History[0].PlainText);

        player.AdvanceOrSkip(); // Advance to same-box continuation "Part B."
        Assert.Equal(2, player.CurrentBeatOrdinalInStoryline);

        player.Update(0.1); // 2 chars at 20 cps => mid-typewriter on " Part B."
        Assert.True(player.IsTypewriting);

        var midSave = player.CaptureSaveData("mid_slot");

        // Assert 2: Live player state was NOT mutated by CaptureSaveData
        Assert.True(player.IsTypewriting);
        Assert.False(player.WaitingForBeatClick);
        Assert.Single(player.History);
        Assert.Equal("Part A.", player.History[0].PlainText);
        Assert.NotEqual("Part A. Part B.", player.CurrentStage.DialogueText);

        // Assert 3: Loading midSave produces settled same-box dialogue, expression, and history
        var midRestored = new MuteLivePlayer { PersistentStore = null };
        bool midLoaded = midRestored.TryLoadSaveData(midSave, script, scriptIndex: null, out var midResult);

        Assert.True(midLoaded);
        Assert.True(midResult.Succeeded);
        Assert.Equal(MuteSaveLoadMode.SnapshotFastPath, midResult.Mode);
        Assert.True(midRestored.WaitingForBeatClick);
        Assert.Equal(2, midRestored.CurrentBeatOrdinalInStoryline);
        Assert.Equal("Part A. Part B.", midRestored.CurrentStage.DialogueText);
        Assert.True(midRestored.CurrentStage.Sprites.TryGetValue("mina", out var minaSprite));
        Assert.Equal("smirk", minaSprite.Expression);
        Assert.Single(midRestored.History);
        Assert.Equal("Part A. Part B.", midRestored.History[0].PlainText);
    }

    [Theory]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-1.5)]
    [InlineData(0.0)]
    public void Update_NonPositiveAndNegativeInfinityDeltaTime_AndDelayClamps_BehaveSafely(double badDt)
    {
        // Arrange
        var script = ParseValid(ThreeBeatDialogueScript);
        var player = new MuteLivePlayer { PersistentStore = null };
        player.StartFromBeginning(script);

        // Act 1
        player.Update(badDt, isSkipping: true);

        // Assert 1
        Assert.Equal(0, player.CurrentBeatOrdinalInStoryline);
        Assert.False(player.IsFinished);

        // Act 2
        player.Update(0.5, isSkipping: true);

        // Assert 2
        Assert.True(player.IsFinished);
        Assert.Equal(2, player.CurrentBeatOrdinalInStoryline);
    }

    [Fact]
    public void AutoReadAndSkipIntervals_BoundaryClamps_WorkCleanly()
    {
        // Arrange
        var script = ParseValid(ThreeBeatDialogueScript);
        var player = new MuteLivePlayer { PersistentStore = null };

        // Assert property clamps
        player.AutoReadDelaySeconds = double.PositiveInfinity;
        Assert.Equal(MuteLivePlayer.DefaultAutoReadDelaySeconds, player.AutoReadDelaySeconds);

        player.AutoReadDelaySeconds = double.NegativeInfinity;
        Assert.Equal(MuteLivePlayer.DefaultAutoReadDelaySeconds, player.AutoReadDelaySeconds);

        player.AutoReadDelaySeconds = 500.0;
        Assert.Equal(300.0, player.AutoReadDelaySeconds);

        player.AutoReadDelaySeconds = 0.0;
        Assert.Equal(0.0, player.AutoReadDelaySeconds);

        // AutoReadDelaySeconds = 0.0 advances cleanly to beat 1 after typing finishes + positive Update
        player.AutoReadEnabled = true;
        player.CharsPerSecond = 45.0;
        player.StartFromBeginning(script);

        player.Update(0.05); // Partially types "B0." (3 chars at 45 cps => ~0.0667s)
        Assert.True(player.IsTypewriting);
        Assert.Equal(0, player.CurrentBeatOrdinalInStoryline);

        player.Update(0.05); // Finishes typing and triggers 0.0s Auto-Read into Beat 1
        Assert.Equal(1, player.CurrentBeatOrdinalInStoryline);
        Assert.False(player.IsFinished);

        // SkipBeatIntervalSeconds = double.NaN and -1.0 both skip cleanly to IsFinished == true
        var nanIntervalPlayer = new MuteLivePlayer
        {
            PersistentStore = null,
            SkipBeatIntervalSeconds = double.NaN
        };
        nanIntervalPlayer.StartFromBeginning(script);
        nanIntervalPlayer.Update(0.5, isSkipping: true);
        Assert.True(nanIntervalPlayer.IsFinished);
        Assert.Equal(2, nanIntervalPlayer.CurrentBeatOrdinalInStoryline);

        var negativeIntervalPlayer = new MuteLivePlayer
        {
            PersistentStore = null,
            SkipBeatIntervalSeconds = -1.0
        };
        negativeIntervalPlayer.StartFromBeginning(script);
        negativeIntervalPlayer.Update(0.5, isSkipping: true);
        Assert.True(negativeIntervalPlayer.IsFinished);
        Assert.Equal(2, negativeIntervalPlayer.CurrentBeatOrdinalInStoryline);
        // Negative zero (-0.0) deltaTime does not advance or poison skipping
        var negZeroPlayer = new MuteLivePlayer { PersistentStore = null };
        negZeroPlayer.StartFromBeginning(script);
        negZeroPlayer.Update(double.CopySign(0.0, -1.0), isSkipping: true);
        Assert.Equal(0, negZeroPlayer.CurrentBeatOrdinalInStoryline);
        Assert.False(negZeroPlayer.IsFinished);
        negZeroPlayer.Update(0.5, isSkipping: true);
        Assert.True(negZeroPlayer.IsFinished);
        Assert.Equal(2, negZeroPlayer.CurrentBeatOrdinalInStoryline);
    }

    [Fact]
    public void Update_NaNDeltaTimeWhileSkipping_DoesNotPoisonSkipAccumulator()
    {
        // Arrange
        var script = ParseValid(ThreeBeatDialogueScript);
        var player = new MuteLivePlayer { PersistentStore = null };
        player.StartFromBeginning(script);

        // Act 1: NaN deltaTime on a skipping frame must be ignored safely
        player.Update(double.NaN, isSkipping: true);

        // Assert 1
        Assert.Equal(0, player.CurrentBeatOrdinalInStoryline);
        Assert.False(player.IsFinished);

        // Act 2: Subsequent valid frame must still skip all remaining beats cleanly
        player.Update(0.5, isSkipping: true);

        // Assert 2
        Assert.True(player.IsFinished);
        Assert.Equal(2, player.CurrentBeatOrdinalInStoryline);
    }

    [Fact]
    public void TryLoadSaveData_InvalidPayloadsEmptyScriptAndPatchedTextInput_DegradeOrReplayCleanly()
    {
        // Arrange: valid save from a simple script
        var simpleScript = ParseValid("""
            char mina = "Mina"
            storyline "intro" {
              mina "Hello."
              mina "World."
            }
            """);

        var sourcePlayer = new MuteLivePlayer { PersistentStore = null };
        sourcePlayer.StartFromBeginning(simpleScript);
        sourcePlayer.AdvanceOrSkip();
        var validSave = sourcePlayer.CaptureSaveData("valid_slot");

        var loader = new MuteLivePlayer { PersistentStore = null };

        // (a) saveData = null
        Assert.False(loader.TryLoadSaveData(null, simpleScript, scriptIndex: null, out var nullSaveResult));
        Assert.False(nullSaveResult.Succeeded);
        Assert.Equal(MuteSaveLoadMode.Failed, nullSaveResult.Mode);
        Assert.False(string.IsNullOrWhiteSpace(nullSaveResult.Error));

        // (b) Snapshot = null
        var missingSnapshotSave = new MuteSaveSlotData
        {
            SchemaVersion = MuteSaveSlotData.CurrentSchemaVersion,
            Snapshot = null
        };
        Assert.False(loader.TryLoadSaveData(missingSnapshotSave, simpleScript, scriptIndex: null, out var nullSnapResult));
        Assert.False(nullSnapResult.Succeeded);
        Assert.Equal(MuteSaveLoadMode.Failed, nullSnapResult.Mode);
        Assert.False(string.IsNullOrWhiteSpace(nullSnapResult.Error));

        // (c) SchemaVersion = 0
        var schemaZeroSave = CloneWithSchemaVersion(validSave, 0);
        Assert.False(loader.TryLoadSaveData(schemaZeroSave, simpleScript, scriptIndex: null, out var schemaZeroResult));
        Assert.False(schemaZeroResult.Succeeded);
        Assert.Equal(MuteSaveLoadMode.Failed, schemaZeroResult.Mode);
        Assert.False(string.IsNullOrWhiteSpace(schemaZeroResult.Error));

        // (d) SchemaVersion = 2
        var schemaTwoSave = CloneWithSchemaVersion(validSave, 2);
        Assert.False(loader.TryLoadSaveData(schemaTwoSave, simpleScript, scriptIndex: null, out var schemaTwoResult));
        Assert.False(schemaTwoResult.Succeeded);
        Assert.Equal(MuteSaveLoadMode.Failed, schemaTwoResult.Mode);
        Assert.False(string.IsNullOrWhiteSpace(schemaTwoResult.Error));

        // (e) entryScript = null
        Assert.False(loader.TryLoadSaveData(validSave, entryScript: null, scriptIndex: null, out var nullScriptResult));
        Assert.False(nullScriptResult.Succeeded);
        Assert.Equal(MuteSaveLoadMode.Failed, nullScriptResult.Mode);
        Assert.False(string.IsNullOrWhiteSpace(nullScriptResult.Error));

        // Loading validSave against an empty 0-op parsed script degrades via GracefulFallback
        var emptyScript = ParseValid(string.Empty, "empty.mscript");
        Assert.Empty(emptyScript.RuntimeOps);
        bool emptyLoaded = loader.TryLoadSaveData(validSave, emptyScript, scriptIndex: null, out var emptyResult);
        Assert.True(emptyLoaded);
        Assert.True(emptyResult.Succeeded);
        Assert.Equal(MuteSaveLoadMode.GracefulFallback, emptyResult.Mode);
        Assert.True(loader.IsFinished);

        // Patched input_text edge inputs: empty string and >24 char truncation
        const string inputV1Text = """
            char mina = "Mina"
            storyline "txt" {
              input_text a
              input_text b
              mina "Done: {a}|{b}."
            }
            """;

        const string inputV2Text = """
            char mina = "Mina"
            storyline "txt" {
              mina "Inserted line."
              input_text a
              input_text b
              mina "Done: {a}|{b}."
            }
            """;

        var inputV1 = ParseValid(inputV1Text, "txt.mscript");
        var inputV2 = ParseValid(inputV2Text, "txt.mscript");

        var playerV1 = new MuteLivePlayer { PersistentStore = null };
        playerV1.StartFromBeginning(inputV1);
        Assert.True(playerV1.SubmitTextInput(string.Empty));
        Assert.True(playerV1.SubmitTextInput(new string('A', 30)));
        playerV1.AdvanceOrSkip(); // Complete "Done: |..."
        var txtSave = playerV1.CaptureSaveData("txt_slot");

        var playerV2 = new MuteLivePlayer { PersistentStore = null };
        bool txtLoaded = playerV2.TryLoadSaveData(txtSave, inputV2, scriptIndex: null, out var txtResult);

        Assert.True(txtLoaded);
        Assert.True(txtResult.Succeeded);
        Assert.Equal(MuteSaveLoadMode.DecisionJournalReplay, txtResult.Mode);
        Assert.Equal(playerV1.CurrentStage.Variables["a"], playerV2.CurrentStage.Variables["a"]);
        Assert.Equal(playerV1.CurrentStage.Variables["b"], playerV2.CurrentStage.Variables["b"]);
        Assert.Equal(MuteValue.EmptyString, playerV2.CurrentStage.Variables["a"]);
        Assert.Equal(MuteValue.FromString(new string('A', MuteStoryEvaluator.MaxSubmittedInputLength)), playerV2.CurrentStage.Variables["b"]);
        Assert.Equal(playerV1.CurrentStage.DialogueText, playerV2.CurrentStage.DialogueText);
    }

    [Fact]
    public void TryLoadSaveData_PatchedStageWaitBeatAfterDialogue_ReplaysToStageWaitNotPriorDialogue()
    {
        // Arrange
        const string v1Text = """
            char mina = "Mina"
            storyline "wait_patch" {
              mina "Look!"
              *bg.flash wait*
              mina "After."
            }
            """;

        const string v2Text = """
            char mina = "Mina"
            storyline "wait_patch" {
              mina "Prologue."
              mina "Look!"
              *bg.flash wait*
              mina "After."
            }
            """;

        var parsedV1 = ParseValid(v1Text);
        var parsedV2 = ParseValid(v2Text);

        var playerV1 = new MuteLivePlayer { PersistentStore = null };
        playerV1.StartFromBeginning(parsedV1);
        playerV1.AdvanceOrSkip(); // Complete "Look!"
        playerV1.AdvanceOrSkip(); // Enter Beat 1 (*bg.flash wait*)

        Assert.Equal(1, playerV1.CurrentBeatOrdinalInStoryline);
        Assert.Equal("flash", playerV1.CurrentStage.ActiveBackground);
        Assert.True(playerV1.WaitingForBeatClick);

        var saveV1 = playerV1.CaptureSaveData("wait_patch_slot");

        // Act
        var playerV2 = new MuteLivePlayer { PersistentStore = null };
        bool loaded = playerV2.TryLoadSaveData(saveV1, parsedV2, scriptIndex: null, out var res);

        // Assert
        Assert.True(loaded);
        Assert.True(res.Succeeded);
        Assert.Equal(MuteSaveLoadMode.DecisionJournalReplay, res.Mode);
        Assert.Equal(2, playerV2.CurrentBeatOrdinalInStoryline);
        Assert.Equal("flash", playerV2.CurrentStage.ActiveBackground);
        Assert.True(playerV2.WaitingForBeatClick);
    }

    [Fact]
    public void LivePlayer_FastForwardSkipAndDecisionReplay_DoNotSoftlockOnPureStagePauseBeats()
    {
        // Arrange
        const string v1Text = """
            char mina = "Mina"
            storyline "stage_pause" {
              mina "Intro."
              *bg.classroom pause.1.5*
              mina "After pause."
            }
            """;

        const string v2Text = """
            char mina = "Mina"
            storyline "stage_pause" {
              mina "Intro."
              *bg.classroom pause.1.5*
              mina "After pause."
              mina "Patched epilogue."
            }
            """;

        var parsedV1 = ParseValid(v1Text);
        var parsedV2 = ParseValid(v2Text);

        // Part A: Live Fast-Forward Skip
        var skipPlayer = new MuteLivePlayer { PersistentStore = null };
        skipPlayer.StartFromBeginning(parsedV1);

        skipPlayer.Update(0.5, isSkipping: true);
        skipPlayer.Update(0.5, isSkipping: true);

        Assert.False(
            skipPlayer.CurrentBeatOrdinalInStoryline == 1 &&
            !skipPlayer.IsAnimating &&
            !skipPlayer.IsWaitingForAnyClick &&
            !skipPlayer.IsFinished);
        Assert.True(skipPlayer.IsFinished);
        Assert.Equal("After pause.", skipPlayer.CurrentStage.DialogueText);

        // Part B: DecisionJournalReplay onto patched v2
        var playerV1 = new MuteLivePlayer { PersistentStore = null };
        playerV1.StartFromBeginning(parsedV1);
        playerV1.AdvanceOrSkip(); // Complete "Intro."
        playerV1.AdvanceOrSkip(); // Enter Beat 1 (*bg.classroom pause.1.5*)

        Assert.Equal(1, playerV1.CurrentBeatOrdinalInStoryline);
        Assert.True(playerV1.IsInStagePause);

        var saveV1 = playerV1.CaptureSaveData("pause_slot");

        var playerV2 = new MuteLivePlayer { PersistentStore = null };
        bool loaded = playerV2.TryLoadSaveData(saveV1, parsedV2, scriptIndex: null, out var res);

        Assert.True(loaded);
        Assert.True(res.Succeeded);
        Assert.Equal(MuteSaveLoadMode.DecisionJournalReplay, res.Mode);
        Assert.Equal(1, playerV2.CurrentBeatOrdinalInStoryline);
        Assert.Equal("classroom", playerV2.CurrentStage.ActiveBackground);
        Assert.True(playerV2.IsWaitingForAnyClick || playerV2.IsAnimating);

        bool reachedAfterPause = false;
        bool reachedPatchedEpilogue = false;
        for (int step = 0; step < 16 && !playerV2.IsFinished; step++)
        {
            if (playerV2.CurrentStage.DialogueText == "After pause.")
                reachedAfterPause = true;
            if (playerV2.CurrentStage.DialogueText == "Patched epilogue.")
                reachedPatchedEpilogue = true;

            playerV2.AdvanceOrSkip();

            if (playerV2.CurrentStage.DialogueText == "After pause.")
                reachedAfterPause = true;
            if (playerV2.CurrentStage.DialogueText == "Patched epilogue.")
                reachedPatchedEpilogue = true;
        }

        Assert.True(reachedAfterPause);
        Assert.True(reachedPatchedEpilogue);
        Assert.True(playerV2.IsFinished);
    }

    [Fact]
    public void SaveLoad_GracefulFallbackWhenSavedBeatDeleted_PreservesFallbackBeatInHistoryAndSnapshotParity()
    {
        // Arrange
        const string v1Text = """
            char mina = "Mina"
            storyline "quest" {
              mina "Beat zero."
              mina "Beat one (to delete)."
              mina "Beat two."
            }
            """;

        const string v2Text = """
            char mina = "Mina"
            storyline "quest" {
              mina "Beat zero."
              mina "Beat two."
            }
            """;

        var parsedV1 = ParseValid(v1Text);
        var parsedV2 = ParseValid(v2Text);

        var playerV1 = new MuteLivePlayer { PersistentStore = null };
        playerV1.StartFromBeginning(parsedV1);
        playerV1.AdvanceOrSkip(); // Complete Beat 0
        playerV1.AdvanceOrSkip(); // Enter Beat 1
        playerV1.AdvanceOrSkip(); // Complete Beat 1

        Assert.Equal(2, playerV1.History.Count);
        var saveV1 = playerV1.CaptureSaveData("quest_slot");

        // Act
        var playerV2 = new MuteLivePlayer { PersistentStore = null };
        bool loaded = playerV2.TryLoadSaveData(saveV1, parsedV2, scriptIndex: null, out var res);

        // Assert
        Assert.True(loaded);
        Assert.True(res.Succeeded);
        Assert.Equal(MuteSaveLoadMode.GracefulFallback, res.Mode);
        Assert.False(string.IsNullOrWhiteSpace(res.Warning));
        Assert.Equal("Beat two.", playerV2.CurrentStage.DialogueText);
        Assert.Equal(2, playerV2.History.Count);
        Assert.Equal("Beat zero.", playerV2.History[0].PlainText);
        Assert.Equal("Beat two.", playerV2.History[1].PlainText);

        var resaved = playerV2.CaptureSaveData("2");
        Assert.NotNull(resaved.Snapshot);
        Assert.Equal(resaved.History.Count, resaved.Snapshot!.HistoryCount);
    }

    private static MuteParsedScript ParseValid(string scriptText, string filePath = "test.mscript")
    {
        var parsed = MuteParserAndLinter.ParseAndLint(scriptText, filePath);
        Assert.DoesNotContain(parsed.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);
        return parsed;
    }

    private static MuteSaveSlotData CloneWithSchemaVersion(MuteSaveSlotData source, int schemaVersion) => new()
    {
        SchemaVersion = schemaVersion,
        SlotId = source.SlotId,
        SavedAtUtc = source.SavedAtUtc,
        SpeakerName = source.SpeakerName,
        Caption = source.Caption,
        EntryScriptRelativePath = source.EntryScriptRelativePath,
        EntryStoryline = source.EntryStoryline,
        Snapshot = source.Snapshot,
        History = new List<MuteHistoryEntry>(source.History),
        DecisionJournal = new List<MuteDecisionEntry>(source.DecisionJournal)
    };
}
