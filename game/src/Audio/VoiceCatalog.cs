using Earth2150.Core;
using Earth2150.Formats.Par;
using EarthTool.PAR.Models;
using EarthTool.PAR.Models.Abstracts;

namespace Earth2150.Audio;

/// <summary>The unit response events of a PAR TalkPack (wave category digits 1–6 of the TALK waves).</summary>
public enum UnitVoiceEvent
{
    Selected,
    Moving,
    Attack,
    Command,
    Enemy,
    Help,
}

/// <summary>
/// Advisor messages, in the field order of the PAR PlayerTalkPack (PLAYERTALK_ED/UCS/LC). The value n is the message
/// number: field n of PLAYERTALK_ED names the sound pack EDMn (UCS: UCMn, LC: LCMn). Field names follow EarthTool.PAR.
/// </summary>
public enum AdvisorEvent
{
    BaseUnderAttack = 1,
    BuildingUnderAttack,
    SpacePortUnderAttack,
    EnemyLandInBase,
    LowMaterials,
    LowMaterialsInBase,
    LowPower,
    LowPowerInBase,
    ResearchComplete,
    ProductionStarted,
    ProductionCompleted,
    ProductionCanceled,
    PlatoonLost,
    PlatoonCreated,
    PlatoonDisbanded,
    UnitLost,
    TransporterArrived,
    ArtifactLocated,
    ArtifactRecovered,
    NewAreaLocationFound,
    EnemyMainBaseLocated,
    NewSourceFieldLocated,
    SourceFieldExploited,
    BuildingLost,
}

/// <summary>
/// The voice set of a unit type: one PAR TalkPack (e.g. TALK_ED_TANK) naming a WPK pack per event
/// (TALK_EDUT_SELECTED, ...). Null where the set has no line, e.g. the attack line of the civil sets.
/// </summary>
public sealed record UnitVoice(string Name, string? Selected, string? Moving, string? Attack, string? Command, string? Enemy, string? Help)
{
    /// <summary>Civil sets (builders, harvesters, supply units) have no attack line.</summary>
    public bool IsCivil => Attack == null;

    public string? Pack(UnitVoiceEvent e) => e switch
    {
        UnitVoiceEvent.Selected => Selected,
        UnitVoiceEvent.Moving => Moving,
        UnitVoiceEvent.Attack => Attack,
        UnitVoiceEvent.Command => Command,
        UnitVoiceEvent.Enemy => Enemy,
        _ => Help,
    };
}

/// <summary>
/// Resolves the original voice tables from the rules (EARTH2150.par), so mods that change them are honoured:
/// <list type="bullet">
/// <item>unit voices: chassis entity → <c>TalkPackId</c> → TalkPack entity → WPK pack per event;</item>
/// <item>advisor messages: <c>PLAYERTALK_ED/UCS/LC</c> → WPK pack per <see cref="AdvisorEvent"/>, with the minimum
/// repeat interval from <c>PLAYERTALKPACKDELAYS</c> (one value per message, read as seconds).</item>
/// </list>
/// See docs/formats/AUDIO_TEXT.md, "Voice tables".
/// </summary>
public sealed class VoiceCatalog
{
    /// <summary>Repeat interval for messages without a PLAYERTALKPACKDELAYS value (the table has 23 values for 24 messages).</summary>
    public const double FallbackDelaySeconds = 4;

    private static VoiceCatalog? _default;
    private readonly ParDatabase _rules;
    private readonly Dictionary<string, UnitVoice?> _voices = new(StringComparer.OrdinalIgnoreCase);
    private readonly int[] _delays;

    public VoiceCatalog(ParDatabase rules)
    {
        _rules = rules;
        _delays = rules.Find("PLAYERTALKPACKDELAYS")?.Fields.Where(f => !f.IsString).Select(f => f.Int).ToArray() ?? [];
    }

    /// <summary>The catalog of the mounted installation's rules.</summary>
    public static VoiceCatalog Default => _default ??= new VoiceCatalog(GameAssets.Rules);

    /// <summary>The voice set of a unit (blueprint or chassis name), or null for types without one (buildings, transporters).</summary>
    public UnitVoice? VoiceOf(string typeId)
    {
        var chassis = typeId.Split('#', 2)[0].Trim();
        if (_voices.TryGetValue(chassis, out var cached))
            return cached;

        UnitVoice? voice = null;
        if (_rules.Find(chassis)?.Model is EquipableEntity { TalkPackId: { Length: > 0 } talkId } &&
            _rules.Find(talkId)?.Model is TalkPack talk)
        {
            voice = new UnitVoice(talkId, NullIfEmpty(talk.Selected), NullIfEmpty(talk.Move), NullIfEmpty(talk.Attack),
                NullIfEmpty(talk.Command), NullIfEmpty(talk.Enemy), NullIfEmpty(talk.Help));
        }

        _voices[chassis] = voice;
        return voice;
    }

    /// <summary>The advisor sound pack of a faction for an event (e.g. ED + UnitLost → EDM16), or null if not defined.</summary>
    public string? AdvisorPack(ParFaction faction, AdvisorEvent e)
    {
        var name = faction switch
        {
            ParFaction.UCS => "PLAYERTALK_UCS",
            ParFaction.LC => "PLAYERTALK_LC",
            _ => "PLAYERTALK_ED",
        };
        if (_rules.Find(name)?.Model is not PlayerTalkPack pack)
            return null;

        return NullIfEmpty(e switch
        {
            AdvisorEvent.BaseUnderAttack => pack.BaseUnderAttack,
            AdvisorEvent.BuildingUnderAttack => pack.BuildingUnderAttack,
            AdvisorEvent.SpacePortUnderAttack => pack.SpacePortUnderAttack,
            AdvisorEvent.EnemyLandInBase => pack.EnemyLandInBase,
            AdvisorEvent.LowMaterials => pack.LowMaterials,
            AdvisorEvent.LowMaterialsInBase => pack.LowMaterialsInBase,
            AdvisorEvent.LowPower => pack.LowPower,
            AdvisorEvent.LowPowerInBase => pack.LowPowerInBase,
            AdvisorEvent.ResearchComplete => pack.ResearchComplete,
            AdvisorEvent.ProductionStarted => pack.ProductionStarted,
            AdvisorEvent.ProductionCompleted => pack.ProductionCompleted,
            AdvisorEvent.ProductionCanceled => pack.ProductionCanceled,
            AdvisorEvent.PlatoonLost => pack.PlatoonLost,
            AdvisorEvent.PlatoonCreated => pack.PlatoonCreated,
            AdvisorEvent.PlatoonDisbanded => pack.PlatoonDisbanded,
            AdvisorEvent.UnitLost => pack.UnitLost,
            AdvisorEvent.TransporterArrived => pack.TransporterArrived,
            AdvisorEvent.ArtifactLocated => pack.ArtifactLocated,
            AdvisorEvent.ArtifactRecovered => pack.ArtifactRecovered,
            AdvisorEvent.NewAreaLocationFound => pack.NewAreaLocationFound,
            AdvisorEvent.EnemyMainBaseLocated => pack.EnemyMainBaseLocated,
            AdvisorEvent.NewSourceFieldLocated => pack.NewSourceFieldLocated,
            AdvisorEvent.SourceFieldExploited => pack.SourceFieldExploited,
            _ => pack.BuildingLost,
        });
    }

    /// <summary>Minimum seconds between two announcements of an event (PLAYERTALKPACKDELAYS, e.g. 60 for BaseUnderAttack).</summary>
    public double AdvisorDelaySeconds(AdvisorEvent e)
    {
        var index = (int)e - 1;
        return index < _delays.Length && _delays[index] > 0 ? _delays[index] : FallbackDelaySeconds;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
