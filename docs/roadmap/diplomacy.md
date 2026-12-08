# Diplomacy

Part of the [roadmap](../ROADMAP.md).

Alliances during a game, gifts to allies and chat targets (2026-10-22). What the original did, read from Earth2150.exe
(`dumpbin /disasm`; addresses below), its scripts and `language.lan`; tags as in [Two-world campaign](campaign.md#two-world-campaign):
**[V]** read from the code, **[H]** consistent evidence, **[M]** inferred, **[port]** the port's own decision.

- **Relations [V].** Each player keeps three 16-bit masks of the others: allies (player+0x3C), neutral (+0x42) and
  enemies (+0x44), next to its own bit (+0x30) and itself plus its allies (+0x3E). They are one-sided: how this player
  regards the others. The natives read them that way: `IsEnemy` (0x58E100) tests +0x44, `IsNeutral` (0x58E140) +0x42,
  `IsAlly` (0x58E0D0) the own-plus-allies mask; the unit natives `IsEnemy`/`IsNeutral`/`IsAlliance` (0x4C49C0, 0x4C4A40,
  0x4C4AC0) likewise. The setters 0x46FCE0 (ally), 0x46FD40 (neutral) and 0x46FDA0 (enemy) move a player between them.
- **Commands [V].** Diplomacy goes through game commands like orders (dispatcher 0x4C96E0): 0x11D enemy (0x46FE00),
  0x11E neutral (0x46FF00), 0x11F alliance offer (0x470000), 0x120 answer (0x470130), 0x121 give units (0x4CA660) and
  0x122 give credits (0x4CA760). The alliance window sends 0x11F, 0x11E or 0x11D for „Verbündeter“, „Neutral“ and „Feind“
  (0x518CE0-0x518D8B); the offer window sends 0x120 with „Annehmen“ (1) or „Ablehnen“ and Esc (0) (0x518E70).
- **Offer and consent [V].** An offer to a human sets a flag on both (+0x6C offers made, +0x6E offers received, with a
  queue of requesters at +0x70) and tells the target „Spieler %s möchte eine Allianz“. „Annehmen“ makes both allies
  (each gets the other in +0x3C); „Ablehnen“ tells the requester „Spieler %s lehnt Ihr Angebot ab“. An acceptance
  without the flags does nothing. The window's status per player (0x517740): „Warte“ while one's own offer is pending,
  otherwise „Verbündeter“, „Neutral“ or „Feind“.
- **Computer players [V].** An offer to a computer player (player kind +0x48 = 2 [M: read as "computer", as in the AI's
  enemy choice]) is answered at once (0x576EE0): yes when the requester is a computer player too, otherwise only while
  the AI's feature bit RejectAlliance (0x80000000 of `EnableAIFeatures`, tested in 0x580320) is off. The AI starts with
  every bit on and no shipped script (the computer players', the game types', the campaign's) clears that one, so the
  original's computer players reject every human offer. They make no offers themselves; the scripts' `SetAlly` (native
  471) is an offer too: it sends 0x11F.
- **Enemy and neutral, breaking [V].** Declaring a player an enemy or neutral changes only one's own view and withdraws
  one's own pending offer to it; if that player was an ally (in one's +0x3C), it takes the same relation towards one:
  the alliance ends for both (0x46FE58, 0x46FF58).
- **What relations do.** Allies share their vision: the own-plus-allies mask goes into the player's vision (0x46FD27 →
  0x46FBC0) [V]; neutral players are not in it [V]. The unit scripts look for enemies (`IsEnemy`, `FindClosestEnemy`),
  so neutral players leave each other alone [H].
- **Messages [V].** Both players hear of a change („Spieler %s ist jetzt ein Verbündeter / neutral / ein Feind“,
  0x48F790), only in a game with one world (skirmish, multiplayer), never in a campaign game with base and mission area,
  and not between two computer players.
- **Gifts [V].** Credits (0x4CA760): only to a player the giver regards as an ally, at most what it has; the giver's
  statistics count „Credits gesendet“ (+0x34) and spent (+0x10), the receiver's income category 2 (+0x08). The window
  steps through 500, 1000, 2000 and 5000 CR (table 0x7466C0, back to 500 when the next is more than the player has,
  0x5193F1) and stays open for more. Units (0x4CA660): the giver's vehicles among the selection (class 0x…C00101, so
  never buildings) to an ally; with the unit limit a military unit only when its value fits the receiver's credits left
  (0x4CA716); the unit changes hands in place (0x4A7E20 with the gift flag: given away +0x68, received +0x5C, not the
  score's +0x58). The HUD offers „CR senden“ on certain buildings (types 10 and 30 at +0xFC [M]) and „Einheit senden“ on
  the selection's command card, both only with an ally alive and in a single-world game (0x436930, 0x48D99F).
- **What the scripts allow [V].** `SetAllowGiveUnits` (1227, player+0x224) and `SetAllowGiveMoney` (1233, +0x228), both
  on by default (0x46BC79), are checked on the giver. Of the game types, Arena calls `SetAllowGiveUnits(0)` and
  MoneyMoneyMoney (`EarnMoney`) `SetAllowGiveMoney(0)` for every player in Initialize; the others allow both (the audit's
  "Arena and EarnMoney allow gifts, the others forbid them" was the wrong way round).
- **Allied victory [V].** The game types check victory in their timers with the relations of the moment: once someone
  was defeated and every pair of living players i < j has i.IsAlly(j) (with „Sieg mit Verbündeten“ on), all of them win;
  neutral is not allied. So alliances made or broken during the game change who wins together.
- **Chat targets [V].** „An alle“, „An Verbündete“, „An Neutrale“, then „An %s“ for each other human player still in
  (0x656B57: computer players and the defeated skipped); the readers are a player mask.
- **Keys [V].** „Allianzen zeigen“ F5 (DIK 0x3F) and „Verbündeten Credits geben“ F6 (DIK 0x40) in the default key table
  (rows 0x7423E8 and 0x7423FC of the table at 0x7422A8); the in-game menu has „Verbündete“ (`translateMenuGameAlliance`).

**In the port** (`src/Earth2150.Simulation/SimWorld.Diplomacy.cs`, `game/src/UI/DiplomacyPanel.cs`, `game/src/Net`):

- **Simulation.** Commands `RequestAllianceCommand`, `AnswerAllianceCommand`, `DeclareRelationCommand` (enemy or neutral;
  "ally" declared is an offer), `GiveMoneyCommand` and `GiveUnitsCommand` with the rules above. The relations are where the
  mission scripts' `SetEnemy`/`SetNeutral`/`SetAlly` put them (`ScriptingState`, one-sided), so combat (`AreHostile`),
  vision (`SharesVision`, rebuilt at once after a change) and the scripts' `IsAlly` follow at once; pending offers are
  world state, and a computer player's answer is decided in the step from its feature bits. Everything is a command, so
  the lockstep, saves and replays carry it; events `AllianceRequested`, `AllianceRejected`, `RelationChanged`,
  `MoneyGiven`, `UnitsGiven` drive the presentation. The state hash includes the relations, the offers and a running log
  of the diplomacy actions from the first one on (games without diplomacy keep their hashes); world snapshots carry
  them (`WorldSnapshot.Diplomacy`). Gifted units keep their id, health, ammunition and experience and drop their orders
  and order lists.
- **Start.** The skirmish setup's and the lobby's teams are the starting alliances, as before; they can change from then
  on. Computer players still fight each other by default (the user's decision; the original's ai2NeutralAI neutrality
  and its enemy choice among humans are not ported).
- **Victory without a game type** [port, following the game types]: the remaining players win together when they are all
  allies (each pair in the lower slot's eyes); before, being merely not hostile was enough, so two neutral players
  would have won together.
- **The alliance window** (`DiplomacyPanel`, key Strg+F5, the pause menu's „Verbündete“): one row per other player still
  in, with colour, name, race, the original's status, how that player regards the local one when it differs, and
  „Verbündeter“ / „Neutral“ / „Feind“ (tooltips say what each does; for a computer player that it answers at once). An
  offer received shows „Annehmen“ / „Ablehnen“ on its row and, while the window is closed, a card under the toasts
  („Nachricht von …: Möchtest Du Dich mit mir verbünden?“ from the install). Allies get an amount (any, or the original's
  500 / 1000 / 2000 / 5000), „CR senden“ and „Einheit senden (n)“ for the selected vehicles; a game type's prohibition
  greys them out with a note. Strg+F6 (the original's F6) opens the window at the first ally's amount. Changes that
  concern the local player become toasts and entries of the message history with the install's texts. In a campaign game
  or with a mission script the window only shows the statuses (the original offers alliances and gifts in single-world
  games only), and while a replay plays nothing can be ordered. Keys [port]: F5 and F6 are quick save and „Nachladen“
  here, so Strg on the same keys.
- **Differences [port].** No „CR senden“ / „Einheit senden“ buttons on buildings and the command card (the window and its
  keys do it; the command card is another work area); any amount instead of only the four steps; offers crossing each
  other are both cleared when one is accepted (the original keeps the other, which would show „Warte“ for an ally); a
  stale answer says nothing; the scripts' `SetAlly` stays mutual and immediate (the campaign fix in
  [ECO.md](../formats/ECO.md), though the original's native is an offer); the original's computer player that has lost its
  enemy and declares war on a human, ally or not (0x57EA63), is not ported.
- **Tests:** 17 in `DiplomacyTests` (offer and consent, rejection, ignored answers and orders, one-sided enemy and
  neutral and breaking for both, withdrawn and crossing offers, computer players rejecting humans and accepting without
  RejectAlliance or from computers, holding fire and vision for allies and neutral players, allied victory by the
  alliances of the moment, credits to allies within the giver's money with the statistics, vehicles in place and never
  buildings, the scripts' prohibitions on the giver, the receiver's unit limit, the codec round trip and determinism, the
  hash without diplomacy, snapshots, chat readers), 1 in `GameTypeTests` (Arena forbids units, MoneyMoneyMoney credits,
  Harvest and Kill and Uncle Sam allow both, with the original scripts), 1 in `KeyBindingTests` (Strg+F5 / Strg+F6
  without clashes). Results on 2026-10-22: QA `diplomacy` 19 of 19 on Summer Bay; the network self-test (3 minutes, 8×)
  passed with an alliance, credits and a vehicle each way, a line to the allies and the neutral turn, 180 of 180 hash
  checks and the same final hash on both peers, and the host's save loads alone with all 17 checkpoints matched;
  `--replay-selftest=600` on Summer Bay with an allied computer player (its scripted player now also sends that ally
  credits and offers a computer opponent an alliance: 35 gifts and one offer recorded) passes (load 60 of 60
  checkpoints, replay 63); smoke 109 of 109.
