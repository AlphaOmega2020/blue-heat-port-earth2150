# Contributing

Thanks for looking at Blue Heat Port. Open work is in the [issues](https://github.com/N2Devil/blue-heat-port-earth2150/issues) (overview: [TODO.md](TODO.md)); architecture and status are in the [roadmap](docs/ROADMAP.md), every run and test command in [docs/roadmap/running-and-qa.md](docs/roadmap/running-and-qa.md). Working with an AI coding agent: it reads [AGENTS.md](AGENTS.md) (Claude Code through [CLAUDE.md](CLAUDE.md)).

## Code rules

1. **Nullable reference types are on in every project, and nullable warnings are errors.** `Directory.Build.props` enforces this for all of our projects (not for `third_party/`). Check for `null` instead of silencing the compiler with `!`; use `!` only where the value is proven non-null and say why in a comment.
2. **No heap allocations in hot paths.** Hot paths are the simulation tick (`SimWorld.Step` and everything it calls), per-frame code (`_Process`, `_PhysicsProcess`, `_Input` for frequent events), HUD updates and render helpers. There:
   - reuse lists, arrays and buffers instead of creating new ones;
   - avoid LINQ, lambdas that capture variables, string formatting and concatenation, boxing and `params` arrays;
   - use cached `StringName`s for shader parameters and node names;
   - take effects and projectiles from pools.

   Allocations are fine in loading code, menus, dialogs and one-off actions; readability wins there.
3. **The simulation is deterministic.** It runs in lockstep on every network peer and is replayed tick for tick; the computer players and mission scripts run on every peer too. Game state uses fixed-point maths (`Fix`). The computer players may score their choices with `double`, but only with + − × ÷ and `Math.Sqrt`, which IEEE 754 makes exact on every machine. No floating-point functions from the C runtime (`Math.Pow`, `Math.Exp`, trigonometry) in decisions, no unseeded randomness and no wall clock. The replay self-test must pass.
4. **Zero warnings, green tests.** The solution builds with 0 warnings, and `dotnet test` passes, before anything is merged. `Directory.Build.props` turns every warning into an error (NuGet vulnerability advisories excepted). Package versions are set once, in `Directory.Packages.props`.
5. **Texts:** the port's own UI texts go through `UiText`, keyed by the German source text, and are translated in all five languages. See [docs/STYLE.md](docs/STYLE.md).
6. **No original content in the repository.** No game files, no assets made from them, no text from the original's language files and no text from TopWare's EarthC SDK. The port reads everything from the player's own installation at runtime.

## Ahead-of-time compilation

Blue Heat Port doesn't use .NET Native AOT. In Godot it is fully supported only where it's mandatory (iOS); on desktop it's experimental, and it restricts reflection, which the JSON saves rely on. ReadyToRun compilation is the cheaper way to cut JIT hitches and is being evaluated in the issues.

## Line endings and editing

Source files use CRLF line endings. Don't run tools that rewrite them (e.g. `sed -i` in Git Bash on Windows).
