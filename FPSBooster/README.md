# FPSBooster 0.3.0.146

FPSBooster is a Dalamud plugin for FFXIV. Housing-furniture visibility culling is its production feature. The other tabs are opt-in research tools and prototypes for GPU rendering, collision, textures, VFX, models, liquid effects, and tentacle effects; do not assume those experiments are production-ready.

## Current release

- **Shared game-scene access.** `Gpu/GameScene.cs` and `Gpu/SceneDepth.cs` provide the draw-time `Control.ViewProjection` camera, the game's depth/backbuffer targets, and a cached shader view over the depth texture. Liquid Lab, Housing Grass, the Collision Lab, and RD Research now use this path; Tentacle Grab already did. Shaders receive the rendered depth dimensions rather than the texture allocation size.
- **First-use GPU setup.** Shared Liquid Lab GPU resources are created on demand. The old initialize/destroy controls and scene-depth capture tools are gone; Liquid Lab reports creation errors and offers **Retry**.
- **Tentacle Grab renderer.** The C# CPU renderer and automatic fallback were removed in 0.3.0.145. The GPU renderer reports errors and stops until **Retry** rather than silently switching renderers. Tentacle Lab's 2D-stroke path and optional lit-mesh mode remain separate.
- **Validation.** `MANIFEST.md` records the release evidence: 325 headless checks passed, while the real plugin build and the 0.3.0.146 in-game camera/depth behavior remain unverified. Check the manifest before treating a research feature as validated.

## Build

Requires the .NET 10 SDK (10.0.101 or newer) and Dalamud development files. Set `DALAMUD_HOME` to the Dalamud development directory (the project comment identifies `%APPDATA%\XIVLauncher\addon\Hooks\dev`). The plugin targets `net10.0-windows`, uses Dalamud.NET.Sdk 15, Vortice.Direct3D11 3.8.3, and Penumbra.Api 5.19.2.

From the FPSBooster project folder:

```powershell
dotnet restore
dotnet build -c Release
```

## Headless tentacle tests

Requires the .NET 10 SDK (10.0.101 or newer). The test project targets plain `net10.0`, uses stubs and Dalamud-free math/solver code, has no third-party package references, and does not require Dalamud. Run from the FPSBooster project folder:

```powershell
dotnet run --project Tests\NativeTentacle\NativeTentacle.Tests.csproj -c Release -- posefeedback
```

Run every headless group with:

```powershell
dotnet run --project Tests\NativeTentacle\NativeTentacle.Tests.csproj -c Release -- all
```

The project-local `nuget.config` intentionally clears external package sources; framework reference packs must be available from the installed .NET 10 SDK. If restore requests a different framework pack, inspect inherited `Directory.Build.props` / `Directory.Build.targets` outside this project.

## Commands

- `/fpsbooster` (also `/fpsbooster config` or `/fpsbooster settings`) toggles the settings window.
- `/fpsbooster on` and `/fpsbooster off` enable or disable housing culling.
- `/fpsbooster test` opens the settings window and explains the hold-to-preview controls on the Housing tab. Release the test button to restore furniture visibility.

## Features

- **Performance:** framework-update interval and FPSBooster culling-cost measurements. This is not a GPU or presentation-latency profiler.
- **Housing:** camera-aware furniture visibility culling, distance/height limits, and safety exclusions. Temporary hide-all previews apply only while their button is held.
- **Housing Grass:** experimental GPU grass placement in outdoor housing wards. It samples BGCollision around the player, flood-fills the connected surface matching the player's foot material, fits a bounded square, and samples ground height for blade roots. Material boundaries and fit quality still need in-game validation.
- **Native Textures:** SqPack `.tex` inspection, selective mip reads, a progressive-upload preview on a plugin-owned texture, and opt-in native lifecycle diagnostics. The lifecycle probe is observational; it does not modify FFXIV's texture streaming.
- **VFX:** native AVFX inspection/spawning, a searchable game-asset catalogue, and experimental native Camera-binder support using temporary Penumbra replacements.
- **Native Models:** experimental one-object `BattleCharacter` clone with temporary Penumbra model/material/skeleton replacement and a 16-bone Havok deformation test. This is a research harness, not a production renderer; read `DLL_REFERENCE_NOTES.md` before testing.
- **Liquid Lab:** one tab for the 2D Surface solver, BGCollision-grounded patch, 3D particle fluid, and Character Drips. Drips supports free Water beads, cohesive Drool/Slime strands, custom bone anchors, and persistent ground pools.
- **Collision Lab:** BGCollision ray/sweep sampling and ground-frame visualization.
- **RD Research:** isolated rendering and attachment-anchor experiments for RealDebuffs.
- **Tentacle Lab:** an experimental world-space Disease-strand rig, shown through the vendored 2D overlay and optionally as a lit 3D mesh. The native-model driver path is a separate research harness.
- **Tentacle Grab:** an experimental four-strand procedural 3D mesh test. GPU-expanded tubes and sucker rows use fixed world-space roots, scene-depth occlusion, game lighting, and plugin-computed ground/contact shadows. It discovers forearms and shins, wraps them with a skin-aware coil, and can run an 18-segment post-animation body-pose solver for tugging, lifting, hanging, or pinning. Movement restraint follows the configurable held-limb threshold; the legacy all-four-only rule and per-limb slowdown/input scaling have been removed. See `MANIFEST.md` and `RESEARCH_BUILD.md` for limitations and current research status.

## Safety and scope

Native structures, signatures, hooks, and resource layouts are game-version-sensitive. Use native capture only for a specific test and stop it when finished. Texture lifecycle hooks are observational and call the original functions. GPU texture/fluid previews use plugin-owned D3D11 resources; they do not demonstrate that modifying FFXIV-owned resources is safe. Tentacle Grab's pose layer changes the local rendered skeleton only; it does not write player world position, hitbox, collision, velocity, or physics. It is not a server-side movement freeze, and it can conflict with other plugins that edit the same pose.

See [MANIFEST.md](MANIFEST.md) for the authoritative release history and validation record, [RESEARCH_BUILD.md](RESEARCH_BUILD.md) for the current engineering handoff, and [DLL_REFERENCE_NOTES.md](DLL_REFERENCE_NOTES.md) for native model/DLL research.
