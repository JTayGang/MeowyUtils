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
- **Liquid Lab** — one tab containing the 2D surface solver, BGCollision-grounded patch, 3D particle fluid, and Character Drips. Character Drips supports free Water beads, cohesive Drool/Slime strands, custom bone anchors, and persistent ground pools.
- **Collision Lab** — BGCollision ray/sweep sampling and ground-frame visualization.
- **RD Research** — isolated rendering and attachment-anchor experiments for RealDebuffs.

## Safety and scope

Native structures, signatures, hooks, and resource layouts are game-version-sensitive. Enable native capture only for a specific test and stop it when finished. Texture lifecycle hooks are observational and call the original functions. GPU texture/fluid previews use plugin-owned D3D11 resources; they are not evidence that FFXIV's own resources can be modified safely.

See **[RESEARCH_BUILD.md](RESEARCH_BUILD.md)** for the concise developer handoff: source map, verified implementation patterns, retired approaches, and current unfinished work. Historical release-by-release test logs were intentionally removed; Git/source history is the place for that detail.


## Character Drips mouth anchor

- Uses the tested lower-lip pair `j_f_dlip_02_1` + `j_f_dlip_02_r` on face partial P1 (B64/B65 on the user's YAS/Rue+ skeleton). Selects the first available Havok pose per partial from slots 0–3, matching SimpleHeels LivePose.
- Mirrors LivePose's partial-skeleton mapping: single-root connections use `ConnectedBoneIndex` → `ConnectedParentBoneIndex`; multi-root connections match root names against P0. The read-only mouth transform applies the mapped P0 parent transform without writing to the game-owned Havok pose.
- World positioning uses the DrawObject position, rotation, and scale multiplied by `ScaleFactor1 * ScaleFactor2` (BrioCharacterBase offsets `0x2A0`/`0x2A4`). Lip markers use the active SceneCamera `WorldToScreen` projection plus the main viewport origin, matching LivePose's overlay.
- Native `CharacterBase.HasAttachBone` / `GetAttachBoneWorldTransform` calls remain disabled because the latter crashed in-game. If the lower-lip pair or partial connection cannot be resolved safely, only the mouth uses a body-root height fallback; custom bone anchors show unavailable rather than substituting another bone.
- The LivePose-equivalent read-only path is not visually verified until the cyan/purple markers overlap the user's LivePose lip markers and remain attached while moving.


Character Drips supports the tested lower-lip mouth anchor plus user-selected skeleton bones through the Add bone picker.


## Character Drips materials

- Manual material dropdown offers Blood, Water, Drool (tongue out), and Slime. Auto-status mode continues to map Dropsy-type statuses to Water; Drool is deliberately manual so it can be used only when the tongue is visibly out.
- Water uses a drag-aware free-droplet trajectory, layered velocity-aligned beads, five satellite splash droplets, and expanding impact ripples. Drool grows an anchored, tapered strand, then releases a viscous bead that lands through the same BGCollision/pool path.
- `LiquidStrandSolver.cs` is material-agnostic and bounded (24 active strands, 12 nodes per strand). Drool and Slime already share it with different length, lifetime, thickness, gravity and damping profiles.
- The overlay is a stylized screen-space/D3D11-depth composite, not a ray-traced or physically refractive renderer. Visual realism is improved through shape, motion, translucency, highlights and cohesive behavior; final appearance still requires in-game tuning.
