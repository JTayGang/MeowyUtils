# FPSBooster

Dalamud plugin for FFXIV. The production feature is housing-furniture visibility culling. The remaining tabs are opt-in tools for investigating native rendering, collision, textures, VFX, and GPU effects; treat them as research tools unless noted below.

## Build

Requires the .NET 10 SDK (10.0.101 or newer) and Dalamud development files. Set `DALAMUD_HOME` to the Dalamud development directory, then run:

```powershell
dotnet restore
dotnet build -c Release
```

In game: `/fpsbooster` opens the window; `/fpsbooster on` and `/fpsbooster off` toggle housing culling; `/fpsbooster test` opens the Housing test controls.

## Features

- **Performance** — framework-update interval and FPSBooster culling-cost measurements. It is not a GPU or presentation-latency profiler.
- **Housing** — camera-aware furniture visibility culling with distance/height limits and safety exclusions. Temporary hide-all controls act only while held.
- **Housing Grass** — experimental GPU grass placement on outdoor plots. Plot identity/frontage inference is still being investigated; do not treat its auto-fit as reliable yet.
- **Native Textures** — SqPack `.tex` inspection, selective mip reads, plugin-owned progressive-upload preview, and opt-in native lifecycle diagnostics. The preview does not replace or progressively upload FFXIV-owned textures.
- **VFX** — native AVFX inspection/spawning, searchable game-asset catalogue, and experimental native Camera-binder support. Camera-binder injection can create temporary Penumbra replacements; see `RESEARCH_BUILD.md` before testing or cleaning them up.
- **Liquid Lab** — one tab containing the 2D surface solver, BGCollision-grounded patch, 3D particle fluid, and character-drip/puddle experiment. The 2D solver is shared with the grounded patch; scene-depth controls live under Grounded Patch.
- **Collision Lab** — BGCollision ray/sweep sampling and ground-frame visualization.
- **RD Research** — isolated rendering and attachment-anchor experiments for RealDebuffs.

## Safety and scope

Native structures, signatures, hooks, and resource layouts are game-version-sensitive. Enable native capture only for a specific test and stop it when finished. Texture lifecycle hooks are observational and call the original functions. GPU texture/fluid previews use plugin-owned D3D11 resources; they are not evidence that FFXIV's own resources can be modified safely.

See **[RESEARCH_BUILD.md](RESEARCH_BUILD.md)** for the concise developer handoff: source map, verified implementation patterns, retired approaches, and current unfinished work. Historical release-by-release test logs were intentionally removed; Git/source history is the place for that detail.


## Character Drips mouth anchor

- Uses the tested lower-lip pair `j_f_dlip_02_1` + `j_f_dlip_02_r` on face partial P1 (B64/B65 on the user's YAS/Rue+ skeleton). Selects the first available Havok pose per partial from slots 0–3, matching SimpleHeels LivePose.
- Mirrors LivePose's partial-skeleton mapping: single-root connections use `ConnectedBoneIndex` → `ConnectedParentBoneIndex`; multi-root connections match root names against P0. The read-only mouth transform applies the mapped P0 parent transform without writing to the game-owned Havok pose.
- World positioning uses the DrawObject position, rotation, and scale multiplied by `ScaleFactor1 * ScaleFactor2` (BrioCharacterBase offsets `0x2A0`/`0x2A4`). Lip markers use the active SceneCamera `WorldToScreen` projection plus the main viewport origin, matching LivePose's overlay.
- Native `CharacterBase.HasAttachBone` / `GetAttachBoneWorldTransform` calls remain disabled because the latter crashed in-game. If the lip pair or partial connection cannot be resolved safely, the existing chest/hem fallback remains available.
- The LivePose-equivalent read-only path is not visually verified until the cyan/purple markers overlap the user's LivePose lip markers and remain attached while moving.
