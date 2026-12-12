using System.Text.Json;
using System.Text.Json.Serialization;

namespace MuteEngine.Core.Project;

[JsonConverter(typeof(JsonStringEnumConverter<MuteArtExportFormat>))]
public enum MuteArtExportFormat
{
    Png,
    Webp
}

public static class MuteArtExportFormatExtensions
{
    public static string ToExtension(this MuteArtExportFormat format) => format switch
    {
        MuteArtExportFormat.Webp => ".webp",
        _ => ".png"
    };

    public static string ToDisplayName(this MuteArtExportFormat format) => format switch
    {
        MuteArtExportFormat.Webp => "WebP (.webp)",
        _ => "PNG (.png)"
    };
}

public sealed class MutePlayerThemeSettings
{
    public string? TitleBackground { get; set; }
    public string? TitleBgm { get; set; }
    public string? DialogueFont { get; set; }
    public string? DialogueBoxBgHex { get; set; }
    public string? DialogueBoxBorderHex { get; set; }
    public string? AccentHex { get; set; }
    public string? NameplateTextHex { get; set; }
    public string? WindowIcon { get; set; }

    public static bool TryParseHexColor(string? rawHex, out byte r, out byte g, out byte b, out byte a)
    {
        r = g = b = 0;
        a = 255;
        if (string.IsNullOrWhiteSpace(rawHex))
            return false;

        ReadOnlySpan<char> span = rawHex.AsSpan().Trim();
        if (span.Length < 4 || span[0] != '#')
            return false;

        span = span[1..];
        if (span.Length is 3 or 4)
        {
            if (!TryParseHexNibble(span[0], out int rn) ||
                !TryParseHexNibble(span[1], out int gn) ||
                !TryParseHexNibble(span[2], out int bn))
                return false;

            int an = 15;
            if (span.Length == 4 && !TryParseHexNibble(span[3], out an))
                return false;

            r = (byte)((rn << 4) | rn);
            g = (byte)((gn << 4) | gn);
            b = (byte)((bn << 4) | bn);
            a = (byte)((an << 4) | an);
            return true;
        }

        if (span.Length is 6 or 8)
        {
            if (!TryParseHexByte(span[0], span[1], out byte rb) ||
                !TryParseHexByte(span[2], span[3], out byte gb) ||
                !TryParseHexByte(span[4], span[5], out byte bb))
                return false;

            byte ab = 255;
            if (span.Length == 8 && !TryParseHexByte(span[6], span[7], out ab))
                return false;

            r = rb;
            g = gb;
            b = bb;
            a = ab;
            return true;
        }

        return false;
    }

    public static bool TryParseHexColorAbgr(string? rawHex, out uint abgr)
    {
        if (!TryParseHexColor(rawHex, out byte r, out byte g, out byte b, out byte a))
        {
            abgr = 0;
            return false;
        }

        abgr = (uint)(r | (g << 8) | (b << 16) | (a << 24));
        return true;
    }

    public static bool TryResolveTitleBackgroundPath(MuteProject project, string? configured, out string? resolvedPath)
    {
        resolvedPath = null;
        if (project == null || string.IsNullOrWhiteSpace(configured))
            return false;

        string trimmed = configured.Trim();
        if (project.ResolvedAssetPaths.TryGetValue($"bg.{trimmed}", out var bgPath))
        {
            resolvedPath = bgPath;
            return true;
        }
        if (project.ResolvedAssetPaths.TryGetValue($"ui.{trimmed}", out var uiPath))
        {
            resolvedPath = uiPath;
            return true;
        }
        return TryResolveDirectTypedAssetPath(
            project,
            trimmed,
            MuteAssetTypes.IsImageFile,
            static rel => rel.StartsWith("assets/bg/", StringComparison.OrdinalIgnoreCase) ||
                          rel.StartsWith("assets/ui/", StringComparison.OrdinalIgnoreCase),
            out resolvedPath);
    }

    public static bool TryResolveTitleBgmKey(MuteProject project, string? configured, out string? bgmKey)
    {
        bgmKey = null;
        if (project == null || string.IsNullOrWhiteSpace(configured))
            return false;

        string trimmed = configured.Trim();
        if (project.ResolvedAssetPaths.ContainsKey($"bgm.{trimmed}"))
        {
            bgmKey = trimmed;
            return true;
        }
        return false;
    }

    public static bool TryResolveDialogueFontPath(MuteProject project, string? configured, out string? resolvedPath)
    {
        resolvedPath = null;
        if (project == null || string.IsNullOrWhiteSpace(configured))
            return false;

        string trimmed = configured.Trim();
        if (project.ResolvedAssetPaths.TryGetValue($"font.{trimmed}", out var fontPath))
        {
            resolvedPath = fontPath;
            return true;
        }
        return TryResolveDirectTypedAssetPath(
            project,
            trimmed,
            MuteAssetTypes.IsFontFile,
            static rel => rel.StartsWith("assets/fonts/", StringComparison.OrdinalIgnoreCase),
            out resolvedPath);
    }

    public static bool TryResolveWindowIconPath(MuteProject project, string? configured, out string? resolvedPath)
    {
        resolvedPath = null;
        if (project == null || string.IsNullOrWhiteSpace(configured))
            return false;

        string trimmed = configured.Trim();
        if (project.ResolvedAssetPaths.TryGetValue($"ui.{trimmed}", out var uiPath))
        {
            resolvedPath = uiPath;
            return true;
        }
        return TryResolveDirectTypedAssetPath(
            project,
            trimmed,
            MuteAssetTypes.IsImageFile,
            static rel => rel.StartsWith("assets/ui/", StringComparison.OrdinalIgnoreCase),
            out resolvedPath);
    }

    private static bool TryResolveDirectTypedAssetPath(
        MuteProject project,
        string candidatePath,
        Func<string, bool> extensionPredicate,
        Func<string, bool> categoryPrefixPredicate,
        out string? resolvedPath)
    {
        resolvedPath = null;
        if (project.AssetProvider is not { } provider)
            return false;

        if (!provider.TryNormalizeToRelativePath(candidatePath, out string rel) ||
            !extensionPredicate(rel) ||
            !categoryPrefixPredicate(rel) ||
            project.IgnoreFilter.IsIgnored(rel, isDirectory: false) ||
            !provider.FileExists(rel))
        {
            return false;
        }

        resolvedPath = provider.ResolveAssetPath(rel);
        return true;
    }

    private static bool TryParseHexNibble(char c, out int value)
    {
        if (c is >= '0' and <= '9') { value = c - '0'; return true; }
        if (c is >= 'a' and <= 'f') { value = c - 'a' + 10; return true; }
        if (c is >= 'A' and <= 'F') { value = c - 'A' + 10; return true; }
        value = 0;
        return false;
    }

    private static bool TryParseHexByte(char hi, char lo, out byte value)
    {
        if (TryParseHexNibble(hi, out int h) && TryParseHexNibble(lo, out int l))
        {
            value = (byte)((h << 4) | l);
            return true;
        }
        value = 0;
        return false;
    }
}

public sealed class MuteProjectSettings
{
    public string Title { get; set; } = "Untitled Mute VN Project";
    public string Author { get; set; } = "In-House Studio";
    public int BaseWidth { get; set; } = 1280;
    public int BaseHeight { get; set; } = 720;
    public string EntryScript { get; set; } = "scripts/main.mscript";
    public string? EntryStoryline { get; set; }
    public string ArchivePassphrase { get; set; } = "mute-engine-inhouse-key-2026";
    public MuteArtExportFormat ArtExportFormat { get; set; } = MuteArtExportFormat.Png;
    public MutePlayerThemeSettings? Player { get; set; }
}

public sealed class MuteAssetEntry
{
    public required string RelativePath { get; init; }
    public required string FullPath { get; init; }
    public required string Category { get; init; } // "scripts", "bg", "sprites", "bgm", "sfx", "other"
    public required string AssetKey { get; init; } // e.g., "classroom" or "mina/annoyed"
    public required string FileName { get; init; }
    public bool IsDirectory { get; init; }
    public bool IsIgnored { get; init; }
}

public sealed class MuteProject
{
    public const string ProjectFileName = "project.mute.json";
    public const string MuteIgnoreFileName = ".muteignore";

    public string RootDirectory { get; private set; }
    public IMuteAssetProvider? AssetProvider { get; private set; }
    public bool IsArchiveBacked => AssetProvider is { IsReadOnlyArchive: true };
    public MuteProjectSettings Settings { get; set; } = new();
    public MuteIgnoreFilter IgnoreFilter { get; private set; } = MuteIgnoreFilter.Empty;

    public List<MuteAssetEntry> Entries { get; } = new();
    public HashSet<string> BackgroundKeys { get; } = new(StringComparer.Ordinal);
    public HashSet<string> BgmKeys { get; } = new(StringComparer.Ordinal);
    public HashSet<string> SfxKeys { get; } = new(StringComparer.Ordinal);
    public HashSet<string> UiKeys { get; } = new(StringComparer.Ordinal);
    public HashSet<string> FontKeys { get; } = new(StringComparer.Ordinal);
    public HashSet<string> CreditsKeys { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, HashSet<string>> CharacterExpressions { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> ResolvedAssetPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public MuteProject(string rootDirectory)
    {
        RootDirectory = Path.GetFullPath(rootDirectory);
        AssetProvider = new DiskMuteAssetProvider(RootDirectory);
    }

    private MuteProject(IMuteAssetProvider assetProvider)
    {
        AssetProvider = assetProvider ?? throw new ArgumentNullException(nameof(assetProvider));
        RootDirectory = assetProvider is DiskMuteAssetProvider diskProvider
            ? diskProvider.RootDirectory
            : assetProvider.RootId;
    }

    internal bool UsesDiskDirectoryScanning => AssetProvider is null or DiskMuteAssetProvider;

    public string ProjectFilePath => !UsesDiskDirectoryScanning
        ? AssetProvider!.ResolveAssetPath(ProjectFileName)
        : Path.Combine(RootDirectory, ProjectFileName);
    public string ProjectBackupFilePath => ProjectFilePath + ".bak";
    public string MuteIgnoreFilePath => !UsesDiskDirectoryScanning
        ? AssetProvider!.ResolveAssetPath(MuteIgnoreFileName)
        : Path.Combine(RootDirectory, MuteIgnoreFileName);
    public string? LastLoadError { get; private set; }
    public int AssetRegistryVersion { get; private set; }
    public string ScriptsDirectory => Path.Combine(RootDirectory, "scripts");
    public string AssetsDirectory => Path.Combine(RootDirectory, "assets");
    public string BackgroundsDirectory => Path.Combine(AssetsDirectory, "bg");
    public string SpritesDirectory => Path.Combine(AssetsDirectory, "sprites");
    public string BgmDirectory => Path.Combine(AssetsDirectory, "bgm");
    public string SfxDirectory => Path.Combine(AssetsDirectory, "sfx");
    public string UiDirectory => Path.Combine(AssetsDirectory, "ui");
    public string FontsDirectory => Path.Combine(AssetsDirectory, "fonts");

    public string ResolveAssetPath(string relativePath)
    {
        if (AssetProvider != null)
            return AssetProvider.ResolveAssetPath(relativePath);

        string norm = MuteProjectFileOperations.NormalizeRelativePath(relativePath);
        return Path.Combine(RootDirectory, norm.Replace('/', Path.DirectorySeparatorChar));
    }

    public void EnsureFolderStructure()
    {
        ThrowIfArchiveBacked();
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(ScriptsDirectory);
        Directory.CreateDirectory(BackgroundsDirectory);
        Directory.CreateDirectory(SpritesDirectory);
        Directory.CreateDirectory(BgmDirectory);
        Directory.CreateDirectory(SfxDirectory);
    }

    public void SaveProjectMetadata()
    {
        ThrowIfArchiveBacked();
        EnsureFolderStructure();
        string json = SerializeSettingsToJson(Settings);
        File.WriteAllText(ProjectFilePath, json);
    }

    private void ThrowIfArchiveBacked()
    {
        if (IsArchiveBacked)
            throw new InvalidOperationException("Cannot modify or write files on an archive-backed MuteProject.");
    }

    public static string SerializeSettingsToJson(MuteProjectSettings settings)
    {
        return JsonSerializer.Serialize(settings, JsonOptions);
    }

    public bool TryReloadMetadataFromJson(string jsonText, out string? errorMessage)
    {
        try
        {
            var loaded = JsonSerializer.Deserialize<MuteProjectSettings>(jsonText, JsonOptions);
            if (loaded == null)
            {
                errorMessage = "Deserialized project metadata was null.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(loaded.EntryStoryline))
                loaded.EntryStoryline = null;

            Settings = loaded;
            LastLoadError = null;
            errorMessage = null;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public static MuteProject CreateNew(string directoryPath, string? title = null)
    {
        string fullRoot = NormalizeProjectRootPath(directoryPath);
        var project = new MuteProject(fullRoot);
        project.EnsureFolderStructure();

        if (!string.IsNullOrWhiteSpace(title))
        {
            project.Settings.Title = title.Trim();
        }
        else
        {
            string folderTitle = Path.GetFileName(Path.TrimEndingDirectorySeparator(fullRoot));
            if (!string.IsNullOrWhiteSpace(folderTitle))
                project.Settings.Title = folderTitle;
        }

        project.SaveProjectMetadata();

        if (!File.Exists(project.MuteIgnoreFilePath))
        {
            File.WriteAllText(project.MuteIgnoreFilePath, MuteIgnoreFilter.GetDefaultMuteIgnoreContent());
        }

        string? existingScriptRel = TryFindFirstScriptRelativePath(project);
        if (existingScriptRel != null)
        {
            project.Settings.EntryScript = existingScriptRel;
            project.SaveProjectMetadata();
        }
        else
        {
            string entryScriptFull = Path.Combine(project.RootDirectory, project.Settings.EntryScript.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(entryScriptFull)!);
            File.WriteAllText(entryScriptFull, GetMinimalNewProjectScript());
        }

        project.RefreshAssetRegistry();
        return project;
    }

    public static MuteProject LoadExisting(string directoryPath)
    {
        string fullRoot = NormalizeProjectRootPath(directoryPath);
        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException($"Mute project directory does not exist: '{fullRoot}'. Use MuteProject.CreateNew to initialize a new project.");
        }

        var project = new MuteProject(fullRoot);
        project.EnsureFolderStructure();
        project.LoadOrInitializeMetadata();

        string entryScriptFull = Path.Combine(project.RootDirectory, project.Settings.EntryScript.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(entryScriptFull))
        {
            string? existingScriptRel = TryFindFirstScriptRelativePath(project);
            if (existingScriptRel != null)
            {
                project.Settings.EntryScript = existingScriptRel;
                project.SaveProjectMetadata();
            }
        }

        project.RefreshAssetRegistry();
        return project;
    }

    public static MuteProject LoadFromAssetProvider(IMuteAssetProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        var project = new MuteProject(provider);
        if (provider.FileExists(ProjectFileName))
        {
            try
            {
                string json = provider.ReadAllText(ProjectFileName);
                if (!project.TryReloadMetadataFromJson(json, out string? errorMessage))
                {
                    project.LastLoadError = errorMessage;
                    project.Settings = new MuteProjectSettings();
                }
            }
            catch (Exception ex) when (ex is not InvalidDataException and not ObjectDisposedException)
            {
                project.LastLoadError = ex.Message;
                project.Settings = new MuteProjectSettings();
            }
        }

        project.RefreshAssetRegistry();

        string normalizedEntry = MuteProjectFileOperations.NormalizeRelativePath(project.Settings.EntryScript);
        if (string.IsNullOrEmpty(normalizedEntry) || !provider.FileExists(normalizedEntry))
        {
            var fallbackScript = project.Entries
                .Where(e => !e.IsDirectory &&
                            !e.IsIgnored &&
                            e.Category == "scripts" &&
                            MuteAssetTypes.IsScriptFile(e.FileName))
                .OrderBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (fallbackScript != null)
            {
                project.Settings.EntryScript = fallbackScript.RelativePath;
            }
        }

        return project;
    }

    public static MuteProject LoadOrCreate(string directoryPath)
    {
        string fullRoot = NormalizeProjectRootPath(directoryPath);
        var project = new MuteProject(fullRoot);
        project.EnsureFolderStructure();
        project.LoadOrInitializeMetadata();

        string entryScriptFull = Path.Combine(project.RootDirectory, project.Settings.EntryScript.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(entryScriptFull))
        {
            string? existingScriptRel = TryFindFirstScriptRelativePath(project);
            if (existingScriptRel != null)
            {
                project.Settings.EntryScript = existingScriptRel;
                project.SaveProjectMetadata();
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(entryScriptFull)!);
                File.WriteAllText(entryScriptFull, GetDefaultStarterScript());
            }
        }

        project.RefreshAssetRegistry();
        return project;
    }

    private static string NormalizeProjectRootPath(string directoryPath)
    {
        string fullRoot = Path.GetFullPath(directoryPath);
        if (File.Exists(fullRoot) && fullRoot.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            fullRoot = Path.GetDirectoryName(fullRoot) ?? fullRoot;
        }
        return fullRoot;
    }

    private void LoadOrInitializeMetadata()
    {
        if (File.Exists(ProjectFilePath))
        {
            try
            {
                string json = File.ReadAllText(ProjectFilePath);
                Settings = JsonSerializer.Deserialize<MuteProjectSettings>(json, JsonOptions) ?? new MuteProjectSettings();
            }
            catch (Exception ex)
            {
                LastLoadError = ex.Message;
                try
                {
                    File.Copy(ProjectFilePath, ProjectBackupFilePath, overwrite: true);
                }
                catch
                {
                    // Ignore backup write errors on read-only paths
                }
                Settings = new MuteProjectSettings();
            }
        }
        else
        {
            SaveProjectMetadata();
        }
    }

    private static string? TryFindFirstScriptRelativePath(MuteProject project)
    {
        if (!Directory.Exists(project.ScriptsDirectory))
            return null;

        var ignoreFilter = MuteIgnoreFilter.LoadFromProjectRoot(project.RootDirectory);
        foreach (string candidate in Directory.EnumerateFiles(project.ScriptsDirectory, "*" + MuteAssetTypes.ScriptExtension, SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            string rel = Path.GetRelativePath(project.RootDirectory, candidate).Replace('\\', '/');
            if (!ignoreFilter.IsIgnored(rel, isDirectory: false))
                return rel;
        }

        return null;
    }

    public static string GetMinimalNewProjectScript() =>
        """
        // main.mscript
        // Use Up/Down arrow keys in the editor to scrub through each beat live!

        "A brand new story begins here."
        """;

    public static string GetDefaultStarterScript() =>
        """
        // Project Mute Engine - Starter Script
        // Use Up/Down arrow keys in the editor to scrub through each beat live!

        char mina = "Mina"
        char mute = "Mute"

        *bg.classroom transition.dissolve bgm.rain_loop*

        "The rain hasn't stopped since morning."
        "Everyone in the room looks half-asleep."

        mina *expression.annoyed position.left* "You smell like garbage and motor oil."
          *expression.smirk* "What a promising career."
          "Well?/p Are./p You./p Listening?/s ANSWER."

        mute *expression.neutral position.right* "At least the generator is running again."

        mina
          "Idiot."

        *hide.mina sfx.chair*
        "She grabs her bag and heads out into the corridor."

        "What was that?"
        *show.mina position.left expression.annoyed* mute "Are you okay?"
        """;

    public void SaveAsNewProject(string targetDirectory, Action<string>? postCopySetup = null)
    {
        ThrowIfArchiveBacked();
        string destFull = Path.GetFullPath(targetDirectory);
        Directory.CreateDirectory(destFull);

        foreach (string dirPath in Directory.GetDirectories(RootDirectory, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(RootDirectory, dirPath);
            Directory.CreateDirectory(Path.Combine(destFull, rel));
        }

        foreach (string filePath in Directory.GetFiles(RootDirectory, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(RootDirectory, filePath);
            string destFile = Path.Combine(destFull, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
            File.Copy(filePath, destFile, overwrite: true);
        }

        RootDirectory = destFull;
        AssetProvider = new DiskMuteAssetProvider(RootDirectory);
        SaveProjectMetadata();
        postCopySetup?.Invoke(destFull);
        RefreshAssetRegistry();
    }

    public string CopyExternalFileIntoProject(string sourceFilePath, string? targetSubfolderRelative = null)
    {
        ThrowIfArchiveBacked();
        if (!File.Exists(sourceFilePath))
            throw new FileNotFoundException("Dropped file not found.", sourceFilePath);

        string ext = Path.GetExtension(sourceFilePath).ToLowerInvariant();
        string fileName = Path.GetFileName(sourceFilePath);

        string destinationFolder;
        if (!string.IsNullOrWhiteSpace(targetSubfolderRelative))
        {
            destinationFolder = Path.Combine(RootDirectory, targetSubfolderRelative.Replace('/', Path.DirectorySeparatorChar));
        }
        else
        {
            if (MuteAssetTypes.IsScriptFile(ext) || MuteAssetTypes.IsCreditsFile(ext))
                destinationFolder = ScriptsDirectory;
            else if (MuteAssetTypes.IsImageFile(ext))
                destinationFolder = BackgroundsDirectory;
            else if (MuteAssetTypes.IsAudioFile(ext))
                destinationFolder = BgmDirectory;
            else if (MuteAssetTypes.IsFontFile(ext))
                destinationFolder = FontsDirectory;
            else
                destinationFolder = AssetsDirectory;
        }

        Directory.CreateDirectory(destinationFolder);
        string destPath = Path.Combine(destinationFolder, fileName);

        if (!string.Equals(Path.GetFullPath(sourceFilePath), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(sourceFilePath, destPath, overwrite: true);
        }

        RefreshAssetRegistry();
        return destPath;
    }

    public void RefreshAssetRegistry()
    {
        if (AssetProvider is { } provider and not DiskMuteAssetProvider)
        {
            IgnoreFilter = provider.FileExists(MuteIgnoreFileName)
                ? MuteIgnoreFilter.Parse(provider.ReadAllText(MuteIgnoreFileName))
                : MuteIgnoreFilter.Empty;

            ClearAssetRegistryCollections();
            ScanFromAssetProvider(provider);
            AssetRegistryVersion++;
            return;
        }

        EnsureFolderStructure();
        IgnoreFilter = MuteIgnoreFilter.LoadFromProjectRoot(RootDirectory);
        ClearAssetRegistryCollections();

        ScanDirectoryRecursive(RootDirectory);
        AssetRegistryVersion++;
    }

    internal static bool IsExcludedDirectoryName(string name) =>
        name.StartsWith('.') ||
        name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("obj", StringComparison.OrdinalIgnoreCase);

    private void ClearAssetRegistryCollections()
    {
        Entries.Clear();
        BackgroundKeys.Clear();
        BgmKeys.Clear();
        SfxKeys.Clear();
        UiKeys.Clear();
        FontKeys.Clear();
        CreditsKeys.Clear();
        CharacterExpressions.Clear();
        ResolvedAssetPaths.Clear();
    }

    private void ScanFromAssetProvider(IMuteAssetProvider provider)
    {
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sortedFiles = provider.EnumerateFiles()
            .Select(MuteProjectFileOperations.NormalizeRelativePath)
            .Where(p => !string.IsNullOrEmpty(p))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Synthesize virtual directory entries so Entries mirrors disk directory topology
        var dirs = new List<string>();
        foreach (string relFile in sortedFiles)
        {
            string[] segments = relFile.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < segments.Length - 1; i++)
            {
                if (IsExcludedDirectoryName(segments[i]))
                {
                    break;
                }

                string dirRel = string.Join('/', segments, 0, i + 1);
                if (seenDirs.Add(dirRel))
                    dirs.Add(dirRel);
            }
        }

        dirs.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (string relDir in dirs)
        {
            string dirName = Path.GetFileName(relDir);
            bool dirIgnored = IgnoreFilter.IsIgnored(relDir, isDirectory: true);
            Entries.Add(new MuteAssetEntry
            {
                RelativePath = relDir,
                FullPath = provider.ResolveAssetPath(relDir),
                Category = GetCategoryForRelativePath(relDir),
                AssetKey = dirName,
                FileName = dirName,
                IsDirectory = true,
                IsIgnored = dirIgnored
            });
        }

        foreach (string relFile in sortedFiles)
        {
            string[] segments = relFile.Split('/', StringSplitOptions.RemoveEmptyEntries);
            bool insideSkippedDir = false;
            for (int i = 0; i < segments.Length - 1; i++)
            {
                if (IsExcludedDirectoryName(segments[i]))
                {
                    insideSkippedDir = true;
                    break;
                }
            }
            if (insideSkippedDir)
                continue;

            AddScannedFileEntry(relFile, provider.ResolveAssetPath(relFile));
        }
    }

    private void ScanDirectoryRecursive(string currentDir)
    {
        foreach (string subDir in Directory.GetDirectories(currentDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(subDir);
            if (IsExcludedDirectoryName(name))
                continue;

            string relDir = Path.GetRelativePath(RootDirectory, subDir).Replace('\\', '/');
            bool dirIgnored = IgnoreFilter.IsIgnored(relDir, isDirectory: true);
            Entries.Add(new MuteAssetEntry
            {
                RelativePath = relDir,
                FullPath = subDir,
                Category = GetCategoryForRelativePath(relDir),
                AssetKey = Path.GetFileName(subDir),
                FileName = Path.GetFileName(subDir),
                IsDirectory = true,
                IsIgnored = dirIgnored
            });

            ScanDirectoryRecursive(subDir);
        }

        foreach (string file in Directory.GetFiles(currentDir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            string relFile = Path.GetRelativePath(RootDirectory, file).Replace('\\', '/');
            AddScannedFileEntry(relFile, file);
        }
    }

    private void AddScannedFileEntry(string relFile, string fullPath)
    {
        string fileName = Path.GetFileName(relFile);
        string category = GetCategoryForRelativePath(relFile);
        string key = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName).ToLowerInvariant();
        bool fileIgnored = IgnoreFilter.IsIgnored(relFile, isDirectory: false);

        Entries.Add(new MuteAssetEntry
        {
            RelativePath = relFile,
            FullPath = fullPath,
            Category = category,
            AssetKey = key,
            FileName = fileName,
            IsDirectory = false,
            IsIgnored = fileIgnored
        });

        if (!fileIgnored)
            RegisterAssetFile(relFile, fullPath, category, key, ext);
    }

    private void RegisterAssetFile(string relFile, string resolvedPath, string category, string key, string ext)
    {
        if (category == "bg" && MuteAssetTypes.IsImageFile(ext))
        {
            BackgroundKeys.Add(key);
            ResolvedAssetPaths[$"bg.{key}"] = resolvedPath;
        }
        else if (category == "bgm" && MuteAssetTypes.IsAudioFile(ext))
        {
            BgmKeys.Add(key);
            ResolvedAssetPaths[$"bgm.{key}"] = resolvedPath;
        }
        else if (category == "sfx" && MuteAssetTypes.IsAudioFile(ext))
        {
            SfxKeys.Add(key);
            ResolvedAssetPaths[$"sfx.{key}"] = resolvedPath;
        }
        else if (category == "ui" && MuteAssetTypes.IsImageFile(ext))
        {
            UiKeys.Add(key);
            ResolvedAssetPaths[$"ui.{key}"] = resolvedPath;
        }
        else if (category == "fonts" && MuteAssetTypes.IsFontFile(ext))
        {
            FontKeys.Add(key);
            ResolvedAssetPaths[$"font.{key}"] = resolvedPath;
        }
        else if (category == "scripts" && MuteAssetTypes.IsCreditsFile(ext))
        {
            CreditsKeys.Add(key);
            ResolvedAssetPaths[$"credits.{key}"] = resolvedPath;
        }
        else if (category == "sprites" && MuteAssetTypes.IsImageFile(ext))
        {
            // Expect either assets/sprites/<char>/<expr>.png or assets/sprites/<char>_<expr>.png
            string relToSprites = relFile.StartsWith("assets/sprites/", StringComparison.OrdinalIgnoreCase)
                ? relFile["assets/sprites/".Length..]
                : relFile;
            string[] parts = relToSprites.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                string charId = parts[0];
                string exprName = Path.GetFileNameWithoutExtension(parts[^1]);
                if (!CharacterExpressions.TryGetValue(charId, out var set))
                {
                    set = new HashSet<string>(StringComparer.Ordinal);
                    CharacterExpressions[charId] = set;
                }
                set.Add(exprName);
                ResolvedAssetPaths[$"sprite.{charId}.{exprName}"] = resolvedPath;
            }
            else if (parts.Length == 1)
            {
                int underscore = key.IndexOf('_');
                if (underscore > 0 && underscore < key.Length - 1)
                {
                    string charId = key[..underscore];
                    string exprName = key[(underscore + 1)..];
                    if (!CharacterExpressions.TryGetValue(charId, out var set))
                    {
                        set = new HashSet<string>(StringComparer.Ordinal);
                        CharacterExpressions[charId] = set;
                    }
                    set.Add(exprName);
                    ResolvedAssetPaths[$"sprite.{charId}.{exprName}"] = resolvedPath;
                }
            }
        }
    }

    private static string GetCategoryForRelativePath(string relPath)
    {
        if (relPath.Equals("scripts", StringComparison.OrdinalIgnoreCase) ||
            relPath.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase))
            return "scripts";
        if (relPath.Equals("assets/bgm", StringComparison.OrdinalIgnoreCase) ||
            relPath.StartsWith("assets/bgm/", StringComparison.OrdinalIgnoreCase))
            return "bgm";
        if (relPath.Equals("assets/bg", StringComparison.OrdinalIgnoreCase) ||
            relPath.StartsWith("assets/bg/", StringComparison.OrdinalIgnoreCase))
            return "bg";
        if (relPath.Equals("assets/sprites", StringComparison.OrdinalIgnoreCase) ||
            relPath.StartsWith("assets/sprites/", StringComparison.OrdinalIgnoreCase))
            return "sprites";
        if (relPath.Equals("assets/sfx", StringComparison.OrdinalIgnoreCase) ||
            relPath.StartsWith("assets/sfx/", StringComparison.OrdinalIgnoreCase))
            return "sfx";
        if (relPath.Equals("assets/ui", StringComparison.OrdinalIgnoreCase) ||
            relPath.StartsWith("assets/ui/", StringComparison.OrdinalIgnoreCase))
            return "ui";
        if (relPath.Equals("assets/fonts", StringComparison.OrdinalIgnoreCase) ||
            relPath.StartsWith("assets/fonts/", StringComparison.OrdinalIgnoreCase))
            return "fonts";
        return "other";
    }
}
