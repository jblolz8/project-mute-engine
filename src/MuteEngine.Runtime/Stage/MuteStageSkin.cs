using MuteEngine.Core.Project;

namespace MuteEngine.Runtime.Stage;

/// <summary>
/// Shared drop-in artist skin (<c>assets/ui/</c>, <c>assets/fonts/</c>) and <c>project.mute.json</c>
/// <c>player</c> theme resolver consumed by both Mute Studio and Standalone Player so preview and
/// release visuals stay strictly identical.
/// </summary>
public sealed class MuteStageSkin
{
    public MuteStageVisualStyle StageStyle { get; init; } = MuteStageVisualStyle.Default;
    public string? TitleBackgroundPath { get; init; }
    public string? TitleBgmKey { get; init; }
    public string? DialogueFontPath { get; init; }
    public string? WindowIconPath { get; init; }

    public static MuteStageSkin Resolve(MuteProject project)
    {
        ArgumentNullException.ThrowIfNull(project);

        var theme = project.Settings.Player;

        uint boxBg = TryResolveHex(theme?.DialogueBoxBgHex, MuteStageTheme.StageDialogueBoxBgColor);
        uint boxBorder = TryResolveHex(theme?.DialogueBoxBorderHex, MuteStageTheme.StageDialogueBoxBorderColor);
        uint accent = TryResolveHex(theme?.AccentHex, MuteStageTheme.StageDialogueBoxTopAccentColor);
        uint nameplateAccent = TryResolveHex(theme?.AccentHex, MuteStageTheme.StageNameplateAccentColor);
        uint nameplateText = TryResolveHex(theme?.NameplateTextHex, MuteStageTheme.StageNameplateTextColor);

        string? textboxTex = TryLookupAsset(project, "ui.textbox");
        string? nameboxTex = TryLookupAsset(project, "ui.namebox");
        string? choiceIdleTex = TryLookupAsset(project, "ui.choice_idle");
        string? choiceHoverTex = TryLookupAsset(project, "ui.choice_hover");

        string? titleBg = MutePlayerThemeSettings.TryResolveTitleBackgroundPath(project, theme?.TitleBackground, out var cfgTitleBg)
            ? cfgTitleBg
            : TryLookupAsset(project, "ui.title_bg");

        string? titleBgm = MutePlayerThemeSettings.TryResolveTitleBgmKey(project, theme?.TitleBgm, out var cfgTitleBgm)
            ? cfgTitleBgm
            : null;

        string? dialogueFont = ResolveDialogueFont(project, theme?.DialogueFont);

        string? windowIcon = MutePlayerThemeSettings.TryResolveWindowIconPath(project, theme?.WindowIcon, out var cfgIcon)
            ? cfgIcon
            : (TryLookupAsset(project, "ui.window_icon") ?? TryLookupAsset(project, "ui.icon"));

        var stageStyle = new MuteStageVisualStyle
        {
            DialogueBoxBgColor = boxBg,
            DialogueBoxBorderColor = boxBorder,
            AccentColor = accent,
            NameplateAccentColor = nameplateAccent,
            NameplateTextColor = nameplateText,
            NameplateBgColor = MuteStageTheme.StageNameplateBgColor,
            NameplateBorderColor = boxBorder,
            DialogueTextColor = MuteStageTheme.StageDialogueTextColor,
            TextboxTexturePath = textboxTex,
            NameboxTexturePath = nameboxTex,
            ChoiceIdleTexturePath = choiceIdleTex,
            ChoiceHoverTexturePath = choiceHoverTex
        };

        return new MuteStageSkin
        {
            StageStyle = stageStyle,
            TitleBackgroundPath = titleBg,
            TitleBgmKey = titleBgm,
            DialogueFontPath = dialogueFont,
            WindowIconPath = windowIcon
        };
    }

    public bool TryReadDialogueFontBytes(MuteProject project, out byte[] fontBytes)
    {
        fontBytes = [];
        if (string.IsNullOrWhiteSpace(DialogueFontPath))
            return false;

        return TryReadProjectAssetBytes(project, DialogueFontPath, out fontBytes);
    }

    public bool TryOpenWindowIconStream(MuteProject project, out Stream? stream)
    {
        stream = null;
        if (string.IsNullOrWhiteSpace(WindowIconPath))
            return false;

        if (project.AssetProvider is { } provider &&
            provider.TryNormalizeToRelativePath(WindowIconPath, out string rel) &&
            provider.FileExists(rel))
        {
            try
            {
                stream = provider.OpenRead(rel);
                return true;
            }
            catch
            {
                stream = null;
                return false;
            }
        }

        if (File.Exists(WindowIconPath))
        {
            try
            {
                stream = File.OpenRead(WindowIconPath);
                return true;
            }
            catch
            {
                stream = null;
                return false;
            }
        }

        return false;
    }

    private static bool TryReadProjectAssetBytes(MuteProject project, string resolvedPath, out byte[] bytes)
    {
        bytes = [];
        if (project.AssetProvider is { } provider &&
            provider.TryNormalizeToRelativePath(resolvedPath, out string rel) &&
            provider.FileExists(rel))
        {
            try
            {
                bytes = provider.ReadAllBytes(rel);
                return bytes.Length > 0;
            }
            catch
            {
                bytes = [];
                return false;
            }
        }

        if (File.Exists(resolvedPath))
        {
            try
            {
                bytes = File.ReadAllBytes(resolvedPath);
                return bytes.Length > 0;
            }
            catch
            {
                bytes = [];
                return false;
            }
        }

        return false;
    }

    private static uint TryResolveHex(string? rawHex, uint fallbackAbgr) =>
        MutePlayerThemeSettings.TryParseHexColorAbgr(rawHex, out uint parsed) ? parsed : fallbackAbgr;

    private static string? TryLookupAsset(MuteProject project, string key) =>
        project.ResolvedAssetPaths.TryGetValue(key, out var path) && !string.IsNullOrWhiteSpace(path)
            ? path
            : null;

    private static string? ResolveDialogueFont(MuteProject project, string? configured)
    {
        if (MutePlayerThemeSettings.TryResolveDialogueFontPath(project, configured, out var cfgFont))
            return cfgFont;

        if (project.FontKeys.Count > 0)
        {
            string firstKey = project.FontKeys.OrderBy(static k => k, StringComparer.OrdinalIgnoreCase).First();
            if (project.ResolvedAssetPaths.TryGetValue($"font.{firstKey}", out var firstFontPath))
                return firstFontPath;
        }

        return null;
    }
}
