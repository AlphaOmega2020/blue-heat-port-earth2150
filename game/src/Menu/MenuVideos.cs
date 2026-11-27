using Earth2150.Campaigns;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// The original's videos watched from the menus: the intro (the publisher logo and the opening film), each faction's
/// campaign video (its advert in the original's campaign selection) and the credits film. They play through
/// <see cref="CutsceneSequence"/> over everything; one skip (Esc / click) ends the whole sequence. Without converted
/// media a short hint points to Optionen › Spiel › Musik &amp; Videos.
/// </summary>
public static class MenuVideos
{
    /// <summary>The opening: the 8-second logo clip, then the 101-second intro film.</summary>
    public static readonly string[] Intro = ["intro1", "intro3"];

    public const string Credits = "credits";

    /// <summary>A faction's campaign video: <c>VideoED</c>, <c>VideoUCS</c>, <c>VideoLC</c>.</summary>
    public static string FactionVideo(ParFaction faction) => $"Video{faction}";

    /// <summary>Set once the intro has been offered in this run of the game: it opens the game once, not every menu visit.</summary>
    public static bool IntroOffered { get; set; }

    /// <summary>
    /// Plays <paramref name="clips"/>, then calls <paramref name="then"/>. When none is converted, shows the conversion
    /// hint (unless <paramref name="quietIfMissing"/>) and calls <paramref name="then"/> at once. Returns whether anything plays.
    /// </summary>
    public static bool Play(Node anyNode, IReadOnlyList<string> clips, Action? then = null, bool quietIfMissing = false)
    {
        if (CutsceneSequence.Playable(clips).Count == 0)
        {
            if (!quietIfMissing)
                ShowHint(anyNode, UiText.L("Die Videos sind noch nicht umgewandelt: Optionen › Spiel › Musik & Videos › „Musik & Videos umwandeln“."));
            then?.Invoke();
            return false;
        }

        return CutsceneSequence.Play(anyNode, clips, () => then?.Invoke(), skipAll: true);
    }

    /// <summary>A short notice at the bottom of the screen that fades out by itself.</summary>
    public static void ShowHint(Node anyNode, string text)
    {
        var layer = new CanvasLayer { Name = "VideoHint", Layer = 95 };
        var panel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.02f, 0.03f, 0.04f, 0.88f),
            BorderColor = MenuStyle.Warn, BorderWidthTop = 1, BorderWidthBottom = 1, BorderWidthLeft = 1, BorderWidthRight = 1,
            ContentMarginLeft = MenuStyle.Px(22), ContentMarginRight = MenuStyle.Px(22),
            ContentMarginTop = MenuStyle.Px(12), ContentMarginBottom = MenuStyle.Px(12),
        });
        panel.AddChild(MenuWidgets.Text(text, 15, MenuStyle.Text));
        panel.SetAnchorsPreset(Control.LayoutPreset.CenterBottom);
        panel.GrowHorizontal = Control.GrowDirection.Both;
        panel.GrowVertical = Control.GrowDirection.Begin;
        panel.OffsetBottom = -MenuStyle.Px(110);
        layer.AddChild(panel);
        anyNode.GetTree().Root.AddChild(layer);

        var tween = layer.CreateTween();
        tween.TweenInterval(4.5);
        tween.TweenProperty(panel, "modulate:a", 0f, 0.6);
        tween.TweenCallback(Callable.From(layer.QueueFree));
    }
}
