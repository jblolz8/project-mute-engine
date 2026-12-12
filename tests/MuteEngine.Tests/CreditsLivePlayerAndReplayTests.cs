using System.Text;
using MuteEngine.Core.Persistence;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;

namespace MuteEngine.Tests;

public sealed class CreditsLivePlayerAndReplayTests
{
    private readonly record struct SoakTraceEntry(
        int RollbackHistoryCount,
        int CurrentBeatOrdinalInStoryline,
        int HistoryCount,
        int DecisionJournalCount,
        double StepNumberValue,
        string? PendingCreditsKey,
        bool WaitingForCredits,
        string FullBoxDialogueText);

    private sealed record SoakRunResult(
        bool IsFinished,
        bool CheckedMidRollback,
        bool CheckedLateRollOscillation,
        bool CheckedDrain128,
        MuteSaveSlotData SaveBefore129,
        MuteSaveSlotData SaveAfter129,
        (string Dialogue, int HistoryCount, double Step) Before129Expected,
        (string Dialogue, int HistoryCount, double Step) After129Expected,
        List<SoakTraceEntry> Trace);

    [Fact]
    public void CreditsStatement_PreservesCursorInspect_InvalidatesStructureHashOnEdit_AndBlocksSkipAcrossStorylineJumps()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "mute_credits_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var project = MuteProject.CreateNew(tempDir, "CreditsTestProject");

            string mainPath = Path.Combine(project.ScriptsDirectory, "main.mscript");
            string epiloguePath = Path.Combine(project.ScriptsDirectory, "epilogue.mscript");
            string endingAPath = Path.Combine(project.ScriptsDirectory, "ending_a.mcredits");
            string endingBPath = Path.Combine(project.ScriptsDirectory, "ending_b.mcredits");

            string mainText = """
                char mina = "Mina"
                route = "good"
                mina "Intro"
                if route == "good" {
                  jump "epilogue_flow"
                }
                """.Replace("\r\n", "\n", StringComparison.Ordinal);

            string epilogueText = """
                char mina = "Mina"
                storyline "epilogue_flow" {
                  *bg.sky*
                  credits "ending_a"
                  mina "Post-credits beat."
                }
                """.Replace("\r\n", "\n", StringComparison.Ordinal);

            File.WriteAllText(mainPath, mainText, Encoding.UTF8);
            File.WriteAllText(epiloguePath, epilogueText, Encoding.UTF8);
            File.WriteAllText(endingAPath, "# Ending A\nDirector: Mina\n", Encoding.UTF8);
            File.WriteAllText(endingBPath, "# Ending B\nDirector: Mute\n", Encoding.UTF8);

            project.RefreshAssetRegistry();
            var scriptIndex = MuteProjectScriptIndex.Build(project);

            MuteParsedScript mainParsed = scriptIndex.GetOrParseScript(mainPath);
            MuteParsedScript epilogueParsed = scriptIndex.GetOrParseScript(epiloguePath);
            Assert.DoesNotContain(mainParsed.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);
            Assert.DoesNotContain(epilogueParsed.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);

            string[] epilogueLines = epilogueText.Split('\n');
            int postCreditsLine = Array.FindIndex(
                epilogueLines,
                line => line.Contains("Post-credits beat.", StringComparison.Ordinal));
            Assert.True(postCreditsLine >= 0);

            // Inspect contract: credits statement must not clobber background or subsequent dialogue.
            MuteStageState inspectState = MuteStoryEvaluator.EvaluateAtCursor(
                epilogueParsed,
                postCreditsLine,
                0,
                scriptIndex);
            Assert.Equal("sky", inspectState.ActiveBackground);
            Assert.Equal("Post-credits beat.", inspectState.DialogueText);

            // Live skip-guard contract: fast-forward skip must halt on credits handoff across storyline jump.
            var player = new MuteLivePlayer { CharsPerSecond = 10_000.0 };
            player.StartFromBeginning(mainParsed, scriptIndex);
            player.Update(0.5);
            player.AdvanceOrSkip();

            Assert.True(player.WaitingForCredits);
            Assert.Equal("ending_a", player.PendingCreditsKey);

            for (int i = 0; i < 5; i++)
            {
                player.Update(0.5, isSkipping: true);
            }

            Assert.True(player.WaitingForCredits);
            Assert.Equal("ending_a", player.PendingCreditsKey);
            Assert.False(player.IsFinished);

            Assert.True(player.CompleteCredits());
            Assert.False(player.WaitingForCredits);
            Assert.Null(player.PendingCreditsKey);
            Assert.Contains("Post-credits beat.", player.FullBoxDialogueText);
            Assert.Equal("epilogue_flow", player.CurrentStorylineName);

            MuteSaveSlotData saveData = player.CaptureSaveData("post_cr");

            // Structure-hash coupling: changing only the credits key mutates storyline structure hash.
            Assert.True(MuteStoryEvaluator.TryResolveStorylineBeatPc(
                epilogueParsed,
                "epilogue_flow",
                0,
                out _,
                out _,
                out string hashBefore));

            string patchedEpilogueText = epilogueText.Replace(
                "credits \"ending_a\"",
                "credits \"ending_b\"",
                StringComparison.Ordinal);
            File.WriteAllText(epiloguePath, patchedEpilogueText, Encoding.UTF8);

            project.RefreshAssetRegistry();
            var patchedIndex = MuteProjectScriptIndex.Build(project);
            MuteParsedScript patchedEpilogueParsed = patchedIndex.GetOrParseScript(epiloguePath);

            Assert.True(MuteStoryEvaluator.TryResolveStorylineBeatPc(
                patchedEpilogueParsed,
                "epilogue_flow",
                0,
                out _,
                out _,
                out string hashAfter));
            Assert.NotEqual(hashBefore, hashAfter);

            var replayedPlayer = new MuteLivePlayer { CharsPerSecond = 10_000.0 };
            Assert.True(replayedPlayer.TryLoadSaveData(saveData, mainParsed, patchedIndex, out var loadRes));
            Assert.True(loadRes.Succeeded);
            Assert.Equal(MuteSaveLoadMode.DecisionJournalReplay, loadRes.Mode);
            Assert.Contains("Post-credits beat.", replayedPlayer.FullBoxDialogueText);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void MuteLivePlayer_BranchedChoiceRollbackAroundCredits_RestoresDecisionJournalAndReplays()
    {
        string scriptText = CreateBranchedCreditsScriptText();
        MuteParsedScript script = MuteParser.Parse(scriptText, "branched_credits.mscript");
        Assert.DoesNotContain(script.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);

        var player = new MuteLivePlayer { CharsPerSecond = 10_000.0 };
        player.StartFromBeginning(script);
        player.Update(0.5);
        player.AdvanceOrSkip();

        Assert.True(player.WaitingForChoiceInput);
        Assert.True(player.SubmitChoiceKey("a"));
        Assert.True(player.WaitingForCredits);
        Assert.Equal("credits_a", player.PendingCreditsKey);

        // Rolling back directly while WaitingForCredits must return cleanly to the choice prompt.
        Assert.True(player.TryRollback());
        Assert.True(player.WaitingForChoiceInput);
        Assert.False(player.WaitingForCredits);
        Assert.Null(player.PendingCreditsKey);
        Assert.Equal("act1", player.CurrentStorylineName);
        Assert.Empty(player.DecisionJournal);
        Assert.False(player.CanRollForward);

        // Re-branch onto route "b" and complete credits.
        Assert.True(player.SubmitChoiceKey("b"));
        Assert.True(player.WaitingForCredits);
        Assert.Equal("credits_b", player.PendingCreditsKey);

        Assert.True(player.CompleteCredits());
        Assert.False(player.WaitingForCredits);
        Assert.Null(player.PendingCreditsKey);
        Assert.Equal("ending_b", player.CurrentStorylineName);
        Assert.Equal("Epilogue B.", player.FullBoxDialogueText);
        Assert.Single(player.DecisionJournal);
        Assert.Equal("b", player.DecisionJournal[0].ValueOrKey);

        MuteSaveSlotData saveB = player.CaptureSaveData("branch_b");

        // 1) Patching only an earlier storyline ("act1") preserves per-storyline SnapshotFastPath on "ending_b".
        string act1PatchedText = scriptText.Replace(
            "storyline \"act1\" {",
            "storyline \"act1\" {\n  \"Patch prologue.\"",
            StringComparison.Ordinal);
        MuteParsedScript act1PatchedScript = MuteParser.Parse(act1PatchedText, "branched_credits.mscript");
        Assert.DoesNotContain(act1PatchedScript.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);

        var fastLoadedPlayer = new MuteLivePlayer { CharsPerSecond = 10_000.0 };
        Assert.True(fastLoadedPlayer.TryLoadSaveData(saveB, act1PatchedScript, scriptIndex: null, out var fastLoadRes));
        Assert.True(fastLoadRes.Succeeded);
        Assert.Equal(MuteSaveLoadMode.SnapshotFastPath, fastLoadRes.Mode);
        Assert.Equal("ending_b", fastLoadedPlayer.CurrentStorylineName);
        Assert.False(fastLoadedPlayer.WaitingForCredits);
        Assert.Equal("Epilogue B.", fastLoadedPlayer.FullBoxDialogueText);

        // 2) Patching "ending_b" (in addition to "act1") invalidates "ending_b"'s structure hash and triggers DecisionJournalReplay.
        string endingPatchedText = act1PatchedText.Replace(
            "credits \"credits_b\"",
            "credits \"credits_b_v2\"",
            StringComparison.Ordinal);
        MuteParsedScript endingPatchedScript = MuteParser.Parse(endingPatchedText, "branched_credits.mscript");
        Assert.DoesNotContain(endingPatchedScript.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);

        var loadedPlayer = new MuteLivePlayer { CharsPerSecond = 10_000.0 };
        Assert.True(loadedPlayer.TryLoadSaveData(saveB, endingPatchedScript, scriptIndex: null, out var loadRes));
        Assert.True(loadRes.Succeeded);
        Assert.Equal(MuteSaveLoadMode.DecisionJournalReplay, loadRes.Mode);
        Assert.Equal("ending_b", loadedPlayer.CurrentStorylineName);
        Assert.False(loadedPlayer.WaitingForCredits);
        Assert.Equal("Epilogue B.", loadedPlayer.FullBoxDialogueText);
    }

    [Fact]
    public void MuteLivePlayer_CrossStorylineJumpIntoCredits_UpdatesCurrentStorylineName()
    {
        string scriptText = CreateBranchedCreditsScriptText();
        MuteParsedScript script = MuteParser.Parse(scriptText, "branched_credits.mscript");
        Assert.DoesNotContain(script.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);

        var player = new MuteLivePlayer { CharsPerSecond = 10_000.0 };
        player.StartFromBeginning(script);
        player.Update(0.5);
        player.AdvanceOrSkip();

        Assert.True(player.WaitingForChoiceInput);
        Assert.True(player.SubmitChoiceKey("a"));

        Assert.True(player.WaitingForCredits);
        Assert.Equal("credits_a", player.PendingCreditsKey);
        Assert.Equal("ending_a", player.CurrentStorylineName);
    }

    [Fact]
    public void MuteLivePlayer_CreditsOpsAcrossRollbackDepth128AndReplayPatch_DeterministicSoak()
    {
        string v1Text = BuildCreditsSoakScript(includePatch: false);
        string v2Text = BuildCreditsSoakScript(includePatch: true);

        MuteParsedScript v1Script = MuteParser.Parse(v1Text, "credits_soak.mscript");
        MuteParsedScript v2Script = MuteParser.Parse(v2Text, "credits_soak.mscript");
        Assert.DoesNotContain(v1Script.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);
        Assert.DoesNotContain(v2Script.Diagnostics, d => d.Severity == MuteDiagnosticSeverity.Error);

        // Patch v2 preserves playable beat count while mutating CR: structure hash.
        Assert.True(MuteStoryEvaluator.TryResolveStorylineBeatPc(
            v1Script,
            "credits_soak",
            0,
            out _,
            out int v1BeatCount,
            out string v1Hash));
        Assert.True(MuteStoryEvaluator.TryResolveStorylineBeatPc(
            v2Script,
            "credits_soak",
            0,
            out _,
            out int v2BeatCount,
            out string v2Hash));
        Assert.Equal(v1BeatCount, v2BeatCount);
        Assert.NotEqual(v1Hash, v2Hash);

        SoakRunResult runA = RunSoakPlayback(v1Script, seed: 4242);
        SoakRunResult runB = RunSoakPlayback(v1Script, seed: 4242);

        Assert.True(runA.IsFinished);
        Assert.True(runB.IsFinished);
        Assert.True(runA.CheckedMidRollback);
        Assert.True(runA.CheckedLateRollOscillation);
        Assert.True(runA.CheckedDrain128);

        Assert.Equal(runA.Trace.Count, runB.Trace.Count);
        for (int i = 0; i < runA.Trace.Count; i++)
        {
            Assert.Equal(runA.Trace[i], runB.Trace[i]);
        }

        int ringCap = MuteLivePlayer.DefaultMaxRollbackDepth + 1;
        Assert.Contains(runA.Trace, t => t.RollbackHistoryCount == ringCap);
        Assert.All(runA.Trace, t => Assert.InRange(t.RollbackHistoryCount, 0, ringCap));

        // Load saves captured before and after beat 129 against patched v2 script via DecisionJournalReplay.
        var replayBefore = new MuteLivePlayer { CharsPerSecond = 10_000.0 };
        Assert.True(replayBefore.TryLoadSaveData(runA.SaveBefore129, v2Script, scriptIndex: null, out var resBefore));
        Assert.True(resBefore.Succeeded);
        Assert.Equal(MuteSaveLoadMode.DecisionJournalReplay, resBefore.Mode);
        Assert.Equal(runA.Before129Expected.Dialogue, replayBefore.CurrentStage.DialogueText);
        Assert.Equal(runA.Before129Expected.HistoryCount, replayBefore.History.Count);
        Assert.Equal(runA.Before129Expected.Step, replayBefore.CurrentStage.Variables["step"].NumberValue);

        var replayAfter = new MuteLivePlayer { CharsPerSecond = 10_000.0 };
        Assert.True(replayAfter.TryLoadSaveData(runA.SaveAfter129, v2Script, scriptIndex: null, out var resAfter));
        Assert.True(resAfter.Succeeded);
        Assert.Equal(MuteSaveLoadMode.DecisionJournalReplay, resAfter.Mode);
        Assert.Equal(runA.After129Expected.Dialogue, replayAfter.CurrentStage.DialogueText);
        Assert.Equal(runA.After129Expected.HistoryCount, replayAfter.History.Count);
        Assert.Equal(runA.After129Expected.Step, replayAfter.CurrentStage.Variables["step"].NumberValue);
    }

    private static SoakRunResult RunSoakPlayback(MuteParsedScript script, int seed)
    {
        var rng = new Random(seed);
        var player = new MuteLivePlayer { CharsPerSecond = 10_000.0 };
        var trace = new List<SoakTraceEntry>(512);

        void RecordTrace()
        {
            trace.Add(new SoakTraceEntry(
                player.RollbackHistoryCount,
                player.CurrentBeatOrdinalInStoryline,
                player.History.Count,
                player.DecisionJournal.Count,
                player.CurrentStage.Variables["step"].NumberValue,
                player.PendingCreditsKey,
                player.WaitingForCredits,
                player.FullBoxDialogueText));
        }

        player.StartFromBeginning(script);

        // Leading credits "intro_roll" before Beat 0: RollbackHistoryCount == 0 -> TryRollback returns false.
        Assert.True(player.WaitingForCredits);
        Assert.Equal("intro_roll", player.PendingCreditsKey);
        Assert.Equal(0, player.RollbackHistoryCount);
        Assert.False(player.CanRollback);
        Assert.False(player.TryRollback());
        RecordTrace();

        Assert.True(player.CompleteCredits());
        RecordTrace();

        bool checkedMidRollback = false;
        bool checkedLateRollOscillation = false;
        bool checkedDrain128 = false;
        MuteSaveSlotData? saveBefore129 = null;
        MuteSaveSlotData? saveAfter129 = null;
        (string Dialogue, int HistoryCount, double Step) before129Expected = default;
        (string Dialogue, int HistoryCount, double Step) after129Expected = default;

        int safety = 0;
        while (!player.IsFinished && safety++ < 4000)
        {
            if (player.WaitingForCredits)
            {
                string? creditsKey = player.PendingCreditsKey;

                if (creditsKey == "mid_a" && !checkedMidRollback)
                {
                    checkedMidRollback = true;
                    Assert.True(player.CompleteCredits());
                    RecordTrace();

                    Assert.True(player.WaitingForCredits);
                    Assert.Equal("mid_b", player.PendingCreditsKey);
                    Assert.True(player.CompleteCredits());
                    player.Update(0.5);
                    RecordTrace();

                    // Rolling back immediately after completing back-to-back mid_a/mid_b restores Beat 64 cleanly.
                    Assert.True(player.TryRollback());
                    Assert.False(player.WaitingForCredits);
                    Assert.Null(player.PendingCreditsKey);
                    Assert.Equal("Beat 64.", player.FullBoxDialogueText);
                    Assert.True(player.History.Count > 0);
                    Assert.Equal("Beat 64.", player.History[^1].PlainText);
                    RecordTrace();

                    Assert.True(player.TryRollForward());
                    Assert.Equal("Beat 65.", player.FullBoxDialogueText);
                    RecordTrace();
                    continue;
                }

                if (creditsKey == "late_roll" && !checkedLateRollOscillation)
                {
                    checkedLateRollOscillation = true;
                    Assert.True(player.TryRollback());
                    Assert.False(player.WaitingForCredits);
                    Assert.Equal("Beat 128.", player.FullBoxDialogueText);
                    RecordTrace();

                    player.Update(0.5);
                    player.AdvanceOrSkip();
                    Assert.True(player.WaitingForCredits);
                    Assert.Equal("late_roll", player.PendingCreditsKey);
                    RecordTrace();
                }

                Assert.True(player.CompleteCredits());
                RecordTrace();
                continue;
            }

            if (player.WaitingForChoiceInput)
            {
                string chosen = rng.Next(2) == 0 ? "fast" : "safe";
                Assert.True(player.SubmitChoiceKey(chosen));
                RecordTrace();
                continue;
            }

            player.Update(0.5);
            RecordTrace();

            if (saveBefore129 == null && string.Equals(player.FullBoxDialogueText, "Beat 127.", StringComparison.Ordinal))
            {
                saveBefore129 = player.CaptureSaveData("before_129");
                before129Expected = (
                    player.CurrentStage.DialogueText,
                    player.History.Count,
                    player.CurrentStage.Variables["step"].NumberValue);
            }

            if (saveAfter129 == null && string.Equals(player.FullBoxDialogueText, "Beat 136.", StringComparison.Ordinal))
            {
                saveAfter129 = player.CaptureSaveData("after_129");
                after129Expected = (
                    player.CurrentStage.DialogueText,
                    player.History.Count,
                    player.CurrentStage.Variables["step"].NumberValue);
            }

            if (!checkedDrain128 && string.Equals(player.FullBoxDialogueText, "Beat 136.", StringComparison.Ordinal))
            {
                checkedDrain128 = true;
                Assert.Equal(MuteLivePlayer.DefaultMaxRollbackDepth + 1, player.RollbackHistoryCount);

                for (int r = 0; r < MuteLivePlayer.DefaultMaxRollbackDepth; r++)
                {
                    Assert.True(player.TryRollback());
                    RecordTrace();
                }

                Assert.False(player.TryRollback());
                Assert.False(player.CanRollback);
                RecordTrace();

                for (int f = 0; f < MuteLivePlayer.DefaultMaxRollbackDepth; f++)
                {
                    Assert.True(player.TryRollForward());
                    RecordTrace();
                }

                Assert.Equal("Beat 136.", player.FullBoxDialogueText);
            }
            else if (player.CanRollback && rng.Next(5) == 0)
            {
                int backSteps = rng.Next(1, 4);
                int steppedBack = 0;
                for (int b = 0; b < backSteps && player.TryRollback(); b++)
                {
                    steppedBack++;
                    RecordTrace();
                }

                if (steppedBack > 0)
                {
                    int forwardSteps = rng.Next(1, steppedBack + 1);
                    for (int f = 0; f < forwardSteps; f++)
                    {
                        Assert.True(player.TryRollForward());
                        RecordTrace();
                    }
                }
            }

            if (!player.IsWaitingForInteractivePrompt && !player.IsFinished)
            {
                player.AdvanceOrSkip();
            }
        }

        Assert.NotNull(saveBefore129);
        Assert.NotNull(saveAfter129);

        return new SoakRunResult(
            player.IsFinished,
            checkedMidRollback,
            checkedLateRollOscillation,
            checkedDrain128,
            saveBefore129!,
            saveAfter129!,
            before129Expected,
            after129Expected,
            trace);
    }

    private static string CreateBranchedCreditsScriptText() =>
        """
        branch = ""
        storyline "act1" {
          "Beat 1."
          input_choice branch [
            "a": "Go A",
            "b": "Go B"
          ]
          if branch == "a" {
            jump "ending_a"
          } else {
            jump "ending_b"
          }
        }
        storyline "ending_a" {
          credits "credits_a"
          "Epilogue A."
        }
        storyline "ending_b" {
          credits "credits_b"
          "Epilogue B."
        }
        """.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string BuildCreditsSoakScript(bool includePatch)
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine("step = 0");
        sb.AppendLine("route = \"\"");
        sb.AppendLine("storyline \"credits_soak\" {");
        sb.AppendLine("  credits \"intro_roll\"");
        sb.AppendLine("  \"Beat 0.\"");
        sb.AppendLine("  input_choice route [");
        sb.AppendLine("    \"fast\": \"Fast\",");
        sb.AppendLine("    \"safe\": \"Safe\"");
        sb.AppendLine("  ]");
        sb.AppendLine("  while step < 3 {");
        sb.AppendLine("    step += 1");
        sb.AppendLine("    \"While step {step}.\"");
        sb.AppendLine("  }");

        for (int beat = 5; beat <= 139; beat++)
        {
            if (includePatch && beat == 10)
            {
                sb.AppendLine("  credits \"mid_patch\"");
            }

            sb.Append("  \"Beat ").Append(beat).AppendLine(".\"");

            if (beat == 64)
            {
                sb.AppendLine("  credits \"mid_a\"");
                sb.AppendLine(includePatch ? "  credits \"mid_b_v2\"" : "  credits \"mid_b\"");
            }
            else if (beat == 128)
            {
                sb.AppendLine("  credits \"late_roll\"");
            }
        }

        sb.AppendLine("  credits");
        sb.AppendLine("}");
        return sb.ToString();
    }
}
