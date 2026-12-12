using System.Text;
using System.Text.Json;
using Brutal.ImGuiApi;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Persistence;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Player;
using MuteEngine.Runtime.Audio;
using MuteEngine.Runtime.Rendering;
using MuteEngine.Runtime.Stage;
using MuteEngine.Studio.Editor;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MuteEngine.Tests;

public sealed class StandalonePlayerConfigAndSkinningTests
{
    [Theory]
    [InlineData(" #aBc ", true, (byte)0xAA, (byte)0xBB, (byte)0xCC, (byte)0xFF, 0xFFCCBBAAu)]
    [InlineData("#1234", true, (byte)0x11, (byte)0x22, (byte)0x33, (byte)0x44, 0x44332211u)]
    [InlineData("#00000000", true, (byte)0, (byte)0, (byte)0, (byte)0, 0x00000000u)]
    [InlineData("#FFFFFFFF", true, (byte)255, (byte)255, (byte)255, (byte)255, 0xFFFFFFFFu)]
    [InlineData("#369", true, (byte)0x33, (byte)0x66, (byte)0x99, (byte)0xFF, 0xFF996633u)]
    [InlineData(null, false, (byte)0, (byte)0, (byte)0, (byte)255, 0u)]
    [InlineData("", false, (byte)0, (byte)0, (byte)0, (byte)255, 0u)]
    [InlineData("   ", false, (byte)0, (byte)0, (byte)0, (byte)255, 0u)]
    [InlineData("#", false, (byte)0, (byte)0, (byte)0, (byte)255, 0u)]
    [InlineData("#12", false, (byte)0, (byte)0, (byte)0, (byte)255, 0u)]
    [InlineData("#12345", false, (byte)0, (byte)0, (byte)0, (byte)255, 0u)]
    [InlineData("#1234567", false, (byte)0, (byte)0, (byte)0, (byte)255, 0u)]
    [InlineData("#123456789", false, (byte)0, (byte)0, (byte)0, (byte)255, 0u)]
    [InlineData("112233", false, (byte)0, (byte)0, (byte)0, (byte)255, 0u)]
    public void PlayerThemeHexParser_ValidEdgeLengthsAndMalformedInputs_ParseAndPackAbgrDeterministically(
        string? rawHex,
        bool expectedOk,
        byte expectedR,
        byte expectedG,
        byte expectedB,
        byte expectedA,
        uint expectedAbgr)
    {
        // Act
        bool ok = MutePlayerThemeSettings.TryParseHexColor(rawHex, out byte r, out byte g, out byte b, out byte a);
        bool abgrOk = MutePlayerThemeSettings.TryParseHexColorAbgr(rawHex, out uint abgr);

        // Assert
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedR, r);
        Assert.Equal(expectedG, g);
        Assert.Equal(expectedB, b);
        Assert.Equal(expectedA, a);
        Assert.Equal(expectedOk, abgrOk);
        Assert.Equal(expectedAbgr, abgr);
    }

    [Fact]
    public void PlayerThemeHexParser_MalformedSixDigitHex_DoesNotMutateOutChannelsOnFailure()
    {
        bool ok = MutePlayerThemeSettings.TryParseHexColor("#12G456", out byte r, out byte g, out byte b, out byte a);
        bool abgrOk = MutePlayerThemeSettings.TryParseHexColorAbgr("#12G456", out uint abgr);

        Assert.False(ok);
        Assert.Equal((byte)0, r);
        Assert.Equal((byte)0, g);
        Assert.Equal((byte)0, b);
        Assert.Equal((byte)255, a);
        Assert.False(abgrOk);
        Assert.Equal(0u, abgr);
    }

    [Fact]
    public void PlayerSkinValidatorAndTheme_ZeroConfigDropIns_FontRouting_ZeroByteAndTraversalGuards_AndStudioThemeSync()
    {
        string rootDir = CreateTempDir();
        try
        {
            // Arrange: Project 1 with zero-config drop-ins, non-asset decoys, and external fonts
            string projDir1 = Path.Combine(rootDir, "proj1");
            string extDir = Path.Combine(rootDir, "external_fonts");
            string mpakPath = Path.Combine(rootDir, "skin_pack.mpak");
            Directory.CreateDirectory(extDir);

            var proj1 = MuteProject.CreateNew(projDir1, "Skin DropIn Game");
            Assert.Null(proj1.Settings.Player);

            Directory.CreateDirectory(proj1.UiDirectory);
            Directory.CreateDirectory(proj1.FontsDirectory);

            WriteSolidPng(Path.Combine(proj1.UiDirectory, "textbox.png"), 4, 4, new Rgba32(10, 20, 30, 255));
            WriteSolidPng(Path.Combine(proj1.UiDirectory, "namebox.png"), 4, 4, new Rgba32(40, 50, 60, 255));
            WriteSolidPng(Path.Combine(proj1.UiDirectory, "choice_idle.png"), 4, 4, new Rgba32(70, 80, 90, 255));
            WriteSolidPng(Path.Combine(proj1.UiDirectory, "choice_hover.png"), 4, 4, new Rgba32(100, 110, 120, 255));
            WriteSolidPng(Path.Combine(proj1.UiDirectory, "title_bg.png"), 8, 8, new Rgba32(130, 140, 150, 255));

            string iconDiskPath = Path.Combine(proj1.UiDirectory, "icon.png");
            WriteSolidPng(iconDiskPath, 16, 16, new Rgba32(200, 100, 50, 255));
            byte[] originalIconBytes = File.ReadAllBytes(iconDiskPath);

            File.WriteAllText(Path.Combine(proj1.UiDirectory, "notes.txt"), "not an image");
            WriteSolidPng(Path.Combine(proj1.FontsDirectory, "not_a_font.png"), 2, 2, new Rgba32(255, 255, 255, 255));

            string zetaExtPath = Path.Combine(extDir, "zeta_display.ttf");
            string alphaExtPath = Path.Combine(extDir, "alpha_ui.otf");
            byte[] zetaBytes = Encoding.ASCII.GetBytes("DUMMY-TTF-ZETA-FONT");
            byte[] alphaBytes = Encoding.ASCII.GetBytes("DUMMY-OTF-ALPHA-FONT");
            File.WriteAllBytes(zetaExtPath, zetaBytes);
            File.WriteAllBytes(alphaExtPath, alphaBytes);

            // Act: Import external fonts in zeta -> alpha order
            string importedZeta = proj1.CopyExternalFileIntoProject(zetaExtPath, targetSubfolderRelative: null);
            string importedAlpha = proj1.CopyExternalFileIntoProject(alphaExtPath, targetSubfolderRelative: null);

            // Assert: Font routing, source preservation, and strict registry extension filtering
            Assert.Equal(Path.GetFullPath(Path.Combine(proj1.FontsDirectory, "zeta_display.ttf")), Path.GetFullPath(importedZeta));
            Assert.Equal(Path.GetFullPath(Path.Combine(proj1.FontsDirectory, "alpha_ui.otf")), Path.GetFullPath(importedAlpha));
            Assert.True(File.Exists(zetaExtPath));
            Assert.True(File.Exists(alphaExtPath));
            Assert.Equal(zetaBytes, File.ReadAllBytes(zetaExtPath));
            Assert.Equal(alphaBytes, File.ReadAllBytes(alphaExtPath));
            Assert.Contains("zeta_display", proj1.FontKeys);
            Assert.Contains("alpha_ui", proj1.FontKeys);
            Assert.DoesNotContain("not_a_font", proj1.FontKeys);
            Assert.DoesNotContain("notes", proj1.UiKeys);

            // Act: Pack to .mpak, delete disk project folder, load from MpakMuteAssetProvider
            MuteArchivePacker.PackProject(proj1, mpakPath);
            Directory.Delete(projDir1, recursive: true);
            Assert.False(Directory.Exists(projDir1));

            using (var mpakProvider = MpakMuteAssetProvider.Open(mpakPath, proj1.Settings.ArchivePassphrase))
            {
                var mpakProj = MuteProject.LoadFromAssetProvider(mpakProvider);
                Assert.Null(mpakProj.Settings.Player);

                var skin = MutePlayerSkin.Resolve(mpakProj);

                // Assert: Zero-config drop-ins, alphabetical font fallback, and exact window icon stream bytes
                Assert.Equal(mpakProj.ResolvedAssetPaths["ui.textbox"], skin.StageStyle.TextboxTexturePath);
                Assert.Equal(mpakProj.ResolvedAssetPaths["ui.namebox"], skin.StageStyle.NameboxTexturePath);
                Assert.Equal(mpakProj.ResolvedAssetPaths["ui.choice_idle"], skin.StageStyle.ChoiceIdleTexturePath);
                Assert.Equal(mpakProj.ResolvedAssetPaths["ui.choice_hover"], skin.StageStyle.ChoiceHoverTexturePath);
                Assert.Equal(mpakProj.ResolvedAssetPaths["ui.title_bg"], skin.TitleBackgroundPath);
                Assert.Null(skin.TitleBgmKey);
                Assert.Equal(mpakProj.ResolvedAssetPaths["font.alpha_ui"], skin.DialogueFontPath);
                Assert.Equal(mpakProj.ResolvedAssetPaths["ui.icon"], skin.WindowIconPath);

                Assert.True(skin.TryOpenWindowIconStream(mpakProj, out Stream? iconStream));
                Assert.NotNull(iconStream);
                using (iconStream!)
                {
                    using var ms = new MemoryStream();
                    iconStream.CopyTo(ms);
                    Assert.Equal(originalIconBytes, ms.ToArray());
                }
            }

            // Arrange: Project 2 with 0-byte font, window_icon preference, and validator checks
            string projDir2 = Path.Combine(rootDir, "proj2");
            var proj2 = MuteProject.CreateNew(projDir2, "Skin Edge Case Test");
            Directory.CreateDirectory(proj2.UiDirectory);
            Directory.CreateDirectory(proj2.FontsDirectory);

            File.WriteAllBytes(Path.Combine(proj2.FontsDirectory, "empty.ttf"), Array.Empty<byte>());
            WriteSolidPng(Path.Combine(proj2.UiDirectory, "window_icon.png"), 16, 16, new Rgba32(10, 200, 10, 255));
            WriteSolidPng(Path.Combine(proj2.UiDirectory, "icon.png"), 16, 16, new Rgba32(200, 10, 10, 255));
            WriteSolidPng(Path.Combine(proj2.UiDirectory, "title_bg.png"), 8, 8, new Rgba32(20, 40, 60, 255));
            proj2.RefreshAssetRegistry();

            var skin2 = MutePlayerSkin.Resolve(proj2);
            Assert.Equal(proj2.ResolvedAssetPaths["ui.window_icon"], skin2.WindowIconPath);
            Assert.False(skin2.TryReadDialogueFontBytes(proj2, out byte[] emptyFontBytes));
            Assert.Empty(emptyFontBytes);

            File.Delete(Path.Combine(proj2.UiDirectory, "window_icon.png"));
            File.Delete(Path.Combine(proj2.UiDirectory, "icon.png"));
            proj2.RefreshAssetRegistry();

            var skin2NoIcon = MutePlayerSkin.Resolve(proj2);
            Assert.Null(skin2NoIcon.WindowIconPath);
            Assert.False(skin2NoIcon.TryOpenWindowIconStream(proj2, out Stream? missingIconStream));
            Assert.Null(missingIconStream);

            // Validator checks on project.mute.json "player" block
            string jsonNullPlayer = """
                {
                  "title": "Skin Edge Case Test",
                  "entryScript": "scripts/main.mscript",
                  "player": null
                }
                """;
            Assert.Empty(ValidateProjectJson(jsonNullPlayer, proj2));

            string jsonBlankAndNullSubfields = """
                {
                  "title": "Skin Edge Case Test",
                  "entryScript": "scripts/main.mscript",
                  "player": {
                    "accentHex": "  ",
                    "titleBackground": null,
                    "dialogueFont": ""
                  }
                }
                """;
            Assert.Empty(ValidateProjectJson(jsonBlankAndNullSubfields, proj2));

            string jsonValidTheme = """
                {
                  "title": "Skin Edge Case Test",
                  "entryScript": "scripts/main.mscript",
                  "player": {
                    "titleBackground": "title_bg",
                    "dialogueBoxBgHex": "#369",
                    "accentHex": "#123A"
                  }
                }
                """;
            Assert.Empty(ValidateProjectJson(jsonValidTheme, proj2));
            Assert.True(proj2.TryReloadMetadataFromJson(jsonValidTheme, out _));
            var skin2Colors = MutePlayerSkin.Resolve(proj2);
            Assert.Equal(proj2.ResolvedAssetPaths["ui.title_bg"], skin2Colors.TitleBackgroundPath);
            Assert.Equal(MuteStageTheme.PackCol(0x33, 0x66, 0x99, 0xFF), skin2Colors.StageStyle.DialogueBoxBgColor);
            Assert.Equal(MuteStageTheme.PackCol(0x11, 0x22, 0x33, 0xAA), skin2Colors.StageStyle.AccentColor);
            Assert.Equal(MuteStageTheme.PackCol(0x11, 0x22, 0x33, 0xAA), skin2Colors.StageStyle.NameplateAccentColor);

            string jsonArrayPlayer = """
                {
                  "title": "Skin Edge Case Test",
                  "entryScript": "scripts/main.mscript",
                  "player": []
                }
                """;
            var arrayDiags = ValidateProjectJson(jsonArrayPlayer, proj2);
            Assert.Single(arrayDiags);
            Assert.Equal("CFG004", arrayDiags[0].Code);
            Assert.Equal(MuteDiagnosticSeverity.Error, arrayDiags[0].Severity);

            string jsonNonStringSubfield = """
                {
                  "title": "Skin Edge Case Test",
                  "entryScript": "scripts/main.mscript",
                  "player": {
                    "accentHex": 42
                  }
                }
                """;
            var intSubDiags = ValidateProjectJson(jsonNonStringSubfield, proj2);
            Assert.Single(intSubDiags);
            Assert.Equal("CFG004", intSubDiags[0].Code);
            Assert.Equal(MuteDiagnosticSeverity.Error, intSubDiags[0].Severity);

            string jsonUnknownAndBadHex = """
                {
                  "title": "Skin Edge Case Test",
                  "entryScript": "scripts/main.mscript",
                  "player": {
                    "unknownThemeProp": "value",
                    "accentHex": "#badhex"
                  }
                }
                """;
            var unknownAndHexDiags = ValidateProjectJson(jsonUnknownAndBadHex, proj2);
            Assert.Contains(unknownAndHexDiags, d => d.Code == "CFG003" && d.Severity == MuteDiagnosticSeverity.Warning);
            Assert.Contains(unknownAndHexDiags, d => d.Code == "CFG012" && d.Severity == MuteDiagnosticSeverity.Error);

            string jsonTraversalAssets = """
                {
                  "title": "Skin Edge Case Test",
                  "entryScript": "scripts/main.mscript",
                  "player": {
                    "titleBackground": "../../outside.png",
                    "dialogueFont": "../evil.ttf",
                    "windowIcon": "../icon.png"
                  }
                }
                """;
            var traversalDiags = ValidateProjectJson(jsonTraversalAssets, proj2);
            Assert.Equal(3, traversalDiags.Count);
            Assert.All(traversalDiags, d =>
            {
                Assert.Equal("CFG013", d.Code);
                Assert.Equal(MuteDiagnosticSeverity.Warning, d.Severity);
            });

            // Assert: All 8 MuteStudioTheme.Stage* color properties stay synced with MuteStageTheme.Stage*
            Assert.Equal(MuteStageTheme.StageDialogueBoxBgColor, MuteStudioTheme.StageDialogueBoxBgColor);
            Assert.Equal(MuteStageTheme.StageDialogueBoxBorderColor, MuteStudioTheme.StageDialogueBoxBorderColor);
            Assert.Equal(MuteStageTheme.StageDialogueBoxTopAccentColor, MuteStudioTheme.StageDialogueBoxTopAccentColor);
            Assert.Equal(MuteStageTheme.StageDialogueTextColor, MuteStudioTheme.StageDialogueTextColor);
            Assert.Equal(MuteStageTheme.StageNameplateBgColor, MuteStudioTheme.StageNameplateBgColor);
            Assert.Equal(MuteStageTheme.StageNameplateBorderColor, MuteStudioTheme.StageNameplateBorderColor);
            Assert.Equal(MuteStageTheme.StageNameplateAccentColor, MuteStudioTheme.StageNameplateAccentColor);
            Assert.Equal(MuteStageTheme.StageNameplateTextColor, MuteStudioTheme.StageNameplateTextColor);

            // Seeded 300-case hex shorthand & malformed input fuzz
            var rng = new Random(31415);
            const string hexCharsLower = "0123456789abcdef";
            const string hexCharsUpper = "0123456789ABCDEF";
            const string badChars = "GHIJKLMNOPQRSTUVWXYZ!@$?";

            char RandHexChar(int nibble) =>
                (rng.Next(2) == 0 ? hexCharsLower : hexCharsUpper)[nibble];

            for (int i = 0; i < 300; i++)
            {
                int rn = rng.Next(16);
                int gn = rng.Next(16);
                int bn = rng.Next(16);
                int an = rng.Next(16);

                char rc = RandHexChar(rn);
                char gc = RandHexChar(gn);
                char bc = RandHexChar(bn);
                char ac = RandHexChar(an);

                string rgbShort = $"#{rc}{gc}{bc}";
                string rgbFull = $"#{rc}{rc}{gc}{gc}{bc}{bc}";
                Assert.True(MutePlayerThemeSettings.TryParseHexColor(rgbShort, out byte sr, out byte sg, out byte sb, out byte sa));
                Assert.True(MutePlayerThemeSettings.TryParseHexColor(rgbFull, out byte fr, out byte fg, out byte fb, out byte fa));
                Assert.Equal((fr, fg, fb, fa), (sr, sg, sb, sa));
                Assert.True(MutePlayerThemeSettings.TryParseHexColorAbgr(rgbShort, out uint sabgr));
                Assert.True(MutePlayerThemeSettings.TryParseHexColorAbgr(rgbFull, out uint fabgr));
                Assert.Equal(fabgr, sabgr);

                string rgbaShort = $"#{rc}{gc}{bc}{ac}";
                string rgbaFull = $"#{rc}{rc}{gc}{gc}{bc}{bc}{ac}{ac}";
                Assert.True(MutePlayerThemeSettings.TryParseHexColor(rgbaShort, out byte sra, out byte sga, out byte sba, out byte saa));
                Assert.True(MutePlayerThemeSettings.TryParseHexColor(rgbaFull, out byte fra, out byte fga, out byte fba, out byte faa));
                Assert.Equal((fra, fga, fba, faa), (sra, sga, sba, saa));
                Assert.True(MutePlayerThemeSettings.TryParseHexColorAbgr(rgbaShort, out uint sabgra));
                Assert.True(MutePlayerThemeSettings.TryParseHexColorAbgr(rgbaFull, out uint fabgra));
                Assert.Equal(fabgra, sabgra);

                string malformed = (i % 4) switch
                {
                    0 => $"{rc}{rc}{gc}{gc}{bc}{bc}", // missing '#'
                    1 => "#" + new string(rc, new[] { 1, 2, 5, 7, 9 }[rng.Next(5)]), // invalid length
                    2 => $"#{rc}{gc}{badChars[rng.Next(badChars.Length)]}{bc}{rc}{gc}", // bad char in #RRGGBB
                    _ => $"#{rc}{badChars[rng.Next(badChars.Length)]}{bc}" // bad char in #RGB
                };
                Assert.False(MutePlayerThemeSettings.TryParseHexColor(malformed, out _, out _, out _, out _));
                Assert.False(MutePlayerThemeSettings.TryParseHexColorAbgr(malformed, out uint badAbgr));
                Assert.Equal(0u, badAbgr);
            }
        }
        finally
        {
            TryDeleteDirectory(rootDir);
        }
    }

    [Fact]
    public void LaunchConfig_DiscoveryPrecedence_StorageHierarchy_DanglingArgs_AndWrongKeyCleanup()
    {
        string rootDir = CreateTempDir();
        try
        {
            // 1. Empty directory
            string emptyDir = Path.Combine(rootDir, "empty");
            Directory.CreateDirectory(emptyDir);
            var emptyCfg = MutePlayerLaunchConfig.Parse([], emptyDir);
            Assert.Null(emptyCfg.TargetPath);
            Assert.Throws<FileNotFoundException>(() => emptyCfg.OpenProject());

            // 2. Missing directory passed as positional arg
            string missingDir = Path.Combine(rootDir, "does_not_exist");
            var missingCfg = MutePlayerLaunchConfig.Parse([missingDir], emptyDir);
            Assert.False(missingCfg.IsArchive);
            Assert.Throws<DirectoryNotFoundException>(() => missingCfg.OpenProject());

            // 3. Disk-only project
            string diskOnlyDir = Path.Combine(rootDir, "disk_only");
            MuteProject.CreateNew(diskOnlyDir, "Disk Only Game");
            var diskCfg = MutePlayerLaunchConfig.Parse([], diskOnlyDir);
            Assert.False(diskCfg.IsArchive);
            Assert.Equal(Path.GetFullPath(diskOnlyDir), diskCfg.TargetPath);
            var (diskProvider, diskProj, diskIdx) = diskCfg.OpenProject();
            using (diskProvider)
            {
                Assert.False(diskProj.IsArchiveBacked);
                Assert.Equal("Disk Only Game", diskProj.Settings.Title);
                Assert.NotEmpty(diskIdx.ScriptFullPaths);
            }

            // 4. Both disk project AND game.mpak -> game.mpak strictly wins
            string diskAndMpakDir = Path.Combine(rootDir, "disk_and_mpak");
            var bothSetup = MuteProject.CreateNew(diskAndMpakDir, "Archive Winner");
            MuteArchivePacker.PackProject(bothSetup, Path.Combine(diskAndMpakDir, "game.mpak"));
            bothSetup.Settings.Title = "Disk Loser";
            bothSetup.SaveProjectMetadata();

            var bothCfg = MutePlayerLaunchConfig.Parse([], diskAndMpakDir);
            Assert.True(bothCfg.IsArchive);
            Assert.Equal(Path.GetFullPath(Path.Combine(diskAndMpakDir, "game.mpak")), bothCfg.TargetPath);
            var (bothProvider, bothProj, _) = bothCfg.OpenProject();
            using (bothProvider)
            {
                Assert.True(bothProj.IsArchiveBacked);
                Assert.Equal("Archive Winner", bothProj.Settings.Title);
            }

            // 5. Manifest + portable marker + wrong-key handle cleanup + title fallback & non-overwrite
            string stagingBlankDir = Path.Combine(rootDir, "staging_blank");
            var blankProj = MuteProject.CreateNew(stagingBlankDir, "Placeholder");
            blankProj.Settings.Title = string.Empty;
            blankProj.Settings.ArchivePassphrase = "cli-key";
            blankProj.SaveProjectMetadata();

            string manifestMarkerDir = Path.Combine(rootDir, "manifest_marker");
            Directory.CreateDirectory(manifestMarkerDir);
            string manifestMpakPath = Path.Combine(manifestMarkerDir, "game.mpak");
            MuteArchivePacker.PackProject(blankProj, manifestMpakPath);

            string disposableCopyMpak = Path.Combine(rootDir, "disposable_wrong_key.mpak");
            File.Copy(manifestMpakPath, disposableCopyMpak, overwrite: true);

            File.WriteAllText(
                Path.Combine(manifestMarkerDir, MutePlayerLaunchConfig.ManifestFileName),
                """
                {
                  "title": "Manifest Fallback Title",
                  "passphrase": "manifest-key",
                  "gameId": "custom_game_id"
                }
                """);
            File.WriteAllText(Path.Combine(manifestMarkerDir, MutePlayerLaunchConfig.PortableMarkerFileName), "");

            var manifestCfg = MutePlayerLaunchConfig.Parse([], manifestMarkerDir);
            Assert.True(manifestCfg.PortableSaves);
            Assert.True(manifestCfg.IsArchive);
            Assert.Equal("manifest-key", manifestCfg.Passphrase);
            Assert.Equal("Manifest Fallback Title", manifestCfg.ManifestTitle);
            Assert.Equal("custom_game_id", manifestCfg.GameIdOverride);

            Assert.Throws<InvalidDataException>(() => manifestCfg.OpenProject());
            // Verify provider was disposed in catch (zero file lock remaining on game.mpak)
            using (File.Open(manifestMpakPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
            }

            var wrongCopyCfg = MutePlayerLaunchConfig.Parse(["--passphrase", "wrong-key", disposableCopyMpak], rootDir);
            Assert.Throws<InvalidDataException>(() => wrongCopyCfg.OpenProject());
            File.Delete(disposableCopyMpak);
            Assert.False(File.Exists(disposableCopyMpak));

            // CLI --passphrase overrides manifest passphrase and populates blank Title from ManifestTitle
            var cliOverrideCfg = MutePlayerLaunchConfig.Parse(["--passphrase", "cli-key"], manifestMarkerDir);
            Assert.Equal("cli-key", cliOverrideCfg.Passphrase);
            var (cliProvider, cliProj, _) = cliOverrideCfg.OpenProject();
            using (cliProvider)
            {
                Assert.Equal("Manifest Fallback Title", cliProj.Settings.Title);
            }

            // Non-empty project.Settings.Title must NOT be overwritten by ManifestTitle
            string stagingNamedDir = Path.Combine(rootDir, "staging_named");
            var namedSetup = MuteProject.CreateNew(stagingNamedDir, "Authored Game Title");
            namedSetup.Settings.ArchivePassphrase = "cli-key";
            namedSetup.SaveProjectMetadata();

            string namedManifestDir = Path.Combine(rootDir, "named_manifest");
            Directory.CreateDirectory(namedManifestDir);
            MuteArchivePacker.PackProject(namedSetup, Path.Combine(namedManifestDir, "game.mpak"));
            File.WriteAllText(
                Path.Combine(namedManifestDir, MutePlayerLaunchConfig.ManifestFileName),
                """
                {
                  "title": "Manifest Fallback Title",
                  "passphrase": "cli-key",
                  "gameId": "custom_game_id"
                }
                """);

            var namedCfg = MutePlayerLaunchConfig.Parse([], namedManifestDir);
            var (namedProvider, namedProj, _) = namedCfg.OpenProject();
            using (namedProvider)
            {
                Assert.Equal("Authored Game Title", namedProj.Settings.Title);
            }

            // 6. Storage path resolution hierarchy
            var (portableData, portableSaves) = manifestCfg.ResolveStoragePaths("ignored_game_id");
            string expectedPortableSaves = Path.Combine(Path.GetFullPath(manifestMarkerDir), "saves");
            Assert.Equal((expectedPortableSaves, expectedPortableSaves), (portableData, portableSaves));

            string customSaveDir = Path.Combine(rootDir, "custom_save_root");
            var customSaveCfg = MutePlayerLaunchConfig.Parse(["--save-dir", customSaveDir], manifestMarkerDir);
            var (customData, customSaves) = customSaveCfg.ResolveStoragePaths("ignored_game_id");
            string fullCustomDir = Path.GetFullPath(customSaveDir);
            Assert.Equal((fullCustomDir, Path.Combine(fullCustomDir, "saves")), (customData, customSaves));

            Assert.False(namedCfg.PortableSaves);
            var (nonPortableData, nonPortableSaves) = namedCfg.ResolveStoragePaths("passed_game_id");
            Assert.Equal(MutePersistentStore.GetDefaultGameDataDirectory("custom_game_id"), nonPortableData);
            Assert.Equal(MuteSaveStore.GetDefaultSavesDirectory("custom_game_id"), nonPortableSaves);

            // 7. Dangling CLI args & invalid smoke counts never throw IndexOutOfRangeException
            foreach (string danglingFlag in new[] { "--passphrase", "-k", "--save-dir", "--smoke-frames" })
            {
                var danglingCfg = MutePlayerLaunchConfig.Parse([danglingFlag], emptyDir);
                Assert.Equal(MutePlayerLaunchConfig.DefaultPassphrase, danglingCfg.Passphrase);
                Assert.Null(danglingCfg.SaveDirOverride);
                Assert.Null(danglingCfg.SmokeFrameLimit);
            }

            var badSmokeCfg = MutePlayerLaunchConfig.Parse(
                ["--smoke-frames", "0", "--smoke-frames", "-5", "--smoke-frames", "abc", "game.mpak"],
                emptyDir);
            Assert.Null(badSmokeCfg.SmokeFrameLimit);
            Assert.True(badSmokeCfg.IsArchive);
            Assert.Equal(Path.GetFullPath(Path.Combine(emptyDir, "game.mpak")), badSmokeCfg.TargetPath);

            // 8. Corrupt / "null" release.mute.json throws JsonException / InvalidDataException
            string corruptManifestDir = Path.Combine(rootDir, "corrupt_manifest");
            Directory.CreateDirectory(corruptManifestDir);
            File.WriteAllText(Path.Combine(corruptManifestDir, MutePlayerLaunchConfig.ManifestFileName), "{ invalid json");
            Assert.ThrowsAny<JsonException>(() => MutePlayerLaunchConfig.Parse([], corruptManifestDir));

            string nullManifestDir = Path.Combine(rootDir, "null_manifest");
            Directory.CreateDirectory(nullManifestDir);
            File.WriteAllText(Path.Combine(nullManifestDir, MutePlayerLaunchConfig.ManifestFileName), "null");
            Assert.Throws<InvalidDataException>(() => MutePlayerLaunchConfig.Parse([], nullManifestDir));
        }
        finally
        {
            TryDeleteDirectory(rootDir);
        }
    }

    [Fact]
    public void Preferences_NonFiniteClamping_CorruptSchemaRecovery_ByteParity_AndSeededSliderSoak()
    {
        string rootDir = CreateTempDir();
        try
        {
            // 1. Empty / whitespace path guards
            Assert.Throws<ArgumentException>(() => MutePlayerPreferences.Load(""));
            Assert.Throws<ArgumentException>(() => new MutePlayerPreferences("   "));

            // 2. Boundary & non-finite Sanitize() + ApplyToAudio + ApplyToLivePlayer rows
            var boundaryRows = new (
                float RawVol, float ExpectedVol,
                double RawSpeed, double ExpectedSpeed,
                double RawDelay, double ExpectedDelay)[]
            {
                (float.NaN, 0.80f, double.NaN, 45.0, double.NegativeInfinity, 1.5),
                (float.PositiveInfinity, 0.80f, double.PositiveInfinity, 45.0, double.NaN, 1.5),
                (-0.01f, 0.0f, 9.99, 10.0, 0.19, 0.2),
                (1.01f, 1.0f, 200.01, 200.0, 10.01, 10.0),
                (0.0f, 0.0f, 10.0, 10.0, 0.2, 0.2),
                (1.0f, 1.0f, 200.0, 200.0, 10.0, 10.0)
            };

            string prefsFile = Path.Combine(rootDir, MutePlayerPreferences.FileName);
            var livePlayer = new MuteLivePlayer();

            foreach (var row in boundaryRows)
            {
                using var audio = new MuteAudioService(enableHardwareAudio: false);
                var prefs = new MutePlayerPreferences(prefsFile)
                {
                    MasterVolume = row.RawVol,
                    IsMuted = true,
                    TextSpeedCharsPerSecond = row.RawSpeed,
                    AutoReadDelaySeconds = row.RawDelay,
                    SkipUnseenText = true
                };

                prefs.Sanitize();
                Assert.Equal(row.ExpectedVol, prefs.MasterVolume);
                Assert.Equal(row.ExpectedSpeed, prefs.TextSpeedCharsPerSecond);
                Assert.Equal(row.ExpectedDelay, prefs.AutoReadDelaySeconds);

                prefs.ApplyToLivePlayer(livePlayer);
                Assert.Equal(row.ExpectedSpeed, livePlayer.CharsPerSecond);
                Assert.Equal(row.ExpectedDelay, livePlayer.AutoReadDelaySeconds);
                Assert.True(livePlayer.SkipUnseenText);

                prefs.ApplyToAudio(audio);
                Assert.Equal(row.ExpectedVol, audio.Volume);
                Assert.True(audio.IsMuted);
            }

            // 3. Canonical Save/Load byte parity & zero leftover *.tmp files
            string canonicalDir = Path.Combine(rootDir, "canonical");
            var canonicalPrefs = MutePlayerPreferences.Load(canonicalDir);
            canonicalPrefs.MasterVolume = 0.37f;
            canonicalPrefs.IsMuted = true;
            canonicalPrefs.TextSpeedCharsPerSecond = 115.0;
            canonicalPrefs.AutoReadDelaySeconds = 3.25;
            canonicalPrefs.SkipUnseenText = true;
            canonicalPrefs.Fullscreen = true;
            canonicalPrefs.Save();

            byte[] bytes1 = File.ReadAllBytes(canonicalPrefs.FilePath);
            var reloadedPrefs = MutePlayerPreferences.Load(canonicalDir);
            Assert.Null(reloadedPrefs.LastLoadError);
            Assert.Equal(0.37f, reloadedPrefs.MasterVolume);
            Assert.True(reloadedPrefs.IsMuted);
            Assert.Equal(115.0, reloadedPrefs.TextSpeedCharsPerSecond);
            Assert.Equal(3.25, reloadedPrefs.AutoReadDelaySeconds);
            Assert.True(reloadedPrefs.SkipUnseenText);
            Assert.True(reloadedPrefs.Fullscreen);

            reloadedPrefs.Save();
            byte[] bytes2 = File.ReadAllBytes(reloadedPrefs.FilePath);
            Assert.Equal(bytes1, bytes2);
            Assert.Empty(Directory.GetFiles(canonicalDir, "*.tmp"));

            // 4. Whitespace-only file resets defaults without LastLoadError and without creating .bak
            File.WriteAllText(reloadedPrefs.FilePath, "   \r\n\t ", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            reloadedPrefs.Reload();
            Assert.Null(reloadedPrefs.LastLoadError);
            Assert.Equal(MutePlayerPreferences.DefaultMasterVolume, reloadedPrefs.MasterVolume);
            Assert.False(reloadedPrefs.IsMuted);
            Assert.Equal(MutePlayerPreferences.DefaultTextSpeedCharsPerSecond, reloadedPrefs.TextSpeedCharsPerSecond);
            Assert.Equal(MutePlayerPreferences.DefaultAutoReadDelaySeconds, reloadedPrefs.AutoReadDelaySeconds);
            Assert.False(reloadedPrefs.SkipUnseenText);
            Assert.False(reloadedPrefs.Fullscreen);
            Assert.False(File.Exists(reloadedPrefs.BackupFilePath));

            // 5. Corrupt / invalid schemaVersion payloads recover to defaults and create exact .bak backup
            foreach (string badPayload in new[] { "null", "{\"schemaVersion\":0}", "{\"schemaVersion\":2}", "{\"schemaVersion\":-1}" })
            {
                if (File.Exists(reloadedPrefs.BackupFilePath))
                    File.Delete(reloadedPrefs.BackupFilePath);

                byte[] corruptBytes = Encoding.UTF8.GetBytes(badPayload);
                File.WriteAllBytes(reloadedPrefs.FilePath, corruptBytes);

                reloadedPrefs.Reload();

                Assert.NotNull(reloadedPrefs.LastLoadError);
                Assert.Equal(MutePlayerPreferences.DefaultMasterVolume, reloadedPrefs.MasterVolume);
                Assert.False(reloadedPrefs.IsMuted);
                Assert.Equal(MutePlayerPreferences.DefaultTextSpeedCharsPerSecond, reloadedPrefs.TextSpeedCharsPerSecond);
                Assert.Equal(MutePlayerPreferences.DefaultAutoReadDelaySeconds, reloadedPrefs.AutoReadDelaySeconds);
                Assert.False(reloadedPrefs.SkipUnseenText);
                Assert.False(reloadedPrefs.Fullscreen);
                Assert.True(File.Exists(reloadedPrefs.BackupFilePath));
                Assert.Equal(corruptBytes, File.ReadAllBytes(reloadedPrefs.BackupFilePath));
            }

            // 6. Seeded 250-iteration slider soak + 8 Save/Reload round-trips
            var rng = new Random(31415);
            string soakDir = Path.Combine(rootDir, "soak");
            var soakPrefs = MutePlayerPreferences.Load(soakDir);
            var soakPlayer = new MuteLivePlayer();
            using var soakAudio = new MuteAudioService(enableHardwareAudio: false);
            int roundTripCount = 0;

            for (int i = 0; i < 250; i++)
            {
                if (i % 17 == 0)
                {
                    soakPrefs.MasterVolume = float.NaN;
                    soakPrefs.TextSpeedCharsPerSecond = double.PositiveInfinity;
                    soakPrefs.AutoReadDelaySeconds = double.NegativeInfinity;
                }
                else if (i % 19 == 0)
                {
                    soakPrefs.MasterVolume = (float)(rng.NextDouble() * 4.0 - 1.5);
                    soakPrefs.TextSpeedCharsPerSecond = rng.NextDouble() * 400.0 - 50.0;
                    soakPrefs.AutoReadDelaySeconds = rng.NextDouble() * 20.0 - 5.0;
                }
                else
                {
                    soakPrefs.MasterVolume = (float)rng.NextDouble();
                    soakPrefs.TextSpeedCharsPerSecond = 10.0 + rng.NextDouble() * 190.0;
                    soakPrefs.AutoReadDelaySeconds = 0.2 + rng.NextDouble() * 9.8;
                }

                soakPrefs.IsMuted = (i & 1) == 0;
                soakPrefs.SkipUnseenText = (i & 2) != 0;
                soakPrefs.Fullscreen = (i & 4) != 0;

                soakPrefs.Sanitize();
                soakPrefs.ApplyToLivePlayer(soakPlayer);
                soakPrefs.ApplyToAudio(soakAudio);

                Assert.True(float.IsFinite(soakPrefs.MasterVolume));
                Assert.InRange(soakPrefs.MasterVolume, 0.0f, 1.0f);
                Assert.True(double.IsFinite(soakPrefs.TextSpeedCharsPerSecond));
                Assert.InRange(soakPrefs.TextSpeedCharsPerSecond, 10.0, 200.0);
                Assert.True(double.IsFinite(soakPrefs.AutoReadDelaySeconds));
                Assert.InRange(soakPrefs.AutoReadDelaySeconds, 0.2, 10.0);

                Assert.True(Math.Abs(soakPlayer.CharsPerSecond - soakPrefs.TextSpeedCharsPerSecond) <= 1e-5);
                Assert.True(Math.Abs(soakPlayer.AutoReadDelaySeconds - soakPrefs.AutoReadDelaySeconds) <= 1e-5);
                Assert.Equal(soakPrefs.SkipUnseenText, soakPlayer.SkipUnseenText);

                Assert.True(float.IsFinite(soakAudio.Volume));
                Assert.InRange(soakAudio.Volume, 0.0f, 1.0f);
                Assert.True(MathF.Abs(soakAudio.Volume - soakPrefs.MasterVolume) <= 0.0001f);
                Assert.Equal(soakPrefs.IsMuted, soakAudio.IsMuted);

                if (i % 31 == 30)
                {
                    roundTripCount++;
                    float expectedVol = soakPrefs.MasterVolume;
                    bool expectedMuted = soakPrefs.IsMuted;
                    double expectedSpeed = soakPrefs.TextSpeedCharsPerSecond;
                    double expectedAuto = soakPrefs.AutoReadDelaySeconds;
                    bool expectedSkip = soakPrefs.SkipUnseenText;
                    bool expectedFs = soakPrefs.Fullscreen;

                    soakPrefs.Save();
                    soakPrefs.Reload();

                    Assert.Null(soakPrefs.LastLoadError);
                    Assert.True(MathF.Abs(soakPrefs.MasterVolume - expectedVol) <= 1e-5f);
                    Assert.Equal(expectedMuted, soakPrefs.IsMuted);
                    Assert.True(Math.Abs(soakPrefs.TextSpeedCharsPerSecond - expectedSpeed) <= 1e-5);
                    Assert.True(Math.Abs(soakPrefs.AutoReadDelaySeconds - expectedAuto) <= 1e-5);
                    Assert.Equal(expectedSkip, soakPrefs.SkipUnseenText);
                    Assert.Equal(expectedFs, soakPrefs.Fullscreen);
                }
            }

            Assert.Equal(8, roundTripCount);
        }
        finally
        {
            TryDeleteDirectory(rootDir);
        }
    }

    [Fact]
    public void DropInSkinAndTextureCache_AddIgnoreRepackAndArchiveSwap_UpdatesSkinAndRetiresGpuHandles()
    {
        string rootDir = CreateTempDir();
        try
        {
            // Stage 1: Fresh disk project (no assets/ui/, no assets/fonts/, Player == null)
            string projDir = Path.Combine(rootDir, "proj");
            string extDir = Path.Combine(rootDir, "ext");
            Directory.CreateDirectory(extDir);

            var proj = MuteProject.CreateNew(projDir, "Dynamic Skin And Cache Test");
            Assert.Null(proj.Settings.Player);

            var skin1 = MutePlayerSkin.Resolve(proj);
            Assert.Null(skin1.StageStyle.TextboxTexturePath);
            Assert.Null(skin1.StageStyle.NameboxTexturePath);
            Assert.Null(skin1.StageStyle.ChoiceIdleTexturePath);
            Assert.Null(skin1.StageStyle.ChoiceHoverTexturePath);
            Assert.Null(skin1.TitleBackgroundPath);
            Assert.Null(skin1.TitleBgmKey);
            Assert.Null(skin1.DialogueFontPath);
            Assert.Null(skin1.WindowIconPath);
            Assert.Equal(MuteStageTheme.StageDialogueBoxTopAccentColor, skin1.StageStyle.AccentColor);

            // Stage 2: Add UI drop-ins + external font, configure missing bg.station_cover -> falls back to ui.title_bg
            Directory.CreateDirectory(proj.UiDirectory);
            WriteSolidPng(Path.Combine(proj.UiDirectory, "textbox.png"), 4, 4, new Rgba32(15, 25, 35, 255));
            WriteSolidPng(Path.Combine(proj.UiDirectory, "title_bg.png"), 8, 4, new Rgba32(45, 55, 65, 255));
            WriteSolidPng(Path.Combine(proj.UiDirectory, "icon.png"), 16, 16, new Rgba32(75, 85, 95, 255));

            string extFontPath = Path.Combine(extDir, "story_ui.ttf");
            File.WriteAllBytes(extFontPath, Encoding.ASCII.GetBytes("STORY-UI-TTF-DATA"));
            proj.CopyExternalFileIntoProject(extFontPath, targetSubfolderRelative: null);

            proj.Settings.Player = new MutePlayerThemeSettings
            {
                TitleBackground = "station_cover",
                DialogueFont = "story_ui",
                AccentHex = "#33CCFF"
            };
            proj.RefreshAssetRegistry();

            var skin2 = MutePlayerSkin.Resolve(proj);
            Assert.Equal(proj.ResolvedAssetPaths["ui.title_bg"], skin2.TitleBackgroundPath);
            Assert.Equal(proj.ResolvedAssetPaths["ui.icon"], skin2.WindowIconPath);
            Assert.Equal(proj.ResolvedAssetPaths["font.story_ui"], skin2.DialogueFontPath);
            Assert.Equal(MuteStageTheme.PackCol(0x33, 0xCC, 0xFF, 0xFF), skin2.StageStyle.AccentColor);

            // Stage 3: Add assets/bg/station_cover.png (12x6), ignore assets/ui/textbox.png, pack v1.mpak
            WriteSolidPng(Path.Combine(proj.BackgroundsDirectory, "station_cover.png"), 12, 6, new Rgba32(100, 150, 200, 255));
            File.WriteAllText(
                proj.MuteIgnoreFilePath,
                MuteIgnoreFilter.GetDefaultMuteIgnoreContent() + "\nassets/ui/textbox.png\n");
            proj.SaveProjectMetadata();
            proj.RefreshAssetRegistry();

            string v1MpakPath = Path.Combine(rootDir, "v1.mpak");
            MuteArchivePacker.PackProject(proj, v1MpakPath);

            var fakeBackend = new FakeTextureCacheBackend();
            var cache = new MuteRendererTextureCache<int>(fakeBackend);

            using var mpakProvider1 = MpakMuteAssetProvider.Open(v1MpakPath, proj.Settings.ArchivePassphrase);
            var projMpak1 = MuteProject.LoadFromAssetProvider(mpakProvider1);
            var skin3 = MutePlayerSkin.Resolve(projMpak1);

            Assert.Equal("mpak://assets/bg/station_cover.png", skin3.TitleBackgroundPath);
            Assert.Null(skin3.StageStyle.TextboxTexturePath);

            cache.SetAssetProvider(mpakProvider1, clearFileCache: true);
            Assert.True(cache.TryGetOrLoadTexture(skin3.TitleBackgroundPath!, out var bgTex));
            Assert.Equal(12, bgTex.Width);
            Assert.Equal(6, bgTex.Height);

            Assert.True(cache.TryGetOrLoadTexture(skin3.WindowIconPath!, out var iconTex));
            Assert.Equal(16, iconTex.Width);
            Assert.Equal(16, iconTex.Height);
            Assert.Equal(2, cache.CachedCount);
            Assert.Equal(2, fakeBackend.CreatedHandles.Count);

            // Stage 4: Clear Player settings, remove title_bg.png, un-ignore & resize textbox.png (16x8), pack v2.mpak & swap provider
            proj.Settings.Player = null;
            File.Delete(Path.Combine(proj.UiDirectory, "title_bg.png"));
            File.WriteAllText(proj.MuteIgnoreFilePath, MuteIgnoreFilter.GetDefaultMuteIgnoreContent());
            WriteSolidPng(Path.Combine(proj.UiDirectory, "textbox.png"), 16, 8, new Rgba32(210, 220, 230, 255));
            proj.SaveProjectMetadata();
            proj.RefreshAssetRegistry();

            string v2MpakPath = Path.Combine(rootDir, "v2.mpak");
            MuteArchivePacker.PackProject(proj, v2MpakPath);

            using var mpakProvider2 = MpakMuteAssetProvider.Open(v2MpakPath, proj.Settings.ArchivePassphrase);
            var projMpak2 = MuteProject.LoadFromAssetProvider(mpakProvider2);

            cache.SetAssetProvider(mpakProvider2, clearFileCache: true);
            Assert.Equal(2, fakeBackend.RetiredHandles.Count);
            Assert.Equal(fakeBackend.CreatedHandles.OrderBy(static h => h), fakeBackend.RetiredHandles.OrderBy(static h => h));
            Assert.Equal(0, cache.CachedCount);

            var skin4 = MutePlayerSkin.Resolve(projMpak2);
            Assert.Null(skin4.TitleBackgroundPath);
            Assert.Equal(MuteStageTheme.StageDialogueBoxTopAccentColor, skin4.StageStyle.AccentColor);
            Assert.Equal("mpak://assets/ui/textbox.png", skin4.StageStyle.TextboxTexturePath);

            Assert.True(cache.TryGetOrLoadTexture(skin4.StageStyle.TextboxTexturePath!, out var textboxTex));
            Assert.Equal(16, textboxTex.Width);
            Assert.Equal(8, textboxTex.Height);
            Assert.Equal(1, cache.CachedCount);
            Assert.Equal(3, fakeBackend.CreatedHandles.Count);
        }
        finally
        {
            TryDeleteDirectory(rootDir);
        }
    }

    private sealed class FakeTextureCacheBackend : IMuteTextureCacheBackend<int>
    {
        private int _nextHandle = 1;

        public List<int> CreatedHandles { get; } = new();
        public List<int> RetiredHandles { get; } = new();

        public bool TryCreateFileTexture(
            IReadOnlyList<MuteMipLevel> mipChain,
            out int handle,
            out ImTextureRef textureRef)
        {
            handle = _nextHandle++;
            CreatedHandles.Add(handle);
            textureRef = default;
            return true;
        }

        public void UpdateFileTextureMipChain(int handle, IReadOnlyList<MuteMipLevel> mipChain)
        {
        }

        public bool TryCreateDynamicTexture(
            int width,
            int height,
            ReadOnlySpan<byte> rgbaPixels,
            out int handle,
            out ImTextureRef textureRef)
        {
            handle = _nextHandle++;
            CreatedHandles.Add(handle);
            textureRef = default;
            return true;
        }

        public void UpdateDynamicTextureRegion(
            int handle,
            int fullWidth,
            int fullHeight,
            ReadOnlySpan<byte> fullRgbaPixels,
            int dirtyX,
            int dirtyY,
            int dirtyWidth,
            int dirtyHeight)
        {
        }

        public void RetireTexture(int handle, bool isBuildingRenderFrame, bool gpuAlreadyIdle)
        {
            RetiredHandles.Add(handle);
        }
    }

    private static IReadOnlyList<MuteDiagnostic> ValidateProjectJson(string json, MuteProject project)
    {
        string[] lines = json.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var parsed = MuteConfigValidator.ParseAndValidateProjectJson(lines, project.ProjectFilePath, project);
        return parsed.Diagnostics;
    }

    private static void WriteSolidPng(string path, int width, int height, Rgba32 color)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var img = new Image<Rgba32>(width, height, color);
        img.SaveAsPng(path);
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MuteEngineTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDirectory(string path)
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
