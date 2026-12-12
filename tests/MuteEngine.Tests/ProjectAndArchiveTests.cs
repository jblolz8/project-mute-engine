using System.Text;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Studio.Assets;
using MuteEngine.Runtime.Audio;

namespace MuteEngine.Tests;

public sealed class ProjectAndArchiveTests
{
    [Fact]
    public void ProjectLifecycle_CreateSaveCopyDropAndLintBannedAssetNames_WorksCleanly()
    {
        string rootA = Path.Combine(Path.GetTempPath(), "mute_test_projA_" + Guid.NewGuid().ToString("N")[..8]);
        string rootB = Path.Combine(Path.GetTempPath(), "mute_test_projB_" + Guid.NewGuid().ToString("N")[..8]);
        string externalTempFile = Path.Combine(Path.GetTempPath(), "custom_drop_bg_" + Guid.NewGuid().ToString("N")[..6] + ".png");

        try
        {
            var proj = MuteProject.LoadOrCreate(rootA);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(proj);

            Assert.Contains("classroom", proj.BackgroundKeys);
            Assert.Contains("rain_loop", proj.BgmKeys);
            Assert.Contains("chair", proj.SfxKeys);
            Assert.True(proj.CharacterExpressions.ContainsKey("mina"));
            Assert.Contains("annoyed", proj.CharacterExpressions["mina"]);
            Assert.Contains("smirk", proj.CharacterExpressions["mina"]);

            // Verify external file drop COPIES (does not delete/move original)
            File.WriteAllBytes(externalTempFile, [1, 2, 3, 4]);
            string copiedPath = proj.CopyExternalFileIntoProject(externalTempFile, "assets/bg");
            Assert.True(File.Exists(externalTempFile), "Original dropped file must remain intact (copy, not move).");
            Assert.True(File.Exists(copiedPath));

            // Verify banned keyword filename triggers MUTE060 lint error
            string bannedAssetPath = Path.Combine(proj.BackgroundsDirectory, "left.png");
            File.WriteAllBytes(bannedAssetPath, [1, 2, 3, 4]);
            proj.RefreshAssetRegistry();

            var parsed = MuteParserAndLinter.ParseAndLint(MuteProject.GetDefaultStarterScript(), "main.mscript", proj);
            Assert.Contains(parsed.Diagnostics, d => d.Code == "MUTE060");

            // Save as new project
            proj.SaveAsNewProject(rootB);
            Assert.True(File.Exists(Path.Combine(rootB, MuteProject.ProjectFileName)));
            Assert.True(File.Exists(Path.Combine(rootB, "scripts", "main.mscript")));

            // Pack and unpack .mpak archive
            string mpakFile = Path.Combine(rootB, "release.mpak");
            int count = MuteArchivePacker.PackProject(proj, mpakFile);
            Assert.True(count >= 6);

            var unpacked = MuteArchivePacker.UnpackArchiveToMemory(mpakFile, proj.Settings.ArchivePassphrase);
            Assert.Equal(count, unpacked.Count);
            Assert.True(unpacked.ContainsKey("scripts/main.mscript"));
            string scriptContent = Encoding.UTF8.GetString(unpacked["scripts/main.mscript"]);
            Assert.Contains("char mina = \"Mina\"", scriptContent);
        }
        finally
        {
            TryDeleteDir(rootA);
            TryDeleteDir(rootB);
            if (File.Exists(externalTempFile))
                File.Delete(externalTempFile);
        }
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Ignore cleanup failure
        }
    }
}
