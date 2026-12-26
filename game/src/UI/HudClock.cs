using Earth2150.Atmosphere;
using Earth2150.Campaigns;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Formats.Text;
using Earth2150.Menu;
using Earth2150.Simulation;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// The original's in-game clock in the top bar (<see cref="ResourceBar"/>), plus the game time and, in campaign
/// missions, the evacuation countdown. Research: docs/ROADMAP.md (HUD) and docs/formats/AUDIO_TEXT.md (in-game clock).
/// <list type="bullet">
/// <item>Clock: Earth 2150's "Bildschirminfos" showed the time of day by default, as <c>translateClockTimeAM/PM</c>
/// ("%02d:%02d AM"/"PM": 12-hour clock, 0–11 h AM shown as 00–11, 12 h as 12 PM) in steps of 10 minutes. The remake
/// shows the 24-hour format by default; the option "12-Stunden-Uhr (AM/PM)" (<see cref="GameSettings.Clock12Hour"/>,
/// <c>[interface] clock_12h</c>, applies live) uses the original's format and texts. Here it reads
/// the remake's day/night cycle (<see cref="EnvironmentController.Hour"/>); a small dial shows the hour and the light
/// (amber by day, blue by night). With the cycle off the fixed hour is shown dimmed.</item>
/// <item>Game time since the start of the level (simulation ticks, so pause and game speed apply); in campaign play the
/// campaign's time, which goes on across the home base and the missions like the time of day (the tooltip adds the
/// mission's own time). The original showed it only in the statistics; it is the remake's addition.</item>
/// <item>In a campaign (its missions and its home base between them): the home base script's line "Verbleibende Tage: N"
/// (ED, LC) or "Countdown: N Tage" (UCS), N = (deadline − campaign time) / 16,383 ticks, as the original computed it.</item>
/// </list>
/// Option "Uhrzeit anzeigen" (<see cref="GameSettings.ShowClock"/>, <c>[interface] clock</c>, applies live); test
/// argument <c>--clock=on|off</c> overrides it for one run.
/// </summary>
public partial class HudClock : HBoxContainer
{
    /// <summary>Ticks of one day in the original: the clock reads the low 14 bits of the world tick counter.</summary>
    public const int OriginalDayTicks = 16384;
    /// <summary>The scripts count a day as 16,383 ticks (campaign countdown, "2 Tage" in UCS 112, "T/STD" countdowns).</summary>
    public const int ScriptDayTicks = 16383;

    /// <summary>The bar this clock sits in: its <see cref="ResourceBar.World"/> is the world shown.</summary>
    public ResourceBar? Bar { get; set; }

    private static bool? _argOverride;

    private Control _clockGroup = null!, _timeGroup = null!, _countdownGroup = null!;
    private Label _clock = null!, _time = null!, _countdown = null!;
    private HudClockIcon _dial = null!, _stopwatch = null!;
    private string _amFormat = "%02d:%02d AM", _pmFormat = "%02d:%02d PM";
    private string? _countdownFormat;
    private ParFaction? _countdownFaction;
    private int _countdownDays = -1;
    private string _clockTip = "", _timeTip = "";
    private int _lastSecond = -1, _lastMinute = -1, _lastMissionSecond = -1;
    private bool? _lastRunning, _lastTwelveHour;
    private float _lastDayMinutes;

    /// <summary>The game time shown, in seconds (-1 before the first frame; the campaign's time in campaign play).</summary>
    public int ShownSeconds => _lastSecond;

    /// <summary>The time of day as shown ("14:30", or "02:30 PM" with the 12-hour option).</summary>
    public string ShownClock => _clock.Text;

    /// <summary>
    /// The bar is short of space (<see cref="TopBarForm.Compact"/>): the game time is left out, and the clock's tooltip has it.
    /// </summary>
    public bool Compact
    {
        get => _compact;
        set
        {
            if (_compact == value)
                return;
            _compact = value;
            _timeGroup.Visible = Bar?.World != null && !value; // at once: the bar is laid out for this form now
            ShowTips();
        }
    }

    private bool _compact;

    /// <summary>The widths the bar needs (<see cref="ResourceBar"/>): of the parts shown but for the game time, how many they are, and the game time's (0 when there is none).</summary>
    public (float Width, int Parts, float Time) Measure()
    {
        if (!Enabled)
            return (0, 0, 0);
        var (width, parts) = (_hairline.GetCombinedMinimumSize().X, 1);
        foreach (var group in (ReadOnlySpan<Control>)[_clockGroup, _countdownGroup])
        {
            if (!group.Visible)
                continue;
            width += group.GetCombinedMinimumSize().X;
            parts++;
        }

        return (width, parts, Bar?.World != null ? _timeGroup.GetCombinedMinimumSize().X : 0);
    }

    private ColorRect _hairline = null!;

    /// <summary>The game time's own place in the bar, and the tooltips (QA).</summary>
    public bool ShowsTime => _timeGroup.Visible;
    public string ClockTooltip => _clockGroup.TooltipText;
    public string TimeTooltip => _timeTip;

    /// <summary>Whether the clock is shown: the option, unless <c>--clock=on|off</c> overrides it for this run.</summary>
    public static bool Enabled => _argOverride ?? GameSettings.ShowClock;

    public override void _Ready()
    {
        _argOverride ??= ReadArgument();
        MouseFilter = MouseFilterEnum.Pass;
        // Hairline between the resources and the clock (hidden with it).
        _hairline = new ColorRect { Color = HudStyle.Line, CustomMinimumSize = HudStyle.Px(1, 0), MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_hairline);

        _dial = new HudClockIcon { Kind = HudClockIcon.Style.Dial };
        _clock = ResourceBar.MakeLabel(HudStyle.Text, ""); // its room depends on the 12-hour option (UpdateClock)
        _clockGroup = Group(_dial, _clock);

        _stopwatch = new HudClockIcon { Kind = HudClockIcon.Style.Stopwatch };
        _time = ResourceBar.MakeLabel(HudStyle.TextDim, "0:00:00");
        _timeGroup = Group(_stopwatch, _time);

        _countdown = ResourceBar.MakeLabel(HudStyle.Warn, "");
        _countdownGroup = Group(null, _countdown);

        // The original's own clock format (other-language installs bring theirs).
        _amFormat = MenuText.T("translateClockTimeAM", _amFormat, raw: true);
        _pmFormat = MenuText.T("translateClockTimePM", _pmFormat, raw: true);
        Visible = Enabled;
    }

    /// <summary>
    /// Shows the time of day, the game time and the countdown. The bar calls it every frame before it takes the widths
    /// (<see cref="Measure"/>), and when it is built, so that it is never laid out without them.
    /// </summary>
    public void Refresh()
    {
        var show = Enabled;
        if (Visible != show)
            Visible = show;
        if (!show)
            return;

        var world = Bar?.World;
        var environment = EnvironmentController.Instance;
        _clockGroup.Visible = environment != null;
        if (environment != null)
            UpdateClock(environment);

        _timeGroup.Visible = world != null && !Compact;
        var campaign = world != null ? CampaignTime(world) : null;
        if (world != null)
            UpdateGameTime(campaign?.Ticks ?? world.Tick, campaign);

        var countdown = campaign is { } time ? Countdown(time.Ticks) : null;
        _countdownGroup.Visible = countdown != null;
        if (countdown is { } c)
            UpdateCountdown(c);
    }

    // ------------------------------------------------------------------ clock

    private void UpdateClock(EnvironmentController environment)
    {
        var hour = Mathf.PosMod(environment.Hour, 24f);
        var running = environment.ClockRunning;
        _dial.Set(hour, 1f - environment.LightsOn, dim: !running);

        // The original stepped in 10-minute steps (it redrew when the hour or the tens of minutes changed).
        var minuteOfDay = Math.Min((int)(hour * 60f), 24 * 60 - 1) / 10 * 10;
        var dayMinutes = environment.DayMinutes;
        var twelveHour = GameSettings.Clock12Hour;
        if (minuteOfDay == _lastMinute && running == _lastRunning && dayMinutes == _lastDayMinutes && twelveHour == _lastTwelveHour)
            return;
        if (twelveHour != _lastTwelveHour)
            ResourceBar.Reserve(_clock, twelveHour ? "00:00 PM" : "00:00");
        _lastMinute = minuteOfDay;
        _lastRunning = running;
        _lastDayMinutes = dayMinutes;
        _lastTwelveHour = twelveHour;

        var text = twelveHour
            ? FormatClock(minuteOfDay / 60, minuteOfDay % 60, _amFormat, _pmFormat)
            : FormatClock24(minuteOfDay / 60, minuteOfDay % 60);
        _clock.Text = text;
        _clock.AddThemeColorOverride("font_color", running ? HudStyle.Text : HudStyle.TextDim);
        _clockTip = running && twelveHour
            ? UiText.F("Uhrzeit im Spiel: {0}\n" +
              "Wie im Original im 12-Stunden-Format (AM vormittags, PM ab 12 Uhr), in Schritten von 10 Minuten.\n" +
              "Sie folgt dem Tag-und-Nacht-Wechsel: Ein Tag dauert {1} Spielzeit (Optionen › Spielablauf › Tageslänge);\n" +
              "Pause und Spieltempo wirken auch auf die Uhr. Im Original dauerte ein Tag 16.384 Ticks, etwa 13:39 min.\n" +
              "Ausblenden: Optionen › Spiel › Uhrzeit anzeigen.", text, DayLengthText(dayMinutes))
            : running
            ? UiText.F("Uhrzeit im Spiel: {0}\n" +
              "Im 24-Stunden-Format, in Schritten von 10 Minuten. AM/PM wie im Original: Optionen › Spiel › 12-Stunden-Uhr (AM/PM).\n" +
              "Sie folgt dem Tag-und-Nacht-Wechsel: Ein Tag dauert {1} Spielzeit (Optionen › Spielablauf › Tageslänge);\n" +
              "Pause und Spieltempo wirken auch auf die Uhr. Im Original dauerte ein Tag 16.384 Ticks, etwa 13:39 min.\n" +
              "Ausblenden: Optionen › Spiel › Uhrzeit anzeigen.", text, DayLengthText(dayMinutes))
            : UiText.F("Uhrzeit im Spiel: {0} (steht still)\n" +
              "Der Tag-und-Nacht-Wechsel ist aus, die Uhr zeigt die feste Tageszeit.\n" +
              "Einschalten: Optionen › Spielablauf › Tag-und-Nacht-Wechsel.", text);
        ShowTips();
    }

    /// <summary>The tooltips of the clock and the game time; the clock's carries both while the game time is left out.</summary>
    private void ShowTips()
    {
        _clockGroup.TooltipText = _compact && _timeTip.Length > 0 ? _clockTip + "\n\n" + _timeTip : _clockTip;
        _timeGroup.TooltipText = _timeTip;
    }

    /// <summary>
    /// The original's clock text (Earth2150.exe 0x48F220): hours 0–11 with the AM format as they are (midnight is
    /// "00:mm AM"), 12 with the PM format, 13–23 as 1–11 PM. <paramref name="am"/>/<paramref name="pm"/> are the printf
    /// formats of <c>translateClockTimeAM/PM</c>.
    /// </summary>
    public static string FormatClock(int hour, int minute, string am = "%02d:%02d AM", string pm = "%02d:%02d PM")
    {
        hour = ((hour % 24) + 24) % 24;
        return hour < 12 ? Printf(am, hour, minute) : Printf(pm, hour > 12 ? hour - 12 : hour, minute);
    }

    /// <summary>The 24-hour clock text, "14:30" (the default; the original's AM/PM format is the option <see cref="GameSettings.Clock12Hour"/>).</summary>
    public static string FormatClock24(int hour, int minute) => $"{((hour % 24) + 24) % 24:00}:{minute:00}";

    /// <summary>The integer printf subset of the language file: %d, %02d, %%.</summary>
    private static string Printf(string format, params int[] values)
    {
        var sb = new System.Text.StringBuilder();
        var next = 0;
        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] != '%' || i + 1 >= format.Length)
            {
                sb.Append(format[i]);
                continue;
            }

            if (format[i + 1] == '%')
            {
                sb.Append('%');
                i++;
                continue;
            }

            var j = i + 1;
            var zero = format[j] == '0';
            var width = 0;
            while (j < format.Length && char.IsDigit(format[j]))
                width = width * 10 + (format[j++] - '0');
            if (j < format.Length && format[j] == 'd')
            {
                var value = (next < values.Length ? values[next++] : 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
                sb.Append(zero ? value.PadLeft(width, '0') : value.PadLeft(width));
                i = j;
            }
            else
            {
                sb.Append(format[i]);
            }
        }

        return sb.ToString();
    }

    private static string DayLengthText(float minutes) =>
        Mathf.Abs(minutes - Mathf.Round(minutes)) < 0.01f ? UiText.F("{0} min", Mathf.RoundToInt(minutes)) : UiText.F("{0:0.#} min", minutes);

    // ------------------------------------------------------------------ game time

    /// <summary>The campaign's time now (ticks) and, in a mission, the mission's own time.</summary>
    private readonly record struct CampaignClock(long Ticks, long? MissionTicks);

    /// <summary>
    /// In campaign play (its missions and its home base between them) the game time is the campaign's: the time before
    /// this game (<c>CampaignState.CampaignTicks</c>) plus this game's ticks, so it goes on across the base and the missions
    /// as the original's base world counted it from the start of the campaign (and as the time of day goes on). Null
    /// elsewhere: the time since the level started.
    /// </summary>
    private static CampaignClock? CampaignTime(SimWorld world)
    {
        if (CampaignSession.Active is not { } context || !(context.IsCampaignMission || context.IsBasePhase) || !ReferenceEquals(context.Launch, GameLaunch.Current))
            return null;
        // The game's own ticks: the link counts them for both worlds (a carried base's world goes on counting its own).
        var ticks = CampaignWorlds.Current?.Link.Ticks ?? world.Tick;
        return new CampaignClock(context.CampaignTicksBefore + ticks, context.IsCampaignMission ? ticks : null);
    }

    /// <summary>The game time the clock shows now (ticks): the campaign's in campaign play, else the level's.</summary>
    public static long GameTicks(SimWorld world) => CampaignTime(world)?.Ticks ?? world.Tick;

    private void UpdateGameTime(long ticks, CampaignClock? campaign)
    {
        var seconds = (int)Math.Min(ticks / SimWorld.TicksPerSecond, int.MaxValue);
        var missionSeconds = campaign?.MissionTicks is { } mission ? (int)(mission / SimWorld.TicksPerSecond) : -1;
        if (seconds == _lastSecond && missionSeconds == _lastMissionSecond)
            return;
        if (seconds / 60 != _lastSecond / 60)
            _stopwatch.SetElapsed(seconds);
        _lastSecond = seconds;
        _lastMissionSecond = missionSeconds;
        var text = Elapsed(seconds);
        _time.Text = text;
        if (campaign == null)
        {
            _timeTip = UiText.F("Spielzeit seit Beginn: {0}\n" +
                                     "Läuft mit dem Spiel: Pause und Spieltempo gelten.\n" +
                                     "Das Original zeigte sie nicht im HUD, nur in der Statistik am Ende.", text);
            ShowTips();
            return;
        }

        _timeTip = UiText.F("Kampagnenzeit: {0}\n" +
                                 "Sie läuft über die Hauptbasis und alle Einsätze weiter, wie die Tageszeit; Pause und Spieltempo gelten.", text) +
                                 (missionSeconds >= 0 ? "\n" + UiText.F("Dieser Einsatz: {0}", Elapsed(missionSeconds)) : "");
        ShowTips();
    }

    /// <summary>"12:34" below an hour, "1:02:03" above.</summary>
    public static string Elapsed(int seconds)
    {
        seconds = Math.Max(seconds, 0);
        var h = seconds / 3600;
        return h > 0 ? $"{h}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
    }

    // ------------------------------------------------------------------ campaign countdown

    private readonly record struct CountdownInfo(ParFaction Faction, int DaysLeft, int Day, int TotalDays, long CampaignTicks, long DeadlineTicks);

    /// <summary>
    /// The home base's countdown in a campaign (a mission or the base between missions), or null. The original base
    /// script showed <c>(3000000 − GetMissionTime()) / 16383</c> every 600 ticks; its mission time was the campaign's
    /// whole time (the base world ran from the start). The remake counts the campaign's time before this launch (the
    /// missions and the base on its own, <c>CampaignState.CampaignTicks</c>) plus this launch's ticks (<see cref="CampaignTime"/>).
    /// </summary>
    private static CountdownInfo? Countdown(long campaignTicks)
    {
        if (CampaignSession.Active is not { Runtime: { } runtime } context || runtime.State.HomeBase is not { DeadlineTicks: > 0 } home)
            return null;
        return new CountdownInfo(context.Faction, DaysLeft(home.DeadlineTicks, campaignTicks), (int)(campaignTicks / ScriptDayTicks) + 1,
            (int)(home.DeadlineTicks / ScriptDayTicks), campaignTicks, home.DeadlineTicks);
    }

    /// <summary>The base scripts' <c>(deadline − time) / 16383</c>, never below 0.</summary>
    public static int DaysLeft(long deadlineTicks, long campaignTicks) => (int)Math.Max((deadlineTicks - campaignTicks) / ScriptDayTicks, 0);

    private void UpdateCountdown(CountdownInfo c)
    {
        if (c.DaysLeft == _countdownDays && _countdownFaction == c.Faction)
            return; // read every frame: the text is built only for a new number of days
        _countdownDays = c.DaysLeft;
        if (_countdownFormat == null || _countdownFaction != c.Faction)
        {
            _countdownFaction = c.Faction;
            var id = c.Faction switch
            {
                ParFaction.UCS => "translateCampaignUCSRemainingTime",
                ParFaction.LC => "translateCampaignLCRemainingTime",
                _ => "translateCampaignEDRemainingTime",
            };
            _countdownFormat = MenuText.T(id, c.Faction == ParFaction.UCS ? UiText.N("Countdown: <%0> Tage") : UiText.N("Verbleibende Tage: <%0>"), raw: true);
        }

        _countdown.Text = LanguageFile.FormatPlaceholders(_countdownFormat, c.DaysLeft);
        _countdown.AddThemeColorOverride("font_color", c.DaysLeft <= 0 ? HudStyle.Bad : c.DaysLeft <= 20 ? HudStyle.Warn : HudStyle.Credits.Lerp(HudStyle.TextDim, 0.35f));
        _countdownGroup.TooltipText = UiText.P("Evakuierungsfrist der Kampagne: noch {0} Tag (Tag {1} von {2}).",
                                          "Evakuierungsfrist der Kampagne: noch {0} Tage (Tag {1} von {2}).", c.DaysLeft, c.DaysLeft, c.Day, c.TotalDays) + "\n" +
                                      UiText.F("Wie im Original zählt die Hauptbasis die Tage bis zum Ende der Frist ({0} Ticks);\n" +
                                               "ein Tag sind 16.383 Ticks, etwa 13:39 min Spielzeit.\n" +
                                               "Kampagnenzeit bisher: {1} (Hauptbasis und Einsätze).\n" +
                                               "Läuft die Frist ab, ist die Kampagne verloren.", HudStyle.Number((int)c.DeadlineTicks), Elapsed((int)(c.CampaignTicks / SimWorld.TicksPerSecond)));
    }

    // ------------------------------------------------------------------ widgets

    private Control Group(Control? icon, Label label)
    {
        var group = new HBoxContainer { MouseFilter = MouseFilterEnum.Stop, MouseDefaultCursorShape = CursorShape.Help };
        group.AddThemeConstantOverride("separation", HudStyle.Px(7));
        if (icon != null)
        {
            icon.MouseFilter = MouseFilterEnum.Ignore;
            icon.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            group.AddChild(icon);
        }

        label.MouseFilter = MouseFilterEnum.Ignore;
        group.AddChild(label);
        AddChild(group);
        return group;
    }

    private static bool? ReadArgument()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            var trimmed = arg.TrimStart('-');
            if (trimmed.StartsWith("clock=", StringComparison.OrdinalIgnoreCase))
                return trimmed[6..] is not ("off" or "0" or "false");
        }

        return null;
    }
}

/// <summary>Small drawn icon of <see cref="HudClock"/>: the clock dial (hour and minute hands; the face amber by day and
/// blue by night) or a stopwatch whose hand turns once per hour of game time.</summary>
public partial class HudClockIcon : Control
{
    public enum Style { Dial, Stopwatch }

    /// <summary>The icon's size in HUD units; what it draws is measured in them.</summary>
    private const float Units = 18;

    private static readonly Color DayFace = new(0.95f, 0.72f, 0.3f);
    private static readonly Color NightFace = new(0.2f, 0.3f, 0.6f);

    public Style Kind { get; init; }
    private float _hour, _daylight = 1f;
    private bool _dim;
    private int _seconds;

    public override void _Ready() => CustomMinimumSize = HudStyle.Px(Units, Units);

    /// <summary>Dial: time of day (hours), daylight 0..1, dimmed while the clock stands still. Redraws on a visible change.</summary>
    public void Set(float hour, float daylight, bool dim)
    {
        if (Mathf.Abs(hour - _hour) < 0.02f && Mathf.Abs(daylight - _daylight) < 0.02f && dim == _dim)
            return;
        (_hour, _daylight, _dim) = (hour, daylight, dim);
        QueueRedraw();
    }

    public void SetElapsed(int seconds)
    {
        _seconds = seconds;
        QueueRedraw();
    }

    public override void _Draw()
    {
        var unit = Mathf.Min(Size.X, Size.Y) / Units;
        var center = Size / 2f;
        var radius = (Units / 2f - 1.5f) * unit;
        var rim = _dim ? HudStyle.TextFaint : HudStyle.TextDim;
        if (Kind == Style.Dial)
        {
            var face = NightFace.Lerp(DayFace, Mathf.Clamp(_daylight, 0f, 1f));
            DrawCircle(center, radius, (_dim ? face.Darkened(0.45f) : face) with { A = 0.85f });
            Ring(center, radius, rim, unit);
            Hand(center, Mathf.PosMod(_hour, 12f) / 12f, radius * 0.55f, 2f * unit, _dim ? HudStyle.TextDim : HudStyle.Text, unit);
            Hand(center, Mathf.PosMod(_hour, 1f), radius * 0.8f, 1.2f * unit, _dim ? HudStyle.TextDim : HudStyle.Text, unit);
        }
        else
        {
            var c = center + new Vector2(0, unit);
            var r = radius - unit;
            DrawLine(c + new Vector2(0, -r - 0.5f * unit), c + new Vector2(0, -r - 3f * unit), rim, 2f * unit);
            Ring(c, r, rim, unit);
            Hand(c, _seconds % 3600 / 3600f, r * 0.75f, 1.4f * unit, HudStyle.TextDim, unit);
        }
    }

    private void Ring(Vector2 center, float radius, Color color, float unit)
    {
        DrawArc(center, radius, 0, Mathf.Tau, 24, Colors.Black with { A = 0.8f }, 2.4f * unit, true);
        DrawArc(center, radius, 0, Mathf.Tau, 24, color, 1.2f * unit, true);
    }

    private void Hand(Vector2 center, float turn, float length, float width, Color color, float unit)
    {
        var angle = turn * Mathf.Tau - Mathf.Pi / 2f;
        var tip = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * length;
        DrawLine(center, tip, Colors.Black with { A = 0.7f }, width + 1.6f * unit, true);
        DrawLine(center, tip, color, width, true);
    }
}
