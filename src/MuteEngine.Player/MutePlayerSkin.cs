using MuteEngine.Core.Project;
using MuteEngine.Runtime.Stage;

namespace MuteEngine.Player;

/// <summary>
/// Standalone Player facade delegating drop-in skin resolution (<c>assets/ui/</c>, <c>assets/fonts/</c>)
/// and <c>project.mute.json</c> <c>player</c> theme parsing to shared <see cref="MuteStageSkin"/>.
/// </summary>
public sealed class MutePlayerSkin
{
    private readonly MuteStageSkin _inner;

    public MuteStageVisualStyle StageStyle => _inner.StageStyle;
    public string? TitleBackgroundPath => _inner.TitleBackgroundPath;
    public string? TitleBgmKey => _inner.TitleBgmKey;
    public string? DialogueFontPath => _inner.DialogueFontPath;
    public string? WindowIconPath => _inner.WindowIconPath;

    public MutePlayerSkin()
    {
        _inner = new MuteStageSkin();
    }

    private MutePlayerSkin(MuteStageSkin inner)
    {
        _inner = inner;
    }

    public static MutePlayerSkin Resolve(MuteProject project) =>
        new(MuteStageSkin.Resolve(project));

    public bool TryReadDialogueFontBytes(MuteProject project, out byte[] fontBytes) =>
        _inner.TryReadDialogueFontBytes(project, out fontBytes);

    public bool TryOpenWindowIconStream(MuteProject project, out Stream? stream) =>
        _inner.TryOpenWindowIconStream(project, out stream);
}
