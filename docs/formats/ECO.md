# ECO: compiled EarthC scripts (`Scripts\**\*.eco`)

EFTBP drives unit behaviour, campaigns, missions, multiplayer/skirmish game types and the *configuration* of the
computer players through scripts written in **EarthC**, a small C-like language. TopWare's `EarthC.exe` compiles them
to `.eco` files. **An `.eco` is not bytecode.** It is a relocatable blob of native 32-bit x86 machine code, plus
tables for strings, relocations, native-function imports and entry points. The game loads it, patches the relocations
and `call`s into it directly.

Tool: [`tools/re/eco_disasm.py`](../../tools/re/eco_disasm.py) is a self-contained parser, x86-subset decoder,
verifier and pseudo-C lifter (no dependencies, run with `python -I`):

```
python -I tools/re/eco_disasm.py --wd <WDFiles>/Update001.wd --name "units\Tank.eco"            # annotated asm
python -I tools/re/eco_disasm.py --wd <WDFiles>/Update001.wd --name "units\Tank.eco" --pseudo   # lifted pseudo-C
python -I tools/re/eco_disasm.py --wd-dir <WDFiles> --verify      # decode all 279 scripts and check invariants
python -I tools/re/eco_disasm.py --natives                        # native function table (id, arity, signature)
```

Confidence tags: **[V]** verified on every shipped script (tool `--verify` or exhaustive comparison); **[H]** high
(consistent everywhere it was observed, or read directly from the game's loader code); **[M]** medium (inferred and
plausible, not proven); **[?]** unknown.

## Key findings

1. **Native code, tiny instruction set [V].** All 279 `.eco` files (136 in `Scripts.wd`, 143 in `Update001.wd`; 3,729
   functions, 676 KB of code) use only **64 distinct x86 instruction forms**. The compiler is a naive single-pass
   accumulator compiler: `eax` is the accumulator, `push eax` builds call arguments, and every call is `stdcall`.
2. **The engine API is a flat table of native functions addressed by a global id (0–1239) [V].** 365 distinct ids are
   used by the shipped scripts. All of them are named, with their arity and calling form (static or method). With
   that table, the stack balances exactly in all 3,729 functions. Another 119 documented functions have inferred
   ids (118 of them are used by no script). See [Native API](#native-api).
3. **The original EarthC sources of every live script are public [V].** TopWare's EarthC SDK (2000, for game
   version 2.8.7) shipped the sources of all scripts plus an API reference. The community mirrors them in
   [InsideEarth2150/Documentation](https://github.com/InsideEarth2150/Documentation/tree/v1.1/Escape%20from%20the%20Blue%20Planet/EARTH-C)
   (browsable at
   [insideearth2150.github.io](https://insideearth2150.github.io/Documentation/Escape%20from%20the%20Blue%20Planet/EARTH-C/)).
   They match the **Update001 (2.8.7)** binaries: in 126 of 138 pairs the native-call sequence is identical. The
   other 12 differ only in constructs the alignment parser did not model (bare `CallStopMoving;` calls, `punit`
   methods that were still unnamed). The 1.0 `Scripts.wd` builds differ (older versions).
4. **The computer-player AI is not scripted [H].** The `player` scripts (`aiplayers\*.eco`, about 2 KB each) only
   configure the built-in C++ AI: feature bits (such as `aiRush`), platoon counts and sizes, attack frequency,
   money top-ups. Base building, research, production and attack planning all live in `Earth2150.exe`. The remake
   has to write that AI natively whichever script strategy it picks; it runs the configuration scripts with the
   interpreter (campaign missions load `Single\single*`, skirmish uses `Easy`, `medium`, `hard`; see
   [Computer-player scripts](#computer-player-scripts-aiplayerseco)).
5. **The scripts do contain unit behaviour, campaign flow and mission logic [V].** That covers 15 unit scripts plus 10
   `AI` variants, about 100 mission/game-type scripts and 8 campaign scripts. The low-level mechanics they call are
   natives: pathfinding (`CallMoveToPoint`), target search (`FindTarget`), weapons (`CannonFireToTarget`),
   harvesting and building.
6. **Recommendation:** run the original `.eco` files with a small **C# interpreter for the x86 subset**, behind a clean
   C# native-API layer. Use the public sources and the lifter for documentation and debugging only. See
   [Recommendation](#recommendation-for-the-remake). **Implemented** in `src/Earth2150.Scripting`: all 279 scripts
   run fault-free against a stub host ([Implementation](#implementation)).

## Where scripts live

| Archive | `.eco` count | Notes |
|---|---:|---|
| `Scripts.wd` | 136 | game 1.0 builds |
| `Update001.wd` | 143 | 2.8.7 builds. Replaces all 136 and adds `aiplayers\Expert`, `units\CivilLightsOff`, `units\TankLightsOff`, `gametypes\DestroyEnemyStructures` and `gametypes\single\*` |
| `Update002..008.wd` | 0 | n/a |

The WD entry carries the script **class** as the resource type (`rtype`) and the script **name** as the translate id
(`tid`, e.g. `translateScriptNameTank`, which is the `"…"` string in the source header). **The `.eco` itself stores
neither.** Without the WD metadata, the class can only be guessed from the table sizes (`Eco.guess_class`).

| rtype | class | files (2.8.7) | location |
|---:|---|---|---|
| 2 | `tank` | 6 | `units\Tank`, `TankHoldPos`, `TankLightsOff`, `SimpleTank`, `AdvancedTank`, `units\Ai\Tank` |
| 3 | `sapper` | 2 | `units\Sapper`, `units\Ai\Sapper` |
| 4 | `harvester` | 2 | … |
| 5 | `carrier` | 2 | |
| 6 | `repairer` | 2 | |
| 7 | `supplier` | 2 | |
| 8 | `builder` | 2 | |
| 9 | `aircraft` | 2 | `Helicopter` |
| 10 | `civil` | 3 | |
| 11 | `platoon` | 2 | |
| 12 | `campaign` | 8 | `campaigns\{Ed,Lc,Ucs}\Campaign*.eco`, `Tutorial*.eco` |
| 13 | `player` (AI configuration) | 7 | `aiplayers\*.eco` |
| 14 | `mission` | 103 | campaign missions, base scripts (`baseEDscript`…) and **multiplayer/skirmish game types** (`gametypes\*.eco`) |
| 16 | `transporter` | 0 | type exists in the engine and WD types, but EFTBP ships no transporter script |

`units\*.eco` drive human-player units and `units\Ai\*.eco` drive computer-player units. The player picks a unit's
script with the *change script* button (`SpecialChangeUnitsScript`). `campaigns\Ed\Missions\Mission113/114.eco` are
stale copies that no campaign references. `gametypes\single\X.eco` are byte-identical to `gametypes\X.eco`. Every
live script has a matching `.ec` source in the SDK.

## File layout [V]

Little-endian, no alignment or padding. All 279 files parse with no trailing bytes. The game's loader (see
[Engine side](#engine-side-earth2150exe)) reads the fields in exactly this order.

| # | Field | Type | Meaning |
|---|---|---|---|
| 1 | magic | `char[4]` | `"ECO\0"` |
| 2 | version | u32 | always `1`. The loader rejects anything else. |
| 3 | dataSize | u32 | bytes of per-instance **data block** (globals), including the two system slots (`>= 8`) |
| 4 | roSize | u32 | size of the read-only data (`rodata`) |
| 5 | rodata | `u8[roSize]` | string literals and command-button descriptors |
| 6 | nStrRel | u32 | |
| 7 | strRelocs | `u32[nStrRel]` | code offsets of `imm32` operands that hold a **rodata offset**. The loader adds the rodata base address. |
| 8 | nImports | u32 | |
| 9 | imports | `{u32 site; u32 nativeId}[nImports]` | `site` = code offset of the `rel32` operand of a `call` (byte after `E8`) |
| 10 | nStates | u32 | |
| 11 | states | `u32[nStates]` | code offset of each state function. **Index = state number.** State 0 is the initial state. |
| 12 | nCommands | u32 | fixed per class: 125 unit/platoon, 10 mission, 3 campaign/player |
| 13 | commands | `{u32 code; u32 descriptor; u32 0; u32 0; u32 0}[nCommands]` | `code = 0`: slot not implemented. `descriptor` = rodata offset of the button descriptor, `0` if none. The last 3 dwords are always 0 (runtime fields?). |
| 14 | nEvents | u32 | fixed per class: 9 unit, 0 platoon/player, 22 mission, 19 campaign |
| 15 | events | `u32[nEvents]` | code offset or 0 |
| 16 | codeSize | u32 | |
| 17 | code | `u8[codeSize]` | x86-32 machine code. All `call rel32` to natives hold 0 and are patched by the loader. |

Internal calls and jumps are pre-resolved `rel32` (position independent). **No absolute addresses exist in the code**
apart from the string relocations, and those are rodata offsets until the loader patches them. All string relocations
sit on `mov eax, imm32`, and all import sites sit on `call rel32` [V].

### rodata

* String literals are plain NUL-terminated cp1252 strings, referenced by offset (`mov eax, <roOff>` + string reloc).
  They are almost always `translate*` keys. Some scripts use raw text (`"Find"`, `"F2W"`) [V].
* **Command-button descriptor** [V on all unit scripts]:

  | Offset | Field |
  |---|---|
  | +0 | `nEnumItems` (0 = plain button) |
  | +4 | `enumMemberOffset`: data-block offset of the `enum` member that drives a multi-state button (e.g. lights AUTO/ON/OFF) |
  | +8 | `priority` (button order 0–255; default **128**) |
  | +12 | `flags`: bit 0 = `hotkey`, bit 1 = `hidden` |
  | +16 | `descriptionRef` (0 = none) |
  | +20 | `buttonRef[nEnumItems ? nEnumItems + 1 : 1]`: plain = one label; enum = one label per item, then the `multi:` label |

  A `*Ref` is a rodata offset that points at **a 4-byte header (always 0 in files) followed by the string** [H].
  The engine probably turns these into its own string objects. Example from Sapper slot 44 `SetLights`:
  `n=3, member=0x24, prio=204, flags=hotkey, desc="translateCommandStateLightsModeDescription",
  buttons=[…AUTO, …ON, …OFF, …Mode]`.

## Entry-point tables

**States [V].** States are numbered in **declaration order** (`state X;` forward declarations count). Undeclared states
defined later get the next numbers. State 0 runs first.

**Command slots [V for used slots].** The slot numbers are fixed per base class. Slots 0 and 1 are always
compiler-generated:

| Slot | Content |
|---|---|
| 0 | `__release_refs`: calls the type's `Release` helper on every object-reference member (and preserves `eax`) |
| 1 | `__serialize`: calls the type's `Serialize` helper with the **address** of every member, `state` and the loop budget included (savegames) |
| 2 | unit/platoon/campaign/player: unknown, unused by every script. Mission: `Initialize`. |

| Class | Slots |
|---|---|
| unit types + platoon (125) | 3 `Initialize`, 4 `Uninitialize`, then the commandobject commands in doc order: 5 `Stop`, 6 `Land`, 7 `Move`, 8 `Attack`, 9 `AttackOnPoint`, 10 `Escort`, 11 `HoldPosition`, 12 `Patrol`, 13 `SetHarvestPoint`, 14 `Repair`, 15 `Convert`, 16 `Repaint`, 17 `Upgrade`, 18–20 `SetUpgradeWeapons/Chasis/Shield`, 21 `SetRepaintSideColor`, 22 `SetContainerSource`, 23 `GetSingleContainer`, 24 `SetContainerDestination`, 25 `Enter`, 26 `SendSupplyRequest`, 27 `FlyForSupply`, 28 `BuildBuilding`, 29 `BuildTrench`, 30 `BuildFlatTerrain`, 31 `BuildWall`, **32 undocumented/unused**, 33 `BuildWideBridge`, 34 `BuildNarrowBridge`, 35 `BuildWideTunnel`, 36 `BuildNarrowTunnel`, 37–40 `MineTerrainClose/Medium/Far/Line`, 41 `SetTransporterSupplyCenter`, 42 `MoveToSupplyCenterForLoading`, 43 `KeepFormation`, 44 `SetLights`, 45 `SetAttackMode`, 46 `SetMovementMode`, 47 `DisposePlatoon`, 48 `AddUnitToPlatoon`, 49 `RemoveUnitFromPlatoon`, 50 `RotateLeft`, 51 `RotateRigth` (sic, the compiler's spelling), 52–61 `UserNoParam0-9`, 62–71 `UserOneParam0-9`, 72–81 `UserObject0-9`, 82–91 `UserPoint0-9`, 92–101 `UserLine0-9`, 102–111 `UserDoubleLine0-9`, 112–121 `UserArea0-9`, 122 `SpecialNextAngle`, 123 `SpecialSetRepaintSideColorDialog`, 124 `SpecialChangeUnitsScript` |
| mission (10) | 2 `Initialize`, 3 `Uninitialize`, 4–9 `Combo1`–`Combo6` (game-type setup combo boxes) |
| campaign, player (3) | only 0–2 (no user commands) |

**Event slots [V for used slots, doc order otherwise].**

| Class | Events (index = slot) |
|---|---|
| unit types (9) | 0 `OnHit()`, 1 `OnCannonLowAmmo(n)`, 2 `OnCannonNoAmmo(n)`, 3 `OnCannonFoundTarget(n, unit)`, 4 `OnCannonEndFire(n, status)`, 5 `OnFreezeForSupplyOrRepair(ticks)`, 6 `OnTransportedToNewWorld()`, 7 `OnConvertedToNewPlayer()`, 8 `OnKilledSupplyCenterBuilding()` |
| mission (22) | 0–7 `Timer0`–`Timer7`, 8 `RemoveResources`, 9 `RemoveUnits`, 10 `Artefact(num, player)`, 11 `UnitDestroyed(unit)`, 12 `BuildingDestroyed(unit)`, 13 `EndMission()`, 14–21 `CustomEvent0`–`7(p1..p4)` |
| campaign (19) | 0 `StartMission(n)`, 1 `EndMission(n, result)`, 2 `EnableNextMission(n, next, enable)`, 3–10 `Timer0`–`7`, 11–18 `CustomEvent0`–`7` |
| platoon, player | none |

## Runtime model

### Instance data block [H, read from the engine's allocator at `0x6CE670`]

The engine allocates `dataSize + 12` bytes per script instance (one per unit, player, mission or campaign) and zero-fills
them. `esi` points 12 bytes into the allocation:

| Address | Field |
|---|---|
| `[esi-0x0C]` | **owner object** (unit, player, mission or campaign). The compiler loads it into `ebx` and passes it as the implicit `this` of native methods. |
| `[esi-0x08]` | **tick countdown** until the current state runs again (see scheduler) |
| `[esi-0x04]` | pointer to the shared compiled-script object (tables and code) |
| `[esi+0x00]` | `state`: current state index (initially 0) |
| `[esi+0x04]` | **loop budget**, set to **200** at creation; never written by scripts |
| `[esi+0x08…]` | user members in declaration order, 4 bytes each (`int`, `enum`, object references) |

### Calling conventions [V]

* **Entry points** (state, event, command): `stdcall`, first stack argument = `esi` data pointer, then the declared
  parameters (`[ebp+0Ch]`, `[ebp+10h]`, …). They end in `ret 4+4·nParams`. Prologue:
  `push ebp; mov ebp,esp; [sub esp,4·nLocals]; push esi; push ebx; push ecx; mov esi,[ebp+8]; mov ebx,[esi-0Ch];
  [push edi; mov edi,[esi+4]]`. Epilogue: `[pop edi] pop ecx; pop ebx; pop esi; [mov esp,ebp] pop ebp; ret n`.
* **User functions** (`int Foo(int a, …)`, always return int): `stdcall` with **no data pointer**. They inherit `esi`,
  `ebx` and `edi` from the caller. Parameters start at `[ebp+8]`, and they end in `ret 4·nParams` (plain `ret` when
  there are none).
* **Natives**: `stdcall`. Arguments are pushed right-to-left. A **method** pushes its object last, so the object is the
  first stack argument: `push ebx` for an implicit self call, the receiver expression for `p.SetMoney(x)`. Static
  functions (`object`, `objectX`, `campaign` classes and a few mission functions) have no object argument. The return
  value comes back in `eax`. String arguments are pointers to NUL-terminated strings. Object arguments and returns
  are engine object pointers (`null` = 0).
* Return values: **states** return the delay in ticks in `eax` (`return X, d;` stores `X` into `[esi]`, then
  `mov eax, d`; without `d` the delay is **20**; falling off the end returns 20). **Events and commands** return
  whatever is in `eax`. EarthC writes this as a trailing expression statement such as `true;` or `false;`.
  `state X;` inside any function only stores `[esi] = X`.

### Scheduler [H, engine code at `0x6CE4F0`]

The engine runs this every game tick (20 ticks/s at normal speed) for every script instance:

```
if (countdown > 0) countdown--;          // [esi-8]
else { fn = states[state]; if (fn) countdown = fn(dataPtr); }
```

A state that returns `d` therefore runs again after **d+1 ticks**. A `state X` switch made inside an event or
command takes effect when the current countdown expires [H]. Events and commands are called synchronously by the
engine through thunks that push the arguments and the data pointer, then `call` the slot address (`0x6CE230`…
`0x6CE524`). Commands come from UI buttons, from orders the AI or other scripts issue (`unitex.CommandMove`,
`punit.CommandAttack`) and from the order queue. A unit script must call `NextCommand(ok)` when a command finishes
(see the SDK docs). `Initialize` runs after creation or a script change. `Uninitialize` runs on death, before a
script change and on entering a transporter, and must null every object member. Timers: `SetTimer(n, interval)`
fires `TimerN` events. `SendCustomEvent(n, …)` fires `CustomEventN`.

### Loop watchdog [V for codegen, H for semantics]

Every loop iteration runs `sub edi,1; je <function epilogue>`. A function that contains loops loads
`edi = [esi+4]` (200) in its prologue and saves and restores the caller's `edi`. **When the budget runs out, the
function just returns** with whatever is in `eax`. User functions never load `edi`, so they use up the budget of the
entry point that called them. Quirk: 38 entry points call looping user functions without loading `edi` themselves.
For those, the budget is whatever `edi` the engine happened to hold (the engine's call thunks do not set it). A VM
should load `edi = [esi+4]` at every entry-point call. Each `.eco` that has a loop also starts with a 9-byte
unreferenced stub `sub edi,1; je 0` at code offset 0. Ignore it; the first function then starts at offset 9.

### Object references and serialization [V]

Members and locals of object type are **reference-counted** through helper natives, one triple per type
(`Serialize(void* slot)`, `AddRef(obj)`, `Release(obj)`):

| Type | Serialize | AddRef | Release |
|---|---:|---:|---:|
| `int` / `enum` | 5 | n/a | n/a |
| `unit` (and unit subclasses) | 105 | 106 | 107 |
| `player` | 477 | 478 | 479 |
| `unitex` | 1000 | 1001 | 1002 |
| `punit` | (1219?) | 1220 | 1221 |

An assignment `m = expr` compiles to: `expr` → `eax`; `push eax; push eax; call AddRef`; `push [old]; call Release`;
`pop eax; mov [slot], eax`. Object locals get an extra explicit null store after the frame zero-fill and are
released before the function returns. Slot 0 (`__release_refs`)
releases every member and slot 1 (`__serialize`) serializes every slot. **Original savegames store the script images
and these serialized blocks.**

## Instruction set [V]

These are all 64 forms that occur in the 279 files (`--verify` prints the full histogram). `m` is `[esi+d8]`,
`[ebp±d8]` or `[esi]` (`d32` is decoded too but never occurs). A C# interpreter needs exactly these, the registers
`eax ebx ecx edx esi edi ebp esp`, and the flags for the six conditional jumps.

| Group | Forms |
|---|---|
| data | `mov eax,imm32` (35,991) · `mov eax,m` · `mov m,eax` · `mov edx,imm` · `mov ecx,imm` · `mov eax,edx` · `mov edx,eax` · `mov ecx,edx` · `lea eax,[esi+d]` (address of a member, only for serialize) · `xor eax,eax` · `xor edx,edx` |
| stack | `push eax/ebx/ebp/esi/ecx/edi` · `pop eax/ecx/ebx/ebp/esi/edi` · `sub esp,imm8` · `mov ebp,esp` · `mov esp,ebp` |
| setup | `mov esi,[ebp+8]` · `mov ebx,[esi-0Ch]` · `mov edi,[esi+4]` · `sub edi,1` (loop guard) |
| ALU | `add/sub/or/and eax,imm32` · `add/sub eax,m` · `neg eax` · `and eax,eax` (truth test) · `cdq` · `imul edx` · `imul m` · `idiv ecx` · `idiv m` · `mul edx` · `mul m` · `div ecx` |
| compare | `cmp eax,imm32` · `cmp eax,m` |
| flow | `call rel32` (natives, after patching, and user functions) · `jmp rel32` · `je/jne/jl/jge/jle/jg rel32` (0F 8x) · `ret` · `ret imm16` |

Only signed compares are used. **The 1.0 compiler (`Scripts.wd`) emits unsigned `mul`/`div` (`xor edx,edx; div
ecx`) where the 2.8.7 compiler emits `imul`/`cdq; idiv`.** An interpreter must implement both exactly, including
32-bit wrap-around.

### Code-generation idioms [V]

| Source | Code |
|---|---|
| literal `5` / `-1` | `mov eax,5` / `mov eax,1; neg eax` |
| string `"x"` | `mov eax,<roOff>` + string reloc |
| `a \| b` with constants | `mov eax,a; or eax,b` |
| member / local / param | `mov eax,[esi+d]` / `[ebp-d]` / `[ebp+d]` |
| `f(a,b)` (native, self) | `<b>; push eax; <a>; push eax; push ebx; call f` |
| `o.f(a)` | `<a>; push eax; mov eax,<o>; push eax; call f` |
| `x = e` | `<e>; mov [x],eax` |
| `L op R` | `<L>; mov [tmp],eax; <R>; op eax,[tmp]`. For `-` the result is reversed and negated (`sub eax,[tmp]; neg eax`). Constants or simple operands become `op eax,imm` / `op eax,[var]`. `tmp` is a hidden frame slot. |
| `a * b`, `a / b`, `a % b` | `mov edx,b; imul edx` · `cdq; mov ecx,b; idiv ecx` (quotient in `eax`; `%` adds `mov eax,edx`) |
| `if (c)` | `<c>; and eax,eax; je else` or `cmp eax,k; jne else` (inverted compare). `&&`/`||` short-circuit with chained jumps. |
| `while`, `for(i;c;s)` | `<i>; L: <c>; jcc end; sub edi,1; je epilogue; <body>; <s>; jmp L` |
| `return X, d;` (state) | `mov eax,X; mov [esi],eax; mov eax,d; jmp epilogue` |
| `true;` (event/command) | `mov eax,1` (falls through to the epilogue) |
| `state == X` | `mov eax,[esi]; cmp eax,X` |
| `Foo;` (zero-argument function without parentheses) | a call. EarthC accepts this (e.g. `CallStopMoving;`). |
| locals | `sub esp,4n`, then all slots zero-filled (`xor eax,eax; mov [ebp-4],eax; …`) |

### Worked example: `campaigns\Ucs\TutorialUCS.eco` (2.8.7, complete)

The UCS tutorial campaign has two states. The first creates a local UCS player and an AI ED player, sets the time of
day, registers mission 0 (level `!TutorialUCS`, script `UCS\Missions\TutorialUCSmis`), loads it into world 0, makes
world 0 the only available world, activates player 1 there and switches to the second state. The second state just
re-arms itself every 200 ticks. (No SDK source is reproduced here; the listing below is the binary.)

File: `ECO\0`, version 1, dataSize 8 (only `state` and the loop budget), rodata 42 bytes
(`"\0UCS\Missions\TutorialUCSmis\0!TutorialUCS\0"`), 3 string relocs (code offsets 0x76, 0x7C, 0x82, which hold
rodata offsets 0, 1, 0x1D), 9 imports, 2 states (0x0, 0xDC), 3 command slots (0x105, 0x118, 0), 19 events (all 0),
316 bytes of code. Annotated disassembly (abridged):

```
; ---- state S0   @0x0..0xdc
     0: 55             push  ebp
     1: 89e5           mov   ebp, esp
     3: 56 53 51       push  esi / push ebx / push ecx
     6: 8b7508         mov   esi, [ebp+0x8]          ; data block
     9: 8b5ef4         mov   ebx, [esi-0xc]          ; owner object (unused: campaign functions are static)
     c: b800000000     mov   eax, 0                  ; null
    11: 50             push  eax
    12: b800000000     mov   eax, 0                  ; playerLocal
    17: 50             push  eax
    18: b801000000     mov   eax, 1                  ; raceUCS
    1d: 50             push  eax
    1e: b801000000     mov   eax, 1
    23: 50             push  eax
    24: e800000000     call  NATIVE#374 CreateGamePlayer   ; import (0x25, 374)
    ...
    75: b800000000     mov   eax, str@0 ""                 ; string reloc at 0x76
    7b: b801000000     mov   eax, str@1 "UCS\Missions\TutorialUCSmis"
    81: b81d000000     mov   eax, str@1d "!TutorialUCS"
    8d: e800000000     call  NATIVE#394 RegisterMission    ; 10-argument overload
    ...
    bf: b801000000     mov   eax, 1
    c4: 8906           mov   [esi]{state}, eax             ; next state = 1 (Nothing)
    c6: b814000000     mov   eax, 0x14                     ; delay 20 (default)
    cb: e905000000     jmp   L_00d5
    d0: b814000000     mov   eax, 0x14                     ; fall-through default
    d5: 59 5b 5e 5d    pop ecx / pop ebx / pop esi / pop ebp
    d9: c20400         ret   4
; ---- command __serialize #1   @0x118
   124: 8d06           lea   eax, [esi]{state}
   126: 50             push  eax
   127: e800000000     call  NATIVE#5 __int_serialize
   12c: 8d4604         lea   eax, [esi+0x4]{__loopBudget}
   ...
```

`--pseudo` output for the same file (abridged):

```c
state S0 {
    CreateGamePlayer(1, 1, 0, 0);
    ...                                  // six more calls, described above
    return S1, 20;
}
state S1 { return S1, 200; }
```

A unit-script example: `units\Sapper.eco` state 4, the "walk to the next mine point" state. While the unit moves it
re-arms itself. When it stops on the target point it lays a mine (state 5) or waits for mines (state 6); otherwise
it walks to the point again. The lifted code below has the same native-call sequence as the SDK source of this state:

```c
state S4 {
    if (!IsMoving()) goto L_0104;
    return S4, 20;
  L_0104:
    if (GetLocationX() != m_14) goto L_0171;
    if (GetLocationY() != m_18) goto L_0171;
    if (GetLocationZ() != m_1C) goto L_0171;
    if (!HaveMines()) goto L_015b;
    CallPutMine();
    return S5, 20;
  L_015b:
    return S6, 20;
  L_0171:
    CallMoveToPointForce(m_14, m_18, m_1C);
    return S4, 20;
}
```

The lifter (`--pseudo`) handles all 3,729 functions with no unhandled instructions. It folds the compiler's hidden
temporaries and the reversed-subtraction idiom back into expressions. It does not rebuild `if`/`while` blocks; the
output uses `goto`.

## The EarthC language (summary of the SDK docs)

* **Script header:** `<baseClass> "translateName" { consts {…} members  functions  states  events  commands }`.
  Base classes: `tank aircraft sapper harvester carrier repairer supplier builder civil` (unit scripts), `platoon`,
  `player`, `campaign`, `mission`.
* **Types:** `int` (32-bit signed), `enum` (an int bound to a multi-state command button), and object references
  `unit unitex punit player platoon`. `string` exists only for literals and native parameters (no string variables).
  There are no arrays, structs, floats or pointers.
* **Statements:** `if/else`, `while`, `do…while`, `for`, `break`, `return [state][, delay]`, `state X;`, blocks,
  expression statements. Locals are declared at the top of a function and zero-initialised. `assert`/`verify` are
  parsed and ignored.
* **Operators:** `+ - * / % ++ -- ! ~ & | && || == != < > <= >= =` and `.`. Precedence (high to low): `() .`;
  unary; `* / % &`; `+ - |`; comparisons; `&&`; `||`; `=`. Note that `&` and `|` bind like `*` and `+`.
* **States** run every *delay* ticks. **Events** are engine callbacks. **Commands** are orders and UI buttons; a
  command declaration can carry a button label (a string or an `enum` member for multi-state buttons), a description,
  a priority and the `hotkey`/`hidden` flags, which end up in the button descriptor described above.
* **User functions** return int and take any parameters.
* Constants are compiled in as immediates. Values recovered from the binaries are in the table below.

### Recovered constant values [V unless marked]

Values were recovered by pairing source identifiers with the immediates the compiler emitted.

| Group | Values |
|---|---|
| basic | `true`=1, `false`=0, `null`=0 |
| race | `raceUCS`=1, `raceED`=2, `raceLC`=3 |
| player type | `playerLocal`=0, `playerAI`=1 |
| goal state | `goalNotAchieved`=0, `goalAchieved`=1, `goalFailed`=2 |
| mission state | `stateAccomplished`=1, `stateFailed`=2 (`stateAvailable`, `stateSkiped` [?]) |
| AI features (`EnableAIFeatures` bit mask) | `aiBuildMiningBuildings`=0x10, `aiBuildMiningUnits`=0x20, `aiControlMiningUnits`=0x40, `aiControlDefense`=0x2000, `aiControlOffense`=0x4000, `aiBuildSuperAttack`=0x80000, `aiEnabled`=0x100000, `aiBuildTanks`=0x200000, `aiBuildShips`=0x400000, `aiBuildHelicopters`=0x800000, `aiRush`=0x10000000, `aiUpgradeCannons`=0x20000000, `aiDefenseTowers`=0x40000000, `aiRejectAlliance`=0x80000000. Composites: `aiBuildSpecialUnits`=0xF8000, `aiBuildBuildings`=0x7080C90. The other bits follow the SDK's list order [H], see [Feature bits](#feature-bits) |
| AI features 2 | `ai2BuildingTowers`=0x2, `ai2NeutralAI`=0x20, `ai2BNSendResult`=0x80000000 (0x4, 0x8, 0x10 by list order [H]) |
| platoon features | `platoonFreeUnits`=0x10000000, `platoonKeepFormation`=0x20000000, `platoonHQDefense`=0x40000000. Platoon type `typeHelicopters`=1. |
| FindTarget: target type (bits) | `findTargetWaterUnit`=1, `findTargetFlyingUnit`=2, `findTargetNormalUnit`=4, `findTargetBuildingUnit`=8, `findTargetAnyUnit`=0xF, `findTargetWall`=0x10, `findTargetBuildingRuin`=0x20 |
| FindTarget: side / kind / destination | `findEnemyUnit`=1, `findNearestUnit`=1, `findWeakestUnit`=2, `findDestinationAnyUnit`=0xF |
| `GetNumberOfUnits` flags | `chassisTank`=1, `chassisAmphibianTank`=2, `chassisAny`=0xFF, `unitBuilder`=0x200, `unitHarvester`=0x400, `unitArmed`=0x2000, `unitCarrier`=0x20000 |
| building type | **0-based doc order** (15 values checked): `buildingNormal`=0, `PowerPlant`=1, `SolarPower`=2, `EnergyTransmitter`=3, `EnergyBattery`=4, `Base`=5, `Factory`=6, `WaterBase`=7, `SupplyCenter`=8, `Mine`=9, `Refinery`=10, `ResourceTransportBase`=11, `ResearchCenter`=12, `Headquater`=13, `BBC`=14, `PlasmaControl`=15, … `SolarBattery`=23, `WeatherControl`=24, … `SpaceStation`=28, `TransportCenter`=29, `MinningRefinery`=30, `MinningResourceTransportBase`=31 [M], `BaseFactory`=32 |
| cannon type | 0-based doc order [H]: `cannonTypeLaser`=0, `LaserSDI`=1, `Electric`=2, `Machine`=3, `Cannon`=4, `Rocket`=5, `AutoRocket`=6, `BallisticRocket`=7, `Sonic`=8, `AntiRocket`=9, `DropBomb`=10, `Bomb`=11, `Ion`=12, `Plasma`=13, `SuperPlasma`=14 (0, 7, 11 and 12 seen in code) |
| `IsTargetInCannonRange` result | `notInRange`=0, `inRangeBadAngleAlpha`=1, `inRangeBadAngleBeta`=2, `inRangeBadHit`=3, `inRangeGoodHit`=4 |
| artefact special | `artefactSpecialAIOther`=0, `artefactSpecialAINewAreaLocation`=1 |

### Weather, time and season natives

From the SDK pages plus every call site in the shipped scripts (lifted with `tools/re/eco_disasm.py --pseudo`):

| Native | Arguments | Use in the shipped scripts |
|---|---|---|
| `Rain`, `Snow` (mission) | `x, y, range, upTime, constTime, downTime, intensity` (1..10) | Local weather: `x, y` is a start point or map mark, `range` in cells (10..45, once 310 = whole map). Times are script ticks (20 per second): typically 400 up, 2,500–8,000 hold, 800 down. Snow in 24 scripts (missions, demos and base worlds, all on winter or early-spring maps), rain in 6 (`!121`, `!124`, `!132`, `!134`, `!334` and the UCS tutorial). |
| `Storm` (mission) | `x, y, range, up, const, down, rainIntensity, stormIntensity, stormPower` (1..10) | Never called. The SDK mentions only the wind; the native (0x590B90 → 0x567F80 → 0x56E6A0) makes a thunderstorm, a rain front with a storm front (see [PAR.md](PAR.md#super-weapons-and-weather-read-2026-10-22)). The exe also has `weather.addrainstorm`. |
| `Wind` (mission) | `up, const, down, intensity, alphaAngle` (0 north, 64 east, 128 south, 192 west) | Never called. |
| `Lighting` (mission, sic) | `x, y, power` (1..10) | Never called: one lightning strike. |
| `SetTime` (objectX) | `dayTick` | Only the campaign/tutorial set-up scripts, always `SetTime(100)`. The SDK says to set it once at the start. The unit is 1/256 of a day: the engine sets its time of day to dayTick × 64 of a 16,384-tick day, so 100 is 09:22 (see [AUDIO_TEXT.md](AUDIO_TEXT.md#in-game-clock-and-screen-info-bildschirminfos)). It moves the game's one counter (0x469930: forward to the next `dayTick × 64` of the day, a day later when that is not ahead), so night sight and solar power follow. The remake moves the simulation's clock (`SimWorld.ScriptSetTime`; issue #54): a mission script its world's, the campaign script the home base's when it starts from its level; the campaign's worlds share the clock. The sky shows it with the rules that read the clock; without them a mission script's `SetTime` sets the sky's own clock to the hour (the campaign script's only stores its `StartTime`). |
| `SetSeason` (campaign) | `season` 0..7 | Every campaign sets it before loading worlds. SDK values: 0 winter, 1 early spring, 2 spring, 3 summer, 4 desert, 5 volcanos, 6 lava pits, 7 city ruins. 0..6 are exactly the TEREN tile sets 1..7 (see [LND.md](LND.md)); city ruins has no tile set. |

The executable's console variables suggest how the original lit scenes: `Graph.Ambient0..5`, `Graph.Fog.Color0..5`
with `Graph.Fog.A0..C5`, `Graph.SunLightAngle`, `Graph.Lights`, `Graph.Tunnels.Ambient`, and `world.SetWind` /
`world.AddWind` / `weather.add{rain,snow,storm,rainstorm,meteorrain,wind}` / `weather.removecloud`.

The daylight defaults (read 2026-12-25 for [#106](https://github.com/AlphaOmega2020/blue-heat-port-earth2150/issues/106);
the loader 0x5CE270, the console bindings 0x5CA6C0):

| Key | `Graph.Ambient<n>` (0x9DB6F8) | `Graph.Diffuse<n>` (0x9DB740) |
|---|---|---|
| 0, 1 | 0.25 grey | 0.05 grey |
| 2 | 0.4 grey | 0.25 grey |
| 3, 4 | (0.75, 0.75, 0.6) | 0.35 grey |
| 5 | (0.65, 0.4, 0.35) | (0.3, 0.2, 0.15) |

- **What they light:** the ground's vertices get `clamp(Diffuse + Ambient × max(0, N·L), 0, 1)` per channel: 0x60A630
  takes N·L per vertex from the height map, multiplied by a per-cell factor (the terrain shade `Graph.Shadows` 0xA30888
  and the cloud map at 0x78B09C, `Graph.Cloud.Shadows` 0x7518B8, (510 − c) / 510: 1 on open ground in clear weather),
  and the D3D ground drawer 0x5BC310 adds local light, clamps to 0..1 and scales by the cell's visibility. The static meshes' D3D light function
  0x5B9EF0 (called from the model drawer 0x604410) and the edge-grid arrows (0x615A90) use the same formula; a cell under
  water blends towards the water's own pair. So the table called "Ambient" is the sun's part and "Diffuse" the flat fill.
  How the shadow pass (0x5D5690) darkens them was not read.
- **Over the day:** both run over 516 steps a day, 86 between keys, step = ((time-of-day tick + 43) mod 16384) × 516 / 16384
  truncated to a whole step (the sum is masked before it is scaled), each value linear between its two keys, key 5 to key 0 again
  after the last (0x5CFF70); see
  [AUDIO_TEXT.md](AUDIO_TEXT.md#in-game-clock-and-screen-info-bildschirminfos) for the hours.
- **The sun:** with a = step × 2π / 516, the light comes from (sin a, −cos a · T, √(1 − sin²a − cos²a · T²)), T the
  byte-angle table at 0xA69D00 at `Graph.SunLightAngle` (43 in the data, 35 from the loader). T is the sine table
  (0xA69D00, filled at 0x6FE320 [V], see [PAR.md](PAR.md#projectile-flight-read-2026-11-27)), so the sun stands about 41°
  high at keys 0 and 3 and on the horizon at a quarter and three quarters of the day, in every season: nothing in it
  reads the tile set.
- **Overrides:** the loader also reads `<tile set>.lgh` (the tile set's name with the extension `lgh`) with `ambients`,
  `diffuses`, `SunLightAngle` and `FogType` lines; no archive of the Steam install holds such a file, so the defaults
  above are what every level shows.

The weather natives play in the simulation since 2026-10-22 (`SimWorld.Weather`, see
[PAR.md](PAR.md#super-weapons-and-weather-read-2026-10-22)): `Rain`, `Snow`, `Storm`, `Wind`, `MeteorRain`, `Meteor` and
`Lighting` create the same fronts and strikes as the LC weather control centre (clouds that dim solar cells, snow that
takes a sight level, lightning and meteors that hit), deterministic and saved. The presentation follows the simulation's
fronts (`EnvironmentController.SimWeather`, `game/src/Environment`); weather is local as in the original: a front fades
out over 24 cells beyond its range, measured at the camera focus.

## Native API

**Numbering [H].** The engine builds the id table at start-up (global at `0xA66CE4`). Each class owns a contiguous id
block. Read from the top down, a block holds the class's `Release`, `AddRef` and `Serialize` helpers, then its
functions in **reverse SDK-documentation order**. For example, carrier occupies 202 (`CallGetContainer`) down to 180
(`FindSingleContainer`), with its helpers presumably at 203–205. Classes without functions (`aircraft`, `civil`) still
take 3 ids. Patch-era additions sit above 1000 (e.g. `player.IsAlive`=1007, `punit` commands 1202–1218,
`CreateUnitEx`/10=1228). The SDK enumerates every argument-type combination of the formatted-text functions
(`AddBriefing`, `RegisterGoal`, `SetConsoleText`, `SetConsoleTextCol` with up to 6–8 int/string extras) as a separate
overload, and each overload is a separate id (e.g. `AddBriefing(s)`=733, `(s,i)`=732, `(s,s)`=731).

**Coverage.** All 365 ids used by the shipped scripts are named, with arity and static/method form: 363 in the
2.8.7 builds, plus 391 `EnableMissionsEq` and 439 `EnableSendingToBase`, which only 1.0 builds use. Of the 365, 353
are API functions and 12 are compiler helpers. 350 of the API functions are in the SDK docs; 3 are undocumented or
differ from them: `CallMoveAndLandToPoint` (70), `CallRepaint(unit, color)` (230) and `IsPlayer(sideColor)` (1236,
static). Another 118 documented functions that no script uses have **inferred** ids (conf `i`). The remaining 757 ids
in 0–1239 are unknown, mostly the text-format overload families and unused helper slots.

**Size of the surface by class** (ids the shipped scripts use, by documenting class): player 64 (mostly AI
configuration), mission 45 (incl. text-format overloads), unit 43 (+8 names shared with platoon/unitex/player),
platoon 26, carrier 22, supplier 22, repairer 20, campaign 19, harvester 18, tank 15, sapper 14, builder 11, objectX 8,
object 7, punit 5, unitex 2, commandobject 1, undocumented 3, compiler helpers 12. The API reference with parameter semantics
is in the SDK pages (`EARTH-C/<class>/<Function>.htm`).

What the classes cover (from the SDK and the scripts):

* **object / objectX (static):** `Distance`, `TraceD`, `GetEntranceX/Y/Z`, camera (`LookAt`, `Save/RestoreCameraPosition`),
  `ShowVideo`, `MessageBox`, `SetAvailableWorlds`, `EndGame`, `SetTime`, `GetDifficultyLevel`, `SendCustomEvent`.
* **campaign (static):** mission graph (`RegisterMission` 10–14 args, `EnableMission(s)`, `ActivateMission(s)`,
  `IsMission*`, `GetNextMission`), worlds (`LoadMission`, `LoadBase`, `SetActivePlayerAndWorld`), `CreateGamePlayer`,
  seasons, `SetMissionState`, `GetMoneySentToOrbit`, `EnableChooseMissionButton`.
* **mission (methods on the mission object):** goals (`RegisterGoal`, `EnableGoal`, `Set/GetGoalState`),
  `AddBriefing`, `SetConsoleText(Col)`, `EndMission`, `EnableNextMission`, `EnableEndMissionButton`, timers, `GetPlayer`,
  `GetUnit(x,y[,z])` → `unitex`, map points (`PointExist`, `GetPointX/Y/Z`), weather (`Rain`, `Snow`, `Storm`, `Wind`,
  `Meteor(Rain)`, `Lighting`), areas (`Kill/Damage/Show/HideArea`), `CreateArtefact`, `CallCamera`, `SelectUnit`,
  resources (`ResourcesPerContainer`, `ResourcesLeftInMoney`).
* **player:** money, diplomacy (`SetEnemy`/`SetAlly`/`SetNeutral`, `IsEnemy`…), research and build permissions
  (`EnableResearch`, `AddResearch`, `EnableBuilding`, `CopyResearches`), unit creation (`CreateUnit(Ex)`,
  `CreateDefaultUnit`), statistics, `GetStartingPointX/Y`, `LookAt`, `GiveAllUnitsTo`, `Victory`/`Defeat`, shared script
  data (`Set/GetScriptData`, `Set/GetScriptUnit`), and **AI configuration** (`EnableAI`, `EnableAIFeatures(2)`, platoon
  sizes and counts, `SetMaxAttackFrequency`, `Attack`/`RussianAttack`, `ChooseEnemy`, target and preference lists,
  `LoadScript`).
* **unit (methods on the script's own unit):** identity and state (`GetIFF`, `IsLive`, `GetHP`, `GetLocationX/Y/Z`,
  `IsMoving`…), movement *calls* that queue engine actions (`CallMoveToPoint[Force]`, `CallMoveOneField`,
  `CallMoveInsideObject`, `CallLand`, `CallTurnToAngle`, `CallFreeze`, `CallStopMoving`), targeting (`FindTarget`,
  `BuildTargetsArray` + enumeration, `FindClosestEnemy*`, `GetAttacker`, `SetTargetObject`), the order queue
  (`NextCommand`), supply (`SendSupplyRequest`, supply-center helpers), lights, `MessageTalk`, `AllowScriptWithdraw`.
* **tank:** cannons (`GetCannonsCount/Type/ShootRange`, `CannonFireToTarget/Ground`, `IsTargetInCannonRange`,
  `SetCannonFireMode`, `StopCannonFire`, ammo).
* **sapper / harvester / carrier / repairer / supplier / builder:** each special chassis's work cycle (`CallPutMine`,
  `CallHarvest`/`CallPutResource`, `CallGetContainer`/`CallPutContainer`, `CallRepair/Convert/Repaint/Upgrade`,
  `CallLoadAmmo`/`CallPutAmmo`, `CallBuildBuilding`/`CallBuildCurrentElement`), plus helpers that find the right
  building and location.
* **platoon:** per-member versions of the unit and tank functions (index argument), formation (`SetPosition`,
  `SetLeader`, `Turn`), membership, `EnableFeatures`, `GetUnit(i)` → `punit`.
* **punit / unitex:** order a unit from outside (`CommandMove/Attack/Stop/Enter…`). `unitex` also has cheats-style
  modifiers (`RegenerateHP`, `ChangePlayer`, `IsInWorld`).

The full id table is in the [appendix](#appendix-native-function-table).

## Engine side (`Earth2150.exe`)

Addresses are for the GOG build of `Earth2150.exe` (3,589,328 bytes, 2024). File offset = VA − 0x400000 for
`.text`/`.rdata`.

| VA | What |
|---|---|
| `0x6D04C0` / `0x6D0520` | ECO loader: checks magic `0x004F4345` and version `== 1`, then reads the fields in file order into growable arrays of the script object. Approximate field offsets: `+0xC0` dataSize, `+0x48` rodata, `+0x70` string relocs, `+0x5C` imports, `+0xAC` states, `+0x84` commands (20-byte entries), `+0x98` events, `+0x08` code. |
| `0x6D02D0` | import linker: `*(u32*)(code+site) = natives[id] − (code+site) − 4`, where `natives` = `*(void***)0xA66CE4` |
| `0x6D13B0` | class/native registration that grows the table at `0xA66CE4` (the engine's own metadata; arity can be read from each native's `ret n`) |
| `0x6CE670` | instance allocator (`dataSize+12`, zero fill, `[esi+4] = 200`, header fields) |
| `0x6CE4F0` | per-tick state scheduler (see above) |
| `0x6CE230`… | event and command call thunks (push args, push data pointer, `call slot`) |

The console commands `ai.loadscript`, `ai.local n`, `display.show 1` (shows `TraceD` output) and `world.endmission`
are documented in the SDK tips.

### Platoons in the engine [H, read from `Earth2150.exe`, 2026-10-24]

The `platoon` script (`units\Platoon.eco`) only issues orders; the group, its layout and the path are the engine's. The
class lives at `0x4C0000`-`0x4C7000` (constructor `0x4C12D0`, vtable `0x733594`, per-tick `0x4C42C0`, object size
`0x160`). The platoon natives 285-348 are registered in id order, so id N is the N-th call of `0x6D13B0`; they are thin
wrappers over the methods below (`-1` as the member index means "all members").

**Object.** `+0x0C` banner id (an entity of the `Platoon` category, `PLATOON_{ED,UCS,LC}1-5`), `+0x118` array of members
(24 bytes each), `+0x11C` count, `+0x130` the shared path (8 bytes), `+0x138..0x140` target cell (x, y, layer),
`+0x144..0x14C` cell the current path chunk ends in, `+0x154` flags, `+0x158` number. `+0xF8..0x110` hold the *minimum* over
the members of seven movement limits of the unit class (`class+124..148`), so the weakest member decides which terrain the
group may use.

| Member entry | |
|---|---|
| `+0` | unit |
| `+4`, `+6` | int16 `dx`, `dy`: offset from the leader **in cells** (one cell is `0x100` position units, the cell is `pos >> 8`) |
| `+20` | flags: `0x01` native `KeepFormation` (sets it and zeroes the offset), `0x04` arrived, `0x08` path valid, `0x10` blocked (waits for a neighbour), `0x20` moves along the platoon path, `0x40` to be removed |

Platoon flags at `+0x154`: bits 0-2 the type returned by `GetType()`, set by the first member's class (`(class+152 >> 3) & 7`:
0 or 1 gives 2, 2 gives 4, 3-5 gives 1 = aircraft); `0x10` "out on an attack" (the AI's free-place count skips such platoons);
`0x10000000` FreeUnits, `0x20000000` KeepFormation, `0x40000000` HQDefense (`EnableFeatures` masks with `0x70000000`).
A new platoon starts with `0x8`.

**Layout.**
* The grid step is **one cell**. `SetPosition(i, dx, dy)` stores the two int16s unchecked (index bounds only).
* Right after creation the layout is **not a formation of the engine's choosing**: every added member gets
  `(its cell - member 0's cell)`, so the group keeps the shape the units stood in (`0x4C2A70`). The first member is the leader.
* `Turn(angle)` uses `angle & 0xE0`: `0x40` maps `(dx, dy)` to `(dy, -dx)`, `0xC0` to `(-dy, dx)`, `0x80` only negates `dx`
  (a mirror, not a half turn), the other multiples of 32 do nothing. The script only calls `Turn(64)` and `Turn(-64)`.
  **The layout never turns by itself with the direction of travel**, only by this command.
* `SetLeader(i)` (`0x4C23D0`): shifts every offset by `-(offset of i)` and swaps entries 0 and `i`. The shape is unchanged; the
  new leader is at (0, 0) and the old leader takes slot `i`.
* The AI's own platoons (`0x583B40`) are laid out four wide: member `i` at `(i % 4, i / 4)`.

**Members.** A unit joins only if it is alive, the platoon's type (set by the first member) matches its class, and it is a
tank-like object (`mask 0xC00101`); a unit of another kind is skipped, not an error. No size limit exists in this code (the
AI limits sizes through `SetMax*PlatoonSize`). Removing a member (`0x4C25A0`, also used when it dies): if it was the
leader and more than one remain, `SetLeader(1)` runs first, so **the next member in order becomes the leader** with the
geometry kept; when the last one goes the platoon deletes itself. `Dispose` ends the platoon, the units keep their orders.

**Movement** (`MoveToPoint`, `0x4C3840`).
* Aircraft type (platoon bit `0x1`) or `FreeUnits`: every unit gets its own order to
  `(x + dx, y + dy)` clamped to its own map limits.
* Otherwise **one path is computed for the group** (`0x564E10`, from the first member's cell, with the group's weakest limits),
  as a list of up to 19 steps in 8 directions. The platoon keeps it (`+0x130`) and each unit asks for it (`0x4C59F0`),
  then follows the same step list from **its own** cell (`0x4C5560` checks every step against the unit's passability;
  if that fails the unit finds an individual path). The path is limited in length: when it ends before the target
  (`+0x138` differs from `+0x144`) the tick orders the next chunk.
* **No speed matching was found**: units walk at their own speed. What the group does is wait on arrival (below) and handle
  collisions: a unit blocked by a member that has not arrived marks itself blocked (`0x10`) and waits (`0x4C5B40`); it is not
  pushed through one that has arrived.
* When every member has arrived at the end of the path and the platoon has `KeepFormation` and neither `FreeUnits` nor the
  aircraft type, **each unit steps to its own slot** `(target + offset)` if the unit is not there and the cell is passable for
  its class (`0x4C42C0`, "rebuild in place"). The wanted cell is clamped to the map; there is no search for the nearest free one.
* `RotateLeft/Right` and the two form commands only rewrite offsets; the script then calls `CallStopMoving` when the group
  is idle, and the tick above moves the units into the new slots.

**Selection.** Clicking a member selects **the whole platoon** as one object (`0x47FED0`; deselecting works the same way,
`0x480330`). The leader is drawn with a marker of its own (`0x5D6220` passes an "is leader" flag to the unit marker).
Forming a platoon from a selection (`command 0x115`, `0x4CA340`) needs a first selected object that is not a building, owned by
the player; it merges selected platoons into the new one (the emptied platoon's banner and number are kept) and plays the
"created" message with a kind byte 0 / 1 / 2 chosen from the members' kind bits (1, 2, 4; anything else 0).

**Banner and number** (`0x4CC940`): the banner is the **least used** of the race's five (`PLATOON_*1-5`, lowest on a tie);
the number (`+0x158`) is the lowest free number among platoons of that banner. No upper limit on the count was found in the
creation code; `SelectPlatoon1-10` are ten hotkeys, not a cap that was seen enforced.

**HQDefense** [M]. The player object's tick (`0x57C510`) collects enemy objects seen near the player's base and builds an
order to the first of them; it sends it (`0x4C2820`, each member's order handler) to every platoon with `0x40000000`. The
platoon type "Defensive" therefore means "reacts to threats at the base"; "Normal" does not. The script's `Initialize`
clears the bit, so a new platoon is Normal (and starts with KeepFormation on and movement mode "hold position").

**Shortcuts** [V: seen in the code] (the default key table: 170 rows of 20 bytes from `0x7422A8` up to `0x742FF0`; a row
is command id, flags, name, key, modifier; keys are DirectInput scancodes, modifier `0x1D` Ctrl, `0x38` Alt, `0x2A`
Shift). `0x458AE2` walks the rows in steps of 20 and indexes them by the command id; `0x404960` copies a row's key and
modifier for every shortcut the player has not set, and `0x483D00` compares the pressed key with the bindings.
`0x7422B0` is the name field of the first row, where a loop over the names starts (`0x4087AA`), not the table's start.
The flags are bits: `0x01` acts when the key goes down, `0x02` when it comes up (only `QuickRecord`, which has both),
`0x04` gives the shortcut the right of way when the key settings assign a key twice (`0x408CA0`), `0x08` the modifier
does not matter, `0x10` works in the game (`0x483D00`), `0x20` in the editor (`0x6A56B0`).

What a command id does in the game [V: seen in the code]: `0x7A`-`0xF1` go to the interface's own switch at `0x483E22`
(F10 and F11 are 0x93 and 0x94), which has no case for the camera's `0x7D`-`0x86` and the edge grid's `0xD8`: those keys
are read elsewhere (`0x6570D0`, `0x483C70`). Any other id of a row with flag `0x10` is looked up in the list of commands
the selection offers (`0x477E00`); when the command is not there or lacks the `hotkey` flag, the next row with the same
key is tried (P is also `SetAssemblyPoint`'s, row `0x742B2C`), and without one the key does nothing. The commands of a
unit's or platoon's script stand in that list under their slot number, 5-124 (`0x4C2F90` for a platoon; the slots are in
the table under "Entry-point tables"); keys with the ids 122-124 still go to the switch. In the editor
the rows with flag `0x20` have a switch of their own (`0x6A56B0`).

The platoon keys: `CreatePlatoon` **P**, `KeepFormation` **K**, `PlatoonAddUnit` **=**, `PlatoonRemoveUnit` **-**,
`PlatoonDispose` **Shift+\\**, `PlatoonRotateLeft` **[**, `PlatoonRotateRight` **]**, `SelectPlatoon1-10` **Alt+1..0**,
`SelectPlatoonsTab` **Alt+C**. For comparison `CreateGroup1-10` is Ctrl+1..0, `SelectGroup1-10` is 1..0 (no modifier),
`Attack` A, `Stop` S. `CreatePlatoon` (row `0x742A14`) is `0x115`, the form-platoon command (`0x4C9910` → `0x4CA340`),
so P forms a platoon in the original too, when the selection offers it. `KeepFormation` (row `0x742A00`) is `0x2B`,
the script command in slot 43, which none of the 48 shipped unit and platoon scripts (23 in `Scripts.wd`, 25 in
`Update001.wd`) implements, so K does nothing in the original. (An earlier reading took the rows to start 4 bytes
later, so each name got the next row's id, and the two names looked crossed over.) **Port:** **P**
forms a platoon (the form-platoon command), **K** cycles the formation (line / square); the tray tiles that sat on P and
K moved to Alt+P and Alt+K.

**Not found / open:** a platoon count limit; any speed synchronisation.

**In the port** (issue #10; the rules above are followed, these are the deviations): the shared path goes in chunks of 32 steps
(the original keeps 19) and is searched with Weighted A* (weight 150 %); a member's order of its own sets it apart until the
platoon's next order as a whole (`Detached`), and so do the unit scripts' orders (patrol, escort, hold position, retreat);
Shift orders to a whole platoon go into a list of the platoon's own and start one after the other as orders to the whole
platoon (how the original lists them was not read);
"Halten" fires only from where the members stand; a defensive platoon (`HqDefense`) answers enemies within 8 cells of any
building of its player and only while it is idle; a unit that changes hands leaves its platoon; the leader's marker is a
second ring; `OutOnAttack` (0x10) is kept in snapshots but never set (the computer player's roster knows which platoons are
out); the script `Platoon.eco` is not run, its states are native (`SimWorld.PlatoonCombat`); the computer players' ship
platoons are not formed (the navy is ordered ship by ship). K cycles line and square; in the original the
key does nothing (see Shortcuts above). Details and tests: docs/roadmap/simulation.md, interface.md and ai.md.

## Is EarthC source available?

**Yes, for EFTBP (Q3).** [InsideEarth2150/Documentation](https://github.com/InsideEarth2150/Documentation) (branch
`v1.1`):

* `Escape from the Blue Planet/EARTH-C/scripts/**.ec`: **140 sources, about 36 k lines**. That is every live script:
  units (25 files, 15.5 k lines, incl. 10 AI variants), aiplayers (7), campaigns (8 incl. tutorials and demos), all 92
  campaign missions and base scripts (16.2 k lines), and 8 game types (Arena, CaptureTheFlag, DestroyEnemyStructures,
  EarnMoney, HarvestAndKill, UncleSam, plus the unshipped DieHard412 and HarvestAndKillDemo). They match the
  **2.8.7 (Update001)** binaries.
* `Escape from the Blue Planet/EARTH-C/<class>/*.htm`: the **API reference**, one page per function, event and command
  with parameters, return values and descriptions. `main/*.htm` covers the language, `CampaignStepByStep.htm` is a
  campaign tutorial, `identifiers.htm` lists every chassis, weapon, building and research id usable from scripts, and
  `tipstricksnotes.htm` has runtime notes.
* `The Moon Project/MOON-C/…`: the same for TMP/LS (different engine version and API; TMP adds `transporter`).
* The SDK's `EarthC.exe` compiler is not in that repository. The original SDK readme says it targets game 2.8.7 only.
  [InsideEarth2150/Programming](https://github.com/InsideEarth2150/Programming) `Tools/Community Tools/Surrim/earthc.exe`
  is a community TMP-era ECO inspector/patcher, not the compiler. Its strings show it prints the same x86 templates.
  [InsideEarth2150/MoDs](https://github.com/InsideEarth2150/MoDs) contains community AI scripts (`.ecomp`, TMP) and a
  TMP `IEO-Arena.ec`.
* No public EFTBP `.eco` decompiler or VM was found (GitHub and web search, 2026-10).

According to its own index page, the SDK contains the sources of every script the game uses. It is TopWare-copyrighted
material published for modders. Under the project rule "no original assets in the repo", the sources should be used as
a reference, not vendored or machine-translated into the repo. Nothing from them (source text, comments, HTML) is
reproduced in this repository; native names, arities and constant values are facts recovered from the binaries.

## Recommendation for the remake

All three options need the same **native API** implemented in C#: about 353 functions, most of them thin wrappers
over simulation features the remake needs anyway (movement, targeting, weapons, economy, campaign/world management,
UI text). They also need a **native computer-player AI**, because the original's AI was never scripted. The question
is only what executes the script logic.

| | (a) VM for the original `.eco` | (b) translate once to C# | (c) reimplement behaviours by hand |
|---|---|---|---|
| What | Load `.eco` from the user's WD files. Interpret the 64-form x86 subset (or lift it to IR at load time). Bind native ids to C# delegates. | Transpile the SDK `.ec` sources (or the lifted `.eco`) to C# classes (states → methods, members → fields) and keep the result in the repo. | Write unit behaviours, campaigns and 100+ missions as hand-made C#/GDScript. |
| Script runtime effort | **≈ 2–3 weeks**: loader and decoder 2 d, interpreter and memory model 4 d, scheduler/events/commands/timers 4 d, test harness 3 d | ≈ 3–4 weeks: transpiler 2 wk, semantic fix-ups (watchdog, int wrap, evaluation order, unsigned 1.0 ops) and per-script verification 1–2 wk | months: 25 unit scripts (15.5 k source lines), 100 missions and game types (19 k lines), 8 campaigns (1.1 k lines) |
| Fidelity | exact: same code, same int semantics, same order of native calls | high, if checked automatically against the binaries (native-call sequences, as done here) | low, drifts from the original |
| Mods and old versions | runs 1.0, 2.8.7 and community `.eco` files unchanged | only what was translated | none |
| Legal / repo policy | ships no original content (reads the user's install) | ships TopWare-derived code | clean, but costly |
| Debuggability | needs tooling: the lifter gives a pseudo-C view with code offsets, and natives can be traced | best (plain C#) | best |
| Modifying behaviour | override per script: replace a script with a C# implementation behind the same entry points | easy | easy |

**Recommended: (a), as a pre-decoded interpreter with an escape hatch to C# overrides. Implemented in
`src/Earth2150.Scripting`, see [Implementation](#implementation).**

* The code is tiny (353 KB in 2.8.7) and regular. Every invariant a VM needs was checked here on every file: import
  and string relocations sit only on `call`/`mov eax` operands, branches stay inside their function, internal calls
  land on function starts, and every function's stack balances under the arity table.
* Model memory as one small address space per instance: rodata at a fixed base (so string pointers are plain ints),
  the data block with its 12-byte header, and a stack. Object references stay 32-bit **handles** (index plus
  generation into the simulation's entity table, `0` = null). The AddRef/Release/Serialize helpers map onto those
  handles. Strings that natives return (`GetName`) go in a per-tick string arena.
* Determinism: scripts use only 32-bit integer arithmetic and run at fixed ticks, which suits the planned lockstep
  simulation.
* Behaviour tweaks without editing the original: let any (script, state/command/event slot) be overridden by a C#
  method.
* Later option: compile each function once to an IR or to delegates (the lifter already folds the stack code into
  expressions). That only matters if profiling shows a need, and it is unlikely: about 100 units run a state every 20
  ticks.

**Risks and unknowns**

1. **Native semantics:** the docs give intent, not exact behaviour (target-sorting rules, `NextCommand` and the order
   queue, `CallFreeze`, supply logic, campaign world loading). This is the main cost and applies to every option.
   Watching the original game (and the exe at the addresses above) answers it per function.
2. **Scheduling edge cases [H]:** the `d+1` tick period, `state X` taking effect only after the countdown, the
   loop-budget quirk (38 entry points depend on an inherited `edi`), and the order in which the engine calls events
   relative to states within a tick [?].
3. **Native table gaps:** 119 inferred ids [M] and 757 unknown ids (mostly the text-format overload families).
   They only matter for mods. To confirm them, read the registration code at `0x6D13B0` or each native's `ret n`.
4. **Savegame compatibility** with the original game would require byte-exact serialization (`__serialize` slot plus
   the engine's own data). Not recommended as a goal.
5. **Computer-player AI** is a separate large work item (native in the original). The `player` scripts and
   `EnableAIFeatures` flags (values above) define its configuration surface.

## Implementation

`src/Earth2150.Scripting` is an engine-agnostic .NET 11 library (no Godot, no packages; references `Earth2150.Formats` only for `EcoLoader`). It runs
the original `.eco` files from the user's install. The engine plugs in through `IScriptHost`.

| File | Contents |
|---|---|
| `EcoFile.cs` | `EcoFile.Parse(bytes, name, resourceType)`: header, data size, rodata, string relocations, imports, state/command/event tables, code; `ReadString`, `GetCommandButton(slot)`, `CommandSlot(name)`, `EventSlot(name)`, `Class`, `Layout` |
| `EcoLoader.cs` | `Load(GameFileSystem, path)`, `FromEntry(WdEntry)` (class from the WD resource type), `List`, `ListAllVersions` |
| `ScriptClass.cs` | `ScriptClass` (= WD resource types), `SlotLayout`, `ScriptSlots` (command/event names per layout, `InitializeSlot`, `EventArgumentCount`) |
| `X86Decoder.cs`, `Instruction.cs` | decoder for the opcode families the compiler uses; everything else decodes to `Op.Invalid`. `Format` (disassembly) and `FormName` (coverage key) |
| `EcoProgram.cs` | linear-sweep decode, import/string-relocation linking, branch targets resolved to instruction indices, `Problems` (static diagnostics), entry argument counts from `ret n` |
| `ScriptInstance.cs` | memory model, interpreter, scheduler, public API |
| `IScriptHost.cs` | `IScriptHost`, `NativeCall` (argument view) |
| `DelegateScriptHost.cs` | ready-made host: `Register(id \| name, handler)`, `Fallback` |
| `NativeFunctions.cs` | the native table: 483 entries (364 verified, 119 inferred, 12 of them helpers) with class, name, return/parameter types, `NativeForm` (Static/Method/Helper) and `NativeConfidence`. Parameter names are descriptive, not the SDK's. `Register()` adds ids for mods. |
| `ScriptOptions.cs`, `ScriptFaultException.cs` | options (loop budget, stack/arena size, instruction limit, divide behaviour, coverage) and faults (`Kind`, `ScriptName`, `CodeOffset`, `Bytes`) |

### API

```csharp
var file = EcoLoader.Load(fs, @"Scripts\Units\Tank.eco");          // or EcoFile.Parse(bytes, name, rtype)
var host = new DelegateScriptHost()
    .Register("GetLocationX", (in NativeCall c) => world.Unit(c.This).X)
    .Register("CallMoveToPoint", (in NativeCall c) => { world.Move(c.This, c.Arg(0), c.Arg(1), c.Arg(2)); return 0; });
var s = ScriptInstance.Create(file, host, ownerHandle: unitHandle);   // optional ScriptOptions
s.Initialize();                                // command slot "Initialize" if present
s.Tick();                                      // once per game tick (20/s)
s.ExecuteCommand("Move", x, y, z);             // or by slot; returns null if the script lacks it
s.RaiseEvent("OnHit");                         // or RaiseEvent(slot, args)
s.Uninitialize(); s.ReleaseReferences();       // death / script change
byte[] st = s.SaveState(); s.LoadState(st);    // countdown + variables (handles are the host's business)
```

Other members: `State`, `Countdown`, `LoopBudget`, `OwnerHandle`, `GetVariable/SetVariable(offset)`,
`RunState(i)`, `HasCommand/HasEvent`, `CommandArgumentCount/EventArgumentCount`, `DescribeMembers()` (variable types
from the serialize slot), `ReadInt32/WriteInt32/ReadString/TryReadString/AllocString`, `InstructionsExecuted`,
`DivideErrors`, `Tag`. `NativeCall` gives `Function`, `This` (receiver: the owner for implicit calls, else the
explicit object), `Arg(i)`, `GetString(i)`/`GetStringOrNull(i)` (scripts pass `null` for optional strings),
`TryGetString(i)` (for the int/string format arguments of `AddBriefing`, `RegisterGoal`, `SetConsoleText…`) and
`ReturnString(s)`.

### What is interpreted, and how

* **Address space per instance** (32-bit, nothing from the host is mapped): data block at `0x00010000` (12-byte header:
  owner handle, countdown, cookie; then variables; `esi` = `0x0001000C`), stack at `0x00100000` (64 KiB, grows down),
  string arena at `0x00300000` (strings returned by natives, reset per top-level call), rodata at `0x40000000` (read
  only; string relocations are linked to it). Anything else, writing rodata, or running past a region faults with
  `MemoryViolation`.
* **Instructions**: all forms of the shipped corpus. The decoder accepts the whole opcode families (`mov/lea/push/pop`,
  `add/or/and/sub/xor/cmp` in imm, r/m-reg and reg-r/m forms, `test`, `inc/dec`, F7 `not/neg/mul/imul/div/idiv`, `cdq`,
  `call/jmp/jcc` rel8/rel32, `ret`/`ret n`) with `[reg+disp]` operands. SIB addressing, `adc/sbb`, parity jumps,
  prefixes and every other opcode are `Op.Invalid`. Executing one throws
  `ScriptFaultException(UnknownInstruction)` naming the file, code offset and bytes. Flags (ZF/SF/CF/OF) are computed
  exactly; `mul/div` are unsigned and `imul/idiv` signed with x86 truncation; division by zero or overflow follows
  `DivideErrorBehavior` (default: fault, like the original crash).
* **Calls**: native call sites are resolved through the import table. The arity comes from `NativeFunctions`
  (`StackArgumentCount` = arguments + receiver for methods). The callee pops (stdcall). Helpers (serialize/AddRef/
  Release) are handled inside the runtime: AddRef/Release reach `IScriptHost.OnAddReference/OnReleaseReference`, and
  Serialize feeds `DescribeMembers`. Local calls push a tagged return index; `ret n` pops it, and the sentinel ends an
  entry invocation. After every entry call `esp` is checked (`StackImbalance`). An unknown native id faults with
  `UnknownNative`.
* **Entry invocation**: arguments right-to-left, then the data pointer, then the sentinel. The argument count is
  checked against the function's `ret n` (`InvalidCall`). `edi` is loaded with the loop budget (option, default on;
  see the loop-budget quirk). All registers and flags are saved and restored around each invocation, so natives may
  re-enter the same instance (e.g. raise an event from inside a native).
* **Scheduler** (`Tick`): exactly the engine's countdown. A positive countdown is decremented; otherwise the current
  state runs and its `eax` becomes the countdown, so a state returning d runs again after d+1 ticks. A state index
  without code is skipped. The loop budget is 200 per instance (option). There is a per-invocation instruction limit
  of 2,000,000 (`InstructionLimit`).

### Tests (`tests/Earth2150.Scripting.Tests`, 72 tests)

* `DecoderTests`: 43 encodings decoded and formatted, 7 rejected byte sequences, linking, header errors,
  command-button descriptors, native-table invariants.
* `InterpreterTests` (hand-assembled scripts with the compiler's exact encodings): countdown and state switching
  (d+1), self and receiver method calls with argument order, string arguments and string results, the loop watchdog
  (199 iterations with budget 200), signed/unsigned/wrapping arithmetic, signed compares, divide errors in both
  modes, unknown opcodes (file, offset and bytes in the exception), stdcall user functions that inherit
  `ebx`/`esi`, events/commands with arguments and wrong-argument-count errors, save/load and `DescribeMembers`,
  reference helpers, re-entrant natives, a corrupted stack, unknown natives, `DelegateScriptHost`.
* `CorpusTests` (passes with a "SKIPPED" note when `GameInstall.Find()` finds nothing): loads all **279** scripts from
  every archive through `GameFileSystem` and runs each with 4 stub seeds: `Initialize`, 200 ticks, every state
  directly, every implemented command and event slot (event arities checked against `ScriptSlots`), `DescribeMembers`,
  `ReleaseReferences`, save/load, `Uninitialize`. Result on the GOG install: **279/279 fault-free**, 15,468
  invocations, about 1.5 M instructions, **71 of 71 decoded instruction forms executed** (C# form names are finer
  than the Python tool's 64, e.g. `call native`/`call local`), and **344 of 365 referenced native ids called**. The 21
  never reached with stub answers: 9, 56, 60, 82, 175, 180, 183, 200–202, 229, 230, 258, 315–317, 391, 710, 1003,
  1224, 1239.

### Known gaps

* **Native semantics are the host's job.** By usage, the natives to implement first:
  1. Unit core: `CallMoveToPoint[Force]`, `IsMoving`, `GetLocationX/Y/Z`, `CallStopMoving`, `IsLive`, `NextCommand`
     (order queue), `CallTurnToAngle`, `CallFreeze`/`IsFroozen`, `SetLightsMode`.
  2. Combat: `SetCannonFireMode`, `FindTarget`/`BuildTargetsArray` and its enumeration, `CannonFireToTarget`,
     `StopCannonFire`, `IsTargetInCannonRange`, `GetCannonType`, `GetAttacker`/`ClearAttacker`, the `OnCannon*` events.
  3. Mission flow: `GetPlayer`, goals (`RegisterGoal`, `EnableGoal`, `Set/GetGoalState`), `AddBriefing`, `EndMission`,
     `EnableEndMissionButton`, `SetTimer` plus the `TimerN` events, `EnableNextMission`, map points `GetPointX/Y/Z`,
     `GetDifficultyLevel`, camera.
  4. Player setup: `EnableResearch`, `EnableBuilding`, `Set/AddMoney`, diplomacy, `GetStartingPointX/Y`,
     `GetNumberOfUnits/Buildings`, `CreateUnitEx`, plus the AI configuration calls (`LoadScript`,
     `EnableAIFeatures(2)`, platoon counts) that feed the native AI.
  5. Campaign: `CreateGamePlayer`, `RegisterMission`, `LoadMission`/`LoadBase`, `SetActivePlayerAndWorld`,
     `EnableMission`, worlds and seasons.
  6. The work cycles of the special units (harvester, carrier, supplier, repairer, builder, sapper), platoon
     formation, then weather, areas, artefacts and `TraceD`.
* **Event timing:** the order in which the engine raises events relative to `Tick` within one game tick is up to the
  host [?].
* **Strings** are decoded as Latin-1, not cp1252 (they are `translate*` keys in practice).
* **Savegames:** `SaveState` covers the instance only; object handles inside it must be remapped by the host.
  Original savegames are not supported.
* **Unknown ids:** 119 inferred ids and the `punit` serialize helper (probably 1219, never emitted by shipped scripts)
  are unconfirmed. A script that calls an id missing from the table faults (`UnknownNative`) until it is
  `NativeFunctions.Register`ed.

## Mission runtime (`src/Earth2150.Mission`)

Runs the original mission script of a loaded level against the live `SimWorld`. Engine-agnostic (.NET 11, no Godot);
references Formats, Simulation and Scripting. Tests: `tests/Earth2150.Mission.Tests`.

### Which script runs for a level

The mapping comes from the data, not a hand-written table. `MissionCatalog.Build(fs)` runs every campaign script
(`Scripts\Campaigns\**\*.eco` outside `\Missions\`) for one tick with a recording host. All `RegisterMission` and
`CreateGamePlayer` calls happen in state 0:

* `RegisterMission(number, level, script, briefing, flags, lon, lat, d1, d2, d3, next...)`. The script path is
  `Scripts\Campaigns\{script}.eco`. `flags` is a bit per campaign chapter (1, 2, 4 … 64), 0 for tutorials and 255 for
  base worlds.
* `CreateGamePlayer(number, race, type, ...)`, with type 0 = the local human and 1 = AI. The local player is 1 in the
  UCS campaign, 2 in ED and 3 in LC.

| Levels | Registered by | Script | Local player |
|---|---|---|---|
| `!111`–`!172` (22 levels) | `Ucs\CampaignUCS` | `Ucs\Missions\MissionNNN.eco` | 1 |
| `!211`–`!273` (30) | `Ed\CampaignED` | `Ed\Missions\MissionNNN.eco` | 2 |
| `!311`–`!372` (24) | `Lc\CampaignLC` | `Lc\Missions\MissionNNN.eco` | 3 |
| `!TutorialUCS/ED/LC` | `TutorialUCS/ED/LC` | `…\Missions\Tutorial{UCS,ED,LC}mis.eco` | 1 / 2 / 3 |
| `!baseUCS`, `!baseED`, `!baseLC` | every campaign, each with its own script | ED: `Ed\Missions\base{X}script`, LC: `Lc\Missions\LCbase{X}script`, UCS: `Ucs\Missions\UCSbase{X}script` | the campaign's |

Full campaigns win over tutorials, and tutorials over demos (`CampaignED-Demo` registers `Mission211Demo`,
`baseEDscriptDemo`, …). `Find(level, campaign)` picks a campaign's own registration; this only matters for the base
worlds, and only the campaign's home base has goals. `Registrations` lists all of them (92 scripts on 82 levels).

Unregistered `!NNN` levels fall back to `\Missions\MissionNNN.eco` if one exists. `!225` and `!246` have no script.
Skirmish levels get a script only when `MissionContext.GameType` names a game type: `Single\HarvestAndKill` from
`Scripts\Gametypes\Single\` in a single-player skirmish, `Arena` from `Scripts\Gametypes\` in multiplayer (see
[Game types](#game-types-skirmish-and-multiplayer)). Their computer players run their `AIPlayers` script on their own
([Computer-player scripts](#computer-player-scripts-aiplayerseco)).
`MissionContext.ScriptPath` overrides everything.

### API

```csharp
var catalog = MissionCatalog.Build(fs);                  // build once per install
var rt = MissionRuntime.Create(world, fs, misFile, "!111", new MissionContext
{
    Catalog = catalog, Rules = parDatabase, Language = lan,   // loaded from fs when null
    LocalPlayer = 1, Difficulty = 1, Campaign = null, GameType = null, Log = Console.WriteLine,
});
rt.GoalsChanged += goals => ...;          // batched, at most once per tick
rt.MessageAdded += m => ...;              // MissionMessage(Tick, Kind Briefing|Console|MessageBox, TextId, Text, Speaker, Sound, Color)
rt.CameraRequested += c => ...;           // CameraRequest(Tick, Kind LookAt|Call|SavePosition|RestorePosition, X, Y, Delay, Player)
rt.EndMissionButtonChanged += on => ...;
rt.MissionEnded += o => ...;              // MissionOutcome(Tick, Won, Reason)
rt.PresentationRequested += p => ...;     // weather, ShowArea, ShowVideo, SelectUnit, artefacts, ... (Kind, Args, Text)
// every sim tick:
world.Step(); rt.Tick();
rt.PressEndMission();                     // the "end mission" button
```

State: `Goals`, `Messages`, `Artefacts`, `NextMissions`, `MissionTime` (ticks), `Outcome`/`Ended`, `Entry`, `Script`,
`LocalPlayer`, and the home-base stand-in's `Delivered`, `Hero` and `HeroSentToBase`. Diagnostics: `NativeCalls`, `UnimplementedNatives` (each one logged once, then counted; never thrown),
`Faults`, `RecordedValues`, `Report()`.

Text comes from `language.lan`. `translate*` ids are resolved, and `<%N>` placeholders are filled from the native's
int/string arguments. The speaker is taken from the briefing's "From:" line.

### `Tick()` order

1. On the first call, run `Initialize`. Before that, `Create` does the campaign bootstrap (see below).
2. Forward the sim events of the step that just ran:
   * `UnitDestroyed` raises event 12 (`BuildingDestroyed`) for structures and event 11 (`UnitDestroyed`) otherwise,
     with the unit handle;
   * `CreditsEarned` and `CreditsCollectedForShipment` add to the credits collected, `ResourcesShipped` to the money
     sent to base (in a world that does not ship, the collected credits stand in).
3. Fly the LC hero home if he waits at a landing zone while "hero back to base" is open (stand-in, see
   [Mission playability](#mission-playability)).
4. (Within the step's events) a vehicle on a mission artefact (`SimWorld.Artefacts`, checked every 11 ticks) raises
   `Artefact(number, player)`; a true result takes the artefact (see [Artefacts](#artefacts)).
5. Raise the timers: `TimerN` fires at `setTime + k·interval`.
6. Raise queued custom events.
7. Run the scheduler (`ScriptInstance.Tick`). A `ScriptFaultException` is recorded in `Faults` and stops the script;
   the game itself keeps running.
8. Run the scheduler of every computer-player script the mission loaded (`LoadScript`, by player; see
   [Computer-player scripts](#computer-player-scripts-aiplayerseco)). A fault stops only that script.
9. Raise `GoalsChanged` if any goal changed, then advance `MissionTime`.

Before the first tick, `Create` applies the campaign bootstrap, the carry-over, the per-level set-up fixes and the
home-base delivery, in that order. A game type instead runs its `Initialize` command, `Combo1..6` with the setup's
choices and the `RemoveUnits`/`RemoveResources` events (and step 1 does not run `Initialize` again).

### Handles and sim access

* **Handles:** units are passed as their sim ids. The mission object is `0x20000001`, players are `0x40000000 | p`, and
  0 is null. A method on null returns 0, matching scripts that guard with `IsLive` and similar checks. Transferred
  units are followed through a redirect map. Dead units still answer `GetIFF`/`GetIFFNumber`.
* **Sim additions:**
  * `SimWorld.Scripting.cs`: `AreHostile`, `ScriptSpawnUnit/Kill/Damage/SetHp/Remove/TransferUnit`, `ScriptUnitAt`,
    `ScriptUnitsNear`, `ResearchIdOf`, `ScriptGrantResearch`, `ScriptSetResearchEnabled`, `ScriptCopyResearch`.
  * `Simulation/Scripting/ScriptingState.cs`: per-player relations (directional; default enemy), building permissions,
    unit limits, statistics flags, script data/units, outcome and `MissionWon`.
  * `Simulation/Scripting/AiDirectives.cs`: everything the scripts tell the native AI (enabled, script, feature
    flags, platoon sizes and counts, attack frequency, enemy, assemble/defence points, attacks, main targets,
    preferred buildings). `Revision` increases on every change, so the AI can poll it.
* **Determinism:** no wall clock, sorted containers, id-ordered queries.
* `World.AutoVictory` is switched off, because the script decides the outcome.

### Campaign bootstrap for direct starts

A level started without its campaign (e.g. `--level=!111`) gets two things the campaign would have provided:

* **AI:** enabled for the campaign's AI players that are not local.
* **Research** (`ResearchBootstrap.PrerequisitesOfEnabled`):
  * the mode gates `RES_CAMPAIGN_ONLY` and `RES_SINGLE_ONLY` are granted to the campaign and MIS players;
  * every topic a script enables in its first tick gets its prerequisites granted, which stands in for the research
    done in earlier missions.
  * This is an approximation for direct starts. Missions started from the campaign page also get the campaign's
    carried research, research permissions, script data and money (see [Campaign runtime](#campaign-runtime-srcearth2150missioncampaigns)).

### Native coverage

* **Host support table:** 181 names, in three kinds:
  * 104 implemented (they change the sim or the mission state; `LoadScript` runs the computer-player script; since
    2026-10-22 also the game types' `ResourcesPerContainer`, `SetTimeDivider` and `SetPriceDivider`);
  * 26 presentation-only (they only emit an event);
  * 51 recorded (stored as values or AI directives).
* **Shipped mission-class scripts** (103 files, including demos and game types): they use 105 distinct
  non-helper natives at 8,397 call sites, plus 2,256 helper sites that the VM handles itself. None of these natives is
  missing from the host.
* **The 82 registered scripts** use 88 natives: 57 implemented, 10 presentation and 21 recorded (`GetAttacker` is
  implemented since the playability pass, see [Mission playability](#mission-playability)).

### Layers (underground)

Script coordinates carry a layer: 0 is the surface and 1 the underground (see [LND.md](LND.md#26-tunnel-u8-the-underground-layer)).
The host maps it onto the simulation's `Unit.Layer` (`SimWorld.Underground`). Any value other than 1 counts as the
surface, unless the table says otherwise.

| Native | Layer argument |
| --- | --- |
| `GetUnit(x, y, z)` | `z`; only entities on that layer count |
| `IsPointLocated(x, y, z)` | `z`; the layer's explored blocks (any other value answers 0) |
| `CommandMove/Patrol/AttackOnPoint/SetHarvestPoint(x, y, z)` | `z` is the target layer; the unit plans its way through tunnel entrances |
| `CommandEscort/Enter(unit)` | the target's layer |
| `CreateUnit(x, y, z, …)`, `CreateDefaultUnit(x, y, z)` | spawn layer |
| `ShowArea/HideArea(mask, x, y, z, range)`, `KillArea/DamageArea(mask, x, y, z, range)` | the layer's vision, or the units on it |
| `CreateArtefact(type, x, y, z, …)` | the artefact is picked up only by vehicles on its layer |
| `unit.GetLocationZ()`, `GetEntranceZ(unit)`, `GetPointZ(marker)` | return the layer |
| `LookAt(x, y, z, alpha, view, tunnel, …)`, `DelayedLookAt(…)` | **`tunnel`** picks the view layer; `z` is not a layer but the camera distance (6, 8 or 10 in every call), `alpha` the camera yaw (0 or 128) |

Usage in the mission scripts of `Update001.wd`:

* `GetUnit(…, 1)` or `GetUnit(…, GetPointZ(n))` in 11 scripts, e.g. `!215`, `!244`, and `!235`, which takes the LC UFO
  from layer 1.
* `CommandMove(…, GetPointZ(m))` and `CommandMove(…, unit.GetLocationZ())`.
* `IsPointLocated(…, 1)`.
* `CreateArtefact(…, 1, …)` in 9 scripts; for example, the four `NEASPECIAL2` of `!235` lie underground.
* `LookAt(…, 1)` in 7 scripts (`!113`, `!121`, `!122`, `!134`, `!214`, `!235`, `!244`), and
  `LookAt(…, unit.GetLocationZ())`.

The game switches its view (`LayerView.RequestLayer`) when a script's camera asks for a layer.

### Money and explored points

* **Economy scale** (resolved): `ResourcesLeftInMoney` uses the sim's refinery rate, 500 CR per container of 40 ore
  units by default (`SimWorld.CreditsForOre`), i.e. 12.5 CR per LND resource unit, which the mission data needs:
  * `!342` requires exactly 3,200 units × 12.5 + 10,000 starting money = 50,000;
  * `!211` needs 10,000 from 1,235 units.

  The "send N CR" goals of `!211`, `!311` and others check `ResourcesLeftInMoney() + GetMoney() + GetMoneySentToBase() < N`.
* **Money counters** [V]: `GetMoneySentToBase` (native 441, `0x5869A0`) reads the player's +364. In a mission area only
  `0x423BC0` raises it: the resource transporter's state machine (`0x556690`, state 6) calls it when it takes a load from
  a transport base or `LCBSR`. The home base's space port also books its "5000 ein/aus" there (category 14, `0x424603`,
  refunded at `0x424661`). `GetMoneyCollectedByNow` (442, `0x586970`) reads +308, the player's whole income: the refined
  credits, those kept for the transporter included (`0x423850`, `0x42685C`, `0x426A24`), the scripts' `SetMoney` and
  `AddMoney` (`0x586910`, `0x5868E0`), gifts from allies (`0x4CA760`), credit artefacts (`0x416849`, in the pickup
  `0x416710`) and deliveries into a receiving building (`0x423F10`). Credits loaded onto the unit transporter leave +308
  (`0x4C91F0`) and come back when it pays them out (`0x4C9220`). The host answers `MissionRuntime.MoneySentToBase`
  (what was shipped, in a world that ships to its home base; every refined credit in direct starts and in the home
  base's own world; no base script calls native 441, so that stand-in is never read there) and the refined credits
  (`CreditsEarned` plus `CreditsCollectedForShipment`).
* **`IsPointLocated`** [V]: natives 449/450 (`0x588130`, `0x5880A0`) test the player's bit in the explored mask of
  4 × 4 cell blocks per layer (`word_767F70`, 64 blocks per row, layer 1 from row 64). Sight clears the bits for good
  (`0x40ED90` on the surface, `0x40F650` underground), and so do `ShowArea` (`0x4D1560`) and the whole-map artefact
  (`0x46FBC0`); by the game's rules only `HideArea` sets them again. A layer other than 0 and 1, or a point outside the
  world's rectangle, answers 0. The host asks `SimWorld.IsPointExplored` (any explored cell of the block); LC `!333`'s
  prototype relies on a point staying located once the player's unit has moved on.

### Known gaps of the mission runtime

* **`GetMoneyCollectedByNow` counts the refined credits only**, not the scripts' `SetMoney` and `AddMoney`, gifts, credit
  artefacts and deliveries that the original's +308 includes. No effect: no shipped script calls native 442.
* **`HideArea`** ends script reveals but does not un-explore the area for `IsPointLocated`. No effect: no shipped script
  calls it.
* **`IsPointLocated` can answer 1 slightly early** at the edge of sight: the original explores whole blocks (`0x40CF20`),
  the port single cells, and one explored cell makes the block located.
* **`ShowArea`'s range:** the original takes it in cells and rounds it up to blocks of 4 (native `0x590E50`, `0x4D1560`);
  the port takes it in sight levels of 4 cells. The scripts pass 1 to 4, which is the point's block and the 8 around it
  in the original; the port reveals less than that at 1 (`!221`, `!264`) and more from 2 on. The original explores at the
  call; the port at the next vision update (`SimWorld.UpdateVision`), so `IsPointLocated` right after `ShowArea` in the
  same tick can still answer 0.
* **Partial loads:** the original's player can call the resource transporter for a store below a full load (command
  0x10E, `0x424CA9`; `0x423BC0` then takes what is there); by itself the base calls it at a full load only, as the port
  does. The port has no such command, so the rest of a store below one load never counts as sent.
* **AI directives** are recorded in `AiDirectives`; the native AI (`game/src/AI`) follows them (see ROADMAP.md,
  skirmish computer players). Building permissions and unit limits are stored; the computer players respect them,
  production does not enforce them for the human player.
* **Attacker tracking:** `unit.GetAttacker()` returns the sim's last attacker. Inside `UnitDestroyed` and
  `BuildingDestroyed` it returns the killer (`UnitDestroyed.KillerId`), and the dead unit and its killer still answer
  `GetIFFNumber`.
* **Unit transfer re-creates the unit:** `GiveAllUnitsTo` and `ChangePlayer` give it a new id, because
  `Unit.Owner` is init-only.
* **Presented by the game** (`game/src/World/MissionBridge.cs`): mission videos (`ShowVideo`, over the paused game
  when converted, skipped otherwise), artefacts (`ArtefactPresenter`, from the simulation's) and weather (`Rain`, `Snow`, `Storm`, `Wind`,
  `MeteorRain`, `Meteor`, `Lighting`: simulation fronts and strikes since 2026-10-22, shown by the environment controller and
  `SuperWeaponPresenter`; no campaign mission calls the last four).
* **Fog of war:** `ShowArea(iFFMask, x, y, z, range)` reveals the area to the players in the mask (bit per player) for
  10 seconds (`SimWorld.ShowAreaTicks`; scripts that track something repeat the call, e.g. `!264` every 5 seconds),
  with `range` read in sight levels of 4 cells like the rules' `SightRange` (see [PAR.md](PAR.md#sight-fog-of-war));
  the original takes it in cells (see `ShowArea`'s range above).
  `HideArea` ends reveals at that point; `unit.IsVisible(target)` asks the simulation's vision.

### Mission playability

Can every campaign mission be won? Audited on 2026-10-16 from the scripts (lifted with `eco_disasm.py --pseudo`), the
levels (`lnd_mis.py`) and headless runs (`tests/Earth2150.Mission.Tests/MissionPlayabilityTests.cs`: the audit test
prints every mission's goals, the features its script relies on, the stand-in deliveries and the artefacts, and flags
missions that start in contact with an enemy).

**What the missions rely on beyond the basics** (goals, briefings, timers, `IsPointLocated`, unit and building counts,
money sent to base, diplomacy, research and building permissions, which all worked, bar gaps in `IsPointLocated` and
the money sent to base that are fixed since: [Money and explored points](#money-and-explored-points)):

| Feature | Missions | State |
|---|---|---|
| Artefacts (`CreateArtefact`, event `Artefact(number, player)`) | UCS 124, 132, 141, 143; ED 211, 212, 214, 222, 231, 233, 235, 243 | The simulation checks every 11 ticks for a vehicle on the artefact's cell and layer, any player's; the runtime raises the event and a true result takes the artefact, as in the original ([Artefacts](#artefacts)). The scripts check the player and return false for anyone else, so a computer unit walking over one leaves it lying (2026-10-22; before, only the local player's units could take them). Shown with the rules' mesh (`NEASPECIAL1` → `NEALOC`, `NEASPECIAL2` → `NEAALIEN1`), turning, bobbing and glowing on its layer, appearing once seen and flashing away when taken (`ArtefactPresenter`). 12 of the 17 calls lie underground (z = 1); every such map has a tunnel entrance or gives the player a builder with an entrance it may build (checked by a test) |
| `ShowVideo` | UCS 121, 123, 143; ED 223, 244, 262; LC 333, 354, 361, 362 | Played over the paused game by `CutsceneSequence` when converted, skipped otherwise ("Cutscene CS212: not converted; skipped"); not replayed while a save loads |
| The LC hero (`GetScriptUnit(0)`, `IsInWorld(GetWorldNum())`, goal `translateGoalHeroBackToBase`) | LC 312, 314, 321, 322, 331, 333, 334, 341, 352, 353, 354 | **Was blocked**: script unit 0 was null, so every goal that needs the hero failed. Now a stand-in (below) |
| Units from the home base (the mission starts with a landing zone only) | ED 271, 272; LC 312, 314, 331, 342, 344, 353, 354; UCS 123 (a base without units) | **Was blocked**: nothing to build or fight with. Now a stand-in (below) |
| A builder (a landing zone and units, but no builder) | UCS 121, 124, 141, 142, 143; ED 234, 235, 241, 252, 254 | UCS 141's artefact lies underground and the map has no entrance: **was blocked**, now a stand-in builder |
| `GetAttacker` in `UnitDestroyed` | ED 253, 261 | **Was blocked**: it always returned 0, so the second goal never opened. Now implemented from the sim's attacker tracking |
| `SetAlly` called one way only | ED 264 (the guide); LC 312, 323 (escorting LC players), 341 (Neo) | **Was blocked or broken**: the partner stayed an enemy and attacked. An alliance is now mutual |
| Teleporters (`UCSBTE`) | UCS 113, 122, 134 ("Teleport testen") | Simulated (`SimWorld.Teleport`, PAR.md "Teleporters"): the levels link each teleporter to its partner, a vehicle sent onto the home teleporter's pad comes out beside point 2, and the goals complete that way (`TeleportMissionTests`, 2026-10-22). The scripts use no teleport natives: they wait for the mech near point 2, which driving there also reaches |
| Final evacuation money (`GetMoneySentToOrbit`) | UCS 165, 171, 172; ED 271–273; LC 363, 371, 372 | From the campaign carry-over (campaign tests); a direct start asks for 0 CR |

**Stand-ins and fixes.** All are deterministic: they run before the script's first tick or on sim ticks, so saves and
replays repeat them.

* **Home-base delivery** (`MissionRuntime.HomeBase.cs`, `MissionContext.HomeBaseDelivery`): on where no home base
  runs alongside (direct `--level` starts, free play, `--base-world=off`); off where it does, and units come by
  transporter. A mission whose local player owns a landing zone but no mobile unit gets the home base level's starting
  units next to the zone, as placed on `!baseUCS`, `!baseED` and `!baseLC`: UCS `UCSUBU1`, `UCSUOH1` and 3 × `UCSUSL1 #
  UCSWTCH1`; ED `EDUBU1`, 2 × `EDUOH1 # EDSCA1` and 3 × `EDUST1 # EDWCA1`; LC 5 × `LCULU1 # LCWSR1`. A mission with a
  landing zone and units but no builder gets a UCS or ED builder. LC has no builder vehicles: it orders its buildings
  from the side's own panel whatever is selected (`GameHud.LcBuildPanel`, issue #14), so a mission with nothing but a
  landing zone can still build. The HUD log says "Transporter von der Basis gelandet: N Einheiten".
* **The LC hero.** An LC mission whose script reads script units gets `LCUHERO # LCWHERO` next to the landing zone
  (without one, next to the player's start position) as script unit 0 (on `!baseLC` he stands on marker 0, which the
  base script stores as script unit 0). While a `translateGoalHeroBackToBase` goal is open, the hero is flown home once
  he stands still within 2 cells of an own landing zone for 3 s. He is removed from the world, so `IsInWorld` turns 0.
  The HUD log explains it when the goal opens ("Bringen Sie den Helden zur Landezone: dort wird er zur Hauptbasis
  geflogen.") and confirms the flight ("Der Held wurde zur Basis geflogen.").
* **`SetAlly` is mutual.** `SetEnemy` and `SetNeutral` stay directional: the scripts call them both ways and use
  one-sided neutrality on purpose (e.g. `!312`). In the original the three natives send the diplomacy commands a player
  gives in the alliance window (471 `SetAlly` → 0x11F, an offer; 472 → 0x11E; 473 → 0x11D; 0x586AF0-0x586C8F), so
  `SetAlly` towards a computer player is answered by its RejectAlliance bit and towards a human waits for an answer the
  campaign never shows (the messages are off with two worlds). The port keeps the scripts' alliances immediate and
  mutual (see ROADMAP.md "Diplomacy").
* **Set-up fix for `!244`** (`MissionRuntime.Fixups.cs`). The MIS places the ion cannon prototype and its escort in
  the tunnels among 32 UCS units of player 4, which the script never addresses. With the default enmity they destroyed
  the escort in one second and the prototype within five, and the mission was lost at tick 100. Player 4 now starts
  neutral to the ED player; the LC units in the tunnels and the UCS AI on the surface stay enemies.
* `GetAttacker` (see Known gaps of the mission runtime) and the artefact presentation, as above.

**Per mission.** Goals are given as the German install names them. *OK* = winnable with the runtime as it was;
*fixed* = could not be won and now can; *stand-in* = winnable through a stand-in above. "Tested" = played through
its goals headless with scripted orders; "reachable" = the goal conditions were checked.

| Mission | Goals | Relies on | State |
|---|---|---|---|
| UCS 111 | find resources; send 20,000 CR | point located, money sent | OK, tested (ore field located, two missions unlocked, money goal reachable) |
| UCS 112 | defend the base for 2 days | `Timer2` after 32,766 ticks | OK, tested (won) |
| UCS 113 | test the tunnel teleporter; test the long-range teleporter | a unit underground and back; reach point 2 | OK, tested (the tunnel lift, then the mech of point 1 teleported beside point 2) |
| UCS 114 | find resources; send 30,000 CR | money sent | OK |
| UCS 121 | contact the mechs; destroy all ED forces | `ShowVideo CS111` | OK (+ builder) |
| UCS 122 | test the tunnel entrance; teleport; destroy the test mech | `ChangePlayer` | OK, tested up to the teleport (the given teleporters keep their link) |
| UCS 123 | destroy all ED forces | `ShowVideo CS112`; a base without units | stand-in (home-base units) |
| UCS 124 | find the plans in time; destroy the hackers' base | artefact | fixed (artefact shown), tested (+ builder) |
| UCS 131 | destroy the enemy forces | | OK |
| UCS 132 | find the prototypes; destroy the ED base | underground artefact, via the ED base's entrance | OK, reachable |
| UCS 133 | destroy the enemy; defend three civilian factories | | OK |
| UCS 134 | test the teleport | | OK, tested (there and back through the pair) |
| UCS 141 | load the LC base computer's data | underground artefact, no entrance on the map | stand-in (the builder digs in), reachable |
| UCS 142 | secure the meeting with the LC; protect the LC unit | `ChangePlayer` | OK (+ builder) |
| UCS 143 | defend the LC base; destroy the ED forces; secure the power shield artefact | artefact, `ShowVideo CS110` | OK, reachable |
| UCS 144, 151, 152, 153 | destroy ED base and units / Neo's HQ / defend / ED and LC forces | | OK |
| UCS 165, 171, 172 | supply the rest of the evacuation money | campaign money | OK (campaign tests) |
| ED 211 | find resources; 20,000 CR; enemy units and base (optional: build a landing zone, fly in two ore transporters) | artefact unlocks a mission | OK, tested (points, enemy located, artefact → next mission) |
| ED 212 | locate enemy troops; find and destroy the base | artefact unlocks a mission | OK, tested (won) |
| ED 213 | find the missing platoon; the enemy; the mine; 10,000 CR | | OK |
| ED 214 | reach the Russian base; search the tunnels; the central computer; 50,000 CR | underground artefact, `EDBEN1` enabled | OK, reachable |
| ED 215 | escort the Gruz; three research centres; the laser prototype | `ChangePlayer` | OK |
| ED 221, 224 | mechs and LC base / three bases | | OK |
| ED 222 | load the main computer's data; destroy the base | underground artefact, no entrance (the builder digs in) | OK, reachable (capture) |
| ED 223 | destroy the base; 100,000 CR | `ShowVideo CS210` | OK |
| ED 231 | the research facility; search the alien base | underground artefact, UCS entrance | OK, reachable |
| ED 232, 234, 241, 242 | 100,000 / 100,000 / 50,000 / 50,000 CR | money | OK (234, 241 + builder) |
| ED 233 | three data stores; back to the landing zone | a spy; underground artefacts; UCS entrances | OK, reachable |
| ED 235 | find the UFO; four energy cells; back | underground artefacts | OK, reachable (+ builder) |
| ED 243 | load the LC base computer's data | underground artefact, UCS entrances | OK, reachable |
| ED 244 | escort the prototype to the landing zone | `ShowVideo CS212`; the prototype must live | fixed (set-up fix), tested (survives; video skipped) |
| ED 251, 252, 254, 263, 265 | convoy and UCS base / enemy bases | | OK (252, 254 + builder); 251 tested in the game with the escort order (QA `escortmission`: goal reached after 5:50, the convoy whole) |
| ED 253 | destroy the UCS base; the LC base | `GetAttacker` | fixed |
| ED 261 | destroy the UCS base; all tribal units and buildings | `GetAttacker` | fixed, tested (the goal opens after a kill) |
| ED 262 | destroy all silos and buildings | `ShowVideo CS211` | OK |
| ED 264 | follow the guide to the ore; 50,000 CR | one-sided `SetAlly` | fixed, tested (no hostility) |
| ED 271, 272 | supply the rest of the evacuation money | landing zone only | stand-in (home-base units), tested |
| ED 273 | the same | | OK |
| LC 311, 313 | find resources; 20,000 CR | | OK, tested (311) |
| LC 312 | pass all tests; the hero back to base | hero, landing zone only, one-sided `SetAlly`, `ChangePlayer` | fixed (hero, units, alliance), tested (won) |
| LC 314 | bring the alliance documents to the UCS base; the hero back | hero, landing zone only | fixed, tested (won) |
| LC 315 | destroy the ED research station | | OK |
| LC 321 | destroy all ED buildings; the hero back | hero | fixed |
| LC 322 | meet the UCS convoy; escort it (66 %); the hero back | hero | fixed |
| LC 323 | pass all tests | one-sided `SetAlly`, scripted escape | fixed (alliance). The script ends it as failed by design (`SetGoalState(0, 2)`, `EnableEndMissionButton(1, 0)`) after unlocking the next mission, so accepting the defeat continues the campaign |
| LC 331 | meet the convoy; escort it (100 %); the hero back | hero, landing zone only | fixed |
| LC 333 | stop and destroy the prototype; the hero back | hero, `ShowVideo CS312` | fixed |
| LC 334 | 50,000 CR; the hero back | hero | fixed |
| LC 341 | escort Neo; destroy the UCS buildings; the hero back | hero, one-sided `SetAlly` | fixed |
| LC 342, 344 | 50,000 CR / destroy the ED buildings | landing zone only | stand-in (units); buildings from the side's panel |
| LC 343, 351 | ED units / ED and Neo's bases | | OK |
| LC 352 | kill Neo; the hero back | hero | fixed |
| LC 353 | escort Neo; destroy the UCS base; the hero back | hero, landing zone only | fixed |
| LC 354 | destroy the UCS base; the hero back | hero, landing zone only, `ShowVideo CS310` | fixed |
| LC 361, 362 | eliminate the ED / UCS traitors and troops | `ShowVideo CS311` | OK |
| LC 363, 371, 372 | supply the rest of the evacuation money | campaign money | OK |

Summary: of the 76 campaign missions, 21 could not be won before: the 11 LC hero missions, 5 more that start with a
landing zone only (ED 271, 272; LC 342, 344; UCS 123's base without units), UCS 141, ED 244, 253, 261 and 264. LC 323's
allies attacked the player, and no artefact was visible. All of them can now be played through. Open: a check of
the stand-ins in real fights (the headless tests have no weapons); escort routes that rely on units reaching exact
cells (`DistanceTo(...) != 0`), which a crowded cell can stall; and the original's default diplomacy (the remake
keeps "enemy unless set" and patches `!244`).

## Computer-player scripts (`aiplayers\*.eco`)

The seven `player`-class scripts configure the built-in AI and nothing else. The remake runs them with the interpreter
(`src/Earth2150.Mission/AiPlayerScript.cs`) and feeds their calls into `AiDirectives`, which the native AI reads
(see [roadmap/ai.md](../roadmap/ai.md), skirmish computer players).

### Who loads which script [H, read from `Earth2150.exe`]

* **Campaign missions** call `LoadScript("single\\singleEasy|singleMedium|singleHard")`, mostly by
  `GetDifficultyLevel()` (68 scripts, all in state 0 except the LC tutorial). These names already exist in the 1.0
  builds, before skirmish was added. No script names `Easy`, `medium`, `hard` or `Expert`.
* **The `LoadScript` native** (code at `0x58D4C0`, registered in the native table) prefixes `Scripts\AIPlayers\`,
  appends `.eco`, loads and instantiates the script, stores it in the player's AI object (`+0x2C8`) and then calls the
  scheduler (`0x6CE4F0`) once for the new instance. State 0 therefore runs inside the `LoadScript` call, and the
  mission's own AI calls right after it override the script's values (Mission222 does this for its guard slot).
  The console command `AI.LoadScript world,player,name` (`0x58DB80`) does the same.
* **Skirmish and multiplayer setup** (the dialog at `0x63D000`, which serves both modes; a flag picks the mode): the
  computer-player types come from resource string 6150, `AIPlayers\*.eco`, in both modes. Game types come from 6147
  `GameTypes\%s.eco` with `*` in multiplayer, or 6148 `GameTypes\Single\%s.eco` in single-player skirmish. The pattern
  is not recursive, so the list holds `Easy`, `Expert`, `hard` and `medium`, shown by their WD name ids (Leicht,
  Expert, Schwer, Mittel). There is no `AIPlayers\Single\` pattern: **skirmish computer players run the multiplayer
  scripts** at every level, and the `Single\single*` ones are the campaign's.
* **Defaults** (AI object constructor at `0x578C80`): both feature masks start at `0xFFFFFFFF` (every feature on), and
  no script is loaded.

### What the scripts set [V, from the bytecode]

| Script | Tank platoons (size × offensive + defensive) | Helicopters | Ships | Attack frequency | Features off | Other |
|---|---|---|---|---|---|---|
| `Single\singleEasy` | 3 × 1 + 3 | 3 × 1 + 1 | 3 × 1 + 0 | 800 | rush, upgrade cannons | |
| `Single\singleMedium` | 4 × 3 + 4 | 4 × 2 + 2 | 4 × 2 + 0 | 400 | rush | |
| `Single\singleHard` | 6 × 4 + 4 | 6 × 4 + 3 | 6 × 4 + 0 | 400; from tick 6001 a loop: 20 for 201 ticks, then 800 for 6001 ticks | | |
| `Easy` | 3 × 1 + 3 | 3 × 1 + 1 | 3 × 1 + 0 | 400 | rush, upgrade cannons, super attack | top-up, no unit limit |
| `medium` | 4 × 5 + 2 | 4 × 2 + 1 | 4 × 2 + 0 | 400 | rush, super attack | top-up, no unit limit |
| `hard` | 6 × 5 + 2 | 6 × 2 + 1 | 6 × 2 + 0 | 400; from tick 6012 a loop: 5 for 601 ticks, then 800 for 6001 ticks | super attack (with an odd IFF number only) | top-up, no unit limit |
| `Expert` | 6 × 4 + 1, by side number: 2 offensive (1, 6), 0 defensive (2, 7), 5 defensive (3, 8), platoons of 3 (4, 9) | 6 × 4 + 1 (8 per platoon for 4, 9) | 6 × 1 + 0 | as `hard`, but 20 for 201 ticks and 800 for 5001 | | top-up, no unit limit, research |

* Every script first sets the player's name by race and side number (`translateAINameEasyUCS1` …).
* **Top-up:** the multiplayer scripts' second state (10 ticks after the first) adds `20000 − money` when the player
  has less than 20 000 credits, once, and calls `EnableMilitaryUnitsLimit(0)`. The game types set the start money
  first (`DestroyEnemyStructures`: 25 000), so the top-up matters only for lower start money or money spent in the
  first half second. The game types' unit limit (`SetMilitaryUnitsLimit`) does not bind computer players.
* **Expert's research:** `AddResearch` for 9 ammunition topics of all races (`RES_MCH2-4`, `RES_MSR2-4`,
  `RES_MMR2-4`) plus 12 for UCS, 17 for ED or 5 for LC (chassis and ammunition upgrades): 21, 26 or 14 topics.
* Times are scheduler ticks (20 per second at normal speed); a state that returns `d` runs again after `d + 1` ticks.

### Feature bits

The SDK lists `EnableAIFeatures` flags in an order that matches every value seen in the scripts and both composites
(`aiBuildBuildings` = 0x7080C90, `aiBuildSpecialUnits` = 0xF8000), one bit each from 0x10 [H for the bits no script
uses, V for the others]:

| Bit | Flag | Bit | Flag |
|---|---|---|---|
| 0x10 | build mines and refineries | 0x10000 | build repair units |
| 0x20 | build harvesters / container transporters | 0x20000 | build shadows (never runs in the original, see PAR.md "Stealth and detection") |
| 0x40 | keep them working | 0x40000 | build screamers (ED: `EDUOH1 # EDSCREAMERn`) |
| 0x80 | build supply centres | 0x80000 | super attack (mass-destruction weapon) |
| 0x100 | build supply units | 0x100000 | AI enabled |
| 0x200 | send supply units | 0x200000 | build ground units |
| 0x400 | power plants | 0x400000 | build ships |
| 0x800 | research centres | 0x800000 | build helicopters |
| 0x1000 | choose research | 0x1000000 | civil vehicle factory |
| 0x2000 | defend (send defensive platoons) | 0x2000000 | military factory |
| 0x4000 | attack (offensive platoons go out) | 0x4000000 | shipyard, in answer to an enemy one [M, SDK only] |
| 0x8000 | build builders | 0x10000000 | rush: attack with half-full platoons, defenders along (see below) |
| | | 0x20000000 | upgrade cannons |
| | | 0x40000000 | defence towers |
| | | 0x80000000 | reject alliance offers |

RejectAlliance [V]: an offer of an alliance to a computer player is answered at once (0x576EE0): yes from another
computer player, from a human only while 0x80000000 is off (0x580320 tests it). It starts on with every other bit and no
shipped script clears it, so computer players turn human offers down (ROADMAP.md "Diplomacy").
`SetAllowGiveUnits` / `SetAllowGiveMoney` (1227, 1233) [V]: player+0x224 and +0x228, on from the player's constructor
(0x46BC79), checked on the giver of units (0x4CA671) and credits (0x4CA76B); Arena turns the units off, MoneyMoneyMoney
the credits, both for every player in Initialize.

`EnableAIFeatures2` in the same way: 0x2 towers next to heavily attacked buildings [V], 0x4 build near the start
point, 0x8 sappers mine the area, 0x10 the AI picks its enemy itself [H], 0x20 other computer players count as neutral
[V, the Arena game type turns it off], 0x80000000 send the result to EarthNet [V].

**Production [H, read from `Earth2150.exe`]:** the AI object keeps six platoon lists (offensive and defensive, for
tanks, helicopters and ships; arrays at `+0x14C` to `+0x1B0`) and the three platoon sizes (`+0x140` tanks, `+0x144`
helicopters, `+0x148` ships, 10 each until a script sets them; the attack frequency at `+0x2A4` starts at 200 ticks).
Its production routine (`0x582600`) handles the three kinds in turn while the kind's bit is on (0x200000, 0x800000,
0x400000): it adds up the free places (size minus members) of its platoons, skipping those with a state flag set
(probably the ones out attacking [M]), compares that with the units of the kind already queued, and queues more only
when places are free. The army is therefore bounded by the platoons; money beyond that stays in the bank. A new unit (`0x583BF0`) goes to the open offensive or defensive
platoon of its kind, whichever has fewer members (the defensive one on a tie); a platoon is open while it has room and
no state flag, and partly filled platoons are filled before empty ones (`0x583AA0`).

**Attack routine [H, read from `Earth2150.exe`]:** the AI's tick (`0x5822C0`) runs the computer-player script's
scheduler, and calls the attack routine (`0x57F040`) when the game tick modulo the attack frequency is 50. A frequency
of 50 ticks or less never gets there: the 20 and 5 that Hard's scripts set for 10 or 30 seconds every 5 to 5.5
minutes pause its attacks instead of speeding them up (whatever the script authors meant). The routine needs aiControlOffense
and an enemy (below), then attacks when the first offensive platoon of tanks, ships or helicopters has at least its
platoon size in members (half of it with aiRush), with a 1 in 8 chance (three bits of its random number must be 0, `0x57F162`; always with aiRush). It sends every offensive
platoon that has members, and with aiRush every defensive platoon as well, and marks them as out attacking. Its target
search looks at the main target list first, then at the enemy's buildings of the preference list's types. Other
periodic tasks run every 200 ticks at fixed phases (aiUpgradeCannons at phase 65).

**Enemy choice [M, read from `Earth2150.exe`]:** the AI's enemy-choice routine (`0x57E850`) runs when bit 0x10 of the
second mask is on (the default), keeps the current enemy while it is valid, and otherwise picks one at random (the
engine's own random generator) among the other players whose player kind (`+0x48`) is not 2, which by its other uses
is most likely "computer". A player of kind 2 it meets instead gets a message that looks like a neutrality offer when
bit 0x20 (other computer players neutral) is on, again the default. A global switch (`0x9DA98C`, read only here)
reverses the choice to kind-2 players. Read this way, the original's computer players fight the human players and
leave each other alone unless the game type clears 0x20 (Arena does). The remake deliberately lets its computer players
fight every opponent (see ROADMAP.md).

Notes from the SDK pages: `aiUpgradeCannons` is about better weapons (in the executable the AI re-arms its buildings,
see [PAR.md](PAR.md#the-computer-player); the repair unit script's `CallUpgrade` is separate); `SetPointToAvoid` and
`SetPointToQuarter` are documented as not implemented; `AddToPreferenceList(buildingType)` fills, in the executable,
the second list of the target search above; the attack frequency is a limit, and the AI holds an attack back while it is
short of units. No shipped script uses the preference list, guard, avoid or quarter points, main targets or
`EnableAIFeatures2` bits 0x4–0x10.

### Unit scripts of computer players (`units\Ai\*.eco`) [M]

Ten scripts (builder, carrier, civil, harvester, helicopter, platoon, repairer, sapper, supplier, tank) next to the
player's versions in `units\`. They are the same work cycles, shorter: the tank script has no hold-position or
withdraw modes, engages the nearest enemy or its attacker (`FindClosestEnemy`, `GetAttacker`), fires at aircraft when
its cannon can, and asks for supply when its ammunition runs low (`CannonRequiresSupply`, `GetAmmoCount`). The
repairer can refit weapons on command (`CallUpgrade`; the computer player never gives it), the sapper lays mine fields
(`AddMineArea…`), the platoon script leads formations. Nothing names them: the player's script list reads `Units\*.eco`,
which is not recursive. The engine assigns the defaults by GUID: see [Combat unit
scripts](#combat-unit-scripts-tank-advancedtank-aitank-helicopter). The remake runs no unit scripts; its simulation
follows the combat scripts' rules natively (`SimWorld.Behaviour`).

## Combat unit scripts (Tank, AdvancedTank, Ai\Tank, Helicopter)

Read from the 2.8.7 bytecode (`Update001.wd`, decompiled with `tools/re/eco_disasm.py`) and `Earth2150.exe`; the SDK
pages were used for the natives' meaning only. The remake implements these rules in `SimWorld.Behaviour`
(`Units.UnitBehaviour`, tests in `BehaviourTests`).

### Which script a unit runs [V]

Every WD entry under `Scripts\units\` carries a GUID. `Earth2150.exe` holds two tables of ten script GUIDs at
`0x748D48` (human players: `eaeaeaea-5021-5021-0000-0000000000NN`, NN = 00 tank … 09 platoon) and `0x748DE8` (computer
players: `…01NN`, the `units\Ai\` scripts). `units\AdvancedTank`, `SimpleTank`, `TankHoldPos`, `TankLightsOff` and
`CivilLightsOff` have GUIDs the executable never references: the player reaches them only with "Skript ändern"
(`SpecialChangeUnitsScript`, Alt+S). So a human player's tank runs `units\Tank` ("Gefechtseinheit (Normal)") and a
computer player's `units\Ai\Tank`; aircraft run `units\Helicopter` / `units\Ai\Helicopter`.

| Script (name) | Settings (members) | Defaults |
|---|---|---|
| `units\Tank` "Gefechtseinheit (Normal)" | `SetMovementMode` (m_48): "*Feind folgen", "*Feste Position"; lights | follow enemy |
| `units\TankHoldPos` "(Position halten)" | as Tank | hold position, withdraw locked |
| `units\SimpleTank` "(Anfänger)" | none: never moves for enemies, fires at the nearest in range | |
| `units\AdvancedTank` "(Profi)" | `SetAttackMode` (m_4C): "*Feuer frei!", "*Verteidigung", "*Feuerpause"; `SetMovementMode` (m_48): "*Feind folgen", "*Gebiet halten", "*Feste Position"; `UserOneParam1` (m_50): "*Nächstes Ziel", "*Schwächstes Z."; `UserOneParam2` (m_54): "*Kein Rückzug", "*RZ: Munition", "*RZ: HP 50%", "*RZ: HP 25%"; order `UserNoParam0` "Rückzug" ("Sofort zurück!") | all first values (Initialize zeroes them) |
| `units\Ai\Tank` | none (lights hidden) | |
| `units\Helicopter`, `Ai\Helicopter` | `SetMovementMode`: follow / hold; `SetAttackMode` (m_58): "*Dyn. Angriff", "*Stat. Angriff" | follow, static (Initialize sets 1) |

Orders of the human tank scripts: Stop, Move, Attack, `AttackOnPoint` (hidden: the attack button on the ground),
`HoldPosition` (H: Stop plus "Feste Position", `ChangedCommandValue`), Patrol, Escort, Enter, SendSupplyRequest.
`Ai\Tank` has Stop, Move, Attack, AttackOnPoint, Enter and SendSupplyRequest only; the helicopters have no patrol or
escort. The default key table (`0x7422A8`) binds HoldPosition H, Escort E, Record R, QuickRecord Caps Lock, Repeat Z,
Execute X, SetLights L, ChangeUnitsScript Alt+S (DIK codes, physical keys); Patrol and Retreat have none.

### Rules [V unless marked]

* **Idle (S0, every 20 ticks):** the target is `FindClosestEnemyUnitOrBuilding(5)` (ground and water units in the
  unit's sight, a building only when there is none; `7` adds aircraft for anti-aircraft weapons), else `GetAttacker()`
  (then `ClearAttacker`). Ion cannons (`GetCannonType(0) == 12`) take the first not disabled target of the sorted
  `BuildTargetsArray`. Artillery (`GetCannonType(0) == 7`) does nothing idle in Tank and AdvancedTank (not in Ai\Tank).
  With a target the script stores its position (m_1C, the anchor) and chases (S4).
* **Chase (S4):** beyond `Distance(anchor, here) > 12` (Tank, Ai\Tank; AdvancedTank only on "Gebiet halten" with `> 8`;
  helicopters `> 18`) it drops the target and drives back (`SetCannonFireMode(-1, 1)`: the cannons fire on their own on
  the way). `Distance` (`0x537110`) is largest + smallest / 2 of the cell differences. When the target dies it takes the
  next one (S0's search, then the attacker); with none it drives back when `Distance > 0` (AdvancedTank only on
  "Gebiet halten"; on "Feind folgen" it stops where it is), else idles. `func_012d` closes in, turns for a bad alpha and
  moves aside for a bad beta or a blocked line.
* **Feste Position (S1):** `AllowScriptWithdraw(0)`; target by `FindTarget(13, enemy, nearest, any)` (Tank) or the
  AdvancedTank choice, then the attacker; it fires only when `IsTargetInCannonRange == inRangeGoodHit`, turns for a bad
  alpha and otherwise drops the target. It never moves.
* **Fire modes (AdvancedTank):** "Verteidigung" skips the search and takes only `GetAttacker()`; `OnHit` with no target
  fires back at once (`CannonFireToTarget(-2, attacker)`), also on the move (S3). "Feuerpause" does nothing idle. Both
  keep the cannons out of automatic mode (`OnCannonFoundTarget` returns 1). Patrol and escort search on every mode.
* **Target choice (AdvancedTank):** "*Schwächstes Z." uses `FindTarget(13, enemy, findWeakestUnit = 2, any)` (fewest hit
  points [H]: the SDK separates it from `findSickestUnit`, the lowest share of MaxHP); on hold position a target not in
  reach is replaced by `FindTarget(…, nearest, …)`.
* **Retreat (AdvancedTank):** "RZ: Munition" on `OnCannonNoAmmo`; `OnHit`: `MaxHP > 4 × HP` for both HP modes,
  `MaxHP ≥ 2 × HP` for "RZ: HP 50%"; the order "Rückzug" too. S10: when m_34 is 0 it looks up `FindClosestEnemy()`; none:
  stop, idle; else `CallMoveToPoint(2·here − enemy)` (as far beyond as the enemy is before it). m_34 counts state cycles
  (mod 16) while moving and is 0 when standing, so it looks again when it stops or after 16 cycles; every hit resets it.
  It does not head for a base or a repair unit.
* **Computer players (Ai\Tank):** the attacker first (S0 and S4), then the closest enemy; the same 12-cell leash. With
  `OnCannonNoAmmo` of a supply weapon, or `OnHit` with `GetAmmoCount() == 0` and a supply weapon, it flees like S10
  (every 100 ticks when standing) until no enemy is in sight. `Attack` is refused with nothing in its supply weapons or
  against a helicopter it cannot hit.
* **Patrol (S7):** A = where the order was given, B = the target; `CallMoveToPoint(B)`; whenever it stands it drives to
  the other point; enemies met are chased without a limit (`func_012d`), then it goes on.
* **Escort (S8):** the offset `here − escorted` clamped to ±2 per axis; every cycle it drives to escorted + offset
  unless it is there (`Distance ≤ 0`); enemies met are chased, then it returns; when the escorted unit dies it stops
  and takes its next order.
* **AttackOnPoint (S6, `func_003b`):** out of the first cannon's reach (or the line blocked) it drives to the point; in
  reach it stops, turns for a bad alpha and calls `CannonFireGround(-1, x, y, z, 1)` each cycle: one shot of every
  cannon per 20 ticks, for ever.
* **Helicopter attack modes:** static flies into reach and hovers; dynamic (`func_0083`) flies 7 cells past the target on
  its main axis, then low over it to the far side, and repeats (the remake: runs over the target to points 7 cells
  past it on alternating sides [M]).
* **Order lists:** `NextCommand(status)` ends every command (states S3, S5, S8 call it; Patrol and AttackOnPoint never
  do, so a list stops there). The interface records orders (`translateShortcutRecord` "Befehle aufzeichnen",
  `QuickRecord` "Schnellaufzeichnung (gedrückt halten)"), plays them back (`Execute`) and loops them
  (`translateInterfaceOrderListRepeat` "Wiederholen"); tips.htm: R, then the points, the repeat icon, X [V: text].

### In the remake (`SimWorld.Behaviour`)

* `UnitScript` per unit: `Auto` (the owner's default: `Computer` for players that registered as computer players,
  `SimWorld.SetComputerPlayer`, else `Normal`), `Normal`, `Advanced`; the settings above, carried with the unit
  (`EntitySnapshot.Stance`) and their state in world snapshots (`EntityActivity.Script`: anchor, engagement, patrol,
  escort, ground fire, retreat, order lists). `TankHoldPos` and `SimpleTank` are Normal on "Feste Position";
  `TankLightsOff` is Normal with the lights off at the start not modelled (the lights button: `SetStanceCommand` with
  `StanceKind.Lights`, every vehicle; issue #54).
* Orders: `HoldPositionCommand`, `PatrolCommand`, `EscortCommand`, `FireAtPointCommand`, `RetreatCommand`,
  `SetStanceCommand`, `RecordOrdersCommand`, `ExecuteOrdersCommand`, `SetOrderRepeatCommand`, and `OrderQueue` (Now,
  Append, Record) on Move, AttackMove, Attack and the new orders. The mission natives `CommandPatrol`,
  `CommandHoldPosition`, `CommandEscort` and `CommandAttackOnPoint` issue them (no shipped mission script calls them).
* Not modelled: `AllowScriptWithdraw` (units holding their position are still pushed aside by others),
  moving aside for a blocked line (`func_012d` bad beta / bad hit), platoons.

### In the remake

* `AiPlayerScript` loads `Scripts\AIPlayers\{name}.eco` and runs its first state at once (`Start`), then one
  scheduler tick per simulation tick. Script state lives with the world's tick: every lockstep peer and every replay
  runs it the same way.
* Missions: `LoadScript` records the name, enables the AI and starts the script through `MissionRuntime.LoadAiScript`
  with the mission host; `MissionRuntime.Tick` steps it right after the mission script.
* Skirmish (no mission script): `SkirmishAI.StartSkirmishScript` runs `Easy`, `medium`, `hard` or `Expert` for Easy,
  Normal, Hard and Expert (`AiProfile.SkirmishScript`) with `AiPlayerScriptHost`, which serves the player natives these
  scripts call.
* `AiConfigNatives` records the configuration calls for both hosts.
* The native AI follows the production limit, the platoon assignment, the attack routine (check period, first platoon
  full, rush) and the feature bits described above; its own design stays around them (see ROADMAP.md).
* Platoons (issue #10): the platoon counts of these scripts are real simulation platoons now (`AiPlatoonRoster`):
  new combat units join the open offensive or defensive platoon with fewer members (defensive on a tie), the defensive
  ones get `HqDefense`, all are laid out four to a row (`PlatoonFormation.Columns4`, the computer player's layout) and
  set to "pursue". The AI gives each platoon one order (move, attack-move, attack), as the original does, instead of
  one order per unit.
* Tests: 21 in `AiScriptTests` (which scripts skirmish uses, platoons, the attack frequency loop, feature bits, top-up and unit limit,
  Expert's research, `LoadScript` order in Mission222, the computer players' seed).

## Game types (skirmish and multiplayer)

The original's skirmish and multiplayer games are run by a mission-class script, the **game type**; the remake runs the
same scripts (2026-10-22). Evidence: Earth2150.exe 2.8.7 (GOG) read with the disassembly in the RE scratch notes, the
2.8.7 bytecode (`Update001.wd`) and the SDK sources (reference only).

### Which game types there are [V]

| Script | Name id (WD) | In | Combos (Combo1..6, defaults from the Initialize command in bold) | RemoveUnits / RemoveResources | Win condition (Timer0) |
|---|---|---|---|---|---|
| `HarvestAndKill` | `translateGameTypeHarvestAndKill` "Kill'em all!" | skirmish (`Single\`), multiplayer | start credits **20**/30/40/50 k; time limit **none**/15/30/45 min/1/1.5 h; resources 16/**8**/4/2 per container; starting units default/**builder only**; unit limit none/10/**20**/30/50 k CR; allied victory no/**yes** | starting units / false | from minute 1 (Timer1 sets the check), every 100 ticks: a player without units and buildings is defeated; the last one (allies together) wins. Time limit: everyone still in is defeated and KillArea'd |
| `DestroyEnemyStructures` | `translateGameTypeDestroyStructures` | both | money **by mining**/2.5/5/10/20 k CR per minute; victory **all buildings**/main buildings/power plants/factories; research time **normal**/2×/4×/8× (`SetTimeDivider`); research **all**/no bombs/no mass destruction/neither; unit limit **20 k**; allied victory **yes** | true / money by the minute | every 100 ticks: a player that had buildings of the condition's types and has none left is defeated and KillArea'd (one that never had any: when it has no units); the last side wins. 25 000 start credits, `ResourcesPerContainer(2)`, money by the minute below 100 000 CR (Timer2), mining buildings and the UCS harvesters disabled when the money comes by the minute |
| `UncleSam` | `translateGameTypeUncleSam` | both | start credits **10**/15/20/30/40/50 k; cash 1/2.5/**5**/10/15/20 k; every **1**/3/5/10/15 min; starting units default/**builder only**; unit limit **20 k**; allied victory **yes** | starting units / true | as Kill'em all (no first-minute delay); the cash every period below 100 000 CR; mining buildings disabled |
| `EarnMoney` | `translateGameTypeEarnMoney` "MoneyMoneyMoney" | multiplayer | start credits **20**/30/40 k; credits to win **25**/40/50/75/100 k (never below the start credits: Combo1 and Combo2 adjust each other); time limit; resources **normal**; starting units **builder only**; unit limit **20 k** | starting units / false | every 100 ticks: credits to win → victory, everyone else defeated and KillArea'd; no units and buildings → defeated |
| `CaptureTheFlag` | `translateGameTypeCaptureTheFlag` | multiplayer | as Kill'em all | starting units / false | each player's flag (`NEABANNERUCS/ED/LC`, `CreateArtefact(…, number = player, special 0, player)`) on its start point: a vehicle of a non-allied player on it (event Artefact) defeats the flag's owner and KillArea's it; Timer0 (every 300 ticks) as Kill'em all |
| `Arena` | `translateGameTypeArena` | multiplayer | tech level **low**/medium/high; starting units 1/**2**/3; time limit | true / true | no money, no building; units by tech level and race, again when a player has none left (Timer0 every 23 ticks); a kill scores (script data 0); the last player in wins; at the time limit the best score wins, everyone else is defeated. Ten artefacts at each start point (ammunition, energy, repair, the surface map) |

`Single\X` and `X` are byte-identical in 2.8.7; `Scripts.wd` (1.0) had the multiplayer ones only, with plain numbers
as some labels. `DieHard412` and `HarvestAndKillDemo` exist as SDK sources only.

### The setup and the start [V unless marked]

* **Lists:** resource strings 6147 `GameTypes\%s.eco` with `*` (multiplayer) and 6148 `GameTypes\Single\%s.eco`
  (skirmish), listed by WD name id (see [Who loads which script](#who-loads-which-script-h-read-from-earth2150exe)).
  Which game type the original's dialog selects first was not read; the remake starts with Kill'em all [assumption].
* **Options:** the dialog keeps one instance of the chosen script (`0xA3CEF4`). Each combo is a command slot 4..9 with
  a button descriptor: the enum's translate ids (one per choice) and the title, plus the offset of the enum member that
  holds the choice ([Entry-point tables](#entry-point-tables), `EcoFile.GetCommandButton`). The script's `Initialize`
  command sets the defaults, every change runs `ComboN(value)`, and what is shown is the member read back.
* **Start** (`0x640706`): on the same instance the game raises `RemoveUnits` (event 9), then `RemoveResources` (event
  8), and passes both to the level start (`0x46A3A0`: game flags `+0xC4` = `0x40000000` for RemoveUnits, the low nibble
  0 for RemoveResources, 0xF otherwise), which hands them to the level loader (`0x468060`). What the loader drops: the
  level's player units and buildings and its ore [H, by the SDK's event descriptions and the scripts' use: a player
  without units and buildings gets `CreateDefaultUnit`]. During the setup, RemoveUnits also switches a control per
  start position (`0x63BE21`, `0x63F325`) [M: probably whether the map's race is fixed for the slot].
* **New game** (`0x4645AC`, multiplayer and skirmish): `building.resourcesPerContainer` = 8,
  `building.moneyPerContainer` = 250, `artefactRespawnDivide` = 4, the research price and time dividers = 1.
* **Natives:** `ResourcesPerContainer` (868, `0x5912E0`) stores the value unchecked; `SetTimeDivider` (1224,
  `0x591310`) and `SetPriceDivider` (1225, `0x5912F0`, no script calls it) store theirs when > 0. The research price
  (`0x531EB0`: the campaign column when more than one world runs, else the skirmish one) and time (`0x531F20`: minutes
  × 1200 ticks) are divided by them with integer division; production is not touched. The console cheats set both
  dividers to 10 (`0x404540`, `0x404570`).
* **Players:** `GetPlayer(n)` (`0x5907E0`) returns the mission's player of slot n, null for an empty slot.
  `IsAlive` (`0x58E180`) is bit 0 of the player's flags (`+0x1C4`), set at the start. `Defeat` (`0x588260`) clears it;
  `Victory` (`0x5883C0`) keeps it; both act only while it is set, show the end screen when the player is the local one
  and report the result to EarthNet when bit 31 of `+0x1C8` is set (the scripts clear it with
  `EnableAIFeatures2(ai2BNSendResult, false)` for allied victories). The game goes on for the others.
* **Default unit:** `CreateDefaultUnit` (`0x5895B0`) spawns by the player's race: race 1 the UCS builder (`UCSUBU1`),
  race 2 the ED builder (`EDUBU1`), race 3 LC's probe with a detector (`LCUOB1 # LCSOB1`; LC has no builder vehicle).
  For any other race it spawns nothing.

### In the remake

* `Earth2150.Mission.GameType` / `GameTypeCatalog` (`src/Earth2150.Mission/GameTypes.cs`) list the scripts, build the
  options from the combo descriptors, compute choices by running the script's commands on a scratch instance
  (`With`, `Normalize`) and answer RemoveUnits/RemoveResources (`Removals`). The skirmish setup and the network lobby
  generate their rows from them (`game/src/Menu/GameTypeSetup.cs`, labels through `MenuText.T` with the port's own
  fallbacks). The setup text carries `type=Single/HarvestAndKill;opts=0,0,1,1,2,1`, so saves, replays and the network
  start message have it; setups without `type` (older saves, test specs) run without a game type as before.
* `LevelLoader` applies the removals while loading (no player units, buildings or starting kits; an empty ore field);
  `MissionRuntime.StartGameType` runs Initialize, the combos and both events on the game's instance and applies them
  again (idempotent, for headless use).
* `MissionContext.Players`, `PlayerRaces` and `PlayerNames` come from the setup: GetPlayer answers null for other
  slots, GetRace and CreateDefaultUnit follow the chosen race. CreateDefaultUnit spawns the original's unit per race
  (Default unit under [The setup and the start](#the-setup-and-the-start-v-unless-marked)); for any other race the
  port gives the UCS builder [port]. For game types `IsAlive` is the alive flag (a player whose units are all gone
  stays in: Arena brings new ones); missions keep their unit check.
* `Victory`/`Defeat` call `SimWorld.DeclareOutcome` for every player: the first decision per player counts and becomes
  a `PlayerWon`/`PlayerDefeated` event of the next step; `SimWorld.ScriptedOutcome` stops the simulation's own
  victory rule. The runtime is never "ended" by a game type, so every machine of a network game runs the same script
  to the end; the local player's result is the skirmish banner (`GameOverOverlay`).
* `ResourcesPerContainer(n)`: a container takes `40 × n / 8` of the port's ore (`SimWorld.OreTakenPerContainer`; the
  port's ore unit is five of the original's, see ROADMAP.md, economy) and still pays 500 CR. Research uses
  `SimWorld.ResearchCost`/`ResearchTicks` (the dividers); the HUD shows the divided values.
* The unit limit combos (`SetMilitaryUnitsLimit`, `EnableMilitaryUnitsLimit`) set the player's limit, which binds only
  with the option "Einheitenlimit wie im Original" (`SimWorld.OriginalUnitLimit`, default off).
* Computer players run their `AIPlayers` scripts in game types as in a plain skirmish.
* `GetNumberOfBuildings` leaves out walls and bridge pieces (missions too): in the original they are passive objects
  (class `0x201`), not buildings (`0x10101`) [V for the classes, H for the native's count]. Before, a player left
  with a few walls stayed in a Kill'em all game for good (seen in an AI-vs-AI run).
* Tests: `tests/Earth2150.Mission.Tests/GameTypeTests.cs` (options, linked combos, removals, each game type's end on a
  headless level), `tests/Earth2150.Simulation.Tests/GameRulesTests.cs`.
* Not done: Arena's `CreateUnitEx(…, shieldUpdateNum)` fits no shield (the port ignores the tenth argument).

## Artefacts

Read from Earth2150.exe (2026-10-22) [V unless marked]:

* **Rules** (PAR `Artifact`: `ArtifactMask`, `ArtifactParam`, `RespawnTime`):

  | Entity | Mesh | Mask | Param | RespawnTime | Placed in levels |
  |---|---|---|---|---|---|
  | `NEAAMMO` | `NEAAMMO` | 0x10 external ammunition | 0 | 6000 | 346 |
  | `NEAENERGY` | `NEAENERGY` | 0x28 shield + energy weapons | 0 | 6000 | 137 |
  | `NEAMAXHP` | `NEAMAXHP` | 0x1 hit points | 0 | 30000 | 88 |
  | `NEAGIVEMONEY` | `NEAMONEY` | 0x80 money | 10000 | -1 | 58 |
  | `NEAGIVESHIELD` | `NEASHIELD` | 0x40 shield generator | 2 | -1 | 34 |
  | `NEASHOWMAP0` / `1` | `NEAMAP` | 0x100 show map | layer 0 / 1 | -1 | 11 |
  | `NEASPECIAL1..5`, `NEABANNERUCS/ED/LC` | `NEALOC`, `NEAALIEN1/2`, `NEATECH3/4`, banners | 0x8000 mission | 0 | -1 | (scripts) |

  Levels with bonus artefacts: UCS 123, 132, 133, 141, 143; ED 214, 222, 233, 243, 244, 253; LC 322, 333, 353;
  `_Skirmish1`; the Arena game type creates its own.
* **When:** every passive object with a pickup checks its cell (`0x54FDB0`, the artefact's tick `0x416590` calls it): a
  countdown byte (`+0x74`, 10 from the constructor `0x54FAF0`) runs down one per tick; at 0 it is set to 10 and, when
  the cell's occupancy bits for the artefact's layer say something stands there, the object on the cell is looked up
  (`0x54FEC0`) and touched (`0x416710`, vtable slot `0x51C`). So the first check is 11 ticks after the artefact
  appeared, then every 11 ticks.
* **Who:** the touch needs an object of the unit classes (`(class & 0x101) == 0x101`: vehicles `0x…C00101` and
  buildings `0x10101`, not walls, bridges or scenery `0x201`), any player's: in practice a vehicle, or a building put up
  on the cell. Aircraft in flight do not stand on the cell [M: the occupancy bits are per ground layer].
* **What** (bits tested in this order, each returns whether it changed something; the artefact is taken only then):
  0x1 hit points to the maximum (`0x4152F0`); 0x2 temperature, 0x4 electronics (`0x415310`, `0x415340`; no shipped
  artefact); 0x8 the shield generator's points to full (`0x415370`); 0x10 every weapon with external ammunition
  (NeedExternal) reloaded to its maximum, and a minelayer's mines (`0x4154F0`); 0x20 every other weapon (`0x415640`);
  0x40 a shield generator of level min(param, the chassis' biggest), unless the unit's is that big already; nothing
  for chassis without shields (`0x415750`); 0x80 param credits for the owner, counted in its statistics (`0x4C9090`),
  always taken; 0x100 the whole map of layer param explored for the owner (`0x46FBC0`), always taken.
* **Then:** the owner's advisor message 0x12 (ArtifactRecovered, `0x4107D0`) at the artefact; with RespawnTime -1 or
  `artefactRespawnDivide` -1 the artefact is gone; with RespawnTime 0 it stays (and keeps working); otherwise it
  comes back on the same cell after RespawnTime / `artefactRespawnDivide` ticks (unsigned division; the console
  variable `artefactRespawnDivide` at `0x74112C` is 4 at every new game): NEAAMMO and NEAENERGY after 1500 ticks
  (75 s), NEAMAXHP after 7500 (6 min 15 s). The respawn list (`0x568470`, ticked by the world at `0x5686E0`) keeps
  type, cell, layer, number and special type; the new artefact has no player.
* **Mission artefacts** (0x8000): the mission script's `Artefact(number, player)` (`0x5B54F0`, event 10) decides; a
  true result takes it (the SDK documents it the same way); no script: it stays.
  Special type 1 and 2 then give the owner the advisor messages 0x13 (NewAreaLocationFound) and 0x14
  (EnemyMainBaseLocated) instead of 0x12.
* **Seen:** players who see an artefact for the first time get the advisor message 0x11 (ArtifactLocated,
  `0x416A70`), except for those a script created for a player (the 7-argument `CreateArtefact`), which that player
  sees like its own building (SDK).

In the remake: `SimWorld.Artefacts` (`src/Earth2150.Simulation/SimWorld.Artefacts.cs`, part of the state hash when
there are any) with `ArtefactStats` from the rules (`Earth2150.Mission.ArtefactRules`); the level loader places the
`NEA*` objects there instead of as scenery, `CreateArtefact` too. Events `ArtefactVisited` (mission artefacts, for the
runtime) and `ArtefactTaken`; the advisor messages and a HUD line for the local player (`VoicePresenter`); the
`ArtefactPresenter` shows them with the original mesh and its animation and a glow, and flashes them away when taken.
Not modelled: a minelayer's mines (the port has no mine stock) and the statistics' artefact credits.
Tests: `tests/Earth2150.Simulation.Tests/ArtefactTests.cs`.

## Campaign flow

How the original strings missions into a campaign, read from the three campaign scripts
(`Scripts\Campaigns\{Ucs,Ed,Lc}\Campaign*.eco`, lifted with `eco_disasm.py --pseudo`), their home base scripts, the
mission scripts, `language.lan` and the rules. The remake's implementation follows in the next section. Tags as above:
**[V]** read from every relevant script, **[H]** consistent evidence (texts, strings in the exe), **[M]** inferred,
**[?]** unknown.

### The campaign script [V]

Every campaign script has the same shape; only the tables, the local player and the videos differ.

* **State 0** registers the missions with
  `RegisterMission(number, level, script, shortBriefing, flags, longitude, latitude, dist1, dist2, dist3, next0..next3)`:
  * `flags` is the **chapter bit** (1, 2, 4 … 64 = chapters 1–7), 255 for the three base worlds;
  * longitude/latitude place the mission on the globe of the mission choice;
  * `dist1..3` are the distances from the three base worlds (the transporter flight, see below);
  * `next0..3` are the mission numbers that the mission's own `EnableNextMission(position, …)` refers to.

  It then creates the players (`CreateGamePlayer(number, race, 0 = local / 1 = AI, script)`), loads the three base worlds
  (`LoadBase(world, mission, owner)`: world 1 = UCS base, 2 = ED, 3 = LC), makes the own one active
  (`SetActivePlayerAndWorld`), sets `SetAvailableWorlds` (UCS 3, ED 5, LC 9: the mission world plus the own base),
  `SetSeason(1)`, unlocks the first mission(s) (`EnableMission(0, 1)`, LC also mission 1) and activates chapter 1
  (`ActivateMissions(1, 1)`).
* **State 1** (after 240 ticks, LC 700) enables the mission choice (`EnableChooseMissionButton(1)`).
* **State 2** polls every 51 ticks and shows the **chapter video** when a chapter's first mission starts: chapter 1
  `CS114`, 3 `CS115`, 5 `CS116`, 6 `CS117` (ED `CS214`–`217`, LC `CS314`–`317`). Chapters 2, 4 and 7 have none.
* Members: `m_08` = current chapter bit, `m_10` = "chapter just changed", `m_14` = "show the chapter video".

Events (campaign class slots 0–2):

| Event | What the script does |
|---|---|
| `StartMission(n)` | `EnableChooseMissionButton(0)`, `LoadMission(0, n)` (world 0 = the mission world), `EnableMission(n, 0)`: **a started mission is no longer unlocked**; queues the chapter video if `m_10`. |
| `EnableNextMission(mission, next, enable)` | `enable` 0/1: `EnableMission(GetNextMission(mission, next), enable)`. 2/3: `SetAvailableWorlds(… \| bit)` (opens an enemy base world). 4: `EndGame("Video\Outro<faction>.wd1")` (campaign won). 5: `EndGame("Video\OutroLost.wd1")`. LC 6: `EndGame(0)` (hero dead). |
| `EndMission(mission, result)` | `SetMissionState(mission, result == 1 ? 1 : 2)` (accomplished/failed). If no unlocked mission of the current chapter is left (`AreMissionsEnabledEq(ch, ch)`) and `ch < 64`: next chapter. If the (new) chapter has unlocked missions: `ActivateMissionsEq(ch, ch, 1)`, `SetSeason(chapter)`, `EnableChooseMissionButton(1)`. Otherwise `SendCustomEvent(0, …)`: "no mission left", handled by the base worlds. |

So a mission can be **unlocked early** (by a mission of an earlier chapter) but only shows on the globe once its chapter
is **activated**, and the campaign only moves to the next chapter once every unlocked mission of the current one was
played. Missions that are never unlocked are simply skipped.

Mission graphs (missions per chapter): UCS 22 (4/4/4/4/3/1/2), ED 30 (5/4/5/4/4/5/3), LC 24 (5/3/3/4/4/3/2). Two
peculiarities, both [V] from the tables:

* **ED mission 233 names mission 30, the UCS base world (`!baseUCS`), as its next mission**. Base worlds have flags 255,
  which match every chapter in `AreMissionsEnabledEq`, so once unlocked the ED campaign could not leave chapter 3 until
  that world was visited. Its script (`ED\Missions\baseUCSscript`) has no goals; the level has only UCS objects and start
  positions for the others, so the ED player could only arrive by transporter. But `Mission233` never calls
  `EnableNextMission` (it is the only ED mission with a next-mission list that does not; all 18 others do), so in the
  original the UCS base world stayed locked after 233 **[V]**; the remake unlocks it only on a forced win (debug).
* **Enemy base worlds (codes 2/3) are never opened [V].** The three campaign scripts open the other factions' bases with
  `EnableNextMission(…, 2|3)` (`SetAvailableWorlds(GetAvailableWorlds() | bit)`: ED 2 → the UCS base, 3 → the LC base;
  UCS 2 → ED, 3 → LC; LC 2 → ED, 3 → UCS), and the language file has the transporter commands for flights there
  (`translateCommandMoveToBaseED/UCS/LC` "Zur ED/UCS/LC Basis"). None of the 100 campaign, mission, base and tutorial
  scripts sends 2 or 3: missions pass only 0 and 1, and the base scripts only 4 and 5 (LC also 6) through
  `EnableNextMission(0, m_14)`. The enemy base scripts
  (`ED\Missions\baseUCSscript`, `baseLCscript` and their UCS and LC counterparts) only give the base's owner 10,000 CR,
  switch off some of its AI features and forbid research. So the shipped campaigns never offer an enemy base as a
  transport destination, and the remake does not either.
* **UCS 152 and 153 both unlock 151.** Finishing 151 between them would unlock it again, and an unlocked mission keeps
  chapter 5 open. Whether the engine ignored `EnableMission` on accomplished missions, or offered 151 a second time, is
  **[?]**.

### Mission scripts and the campaign [V]

* A mission is **won by the player**: the script achieves its goals and calls `EnableEndMissionButton(1)`; the player
  presses "Mission beenden". `EndMission(0)` is the forced defeat (typically when every unit and building is lost).
* `EnableNextMission(position, enable)` is called **during** the mission, often early: `!111` unlocks 112 and 113 as
  soon as the ore field is located; `!142` unlocks 141 at its start as a fallback and, on success, locks it again and
  unlocks 143 and 144. The engine relays each call as the campaign event `EnableNextMission(current mission, position,
  enable)` [H]. Missions only use 0 and 1; the codes 4–6 come from the base scripts, and 2/3 from no script (see above).
* What the engine passes as `EndMission`'s `result` is **[?]**; the script only tests `== 1`.
* The final missions (UCS 165, 171, 172; ED 271–273; LC 363, 371, 372) ask for
  `min(GetScriptData(0) − GetMoneySentToOrbit(), 100000)` credits sent to base: the rest of the evacuation money.
* Shared data through the persistent players: script data slot 0 = evacuation target (set by the base script), UCS
  131/132/134 share slot 5 (= 12 once 134 is done), LC missions use the hero from the base (script unit 0, the unit on
  base marker 0) and check `IsInWorld(GetWorldNum())` to see whether it was brought along.

### The home base world [V]

Each campaign's own base script (`UCSbaseUCSscript`, `baseEDscript`, `LCbaseLCscript`) runs in its own world for the
whole campaign:

* goal 0: launch **1,000,000 CR** (LC **500,000**) to orbit (`translateGoal…SendMoneyToSpace`); goals 1–5 are the
  phases, reached at 10, 30, 50, 70 and 90 % of the target; the target is also stored in **script data slot 0** of the
  local player;
* sets 5,000 starting credits and a unit limit of 10,000, and **disables 34–42 research topics and 1–2 buildings**
  (UCS `UCSBEN1` and `UCSBTE`, the teleporter; ED `EDBTC`; LC `LCBSR` and `LCLASERWALL`). Missions enable the research
  topics later; the buildings stay forbidden in the base for the whole campaign, because building permissions are kept
  for each world (`EnableBuilding` changes only the world of the calling script);
* opening briefings: `translateStartCampaign*` (the target and the story) and `translateStartFirstMission` (how the
  campaign works, see below);
* `Timer0` every **150,000 ticks** (125 min) sends a progress report (`translate*Report`, `translate*DelayReport` when
  below 50,000 × report number, LC 25,000 ×); after **20 reports**, at the 21st `Timer0` (3,150,000 ticks ≈ 43.75 h),
  UCS and ED lose the campaign; LC's script only shows its failure briefing (see [LC
  campaign](../roadmap/campaign-lc.md#end-of-the-campaign));
* every 600 ticks: money launched ≥ target → code 4 (won); no space station (building type 28) left → code 5; after
  `CustomEvent0` (no mission left) and `GetMoneyFromFinishedMissions() + GetMoney() + GetMoneySentToOrbit() < target`
  → code 5; LC: hero dead → `ShowVideo("CSKilled")` and code 6. The code goes to the campaign through
  `EnableNextMission(0, code)`;
* otherwise, also every 600 ticks, the console line `translateCampaign{ED,LC,UCS}RemainingTime` with
  `(3000000 − GetMissionTime()) / 16383`: "Verbleibende Tage: 183" at the start (UCS "Countdown: 183 Tage"). One day is
  16,383 ticks for the scripts (the clock's day is 16,384), the same day that missions count in their "T/STD" lines. The
  remake shows this countdown in the HUD clock during campaign missions (`HudClock`).

### Money, units and research between worlds [H]

From `translateStartFirstMission`, the space station texts and the scripts:

* Units travel between the main base and a mission by **transporter** (`translateCommandMoveToMission` "Zum
  Missionsgebiet fliegen", `translateShortcutTransporterMoveToMissionBase`); the flight takes the mission's
  `dist1..3`. Units and resources can be flown back, "but always BEFORE the mission ends" — experienced units can be
  reused that way. The executable adds [V]: each campaign player has one transporter for all worlds (made when a landing
  zone is finished at the player's own base, and again at once when it is destroyed, over the active landing zone there;
  without one, none comes until a landing zone is finished there), which lands at the world's active landing zone
  ("Aktiv" / "Inaktiv" with more than one); units board it with the units' hidden script command `Enter` while it is
  docked and has room; its buttons are "Zur Mission" / "Zur Basis", "Entladen", "5000 ein" (fills up to 5000 CR on board) and
  "5000 aus" (pays all out); the active landing zone of the other world has "Transporter rufen". No script reads the
  transporter (there is no `transporter` class script); "Landen" belongs to helicopters and supply transporters. Details
  and the port's model in the ROADMAP's [Two-world campaign](../roadmap/campaign.md#two-world-campaign).
* In "almost every mission" a **transport base** ships resources automatically to the space port of the main base
  (`GetMoneySentToBase`). The space port shows them as "Mission-CR: %d" (`translateBuildingSpaceStationFromMissions*`,
  `GetMoneyFromFinishedMissions`), launches them to orbit (`GetMoneySentToOrbit`) and can give 5,000 back ("5000 aus").
* The campaign's players exist in every world, so **research, research permissions and script data persist** between
  base and missions; building permissions are kept for each world (`0x4733D0`, its lists by world in `0x52D750`), and a
  world starts with none forbidden (`0x5289B0`; see the ROADMAP's [Two-world
  campaign](../roadmap/campaign.md#two-world-campaign), "The shared player");
  `CopyResearches` in missions copies the local player's research to the computer players (UCS 124, 133, 151; ED 214,
  222–224, 231, 232, 241, 242, 251, 263; LC 315).
* `translateRestartMissionMessage` "Mission wiederholen?" exists, so the original could restart a mission (confirmed below).

### The engine between missions [V for the code read]

Read from `Earth2150.exe` 2.9 (reference only; details and addresses in the ROADMAP's
[Two-world campaign](../roadmap/campaign.md#two-world-campaign), "The flow between missions"):

* The base world runs from the campaign's start; world 0 (the mission area) is empty until `LoadMission(0, n)`. The
  globe is the mission choice ("Einsatzgebiet wählen", `translateChooseMission`); the campaign script closes it while a
  mission runs (`EnableChooseMissionButton(0)` at `StartMission`) and opens it again after `EndMission`.
* The player ends a won mission with "Mission beenden", which asks first ("Mission beenden?", or with the resources of
  the player's transport bases: secured, i.e. no hostile unit left, they go to the main base, else they stay), saves
  "Missions-Ende" and ends it with that transfer; a script's `EndMission(result)` (a defeat) ends it without. Either way
  the mission world is unloaded at once, the campaign script gets `EndMission(mission, result)`, and a restart point is
  saved (also right after a mission is loaded).
* "Neustart" asks "Mission wiederholen?" with a mission area loaded and "Neustart in der Hauptbasis?" in the base alone
  (`translateRestartBaseMessage`), and loads that restart point. A lost mission is therefore failed and its world gone;
  only an earlier save brings it back.

### Videos

| Clips | Played by | Conf. |
|---|---|---|
| `CS114`–`117`, `CS214`–`217`, `CS314`–`317` | campaign script, first mission of chapters 1, 3, 5, 6 | V |
| `CS110`–`112`, `CS210`–`212`, `CS310`–`312` | mission scripts (`ShowVideo`: UCS 121, 123, 143; ED 223, 244, 262; LC 333, 354, 361, 362) | V |
| `OutroUCS`, `OutroED`, `OutroLC`, `OutroLost` | campaign script, `EndGame` (codes 4/5) | V |
| `CSKilled` | LC base script, hero killed | V |
| `CS106`–`109`, `CS206`–`209`, `CS307`–`309` | research completion: the rules' research `video` field (`RES_UCS_SGen` CS106, `RES_UCS_WSP1` CS107, `RES_UCS_GARG1` CS108, `RES_UCS_BOMBER21` CS109, `RES_ED_SGen` CS206, `RES_ED_WSL1` CS207, `RES_ED_WSI1` CS208, `RES_ED_UA31` CS209, `RES_LC_WSL1` CS307, `RES_LC_WSS1` CS308, `RES_LC_UBO1` CS309) | V (data) |
| `CS101`–`105`, `CS201`–`205`, `CS301`–`305` | evacuation news (subtitles: first transporter launched … ship finished); named by the rules' `SPACEVIDEO_PACK_UCS`, `_ED` and `_LC` (in `Update001.wd`), played by the engine (`0x471490`) at launches 10, 30, 50, 70 and 90 (LC 5, 15, 25, 35 and 45) | V |
| `VideoUCS`, `VideoED`, `VideoLC` | named in the exe next to the campaign selection strings: the campaign intros | M |

## Campaign runtime (`src/Earth2150.Mission/Campaigns`)

The remake runs the **original campaign script** on a persistent `CampaignState` (JSON). Engine-agnostic; the game
side is `game/src/Campaign` (`CampaignSession`, `CampaignStore`, `CutsceneSequence`), the campaign page and the
debriefing (`game/src/UI/DebriefingScreen.cs`).

```csharp
var rt = CampaignRuntime.New(fs, "CampaignUCS", difficulty: 1);   // runs state 0..1, records the home base
var launch = rt.StartMission(0);              // StartMission event; launch.Videos = ["CS114"], launch.CarryOver
var ctx = new MissionContext { …, CarryOver = launch.CarryOver };   // applied before the mission script's first tick
// … play; at the end:
var report = rt.CompleteMission(CampaignMissionOutcome.From(missionRuntime, statistics));
// report.Unlocked, report.Ending (Won/Lost), report.EndVideo ("OutroUCS"); rt.State.ToJson() to save
var again = CampaignRuntime.Load(fs, CampaignState.FromJson(json));   // resumes the script from its saved memory
```

* **`CampaignState`**: the script's memory (`ScriptInstance.SaveState`, base64), the mission table (unlocked, active,
  result, attempts), players with their carried research (names), research permissions and script data,
  base worlds, season, mission time (`GetCampaignTime`), mission and orbit money, the home base set-up, pending videos,
  the ending and the history of every attempt (statistics, unlocked missions). Status per mission: accomplished →
  *Completed*; unlocked and active → *Available*; failed; unlocked but not active → *Upcoming*; else *Locked*.
* **Host**: every campaign-class native (`RegisterMission` 10–14 args, `CreateGamePlayer`, `LoadBase`, `LoadMission`,
  `Enable/ActivateMission(s)(Eq)`, `AreMissions…`, `IsMission…`, `GetNextMission`, `SetMissionState`, worlds, season,
  choose button, `ShowVideo`, `EndGame`, `SendCustomEvent`, `GetCampaignTime`, `GetDifficultyLevel`).
* **`StartMission`** raises the event, ticks the script for 120 ticks (its chapter-video poll) and returns the level,
  the videos and the carry-over. **`CompleteMission`** replays the mission's `EnableNextMission` calls in order
  (`MissionRuntime.NextMissionCalls`, raw values), raises `EndMission(n, won ? 1 : 2)`, takes over the players'
  research, research permissions and script data, adds mission time and money, and runs the script until the choice is open
  again.
* **Home base**: `HomeBaseRecorder` runs the campaign's own base script without a world up to its first evacuation check
  and records the target, report timer, phase goals, opening briefings and the initial permissions and script data
  (UCS: 40 research permissions, 2 buildings; ED 42/1; LC 34/2). They seed the players' state, except the building
  permissions, which are the base world's own (the running base script sets them).
* **Carry-over into missions** (`CampaignCarryOver.ApplyTo`): research granted, research permissions and script data
  set before the script runs; `GetMoneySentToOrbit` and `GetMoneyFromFinishedMissions` answer from the campaign.
  Building permissions are not carried: each world has its own, see the ROADMAP's [Two-world
  campaign](../roadmap/campaign.md#two-world-campaign), "The shared player". The direct-start research bootstrap
  (prerequisites of topics the mission enables) stays on as a floor [port], although the player also researches in the
  base between missions. Only the local player's research is carried; the computer players get theirs from each mission
  script (`CopyResearches`, `AddResearch`).

Remake decisions:

* **The home base runs for the whole campaign**, as in the original: the campaign starts there and lives there; between
  missions it runs on its own (`CampaignWorldLink` without a mission world), each mission started from its globe runs
  next to it as a second world, and it is carried across these launches as a snapshot (`CampaignState.BaseWorld`,
  `CampaignRuntime.ContinueBase` adds the base's time and research; see the ROADMAP's
  [Two-world campaign](../roadmap/campaign.md#two-world-campaign)). Its natives answer from that world: `GetWorldNum` 1-3,
  `IsInWorld` where a unit is now (followed across worlds), `GetMoneySentToOrbit` the space port's launches,
  `GetMoneyFromFinishedMissions` its store; in the mission `GetMoneySentToBase` counts what the transport bases shipped.
  The base script's `EnableNextMission(0, code)` reaches the campaign script when the mission ends, and between missions
  at once (`CampaignRuntime.EndFromBase`); in the original it reaches it at once during a mission too (`0x5722C0`).
* **Money** in a campaign mission without the base world (`--base-world=off`): every credit a mission sends to base
  (the remake counts refined credits) counts as launched to orbit when the mission's result is applied:
  `MoneySentToOrbit` then grows by the mission's `GetMoneySentToBase`.
* **End of the campaign** (applied after each mission, a lost one when the defeat is accepted, and sent through the
  campaign script's `EnableNextMission` codes, which pick the outro): the base script's own codes from the running
  base first; then the remake's own checks:
  money launched ≥ target → won; campaign time > 20 report intervals (3,000,000 ticks) → lost, for all three factions
  (the original has only the base script's 21st `Timer0`, see [above](#the-home-base-world-v)); no mission left
  (`CustomEvent0`) → won if a mission of the final chapter was accomplished (they ask for the rest of the money), else
  lost. The original goes on at that point, and from then on its base script also loses the campaign when the money
  falls short (the check after `CustomEvent0` [above](#the-home-base-world-v)). The remake does not pass
  `CustomEvent0` on to the running base script, so this stand-in decides there too.
* **Accomplished missions are not unlocked again** (`EnableMission(n, 1)` is ignored for them), so UCS chapter 5
  always advances; a failed mission that another mission unlocks again can be played again.
* **Base worlds opened as missions** (ED 233 → `!baseUCS`) are offered as missions; the end-mission button is available
  from the start and ending counts as accomplished (no goals). Units are not transported there.
* **Retry:** the state before a mission (with the base as it was then) is the save point, as the original's restart
  point. A lost mission can be retried from it (the attempt counter survives), or the defeat can be accepted (`EndMission`
  with result 2, then the campaign continues in the base or ends). The original offered only the restart point and
  earlier saves; the debriefing's "Mission wiederholen" is that restart point.
* **Debug:** `MissionRuntime.ForceEnd(won)` (game: `--mission-end=won|lost[@SECONDS]`) ends a mission as if the script
  had; a forced win also unlocks the mission's registered next missions the script has not decided on.

Tests (`tests/Earth2150.Mission.Tests/CampaignTests.cs`, 15): state model and JSON (no install needed); with the
install: new campaigns of all three factions (missions, home base, first video), unlocking and resuming after
save/load, ordered replay (142), a lost first mission ending with `OutroLost`, a full play-through of each campaign to
its victory outro through all seven chapters (ED including `!baseUCS`), carry-over into `!171` (goal "40000 CR" from
target − orbit money) and back, forced wins, and the research videos.

Two-world tests (`CampaignWorldTests.cs`), among them: the ED base alongside a mission, deterministic and carried into the
next mission through JSON (and captured again unchanged right after it was restored); the LC hero flown between
`!baseLC` and `!312` with both scripts following him; credits on board the transporters ("5000 ein/aus", a flight with
nothing but credits, credits flying with units, credits in the air at the end of the mission coming back to the base)
replayed from the log to the same state; a recorded two-world mission replayed to the same state; and with the
original's one transporter (the default): the LC hero boarding the `LCUTA1` at `!baseLC`, unloaded in `!312` and
flown back with both scripts following him, and ED 211 with units and credits flown in, the transporter carried with
the base into the next game and the game replayed from its log.

Campaign flow tests (`CampaignFlowTests.cs`), among them: a new ED campaign in its base alone (set-up, opening
briefings, no flight without a mission area, the same hash twice), going on next to `!211` from exactly the captured
base and alone again from the end of the mission; a secured mission area; the base's codes 4 and 5 ending the campaign
at once.

Not modelled yet: the research videos during play. Enemy base worlds as transport destinations are not modelled
because no original script opens them (see above). The home-base stand-ins (see
[Mission playability](#mission-playability)) remain where no home base runs alongside.

## Provenance

* ECO layout: hand analysis of `TutorialUCS.eco`, confirmed by parsing all 279 files with no leftover bytes and by
  reading the loader at `0x6D0520`.
* Native ids: each 2.8.7 `.eco`'s native-call sequence was aligned with the call sequence of its SDK source. The
  source was parsed with a small EarthC parser, using the compiler's evaluation order (arguments right-to-left,
  receiver last, binary operators left-to-right, `for` step after the body). 126 of 138 pairs were identical, and
  every id got one unanimous name. Only the int/string types of a few overloads stay ambiguous, because a
  string-valued expression such as `GetName()` looks like an int to the parser. `this`/static was taken from whether `push ebx` precedes
  implicit calls. Arity was confirmed by stack balance in all 3,729 functions. Inferred ids come from
  reverse-doc-order interpolation between two verified anchors with an exactly matching gap.
* Slots and events: definition order in the sources against the binary tables, plus the SDK lists.
* Constants: source identifiers paired with `push imm` call arguments and `cmp eax,imm` immediates.
* Research scripts (not in the repo): `scratchpad/re_eco/` (`ecparse.py` EarthC parser, `s6_align.py`,
  `s12_table.py`, `s15_consts.py`).

## Appendix: native function table

Columns: id; `this` = method (the object is the first stack argument); conf `v` = verified (used by shipped
scripts), `i` = inferred; uses = call sites in the 2.8.7 / 1.0 scripts. Types are the SDK's; parameter names are descriptive (not the SDK's). Explicit arity = number of
declared parameters (the tool's `--natives` output has it as a number). Ids are grouped by the SDK class that
documents them. A few names exist in several classes with separate ids (e.g. unit `CallStopMoving` = 63, platoon
`CallStopMoving` = 305).

#### `helper` (12)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 5 | 0x005 |  | `void __intSerialize(int slotAddress)` — int: serialize a variable (argument = its address) | v | 928 / 834 |
| 105 | 0x069 |  | `void __unitSerialize(int slotAddress)` — unit: serialize a variable (argument = its address) | v | 22 / 19 |
| 106 | 0x06A |  | `void __unitAddRef(int reference)` — unit: reference count +1 | v | 82 / 77 |
| 107 | 0x06B |  | `void __unitRelease(int reference)` — unit: reference count -1 | v | 186 / 169 |
| 477 | 0x1DD |  | `void __playerSerialize(int slotAddress)` — player: serialize a variable (argument = its address) | v | 272 / 272 |
| 478 | 0x1DE |  | `void __playerAddRef(int reference)` — player: reference count +1 | v | 400 / 370 |
| 479 | 0x1DF |  | `void __playerRelease(int reference)` — player: reference count -1 | v | 784 / 728 |
| 1000 | 0x3E8 |  | `void __unitexSerialize(int slotAddress)` — unitex: serialize a variable (argument = its address) | v | 59 / 59 |
| 1001 | 0x3E9 |  | `void __unitexAddRef(int reference)` — unitex: reference count +1 | v | 63 / 63 |
| 1002 | 0x3EA |  | `void __unitexRelease(int reference)` — unitex: reference count -1 | v | 126 / 126 |
| 1220 | 0x4C4 |  | `void __punitAddRef(int reference)` — punit: reference count +1 | v | 7 / 7 |
| 1221 | 0x4C5 |  | `void __punitRelease(int reference)` — punit: reference count -1 | v | 14 / 14 |

#### `object` (7)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 0 | 0x000 |  | `int Distance(int x1, int y1, int x2, int y2)` | v | 26 / 25 |
| 1 | 0x001 |  | `int GetMaxSideColor()` | v | 2 / 2 |
| 2 | 0x002 |  | `int GetEntranceZ(unit target)` | v | 20 / 19 |
| 3 | 0x003 |  | `int GetEntranceY(unit target)` | v | 20 / 19 |
| 4 | 0x004 |  | `int GetEntranceX(unit target)` | v | 20 / 19 |
| 7 | 0x007 |  | `void TraceD(int value)` | v | 11 / 10 |
| 9 | 0x009 |  | `void TraceD(string text)` | v | 322 / 260 |

#### `objectX` (14)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 352 | 0x160 |  | `int GetDifficultyLevel()` | v | 259 / 256 |
| 353 | 0x161 |  | `void SetTime(int dayTick)` | v | 5 / 5 |
| 354 | 0x162 |  | `void EndGame(string outro)` | v | 9 / 9 |
| 355 | 0x163 |  | `int GetAvailableWorlds()` | v | 6 / 6 |
| 356 | 0x164 |  | `void SetAvailableWorlds(int worldsMask)` | v | 14 / 14 |
| 357 | 0x165 |  | `void MessageBox(string message)` | i | 0 / 0 |
| 358 | 0x166 |  | `void ShowVideo(string videoName)` | v | 29 / 29 |
| 359 | 0x167 |  | `void EnableInterface(int enable)` — documented as not implemented | i | 0 / 0 |
| 360 | 0x168 |  | `void EnableCameraMovement(int enable)` — documented as not implemented | i | 0 / 0 |
| 361 | 0x169 |  | `void LookAt(int x, int y, int z, int alpha, int viewNum, int tunnel, int worldNum, int delay, int cameraNum)` | i | 0 / 0 |
| 362 | 0x16A |  | `void LookAt(int x, int y, int z, int alpha, int viewNum, int tunnel, int worldNum, int delay)` | i | 0 / 0 |
| 363 | 0x16B |  | `void LookAt(int x, int y, int z, int alpha, int viewNum, int tunnel, int worldNum, int cameraNum)` | i | 0 / 0 |
| 364 | 0x16C |  | `void LookAt(int x, int y, int z, int alpha, int viewNum, int tunnel, int worldNum)` | v | 3 / 3 |
| 1135 | 0x46F |  | `void SendCustomEvent(int param1, int param2, int param3, int param4, int param5)` | v | 3 / 3 |

#### `campaign` (27)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 370 | 0x172 |  | `void SetMissionState(int missionNum, int state)` | v | 10 / 10 |
| 371 | 0x173 |  | `void SetSeason(int season)` | v | 26 / 26 |
| 374 | 0x176 |  | `void CreateGamePlayer(int playerNum, int race, int playerType, string script)` | v | 21 / 21 |
| 375 | 0x177 |  | `void EnableChooseMissionButton(int enable)` | v | 13 / 13 |
| 377 | 0x179 |  | `void SetActivePlayerAndWorld(int playerNum, int worldNum)` | v | 8 / 8 |
| 378 | 0x17A |  | `void LoadBase(int worldNum, int missionNum, int owner)` | v | 15 / 15 |
| 379 | 0x17B |  | `void LoadMission(int worldNum, int missionNum)` | v | 8 / 8 |
| 380 | 0x17C |  | `int GetCurrentMission()` | i | 0 / 0 |
| 381 | 0x17D |  | `int GetNextMission(int missionNum, int nextPosition)` | v | 3 / 3 |
| 382 | 0x17E |  | `int AreMissionsActiveEq(int flagsAndValue, int flagsEqValue)` | i | 0 / 0 |
| 383 | 0x17F |  | `int AreMissionsEnabledEq(int flagsAndValue, int flagsEqValue)` | v | 6 / 7 |
| 384 | 0x180 |  | `int AreMissionsActive(int flagsAndValue)` | i | 0 / 0 |
| 385 | 0x181 |  | `int AreMissionsEnabled(int flagsAndValue, int flagsEqValue)` | i | 0 / 0 |
| 386 | 0x182 |  | `int IsMissionActive(int missionNum)` | i | 0 / 0 |
| 387 | 0x183 |  | `int IsMissionEnabled(int missionNum)` | i | 0 / 0 |
| 388 | 0x184 |  | `void ActivateMissions(int flagsAndValue, int activate)` | v | 5 / 5 |
| 389 | 0x185 |  | `void ActivateMissionsEq(int flagsAndValue, int flagsEqValue, int activate)` | v | 3 / 3 |
| 390 | 0x186 |  | `void EnableMissions(int flagsAndValue, int enable)` | i | 0 / 0 |
| 391 | 0x187 |  | `void EnableMissionsEq(int flagsAndValue, int flagsEqValue, int enable)` — only used by the 1.0 CampaignED.eco; its call agrees with the SDK source: the same value for both flag arguments, enable = false | v | 0 / 1 |
| 392 | 0x188 |  | `void ActivateMission(int missionNum, int activate)` | i | 0 / 0 |
| 393 | 0x189 |  | `void EnableMission(int missionNum, int enable)` | v | 14 / 14 |
| 394 | 0x18A |  | `void RegisterMission(int missionNum, string missionLevel, string missionScript, string shortBriefing, int flags, int longitude, int latitude, int distanceToBase1, int distanceToBase2, int distanceToBase3)` | v | 44 / 43 |
| 395 | 0x18B |  | `void RegisterMission(int missionNum, string missionLevel, string missionScript, string shortBriefing, int flags, int longitude, int latitude, int distanceToBase1, int distanceToBase2, int distanceToBase3, int nextMission0)` | v | 29 / 30 |
| 396 | 0x18C |  | `void RegisterMission(int missionNum, string missionLevel, string missionScript, string shortBriefing, int flags, int longitude, int latitude, int distanceToBase1, int distanceToBase2, int distanceToBase3, int nextMission0, int nextMission1)` | v | 14 / 14 |
| 397 | 0x18D |  | `void RegisterMission(int missionNum, string missionLevel, string missionScript, string shortBriefing, int flags, int longitude, int latitude, int distanceToBase1, int distanceToBase2, int distanceToBase3, int nextMission0, int nextMission1, int nextMission2)` | v | 8 / 8 |
| 398 | 0x18E |  | `void RegisterMission(int missionNum, string missionLevel, string missionScript, string shortBriefing, int flags, int longitude, int latitude, int distanceToBase1, int distanceToBase2, int distanceToBase3, int nextMission0, int nextMission1, int nextMission2, int nextMission3)` | v | 1 / 1 |
| 399 | 0x18F |  | `int GetCampaignTime()` | v | 2 / 3 |

#### `mission` (56)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 604 | 0x25C | ✓ | `void SetConsoleText(string text, int arg1, int arg2)` | v | 3 / 3 |
| 606 | 0x25E | ✓ | `void SetConsoleText(string text, int arg1)` | v | 10 / 6 |
| 686 | 0x2AE | ✓ | `void AddBriefing(string text, int arg1, int arg2, int arg3, int arg4, int arg5)` | v | 3 / 3 |
| 702 | 0x2BE | ✓ | `void AddBriefing(string text, int arg1, int arg2, int arg3, int arg4, int arg5)` | v | 4 / 4 |
| 710 | 0x2C6 | ✓ | `void AddBriefing(string text, int arg1, int arg2, int arg3, int arg4)` | v | 3 / 3 |
| 728 | 0x2D8 | ✓ | `void AddBriefing(string text, int arg1, int arg2)` | v | 9 / 9 |
| 729 | 0x2D9 | ✓ | `void AddBriefing(string text, int arg1, int arg2)` | v | 1 / 1 |
| 731 | 0x2DB | ✓ | `void AddBriefing(string text, int arg1)` | v | 118 / 117 |
| 732 | 0x2DC | ✓ | `void AddBriefing(string text, int arg1)` | v | 20 / 20 |
| 733 | 0x2DD | ✓ | `void AddBriefing(string text)` | v | 298 / 296 |
| 857 | 0x359 | ✓ | `void RegisterGoal(int goalNum, string text, int arg2, int arg3)` | v | 29 / 29 |
| 859 | 0x35B | ✓ | `void RegisterGoal(int goalNum, string text, int arg2)` | v | 43 / 45 |
| 860 | 0x35C | ✓ | `void SetConsoleText(string text)` | v | 15 / 5 |
| 861 | 0x35D | ✓ | `void CreateArtefact(string artefactID, int x, int y, int z, int artefactNumber, int artefactSpecialType)` | v | 28 / 34 |
| 862 | 0x35E | ✓ | `void RegisterGoal(int goalNum, string goalText)` | v | 181 / 179 |
| 863 | 0x35F | ✓ | `int ResourcesLeftInMoney()` | v | 26 / 27 |
| 864 | 0x360 | ✓ | `int GetPointZ(int markNum)` | v | 28 / 32 |
| 865 | 0x361 | ✓ | `int GetPointY(int markNum)` | v | 217 / 217 |
| 866 | 0x362 | ✓ | `int GetPointX(int markNum)` | v | 217 / 217 |
| 867 | 0x363 | ✓ | `int PointExist(int markNum)` | v | 8 / 8 |
| 868 | 0x364 |  | `void ResourcesPerContainer(int resourcesPerContainer)` | v | 25 / 16 |
| 869 | 0x365 | ✓ | `void CallCamera()` | v | 95 / 91 |
| 870 | 0x366 | ✓ | `int IsGoalEnabled(int goalNum)` | v | 13 / 11 |
| 871 | 0x367 | ✓ | `void EnableMissionGoalsButton(int enable)` | i | 0 / 0 |
| 872 | 0x368 | ✓ | `void EnableEndMissionButton(int enable, int result)` | v | 6 / 5 |
| 873 | 0x369 | ✓ | `void EnableEndMissionButton(int enable)` | v | 111 / 114 |
| 874 | 0x36A | ✓ | `int GetBottom()` | v | 8 / 0 |
| 875 | 0x36B | ✓ | `int GetTop()` | i | 0 / 0 |
| 876 | 0x36C | ✓ | `int GetRight()` | v | 8 / 0 |
| 877 | 0x36D | ✓ | `int GetLeft()` | i | 0 / 0 |
| 878 | 0x36E | ✓ | `unitex GetUnit(int x, int y, int z)` | v | 49 / 49 |
| 879 | 0x36F | ✓ | `unitex GetUnit(int x, int y)` | i | 0 / 0 |
| 880 | 0x370 | ✓ | `void HideArea(int iFFMask, int x, int y, int z, int range)` | i | 0 / 0 |
| 881 | 0x371 | ✓ | `void ShowArea(int iFFMask, int x, int y, int z, int range)` | v | 18 / 18 |
| 882 | 0x372 | ✓ | `void DamageArea(int iFFMask, int x, int y, int z, int range)` | i | 0 / 0 |
| 883 | 0x373 | ✓ | `void KillArea(int iFFMask, int x, int y, int z, int range)` | v | 19 / 11 |
| 884 | 0x374 | ✓ | `void Meteor(int x, int y, int power)` | i | 0 / 0 |
| 885 | 0x375 | ✓ | `void Lighting(int x, int y, int power)` | i | 0 / 0 |
| 886 | 0x376 | ✓ | `void Wind(int upTime, int constTime, int downTime, int intensity, int alphaAngle)` | i | 0 / 0 |
| 887 | 0x377 | ✓ | `void MeteorRain(int x, int y, int range, int upTime, int constTime, int downTime, int intensity, int power)` | i | 0 / 0 |
| 888 | 0x378 | ✓ | `void Storm(int x, int y, int range, int upTime, int constTime, int downTime, int rainIntensity, int stormIntensity, int stormPower)` | i | 0 / 0 |
| 889 | 0x379 | ✓ | `void Snow(int x, int y, int range, int upTime, int constTime, int downTime, int intensity)` | v | 40 / 40 |
| 890 | 0x37A | ✓ | `void Rain(int x, int y, int range, int upTime, int constTime, int downTime, int intensity)` | v | 7 / 7 |
| 891 | 0x37B | ✓ | `int GetGoalState(int goalNum)` | v | 156 / 149 |
| 892 | 0x37C | ✓ | `void SetGoalState(int goalNum, int state)` | v | 231 / 225 |
| 893 | 0x37D | ✓ | `void EnableGoal(int goalNum, int enable)` | v | 216 / 215 |
| 894 | 0x37E | ✓ | `player GetPlayer(int playerNum)` | v | 394 / 367 |
| 895 | 0x37F | ✓ | `int GetMissionTime()` | v | 18 / 18 |
| 896 | 0x380 | ✓ | `void EndMission(int result)` | v | 82 / 76 |
| 897 | 0x381 | ✓ | `void SetTimer(int timerNum, int interval)` | v | 151 / 143 |
| 898 | 0x382 |  | `void EnableNextMission(int missionNum, int enable)` | v | 101 / 101 |
| 899 | 0x383 | ✓ | `int GetWorldNum()` | v | 24 / 24 |
| 1126 | 0x466 | ✓ | `void SetConsoleTextCol(int sideColor, string text, int arg2, int arg3, int arg4)` | v | 1 / 1 |
| 1224 | 0x4C8 |  | `void SetTimeDivider(int divider)` | v | 6 / 0 |
| 1225 | 0x4C9 |  | `void SetPriceDivider(int divider)`: no script calls it; Earth2150.exe registers `0x5912F0` (the research price divider) as native 1225 | i | 0 / 0 |
| 1230 | 0x4CE |  | `void SelectUnit(unitex unit, int addToSelection)` | v | 7 / 0 |
| 1235 | 0x4D3 | ✓ | `void CreateArtefact(string artefactID, int x, int y, int z, int artefactNumber, int artefactSpecialType, int playerNum)` | v | 3 / 0 |

#### `player` (83)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 402 | 0x192 | ✓ | `void SetMaxAttackFrequency(int frequency)` | v | 15 / 11 |
| 403 | 0x193 | ✓ | `void ClearPreferenceList()` | i | 0 / 0 |
| 404 | 0x194 | ✓ | `void AddToPreferenceList(int buildingType)` | i | 0 / 0 |
| 405 | 0x195 | ✓ | `void ClearMainTargetList()` | i | 0 / 0 |
| 406 | 0x196 | ✓ | `void AddToMainTargetList(unit target)` | i | 0 / 0 |
| 407 | 0x197 | ✓ | `void CopyResearches(player fromPlayer)` | v | 23 / 23 |
| 408 | 0x198 | ✓ | `void EnableStatistics(int enable)` | v | 115 / 112 |
| 409 | 0x199 | ✓ | `void LoadScript(string script)` | v | 350 / 350 |
| 410 | 0x19A | ✓ | `void SetNumberOfDefensiveHelicopterPlatoons(int count)` | v | 13 / 12 |
| 411 | 0x19B | ✓ | `void SetNumberOfDefensiveShipPlatoons(int count)` | v | 13 / 12 |
| 412 | 0x19C | ✓ | `void SetNumberOfDefensiveTankPlatoons(int count)` | v | 24 / 21 |
| 413 | 0x19D | ✓ | `void SetNumberOfOffensiveHelicopterPlatoons(int count)` | v | 13 / 12 |
| 414 | 0x19E | ✓ | `void SetNumberOfOffensiveShipPlatoons(int count)` | v | 13 / 12 |
| 415 | 0x19F | ✓ | `void SetNumberOfOffensiveTankPlatoons(int count)` | v | 28 / 26 |
| 416 | 0x1A0 | ✓ | `void SetMaxShipPlatoonSize(int size)` | v | 9 / 8 |
| 417 | 0x1A1 | ✓ | `void SetMaxHelicopterPlatoonSize(int size)` | v | 9 / 7 |
| 418 | 0x1A2 | ✓ | `void SetMaxTankPlatoonSize(int size)` | v | 22 / 20 |
| 419 | 0x1A3 | ✓ | `void ChooseEnemy(player enemyPlayer)` | v | 28 / 28 |
| 420 | 0x1A4 | ✓ | `void RussianAttack(unit target)` | i | 0 / 0 |
| 421 | 0x1A5 | ✓ | `void Attack(unit target)` | i | 0 / 0 |
| 422 | 0x1A6 | ✓ | `void Attack(int x, int y, int z)` | v | 8 / 8 |
| 423 | 0x1A7 | ✓ | `void RussianAttack(int x, int y, int z)` | v | 16 / 16 |
| 424 | 0x1A8 | ✓ | `void CreateDefaultUnit(int x, int y, int z)` | v | 12 / 8 |
| 425 | 0x1A9 | ✓ | `int GetRace()` | v | 36 / 30 |
| 426 | 0x1AA | ✓ | `unitex CreateUnit(int x, int y, int z, string script, string chasis, string weapon0, string weapon1, string weapon2, string weapon3)` | i | 0 / 0 |
| 427 | 0x1AB | ✓ | `void EnableBuilding(string buildingID, int enable)` | v | 509 / 502 |
| 428 | 0x1AC | ✓ | `void AddResearch(string researchID)` | v | 58 / 0 |
| 429 | 0x1AD | ✓ | `void EnableResearch(string researchID, int enable)` | v | 990 / 1097 |
| 430 | 0x1AE | ✓ | `int GetIFFNumber()` | v | 167 / 158 |
| 431 | 0x1AF | ✓ | `int GetIFF()` | v | 8 / 0 |
| 432 | 0x1B0 | ✓ | `void SetPointToQuarter(int pointNum, int x, int y, int z)` | i | 0 / 0 |
| 433 | 0x1B1 | ✓ | `void SetPointToAvoid(int pointNum, int x, int y, int z)` | i | 0 / 0 |
| 434 | 0x1B2 | ✓ | `void SetPointToGuard(int pointNum, int x, int y, int z)` | i | 0 / 0 |
| 435 | 0x1B3 | ✓ | `void SetPointToAssemble(int pointNum, int x, int y, int z)` | v | 20 / 20 |
| 436 | 0x1B4 | ✓ | `void GetMilitaryUnitsLimit()` | i | 0 / 0 |
| 437 | 0x1B5 | ✓ | `void SetMilitaryUnitsLimit(int unitsLimit)` | v | 63 / 47 |
| 438 | 0x1B6 | ✓ | `void EnableMilitaryUnitsLimit(int enable)` | v | 12 / 4 |
| 439 | 0x1B7 | ✓ | `void EnableSendingToBase(int enable)` — used once by 1.0 Mission211Demo.eco (player method, 1 arg: consistent) | i | 0 / 1 |
| 440 | 0x1B8 | ✓ | `int GetMoneySentToOrbit()` | v | 18 / 18 |
| 441 | 0x1B9 | ✓ | `int GetMoneySentToBase()` | v | 84 / 88 |
| 442 | 0x1BA | ✓ | `int GetMoneyCollectedByNow()` | i | 0 / 0 |
| 443 | 0x1BB | ✓ | `string GetName()` | v | 135 / 134 |
| 444 | 0x1BC | ✓ | `void SetName(string playerName)` | v | 98 / 97 |
| 445 | 0x1BD | ✓ | `void DelayedLookAt(int x, int y, int z, int alpha, int view, int tunnel, int delay, int direction)` | v | 11 / 11 |
| 446 | 0x1BE | ✓ | `void LookAt(int x, int y, int z, int alpha, int view, int tunnel)` | v | 105 / 101 |
| 447 | 0x1BF | ✓ | `void Victory()` | v | 16 / 9 |
| 448 | 0x1C0 | ✓ | `void Defeat()` | v | 22 / 12 |
| 449 | 0x1C1 | ✓ | `int IsPointLocated(int x, int y)` | i | 0 / 0 |
| 450 | 0x1C2 | ✓ | `int IsPointLocated(int x, int y, int z)` | v | 46 / 46 |
| 451 | 0x1C3 | ✓ | `int GetStartingPointY()` | v | 180 / 168 |
| 452 | 0x1C4 | ✓ | `int GetStartingPointX()` | v | 180 / 168 |
| 453 | 0x1C5 | ✓ | `void EnableAIFeatures2(int flags, int enable)` | v | 10 / 2 |
| 454 | 0x1C6 | ✓ | `void EnableAIFeatures(int flags, int enable)` | v | 439 / 434 |
| 455 | 0x1C7 | ✓ | `void EnableAI(int enable)` | v | 2 / 2 |
| 456 | 0x1C8 | ✓ | `int GetNumberOfBuildings(int x, int y, int range)` — documented as not implemented | i | 0 / 0 |
| 457 | 0x1C9 | ✓ | `int GetNumberOfBuildings(int buildingType)` | v | 84 / 35 |
| 458 | 0x1CA | ✓ | `int GetNumberOfBuildings()` | v | 164 / 153 |
| 459 | 0x1CB | ✓ | `int GetNumberOfUnits(int x, int y, int range)` — documented as not implemented | i | 0 / 0 |
| 460 | 0x1CC | ✓ | `int GetNumberOfUnits(int unitFlags)` | v | 14 / 9 |
| 461 | 0x1CD | ✓ | `int GetNumberOfUnits()` | v | 140 / 127 |
| 462 | 0x1CE | ✓ | `void GiveTo(player player, unit unit)` | i | 0 / 0 |
| 463 | 0x1CF | ✓ | `void GiveAllBuildingsTo(player player, int x, int y, int range)` — documented as not implemented | i | 0 / 0 |
| 464 | 0x1D0 | ✓ | `void GiveAllBuildingsTo(player player)` | v | 12 / 12 |
| 465 | 0x1D1 | ✓ | `void GiveAllUnitsTo(player player, int x, int y, int range)` — documented as not implemented | i | 0 / 0 |
| 466 | 0x1D2 | ✓ | `void GiveAllUnitsTo(player player)` | v | 27 / 27 |
| 467 | 0x1D3 | ✓ | `unitex GetScriptUnit(int unitIndex)` | v | 14 / 14 |
| 468 | 0x1D4 | ✓ | `void SetScriptUnit(int unitIndex, unitex unit)` | v | 2 / 2 |
| 469 | 0x1D5 | ✓ | `int GetScriptData(int dataIndex)` | v | 26 / 24 |
| 470 | 0x1D6 | ✓ | `void SetScriptData(int dataIndex, int dataValue)` | v | 22 / 18 |
| 471 | 0x1D7 | ✓ | `void SetAlly(player newAllyPlayer)` | v | 37 / 37 |
| 472 | 0x1D8 | ✓ | `void SetNeutral(player newNeutralPlayer)` | v | 94 / 94 |
| 473 | 0x1D9 | ✓ | `void SetEnemy(player newEnemyPlayer)` | v | 193 / 191 |
| 474 | 0x1DA | ✓ | `int GetMoney()` | v | 61 / 39 |
| 475 | 0x1DB | ✓ | `void SetMoney(int money)` | v | 283 / 279 |
| 476 | 0x1DC | ✓ | `void AddMoney(int money)` | v | 19 / 1 |
| 1003 | 0x3EB | ✓ | `int GetMoneyFromFinishedMissions()` | v | 3 / 3 |
| 1004 | 0x3EC | ✓ | `int IsNeutral(player player)` | i | 0 / 0 |
| 1005 | 0x3ED | ✓ | `int IsAlly(player player)` | v | 8 / 4 |
| 1007 | 0x3EF | ✓ | `int IsAlive()` | v | 52 / 16 |
| 1136 | 0x470 | ✓ | `unitex CreateUnitEx(int x, int y, int z, string script, string chasis, string weapon0, string weapon1, string weapon2, string weapon3)` | v | 7 / 27 |
| 1227 | 0x4CB | ✓ | `void SetAllowGiveUnits(int set)` | v | 1 / 0 |
| 1228 | 0x4CC | ✓ | `unitex CreateUnitEx(int x, int y, int z, string script, string chasis, string weapon0, string weapon1, string weapon2, string weapon3, int shieldUpdateNum)` | v | 28 / 0 |
| 1233 | 0x4D1 | ✓ | `void SetAllowGiveMoney(int set)` | v | 1 / 0 |

#### `commandobject` (1)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 1231 | 0x4CF | ✓ | `void ChangedCommandValue()` | v | 6 / 0 |

#### `unit` (58)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 14 | 0x00E | ✓ | `int InPlatoon()` | v | 18 / 14 |
| 23 | 0x017 | ✓ | `int GetFoundSupplyCenterPlaceZ()` | v | 4 / 4 |
| 24 | 0x018 | ✓ | `int GetFoundSupplyCenterPlaceY()` | v | 4 / 4 |
| 25 | 0x019 | ✓ | `int GetFoundSupplyCenterPlaceX()` | v | 4 / 4 |
| 26 | 0x01A | ✓ | `int FindSupplyCenterPlace()` | v | 4 / 4 |
| 27 | 0x01B | ✓ | `int IsAllowingWithdraw()` | v | 15 / 12 |
| 28 | 0x01C | ✓ | `void AllowScriptWithdraw(int allow)` | v | 49 / 35 |
| 29 | 0x01D | ✓ | `unit FindClosestEnemyUnitOrBuilding(int targetType)` | v | 15 / 14 |
| 30 | 0x01E | ✓ | `unit FindClosestEnemyEx(int targetType)` | i | 0 / 0 |
| 31 | 0x01F | ✓ | `unit FindClosestEnemy()` | v | 5 / 4 |
| 32 | 0x020 | ✓ | `void EndEnumTargetsArray()` | v | 22 / 20 |
| 33 | 0x021 | ✓ | `unit GetNextTarget()` | v | 11 / 10 |
| 34 | 0x022 | ✓ | `int StartEnumTargetsArray()` | v | 11 / 10 |
| 35 | 0x023 | ✓ | `int GetTargetsCount()` | v | 11 / 10 |
| 36 | 0x024 | ✓ | `void SortFoundTargetsArray()` | v | 11 / 10 |
| 37 | 0x025 | ✓ | `void BuildTargetsArray(int targetType, int sideSelection, int destinationSelection)` | v | 12 / 11 |
| 38 | 0x026 | ✓ | `unit FindTarget(int targetType, int sideSelection, int kindSelection, int destinationSelection)` | v | 10 / 8 |
| 39 | 0x027 | ✓ | `int GetAngleToPoint(int x, int y, int z)` | i | 0 / 0 |
| 40 | 0x028 | ✓ | `int GetAngleToTarget(unit target)` | i | 0 / 0 |
| 41 | 0x029 | ✓ | `void SetTargetObject(unit target)` | v | 14 / 13 |
| 42 | 0x02A | ✓ | `void ClearAttacker()` | v | 29 / 20 |
| 43 | 0x02B | ✓ | `unit GetAttacker()` | v | 31 / 28 |
| 44 | 0x02C | ✓ | `void SendSupplyRequest()` | v | 13 / 11 |
| 45 | 0x02D | ✓ | `int IsFreePoint(int x, int y, int z)` | i | 0 / 0 |
| 46 | 0x02E | ✓ | `void SetLightsMode(int mode)` | v | 29 / 19 |
| 56 | 0x038 | ✓ | `int IsDisabled()` | v | 35 / 24 |
| 57 | 0x039 | ✓ | `int IsLive()` | v | 102 / 95 |
| 58 | 0x03A | ✓ | `int IsGettingSupply()` | v | 2 / 2 |
| 60 | 0x03C | ✓ | `void CallGetFlyingSupply()` | v | 2 / 2 |
| 61 | 0x03D | ✓ | `void CallTurnToAngle(int alphaAngle)` | v | 25 / 22 |
| 62 | 0x03E | ✓ | `void CallLand()` | v | 5 / 4 |
| 64 | 0x040 | ✓ | `void CallMoveInsideObject(unit target)` | v | 23 / 21 |
| 66 | 0x042 | ✓ | `void CallMoveOneField(int x, int y, int z)` | v | 10 / 7 |
| 68 | 0x044 | ✓ | `void CallMoveLowToPoint(int x, int y, int z)` | v | 5 / 5 |
| 69 | 0x045 | ✓ | `void CallMoveAndLandToPointForce(int x, int y, int z)` | v | 3 / 10 |
| 71 | 0x047 | ✓ | `void CallMoveToPointForce(int x, int y, int z)` | v | 140 / 128 |
| 72 | 0x048 | ✓ | `void CallMoveToPoint(int x, int y, int z)` | v | 139 / 116 |
| 73 | 0x049 | ✓ | `int DistanceTo(int x, int y)` | v | 49 / 45 |
| 74 | 0x04A | ✓ | `int GetWorldBottom()` | i | 0 / 0 |
| 75 | 0x04B | ✓ | `int GetWorldRight()` | i | 0 / 0 |
| 76 | 0x04C | ✓ | `int GetWorldTop()` | i | 0 / 0 |
| 77 | 0x04D | ✓ | `int GetWorldLeft()` | i | 0 / 0 |
| 78 | 0x04E | ✓ | `int IsVisible(unit target)` | i | 0 / 0 |
| 79 | 0x04F | ✓ | `int IsAlliance(unit target)` | i | 0 / 0 |
| 80 | 0x050 | ✓ | `int IsNeutral(unit target)` | i | 0 / 0 |
| 81 | 0x051 | ✓ | `int IsEnemy(unit target)` | v | 25 / 22 |
| 82 | 0x052 | ✓ | `int IsContainerInPoint(int x, int y, int z)` | v | 2 / 2 |
| 83 | 0x053 | ✓ | `int GetResourcesCount(int x, int y, int z)` | i | 0 / 0 |
| 84 | 0x054 | ✓ | `int IsResourceInPoint(int x, int y, int z)` | v | 4 / 4 |
| 85 | 0x055 | ✓ | `int IsBlackFog(int x, int y, int z)` | i | 0 / 0 |
| 86 | 0x056 | ✓ | `int GetPlayerSideColor()` | i | 0 / 0 |
| 87 | 0x057 | ✓ | `int GetSideColor()` | v | 4 / 4 |
| 88 | 0x058 | ✓ | `int HaveEmptyCall()` | i | 0 / 0 |
| 89 | 0x059 | ✓ | `void NextCommand(int prevCommandStatus)` | v | 107 / 97 |
| 90 | 0x05A | ✓ | `int IsFroozen()` | v | 26 / 21 |
| 91 | 0x05B | ✓ | `void CallFreeze(int freezeTicks)` | v | 21 / 21 |
| 99 | 0x063 | ✓ | `int IsHelicopter()` | v | 1 / 0 |
| 1239 | 0x4D7 | ✓ | `int IsOnWorkingSupplyCenter()` | v | 7 / 0 |

#### `unit/unitex` (2)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 54 | 0x036 | ✓ | `int GetMaxHP()` | v | 5 / 4 |
| 55 | 0x037 | ✓ | `int GetHP()` | v | 5 / 4 |

#### `platoon/unit` (5)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 51 | 0x033 | ✓ | `int GetLocationZ()` | v | 126 / 99 |
| 52 | 0x034 | ✓ | `int GetLocationY()` | v | 220 / 176 |
| 53 | 0x035 | ✓ | `int GetLocationX()` | v | 228 / 184 |
| 59 | 0x03B | ✓ | `int IsMoving()` | v | 161 / 128 |
| 63 | 0x03F | ✓ | `void CallStopMoving()` | v | 112 / 84 |

#### `player/unit` (1)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 103 | 0x067 | ✓ | `int GetIFFNumber()` | v | 17 / 17 |

#### `unitex` (2)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 983 | 0x3D7 | ✓ | `void ChangePlayer(player newPlayer)` | v | 16 / 16 |
| 984 | 0x3D8 | ✓ | `int IsInWorld(int worldNum)` | v | 24 / 24 |

#### `tank` (17)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 111 | 0x06F | ✓ | `int GetAmmoCount()` | v | 6 / 1 |
| 112 | 0x070 | ✓ | `int HaveCannonsMissingAmmo()` | v | 2 / 2 |
| 113 | 0x071 | ✓ | `int CanCannonTurnFullAngle(int cannonNum)` | i | 0 / 0 |
| 114 | 0x072 | ✓ | `int GetCannonAngleToPoint(int cannonNum, int x, int y, int z)` | v | 9 / 8 |
| 115 | 0x073 | ✓ | `int GetCannonAngleToTarget(int cannonNum, unit target)` | v | 16 / 14 |
| 116 | 0x074 | ✓ | `int CanCannonFireToAircraft(int cannonNum)` | v | 10 / 8 |
| 117 | 0x075 | ✓ | `int CannonRequiresSupply(int cannonNum)` | v | 5 / 4 |
| 118 | 0x076 | ✓ | `void StopCannonFire(int cannonNum)` | v | 62 / 43 |
| 119 | 0x077 | ✓ | `void SetCannonFireMode(int cannonNum, int fireMode)` | v | 102 / 79 |
| 120 | 0x078 | ✓ | `int IsPointInCannonRange(int cannonNum, int x, int y, int z)` | v | 8 / 7 |
| 121 | 0x079 | ✓ | `int IsTargetInCannonRange(int cannonNum, unit target)` | v | 17 / 15 |
| 122 | 0x07A | ✓ | `void CannonFireGround(int cannonNum, int x, int y, int z, int shootCount)` | v | 8 / 7 |
| 123 | 0x07B | ✓ | `void CannonFireToTarget(int cannonNum, unit target, int shootCount)` | v | 36 / 31 |
| 124 | 0x07C | ✓ | `int GetCannonSightRange(int cannonNum)` | i | 0 / 0 |
| 125 | 0x07D | ✓ | `int GetCannonShootRange(int cannonNum)` | v | 4 / 2 |
| 126 | 0x07E | ✓ | `int GetCannonType(int cannonNum)` | v | 45 / 33 |
| 127 | 0x07F | ✓ | `int GetCannonsCount()` | v | 6 / 5 |

#### `sapper` (17)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 138 | 0x08A | ✓ | `int IsCurrentMineArea()` | v | 2 / 2 |
| 139 | 0x08B | ✓ | `int NextMinePoint()` | v | 2 / 2 |
| 140 | 0x08C | ✓ | `int GetCurrMinePointZ()` | v | 12 / 12 |
| 141 | 0x08D | ✓ | `int GetCurrMinePointY()` | v | 12 / 12 |
| 142 | 0x08E | ✓ | `int GetCurrMinePointX()` | v | 12 / 12 |
| 143 | 0x08F | ✓ | `int HaveMinePoints()` | i | 0 / 0 |
| 144 | 0x090 | ✓ | `void ResetMinePoints()` | v | 16 / 16 |
| 145 | 0x091 | ✓ | `int AddMinePoint(int x, int y, int z)` | v | 2 / 2 |
| 146 | 0x092 | ✓ | `int AddMineLine(int x1, int y1, int z1, int x2, int y2, int z2)` | v | 2 / 2 |
| 147 | 0x093 | ✓ | `int AddMineAreaFar(int x1, int y1, int z1, int x2, int y2, int z2)` | v | 2 / 2 |
| 148 | 0x094 | ✓ | `int AddMineAreaMedium(int x1, int y1, int z1, int x2, int y2, int z2)` | v | 2 / 2 |
| 149 | 0x095 | ✓ | `int AddMineAreaClose(int x1, int y1, int z1, int x2, int y2, int z2)` | v | 2 / 2 |
| 150 | 0x096 | ✓ | `int IsGoodPointForMine(int x, int y, int z)` | i | 0 / 0 |
| 151 | 0x097 | ✓ | `int GetMinesCount()` | i | 0 / 0 |
| 152 | 0x098 | ✓ | `int HaveMines()` | v | 4 / 4 |
| 153 | 0x099 | ✓ | `int IsPuttingMine()` | v | 2 / 2 |
| 154 | 0x09A | ✓ | `void CallPutMine()` | v | 4 / 4 |

#### `harvester` (18)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 159 | 0x09F | ✓ | `unit FindHarvesterRefineryBuilding()` | v | 6 / 6 |
| 160 | 0x0A0 | ✓ | `int GetFoundResourceZ()` | v | 2 / 2 |
| 161 | 0x0A1 | ✓ | `int GetFoundResourceY()` | v | 4 / 6 |
| 162 | 0x0A2 | ✓ | `int GetFoundResourceX()` | v | 4 / 6 |
| 163 | 0x0A3 | ✓ | `int FindResource()` | v | 2 / 2 |
| 164 | 0x0A4 | ✓ | `int HaveSomeResources()` | v | 6 / 6 |
| 165 | 0x0A5 | ✓ | `int HaveFullResources()` | v | 4 / 4 |
| 166 | 0x0A6 | ✓ | `int GetHarvesterBuildingPutLocationZ()` | v | 8 / 8 |
| 167 | 0x0A7 | ✓ | `int GetHarvesterBuildingPutLocationY()` | v | 8 / 8 |
| 168 | 0x0A8 | ✓ | `int GetHarvesterBuildingPutLocationX()` | v | 8 / 8 |
| 169 | 0x0A9 | ✓ | `void InvalidateCurrentHarvestPoint()` | v | 2 / 2 |
| 170 | 0x0AA | ✓ | `void SetCurrentHarvestPoint(int x, int y, int z)` | v | 2 / 2 |
| 171 | 0x0AB | ✓ | `unit GetHarvesterBuilding()` | v | 8 / 8 |
| 172 | 0x0AC | ✓ | `int SetHarvesterBuilding(unit building)` | v | 10 / 10 |
| 173 | 0x0AD | ✓ | `int IsPuttingResource()` | v | 2 / 2 |
| 174 | 0x0AE | ✓ | `int IsHarvesting()` | v | 8 / 2 |
| 175 | 0x0AF | ✓ | `void CallPutResource()` | v | 2 / 2 |
| 176 | 0x0B0 | ✓ | `void CallHarvest()` | v | 4 / 4 |

#### `carrier` (23)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 180 | 0x0B4 | ✓ | `unit FindSingleContainer()` | v | 8 / 8 |
| 181 | 0x0B5 | ✓ | `unit FindContainerTransportBaseBuilding()` | i | 0 / 0 |
| 182 | 0x0B6 | ✓ | `unit FindContainerRefineryBuilding()` | v | 4 / 4 |
| 183 | 0x0B7 | ✓ | `unit FindContainerMineBuilding()` | v | 6 / 6 |
| 184 | 0x0B8 | ✓ | `int GetContainerTakeLocationZ(int x, int y, int z)` | v | 10 / 10 |
| 185 | 0x0B9 | ✓ | `int GetContainerTakeLocationY(int x, int y, int z)` | v | 10 / 10 |
| 186 | 0x0BA | ✓ | `int GetContainerTakeLocationX(int x, int y, int z)` | v | 10 / 10 |
| 187 | 0x0BB | ✓ | `int GetDestinationBuildingPutLocationZ()` | v | 12 / 12 |
| 188 | 0x0BC | ✓ | `int GetDestinationBuildingPutLocationY()` | v | 12 / 12 |
| 189 | 0x0BD | ✓ | `int GetDestinationBuildingPutLocationX()` | v | 12 / 12 |
| 190 | 0x0BE | ✓ | `unit GetDestinationBuilding()` | v | 8 / 8 |
| 191 | 0x0BF | ✓ | `int SetDestinationBuilding(unit building)` | v | 8 / 8 |
| 192 | 0x0C0 | ✓ | `int GetSourceBuildingTakeLocationZ()` | v | 12 / 12 |
| 193 | 0x0C1 | ✓ | `int GetSourceBuildingTakeLocationY()` | v | 12 / 12 |
| 194 | 0x0C2 | ✓ | `int GetSourceBuildingTakeLocationX()` | v | 12 / 12 |
| 195 | 0x0C3 | ✓ | `unit GetSourceBuilding()` | v | 8 / 8 |
| 196 | 0x0C4 | ✓ | `int SetSourceBuilding(unit building)` | v | 10 / 10 |
| 197 | 0x0C5 | ✓ | `int HaveContainer()` | v | 10 / 10 |
| 198 | 0x0C6 | ✓ | `int IsPuttingContainer()` | v | 2 / 2 |
| 199 | 0x0C7 | ✓ | `int IsGettingContainer()` | v | 2 / 2 |
| 200 | 0x0C8 | ✓ | `void CallGetSingleContainer(int x, int y, int z)` | v | 2 / 2 |
| 201 | 0x0C9 | ✓ | `void CallPutContainer()` | v | 2 / 2 |
| 202 | 0x0CA | ✓ | `void CallGetContainer()` | v | 2 / 2 |

#### `repairer` (26)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 206 | 0x0CE | ✓ | `void SetUpgradeShield(int notUpgrade)` | v | 2 / 2 |
| 207 | 0x0CF | ✓ | `void SetUpgradeChasis(int notUpgrade)` | v | 2 / 2 |
| 208 | 0x0D0 | ✓ | `void SetUpgradeWeapons(int notUpgrade)` | v | 2 / 2 |
| 209 | 0x0D1 | ✓ | `int SetRepaintSideColor(int sideColor)` | v | 4 / 4 |
| 210 | 0x0D2 | ✓ | `int GetOperateOnTargetLocationZ(unit target)` | v | 26 / 22 |
| 211 | 0x0D3 | ✓ | `int GetOperateOnTargetLocationY(unit target)` | v | 26 / 22 |
| 212 | 0x0D4 | ✓ | `int GetOperateOnTargetLocationX(unit target)` | v | 26 / 22 |
| 213 | 0x0D5 | ✓ | `int IsGoodPointForOperateOnTarget(unit target, int x, int y, int z)` | v | 10 / 0 |
| 214 | 0x0D6 | ✓ | `int IsInGoodPointForOperateOnTarget(unit target)` | v | 2 / 2 |
| 215 | 0x0D7 | ✓ | `int CanBeUpgraded(unit target)` | v | 8 / 8 |
| 216 | 0x0D8 | ✓ | `int CanBeRepainted(unit target)` | v | 6 / 6 |
| 217 | 0x0D9 | ✓ | `int CanBeConverted(unit target)` | v | 10 / 10 |
| 218 | 0x0DA | ✓ | `int CanBeRepaired(unit target)` | v | 10 / 10 |
| 219 | 0x0DB | ✓ | `int CanUpgrade()` | i | 0 / 0 |
| 220 | 0x0DC | ✓ | `int CanRepaint()` | i | 0 / 0 |
| 221 | 0x0DD | ✓ | `int CanConvertBuildings()` | i | 0 / 0 |
| 222 | 0x0DE | ✓ | `int CanConvertTanks()` | i | 0 / 0 |
| 223 | 0x0DF | ✓ | `int CanRepairBuildings()` | i | 0 / 0 |
| 224 | 0x0E0 | ✓ | `int CanRepairTanks()` | i | 0 / 0 |
| 225 | 0x0E1 | ✓ | `int IsUpgrading()` | v | 2 / 2 |
| 226 | 0x0E2 | ✓ | `int IsRepainting()` | v | 2 / 2 |
| 227 | 0x0E3 | ✓ | `int IsConverting()` | v | 2 / 2 |
| 228 | 0x0E4 | ✓ | `int IsRepairing()` | v | 2 / 2 |
| 229 | 0x0E5 | ✓ | `void CallUpgrade(unit target)` | v | 2 / 2 |
| 231 | 0x0E7 | ✓ | `void CallConvert(unit target)` | v | 2 / 2 |
| 232 | 0x0E8 | ✓ | `void CallRepair(unit target)` | v | 2 / 2 |

#### `supplier` (23)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 236 | 0x0EC | ✓ | `unit FindSupplyCenter()` | v | 2 / 2 |
| 237 | 0x0ED | ✓ | `void CheckCurrentPutSupplyLocation()` | v | 2 / 2 |
| 238 | 0x0EE | ✓ | `int IsInGoodCurrentPutSupplyLocation()` | v | 2 / 2 |
| 239 | 0x0EF | ✓ | `int GetCurrentPutSupplyPositionZ()` | v | 14 / 14 |
| 240 | 0x0F0 | ✓ | `int GetCurrentPutSupplyPositionY()` | v | 16 / 16 |
| 241 | 0x0F1 | ✓ | `int GetCurrentPutSupplyPositionX()` | v | 16 / 16 |
| 242 | 0x0F2 | ✓ | `int NextObjectForSupply()` | v | 10 / 10 |
| 243 | 0x0F3 | ✓ | `int WasCurrentObjectSupplied()` | v | 2 / 2 |
| 244 | 0x0F4 | ✓ | `int CanCurrentObjectBeSupplied()` | v | 14 / 14 |
| 245 | 0x0F5 | ✓ | `unit GetCurrentObjectForSupply()` | i | 0 / 0 |
| 246 | 0x0F6 | ✓ | `int GetSupplyCenterAssemblyPositionZ()` | v | 16 / 16 |
| 247 | 0x0F7 | ✓ | `int GetSupplyCenterAssemblyPositionY()` | v | 16 / 16 |
| 248 | 0x0F8 | ✓ | `int GetSupplyCenterAssemblyPositionX()` | v | 16 / 16 |
| 249 | 0x0F9 | ✓ | `int GetSupplyCenterLoadPositionZ()` | v | 2 / 2 |
| 250 | 0x0FA | ✓ | `int GetSupplyCenterLoadPositionY()` | v | 2 / 2 |
| 251 | 0x0FB | ✓ | `int GetSupplyCenterLoadPositionX()` | v | 2 / 2 |
| 252 | 0x0FC | ✓ | `unit GetSupplyCenterBuilding()` | v | 14 / 14 |
| 253 | 0x0FD | ✓ | `int SetSupplyCenterBuilding(unit building)` | v | 4 / 4 |
| 254 | 0x0FE | ✓ | `int HaveObjectsForSupply()` | v | 10 / 10 |
| 255 | 0x0FF | ✓ | `int IsPuttingAmmo()` | v | 2 / 2 |
| 256 | 0x100 | ✓ | `int IsLoadingAmmo()` | v | 2 / 2 |
| 257 | 0x101 | ✓ | `void CallPutAmmo()` | v | 2 / 2 |
| 258 | 0x102 | ✓ | `void CallLoadAmmo()` | v | 2 / 2 |

#### `builder` (20)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 262 | 0x106 | ✓ | `int NextElementPoint()` | v | 2 / 2 |
| 263 | 0x107 | ✓ | `int HaveElementsForBuild()` | i | 0 / 0 |
| 264 | 0x108 | ✓ | `int GetCurrentElementZ()` | i | 0 / 0 |
| 265 | 0x109 | ✓ | `int GetCurrentElementY()` | i | 0 / 0 |
| 266 | 0x10A | ✓ | `int GetCurrentElementX()` | i | 0 / 0 |
| 267 | 0x10B | ✓ | `void RemoveAllElements()` | i | 0 / 0 |
| 268 | 0x10C | ✓ | `int IsGoodElementPointForBuild(int x, int y, int z)` | i | 0 / 0 |
| 269 | 0x10D | ✓ | `int AddElementPoint(int x, int y, int z)` | i | 0 / 0 |
| 270 | 0x10E | ✓ | `int AddElementsLine(int x1, int y1, int z1, int x2, int y2, int z2)` | v | 14 / 14 |
| 271 | 0x10F | ✓ | `int GetCurrentBuildLocationZ()` | v | 22 / 22 |
| 272 | 0x110 | ✓ | `int GetCurrentBuildLocationY()` | v | 22 / 22 |
| 273 | 0x111 | ✓ | `int GetCurrentBuildLocationX()` | v | 22 / 22 |
| 274 | 0x112 | ✓ | `int IsGoodPointForCurrentBuild(int x, int y, int z)` | i | 0 / 0 |
| 275 | 0x113 | ✓ | `int IsInGoodPointForCurrentBuild()` | v | 4 / 4 |
| 276 | 0x114 | ✓ | `int GetCurrentBuildType()` | i | 0 / 0 |
| 277 | 0x115 | ✓ | `void SetBuildTypeBuildElements(int buildType)` | v | 14 / 14 |
| 278 | 0x116 | ✓ | `void SetBuildTypeBuildBuilding(int x, int y, int z, int alphaAngle, int buildingID)` | v | 2 / 2 |
| 279 | 0x117 | ✓ | `int IsBuildWorking()` | v | 4 / 4 |
| 280 | 0x118 | ✓ | `void CallBuildCurrentElement()` | v | 2 / 2 |
| 281 | 0x119 | ✓ | `void CallBuildBuilding()` | v | 2 / 2 |

#### `platoon` (50)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 285 | 0x11D | ✓ | `int GetType()` | v | 4 / 2 |
| 286 | 0x11E | ✓ | `void SwapUnits(int one, int two)` | i | 0 / 0 |
| 287 | 0x11F | ✓ | `void Turn(int angle)` | v | 2 / 2 |
| 288 | 0x120 | ✓ | `void EnableFeatures(int flags, int enable)` | v | 13 / 12 |
| 289 | 0x121 | ✓ | `int InPlatoon(unit unit)` | i | 0 / 0 |
| 290 | 0x122 | ✓ | `void SetLeader(int unit)` | v | 5 / 4 |
| 291 | 0x123 | ✓ | `int GetPositionY(int unit)` | i | 0 / 0 |
| 292 | 0x124 | ✓ | `int GetPositionX(int unit)` | i | 0 / 0 |
| 293 | 0x125 | ✓ | `void SetPosition(int unit, int dx, int dy)` | v | 3 / 3 |
| 294 | 0x126 | ✓ | `punit GetUnit(int arg0)` | v | 7 / 7 |
| 295 | 0x127 | ✓ | `int GetUnitsCount()` | v | 18 / 17 |
| 296 | 0x128 | ✓ | `int GetCannonAngleToPoint(int unit, int cannonNum, int x, int y, int z)` | i | 0 / 0 |
| 297 | 0x129 | ✓ | `int GetCannonAngleToTarget(int unit, int cannonNum, unit target)` | i | 0 / 0 |
| 298 | 0x12A | ✓ | `void ClearAttacker(int unit)` | v | 2 / 2 |
| 299 | 0x12B | ✓ | `unit GetAttacker(int unit)` | v | 2 / 2 |
| 300 | 0x12C | ✓ | `int IsFrozen()` | v | 2 / 2 |
| 305 | 0x131 | ✓ | `void CallStopMoving()` | v | 12 / 11 |
| 306 | 0x132 | ✓ | `int IsMoving()` | v | 11 / 11 |
| 307 | 0x133 | ✓ | `void CallMoveToPoint(int x, int y, int z)` | v | 8 / 8 |
| 308 | 0x134 | ✓ | `void RemoveUnitFromPlatoon(unit unitToRemove)` | v | 2 / 2 |
| 309 | 0x135 | ✓ | `void AddUnitToPlatoon(unit unitToAdd)` | v | 2 / 2 |
| 310 | 0x136 | ✓ | `void SetLightsMode(int unit, int lightsMode)` | v | 3 / 2 |
| 311 | 0x137 | ✓ | `void SendSupplyRequest(int unit)` | v | 2 / 2 |
| 312 | 0x138 | ✓ | `void StopCannonFire(int unit, int cannonNum)` | i | 0 / 0 |
| 313 | 0x139 | ✓ | `void SetCannonFireMode(int unit, int cannonNum, int mode)` | v | 10 / 9 |
| 314 | 0x13A | ✓ | `int IsPointInCannonRange(int unit, int cannonNum, int x, int y, int z)` | v | 2 / 2 |
| 315 | 0x13B | ✓ | `int IsTargetInCannonRange(int unit, int cannonNum, unit target)` | v | 2 / 2 |
| 316 | 0x13C | ✓ | `void CannonFireGround(int unit, int cannonNum, int x, int y, int z, int shootCount)` | v | 2 / 2 |
| 317 | 0x13D | ✓ | `void CannonFireToTarget(int unit, int cannonNum, unit target, int shootCount)` | v | 1 / 1 |
| 318 | 0x13E | ✓ | `int GetCannonSightRange(int unit, int cannonNum)` | i | 0 / 0 |
| 319 | 0x13F | ✓ | `int GetCannonShootRange(int unit, int cannonNum)` | i | 0 / 0 |
| 320 | 0x140 | ✓ | `int GetCannonType(int unit, int cannonNum)` | i | 0 / 0 |
| 321 | 0x141 | ✓ | `int GetCannonsCount(int unit)` | i | 0 / 0 |
| 322 | 0x142 | ✓ | `void Dispose()` | v | 3 / 2 |
| 323 | 0x143 | ✓ | `void KeepFormation(int keep)` | i | 0 / 0 |
| 324 | 0x144 | ✓ | `unit FindClosestEnemyEx(int unit, int targetType)` | i | 0 / 0 |
| 325 | 0x145 | ✓ | `unit FindClosestEnemy(int unit)` | i | 0 / 0 |
| 326 | 0x146 | ✓ | `void EndEnumTargetsArray(int unit)` | i | 0 / 0 |
| 327 | 0x147 | ✓ | `unit GetNextTarget(int unit)` | i | 0 / 0 |
| 328 | 0x148 | ✓ | `int StartEnumTargetsArray(int unit)` | i | 0 / 0 |
| 329 | 0x149 | ✓ | `int GetTargetsCount(int unit)` | i | 0 / 0 |
| 330 | 0x14A | ✓ | `void SortFoundTargetsArray(int unit)` | i | 0 / 0 |
| 331 | 0x14B | ✓ | `void BuildTargetsArray(int unit, int targetType, int sideSelection, int destinationSelection)` | i | 0 / 0 |
| 332 | 0x14C | ✓ | `unit FindTarget(int unit, int targetType, int sideSelection, int kindSelection, int destinationSelection)` | v | 8 / 8 |
| 333 | 0x14D | ✓ | `int HaveShadow()` | i | 0 / 0 |
| 334 | 0x14E | ✓ | `int HaveScreamer()` | i | 0 / 0 |
| 335 | 0x14F | ✓ | `int HaveRadar()` | i | 0 / 0 |
| 336 | 0x150 | ✓ | `int HaveBanner()` | i | 0 / 0 |
| 337 | 0x151 | ✓ | `int DistanceTo(int x, int y)` | v | 2 / 2 |
| 348 | 0x15C | ✓ | `void NextCommand(int prevCommandStatus)` | v | 9 / 9 |

#### `punit` (18)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 979 | 0x3D3 | ✓ | `void CommandMove(int x, int y, int z)` | v | 34 / 34 |
| 1202 | 0x4B2 | ✓ | `void CommandEnter(unit buildingOrUnitsTransporter)` | v | 1 / 1 |
| 1203 | 0x4B3 | ✓ | `void CommandSetContainerDestination(unit refineryOrTransportBase)` | i | 0 / 0 |
| 1204 | 0x4B4 | ✓ | `void CommandGetSingleContainer(unit container)` | i | 0 / 0 |
| 1205 | 0x4B5 | ✓ | `void CommandSetContainerSource(unit buildingMine)` | i | 0 / 0 |
| 1206 | 0x4B6 | ✓ | `void CommandUpgrade(unit target)` | i | 0 / 0 |
| 1207 | 0x4B7 | ✓ | `void CommandRepaint(unit target)` | i | 0 / 0 |
| 1208 | 0x4B8 | ✓ | `void CommandConvert(unit target)` | i | 0 / 0 |
| 1209 | 0x4B9 | ✓ | `void CommandRepair(unit target)` | i | 0 / 0 |
| 1210 | 0x4BA | ✓ | `void CommandSetHarvestPoint(int x, int y, int z)` | i | 0 / 0 |
| 1211 | 0x4BB | ✓ | `void CommandPatrol(int x, int y, int z)` | i | 0 / 0 |
| 1212 | 0x4BC | ✓ | `void CommandHoldPosition()` | i | 0 / 0 |
| 1213 | 0x4BD | ✓ | `void CommandEscort(unit escortTarget)` | i | 0 / 0 |
| 1214 | 0x4BE | ✓ | `void CommandAttackOnPoint(int x, int y, int z)` | i | 0 / 0 |
| 1215 | 0x4BF | ✓ | `void CommandAttack(unit target)` | v | 2 / 2 |
| 1216 | 0x4C0 | ✓ | `void CommandMove(int x, int y, int z)` | v | 1 / 1 |
| 1217 | 0x4C1 | ✓ | `void CommandLand()` | i | 0 / 0 |
| 1218 | 0x4C2 | ✓ | `void CommandStop()` | v | 3 / 3 |

#### `undocumented` (3)

| id | hex | this | signature | conf | uses 2.8.7 / 1.0 |
|---:|---:|:---:|---|:---:|---:|
| 70 | 0x046 | ✓ | `int CallMoveAndLandToPoint(int arg0, int arg1, int arg2)` — not in the SDK reference | v | 17 / 14 |
| 230 | 0x0E6 | ✓ | `int CallRepaint(int arg0, int arg1)` — not in the SDK reference | v | 2 / 2 |
| 1236 | 0x4D4 |  | `int IsPlayer(int arg0)` — not in the SDK reference | v | 4 / 0 |
