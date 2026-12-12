using System.Text;

namespace MuteEngine.Core.Project;

public readonly record struct MutePathMoveRecord(
    string OldRelativePath,
    string NewRelativePath,
    string OldFullPath,
    string NewFullPath,
    bool IsDirectory);

public readonly record struct MuteDeletedEntryRecord(
    string RelativePath,
    string FullPath,
    bool IsDirectory);

public static class MuteProjectFileOperations
{
    private static readonly HashSet<string> ProtectedRelativePaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "",
        MuteProject.ProjectFileName,
        MuteProject.ProjectFileName + ".bak",
        MuteProject.MuteIgnoreFileName,
        "scripts",
        "assets",
        "assets/bg",
        "assets/sprites",
        "assets/bgm",
        "assets/sfx"
    };

    public static string NormalizeRelativePath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return string.Empty;

        string normalized = relativePath.Trim().Replace('\\', '/');
        while (normalized.Contains("//", StringComparison.Ordinal))
            normalized = normalized.Replace("//", "/", StringComparison.Ordinal);

        return normalized.Trim('/');
    }

    /// <summary>
    /// Normalizes a project-relative path and strips any leading <c>./</c> prefixes so script
    /// lookups and persistent seen-beat keys use one identical canonical format.
    /// </summary>
    public static string NormalizeCanonicalRelativePath(string? relativePath)
    {
        string normalized = NormalizeRelativePath(relativePath);
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];

        return normalized.Trim('/');
    }

    public static bool IsProtectedRelativePath(string? relativePath)
    {
        string norm = NormalizeRelativePath(relativePath);
        return ProtectedRelativePaths.Contains(norm);
    }

    public static string GetParentRelativePath(string? relativePath)
    {
        string norm = NormalizeRelativePath(relativePath);
        if (string.IsNullOrEmpty(norm))
            return string.Empty;

        int slash = norm.LastIndexOf('/');
        return slash < 0 ? string.Empty : norm[..slash];
    }

    public static bool TryResolveSafeFullPath(MuteProject project, string? relativePath, out string fullPath)
    {
        ArgumentNullException.ThrowIfNull(project);

        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.RootDirectory));
        string norm = NormalizeRelativePath(relativePath);
        if (string.IsNullOrEmpty(norm))
        {
            fullPath = rootFull;
            return true;
        }

        string candidate = Path.GetFullPath(Path.Combine(rootFull, norm.Replace('/', Path.DirectorySeparatorChar)));
        string prefix = rootFull + Path.DirectorySeparatorChar;
        StringComparison cmp = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!candidate.StartsWith(prefix, cmp))
        {
            fullPath = string.Empty;
            return false;
        }

        fullPath = Path.TrimEndingDirectorySeparator(candidate);
        return true;
    }

    public static string ResolveSafeFullPath(MuteProject project, string? relativePath)
    {
        if (!TryResolveSafeFullPath(project, relativePath, out string fullPath))
            throw new InvalidOperationException($"Path '{relativePath}' resolves outside project root.");

        return fullPath;
    }

    public static List<string> FilterTopLevelRelativePaths(IEnumerable<string> relativePaths)
    {
        var distinct = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in relativePaths)
        {
            string norm = NormalizeRelativePath(raw);
            if (!string.IsNullOrEmpty(norm) && seen.Add(norm))
                distinct.Add(norm);
        }

        distinct.Sort((a, b) => a.Length.CompareTo(b.Length));

        var topLevel = new List<string>(distinct.Count);
        foreach (string candidate in distinct)
        {
            bool hasSelectedAncestor = false;
            foreach (string existing in topLevel)
            {
                if (candidate.StartsWith(existing + "/", StringComparison.OrdinalIgnoreCase))
                {
                    hasSelectedAncestor = true;
                    break;
                }
            }

            if (!hasSelectedAncestor)
                topLevel.Add(candidate);
        }

        return topLevel;
    }

    public static string SanitizeSnakeCaseName(
        string? rawName,
        bool isDirectory,
        string? preserveExtensionIfMissing = null)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return string.Empty;

        string trimmed = rawName.Trim().Trim('/', '\\');
        if (string.IsNullOrWhiteSpace(trimmed))
            return string.Empty;

        char[] invalidChars = Path.GetInvalidFileNameChars();

        if (isDirectory)
        {
            string folderStem = CleanStemToSnakeCase(trimmed, invalidChars);
            return folderStem;
        }

        string ext = Path.GetExtension(trimmed);
        string rawStem = string.IsNullOrEmpty(ext)
            ? trimmed
            : Path.GetFileNameWithoutExtension(trimmed);

        if (string.IsNullOrEmpty(ext) && !string.IsNullOrEmpty(preserveExtensionIfMissing))
        {
            ext = preserveExtensionIfMissing;
        }

        string cleanStem = CleanStemToSnakeCase(rawStem, invalidChars);
        if (string.IsNullOrEmpty(cleanStem))
            return string.Empty;

        string cleanExt = string.IsNullOrEmpty(ext)
            ? string.Empty
            : "." + CleanExtension(ext.TrimStart('.'), invalidChars);

        return cleanStem + cleanExt;
    }

    private static string CleanStemToSnakeCase(string input, char[] invalidChars)
    {
        var sb = new StringBuilder(input.Length);
        bool prevUnderscore = false;

        foreach (char ch in input)
        {
            bool isInvalid = Array.IndexOf(invalidChars, ch) >= 0 ||
                             char.IsWhiteSpace(ch) ||
                             ch is '-' or '.' or '*' or '/' or '\\';
            if (isInvalid || ch == '_')
            {
                if (!prevUnderscore && sb.Length > 0)
                {
                    sb.Append('_');
                    prevUnderscore = true;
                }
            }
            else
            {
                sb.Append(char.ToLowerInvariant(ch));
                prevUnderscore = false;
            }
        }

        while (sb.Length > 0 && sb[^1] == '_')
            sb.Length--;

        return sb.ToString();
    }

    private static string CleanExtension(string extWithoutDot, char[] invalidChars)
    {
        var sb = new StringBuilder(extWithoutDot.Length);
        foreach (char ch in extWithoutDot)
        {
            if (Array.IndexOf(invalidChars, ch) < 0 && !char.IsWhiteSpace(ch) && ch is not '*' and not '/' and not '\\')
                sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    public static (string FileName, string FullPath) GenerateUniqueChildPath(
        string parentDirFullPath,
        string desiredName,
        bool isDirectory)
    {
        Directory.CreateDirectory(parentDirFullPath);

        string candidateFull = Path.Combine(parentDirFullPath, desiredName);
        if (!PathExistsOnDisk(candidateFull))
            return (desiredName, candidateFull);

        string ext = isDirectory ? string.Empty : Path.GetExtension(desiredName);
        string stem = isDirectory ? desiredName : Path.GetFileNameWithoutExtension(desiredName);

        // Strip trailing _N suffix only if the base stem itself already exists in the same folder
        string rootStem = stem;
        int lastUnderscore = stem.LastIndexOf('_');
        if (lastUnderscore > 0 && lastUnderscore < stem.Length - 1)
        {
            string suffix = stem[(lastUnderscore + 1)..];
            if (int.TryParse(suffix, out int parsedNum) && parsedNum >= 2)
            {
                string maybeBase = stem[..lastUnderscore];
                string maybeBasePath = Path.Combine(parentDirFullPath, maybeBase + ext);
                if (PathExistsOnDisk(maybeBasePath))
                    rootStem = maybeBase;
            }
        }

        for (int counter = 2; counter < 10_000; counter++)
        {
            string numberedName = $"{rootStem}_{counter}{ext}";
            string numberedFull = Path.Combine(parentDirFullPath, numberedName);
            if (!PathExistsOnDisk(numberedFull))
                return (numberedName, numberedFull);
        }

        string guidFallback = $"{rootStem}_{Guid.NewGuid().ToString("N")[..6]}{ext}";
        return (guidFallback, Path.Combine(parentDirFullPath, guidFallback));
    }

    public static bool TryGetDslInfo(
        MuteProject project,
        MuteAssetEntry entry,
        out string bareToken,
        out string wrappedDirective)
    {
        bareToken = string.Empty;
        wrappedDirective = string.Empty;

        if (entry == null || entry.IsDirectory || entry.IsIgnored)
            return false;

        string ext = Path.GetExtension(entry.FileName).ToLowerInvariant();
        if (entry.Category == "bg" && MuteAssetTypes.IsImageFile(ext))
        {
            bareToken = $"bg.{entry.AssetKey}";
            wrappedDirective = $"*{bareToken}*";
            return true;
        }

        if (entry.Category == "bgm" && MuteAssetTypes.IsAudioFile(ext))
        {
            bareToken = $"bgm.{entry.AssetKey}";
            wrappedDirective = $"*{bareToken}*";
            return true;
        }

        if (entry.Category == "sfx" && MuteAssetTypes.IsAudioFile(ext))
        {
            bareToken = $"sfx.{entry.AssetKey}";
            wrappedDirective = $"*{bareToken}*";
            return true;
        }

        if (entry.Category == "sprites" && MuteAssetTypes.IsImageFile(ext))
        {
            string relToSprites = entry.RelativePath.StartsWith("assets/sprites/", StringComparison.OrdinalIgnoreCase)
                ? entry.RelativePath["assets/sprites/".Length..]
                : entry.RelativePath;
            string[] parts = relToSprites.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                string charId = parts[0];
                string exprName = Path.GetFileNameWithoutExtension(parts[^1]);
                bareToken = $"show.{charId} expression.{exprName}";
                wrappedDirective = $"*{bareToken}*";
                return true;
            }

            if (parts.Length == 1)
            {
                int underscore = entry.AssetKey.IndexOf('_');
                if (underscore > 0 && underscore < entry.AssetKey.Length - 1)
                {
                    string charId = entry.AssetKey[..underscore];
                    string exprName = entry.AssetKey[(underscore + 1)..];
                    bareToken = $"show.{charId} expression.{exprName}";
                    wrappedDirective = $"*{bareToken}*";
                    return true;
                }
            }
        }

        return false;
    }

    public static bool IsColumnInsideDirectiveBlock(string lineText, int col)
    {
        if (string.IsNullOrEmpty(lineText))
            return false;

        int clampedCol = Math.Clamp(col, 0, lineText.Length);
        var tokens = Scripting.MuteLexer.TokenizeLine(lineText, 0);
        int openAsteriskCol = -1;

        foreach (var tok in tokens)
        {
            if (tok.Kind == Scripting.MuteTokenKind.DirectiveDelimiter)
            {
                if (openAsteriskCol < 0)
                {
                    openAsteriskCol = tok.StartCol;
                }
                else
                {
                    if (clampedCol > openAsteriskCol && clampedCol <= tok.StartCol)
                        return true;
                    openAsteriskCol = -1;
                }
            }
            else if (tok.Kind == Scripting.MuteTokenKind.UnclosedDirective)
            {
                if (openAsteriskCol >= 0 && clampedCol > openAsteriskCol)
                    return true;
                openAsteriskCol = -1;
            }
        }

        return false;
    }

    public static string FormatDslInsertionForLine(string? lineText, int col, IReadOnlyList<string> bareTokens)
    {
        if (bareTokens == null || bareTokens.Count == 0)
            return string.Empty;

        string safeLine = lineText ?? string.Empty;
        int clampedCol = Math.Clamp(col, 0, safeLine.Length);
        string joinedTokens = string.Join(" ", bareTokens);

        bool insideDirective = IsColumnInsideDirectiveBlock(safeLine, clampedCol);
        char? prevChar = clampedCol > 0 ? safeLine[clampedCol - 1] : null;
        char? nextChar = clampedCol < safeLine.Length ? safeLine[clampedCol] : null;

        if (insideDirective)
        {
            bool needLeadingSpace = prevChar.HasValue && prevChar.Value != '*' && !char.IsWhiteSpace(prevChar.Value);
            bool needTrailingSpace = nextChar.HasValue && nextChar.Value != '*' && !char.IsWhiteSpace(nextChar.Value);
            return $"{(needLeadingSpace ? " " : "")}{joinedTokens}{(needTrailingSpace ? " " : "")}";
        }
        else
        {
            string block = $"*{joinedTokens}*";
            bool needLeadingSpace = prevChar.HasValue && !char.IsWhiteSpace(prevChar.Value);
            bool needTrailingSpace = nextChar.HasValue && !char.IsWhiteSpace(nextChar.Value);
            return $"{(needLeadingSpace ? " " : "")}{block}{(needTrailingSpace ? " " : "")}";
        }
    }

    public static (string RelativePath, string FullPath) CreateNewFolder(
        MuteProject project,
        string? parentRelativePath,
        string baseFolderName = "new_folder")
    {
        string targetDirRel = ResolveDirectoryTargetRelative(project, parentRelativePath, defaultRel: "assets");
        string parentFull = ResolveSafeFullPath(project, targetDirRel);
        string cleanName = SanitizeSnakeCaseName(baseFolderName, isDirectory: true);
        if (string.IsNullOrEmpty(cleanName))
            cleanName = "new_folder";

        var (_, createdFull) = GenerateUniqueChildPath(parentFull, cleanName, isDirectory: true);
        Directory.CreateDirectory(createdFull);
        project.RefreshAssetRegistry();

        string createdRel = Path.GetRelativePath(project.RootDirectory, createdFull).Replace('\\', '/');
        return (createdRel, createdFull);
    }

    public static (string RelativePath, string FullPath) CreateNewScript(
        MuteProject project,
        string? preferredFolderRelative = null,
        string? desiredScriptName = null)
    {
        string candidateDirRel = ResolveDirectoryTargetRelative(project, preferredFolderRelative, defaultRel: "scripts");
        if (!candidateDirRel.Equals("scripts", StringComparison.OrdinalIgnoreCase) &&
            !candidateDirRel.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase))
        {
            candidateDirRel = "scripts";
        }

        string parentFull = ResolveSafeFullPath(project, candidateDirRel);
        string rawDesired = string.IsNullOrWhiteSpace(desiredScriptName) ? "new_script.mscript" : desiredScriptName;
        bool isCreditsRequested = MuteAssetTypes.IsCreditsFile(rawDesired.Trim());
        string targetExt = isCreditsRequested ? MuteAssetTypes.CreditsExtension : MuteAssetTypes.ScriptExtension;

        string cleanFileName = SanitizeSnakeCaseName(
            rawDesired,
            isDirectory: false,
            preserveExtensionIfMissing: targetExt);

        if (string.IsNullOrEmpty(cleanFileName))
            cleanFileName = (isCreditsRequested ? "credits" : "new_script") + targetExt;
        if (!cleanFileName.EndsWith(targetExt, StringComparison.OrdinalIgnoreCase))
            cleanFileName = Path.ChangeExtension(cleanFileName, targetExt);

        var (uniqueFileName, createdFull) = GenerateUniqueChildPath(parentFull, cleanFileName, isDirectory: false);
        string initialText = isCreditsRequested
            ? $"// {uniqueFileName}\n*speed.60*\n\n# CREDITS\n\nDirector: {project.Settings.Author}\n\nThank you for playing!\n"
            : $"// {uniqueFileName}\n\nchar mina = \"Mina\"\n\nmina \"Hello.\"\n";
        File.WriteAllText(createdFull, initialText);
        project.RefreshAssetRegistry();

        string createdRel = Path.GetRelativePath(project.RootDirectory, createdFull).Replace('\\', '/');
        return (createdRel, createdFull);
    }

    public static bool TryRenameEntry(
        MuteProject project,
        string relativePath,
        string newRawName,
        out MutePathMoveRecord moveRecord,
        out string errorMessage)
    {
        moveRecord = default;
        errorMessage = string.Empty;

        string normOldRel = NormalizeRelativePath(relativePath);
        if (string.IsNullOrEmpty(normOldRel) || IsProtectedRelativePath(normOldRel))
        {
            errorMessage = $"Cannot rename protected project path '{normOldRel}'.";
            return false;
        }

        string oldFull = ResolveSafeFullPath(project, normOldRel);
        bool isDirectory = Directory.Exists(oldFull);
        bool isFile = !isDirectory && File.Exists(oldFull);
        if (!isDirectory && !isFile)
        {
            errorMessage = $"Item '{normOldRel}' no longer exists on disk.";
            return false;
        }

        string oldExt = isDirectory ? string.Empty : Path.GetExtension(oldFull);
        string sanitizedNewName = SanitizeSnakeCaseName(
            newRawName,
            isDirectory: isDirectory,
            preserveExtensionIfMissing: oldExt);

        if (string.IsNullOrEmpty(sanitizedNewName))
        {
            errorMessage = "New name cannot be empty.";
            return false;
        }

        string oldFileName = Path.GetFileName(oldFull);
        if (string.Equals(oldFileName, sanitizedNewName, StringComparison.Ordinal))
        {
            string sameRel = Path.GetRelativePath(project.RootDirectory, oldFull).Replace('\\', '/');
            moveRecord = new MutePathMoveRecord(sameRel, sameRel, oldFull, oldFull, isDirectory);
            return true;
        }

        string parentFull = Path.GetDirectoryName(oldFull)!;
        string newFull = Path.Combine(parentFull, sanitizedNewName);
        string newRel = Path.GetRelativePath(project.RootDirectory, newFull).Replace('\\', '/');

        if (IsProtectedRelativePath(newRel))
        {
            errorMessage = $"'{sanitizedNewName}' conflicts with a protected project path.";
            return false;
        }

        bool isCaseOnlyRename = string.Equals(oldFull, newFull, StringComparison.OrdinalIgnoreCase);
        if (!isCaseOnlyRename && PathExistsOnDisk(newFull))
        {
            errorMessage = $"An item named '{sanitizedNewName}' already exists in this folder.";
            return false;
        }

        try
        {
            if (isDirectory)
            {
                if (isCaseOnlyRename)
                {
                    string tempHop = Path.Combine(parentFull, $"__mute_rename_tmp_{Guid.NewGuid():N}");
                    Directory.Move(oldFull, tempHop);
                    Directory.Move(tempHop, newFull);
                }
                else
                {
                    Directory.Move(oldFull, newFull);
                }
            }
            else
            {
                if (isCaseOnlyRename)
                {
                    string tempHop = Path.Combine(parentFull, $"__mute_rename_tmp_{Guid.NewGuid():N}{oldExt}");
                    File.Move(oldFull, tempHop);
                    File.Move(tempHop, newFull);
                }
                else
                {
                    File.Move(oldFull, newFull);
                }
            }
        }
        catch (Exception ex)
        {
            errorMessage = $"Rename failed: {ex.Message}";
            return false;
        }

        moveRecord = new MutePathMoveRecord(normOldRel, newRel, oldFull, newFull, isDirectory);
        SyncEntryScriptAfterMoves(project, [moveRecord]);
        project.RefreshAssetRegistry();
        return true;
    }

    public static bool CanMoveEntryToFolder(
        MuteProject project,
        string sourceRelativePath,
        string targetFolderRelativePath)
    {
        string srcNorm = NormalizeRelativePath(sourceRelativePath);
        string dstNorm = NormalizeRelativePath(targetFolderRelativePath);

        if (string.IsNullOrEmpty(srcNorm) || IsProtectedRelativePath(srcNorm))
            return false;

        string srcFull;
        string dstFull;
        try
        {
            srcFull = ResolveSafeFullPath(project, srcNorm);
            dstFull = ResolveSafeFullPath(project, dstNorm);
        }
        catch
        {
            return false;
        }

        if (!Directory.Exists(dstFull))
            return false;

        bool srcIsDir = Directory.Exists(srcFull);
        bool srcIsFile = !srcIsDir && File.Exists(srcFull);
        if (!srcIsDir && !srcIsFile)
            return false;

        string currentParent = GetParentRelativePath(srcNorm);
        if (string.Equals(currentParent, dstNorm, StringComparison.OrdinalIgnoreCase))
            return false;

        if (srcIsDir)
        {
            if (string.Equals(dstNorm, srcNorm, StringComparison.OrdinalIgnoreCase) ||
                dstNorm.StartsWith(srcNorm + "/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    public static List<MutePathMoveRecord> MoveEntries(
        MuteProject project,
        IReadOnlyList<string> sourceRelativePaths,
        string targetFolderRelativePath)
    {
        var moved = new List<MutePathMoveRecord>();
        if (sourceRelativePaths == null || sourceRelativePaths.Count == 0)
            return moved;

        string dstNorm = NormalizeRelativePath(targetFolderRelativePath);
        string dstFull = ResolveSafeFullPath(project, dstNorm);
        if (!Directory.Exists(dstFull))
            return moved;

        foreach (string srcRel in FilterTopLevelRelativePaths(sourceRelativePaths))
        {
            try
            {
                if (!CanMoveEntryToFolder(project, srcRel, dstNorm))
                    continue;

                string srcFull = ResolveSafeFullPath(project, srcRel);
                bool isDir = Directory.Exists(srcFull);
                string desiredName = Path.GetFileName(srcFull);
                var (_, uniqueDestFull) = GenerateUniqueChildPath(dstFull, desiredName, isDir);
                string newRel = Path.GetRelativePath(project.RootDirectory, uniqueDestFull).Replace('\\', '/');

                if (IsProtectedRelativePath(newRel))
                    continue;

                if (isDir)
                    Directory.Move(srcFull, uniqueDestFull);
                else
                    File.Move(srcFull, uniqueDestFull);

                moved.Add(new MutePathMoveRecord(srcRel, newRel, srcFull, uniqueDestFull, isDir));
            }
            catch
            {
                // Continue moving remaining items; completed items are still synced below.
            }
        }

        if (moved.Count > 0)
        {
            SyncEntryScriptAfterMoves(project, moved);
            project.RefreshAssetRegistry();
        }

        return moved;
    }

    public static List<string> CopyEntries(
        MuteProject project,
        IReadOnlyList<string> sourceRelativePaths,
        string targetFolderRelativePath)
    {
        var createdRels = new List<string>();
        if (sourceRelativePaths == null || sourceRelativePaths.Count == 0)
            return createdRels;

        string dstNorm = NormalizeRelativePath(targetFolderRelativePath);
        string dstFull;
        try
        {
            dstFull = ResolveSafeFullPath(project, dstNorm);
            Directory.CreateDirectory(dstFull);
        }
        catch
        {
            return createdRels;
        }

        foreach (string srcRel in FilterTopLevelRelativePaths(sourceRelativePaths))
        {
            try
            {
                if (string.Equals(srcRel, MuteProject.ProjectFileName, StringComparison.OrdinalIgnoreCase))
                    continue;

                string srcFull = ResolveSafeFullPath(project, srcRel);
                bool isDir = Directory.Exists(srcFull);
                bool isFile = !isDir && File.Exists(srcFull);
                if (!isDir && !isFile)
                    continue;

                if (isDir && (string.Equals(dstNorm, srcRel, StringComparison.OrdinalIgnoreCase) ||
                              dstNorm.StartsWith(srcRel + "/", StringComparison.OrdinalIgnoreCase)))
                {
                    // When copying a folder into itself (e.g. Copy + Paste with folder itself selected), paste next to it instead!
                    string fallbackParentRel = GetParentRelativePath(srcRel);
                    string fallbackParentFull = ResolveSafeFullPath(project, fallbackParentRel);
                    var (_, siblingCopyFull) = GenerateUniqueChildPath(fallbackParentFull, Path.GetFileName(srcFull), isDirectory: true);
                    CopyDirectoryRecursive(srcFull, siblingCopyFull);
                    createdRels.Add(Path.GetRelativePath(project.RootDirectory, siblingCopyFull).Replace('\\', '/'));
                    continue;
                }

                var (_, destFull) = GenerateUniqueChildPath(dstFull, Path.GetFileName(srcFull), isDir);
                if (isDir)
                    CopyDirectoryRecursive(srcFull, destFull);
                else
                    File.Copy(srcFull, destFull, overwrite: false);

                createdRels.Add(Path.GetRelativePath(project.RootDirectory, destFull).Replace('\\', '/'));
            }
            catch
            {
                // Continue copying remaining items; completed items still refresh registry below.
            }
        }

        if (createdRels.Count > 0)
            project.RefreshAssetRegistry();

        return createdRels;
    }

    public static List<string> DuplicateEntries(
        MuteProject project,
        IReadOnlyList<string> sourceRelativePaths)
    {
        var createdRels = new List<string>();
        if (sourceRelativePaths == null || sourceRelativePaths.Count == 0)
            return createdRels;

        foreach (string srcRel in FilterTopLevelRelativePaths(sourceRelativePaths))
        {
            try
            {
                if (IsProtectedRelativePath(srcRel))
                    continue;

                string srcFull = ResolveSafeFullPath(project, srcRel);
                bool isDir = Directory.Exists(srcFull);
                bool isFile = !isDir && File.Exists(srcFull);
                if (!isDir && !isFile)
                    continue;

                string parentFull = Path.GetDirectoryName(srcFull)!;
                var (_, destFull) = GenerateUniqueChildPath(parentFull, Path.GetFileName(srcFull), isDir);

                if (isDir)
                    CopyDirectoryRecursive(srcFull, destFull);
                else
                    File.Copy(srcFull, destFull, overwrite: false);

                createdRels.Add(Path.GetRelativePath(project.RootDirectory, destFull).Replace('\\', '/'));
            }
            catch
            {
                // Continue duplicating remaining items; completed items still refresh registry below.
            }
        }

        if (createdRels.Count > 0)
            project.RefreshAssetRegistry();

        return createdRels;
    }

    public static List<MuteDeletedEntryRecord> DeleteEntries(
        MuteProject project,
        IReadOnlyList<string> targetRelativePaths,
        Func<string, bool, bool>? customTrashHandler = null)
    {
        var deleted = new List<MuteDeletedEntryRecord>();
        if (targetRelativePaths == null || targetRelativePaths.Count == 0)
            return deleted;

        foreach (string rel in FilterTopLevelRelativePaths(targetRelativePaths))
        {
            try
            {
                if (IsProtectedRelativePath(rel))
                    continue;

                string full = ResolveSafeFullPath(project, rel);
                bool isDir = Directory.Exists(full);
                bool isFile = !isDir && File.Exists(full);
                if (!isDir && !isFile)
                    continue;

                bool removed = false;
                if (customTrashHandler != null)
                {
                    removed = customTrashHandler(full, isDir);
                }
                else
                {
                    if (isDir)
                        Directory.Delete(full, recursive: true);
                    else
                        File.Delete(full);
                    removed = true;
                }

                if (removed)
                    deleted.Add(new MuteDeletedEntryRecord(rel, full, isDir));
            }
            catch
            {
                // Continue deleting remaining items; completed deletions still refresh registry below.
            }
        }

        if (deleted.Count > 0)
            project.RefreshAssetRegistry();

        return deleted;
    }

    private static string ResolveDirectoryTargetRelative(MuteProject project, string? candidateRelativePath, string defaultRel)
    {
        string norm = NormalizeRelativePath(candidateRelativePath);
        if (string.IsNullOrEmpty(norm))
            return defaultRel;

        try
        {
            string full = ResolveSafeFullPath(project, norm);
            if (Directory.Exists(full))
                return norm;
            if (File.Exists(full))
            {
                string parentRel = GetParentRelativePath(norm);
                return string.IsNullOrEmpty(parentRel) ? defaultRel : parentRel;
            }
        }
        catch
        {
            // Fall back to default folder
        }

        return defaultRel;
    }

    private static void SyncEntryScriptAfterMoves(MuteProject project, IReadOnlyList<MutePathMoveRecord> moves)
    {
        string entryNorm = NormalizeRelativePath(project.Settings.EntryScript);
        if (string.IsNullOrEmpty(entryNorm))
            return;

        bool updated = false;
        foreach (var move in moves)
        {
            if (!move.IsDirectory && string.Equals(entryNorm, move.OldRelativePath, StringComparison.OrdinalIgnoreCase))
            {
                project.Settings.EntryScript = move.NewRelativePath;
                entryNorm = move.NewRelativePath;
                updated = true;
            }
            else if (move.IsDirectory && entryNorm.StartsWith(move.OldRelativePath + "/", StringComparison.OrdinalIgnoreCase))
            {
                string suffix = entryNorm[(move.OldRelativePath.Length + 1)..];
                project.Settings.EntryScript = $"{move.NewRelativePath}/{suffix}";
                entryNorm = project.Settings.EntryScript;
                updated = true;
            }
        }

        if (updated && File.Exists(project.ProjectFilePath))
        {
            project.SaveProjectMetadata();
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);

        foreach (string dirPath in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(sourceDir, dirPath);
            Directory.CreateDirectory(Path.Combine(destinationDir, rel));
        }

        foreach (string filePath in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(sourceDir, filePath);
            string destFile = Path.Combine(destinationDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
            File.Copy(filePath, destFile, overwrite: true);
        }
    }

    private static bool PathExistsOnDisk(string fullPath) =>
        File.Exists(fullPath) || Directory.Exists(fullPath);
}
