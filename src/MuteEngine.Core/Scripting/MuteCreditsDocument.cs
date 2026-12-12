using System.Globalization;
using MuteEngine.Core.Project;

namespace MuteEngine.Core.Scripting;

public enum MuteCreditsItemKind : byte
{
    Spacer = 0,
    Heading = 1,
    Subheading = 2,
    RoleEntry = 3,
    Text = 4,
    Image = 5
}

public sealed record MuteCreditsItem(
    MuteCreditsItemKind Kind,
    int Line,
    string PrimaryText,
    string? SecondaryText = null);

/// <summary>
/// Parsed declarative <c>.mcredits</c> document supporting optional stage directives
/// (<c>*bg.&lt;name&gt; bgm.&lt;name&gt; speed.&lt;px_per_sec&gt;*</c>), inline images (<c>*image.&lt;key&gt;*</c>),
/// headings (<c>#</c> / <c>##</c>), <c>Role: Name</c> rows, rich-text lines, comments (<c>//</c>), and spacers.
/// </summary>
public sealed class MuteCreditsDocument
{
    public const float DefaultScrollSpeedPxPerSec = 55.0f;
    public const float MinScrollSpeedPxPerSec = 10.0f;
    public const float MaxScrollSpeedPxPerSec = 400.0f;

    public required string FilePath { get; init; }
    public string? BackgroundKey { get; set; }
    public string? BgmKey { get; set; }
    public bool ExplicitBgmStop { get; set; }
    public float ScrollSpeedPxPerSec { get; set; } = DefaultScrollSpeedPxPerSec;
    public List<MuteCreditsItem> Items { get; } = new();
    public List<MuteDiagnostic> Diagnostics { get; } = new();
    public List<List<MuteToken>> LineTokens { get; } = new();
}

/// <summary>
/// Lean, non-throwing parser, validator, and VFS loader for declarative <c>.mcredits</c> files.
/// </summary>
public static class MuteCreditsParser
{
    public static MuteCreditsDocument Parse(string text, string filePath, MuteProject? project = null)
    {
        string normalized = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        return Parse(normalized.Split('\n'), filePath, project);
    }

    public static MuteCreditsDocument Parse(
        IReadOnlyList<string> lines,
        string filePath,
        MuteProject? project = null)
    {
        var doc = new MuteCreditsDocument
        {
            FilePath = filePath ?? string.Empty
        };

        if (lines == null)
            return doc;

        for (int lineIdx = 0; lineIdx < lines.Count; lineIdx++)
        {
            string rawLine = lines[lineIdx] ?? string.Empty;
            var lineTokens = new List<MuteToken>();
            doc.LineTokens.Add(lineTokens);

            int firstNonWs = 0;
            while (firstNonWs < rawLine.Length && char.IsWhiteSpace(rawLine[firstNonWs]))
                firstNonWs++;

            if (firstNonWs > 0)
            {
                lineTokens.Add(new MuteToken(
                    MuteTokenKind.Whitespace,
                    lineIdx,
                    0,
                    firstNonWs,
                    rawLine[..firstNonWs]));
            }

            // Blank spacer line
            if (firstNonWs >= rawLine.Length)
            {
                doc.Items.Add(new MuteCreditsItem(MuteCreditsItemKind.Spacer, lineIdx, string.Empty));
                continue;
            }

            // Full-line comment
            if (rawLine[firstNonWs] == '/' && firstNonWs + 1 < rawLine.Length && rawLine[firstNonWs + 1] == '/')
            {
                lineTokens.Add(new MuteToken(
                    MuteTokenKind.Comment,
                    lineIdx,
                    firstNonWs,
                    rawLine.Length - firstNonWs,
                    rawLine[firstNonWs..]));
                continue;
            }

            // Directive line: *bg.<name> bgm.<name> speed.<px> image.<key>*
            if (rawLine[firstNonWs] == '*')
            {
                ParseDirectiveLine(rawLine, firstNonWs, lineIdx, doc, project, lineTokens);
                continue;
            }

            // Heading / Subheading
            if (rawLine[firstNonWs] == '#')
            {
                bool isSubheading = firstNonWs + 1 < rawLine.Length && rawLine[firstNonWs + 1] == '#';
                int hashLen = isSubheading ? 2 : 1;
                lineTokens.Add(new MuteToken(
                    MuteTokenKind.KeywordStoryline,
                    lineIdx,
                    firstNonWs,
                    hashLen,
                    rawLine.Substring(firstNonWs, hashLen)));

                int textStart = firstNonWs + hashLen;
                while (textStart < rawLine.Length && char.IsWhiteSpace(rawLine[textStart]))
                    textStart++;

                if (textStart > firstNonWs + hashLen)
                {
                    lineTokens.Add(new MuteToken(
                        MuteTokenKind.Whitespace,
                        lineIdx,
                        firstNonWs + hashLen,
                        textStart - (firstNonWs + hashLen),
                        rawLine[(firstNonWs + hashLen)..textStart]));
                }

                string headingText = textStart < rawLine.Length
                    ? rawLine[textStart..].TrimEnd()
                    : string.Empty;

                if (headingText.Length > 0)
                {
                    lineTokens.Add(new MuteToken(
                        isSubheading ? MuteTokenKind.JsonPropertyKey : MuteTokenKind.SpeakerIdentifier,
                        lineIdx,
                        textStart,
                        headingText.Length,
                        headingText));
                    ValidateRichTextInLine(headingText, lineIdx, textStart, doc);
                }

                doc.Items.Add(new MuteCreditsItem(
                    isSubheading ? MuteCreditsItemKind.Subheading : MuteCreditsItemKind.Heading,
                    lineIdx,
                    headingText));
                continue;
            }

            string trimmedEnd = rawLine[firstNonWs..].TrimEnd();

            // Role: Name entry (ignoring colons inside [...] rich-text tags and URL schemes like https://)
            if (TryFindRoleSeparatorColon(trimmedEnd, out int relColonIdx))
            {
                string rawRole = trimmedEnd[..relColonIdx];
                string rawName = trimmedEnd[(relColonIdx + 1)..];
                string role = rawRole.Trim();
                string name = rawName.Trim();

                if (role.Length > 0 && name.Length > 0)
                {
                    int colonCol = firstNonWs + relColonIdx;
                    lineTokens.Add(new MuteToken(MuteTokenKind.JsonPropertyKey, lineIdx, firstNonWs, relColonIdx, rawRole));
                    lineTokens.Add(new MuteToken(MuteTokenKind.Colon, lineIdx, colonCol, 1, ":"));
                    if (colonCol + 1 < firstNonWs + trimmedEnd.Length)
                    {
                        int nameStartCol = colonCol + 1;
                        int nameLen = (firstNonWs + trimmedEnd.Length) - nameStartCol;
                        lineTokens.Add(new MuteToken(MuteTokenKind.DialogueString, lineIdx, nameStartCol, nameLen, rawLine.Substring(nameStartCol, nameLen)));
                    }

                    ValidateRichTextInLine(role, lineIdx, firstNonWs, doc);
                    ValidateRichTextInLine(name, lineIdx, colonCol + 1, doc);

                    doc.Items.Add(new MuteCreditsItem(MuteCreditsItemKind.RoleEntry, lineIdx, role, name));
                    continue;
                }
            }

            // Plain text line (with optional MuteRichText tags)
            lineTokens.Add(new MuteToken(
                MuteTokenKind.DialogueString,
                lineIdx,
                firstNonWs,
                trimmedEnd.Length,
                trimmedEnd));
            ValidateRichTextInLine(trimmedEnd, lineIdx, firstNonWs, doc);
            doc.Items.Add(new MuteCreditsItem(MuteCreditsItemKind.Text, lineIdx, trimmedEnd));
        }

        return doc;
    }

    public static MuteParsedScript ParseAsEditorScript(
        IReadOnlyList<string> lines,
        string filePath,
        MuteProject? project = null)
    {
        var doc = Parse(lines, filePath, project);
        var view = new MuteParsedScript
        {
            FilePath = doc.FilePath,
            LineToBeatIndices = new List<int>[doc.LineTokens.Count]
        };

        for (int i = 0; i < doc.LineTokens.Count; i++)
        {
            view.LineToBeatIndices[i] = new List<int>();
            view.LineTokens.Add(doc.LineTokens[i]);
        }

        view.Diagnostics.AddRange(doc.Diagnostics);
        return view;
    }

    public static bool TryResolveImageAssetPath(MuteProject project, string? imageKey, out string? resolvedPath)
    {
        resolvedPath = null;
        if (project == null || string.IsNullOrWhiteSpace(imageKey))
            return false;

        string trimmed = imageKey.Trim();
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

        return false;
    }

    public static bool TryLoadFromProject(
        MuteProject project,
        string? creditsKey,
        out MuteCreditsDocument document,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? openDocumentLines = null)
    {
        document = null!;
        if (project == null || string.IsNullOrWhiteSpace(creditsKey))
            return false;

        string key = creditsKey.Trim();
        if (!project.ResolvedAssetPaths.TryGetValue($"credits.{key}", out var resolvedPath) ||
            string.IsNullOrWhiteSpace(resolvedPath))
        {
            return false;
        }

        if (openDocumentLines != null && openDocumentLines.Count > 0)
        {
            string lookupPath = project.UsesDiskDirectoryScanning
                ? Path.GetFullPath(resolvedPath)
                : resolvedPath;
            if (openDocumentLines.TryGetValue(lookupPath, out var openLines))
            {
                document = Parse(openLines, resolvedPath, project);
                return true;
            }
        }

        try
        {
            string raw;
            if (project.AssetProvider is { } provider &&
                provider.TryNormalizeToRelativePath(resolvedPath, out string rel) &&
                provider.FileExists(rel))
            {
                raw = provider.ReadAllText(rel);
            }
            else if (project.UsesDiskDirectoryScanning && File.Exists(resolvedPath))
            {
                raw = File.ReadAllText(resolvedPath);
            }
            else
            {
                return false;
            }

            document = Parse(raw, resolvedPath, project);
            return true;
        }
        catch (Exception ex) when (ex is not InvalidDataException and not ObjectDisposedException)
        {
            return false;
        }
    }

    private static void ParseDirectiveLine(
        string rawLine,
        int openStarCol,
        int lineIdx,
        MuteCreditsDocument doc,
        MuteProject? project,
        List<MuteToken> lineTokens)
    {
        int n = rawLine.Length;
        lineTokens.Add(new MuteToken(MuteTokenKind.DirectiveDelimiter, lineIdx, openStarCol, 1, "*"));

        int closeStarCol = rawLine.IndexOf('*', openStarCol + 1);
        if (closeStarCol < 0)
        {
            if (openStarCol + 1 < n)
            {
                lineTokens.Add(new MuteToken(
                    MuteTokenKind.UnclosedDirective,
                    lineIdx,
                    openStarCol + 1,
                    n - (openStarCol + 1),
                    rawLine[(openStarCol + 1)..]));
            }

            doc.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                doc.FilePath,
                lineIdx,
                openStarCol,
                "CRED001",
                "Unclosed credits directive block (missing closing '*')."));
            return;
        }

        int i = openStarCol + 1;
        int directiveCount = 0;
        while (i < closeStarCol)
        {
            if (char.IsWhiteSpace(rawLine[i]))
            {
                int wsStart = i;
                while (i < closeStarCol && char.IsWhiteSpace(rawLine[i]))
                    i++;
                lineTokens.Add(new MuteToken(MuteTokenKind.Whitespace, lineIdx, wsStart, i - wsStart, rawLine[wsStart..i]));
                continue;
            }

            int segStart = i;
            while (i < closeStarCol && !char.IsWhiteSpace(rawLine[i]))
                i++;

            string tokenText = rawLine[segStart..i];
            directiveCount++;

            int dotIdx = tokenText.IndexOf('.');
            if (dotIdx <= 0 || dotIdx == tokenText.Length - 1)
            {
                lineTokens.Add(new MuteToken(MuteTokenKind.Unknown, lineIdx, segStart, tokenText.Length, tokenText));
                doc.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    doc.FilePath,
                    lineIdx,
                    segStart,
                    "CRED001",
                    $"Malformed credits directive '{tokenText}'. Expected category.value (e.g., bg.night_sky, bgm.theme, speed.60, or image.logo)."));
                continue;
            }

            string cat = tokenText[..dotIdx];
            string target = tokenText[(dotIdx + 1)..];
            lineTokens.Add(new MuteToken(MuteTokenKind.DirectiveCategory, lineIdx, segStart, dotIdx, cat));
            lineTokens.Add(new MuteToken(MuteTokenKind.DirectiveDot, lineIdx, segStart + dotIdx, 1, "."));
            lineTokens.Add(new MuteToken(MuteTokenKind.DirectiveTarget, lineIdx, segStart + dotIdx + 1, target.Length, target));

            ApplyCreditsDirective(cat, target, lineIdx, segStart, doc, project);
        }

        lineTokens.Add(new MuteToken(MuteTokenKind.DirectiveDelimiter, lineIdx, closeStarCol, 1, "*"));

        if (directiveCount == 0)
        {
            doc.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Warning,
                doc.FilePath,
                lineIdx,
                openStarCol,
                "CRED001",
                "Empty credits directive block '**'."));
        }

        // Allow optional trailing whitespace and // comment after closing '*'
        int after = closeStarCol + 1;
        while (after < n && char.IsWhiteSpace(rawLine[after]))
            after++;

        if (after > closeStarCol + 1)
        {
            lineTokens.Add(new MuteToken(MuteTokenKind.Whitespace, lineIdx, closeStarCol + 1, after - (closeStarCol + 1), rawLine[(closeStarCol + 1)..after]));
        }

        if (after < n)
        {
            if (rawLine[after] == '/' && after + 1 < n && rawLine[after + 1] == '/')
            {
                lineTokens.Add(new MuteToken(MuteTokenKind.Comment, lineIdx, after, n - after, rawLine[after..]));
            }
            else
            {
                lineTokens.Add(new MuteToken(MuteTokenKind.Unknown, lineIdx, after, n - after, rawLine[after..]));
                doc.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    doc.FilePath,
                    lineIdx,
                    after,
                    "CRED001",
                    $"Unexpected trailing text '{rawLine[after..].Trim()}' after credits directive block."));
            }
        }
    }

    private static void ApplyCreditsDirective(
        string category,
        string target,
        int lineIdx,
        int startCol,
        MuteCreditsDocument doc,
        MuteProject? project)
    {
        switch (category.ToLowerInvariant())
        {
            case "bg":
            case "background":
                if (string.Equals(target, "none", StringComparison.OrdinalIgnoreCase))
                {
                    doc.BackgroundKey = null;
                }
                else
                {
                    doc.BackgroundKey = target;
                    if (project != null && !TryResolveImageAssetPath(project, target, out _))
                    {
                        doc.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Warning,
                            doc.FilePath,
                            lineIdx,
                            startCol,
                            "CRED002",
                            $"Credits background '{target}' not found in assets/bg/ or assets/ui/."));
                    }
                }
                break;

            case "bgm":
            case "music":
                if (string.Equals(target, "stop", StringComparison.OrdinalIgnoreCase))
                {
                    doc.BgmKey = null;
                    doc.ExplicitBgmStop = true;
                }
                else
                {
                    doc.BgmKey = target;
                    doc.ExplicitBgmStop = false;
                    if (project != null && !project.BgmKeys.Contains(target))
                    {
                        doc.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Warning,
                            doc.FilePath,
                            lineIdx,
                            startCol,
                            "CRED003",
                            $"Credits BGM '{target}' not found in assets/bgm/."));
                    }
                }
                break;

            case "speed":
                if (!float.TryParse(target, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedSpeed) ||
                    !float.IsFinite(parsedSpeed) ||
                    parsedSpeed <= 0.0f)
                {
                    doc.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Warning,
                        doc.FilePath,
                        lineIdx,
                        startCol,
                        "CRED004",
                        $"Invalid credits scroll speed '{target}'. Expected a positive number between {MuteCreditsDocument.MinScrollSpeedPxPerSec:0} and {MuteCreditsDocument.MaxScrollSpeedPxPerSec:0} px/sec."));
                }
                else
                {
                    float clamped = Math.Clamp(
                        parsedSpeed,
                        MuteCreditsDocument.MinScrollSpeedPxPerSec,
                        MuteCreditsDocument.MaxScrollSpeedPxPerSec);
                    if (MathF.Abs(clamped - parsedSpeed) > 0.001f)
                    {
                        doc.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Warning,
                            doc.FilePath,
                            lineIdx,
                            startCol,
                            "CRED004",
                            $"Credits scroll speed '{target}' was clamped to {clamped:0} px/sec (valid range {MuteCreditsDocument.MinScrollSpeedPxPerSec:0}..{MuteCreditsDocument.MaxScrollSpeedPxPerSec:0})."));
                    }
                    doc.ScrollSpeedPxPerSec = clamped;
                }
                break;

            case "image":
            case "img":
                doc.Items.Add(new MuteCreditsItem(MuteCreditsItemKind.Image, lineIdx, target));
                if (project != null && !TryResolveImageAssetPath(project, target, out _))
                {
                    doc.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Warning,
                        doc.FilePath,
                        lineIdx,
                        startCol,
                        "CRED005",
                        $"Credits inline image '{target}' not found in assets/bg/ or assets/ui/."));
                }
                break;

            default:
                doc.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Warning,
                    doc.FilePath,
                    lineIdx,
                    startCol,
                    "CRED001",
                    $"Unknown credits directive '{category}.{target}'. Supported directives: bg.<name>, bgm.<name>, speed.<px_per_sec>, image.<key>."));
                break;
        }
    }

    private static bool TryFindRoleSeparatorColon(string text, out int colonIndex)
    {
        colonIndex = -1;
        bool inBracket = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                i++;
                continue;
            }

            if (c == '[')
            {
                inBracket = true;
                continue;
            }

            if (c == ']' && inBracket)
            {
                inBracket = false;
                continue;
            }

            if (!inBracket && c == ':')
            {
                // Do not treat URL schemes like http:// or https:// as Role: Name entries
                if (i + 2 < text.Length && text[i + 1] == '/' && text[i + 2] == '/')
                    continue;

                colonIndex = i;
                return true;
            }
        }

        return false;
    }

    private static void ValidateRichTextInLine(string text, int lineIdx, int baseCol, MuteCreditsDocument doc)
    {
        int n = text.Length;
        for (int i = 0; i < n; i++)
        {
            if (text[i] == '\\' && i + 1 < n)
            {
                i++;
                continue;
            }

            if (text[i] == '[' &&
                MuteRichText.TryMatchBracketTag(text, i, n, out var span, out bool matched) &&
                matched)
            {
                if (!span.IsValid && !string.IsNullOrEmpty(span.ErrorMessage))
                {
                    doc.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Warning,
                        doc.FilePath,
                        lineIdx,
                        baseCol + span.RawTokenOffset,
                        "CRED006",
                        span.ErrorMessage));
                }
                i += Math.Max(0, span.RawTokenLength - 1);
            }
        }
    }
}
