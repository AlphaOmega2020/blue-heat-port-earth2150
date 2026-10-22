using System.Text;
using Earth2150.Core;
using Godot;

namespace Earth2150.Effects;

/// <summary>
/// Smoke-class emitter definition from earth2150.par: every <see cref="FrequencyTicks"/> ticks (or every
/// <see cref="NewSmokeDistance"/> of movement) it spawns one of three particle meshes, which then live for the matching
/// <see cref="ParticleTicks"/> and rise by <see cref="UpSpeed"/>. Track and keelwater meshes are emitted the same way.
/// </summary>
public sealed record SmokeEmitterInfo(
    string Name,
    string OwnMesh,
    string[] Meshes,
    int[] ParticleTicks,
    int FrequencyTicks,
    int StartingTicks,
    int SmokingTicks,
    int EndingTicks,
    int UpSpeed,
    int NewSmokeDistance)
{
    /// <summary>Rise speed in world units per second, assuming the usual 1/256-unit fixed-point step per tick.</summary>
    public float UpSpeedUnitsPerSecond => UpSpeed / 256f * EffectTiming.TicksPerSecond;
}

/// <summary>
/// Effect-related values from the original parameter file (Parameters\earth2150.par), used for default lifetimes:
/// the owning entity's lifetime is what the original divides by in lifetime-mode animation, and it is not stored in
/// the MSH. The PAR is self-describing (each entity lists which fields are strings), so a generic scan is enough.
/// </summary>
public static class EffectParameters
{
    public const string ParPath = "Parameters\\earth2150.par";

    private const uint ExplosionClass = 0x00020401;
    private const uint ExplosionExClass = 0x01020401;
    private const uint SmokeClass = 0x00080401;

    private static Dictionary<string, int>? _explosionTicks;
    private static Dictionary<string, SmokeEmitterInfo>? _emitterByParticle;

    /// <summary>Lifetime in ticks of the explosion entity that uses <paramref name="mesh"/>, if any (largest wins).</summary>
    public static bool TryGetExplosionTicks(string mesh, out int ticks)
    {
        EnsureLoaded();
        return _explosionTicks!.TryGetValue(mesh.ToUpperInvariant(), out ticks);
    }

    /// <summary>The first smoke emitter that spawns <paramref name="particleMesh"/>, if any.</summary>
    public static bool TryGetEmitter(string particleMesh, out SmokeEmitterInfo info)
    {
        EnsureLoaded();
        return _emitterByParticle!.TryGetValue(particleMesh.ToUpperInvariant(), out info!);
    }

    /// <summary>Particle lifetime in ticks for an emitted mesh (smoke puff, track print, keelwater).</summary>
    public static bool TryGetParticleTicks(string particleMesh, out int ticks)
    {
        ticks = 0;
        if (!TryGetEmitter(particleMesh, out var info))
            return false;
        var index = Array.FindIndex(info.Meshes, m => m.Equals(particleMesh, StringComparison.OrdinalIgnoreCase));
        ticks = info.ParticleTicks[Math.Max(index, 0)];
        return ticks > 0;
    }

    public static void Clear()
    {
        _explosionTicks = null;
        _emitterByParticle = null;
    }

    private static void EnsureLoaded()
    {
        if (_explosionTicks != null)
            return;

        _explosionTicks = new Dictionary<string, int>();
        _emitterByParticle = new Dictionary<string, SmokeEmitterInfo>();
        try
        {
            var entry = GameAssets.Files?.Find(ParPath);
            if (entry != null)
                Scan(entry.Read());
        }
        catch (Exception e)
        {
            GD.PushWarning($"{ParPath}: {e.Message} (effects fall back to estimated lifetimes)");
        }
    }

    private static void Scan(byte[] data)
    {
        using var r = new BinaryReader(new MemoryStream(data, writable: false), Encoding.Latin1);
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "PAR\0")
            return;
        r.ReadInt32(); // version
        var groups = r.ReadInt64();
        var fields = new List<object>();
        for (long g = 0; g < groups; g++)
        {
            r.ReadInt32(); // faction
            r.ReadInt32(); // group type
            var count = r.ReadInt32();
            for (var e = 0; e < count; e++)
            {
                var name = ReadString(r);
                var research = r.ReadInt32();
                for (var i = 0; i < research; i++)
                    r.ReadInt32();
                var types = r.ReadBytes(r.ReadInt32());
                fields.Clear();
                foreach (var isString in types)
                    fields.Add(isString != 0 ? ReadString(r) : r.ReadInt32());

                // Field 0 is the entity class for every group that has one.
                if (fields.Count < 2 || fields[0] is not int classId)
                    continue;
                Collect(name, (uint)classId, fields);
            }
        }
    }

    private static void Collect(string name, uint classId, List<object> f)
    {
        if ((classId == ExplosionClass || classId == ExplosionExClass) && f[1] is string mesh && f[^2] is int ticks)
        {
            var key = mesh.ToUpperInvariant();
            _explosionTicks![key] = Math.Max(ticks, _explosionTicks.GetValueOrDefault(key));
        }
        else if (classId == SmokeClass && f.Count >= 14 && f[1] is string own)
        {
            // Trailing layout: Mesh1..3, SmokeTime1..3, Frequency, Starting, Smoking, Ending, UpSpeed, NewSmokeDistance.
            var b = f.Count - 12;
            if (f[b] is not string m1 || f[b + 1] is not string m2 || f[b + 2] is not string m3)
                return;
            var ints = new int[9];
            for (var i = 0; i < 9; i++)
                ints[i] = f[b + 3 + i] is int v ? v : 0;
            var info = new SmokeEmitterInfo(name, own, [m1, m2, m3], [ints[0], ints[1], ints[2]], ints[3], ints[4], ints[5],
                ints[6], ints[7], ints[8]);
            foreach (var m in info.Meshes)
            {
                if (m.Length > 0)
                    _emitterByParticle!.TryAdd(m.ToUpperInvariant(), info);
            }
        }
    }

    private static string ReadString(BinaryReader r)
    {
        var length = r.ReadInt32();
        return length <= 0 ? "" : Encoding.Latin1.GetString(r.ReadBytes(length));
    }
}
