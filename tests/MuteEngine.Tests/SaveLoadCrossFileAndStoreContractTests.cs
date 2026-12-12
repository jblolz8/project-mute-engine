using System.Text;
using MuteEngine.Core.Persistence;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;

namespace MuteEngine.Tests;

public sealed class SaveLoadCrossFileAndStoreContractTests
{
    private const string TenA = "aaaaaaaaaa";
    private const string SixtyFourA = TenA + TenA + TenA + TenA + TenA + TenA + "aaaa";
    private const string SixtyFiveA = SixtyFourA + "a";
    private const string TenX = "xxxxxxxxxx";
    private const string SixtyFourX = TenX + TenX + TenX + TenX + TenX + TenX + "xxxx";
    private const string EightyX = TenX + TenX + TenX + TenX + TenX + TenX + TenX + TenX;

    [Fact]
    public void TryLoadSaveData_CrossFileScriptIndex_PreservesFastPathReplayAndSeenIsolation()
    {
        string tempDir = CreateTempDir();
        try
        {
            // Arrange
            var project = MuteProject.CreateNew(tempDir, "CrossFileContract");
            string mainPath = Path.Combine(project.ScriptsDirectory, "main.mscript");
            string chapter2Path = Path.Combine(project.ScriptsDirectory, "chapter2.mscript");

            string mainV1 = """
                global char mina = "Mina"
                global trust = 0

                storyline "part1" {
                  mina "Welcome."
                  input_choice stance [
                    "help": "Help Mina"
                    "ignore": "Ignore"
                  ]
                  if stance == "help" {
                    trust += 15
                  }
                  jump "part2"
                }
                """;

            string chapter2V1 = """
                storyline "part2" {
                  input_text callsign
                  mina "Trust {trust}, {callsign}."
                  mina "After checkpoint."
                }
                """;

            WriteUtf8NoBom(mainPath, mainV1);
            WriteUtf8NoBom(chapter2Path, chapter2V1);
            project.RefreshAssetRegistry();

            var indexV1 = MuteProjectScriptIndex.Build(project);
            var mainScriptV1 = indexV1.GetOrParseScript(mainPath);
            var chapter2ScriptV1 = indexV1.GetOrParseScript(chapter2Path);
            Assert.DoesNotContain(mainScriptV1.Diagnostics, static d => d.Severity == MuteDiagnosticSeverity.Error);
            Assert.DoesNotContain(chapter2ScriptV1.Diagnostics, static d => d.Severity == MuteDiagnosticSeverity.Error);

            var player = new MuteLivePlayer { CharsPerSecond = 10000.0 };
            player.StartFromBeginning(mainScriptV1, indexV1, entryStoryline: "part1");
            player.AdvanceOrSkip(); // Complete "Welcome."
            player.AdvanceOrSkip(); // Advance to input_choice stance

            Assert.True(player.WaitingForChoiceInput);
            Assert.Equal("stance", player.PendingChoiceVariable);
            Assert.True(player.SubmitChoiceKey("help"));

            Assert.True(player.WaitingForTextInput);
            Assert.Equal("callsign", player.PendingInputVariable);
            Assert.True(player.SubmitTextInput("Vega"));

            player.AdvanceOrSkip(); // Complete "Trust 15, Vega."
            Assert.Equal("Trust 15, Vega.", player.CurrentStage.DialogueText);

            MuteSaveSlotData saveData = player.CaptureSaveData("1");

            // Act 1: Entry-file-only patch should keep Snapshot Fast Path on untouched target chapter2.mscript
            string mainV2 = """
                global char mina = "Mina"
                global trust = 0

                storyline "part1" {
                  mina "Welcome."
                  mina "Patched intro beat 1."
                  mina "Patched intro beat 2."
                  input_choice stance [
                    "help": "Help Mina"
                    "ignore": "Ignore"
                  ]
                  if stance == "help" {
                    trust += 15
                  }
                  jump "part2"
                }
                """;

            WriteUtf8NoBom(mainPath, mainV2);
            project.RefreshAssetRegistry();
            var patchedIndex = MuteProjectScriptIndex.Build(project);
            var patchedMain = patchedIndex.GetOrParseScript(mainPath);

            var fastPlayer = new MuteLivePlayer { CharsPerSecond = 10000.0 };
            bool fastLoaded = fastPlayer.TryLoadSaveData(saveData, patchedMain, patchedIndex, out var fastRes);

            // Assert 1: Fast Path succeeds directly in chapter2.mscript
            Assert.True(fastLoaded);
            Assert.True(fastRes.Succeeded);
            Assert.Equal(MuteSaveLoadMode.SnapshotFastPath, fastRes.Mode);
            Assert.Equal("scripts/chapter2.mscript", fastPlayer.CurrentScriptRelativePath);
            Assert.Equal("part2", fastPlayer.CurrentStorylineName);
            Assert.Equal("Trust 15, Vega.", fastPlayer.CurrentStage.DialogueText);
            Assert.Equal(MuteValueKind.Number, fastPlayer.CurrentStage.Variables["trust"].Kind);
            Assert.Equal(15.0, fastPlayer.CurrentStage.Variables["trust"].NumberValue);
            Assert.Equal(MuteValueKind.String, fastPlayer.CurrentStage.Variables["callsign"].Kind);
            Assert.Equal("Vega", fastPlayer.CurrentStage.Variables["callsign"].StringValue);

            // Act 2: Target-file patch triggers DecisionJournalReplay with seen-beat & SFX isolation
            string chapter2V2 = """
                storyline "part2" {
                  *sfx.thunder*
                  mina "Patched unseen opener 1."
                  mina "Patched unseen opener 2."
                  input_text callsign
                  mina "Trust {trust}, {callsign}."
                  mina "After checkpoint."
                }
                """;

            WriteUtf8NoBom(chapter2Path, chapter2V2);
            project.RefreshAssetRegistry();
            var patchedIndex2 = MuteProjectScriptIndex.Build(project);
            var patchedMain2 = patchedIndex2.GetOrParseScript(mainPath);

            var persistentStore = MutePersistentStore.Load(directoryOverride: Path.Combine(tempDir, "persistent_data"));
            var replayPlayer = new MuteLivePlayer
            {
                CharsPerSecond = 10000.0,
                PersistentStore = persistentStore,
                SkipUnseenText = false
            };

            bool replayLoaded = replayPlayer.TryLoadSaveData(saveData, patchedMain2, patchedIndex2, out var replayRes);

            // Assert 2: DecisionJournalReplay lands cleanly at checkpoint without marking newly inserted beats seen or leaking SFX
            Assert.True(replayLoaded);
            Assert.True(replayRes.Succeeded);
            Assert.Equal(MuteSaveLoadMode.DecisionJournalReplay, replayRes.Mode);
            Assert.Equal("scripts/chapter2.mscript", replayPlayer.CurrentScriptRelativePath);
            Assert.Equal("part2", replayPlayer.CurrentStorylineName);
            Assert.Equal("Trust 15, Vega.", replayPlayer.CurrentStage.DialogueText);
            Assert.Equal(15.0, replayPlayer.CurrentStage.Variables["trust"].NumberValue);
            Assert.Equal("Vega", replayPlayer.CurrentStage.Variables["callsign"].StringValue);
            Assert.Null(replayPlayer.ConsumePendingSfx());

            Assert.False(persistentStore.IsBeatSeen("scripts/chapter2.mscript", "part2", 0));
            Assert.False(persistentStore.IsBeatSeen("scripts/chapter2.mscript", "part2", 1));
            Assert.True(persistentStore.IsBeatSeen("scripts/chapter2.mscript", "part2", replayPlayer.CurrentBeatOrdinalInStoryline));

            // Act 3: Fresh playthrough directly at "part2" cannot skip the newly inserted unseen opener
            var newGamePlayer = new MuteLivePlayer
            {
                CharsPerSecond = 10000.0,
                PersistentStore = persistentStore,
                SkipUnseenText = false
            };
            newGamePlayer.StartFromBeginning(patchedMain2, patchedIndex2, entryStoryline: "part2");
            newGamePlayer.Update(1.0, isSkipping: true);

            // Assert 3
            Assert.Equal(0, newGamePlayer.CurrentBeatOrdinalInStoryline);
            Assert.False(newGamePlayer.CanSkipCurrentBeat);
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public void SaveStore_ListSlotsOrderingFiltering_DeleteIdempotency_AndActiveChoiceRoundTrip()
    {
        string tempDir = CreateTempDir();
        try
        {
            // Arrange: missing saves directory stays uncreated on ListSlots
            string savesDir = Path.Combine(tempDir, "missing_saves");
            var store = new MuteSaveStore(savesDir);

            IReadOnlyList<MuteSaveSlotSummary> emptySlots = store.ListSlots();
            Assert.Empty(emptySlots);
            Assert.False(Directory.Exists(savesDir));

            string scriptText = """
                char mina = "Mina"

                storyline "branch" {
                  input_text hero
                  input_choice weapon [
                    "sword": "Take Sword"
                    "bow": "Take Bow"
                  ]
                  mina "{hero} equips {weapon}."
                }
                """;

            MuteParsedScript script = MuteParserAndLinter.ParseAndLint(scriptText, Path.Combine(tempDir, "branch.mscript"));
            Assert.DoesNotContain(script.Diagnostics, static d => d.Severity == MuteDiagnosticSeverity.Error);

            var player = new MuteLivePlayer { CharsPerSecond = 10000.0 };
            player.StartFromBeginning(script, entryStoryline: "branch");
            Assert.True(player.WaitingForTextInput);
            Assert.True(player.SubmitTextInput("Aria"));
            Assert.True(player.WaitingForChoiceInput);
            Assert.Equal("weapon", player.PendingChoiceVariable);

            var t1 = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc);
            DateTime t2 = t1.AddMinutes(5);
            string slot63 = new('a', 63);
            string slot64 = new('z', 64);

            store.SaveSlot("slot_b", player.CaptureSaveData("slot_b", t1));
            store.SaveSlot("slot_a", player.CaptureSaveData("slot_a", t1));
            store.SaveSlot(slot63, player.CaptureSaveData(slot63, t1));
            store.SaveSlot(MuteSaveStore.AutoSlotId, player.CaptureSaveData(MuteSaveStore.AutoSlotId, t2));
            store.SaveSlot(slot64, player.CaptureSaveData(slot64, t2));

            // Write invalid/corrupt files that ListSlots must ignore without creating .bak files
            WriteUtf8NoBom(Path.Combine(store.SavesDirectory, "bad.slot.json"), "{}");
            WriteUtf8NoBom(Path.Combine(store.SavesDirectory, "99.json"), "{ bad");
            WriteUtf8NoBom(Path.Combine(store.SavesDirectory, "future.json"), "{\"schemaVersion\":999,\"snapshot\":{\"stage\":{}}}");

            // Act: ListSlots
            IReadOnlyList<MuteSaveSlotSummary> summaries = store.ListSlots();

            // Assert: exact count, exact deterministic ordering, and no .bak side-effects
            Assert.Equal(5, summaries.Count);
            Assert.Equal(
                new[] { MuteSaveStore.AutoSlotId, slot64, slot63, "slot_a", "slot_b" },
                summaries.Select(static s => s.SlotId).ToArray());
            Assert.False(File.Exists(store.GetSlotBackupPath("99")));

            // Act: Load "slot_a" while stopped at active choice prompt and complete the branch
            Assert.True(store.TryLoadSlot("slot_a", out MuteSaveSlotData? loadedData, out string? loadError));
            Assert.Null(loadError);
            Assert.NotNull(loadedData);

            var loadedPlayer = new MuteLivePlayer { CharsPerSecond = 10000.0 };
            bool restored = loadedPlayer.TryLoadSaveData(loadedData, script, scriptIndex: null, out MuteSaveLoadResult loadResult);

            Assert.True(restored);
            Assert.True(loadResult.Succeeded);
            Assert.Equal(MuteSaveLoadMode.SnapshotFastPath, loadResult.Mode);
            Assert.True(loadedPlayer.WaitingForChoiceInput);
            Assert.Equal("weapon", loadedPlayer.PendingChoiceVariable);
            Assert.Equal(2, loadedPlayer.ActiveChoices.Count);
            Assert.Equal("sword", loadedPlayer.ActiveChoices[0].Key);
            Assert.Equal("bow", loadedPlayer.ActiveChoices[1].Key);
            Assert.Single(loadedPlayer.DecisionJournal);
            Assert.Equal(MuteDecisionPromptKind.TextInput, loadedPlayer.DecisionJournal[0].PromptKind);
            Assert.Equal("hero", loadedPlayer.DecisionJournal[0].TargetVariable);
            Assert.Equal("Aria", loadedPlayer.DecisionJournal[0].ValueOrKey);

            Assert.True(loadedPlayer.SubmitChoiceKey("bow"));
            loadedPlayer.AdvanceOrSkip();

            Assert.Equal("Aria equips bow.", loadedPlayer.CurrentStage.DialogueText);
            Assert.Equal(2, loadedPlayer.DecisionJournal.Count);
            Assert.Equal(MuteDecisionPromptKind.TextInput, loadedPlayer.DecisionJournal[0].PromptKind);
            Assert.Equal("hero", loadedPlayer.DecisionJournal[0].TargetVariable);
            Assert.Equal("Aria", loadedPlayer.DecisionJournal[0].ValueOrKey);
            Assert.Equal(MuteDecisionPromptKind.Choice, loadedPlayer.DecisionJournal[1].PromptKind);
            Assert.Equal("weapon", loadedPlayer.DecisionJournal[1].TargetVariable);
            Assert.Equal("bow", loadedPlayer.DecisionJournal[1].ValueOrKey);

            // Assert: DeleteSlot idempotency
            Assert.True(store.DeleteSlot(MuteSaveStore.AutoSlotId));
            Assert.False(store.DeleteSlot(MuteSaveStore.AutoSlotId));
            Assert.False(store.DeleteSlot("missing"));
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Theory]
    [InlineData(SixtyFourA, true, "", "COM1", "game_COM1")]
    [InlineData(SixtyFiveA, false, "   \n  ", "   ", "default_game")]
    [InlineData("nul", false, "null", "___---...", "default_game")]
    [InlineData("Lpt9", false, "{\"schemaVersion\":0,\"snapshot\":{\"stage\":{}}}", EightyX, SixtyFourX)]
    [InlineData("slot.1", false, "{\"schemaVersion\":2,\"snapshot\":{\"stage\":{}}}", "My:Weird/Game", "My_Weird_Game")]
    [InlineData("slot_0-Z", true, "{\"schemaVersion\":1,\"snapshot\":{\"stage\":null}}", "safe-id_1", "safe-id_1")]
    public void PersistenceStores_BoundarySlotIdsBeatKeysAndCorruptPayloads_EnforceLimitsAndRecover(
        string slotId,
        bool expectedSlotValid,
        string corruptSaveJson,
        string gameId,
        string expectedSafeGameId)
    {
        string tempDir = CreateTempDir();
        try
        {
            // Arrange
            Assert.Equal(expectedSlotValid, MuteSaveStore.IsValidSlotId(slotId));
            Assert.Equal(expectedSafeGameId, MutePersistentStore.SanitizeGameId(gameId));

            var store = new MuteSaveStore(Path.Combine(tempDir, "saves"));
            MuteSaveSlotData sampleSave = CreateSampleSaveData(tempDir);

            // Act & Assert: Slot ID enforcement and atomic round-trip
            if (!expectedSlotValid)
            {
                Assert.Throws<ArgumentException>(() => store.SaveSlot(slotId, sampleSave));
                Assert.False(store.TryLoadSlot(slotId, out MuteSaveSlotData? invalidLoaded, out string? invalidErr));
                Assert.Null(invalidLoaded);
                Assert.False(string.IsNullOrEmpty(invalidErr));
                Assert.False(store.DeleteSlot(slotId));
            }
            else
            {
                store.SaveSlot(slotId, sampleSave);
                Assert.True(store.SlotExists(slotId));
                Assert.True(store.TryLoadSlot(slotId, out MuteSaveSlotData? loaded, out string? err));
                Assert.Null(err);
                Assert.NotNull(loaded);
                Assert.Equal(slotId, loaded!.SlotId);
                Assert.Empty(Directory.GetFiles(store.SavesDirectory, "*.tmp", SearchOption.TopDirectoryOnly));
            }

            // Act & Assert: Corrupt save recovery writes exact backup bytes
            string probePath = store.GetSlotFilePath("corrupt_probe");
            Directory.CreateDirectory(store.SavesDirectory);
            WriteUtf8NoBom(probePath, corruptSaveJson);
            byte[] expectedCorruptBytes = File.ReadAllBytes(probePath);

            bool corruptLoaded = store.TryLoadSlot("corrupt_probe", out MuteSaveSlotData? corruptData, out string? corruptError);
            Assert.False(corruptLoaded);
            Assert.Null(corruptData);
            Assert.False(string.IsNullOrWhiteSpace(corruptError));
            Assert.True(File.Exists(store.GetSlotBackupPath("corrupt_probe")));
            Assert.Equal(expectedCorruptBytes, File.ReadAllBytes(store.GetSlotBackupPath("corrupt_probe")));
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public void PersistentStore_BeatKeyEscapingNegativeOrdinalsAndCorruptReload_BehaveSafely()
    {
        string tempDir = CreateTempDir();
        try
        {
            // Arrange
            var store = MutePersistentStore.Load(directoryOverride: Path.Combine(tempDir, "persistent"));

            // Act & Assert: Negative beat ordinals are rejected cleanly
            Assert.False(store.MarkBeatSeen("s.mscript", "intro", -1));
            Assert.False(store.IsBeatSeen("s.mscript", "intro", int.MinValue));
            Assert.Empty(store.SeenBeats);

            // Assert: Beat key delimiter escaping prevents ambiguity and normalizes relative script paths
            string keyA = MutePersistentStore.BuildBeatKey("a|b", "c", 0);
            string keyB = MutePersistentStore.BuildBeatKey("a", "b|c", 0);
            Assert.NotEqual(keyA, keyB);

            string normWinRel = MutePersistentStore.BuildBeatKey("./scripts\\a.mscript", "intro", 0);
            string normUnixRoot = MutePersistentStore.BuildBeatKey("/scripts/a.mscript", "intro", 0);
            Assert.Equal(normWinRel, normUnixRoot);

            // Assert: Empty/whitespace value keys rejected
            Assert.Throws<ArgumentException>(() => store.SetValue("", MuteValue.FromBool(true)));
            Assert.Throws<ArgumentException>(() => store.SetValue("   ", MuteValue.FromBool(true)));
            Assert.False(store.TryGetValue("", out _));
            Assert.False(store.RemoveValue(""));

            // Assert: NaN number sanitizes to 0.0 both in-memory and across Save/Reload
            store.SetValue("nan_val", MuteValue.FromNumber(double.NaN));
            Assert.True(store.TryGetValue("nan_val", out MuteValue nanInMem));
            Assert.Equal(MuteValueKind.Number, nanInMem.Kind);
            Assert.Equal(0.0, nanInMem.NumberValue);

            store.Save();
            store.Reload();
            Assert.Null(store.LastLoadError);
            Assert.True(store.TryGetValue("nan_val", out MuteValue nanAfterReload));
            Assert.Equal(MuteValueKind.Number, nanAfterReload.Kind);
            Assert.Equal(0.0, nanAfterReload.NumberValue);

            // Assert: Empty and whitespace-only persistent.json reload cleanly with no error
            foreach (string emptyContent in new[] { "", "   \r\n\t  " })
            {
                store.MarkBeatSeen("s.mscript", "intro", 0);
                store.SetValue("flag", MuteValue.FromBool(true));
                WriteUtf8NoBom(store.FilePath, emptyContent);

                store.Reload();
                Assert.Null(store.LastLoadError);
                Assert.False(File.Exists(store.BackupFilePath));
                Assert.Empty(store.SeenBeats);
                Assert.Empty(store.Values);
            }

            // Assert: Corrupt / unsupported schema payloads create .bak, set LastLoadError, and clear prior in-memory state
            string[] invalidPayloads =
            [
                "{ not valid json",
                "{\"schemaVersion\":0,\"seenBeats\":[],\"values\":{}}",
                "{\"schemaVersion\":2,\"seenBeats\":[],\"values\":{}}"
            ];

            foreach (string invalidJson in invalidPayloads)
            {
                if (File.Exists(store.BackupFilePath))
                    File.Delete(store.BackupFilePath);

                store.MarkBeatSeen("s.mscript", "intro", 0);
                store.SetValue("flag", MuteValue.FromBool(true));

                WriteUtf8NoBom(store.FilePath, invalidJson);
                byte[] expectedBytes = File.ReadAllBytes(store.FilePath);

                store.Reload();

                Assert.NotNull(store.LastLoadError);
                Assert.True(File.Exists(store.BackupFilePath));
                Assert.Equal(expectedBytes, File.ReadAllBytes(store.BackupFilePath));
                Assert.Empty(store.SeenBeats);
                Assert.Empty(store.Values);
            }
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public void PersistentStore_ShuffledInsertionOrderAndDoubleRoundTrip_ProducesByteIdenticalCanonicalJson()
    {
        string tempDir = CreateTempDir();
        try
        {
            // Arrange: 1,000 seen-beat tuples (50 normalized duplicate pairs -> 50 unique; 100 pipe-collision pairs -> 200 unique; 700 distinct -> 950 unique)
            var beatTuples = new List<(string ScriptPath, string Storyline, int Ordinal)>(1000);
            for (int i = 0; i < 50; i++)
            {
                beatTuples.Add(("scripts\\ch1\\a.mscript", "s1", i));
                beatTuples.Add(("./scripts/ch1/a.mscript", "s1", i));
            }
            for (int i = 0; i < 100; i++)
            {
                beatTuples.Add(("scripts/a|b.mscript", "c", i));
                beatTuples.Add(("scripts/a.mscript", "b|c", i));
            }
            for (int i = 0; i < 700; i++)
            {
                beatTuples.Add(("scripts/ch2/b.mscript", "s2", i));
            }
            Assert.Equal(1000, beatTuples.Count);

            var expectedValues = new List<(string Key, MuteValue Value)>(200)
            {
                ("val_000", MuteValue.FromString("42")),
                ("val_001", MuteValue.FromString("true")),
                ("val_002", MuteValue.FromNumber(42.0)),
                ("val_003", MuteValue.FromBool(true)),
                ("val_004", MuteValue.FromBool(false))
            };
            for (int i = 5; i < 200; i++)
            {
                string key = $"val_{i:D3}";
                MuteValue val = (i % 3) switch
                {
                    0 => MuteValue.FromNumber((i * 1.25) - 50.0),
                    1 => MuteValue.FromBool((i % 2) == 0),
                    _ => MuteValue.FromString($"str_{i}_42_true")
                };
                expectedValues.Add((key, val));
            }
            Assert.Equal(200, expectedValues.Count);

            var rng = new Random(42);
            var shuffledBeats = beatTuples.ToList();
            ShuffleInPlace(shuffledBeats, rng);
            var shuffledValues = expectedValues.ToList();
            ShuffleInPlace(shuffledValues, rng);

            string dirA = Path.Combine(tempDir, "store_a");
            string dirB = Path.Combine(tempDir, "store_b");
            var storeA = MutePersistentStore.Load(directoryOverride: dirA);
            var storeB = MutePersistentStore.Load(directoryOverride: dirB);

            // Act: Insert forward into storeA and shuffled into storeB, then save both
            foreach (var (scriptPath, storyline, ordinal) in beatTuples)
                storeA.MarkBeatSeen(scriptPath, storyline, ordinal);
            foreach (var (key, val) in expectedValues)
                storeA.SetValue(key, val);
            storeA.Save();

            foreach (var (scriptPath, storyline, ordinal) in shuffledBeats)
                storeB.MarkBeatSeen(scriptPath, storyline, ordinal);
            foreach (var (key, val) in shuffledValues)
                storeB.SetValue(key, val);
            storeB.Save();

            // Assert: Canonical JSON files are byte-identical regardless of insertion order
            byte[] bytesA = File.ReadAllBytes(storeA.FilePath);
            byte[] bytesB = File.ReadAllBytes(storeB.FilePath);
            Assert.Equal(bytesA, bytesB);

            // Act: Reload storeB from disk, verify exact state, then re-save and compare bytes
            var reloaded = MutePersistentStore.Load(directoryOverride: dirB);
            Assert.Null(reloaded.LastLoadError);
            Assert.Equal(950, reloaded.SeenBeats.Count);

            foreach (var (scriptPath, storyline, ordinal) in beatTuples)
                Assert.True(reloaded.IsBeatSeen(scriptPath, storyline, ordinal));

            Assert.Equal(200, reloaded.Values.Count);
            foreach (var (key, expectedVal) in expectedValues)
            {
                Assert.True(reloaded.TryGetValue(key, out MuteValue actualVal));
                Assert.Equal(expectedVal.Kind, actualVal.Kind);
                Assert.Equal(expectedVal, actualVal);
            }

            reloaded.Save();
            byte[] bytesReloadedSaved = File.ReadAllBytes(reloaded.FilePath);
            Assert.Equal(bytesA, bytesReloadedSaved);
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    private static MuteSaveSlotData CreateSampleSaveData(string tempDir)
    {
        const string scriptText = """
            char mina = "Mina"

            storyline "intro" {
              mina "Checkpoint line."
            }
            """;

        MuteParsedScript script = MuteParserAndLinter.ParseAndLint(scriptText, Path.Combine(tempDir, "sample.mscript"));
        var player = new MuteLivePlayer { CharsPerSecond = 10000.0 };
        player.StartFromBeginning(script, entryStoryline: "intro");
        player.AdvanceOrSkip();
        return player.CaptureSaveData("sample", new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));
    }

    private static void ShuffleInPlace<T>(List<T> list, Random rng)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    private static void WriteUtf8NoBom(string filePath, string content)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        File.WriteAllText(filePath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), "MuteEngineTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDir(string path)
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
