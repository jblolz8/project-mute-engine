using MuteEngine.Core.Project;

namespace MuteEngine.Core.Scripting;

public enum MuteCompletionKind
{
    Character,
    Variable,
    Function,
    Keyword,
    DirectiveCategory,
    Expression,
    Position,
    Background,
    Transition,
    Bgm,
    Sfx,
    HideTarget,
    ShowTarget,
    ClearTarget,
    PauseDuration,
    Credits
}

public sealed record MuteCompletionItem(
    string Label,
    string InsertText,
    MuteCompletionKind Kind,
    string Badge,
    string Detail,
    int ReplaceStartCol,
    int ReplaceLength,
    bool ChainsIntoTarget = false,
    string? SearchAlias = null);

public static class MuteCompletionProvider
{
    public static List<MuteCompletionItem> GetCompletions(
        MuteParsedScript parsed,
        IReadOnlyList<string> lines,
        int cursorLine,
        int cursorCol,
        MuteProject? project = null,
        bool isManualTrigger = false,
        MuteProjectScriptIndex? scriptIndex = null)
    {
        var results = new List<MuteCompletionItem>();
        if (lines.Count == 0 || cursorLine < 0 || cursorLine >= lines.Count)
            return results;

        string line = lines[cursorLine] ?? string.Empty;
        int col = Math.Clamp(cursorCol, 0, line.Length);

        // Special case: inside `jump "<storyline>"` quotes -> suggest storyline names!
        if (TryBuildJumpStorylineQuoteCompletions(parsed, line, col, isManualTrigger, scriptIndex, results))
            return results;

        // Special case: inside `credits "<name>"` quotes -> suggest .mcredits keys!
        if (TryBuildCreditsQuoteCompletions(line, col, project, results))
            return results;

        // 1. Scan prefix up to cursorCol to check if inside comment, string literal, or directive block
        bool inString = false;
        int starCount = 0;
        int lastOpenStarCol = -1;

        for (int i = 0; i < col; i++)
        {
            char c = line[i];
            if (inString)
            {
                if (c == '\\' && i + 1 < col)
                {
                    i++;
                    continue;
                }
                if (c == '"')
                {
                    inString = false;
                }
                continue;
            }

            // Comment start outside string -> never trigger inside comments
            if (c == '/' && i + 1 < line.Length && line[i + 1] == '/')
            {
                return results;
            }

            if (c == '"')
            {
                inString = true;
                continue;
            }

            if (c == '*')
            {
                starCount++;
                if ((starCount & 1) == 1)
                {
                    lastOpenStarCol = i;
                }
            }
        }

        // Never trigger inside dialogue strings "..."
        if (inString)
            return results;

        // Expression / Control-flow line completions (`if ...`, `else ...`, `input_text ...`, `jump ...`, `credits ...`, `x = ...`)
        if (MuteLexer.IsControlOrExpressionLine(line))
        {
            BuildExpressionOrControlCompletions(parsed, line, col, project, isManualTrigger, scriptIndex, results);
            return results;
        }

        // Check if this is a `char <id> = "<Name>"` declaration line after `char `
        int firstNonWs = 0;
        while (firstNonWs < line.Length && char.IsWhiteSpace(line[firstNonWs]))
            firstNonWs++;

        if (firstNonWs + 4 <= line.Length &&
            string.Compare(line, firstNonWs, "char", 0, 4, StringComparison.Ordinal) == 0 &&
            (firstNonWs + 4 == line.Length || char.IsWhiteSpace(line[firstNonWs + 4])) &&
            col > firstNonWs + 4)
        {
            return results;
        }

        string? activeSpeaker = ResolveActiveSpeakerAtPosition(parsed, lines, cursorLine, col, firstNonWs);

        // Zone A: Inside an open *...* directive block
        if ((starCount & 1) == 1 && lastOpenStarCol >= 0)
        {
            BuildDirectiveCompletions(
                parsed,
                line,
                col,
                lastOpenStarCol,
                activeSpeaker,
                project,
                isManualTrigger,
                results);
            return results;
        }

        // Zone B: Speaker identifier at line start OR right after leading closed *...* stage block(s)
        bool anyQuoteBeforeCursor = false;
        int speakerZoneStart = firstNonWs;
        int scan = firstNonWs;
        while (scan < col)
        {
            if (line[scan] == '"')
            {
                anyQuoteBeforeCursor = true;
                break;
            }

            if (line[scan] == '*')
            {
                scan++;
                while (scan < col && line[scan] != '*')
                    scan++;
                if (scan < col && line[scan] == '*')
                    scan++;
                while (scan < col && char.IsWhiteSpace(line[scan]))
                    scan++;
                speakerZoneStart = scan;
                continue;
            }

            break;
        }

        if (!anyQuoteBeforeCursor && col >= speakerZoneStart)
        {
            bool inSpeakerWord = true;
            for (int i = speakerZoneStart; i < col; i++)
            {
                if (!IsIdentifierChar(line[i]))
                {
                    inSpeakerWord = false;
                    break;
                }
            }

            if (inSpeakerWord)
            {
                if (col == speakerZoneStart && !isManualTrigger)
                    return results;

                int wordEnd = col;
                while (wordEnd < line.Length && IsIdentifierChar(line[wordEnd]))
                    wordEnd++;

                string prefix = line[speakerZoneStart..col];
                int replaceLen = wordEnd - speakerZoneStart;

                var candidates = new List<MuteCompletionItem>();
                foreach (var kv in parsed.Characters.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    candidates.Add(new MuteCompletionItem(
                        Label: kv.Key,
                        InsertText: kv.Key + " ",
                        Kind: MuteCompletionKind.Character,
                        Badge: "[char]",
                        Detail: $"\"{kv.Value.DisplayName}\"",
                        ReplaceStartCol: speakerZoneStart,
                        ReplaceLength: replaceLen));
                }

                candidates.Add(new MuteCompletionItem(
                    Label: "clear",
                    InsertText: "clear",
                    Kind: MuteCompletionKind.Keyword,
                    Badge: "[kw]",
                    Detail: "Hide dialogue box & speaker nameplate",
                    ReplaceStartCol: speakerZoneStart,
                    ReplaceLength: replaceLen));

                if (speakerZoneStart == firstNonWs)
                {
                    (string Kw, string Ins, string Desc)[] lineKeywords =
                    [
                        ("char", "char ", "char id = \"Display Name\""),
                        ("global", "global ", "global char id = \"Name\" / global var = 0"),
                        ("storyline", "storyline \"", "storyline \"name\" { ... }"),
                        ("jump", "jump \"", "jump \"storyline_name\""),
                        ("return", "return", "Exit current storyline early"),
                        ("credits", "credits \"", "Roll scrolling .mcredits sequence"),
                        ("input_text", "input_text ", "input_text variable_name"),
                        ("input_choice", "input_choice ", "input_choice var [ \"key\": \"Label\" ]"),
                        ("if", "if ", "if condition {"),
                        ("else", "else ", "else { / else if condition {"),
                        ("switch", "switch ", "switch variable {"),
                        ("case", "case ", "case \"value\":"),
                        ("default", "default: ", "default: fallback branch"),
                        ("while", "while ", "while condition {"),
                        ("break", "break", "Exit enclosing while loop"),
                        ("continue", "continue", "Next iteration of while loop")
                    ];

                    foreach (var (kw, ins, desc) in lineKeywords)
                    {
                        candidates.Add(new MuteCompletionItem(
                            Label: kw,
                            InsertText: ins,
                            Kind: MuteCompletionKind.Keyword,
                            Badge: "[kw]",
                            Detail: desc,
                            ReplaceStartCol: speakerZoneStart,
                            ReplaceLength: replaceLen));
                    }
                }

                FilterAndAddCandidates(candidates, prefix, isManualTrigger, results);
            }
        }

        return results;
    }

    private static bool TryBuildJumpStorylineQuoteCompletions(
        MuteParsedScript parsed,
        string line,
        int col,
        bool isManualTrigger,
        MuteProjectScriptIndex? scriptIndex,
        List<MuteCompletionItem> results) =>
        TryBuildKeywordQuoteCompletions(
            line,
            col,
            "jump",
            (startCol, replaceLen) => BuildStorylineCompletionItems(parsed, scriptIndex, startCol, replaceLen, includeLeadingQuote: false, appendClosingQuote: true),
            results);

    private static bool TryBuildCreditsQuoteCompletions(
        string line,
        int col,
        MuteProject? project,
        List<MuteCompletionItem> results) =>
        TryBuildKeywordQuoteCompletions(
            line,
            col,
            "credits",
            (startCol, replaceLen) => BuildCreditsCompletionItems(project, startCol, replaceLen, includeLeadingQuote: false, appendClosingQuote: true),
            results);

    private static bool TryBuildKeywordQuoteCompletions(
        string line,
        int col,
        string keyword,
        Func<int, int, List<MuteCompletionItem>> buildCandidates,
        List<MuteCompletionItem> results)
    {
        string trimmedLeft = line[..col].TrimStart();
        int wsSkipped = line[..col].Length - trimmedLeft.Length;
        if (!trimmedLeft.StartsWith(keyword, StringComparison.Ordinal))
            return false;

        int afterKeyword = wsSkipped + keyword.Length;
        if (afterKeyword < col && IsIdentifierChar(line[afterKeyword]))
            return false;

        while (afterKeyword < col && char.IsWhiteSpace(line[afterKeyword]))
            afterKeyword++;

        if (afterKeyword >= col || line[afterKeyword] != '"')
            return false;

        int quoteContentStart = afterKeyword + 1;
        for (int i = quoteContentStart; i < col; i++)
        {
            if (line[i] == '"')
                return false;
        }

        int replaceEnd = col;
        bool hasClosingQuote = false;
        while (replaceEnd < line.Length && line[replaceEnd] != '"')
            replaceEnd++;
        if (replaceEnd < line.Length && line[replaceEnd] == '"')
        {
            hasClosingQuote = true;
            replaceEnd++;
        }

        string prefix = line[quoteContentStart..col];
        int replaceLen = replaceEnd - quoteContentStart;
        var candidates = buildCandidates(quoteContentStart, replaceLen);
        if (!hasClosingQuote || candidates.Count > 0)
        {
            FilterAndAddCandidates(candidates, prefix, isManualTrigger: true, results);
        }
        return true;
    }

    private static List<MuteCompletionItem> BuildCreditsCompletionItems(
        MuteProject? project,
        int replaceStartCol,
        int replaceLen,
        bool includeLeadingQuote,
        bool appendClosingQuote)
    {
        var list = new List<MuteCompletionItem>();
        if (project == null)
            return list;

        foreach (string key in project.CreditsKeys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            string ins = (includeLeadingQuote ? "\"" : "") + key + (appendClosingQuote ? "\"" : "");
            string detail = project.ResolvedAssetPaths.TryGetValue($"credits.{key}", out var path)
                ? Path.GetFileName(path)
                : $"{key}.mcredits";
            list.Add(new MuteCompletionItem(
                key,
                ins,
                MuteCompletionKind.Credits,
                "[cred]",
                detail,
                replaceStartCol,
                replaceLen));
        }

        return list;
    }

    private static List<MuteCompletionItem> BuildStorylineCompletionItems(
        MuteParsedScript parsed,
        MuteProjectScriptIndex? scriptIndex,
        int replaceStartCol,
        int replaceLen,
        bool includeLeadingQuote,
        bool appendClosingQuote)
    {
        var list = new List<MuteCompletionItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (scriptIndex != null)
        {
            foreach (var loc in scriptIndex.OrderedStorylines)
            {
                if (!seen.Add(loc.Name))
                    continue;
                string ins = (includeLeadingQuote ? "\"" : "") + loc.Name + (appendClosingQuote ? "\"" : "");
                list.Add(new MuteCompletionItem(
                    loc.Name,
                    ins,
                    MuteCompletionKind.Keyword,
                    "[story]",
                    $"{loc.RelativePath}:{loc.HeaderLine + 1}",
                    replaceStartCol,
                    replaceLen));
            }
        }

        foreach (string name in parsed.StorylineOrder)
        {
            if (!seen.Add(name))
                continue;
            string ins = (includeLeadingQuote ? "\"" : "") + name + (appendClosingQuote ? "\"" : "");
            list.Add(new MuteCompletionItem(
                name,
                ins,
                MuteCompletionKind.Keyword,
                "[story]",
                "Storyline in current script",
                replaceStartCol,
                replaceLen));
        }

        return list;
    }

    private static void BuildExpressionOrControlCompletions(
        MuteParsedScript parsed,
        string line,
        int col,
        MuteProject? project,
        bool isManualTrigger,
        MuteProjectScriptIndex? scriptIndex,
        List<MuteCompletionItem> results)
    {
        int wordStart = col;
        while (wordStart > 0 && IsIdentifierChar(line[wordStart - 1]))
            wordStart--;

        int wordEnd = col;
        while (wordEnd < line.Length && IsIdentifierChar(line[wordEnd]))
            wordEnd++;

        string prefix = line[wordStart..col];
        string beforeWord = line[..wordStart].TrimEnd();

        // Right after `jump ` (before typing opening quote) -> suggest `"storyline"`
        if (beforeWord.EndsWith("jump", StringComparison.Ordinal) &&
            (beforeWord.Length == 4 || !IsIdentifierChar(beforeWord[^5])))
        {
            var storyItems = BuildStorylineCompletionItems(parsed, scriptIndex, wordStart, wordEnd - wordStart, includeLeadingQuote: true, appendClosingQuote: true);
            FilterAndAddCandidates(storyItems, prefix, isManualTrigger: true, results);
            return;
        }

        // Right after `credits ` (before typing opening quote) -> suggest `"<creditsKey>"`
        if (beforeWord.EndsWith("credits", StringComparison.Ordinal) &&
            (beforeWord.Length == 7 || !IsIdentifierChar(beforeWord[^8])))
        {
            var creditItems = BuildCreditsCompletionItems(project, wordStart, wordEnd - wordStart, includeLeadingQuote: true, appendClosingQuote: true);
            FilterAndAddCandidates(creditItems, prefix, isManualTrigger: true, results);
            return;
        }

        if (prefix.Length == 0 && !isManualTrigger)
            return;

        int replaceLen = wordEnd - wordStart;
        var candidates = new List<MuteCompletionItem>();

        // Right after `global ` -> suggest `char`
        if (beforeWord.EndsWith("global", StringComparison.Ordinal) &&
            (beforeWord.Length == 6 || !IsIdentifierChar(beforeWord[^7])))
        {
            candidates.Add(new MuteCompletionItem(
                "char",
                "char ",
                MuteCompletionKind.Keyword,
                "[kw]",
                "global char id = \"Display Name\"",
                wordStart,
                replaceLen));
            FilterAndAddCandidates(candidates, prefix, isManualTrigger, results);
            return;
        }

        // Right after `input_text ` -> suggest declared character/variable targets
        if (beforeWord.EndsWith("input_text", StringComparison.Ordinal) &&
            (beforeWord.Length == 10 || !IsIdentifierChar(beforeWord[^11])))
        {
            foreach (string varName in parsed.DeclaredVariables.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                string detail = parsed.Characters.TryGetValue(varName, out var cDecl)
                    ? $"Character (default \"{cDecl.DisplayName}\")"
                    : "Script variable";
                candidates.Add(new MuteCompletionItem(
                    varName,
                    varName,
                    MuteCompletionKind.Variable,
                    "[var]",
                    detail,
                    wordStart,
                    replaceLen));
            }
            FilterAndAddCandidates(candidates, prefix, isManualTrigger, results);
            return;
        }

        // Right after `}` or `else` -> suggest `else` / `if`
        if (beforeWord.EndsWith('}'))
        {
            candidates.Add(new MuteCompletionItem(
                "else",
                "else ",
                MuteCompletionKind.Keyword,
                "[kw]",
                "} else { or } else if condition {",
                wordStart,
                replaceLen));
            FilterAndAddCandidates(candidates, prefix, isManualTrigger, results);
            return;
        }

        if (beforeWord.EndsWith("else", StringComparison.Ordinal) &&
            (beforeWord.Length == 4 || !IsIdentifierChar(beforeWord[^5])))
        {
            candidates.Add(new MuteCompletionItem(
                "if",
                "if ",
                MuteCompletionKind.Keyword,
                "[kw]",
                "else if condition {",
                wordStart,
                replaceLen));
            FilterAndAddCandidates(candidates, prefix, isManualTrigger, results);
            return;
        }

        // General expression context: variables, built-in functions, word operators, booleans
        foreach (string varName in parsed.DeclaredVariables.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            candidates.Add(new MuteCompletionItem(
                varName,
                varName,
                MuteCompletionKind.Variable,
                "[var]",
                parsed.Characters.ContainsKey(varName) ? "Character variable" : "Variable",
                wordStart,
                replaceLen));
        }

        (string Fn, string Desc)[] funcs =
        [
            ("normalized", "Trim & lowercase string: normalized(x)"),
            ("lowercase", "Lowercase string: lowercase(x)"),
            ("uppercase", "Uppercase string: uppercase(x)"),
            ("trim", "Trim whitespace: trim(x)"),
            ("length", "Character length: length(x)")
        ];
        foreach (var (fn, desc) in funcs)
        {
            candidates.Add(new MuteCompletionItem(
                fn + "()",
                fn + "(",
                MuteCompletionKind.Function,
                "[fn]",
                desc,
                wordStart,
                replaceLen,
                SearchAlias: fn));
        }

        (string Op, string Insert, string Desc)[] ops =
        [
            ("equals", "equals ", "Equal to (==)"),
            ("not_equals", "not_equals ", "Not equal to (!=)"),
            ("match_in", "match_in (", "Match any value in list"),
            ("not_match_in", "not_match_in (", "Match none in list"),
            ("greater_than", "greater_than ", "Greater than (>)"),
            ("less_than", "less_than ", "Less than (<)"),
            ("greater_or_equal", "greater_or_equal ", "Greater or equal (>=)"),
            ("less_or_equal", "less_or_equal ", "Less or equal (<=)"),
            ("and", "and ", "Logical AND (&&)"),
            ("or", "or ", "Logical OR (||)"),
            ("not", "not ", "Logical NOT (!)"),
            ("true", "true", "Boolean true"),
            ("false", "false", "Boolean false")
        ];
        foreach (var (op, ins, desc) in ops)
        {
            candidates.Add(new MuteCompletionItem(
                op,
                ins,
                MuteCompletionKind.Keyword,
                "[op]",
                desc,
                wordStart,
                replaceLen));
        }

        FilterAndAddCandidates(candidates, prefix, isManualTrigger, results);
    }

    private static void BuildDirectiveCompletions(
        MuteParsedScript parsed,
        string line,
        int col,
        int lastOpenStarCol,
        string? activeSpeaker,
        MuteProject? project,
        bool isManualTrigger,
        List<MuteCompletionItem> results)
    {
        // Directives inside *...* are space-separated (commas are not used, and no spaces are allowed after '.')
        int segmentStart = lastOpenStarCol + 1;
        for (int i = lastOpenStarCol + 1; i < col; i++)
        {
            if (line[i] == ',')
                return;

            if (char.IsWhiteSpace(line[i]))
                segmentStart = i + 1;
        }

        // If the user typed a space immediately after a dot (e.g., `*expression. `), do not suggest anything
        if (segmentStart > lastOpenStarCol + 1)
        {
            int prevNonWs = segmentStart - 1;
            while (prevNonWs > lastOpenStarCol && char.IsWhiteSpace(line[prevNonWs]))
                prevNonWs--;

            if (prevNonWs > lastOpenStarCol && line[prevNonWs] == '.')
                return;
        }

        // If an earlier `show.<char>` directive appears inside the same open *...* block, scope expressions to that character
        if (segmentStart > lastOpenStarCol + 1)
        {
            string priorInBlock = line[(lastOpenStarCol + 1)..segmentStart];
            string[] priorTokens = priorInBlock.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            foreach (string tok in priorTokens)
            {
                if (tok.StartsWith("show.", StringComparison.OrdinalIgnoreCase) && tok.Length > 5)
                {
                    activeSpeaker = tok[5..];
                }
            }
        }

        string activeSegment = line[segmentStart..col];

        int tokenEnd = col;
        while (tokenEnd < line.Length && IsIdentifierChar(line[tokenEnd]))
            tokenEnd++;

        int dotIndex = activeSegment.IndexOf('.');
        if (dotIndex < 0)
        {
            // Sub-case A1: Suggesting Directive Categories before the dot
            string catPrefix = activeSegment.Trim();
            int replaceLen = Math.Max(0, tokenEnd - segmentStart);

            var categories = BuildCategoryCandidates(activeSpeaker, segmentStart, replaceLen);
            FilterAndAddCandidates(categories, catPrefix, isManualTrigger, results);
            return;
        }

        // Sub-case A2: Suggesting Directive Targets after the dot (`category.<target>`)
        string category = activeSegment[..dotIndex].Trim().ToLowerInvariant();
        int targetStartCol = segmentStart + dotIndex + 1;
        if (targetStartCol > col)
            return;

        string targetPrefix = line[targetStartCol..col];
        int targetReplaceLen = Math.Max(0, tokenEnd - targetStartCol);

        var targets = BuildTargetCandidates(
            category,
            activeSpeaker,
            parsed,
            project,
            targetStartCol,
            targetReplaceLen);

        FilterAndAddCandidates(targets, targetPrefix, isManualTrigger, results);
    }

    private static List<MuteCompletionItem> BuildCategoryCandidates(
        string? activeSpeaker,
        int replaceStartCol,
        int replaceLen)
    {
        var list = new List<MuteCompletionItem>();
        bool hasSpeaker = !string.IsNullOrEmpty(activeSpeaker);
        string speakerHint = hasSpeaker ? $"'{activeSpeaker}'" : "active speaker";

        var charCategories = new[]
        {
            new MuteCompletionItem(
                "expression.",
                "expression.",
                MuteCompletionKind.DirectiveCategory,
                "[dir]",
                $"Sprite expression for {speakerHint}",
                replaceStartCol,
                replaceLen,
                ChainsIntoTarget: true,
                SearchAlias: "expr"),
            new MuteCompletionItem(
                "position.",
                "position.",
                MuteCompletionKind.DirectiveCategory,
                "[dir]",
                $"Stage slot for {speakerHint}",
                replaceStartCol,
                replaceLen,
                ChainsIntoTarget: true,
                SearchAlias: "pos"),
            new MuteCompletionItem(
                "hide",
                "hide",
                MuteCompletionKind.DirectiveCategory,
                "[dir]",
                $"Hide {speakerHint} (or *hide.all*)",
                replaceStartCol,
                replaceLen,
                ChainsIntoTarget: false),
            new MuteCompletionItem(
                "show",
                "show",
                MuteCompletionKind.DirectiveCategory,
                "[dir]",
                $"Show {speakerHint} sprite",
                replaceStartCol,
                replaceLen,
                ChainsIntoTarget: false)
        };

        var stageCategories = new[]
        {
            new MuteCompletionItem(
                "bg.",
                "bg.",
                MuteCompletionKind.DirectiveCategory,
                "[dir]",
                "Set stage background",
                replaceStartCol,
                replaceLen,
                ChainsIntoTarget: true,
                SearchAlias: "background"),
            new MuteCompletionItem(
                "bgm.",
                "bgm.",
                MuteCompletionKind.DirectiveCategory,
                "[dir]",
                "Play or stop background music",
                replaceStartCol,
                replaceLen,
                ChainsIntoTarget: true,
                SearchAlias: "music"),
            new MuteCompletionItem(
                "sfx.",
                "sfx.",
                MuteCompletionKind.DirectiveCategory,
                "[dir]",
                "Play sound effect",
                replaceStartCol,
                replaceLen,
                ChainsIntoTarget: true,
                SearchAlias: "sound"),
            new MuteCompletionItem(
                "transition.",
                "transition.",
                MuteCompletionKind.DirectiveCategory,
                "[dir]",
                "Scene transition effect",
                replaceStartCol,
                replaceLen,
                ChainsIntoTarget: true,
                SearchAlias: "trans"),
            new MuteCompletionItem(
                "clear",
                "clear",
                MuteCompletionKind.DirectiveCategory,
                "[dir]",
                "Clear dialogue box",
                replaceStartCol,
                replaceLen,
                ChainsIntoTarget: false),
            new MuteCompletionItem(
                "pause.",
                "pause.",
                MuteCompletionKind.DirectiveCategory,
                "[dir]",
                "Timed stage hold in seconds (e.g. pause.1.5)",
                replaceStartCol,
                replaceLen,
                ChainsIntoTarget: true),
            new MuteCompletionItem(
                "wait",
                "wait",
                MuteCompletionKind.DirectiveCategory,
                "[dir]",
                "Hold stage until player clicks",
                replaceStartCol,
                replaceLen,
                ChainsIntoTarget: false,
                SearchAlias: "pause")
        };

        if (hasSpeaker)
        {
            list.AddRange(charCategories);
            list.AddRange(stageCategories);
        }
        else
        {
            list.AddRange(stageCategories);
            list.Add(new MuteCompletionItem(
                "hide.",
                "hide.",
                MuteCompletionKind.DirectiveCategory,
                "[dir]",
                "Hide character or 'all'",
                replaceStartCol,
                replaceLen,
                ChainsIntoTarget: true));
            list.Add(new MuteCompletionItem(
                "show.",
                "show.",
                MuteCompletionKind.DirectiveCategory,
                "[dir]",
                "Show character sprite",
                replaceStartCol,
                replaceLen,
                ChainsIntoTarget: true));
            list.Add(charCategories[0]);
            list.Add(charCategories[1]);
        }

        return list;
    }

    private static List<MuteCompletionItem> BuildTargetCandidates(
        string category,
        string? activeSpeaker,
        MuteParsedScript parsed,
        MuteProject? project,
        int replaceStartCol,
        int replaceLen)
    {
        var list = new List<MuteCompletionItem>();

        switch (category)
        {
            case "expression":
            case "expr":
                if (project != null)
                {
                    if (!string.IsNullOrEmpty(activeSpeaker) &&
                        project.CharacterExpressions.TryGetValue(activeSpeaker, out var speakerExprs))
                    {
                        foreach (string expr in speakerExprs.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                        {
                            string detail = project.ResolvedAssetPaths.TryGetValue($"sprite.{activeSpeaker}.{expr}", out var fullPath)
                                ? $"{activeSpeaker} ({Path.GetFileName(fullPath)})"
                                : $"Sprite for {activeSpeaker}";

                            list.Add(new MuteCompletionItem(
                                expr,
                                expr,
                                MuteCompletionKind.Expression,
                                "[expr]",
                                detail,
                                replaceStartCol,
                                replaceLen));
                        }
                    }
                    else if (string.IsNullOrEmpty(activeSpeaker))
                    {
                        foreach (var kv in project.CharacterExpressions.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                        {
                            foreach (string expr in kv.Value.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                            {
                                list.Add(new MuteCompletionItem(
                                    expr,
                                    expr,
                                    MuteCompletionKind.Expression,
                                    "[expr]",
                                    $"Sprite for {kv.Key}",
                                    replaceStartCol,
                                    replaceLen));
                            }
                        }
                    }
                }
                break;

            case "position":
            case "pos":
                foreach (string slot in MuteKeywords.OrderedPositions)
                {
                    string hint = slot switch
                    {
                        "left" => "Left stage slot (25%)",
                        "center" => "Center stage slot (50%)",
                        "right" => "Right stage slot (75%)",
                        "far_left" => "Far-left stage slot (12%)",
                        "far_right" => "Far-right stage slot (88%)",
                        "offscreen" => "Move sprite offscreen",
                        _ => "Stage position slot"
                    };
                    list.Add(new MuteCompletionItem(
                        slot,
                        slot,
                        MuteCompletionKind.Position,
                        "[pos]",
                        hint,
                        replaceStartCol,
                        replaceLen));
                }
                break;

            case "bg":
            case "background":
                if (project != null)
                {
                    foreach (string bg in project.BackgroundKeys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        string detail = project.ResolvedAssetPaths.TryGetValue($"bg.{bg}", out var bgPath)
                            ? $"assets/bg/{Path.GetFileName(bgPath)}"
                            : "Background asset";
                        list.Add(new MuteCompletionItem(
                            bg,
                            bg,
                            MuteCompletionKind.Background,
                            "[bg]",
                            detail,
                            replaceStartCol,
                            replaceLen));
                    }
                }
                list.Add(new MuteCompletionItem(
                    "none",
                    "none",
                    MuteCompletionKind.Background,
                    "[bg]",
                    "Clear active background",
                    replaceStartCol,
                    replaceLen));
                break;

            case "bgm":
            case "music":
                if (project != null)
                {
                    foreach (string bgm in project.BgmKeys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        string detail = project.ResolvedAssetPaths.TryGetValue($"bgm.{bgm}", out var bgmPath)
                            ? $"assets/bgm/{Path.GetFileName(bgmPath)}"
                            : "BGM audio asset";
                        list.Add(new MuteCompletionItem(
                            bgm,
                            bgm,
                            MuteCompletionKind.Bgm,
                            "[bgm]",
                            detail,
                            replaceStartCol,
                            replaceLen));
                    }
                }
                list.Add(new MuteCompletionItem(
                    "stop",
                    "stop",
                    MuteCompletionKind.Bgm,
                    "[bgm]",
                    "Stop background music",
                    replaceStartCol,
                    replaceLen));
                break;

            case "sfx":
            case "sound":
                if (project != null)
                {
                    foreach (string sfx in project.SfxKeys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        string detail = project.ResolvedAssetPaths.TryGetValue($"sfx.{sfx}", out var sfxPath)
                            ? $"assets/sfx/{Path.GetFileName(sfxPath)}"
                            : "SFX audio asset";
                        list.Add(new MuteCompletionItem(
                            sfx,
                            sfx,
                            MuteCompletionKind.Sfx,
                            "[sfx]",
                            detail,
                            replaceStartCol,
                            replaceLen));
                    }
                }
                break;

            case "transition":
            case "trans":
                foreach (string tr in MuteKeywords.OrderedTransitions)
                {
                    list.Add(new MuteCompletionItem(
                        tr,
                        tr,
                        MuteCompletionKind.Transition,
                        "[fx]",
                        "Scene transition",
                        replaceStartCol,
                        replaceLen));
                }
                break;

            case "hide":
                list.Add(new MuteCompletionItem(
                    "all",
                    "all",
                    MuteCompletionKind.HideTarget,
                    "[hide]",
                    "Hide all sprites on stage",
                    replaceStartCol,
                    replaceLen));
                foreach (var kv in parsed.Characters.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(new MuteCompletionItem(
                        kv.Key,
                        kv.Key,
                        MuteCompletionKind.HideTarget,
                        "[char]",
                        $"Hide \"{kv.Value.DisplayName}\"",
                        replaceStartCol,
                        replaceLen));
                }
                break;

            case "show":
                foreach (var kv in parsed.Characters.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(new MuteCompletionItem(
                        kv.Key,
                        kv.Key,
                        MuteCompletionKind.ShowTarget,
                        "[char]",
                        $"Show \"{kv.Value.DisplayName}\"",
                        replaceStartCol,
                        replaceLen));
                }
                break;

            case "clear":
                list.Add(new MuteCompletionItem(
                    "all",
                    "all",
                    MuteCompletionKind.ClearTarget,
                    "[clear]",
                    "Clear dialogue and hide all sprites",
                    replaceStartCol,
                    replaceLen));
                break;

            case "pause":
            case "wait":
                foreach (string dur in new[] { "0.5", "1.0", "1.5", "2.0" })
                {
                    list.Add(new MuteCompletionItem(
                        dur,
                        dur,
                        MuteCompletionKind.PauseDuration,
                        "[sec]",
                        $"Hold stage for {dur}s then auto-continue",
                        replaceStartCol,
                        replaceLen));
                }
                break;
        }

        return list;
    }

    private static void FilterAndAddCandidates(
        List<MuteCompletionItem> candidates,
        string prefix,
        bool isManualTrigger,
        List<MuteCompletionItem> output)
    {
        if (string.IsNullOrEmpty(prefix))
        {
            output.AddRange(candidates);
            return;
        }

        // If user already completed an exact match (and didn't manually press Ctrl+Space), close the popup
        if (!isManualTrigger)
        {
            foreach (var c in candidates)
            {
                string trimmedLabel = c.Label.TrimEnd('.', ' ');
                if (string.Equals(trimmedLabel, prefix, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(c.InsertText.TrimEnd(' '), prefix, StringComparison.OrdinalIgnoreCase))
                {
                    bool anyLongerMatch = candidates.Any(other =>
                        !ReferenceEquals(other, c) &&
                        other.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                        other.Label.Length > prefix.Length);

                    if (!anyLongerMatch)
                        return;
                }
            }
        }

        // 1. Prefix matches on Label or SearchAlias
        foreach (var c in candidates)
        {
            if (c.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(c.SearchAlias) && c.SearchAlias.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                output.Add(c);
            }
        }

        // 2. Substring matches on Label
        foreach (var c in candidates)
        {
            if (output.Contains(c))
                continue;

            if (c.Label.Contains(prefix, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(c.SearchAlias) && c.SearchAlias.Contains(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                output.Add(c);
            }
        }
    }

    public static string? ResolveActiveSpeakerAtPosition(
        MuteParsedScript parsed,
        IReadOnlyList<string> lines,
        int cursorLine,
        int cursorCol,
        int firstNonWs = 0)
    {
        string line = lines[cursorLine] ?? string.Empty;
        int limit = Math.Clamp(cursorCol, 0, line.Length);

        // 1. Scan current line before cursorCol (skipping *...* blocks) for an explicit speaker identifier
        int idx = firstNonWs;
        while (idx < limit)
        {
            if (line[idx] == '*')
            {
                idx++;
                while (idx < limit && line[idx] != '*')
                    idx++;
                if (idx < limit && line[idx] == '*')
                    idx++;
                while (idx < limit && char.IsWhiteSpace(line[idx]))
                    idx++;
                continue;
            }

            if (line[idx] == '"')
                break;

            if (IsIdentifierChar(line[idx]))
            {
                int end = idx;
                while (end < line.Length && IsIdentifierChar(line[end]))
                    end++;
                string word = line[idx..end];
                if (parsed.Characters.ContainsKey(word))
                    return word;
            }

            break;
        }

        // 2. Check if preceded by a pending standalone speaker header (`mina` above, optionally with directive-only lines between)
        for (int prev = cursorLine - 1; prev >= 0; prev--)
        {
            string prevText = lines[prev]?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(prevText) || prevText.StartsWith("//", StringComparison.Ordinal))
                continue;

            if (prev < parsed.LineToBeatIndices.Length && parsed.LineToBeatIndices[prev].Count > 0)
            {
                var prevBeat = parsed.Beats[parsed.LineToBeatIndices[prev][^1]];
                if (prevBeat.IsStandaloneSpeakerHeader)
                    return prevBeat.ParagraphSpeakerId;

                bool isDirectiveOnlyWithoutClear = prevBeat.DialogueText == null &&
                    !prevBeat.Directives.Any(d => string.Equals(d.Category, "clear", StringComparison.OrdinalIgnoreCase));
                if (isDirectiveOnlyWithoutClear && !string.IsNullOrEmpty(prevBeat.ParagraphSpeakerId))
                    continue;
            }
            break;
        }

        // 3. Indented continuation lines inherit active speaker from the speaker header above
        if (cursorLine < parsed.LineToBeatIndices.Length && parsed.LineToBeatIndices[cursorLine].Count > 0)
        {
            var curBeat = parsed.Beats[parsed.LineToBeatIndices[cursorLine][0]];
            if (!string.IsNullOrEmpty(curBeat.ParagraphSpeakerId))
                return curBeat.ParagraphSpeakerId;
        }

        int curVisualIndent = MuteParser.GetLeadingVisualIndent(line);
        if (curVisualIndent < 2)
            return null;

        for (int prev = cursorLine - 1; prev >= 0; prev--)
        {
            string prevRaw = lines[prev] ?? string.Empty;
            string prevTrim = prevRaw.Trim();
            if (string.IsNullOrEmpty(prevTrim))
                break;
            if (prevTrim.StartsWith("//", StringComparison.Ordinal))
                continue;

            if (prev < parsed.LineToBeatIndices.Length && parsed.LineToBeatIndices[prev].Count > 0)
            {
                var prevFirstBeat = parsed.Beats[parsed.LineToBeatIndices[prev][0]];
                var prevLastBeat = parsed.Beats[parsed.LineToBeatIndices[prev][^1]];
                string? activeSpeaker = prevLastBeat.ParagraphSpeakerId;
                if (string.IsNullOrEmpty(activeSpeaker))
                    break;

                bool prevHasSpeakerToken = false;
                if (prev < parsed.LineTokens.Count)
                {
                    var prevToks = parsed.LineTokens[prev];
                    for (int t = 0; t < prevToks.Count; t++)
                    {
                        if (prevToks[t].Kind == MuteTokenKind.SpeakerIdentifier)
                        {
                            prevHasSpeakerToken = true;
                            break;
                        }
                    }
                }

                if (prevHasSpeakerToken)
                {
                    int speakerIndent = MuteParser.GetLeadingVisualIndent(prevRaw);
                    return curVisualIndent >= speakerIndent + 2 ? activeSpeaker : null;
                }

                int contIndent = MuteParser.GetLeadingVisualIndent(prevRaw);
                if (curVisualIndent < contIndent && string.IsNullOrEmpty(prevFirstBeat.ParagraphSpeakerId))
                    return null;
                continue;
            }

            break;
        }

        return null;
    }

    private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}
