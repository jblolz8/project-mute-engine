using System.Text;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Persistence;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Player;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MuteEngine.Tests;

public sealed class CreditsReleaseExporterHardeningTests
{
    public static IEnumerable<object?[]> SanitizeExecutableBaseNameCases()
    {
        yield return new object?[] { null, "MuteGame" };
        yield return new object?[] { "", "MuteGame" };
        yield return new object?[] { "   ", "MuteGame" };
        yield return new object?[] { "...", "MuteGame" };
        yield return new object?[] { ":::///\\\\", "MuteGame" };
        yield return new object?[] { "CON", "MuteGame" };
        yield return new object?[] { "com1", "MuteGame" };
        yield return new object?[] { "LPT9", "MuteGame" };
        yield return new object?[] { "NUL.", "MuteGame" };
        yield return new object?[] { "../../evil_game", "evil_game" };
        yield return new object?[] { new string('A', 63), new string('A', 63) };
        yield return new object?[] { new string('A', 64), new string('A', 64) };
        yield return new object?[] { new string('A', 100), new string('A', 64) };
        yield return new object?[] { new string('A', 62) + "..trailing", null };
    }

    [Theory]
    [MemberData(nameof(SanitizeExecutableBaseNameCases))]
    public void SanitizeExecutableBaseName_EnforcesLengthCap64ReservedNamesAndTraversalStripping(
        string? rawTitle,
        string? expectedExact)
    {
        // Act
        string actual = MuteReleaseExporter.SanitizeExecutableBaseName(rawTitle);

        // Assert
        Assert.False(string.IsNullOrWhiteSpace(actual));
        Assert.InRange(actual.Length, 1, 64);
        Assert.DoesNotContain("..", actual, StringComparison.Ordinal);
        Assert.DoesNotContain("/", actual, StringComparison.Ordinal);
        Assert.DoesNotContain("\\", actual, StringComparison.Ordinal);
        Assert.False(actual.EndsWith('.'));

        if (expectedExact is not null)
        {
            Assert.Equal(expectedExact, actual);
        }
        else
        {
            Assert.StartsWith(new string('A', 62), actual, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ExportReleaseBundle_RejectsInvalidAndOverlappingPaths_AndDepth7TemplateLookupBoundary()
    {
        string tempRoot = CreateTempDir();
        try
        {
            // Arrange
            string projDir = Path.Combine(tempRoot, "disk_project");
            var proj = MuteProject.CreateNew(projDir, "PathGuardGame");

            string templateDir = Path.Combine(tempRoot, "player_template");
            CreateFakePlayerTemplate(templateDir, includeClutter: false);

            string mpakPath = Path.Combine(tempRoot, "packed.mpak");
            int packedCount = MuteArchivePacker.PackProject(proj, mpakPath);
            Assert.True(packedCount > 0);

            using var mpakProvider = MpakMuteAssetProvider.Open(mpakPath, proj.Settings.ArchivePassphrase);
            var archiveBackedProject = MuteProject.LoadFromAssetProvider(mpakProvider);
            Assert.True(archiveBackedProject.IsArchiveBacked);

            var invalidTargets = new (MuteProject Project, string OutputDirectory)[]
            {
                (proj, "   "),
                (proj, proj.RootDirectory),
                (proj, Directory.GetParent(proj.RootDirectory)!.FullName),
                (proj, templateDir),
                (proj, Path.Combine(templateDir, "nested")),
                (archiveBackedProject, Path.Combine(tempRoot, "archive_export_out"))
            };

            // Act & Assert: Invalid / overlapping targets fail cleanly without side effects
            foreach (var (targetProject, outputDirectory) in invalidTargets)
            {
                MuteReleaseExportResult res = MuteReleaseExporter.ExportReleaseBundle(
                    targetProject,
                    new MuteReleaseExportOptions
                    {
                        OutputDirectory = outputDirectory,
                        PlayerTemplateDirectory = templateDir,
                        CleanOutputDirectory = true
                    });

                Assert.False(res.Succeeded);
                Assert.False(string.IsNullOrWhiteSpace(res.ErrorMessage));
            }

            Assert.True(File.Exists(proj.ProjectFilePath));
            Assert.True(File.Exists(Path.Combine(proj.ScriptsDirectory, "main.mscript")));
            Assert.True(File.Exists(Path.Combine(templateDir, MuteReleaseExporter.PlayerTemplateExeName)));
            Assert.True(File.Exists(Path.Combine(templateDir, "MuteEngine.Player.dll")));

            // Arrange: Depth-7 template parent-walk boundary
            string syntheticRepo = Path.Combine(tempRoot, "repo");
            string syntheticNet10 = Path.Combine(syntheticRepo, "src", "MuteEngine.Player", "bin", "Release", "net10.0");
            Directory.CreateDirectory(syntheticNet10);
            File.WriteAllBytes(Path.Combine(syntheticNet10, MuteReleaseExporter.PlayerTemplateExeName), new byte[] { 0x4D, 0x5A });

            string depth6Dir = Path.Combine(syntheticRepo, "d1", "d2", "d3", "d4", "d5", "d6");
            string depth7Dir = Path.Combine(depth6Dir, "d7");
            Directory.CreateDirectory(depth7Dir);

            // Act & Assert: depth 6 reaches repo (depth < 7 checks depth 0..6), depth 7 stops short
            string? foundAtDepth6 = MuteReleaseExporter.TryFindDefaultPlayerTemplateDirectory(depth6Dir);
            Assert.NotNull(foundAtDepth6);
            Assert.Equal(Path.GetFullPath(syntheticNet10), Path.GetFullPath(foundAtDepth6));

            string? foundAtDepth7 = MuteReleaseExporter.TryFindDefaultPlayerTemplateDirectory(depth7Dir);
            Assert.Null(foundAtDepth7);
        }
        finally
        {
            DeleteDirectoryIfExists(tempRoot);
        }
    }

    [Fact]
    public void ExportReleaseBundle_MultiCycleCleanReExportInsideBuildDir_PreservesSavesPreventsRecursionAndRoundTripsManifest()
    {
        string tempRoot = CreateTempDir();
        try
        {
            // Arrange: Disk project with deleted .muteignore so only excludeDirectory prevents recursion
            string projDir = Path.Combine(tempRoot, "solaris_project");
            var proj = MuteProject.CreateNew(projDir, "Solaris");
            if (File.Exists(proj.MuteIgnoreFilePath))
                File.Delete(proj.MuteIgnoreFilePath);

            // 25 .mcredits across nested scripts/ subfolders
            for (int i = 0; i < 25; i++)
            {
                string credDir = Path.Combine(proj.ScriptsDirectory, "credits", $"tier_{i % 5}", $"group_{i % 3}");
                Directory.CreateDirectory(credDir);
                File.WriteAllText(
                    Path.Combine(credDir, $"credits_{i:D2}.mcredits"),
                    $"*speed.60*\n\n# CREDITS {i:D2}\n\nRole: Contributor {i:D2}\n");
            }

            // 25 .mscript files (main.mscript + 24 scene scripts)
            File.WriteAllText(
                Path.Combine(proj.ScriptsDirectory, "main.mscript"),
                "// main.mscript\nchar mina = \"Mina\"\nmina \"Solaris entry.\"\n");
            for (int i = 1; i < 25; i++)
            {
                string scriptDir = Path.Combine(proj.ScriptsDirectory, "scenes", $"chapter_{i % 4}");
                Directory.CreateDirectory(scriptDir);
                File.WriteAllText(
                    Path.Combine(scriptDir, $"scene_{i:D2}.mscript"),
                    $"// scene_{i:D2}\n\"Beat {i:D2}.\"\n");
            }

            // 15 small 4x4 .png backgrounds
            byte[] pngBytes = Create4x4PngBytes();
            for (int i = 0; i < 15; i++)
            {
                File.WriteAllBytes(Path.Combine(proj.BackgroundsDirectory, $"bg_{i:D2}.png"), pngBytes);
            }

            // 15 tiny silent .wav BGM tracks
            byte[] wavBytes = CreateSilentWavBytes();
            for (int i = 0; i < 15; i++)
            {
                File.WriteAllBytes(Path.Combine(proj.BgmDirectory, $"bgm_{i:D2}.wav"), wavBytes);
            }

            proj.RefreshAssetRegistry();
            Assert.Equal(25, proj.CreditsKeys.Count);

            string templateDir = Path.Combine(tempRoot, "player_template");
            CreateFakePlayerTemplate(templateDir, includeClutter: true);

            string testReleaseDir = MuteReleaseExporter.GetTestPackedBuildDirectory(proj);
            Assert.Equal(
                Path.GetFullPath(Path.Combine(proj.RootDirectory, "build", "_test_release")),
                Path.GetFullPath(testReleaseDir));

            // Act: Run 5 consecutive clean re-exports inside <project>/build/_test_release
            var results = new MuteReleaseExportResult[5];
            for (int cycle = 0; cycle < 5; cycle++)
            {
                if (cycle == 2)
                {
                    proj.Settings.Title = "Solaris Redux";
                    proj.SaveProjectMetadata();
                }

                results[cycle] = MuteReleaseExporter.ExportReleaseBundle(
                    proj,
                    new MuteReleaseExportOptions
                    {
                        OutputDirectory = testReleaseDir,
                        PlayerTemplateDirectory = templateDir,
                        PortableSaves = true,
                        StartFullscreen = true,
                        CleanOutputDirectory = true
                    });

                Assert.True(results[cycle].Succeeded, $"Export cycle {cycle} failed: {results[cycle].ErrorMessage}");
                Assert.Equal(3, results[cycle].CopiedRuntimeFileCount);

                if (cycle == 0)
                {
                    string savesDir = Path.Combine(testReleaseDir, "saves");
                    Directory.CreateDirectory(savesDir);
                    File.WriteAllText(Path.Combine(savesDir, "slot_1.json"), "{\"saved\":true}");
                    File.WriteAllBytes(Path.Combine(testReleaseDir, "OldTitle.exe"), new byte[] { 0x01 });

                    string staleSubDir = Path.Combine(testReleaseDir, "stale_sub");
                    Directory.CreateDirectory(staleSubDir);
                    File.WriteAllBytes(Path.Combine(staleSubDir, "junk.dll"), new byte[] { 0x02 });
                }
            }

            // Assert: Strictly invariant packed asset count across all 5 cycles
            Assert.True(results[0].PackedAssetCount >= 81);
            for (int i = 1; i < results.Length; i++)
            {
                Assert.Equal(results[0].PackedAssetCount, results[i].PackedAssetCount);
            }

            // Assert: Saves preserved, stale artifacts & excluded template clutter absent
            Assert.Equal("{\"saved\":true}", File.ReadAllText(Path.Combine(testReleaseDir, "saves", "slot_1.json")));
            Assert.False(File.Exists(Path.Combine(testReleaseDir, "OldTitle.exe")));
            Assert.False(File.Exists(Path.Combine(testReleaseDir, "Solaris.exe")));
            Assert.False(Directory.Exists(Path.Combine(testReleaseDir, "stale_sub")));

            Assert.True(File.Exists(Path.Combine(testReleaseDir, "Solaris Redux.exe")));
            Assert.True(File.Exists(Path.Combine(testReleaseDir, "MuteEngine.Player.dll")));
            Assert.True(File.Exists(Path.Combine(testReleaseDir, "runtimes", "win-x64", "native", "SDL3.dll")));

            Assert.False(File.Exists(Path.Combine(testReleaseDir, MuteReleaseExporter.PlayerTemplateExeName)));
            Assert.False(File.Exists(Path.Combine(testReleaseDir, "MuteEngine.Player.pdb")));
            Assert.False(File.Exists(Path.Combine(testReleaseDir, "MuteEngine.Core.xml")));
            Assert.False(File.Exists(Path.Combine(testReleaseDir, "backup.bak")));
            Assert.False(File.Exists(Path.Combine(testReleaseDir, "temp.tmp")));
            Assert.False(File.Exists(Path.Combine(testReleaseDir, "stray.mpak")));
            Assert.False(File.Exists(Path.Combine(testReleaseDir, "foo.vshost.exe")));
            Assert.False(File.Exists(Path.Combine(testReleaseDir, "player-prefs.json")));
            Assert.False(File.Exists(Path.Combine(testReleaseDir, "saves", "junk.json")));
            Assert.False(Directory.Exists(Path.Combine(testReleaseDir, "samples")));
            Assert.False(Directory.Exists(Path.Combine(testReleaseDir, "docs")));
            Assert.False(Directory.Exists(Path.Combine(testReleaseDir, "logs")));

            // Assert: Manifest launch config, portable save path, and fullscreen preference resolution
            var launchConfig = MutePlayerLaunchConfig.Parse([], baseDirectory: testReleaseDir);
            Assert.True(launchConfig.IsArchive);
            Assert.Equal("Solaris Redux", launchConfig.ManifestTitle);
            Assert.True(launchConfig.ManifestFullscreen);
            Assert.True(launchConfig.StartFullscreen);
            Assert.True(launchConfig.PortableSaves);

            var (dataDirResolved, savesDirResolved) = launchConfig.ResolveStoragePaths("solaris_redux");
            Assert.Equal(
                Path.GetFullPath(Path.Combine(testReleaseDir, "saves")),
                Path.GetFullPath(savesDirResolved));

            var freshPrefs = MutePlayerPreferences.Load(dataDirResolved);
            Assert.False(freshPrefs.LoadedFromExistingFile);
            Assert.True(launchConfig.ResolveInitialSessionFullscreen(freshPrefs));

            freshPrefs.Fullscreen = false;
            freshPrefs.Save();

            var reloadedPrefs = MutePlayerPreferences.Load(dataDirResolved);
            Assert.True(reloadedPrefs.LoadedFromExistingFile);
            Assert.False(launchConfig.ResolveInitialSessionFullscreen(reloadedPrefs));

            // Assert: Archive open verifies no recursive build/_test_release/.mpak, identical CreditsKeys & completion order
            var (provider, packedProject, _) = launchConfig.OpenProject();
            using (provider)
            {
                IReadOnlyList<string> archiveEntries = provider.EnumerateFiles();
                Assert.DoesNotContain(archiveEntries, entry =>
                    entry.StartsWith("build/_test_release", StringComparison.OrdinalIgnoreCase) ||
                    entry.EndsWith(".mpak", StringComparison.OrdinalIgnoreCase));

                Assert.Equal(25, packedProject.CreditsKeys.Count);
                Assert.Equal(
                    proj.CreditsKeys.OrderBy(k => k, StringComparer.Ordinal),
                    packedProject.CreditsKeys.OrderBy(k => k, StringComparer.Ordinal));

                string[] completionLines = ["credits \""];
                MuteParsedScript dummyParsed = MuteParser.Parse(completionLines, "scripts/main.mscript");

                List<MuteCompletionItem> diskCompletions = MuteCompletionProvider.GetCompletions(
                    dummyParsed,
                    completionLines,
                    cursorLine: 0,
                    cursorCol: completionLines[0].Length,
                    project: proj,
                    isManualTrigger: false);

                List<MuteCompletionItem> packedCompletions = MuteCompletionProvider.GetCompletions(
                    dummyParsed,
                    completionLines,
                    cursorLine: 0,
                    cursorCol: completionLines[0].Length,
                    project: packedProject,
                    isManualTrigger: false);

                Assert.Equal(25, diskCompletions.Count);
                Assert.Equal(
                    diskCompletions.Select(c => c.Label),
                    packedCompletions.Select(c => c.Label));
            }
        }
        finally
        {
            DeleteDirectoryIfExists(tempRoot);
        }
    }

    [Fact]
    public void ReleaseExporterAndLaunchConfig_EmptyArchivePassphrase_RoundTripsAndOpensProject()
    {
        string tempRoot = CreateTempDir();
        try
        {
            // Arrange
            string projDir = Path.Combine(tempRoot, "project");
            var proj = MuteProject.CreateNew(projDir, "EmptyPassphraseGame");
            proj.Settings.ArchivePassphrase = string.Empty;
            proj.SaveProjectMetadata();

            File.WriteAllText(
                Path.Combine(proj.ScriptsDirectory, "main.mscript"),
                "// main.mscript\n\"Empty passphrase round-trip.\"\n");
            proj.RefreshAssetRegistry();

            string templateDir = Path.Combine(tempRoot, "player_template");
            CreateFakePlayerTemplate(templateDir, includeClutter: false);

            string outputDir = Path.Combine(tempRoot, "release_out");

            // Act
            MuteReleaseExportResult exportRes = MuteReleaseExporter.ExportReleaseBundle(
                proj,
                new MuteReleaseExportOptions
                {
                    OutputDirectory = outputDir,
                    PlayerTemplateDirectory = templateDir,
                    CleanOutputDirectory = true
                });

            Assert.True(exportRes.Succeeded, exportRes.ErrorMessage);

            MutePlayerLaunchConfig cfg = MutePlayerLaunchConfig.Parse([], baseDirectory: exportRes.OutputDirectory);

            // Assert
            Assert.Equal(string.Empty, cfg.Passphrase);

            var (provider, openedProj, _) = cfg.OpenProject();
            using (provider)
            {
                Assert.Equal(proj.Settings.Title, openedProj.Settings.Title);
            }
        }
        finally
        {
            DeleteDirectoryIfExists(tempRoot);
        }
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mute_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteDirectoryIfExists(string dir)
    {
        if (Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);
    }

    private static void CreateFakePlayerTemplate(string templateDir, bool includeClutter)
    {
        Directory.CreateDirectory(templateDir);
        File.WriteAllBytes(Path.Combine(templateDir, MuteReleaseExporter.PlayerTemplateExeName), new byte[] { 0x4D, 0x5A });
        File.WriteAllBytes(Path.Combine(templateDir, "MuteEngine.Player.dll"), new byte[] { 0x01, 0x02 });

        if (!includeClutter)
            return;

        string nativeDir = Path.Combine(templateDir, "runtimes", "win-x64", "native");
        Directory.CreateDirectory(nativeDir);
        File.WriteAllBytes(Path.Combine(nativeDir, "SDL3.dll"), new byte[] { 0x03, 0x04 });

        File.WriteAllBytes(Path.Combine(templateDir, "MuteEngine.Player.pdb"), new byte[] { 0x10 });
        File.WriteAllText(Path.Combine(templateDir, "MuteEngine.Core.xml"), "<doc />");
        File.WriteAllText(Path.Combine(templateDir, "backup.bak"), "bak");
        File.WriteAllText(Path.Combine(templateDir, "temp.tmp"), "tmp");
        File.WriteAllBytes(Path.Combine(templateDir, "stray.mpak"), new byte[] { 0x20 });
        File.WriteAllBytes(Path.Combine(templateDir, "foo.vshost.exe"), new byte[] { 0x30 });
        File.WriteAllText(Path.Combine(templateDir, "player-prefs.json"), "{}");

        Directory.CreateDirectory(Path.Combine(templateDir, "saves"));
        File.WriteAllText(Path.Combine(templateDir, "saves", "junk.json"), "{}");

        Directory.CreateDirectory(Path.Combine(templateDir, "samples"));
        File.WriteAllText(Path.Combine(templateDir, "samples", "a.txt"), "sample");

        Directory.CreateDirectory(Path.Combine(templateDir, "docs"));
        File.WriteAllText(Path.Combine(templateDir, "docs", "a.md"), "# doc");

        Directory.CreateDirectory(Path.Combine(templateDir, "logs"));
        File.WriteAllText(Path.Combine(templateDir, "logs", "a.log"), "log");
    }

    private static byte[] Create4x4PngBytes()
    {
        using var img = new Image<Rgba32>(4, 4, new Rgba32(24, 48, 96, 255));
        using var ms = new MemoryStream();
        img.SaveAsPng(ms);
        return ms.ToArray();
    }

    private static byte[] CreateSilentWavBytes()
    {
        const int dataBytes = 16;
        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(8000);
        bw.Write(16000);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataBytes);
        bw.Write(new byte[dataBytes]);
        bw.Flush();
        return ms.ToArray();
    }
}
