# FPSBooster 0.3.0.147

FPSBooster is a Dalamud plugin for FFXIV. Housing-furniture visibility culling is its production feature; the other tabs are opt-in research tools and prototypes, not production-ready systems.

## Current release

0.3.0.147 adds spread/overhead/behind-the-back Tentacle Grab arm poses, wrists tied to the lumbar area for two-ankle hangs, and temporary relief-tentacle handoffs (up to eight strands). Optional jump and right-mouse input hooks extend movement restraint but remain unverified in game. See `MANIFEST.md` for the complete release history and validation evidence.

## Build

Requires the .NET 10 SDK (10.0.101 or newer) and Dalamud development files. Set `DALAMUD_HOME` to that directory (normally `%APPDATA%\XIVLauncher\addon\Hooks\dev`). The plugin targets `net10.0-windows`, uses Dalamud.NET.Sdk 15, Vortice.Direct3D11 3.8.3, and Penumbra.Api 5.19.2.

From the FPSBooster project folder:

```powershell
dotnet restore
dotnet build -c Release
```

## Headless tentacle tests

The isolated test project targets plain `net10.0`, uses stubs and Dalamud-free code, and has no third-party package or Dalamud dependency. It requires the .NET 10 SDK. Run from the project folder; pass a group name to select a group or `all` to run the full suite:

```powershell
dotnet run --project Tests\NativeTentacle\NativeTentacle.Tests.csproj -c Release -- posefeedback
dotnet run --project Tests\NativeTentacle\NativeTentacle.Tests.csproj -c Release -- all
```

The project-local `nuget.config` clears external package sources; required framework reference packs must be installed with the SDK. If restore requests another framework pack, inspect inherited `Directory.Build.props` / `Directory.Build.targets` outside this project.

## Commands

- `/fpsbooster` (also `/fpsbooster config` or `/fpsbooster settings`) toggles the settings window.
- `/fpsbooster on` and `/fpsbooster off` enable or disable housing culling.
- `/fpsbooster test` opens the settings window and explains the hold-to-preview controls on the Housing tab; release the test button to restore furniture visibility.

## Features

- **Performance:** framework-update interval and culling-cost measurements; not a GPU or presentation-latency profiler.
- **Housing:** camera-aware furniture culling, distance/height limits, safety exclusions, and hold-to-preview hide-all.
- **Housing Grass:** experimental GPU grass uses BGCollision's player-foot-material flood fill, bounded square fit, and sampled blade-root heights; fit quality and material boundaries still need in-game validation.
- **Native Textures:** SqPack `.tex` inspection, selective mip reads, progressive upload on plugin-owned textures, and observational lifecycle diagnostics. The probe does not modify FFXIV texture streaming.
- **VFX:** native AVFX inspection/spawning, searchable game-asset catalogue, and experimental Camera-binder support through temporary Penumbra replacements.
- **Native Models:** research-only one-object `BattleCharacter` clone with temporary Penumbra model/material/skeleton replacement and a 16-bone Havok deformation test; see `DLL_REFERENCE_NOTES.md` before testing.
- **Liquid Lab:** 2D Surface, BGCollision-grounded patch, 3D particle fluid, and Character Drips. Drips supports Water beads, cohesive Drool/Slime strands, custom bone anchors, and persistent ground pools.
- **Collision Lab:** BGCollision ray/sweep sampling and ground-frame visualization.
- **RD Research:** isolated rendering and attachment-anchor experiments for RealDebuffs.
- **Tentacle Lab:** experimental world-space Disease-strand rig, 2D overlay, optional lit 3D mesh, and a separate native-model driver research path.
- **Tentacle Grab:** experimental world-space GPU tentacles (four primary plus up to four temporary relief strands), forearm/shin discovery, skin-aware coils, and an 18-segment post-animation local body-pose solver for tugging, lifting, hanging, or pinning. Movement restraint filters ground/flight input at its configured held-limb threshold; optional jump/right-mouse hooks are separate and unverified. The pose layer changes only the locally rendered skeleton, not player world position, hitbox, collision, velocity, or physics; it is not a server-side movement freeze and may conflict with other pose-editing plugins.

## Safety and scope

Native structures, signatures, hooks, and resource layouts are game-version-sensitive. Capture native data only for a specific test and stop when finished. Detours call the original function except where an action is intentionally vetoed during restraint; texture lifecycle hooks are observational and call the originals. GPU previews use plugin-owned D3D11 resources and do not establish that modifying FFXIV-owned resources is safe. Tentacle Grab is not a server-side movement freeze. See `MANIFEST.md` for release status, `RESEARCH_BUILD.md` for the engineering handoff, and `DLL_REFERENCE_NOTES.md` for native model/DLL research.
