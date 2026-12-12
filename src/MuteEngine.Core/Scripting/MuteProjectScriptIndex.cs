using MuteEngine.Core.Project;

namespace MuteEngine.Core.Scripting;

public sealed record MuteStorylineLocation(
    string Name,
    string FilePath,
    string RelativePath,
    int HeaderLine,
    int NameCol);

public sealed record MuteGlobalVariableSymbol(
    string Name,
    string FilePath,
    int Line,
    int Column,
    MuteExpr Expression,
    MuteExprType InferredType,
    MuteValue InitialValue);

/// <summary>
/// Project-wide index of all non-ignored <c>.mscript</c> files, resolving <c>global char</c>,
/// <c>global &lt;var&gt; = &lt;expr&gt;</c>, and <c>storyline "..."</c> declarations across scripts.
/// Supports in-memory open editor tab overrides so unsaved edits update cross-file symbols live.
/// </summary>
public sealed class MuteProjectScriptIndex
{
    private sealed record CachedDiskScript(
        DateTime LastWriteUtc,
        long Length,
        string[] Lines,
        MuteParsedScript RawParsed);

    private sealed record CachedDiskText(
        DateTime LastWriteUtc,
        long Length,
        string[] Lines);

    private readonly MuteProject _project;
    private readonly Dictionary<string, IReadOnlyList<string>> _openBuffers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<MuteDiagnostic>> _crossFileDiagnostics = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (MuteParsedScript Parsed, int NonAssetDiagnosticCount)> _parsedCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedDiskScript> _diskScriptCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedDiskText> _diskTextCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _scriptPaths = new();
    private readonly int _assetRegistryVersion;
    private readonly HashSet<string> _creditsKeysSnapshot;

    public Dictionary<string, (MuteCharDeclaration Declaration, string FilePath)> GlobalCharacters { get; } =
        new(StringComparer.Ordinal);

    public Dictionary<string, MuteGlobalVariableSymbol> GlobalVariables { get; } =
        new(StringComparer.Ordinal);

    public Dictionary<string, MuteStorylineLocation> Storylines { get; } =
        new(StringComparer.Ordinal);

    public List<MuteStorylineLocation> OrderedStorylines { get; } = new();

    public IReadOnlyList<string> ScriptFullPaths => _scriptPaths;

    private MuteProjectScriptIndex(MuteProject project)
    {
        _project = project;
        _assetRegistryVersion = project.AssetRegistryVersion;
        _creditsKeysSnapshot = new HashSet<string>(project.CreditsKeys, StringComparer.Ordinal);
    }

    public static MuteProjectScriptIndex Build(
        MuteProject project,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? openDocumentLines = null,
        MuteProjectScriptIndex? previousIndex = null)
    {
        var index = new MuteProjectScriptIndex(project);
        if (openDocumentLines != null)
        {
            foreach (var kv in openDocumentLines)
            {
                index._openBuffers[index.NormalizePathKey(kv.Key)] = kv.Value;
            }
        }

        StringComparison pathCmp = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        bool sameRoot = !project.UsesDiskDirectoryScanning
            ? previousIndex != null &&
              ReferenceEquals(previousIndex._project.AssetProvider, project.AssetProvider)
            : previousIndex != null &&
              previousIndex._project.UsesDiskDirectoryScanning &&
              string.Equals(
                  Path.TrimEndingDirectorySeparator(Path.GetFullPath(previousIndex._project.RootDirectory)),
                  Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.RootDirectory)),
                  pathCmp);
        MuteProjectScriptIndex? reusablePrevious = sameRoot ? previousIndex : null;

        index.DiscoverAndIndexSymbols(reusablePrevious);
        return index;
    }

    private void DiscoverAndIndexSymbols(MuteProjectScriptIndex? previousIndex)
    {
        StringComparison pathCmp = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        bool usesDisk = _project.UsesDiskDirectoryScanning;
        string rootFull = usesDisk
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(_project.RootDirectory))
            : _project.RootDirectory;
        string rootPrefix = usesDisk
            ? rootFull + Path.DirectorySeparatorChar
            : string.Empty;

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in _project.Entries)
        {
            if (entry.IsDirectory || entry.IsIgnored || !MuteAssetTypes.IsScriptFile(entry.FileName))
                continue;

            string full = NormalizePathKey(entry.FullPath);
            if (seenPaths.Add(full))
            {
                _scriptPaths.Add(full);
            }
        }

        foreach (string openPath in _openBuffers.Keys)
        {
            if (!MuteAssetTypes.IsScriptFile(openPath))
                continue;

            string full = NormalizePathKey(openPath);
            string rel;
            if (_project.AssetProvider is { } provider)
            {
                if (!provider.TryNormalizeToRelativePath(full, out rel))
                    continue;
            }
            else
            {
                if (!full.StartsWith(rootPrefix, pathCmp))
                    continue;
                rel = Path.GetRelativePath(rootFull, full).Replace('\\', '/');
            }

            if (_project.IgnoreFilter.IsIgnored(rel, isDirectory: false))
                continue;

            if (seenPaths.Add(full))
            {
                _scriptPaths.Add(full);
            }
        }

        _scriptPaths.Sort(StringComparer.OrdinalIgnoreCase);

        if (previousIndex != null)
        {
            foreach (var kv in previousIndex._diskTextCache)
                _diskTextCache[kv.Key] = kv.Value;
        }

        var evalScratchVars = new Dictionary<string, MuteValue>(StringComparer.Ordinal);
        var preliminaryScripts = new List<(string FullPath, string RelativePath, MuteParsedScript RawParsed, bool ReusedClosedDisk)>(_scriptPaths.Count);

        // Pass 1a: Parse raw AST of each script (reusing unchanged closed-script disk cache) and gather global characters + storylines
        foreach (string fullPath in _scriptPaths)
        {
            MuteParsedScript rawParsed;
            bool reusedClosedDisk = false;

            if (_openBuffers.TryGetValue(fullPath, out var openLines))
            {
                rawParsed = MuteParser.Parse(openLines, fullPath);
            }
            else if (TryGetOrLoadClosedDiskScript(fullPath, previousIndex, out var diskEntry, out reusedClosedDisk))
            {
                rawParsed = diskEntry.RawParsed;
            }
            else
            {
                rawParsed = MuteParser.Parse([string.Empty], fullPath);
            }

            string relPath = GetRelativePathForKey(rootFull, fullPath);
            preliminaryScripts.Add((fullPath, relPath, rawParsed, reusedClosedDisk));

            foreach (var stmt in rawParsed.Statements)
            {
                if (stmt is MuteCharDeclStatement { Declaration.IsGlobal: true } globalCharStmt)
                {
                    var decl = globalCharStmt.Declaration;
                    if (GlobalCharacters.TryGetValue(decl.CharId, out var existingChar))
                    {
                        string prevRel = GetRelativePathForKey(rootFull, existingChar.FilePath);
                        AddCrossFileDiagnostic(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Error,
                            fullPath,
                            decl.Line,
                            decl.Column,
                            "MUTE084",
                            $"Duplicate global character '{decl.CharId}' (already declared in '{prevRel}' at line {existingChar.Declaration.Line + 1})."));
                    }
                    else
                    {
                        GlobalCharacters[decl.CharId] = (decl, fullPath);
                        evalScratchVars[decl.CharId] = MuteValue.FromString(decl.DisplayName);
                    }
                }
                else if (stmt is MuteStorylineStatement storyline && !string.IsNullOrEmpty(storyline.Name))
                {
                    if (Storylines.TryGetValue(storyline.Name, out var existingStory))
                    {
                        if (!string.Equals(existingStory.FilePath, fullPath, StringComparison.OrdinalIgnoreCase))
                        {
                            AddCrossFileDiagnostic(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                fullPath,
                                storyline.NameLine,
                                storyline.NameCol,
                                "MUTE081",
                                $"Duplicate storyline '{storyline.Name}' (already defined in '{existingStory.RelativePath}' at line {existingStory.HeaderLine + 1})."));
                        }
                    }
                    else
                    {
                        var loc = new MuteStorylineLocation(
                            storyline.Name,
                            fullPath,
                            relPath,
                            storyline.NameLine,
                            storyline.NameCol);
                        Storylines[storyline.Name] = loc;
                        OrderedStorylines.Add(loc);
                    }
                }
            }
        }

        // Pass 1b: Gather global non-character variables across all scripts
        foreach (var (fullPath, _, rawParsed, _) in preliminaryScripts)
        {
            foreach (var stmt in rawParsed.Statements)
            {
                if (stmt is not MuteAssignmentStatement { IsGlobal: true } globalVarStmt)
                    continue;

                string varName = globalVarStmt.TargetVariable;
                if (GlobalCharacters.TryGetValue(varName, out var charConflict))
                {
                    string prevRel = GetRelativePathForKey(rootFull, charConflict.FilePath);
                    AddCrossFileDiagnostic(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        fullPath,
                        globalVarStmt.Line,
                        globalVarStmt.TargetCol,
                        "MUTE084",
                        $"Global variable '{varName}' conflicts with global character '{varName}' declared in '{prevRel}'."));
                    continue;
                }

                if (GlobalVariables.TryGetValue(varName, out var existingVar))
                {
                    string prevRel = GetRelativePathForKey(rootFull, existingVar.FilePath);
                    AddCrossFileDiagnostic(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        fullPath,
                        globalVarStmt.Line,
                        globalVarStmt.TargetCol,
                        "MUTE084",
                        $"Duplicate global variable '{varName}' (already declared in '{prevRel}' at line {existingVar.Line + 1})."));
                    continue;
                }

                MuteValue initVal = MuteExpressionEvaluator.Evaluate(globalVarStmt.Expression, evalScratchVars);
                evalScratchVars[varName] = initVal;
                MuteExprType inferredType = InferValueKindType(globalVarStmt.Expression, initVal);

                GlobalVariables[varName] = new MuteGlobalVariableSymbol(
                    varName,
                    fullPath,
                    globalVarStmt.Line,
                    globalVarStmt.TargetCol,
                    globalVarStmt.Expression,
                    inferredType,
                    initVal);
            }
        }

        // Carry over linted closed-script results when the project-wide symbol surface is unchanged
        if (previousIndex != null && HasSameGlobalSurface(previousIndex))
        {
            foreach (var (fullPath, _, _, reusedClosedDisk) in preliminaryScripts)
            {
                if (!reusedClosedDisk)
                    continue;

                if (!previousIndex._parsedCache.TryGetValue(fullPath, out var prevLinted))
                    continue;

                if (!CrossFileDiagnosticsEqual(previousIndex, this, fullPath))
                    continue;

                _parsedCache[fullPath] = prevLinted;
            }
        }
    }

    private bool TryGetOrLoadClosedDiskScript(
        string fullPath,
        MuteProjectScriptIndex? previousIndex,
        out CachedDiskScript entry,
        out bool reusedFromPrevious)
    {
        reusedFromPrevious = false;
        try
        {
            if (!TryStatProjectFile(fullPath, out DateTime lastWrite, out long len, out string? providerRel))
            {
                entry = null!;
                return false;
            }

            if (previousIndex != null &&
                previousIndex._diskScriptCache.TryGetValue(fullPath, out var prevEntry) &&
                prevEntry.LastWriteUtc == lastWrite &&
                prevEntry.Length == len)
            {
                _diskScriptCache[fullPath] = prevEntry;
                entry = prevEntry;
                reusedFromPrevious = true;
                return true;
            }

            string raw = ReadProjectFileText(fullPath, providerRel);
            string[] lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var rawParsed = MuteParser.Parse(lines, fullPath);
            entry = new CachedDiskScript(lastWrite, len, lines, rawParsed);
            _diskScriptCache[fullPath] = entry;
            return true;
        }
        catch (Exception ex) when (ex is not InvalidDataException and not ObjectDisposedException)
        {
            entry = null!;
            return false;
        }
    }

    private bool HasSameGlobalSurface(MuteProjectScriptIndex other)
    {
        if (_assetRegistryVersion != other._assetRegistryVersion ||
            !_creditsKeysSnapshot.SetEquals(other._creditsKeysSnapshot) ||
            GlobalCharacters.Count != other.GlobalCharacters.Count ||
            GlobalVariables.Count != other.GlobalVariables.Count ||
            Storylines.Count != other.Storylines.Count)
        {
            return false;
        }

        foreach (var kv in GlobalCharacters)
        {
            if (!other.GlobalCharacters.TryGetValue(kv.Key, out var otherChar))
                return false;
            if (!string.Equals(kv.Value.Declaration.DisplayName, otherChar.Declaration.DisplayName, StringComparison.Ordinal) ||
                !string.Equals(kv.Value.FilePath, otherChar.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        foreach (var kv in GlobalVariables)
        {
            if (!other.GlobalVariables.TryGetValue(kv.Key, out var otherVar))
                return false;
            if (kv.Value.InferredType != otherVar.InferredType ||
                kv.Value.InitialValue != otherVar.InitialValue ||
                !string.Equals(kv.Value.FilePath, otherVar.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        foreach (var kv in Storylines)
        {
            if (!other.Storylines.TryGetValue(kv.Key, out var otherStory))
                return false;
            if (!string.Equals(kv.Value.FilePath, otherStory.FilePath, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    private static bool CrossFileDiagnosticsEqual(
        MuteProjectScriptIndex a,
        MuteProjectScriptIndex b,
        string fullPath)
    {
        bool hasA = a._crossFileDiagnostics.TryGetValue(fullPath, out var listA) && listA.Count > 0;
        bool hasB = b._crossFileDiagnostics.TryGetValue(fullPath, out var listB) && listB.Count > 0;
        if (!hasA && !hasB)
            return true;
        if (hasA != hasB || listA!.Count != listB!.Count)
            return false;

        for (int i = 0; i < listA.Count; i++)
        {
            if (listA[i] != listB[i])
                return false;
        }

        return true;
    }

    private static MuteExprType InferValueKindType(MuteExpr expr, MuteValue evaluated)
    {
        if (expr is MuteErrorExpr)
            return MuteExprType.Unknown;

        return evaluated.Kind switch
        {
            MuteValueKind.String => MuteExprType.String,
            MuteValueKind.Number => MuteExprType.Number,
            MuteValueKind.Bool => MuteExprType.Bool,
            _ => MuteExprType.Unknown
        };
    }

    public Dictionary<string, MuteCharDeclaration> GetExternalCharactersForFile(string filePath)
    {
        string full = NormalizePathKey(filePath);
        var dict = new Dictionary<string, MuteCharDeclaration>(StringComparer.Ordinal);
        foreach (var kv in GlobalCharacters)
        {
            if (!string.Equals(kv.Value.FilePath, full, StringComparison.OrdinalIgnoreCase))
            {
                dict[kv.Key] = kv.Value.Declaration;
            }
        }
        return dict;
    }

    public HashSet<string> GetExternalVariableNamesForFile(string filePath)
    {
        string full = NormalizePathKey(filePath);
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kv in GlobalVariables)
        {
            if (!string.Equals(kv.Value.FilePath, full, StringComparison.OrdinalIgnoreCase))
            {
                set.Add(kv.Key);
            }
        }
        return set;
    }

    public MuteParsedScript ParseAndLintScript(IReadOnlyList<string> lines, string filePath, bool includeAssetDiagnostics = true)
    {
        string full = NormalizePathKey(filePath);
        var extChars = GetExternalCharactersForFile(full);
        var extVars = GetExternalVariableNamesForFile(full);

        var parsed = MuteParser.Parse(lines, full, extChars, extVars);
        if (_crossFileDiagnostics.TryGetValue(full, out var crossDiags))
        {
            parsed.Diagnostics.AddRange(crossDiags);
        }

        MuteLinter.Lint(parsed, _project, scriptIndex: this, includeProjectAssetDiagnostics: false);
        int nonAssetDiagCount = parsed.Diagnostics.Count;
        if (includeAssetDiagnostics)
        {
            MuteLinter.LintProjectAssetNames(_project, parsed.Diagnostics);
        }

        _parsedCache[full] = (parsed, nonAssetDiagCount);
        return parsed;
    }

    public MuteParsedScript GetOrParseScript(string filePath, bool includeAssetDiagnostics = false)
    {
        string full = NormalizePathKey(filePath);
        if (_parsedCache.TryGetValue(full, out var cached))
            return cached.Parsed;

        var lines = GetLinesForPath(full);
        return ParseAndLintScript(lines, full, includeAssetDiagnostics);
    }

    public bool TryResolveStorylineTarget(string storylineName, out MuteParsedScript targetScript, out int entryPc)
    {
        targetScript = null!;
        entryPc = -1;

        if (!Storylines.TryGetValue(storylineName, out var loc))
            return false;

        targetScript = GetOrParseScript(loc.FilePath);
        return targetScript.StorylineEntryPcs.TryGetValue(storylineName, out entryPc);
    }

    public string GetRelativeScriptPath(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return string.Empty;

        string normalized = NormalizePathKey(filePath);
        string rootFull = _project.UsesDiskDirectoryScanning
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(_project.RootDirectory))
            : _project.RootDirectory;
        return GetRelativePathForKey(rootFull, normalized);
    }

    public bool TryResolveScriptByRelativePath(string? relativePath, out MuteParsedScript script)
    {
        script = null!;
        if (string.IsNullOrWhiteSpace(relativePath))
            return false;

        string targetRel = MuteProjectFileOperations.NormalizeCanonicalRelativePath(relativePath);
        if (string.IsNullOrEmpty(targetRel))
            return false;

        StringComparison cmp = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        string rootFull = _project.UsesDiskDirectoryScanning
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(_project.RootDirectory))
            : _project.RootDirectory;

        for (int i = 0; i < _scriptPaths.Count; i++)
        {
            string fullPath = _scriptPaths[i];
            string rel = GetRelativePathForKey(rootFull, fullPath);
            if (string.Equals(rel, targetRel, cmp))
            {
                script = GetOrParseScript(fullPath);
                return true;
            }
        }

        return false;
    }

    public void SeedGlobalStateInto(MuteStageState state)
    {
        foreach (var kv in GlobalCharacters)
        {
            var decl = kv.Value.Declaration;
            if (!state.Sprites.ContainsKey(kv.Key))
            {
                state.Sprites[kv.Key] = new MuteSpriteState
                {
                    CharId = kv.Key,
                    Expression = "neutral",
                    PositionSlot = "center",
                    Visible = false
                };
            }
            state.Variables[kv.Key] = MuteValue.FromString(decl.DisplayName);
        }

        foreach (var kv in GlobalVariables)
        {
            state.Variables[kv.Key] = kv.Value.InitialValue;
        }
    }

    /// <summary>
    /// Collects diagnostics across the entire project: all non-ignored <c>.mscript</c> files,
    /// <c>project.mute.json</c>, <c>.muteignore</c>, and project asset filenames.
    /// </summary>
    public List<MuteDiagnostic> LintEntireProject()
    {
        var all = new List<MuteDiagnostic>();

        // 1. project.mute.json
        if (ProjectFileExists(_project.ProjectFilePath) || _openBuffers.ContainsKey(_project.ProjectFilePath))
        {
            var jsonLines = GetLinesForPath(_project.ProjectFilePath);
            var jsonParsed = MuteConfigValidator.ParseAndValidateProjectJson(jsonLines, _project.ProjectFilePath, _project, this);
            all.AddRange(jsonParsed.Diagnostics);
        }

        // 2. .muteignore
        if (ProjectFileExists(_project.MuteIgnoreFilePath) || _openBuffers.ContainsKey(_project.MuteIgnoreFilePath))
        {
            var ignoreLines = GetLinesForPath(_project.MuteIgnoreFilePath);
            var ignoreParsed = MuteConfigValidator.ParseAndValidateMuteIgnore(ignoreLines, _project.MuteIgnoreFilePath, _project);
            all.AddRange(ignoreParsed.Diagnostics);
        }

        // 3. All non-ignored scripts (without duplicating asset-name diagnostics on every file)
        foreach (string scriptPath in _scriptPaths)
        {
            if (!_parsedCache.TryGetValue(scriptPath, out var cached))
            {
                var lines = GetLinesForPath(scriptPath);
                ParseAndLintScript(lines, scriptPath, includeAssetDiagnostics: false);
                cached = _parsedCache[scriptPath];
            }

            for (int i = 0; i < cached.NonAssetDiagnosticCount; i++)
            {
                all.Add(cached.Parsed.Diagnostics[i]);
            }
        }

        // 3b. All non-ignored .mcredits files
        foreach (var entry in _project.Entries)
        {
            if (entry.IsDirectory || entry.IsIgnored || !MuteAssetTypes.IsCreditsFile(entry.FileName))
                continue;

            string credFull = NormalizePathKey(entry.FullPath);
            var credLines = GetLinesForPath(credFull);
            var credDoc = MuteCreditsParser.Parse(credLines, credFull, _project);
            all.AddRange(credDoc.Diagnostics);
        }

        // 4. Project asset filenames once
        MuteLinter.LintProjectAssetNames(_project, all);

        return all;
    }

    private IReadOnlyList<string> GetLinesForPath(string fullPath)
    {
        string normalized = NormalizePathKey(fullPath);
        if (_openBuffers.TryGetValue(normalized, out var openLines))
            return openLines;

        if (_diskScriptCache.TryGetValue(normalized, out var diskScript))
            return diskScript.Lines;

        try
        {
            if (!TryStatProjectFile(normalized, out DateTime lastWrite, out long len, out string? providerRel))
                return [string.Empty];

            if (_diskTextCache.TryGetValue(normalized, out var cachedText) &&
                cachedText.LastWriteUtc == lastWrite &&
                cachedText.Length == len)
            {
                return cachedText.Lines;
            }

            string raw = ReadProjectFileText(normalized, providerRel);
            string[] lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            _diskTextCache[normalized] = new CachedDiskText(lastWrite, len, lines);
            return lines;
        }
        catch (Exception ex) when (ex is not InvalidDataException and not ObjectDisposedException)
        {
            return [string.Empty];
        }
    }

    private bool TryStatProjectFile(string normalizedPath, out DateTime lastWriteUtc, out long length, out string? providerRel)
    {
        if (_project.AssetProvider is { } provider)
        {
            if (provider.TryNormalizeToRelativePath(normalizedPath, out string rel))
            {
                providerRel = rel;
                return provider.TryGetFileInfo(rel, out length, out lastWriteUtc);
            }

            if (!_project.UsesDiskDirectoryScanning)
            {
                lastWriteUtc = DateTime.MinValue;
                length = 0;
                providerRel = null;
                return false;
            }
        }

        providerRel = null;
        var fi = new FileInfo(normalizedPath);
        if (!fi.Exists)
        {
            lastWriteUtc = DateTime.MinValue;
            length = 0;
            return false;
        }

        lastWriteUtc = fi.LastWriteTimeUtc;
        length = fi.Length;
        return true;
    }

    private string ReadProjectFileText(string normalizedPath, string? providerRel)
    {
        if (providerRel != null && _project.AssetProvider is { } provider)
            return provider.ReadAllText(providerRel);

        return File.ReadAllText(normalizedPath);
    }

    private bool ProjectFileExists(string path)
    {
        if (_project.AssetProvider is { } provider)
        {
            if (provider.TryNormalizeToRelativePath(path, out string rel))
                return provider.FileExists(rel);
            if (!_project.UsesDiskDirectoryScanning)
                return false;
        }

        return File.Exists(path);
    }

    private string NormalizePathKey(string path)
    {
        if (_project.AssetProvider is { } provider)
        {
            if (provider.TryNormalizeToRelativePath(path, out string rel))
                return provider.ResolveAssetPath(rel);
            if (!_project.UsesDiskDirectoryScanning)
                return path;
        }

        if (path.Contains("://", StringComparison.Ordinal))
            return path;

        return Path.GetFullPath(path);
    }

    private string GetRelativePathForKey(string rootFull, string normalizedPath)
    {
        if (_project.AssetProvider is { } provider &&
            provider.TryNormalizeToRelativePath(normalizedPath, out string rel))
        {
            return rel;
        }

        if (!_project.UsesDiskDirectoryScanning)
            return normalizedPath;

        return Path.GetRelativePath(rootFull, normalizedPath).Replace('\\', '/');
    }

    private void AddCrossFileDiagnostic(MuteDiagnostic diag)
    {
        if (!_crossFileDiagnostics.TryGetValue(diag.FilePath, out var list))
        {
            list = new List<MuteDiagnostic>();
            _crossFileDiagnostics[diag.FilePath] = list;
        }
        list.Add(diag);
    }
}
