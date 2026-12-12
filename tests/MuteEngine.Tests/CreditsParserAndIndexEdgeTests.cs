using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Studio.Editor;

namespace MuteEngine.Tests;

public sealed class CreditsParserAndIndexEdgeTests
{
    [Theory]
    [InlineData("", MuteCreditsDocument.DefaultScrollSpeedPxPerSec, 0, null, null, false, 1, null)]
    [InlineData("*speed.10*", MuteCreditsDocument.MinScrollSpeedPxPerSec, 0, null, null, false, 0, null)]
    [InlineData("*speed.400*", MuteCreditsDocument.MaxScrollSpeedPxPerSec, 0, null, null, false, 0, null)]
    [InlineData("*speed.9.99*", MuteCreditsDocument.MinScrollSpeedPxPerSec, 1, null, null, false, 0, "CRED004")]
    [InlineData("*speed.0*\n*speed.-25*\n*speed.NaN*\n*speed.Infinity* // trailing comment", MuteCreditsDocument.DefaultScrollSpeedPxPerSec, 4, null, null, false, 0, "CRED004")]
    [InlineData("*bg.sky bgm.theme*\n*bg.none bgm.stop*\n**\n*bg.*\n*.png*\n*bg.none* trailing", MuteCreditsDocument.DefaultScrollSpeedPxPerSec, 4, null, null, true, 0, "CRED001")]
    public void MuteCreditsParser_ScrollSpeedDirectiveAndMalformedBlockBoundaries_ClampResetAndDiagnoseDeterministically(
        string text,
        float expectedScrollSpeed,
        int expectedDiagnosticCount,
        string? expectedBackgroundKey,
        string? expectedBgmKey,
        bool expectedExplicitBgmStop,
        int expectedItemCount,
        string? expectedDiagnosticCode)
    {
        // Act
        var doc = MuteCreditsParser.Parse(text, "scripts/edge.mcredits", project: null);

        // Assert
        Assert.Equal(expectedScrollSpeed, doc.ScrollSpeedPxPerSec);
        Assert.Equal(expectedDiagnosticCount, doc.Diagnostics.Count);
        Assert.Equal(expectedBackgroundKey, doc.BackgroundKey);
        Assert.Equal(expectedBgmKey, doc.BgmKey);
        Assert.Equal(expectedExplicitBgmStop, doc.ExplicitBgmStop);
        Assert.Equal(expectedItemCount, doc.Items.Count);

        if (expectedDiagnosticCode != null)
        {
            Assert.All(doc.Diagnostics, diag => Assert.Equal(expectedDiagnosticCode, diag.Code));
        }

        if (text.Length == 0)
        {
            Assert.Equal(MuteCreditsItemKind.Spacer, doc.Items[0].Kind);
        }
    }

    [Fact]
    public void MuteCreditsParser_NullEmptyAndRoleColonBoundaries_AndWhitespaceScriptTargets_StaySafe()
    {
        // Arrange & Act: null and empty line lists
        var nullDoc = MuteCreditsParser.Parse((IReadOnlyList<string>)null!, "scripts/null.mcredits");
        var emptyDoc = MuteCreditsParser.Parse(Array.Empty<string>(), "scripts/empty.mcredits");

        // Assert: no throw, empty items & diagnostics
        Assert.Empty(nullDoc.Items);
        Assert.Empty(nullDoc.Diagnostics);
        Assert.Empty(emptyDoc.Items);
        Assert.Empty(emptyDoc.Diagnostics);

        // Arrange & Act: role-colon edge lines
        const string roleEdgeText = "Role:\n: Name\nEscaped\\: NotRole\nhttps://mute.example\n[color=#ff5577]Lead[/color]: [b]Ada[/b]";
        var roleDoc = MuteCreditsParser.Parse(roleEdgeText, "scripts/roles.mcredits");

        // Assert: first 4 are Text, 5th is RoleEntry with rich-text primary/secondary preserved
        Assert.Empty(roleDoc.Diagnostics);
        Assert.Equal(5, roleDoc.Items.Count);
        Assert.Equal(MuteCreditsItemKind.Text, roleDoc.Items[0].Kind);
        Assert.Equal(MuteCreditsItemKind.Text, roleDoc.Items[1].Kind);
        Assert.Equal(MuteCreditsItemKind.Text, roleDoc.Items[2].Kind);
        Assert.Equal(MuteCreditsItemKind.Text, roleDoc.Items[3].Kind);
        Assert.Equal(MuteCreditsItemKind.RoleEntry, roleDoc.Items[4].Kind);
        Assert.Equal("[color=#ff5577]Lead[/color]", roleDoc.Items[4].PrimaryText);
        Assert.Equal("[b]Ada[/b]", roleDoc.Items[4].SecondaryText);

        // Arrange & Act: .mscript credits target edge cases
        const string scriptText = """
            credits "   "
            credits "  ending  " // trailing
            credits // bare with comment
            """;
        var parsed = MuteParser.Parse(scriptText, "scripts/credits_targets.mscript");

        // Assert
        Assert.Contains(parsed.Diagnostics, d => d.Line == 0 && d.Severity == MuteDiagnosticSeverity.Error && d.Code == "MUTE092");
        Assert.DoesNotContain(parsed.Diagnostics, d => d.Line == 1);
        Assert.DoesNotContain(parsed.Diagnostics, d => d.Line == 2);

        var creditStatements = parsed.Statements.OfType<MuteCreditsStatement>().ToList();
        Assert.DoesNotContain(creditStatements, s => s.Line == 0);
        Assert.Equal(2, creditStatements.Count);

        Assert.Equal(1, creditStatements[0].Line);
        Assert.Equal("ending", creditStatements[0].TargetCredits);
        Assert.True(creditStatements[0].IsExplicitTarget);

        Assert.Equal(2, creditStatements[1].Line);
        Assert.Equal("credits", creditStatements[1].TargetCredits);
        Assert.False(creditStatements[1].IsExplicitTarget);
    }

    [Fact]
    public void CreditsFileOps_ScriptIndexIsolation_AndFormatterIdempotency_PreserveCreditsAndScriptContracts()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            // Arrange
            string projectDir = Path.Combine(tempRoot, "project");
            string externalDir = Path.Combine(tempRoot, "external");
            Directory.CreateDirectory(externalDir);

            var proj = MuteProject.CreateNew(projectDir, "CreditsFlowTest");
            string externalCreditsPath = Path.Combine(externalDir, "out_credits.mcredits");
            File.WriteAllText(externalCreditsPath, "*speed.60*\n\n# OUTRO\n\nWriter: Ada\n");

            // Act & Assert: copy external .mcredits into project
            string copiedPath = proj.CopyExternalFileIntoProject(externalCreditsPath, targetSubfolderRelative: null);
            Assert.Equal(
                Path.GetFullPath(Path.Combine(proj.ScriptsDirectory, "out_credits.mcredits")),
                Path.GetFullPath(copiedPath));
            Assert.True(File.Exists(copiedPath));
            Assert.Contains("out_credits", proj.CreditsKeys);

            // Act & Assert: create new .mcredits script
            var created = MuteProjectFileOperations.CreateNewScript(proj, "scripts", "Ending Roll.mcredits");
            Assert.Equal("scripts/ending_roll.mcredits", created.RelativePath);
            Assert.True(File.Exists(created.FullPath));
            Assert.Contains("ending_roll", proj.CreditsKeys);

            // Act & Assert: rename .mcredits entry while preserving extension
            bool renamed = MuteProjectFileOperations.TryRenameEntry(
                proj,
                created.RelativePath,
                "true_ending",
                out var moveRecord,
                out var err);
            Assert.True(renamed, err);
            Assert.Equal("scripts/true_ending.mcredits", moveRecord.NewRelativePath);
            Assert.True(File.Exists(moveRecord.NewFullPath));
            Assert.DoesNotContain("ending_roll", proj.CreditsKeys);
            Assert.Contains("true_ending", proj.CreditsKeys);

            // Act & Assert: script index excludes .mcredits from ScriptFullPaths and lints cleanly
            var index = MuteProjectScriptIndex.Build(proj);
            Assert.DoesNotContain(
                index.ScriptFullPaths,
                p => p.EndsWith(".mcredits", StringComparison.OrdinalIgnoreCase));

            var projectDiags = index.LintEntireProject();
            Assert.DoesNotContain(
                projectDiags,
                d => d.FilePath.EndsWith(".mcredits", StringComparison.OrdinalIgnoreCase));
            Assert.Empty(projectDiags);

            // Act & Assert: OpenScriptTab recognizes .mcredits and formats trailing whitespace only
            var tab = new OpenScriptTab
            {
                FileName = "true_ending.mcredits",
                FullPath = moveRecord.NewFullPath
            };
            tab.Lines.AddRange(new[] { "*bg.sky speed.75*   ", "# Heading   ", "Role: Name  " });

            Assert.Equal(MuteDocumentKind.MuteCredits, OpenScriptTab.ResolveDocumentKind(tab.FileName));
            Assert.Equal(MuteDocumentKind.MuteCredits, tab.DocumentKind);
            Assert.True(OpenScriptTab.IsEditableTextFile(tab.FileName));
            Assert.True(OpenScriptTab.IsEditableTextFile(moveRecord.NewFullPath));

            Assert.True(tab.FormatDocument());
            Assert.Equal(new[] { "*bg.sky speed.75*", "# Heading", "Role: Name" }, tab.Lines);
            Assert.False(tab.FormatDocument());

            // Act & Assert: MuteScriptFormatter idempotency and normalized credits statements
            const string rawScript = """
                credits_seen = false

                storyline "main" {
                route = "good"
                credits   "true_ending"   // comment
                switch route {
                case "good":   credits   "true_ending"
                default: credits
                }
                }
                """;

            string formattedOnce = MuteScriptFormatter.Format(rawScript);
            string formattedTwice = MuteScriptFormatter.Format(formattedOnce);

            Assert.Equal(formattedOnce, formattedTwice);
            Assert.Contains("credits_seen = false", formattedOnce, StringComparison.Ordinal);
            Assert.Contains("credits \"true_ending\"  // comment", formattedOnce, StringComparison.Ordinal);
            Assert.Contains("case \"good\": credits \"true_ending\"", formattedOnce, StringComparison.Ordinal);

            var parsedFormatted = MuteParser.Parse(formattedOnce, "main.mscript");
            Assert.Empty(parsedFormatted.Diagnostics);

            var creditsStatements = CollectCreditsStatements(parsedFormatted.Statements);
            Assert.Equal(3, creditsStatements.Count);
            Assert.Equal("true_ending", creditsStatements[0].TargetCredits);
            Assert.True(creditsStatements[0].IsExplicitTarget);
            Assert.Equal("true_ending", creditsStatements[1].TargetCredits);
            Assert.True(creditsStatements[1].IsExplicitTarget);
            Assert.Equal("credits", creditsStatements[2].TargetCredits);
            Assert.False(creditsStatements[2].IsExplicitTarget);
        }
        finally
        {
            DeleteDirectoryIfExists(tempRoot);
        }
    }

    [Fact]
    public void CreditsKeyword_UsedAsCharacterIdentifier_EmitsMUTE011AndIsNotHijacked()
    {
        // Arrange
        const string script = "char credits = \"Credits\"\ncredits \"Hello world\"";

        // Act
        var parsed = MuteParser.Parse(script, "scripts/collision.mscript");

        // Assert
        Assert.Contains(
            parsed.Diagnostics,
            d => d.Severity == MuteDiagnosticSeverity.Error && d.Code == "MUTE011");
        Assert.False(parsed.Characters.ContainsKey("credits"));
    }

    [Fact]
    public void UnclosedInputChoice_FollowedByCreditsStatement_AutoRecoversAndEmitsCreditsOp()
    {
        // Arrange
        const string script = """
            route = ""
            input_choice route [
              "a": "Option A"
            credits "ending"
            """;

        // Act
        var parsed = MuteParser.Parse(script, "scripts/unclosed_choice.mscript");

        // Assert
        Assert.Contains(
            parsed.Diagnostics,
            d => d.Severity == MuteDiagnosticSeverity.Error && d.Code == "MUTE088");

        var choiceStmt = Assert.Single(parsed.Statements.OfType<MuteInputChoiceStatement>());
        var option = Assert.Single(choiceStmt.Options);
        Assert.Equal("a", option.Key);
        Assert.Equal("Option A", option.LabelText);

        var creditsStmt = Assert.Single(parsed.Statements.OfType<MuteCreditsStatement>());
        Assert.Equal("ending", creditsStmt.TargetCredits);

        var creditsOp = Assert.Single(parsed.RuntimeOps.OfType<MuteCreditsRuntimeOp>());
        Assert.Equal("ending", creditsOp.TargetCredits);
    }

    [Fact]
    public void MuteProjectScriptIndex_IncrementalRebuild_InvalidatesCreditsDiagnosticsWhenCreditsFilesChange()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            // Step 1: Project with main.mscript referencing missing scripts/ending.mcredits
            var proj = MuteProject.CreateNew(tempRoot, "IncrementalCreditsInvalidation");
            string mainPath = Path.Combine(proj.ScriptsDirectory, "main.mscript");
            string endingPath = Path.Combine(proj.ScriptsDirectory, "ending.mcredits");

            File.WriteAllText(mainPath, "\"Fin\"\ncredits \"ending\"\n");
            proj.RefreshAssetRegistry();

            var index1 = MuteProjectScriptIndex.Build(proj);
            var diags1 = index1.LintEntireProject();
            Assert.Contains(diags1, d =>
                d.Severity == MuteDiagnosticSeverity.Warning &&
                d.Message.Contains("ending.mcredits", StringComparison.Ordinal));

            // Step 2: Create scripts/ending.mcredits on disk without touching main.mscript
            File.WriteAllText(endingPath, "*speed.60*\n# Ending\n");
            proj.RefreshAssetRegistry();

            var index2 = MuteProjectScriptIndex.Build(proj, previousIndex: index1);
            var diags2 = index2.LintEntireProject();
            Assert.Contains("ending", proj.CreditsKeys);
            Assert.DoesNotContain(diags2, d => d.Message.Contains("ending.mcredits", StringComparison.Ordinal));

            // Step 3: Unsaved openDocumentLines override on .mcredits reports CRED002
            var openDocumentLines = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
            {
                [endingPath] = ["*bg.missing_bg*", "# Unsaved"]
            };
            var index3 = MuteProjectScriptIndex.Build(proj, openDocumentLines: openDocumentLines, previousIndex: index2);
            var diags3 = index3.LintEntireProject();
            Assert.Contains(diags3, d => d.Code == "CRED002");

            // Step 4: Ignoring scripts/ending.mcredits clears CRED002 and restores missing ending.mcredits warning
            File.AppendAllText(proj.MuteIgnoreFilePath, "\nscripts/ending.mcredits\n");
            proj.RefreshAssetRegistry();

            var index4 = MuteProjectScriptIndex.Build(proj, openDocumentLines: null, previousIndex: index3);
            var diags4 = index4.LintEntireProject();
            Assert.DoesNotContain("ending", proj.CreditsKeys);
            Assert.DoesNotContain(diags4, d => d.Code == "CRED002");
            Assert.Contains(diags4, d =>
                d.Severity == MuteDiagnosticSeverity.Warning &&
                d.Message.Contains("ending.mcredits", StringComparison.Ordinal));
        }
        finally
        {
            DeleteDirectoryIfExists(tempRoot);
        }
    }

    private static List<MuteCreditsStatement> CollectCreditsStatements(IReadOnlyList<MuteStatement> statements)
    {
        var collected = new List<MuteCreditsStatement>();
        foreach (var stmt in statements)
        {
            switch (stmt)
            {
                case MuteCreditsStatement creditsStmt:
                    collected.Add(creditsStmt);
                    break;
                case MuteStorylineStatement storylineStmt:
                    collected.AddRange(CollectCreditsStatements(storylineStmt.Body));
                    break;
                case MuteIfChainStatement ifChain:
                    foreach (var branch in ifChain.Branches)
                        collected.AddRange(CollectCreditsStatements(branch.Body));
                    break;
                case MuteSwitchStatement switchStmt:
                    foreach (var branch in switchStmt.Cases)
                        collected.AddRange(CollectCreditsStatements(branch.Body));
                    break;
                case MuteWhileStatement whileStmt:
                    collected.AddRange(CollectCreditsStatements(whileStmt.Body));
                    break;
            }
        }
        return collected;
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"mute_credits_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteDirectoryIfExists(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
