using MuteEngine.Core.Packaging;
using MuteEngine.Core.Persistence;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;

namespace MuteEngine.Tests;

public sealed class RollbackSaveLoadAndPersistentStoreTests
{
    private static string CreateTempDir(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"mute_{prefix}_{Guid.NewGuid():N}"[..36]);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDir(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }

    [Fact]
    public void Rollback_RestoresStageVariablesPromptsHistory_WithoutStaleSfxOrSnapshotMutation()
    {
        const string script =
            """
            char mina = "Mina"
            score = 0
            storyline "intro" {
              *bg.classroom bgm.morning sfx.bell*
              mina *expression.happy position.left* "Welcome to class!"
              score += 10
              *bg.hallway bgm.calm sfx.footsteps*
              mina *expression.serious position.right* "Wait here./s Did you bring the key?"
              input_choice route [
                "yes": "Yes, I brought it."
                "no": "No, I forgot."
              ]
              if route == "yes" {
                score += 5
                mina *expression.smirk* "Nice work, score is {score}."
              } else {
                mina *expression.sad* "Oh no, score is {score}."
              }
              input_text hero
              mina "See you soon, {hero}!"
            }
            """;

        var parsed = MuteParserAndLinter.ParseAndLint(script, "scripts/main.mscript");
        Assert.Empty(parsed.Diagnostics);

        var player = new MuteLivePlayer { CharsPerSecond = 200.0 };
        Assert.Equal(128, player.MaxRollbackDepth);
        player.StartFromBeginning(parsed, entryStoryline: "intro");

        // Beat 0: "Welcome to class!"
        Assert.Equal("intro", player.CurrentStorylineName);
        Assert.Equal(0, player.CurrentBeatOrdinalInStoryline);
        Assert.False(player.CanRollback);
        Assert.False(player.CanRollForward);
        Assert.Equal("bell", player.ConsumePendingSfx());

        player.AdvanceOrSkip(); // complete beat 0
        Assert.True(player.WaitingForBeatClick);
        Assert.Single(player.History);

        // Beat 1 segment 0 (/s stop): "Wait here."
        player.AdvanceOrSkip();
        Assert.Equal(1, player.CurrentBeatOrdinalInStoryline);
        Assert.Equal("footsteps", player.ConsumePendingSfx());
        Assert.True(player.CanRollback);

        player.AdvanceOrSkip(); // stop at /s
        Assert.True(player.WaitingForInlineStopClick);
        Assert.Equal("Wait here.", player.CurrentStage.DialogueText);
        Assert.Equal("Wait here. Did you bring the key?", player.FullBoxDialogueText);

        // Beat 1 segment 1 (after /s): "Wait here. Did you bring the key?"
        player.AdvanceOrSkip(); // resume after /s
        player.AdvanceOrSkip(); // complete beat 1
        Assert.True(player.WaitingForBeatClick);
        Assert.Equal("Wait here. Did you bring the key?", player.CurrentStage.DialogueText);
        Assert.Equal(2, player.History.Count);

        // Beat 2: input_choice prompt
        player.AdvanceOrSkip();
        Assert.True(player.WaitingForChoiceInput);
        Assert.Equal("route", player.PendingChoiceVariable);
        Assert.Equal(2, player.ActiveChoices.Count);
        Assert.Equal(2, player.CurrentBeatOrdinalInStoryline);

        // Submit choice "yes" -> lands on "Nice work, score is 15."
        Assert.True(player.SubmitChoiceKey("yes"));
        player.AdvanceOrSkip(); // finish typing
        Assert.Equal("Nice work, score is 15.", player.CurrentStage.DialogueText);
        Assert.Equal(15.0, player.CurrentStage.Variables["score"].NumberValue);
        Assert.Equal(4, player.History.Count); // beat0, beat1, choice, beat3

        // Advance to input_text hero
        player.AdvanceOrSkip();
        Assert.True(player.WaitingForTextInput);
        Assert.Equal("hero", player.PendingInputVariable);

        // Submit text "Alex" -> lands on "See you soon, Alex!"
        Assert.True(player.SubmitTextInput("Alex"));
        player.AdvanceOrSkip();
        Assert.Equal("See you soon, Alex!", player.CurrentStage.DialogueText);
        Assert.Equal("Alex", player.CurrentStage.Variables["hero"].StringValue);
        Assert.Equal(6, player.History.Count);

        // Capture snapshot before mutating stage externally to verify snapshot immutability
        var capturedSnapshot = player.CaptureSnapshot();
        player.CurrentStage.Variables["score"] = MuteValue.FromNumber(999);
        Assert.Equal(15.0, capturedSnapshot.Stage.Variables["score"].NumberValue);

        // Roll back 1 step -> input_text prompt ("hero")
        Assert.True(player.TryRollback());
        Assert.True(player.WaitingForTextInput);
        Assert.Equal("hero", player.PendingInputVariable);
        Assert.Null(player.ConsumePendingSfx());
        Assert.Equal(4, player.History.Count);
        Assert.True(player.CanRollForward);

        // Roll back -> "Nice work, score is 15."
        Assert.True(player.TryRollback());
        Assert.Equal("Nice work, score is 15.", player.CurrentStage.DialogueText);
        Assert.Equal("smirk", player.CurrentStage.Sprites["mina"].Expression);
        Assert.Equal(15.0, player.CurrentStage.Variables["score"].NumberValue);
        Assert.Null(player.ConsumePendingSfx());
        Assert.Equal(4, player.History.Count);

        // Roll back -> input_choice prompt (score is back to 10, route unset, history = 2)
        Assert.True(player.TryRollback());
        Assert.True(player.WaitingForChoiceInput);
        Assert.Equal("route", player.PendingChoiceVariable);
        Assert.Equal(2, player.ActiveChoices.Count);
        Assert.Equal(10.0, player.CurrentStage.Variables["score"].NumberValue);
        Assert.Equal(2, player.History.Count);

        // Roll back -> Beat 1 full ("Wait here. Did you bring the key?")
        Assert.True(player.TryRollback());
        Assert.True(player.WaitingForBeatClick);
        Assert.Equal("Wait here. Did you bring the key?", player.CurrentStage.DialogueText);
        Assert.Equal("hallway", player.CurrentStage.ActiveBackground);
        Assert.Equal("calm", player.CurrentStage.ActiveBgm);
        Assert.Equal("serious", player.CurrentStage.Sprites["mina"].Expression);
        Assert.Equal("right", player.CurrentStage.Sprites["mina"].PositionSlot);
        Assert.Equal(2, player.History.Count);

        // Roll back -> Beat 1 /s stop ("Wait here.")
        Assert.True(player.TryRollback());
        Assert.True(player.WaitingForInlineStopClick);
        Assert.False(player.WaitingForBeatClick);
        Assert.Equal("Wait here.", player.CurrentStage.DialogueText);
        Assert.Equal("Wait here. Did you bring the key?", player.FullBoxDialogueText);
        Assert.Single(player.History);

        // Roll back -> Beat 0 ("Welcome to class!")
        Assert.True(player.TryRollback());
        Assert.False(player.CanRollback);
        Assert.True(player.WaitingForBeatClick);
        Assert.Equal("Welcome to class!", player.CurrentStage.DialogueText);
        Assert.Equal("classroom", player.CurrentStage.ActiveBackground);
        Assert.Equal("morning", player.CurrentStage.ActiveBgm);
        Assert.Equal("happy", player.CurrentStage.Sprites["mina"].Expression);
        Assert.Equal("left", player.CurrentStage.Sprites["mina"].PositionSlot);
        Assert.Equal(0.0, player.CurrentStage.Variables["score"].NumberValue);
        Assert.Null(player.ConsumePendingSfx());
        Assert.Single(player.History);

        // Roll forward back to input_choice and pick the OTHER branch ("no") -> truncates future branch!
        Assert.True(player.TryRollForward()); // Beat 1 /s stop
        Assert.True(player.WaitingForInlineStopClick);
        Assert.True(player.TryRollForward()); // Beat 1 full
        Assert.True(player.WaitingForBeatClick);
        Assert.True(player.TryRollForward()); // input_choice
        Assert.True(player.WaitingForChoiceInput);
        Assert.True(player.CanRollForward);

        // Choosing "no" truncates the abandoned "yes" + "Alex" future and updates DecisionJournal!
        Assert.True(player.SubmitChoiceKey("no"));
        Assert.False(player.CanRollForward);
        player.AdvanceOrSkip();
        Assert.Equal("Oh no, score is 10.", player.CurrentStage.DialogueText);
        Assert.Equal(10.0, player.CurrentStage.Variables["score"].NumberValue);
        Assert.Single(player.DecisionJournal);
        Assert.Equal("no", player.DecisionJournal[0].ValueOrKey);
        Assert.Equal(MuteDecisionPromptKind.Choice, player.DecisionJournal[0].PromptKind);
        Assert.Equal("route", player.DecisionJournal[0].TargetVariable);
        Assert.Equal("intro", player.DecisionJournal[0].StorylineName);
    }

    [Fact]
    public void Rollback_RespectsBoundedMaxRollbackDepth_ClampsMinimumOne_AndCrossesFilesCleanly()
    {
        string tempDir = CreateTempDir("rb_xfile");
        try
        {
            var proj = MuteProject.CreateNew(tempDir, "Cross File Rollback");
            File.WriteAllText(
                Path.Combine(proj.ScriptsDirectory, "main.mscript"),
                """
                global char mina = "Mina"
                storyline "part1" {
                    mina "Line 0"
                    mina "Line 1"
                    mina "Line 2"
                    jump "part2"
                }
                """);
            File.WriteAllText(
                Path.Combine(proj.ScriptsDirectory, "chapter2.mscript"),
                """
                storyline "part2" {
                    mina "Chapter 2 Beat 0"
                    mina "Chapter 2 Beat 1"
                }
                """);
            proj.RefreshAssetRegistry();
            var index = MuteProjectScriptIndex.Build(proj);
            var mainScript = index.GetOrParseScript(Path.Combine(proj.ScriptsDirectory, "main.mscript"));

            // 1. Clamp check: <= 0 clamps to 1
            var player = new MuteLivePlayer { MaxRollbackDepth = 0 };
            Assert.Equal(1, player.MaxRollbackDepth);
            player.MaxRollbackDepth = 3;

            player.StartFromBeginning(mainScript, index, entryStoryline: "part1");
            // Advance through all 5 beats across the 2 files (Line 0, 1, 2 -> Chapter 2 Beat 0, 1)
            for (int i = 0; i < 4; i++)
            {
                player.AdvanceOrSkip(); // complete typing
                player.AdvanceOrSkip(); // advance to next beat
            }
            player.AdvanceOrSkip(); // complete Chapter 2 Beat 1

            Assert.Equal("part2", player.CurrentStorylineName);
            Assert.Equal(1, player.CurrentBeatOrdinalInStoryline);
            Assert.Equal("Chapter 2 Beat 1", player.CurrentStage.DialogueText);

            // With MaxRollbackDepth == 3, we can roll back exactly 3 steps:
            // Ch2 Beat 1 -> Ch2 Beat 0 -> Line 2 (main.mscript) -> Line 1 (main.mscript)
            Assert.True(player.TryRollback());
            Assert.Equal("part2", player.CurrentStorylineName);
            Assert.Equal(0, player.CurrentBeatOrdinalInStoryline);

            Assert.True(player.TryRollback());
            Assert.Equal("part1", player.CurrentStorylineName);
            Assert.Equal(2, player.CurrentBeatOrdinalInStoryline);
            Assert.Equal("Line 2", player.CurrentStage.DialogueText);

            Assert.True(player.TryRollback());
            Assert.Equal("part1", player.CurrentStorylineName);
            Assert.Equal(1, player.CurrentBeatOrdinalInStoryline);
            Assert.Equal("Line 1", player.CurrentStage.DialogueText);

            // 4th rollback must fail (Line 0 was evicted by ring buffer depth 3)
            Assert.False(player.CanRollback);
            Assert.False(player.TryRollback());

            // Roll forward back across file boundary into part2!
            Assert.True(player.TryRollForward()); // Line 2
            Assert.True(player.TryRollForward()); // Ch2 Beat 0
            Assert.Equal("part2", player.CurrentStorylineName);
            Assert.Equal("Chapter 2 Beat 0", player.CurrentStage.DialogueText);
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public void SaveLoad_FastPath_AndSlotStore_RoundTripNumberedQuickAuto_ValidateSlots_AndBackupCorruptJson()
    {
        string tempDir = CreateTempDir("save_store");
        try
        {
            const string scriptText =
                """
                char mina = "Mina"
                gold = 50
                storyline "chapter1" {
                    *bg.town bgm.theme sfx.coin*
                    mina *expression.happy position.left* "Welcome, traveler!"
                    gold += 25
                    input_choice action [
                        "buy": "Buy lantern"
                        "leave": "Leave shop"
                    ]
                    if action == "buy" {
                        gold -= 10
                        mina *expression.excited* "You bought the lantern! Gold: {gold}."
                    } else {
                        mina "Maybe next time."
                    }
                    mina "Heading out now."
                }
                """;

            var parsed = MuteParserAndLinter.ParseAndLint(scriptText, "scripts/town.mscript");
            var player = new MuteLivePlayer { CharsPerSecond = 200.0 };
            player.StartFromBeginning(parsed, entryStoryline: "chapter1");

            player.AdvanceOrSkip(); // finish "Welcome"
            player.AdvanceOrSkip(); // enter choice
            Assert.True(player.SubmitChoiceKey("buy"));
            player.AdvanceOrSkip(); // finish "You bought the lantern! Gold: 65."

            var store = new MuteSaveStore(tempDir);
            var saveData = player.CaptureSaveData("1", savedAtUtc: new DateTime(2026, 5, 1, 12, 30, 0, DateTimeKind.Utc));
            store.SaveSlot("1", saveData);
            store.SaveSlot(MuteSaveStore.QuickSlotId, player.CaptureSaveData(MuteSaveStore.QuickSlotId));
            store.SaveSlot(MuteSaveStore.AutoSlotId, player.CaptureSaveData(MuteSaveStore.AutoSlotId));

            Assert.True(store.SlotExists("1"));
            Assert.True(store.SlotExists("quick"));
            Assert.True(store.SlotExists("auto"));
            Assert.Equal(3, store.ListSlots().Count);

            // Load slot "1" into a brand-new player -> Fast Path with exact state and zero stale SFX
            Assert.True(store.TryLoadSlot("1", out var loadedData, out var loadErr));
            Assert.Null(loadErr);
            Assert.NotNull(loadedData);
            Assert.Equal(MuteSaveSlotData.CurrentSchemaVersion, loadedData!.SchemaVersion);
            Assert.Equal("Mina", loadedData.SpeakerName);
            Assert.Contains("lantern", loadedData.Caption);
            Assert.Single(loadedData.DecisionJournal);

            var restoredPlayer = new MuteLivePlayer();
            Assert.True(restoredPlayer.TryLoadSaveData(loadedData, parsed, scriptIndex: null, out var loadResult));
            Assert.True(loadResult.Succeeded);
            Assert.Equal(MuteSaveLoadMode.SnapshotFastPath, loadResult.Mode);
            Assert.Null(loadResult.Warning);
            Assert.Equal("chapter1", restoredPlayer.CurrentStorylineName);
            Assert.Equal("You bought the lantern! Gold: 65.", restoredPlayer.CurrentStage.DialogueText);
            Assert.Equal("town", restoredPlayer.CurrentStage.ActiveBackground);
            Assert.Equal("theme", restoredPlayer.CurrentStage.ActiveBgm);
            Assert.Equal("excited", restoredPlayer.CurrentStage.Sprites["mina"].Expression);
            Assert.Equal(65.0, restoredPlayer.CurrentStage.Variables["gold"].NumberValue);
            Assert.Null(restoredPlayer.ConsumePendingSfx());
            Assert.Equal(player.History.Count, restoredPlayer.History.Count);
            Assert.Single(restoredPlayer.DecisionJournal);

            // Advancing restored player continues smoothly onto "Heading out now."
            restoredPlayer.AdvanceOrSkip();
            restoredPlayer.AdvanceOrSkip();
            Assert.Equal("Heading out now.", restoredPlayer.CurrentStage.DialogueText);

            // Path traversal & invalid slot IDs must be rejected
            Assert.False(MuteSaveStore.IsValidSlotId("../escape"));
            Assert.False(MuteSaveStore.IsValidSlotId("sub/slot"));
            Assert.False(MuteSaveStore.IsValidSlotId(@"sub\slot"));
            Assert.False(MuteSaveStore.IsValidSlotId("CON"));
            Assert.False(MuteSaveStore.IsValidSlotId(""));
            Assert.Throws<ArgumentException>(() => store.SaveSlot("../escape", saveData));
            Assert.False(store.TryLoadSlot("../escape", out _, out var badSlotErr));
            Assert.NotNull(badSlotErr);

            // Corrupt JSON load creates .bak backup and returns false cleanly
            string slot2Path = store.GetSlotFilePath("2");
            File.WriteAllText(slot2Path, "{ corrupt json !!!");
            Assert.False(store.TryLoadSlot("2", out var corruptData, out var corruptErr));
            Assert.Null(corruptData);
            Assert.NotNull(corruptErr);
            Assert.True(File.Exists(store.GetSlotBackupPath("2")));
            Assert.Equal("{ corrupt json !!!", File.ReadAllText(store.GetSlotBackupPath("2")));

            // DeleteSlot removes file cleanly
            Assert.True(store.DeleteSlot("1"));
            Assert.False(store.SlotExists("1"));
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public void SaveLoad_PatchResilience_ReplaysDecisionJournalWhenBeatsInserted_AndDegradesGracefullyWhenChoiceOrStorylineRemoved()
    {
        const string v1Script =
            """
            char mina = "Mina"
            storyline "quest" {
                mina "Opening line."
                input_choice weapon [
                    "sword": "Take sword"
                    "staff": "Take staff"
                ]
                input_text hero
                if weapon == "sword" {
                    mina "Brave {hero} draws the sword."
                    mina "Checkpoint reached!"
                } else {
                    mina "Wise {hero} raises the staff."
                }
            }
            """;

        var parsedV1 = MuteParserAndLinter.ParseAndLint(v1Script, "scripts/quest.mscript");
        var playerV1 = new MuteLivePlayer { CharsPerSecond = 200.0 };
        playerV1.StartFromBeginning(parsedV1, entryStoryline: "quest");

        playerV1.AdvanceOrSkip(); // finish "Opening line."
        playerV1.AdvanceOrSkip(); // enter weapon choice
        Assert.True(playerV1.SubmitChoiceKey("sword"));
        Assert.True(playerV1.SubmitTextInput("Nova"));
        playerV1.AdvanceOrSkip(); // finish "Brave Nova draws the sword."
        playerV1.AdvanceOrSkip(); // enter "Checkpoint reached!"
        playerV1.AdvanceOrSkip(); // finish "Checkpoint reached!"
        Assert.Equal("Checkpoint reached!", playerV1.CurrentStage.DialogueText);

        var savedV1 = playerV1.CaptureSaveData("1");
        Assert.Equal(2, savedV1.DecisionJournal.Count);

        // 1. Patch v2 INSERTS 2 new dialogue beats before the choice and 1 beat before the checkpoint!
        const string v2PatchedScript =
            """
            char mina = "Mina"
            storyline "quest" {
                mina "Patch prologue 1."
                mina "Patch prologue 2."
                mina "Opening line."
                input_choice weapon [
                    "sword": "Take sword"
                    "staff": "Take staff"
                ]
                input_text hero
                if weapon == "sword" {
                    mina "New lore line."
                    mina "Brave {hero} draws the sword."
                    mina "Checkpoint reached!"
                } else {
                    mina "Wise {hero} raises the staff."
                }
            }
            """;

        var parsedV2 = MuteParserAndLinter.ParseAndLint(v2PatchedScript, "scripts/quest.mscript");
        var playerV2 = new MuteLivePlayer();
        Assert.True(playerV2.TryLoadSaveData(savedV1, parsedV2, scriptIndex: null, out var v2Result));
        Assert.True(v2Result.Succeeded);
        Assert.Equal(MuteSaveLoadMode.DecisionJournalReplay, v2Result.Mode);
        Assert.Equal("quest", playerV2.CurrentStorylineName);
        Assert.Equal("sword", playerV2.CurrentStage.Variables["weapon"].StringValue);
        Assert.Equal("Nova", playerV2.CurrentStage.Variables["hero"].StringValue);
        Assert.Equal("Checkpoint reached!", playerV2.CurrentStage.DialogueText);
        Assert.Null(playerV2.ConsumePendingSfx());

        // 2. Patch v3 REMOVES the previously chosen choice key ("sword") -> degrades gracefully without crashing!
        const string v3RemovedChoiceScript =
            """
            char mina = "Mina"
            storyline "quest" {
                mina "Opening line."
                input_choice weapon [
                    "bow": "Take bow"
                    "staff": "Take staff"
                ]
                mina "Continuing."
            }
            """;

        var parsedV3 = MuteParserAndLinter.ParseAndLint(v3RemovedChoiceScript, "scripts/quest.mscript");
        var playerV3 = new MuteLivePlayer();
        Assert.True(playerV3.TryLoadSaveData(savedV1, parsedV3, scriptIndex: null, out var v3Result));
        Assert.True(v3Result.Succeeded);
        Assert.Equal(MuteSaveLoadMode.GracefulFallback, v3Result.Mode);
        Assert.False(string.IsNullOrWhiteSpace(v3Result.Warning));
        Assert.True(playerV3.IsActive);
        Assert.True(playerV3.WaitingForChoiceInput);
        Assert.Equal("weapon", playerV3.PendingChoiceVariable);

        // 3. Patch v4 REMOVES the saved storyline ("quest") completely -> lands safely at entry with warning!
        const string v4RemovedStorylineScript =
            """
            char mina = "Mina"
            storyline "new_intro" {
                mina "Welcome to the revamped story!"
            }
            """;

        var parsedV4 = MuteParserAndLinter.ParseAndLint(v4RemovedStorylineScript, "scripts/quest.mscript");
        var playerV4 = new MuteLivePlayer();
        Assert.True(playerV4.TryLoadSaveData(savedV1, parsedV4, scriptIndex: null, out var v4Result));
        Assert.True(v4Result.Succeeded);
        Assert.Equal(MuteSaveLoadMode.GracefulFallback, v4Result.Mode);
        Assert.False(string.IsNullOrWhiteSpace(v4Result.Warning));
        Assert.True(playerV4.IsActive);
        Assert.Equal("new_intro", playerV4.CurrentStorylineName);
    }

    [Fact]
    public void AutoReadMode_AdvancesAfterDelay_PausesOnInteractivePrompts_AndSanitizesDelay()
    {
        const string script =
            """
            char mina = "Mina"
            storyline "auto_test" {
                mina "First./s Second."
                mina "Third."
                input_choice pick [
                    "a": "Option A"
                ]
                mina "After choice."
            }
            """;

        var parsed = MuteParserAndLinter.ParseAndLint(script, "scripts/auto.mscript");
        var player = new MuteLivePlayer
        {
            CharsPerSecond = 100.0,
            AutoReadEnabled = true
        };

        // Default delay is 1.5s; NaN / Infinity / negative are safely clamped
        Assert.Equal(1.5, player.AutoReadDelaySeconds, 3);
        player.AutoReadDelaySeconds = double.NaN;
        Assert.Equal(1.5, player.AutoReadDelaySeconds, 3);
        player.AutoReadDelaySeconds = -2.0;
        Assert.Equal(0.0, player.AutoReadDelaySeconds, 3);
        player.AutoReadDelaySeconds = 1.0;

        player.StartFromBeginning(parsed, entryStoryline: "auto_test");

        // Finish typing "First." (6 chars / 100 = 0.06s), then wait 0.5s (< 1.0s delay) -> still waiting at /s!
        player.Update(0.56);
        Assert.True(player.WaitingForInlineStopClick);
        Assert.Equal("First.", player.CurrentStage.DialogueText);

        // Advance another 0.55s (crosses 1.0s auto-read delay) -> resumes typing " Second."!
        player.Update(0.55);
        Assert.False(player.WaitingForInlineStopClick);

        // Advance enough to finish " Second." + wait 1.0s auto delay -> auto-advances onto "Third."!
        player.Update(1.2);
        Assert.Equal(1, player.CurrentBeatOrdinalInStoryline);
        Assert.Equal("Third.", player.FullBoxDialogueText);

        // Disable AutoRead mid-wait -> never advances past "Third."
        player.AutoReadEnabled = false;
        player.Update(10.0);
        Assert.Equal(1, player.CurrentBeatOrdinalInStoryline);
        Assert.True(player.WaitingForBeatClick);

        // Re-enable AutoRead -> advances into input_choice, then PAUSES cleanly on interactive prompt!
        player.AutoReadEnabled = true;
        player.Update(5.0);
        Assert.True(player.WaitingForChoiceInput);
        Assert.Equal("pick", player.PendingChoiceVariable);

        // More time passing does NOT auto-submit choice!
        player.Update(10.0);
        Assert.True(player.WaitingForChoiceInput);
    }

    [Fact]
    public void SkipSeenOnly_PreservesExistingSkipWithoutStore_AndHaltsOnUnseenBeatsAndUnseenBranches()
    {
        string tempDir = CreateTempDir("skip_seen");
        try
        {
            const string script =
                """
                char mina = "Mina"
                storyline "branch_test" {
                    mina "Common beat 0."
                    mina "Common beat 1."
                    input_choice path [
                        "left": "Go left"
                        "right": "Go right"
                    ]
                    if path == "left" {
                        mina "Left branch line."
                    } else {
                        mina "Right branch line."
                    }
                    mina "Final unseen line."
                }
                """;

            var parsed = MuteParserAndLinter.ParseAndLint(script, "scripts/branch.mscript");

            // 1. Without PersistentStore -> preserves existing fast-forward skip behavior (skips straight to choice)
            var noStorePlayer = new MuteLivePlayer();
            noStorePlayer.StartFromBeginning(parsed, entryStoryline: "branch_test");
            noStorePlayer.Update(1.0, isSkipping: true);
            Assert.True(noStorePlayer.WaitingForChoiceInput);

            // 2. With PersistentStore and SkipUnseenText == false:
            // Playthrough 1: reach Common 0, Common 1, choose "left", reach "Left branch line." (stop before "Final unseen line.")
            var store = MutePersistentStore.Load(directoryOverride: tempDir);
            var play1 = new MuteLivePlayer
            {
                PersistentStore = store,
                SkipUnseenText = false,
                CharsPerSecond = 200.0
            };
            play1.StartFromBeginning(parsed, entryStoryline: "branch_test");

            // On fresh playthrough, holding skip on unseen beat 0 MUST NOT skip past beat 0!
            play1.Update(1.0, isSkipping: true);
            Assert.Equal(0, play1.CurrentBeatOrdinalInStoryline);
            Assert.False(play1.CanSkipCurrentBeat);

            // Manually advance through beat 0, beat 1, choose "left", read "Left branch line."
            play1.AdvanceOrSkip(); // finish or advance from beat 0
            if (play1.CurrentBeatOrdinalInStoryline == 0)
                play1.AdvanceOrSkip();
            Assert.Equal(1, play1.CurrentBeatOrdinalInStoryline);
            play1.AdvanceOrSkip(); // finish beat 1
            play1.AdvanceOrSkip(); // enter choice
            Assert.True(play1.WaitingForChoiceInput);
            Assert.True(play1.SubmitChoiceKey("left"));
            play1.AdvanceOrSkip(); // finish "Left branch line."
            Assert.Equal("Left branch line.", play1.CurrentStage.DialogueText);
            store.Save();

            // Reload persistent store for Playthrough 2
            var reloadedStore = MutePersistentStore.Load(directoryOverride: tempDir);
            Assert.True(reloadedStore.IsBeatSeen("scripts/branch.mscript", "branch_test", 0));
            Assert.True(reloadedStore.IsBeatSeen("scripts/branch.mscript", "branch_test", 1));

            // Playthrough 2: hold skip -> skips seen beat 0 & beat 1 smoothly, pauses at choice
            var play2 = new MuteLivePlayer
            {
                PersistentStore = reloadedStore,
                SkipUnseenText = false,
                CharsPerSecond = 200.0
            };
            play2.StartFromBeginning(parsed, entryStoryline: "branch_test");
            Assert.True(play2.CanSkipCurrentBeat);
            play2.Update(1.0, isSkipping: true);
            Assert.True(play2.WaitingForChoiceInput);

            // Now pick the UNSEEN "right" branch and hold skip -> MUST halt on "Right branch line."!
            Assert.True(play2.SubmitChoiceKey("right"));
            Assert.False(play2.CanSkipCurrentBeat);
            play2.Update(2.0, isSkipping: true);
            Assert.Equal("Right branch line.", play2.FullBoxDialogueText);
            Assert.False(play2.IsFinished);

            // Enabling SkipUnseenText == true allows skipping unseen beats straight to EOF!
            play2.SkipUnseenText = true;
            Assert.True(play2.CanSkipCurrentBeat);
            play2.Update(2.0, isSkipping: true);
            Assert.True(play2.IsFinished);
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public void PersistentStore_RoundTripsSeenBeatsAndTypedValues_SanitizesGameId_AndRecoversCorruptJsonWithBak()
    {
        string tempDir = CreateTempDir("persistent_store");
        try
        {
            // Default AppData path helper includes expected Mute Note Studios\Mute Player\<SafeGameId> structure
            string defaultDir = MutePersistentStore.GetDefaultGameDataDirectory("My: Weird/Game..Name*?");
            Assert.Contains("Mute Note Studios", defaultDir);
            Assert.Contains("Mute Player", defaultDir);
            string leaf = Path.GetFileName(defaultDir);
            Assert.DoesNotContain("/", leaf);
            Assert.DoesNotContain(":", leaf);
            Assert.DoesNotContain("..", leaf);

            // Round-trip seen beats & typed MuteValue entries (string, number, bool — preserving exact kinds!)
            var store = MutePersistentStore.Load(directoryOverride: tempDir);
            Assert.Equal(MutePersistentStore.CurrentSchemaVersion, store.SchemaVersion);
            Assert.True(store.MarkBeatSeen("scripts\\main.mscript", "intro", 0));
            Assert.False(store.MarkBeatSeen("scripts/main.mscript", "intro", 0)); // normalized duplicate
            Assert.True(store.MarkBeatSeen("scripts/main.mscript", "intro", 1));

            store.SetValue("ending_true_unlocked", MuteValue.FromBool(true));
            store.SetValue("endings_count", MuteValue.FromNumber(42));
            store.SetValue("numeric_string", MuteValue.FromString("42"));
            store.SetValue("bool_string", MuteValue.FromString("true"));
            store.Save();

            Assert.True(File.Exists(store.FilePath));

            var reloaded = MutePersistentStore.Load(directoryOverride: tempDir);
            Assert.Null(reloaded.LastLoadError);
            Assert.True(reloaded.IsBeatSeen("scripts/main.mscript", "intro", 0));
            Assert.True(reloaded.IsBeatSeen("scripts/main.mscript", "intro", 1));
            Assert.False(reloaded.IsBeatSeen("scripts/main.mscript", "intro", 2));

            Assert.True(reloaded.TryGetValue("ending_true_unlocked", out var vBool));
            Assert.Equal(MuteValueKind.Bool, vBool.Kind);
            Assert.True(vBool.BoolValue);

            Assert.True(reloaded.TryGetValue("endings_count", out var vNum));
            Assert.Equal(MuteValueKind.Number, vNum.Kind);
            Assert.Equal(42.0, vNum.NumberValue);

            Assert.True(reloaded.TryGetValue("numeric_string", out var vNumStr));
            Assert.Equal(MuteValueKind.String, vNumStr.Kind);
            Assert.Equal("42", vNumStr.StringValue);

            Assert.True(reloaded.TryGetValue("bool_string", out var vBoolStr));
            Assert.Equal(MuteValueKind.String, vBoolStr.Kind);
            Assert.Equal("true", vBoolStr.StringValue);

            // Corrupt JSON recovery -> copies to persistent.json.bak and starts clean
            File.WriteAllText(store.FilePath, "{ broken persistent json");
            var recovered = MutePersistentStore.Load(directoryOverride: tempDir);
            Assert.NotNull(recovered.LastLoadError);
            Assert.Empty(recovered.SeenBeats);
            Assert.Empty(recovered.Values);
            Assert.True(File.Exists(recovered.BackupFilePath));
            Assert.Equal("{ broken persistent json", File.ReadAllText(recovered.BackupFilePath));
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public void Rollback_SameBoxContinuation_AndRollbackFromFinished_RestoreExactHistoryWithoutLeak()
    {
        const string script =
            """
            char mina = "Mina"
            storyline "samebox" {
              mina *expression.neutral* "Part A." *expression.smirk* "Part B."
              mina "Final beat."
            }
            """;

        var parsed = MuteParserAndLinter.ParseAndLint(script, "scripts/samebox.mscript");
        Assert.Empty(parsed.Diagnostics);

        var player = new MuteLivePlayer { CharsPerSecond = 200.0 };
        player.StartFromBeginning(parsed, entryStoryline: "samebox");

        // Complete Part A
        player.AdvanceOrSkip();
        Assert.Equal("Part A.", player.CurrentStage.DialogueText);
        Assert.Single(player.History);
        Assert.Equal("Part A.", player.History[0].PlainText);

        // Advance to same-box continuation Part B (updates History[0] in place!)
        player.AdvanceOrSkip();
        player.AdvanceOrSkip();
        Assert.Equal("Part A. Part B.", player.CurrentStage.DialogueText);
        Assert.Single(player.History);
        Assert.Equal("Part A. Part B.", player.History[0].PlainText);

        // Advance to Final beat and then click past EOF -> IsFinished == true
        player.AdvanceOrSkip();
        player.AdvanceOrSkip();
        Assert.Equal("Final beat.", player.CurrentStage.DialogueText);
        Assert.Equal(2, player.History.Count);

        player.AdvanceOrSkip();
        Assert.True(player.IsFinished);
        Assert.True(player.CanRollback);

        // Rollback from IsFinished -> lands cleanly on "Final beat."
        Assert.True(player.TryRollback());
        Assert.False(player.IsFinished);
        Assert.Equal("Final beat.", player.CurrentStage.DialogueText);
        Assert.Equal(2, player.History.Count);

        // Rollback to Part B -> History[0] is "Part A. Part B."
        Assert.True(player.TryRollback());
        Assert.Equal("Part A. Part B.", player.CurrentStage.DialogueText);
        Assert.Single(player.History);
        Assert.Equal("Part A. Part B.", player.History[0].PlainText);

        // Rollback to Part A -> History[0] MUST be restored to "Part A." (no future leak!)
        Assert.True(player.TryRollback());
        Assert.Equal("Part A.", player.CurrentStage.DialogueText);
        Assert.Equal("neutral", player.CurrentStage.Sprites["mina"].Expression);
        Assert.Single(player.History);
        Assert.Equal("Part A.", player.History[0].PlainText);

        // Roll forward back to Part B -> History[0] becomes "Part A. Part B." again!
        Assert.True(player.TryRollForward());
        Assert.Equal("Part A. Part B.", player.CurrentStage.DialogueText);
        Assert.Equal("smirk", player.CurrentStage.Sprites["mina"].Expression);
        Assert.Single(player.History);
        Assert.Equal("Part A. Part B.", player.History[0].PlainText);
    }

    [Fact]
    public void SaveLoad_NonStructuralTypoEdit_StillUsesSnapshotFastPath()
    {
        const string v1 =
            """
            char mina = "Mina"
            storyline "typo_test" {
              mina "Helo world."
              mina "Second line."
            }
            """;

        const string v1TypoFixed =
            """
            char mina = "Mina"
            storyline "typo_test" {
              # Fixed spelling typo without shifting any beats!
              mina "Hello world."
              mina "Second line."
            }
            """;

        var parsedV1 = MuteParserAndLinter.ParseAndLint(v1, "scripts/typo.mscript");
        var parsedFixed = MuteParserAndLinter.ParseAndLint(v1TypoFixed, "scripts/typo.mscript");

        var player = new MuteLivePlayer { CharsPerSecond = 200.0 };
        player.StartFromBeginning(parsedV1, entryStoryline: "typo_test");
        player.AdvanceOrSkip(); // complete beat 0
        player.AdvanceOrSkip(); // beat 1
        player.AdvanceOrSkip(); // complete beat 1
        var save = player.CaptureSaveData("1");

        var restored = new MuteLivePlayer();
        Assert.True(restored.TryLoadSaveData(save, parsedFixed, scriptIndex: null, out var res));
        Assert.True(res.Succeeded);
        Assert.Equal(MuteSaveLoadMode.SnapshotFastPath, res.Mode);
        Assert.Equal("Second line.", restored.CurrentStage.DialogueText);
    }

    [Fact]
    public void InlineStop_SkipAndMultiStopReplay_PreserveRollbackAndHistoryWithoutDropsOrDuplicates()
    {
        // Part A: Hold skip across "Part A./s Part B." -> "After." then rollback + roll-forward
        const string skipScriptText =
            """
            char mina = "Mina"
            storyline "s_skip" {
              mina "Part A./s Part B."
              mina "After."
            }
            """;

        var skipScript = MuteParserAndLinter.ParseAndLint(skipScriptText, "scripts/s_skip.mscript");
        var skipPlayer = new MuteLivePlayer { CharsPerSecond = 200.0 };
        skipPlayer.StartFromBeginning(skipScript, entryStoryline: "s_skip");

        // Skip across the /s beat onto "After." without finishing past EOF
        skipPlayer.Update(0.08, isSkipping: true);
        Assert.Equal("After.", skipPlayer.CurrentStage.DialogueText);
        Assert.Equal(2, skipPlayer.History.Count);
        Assert.Equal("Part A. Part B.", skipPlayer.History[0].PlainText);
        Assert.Equal("After.", skipPlayer.History[1].PlainText);

        // Rollback to full "Part A. Part B.", then to /s stop "Part A.", then roll-forward back to "After."
        Assert.True(skipPlayer.TryRollback());
        Assert.Equal("Part A. Part B.", skipPlayer.CurrentStage.DialogueText);
        Assert.Single(skipPlayer.History);
        Assert.Equal("Part A. Part B.", skipPlayer.History[0].PlainText);

        Assert.True(skipPlayer.TryRollback());
        Assert.True(skipPlayer.WaitingForInlineStopClick);
        Assert.Equal("Part A.", skipPlayer.CurrentStage.DialogueText);
        Assert.Empty(skipPlayer.History);

        Assert.True(skipPlayer.TryRollForward());
        Assert.Equal("Part A. Part B.", skipPlayer.CurrentStage.DialogueText);
        Assert.Single(skipPlayer.History);
        Assert.Equal("Part A. Part B.", skipPlayer.History[0].PlainText);

        Assert.True(skipPlayer.TryRollForward());
        Assert.Equal("After.", skipPlayer.CurrentStage.DialogueText);
        Assert.Equal(2, skipPlayer.History.Count);
        Assert.Equal("Part A. Part B.", skipPlayer.History[0].PlainText);
        Assert.Equal("After.", skipPlayer.History[1].PlainText);

        // Part B: Save at 2nd /s stop of "Part 1./s Part 2./s Part 3.", load via patched DecisionJournalReplay,
        // advance to "After.", then rollback twice -> exact restoration of full beat then 2nd /s stop!
        const string multiV1 =
            """
            char mina = "Mina"
            storyline "multi_s" {
              mina "Part 1./s Part 2./s Part 3."
              mina "After."
            }
            """;

        const string multiV2 =
            """
            char mina = "Mina"
            storyline "multi_s" {
              mina "Inserted opening."
              mina "Part 1./s Part 2./s Part 3."
              mina "After."
            }
            """;

        var parsedV1 = MuteParserAndLinter.ParseAndLint(multiV1, "scripts/multi_s.mscript");
        var parsedV2 = MuteParserAndLinter.ParseAndLint(multiV2, "scripts/multi_s.mscript");

        var p1 = new MuteLivePlayer { CharsPerSecond = 200.0 };
        p1.StartFromBeginning(parsedV1, entryStoryline: "multi_s");
        p1.AdvanceOrSkip(); // settle stop #0 ("Part 1.")
        Assert.Equal("Part 1.", p1.CurrentStage.DialogueText);
        p1.AdvanceOrSkip(); // resume after stop #0
        p1.AdvanceOrSkip(); // settle stop #1 ("Part 1. Part 2.")
        Assert.True(p1.WaitingForInlineStopClick);
        Assert.Equal("Part 1. Part 2.", p1.CurrentStage.DialogueText);
        var saveAtStop2 = p1.CaptureSaveData("stop2");

        var p2 = new MuteLivePlayer { CharsPerSecond = 200.0 };
        Assert.True(p2.TryLoadSaveData(saveAtStop2, parsedV2, scriptIndex: null, out var res));
        Assert.Equal(MuteSaveLoadMode.DecisionJournalReplay, res.Mode);
        Assert.True(p2.WaitingForInlineStopClick);
        Assert.Equal("Part 1. Part 2.", p2.CurrentStage.DialogueText);

        // Advance past 2nd /s stop -> full beat -> "After."
        p2.AdvanceOrSkip(); // resume to "Part 3."
        p2.AdvanceOrSkip(); // complete "Part 1. Part 2. Part 3."
        Assert.Equal("Part 1. Part 2. Part 3.", p2.CurrentStage.DialogueText);
        p2.AdvanceOrSkip(); // advance to "After."
        p2.AdvanceOrSkip(); // complete "After."
        Assert.Equal("After.", p2.CurrentStage.DialogueText);

        // Rollback twice -> "Part 1. Part 2. Part 3." then "Part 1. Part 2."
        Assert.True(p2.TryRollback());
        Assert.Equal("Part 1. Part 2. Part 3.", p2.CurrentStage.DialogueText);
        Assert.True(p2.WaitingForBeatClick);

        Assert.True(p2.TryRollback());
        Assert.Equal("Part 1. Part 2.", p2.CurrentStage.DialogueText);
        Assert.True(p2.WaitingForInlineStopClick);
    }

    [Fact]
    public void DecisionJournalReplay_MatchesStorylineName_IgnoringOrphanedSameNamedChoiceFromEarlierStoryline()
    {
        const string v1 =
            """
            char mina = "Mina"
            storyline "act1" {
              input_choice answer [
                "yes": "Yes in Act 1"
                "no": "No in Act 1"
              ]
              jump "act2"
            }
            storyline "act2" {
              input_choice answer [
                "yes": "Yes in Act 2"
                "no": "No in Act 2"
              ]
              if answer == "yes" {
                mina "Act 2 YES checkpoint!"
              } else {
                mina "Act 2 NO checkpoint!"
              }
            }
            """;

        const string v2 =
            """
            char mina = "Mina"
            storyline "act1" {
              mina "Act 1 choice was patched out."
              jump "act2"
            }
            storyline "act2" {
              mina "Patched intro to Act 2."
              input_choice answer [
                "yes": "Yes in Act 2"
                "no": "No in Act 2"
              ]
              if answer == "yes" {
                mina "Act 2 YES checkpoint!"
              } else {
                mina "Act 2 NO checkpoint!"
              }
            }
            """;

        var parsedV1 = MuteParserAndLinter.ParseAndLint(v1, "scripts/acts.mscript");
        var parsedV2 = MuteParserAndLinter.ParseAndLint(v2, "scripts/acts.mscript");

        var p1 = new MuteLivePlayer { CharsPerSecond = 200.0 };
        p1.StartFromBeginning(parsedV1, entryStoryline: "act1");
        Assert.True(p1.SubmitChoiceKey("no"));  // act1 choice = "no"
        Assert.True(p1.SubmitChoiceKey("yes")); // act2 choice = "yes"
        p1.AdvanceOrSkip();
        Assert.Equal("Act 2 YES checkpoint!", p1.CurrentStage.DialogueText);
        var save = p1.CaptureSaveData("acts_slot");

        var p2 = new MuteLivePlayer { CharsPerSecond = 200.0 };
        Assert.True(p2.TryLoadSaveData(save, parsedV2, scriptIndex: null, out var res));
        Assert.True(res.Succeeded);
        Assert.Equal(MuteSaveLoadMode.DecisionJournalReplay, res.Mode);
        Assert.Equal("act2", p2.CurrentStorylineName);
        Assert.Equal("yes", p2.CurrentStage.Variables["answer"].StringValue);
        Assert.Equal("Act 2 YES checkpoint!", p2.CurrentStage.DialogueText);
    }

    [Fact]
    public void NonExactFastPath_RefreshesEditedInlineStopText_AndDoesNotLoadStaleBeatIndexOnPrompts()
    {
        // (a) Non-exact Fast Path on edited /s dialogue line
        const string slashV1 =
            """
            char mina = "Mina"
            storyline "edit_s" {
              mina "Old 1./s Old 2."
            }
            """;

        const string slashV2 =
            """
            char mina = "Mina"
            storyline "edit_s" {
              mina "New 1./s New 2."
            }
            """;

        var parsedSlashV1 = MuteParserAndLinter.ParseAndLint(slashV1, "scripts/edit_s.mscript");
        var parsedSlashV2 = MuteParserAndLinter.ParseAndLint(slashV2, "scripts/edit_s.mscript");

        var sp1 = new MuteLivePlayer { CharsPerSecond = 200.0 };
        sp1.StartFromBeginning(parsedSlashV1, entryStoryline: "edit_s");
        sp1.AdvanceOrSkip(); // settle at /s stop ("Old 1.")
        Assert.True(sp1.WaitingForInlineStopClick);
        var slashSave = sp1.CaptureSaveData("slash_edit");

        var sp2 = new MuteLivePlayer { CharsPerSecond = 200.0 };
        Assert.True(sp2.TryLoadSaveData(slashSave, parsedSlashV2, scriptIndex: null, out var slashRes));
        Assert.Equal(MuteSaveLoadMode.SnapshotFastPath, slashRes.Mode);
        Assert.True(sp2.WaitingForInlineStopClick);
        Assert.Equal("New 1.", sp2.CurrentStage.DialogueText);
        Assert.Equal("New 1. New 2.", sp2.FullBoxDialogueText);

        // Resume past /s -> full box, displayed dialogue, and logged History all match "New 1. New 2."!
        sp2.AdvanceOrSkip(); // resume
        sp2.AdvanceOrSkip(); // finish typing
        Assert.Equal("New 1. New 2.", sp2.FullBoxDialogueText);
        Assert.Equal("New 1. New 2.", sp2.CurrentStage.DialogueText);
        Assert.Single(sp2.History);
        Assert.Equal("New 1. New 2.", sp2.History[0].PlainText);

        // (b) Non-exact Fast Path on prompt when earlier storyline in same file gains new beats (shifting BeatIndex)
        const string promptV1 =
            """
            char mina = "Mina"
            storyline "prologue" {
              mina "Prologue line 1."
            }
            storyline "chapter1" {
              mina "Choose wisely."
              input_choice pick [
                "a": "Alpha"
                "b": "Beta"
              ]
              mina "Picked {pick}."
            }
            """;

        const string promptV2 =
            """
            char mina = "Mina"
            storyline "prologue" {
              mina "Inserted 1."
              mina "Inserted 2."
              mina "Prologue line 1."
            }
            storyline "chapter1" {
              mina "Choose wisely."
              input_choice pick [
                "a": "Alpha"
                "b": "Beta"
              ]
              mina "Picked {pick}."
            }
            """;

        var parsedPromptV1 = MuteParserAndLinter.ParseAndLint(promptV1, "scripts/prompt_shift.mscript");
        var parsedPromptV2 = MuteParserAndLinter.ParseAndLint(promptV2, "scripts/prompt_shift.mscript");

        var pp1 = new MuteLivePlayer { CharsPerSecond = 200.0 };
        pp1.StartFromBeginning(parsedPromptV1, entryStoryline: "chapter1");
        pp1.AdvanceOrSkip(); // complete "Choose wisely."
        pp1.AdvanceOrSkip(); // enter input_choice
        Assert.True(pp1.WaitingForChoiceInput);
        var promptSave = pp1.CaptureSaveData("prompt_shift");

        var pp2 = new MuteLivePlayer { CharsPerSecond = 200.0 };
        Assert.True(pp2.TryLoadSaveData(promptSave, parsedPromptV2, scriptIndex: null, out var promptRes));
        Assert.Equal(MuteSaveLoadMode.SnapshotFastPath, promptRes.Mode);
        Assert.True(pp2.WaitingForChoiceInput);
        Assert.Equal("Choose wisely.", pp2.CurrentStage.DialogueText);
        Assert.True(pp2.SubmitChoiceKey("b"));
        pp2.AdvanceOrSkip();
        Assert.Equal("Picked b.", pp2.CurrentStage.DialogueText);
    }

    [Fact]
    public void DiskToMpak_SaveSlotAndPersistentStore_RemainPortableAcrossProviders()
    {
        string tempDir = CreateTempDir("disk_mpak_save");
        string savesDir = Path.Combine(tempDir, "saves");
        string persistDir = Path.Combine(tempDir, "persist");
        string pakPath = Path.Combine(tempDir, "game.mpak");
        try
        {
            var proj = MuteProject.CreateNew(tempDir, "Portable Save Test");
            File.WriteAllText(
                Path.Combine(proj.ScriptsDirectory, "main.mscript"),
                """
                global char mina = "Mina"
                storyline "start" {
                  mina "Main beat 0."
                  jump "ch2"
                }
                """);
            File.WriteAllText(
                Path.Combine(proj.ScriptsDirectory, "chapter2.mscript"),
                """
                storyline "ch2" {
                  mina "Chapter 2 beat 0."
                  mina "Chapter 2 unseen beat 1."
                }
                """);
            proj.RefreshAssetRegistry();

            var diskIndex = MuteProjectScriptIndex.Build(proj);
            var diskMain = diskIndex.GetOrParseScript(Path.Combine(proj.ScriptsDirectory, "main.mscript"));
            var diskPersist = MutePersistentStore.LoadFromDirectory(persistDir);
            var saveStore = new MuteSaveStore(savesDir);

            // Play on disk up to Chapter 2 beat 0, then save + flush persistent.json
            var diskPlayer = new MuteLivePlayer
            {
                PersistentStore = diskPersist,
                CharsPerSecond = 200.0
            };
            diskPlayer.StartFromBeginning(diskMain, diskIndex, entryStoryline: "start");
            diskPlayer.AdvanceOrSkip(); // finish Main beat 0
            diskPlayer.AdvanceOrSkip(); // enter Chapter 2 beat 0
            diskPlayer.AdvanceOrSkip(); // finish Chapter 2 beat 0
            Assert.Equal("Chapter 2 beat 0.", diskPlayer.CurrentStage.DialogueText);

            saveStore.SaveSlot("1", diskPlayer.CaptureSaveData("1"));
            diskPersist.Save();

            // Pack project to .mpak v2 and reopen via MpakMuteAssetProvider
            MuteArchivePacker.PackProject(proj, pakPath);
            using var mpakProvider = MpakMuteAssetProvider.Open(pakPath, proj.Settings.ArchivePassphrase);
            var mpakProject = MuteProject.LoadFromAssetProvider(mpakProvider);
            var mpakIndex = MuteProjectScriptIndex.Build(mpakProject);
            Assert.True(mpakIndex.TryResolveScriptByRelativePath("scripts//main.mscript", out var mpakMain));

            var mpakPersist = MutePersistentStore.ForGame("portable_test", directoryOverride: persistDir);
            Assert.True(mpakPersist.IsBeatSeen("scripts//main.mscript", "start", 0));

            Assert.True(saveStore.TryLoadSlot("1", out var loadedSave, out var err));
            Assert.Null(err);

            // FastPath load inside .mpak provider
            var mpakPlayer = new MuteLivePlayer
            {
                PersistentStore = mpakPersist,
                SkipUnseenText = false,
                CharsPerSecond = 200.0
            };
            Assert.True(mpakPlayer.TryLoadSaveData(loadedSave, mpakMain, mpakIndex, out var loadRes));
            Assert.Equal(MuteSaveLoadMode.SnapshotFastPath, loadRes.Mode);
            Assert.Equal("ch2", mpakPlayer.CurrentStorylineName);
            Assert.Equal("Chapter 2 beat 0.", mpakPlayer.CurrentStage.DialogueText);

            // Restart from beginning inside .mpak with SkipUnseenText = false -> skips seen beats and halts on unseen beat 1!
            mpakPlayer.StartFromBeginning(mpakMain, mpakIndex, entryStoryline: "start");
            mpakPlayer.Update(2.0, isSkipping: true);
            Assert.Equal("ch2", mpakPlayer.CurrentStorylineName);
            Assert.Equal(1, mpakPlayer.CurrentBeatOrdinalInStoryline);
            Assert.Equal("Chapter 2 unseen beat 1.", mpakPlayer.FullBoxDialogueText);
            Assert.False(mpakPlayer.IsFinished);
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public void SimultaneousSkipAndAutoRead_HaltsOnUnseenBeatUntilSkipIsReleased()
    {
        string tempDir = CreateTempDir("skip_auto_unseen");
        try
        {
            const string scriptText =
                """
                char mina = "Mina"
                storyline "combo" {
                  mina "Seen beat."
                  mina "Unseen beat."
                  mina "Final beat."
                }
                """;

            var script = MuteParserAndLinter.ParseAndLint(scriptText, "scripts/combo.mscript");
            var store = MutePersistentStore.LoadFromDirectory(tempDir);
            store.MarkBeatSeen("scripts/combo.mscript", "combo", 0);

            var player = new MuteLivePlayer
            {
                PersistentStore = store,
                SkipUnseenText = false,
                AutoReadEnabled = true,
                AutoReadDelaySeconds = 0.5,
                CharsPerSecond = 200.0
            };
            player.StartFromBeginning(script, entryStoryline: "combo");

            // While isSkipping: true is held, skips seen beat 0, halts on unseen beat 1,
            // and Auto-Read MUST NOT advance past beat 1 while skip remains held!
            player.Update(5.0, isSkipping: true);
            Assert.Equal(1, player.CurrentBeatOrdinalInStoryline);
            Assert.Equal("Unseen beat.", player.FullBoxDialogueText);
            Assert.False(player.IsFinished);

            // Releasing skip (isSkipping: false) lets Auto-Read resume and advance cleanly past beat 1!
            player.Update(2.0, isSkipping: false);
            Assert.Equal(2, player.CurrentBeatOrdinalInStoryline);
            Assert.Equal("Final beat.", player.FullBoxDialogueText);
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }
}
