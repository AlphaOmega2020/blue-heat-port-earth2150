using System.Globalization;
using Earth2150.AI;
using Earth2150.Core;
using Earth2150.Formats.Par;

namespace Earth2150.Menu;

/// <summary>Who controls a start position.</summary>
public enum SlotController
{
    /// <summary>Unused: the slot's starting units and buildings should not be spawned.</summary>
    Open,
    Human,
    Computer,
}

/// <summary>
/// One start position of a skirmish map. <see cref="Player"/> is the MIS player index (the owner id of that slot's
/// starting objects), <see cref="Color"/> a frame of the 16-colour SIDECOLOR texture (see GameAssets.PlayerColor),
/// <see cref="Team"/> 0 = no team (free for all), players sharing a team number 1..4 are allies.
/// <see cref="Difficulty"/> only matters for <see cref="SlotController.Computer"/>. <see cref="Name"/> is a display name
/// (the original AI commander names for computer players), optional.
/// </summary>
public sealed record SkirmishSlot(int Player, SlotController Controller, ParFaction Faction, int Color, int Team, AiDifficulty Difficulty, string? Name = null)
{
    public bool IsActive => Controller != SlotController.Open;
    public bool IsComputer => Controller == SlotController.Computer;
    public bool IsHuman => Controller == SlotController.Human;

    /// <summary>True if both are on the same team (team 0 means no team).</summary>
    public bool IsAlliedWith(SkirmishSlot other) => Team != 0 && Team == other.Team;
}

/// <summary>
/// Result of the skirmish setup screen. Slots cover every active start position of the map (in MIS player order);
/// open slots are included with <see cref="SlotController.Open"/>. <see cref="Fog"/> presents fog of war (sight
/// rules apply either way).
/// </summary>
public sealed record SkirmishSettings(string LevelId, int LocalPlayer, IReadOnlyList<SkirmishSlot> Slots, int StartingMoney, bool Fog = true)
{
    public static readonly int[] MoneyOptions = [10000, 20000, 50000];
    public const int DefaultMoney = 20000;
    public const int MaxTeams = 4;

    public IEnumerable<SkirmishSlot> ActiveSlots => Slots.Where(s => s.IsActive);
    public IEnumerable<SkirmishSlot> ComputerSlots => Slots.Where(s => s.IsComputer);
    public SkirmishSlot? Slot(int player) => Slots.FirstOrDefault(s => s.Player == player);
    public SkirmishSlot? Local => Slot(LocalPlayer);

    /// <summary>
    /// The game's seed (the simulation's random numbers and the computer players' choices), picked when the game starts
    /// and carried in saves, replays and the network start message, so every game differs and each one replays the
    /// same; 0 = the level's default seed (test setups).
    /// </summary>
    public ulong Seed { get; init; }

    /// <summary>A fresh game seed (setup time, not simulation time: it is recorded with the setup).</summary>
    public static ulong NewSeed() => (ulong)Random.Shared.Next(1, int.MaxValue);

    /// <summary>True if both players are allied by team (a player is not its own ally here).</summary>
    public bool AreAllied(int a, int b) =>
        a != b && Slot(a) is { } sa && Slot(b) is { } sb && sa.IsAlliedWith(sb);

    /// <summary>Null when the setup can start, otherwise a German reason for the UI.</summary>
    public string? Validate()
    {
        var active = ActiveSlots.ToList();
        if (active.Count(s => s.IsHuman) != 1)
            return UiText.L("Genau ein Platz muss von einem Menschen gespielt werden.");
        if (active.Count < 2)
            return UiText.L("Mindestens zwei Spieler werden benötigt.");
        // Everyone on one team leaves nobody to fight.
        if (active.All(s => s.Team != 0 && s.Team == active[0].Team))
            return UiText.L("Alle Spieler sind im selben Team.");
        return null;
    }

    /// <summary>
    /// Compact text form, e.g. for <c>--skirmish=</c> test runs:
    /// <c>_Skirmish8;money=20000;local=1;p0=normal/ED/0/0;p1=human/UCS/1/0;p2=hard/ED/2/1;p3=open</c>
    /// (controller human|easy|normal|hard|expert|open / faction / colour / team; <c>fog=0</c> turns fog of war off; <c>seed=N</c>
    /// is the game seed, see <see cref="Seed"/>).
    /// </summary>
    public string Serialize()
    {
        var parts = new List<string> { LevelId, $"money={StartingMoney}", $"local={LocalPlayer}" };
        if (!Fog)
            parts.Add("fog=0");
        if (Seed != 0)
            parts.Add($"seed={Seed.ToString(CultureInfo.InvariantCulture)}");
        foreach (var s in Slots)
        {
            var controller = s.Controller switch
            {
                SlotController.Human => "human",
                SlotController.Open => "open",
                _ => s.Difficulty.ToString().ToLowerInvariant(),
            };
            parts.Add(s.IsActive ? $"p{s.Player}={controller}/{s.Faction}/{s.Color}/{s.Team}" : $"p{s.Player}=open");
        }

        return string.Join(';', parts);
    }

    /// <summary>Parses <see cref="Serialize"/> output. Missing values fall back to defaults (computer Normal, faction ED).</summary>
    public static bool TryParse(string text, out SkirmishSettings settings)
    {
        settings = null!;
        var parts = text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return false;

        var money = DefaultMoney;
        var local = -1;
        var fog = true;
        ulong seed = 0;
        var slots = new List<SkirmishSlot>();
        foreach (var part in parts.Skip(1))
        {
            var eq = part.IndexOf('=');
            if (eq < 0)
                return false;
            var key = part[..eq].ToLowerInvariant();
            var value = part[(eq + 1)..];
            if (key == "money")
            {
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out money))
                    return false;
            }
            else if (key == "local")
            {
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out local))
                    return false;
            }
            else if (key == "fog")
            {
                fog = value is not ("0" or "off" or "false" or "no");
            }
            else if (key == "seed")
            {
                if (!ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out seed))
                    return false;
            }
            else if (key.StartsWith('p') && int.TryParse(key[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var player))
            {
                var fields = value.Split('/');
                var controller = SlotController.Computer;
                var difficulty = AiDifficulty.Normal;
                switch (fields[0].ToLowerInvariant())
                {
                    case "human": controller = SlotController.Human; break;
                    case "open": controller = SlotController.Open; break;
                    case "easy": difficulty = AiDifficulty.Easy; break;
                    case "hard": difficulty = AiDifficulty.Hard; break;
                    case "expert": difficulty = AiDifficulty.Expert; break;
                    case "normal" or "medium" or "computer" or "cpu": break;
                    default: return false;
                }

                var faction = fields.Length > 1 && Enum.TryParse<ParFaction>(fields[1], true, out var f) ? f : ParFaction.ED;
                var color = fields.Length > 2 && int.TryParse(fields[2], out var c) ? c : player;
                var team = fields.Length > 3 && int.TryParse(fields[3], out var t) ? t : 0;
                slots.Add(new SkirmishSlot(player, controller, faction, color, team, difficulty));
            }
            else
            {
                return false;
            }
        }

        if (local < 0)
            local = slots.FirstOrDefault(s => s.IsHuman)?.Player ?? slots.FirstOrDefault()?.Player ?? 0;
        settings = new SkirmishSettings(parts[0], local, slots, money, fog) { Seed = seed };
        return true;
    }
}
