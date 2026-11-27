using System.Collections.Concurrent;
using Earth2150.Audio;
using Earth2150.Campaigns;
using Earth2150.Core;
using Earth2150.Formats.Audio;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// First-start question in the main menu: convert the original's music and videos now (the shared
/// <see cref="MediaConverter"/>) instead of leaving the player to find Optionen › Spiel › Musik &amp; Videos. Offered once
/// per run with the original mounted, while the media cache has fewer files than the install has sources and the player
/// has not answered yet (<see cref="GameSettings.MediaPromptDone"/>, <c>[audio] media_prompt_done</c>). Without ffmpeg it
/// offers the winget install (<see cref="FfmpegSetup"/>, hidden) or says how to install it by hand. It waits until the
/// main page has faded in, no video plays and no conversion runs; the intro autoplay waits for it and plays when it
/// closes or the conversion it started is done. Esc or "Später" closes it; while ffmpeg installs or the files convert,
/// Esc hides it and the work goes on.
/// Test arg <c>--media-prompt=on|off|auto</c>: force, suppress, or force and press the main button ("ffmpeg
/// installieren" only together with <c>--winget=PATH</c>, so a test never installs ffmpeg). Never shown in
/// <c>--capture</c>/<c>--qa</c> runs unless forced.
/// </summary>
public partial class MediaPrompt : CanvasLayer
{
    private enum State
    {
        /// <summary>Not shown yet: waits for the settled main page, no video and no running conversion.</summary>
        Waiting,
        Ask,
        NoFfmpeg,
        Installing,
        InstallFailed,
        Converting,
        Done,
        Error,
        Closed,
    }

    private static string LaterHint => UiText.L("Später: jederzeit unter Optionen › Spiel › Musik & Videos.");
    /// <summary>The converted cache of the German GOG version: 49 MB music, 487 MB video (non-breaking space).</summary>
    private const string Size = "500 MB";
    /// <summary>One sentence for a PC without winget; the word joiner keeps the path on one line (MediaConverter looks there).</summary>
    private static string ManualInstall => UiText.L(
        "Von Hand installieren: ffmpeg von ffmpeg.org herunterladen und so entpacken, dass C:\u2060\\ffmpeg\\bin\\ffmpeg.exe entsteht; " +
        "die Umwandlung starten Sie danach unter Optionen › Spiel › Musik & Videos.");

    private readonly ConcurrentQueue<Action> _mainThread = new();
    private MediaConverter _converter = null!;
    private bool _introAfter;
    private bool _forced;
    private bool _autoPress;
    private Color _accent = MenuStyle.Neutral;
    private State _state = State.Waiting;
    private bool _hidden;
    private bool _subscribed;
    private string? _ffmpeg;
    private string? _winget;
    private string? _notice;
    private Color _noticeColor = MenuStyle.Text;
    private string? _detail;
    private string _installLine = "";
    private MediaConversionProgress? _progress;
    private MediaConversionResult? _result;
    private float _builtScale;
    private Button? _primary;
    private Label? _status;
    private ProgressBar? _bar;
    private Label? _file;

    /// <summary>Set once the question was weighed in this run of the game (with the original mounted).</summary>
    public static bool Considered { get; private set; }

    /// <summary>
    /// The prompt for this start of the game, or null. Call it once the original is mounted; only the first call of a
    /// run can offer it. <paramref name="mode"/> is the <c>--media-prompt</c> argument.
    /// </summary>
    public static MediaPrompt? Offer(string? mode, MediaConverter converter, bool introAfter, Color accent)
    {
        if (Considered)
            return null;
        Considered = true;
        mode = (mode ?? "").ToLowerInvariant();
        var (converted, total) = MediaCache.CountConverted();
        var reason = mode switch
        {
            "off" => "--media-prompt=off",
            "on" or "auto" => null,
            _ when RunFlags.Capture => "capture run",
            _ when GameSettings.MediaPromptDone => "answered before",
            _ when total == 0 => "no music or videos in the install",
            _ when converted >= total => "everything converted",
            _ => null,
        };
        GD.Print($"MediaPrompt: {(reason == null ? "offered" : "not offered, " + reason)} ({converted} of {total} files converted)");
        if (reason != null)
            return null;
        return new MediaPrompt
        {
            Name = "MediaPrompt", Layer = 2, _converter = converter, _introAfter = introAfter, _forced = mode is "on" or "auto",
            _autoPress = mode == "auto", _accent = accent,
        };
    }

    public override void _Ready() => Visible = false;

    public override void _ExitTree() => Unsubscribe();

    public override void _Process(double delta)
    {
        while (_mainThread.TryDequeue(out var action))
            action();
        if (_state == State.Waiting)
        {
            if (MenuIdle && !_converter.IsRunning)
                Open();
            return;
        }

        if (Visible && !Mathf.IsEqualApprox(_builtScale, MenuStyle.Scale))
            Build();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!Visible || RunFlags.IgnoreInput || !@event.IsActionPressed("ui_cancel"))
            return;
        GetViewport().SetInputAsHandled();
        switch (_state)
        {
            case State.Installing or State.Converting: Background(); break;
            case State.Done: Close(intro: true); break;
            default: Later(); break;
        }
    }

    private MainMenu? Menu => GetParent() as MainMenu;

    /// <summary>The main page is settled and no video plays: the prompt may show, or the intro may follow it.</summary>
    private bool MenuIdle => Menu is { MainPageIdle: true } && !GetTree().Root.GetChildren().OfType<CutsceneSequence>().Any();

    // ------------------------------------------------------------------ flow

    private void Open()
    {
        var (converted, total) = MediaCache.CountConverted();
        if (!_forced && (total == 0 || converted >= total))
        {
            GD.Print("MediaPrompt: nothing left to convert");
            Close(intro: true);
            return;
        }

        _ffmpeg = MediaConverter.LocateFfmpeg();
        _winget = _ffmpeg == null ? FfmpegSetup.LocateWinget() : null;
        _state = _ffmpeg != null ? State.Ask : State.NoFfmpeg;
        GD.Print($"MediaPrompt: shown ({_state}; ffmpeg {_ffmpeg ?? "missing"}; winget {(_ffmpeg != null ? "not needed" : _winget ?? "missing")}; " +
                 $"{converted} of {total} files converted)");
        Present();
        if (_autoPress)
        {
            var tween = CreateTween();
            tween.TweenInterval(0.4);
            tween.TweenCallback(Callable.From(AutoPress));
        }
    }

    /// <summary>--media-prompt=auto: the main button, as a player would press it (never a real ffmpeg install).</summary>
    private void AutoPress()
    {
        if (_state == State.NoFfmpeg && _winget != null && FfmpegSetup.PinnedWinget == null)
        {
            GD.Print("MediaPrompt: --media-prompt=auto installs ffmpeg only with --winget=PATH; not pressed");
            return;
        }

        GD.Print($"MediaPrompt: auto press \"{_primary?.Text}\" (focus on \"{(GetViewport().GuiGetFocusOwner() as Button)?.Text}\")");
        _primary?.EmitSignal(BaseButton.SignalName.Pressed);
    }

    private static void Answer(string how)
    {
        if (!GameSettings.MediaPromptDone)
        {
            GameSettings.MediaPromptDone = true;
            GameSettings.Save(); // nothing is written under --no-save
        }

        GD.Print($"MediaPrompt: answered, {how}{(RunFlags.NoSave ? " (--no-save: not stored)" : "")}");
    }

    private void Later()
    {
        Answer("later");
        Close(intro: true);
    }

    private void Convert()
    {
        Answer("convert now");
        Subscribe();
        if (!_converter.StartConversion())
        {
            Unsubscribe();
            _state = State.Error;
            _detail = _converter.LastError;
            Build();
            return;
        }

        _state = State.Converting;
        _progress = null;
        Build();
    }

    private void Install()
    {
        if (_winget is not { } winget)
            return;
        Answer("install ffmpeg");
        _state = State.Installing;
        _installLine = "";
        _detail = null;
        Build();
        GD.Print($"MediaPrompt: running {winget} {string.Join(' ', FfmpegSetup.WingetArguments)} (hidden)");
        Task.Run(async () =>
        {
            var (code, error) = await FfmpegSetup.InstallFfmpegAsync(winget, line =>
            {
                var text = LastWords(line);
                if (text.Length > 0)
                    _mainThread.Enqueue(() => OnInstallOutput(text));
            });
            _mainThread.Enqueue(() => OnInstallFinished(code, error));
        });
    }

    private void OnInstallOutput(string text)
    {
        _installLine = text;
        if (_state == State.Installing && _file != null && IsInstanceValid(_file))
            _file.Text = text;
    }

    private void OnInstallFinished(int code, string? error)
    {
        _ffmpeg = MediaConverter.LocateFfmpeg();
        GD.Print($"MediaPrompt: winget finished (exit code {code}{(error != null ? ", " + error : "")}); ffmpeg {_ffmpeg ?? "still missing"}");
        if (_ffmpeg != null)
        {
            _state = State.Ask;
            _notice = UiText.L("ffmpeg ist installiert.");
            _noticeColor = MenuStyle.Good;
            _detail = null;
        }
        else
        {
            _state = State.InstallFailed;
            _notice = error != null ? UiText.L("winget ließ sich nicht starten.") : UiText.F("Die Installation von ffmpeg ist fehlgeschlagen (winget-Code {0}).", code);
            _noticeColor = MenuStyle.Warn;
            _detail = error ?? (_installLine.Length > 0 ? _installLine : null);
        }

        if (!_hidden)
        {
            Build();
            return;
        }

        // Hidden meanwhile: come back for the next step if the main page is free, else leave a short notice.
        if (MenuIdle)
        {
            Present();
            return;
        }

        MenuVideos.ShowHint(this, _ffmpeg != null
            ? UiText.L("ffmpeg ist installiert. Musik & Videos umwandeln: Optionen › Spiel › Musik & Videos.")
            : UiText.F("{0} Mehr unter Optionen › Spiel › Musik & Videos.", _notice));
        Close(intro: false);
    }

    private void Background()
    {
        GD.Print($"MediaPrompt: hidden while {(_state == State.Installing ? "ffmpeg installs" : "the files convert")}");
        _hidden = true;
        Visible = false;
        ClearUi();
        RestoreFocus();
    }

    private void CancelConversion()
    {
        GD.Print("MediaPrompt: conversion cancelled");
        _converter.Cancel(); // Completed (cancelled) closes the prompt
    }

    private void Close(bool intro)
    {
        if (_state == State.Closed)
            return;
        var play = intro && _introAfter && MenuIdle;
        GD.Print($"MediaPrompt: closed{(play ? ", the intro follows" : "")}");
        var wasVisible = Visible;
        _state = State.Closed;
        _introAfter = false;
        Unsubscribe();
        Visible = false;
        QueueFree();
        if (wasVisible)
            RestoreFocus();
        if (play && Menu is { } menu)
            MenuVideos.Play(menu, MenuVideos.Intro, quietIfMissing: true);
    }

    /// <summary>Back to the first main-menu entry (the prompt held the focus).</summary>
    private void RestoreFocus()
    {
        if (Menu is { MainPageIdle: true } menu && menu.FindChild("Entries", true, false) is Control entries && entries.GetChildCount() > 0)
            entries.GetChild<Control>(0).CallDeferred(Control.MethodName.GrabFocus);
    }

    // ------------------------------------------------------------------ conversion events

    private void Subscribe()
    {
        if (_subscribed)
            return;
        _subscribed = true;
        _converter.ProgressChanged += OnProgress;
        _converter.Completed += OnCompleted;
    }

    private void Unsubscribe()
    {
        if (!_subscribed)
            return;
        _subscribed = false;
        if (IsInstanceValid(_converter))
        {
            _converter.ProgressChanged -= OnProgress;
            _converter.Completed -= OnCompleted;
        }
    }

    private void OnProgress(MediaConversionProgress progress)
    {
        _progress = progress;
        if (_state != State.Converting || _bar == null || !IsInstanceValid(_bar))
            return;
        _bar.Value = progress.Fraction;
        _status!.Text = MediaConversionText.Progress(progress);
        if (progress.LastFile != null)
            _file!.Text = progress.LastFile;
    }

    private void OnCompleted(MediaConversionResult result)
    {
        Unsubscribe();
        _result = result;
        GD.Print($"MediaPrompt: conversion finished: {MediaConversionText.Result(result)}");
        // Music becomes available: start the menu theme (as the options page does).
        if (MusicPlayer.Instance is { } music && music.CurrentTrack == null)
            music.Play(music.Faction, music.Mood ?? MusicMood.Menu, restart: true);
        if (result.Cancelled)
        {
            Close(intro: false);
            return;
        }

        if (_hidden || !Visible)
        {
            if (result.Failed > 0)
                MenuVideos.ShowHint(this, UiText.F("{0} Neuer Versuch: Optionen › Spiel › Musik & Videos.", MediaConversionText.Result(result)));
            Close(intro: true);
            return;
        }

        _state = State.Done;
        Build();
        if (result.Failed == 0)
        {
            var tween = CreateTween();
            tween.TweenInterval(1.6);
            tween.TweenCallback(Callable.From(() =>
            {
                if (_state == State.Done)
                    Close(intro: true);
            }));
        }
    }

    // ------------------------------------------------------------------ UI

    private void Present()
    {
        _hidden = false;
        Visible = true;
        Build(fadeIn: true);
    }

    private void ClearUi()
    {
        foreach (var child in GetChildren())
        {
            RemoveChild(child);
            child.QueueFree();
        }

        _primary = null;
        _status = null;
        _bar = null;
        _file = null;
    }

    private void Build(bool fadeIn = false)
    {
        // A rebuild during the fade-in (a quick key press) carries on fading from where it was.
        var alpha = fadeIn ? 0f : GetNodeOrNull<Control>("Root")?.Modulate.A ?? 1f;
        ClearUi();
        _builtScale = MenuStyle.Scale;

        var root = new Control { Name = "Root", Theme = MenuStyle.CreateTheme(_accent), MouseFilter = Control.MouseFilterEnum.Stop };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        root.Modulate = Colors.White with { A = alpha };
        AddChild(root);
        if (alpha < 1f)
            root.CreateTween().TweenProperty(root, "modulate:a", 1f, 0.25f * (1f - alpha)).SetTrans(Tween.TransitionType.Sine);
        // The backdrop keeps the mouse off the menu underneath.
        var backdrop = new ColorRect { Color = new Color(0.01f, 0.015f, 0.02f, 0.62f), MouseFilter = Control.MouseFilterEnum.Stop };
        backdrop.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(backdrop);
        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(center);
        var panel = new PanelContainer { Name = "Panel" };
        panel.AddThemeStyleboxOverride("panel", MenuStyle.Panel(_accent, 36));
        center.AddChild(panel);
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(MenuStyle.Px(660), 0) };
        column.AddThemeConstantOverride("separation", MenuStyle.Px(14));
        panel.AddChild(column);

        column.AddChild(MenuWidgets.Heading(UiText.L("Erster Start"), UiText.L("Musik & Videos"), _accent, 34));
        column.AddChild(MenuWidgets.Spacer(2));

        var what = UiText.F("{0} und {1}", UiText.P("{0} Musikstück", "{0} Musikstücke", MediaCache.MusicTracks.Count),
            UiText.P("{0} Video", "{0} Videos", MediaCache.Videos.Count));
        var (converted, total) = MediaCache.CountConverted();
        var buttons = new List<Button>();
        switch (_state)
        {
            case State.Ask:
                if (_notice != null)
                    column.AddChild(Paragraph(_notice, 16, _noticeColor));
                column.AddChild(Paragraph(UiText.F("Die Musik und die Videos des Originals kann Blue Heat Port nicht direkt abspielen. " +
                                          "Sie werden einmalig umgewandelt: {0}, zusammen etwa {1} im Datenordner des Spiels.", what, Size), 17, MenuStyle.Text));
                column.AddChild(Paragraph(UiText.L("Das dauert ein paar Minuten; Sie können währenddessen weiterspielen.") +
                                          (converted > 0 && converted < total ? " " + UiText.P("Schon umgewandelt: {0} von {1} Datei.", "Schon umgewandelt: {0} von {1} Dateien.", total, converted, total) : ""), 15, MenuStyle.TextDim));
                column.AddChild(Paragraph(LaterHint, 13, MenuStyle.TextFaint));
                buttons.Add(Secondary(UiText.L("Später"), Later));
                buttons.Add(_primary = Primary(UiText.L("Jetzt umwandeln"), Convert));
                break;
            case State.NoFfmpeg:
                column.AddChild(Paragraph(UiText.L("Die Musik und die Videos des Originals kann Blue Heat Port nicht direkt abspielen. Sie werden einmalig " +
                                          "mit dem freien Programm ffmpeg umgewandelt, das auf diesem PC nicht gefunden wurde."), 17, MenuStyle.Text));
                if (_winget != null)
                {
                    column.AddChild(Paragraph(UiText.F("Blue Heat Port kann ffmpeg mit winget installieren, der Paketverwaltung von Windows (Internetverbindung erforderlich). " +
                                              "Danach werden {0} umgewandelt, zusammen etwa {1}; das dauert ein paar Minuten, und Sie können währenddessen weiterspielen.", what, Size),
                        15, MenuStyle.TextDim));
                    column.AddChild(Paragraph(LaterHint, 13, MenuStyle.TextFaint));
                    buttons.Add(Secondary(UiText.L("Später"), Later));
                    buttons.Add(_primary = Primary(UiText.L("ffmpeg installieren"), Install));
                }
                else
                {
                    column.AddChild(Paragraph(ManualInstall, 15, MenuStyle.TextDim));
                    buttons.Add(_primary = Primary(UiText.L("Später"), Later));
                }

                break;
            case State.Installing:
                column.AddChild(Paragraph(UiText.L("winget lädt ffmpeg herunter und installiert es. Das kann ein bis zwei Minuten dauern; danach geht es hier weiter."),
                    15, MenuStyle.TextDim));
                AddProgress(column, UiText.L("ffmpeg wird installiert …"), indeterminate: true, _installLine);
                buttons.Add(_primary = Primary(UiText.L("Im Hintergrund weiter"), Background));
                break;
            case State.InstallFailed:
                column.AddChild(Paragraph(_notice ?? "", 16, _noticeColor));
                if (_detail is { Length: > 0 })
                    column.AddChild(Paragraph(_detail, 13, MenuStyle.TextFaint));
                column.AddChild(Paragraph(ManualInstall, 15, MenuStyle.TextDim));
                buttons.Add(_primary = Primary(UiText.L("Später"), Later));
                break;
            case State.Converting:
                column.AddChild(Paragraph(UiText.L("Sie können dieses Fenster schließen und weiterspielen; den Fortschritt zeigt auch Optionen › Spiel › Musik & Videos."),
                    15, MenuStyle.TextDim));
                AddProgress(column, _progress is { } progress ? MediaConversionText.Progress(progress) : UiText.L("Umwandlung läuft …"), indeterminate: false,
                    _progress?.LastFile ?? "");
                _bar!.Value = _progress?.Fraction ?? 0;
                buttons.Add(Secondary(MenuText.T("translateDialogButtonCancel", "Abbrechen"), CancelConversion));
                buttons.Add(_primary = Primary(UiText.L("Im Hintergrund weiter"), Background));
                break;
            case State.Done:
            {
                var ok = _result is { Failed: 0 };
                column.AddChild(Paragraph(_result is { } result ? MediaConversionText.Result(result) : UiText.L("Fertig."), 17, ok ? MenuStyle.Good : MenuStyle.Warn));
                if (!ok)
                    column.AddChild(Paragraph(UiText.L("Ein neuer Versuch unter Optionen › Spiel › Musik & Videos wandelt nur die fehlenden Dateien um."), 15, MenuStyle.TextDim));
                buttons.Add(_primary = Primary(ok ? UiText.L("Weiter") : MenuText.T("translateDialogButtonClose", "Schließen"), () => Close(intro: true)));
                break;
            }
            default:
                column.AddChild(Paragraph(UiText.L("Die Umwandlung konnte nicht starten."), 16, MenuStyle.Warn));
                if (_detail is { Length: > 0 })
                    column.AddChild(Paragraph(_detail, 13, MenuStyle.TextFaint));
                column.AddChild(Paragraph(LaterHint, 13, MenuStyle.TextFaint));
                buttons.Add(_primary = Primary(UiText.L("Später"), Later));
                break;
        }

        column.AddChild(MenuWidgets.Spacer(4));
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        row.AddThemeConstantOverride("separation", MenuStyle.Px(12));
        foreach (var button in buttons)
            row.AddChild(button);
        column.AddChild(row);
        TrapFocus(buttons);
        _primary?.CallDeferred(Control.MethodName.GrabFocus);
    }

    private void AddProgress(VBoxContainer column, string status, bool indeterminate, string file)
    {
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", MenuStyle.Px(6));
        _status = MenuWidgets.Text(status, 15, MenuStyle.Text);
        box.AddChild(_status);
        _bar = new ProgressBar
        {
            MinValue = 0, MaxValue = 1, Step = 0.001, ShowPercentage = !indeterminate, Indeterminate = indeterminate,
            CustomMinimumSize = new Vector2(0, MenuStyle.Px(22)),
        };
        box.AddChild(_bar);
        _file = MenuWidgets.Text(file, 13, MenuStyle.TextFaint);
        _file.ClipText = true;
        box.AddChild(_file);
        column.AddChild(box);
    }

    private Button Primary(string text, Action action) => MenuWidgets.Button(text, action, _accent, primary: true, minWidth: 240);

    private static Button Secondary(string text, Action action) => MenuWidgets.Button(text, action, minWidth: 150);

    private static Label Paragraph(string text, float size, Color color)
    {
        var label = MenuWidgets.Text(text, size, color);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        return label;
    }

    /// <summary>Arrow keys and Tab stay on the prompt's buttons instead of reaching the menu underneath.</summary>
    private static void TrapFocus(IReadOnlyList<Button> buttons)
    {
        for (var i = 0; i < buttons.Count; i++)
        {
            var button = buttons[i];
            var self = button.GetPathTo(button);
            button.FocusNeighborTop = self;
            button.FocusNeighborBottom = self;
            button.FocusNeighborLeft = button.GetPathTo(buttons[Math.Max(i - 1, 0)]);
            button.FocusNeighborRight = button.GetPathTo(buttons[Math.Min(i + 1, buttons.Count - 1)]);
            button.FocusNext = button.GetPathTo(buttons[(i + 1) % buttons.Count]);
            button.FocusPrevious = button.GetPathTo(buttons[(i + buttons.Count - 1) % buttons.Count]);
        }
    }

    /// <summary>The readable end of a winget output line (it redraws progress bars and spinners with carriage returns).</summary>
    private static string LastWords(string line)
    {
        var last = line.Split('\r').Select(s => s.Trim()).LastOrDefault(s => s.Any(char.IsLetterOrDigit)) ?? "";
        return new string(last.Where(c => !char.IsControl(c)).ToArray());
    }
}

/// <summary>Status lines of the media conversion, shared by the options page and the first-start prompt.</summary>
public static class MediaConversionText
{
    public static string Progress(MediaConversionProgress progress) => UiText.P("Umwandlung läuft … {0} von {1} Datei", "Umwandlung läuft … {0} von {1} Dateien", progress.Total, progress.Finished, progress.Total);

    public static string Result(MediaConversionResult result) => result.Cancelled ? UiText.L("Abgebrochen.")
        : result.Failed > 0 ? UiText.F("Fertig: {0} umgewandelt, {1} schon vorhanden, {2} fehlgeschlagen.", result.Converted, result.Skipped, result.Failed)
        : UiText.F("Fertig: {0} umgewandelt, {1} schon vorhanden.", result.Converted, result.Skipped);
}
