using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace MuteEngine.Tests;

public sealed class ArchiveProjectAndScriptIndexVfsTests
{
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly byte[] MagicV2 = "MPAK200\0"u8.ToArray();

    [Fact]
    public void MuteProject_LoadFromAssetProvider_StripsUtf8Bom_FallsBackEntryScript_AndPreservesConfigLintDiagnostics()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            // Arrange
            string projDir = Path.Combine(tempRoot, "bom_project");
            string mpakPath = Path.Combine(tempRoot, "bom_project.mpak");

            var diskProj = MuteProject.CreateNew(projDir, "BOM Archive");
            File.Delete(Path.Combine(projDir, "scripts", "main.mscript"));

            WriteUtf8WithBom(
                Path.Combine(projDir, "scripts", "act_one.mscript"),
                """
                char mina = "Mina"
                storyline "start" {
                  mina "Hello from BOM script!"
                }
                """);

            WriteUtf8WithBom(
                Path.Combine(projDir, MuteProject.ProjectFileName),
                """
                {
                  "title": "BOM Archive",
                  "author": "Test Studio",
                  "baseWidth": 1280,
                  "baseHeight": 720,
                  "entryScript": "scripts/deleted_entry.mscript",
                  "entryStoryline": "missing_story",
                  "archivePassphrase": "bom-key"
                }
                """);

            Assert.True(diskProj.TryReloadMetadataFromJson(File.ReadAllText(diskProj.ProjectFilePath), out string? reloadErr));
            Assert.Null(reloadErr);
            Assert.Equal("bom-key", diskProj.Settings.ArchivePassphrase);
            diskProj.RefreshAssetRegistry();

            MuteArchivePacker.PackProject(diskProj, mpakPath);
            Directory.Delete(projDir, recursive: true);

            // Act
            using var provider = MpakMuteAssetProvider.Open(mpakPath, "bom-key");
            var mpakProject = MuteProject.LoadFromAssetProvider(provider);
            var index = MuteProjectScriptIndex.Build(mpakProject);
            var diags = index.LintEntireProject();

            // Assert
            Assert.Equal(Utf8Bom, provider.ReadAllBytes(MuteProject.ProjectFileName)[..3]);
            Assert.Equal(Utf8Bom, provider.ReadAllBytes("scripts/act_one.mscript")[..3]);
            Assert.True(mpakProject.IsArchiveBacked);
            Assert.Null(mpakProject.LastLoadError);
            Assert.Equal("BOM Archive", mpakProject.Settings.Title);
            Assert.Equal("scripts/act_one.mscript", mpakProject.Settings.EntryScript);
            Assert.True(index.Storylines.ContainsKey("start"));
            Assert.Empty(index.GetOrParseScript(mpakProject.ResolveAssetPath("scripts/act_one.mscript")).Diagnostics);
            Assert.DoesNotContain(diags, d => d.Code == "CFG001");
            Assert.Contains(diags, d => d.Code == "CFG009");
            Assert.Contains(diags, d => d.Code == "CFG011");
        }
        finally
        {
            SafeDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public void MuteProject_LoadFromAssetProvider_CorruptJsonMuteIgnoreFallback_EmptyArchive_AndOutOfArchiveOpenDocs()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            // Arrange - Part A: Empty 0-entry v2 .mpak archive
            string emptyMpakPath = Path.Combine(tempRoot, "empty.mpak");
            WriteSyntheticMpakV2(emptyMpakPath, "empty-key", []);

            // Act & Assert - Part A
            using (var emptyProvider = MpakMuteAssetProvider.Open(emptyMpakPath, "empty-key"))
            {
                var emptyProj = MuteProject.LoadFromAssetProvider(emptyProvider);
                Assert.True(emptyProj.IsArchiveBacked);
                Assert.Empty(emptyProj.Entries);
                Assert.Empty(MuteProjectScriptIndex.Build(emptyProj).LintEntireProject());
            }

            // Arrange - Part B: Malformed project.mute.json + .muteignore + fallback + out-of-archive open doc
            string brokenMpakPath = Path.Combine(tempRoot, "corrupt_fallback.mpak");
            WriteSyntheticMpakV2(
                brokenMpakPath,
                "fallback-key",
                [
                    (MuteProject.ProjectFileName, Encoding.UTF8.GetBytes("{ broken")),
                    (MuteProject.MuteIgnoreFileName, Encoding.UTF8.GetBytes("scripts/a_ignored.mscript\n")),
                    ("scripts/a_ignored.mscript", Encoding.UTF8.GetBytes("storyline \"ignored_story\" {\n  \"Ignored\"\n}\n")),
                    ("scripts/z_fallback.mscript", Encoding.UTF8.GetBytes("storyline \"ok\" {\n  \"Valid fallback\"\n}\n"))
                ]);

            // Act - Part B
            using var provider = MpakMuteAssetProvider.Open(brokenMpakPath, "fallback-key");
            var mpakProject = MuteProject.LoadFromAssetProvider(provider);
            var openDocs = new Dictionary<string, IReadOnlyList<string>>
            {
                ["../outside.mscript"] = new[] { "\"bad\"" }
            };
            var index = MuteProjectScriptIndex.Build(mpakProject, openDocumentLines: openDocs);
            var diags = index.LintEntireProject();

            // Assert - Part B
            Assert.NotNull(mpakProject.LastLoadError);
            Assert.Equal("scripts/z_fallback.mscript", mpakProject.Settings.EntryScript);
            Assert.Equal(new[] { "mpak://scripts/z_fallback.mscript" }, index.ScriptFullPaths);
            Assert.False(index.Storylines.ContainsKey("ignored_story"));
            Assert.True(index.Storylines.ContainsKey("ok"));
            Assert.Contains(diags, d => d.Code == "CFG001");
        }
        finally
        {
            SafeDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public void MuteProjectScriptIndex_ArchiveIncrementalRebuild_InvalidatesOnSurfaceChange_Reverts_AndIsolatesFromDisk()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            // Step 1: Pack two-script project, delete source disk folder, verify RefreshAssetRegistry increments version
            string projDir = Path.Combine(tempRoot, "two_script_src");
            string mpakPath = Path.Combine(tempRoot, "two_script.mpak");

            var diskSetup = MuteProject.CreateNew(projDir, "Incremental Archive");
            File.Delete(Path.Combine(projDir, "scripts", "main.mscript"));

            File.WriteAllText(
                Path.Combine(projDir, "scripts", "intro.mscript"),
                """
                global char mina = "Mina"
                global score = 10
                storyline "opening" {
                  mina "Hi"
                  jump "chapter_two"
                }
                """);

            File.WriteAllText(
                Path.Combine(projDir, "scripts", "chapter2.mscript"),
                """
                storyline "chapter_two" {
                  mina "Score {score}"
                }
                """);

            diskSetup.Settings.EntryScript = "scripts/intro.mscript";
            diskSetup.Settings.EntryStoryline = "opening";
            diskSetup.SaveProjectMetadata();

            string passphrase = diskSetup.Settings.ArchivePassphrase;
            MuteArchivePacker.PackProject(diskSetup, mpakPath);
            Directory.Delete(projDir, recursive: true);

            using var provider = MpakMuteAssetProvider.Open(mpakPath, passphrase);
            var mpakProject = MuteProject.LoadFromAssetProvider(provider);

            int versionBefore = mpakProject.AssetRegistryVersion;
            int entriesBefore = mpakProject.Entries.Count;
            int resolvedBefore = mpakProject.ResolvedAssetPaths.Count;

            mpakProject.RefreshAssetRegistry();
            Assert.Equal(versionBefore + 1, mpakProject.AssetRegistryVersion);
            Assert.Equal(entriesBefore, mpakProject.Entries.Count);
            Assert.Equal(resolvedBefore, mpakProject.ResolvedAssetPaths.Count);

            // Step 2: Initial clean build
            var index1 = MuteProjectScriptIndex.Build(mpakProject);
            var diags1 = index1.LintEntireProject();
            Assert.Empty(diags1);
            Assert.True(index1.Storylines.ContainsKey("opening"));
            Assert.True(index1.Storylines.ContainsKey("chapter_two"));

            // Step 3: Override chapter2.mscript to drop "chapter_two" and verify closed-script cache invalidation
            var openDocs = new Dictionary<string, IReadOnlyList<string>>
            {
                ["mpak://scripts/chapter2.mscript"] = new[] { "// empty" }
            };
            var index2 = MuteProjectScriptIndex.Build(mpakProject, openDocs, previousIndex: index1);
            var diags2 = index2.LintEntireProject();
            Assert.False(index2.Storylines.ContainsKey("chapter_two"));
            Assert.Contains(diags2, d => d.Code == "MUTE082" && d.FilePath == "mpak://scripts/intro.mscript");

            // Step 4: Revert openDocumentLines and play across opening -> chapter_two
            var index3 = MuteProjectScriptIndex.Build(mpakProject, openDocumentLines: null, previousIndex: index2);
            var diags3 = index3.LintEntireProject();
            Assert.Empty(diags3);
            Assert.True(index3.Storylines.ContainsKey("chapter_two"));

            var entryScript = index3.GetOrParseScript(mpakProject.ResolveAssetPath(mpakProject.Settings.EntryScript));
            var player = new MuteLivePlayer();
            player.StartFromBeginning(entryScript, index3, mpakProject.Settings.EntryStoryline);
            Assert.True(player.IsActive);
            Assert.False(player.IsFinished);
            Assert.Equal("Hi", player.FullBoxDialogueText);

            player.AdvanceOrSkip(); // finish typing "Hi"
            player.AdvanceOrSkip(); // jump to "chapter_two" and enter "Score 10"
            Assert.False(player.IsFinished);
            Assert.Equal("Score 10", player.FullBoxDialogueText);

            player.AdvanceOrSkip(); // finish typing "Score 10"
            player.AdvanceOrSkip(); // reach halt
            Assert.True(player.IsFinished);

            // Step 5: Isolate from a separate disk MuteProject when passed previousIndex: index3
            string diskProjDir = Path.Combine(tempRoot, "separate_disk_proj");
            var diskProject = MuteProject.CreateNew(diskProjDir, "Disk Isolation");
            File.Delete(Path.Combine(diskProjDir, "scripts", "main.mscript"));
            File.WriteAllText(
                Path.Combine(diskProjDir, "scripts", "intro.mscript"),
                """
                storyline "disk_only" {
                  "From disk!"
                }
                """);
            diskProject.Settings.EntryScript = "scripts/intro.mscript";
            diskProject.Settings.EntryStoryline = "disk_only";
            diskProject.SaveProjectMetadata();
            diskProject.RefreshAssetRegistry();

            var diskIndex = MuteProjectScriptIndex.Build(diskProject, previousIndex: index3);
            Assert.True(diskIndex.Storylines.ContainsKey("disk_only"));
            Assert.False(diskIndex.Storylines.ContainsKey("opening"));
            Assert.Empty(diskIndex.LintEntireProject());
        }
        finally
        {
            SafeDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public void MuteProject_AndScriptIndex_MpakOrderIndependence_MatchesDiskAt20ScriptScale()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            // Arrange: Build scaled 20-script project on disk with 24 media assets and .muteignore negations
            string diskDir = Path.Combine(tempRoot, "scale_disk");
            string canonicalMpakPath = Path.Combine(tempRoot, "canonical.mpak");
            string shuffledMpakPath = Path.Combine(tempRoot, "shuffled.mpak");

            var diskProj = MuteProject.CreateNew(diskDir, "Scale Order Parity");
            File.Delete(Path.Combine(diskDir, "scripts", "main.mscript"));

            File.WriteAllText(
                Path.Combine(diskDir, MuteProject.MuteIgnoreFileName),
                "scripts/scratch/**\n*.bak\n!scripts/scratch/kept.mscript\n");

            // 12 sprite PNGs (6 chars x 2 expressions)
            string[] chars = ["hero", "mina", "riku", "sora", "yuna", "kuro"];
            string[] expressions = ["neutral", "happy"];
            for (int c = 0; c < chars.Length; c++)
            {
                for (int e = 0; e < expressions.Length; e++)
                {
                    WriteTinyPng(
                        Path.Combine(diskProj.SpritesDirectory, chars[c], $"{expressions[e]}.png"),
                        (byte)(40 + c * 30),
                        (byte)(80 + e * 90),
                        200);
                }
            }

            // 6 bg PNGs
            for (int b = 0; b < 6; b++)
            {
                WriteTinyPng(
                    Path.Combine(diskProj.BackgroundsDirectory, $"bg{b}.png"),
                    (byte)(20 + b * 35),
                    120,
                    220);
            }

            // 6 small WAVs (3 bgm, 3 sfx)
            for (int a = 0; a < 3; a++)
            {
                WriteTinyWav(Path.Combine(diskProj.BgmDirectory, $"track{a}.wav"));
                WriteTinyWav(Path.Combine(diskProj.SfxDirectory, $"chime{a}.wav"));
            }

            // 20 cross-file chained .mscript scripts across scripts/act1/ (00..09) and scripts/act2/ (10..19)
            for (int i = 0; i < 20; i++)
            {
                string actFolder = i < 10 ? "act1" : "act2";
                string scriptPath = Path.Combine(diskProj.ScriptsDirectory, actFolder, $"s{i:D2}.mscript");
                Directory.CreateDirectory(Path.GetDirectoryName(scriptPath)!);

                var sb = new StringBuilder();
                if (i == 0)
                {
                    sb.AppendLine("global char hero = \"Hero\"");
                    sb.AppendLine("global total = 0");
                }

                sb.AppendLine($"storyline \"node_{i:D2}\" {{");
                if (i == 0)
                {
                    sb.AppendLine("  *bg.bg0 bgm.track0*");
                }
                sb.AppendLine("  total = total + 1");
                sb.AppendLine($"  hero \"Node {i:D2} total {{total}}\"");
                if (i < 19)
                {
                    sb.AppendLine($"  jump \"node_{i + 1:D2}\"");
                }
                sb.AppendLine("}");

                File.WriteAllText(scriptPath, sb.ToString());
            }

            // Ignored & negation-rescued files
            string scratchDir = Path.Combine(diskProj.ScriptsDirectory, "scratch");
            Directory.CreateDirectory(scratchDir);
            File.WriteAllText(
                Path.Combine(scratchDir, "drop.mscript"),
                "storyline \"dropped_only\" {\n  \"Should never load\"\n}\n");
            File.WriteAllText(
                Path.Combine(diskProj.ScriptsDirectory, "old.bak"),
                "backup text");
            File.WriteAllText(
                Path.Combine(scratchDir, "kept.mscript"),
                "storyline \"kept_note\" {\n  hero \"Kept script active\"\n}\n");

            diskProj.Settings.EntryScript = "scripts/act1/s00.mscript";
            diskProj.Settings.EntryStoryline = "node_00";
            diskProj.SaveProjectMetadata();
            diskProj.RefreshAssetRegistry();

            var diskIndex = MuteProjectScriptIndex.Build(diskProj);
            var diskSnapshot = CaptureSnapshot(diskProj, diskIndex);
            Assert.Equal(0, diskSnapshot.DiagnosticCount);
            Assert.Equal(21, diskSnapshot.OrderedStorylines.Length);
            Assert.Equal("bg0", diskSnapshot.FinalBackground);
            Assert.Equal("track0", diskSnapshot.FinalBgm);
            Assert.Equal(MuteValue.FromNumber(20), diskSnapshot.FinalTotal);
            Assert.Equal("Node 19 total 20", diskSnapshot.FinalDialogue);
            Assert.False(diskIndex.Storylines.ContainsKey("dropped_only"));

            // Pack canonical .mpak and create Fisher-Yates shuffled v2 .mpak with seed 2026
            string passphrase = diskProj.Settings.ArchivePassphrase;
            MuteArchivePacker.PackProject(diskProj, canonicalMpakPath);

            var unpacked = MuteArchivePacker.UnpackArchiveToMemory(canonicalMpakPath, passphrase);
            var shuffledEntries = unpacked
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => (RelativePath: kv.Key, RawBytes: kv.Value))
                .ToList();

            var rng = new Random(2026);
            for (int i = shuffledEntries.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (shuffledEntries[i], shuffledEntries[j]) = (shuffledEntries[j], shuffledEntries[i]);
            }

            WriteSyntheticMpakV2(shuffledMpakPath, passphrase, shuffledEntries);
            Directory.Delete(diskDir, recursive: true);

            // Act: Load both canonical and shuffled .mpak archives
            using var canonicalProvider = MpakMuteAssetProvider.Open(canonicalMpakPath, passphrase);
            using var shuffledProvider = MpakMuteAssetProvider.Open(shuffledMpakPath, passphrase);

            Assert.False(
                canonicalProvider.Reader.Entries.Select(e => e.RelativePath)
                    .SequenceEqual(shuffledProvider.Reader.Entries.Select(e => e.RelativePath)));

            var canonicalProject = MuteProject.LoadFromAssetProvider(canonicalProvider);
            var shuffledProject = MuteProject.LoadFromAssetProvider(shuffledProvider);

            var canonicalIndex = MuteProjectScriptIndex.Build(canonicalProject);
            var shuffledIndex = MuteProjectScriptIndex.Build(shuffledProject);

            var canonicalSnapshot = CaptureSnapshot(canonicalProject, canonicalIndex);
            var shuffledSnapshot = CaptureSnapshot(shuffledProject, shuffledIndex);

            // Assert exact parity across Disk, canonical.mpak, and shuffled.mpak
            AssertSnapshotsEqual(diskSnapshot, canonicalSnapshot);
            AssertSnapshotsEqual(diskSnapshot, shuffledSnapshot);

            // Incremental rebuild overriding one script's dialogue line while preserving all other 19 closed scripts
            var openOverride = new Dictionary<string, IReadOnlyList<string>>
            {
                ["scripts/act2/s15.mscript"] =
                [
                    "storyline \"node_15\" {",
                    "  total = total + 1",
                    "  hero \"Overridden node 15 line\"",
                    "  jump \"node_16\"",
                    "}"
                ]
            };

            var incrementalIndex = MuteProjectScriptIndex.Build(
                canonicalProject,
                openDocumentLines: openOverride,
                previousIndex: canonicalIndex);

            Assert.Empty(incrementalIndex.LintEntireProject());
            Assert.Equal(canonicalSnapshot.OrderedStorylines, GetOrderedStorylinePairs(incrementalIndex));
            Assert.Contains(
                incrementalIndex.GetOrParseScript(canonicalProject.ResolveAssetPath("scripts/act2/s15.mscript")).Beats,
                b => b.DialogueText == "Overridden node 15 line");

            var entryScript = incrementalIndex.GetOrParseScript(canonicalProject.ResolveAssetPath(canonicalProject.Settings.EntryScript));
            var player = new MuteLivePlayer();
            player.StartFromBeginning(entryScript, incrementalIndex, canonicalProject.Settings.EntryStoryline);

            bool sawOverriddenDialogue = false;
            int steps = 0;
            while (!player.IsFinished && steps < 200)
            {
                if (player.FullBoxDialogueText == "Overridden node 15 line")
                    sawOverriddenDialogue = true;
                player.AdvanceOrSkip();
                steps++;
            }

            Assert.True(player.IsFinished);
            Assert.True(sawOverriddenDialogue);
            Assert.Equal(MuteValue.FromNumber(20), player.CurrentStage.Variables["total"]);
            Assert.Equal("Node 19 total 20", player.FullBoxDialogueText);
        }
        finally
        {
            SafeDeleteDirectory(tempRoot);
        }
    }

    private sealed record ParitySnapshot(
        string[] BackgroundKeys,
        string[] BgmKeys,
        string[] SfxKeys,
        Dictionary<string, string[]> CharacterExpressions,
        string[] ResolvedAssetPathKeys,
        string[] GlobalCharacters,
        string[] GlobalVariables,
        (string Name, string RelativePath)[] OrderedStorylines,
        int DiagnosticCount,
        string? FinalBackground,
        string? FinalBgm,
        MuteValue FinalTotal,
        string FinalDialogue);

    private static ParitySnapshot CaptureSnapshot(MuteProject project, MuteProjectScriptIndex index)
    {
        var diags = index.LintEntireProject();
        var entryScript = index.GetOrParseScript(project.ResolveAssetPath(project.Settings.EntryScript));
        var player = new MuteLivePlayer();
        player.StartFromBeginning(entryScript, index, project.Settings.EntryStoryline);

        int steps = 0;
        while (!player.IsFinished && steps < 200)
        {
            player.AdvanceOrSkip();
            steps++;
        }

        Assert.True(player.IsFinished);

        var charExprs = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var kv in project.CharacterExpressions.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            charExprs[kv.Key] = kv.Value.OrderBy(e => e, StringComparer.Ordinal).ToArray();
        }

        return new ParitySnapshot(
            BackgroundKeys: project.BackgroundKeys.OrderBy(k => k, StringComparer.Ordinal).ToArray(),
            BgmKeys: project.BgmKeys.OrderBy(k => k, StringComparer.Ordinal).ToArray(),
            SfxKeys: project.SfxKeys.OrderBy(k => k, StringComparer.Ordinal).ToArray(),
            CharacterExpressions: charExprs,
            ResolvedAssetPathKeys: project.ResolvedAssetPaths.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray(),
            GlobalCharacters: index.GlobalCharacters.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray(),
            GlobalVariables: index.GlobalVariables.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray(),
            OrderedStorylines: GetOrderedStorylinePairs(index),
            DiagnosticCount: diags.Count,
            FinalBackground: player.CurrentStage.ActiveBackground,
            FinalBgm: player.CurrentStage.ActiveBgm,
            FinalTotal: player.CurrentStage.Variables["total"],
            FinalDialogue: player.FullBoxDialogueText);
    }

    private static (string Name, string RelativePath)[] GetOrderedStorylinePairs(MuteProjectScriptIndex index) =>
        index.OrderedStorylines.Select(s => (s.Name, s.RelativePath)).ToArray();

    private static void AssertSnapshotsEqual(ParitySnapshot expected, ParitySnapshot actual)
    {
        Assert.Equal(expected.BackgroundKeys, actual.BackgroundKeys);
        Assert.Equal(expected.BgmKeys, actual.BgmKeys);
        Assert.Equal(expected.SfxKeys, actual.SfxKeys);
        Assert.Equal(expected.CharacterExpressions.Keys.ToArray(), actual.CharacterExpressions.Keys.ToArray());
        foreach (var kv in expected.CharacterExpressions)
        {
            Assert.Equal(kv.Value, actual.CharacterExpressions[kv.Key]);
        }
        Assert.Equal(expected.ResolvedAssetPathKeys, actual.ResolvedAssetPathKeys);
        Assert.Equal(expected.GlobalCharacters, actual.GlobalCharacters);
        Assert.Equal(expected.GlobalVariables, actual.GlobalVariables);
        Assert.Equal(expected.OrderedStorylines, actual.OrderedStorylines);
        Assert.Equal(expected.DiagnosticCount, actual.DiagnosticCount);
        Assert.Equal(expected.FinalBackground, actual.FinalBackground);
        Assert.Equal(expected.FinalBgm, actual.FinalBgm);
        Assert.Equal(expected.FinalTotal, actual.FinalTotal);
        Assert.Equal(expected.FinalDialogue, actual.FinalDialogue);
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "mute_vfs_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void SafeDeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
            return;

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort cleanup of temp folder
        }
    }

    private static void WriteUtf8WithBom(string filePath, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        byte[] body = Encoding.UTF8.GetBytes(content);
        byte[] full = new byte[Utf8Bom.Length + body.Length];
        Utf8Bom.CopyTo(full, 0);
        body.CopyTo(full, Utf8Bom.Length);
        File.WriteAllBytes(filePath, full);
    }

    private static void WriteTinyPng(string filePath, byte r, byte g, byte b)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        using var image = new Image<Rgba32>(2, 2);
        image[0, 0] = new Rgba32(r, g, b, 255);
        image.Save(filePath, new PngEncoder());
    }

    private static void WriteTinyWav(string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        const int sampleCount = 4;
        const short channels = 1;
        const int sampleRate = 8000;
        const short bitsPerSample = 16;
        const int dataBytes = sampleCount * channels * (bitsPerSample / 8);

        byte[] wav = new byte[44 + dataBytes];
        "RIFF"u8.CopyTo(wav.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 36 + dataBytes);
        "WAVE"u8.CopyTo(wav.AsSpan(8, 4));
        "fmt "u8.CopyTo(wav.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22, 2), channels);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), sampleRate * channels * (bitsPerSample / 8));
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32, 2), (short)(channels * (bitsPerSample / 8)));
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34, 2), bitsPerSample);
        "data"u8.CopyTo(wav.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), dataBytes);
        File.WriteAllBytes(filePath, wav);
    }

    private static void WriteSyntheticMpakV2(
        string outputPath,
        string passphrase,
        IReadOnlyList<(string RelativePath, byte[] RawBytes)> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        byte[] passphraseKey = SHA256.HashData(Encoding.UTF8.GetBytes(passphrase));

        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);

        bw.Write(MagicV2);
        bw.Write(entries.Count);

        var prepared = new List<(string RelPath, byte[] Payload, int OrigLen)>(entries.Count);
        long indexTableBytes = 0;

        foreach (var (relPath, rawBytes) in entries)
        {
            string normalizedRel = NormalizeRelativePath(relPath);
            byte[] compressed;
            using (var ms = new MemoryStream())
            {
                using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                {
                    zlib.Write(rawBytes, 0, rawBytes.Length);
                }
                compressed = ms.ToArray();
            }

            ApplyKeystreamTransform(compressed, passphraseKey, normalizedRel);
            prepared.Add((normalizedRel, compressed, rawBytes.Length));

            int utf8Len = Encoding.UTF8.GetByteCount(normalizedRel);
            indexTableBytes += Get7BitEncodedIntByteCount(utf8Len) + utf8Len + sizeof(long) + sizeof(int) + sizeof(int);
        }

        long dataOffset = fs.Position + indexTableBytes;
        foreach (var item in prepared)
        {
            bw.Write(item.RelPath);
            bw.Write(dataOffset);
            bw.Write(item.Payload.Length);
            bw.Write(item.OrigLen);
            dataOffset += item.Payload.Length;
        }

        foreach (var item in prepared)
        {
            bw.Write(item.Payload);
        }
    }

    private static void ApplyKeystreamTransform(Span<byte> buffer, ReadOnlySpan<byte> masterKey, string normalizedRelativePath)
    {
        byte[] pathBytes = Encoding.UTF8.GetBytes(normalizedRelativePath.ToLowerInvariant());
        byte[] seed = new byte[masterKey.Length + pathBytes.Length];
        masterKey.CopyTo(seed);
        pathBytes.CopyTo(seed.AsSpan(masterKey.Length));

        byte[] streamKey = SHA256.HashData(seed);
        for (int i = 0; i < buffer.Length; i++)
        {
            byte k = unchecked((byte)(streamKey[i & 31] ^ (i * 37)));
            buffer[i] ^= k;
        }
    }

    private static int Get7BitEncodedIntByteCount(int value)
    {
        uint v = (uint)value;
        int count = 1;
        while (v >= 0x80u)
        {
            v >>= 7;
            count++;
        }
        return count;
    }

    private static string NormalizeRelativePath(string relativePath)
    {
        string normalized = relativePath.Trim().Replace('\\', '/');
        while (normalized.Contains("//", StringComparison.Ordinal))
            normalized = normalized.Replace("//", "/", StringComparison.Ordinal);
        return normalized.Trim('/');
    }
}
