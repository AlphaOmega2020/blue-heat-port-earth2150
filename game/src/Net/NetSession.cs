using Earth2150.AI;
using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Menu;
using Earth2150.Simulation.Net;
using Godot;

namespace Earth2150.Net;

/// <summary>
/// A multiplayer connection (host or client) and its lobby, living on the scene tree's root so it survives the change
/// from the menu to the game. Star topology over ENet (<see cref="ENetMultiplayerPeer"/> used as a raw packet peer, one
/// reliable ordered channel): clients talk to the host only, and the host relays their game messages (batches, hashes,
/// chat) to the other clients. The host owns the lobby (<see cref="Settings"/>: map, credits, fog, teams, which peer plays
/// which start position) and starts the game by sending the setup and seed to everyone (<see cref="StartMessage"/>).
/// <para>The host binds to 127.0.0.1 unless LAN play is switched on (binding to all interfaces may make Windows ask for a
/// firewall exception). Clients bind to loopback as well when they connect to a loopback address.</para>
/// <para>In game, <see cref="NetGame"/> drains <see cref="TakeGameMessages"/> every frame; messages that arrive while the
/// level loads wait there.</para>
/// </summary>
public partial class NetSession : Node
{
    public const int DefaultPort = 2150;
    public const int MaxClients = 7;
    /// <summary>The longest player name: what the lobby's field takes, and what is kept of a name another side sends.</summary>
    public const int MaxNameLength = 24;
    /// <summary>The level's seed (the loader's default; also part of the start message so peers can check it).</summary>
    public const ulong DefaultSeed = 2150;

    /// <summary>
    /// A player's name as another side sent it, made safe to show: one line (control characters and line breaks become
    /// spaces) of at most <see cref="MaxNameLength"/> characters. "" when nothing is left.
    /// </summary>
    public static string CleanName(string? name)
    {
        var line = string.Concat((name ?? "").Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c)).Trim();
        if (line.Length <= MaxNameLength)
            return line;
        var end = char.IsHighSurrogate(line[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength; // no half character at the end
        return line[..end].TrimEnd();
    }

    /// <summary>The open session, or null.</summary>
    public static NetSession? Current { get; private set; }

    private ENetMultiplayerPeer _peer = null!;
    private readonly Queue<(NetMessage Message, int From)> _gameInbox = new();
    private readonly Queue<int> _gameLeft = new();
    private readonly HashSet<int> _welcomed = [];
    private bool _closed;

    public bool IsHost { get; private init; }
    public string LocalName { get; set; } = UiText.L("Spieler");
    public string Endpoint { get; private init; } = "";

    /// <summary>This peer's id (1 = host).</summary>
    public int PeerId { get; private set; }

    /// <summary>Client: the host accepted us (a lobby arrived). Host: always.</summary>
    public bool Joined { get; private set; }

    /// <summary>Why the session ended or was refused (German), or null.</summary>
    public string? Problem { get; private set; }

    public bool IsOpen => !_closed;

    /// <summary>The lobby's setup (host: authoritative; client: the last one received).</summary>
    public SkirmishSettings? Settings { get; private set; }

    /// <summary>Start position → peer id of the human playing it.</summary>
    public Dictionary<int, int> Owners { get; private set; } = new();

    /// <summary>Peer id → display name.</summary>
    public Dictionary<int, string> Names { get; private set; } = new();

    /// <summary>The start message once the game was launched.</summary>
    public StartMessage? Started { get; private set; }

    public bool InGame => Started != null;

    /// <summary>This peer's start position, or -1.</summary>
    public int LocalSlot => Owners.Where(o => o.Value == PeerId).Select(o => o.Key).DefaultIfEmpty(-1).First();

    /// <summary>Lobby, connection or player list changed.</summary>
    public event Action? Changed;

    /// <summary>A chat line (lobby and game).</summary>
    public event Action<ChatMessage>? Chat;

    /// <summary>Starts the game for a launch (the menu fades out first); default <see cref="GameLaunch.Start"/>.</summary>
    public Action<GameLaunch>? Launcher { get; set; }

    /// <summary>Packets sent and received (diagnostics).</summary>
    public int PacketsSent { get; private set; }
    public int PacketsReceived { get; private set; }

    // ------------------------------------------------------------------------------------------------ open / close

    /// <summary>Hosts a game on <paramref name="port"/>; <paramref name="lan"/> binds all interfaces, otherwise 127.0.0.1.</summary>
    public static NetSession? Host(SceneTree tree, int port, bool lan, string name, out string? error)
    {
        Current?.Close();
        var peer = new ENetMultiplayerPeer();
        peer.SetBindIP(lan ? "*" : "127.0.0.1");
        var result = peer.CreateServer(port, MaxClients);
        if (result != Error.Ok)
        {
            error = UiText.F("Port {0} kann nicht geöffnet werden ({1}).", port, result);
            return null;
        }

        var session = new NetSession { IsHost = true, LocalName = name, Endpoint = $"{(lan ? "LAN" : "127.0.0.1")}:{port}" };
        session.Open(tree, peer);
        session.Joined = true;
        session.Names[session.PeerId] = name;
        error = null;
        GD.Print($"NET host on {(lan ? "all interfaces" : "127.0.0.1")}:{port}");
        return session;
    }

    /// <summary>Connects to a host. Loopback addresses keep the local socket on loopback too.</summary>
    public static NetSession? Join(SceneTree tree, string address, int port, string name, out string? error)
    {
        Current?.Close();
        var peer = new ENetMultiplayerPeer();
        var loopback = address is "127.0.0.1" or "localhost" or "::1";
        if (loopback)
            peer.SetBindIP("127.0.0.1");
        var result = peer.CreateClient(loopback ? "127.0.0.1" : address, port);
        if (result != Error.Ok)
        {
            error = UiText.F("Verbindung zu {0}:{1} nicht möglich ({2}).", address, port, result);
            return null;
        }

        var session = new NetSession { IsHost = false, LocalName = name, Endpoint = $"{address}:{port}" };
        session.Open(tree, peer);
        error = null;
        GD.Print($"NET joining {address}:{port}");
        return session;
    }

    private void Open(SceneTree tree, ENetMultiplayerPeer peer)
    {
        _peer = peer;
        _peer.TransferMode = MultiplayerPeer.TransferModeEnum.Reliable;
        _peer.TransferChannel = 0;
        _peer.PeerConnected += OnPeerConnected;
        _peer.PeerDisconnected += OnPeerDisconnected;
        PeerId = _peer.GetUniqueId();
        Name = "NetSession";
        ProcessMode = ProcessModeEnum.Always;
        ProcessPriority = -200; // before NetGame and the simulation view
        Current = this;
        tree.Root.CallDeferred(Node.MethodName.AddChild, this);
    }

    /// <summary>Leaves: disconnects and removes the session.</summary>
    public void Close(string? problem = null)
    {
        if (_closed)
            return;
        _closed = true;
        Problem ??= problem;
        try
        {
            _peer.Poll(); // flush what is queued (e.g. a last chat line)
            _peer.Close();
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException)
        {
        }

        if (Current == this)
            Current = null;
        if (IsInsideTree())
            QueueFree();
        Changed?.Invoke();
        GD.Print($"NET closed{(Problem != null ? $": {Problem}" : "")}");
    }

    public override void _ExitTree()
    {
        if (!_closed)
            Close();
    }

    // ------------------------------------------------------------------------------------------------ polling

    public override void _Process(double delta)
    {
        if (_closed)
            return;
        _peer.Poll();
        while (!_closed && _peer.GetAvailablePacketCount() > 0)
        {
            var from = _peer.GetPacketPeer();
            var packet = _peer.GetPacket();
            PacketsReceived++;
            if (NetProtocol.Decode(packet) is { } message)
                Handle(message, from);
            else
                GD.PushWarning($"NET: unreadable packet from {from} ({packet.Length} bytes)");
        }

        if (!_closed && !IsHost && _peer.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Disconnected)
            Close(Joined ? UiText.L("Die Verbindung zum Host ist abgebrochen.") : UiText.F("Keine Verbindung zu {0}.", Endpoint));
    }

    /// <summary>Round trip in ms: the client's to the host, the host's worst to any client (0 alone).</summary>
    public int RoundTripMs()
    {
        if (_closed)
            return 0;
        var ids = IsHost ? Names.Keys.Where(id => id != PeerId).ToList() : [1];
        var worst = 0;
        foreach (var id in ids)
        {
            if (_peer.GetPeer(id) is { } p)
                worst = Math.Max(worst, (int)p.GetStatistic(ENetPacketPeer.PeerStatistic.RoundTripTime));
        }

        return worst;
    }

    /// <summary>Sends to one peer (positive id), everyone (0) or everyone but one (negative id).</summary>
    private void Send(NetMessage message, int target)
    {
        if (_closed)
            return;
        _peer.SetTargetPeer(target);
        _peer.PutPacket(NetProtocol.Encode(message));
        PacketsSent++;
    }

    // ------------------------------------------------------------------------------------------------ messages

    private void OnPeerConnected(long id)
    {
        if (!IsHost && id == 1)
        {
            Send(new HelloMessage(LocalName, Persistence.SaveGame.CurrentBuild, NetProtocol.Version), 1);
            GD.Print("NET connected to the host");
        }
    }

    private void OnPeerDisconnected(long id)
    {
        var peer = (int)id;
        if (!IsHost)
        {
            if (peer == 1)
                Close(Joined ? UiText.L("Der Host hat das Spiel verlassen.") : UiText.F("Keine Verbindung zu {0}.", Endpoint));
            return;
        }

        var known = _welcomed.Remove(peer);
        var name = Names.GetValueOrDefault(peer, UiText.F("Spieler {0}", peer));
        Names.Remove(peer);
        if (!known)
            return;
        if (InGame)
        {
            _gameLeft.Enqueue(peer); // NetGame decides the cut-off turn and announces it
        }
        else
        {
            foreach (var slot in Owners.Where(o => o.Value == peer).Select(o => o.Key).ToList())
                Release(slot);
            BroadcastLobby();
            PostSystem(NetText.Pack(UiText.N("{0} hat die Lobby verlassen."), name));
        }

        Changed?.Invoke();
    }

    private void Handle(NetMessage message, int from)
    {
        switch (message)
        {
            case HelloMessage hello when IsHost:
                Welcome(hello, from);
                break;
            case RefuseMessage refuse when !IsHost:
                Close(refuse.Reason);
                break;
            case LobbyMessage lobby when !IsHost:
                if (SkirmishSettings.TryParse(lobby.Spec, out var settings))
                    Settings = settings;
                Owners = new Dictionary<int, int>(lobby.Owners);
                Names = lobby.Names.ToDictionary(n => n.Key, n => CleanName(n.Value));
                Joined = true;
                Changed?.Invoke();
                break;
            case PickSlotMessage pick when IsHost && !InGame:
                Pick(from, pick);
                break;
            case StartMessage start when !IsHost:
                Begin(start);
                break;
            case ChatMessage chat:
                // The host knows its peers' names; what a message says about its sender's is only taken where nothing else is known.
                chat = chat with { Name = CleanName(IsHost ? Names.GetValueOrDefault(from, chat.Name) : chat.Name) };
                if (IsHost)
                    Relay(chat, from);
                Chat?.Invoke(chat);
                if (InGame)
                    _gameInbox.Enqueue((chat, from));
                break;
            case BatchMessage or HashMessage when InGame:
                if (IsHost && !OwnsPlayer(from, message))
                    break; // a client only speaks for its own start position
                if (IsHost)
                    Send(message, -from);
                _gameInbox.Enqueue((message, from));
                break;
            case LeftMessage when InGame && !IsHost:
                _gameInbox.Enqueue((message, from));
                break;
        }
    }

    private bool OwnsPlayer(int peer, NetMessage message)
    {
        var player = message switch { BatchMessage b => b.Batch.Player, HashMessage h => h.Player, _ => -1 };
        return Started != null && Started.Owners.TryGetValue(player, out var owner) && owner == peer;
    }

    /// <summary>NetGame: the game messages received since the last call, in order.</summary>
    public IEnumerable<(NetMessage Message, int From)> TakeGameMessages()
    {
        while (_gameInbox.Count > 0)
            yield return _gameInbox.Dequeue();
    }

    /// <summary>Host, NetGame: peers that disconnected during the game.</summary>
    public IEnumerable<int> TakeLeftPeers()
    {
        while (_gameLeft.Count > 0)
            yield return _gameLeft.Dequeue();
    }

    /// <summary>In game: sends a game message (client: to the host, which relays it; host: to everyone).</summary>
    public void SendGame(NetMessage message) => Send(message, IsHost ? 0 : 1);

    /// <summary>
    /// A chat line from this peer (lobby: player -1). <paramref name="to"/>: the players it is for, a bit per slot
    /// (<see cref="ChatMessage.Everyone"/>: all); the host passes it on only to their peers.
    /// </summary>
    public void Say(string text, int player = -1, int to = ChatMessage.Everyone)
    {
        text = text.Trim();
        if (text.Length == 0)
            return;
        if (text.Length > 200)
            text = text[..200];
        var chat = new ChatMessage(player, LocalName, text, to);
        if (IsHost)
            Relay(chat, PeerId);
        else
            Send(chat, 1);
        Chat?.Invoke(chat);
    }

    /// <summary>
    /// Host: a chat line to everyone but its sender, or, for some players only, to the peers that play one of them (the
    /// others never receive it).
    /// </summary>
    private void Relay(ChatMessage chat, int from)
    {
        if (chat.To == ChatMessage.Everyone)
        {
            Send(chat, from == PeerId ? 0 : -from);
            return;
        }

        var owners = Started?.Owners ?? Owners;
        foreach (var peer in owners.Where(o => chat.IsFor(o.Key)).Select(o => o.Value).Where(p => p != from && p != PeerId).Distinct().Order())
            Send(chat, peer);
    }

    private void PostSystem(string text)
    {
        var chat = new ChatMessage(-1, "", text);
        if (IsHost)
            Send(chat, 0);
        Chat?.Invoke(chat);
    }

    // ------------------------------------------------------------------------------------------------ lobby (host)

    private void Welcome(HelloMessage hello, int peer)
    {
        string? refusal = null;
        if (hello.Version != NetProtocol.Version)
            refusal = UiText.N("Anderes Netzwerkprotokoll.");
        else if (hello.Build != Persistence.SaveGame.CurrentBuild)
            refusal = NetText.Pack(UiText.N("Andere Spielversion ({0}, Host: {1}). Alle Spieler benötigen dieselbe Version."), hello.Build,
                Persistence.SaveGame.CurrentBuild);
        else if (InGame)
            refusal = UiText.N("Das Spiel läuft schon.");
        else if (Settings == null || FreeSlot() is not { } slot)
            refusal = UiText.N("Kein freier Platz.");
        else
        {
            _welcomed.Add(peer);
            Names[peer] = CleanName(hello.Name) is { Length: > 0 } name ? name : UiText.F("Spieler {0}", Names.Count + 1);
            Take(peer, slot);
            BroadcastLobby();
            PostSystem(NetText.Pack(UiText.N("{0} ist beigetreten."), Names[peer]));
            Changed?.Invoke();
            return;
        }

        Send(new RefuseMessage(refusal), peer);
        GD.Print($"NET refused peer {peer}: {refusal}");
        _peer.Poll();
        _peer.DisconnectPeer(peer);
    }

    /// <summary>A start position for a new player: the first computer slot, else the first open one.</summary>
    private int? FreeSlot()
    {
        var slots = Settings!.Slots.Where(s => !Owners.ContainsKey(s.Player)).ToList();
        return (slots.FirstOrDefault(s => s.IsComputer) ?? slots.FirstOrDefault(s => !s.IsActive))?.Player;
    }

    private void Take(int peer, int slot)
    {
        foreach (var old in Owners.Where(o => o.Value == peer).Select(o => o.Key).ToList())
            Release(old);
        Owners[slot] = peer;
        UpdateSlot(slot, s => s with { Controller = SlotController.Human, Name = null });
    }

    /// <summary>A start position nobody plays any more becomes a computer player (Mittel).</summary>
    private void Release(int slot)
    {
        Owners.Remove(slot);
        UpdateSlot(slot, s => s with { Controller = SlotController.Computer, Difficulty = AiDifficulty.Normal });
    }

    private void UpdateSlot(int slot, Func<SkirmishSlot, SkirmishSlot> change)
    {
        if (Settings == null)
            return;
        Settings = Settings with { Slots = Settings.Slots.Select(s => s.Player == slot ? change(s) : s).ToList() };
    }

    private void Pick(int peer, PickSlotMessage pick)
    {
        if (Settings?.Slot(pick.Slot) == null)
            return;
        if (Owners.TryGetValue(pick.Slot, out var owner) && owner != peer)
            return; // taken
        if (!Owners.ContainsKey(pick.Slot))
            Take(peer, pick.Slot);
        UpdateSlot(pick.Slot, s => s with
        {
            Faction = Enum.TryParse<ParFaction>(pick.Faction, true, out var f) && f is ParFaction.ED or ParFaction.UCS or ParFaction.LC ? f : s.Faction,
            Color = pick.Color is >= 0 and < 16 ? pick.Color : s.Color,
            Team = pick.Team is >= 0 and <= SkirmishSettings.MaxTeams ? pick.Team : s.Team,
        });
        BroadcastLobby();
        Changed?.Invoke();
    }

    /// <summary>Client: asks the host for a start position (or changes faction, colour, team of its own; -1 keeps).</summary>
    public void RequestSlot(int slot, ParFaction? faction = null, int color = -1, int team = -1)
    {
        if (IsHost)
            Pick(PeerId, new PickSlotMessage(slot, faction?.ToString(), color, team));
        else
            Send(new PickSlotMessage(slot, faction?.ToString(), color, team), 1);
    }

    /// <summary>
    /// Host: sets the lobby's setup (map, credits, fog, computer slots, teams). Slots played by peers stay human; a human
    /// slot without a peer becomes a computer player; on another map everyone gets a new start position.
    /// </summary>
    public void SetSettings(SkirmishSettings settings)
    {
        if (!IsHost || InGame)
            return;
        var mapChanged = Settings == null || !string.Equals(Settings.LevelId, settings.LevelId, StringComparison.OrdinalIgnoreCase);
        var peers = Names.Keys.OrderBy(id => id).ToList();
        var owners = mapChanged ? new Dictionary<int, int>() : Owners.Where(o => settings.Slot(o.Key) != null).ToDictionary(o => o.Key, o => o.Value);
        var slots = settings.Slots.Select(s => owners.ContainsKey(s.Player)
            ? s with { Controller = SlotController.Human, Name = null }
            : s.IsHuman ? s with { Controller = SlotController.Computer, Difficulty = AiDifficulty.Normal } : s).ToList();
        Settings = settings with { Slots = slots };
        Owners = owners;
        // Peers without a start position (new map, or their slot was removed) take free ones, the host first.
        foreach (var peer in peers.Where(p => !Owners.ContainsValue(p)))
        {
            if (FreeSlot() is { } slot)
                Take(peer, slot);
        }

        BroadcastLobby();
        Changed?.Invoke();
    }

    private void BroadcastLobby()
    {
        if (!IsHost || Settings == null)
            return;
        Send(new LobbyMessage(Settings.Serialize(), Owners, Names), 0);
    }

    /// <summary>Null when the host can start, else a German reason.</summary>
    public string? CanStart()
    {
        if (!IsHost)
            return UiText.L("Der Host startet das Spiel.");
        if (Settings == null)
            return UiText.L("Keine Karte gewählt.");
        var active = Settings.ActiveSlots.ToList();
        if (Names.Keys.Any(peer => !Owners.ContainsValue(peer)))
            return UiText.L("Nicht jeder Spieler hat eine Startposition.");
        if (active.Count < 2)
            return UiText.L("Mindestens zwei Spieler werden benötigt.");
        if (active.All(s => s.Team != 0 && s.Team == active[0].Team))
            return UiText.L("Alle Spieler sind im selben Team.");
        return null;
    }

    /// <summary>Host: starts the game for everyone.</summary>
    public bool StartGame(int delay = 2)
    {
        if (CanStart() != null)
            return false;
        // The game seed travels in the setup (every peer loads the level with it). So does the length of day: a setup without
        // one (a custom --net-spec) would leave the clock unlocked and a guest's SetDayClockCommand would apply, so the
        // original's length goes in (and with it into the replay and the saves of the game).
        var spec = (Settings! with
        {
            Seed = Settings!.Seed != 0 ? Settings.Seed : SkirmishSettings.NewSeed(),
            DayLengthTicks = Settings.DayLengthTicks ?? Simulation.SimWorld.TicksPerDay,
        }).Serialize();
        var start = new StartMessage(spec, DefaultSeed, LockstepScheduler.DefaultTurnTicks, delay, new Dictionary<int, int>(Owners));
        Send(start, 0);
        _peer.RefuseNewConnections = true;
        Begin(start);
        return true;
    }

    private void Begin(StartMessage start)
    {
        if (!SkirmishSettings.TryParse(start.Spec, out var settings))
        {
            Close(UiText.L("Die Spieleinstellungen des Hosts sind unlesbar."));
            return;
        }

        Started = start;
        Owners = new Dictionary<int, int>(start.Owners);
        Settings = settings;
        var local = LocalSlot;
        GD.Print($"NET start {settings.LevelId} as player {local} ({string.Join(", ", start.Owners.Select(o => $"P{o.Key}=peer {o.Value}"))}), turn {start.TurnTicks} ticks, delay {start.Delay}");
        var launch = new GameLaunch(settings.LevelId, settings with { LocalPlayer = local }, local);
        Changed?.Invoke();
        (Launcher ?? (l => GameLaunch.Start(GetTree(), l)))(launch);
    }

    /// <summary>The human players of the running game (start positions with a peer).</summary>
    public IReadOnlyCollection<int> HumanPlayers => Started?.Owners.Keys.ToList() ?? [];

    /// <summary>Display name of the human playing <paramref name="player"/>.</summary>
    public string PlayerName(int player) =>
        Owners.TryGetValue(player, out var peer) && Names.TryGetValue(peer, out var name) ? name : UiText.F("Spieler {0}", player + 1);

    /// <summary>The peer that plays <paramref name="player"/>, or 0.</summary>
    public int PeerOf(int player) => Started?.Owners.GetValueOrDefault(player) ?? Owners.GetValueOrDefault(player);
}

/// <summary>
/// Texts that travel between peers (the host's refusals, system lines in the chat): German source text marked with
/// <see cref="UiText.N"/>, with the arguments of a format packed behind it, so every peer shows them in its own UI
/// language (<see cref="Show"/>). Texts made on this PC pass through <see cref="Show"/> unchanged.
/// </summary>
public static class NetText
{
    /// <summary>Unit separator between the format and its arguments.</summary>
    private const char Separator = '\u001F';

    public static string Pack(string germanFormat, params object[] args) =>
        string.Join(Separator, args.Select(a => Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture)?.Replace(Separator, ' '))
            .Prepend(germanFormat));

    /// <summary>A received text in the UI language.</summary>
    public static string Show(string text)
    {
        var parts = text.Split(Separator);
        return parts.Length == 1 ? UiText.L(text) : UiText.F(parts[0], parts[1..]);
    }
}
