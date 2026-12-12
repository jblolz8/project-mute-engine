using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MuteEngine.Core.Persistence;
using MuteEngine.Core.Project;

namespace MuteEngine.Core.Packaging;

public sealed class MuteReleaseManifest
{
    public string? Title { get; set; }
    public string? ArchivePath { get; set; }
    public string? Passphrase { get; set; }
    public string? GameId { get; set; }
    public bool? PortableSaves { get; set; }
    public bool? Fullscreen { get; set; }
}

public sealed class MuteReleaseExportOptions
{
    public required string OutputDirectory { get; init; }
    public required string PlayerTemplateDirectory { get; init; }
    public string? ExecutableBaseName { get; init; }
    public bool PortableSaves { get; init; }
    public bool StartFullscreen { get; init; }
    public bool CleanOutputDirectory { get; init; }
}

public sealed record MuteReleaseExportResult(
    bool Succeeded,
    string OutputDirectory,
    string ArchivePath,
    string ManifestPath,
    string ExecutablePath,
    int PackedAssetCount,
    int CopiedRuntimeFileCount,
    string? ErrorMessage = null);

public sealed record MutePackedBuildLaunchRequest(
    string ExecutablePath,
    string WorkingDirectory,
    string Arguments,
    string ArchivePath,
    string ManifestPath);

/// <summary>
/// Headless, zero-.NET-SDK Release Bundle exporter producing self-contained playable folders:
/// <c>&lt;SafeGameTitle&gt;.exe</c> + <c>game.mpak</c> (<c>MPAK200\0</c>) + <c>release.mute.json</c> + runtime companions.
/// </summary>
public static class MuteReleaseExporter
{
    public const string PlayerTemplateExeName = "MuteEngine.Player.exe";
    public const string DefaultArchiveFileName = "game.mpak";
    public const string DefaultManifestFileName = "release.mute.json";
    public const string TestReleaseSubfolderName = "_test_release";

    private static readonly HashSet<string> ExcludedTemplateExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdb",
        ".xml",
        ".bak",
        ".tmp",
        ".mpak"
    };

    private static readonly HashSet<string> ExcludedTemplateRootFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        DefaultManifestFileName,
        DefaultArchiveFileName,
        "player-prefs.json",
        "persistent.json",
        "portable.txt",
        ".portable",
        "user-settings.json"
    };

    private static readonly HashSet<string> ExcludedTemplateRootDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "saves",
        "samples",
        "docs",
        "logs"
    };

    private static readonly JsonSerializerOptions ManifestWriteJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string SanitizeExecutableBaseName(string? rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
            return "MuteGame";

        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(rawTitle.Length);
        bool prevWasSpace = false;

        foreach (char ch in rawTitle.Trim())
        {
            if (Array.IndexOf(invalid, ch) >= 0 || ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
            {
                if (!prevWasSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevWasSpace = true;
                }
                continue;
            }

            if (char.IsControl(ch))
                continue;

            if (char.IsWhiteSpace(ch))
            {
                if (!prevWasSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevWasSpace = true;
                }
                continue;
            }

            sb.Append(ch);
            prevWasSpace = false;
            if (sb.Length >= 64)
                break;
        }

        string cleaned = sb.ToString().Trim().Trim('.');
        while (cleaned.Contains("..", StringComparison.Ordinal))
            cleaned = cleaned.Replace("..", string.Empty, StringComparison.Ordinal).Trim().Trim('.');

        if (string.IsNullOrWhiteSpace(cleaned) || MutePersistenceJson.IsReservedWindowsDeviceName(cleaned))
            return "MuteGame";

        return cleaned;
    }

    public static bool TryValidatePlayerTemplateDirectory(string? templateDirectory, out string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(templateDirectory))
        {
            errorMessage = "Player runtime template directory is not configured. Select a folder containing MuteEngine.Player.exe.";
            return false;
        }

        string fullDir;
        try
        {
            fullDir = Path.GetFullPath(templateDirectory.Trim());
        }
        catch (Exception ex)
        {
            errorMessage = $"Player runtime template path is invalid: {ex.Message}";
            return false;
        }

        if (!Directory.Exists(fullDir))
        {
            errorMessage = $"Player runtime template directory does not exist: '{fullDir}'. Build MuteEngine.Player first or choose a valid template folder.";
            return false;
        }

        string exePath = Path.Combine(fullDir, PlayerTemplateExeName);
        if (!File.Exists(exePath))
        {
            errorMessage = $"Player runtime template directory '{fullDir}' is missing '{PlayerTemplateExeName}'. Build MuteEngine.Player or select a valid runtime template folder.";
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }

    public static string? TryFindDefaultPlayerTemplateDirectory(string? studioBaseDirectory = null)
    {
        string baseDir = !string.IsNullOrWhiteSpace(studioBaseDirectory)
            ? Path.GetFullPath(studioBaseDirectory)
            : Path.GetFullPath(AppContext.BaseDirectory);

        string[] directCandidates =
        [
            Path.Combine(baseDir, "player-template"),
            baseDir
        ];

        foreach (string candidate in directCandidates)
        {
            if (TryValidatePlayerTemplateDirectory(candidate, out _))
                return Path.GetFullPath(candidate);
        }

        // Dev-repo sibling lookup walking up from Studio bin output
        DirectoryInfo? current = new DirectoryInfo(baseDir);
        for (int depth = 0; depth < 7 && current != null; depth++, current = current.Parent)
        {
            string[] siblingCandidates =
            [
                Path.Combine(current.FullName, "src", "MuteEngine.Player", "bin", "Release", "net10.0"),
                Path.Combine(current.FullName, "src", "MuteEngine.Player", "bin", "Debug", "net10.0"),
                Path.Combine(current.FullName, "MuteEngine.Player", "bin", "Release", "net10.0"),
                Path.Combine(current.FullName, "MuteEngine.Player", "bin", "Debug", "net10.0")
            ];

            foreach (string candidate in siblingCandidates)
            {
                if (TryValidatePlayerTemplateDirectory(candidate, out _))
                    return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    public static string GetDefaultReleaseOutputDirectory(MuteProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        string safeName = SanitizeExecutableBaseName(project.Settings.Title);
        return Path.Combine(project.RootDirectory, "build", safeName);
    }

    public static string GetTestPackedBuildDirectory(MuteProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return Path.Combine(project.RootDirectory, "build", TestReleaseSubfolderName);
    }

    public static MuteReleaseExportResult ExportReleaseBundle(
        MuteProject project,
        MuteReleaseExportOptions options)
    {
        if (project == null)
            return Fail("Project cannot be null.");
        if (options == null)
            return Fail("Export options cannot be null.");
        if (project.IsArchiveBacked)
            return Fail("Cannot export a Release Bundle from an archive-backed MuteProject.");

        if (string.IsNullOrWhiteSpace(options.OutputDirectory))
            return Fail("Release output directory cannot be empty.");

        if (!TryValidatePlayerTemplateDirectory(options.PlayerTemplateDirectory, out string templateErr))
            return Fail(templateErr);

        string outputDir;
        string templateDir;
        string projectRoot;
        try
        {
            outputDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.OutputDirectory.Trim()));
            templateDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.PlayerTemplateDirectory.Trim()));
            projectRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.RootDirectory));
        }
        catch (Exception ex)
        {
            return Fail($"Invalid export path: {ex.Message}");
        }

        StringComparison pathCmp = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        string outputPrefix = EnsureTrailingSeparator(outputDir);
        string templatePrefix = EnsureTrailingSeparator(templateDir);
        string? outputRoot = Path.GetPathRoot(outputDir);
        if (options.CleanOutputDirectory &&
            !string.IsNullOrEmpty(outputRoot) &&
            string.Equals(EnsureTrailingSeparator(outputDir), EnsureTrailingSeparator(outputRoot), pathCmp))
        {
            return Fail("Refusing to clean a drive or filesystem root directory during release export.");
        }

        if (string.Equals(outputDir, projectRoot, pathCmp) ||
            projectRoot.StartsWith(outputPrefix, pathCmp))
        {
            return Fail("Release output directory cannot be the project root or a parent of the project directory.");
        }

        if (string.Equals(outputDir, templateDir, pathCmp) ||
            outputDir.StartsWith(templatePrefix, pathCmp) ||
            templateDir.StartsWith(outputPrefix, pathCmp))
        {
            return Fail("Release output directory cannot overlap with the Player runtime template directory.");
        }

        string safeExeBase = SanitizeExecutableBaseName(
            !string.IsNullOrWhiteSpace(options.ExecutableBaseName)
                ? options.ExecutableBaseName
                : project.Settings.Title);
        string targetExePath = Path.Combine(outputDir, safeExeBase + ".exe");
        string archivePath = Path.Combine(outputDir, DefaultArchiveFileName);
        string manifestPath = Path.Combine(outputDir, DefaultManifestFileName);

        try
        {
            if (options.CleanOutputDirectory && Directory.Exists(outputDir))
            {
                // Preserve portable saves inside _test_release when re-testing, while clearing stale binaries/manifests
                CleanDirectoryPreservingSaves(outputDir);
            }

            Directory.CreateDirectory(outputDir);

            // 1. Copy Player runtime template files (renaming MuteEngine.Player.exe -> <SafeGameTitle>.exe & excluding dev clutter)
            int copiedCount = CopyPlayerRuntimeTemplate(templateDir, outputDir, targetExePath);
            if (copiedCount <= 0 || !File.Exists(targetExePath))
            {
                return Fail($"Player runtime template copy produced no executable at '{targetExePath}'.", outputDir);
            }

            // 2. Pack game.mpak (MPAK200\0) excluding outputDir so prior exports never recurse into game.mpak
            int packedCount = MuteArchivePacker.PackProject(project, archivePath, excludeDirectory: outputDir);

            // 3. Write release.mute.json atomically (schema directly consumed by MutePlayerLaunchConfig.Parse)
            var manifest = new MuteReleaseManifest
            {
                Title = string.IsNullOrWhiteSpace(project.Settings.Title) ? safeExeBase : project.Settings.Title.Trim(),
                ArchivePath = DefaultArchiveFileName,
                Passphrase = project.Settings.ArchivePassphrase,
                GameId = MutePersistentStore.SanitizeGameId(project.Settings.Title),
                PortableSaves = options.PortableSaves ? true : null,
                Fullscreen = options.StartFullscreen ? true : null
            };
            string manifestJson = JsonSerializer.Serialize(manifest, ManifestWriteJsonOptions);
            MutePersistenceFiles.WriteTextAtomic(manifestPath, manifestJson);

            return new MuteReleaseExportResult(
                Succeeded: true,
                OutputDirectory: outputDir,
                ArchivePath: archivePath,
                ManifestPath: manifestPath,
                ExecutablePath: targetExePath,
                PackedAssetCount: packedCount,
                CopiedRuntimeFileCount: copiedCount,
                ErrorMessage: null);
        }
        catch (Exception ex)
        {
            return Fail($"Release export failed: {ex.Message}", outputDir);
        }
    }

    public static MutePackedBuildLaunchRequest CreateLaunchRequest(MuteReleaseExportResult exportResult)
    {
        ArgumentNullException.ThrowIfNull(exportResult);
        return new MutePackedBuildLaunchRequest(
            ExecutablePath: exportResult.ExecutablePath,
            WorkingDirectory: exportResult.OutputDirectory,
            Arguments: $"\"{exportResult.ManifestPath}\"",
            ArchivePath: exportResult.ArchivePath,
            ManifestPath: exportResult.ManifestPath);
    }

    private static string EnsureTrailingSeparator(string path) =>
        Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;

    private static int CopyPlayerRuntimeTemplate(string templateDir, string outputDir, string renamedExeDestPath)
    {
        string outputPrefix = EnsureTrailingSeparator(outputDir);
        StringComparison pathCmp = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        int copied = 0;

        foreach (string srcFile in Directory.EnumerateFiles(templateDir, "*", SearchOption.AllDirectories))
        {
            string relPath = Path.GetRelativePath(templateDir, srcFile).Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(relPath))
                continue;

            string[] segments = relPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
                continue;

            bool unsafeSegment = false;
            for (int i = 0; i < segments.Length; i++)
            {
                if (segments[i] is "." or "..")
                {
                    unsafeSegment = true;
                    break;
                }
            }
            if (unsafeSegment)
                continue;

            // Skip excluded top-level dev folders (e.g. saves/, samples/, docs/)
            if (segments.Length > 1 && ExcludedTemplateRootDirNames.Contains(segments[0]))
                continue;

            string fileName = segments[^1];
            string ext = Path.GetExtension(fileName);
            if (ExcludedTemplateExtensions.Contains(ext))
                continue;

            if (fileName.Contains(".vshost.", StringComparison.OrdinalIgnoreCase))
                continue;

            if (segments.Length == 1 && ExcludedTemplateRootFileNames.Contains(fileName))
                continue;

            string destFile;
            if (segments.Length == 1 &&
                string.Equals(fileName, PlayerTemplateExeName, StringComparison.OrdinalIgnoreCase))
            {
                destFile = renamedExeDestPath;
            }
            else
            {
                destFile = Path.GetFullPath(Path.Combine(outputDir, relPath.Replace('/', Path.DirectorySeparatorChar)));
            }

            if (!destFile.StartsWith(outputPrefix, pathCmp))
                continue;

            string? destParent = Path.GetDirectoryName(destFile);
            if (!string.IsNullOrEmpty(destParent))
                Directory.CreateDirectory(destParent);

            File.Copy(srcFile, destFile, overwrite: true);
            copied++;
        }

        return copied;
    }

    private static void CleanDirectoryPreservingSaves(string outputDir)
    {
        foreach (string file in Directory.GetFiles(outputDir))
        {
            try
            {
                File.Delete(file);
            }
            catch
            {
                // Ignore locked file if a prior test process is still closing; File.Copy will surface error if still locked
            }
        }

        foreach (string subDir in Directory.GetDirectories(outputDir))
        {
            string name = Path.GetFileName(subDir);
            if (string.Equals(name, "saves", StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                Directory.Delete(subDir, recursive: true);
            }
            catch
            {
                // Ignore transient cleanup failure
            }
        }
    }

    private static MuteReleaseExportResult Fail(string errorMessage, string outputDir = "") =>
        new(
            Succeeded: false,
            OutputDirectory: outputDir,
            ArchivePath: string.Empty,
            ManifestPath: string.Empty,
            ExecutablePath: string.Empty,
            PackedAssetCount: 0,
            CopiedRuntimeFileCount: 0,
            ErrorMessage: errorMessage);
}
