using System.Globalization;
using System.Text.RegularExpressions;
using Earth2150.Core;
using Earth2150.Mission;
using Godot;

namespace Earth2150.Menu;

/// <summary>
/// The game type part of the skirmish setup and the network lobby, generated from the scripts themselves: the list of
/// game types (Scripts\Gametypes\Single\*.eco in a single-player skirmish, Scripts\Gametypes\*.eco in multiplayer, as the
/// original's setup dialog lists them) and one combo box per Combo command of the chosen script, labelled with the
/// script's translate ids (the install's texts; the port's own words when the UI language differs, see
/// <see cref="MenuText.T"/>). Changing a choice runs the script's Combo command and reads every choice back
/// (<see cref="GameType.With"/>), as the original's dialog does.
/// </summary>
public static partial class GameTypeSetup
{
    /// <summary>The game types of this mode, or none without game data.</summary>
    public static IReadOnlyList<GameType> Types(bool multiplayer) =>
        GameAssets.Files is { } fs ? multiplayer ? GameTypeCatalog.Multiplayer(fs) : GameTypeCatalog.Skirmish(fs) : [];

    /// <summary>The game type a new setup starts with: Kill'em all, else the first one, else none.</summary>
    public static GameType? Default(bool multiplayer)
    {
        var types = Types(multiplayer);
        var name = multiplayer ? GameTypeCatalog.DefaultMultiplayer : GameTypeCatalog.DefaultSkirmish;
        return types.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) ?? types.FirstOrDefault();
    }

    /// <summary>The game type of a setup, or null (none chosen, or the archives lack it).</summary>
    public static GameType? Find(string? name) => GameAssets.Files is { } fs ? GameTypeCatalog.Find(fs, name) : null;

    /// <summary>
    /// The setup with a game type of this mode: its own when the archives have it, otherwise the default with the
    /// script's default choices (a skirmish setup taken into the lobby gets the multiplayer version).
    /// </summary>
    public static SkirmishSettings Ensure(SkirmishSettings settings, bool multiplayer)
    {
        var types = Types(multiplayer);
        if (settings.GameType is { } name && types.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) is { } own)
            return settings with { GameType = own.Name, GameOptions = own.Normalize(settings.GameOptions) };
        // The same game type in the other mode keeps its choices (Single\HarvestAndKill ⇄ HarvestAndKill).
        var shortName = settings.GameType?[(settings.GameType.LastIndexOf('\\') + 1)..];
        var type = types.FirstOrDefault(t => string.Equals(t.ShortName, shortName, StringComparison.OrdinalIgnoreCase)) ?? Default(multiplayer);
        return type == null ? settings with { GameType = null, GameOptions = null }
            : settings with { GameType = type.Name, GameOptions = type.ShortName.Equals(shortName, StringComparison.OrdinalIgnoreCase) ? type.Normalize(settings.GameOptions) : StartChoices(type) };
    }

    /// <summary>
    /// The original's unit limit for a game type with a unit-limit choice (the user's decision, 2026-10-22): a credit value
    /// chosen means the limit applies to this game (<see cref="SkirmishSettings.UnitLimit"/>, carried by the setup text to
    /// saves, replays and every network peer), "no limit" means it does not. Game types without the choice (Arena) keep
    /// the option "Einheitenlimit wie im Original".
    /// </summary>
    public static SkirmishSettings ApplyUnitLimit(SkirmishSettings settings)
    {
        if (Find(settings.GameType) is not { } type)
            return settings;
        var index = UnitLimitIndex(type);
        if (index < 0)
            return settings;
        var values = type.Normalize(settings.GameOptions);
        return settings with { UnitLimit = type.Options[index].ItemIds[values[index]] != "translateGameMenuUnitsLimitNoLimit" };
    }

    private static int UnitLimitIndex(GameType type) => type.Options.ToList().FindIndex(o => o.TitleId == "translateGameMenuUnitsLimit");

    /// <summary>
    /// The choices a new setup of a game type starts with: the script's defaults, except "no limit" for the unit limit
    /// (the scripts default to 20 000 CR; the user's decision of 2026-10-22: the original's unit limit is off unless
    /// chosen).
    /// </summary>
    public static int[] StartChoices(GameType type)
    {
        var values = type.Defaults.ToArray();
        var index = UnitLimitIndex(type);
        var none = index >= 0 ? type.Options[index].ItemIds.ToList().IndexOf("translateGameMenuUnitsLimitNoLimit") : -1;
        return none >= 0 ? type.With(values, type.Options[index].Number, none) : values;
    }

    /// <summary>
    /// The game type rows: the type picker and the type's options (editable), or a read-out of them (a lobby guest).
    /// <paramref name="changed"/> receives the new type and choices.
    /// </summary>
    public static void Build(Container parent, bool multiplayer, SkirmishSettings settings, bool editable, Action<string, int[]> changed, float labelWidth = 170)
    {
        var types = Types(multiplayer);
        var type = Find(settings.GameType);
        if (type == null || types.Count == 0)
            return;
        var title = MenuText.T("translateMultiplayerGameType", "Spieltyp");
        if (!editable)
        {
            parent.AddChild(ReadOnlyRow(title, Name(type), labelWidth));
            var values = type.Normalize(settings.GameOptions);
            for (var i = 0; i < type.Options.Count; i++)
                parent.AddChild(ReadOnlyRow(Label(type.Options[i].TitleId), Label(type.Options[i].ItemIds[values[i]]), labelWidth));
            return;
        }

        var index = Math.Max(0, types.ToList().FindIndex(t => t.Name == type.Name));
        var picker = Picker(types.Select(Name), index, i => changed(types[i].Name, StartChoices(types[i])));
        parent.AddChild(MenuWidgets.Row(title, picker, labelWidth: labelWidth));
        var current = type.Normalize(settings.GameOptions);
        for (var i = 0; i < type.Options.Count; i++)
        {
            var option = type.Options[i];
            var combo = Picker(option.ItemIds.Select(Label), current[i], value => changed(type.Name, type.With(current, option.Number, value)));
            parent.AddChild(MenuWidgets.Row(Label(option.TitleId), combo, labelWidth: labelWidth));
        }
    }

    private static OptionButton Picker(IEnumerable<string> items, int selected, Action<int> changed)
    {
        var picker = MenuWidgets.Options(items, selected, changed);
        // Long choices ("Ohne Bomben und Massenvernichtungswaffen") stay in the column; the list shows them whole.
        picker.FitToLongestItem = false;
        picker.ClipText = true;
        picker.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        picker.CustomMinimumSize = new Vector2(MenuStyle.Px(150), MenuStyle.Px(36));
        return picker;
    }

    private static HBoxContainer ReadOnlyRow(string label, string value, float labelWidth)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", MenuStyle.Px(16));
        var name = MenuWidgets.Text(label, 15, MenuStyle.TextDim);
        name.CustomMinimumSize = new Vector2(MenuStyle.Px(labelWidth), 0);
        row.AddChild(name);
        var text = MenuWidgets.Text(value, 15, MenuStyle.Text);
        text.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        text.ClipText = true;
        row.AddChild(text);
        return row;
    }

    /// <summary>The game type's name (the archive's translate id, e.g. translateGameTypeHarvestAndKill).</summary>
    public static string Name(GameType type) => type.NameId is { } id ? Label(id) : type.ShortName;

    /// <summary>One line of the setup: a combo title or choice of the scripts, or a game type's name.</summary>
    public static string Label(string id) => id switch
    {
        "translateGameTypeHarvestAndKill" => MenuText.T("translateGameTypeHarvestAndKill", "Kill'em all!"),
        "translateGameTypeDestroyStructures" => MenuText.T("translateGameTypeDestroyStructures", "Gebäude vernichten"),
        "translateGameTypeUncleSam" => MenuText.T("translateGameTypeUncleSam", "Uncle Sam"),
        "translateGameTypeEarnMoney" => MenuText.T("translateGameTypeEarnMoney", "MoneyMoneyMoney"),
        "translateGameTypeCaptureTheFlag" => MenuText.T("translateGameTypeCaptureTheFlag", "Capture the Flag"),
        "translateGameTypeArena" => MenuText.T("translateGameTypeArena", "Arena"),

        "translateGameMenuStartingMoney" => MenuText.T("translateGameMenuStartingMoney", "Startcredits"),
        "translateGameMenuTimeLimit" => MenuText.T("translateGameMenuTimeLimit", "Zeitbegrenzung"),
        "translateGameMenuTimeLimitNoLimit" => MenuText.T("translateGameMenuTimeLimitNoLimit", "Ohne Begrenzung"),
        "translateGameMenuTimeLimit15min" => MenuText.T("translateGameMenuTimeLimit15min", "15 Minuten"),
        "translateGameMenuTimeLimit30min" => MenuText.T("translateGameMenuTimeLimit30min", "30 Minuten"),
        "translateGameMenuTimeLimit45min" => MenuText.T("translateGameMenuTimeLimit45min", "45 Minuten"),
        "translateGameMenuTimeLimit1h" => MenuText.T("translateGameMenuTimeLimit1h", "1 Stunde"),
        "translateGameMenuTimeLimit15h" => MenuText.T("translateGameMenuTimeLimit15h", "1,5 Stunden"),
        "translateGameMenuResources" => MenuText.T("translateGameMenuResources", "Rohstoffmenge"),
        "translateGameMenuResourcesLow" => MenuText.T("translateGameMenuResourcesLow", "Wenig"),
        "translateGameMenuResourcesNormal" => MenuText.T("translateGameMenuResourcesNormal", "Normal"),
        "translateGameMenuResourcesHigh" => MenuText.T("translateGameMenuResourcesHigh", "Viel"),
        "translateGameMenuResourcesVeryHigh" => MenuText.T("translateGameMenuResourcesVeryHigh", "Sehr viel"),
        "translateGameMenuStartingUnits" => MenuText.T("translateGameMenuStartingUnits", "Einheiten zu Beginn"),
        "translateGameMenuStartingUnitsDefault" => MenuText.T("translateGameMenuStartingUnitsDefault", "Wie auf der Karte"),
        "translateGameMenuStartingUnitsBuilderOnly" => MenuText.T("translateGameMenuStartingUnitsBuilderOnly", "Nur ein Baufahrzeug"),
        "translateGameMenuUnitsLimit" => MenuText.T("translateGameMenuUnitsLimit", "Einheitenlimit"),
        "translateGameMenuUnitsLimitNoLimit" => MenuText.T("translateGameMenuUnitsLimitNoLimit", "Ohne Begrenzung"),
        "translateGameMenuAlliedVictory" => MenuText.T("translateGameMenuAlliedVictory", "Sieg mit Verbündeten"),
        "translateGameMenuAlliedVictoryNo" => MenuText.T("translateGameMenuAlliedVictoryNo", "Nein"),
        "translateGameMenuAlliedVictoryYes" => MenuText.T("translateGameMenuAlliedVictoryYes", "Ja"),
        "translateGameMenuMoneyToGain" => MenuText.T("translateGameMenuMoneyToGain", "Credits zum Sieg"),
        "translateGameMenuCashRate" => MenuText.T("translateGameMenuCashRate", "Credits je Zahlung"),
        "translateGameMenuRateFrequency" => MenuText.T("translateGameMenuRateFrequency", "Zahlungsabstand"),
        "translateGameMenuRateFrequency1min" => MenuText.T("translateGameMenuRateFrequency1min", "1 Minute"),
        "translateGameMenuRateFrequency3min" => MenuText.T("translateGameMenuRateFrequency3min", "3 Minuten"),
        "translateGameMenuRateFrequency5min" => MenuText.T("translateGameMenuRateFrequency5min", "5 Minuten"),
        "translateGameMenuRateFrequency10min" => MenuText.T("translateGameMenuRateFrequency10min", "10 Minuten"),
        "translateGameMenuRateFrequency15min" => MenuText.T("translateGameMenuRateFrequency15min", "15 Minuten"),
        "translateGameMenuTechLevel" => MenuText.T("translateGameMenuTechLevel", "Technologiestand"),
        "translateGameMenuTechLevelLow" => MenuText.T("translateGameMenuTechLevelLow", "Niedrig"),
        "translateGameMenuTechLevelMedium" => MenuText.T("translateGameMenuTechLevelMedium", "Mittel"),
        "translateGameMenuTechLevelHigh" => MenuText.T("translateGameMenuTechLevelHigh", "Hoch"),

        "translateScriptGainingMoney" => MenuText.T("translateScriptGainingMoney", "Einnahmen"),
        "translateScriptMineForMoney" => MenuText.T("translateScriptMineForMoney", "Durch Abbau"),
        "translateScriptVictoryCondition" => MenuText.T("translateScriptVictoryCondition", "Siegbedingung"),
        "translateScriptDestroyAllStructures" => MenuText.T("translateScriptDestroyAllStructures", "Alle Gebäude vernichten"),
        "translateScriptDestroyMainStructures" => MenuText.T("translateScriptDestroyMainStructures", "Hauptgebäude vernichten"),
        "translateScriptDestroyPowerPlants" => MenuText.T("translateScriptDestroyPowerPlants", "Kraftwerke vernichten"),
        "translateScriptDestroyFactories" => MenuText.T("translateScriptDestroyFactories", "Fabriken vernichten"),
        "translateScriptResearchTime" => MenuText.T("translateScriptResearchTime", "Forschungsdauer"),
        "translateScriptNormalTime" => MenuText.T("translateScriptNormalTime", "Normal"),
        "translateScript2xfaster" => MenuText.T("translateScript2xfaster", "2× so schnell"),
        "translateScript4xfaster" => MenuText.T("translateScript4xfaster", "4× so schnell"),
        "translateScript8xfaster" => MenuText.T("translateScript8xfaster", "8× so schnell"),
        "translateScriptAvailableResearches" => MenuText.T("translateScriptAvailableResearches", "Erlaubte Forschung"),
        "translateScriptAllResearches" => MenuText.T("translateScriptAllResearches", "Alle"),
        "translateScriptNoBombs" => MenuText.T("translateScriptNoBombs", "Ohne Bomben"),
        "translateScriptNoMassDestructionWeapons" => MenuText.T("translateScriptNoMassDestructionWeapons", "Ohne Massenvernichtungswaffen"),
        "translateScriptNoBombsAndMDW" => MenuText.T("translateScriptNoBombsAndMDW", "Ohne Bomben und Massenvernichtungswaffen"),
        _ => Generic(id),
    };

    /// <summary>Amounts the ids name (translateScript20000CR, translateScript2500CRmin, translateGameMenuUnitsLimit10000CR, "3"), else the install's text.</summary>
    private static string Generic(string id)
    {
        if (Amount().Match(id) is { Success: true } m && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var amount))
        {
            return m.Groups[2].Value switch
            {
                "CR" => UiText.F("{0} CR", MenuText.Number(amount)),
                "CRmin" => UiText.F("{0} CR/min", MenuText.Number(amount)),
                _ => MenuText.Number(amount),
            };
        }

        return GameAssets.Files != null ? GameAssets.Translate(id) : id;
    }

    [GeneratedRegex(@"^(?:translate(?:Script|GameMenuUnitsLimit))?(\d+)(CRmin|CR)?$")]
    private static partial Regex Amount();
}
