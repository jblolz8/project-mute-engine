using MuteEngine.Core.Scripting;

namespace MuteEngine.Tests;

public sealed class LexerAndParserRegressionTests
{
    [Theory]
    [InlineData("*")]
    [InlineData("**")]
    [InlineData("***")]
    [InlineData("* ")]
    [InlineData("   *   ")]
    [InlineData("mina *")]
    [InlineData("mina **")]
    [InlineData("mina * *")]
    [InlineData("mina \"Hello\" *")]
    [InlineData("mina \"Hello\" **")]
    [InlineData("*bg.")]
    [InlineData("*expression.")]
    [InlineData("*pause.0.5*")]
    [InlineData("\"")]
    [InlineData("\"\"")]
    [InlineData("\"\\\"")]
    [InlineData("\"\\\\\"")]
    [InlineData("char")]
    [InlineData("char mina")]
    [InlineData("char mina =")]
    [InlineData("char mina = \"")]
    public void PartialAndMalformedInputs_NeverThrowExceptions(string partialScript)
    {
        var parsed = MuteParserAndLinter.ParseAndLint(partialScript, "partial.mute");
        Assert.NotNull(parsed);

        // Evaluate at every possible line & column around the partial input
        for (int line = -1; line <= parsed.LineTokens.Count + 1; line++)
        {
            for (int col = -1; col <= partialScript.Length + 2; col++)
            {
                var state = MuteStoryEvaluator.EvaluateAtCursor(parsed, line, col);
                Assert.NotNull(state);
            }
        }
    }

    [Fact]
    public void TypingSingleAsterisk_ReportsUnclosedDirectiveDiagnosticWithoutCrashing()
    {
        var parsed = MuteParserAndLinter.ParseAndLint("*", "typing_star.mute");
        Assert.Contains(parsed.Diagnostics, d => d.Code == "MUTE002");
    }

    [Fact]
    public void TypingEmptyClosedAsterisks_ReportsEmptyDirectiveWarning()
    {
        var parsed = MuteParserAndLinter.ParseAndLint("**", "empty_stars.mute");
        Assert.Contains(parsed.Diagnostics, d => d.Code == "MUTE031");
    }

    [Fact]
    public void SpaceSeparatedDirectives_ParseCleanly_WhileCommaAndSpaceAfterDotReportDiagnostics()
    {
        const string validScript =
            """
            char mina = "Mina"
            *bg.classroom transition.dissolve bgm.rain_loop*
            mina *expression.annoyed position.left* "Hello."
            """;

        var validParsed = MuteParserAndLinter.ParseAndLint(validScript, "valid_space_directives.mute");
        Assert.DoesNotContain(validParsed.Diagnostics, d => d.Code is "MUTE030" or "MUTE032");

        var commaParsed = MuteParserAndLinter.ParseAndLint(
            "char mina = \"Mina\"\nmina *expression.annoyed, position.left* \"Hi.\"",
            "comma_directive.mute");
        Assert.Contains(commaParsed.Diagnostics, d => d.Code == "MUTE032");

        var spaceAfterDotParsed = MuteParserAndLinter.ParseAndLint(
            "char mina = \"Mina\"\nmina *expression. annoyed* \"Hi.\"",
            "space_after_dot.mute");
        Assert.Contains(spaceAfterDotParsed.Diagnostics, d => d.Code == "MUTE030");
    }

    [Fact]
    public void IncrementalCharacterByCharacterTyping_NeverThrowsAtAnyPrefix()
    {
        const string fullScript =
            """
            // Incremental typing test
            char mina = "Mina"
            char mute = "Mute"

            *bg.classroom transition.dissolve bgm.rain_loop*

            "The rain hasn't stopped since morning." "Everyone looks half-asleep."

            mina *expression.annoyed position.left* "You smell like \"garbage\" and motor oil." *expression.smirk* "What a promising career."
            *hide.mina sfx.chair*
            """;

        for (int len = 0; len <= fullScript.Length; len++)
        {
            string prefix = fullScript[..len];
            var parsed = MuteParserAndLinter.ParseAndLint(prefix, "live_typing.mute");
            Assert.NotNull(parsed);

            int lastLine = Math.Max(0, parsed.LineToBeatIndices.Length - 1);
            var state = MuteStoryEvaluator.EvaluateAtCursor(parsed, lastLine, 999);
            Assert.NotNull(state);
        }
    }

    [Fact]
    public void MonkeyFuzzMutations_500RandomEdits_NeverThrow()
    {
        var rng = new Random(424242);
        string[] tokensPool = ["*", "**", "\"", ".", ",", "=", "\n", " ", "char ", "mina ", "expression", "left", "//", "\\", "@#$%"];
        var buffer = new System.Text.StringBuilder();

        for (int iter = 0; iter < 500; iter++)
        {
            int op = rng.Next(3);
            if (op <= 1 || buffer.Length == 0)
            {
                string piece = tokensPool[rng.Next(tokensPool.Length)];
                int insertPos = rng.Next(buffer.Length + 1);
                buffer.Insert(insertPos, piece);
            }
            else
            {
                int delPos = rng.Next(buffer.Length);
                int delLen = Math.Min(rng.Next(1, 6), buffer.Length - delPos);
                buffer.Remove(delPos, delLen);
            }

            if (buffer.Length > 600)
                buffer.Length = 300;

            string current = buffer.ToString();
            var parsed = MuteParserAndLinter.ParseAndLint(current, "fuzz.mute");
            int randLine = rng.Next(0, Math.Max(1, parsed.LineToBeatIndices.Length + 2));
            int randCol = rng.Next(0, 120);
            var state = MuteStoryEvaluator.EvaluateAtCursor(parsed, randLine, randCol);
            Assert.NotNull(state);
        }
    }
}
