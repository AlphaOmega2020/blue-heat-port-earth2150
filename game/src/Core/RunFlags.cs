using Godot;

namespace Earth2150.Core;

/// <summary>
/// Autoload that applies command-line run flags before the main scene loads.
/// "--capture": automated screenshot/movie runs. The window cannot take focus, lets mouse clicks pass through and
/// ignores all input, so a run started at "--position -32000,-32000" stays invisible to someone using the PC.
/// "--qa=SCENARIOS": a hidden capture run (as --capture) whose QA driver (Debug/QaDriver) plays the game by pushing
/// synthetic input events; real input still cannot reach the unfocusable, click-through window.
/// "--no-save": nothing may write saves or settings.
/// "--lang-test=upper": every text from language.lan is shown in capitals (printf tokens kept), so hidden captures show
/// at a glance which texts come from the game data (the install's language) and which are the port's own.
/// "--ui-lang=de|en|fr|pl|ru|auto": language of the port's own texts for this run (Core.UiText), over the option
/// "Sprache der Oberfläche"; "auto" follows the install as the option's "Automatisch" does.
/// Without --capture the window is maximized here (the project setting is windowed so --position works).
/// </summary>
public partial class RunFlags : Node
{
    public static bool Capture { get; private set; }
    public static bool NoSave { get; private set; }
    /// <summary>A QA driver run (--qa=...): hidden like --capture, but input handlers accept the driver's synthetic events.</summary>
    public static bool Qa { get; private set; }
    /// <summary>Input handlers ignore events: hidden capture runs, except QA runs.</summary>
    public static bool IgnoreInput => Capture && !Qa;
    /// <summary>
    /// --ui-lang=de|en|fr|pl|ru|auto: the port's UI language for this run ("auto": follow the install; null: the option
    /// decides; see GameSettings.EffectiveUiLanguage).
    /// </summary>
    public static string? UiLanguage { get; private set; }

    public override void _EnterTree()
    {
        var args = OS.GetCmdlineUserArgs();
        Qa = args.Any(a => a.StartsWith("--qa=", StringComparison.Ordinal));
        Capture = Qa || args.Any(a => a == "--capture" || a.StartsWith("--capture="));
        NoSave = args.Contains("--no-save");
        UiLanguage = args.Where(a => a.StartsWith("--ui-lang=", StringComparison.Ordinal))
            .Select(a => a["--ui-lang=".Length..].Trim().ToLowerInvariant())
            .FirstOrDefault(code => code == UiText.Auto || UiText.IsSupported(code));
        if (UiText.IsSupported(UiLanguage))
            UiText.Select(UiLanguage!); // "auto" is resolved once the install is known (GameSettings.ApplyLanguage)
        // Debug: every language.lan text in capitals, so captures show which texts come from the game data.
        if (args.Contains("--lang-test=upper"))
            Formats.Text.LanguageFile.TestTransform = Formats.Text.LanguageFile.ToUpperKeepingTokens;

        if (Capture)
        {
            DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.NoFocus, true);
            DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.MousePassthrough, true);
            // Input-driven systems (camera, selection, ...) also check RunFlags.IgnoreInput and ignore input.
            // QA runs keep GUI input on for the driver's events (the window itself still receives no real input).
            GetTree().Root.GuiDisableInput = !Qa;
        }
        else if (!DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase))
        {
            // Straight into the saved display mode (exclusive fullscreen by default), so a start switches the window
            // once and not first to maximized and then again when the scene applies the settings.
            Menu.GameSettings.EnsureLoaded();
            Menu.GameSettings.ApplyDisplay();
        }

        if (Qa)
            GetTree().Root.CallDeferred(Node.MethodName.AddChild, new Debug.QaDriver { Name = "QaDriver" });
        // --frame-probe: frame times split by node class, spikes listed (Debug/FrameProbe).
        Debug.FrameProbe.Install(GetTree(), args);
        // --upscale-switch=METHOD,…: live switches of "Texturen hochskalieren", checked (Debug/TextureSwitchProbe).
        Debug.TextureSwitchProbe.Install(GetTree(), args);
    }
}
