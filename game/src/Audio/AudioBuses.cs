using Godot;

namespace Earth2150.Audio;

/// <summary>
/// Bus layout, created in code so no bus-layout resource is needed: Master &gt; Music, Effects, Voice, Ui.
/// Volumes are linear 0..1 (0 mutes the bus).
/// </summary>
public static class AudioBuses
{
    public const string Master = "Master";
    public const string Music = "Music";
    public const string Effects = "Effects";
    public const string Voice = "Voice";
    public const string Ui = "Ui";

    public static IReadOnlyList<string> Children { get; } = [Music, Effects, Voice, Ui];

    /// <summary>Adds any missing child bus (idempotent).</summary>
    public static void Ensure()
    {
        foreach (var name in Children)
        {
            if (AudioServer.GetBusIndex(name) >= 0)
                continue;
            AudioServer.AddBus();
            var index = AudioServer.BusCount - 1;
            AudioServer.SetBusName(index, name);
            AudioServer.SetBusSend(index, Master);
        }
    }

    public static float GetVolume(string bus)
    {
        var index = AudioServer.GetBusIndex(bus);
        if (index < 0 || AudioServer.IsBusMute(index))
            return 0f;
        return Mathf.DbToLinear(AudioServer.GetBusVolumeDb(index));
    }

    public static void SetVolume(string bus, float linear)
    {
        Ensure();
        var index = AudioServer.GetBusIndex(bus);
        if (index < 0)
            return;
        linear = Mathf.Clamp(linear, 0f, 1f);
        var muted = linear <= 0.0001f;
        AudioServer.SetBusMute(index, muted);
        AudioServer.SetBusVolumeDb(index, muted ? -80f : Mathf.LinearToDb(linear));
    }
}
