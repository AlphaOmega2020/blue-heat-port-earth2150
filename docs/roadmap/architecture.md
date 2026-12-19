# Architecture

Part of the [roadmap](../ROADMAP.md).

## Architecture

```
src/Earth2150.Formats     engine-agnostic readers for the original data (net11.0, no Godot)
  Wd/                     WD archives + GameFileSystem (UpdateNNN.wd overrides base archives)
  Tex/                    TEX textures (RGBA8 + mip chains, containers, terrain tile sets)
  Msh/                    MSH meshes via EarthTool.MSH (third_party/EarthTool, MIT)
  (Lnd/ Mis/ Par/ Audio/ Text/ ...)   in progress
src/Earth2150.Simulation  (planned) deterministic game simulation, no Godot dependency
game/                     Godot project: rendering, input, UI, audio
  src/Core                asset access + caching, coordinate conversion
  src/Rendering           TEX→Image/Texture, MSH→node tree, materials, part animation
  src/Camera              RtsCamera
  src/Controls            rebindable hotkeys (KeyActions, KeyBindingMap, InputBindings), selection
tools/Earth2150.Probe     CLI that validates readers against a real install and exports PNGs
tools/re                  Python reverse-engineering scripts
docs/formats              file format specs
```

Key decisions:
- **Runtime loading from the original install** (auto-detected via the GOG registry, `EARTH2150_DIR` or `--game-dir=`). Nothing copyrighted lives in the repo (`.gitignore` blocks original file types).
- **Coordinate system:** the game is left-handed (X/Y ground, Y south, Z up, 1 unit = 1 terrain cell). It maps to Godot as `(x, y, z) → (x, z, y)`. MSH model space is game space at heading 64 (+X front, +Y right/south, +Z up); EarthTool's decoder negates Y, so its decoded vectors map as `(x, y, z) → (x, z, −y)` (`GameSpace.FromMsh`, the same basis as EarthTool's glTF export) with the triangle order reversed to stay clockwise (99.6% of 76,867 triangles agree with their normals). Until 2026-10-16 the remake used decoded Y as south and drew every model mirrored north–south; level walls, bridge railings, mount headings and the globe's world map prove the convention (see `GameSpace` and [LND.md §2.3](../formats/LND.md)).
- **Simulation separated from presentation.** The sim runs at a fixed tick with deterministic math, which enables lockstep multiplayer and replays later. Godot only interpolates and renders.
- **Upgraded models without the MSH round trip.** Replacement `.glb` files exported from Blender will be loaded directly, overriding the original mesh of the same name. Node names follow EarthTool's conventions (`ET_Turret_1`, `ET_SpotLight_1`, ...) so turrets, lights and effects keep working. EarthTool's `msh export` gives artists the original as a starting point.

## Format coverage

Format coverage against the GOG install (verified with `Earth2150.Probe`):

| Data | Files | Status |
|---|---|---|
| WD archives | 21 | all parse |
| MSH meshes | 1066 (875 static, 191 effects) | all decode; static meshes render in Godot; building footprints (4×4 occupancy masks), see [MSH.md](../formats/MSH.md) |
| TEX textures | 553 | all decode (RGBA order verified visually) |
| LND terrain / MIS missions | 109 / 109 | all parse in C# and load in Godot (auto-tiling, water, objects, units), see [LND.md](../formats/LND.md), [MIS.md](../formats/MIS.md) |
| PAR rules | 1324 entities, 225 research | all parse (round-trip byte-exact), see [PAR.md](../formats/PAR.md) |
| objdef loadouts | 100 mounts, 19 sub-mounts | parsed; units are assembled from chassis + weapons |
| ECO scripts | 279 | native x86 code (64 instruction forms); all disassemble; 365 engine functions named. Plan: C# x86-subset interpreter, see [ECO.md](../formats/ECO.md) |
| Sounds (WPK/WAV) | 566 packs, 1797 waves | all parse, see [AUDIO_TEXT.md](../formats/AUDIO_TEXT.md) |
| Language / subtitles / credits | 3309 strings | all parse (German install) |
| Music / video | 30 tracks, 58 clips | catalogued; need a one-time ffmpeg conversion (MP2 → Ogg, MPEG-1/AVI → Theora) |
