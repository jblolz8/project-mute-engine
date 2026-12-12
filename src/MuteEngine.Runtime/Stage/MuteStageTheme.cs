namespace MuteEngine.Runtime.Stage;

public static class MuteStageTheme
{
    public static uint PackCol(byte r, byte g, byte b, byte a) =>
        (uint)(r | (g << 8) | (b << 16) | (a << 24));

    public static uint StageDialogueBoxBgColor => PackCol(14, 16, 22, 232);
    public static uint StageDialogueBoxBorderColor => PackCol(120, 132, 155, 210);
    public static uint StageDialogueBoxTopAccentColor => PackCol(86, 175, 255, 220);
    public static uint StageDialogueTextColor => PackCol(242, 244, 248, 255);
    public static uint StageNameplateBgColor => PackCol(24, 28, 38, 245);
    public static uint StageNameplateBorderColor => PackCol(135, 150, 180, 225);
    public static uint StageNameplateAccentColor => PackCol(235, 195, 95, 255);
    public static uint StageNameplateTextColor => PackCol(250, 225, 155, 255);
}

public sealed class MuteStageVisualStyle
{
    public static MuteStageVisualStyle Default { get; } = new();

    public uint DialogueBoxBgColor { get; init; } = MuteStageTheme.StageDialogueBoxBgColor;
    public uint DialogueBoxBorderColor { get; init; } = MuteStageTheme.StageDialogueBoxBorderColor;
    public uint AccentColor { get; init; } = MuteStageTheme.StageDialogueBoxTopAccentColor;
    public uint NameplateAccentColor { get; init; } = MuteStageTheme.StageNameplateAccentColor;
    public uint NameplateTextColor { get; init; } = MuteStageTheme.StageNameplateTextColor;
    public uint NameplateBgColor { get; init; } = MuteStageTheme.StageNameplateBgColor;
    public uint NameplateBorderColor { get; init; } = MuteStageTheme.StageNameplateBorderColor;
    public uint DialogueTextColor { get; init; } = MuteStageTheme.StageDialogueTextColor;
    public string? TextboxTexturePath { get; init; }
    public string? NameboxTexturePath { get; init; }
    public string? ChoiceIdleTexturePath { get; init; }
    public string? ChoiceHoverTexturePath { get; init; }
}
