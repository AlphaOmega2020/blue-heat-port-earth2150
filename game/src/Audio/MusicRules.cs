using Earth2150.Formats.Audio;

namespace Earth2150.Audio;

/// <summary>
/// A faction's music as the original plays it, from its rules entry <c>MUSIC_PACK_ED|UCS|LC</c> (19 names: the generic
/// menu theme, the faction's menu theme, its statistics track, one more track, then three playlists of five slots: day,
/// night and war). The day list of ED is day_1, day_2 and three times the ambient track, the night list night_1, night_2 and
/// three times ambient (UCS has no ambient track: its slots name the generic menu theme), war war_1..3 and two empty
/// slots. Each playlist is played in order and starts over (Earth2150.exe 0x4B8A80 steps the list's index by one).
/// Engine-free (tests/Earth2150.Controls.Tests links this file).
/// </summary>
public sealed record MusicPack(string? Menu, string? Statistics, IReadOnlyList<string> Day, IReadOnlyList<string> Night, IReadOnlyList<string> War)
{
    /// <summary>
    /// Reads the rules entry's string fields; the statistics track (the one ending in "stat") anchors the layout, so the
    /// entry may come with or without its leading generic theme. Null when the layout is not there.
    /// </summary>
    public static MusicPack? FromFields(IReadOnlyList<string> fields)
    {
        var stat = -1;
        for (var i = 0; i < fields.Count; i++)
        {
            if (fields[i].EndsWith("stat", StringComparison.OrdinalIgnoreCase))
            {
                stat = i;
                break;
            }
        }

        if (stat < 0 || fields.Count < stat + 7)
            return null;
        IReadOnlyList<string> List(int start) =>
            Enumerable.Range(start, 5).Where(i => i < fields.Count && fields[i].Trim().Length > 0).Select(i => fields[i].Trim()).ToList();
        return new MusicPack(stat > 0 ? fields[stat - 1].Trim() : null, fields[stat].Trim(), List(stat + 2), List(stat + 7), List(stat + 12));
    }

    /// <summary>The playlist of an in-game mood (day, night, war; ambient plays inside day and night), else empty.</summary>
    public IReadOnlyList<string> Playlist(MusicMood mood) => mood switch
    {
        MusicMood.Day => Day,
        MusicMood.Night => Night,
        MusicMood.War => War,
        _ => [],
    };
}

/// <summary>
/// Which in-game music plays, the original's rule (Earth2150.exe 0x4B89C0, checked every 60 ticks):
/// <list type="bullet">
/// <item>A hit on one of the player's units or buildings (0x40D880 → 0x4B89B0) switches to the war playlist at the next
/// check, cutting the day or night track short.</item>
/// <item>Otherwise the music changes only when a track has ended: war again if the last hit was less than 20 seconds ago,
/// else day from 06:00 to about 19:00 (day phases 64..202 of 256, the low 14 bits of the tick counter) and night
/// otherwise.</item>
/// </list>
/// Engine-free (tests/Earth2150.Controls.Tests links this file).
/// </summary>
public static class MusicRules
{
    /// <summary>The original checks every 60 ticks (3 s at the normal speed).</summary>
    public const int CheckTicks = 60;
    /// <summary>A track that ends within this many seconds of the last hit is followed by another war track.</summary>
    public const double WarSeconds = 20;
    /// <summary>Day music from this phase of the day's 256 (06:00) through <see cref="DayLastPhase"/> (18:56-19:01).</summary>
    public const int DayFirstPhase = 64;
    public const int DayLastPhase = 202;

    /// <summary>The day phase (0..255) of a clock time in hours.</summary>
    public static int Phase(float hour) => (int)Math.Floor(((hour % 24f) + 24f) % 24f / 24f * 256f) & 255;

    public static bool IsDay(float hour) => Phase(hour) is >= DayFirstPhase and <= DayLastPhase;

    /// <summary>
    /// The mood of the next track when one ends: war within <see cref="WarSeconds"/> of the last hit (null: none yet),
    /// else day or night by the clock.
    /// </summary>
    public static MusicMood Choose(float hour, double? secondsSinceHit) =>
        secondsSinceHit is { } seconds && seconds < WarSeconds ? MusicMood.War : IsDay(hour) ? MusicMood.Day : MusicMood.Night;

    /// <summary>
    /// The check every <see cref="CheckTicks"/>: the mood to switch to right now (a hit since the last check while no war
    /// track plays), else null (the current track plays on).
    /// </summary>
    public static MusicMood? Interrupt(bool hitSinceLastCheck, MusicMood? playing) =>
        hitSinceLastCheck && playing != MusicMood.War ? MusicMood.War : null;
}
