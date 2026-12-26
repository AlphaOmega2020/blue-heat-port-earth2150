using Earth2150.Core;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// The original's game options that the port took over (Optionen): game speed, its message and the pause in the designer
/// and the research window (tab "Spielablauf"), and single rows of the other tabs: autosave and subtitles (Spiel), gamma
/// (Grafik) and weather sounds (Sound). Labels are the install's where it has them.
/// </summary>
public partial class OptionsPage
{
    /// <summary>Autosave intervals offered (minutes; 0 = off). The original's default is 5.</summary>
    private static readonly int[] AutosaveChoices = [0, 2, 5, 10, 15, 30];

    private static void BuildGameFlow(VBoxContainer column)
    {
        column.AddChild(MenuWidgets.Row(MenuText.T("translateOptionsGameSpeed", "Spielgeschwindigkeit"),
            MenuWidgets.Slider(World.GameSpeed.MinRate, World.GameSpeed.MaxRate, World.GameSpeed.Step, GameSettings.GameSpeed,
                v => UiText.F("{0} %", Mathf.RoundToInt(v * 100 / World.GameSpeed.DefaultRate)), v =>
                {
                    GameSettings.GameSpeed = World.GameSpeed.Clamp((int)Math.Round(v));
                    World.GameClock.Current?.SetRate(GameSettings.GameSpeed); // a running game follows at once
                }),
            UiText.L("Geschwindigkeit, mit der ein Spiel beginnt; 100 % wie im Original. Im Spiel ändern sie die Knöpfe in der oberen Leiste und die Tasten „Spiel schneller“, „Spiel langsamer“ " +
                     "und „Normale Spielgeschwindigkeit“ in Schritten von 25 % (Optionen › Bedienung › Tastenbelegung). Nicht im Netzwerkspiel.")));
        column.AddChild(MenuWidgets.Row(UiText.L("Meldung bei Geschwindigkeitswechsel"), Toggle(GameSettings.ShowSpeedMessages, on => GameSettings.ShowSpeedMessages = on),
            UiText.L("Knöpfe und Tasten für die Spielgeschwindigkeit melden die neue Geschwindigkeit, die Tasten wie im Original.")));
        column.AddChild(MenuWidgets.Row(MenuText.T("translateOptionsPauseInConstructionDialog", "Pause im Konstruktionsfenster"),
            Toggle(GameSettings.PauseInDesigner, on => GameSettings.PauseInDesigner = on),
            UiText.L("Das Spiel hält an, solange das Konstruktionszentrum offen ist.")));
        column.AddChild(MenuWidgets.Row(MenuText.T("translateOptionsPauseInResearchDialog", "Pause im Forschungsfenster"),
            Toggle(GameSettings.PauseInResearch, on => GameSettings.PauseInResearch = on),
            UiText.L("Das Spiel hält an, solange die Forschungsthemen eines Forschungszentrums angezeigt werden.")));
    }

    /// <summary>"Automatisch speichern" in Spiel.</summary>
    private static Control AutosaveRow()
    {
        var autosaveIndex = Array.IndexOf(AutosaveChoices, GameSettings.AutosaveMinutes);
        var autosaveFormat = MenuText.T("translateOptionsAutosaveFormat", "Alle %d Min. automatisch speichern");
        return MenuWidgets.Row(UiText.L("Automatisch speichern"),
            MenuWidgets.Options(AutosaveChoices.Select(m => m == 0 ? UiText.L("Aus") : autosaveFormat.Replace("%d", m.ToString(UiText.Culture))),
                autosaveIndex < 0 ? Array.IndexOf(AutosaveChoices, GameSettings.DefaultAutosaveMinutes) : autosaveIndex,
                i => GameSettings.AutosaveMinutes = AutosaveChoices[i]),
            UiText.F("Speichert ein laufendes Spiel nach dieser Spielzeit abwechselnd in {0} Spielstände („Autosave 1“ bis „Autosave {0}“), wie im Original alle 5 Minuten. " +
                     "Pausen zählen nicht. Nicht im Netzwerkspiel und nicht beim Ansehen einer Wiederholung.", Persistence.AutosaveSlots.Count));
    }

    /// <summary>"Gamma-Korrektur" in Grafik (the game world's picture; the HUD and menus keep their colours).</summary>
    private static Control GammaRow() =>
        MenuWidgets.Row(MenuText.T("translateGraphicsGamma", "Gamma-Korrektur"),
            MenuWidgets.Slider(GameSettings.MinGamma, GameSettings.MaxGamma, 0.05, GameSettings.Gamma, v => UiText.F("{0:0.00}", v), v =>
            {
                GameSettings.Gamma = (float)v;
                GameSettings.Apply(display: false);
            }),
            UiText.L("Hellt die Mitteltöne des Spielbilds auf (über 1) oder dunkelt sie ab (unter 1), etwa für dunkle Nächte. Menüs und HUD bleiben unverändert."));

    /// <summary>"Wettergeräusche" in Sound.</summary>
    private static Control WeatherSoundsRow() =>
        MenuWidgets.Row(MenuText.T("translateOptionsEnvironmentSound", "Wettergeräusche"), Toggle(GameSettings.WeatherSounds, on =>
        {
            GameSettings.WeatherSounds = on;
            GameSettings.ApplyWorld();
        }), UiText.L("Regen, Wind und Donner."));

    /// <summary>"Untertitel" in Spiel › Musik &amp; Videos.</summary>
    private static Control SubtitlesRow() =>
        MenuWidgets.Row(MenuText.T("translateOptionsVideoShowSubtitles", "Untertitel"), Toggle(GameSettings.Subtitles, on => GameSettings.Subtitles = on),
            UiText.L("Untertitel in den Filmen des Originals."));
}
