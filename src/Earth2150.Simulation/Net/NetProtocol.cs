using System.Globalization;
using System.Text;
using System.Text.Json;
using Earth2150.Simulation.Replay;

namespace Earth2150.Simulation.Net;

/// <summary>A message between multiplayer peers (see <see cref="NetProtocol"/>).</summary>
public abstract record NetMessage;

/// <summary>Client → host after connecting: display name and build (peers must run the same build).</summary>
public sealed record HelloMessage(string Name, string Build, int Version) : NetMessage;

/// <summary>Host → client: refused (other build, game running, full), with a German reason.</summary>
public sealed record RefuseMessage(string Reason) : NetMessage;

/// <summary>
/// Host → all: the lobby. <paramref name="Spec"/> is the skirmish setup (game-side text form), <paramref name="Owners"/>
/// maps start positions to the peer controlling them, <paramref name="Names"/> peers to display names.
/// </summary>
public sealed record LobbyMessage(string Spec, IReadOnlyDictionary<int, int> Owners, IReadOnlyDictionary<int, string> Names) : NetMessage;

/// <summary>Client → host: take a start position (or change its faction/colour/team; -1 = keep).</summary>
public sealed record PickSlotMessage(int Slot, string? Faction, int Color, int Team) : NetMessage;

/// <summary>Host → all: start the game with this setup and seed; turn length and initial input delay in turns.</summary>
public sealed record StartMessage(string Spec, ulong Seed, int TurnTicks, int Delay, IReadOnlyDictionary<int, int> Owners) : NetMessage;

/// <summary>A player's batch for one turn (clients send theirs to the host, which relays it to the others).</summary>
public sealed record BatchMessage(TurnBatch Batch) : NetMessage;

/// <summary>A player's state hash before the step of <paramref name="Tick"/> (desync detection).</summary>
public sealed record HashMessage(int Player, int Tick, ulong Hash) : NetMessage;

/// <summary>
/// Chat line (player -1 = lobby/system). <paramref name="To"/>: the players it is for, a bit per slot (the original's
/// chat targets "An alle", "An Verbündete", "An Neutrale", "An %s", 0x656B57); <see cref="Everyone"/> = all. The host
/// passes a line on only to the peers of its players.
/// </summary>
public sealed record ChatMessage(int Player, string Name, string Text, int To = ChatMessage.Everyone) : NetMessage
{
    /// <summary>Every player (the lobby, system lines and "An alle").</summary>
    public const int Everyone = -1;

    /// <summary>Whether the line is for <paramref name="player"/> (its sender sees it too).</summary>
    public bool IsFor(int player) => To == Everyone || player == Player || (player is >= 0 and < 31 && (To & (1 << player)) != 0);
}

/// <summary>Host → all: <paramref name="Player"/> left; their batches end before <paramref name="FromTurn"/>.</summary>
public sealed record LeftMessage(int Player, int FromTurn) : NetMessage;

/// <summary>
/// Wire format: one UTF-8 JSON object per packet, <c>{"k":"kind",...}</c>. Commands use <see cref="CommandCodec"/> (the
/// save-game format), so every command type travels without extra code. Packets go over a reliable, ordered channel.
/// </summary>
public static class NetProtocol
{
    /// <summary>Protocol version; peers with another version are refused. 2: building commands no longer carry their cells (issue #36). 3: the original's passability (issue #108), so older peers would run apart. 4: aircraft fly by segments (issue #103), so older peers would run apart.</summary>
    public const int Version = 4;

    public static byte[] Encode(NetMessage message)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            switch (message)
            {
                case HelloMessage m:
                    w.WriteString("k", "hello");
                    w.WriteString("name", m.Name);
                    w.WriteString("build", m.Build);
                    w.WriteNumber("v", m.Version);
                    break;
                case RefuseMessage m:
                    w.WriteString("k", "refuse");
                    w.WriteString("reason", m.Reason);
                    break;
                case LobbyMessage m:
                    w.WriteString("k", "lobby");
                    w.WriteString("spec", m.Spec);
                    WriteMap(w, "owners", m.Owners, (writer, v) => writer.WriteNumberValue(v));
                    WriteMap(w, "names", m.Names, (writer, v) => writer.WriteStringValue(v));
                    break;
                case PickSlotMessage m:
                    w.WriteString("k", "pick");
                    w.WriteNumber("slot", m.Slot);
                    if (m.Faction != null)
                        w.WriteString("faction", m.Faction);
                    w.WriteNumber("color", m.Color);
                    w.WriteNumber("team", m.Team);
                    break;
                case StartMessage m:
                    w.WriteString("k", "start");
                    w.WriteString("spec", m.Spec);
                    w.WriteString("seed", CommandLog.Hex(m.Seed));
                    w.WriteNumber("turn", m.TurnTicks);
                    w.WriteNumber("delay", m.Delay);
                    WriteMap(w, "owners", m.Owners, (writer, v) => writer.WriteNumberValue(v));
                    break;
                case BatchMessage m:
                    w.WriteString("k", "batch");
                    w.WriteNumber("p", m.Batch.Player);
                    w.WriteNumber("t", m.Batch.Turn);
                    w.WriteStartArray("c");
                    foreach (var command in m.Batch.Commands)
                        CommandCodec.Write(w, command);
                    w.WriteEndArray();
                    break;
                case HashMessage m:
                    w.WriteString("k", "hash");
                    w.WriteNumber("p", m.Player);
                    w.WriteNumber("t", m.Tick);
                    w.WriteString("h", CommandLog.Hex(m.Hash));
                    break;
                case ChatMessage m:
                    w.WriteString("k", "chat");
                    w.WriteNumber("p", m.Player);
                    w.WriteString("name", m.Name);
                    w.WriteString("text", m.Text);
                    if (m.To != ChatMessage.Everyone)
                        w.WriteNumber("to", m.To);
                    break;
                case LeftMessage m:
                    w.WriteString("k", "left");
                    w.WriteNumber("p", m.Player);
                    w.WriteNumber("from", m.FromTurn);
                    break;
                default:
                    throw new NotSupportedException(message.GetType().Name);
            }

            w.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Decodes a packet; null if it is not a known message (garbage, other protocol).</summary>
    public static NetMessage? Decode(ReadOnlySpan<byte> packet)
    {
        try
        {
            using var document = JsonDocument.Parse(packet.ToArray());
            var e = document.RootElement;
            return e.GetProperty("k").GetString() switch
            {
                "hello" => new HelloMessage(e.GetProperty("name").GetString() ?? "", e.GetProperty("build").GetString() ?? "",
                    e.TryGetProperty("v", out var v) ? v.GetInt32() : 0),
                "refuse" => new RefuseMessage(e.GetProperty("reason").GetString() ?? ""),
                "lobby" => new LobbyMessage(e.GetProperty("spec").GetString() ?? "", ReadMap(e, "owners", x => x.GetInt32()),
                    ReadMap(e, "names", x => x.GetString() ?? "")),
                "pick" => new PickSlotMessage(e.GetProperty("slot").GetInt32(), e.TryGetProperty("faction", out var f) ? f.GetString() : null,
                    e.GetProperty("color").GetInt32(), e.GetProperty("team").GetInt32()),
                "start" => new StartMessage(e.GetProperty("spec").GetString() ?? "", CommandLog.ParseHex(e.GetProperty("seed").GetString()),
                    e.GetProperty("turn").GetInt32(), e.GetProperty("delay").GetInt32(), ReadMap(e, "owners", x => x.GetInt32())),
                "batch" => new BatchMessage(new TurnBatch(e.GetProperty("p").GetInt32(), e.GetProperty("t").GetInt32(),
                    e.GetProperty("c").EnumerateArray().Select(CommandCodec.Read).ToArray())),
                "hash" => new HashMessage(e.GetProperty("p").GetInt32(), e.GetProperty("t").GetInt32(), CommandLog.ParseHex(e.GetProperty("h").GetString())),
                "chat" => new ChatMessage(e.GetProperty("p").GetInt32(), e.GetProperty("name").GetString() ?? "", e.GetProperty("text").GetString() ?? "",
                    e.TryGetProperty("to", out var to) ? to.GetInt32() : ChatMessage.Everyone),
                "left" => new LeftMessage(e.GetProperty("p").GetInt32(), e.GetProperty("from").GetInt32()),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or InvalidDataException or FormatException
                                       or NotSupportedException or OverflowException or ArgumentException)
        {
            return null;
        }
    }

    public static string Describe(byte[] packet) => Encoding.UTF8.GetString(packet);

    private static void WriteMap<T>(Utf8JsonWriter w, string name, IReadOnlyDictionary<int, T> map, Action<Utf8JsonWriter, T> value)
    {
        w.WriteStartObject(name);
        foreach (var (key, item) in map.OrderBy(p => p.Key))
        {
            w.WritePropertyName(key.ToString(CultureInfo.InvariantCulture));
            value(w, item);
        }

        w.WriteEndObject();
    }

    private static Dictionary<int, T> ReadMap<T>(JsonElement e, string name, Func<JsonElement, T> value)
    {
        var map = new Dictionary<int, T>();
        if (!e.TryGetProperty(name, out var obj))
            return map;
        foreach (var property in obj.EnumerateObject())
            map[int.Parse(property.Name, CultureInfo.InvariantCulture)] = value(property.Value);
        return map;
    }
}
