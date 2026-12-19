# AGENTS.md

Instructions for AI coding agents (and the people running them) working on Blue Heat Port. Human contributors: the same rules are in [CONTRIBUTING.md](CONTRIBUTING.md).

## The project

Blue Heat Port is an engine port of *Earth 2150: Escape from the Blue Planet* in Godot 4.8 .NET (C#) on .NET 11. The goal is parity with the original, as close as possible ([FEATURES.md](FEATURES.md)). The port contains no original content: it reads the game's data from the player's own installation at runtime.

| Path | What |
|---|---|
| `src/Earth2150.Formats` | Readers for the original's files (WD, TEX, MSH, LND, MIS, PAR, audio, text). No Godot. |
| `src/Earth2150.Simulation` | The deterministic simulation (fixed point, 20 ticks per second). No Godot. |
| `src/Earth2150.Scripting` | Interpreter for the original's compiled ECO mission scripts (x86 code). |
| `src/Earth2150.Mission` | Mission and campaign runtime, game types, the AI scripts' bridge. |
| `game/` | The Godot project: rendering, input, HUD, menus, audio, the computer players (`game/src/AI`). |
| `tests/` | xUnit tests, one project per area. |
| `tools/` | Probe CLI, installer, art and balance scripts. |
| `third_party/EarthTool` | Submodule (MIT). Don't edit it; our build rules don't apply there. |

## Build and test

```powershell
dotnet build Earth2150.sln     # must end with 0 warnings: every warning is an error (Directory.Build.props)
dotnet test Earth2150.sln      # must be green
```

Tests that read the original game look for an installation (GOG registry or `EARTH2150_DIR`). Without one, several of them pass with a note instead of testing, so a green run without the game proves less.

With the game installed, Godot runs check the whole game (`$godot` is the Godot 4.8 .NET executable):

```powershell
& $godot --path game --headless --audio-driver Dummy -- --smoke-levels --no-save *> smoke.log
& $godot --path game --headless --audio-driver Dummy -- --level=_Skirmish8 --replay-selftest=600 --no-save --save-dir=<scratch dir> *> replay.log
```

- `--smoke-levels[=PREFIX]` loads every level (or those whose id starts with PREFIX) and simulates a minute of each. Run it after changes to loading, rules or the simulation.
- `--replay-selftest=600` saves, loads and replays a game and compares state hashes. Run it after every simulation change.

Every other run command (QA driver, AI and balance runners, benchmarks) is in [docs/roadmap/running-and-qa.md](docs/roadmap/running-and-qa.md).

## Running the game in automated runs

The person whose PC you run on is usually using it at the same time. Godot windows must never appear or take focus:

- Without pictures, run `--headless`.
- For screenshots, use the off-screen window: `--position -32000,-32000` before `--`, and `--capture` after it.
- Always pass `--no-save` after `--`, so a run never touches the player's saves and settings.
- Always pass `--audio-driver Dummy`.
- Redirect output to a log file (`*> run.log`) and search it afterwards. Don't pipe Godot's output into `Select-Object -First` or `head`; that can hang the run.
- Temporary capture scenes and drivers are fine, but delete them afterwards and never commit them.

## Rules

The full rules with reasons are in [CONTRIBUTING.md](CONTRIBUTING.md). In short:

1. **Nullable reference types are on, and nullable warnings are errors.** Check for `null`; use `!` only where a value is proven non-null, with a comment saying why.
2. **No heap allocations in hot paths**: the simulation tick, per-frame code, HUD updates, render helpers. Reuse buffers, avoid LINQ, capturing lambdas and string building there.
3. **The simulation is deterministic.** It runs in lockstep on every network peer and replays tick for tick. The computer players and mission scripts run on every peer too, so the rules below apply to them as well.
   - Game state uses `Fix` (48.16 fixed point), never `float`/`double`.
   - The computer players may score their choices with `double`, but only with + − × ÷ and `Math.Sqrt`: IEEE 754 makes these exact, so every x64 PC gets the same result. If a score ever causes a desync, move it to `Fix`.
   - No `Math.Pow`, `Math.Exp`, `Math.Log` or trigonometry in anything that decides: their results may differ between runtimes and CPUs.
   - No unseeded randomness, no wall clock, no `string.GetHashCode()` (it differs per process).
   - The simulation never depends on a client option: presentation may differ between players, rules may not.
4. **Zero warnings, green tests** before anything is merged.
5. **Texts:**
   - The port's own UI texts go through `UiText.L/F/N/P`, keyed by the German source text.
   - Add every new text to `game/i18n/en.po`, `fr.po`, `pl.po` and `ru.po`. `UiTextTests` fails on a missing or unused entry and rewrites `game/i18n/template.pot` itself.
   - French puts a no-break space (U+00A0) before `: ; ! ? %` and inside « ».
   - Style and glossaries: [docs/STYLE.md](docs/STYLE.md) and [docs/i18n/](docs/i18n/).
6. **No original content in the repository**:
   - no game files, and no assets made from them;
   - no text from the original's `.lan` language files;
   - no text or code from TopWare's EarthC SDK.

   Findings read from `Earth2150.exe` are described in our own words, with the addresses as evidence.

## Working conventions

- **Parity first.** Before changing a rule, find out what the original does: its PAR rules, its scripts, or its executable. Write the evidence into the code comment and the area's roadmap file. Modern additions must not change the original's rules unless they are an option.
- **Match the surrounding code**: naming, comment density, partial-class layout (`SimWorld.<Area>.cs`, `GameHud.<Area>.cs`, `QaDriver.<Area>.cs`).
- **Line endings are CRLF.** Don't use tools that rewrite them (e.g. `sed -i` in Git Bash on Windows). When Godot creates a `.cs.uid` file next to a new script, commit it with the script.
- **Work from an issue.** Open work is in the [GitHub issues](https://github.com/N2Devil/blue-heat-port-earth2150/issues) (overview: [TODO.md](TODO.md)). Branch from `main` and open a pull request; reference the issue.
- **Keep the status files current.** When a feature's status changes, update its line in [FEATURES.md](FEATURES.md) and [TODO.md](TODO.md), and its area file under [docs/roadmap/](docs/roadmap/).

## Where things are documented

| Document | Contents |
|---|---|
| [FEATURES.md](FEATURES.md) | The parity goal and every feature's status, with issue links |
| [TODO.md](TODO.md) | Open work by area, linked to the issues |
| [CONTRIBUTING.md](CONTRIBUTING.md) | Code rules with reasons |
| [docs/ROADMAP.md](docs/ROADMAP.md) | Milestones and the index of the roadmap files |
| [docs/roadmap/](docs/roadmap/) | Status, design and evidence per area (simulation, campaign, interface, AI, performance, …) |
| [docs/formats/](docs/formats/) | The original's file formats and how they were verified |
| [docs/STYLE.md](docs/STYLE.md) | Writing style and glossaries for the UI texts |
