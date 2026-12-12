using Brutal.Numerics;
using MuteEngine.Core.Scripting;
using MuteEngine.Runtime.Stage;

namespace MuteEngine.Studio.Editor;

public static class MuteStudioTheme
{
    public static readonly float4 ErrorTextColor = new(0.96f, 0.36f, 0.36f, 1.0f);
    public static readonly float4 WarningTextColor = new(0.96f, 0.78f, 0.26f, 1.0f);

    public static uint GutterBackgroundColor => PackCol(22, 24, 29, 255);
    public static uint GutterSeparatorColor => PackCol(60, 60, 65, 255);
    public static uint IndentGuideColor => PackCol(58, 64, 78, 135);
    public static uint CursorLineHighlightColor => PackCol(45, 50, 62, 160);
    public static uint SelectionHighlightColor => PackCol(58, 110, 165, 140);
    public static uint CursorLineNumberColor => PackCol(240, 220, 120, 255);
    public static uint DefaultLineNumberColor => PackCol(120, 125, 135, 255);
    public static uint ErrorUnderlineColor => PackCol(245, 70, 70, 230);
    public static uint WarningUnderlineColor => PackCol(245, 190, 60, 210);
    public static uint CaretColor => PackCol(255, 230, 100, 255);
    public static uint SplitterHoverColor => PackCol(160, 160, 160, 255);

    public static uint CompletionPopupBgColor => PackCol(26, 29, 36, 248);
    public static uint CompletionPopupBorderColor => PackCol(85, 95, 115, 255);
    public static uint CompletionSelectedRowColor => PackCol(46, 90, 145, 225);
    public static uint CompletionHoverRowColor => PackCol(38, 52, 74, 180);

    // Compact Stylized Tab Bar Colors
    public static uint TabStripBgColor => PackCol(18, 20, 25, 255);
    public static uint TabActiveBgColor => PackCol(28, 32, 40, 255);
    public static uint TabInactiveBgColor => PackCol(21, 24, 30, 255);
    public static uint TabHoverBgColor => PackCol(34, 39, 49, 255);
    public static uint TabActiveAccentColor => PackCol(86, 175, 255, 255);
    public static uint TabActiveTextColor => PackCol(240, 242, 248, 255);
    public static uint TabInactiveTextColor => PackCol(150, 158, 175, 255);
    public static uint TabDirtyDotColor => PackCol(240, 190, 85, 255);
    public static uint TabCloseHoverBgColor => PackCol(70, 76, 90, 220);

    // IDE QoL Highlight Colors (Occurrences, Delimiters, Find Matches)
    public static uint WordOccurrenceHighlightColor => PackCol(75, 95, 130, 75);
    public static uint WordOccurrenceBorderColor => PackCol(110, 140, 185, 140);
    public static uint DelimiterMatchHighlightColor => PackCol(90, 165, 215, 70);
    public static uint DelimiterMatchBorderColor => PackCol(120, 200, 250, 190);
    public static uint FindMatchHighlightColor => PackCol(210, 155, 50, 95);
    public static uint FindActiveMatchHighlightColor => PackCol(245, 185, 55, 175);
    public static uint FindBarBgColor => PackCol(26, 29, 36, 248);
    public static uint FindBarBorderColor => PackCol(85, 95, 115, 255);
    public static uint InlineDialogueTagColor => PackCol(115, 195, 255, 255);
    public static uint RichTextStyleTagColor => PackCol(215, 145, 250, 255);
    public static uint InterpolationTagColor => PackCol(245, 205, 105, 255);
    public static uint InvalidInlineTagColor => PackCol(255, 85, 85, 255);

    // Play Live Execution Line Highlighting
    public static uint LivePlayLineHighlightColor => PackCol(38, 108, 78, 120);
    public static uint LivePlayLineAccentColor => PackCol(92, 232, 162, 255);
    public static uint LivePlayGutterNumberColor => PackCol(110, 245, 175, 255);

    // Formalized Stage Dialogue Box & Nameplate Style Colors (single source of truth in MuteStageTheme)
    public static uint StageDialogueBoxBgColor => MuteStageTheme.StageDialogueBoxBgColor;
    public static uint StageDialogueBoxBorderColor => MuteStageTheme.StageDialogueBoxBorderColor;
    public static uint StageDialogueBoxTopAccentColor => MuteStageTheme.StageDialogueBoxTopAccentColor;
    public static uint StageDialogueTextColor => MuteStageTheme.StageDialogueTextColor;
    public static uint StageNameplateBgColor => MuteStageTheme.StageNameplateBgColor;
    public static uint StageNameplateBorderColor => MuteStageTheme.StageNameplateBorderColor;
    public static uint StageNameplateAccentColor => MuteStageTheme.StageNameplateAccentColor;
    public static uint StageNameplateTextColor => MuteStageTheme.StageNameplateTextColor;

    public static uint GetColorForCompletionKind(MuteCompletionKind kind) => kind switch
    {
        MuteCompletionKind.Character => PackCol(235, 195, 95, 255),
        MuteCompletionKind.Variable => PackCol(125, 210, 245, 255),
        MuteCompletionKind.Function => PackCol(97, 175, 239, 255),
        MuteCompletionKind.Keyword => PackCol(198, 120, 221, 255),
        MuteCompletionKind.DirectiveCategory => PackCol(86, 182, 194, 255),
        MuteCompletionKind.Expression => PackCol(152, 195, 121, 255),
        MuteCompletionKind.Position => PackCol(97, 175, 239, 255),
        MuteCompletionKind.Background => PackCol(229, 192, 123, 255),
        MuteCompletionKind.Bgm or MuteCompletionKind.Sfx => PackCol(198, 120, 221, 255),
        MuteCompletionKind.Transition or MuteCompletionKind.PauseDuration => PackCol(86, 182, 194, 255),
        MuteCompletionKind.Credits => PackCol(229, 192, 123, 255),
        _ => PackCol(175, 180, 190, 255)
    };

    public static uint PackCol(byte r, byte g, byte b, byte a) =>
        MuteStageTheme.PackCol(r, g, b, a);

    public static uint GetColorForToken(in MuteToken tok, MuteParsedScript parsed)
    {
        return tok.Kind switch
        {
            MuteTokenKind.Comment => PackCol(110, 155, 100, 255),
            MuteTokenKind.KeywordChar or MuteTokenKind.KeywordGlobal
                or MuteTokenKind.KeywordStoryline or MuteTokenKind.KeywordJump or MuteTokenKind.KeywordReturn or MuteTokenKind.KeywordCredits
                or MuteTokenKind.KeywordInputText or MuteTokenKind.KeywordInputChoice
                or MuteTokenKind.KeywordIf or MuteTokenKind.KeywordElse
                or MuteTokenKind.KeywordSwitch or MuteTokenKind.KeywordCase or MuteTokenKind.KeywordDefault
                or MuteTokenKind.KeywordWhile or MuteTokenKind.KeywordBreak or MuteTokenKind.KeywordContinue
                or MuteTokenKind.KeywordClear =>
                PackCol(198, 120, 221, 255),
            MuteTokenKind.KeywordElif or MuteTokenKind.KeywordInput => PackCol(255, 85, 85, 255),
            MuteTokenKind.KeywordBool => PackCol(209, 154, 102, 255),
            MuteTokenKind.KeywordWordOperator => PackCol(198, 120, 221, 255),
            MuteTokenKind.BuiltinFunction => PackCol(97, 175, 239, 255),
            MuteTokenKind.NumberLiteral => PackCol(209, 154, 102, 255),
            MuteTokenKind.JsonPropertyKey => PackCol(125, 210, 245, 255),
            MuteTokenKind.IgnoreNegation => PackCol(245, 115, 115, 255),
            MuteTokenKind.IgnoreWildcard => PackCol(235, 195, 95, 255),
            MuteTokenKind.IgnorePattern => PackCol(215, 220, 228, 255),
            MuteTokenKind.Identifier => parsed.Characters.ContainsKey(tok.Text)
                ? PackCol(235, 195, 95, 255)
                : (parsed.DeclaredVariables.Contains(tok.Text)
                    ? PackCol(125, 210, 245, 255)
                    : PackCol(245, 100, 100, 255)),
            MuteTokenKind.OperatorEquals or MuteTokenKind.OperatorPlusAssign or MuteTokenKind.OperatorMinusAssign
                or MuteTokenKind.OperatorEqEq or MuteTokenKind.OperatorNotEq
                or MuteTokenKind.OperatorGreater or MuteTokenKind.OperatorLess
                or MuteTokenKind.OperatorGreaterEq or MuteTokenKind.OperatorLessEq
                or MuteTokenKind.OperatorAnd or MuteTokenKind.OperatorOr or MuteTokenKind.OperatorNot
                or MuteTokenKind.OperatorPlus or MuteTokenKind.OperatorMinus
                or MuteTokenKind.OperatorMultiply or MuteTokenKind.OperatorDivide or MuteTokenKind.OperatorModulo =>
                PackCol(175, 180, 190, 255),
            MuteTokenKind.BraceOpen or MuteTokenKind.BraceClose
                or MuteTokenKind.BracketOpen or MuteTokenKind.BracketClose
                or MuteTokenKind.ParenOpen or MuteTokenKind.ParenClose
                or MuteTokenKind.Colon or MuteTokenKind.Comma =>
                PackCol(170, 180, 198, 255),
            MuteTokenKind.SpeakerIdentifier => parsed.Characters.ContainsKey(tok.Text)
                ? PackCol(235, 195, 95, 255)
                : PackCol(245, 100, 100, 255),
            MuteTokenKind.DirectiveDelimiter => PackCol(150, 160, 175, 255),
            MuteTokenKind.DirectiveCategory => PackCol(86, 182, 194, 255),
            MuteTokenKind.DirectiveDot => PackCol(165, 170, 180, 255),
            MuteTokenKind.DirectiveTarget => PackCol(152, 195, 121, 255),
            MuteTokenKind.DialogueString => PackCol(235, 238, 245, 255),
            MuteTokenKind.DirectiveComma or MuteTokenKind.UnclosedString or MuteTokenKind.UnclosedDirective or MuteTokenKind.Unknown =>
                PackCol(255, 85, 85, 255),
            _ => PackCol(215, 220, 228, 255)
        };
    }
}
