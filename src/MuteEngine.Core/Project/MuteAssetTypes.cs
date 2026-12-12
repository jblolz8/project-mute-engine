namespace MuteEngine.Core.Project;

public static class MuteAssetTypes
{
    public const string ScriptExtension = ".mscript";
    public const string CreditsExtension = ".mcredits";
    public const string ArtExtension = ".mart";

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".apng", ".gif", ".webp", ".jpg", ".jpeg", ".bmp", ".tga"
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ogg", ".mp3", ".wav", ".flac"
    };

    private static readonly HashSet<string> FontExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ttf", ".otf"
    };

    public static bool IsScriptFile(string pathOrFileName) =>
        string.Equals(Path.GetExtension(pathOrFileName), ScriptExtension, StringComparison.OrdinalIgnoreCase);

    public static bool IsCreditsFile(string pathOrFileName) =>
        string.Equals(Path.GetExtension(pathOrFileName), CreditsExtension, StringComparison.OrdinalIgnoreCase);

    public static bool IsArtFile(string pathOrFileName) =>
        string.Equals(Path.GetExtension(pathOrFileName), ArtExtension, StringComparison.OrdinalIgnoreCase);

    public static bool IsImageFile(string pathOrFileName) =>
        ImageExtensions.Contains(Path.GetExtension(pathOrFileName));

    public static bool IsAudioFile(string pathOrFileName) =>
        AudioExtensions.Contains(Path.GetExtension(pathOrFileName));

    public static bool IsFontFile(string pathOrFileName) =>
        FontExtensions.Contains(Path.GetExtension(pathOrFileName));
}
