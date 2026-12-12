using System.Globalization;
using System.Text;
using MuteEngine.Core.Persistence;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;

namespace MuteEngine.Tests;

public sealed class RollbackRingAndSoakDeterminismTests
{
    [Fact]
    public void Rollback_PreservesPerBeatPreviouslySeenFlagAcrossFirstAndSecondPlaythrough()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            var store = MutePersistentStore.Load(tempDir);
            var script = MuteParser.Parse(
                """
                "Beat 0."
                "Beat 1."
                "Beat 2."
                """,
                "seen_rollback.mscript");

            Assert.Empty(script.Diagnostics);

            // Playthrough 1: beats 0 and 1 are unseen on arrival; rolling back from 1 to 0 preserves Beat 0's first-visit unseen status.
            var playthrough1 = new MuteLivePlayer
            {
                PersistentStore = store,
                SkipUnseenText = false,
                CharsPerSecond = 200.0
            };
            playthrough1.StartFromBeginning(script);

            Assert.Equal(0, playthrough1.CurrentBeatOrdinalInStoryline);
            Assert.False(playthrough1.CanSkipCurrentBeat);

            AdvanceOneDialogueBeatAndComplete(playthrough1);
            Assert.Equal(1, playthrough1.CurrentBeatOrdinalInStoryline);
            Assert.False(playthrough1.CanSkipCurrentBeat);

            Assert.True(playthrough1.TryRollback());
            Assert.Equal(0, playthrough1.CurrentBeatOrdinalInStoryline);
            Assert.False(playthrough1.CanSkipCurrentBeat);

            // Playthrough 2: Beats 0 & 1 are already seen in store, Beat 2 is unseen; rolling back from 2 to 1 restores CanSkipCurrentBeat == true.
            var playthrough2 = new MuteLivePlayer
            {
                PersistentStore = store,
                SkipUnseenText = false,
                CharsPerSecond = 200.0
            };
            playthrough2.StartFromBeginning(script);

            Assert.Equal(0, playthrough2.CurrentBeatOrdinalInStoryline);
            Assert.True(playthrough2.CanSkipCurrentBeat);

            AdvanceOneDialogueBeatAndComplete(playthrough2);
            Assert.Equal(1, playthrough2.CurrentBeatOrdinalInStoryline);
            Assert.True(playthrough2.CanSkipCurrentBeat);

            AdvanceOneDialogueBeatAndComplete(playthrough2);
            Assert.Equal(2, playthrough2.CurrentBeatOrdinalInStoryline);
            Assert.False(playthrough2.CanSkipCurrentBeat);

            Assert.True(playthrough2.TryRollback());
            Assert.Equal(1, playthrough2.CurrentBeatOrdinalInStoryline);
            Assert.True(playthrough2.CanSkipCurrentBeat);
        }
        finally
        {
            CleanupDirectory(tempDir);
        }
    }

    [Fact]
    public void RollbackRing_Depth128Wraparound_MinClamp_AndMidRollbackDynamicResize()
    {
        // Part A: Default depth 128 boundary, eviction wraparound, and mid-ring cursor-anchored resize
        var sb = new StringBuilder();
        sb.AppendLine("""char mina = "Mina" """);
        sb.AppendLine("step = 0");
        sb.AppendLine("""storyline "soak" {""");
        for (int i = 0; i < 200; i++)
        {
            sb.AppendLine("  step += 1");
            sb.AppendLine("""  mina "Beat {step}" """);
        }
        sb.AppendLine("}");

        var soakScript = MuteParser.Parse(sb.ToString(), "ring_soak.mscript");
        Assert.Empty(soakScript.Diagnostics);

        var player = new MuteLivePlayer();
        Assert.Equal(MuteLivePlayer.DefaultMaxRollbackDepth, player.MaxRollbackDepth);
        Assert.Equal(128, player.MaxRollbackDepth);

        player.StartFromBeginning(soakScript);
        FinishCurrentBeatTyping(player); // Beat 0 complete
        for (int beat = 1; beat <= 128; beat++)
        {
            AdvanceOneDialogueBeatAndComplete(player);
        }

        Assert.Equal(129, player.RollbackHistoryCount);
        Assert.Equal(128, player.CurrentBeatOrdinalInStoryline);

        for (int i = 0; i < 128; i++)
        {
            Assert.True(player.TryRollback());
        }

        Assert.Equal(0, player.CurrentBeatOrdinalInStoryline);
        Assert.Equal(1.0, player.CurrentStage.Variables["step"].NumberValue);
        Assert.False(player.CanRollback);
        Assert.False(player.TryRollback());
        Assert.Null(player.ConsumePendingSfx());

        for (int i = 0; i < 128; i++)
        {
            Assert.True(player.TryRollForward());
        }

        Assert.Equal(128, player.CurrentBeatOrdinalInStoryline);
        Assert.Equal(129, player.History.Count);
        Assert.False(player.CanRollForward);

        // Advance to beat 129 (evicts beat 0 from ring)
        AdvanceOneDialogueBeatAndComplete(player);
        Assert.Equal(129, player.CurrentBeatOrdinalInStoryline);
        Assert.Equal(129, player.RollbackHistoryCount);

        for (int i = 0; i < 128; i++)
        {
            Assert.True(player.TryRollback());
        }

        Assert.Equal(1, player.CurrentBeatOrdinalInStoryline);
        Assert.Equal(2.0, player.CurrentStage.Variables["step"].NumberValue);
        Assert.False(player.CanRollback);
        Assert.False(player.TryRollback());

        for (int i = 0; i < 128; i++)
        {
            Assert.True(player.TryRollForward());
        }

        Assert.Equal(129, player.CurrentBeatOrdinalInStoryline);

        // Continue advancing to beat 199
        for (int beat = 130; beat <= 199; beat++)
        {
            AdvanceOneDialogueBeatAndComplete(player);
        }

        Assert.Equal(199, player.CurrentBeatOrdinalInStoryline);
        Assert.Equal(200, player.History.Count);
        Assert.Equal(129, player.RollbackHistoryCount);

        // Roll back 90 steps to beat 109, then shrink MaxRollbackDepth = 16
        for (int i = 0; i < 90; i++)
        {
            Assert.True(player.TryRollback());
        }

        Assert.Equal(109, player.CurrentBeatOrdinalInStoryline);
        player.MaxRollbackDepth = 16;

        Assert.Equal(16, player.MaxRollbackDepth);
        Assert.Equal(109, player.CurrentBeatOrdinalInStoryline);
        Assert.Equal(17, player.RollbackHistoryCount);
        Assert.False(player.CanRollForward);

        for (int i = 0; i < 16; i++)
        {
            Assert.True(player.TryRollback());
        }

        Assert.Equal(93, player.CurrentBeatOrdinalInStoryline);
        Assert.Equal(94, player.History.Count);
        Assert.False(player.CanRollback);
        Assert.False(player.TryRollback());

        for (int i = 0; i < 12; i++)
        {
            Assert.True(player.TryRollForward());
        }

        Assert.Equal(105, player.CurrentBeatOrdinalInStoryline);

        player.MaxRollbackDepth = 32;
        Assert.Equal(32, player.MaxRollbackDepth);

        for (int i = 0; i < 2; i++)
        {
            Assert.True(player.TryRollForward());
        }

        Assert.Equal(107, player.CurrentBeatOrdinalInStoryline);
        Assert.True(player.CanRollForward);

        // Advance to beat 108 (truncates forward branch cleanly)
        AdvanceOneDialogueBeatAndComplete(player);
        Assert.Equal(108, player.CurrentBeatOrdinalInStoryline);
        Assert.False(player.CanRollForward);
        Assert.Equal(109.0, player.CurrentStage.Variables["step"].NumberValue);
        Assert.Equal(109, player.History.Count);
        Assert.Null(player.ConsumePendingSfx());

        // Part B: Min clamp int.MinValue, choice branching after mid-rollback shrink, and resize while IsFinished == true
        var resizeScript = MuteParser.Parse(
            """
            char mina = "Mina"
            storyline "resize_test" {
              mina "B0"
              input_choice route [
                "a": "Route A"
                "b": "Route B"
              ]
              mina "B2"
              input_text tag
              mina "B4"
              mina "B5"
            }
            """,
            "resize_test.mscript");
        Assert.Empty(resizeScript.Diagnostics);

        var branchPlayer = new MuteLivePlayer();
        branchPlayer.MaxRollbackDepth = int.MinValue;
        Assert.Equal(1, branchPlayer.MaxRollbackDepth);

        branchPlayer.MaxRollbackDepth = 10;
        Assert.Equal(10, branchPlayer.MaxRollbackDepth);

        branchPlayer.StartFromBeginning(resizeScript, entryStoryline: "resize_test");
        FinishCurrentBeatTyping(branchPlayer); // Complete B0
        branchPlayer.AdvanceOrSkip(); // Enter input_choice route
        Assert.True(branchPlayer.WaitingForChoiceInput);
        Assert.True(branchPlayer.SubmitChoiceKey("a"));

        FinishCurrentBeatTyping(branchPlayer); // Complete B2
        branchPlayer.AdvanceOrSkip(); // Enter input_text tag
        Assert.True(branchPlayer.WaitingForTextInput);
        Assert.True(branchPlayer.SubmitTextInput("first"));

        AdvanceOneDialogueBeatAndComplete(branchPlayer); // Complete B4 -> advance & complete B5
        Assert.Equal("B5", branchPlayer.CurrentStage.DialogueText);

        for (int i = 0; i < 3; i++)
        {
            Assert.True(branchPlayer.TryRollback());
        }

        Assert.Equal("B2", branchPlayer.CurrentStage.DialogueText);
        Assert.Single(branchPlayer.DecisionJournal);
        Assert.True(branchPlayer.CanRollForward);

        // Shrink MaxRollbackDepth = 2 while at "B2"
        branchPlayer.MaxRollbackDepth = 2;
        Assert.Equal("B2", branchPlayer.CurrentStage.DialogueText);
        Assert.Equal(3, branchPlayer.RollbackHistoryCount);
        Assert.True(branchPlayer.CanRollback);
        Assert.False(branchPlayer.CanRollForward);

        // Roll back 1 step to input_choice route
        Assert.True(branchPlayer.TryRollback());
        Assert.True(branchPlayer.WaitingForChoiceInput);
        Assert.Empty(branchPlayer.DecisionJournal);

        // Roll back 1 more to "B0"
        Assert.True(branchPlayer.TryRollback());
        Assert.Equal("B0", branchPlayer.CurrentStage.DialogueText);
        Assert.False(branchPlayer.CanRollback);

        // Roll forward 1 to input_choice route and pick "b"
        Assert.True(branchPlayer.TryRollForward());
        Assert.True(branchPlayer.WaitingForChoiceInput);
        Assert.True(branchPlayer.SubmitChoiceKey("b"));

        branchPlayer.MaxRollbackDepth = 6;
        FinishCurrentBeatTyping(branchPlayer); // Complete B2
        branchPlayer.AdvanceOrSkip(); // Enter input_text tag
        Assert.True(branchPlayer.WaitingForTextInput);
        Assert.True(branchPlayer.SubmitTextInput("second"));

        AdvanceOneDialogueBeatAndComplete(branchPlayer); // Complete B4 -> advance & complete B5
        Assert.Equal("B5", branchPlayer.CurrentStage.DialogueText);

        Assert.Equal(2, branchPlayer.DecisionJournal.Count);
        Assert.Equal("b", branchPlayer.DecisionJournal[0].ValueOrKey);
        Assert.Equal("second", branchPlayer.DecisionJournal[1].ValueOrKey);

        Assert.Equal(6, branchPlayer.History.Count);
        Assert.Equal(MuteHistoryEntryKind.Dialogue, branchPlayer.History[0].Kind);
        Assert.Equal("B0", branchPlayer.History[0].PlainText);
        Assert.Equal(MuteHistoryEntryKind.Choice, branchPlayer.History[1].Kind);
        Assert.Equal("Route B", branchPlayer.History[1].PlainText);
        Assert.Equal(MuteHistoryEntryKind.Dialogue, branchPlayer.History[2].Kind);
        Assert.Equal("B2", branchPlayer.History[2].PlainText);
        Assert.Equal(MuteHistoryEntryKind.TextInput, branchPlayer.History[3].Kind);
        Assert.Equal("second", branchPlayer.History[3].PlainText);
        Assert.Equal(MuteHistoryEntryKind.Dialogue, branchPlayer.History[4].Kind);
        Assert.Equal("B4", branchPlayer.History[4].PlainText);
        Assert.Equal(MuteHistoryEntryKind.Dialogue, branchPlayer.History[5].Kind);
        Assert.Equal("B5", branchPlayer.History[5].PlainText);

        // Advance past EOF (IsFinished == true) and shrink MaxRollbackDepth = 1 while finished
        branchPlayer.AdvanceOrSkip();
        Assert.True(branchPlayer.IsFinished);

        branchPlayer.MaxRollbackDepth = 1;
        Assert.True(branchPlayer.CanRollback);

        Assert.True(branchPlayer.TryRollback());
        Assert.False(branchPlayer.IsFinished);
        Assert.Equal("B5", branchPlayer.CurrentStage.DialogueText);

        Assert.True(branchPlayer.TryRollback());
        Assert.Equal("B4", branchPlayer.CurrentStage.DialogueText);

        Assert.False(branchPlayer.TryRollback());
    }

    [Fact]
    public void UpdateAccumulators_60FpsAutoReadSoakAndSkipSafetyCap_StayBoundedAndDeterministic()
    {
        // Phase A: 60 FPS Auto-Read micro-soak across two isolated runs
        var autoSb = new StringBuilder();
        autoSb.AppendLine("""char mina = "Mina" """);
        autoSb.AppendLine("counter = 0");
        autoSb.AppendLine("""storyline "autoread" {""");
        for (int i = 0; i < 15; i++)
        {
            autoSb.AppendLine("  counter += 1");
            string indexText = i.ToString("00", CultureInfo.InvariantCulture);
            autoSb.AppendLine($"""  *transition.dissolve pause.0.10* mina "Twenty chars seg {indexText}!/p=60/s Twelve more." """);
        }
        autoSb.AppendLine("}");

        var autoScript = MuteParser.Parse(autoSb.ToString(), "autoread_soak.mscript");
        Assert.Empty(autoScript.Diagnostics);

        string tempDirA = CreateTempDirectory();
        string tempDirB = CreateTempDirectory();
        try
        {
            var storeA = MutePersistentStore.Load(tempDirA);
            var storeB = MutePersistentStore.Load(tempDirB);

            var runA = new MuteLivePlayer
            {
                PersistentStore = storeA,
                CharsPerSecond = 45.0,
                AutoReadEnabled = true,
                AutoReadDelaySeconds = 0.15
            };
            var runB = new MuteLivePlayer
            {
                PersistentStore = storeB,
                CharsPerSecond = 45.0,
                AutoReadEnabled = true,
                AutoReadDelaySeconds = 0.15
            };

            int finishFrameA = RunAutoReadToCompletion(runA, autoScript);
            int finishFrameB = RunAutoReadToCompletion(runB, autoScript);

            Assert.True(runA.IsFinished);
            Assert.True(runB.IsFinished);
            Assert.Equal(finishFrameA, finishFrameB);
            Assert.Equal(15, runA.History.Count);
            Assert.Equal(runA.History, runB.History);
            Assert.Equal(15.0, runA.CurrentStage.Variables["counter"].NumberValue);
            Assert.Equal(15.0, runB.CurrentStage.Variables["counter"].NumberValue);
            Assert.Equal(15, storeA.SeenBeats.Count);
            Assert.Equal(15, storeB.SeenBeats.Count);
        }
        finally
        {
            CleanupDirectory(tempDirA);
            CleanupDirectory(tempDirB);
        }

        // Phase B: skipSafety < 64 saturation cap
        var skipSb = new StringBuilder();
        skipSb.AppendLine("""char mina = "Mina" """);
        skipSb.AppendLine("""storyline "skip_cap" {""");
        for (int i = 0; i < 100; i++)
        {
            skipSb.AppendLine($"""  mina "Line {i.ToString(CultureInfo.InvariantCulture)}." """);
        }
        skipSb.AppendLine("}");

        var skipScript = MuteParser.Parse(skipSb.ToString(), "skip_cap.mscript");
        Assert.Empty(skipScript.Diagnostics);

        var skipPlayer = new MuteLivePlayer
        {
            SkipUnseenText = true,
            SkipBeatIntervalSeconds = 0.005
        };
        skipPlayer.StartFromBeginning(skipScript);

        skipPlayer.Update(0.5, isSkipping: true);
        Assert.False(skipPlayer.IsFinished);

        skipPlayer.Update(0.5, isSkipping: true);
        skipPlayer.Update(0.5, isSkipping: true);
        Assert.True(skipPlayer.IsFinished);
        Assert.Equal(100, skipPlayer.History.Count);
    }

    [Fact]
    public void LivePlayer_SeededBranchingRollbackAndSaveLoadSoak_RemainsBitIdenticalAcrossRuns()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string projectDir = Path.Combine(tempRoot, "project");
            string saveDirA = Path.Combine(tempRoot, "saves_a");
            string saveDirB = Path.Combine(tempRoot, "saves_b");

            var project = MuteProject.CreateNew(projectDir, "DeterministicSoak");
            string mainPath = Path.Combine(project.ScriptsDirectory, "main.mscript");
            string chapter2Path = Path.Combine(project.ScriptsDirectory, "chapter2.mscript");

            File.WriteAllText(
                mainPath,
                """
                global char mina = "Mina"
                global score = 0
                global flag = false
                global tag = "init"

                storyline "main" {
                  *bg.classroom bgm.rain_loop show.mina position.left expression.neutral*
                  mina "Welcome to the run./s Pick a branch."
                  input_choice branch [
                    "alpha": "Alpha"
                    "beta": "Beta"
                  ]
                  if branch == "alpha" {
                    score += 10
                    flag = true
                    if tag == "init" {
                      mina *expression.smirk* "Alpha path./s Score {score}."
                    }
                  } else {
                    score += 3
                    flag = false
                    mina *expression.annoyed* "Beta path./s Score {score}."
                  }
                  input_text hero
                  jump "chapter2"
                }
                """,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            File.WriteAllText(
                chapter2Path,
                """
                storyline "chapter2" {
                  *bg.hallway bgm.evening position.right*
                  if flag == true {
                    mina *expression.happy* "Flag on for {hero}."
                  } else {
                    mina *expression.neutral* "Flag off for {hero}."
                  }
                  input_choice ending [
                    "stay": "Stay"
                    "leave": "Leave"
                  ]
                  mina "Ending {ending} for {hero} ({score})."
                }
                """,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            project.RefreshAssetRegistry();
            var index = MuteProjectScriptIndex.Build(project);
            var mainScript = index.GetOrParseScript(mainPath);

            var saveStoreA = new MuteSaveStore(saveDirA);
            var saveStoreB = new MuteSaveStore(saveDirB);

            var playerA = new MuteLivePlayer();
            var playerB = new MuteLivePlayer();
            playerA.StartFromBeginning(mainScript, index, entryStoryline: "main");
            playerB.StartFromBeginning(mainScript, index, entryStoryline: "main");

            var rngA = new Random(1337);
            var rngB = new Random(1337);
            var baseUtc = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

            for (int step = 0; step < 300; step++)
            {
                StepOrRestartPlayer(playerA, rngA, mainScript, index);
                StepOrRestartPlayer(playerB, rngB, mainScript, index);

                if ((step + 1) % 30 == 0 && playerA.IsActive && !playerA.IsFinished)
                {
                    DateTime savedAtUtc = baseUtc.AddSeconds(step);
                    var saveDataA = playerA.CaptureSaveData(MuteSaveStore.QuickSlotId, savedAtUtc);
                    var saveDataB = playerB.CaptureSaveData(MuteSaveStore.QuickSlotId, savedAtUtc);

                    saveStoreA.SaveSlot(MuteSaveStore.QuickSlotId, saveDataA);
                    saveStoreB.SaveSlot(MuteSaveStore.QuickSlotId, saveDataB);

                    Assert.True(saveStoreA.TryLoadSlot(MuteSaveStore.QuickSlotId, out var loadedA, out var errA), errA);
                    Assert.True(saveStoreB.TryLoadSlot(MuteSaveStore.QuickSlotId, out var loadedB, out var errB), errB);

                    var freshA = new MuteLivePlayer();
                    var freshB = new MuteLivePlayer();

                    Assert.True(freshA.TryLoadSaveData(loadedA, mainScript, index, out var resA), resA.Error);
                    Assert.True(freshB.TryLoadSaveData(loadedB, mainScript, index, out var resB), resB.Error);

                    Assert.Equal(MuteSaveLoadMode.SnapshotFastPath, resA.Mode);
                    Assert.Equal(MuteSaveLoadMode.SnapshotFastPath, resB.Mode);
                    Assert.Null(resA.Warning);
                    Assert.Null(resB.Warning);
                    Assert.Null(freshA.ConsumePendingSfx());
                    Assert.Null(freshB.ConsumePendingSfx());

                    playerA = freshA;
                    playerB = freshB;
                }

                AssertBitIdenticalState(playerA, playerB);
            }
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    private static int RunAutoReadToCompletion(MuteLivePlayer player, MuteParsedScript script)
    {
        player.StartFromBeginning(script);

        int prevOrdinal = player.CurrentBeatOrdinalInStoryline;
        int prevVisibleChars = player.VisibleDialogueCharCount;

        for (int frame = 0; frame < 3000; frame++)
        {
            player.Update(1.0 / 60.0);

            Assert.True(
                float.IsFinite(player.TransitionProgress) &&
                player.TransitionProgress >= 0.0f &&
                player.TransitionProgress <= 1.0f);

            int maxVisible = MuteRichText.CountVisibleCharacters(player.FullBoxDialogueText, includeNewlines: false);
            Assert.InRange(player.VisibleDialogueCharCount, 0, maxVisible);

            if (player.CurrentBeatOrdinalInStoryline == prevOrdinal)
            {
                Assert.True(player.VisibleDialogueCharCount >= prevVisibleChars);
            }

            prevOrdinal = player.CurrentBeatOrdinalInStoryline;
            prevVisibleChars = player.VisibleDialogueCharCount;

            if (player.IsFinished)
                return frame;
        }

        Assert.Fail("Auto-read soak did not finish within 3,000 frames.");
        return -1;
    }

    private static void StepOrRestartPlayer(
        MuteLivePlayer player,
        Random rng,
        MuteParsedScript mainScript,
        MuteProjectScriptIndex index)
    {
        if (player.IsFinished)
        {
            player.StartFromBeginning(mainScript, index, entryStoryline: "main");
            return;
        }

        if (player.WaitingForChoiceInput)
        {
            if (player.CanRollback && rng.Next(4) == 0)
            {
                player.TryRollback();
            }
            else
            {
                int count = player.ActiveChoices.Count;
                Assert.True(count > 0);
                player.SubmitChoiceInput(rng.Next(count));
            }
            return;
        }

        if (player.WaitingForTextInput)
        {
            if (player.CanRollback && rng.Next(4) == 0)
            {
                player.TryRollback();
            }
            else
            {
                player.SubmitTextInput($"Hero_{rng.Next(100).ToString(CultureInfo.InvariantCulture)}");
            }
            return;
        }

        int roll = rng.Next(100);
        if (roll < 35)
        {
            player.AdvanceOrSkip();
        }
        else if (roll < 70)
        {
            player.Update(1.0 / 60.0);
        }
        else if (roll < 85)
        {
            player.TryRollback();
        }
        else
        {
            player.TryRollForward();
        }
    }

    private static void AssertBitIdenticalState(MuteLivePlayer a, MuteLivePlayer b)
    {
        Assert.Equal(a.IsActive, b.IsActive);
        Assert.Equal(a.IsFinished, b.IsFinished);
        Assert.Equal(a.CurrentStorylineName, b.CurrentStorylineName);
        Assert.Equal(a.CurrentBeatOrdinalInStoryline, b.CurrentBeatOrdinalInStoryline);
        Assert.Equal(a.CurrentBeatIndex, b.CurrentBeatIndex);
        Assert.Equal(a.CurrentStage.DialogueText, b.CurrentStage.DialogueText);
        Assert.Equal(a.FullBoxDialogueText, b.FullBoxDialogueText);
        Assert.Equal(a.VisibleDialogueCharCount, b.VisibleDialogueCharCount);
        Assert.Equal(a.CurrentStage.ActiveBackground, b.CurrentStage.ActiveBackground);
        Assert.Equal(a.CurrentStage.ActiveBgm, b.CurrentStage.ActiveBgm);

        var spritesA = a.CurrentStage.Sprites.Values
            .OrderBy(static s => s.CharId, StringComparer.Ordinal)
            .Select(static s => (s.CharId, s.Expression, s.PositionSlot, s.Visible))
            .ToArray();
        var spritesB = b.CurrentStage.Sprites.Values
            .OrderBy(static s => s.CharId, StringComparer.Ordinal)
            .Select(static s => (s.CharId, s.Expression, s.PositionSlot, s.Visible))
            .ToArray();
        Assert.Equal(spritesA, spritesB);

        var varsA = a.CurrentStage.Variables
            .OrderBy(static kv => kv.Key, StringComparer.Ordinal)
            .Select(static kv => (kv.Key, kv.Value.Kind, kv.Value.StringValue, kv.Value.NumberValue, kv.Value.BoolValue))
            .ToArray();
        var varsB = b.CurrentStage.Variables
            .OrderBy(static kv => kv.Key, StringComparer.Ordinal)
            .Select(static kv => (kv.Key, kv.Value.Kind, kv.Value.StringValue, kv.Value.NumberValue, kv.Value.BoolValue))
            .ToArray();
        Assert.Equal(varsA, varsB);

        Assert.Equal(a.History, b.History);
        Assert.Equal(a.DecisionJournal, b.DecisionJournal);
        Assert.Equal(a.CanRollback, b.CanRollback);
        Assert.Equal(a.CanRollForward, b.CanRollForward);
        Assert.Equal(a.RollbackHistoryCount, b.RollbackHistoryCount);
    }

    private static void FinishCurrentBeatTyping(MuteLivePlayer player)
    {
        if (player.IsAnimating || player.WaitingForInlineStopClick)
            player.AdvanceOrSkip();
    }

    private static void AdvanceOneDialogueBeatAndComplete(MuteLivePlayer player)
    {
        FinishCurrentBeatTyping(player);
        player.AdvanceOrSkip();
        FinishCurrentBeatTyping(player);
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "MuteEngineTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupDirectory(string path)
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
}
