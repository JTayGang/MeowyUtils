# RealDebuffs

A Dalamud plugin that renders configurable visual effects from FFXIV statuses. Effects are composed from shared scene primitives, materials, particles, liquid/coating simulation and GPU renderers.

## Architecture

- **`EffectManager`** collects active effects and emits them into one `EffectScene` each frame.
- **`SceneRenderer`** advances shared simulation and draws CPU-side scene work through registered materials.
- **`GpuBatch` / `GpuRenderer`** pack and render 3D GPU geometry (`Gpu/Gpu3D.hlsl`).
- **`FxBatch` / `FxRenderer`** pack and render fullscreen/screen-space GPU effects (`Gpu/Fx.hlsl`).
- **`CoatSet`** tracks surface films, transfers and mass accounting; **`LiquidField`** handles flowing liquid and Dropsy's reservoir.
- **`MaterialRegistry`** resolves effect defaults, user overrides and role fallbacks. `DrawGuard` isolates material draw failures.

GPU-only materials do not fall back to CPU meshes when their renderer is unavailable; they skip drawing. Simulation, effect timing, particle emission and other non-rendering work may still run on the CPU.

## Main code map

| Area | Location |
| --- | --- |
| Effect implementations | `Effects/` |
| Shared scene, helpers and registry | `Effects/Framework/Core/`, `Registry/` |
| Materials and particles | `Effects/Framework/Materials/`, `Particles/` |
| GPU batch systems | `Effects/Framework/Gpu/` |
| Coats and liquid | `Effects/Framework/Systems/Coat/`, `Systems/Liquid/` |
| D3D renderers and shaders | `Gpu/` |
| Settings and persistence | `SettingsPanels.cs`, `Configuration.cs`, `Statuses.cs` |
| Headless harness | `../../harness/` |

## Adding an effect

1. Derive from `SceneEffect` and register the new `DebuffKind` at the end of the enum.
2. Override `Emit(EffectScene scene, in CastFrame frame)`; use `frame.Px` for screen-scaled dimensions and handle `Fresh`/`Resized` for screen-anchored layouts.
3. Add materials through the existing material interfaces and registry. Give each material a public parameterless constructor and unique `NaturalLanguageWords` where applicable.
4. Expose replaceable slots through `IHasSwappableSlots`; implement `IReceivesStacks` when stack count affects the effect.
5. Add deterministic harness coverage for simulation, ordering and any new GPU packing format.

## Important invariants

- `DebuffKind` and `CodeIds` are serialized identifiers: append values; never reorder existing entries.
- Keep coat mass conserved. Every loss must pass through a named sink.
- Host geometry is the source of truth for coat charts; do not duplicate host geometry calculations.
- Resolve override-aware colours during drawing, not in constructors or static initialization.
- GPU batch order is part of the visual output. Preserve placement of under/main layers and painter-order submissions.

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

The harness validates supported CPU paths and GPU packing/shader behavior, but it does not reproduce FFXIV's live camera, depth buffer, UI ordering or target hardware. Verify those in game.
