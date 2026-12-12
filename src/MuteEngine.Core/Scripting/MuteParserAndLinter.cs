using MuteEngine.Core.Project;

namespace MuteEngine.Core.Scripting;

public static class MuteParserAndLinter
{
    public static MuteParsedScript ParseAndLint(
        string scriptText,
        string filePath,
        MuteProject? project = null,
        IReadOnlyDictionary<string, MuteCharDeclaration>? externalCharacters = null,
        MuteProjectScriptIndex? scriptIndex = null)
    {
        string normalized = scriptText.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        return ParseAndLint(lines, filePath, project, externalCharacters, scriptIndex);
    }

    public static MuteParsedScript ParseAndLint(
        IReadOnlyList<string> lines,
        string filePath,
        MuteProject? project = null,
        IReadOnlyDictionary<string, MuteCharDeclaration>? externalCharacters = null,
        MuteProjectScriptIndex? scriptIndex = null)
    {
        if (externalCharacters == null)
        {
            if (scriptIndex != null)
            {
                return scriptIndex.ParseAndLintScript(lines, filePath);
            }

            if (project != null)
            {
                var builtIndex = MuteProjectScriptIndex.Build(project);
                return builtIndex.ParseAndLintScript(lines, filePath);
            }
        }

        var parsed = MuteParser.Parse(lines, filePath, externalCharacters);
        MuteLinter.Lint(parsed, project, scriptIndex);
        return parsed;
    }
}
