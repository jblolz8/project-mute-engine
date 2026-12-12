using System.Text;
using System.Text.RegularExpressions;

namespace MuteEngine.Core.Project;

/// <summary>
/// Evaluates .gitignore-style glob patterns from a project's .muteignore file.
/// Matched entries remain visible (dimmed) in the Studio Project Directory,
/// while being excluded from the asset registry, linter, and .mpak builds.
/// </summary>
public sealed class MuteIgnoreFilter
{
    public static MuteIgnoreFilter Empty { get; } = new([]);

    private readonly List<CompiledRule> _rules;

    private sealed record CompiledRule(
        Regex Pattern,
        bool IsNegation,
        bool DirectoryOnly);

    private MuteIgnoreFilter(List<CompiledRule> rules)
    {
        _rules = rules;
    }

    public int RuleCount => _rules.Count;

    public static string GetDefaultMuteIgnoreContent() =>
        """
        # Mute Engine Ignore Rules (.muteignore)
        # Ignored files stay visible (dimmed) in Studio, and are excluded from linting & .mpak exports.

        # Build outputs & archives
        build/
        *.mpak

        # Temporary & backup files
        *~
        *.bak
        *.tmp

        # Work-in-progress art & audio source files
        *.mart
        *.kra
        *.psd
        *.psb
        *.xcf
        *.clip
        *.ase
        *.aseprite
        *.blend

        # OS metadata
        .DS_Store
        Thumbs.db
        desktop.ini
        """;

    public static MuteIgnoreFilter LoadFromProjectRoot(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
            return Empty;

        string ignorePath = Path.Combine(rootDirectory, MuteProject.MuteIgnoreFileName);
        if (!File.Exists(ignorePath))
            return Empty;

        try
        {
            string text = File.ReadAllText(ignorePath);
            return Parse(text);
        }
        catch
        {
            return Empty;
        }
    }

    public static MuteIgnoreFilter FromLines(IEnumerable<string>? lines)
    {
        if (lines == null)
            return Empty;
        return Parse(string.Join("\n", lines));
    }

    public static MuteIgnoreFilter Parse(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return Empty;

        var rules = new List<CompiledRule>();
        string[] lines = content.Replace("\r\n", "\n", StringComparison.Ordinal)
                                .Replace('\r', '\n')
                                .Split('\n');

        foreach (string rawLine in lines)
        {
            string line = TrimUnescapedTrailingSpaces(rawLine);
            string trimmedStart = line.TrimStart();
            if (string.IsNullOrEmpty(trimmedStart))
                continue;

            if (trimmedStart.StartsWith('#'))
                continue;

            string pat = trimmedStart;
            if (pat.StartsWith(@"\#", StringComparison.Ordinal))
                pat = pat[1..];

            bool isNegation = false;
            if (pat.StartsWith('!'))
            {
                isNegation = true;
                pat = pat[1..];
            }
            else if (pat.StartsWith(@"\!", StringComparison.Ordinal))
            {
                pat = pat[1..];
            }

            pat = pat.Replace('\\', '/');
            if (string.IsNullOrEmpty(pat))
                continue;

            bool directoryOnly = pat.EndsWith('/');
            if (directoryOnly)
                pat = pat.TrimEnd('/');

            if (string.IsNullOrEmpty(pat))
                continue;

            bool anchoredToRoot = pat.StartsWith('/');
            if (anchoredToRoot)
                pat = pat.TrimStart('/');

            // Per .gitignore rules, a slash anywhere inside the remaining pattern also anchors it to root.
            if (pat.Contains('/'))
                anchoredToRoot = true;

            if (string.IsNullOrEmpty(pat))
                continue;

            Regex regex = CompileGlobRegex(pat, anchoredToRoot);
            rules.Add(new CompiledRule(regex, isNegation, directoryOnly));
        }

        return rules.Count == 0 ? Empty : new MuteIgnoreFilter(rules);
    }

    public bool IsIgnored(string relativePath, bool isDirectory)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return false;

        string norm = relativePath.Trim().Replace('\\', '/').Trim('/');
        if (string.IsNullOrEmpty(norm))
            return false;

        // Never allow project.mute.json itself to be ignored
        if (string.Equals(norm, MuteProject.ProjectFileName, StringComparison.OrdinalIgnoreCase))
            return false;

        // Built-in rule: .mart (Mute Art) work-in-progress source files are always ignored for runtime/export
        if (!isDirectory && norm.EndsWith(MuteAssetTypes.ArtExtension, StringComparison.OrdinalIgnoreCase))
            return true;

        if (_rules.Count == 0)
            return false;

        // Check ancestor directories first (so e.g. `build/` ignores `build/release.mpak` unless negated)
        string[] segments = norm.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var prefixBuilder = new StringBuilder(norm.Length);

        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (i > 0)
                prefixBuilder.Append('/');
            prefixBuilder.Append(segments[i]);

            string ancestorRel = prefixBuilder.ToString();
            if (EvaluateSinglePath(ancestorRel, isDirectory: true) == true)
            {
                // Ancestor folder is ignored; check if a later negation rule explicitly un-ignores this path
                bool? selfOverride = EvaluateNegationOverride(norm, isDirectory);
                if (selfOverride == false)
                    return false;
                return true;
            }
        }

        return EvaluateSinglePath(norm, isDirectory) == true;
    }

    /// <summary>
    /// Evaluates whether the compiled rules themselves match <paramref name="relativePath"/>,
    /// bypassing the built-in safety exemption for <c>project.mute.json</c> (used by <c>IGN004</c> linting).
    /// </summary>
    public bool MatchesRuleRaw(string relativePath, bool isDirectory)
    {
        if (_rules.Count == 0 || string.IsNullOrWhiteSpace(relativePath))
            return false;

        string norm = relativePath.Trim().Replace('\\', '/').Trim('/');
        if (string.IsNullOrEmpty(norm))
            return false;

        return EvaluateSinglePath(norm, isDirectory) == true;
    }

    private bool? EvaluateSinglePath(string normPath, bool isDirectory)
    {
        bool? ignored = null;
        foreach (var rule in _rules)
        {
            if (rule.DirectoryOnly && !isDirectory)
                continue;

            if (rule.Pattern.IsMatch(normPath))
                ignored = !rule.IsNegation;
        }
        return ignored;
    }

    private bool? EvaluateNegationOverride(string normPath, bool isDirectory)
    {
        bool? state = null;
        foreach (var rule in _rules)
        {
            if (rule.DirectoryOnly && !isDirectory)
                continue;

            if (rule.IsNegation && rule.Pattern.IsMatch(normPath))
                state = false;
            else if (!rule.IsNegation && state == false && rule.Pattern.IsMatch(normPath))
                state = true;
        }
        return state;
    }

    private static Regex CompileGlobRegex(string pattern, bool anchoredToRoot)
    {
        var sb = new StringBuilder();
        sb.Append(anchoredToRoot ? "^" : "(?:^|.*/)");

        int i = 0;
        while (i < pattern.Length)
        {
            if (i + 2 < pattern.Length &&
                pattern[i] == '*' && pattern[i + 1] == '*' && pattern[i + 2] == '/')
            {
                sb.Append("(?:.*/)?");
                i += 3;
                continue;
            }

            if (i + 2 < pattern.Length &&
                pattern[i] == '/' && pattern[i + 1] == '*' && pattern[i + 2] == '*' &&
                i + 3 == pattern.Length)
            {
                sb.Append("(?:/.*)?");
                i += 3;
                continue;
            }

            if (i + 1 < pattern.Length && pattern[i] == '*' && pattern[i + 1] == '*')
            {
                sb.Append(".*");
                i += 2;
                continue;
            }

            char ch = pattern[i];
            if (ch == '*')
            {
                sb.Append("[^/]*");
            }
            else if (ch == '?')
            {
                sb.Append("[^/]");
            }
            else
            {
                sb.Append(Regex.Escape(ch.ToString()));
            }
            i++;
        }

        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }

    private static string TrimUnescapedTrailingSpaces(string line)
    {
        int end = line.Length;
        while (end > 0 && (line[end - 1] == ' ' || line[end - 1] == '\t'))
        {
            if (end >= 2 && line[end - 2] == '\\')
            {
                // Keep escaped space (strip the backslash)
                return line[..(end - 2)] + line[end - 1];
            }
            end--;
        }
        return line[..end];
    }
}
