# RealDebuffs

A Dalamud plugin that renders configurable visual effects from FFXIV statuses. Effects are composed from shared scene primitives, materials, particles, liquid/coating simulation and GPU renderers.

## Architecture

A frame flows one way, and each step has one owner:

| Step | Owner | Does |
| --- | --- | --- |
| Which effects are on | `EffectManager` | Statuses, settings and fades; each active effect emits into one `EffectScene` |
| Painter's order | `SceneRenderer`, `DrawSchedule` | Vignette, regions, strokes with their coats and particles, free particles |
| What gets drawn | Materials | Pack `GpuBatch` / `FxBatch`. They never see an ImGui draw list |
| Reaching the screen | `Gpu/FramePresenter` | The only `IFrameSurface`: GPU capabilities, image placement, both renderers |

- **`GpuBatch` / `GpuRenderer`** (`Gpu/Gpu3D.hlsl`): 3D geometry, ribbons, and *paint* strips. `GpuBatch.Under` is a second picture for what lies below everything.
- **`FxBatch` / `FxRenderer`** (`Gpu/Fx.hlsl`): sprites, strands and fullscreen styles.
- **`MeshBuilder`**: flat translucent shapes authored on the CPU (grids, strips, tents, radial pools), flushed as paint.
- **`CoatSet`** tracks surface films, transfers and mass accounting; **`LiquidField`** handles flowing liquid and Dropsy's reservoir.
- **`MaterialRegistry`** resolves effect defaults, user overrides and role fallbacks. `DrawGuard` isolates material draw failures.

All drawing goes through the GPU. Without its renderer a material skips; there is no CPU fallback. Simulation, shape layout and per-vertex colour for paint still run on the CPU.

## Main code map

| Area | Location |
| --- | --- |
| Effect implementations | `Effects/` |
| Screen afflictions (twelve small effects) | `Effects/Afflictions/` |
| Shared scene, helpers and registry | `Effects/Framework/Core/`, `Registry/` |
| Materials and particles | `Effects/Framework/Materials/`, `Particles/` |
| GPU batch systems | `Effects/Framework/Gpu/` |
| Coats and liquid | `Effects/Framework/Systems/Coat/`, `Systems/Liquid/` |
| D3D renderers and shaders | `Gpu/` |
| Settings and persistence | `SettingsPanels.cs`, `Configuration.cs`, `Statuses.cs` |
| Headless harness | `../../harness/` |

## Adding an effect

A screen-wide look with no simulation: derive an `AfflictionEffect` (status name, vignette, look name) and an `AfflictionLook` that draws as a function of cast age. See `Effects/Afflictions/`.

Anything with simulation or swappable strokes and particles:

1. Derive from `SceneEffect` and register the new `DebuffKind` at the end of the enum.
2. Override `Emit(EffectScene scene, in CastFrame frame)`; use `frame.Px` for screen-scaled dimensions and handle `Fresh`/`Resized` for screen-anchored layouts.
3. Add materials through the existing material interfaces and registry. Give each material a public parameterless constructor and unique `NaturalLanguageWords` where applicable.
4. Expose replaceable slots through `IHasSwappableSlots`; implement `IReceivesStacks` when stack count affects the effect.

Either way: append new material names to `CodeIds`, add the effect to `EFFECTS` in `rd.sh`, and re-record `harness/batch_golden.txt`.

## Important invariants

- `DebuffKind` and `CodeIds` are serialized identifiers: append values; never reorder existing entries.
- Keep coat mass conserved. Every loss must pass through a named sink.
- Host geometry is the source of truth for coat charts; do not duplicate host geometry calculations.
- Resolve override-aware colours during drawing, not in constructors or static initialization.
- GPU batch order is part of the visual output. Preserve placement of under/main layers and painter-order submissions.
- Paint under the main picture's solids (a region, a background) goes in `GpuBatch.Under`: main-picture ribbons draw after solids and are depth-tested against them.
- A look that uses `FxBatch.Drain` rewrites pixels from the game capture, so it must draw first (`DrawOrder` -1).

## Build and test

Build the plugin from the project directory with the local Dalamud development install configured:

```powershell
dotnet build -c Release
```

Run the headless suite from the workpack root:

```sh
bash rd.sh check
bash gpu_lab/run.sh check
```

Host code can be type-checked anywhere against the real Dalamud assemblies (all but the three Vortice files):

```sh
DALAMUD=/path/to/dalamud-distrib dotnet build hostcheck
```

The harness validates simulation and GPU packing/shader behavior, but it does not reproduce FFXIV's live camera, depth buffer, UI ordering or target hardware. Verify those in game.
