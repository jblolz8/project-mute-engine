using System.Globalization;
using System.Text;
using System.Text.Json;
using MuteEngine.Core.Scripting;

namespace MuteEngine.Core.Project;

public static class MuteConfigValidator
{
    private static readonly HashSet<string> KnownProjectJsonProperties = new(StringComparer.Ordinal)
    {
        "title",
        "author",
        "baseWidth",
        "baseHeight",
        "entryScript",
        "entryStoryline",
        "archivePassphrase",
        "artExportFormat",
        "player"
    };

    private static readonly HashSet<string> KnownPlayerThemeProperties = new(StringComparer.Ordinal)
    {
        "titleBackground",
        "titleBgm",
        "dialogueFont",
        "dialogueBoxBgHex",
        "dialogueBoxBorderHex",
        "accentHex",
        "nameplateTextHex",
        "windowIcon"
    };

    public static MuteParsedScript ParseAndValidateProjectJson(
        IReadOnlyList<string> lines,
        string filePath,
        MuteProject? project = null,
        MuteProjectScriptIndex? scriptIndex = null)
    {
        var result = new MuteParsedScript
        {
            FilePath = filePath,
            LineToBeatIndices = new List<int>[lines.Count]
        };

        for (int i = 0; i < lines.Count; i++)
        {
            result.LineToBeatIndices[i] = new List<int>();
            result.LineTokens.Add(TokenizeJsonLine(lines[i] ?? string.Empty, i));
        }

        string rawJson = string.Join("\n", lines);
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                0,
                0,
                "CFG001",
                "project.mute.json cannot be empty; expected a JSON object '{ ... }'."));
            return result;
        }

        var propLocations = CollectJsonObjectPropertyLocations(lines, startLine: 0, stopAfterClosingObject: false);

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(rawJson, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow
            });
        }
        catch (JsonException jex)
        {
            int errLine = Math.Clamp((int)(jex.LineNumber ?? 0), 0, Math.Max(0, lines.Count - 1));
            int errCol = Math.Max(0, (int)(jex.BytePositionInLine ?? 0));
            if (errLine < lines.Count)
                errCol = Math.Clamp(errCol, 0, lines[errLine].Length);

            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                errLine,
                errCol,
                "CFG001",
                $"JSON syntax error: {CleanJsonErrorMessage(jex.Message)}"));
            return result;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    0,
                    0,
                    "CFG002",
                    "Root of project.mute.json must be a JSON object '{ ... }'."));
                return result;
            }

            bool hasTitle = false;
            bool hasEntryScript = false;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                var (pLine, pKeyCol, pValCol) = propLocations.TryGetValue(prop.Name, out var loc)
                    ? loc
                    : (0, 0, 0);

                if (!KnownProjectJsonProperties.Contains(prop.Name))
                {
                    string hint = KnownProjectJsonProperties.FirstOrDefault(k => string.Equals(k, prop.Name, StringComparison.OrdinalIgnoreCase)) is { } caseMatch
                        ? $" Did you mean \"{caseMatch}\" (camelCase)?"
                        : string.Empty;

                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Warning,
                        filePath,
                        pLine,
                        pKeyCol,
                        "CFG003",
                        $"Unknown property \"{prop.Name}\" in project.mute.json.{hint}"));
                    continue;
                }

                switch (prop.Name)
                {
                    case "title":
                        hasTitle = true;
                        if (prop.Value.ValueKind != JsonValueKind.String)
                        {
                            result.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                filePath,
                                pLine,
                                pValCol,
                                "CFG004",
                                "Property \"title\" must be a string."));
                        }
                        else if (string.IsNullOrWhiteSpace(prop.Value.GetString()))
                        {
                            result.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Warning,
                                filePath,
                                pLine,
                                pValCol,
                                "CFG006",
                                "Project \"title\" is empty."));
                        }
                        break;

                    case "author":
                        if (prop.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                        {
                            result.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                filePath,
                                pLine,
                                pValCol,
                                "CFG004",
                                "Property \"author\" must be a string."));
                        }
                        break;

                    case "archivePassphrase":
                        if (prop.Value.ValueKind != JsonValueKind.String)
                        {
                            result.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                filePath,
                                pLine,
                                pValCol,
                                "CFG004",
                                "Property \"archivePassphrase\" must be a string."));
                        }
                        else if (string.IsNullOrWhiteSpace(prop.Value.GetString()))
                        {
                            result.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Warning,
                                filePath,
                                pLine,
                                pValCol,
                                "CFG007",
                                "Property \"archivePassphrase\" is empty; .mpak archive encryption requires a non-empty passphrase."));
                        }
                        break;

                    case "baseWidth":
                    case "baseHeight":
                        if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetInt32(out int dimVal))
                        {
                            result.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                filePath,
                                pLine,
                                pValCol,
                                "CFG004",
                                $"Property \"{prop.Name}\" must be an integer number."));
                        }
                        else if (dimVal is < 144 or > 4320)
                        {
                            result.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                filePath,
                                pLine,
                                pValCol,
                                "CFG005",
                                $"Property \"{prop.Name}\" ({dimVal}) must be between 144 and 4320 pixels."));
                        }
                        break;

                    case "entryScript":
                        hasEntryScript = true;
                        if (prop.Value.ValueKind != JsonValueKind.String)
                        {
                            result.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                filePath,
                                pLine,
                                pValCol,
                                "CFG004",
                                "Property \"entryScript\" must be a relative .mscript file path string."));
                        }
                        else
                        {
                            ValidateEntryScriptValue(prop.Value.GetString() ?? string.Empty, pLine, pValCol, filePath, project, result.Diagnostics);
                        }
                        break;

                    case "entryStoryline":
                        if (prop.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                        {
                            result.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                filePath,
                                pLine,
                                pValCol,
                                "CFG004",
                                "Property \"entryStoryline\" must be a string or null."));
                        }
                        else if (prop.Value.ValueKind == JsonValueKind.String)
                        {
                            string storylineVal = (prop.Value.GetString() ?? string.Empty).Trim();
                            if (!string.IsNullOrEmpty(storylineVal) && scriptIndex != null && !scriptIndex.Storylines.ContainsKey(storylineVal))
                            {
                                result.Diagnostics.Add(new MuteDiagnostic(
                                    MuteDiagnosticSeverity.Error,
                                    filePath,
                                    pLine,
                                    pValCol,
                                    "CFG011",
                                    $"Entry storyline \"{storylineVal}\" was not found in any non-ignored .mscript file in this project."));
                            }
                        }
                        break;

                    case "artExportFormat":
                        if (prop.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
                        {
                            result.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                filePath,
                                pLine,
                                pValCol,
                                "CFG004",
                                "Property \"artExportFormat\" must be \"Png\" or \"Webp\"."));
                        }
                        break;

                    case "player":
                        ValidatePlayerThemeObject(prop.Value, lines, pLine, pValCol, filePath, project, result.Diagnostics);
                        break;
                }
            }

            if (!hasTitle)
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Warning,
                    filePath,
                    0,
                    0,
                    "CFG006",
                    "Missing \"title\" property in project.mute.json."));
            }

            if (!hasEntryScript)
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Warning,
                    filePath,
                    0,
                    0,
                    "CFG008",
                    "Missing \"entryScript\" property in project.mute.json (will fall back to \"scripts/main.mscript\")."));
            }
        }

        return result;
    }

    private static void ValidatePlayerThemeObject(
        JsonElement playerElement,
        IReadOnlyList<string> lines,
        int parentLine,
        int parentValCol,
        string filePath,
        MuteProject? project,
        List<MuteDiagnostic> diagnostics)
    {
        if (playerElement.ValueKind == JsonValueKind.Null)
            return;

        if (playerElement.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                parentLine,
                parentValCol,
                "CFG004",
                "Property \"player\" must be a JSON object '{ ... }' or null."));
            return;
        }

        var nestedLocations = CollectJsonObjectPropertyLocations(lines, parentLine, stopAfterClosingObject: true);

        foreach (var prop in playerElement.EnumerateObject())
        {
            var (nLine, nKeyCol, nValCol) = nestedLocations.TryGetValue(prop.Name, out var loc)
                ? loc
                : (parentLine, parentValCol, parentValCol);

            if (!KnownPlayerThemeProperties.Contains(prop.Name))
            {
                string hint = KnownPlayerThemeProperties.FirstOrDefault(k => string.Equals(k, prop.Name, StringComparison.OrdinalIgnoreCase)) is { } caseMatch
                    ? $" Did you mean \"{caseMatch}\" (camelCase)?"
                    : string.Empty;

                diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Warning,
                    filePath,
                    nLine,
                    nKeyCol,
                    "CFG003",
                    $"Unknown property \"{prop.Name}\" in project.mute.json \"player\" object.{hint}"));
                continue;
            }

            if (prop.Value.ValueKind == JsonValueKind.Null)
                continue;

            if (prop.Value.ValueKind != JsonValueKind.String)
            {
                diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    nLine,
                    nValCol,
                    "CFG004",
                    $"Property \"player.{prop.Name}\" must be a string or null."));
                continue;
            }

            string val = (prop.Value.GetString() ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(val))
                continue;

            switch (prop.Name)
            {
                case "dialogueBoxBgHex":
                case "dialogueBoxBorderHex":
                case "accentHex":
                case "nameplateTextHex":
                    if (!MutePlayerThemeSettings.TryParseHexColor(val, out _, out _, out _, out _))
                    {
                        diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Error,
                            filePath,
                            nLine,
                            nValCol,
                            "CFG012",
                            $"Property \"player.{prop.Name}\" (\"{val}\") is not a valid hex color (expected #RGB, #RGBA, #RRGGBB, or #RRGGBBAA)."));
                    }
                    break;

                case "titleBackground":
                    if (project != null &&
                        !MutePlayerThemeSettings.TryResolveTitleBackgroundPath(project, val, out _))
                    {
                        diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Warning,
                            filePath,
                            nLine,
                            nValCol,
                            "CFG013",
                            $"Player theme \"titleBackground\" asset \"{val}\" was not found as a valid image in assets/bg/ or assets/ui/."));
                    }
                    break;

                case "titleBgm":
                    if (project != null &&
                        !MutePlayerThemeSettings.TryResolveTitleBgmKey(project, val, out _))
                    {
                        diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Warning,
                            filePath,
                            nLine,
                            nValCol,
                            "CFG013",
                            $"Player theme \"titleBgm\" asset \"{val}\" was not found in assets/bgm/."));
                    }
                    break;

                case "dialogueFont":
                    if (project != null &&
                        !MutePlayerThemeSettings.TryResolveDialogueFontPath(project, val, out _))
                    {
                        diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Warning,
                            filePath,
                            nLine,
                            nValCol,
                            "CFG013",
                            $"Player theme \"dialogueFont\" asset \"{val}\" was not found as a valid .ttf/.otf font in assets/fonts/."));
                    }
                    break;

                case "windowIcon":
                    if (project != null &&
                        !MutePlayerThemeSettings.TryResolveWindowIconPath(project, val, out _))
                    {
                        diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Warning,
                            filePath,
                            nLine,
                            nValCol,
                            "CFG013",
                            $"Player theme \"windowIcon\" asset \"{val}\" was not found as a valid image in assets/ui/."));
                    }
                    break;
            }
        }
    }

    private static void ValidateEntryScriptValue(
        string rawEntryScript,
        int line,
        int col,
        string filePath,
        MuteProject? project,
        List<MuteDiagnostic> diagnostics)
    {
        string trimmed = rawEntryScript.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                line,
                col,
                "CFG008",
                "Property \"entryScript\" cannot be empty (e.g., \"scripts/main.mscript\")."));
            return;
        }

        if (Path.IsPathRooted(trimmed))
        {
            diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                line,
                col,
                "CFG008",
                "Property \"entryScript\" must be a relative path inside the project, not an absolute path."));
            return;
        }

        string normalizedRel = MuteProjectFileOperations.NormalizeRelativePath(trimmed);
        if (!MuteAssetTypes.IsScriptFile(normalizedRel))
        {
            diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                line,
                col,
                "CFG008",
                $"Property \"entryScript\" (\"{trimmed}\") must end with '{MuteAssetTypes.ScriptExtension}'."));
            return;
        }

        if (project == null)
            return;

        if (project.AssetProvider is { } provider)
        {
            if (normalizedRel.Split('/').Any(seg => seg is "." or "..") ||
                !provider.TryNormalizeToRelativePath(normalizedRel, out string providerRel))
            {
                diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    line,
                    col,
                    "CFG008",
                    "Property \"entryScript\" cannot traverse outside the project root directory."));
                return;
            }

            if (!provider.FileExists(providerRel))
            {
                diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    line,
                    col,
                    "CFG009",
                    $"Entry script \"{normalizedRel}\" does not exist{(project.IsArchiveBacked ? " in archive" : " on disk")}."));
                return;
            }
        }
        else
        {
            if (!MuteProjectFileOperations.TryResolveSafeFullPath(project, normalizedRel, out string candidateFull))
            {
                diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    line,
                    col,
                    "CFG008",
                    "Property \"entryScript\" cannot traverse outside the project root directory."));
                return;
            }

            if (!File.Exists(candidateFull))
            {
                diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    line,
                    col,
                    "CFG009",
                    $"Entry script \"{normalizedRel}\" does not exist on disk."));
                return;
            }
        }

        if (project.IgnoreFilter.IsIgnored(normalizedRel, isDirectory: false))
        {
            diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                line,
                col,
                "CFG010",
                $"Entry script \"{normalizedRel}\" is currently ignored by .muteignore and would be excluded from builds."));
        }
    }

    public static MuteParsedScript ParseAndValidateMuteIgnore(
        IReadOnlyList<string> lines,
        string filePath,
        MuteProject? project = null)
    {
        var result = new MuteParsedScript
        {
            FilePath = filePath,
            LineToBeatIndices = new List<int>[lines.Count]
        };

        var seenPatterns = new Dictionary<string, int>(StringComparer.Ordinal);
        int lastRuleLineIndex = 0;

        for (int i = 0; i < lines.Count; i++)
        {
            string rawLine = lines[i] ?? string.Empty;
            result.LineToBeatIndices[i] = new List<int>();
            result.LineTokens.Add(TokenizeMuteIgnoreLine(rawLine, i));

            string trimmedStart = rawLine.TrimStart();
            if (trimmedStart.Length == 0 || trimmedStart.StartsWith('#'))
                continue;

            int ruleCol = rawLine.Length - trimmedStart.Length;
            lastRuleLineIndex = i;

            string rule = TrimMuteIgnoreRulePreservingEscapedSpace(
                rawLine,
                ruleCol,
                out bool hasUnescapedTrailingWhitespace,
                out int trailCol);

            if (hasUnescapedTrailingWhitespace)
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Warning,
                    filePath,
                    i,
                    trailCol,
                    "IGN001",
                    "Trailing whitespace in .muteignore rule may prevent matching intended filenames."));
            }

            int trailingSlashes = 0;
            for (int b = rule.Length - 1; b >= 0 && rule[b] == '\\'; b--)
                trailingSlashes++;
            if (trailingSlashes % 2 == 1)
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Warning,
                    filePath,
                    i,
                    ruleCol + rule.Length - 1,
                    "IGN001",
                    "Dangling trailing '\\' escape in .muteignore rule."));
            }

            if (rule == "!")
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    i,
                    ruleCol,
                    "IGN002",
                    "Empty negation rule '!' — specify a pattern after '!' (e.g., !important.kra)."));
                continue;
            }

            if (rule is "/" or "!/")
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    i,
                    ruleCol,
                    "IGN002",
                    $"Invalid empty root pattern '{rule}' in .muteignore."));
                continue;
            }

            if (seenPatterns.TryGetValue(rule, out int prevLine))
            {
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Warning,
                    filePath,
                    i,
                    ruleCol,
                    "IGN003",
                    $"Duplicate .muteignore pattern '{rule}' (already listed on line {prevLine + 1})."));
            }
            else
            {
                seenPatterns[rule] = i;
            }

            // Test single rule against project.mute.json or dead negation against project entries
            if (!rule.StartsWith('!'))
            {
                var singleFilter = MuteIgnoreFilter.FromLines([rule]);
                if (singleFilter.MatchesRuleRaw(MuteProject.ProjectFileName, isDirectory: false))
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Warning,
                        filePath,
                        i,
                        ruleCol,
                        "IGN004",
                        $"Pattern '{rule}' matches '{MuteProject.ProjectFileName}'. Project metadata is required by Studio and cannot be ignored."));
                }
            }
            else if (project != null && project.Entries.Count > 0)
            {
                var negTargetFilter = MuteIgnoreFilter.FromLines([rule[1..]]);
                bool matchesAnyProjectEntry = false;
                for (int e = 0; e < project.Entries.Count; e++)
                {
                    var entry = project.Entries[e];
                    if (negTargetFilter.MatchesRuleRaw(entry.RelativePath, isDirectory: entry.IsDirectory))
                    {
                        matchesAnyProjectEntry = true;
                        break;
                    }
                }

                if (!matchesAnyProjectEntry)
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Warning,
                        filePath,
                        i,
                        ruleCol,
                        "IGN002",
                        $"Negation pattern '{rule}' does not match any file or folder in the project."));
                }
            }
        }

        if (project != null && !string.IsNullOrWhiteSpace(project.Settings.EntryScript))
        {
            string entryRel = MuteProjectFileOperations.NormalizeRelativePath(project.Settings.EntryScript);
            var effectiveFilter = MuteIgnoreFilter.FromLines(lines);
            if (effectiveFilter.IsIgnored(entryRel, isDirectory: false))
            {
                int offendingLine = FindLastMatchingIgnoreRuleLine(lines, entryRel, fallbackLine: lastRuleLineIndex);
                result.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    filePath,
                    offendingLine,
                    0,
                    "IGN005",
                    $".muteignore rules ignore the project's entryScript (\"{entryRel}\"). Entry script must remain un-ignored (or add '!{entryRel}')."));
            }
        }

        return result;
    }

    public static List<string> FormatProjectJsonLines(IReadOnlyList<string> lines, out bool succeeded)
    {
        string raw = string.Join("\n", lines);
        try
        {
            using var doc = JsonDocument.Parse(raw);
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                doc.RootElement.WriteTo(writer);
            }

            string formatted = Encoding.UTF8.GetString(ms.ToArray()).Replace("\r\n", "\n").Replace('\r', '\n');
            succeeded = true;
            return formatted.Split('\n').ToList();
        }
        catch
        {
            succeeded = false;
            return lines.ToList();
        }
    }

    public static List<string> FormatMuteIgnoreLines(IReadOnlyList<string> lines)
    {
        var output = new List<string>(lines.Count);
        int consecutiveBlanks = 0;

        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i] ?? string.Empty;
            if (string.IsNullOrWhiteSpace(line))
            {
                consecutiveBlanks++;
                if (consecutiveBlanks <= 1)
                    output.Add(string.Empty);
                continue;
            }

            consecutiveBlanks = 0;
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith('#'))
            {
                output.Add(trimmed.TrimEnd());
            }
            else
            {
                int ruleCol = line.Length - trimmed.Length;
                output.Add(TrimMuteIgnoreRulePreservingEscapedSpace(line, ruleCol, out _, out _));
            }
        }

        if (output.Count == 0)
            output.Add(string.Empty);

        return output;
    }

    private static string TrimMuteIgnoreRulePreservingEscapedSpace(
        string rawLine,
        int ruleStartCol,
        out bool hasUnescapedTrailingWhitespace,
        out int trailingWhitespaceCol)
    {
        int end = rawLine.Length;
        while (end > ruleStartCol && (rawLine[end - 1] == ' ' || rawLine[end - 1] == '\t'))
        {
            int backslashes = 0;
            for (int k = end - 2; k >= ruleStartCol && rawLine[k] == '\\'; k--)
                backslashes++;

            if (backslashes % 2 == 1)
                break;

            end--;
        }

        hasUnescapedTrailingWhitespace = end < rawLine.Length;
        trailingWhitespaceCol = end;
        return rawLine[ruleStartCol..end];
    }

    private static int FindLastMatchingIgnoreRuleLine(IReadOnlyList<string> lines, string relativePath, int fallbackLine)
    {
        int bestLine = fallbackLine;
        for (int i = 0; i < lines.Count; i++)
        {
            string trimmed = (lines[i] ?? string.Empty).Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith('!'))
                continue;

            var single = MuteIgnoreFilter.FromLines([trimmed]);
            if (single.IsIgnored(relativePath, isDirectory: false))
            {
                bestLine = i;
            }
        }
        return bestLine;
    }

    private static List<MuteToken> TokenizeJsonLine(string lineText, int lineIndex)
    {
        var tokens = new List<MuteToken>();
        int i = 0;
        int n = lineText.Length;

        while (i < n)
        {
            char c = lineText[i];
            if (char.IsWhiteSpace(c))
            {
                int wsStart = i;
                while (i < n && char.IsWhiteSpace(lineText[i]))
                    i++;
                tokens.Add(new MuteToken(MuteTokenKind.Whitespace, lineIndex, wsStart, i - wsStart, lineText[wsStart..i]));
                continue;
            }

            if (c == '"')
            {
                int qStart = i;
                i++;
                bool closed = false;
                while (i < n)
                {
                    if (lineText[i] == '\\' && i + 1 < n)
                    {
                        i += 2;
                        continue;
                    }
                    if (lineText[i] == '"')
                    {
                        i++;
                        closed = true;
                        break;
                    }
                    i++;
                }

                int look = i;
                while (look < n && char.IsWhiteSpace(lineText[look]))
                    look++;
                bool isPropKey = closed && look < n && lineText[look] == ':';

                var kind = !closed
                    ? MuteTokenKind.UnclosedString
                    : (isPropKey ? MuteTokenKind.JsonPropertyKey : MuteTokenKind.DialogueString);
                tokens.Add(new MuteToken(kind, lineIndex, qStart, i - qStart, lineText[qStart..i]));
                continue;
            }

            if (c == '-' || char.IsDigit(c))
            {
                int numStart = i;
                if (c == '-')
                    i++;
                while (i < n && (char.IsDigit(lineText[i]) || lineText[i] is '.' or 'e' or 'E' or '+' or '-'))
                    i++;
                tokens.Add(new MuteToken(MuteTokenKind.NumberLiteral, lineIndex, numStart, i - numStart, lineText[numStart..i]));
                continue;
            }

            if (char.IsLetter(c))
            {
                int wStart = i;
                while (i < n && char.IsLetterOrDigit(lineText[i]))
                    i++;
                string w = lineText[wStart..i];
                var kind = w is "true" or "false" or "null"
                    ? MuteTokenKind.KeywordBool
                    : MuteTokenKind.Unknown;
                tokens.Add(new MuteToken(kind, lineIndex, wStart, i - wStart, w));
                continue;
            }

            MuteTokenKind pKind = c switch
            {
                '{' => MuteTokenKind.BraceOpen,
                '}' => MuteTokenKind.BraceClose,
                '[' => MuteTokenKind.BracketOpen,
                ']' => MuteTokenKind.BracketClose,
                ':' => MuteTokenKind.Colon,
                ',' => MuteTokenKind.Comma,
                _ => MuteTokenKind.Unknown
            };
            tokens.Add(new MuteToken(pKind, lineIndex, i, 1, c.ToString()));
            i++;
        }

        return tokens;
    }

    private static List<MuteToken> TokenizeMuteIgnoreLine(string lineText, int lineIndex)
    {
        var tokens = new List<MuteToken>();
        int i = 0;
        int n = lineText.Length;

        while (i < n && char.IsWhiteSpace(lineText[i]))
            i++;

        if (i > 0)
        {
            tokens.Add(new MuteToken(MuteTokenKind.Whitespace, lineIndex, 0, i, lineText[..i]));
        }

        if (i >= n)
            return tokens;

        if (lineText[i] == '#')
        {
            tokens.Add(new MuteToken(MuteTokenKind.Comment, lineIndex, i, n - i, lineText[i..]));
            return tokens;
        }

        if (lineText[i] == '!')
        {
            tokens.Add(new MuteToken(MuteTokenKind.IgnoreNegation, lineIndex, i, 1, "!"));
            i++;
        }

        while (i < n)
        {
            char c = lineText[i];
            if (char.IsWhiteSpace(c))
            {
                int wsStart = i;
                while (i < n && char.IsWhiteSpace(lineText[i]))
                    i++;
                tokens.Add(new MuteToken(MuteTokenKind.Whitespace, lineIndex, wsStart, i - wsStart, lineText[wsStart..i]));
                continue;
            }

            if (c is '*' or '?')
            {
                int wStart = i;
                while (i < n && lineText[i] is '*' or '?')
                    i++;
                tokens.Add(new MuteToken(MuteTokenKind.IgnoreWildcard, lineIndex, wStart, i - wStart, lineText[wStart..i]));
                continue;
            }

            int pStart = i;
            while (i < n && !char.IsWhiteSpace(lineText[i]) && lineText[i] is not ('*' or '?'))
                i++;
            tokens.Add(new MuteToken(MuteTokenKind.IgnorePattern, lineIndex, pStart, i - pStart, lineText[pStart..i]));
        }

        return tokens;
    }

    private static Dictionary<string, (int Line, int KeyCol, int ValCol)> CollectJsonObjectPropertyLocations(
        IReadOnlyList<string> lines,
        int startLine,
        bool stopAfterClosingObject)
    {
        var map = new Dictionary<string, (int Line, int KeyCol, int ValCol)>(StringComparer.Ordinal);
        bool enteredObject = false;
        int braceDepth = 0;

        for (int lineIdx = Math.Max(0, startLine); lineIdx < lines.Count; lineIdx++)
        {
            string line = lines[lineIdx] ?? string.Empty;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '{')
                {
                    enteredObject = true;
                    braceDepth++;
                    continue;
                }
                if (c == '}')
                {
                    if (braceDepth > 0)
                        braceDepth--;
                    if (stopAfterClosingObject && enteredObject && braceDepth == 0)
                        return map;
                    continue;
                }

                if (c == '"')
                {
                    int qStart = i;
                    i++;
                    var sb = new StringBuilder();
                    while (i < line.Length)
                    {
                        if (line[i] == '\\' && i + 1 < line.Length)
                        {
                            sb.Append(line[i + 1]);
                            i += 2;
                            continue;
                        }
                        if (line[i] == '"')
                            break;
                        sb.Append(line[i]);
                        i++;
                    }

                    if (enteredObject && braceDepth == 1)
                    {
                        int afterQuote = i + 1;
                        while (afterQuote < line.Length && char.IsWhiteSpace(line[afterQuote]))
                            afterQuote++;
                        if (afterQuote < line.Length && line[afterQuote] == ':')
                        {
                            int valCol = afterQuote + 1;
                            while (valCol < line.Length && char.IsWhiteSpace(line[valCol]))
                                valCol++;
                            if (valCol >= line.Length)
                                valCol = afterQuote;
                            map[sb.ToString()] = (lineIdx, qStart, valCol);
                        }
                    }
                }
            }
        }

        return map;
    }

    private static string CleanJsonErrorMessage(string rawMessage)
    {
        int pathIdx = rawMessage.IndexOf("Path:", StringComparison.Ordinal);
        return pathIdx > 0 ? rawMessage[..pathIdx].TrimEnd(' ', '|', '.') + "." : rawMessage;
    }
}
