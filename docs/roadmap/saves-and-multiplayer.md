# Saves, replays and multiplayer

Part of the [roadmap](../ROADMAP.md).

## Status

- Save games and replays, built on the deterministic simulation (`src/Earth2150.Simulation/Replay`, `game/src/Persistence`):
  - a save is the launch plus the log of the human player's commands with their ticks, and a `StateHash` checkpoint every 10 s of game time. Mission scripts and computer players are not recorded: they run on the same tick hooks when the game is replayed and issue the same commands again. Commands issued while a tick runs (`SimulationView.InTick`) come from them; commands issued between ticks are the player's. The mission's end-mission button is recorded as a marker;
  - the launch holds the level, the skirmish setup, the local player, the computer players' level and, for campaign missions, the campaign state from before the mission. The mission's carry-over is rebuilt from that state on load;
  - loading starts the level again and fast-forwards it behind a loading screen. Each tick feeds the recorded inputs, checks the checkpoint and steps the world, and runs only the simulation side of the tick hooks: scripts, computer players, and the terrain and tunnel presenters. Effects, voices and HUD feedback are skipped, and so are mission videos. A mismatch is reported with its tick, for example when a save from another build is loaded. Recording then continues from the loaded log;
  - load speed on Summer Bay with three computer players is about 2.5 game minutes per second (10 minutes in 4 s, about 75 % of it in `SimWorld.Step`, mostly path planning); `--load-profile` prints the phases;
  - replays play the same file from the start at 1×, 2×, 4× or 8×, with pause. Live input is dropped and the command HUD is hidden, but the camera and selection stay free. The view can switch between each player's fog of war and the whole map;
  - UI: "Spiel speichern" and "Spiel laden" in the pause menu, F5 to quick-save and F9 to quick-load, and "Spiel laden" and "Wiederholungen" pages in the main menu (name, map, faction, game time, date; load, watch, delete). Every game's replay is written when it ends (victory, defeat, mission end) or is left after at least a minute; the newest 30 are kept;
  - files: `user://saves/*.e2save` and `user://replays/*.e2replay`, one JSON object each (`format`, `version`, `kind`, `build`, `launch`, `startHash`, `log`: entries `{"t":tick,"c":{"type":"MoveCommand",...}}` and checkpoints). Commands are serialised generically from their record constructors, so new commands need no codec changes. `--save-dir=DIR` redirects the files and stays writable under `--no-save`;
  - tests: 6 replay tests in the simulation tests (codec round trip for every command type, a tick-for-tick replay with an unrecorded computer player, load-and-continue, a changed input caught at the next checkpoint, live input blocked while watching). `--replay-selftest[=SECONDS]` plays a level fast with scripted input, saves, loads through the real path, plays on, saves again and watches that as a replay. It passes on Summer Bay with computer players (10 minutes, 60 checkpoints), on mission `!111` with its script, and inside a campaign mission started from the campaign page. A fresh process loading the same save matches too;
  - saves only replay on the build that wrote them: a simulation change makes old saves diverge, and the checkpoints report it. A full state snapshot would remove that limit and make loading instant.
- Multiplayer prototype: deterministic lockstep over the network (`src/Earth2150.Simulation/Net`, `game/src/Net`):
  - every peer runs the same simulation; only the human players' commands travel. Time is cut into turns of 2 ticks (100 ms). A command the local player gives (HUD, selection, hotkeys) is caught at the world's command gate and goes into the batch of a turn `delay` turns ahead; every peer sends one batch per turn, empty ones included, so a turn is complete once every playing peer's batch is known (`LockstepScheduler`). The simulation view only steps ticks of complete turns (`SimulationView.StopAtTick`), and at a turn's first tick its commands are issued in a canonical order: player id, then each batch's own order. Computer players and mission scripts are not sent: they run on every peer from the same tick hooks;
  - input delay adapts to the measured round trip: `ceil((RTT + 30 ms) / turn)`, 1-8 turns, changing by one turn per second at most (each peer keeps its stream of batches contiguous, so no agreement is needed). On loopback or LAN that is 1 turn: orders take effect 100-200 ms after the click;
  - a peer that is missing a batch stalls and shows "Warte auf <Name> … (n s)"; a faster peer runs at most `delay + 1` turns ahead, and a peer that fell more than 3 turns behind the others (a hitch, a slower level load) runs at 1.5× until it has caught up. The log gets a `NET sync` line every game minute;
  - every second each peer sends its `StateHash`; `HashLedger` compares them per tick and reports a mismatch with the tick, every player's hash and the deviating player (log line `NET DESYNC`, red banner in game);
  - protocol (`NetProtocol`): one UTF-8 JSON object per packet over Godot's `ENetMultiplayerPeer` used as a raw packet peer (one reliable, ordered channel): `hello` (name, build, protocol version), `refuse`, `lobby` (skirmish setup text, start position → peer, names), `pick` (take a start position, faction, colour, team), `start` (setup, seed, turn length, delay, owners), `batch` (player, turn, commands through `CommandCodec`, the save-game format), `hash`, `chat`, `left`. Star topology: clients talk to the host, which checks that a client only sends its own player's batches and relays them to the others. Peers must run the same build (the assembly ids of `SaveGame.CurrentBuild`); others are refused at join;
  - menu "Multiplayer" (`Net/LobbyPage`): name, host on a port (default 2150; bound to 127.0.0.1 unless "Im LAN spielen" is ticked, because binding all interfaces may make Windows ask for a firewall exception) or join "IP:Port". The lobby is the skirmish slot table: every human takes a start position ("Platz") and sets their own faction, colour and team; the host also sets the map, credits, fog of war and the computer and open slots and starts the game. The start message carries the setup and seed, and each peer launches it as its own start position. Lobby chat;
  - in game: Enter opens the chat (the camera holds while typing); the pause menu does not pause a network game (the others play on; there is no collective pause) and offers neither loading nor restarting; F9 is off. Leaving the game (pause menu, quitting) disconnects;
  - chat targets (2026-10-22, the original's order [V], see [Diplomacy](diplomacy.md#diplomacy)): Tab (Shift+Tab back) in the chat line steps through „An alle“, „An Verbündete“, „An Neutrale“ and „An %s“ for each other human still in, skipping a target nobody would read; the labels are the install's `translateChatTo*`. A line carries its readers as a player mask (`ChatMessage.To`, `"to"` in the packet, left out for „An alle“ so such lines travel as before); the host passes it on only to the peers that play one of them, so the others never receive it. Received lines show their readers („Anna → Sie, Ben: …“). Alliances and gifts are commands like any other, so the lockstep carries them;
  - a player who leaves: the host announces the turn after the last batch it received from them, everyone stops waiting for them from that turn, and their units stay passive (no computer player takes over, so the recording stays exact). If the host leaves, the game ends for everyone (no host migration);
  - saves and replays keep working: every human's commands are recorded at the tick they run (`NetGame.Feeding` counts as live input for the recorder), so both peers write identical logs, and a network game's save or replay loads and plays alone (the other humans' units stand still after the save point);
  - tests: 8 lockstep tests in the simulation tests (canonical order, delay and empty batches, delay changes, missing-batch stall, a leaving player, hash ledger, every message's round trip, and two simulated peers with random latency and uneven frame rates staying in sync with a computer player). `--net-selftest=host|join` is a headless two-process test on loopback (see Running): the host opens a lobby (Summer Bay: host ED, guest UCS, computer players LC Mittel and ED Leicht), the guest joins, the host starts, and both play `--net-minutes` at `--net-speed` with a scripted player on each side (random orders from a per-process seed, so only the network keeps the peers equal) and hash checks every second, then compare the hash of the end tick, print `NET SELFTEST PASS|FAIL` and save the game; `--net-leave-at=TICK` makes a peer leave mid-game, `--net-desync-at=TICK` changes a peer's world behind the lockstep's back, `--net-players=N` waits for N humans. Results on 2026-10-16 (Summer Bay, 8×, about 42 s real time per 5 game minutes):
    - three 5-minute runs passed with identical final hashes on both peers (`728c2e6a6971f764`, `53ed4595f6968188`, `e2e4a55b3bbd74d2`; the hashes differ between runs because the scripted orders are random), each with 300 of 300 hash checks matched and 192-196 human commands executed; both peers' saves are identical and load alone in a third process with all 29 checkpoints matched;
    - three humans (host plus two guests, everything relayed by the host) for 3 minutes: final hash `46786254aaf19b18` on all three, 180 hash checks;
    - the guest leaving at tick 1200: the host is told their batches end at turn 605, plays on alone to the end and its save loads with all 17 checkpoints matched;
    - an injected desync at tick 405 is reported by both peers at the next exchange (tick 420) with both hashes and the deviating player;
    - the menu flow (`--menu-demo=lobby` with `--net-autostart=2`, and `--menu-demo=lobby-join` in a second hidden window) goes from the lobby into the game on both sides;
    - with diplomacy (2026-10-22, 3 game minutes at 8×): the host offers the guest an alliance at tick 400 (and a computer player one, which turns it down), the guest accepts, both send each other 750 credits and a vehicle and a line „An Verbündete“, and the host turns neutral at three quarters (the alliance ends for both); 180 of 180 hash checks matched and both peers ended on the same hash. The self-test now fails when a long enough game did not get through the gifts;
  - not yet: tests between two machines on a real LAN, rejoining, joining a running game, host migration, NAT traversal, a collective pause, a computer player taking over for a player who left, loading a saved network game as a network game, and resynchronising after a desync (it is only detected).

## The original's saves and network games

From a contributor's IDA notes (2026-10-24), checked against the code of `Earth2150.exe` 2.9 (reference only; V = read
in the code, H = consistent evidence, M = inferred).

### Saves

- **A save is the whole state [V].** `Game.SaveGame <file> <name>` (0x462DA0) and every other save path end in 0x4655D0.
  It writes the game mode (0x745420; 2 is a network game) and the campaign state (0x5712C0: the campaign script's
  memory, its eight timer periods, `AI.StartMission`, `AI.AvailableWorlds` and `AI.Level`). Then come the object graphs
  of the four worlds (0x767AAC), the current world and the 16 players (0x767A6C), all through one generic object writer
  (0x6EF0B0), followed by the tick counter (0x767A50) and the interface (0x64E960). Loading (0x464DA0) reads the objects
  back and replays nothing, so a save loads at once. A save from another version is refused
  (`translateSaveLoadErrorVersionMessage`, 0x522E10), one with missing files too (`…ErrorMissingFileMessage`), and
  loading one whose level has changed asks first (`translateSaveLoadWarningLandChanged`, 0x5231E0).
- **The file [V for the header, H for the rest].** The file opens with a header chunk, written by 0x6F5D30 and checked
  by 0x6F8570. Its first word has 0x0D0A1FF in the low 24 bits; bits 24-29 say what follows (bit 27 a name, 28 a u32, 29
  a 16-byte GUID). A save writes its name, the u32 0x11005347 (the bytes "GS", 0x00, 0x11) and a fresh `CoCreateGuid`
  there, and starts a new compressed block after it. The contributor's sample saves are zlib streams of two members,
  the header and the rest. Near the start of the rest they hold the save time, the level names with a GUID each and the
  briefing text.
- **Slots [V].** A save file is named by its number (`%d` of the base name, 0x467620; the folder and pattern come from
  string 0x1B02 of the resources). The numbers in use:
  - a new save: the highest number in use + 1 (0x522BB0);
  - the autosave: one file, number 99999, overwritten every time (0x464B20);
  - the restart point: 999999 (0x465870, loaded by 0x465910);
  - a mission's end save: 40000 + the mission (0x465980).

  Every save n also copies the current restart point to 100000 + n, and loading save n copies it back (0x4655D0,
  0x464DA0). So „Neustart“ after loading restarts the mission the save was made in.
- **Network games cannot be saved [V].** While a session runs (bit 0x4 of 0xA3EA10, the flag that also sends a pause
  to the network, 0x486110), the commands that open the save and load dialogs and the quick save do nothing (0x483E00,
  commands 135-137). The autosave skips mode 2 and mode 3 (0x464B20). The loader would restore a saved mode 2
  (0x464DA0), but nothing found writes one [M].
- The port: a save is the launch plus the command log (see Status), so loading replays and needs the same build. It
  can save and replay a network game alone, which the original could not do at all. Continuing one as a network game
  (#29) has no model in the original. The autosave keeps three files instead of one [port].

### Network games

- **DirectPlay, not raw sockets [V].** Game sessions run on DirectPlay 4: `CoCreateInstance` of CLSID_DirectPlay with
  IID_IDirectPlay4A (0x640F60, 0x6440E0, 0x67D8A0). The connection list holds DirectPlay's service providers
  (`EnumConnections`, 0x67D8A0), and the modem and serial dialogs have their texts (`translateReceiveCall`,
  `translateListenForConnection`). One more entry, `translateBattleNet`, is added when ws2_32.dll loads (0x67F760,
  behind a registry switch that defaults to 1). So LAN and internet play by address went through DirectPlay's
  providers (TCP/IP, IPX, modem, serial on the systems of the time) [H for the provider names].
- **Game list and passwords [V].** Joining enumerates the sessions of the game's application GUID, which comes from
  Earth2150.exe (H: so only the same version sees them). The enumeration includes password-protected sessions
  (`EnumSessions` flags 0xD1, 0x6440E0), and joining or creating opens one (`Open`, 0x640F60; the session description
  with its password at 0xA3CDB8). A wrong password gives `translateMultiplayerWrongPassword`. The lobby also names
  `translateMultiplayerSlotClosed`, `…MissingFiles` (0x647C00, a guest lacking the map's files [H]; no map transfer was
  looked for), `…NoPlayers` and `…StartSession`.
- **The online service [V for the client, H for its use].** The `translateBattleNet*` / `translateBN*` texts belong to
  TopWare's server. The game reaches it with a WinSock TCP client (0x67BFC0, 0x681360): non-blocking, `host:port` with
  default port 17171, names resolved with `WSAAsyncGetHostByName`. The service had channels, whispers, games with
  passwords, weekly and monthly ladders and statistics, driven by text commands (`/join`, `/msg`, `/plays`, `/ladder`,
  `/whois`, …). Its servers are gone.
- **Waiting, leaving, host [V].** A missing player is waited for with `translateWaitingForPlayer_s_i` counting down
  from 45 s, the start of a game for up to 180 s (`translateWaitingForInitialisation_i`; the timeouts are set in
  0x67D410 and shown by 0x68E3C0). In one session state the same line shows `translateHostMigration`, so the original
  could pass the host's role on [H]. `translateNetworkPlayerXHasLeft` reports a player who left.
- **Pause [V].** In a network game, pausing (0x486110) sends a network command (order 154) and counts per player: the
  sixth attempt shows `translateNetMessagePauseLimitExeeded` instead, so each player may pause five times a game. The
  player who paused lifts the pause; in some session states other peers can too (H: probably the host). Speed changes:
  see [Interface](interface.md#status) ("network games").
- The port: Godot's ENet (UDP) on port 2150, star topology, joined by address; no game list, password, online
  service, host migration, timeout, shared pause or shared speed yet (#26, #27, #28). Its „Warte auf …“ counts the
  seconds up and waits without a limit (`Net/NetGame.cs`).
