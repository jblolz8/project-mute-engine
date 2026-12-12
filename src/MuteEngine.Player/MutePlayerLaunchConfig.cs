using System.Text.Json;
using System.Text.Json.Serialization;
using MuteEngine.Core.Persistence;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;

namespace MuteEngine.Player;

public sealed class MuteReleaseManifest
{
    public string? Title { get; set; }
    public string? ArchivePath { get; set; }
    public string? Passphrase { get; set; }
    public string? GameId { get; set; }
    public bool? PortableSaves { get; set; }
    public bool? Fullscreen { get; set; }
}

/// <summary>
/// Parses Standalone Player CLI arguments and optional <c>release.mute.json</c> launch manifests,
/// resolving archive vs. disk boot targets and per-game / portable / custom save directories.
/// </summary>
public sealed class MutePlayerLaunchConfig
{
    public const string ManifestFileName = "release.mute.json";
    public const string DefaultArchiveFileName = "game.mpak";
    public const string DefaultPassphrase = "mute-engine-inhouse-key-2026";
    public const string PortableMarkerFileName = "portable.txt";

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public string? TargetPath { get; init; }
    public bool IsArchive { get; init; }
    public string Passphrase { get; init; } = DefaultPassphrase;
    public string? ManifestTitle { get; init; }
    public string? GameIdOverride { get; init; }
    public bool ForceOpenGl { get; init; }
    public bool CliFullscreen { get; init; }
    public bool ManifestFullscreen { get; init; }
    public bool StartFullscreen => CliFullscreen || ManifestFullscreen;
    public bool PortableSaves { get; init; }
    public string? SaveDirOverride { get; init; }
    public string BaseDirectory { get; init; } = AppContext.BaseDirectory;
    public int? SmokeFrameLimit { get; init; }

    public static MutePlayerLaunchConfig Parse(string[] args, string? baseDirectory = null)
    {
        string resolvedBaseDir = !string.IsNullOrWhiteSpace(baseDirectory)
            ? Path.GetFullPath(baseDirectory)
            : Path.GetFullPath(AppContext.BaseDirectory);

        string? positionalPath = null;
        string? cliPassphrase = null;
        bool forceOpenGl = false;
        bool cliFullscreen = false;
        bool cliPortableSaves = false;
        string? saveDirOverride = null;
        int? smokeFrameLimit = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.IsNullOrWhiteSpace(arg))
                continue;

            if (arg.Equals("--opengl", StringComparison.OrdinalIgnoreCase))
            {
                forceOpenGl = true;
            }
            else if (arg.Equals("--fullscreen", StringComparison.OrdinalIgnoreCase))
            {
                cliFullscreen = true;
            }
            else if (arg.Equals("--portable-saves", StringComparison.OrdinalIgnoreCase))
            {
                cliPortableSaves = true;
            }
            else if ((arg.Equals("--passphrase", StringComparison.OrdinalIgnoreCase) ||
                      arg.Equals("-k", StringComparison.OrdinalIgnoreCase)) &&
                     i + 1 < args.Length)
            {
                cliPassphrase = args[++i];
            }
            else if (arg.Equals("--save-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                saveDirOverride = Path.GetFullPath(args[++i]);
            }
            else if (arg.Equals("--smoke-frames", StringComparison.OrdinalIgnoreCase) &&
                     i + 1 < args.Length &&
                     int.TryParse(args[++i], out int parsedFrames) &&
                     parsedFrames > 0)
            {
                smokeFrameLimit = parsedFrames;
            }
            else if (!arg.StartsWith('-') && positionalPath == null)
            {
                positionalPath = arg;
            }
        }

        string? targetPath = null;
        bool isArchive = false;
        string passphrase = DefaultPassphrase;
        string? manifestTitle = null;
        string? gameIdOverride = null;
        bool manifestPortable = false;
        bool manifestFullscreen = false;
        string portableBaseDir = resolvedBaseDir;

        if (!string.IsNullOrWhiteSpace(positionalPath))
        {
            string fullArg;
            if (Path.IsPathRooted(positionalPath))
            {
                fullArg = Path.GetFullPath(positionalPath);
            }
            else
            {
                string cwdCandidate = Path.GetFullPath(positionalPath);
                string baseCandidate = Path.GetFullPath(Path.Combine(resolvedBaseDir, positionalPath));
                fullArg = (File.Exists(cwdCandidate) || Directory.Exists(cwdCandidate))
                    ? cwdCandidate
                    : baseCandidate;
            }

            if (File.Exists(fullArg))
            {
                string fileName = Path.GetFileName(fullArg);
                if (fileName.Equals(ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
                    (fullArg.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                     !fileName.Equals(MuteProject.ProjectFileName, StringComparison.OrdinalIgnoreCase)))
                {
                    ApplyManifestFile(
                        fullArg,
                        ref targetPath,
                        ref isArchive,
                        ref passphrase,
                        ref manifestTitle,
                        ref gameIdOverride,
                        ref manifestPortable,
                        ref manifestFullscreen,
                        ref portableBaseDir);
                }
                else if (fullArg.EndsWith(".mpak", StringComparison.OrdinalIgnoreCase))
                {
                    targetPath = fullArg;
                    isArchive = true;
                    portableBaseDir = Path.GetDirectoryName(fullArg) ?? resolvedBaseDir;
                }
                else if (fileName.Equals(MuteProject.ProjectFileName, StringComparison.OrdinalIgnoreCase))
                {
                    targetPath = Path.GetDirectoryName(fullArg) ?? fullArg;
                    isArchive = false;
                    portableBaseDir = targetPath;
                }
                else
                {
                    targetPath = fullArg;
                    isArchive = true;
                    portableBaseDir = Path.GetDirectoryName(fullArg) ?? resolvedBaseDir;
                }
            }
            else if (Directory.Exists(fullArg))
            {
                portableBaseDir = fullArg;
                ResolveFromDirectory(
                    fullArg,
                    ref targetPath,
                    ref isArchive,
                    ref passphrase,
                    ref manifestTitle,
                    ref gameIdOverride,
                    ref manifestPortable,
                    ref manifestFullscreen,
                    ref portableBaseDir);
            }
            else
            {
                targetPath = fullArg;
                isArchive = fullArg.EndsWith(".mpak", StringComparison.OrdinalIgnoreCase);
            }
        }
        else
        {
            ResolveFromDirectory(
                resolvedBaseDir,
                ref targetPath,
                ref isArchive,
                ref passphrase,
                ref manifestTitle,
                ref gameIdOverride,
                ref manifestPortable,
                ref manifestFullscreen,
                ref portableBaseDir);
        }

        if (cliPassphrase != null)
            passphrase = cliPassphrase;

        bool hasPortableMarker = File.Exists(Path.Combine(portableBaseDir, PortableMarkerFileName)) ||
                                 File.Exists(Path.Combine(portableBaseDir, ".portable"));

        return new MutePlayerLaunchConfig
        {
            TargetPath = targetPath,
            IsArchive = isArchive,
            Passphrase = passphrase,
            ManifestTitle = manifestTitle,
            GameIdOverride = gameIdOverride,
            ForceOpenGl = forceOpenGl,
            CliFullscreen = cliFullscreen,
            ManifestFullscreen = manifestFullscreen,
            PortableSaves = cliPortableSaves || manifestPortable || hasPortableMarker,
            SaveDirOverride = saveDirOverride,
            BaseDirectory = portableBaseDir,
            SmokeFrameLimit = smokeFrameLimit
        };
    }

    /// <summary>
    /// Computes the initial session fullscreen state without mutating persisted <paramref name="preferences"/>.
    /// CLI <c>--fullscreen</c> applies for the current session only; manifest <c>"fullscreen": true</c>
    /// serves as the first-run default only when <c>player-prefs.json</c> does not yet exist.
    /// </summary>
    public bool ResolveInitialSessionFullscreen(MutePlayerPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (CliFullscreen)
            return true;
        if (preferences.LoadedFromExistingFile)
            return preferences.Fullscreen;
        return ManifestFullscreen || preferences.Fullscreen;
    }

    public (string DataDirectory, string SavesDirectory) ResolveStoragePaths(string gameId)
    {
        string effectiveGameId = !string.IsNullOrWhiteSpace(GameIdOverride) ? GameIdOverride : gameId;

        if (!string.IsNullOrWhiteSpace(SaveDirOverride))
        {
            string customData = Path.GetFullPath(SaveDirOverride);
            return (customData, Path.Combine(customData, "saves"));
        }

        if (PortableSaves)
        {
            string portableSaves = Path.Combine(BaseDirectory, "saves");
            return (portableSaves, portableSaves);
        }

        return (
            MutePersistentStore.GetDefaultGameDataDirectory(effectiveGameId),
            MuteSaveStore.GetDefaultSavesDirectory(effectiveGameId));
    }

    public (IMuteAssetProvider Provider, MuteProject Project, MuteProjectScriptIndex ScriptIndex) OpenProject()
    {
        if (string.IsNullOrWhiteSpace(TargetPath))
        {
            throw new FileNotFoundException(
                $"No playable game package found. Place '{ManifestFileName}' or '{DefaultArchiveFileName}' beside MuteEngine.Player.exe, or pass a .mpak/project path on the command line.");
        }

        if (!IsArchive && !Directory.Exists(TargetPath))
        {
            throw new DirectoryNotFoundException($"Project directory does not exist: '{TargetPath}'.");
        }

        IMuteAssetProvider provider = IsArchive
            ? MpakMuteAssetProvider.Open(TargetPath, Passphrase)
            : new DiskMuteAssetProvider(TargetPath);

        try
        {
            var project = MuteProject.LoadFromAssetProvider(provider);
            if (!string.IsNullOrWhiteSpace(ManifestTitle) &&
                string.IsNullOrWhiteSpace(project.Settings.Title))
            {
                project.Settings.Title = ManifestTitle;
            }

            var scriptIndex = MuteProjectScriptIndex.Build(project);
            return (provider, project, scriptIndex);
        }
        catch
        {
            provider.Dispose();
            throw;
        }
    }

    private static void ResolveFromDirectory(
        string directory,
        ref string? targetPath,
        ref bool isArchive,
        ref string passphrase,
        ref string? manifestTitle,
        ref string? gameIdOverride,
        ref bool manifestPortable,
        ref bool manifestFullscreen,
        ref string portableBaseDir)
    {
        string manifestPath = Path.Combine(directory, ManifestFileName);
        if (File.Exists(manifestPath))
        {
            ApplyManifestFile(
                manifestPath,
                ref targetPath,
                ref isArchive,
                ref passphrase,
                ref manifestTitle,
                ref gameIdOverride,
                ref manifestPortable,
                ref manifestFullscreen,
                ref portableBaseDir);
            return;
        }

        string defaultMpak = Path.Combine(directory, DefaultArchiveFileName);
        if (File.Exists(defaultMpak))
        {
            targetPath = Path.GetFullPath(defaultMpak);
            isArchive = true;
            portableBaseDir = directory;
            return;
        }

        string projectJson = Path.Combine(directory, MuteProject.ProjectFileName);
        if (File.Exists(projectJson))
        {
            targetPath = Path.GetFullPath(directory);
            isArchive = false;
            portableBaseDir = directory;
        }
    }

    private static void ApplyManifestFile(
        string manifestFullPath,
        ref string? targetPath,
        ref bool isArchive,
        ref string passphrase,
        ref string? manifestTitle,
        ref string? gameIdOverride,
        ref bool manifestPortable,
        ref bool manifestFullscreen,
        ref string portableBaseDir)
    {
        string manifestDir = Path.GetDirectoryName(manifestFullPath) ?? AppContext.BaseDirectory;
        portableBaseDir = manifestDir;

        string json = File.ReadAllText(manifestFullPath);
        var manifest = JsonSerializer.Deserialize<MuteReleaseManifest>(json, ManifestJsonOptions)
            ?? throw new InvalidDataException($"Manifest '{manifestFullPath}' deserialized to null.");

        string archiveRel = string.IsNullOrWhiteSpace(manifest.ArchivePath)
            ? DefaultArchiveFileName
            : manifest.ArchivePath.Trim();

        string resolvedArchive = Path.IsPathRooted(archiveRel)
            ? Path.GetFullPath(archiveRel)
            : Path.GetFullPath(Path.Combine(manifestDir, archiveRel.Replace('/', Path.DirectorySeparatorChar)));

        targetPath = resolvedArchive;
        isArchive = !Directory.Exists(resolvedArchive);
        if (!string.IsNullOrEmpty(manifest.Passphrase))
            passphrase = manifest.Passphrase;
        manifestTitle = manifest.Title;
        gameIdOverride = manifest.GameId;
        manifestPortable = manifest.PortableSaves ?? false;
        manifestFullscreen = manifest.Fullscreen ?? false;
    }
}
