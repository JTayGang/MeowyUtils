# FPSBooster — development handoff

This file is the compact source of truth for future coding sessions. It records working implementation patterns and current unknowns. It intentionally does not repeat release-by-release changelogs, temporary test transcripts, or abandoned experiments.

**Baseline:** source archive `0.3.0.116` (December 2, 2026). The Windows/Dalamud build and in-game behavior must be verified on the development PC; this baseline has not yet had a successful end-to-end Housing Grass validation.

## Build and working rules

- Target: `net10.0-windows`; Dalamud SDK 15; Vortice.Direct3D11 3.8.3; Penumbra.Api 5.19.2.
- Requires .NET 10 SDK 10.0.101+ and `DALAMUD_HOME`.
- Build: `dotnet build -c Release`.
- Keep native hooks opt-in, bounded, and observational unless a task explicitly requires otherwise. Detours must call the original function. Do not retain temporary native pointers or dereference opaque object pointers just for diagnostics.
- Keep test D3D11 resources plugin-owned. Dispose resources on reset/unload and restore immediate-context state after custom work.
- Distinguish CPU submission time from GPU execution time. Do not label one as the other.
- Prefer one small change per workpack and preserve the current working behavior of unrelated tabs.
- Keep config UI concise: one-line purpose text, primary controls first, and verbose diagnostics/test notes in collapsed sections. Do not repeat implementation notes already documented here.

## Source map

| Area | Main files | Responsibility |
|---|---|---|
| Plugin and UI | `Plugin.cs`, `Configuration.cs`, `ConfigWindow.cs` | Service setup, settings, tabs and top-level UI |
| Housing culling | `CullingService.cs`, `ViewFrustum.cs` | Furniture visibility, camera/frustum tests and culling policy |
| Housing Grass | `HousingGrassResearch.cs` | Outdoor plot detection, anchor inference, ground sampling and GPU grass preview |
| Collision / grounding | `CollisionProbe.cs` | BGCollision queries, world-space contacts and validated world projection |
| Liquid Lab | `FluidSimulationProbe.cs`, `GroundedFluidProbe.cs`, `GroundedFluidDepthRenderer.cs`, `SceneDepthCaptureProbe.cs`, `SceneDepthPreviewRenderer.cs`, `Fluid3DProbe.cs`, `Fluid3DSolver.cs`, `Fluid3DRenderer.cs`, `LiquidLab.cs`, `LiquidStrandSolver.cs`, `LiquidLabDepthRenderer.cs` | One UI tab with 2D Surface, Grounded Patch, 3D Particles, and Character Drips subtabs. Shared GPU resources initialize at the top; scene-depth controls are under Grounded Patch. |
| GPU liquid rendering | `LiquidLabPuddleShader.cs` plus the Liquid Lab files above | GPU puddle compositor and shared rendering helpers |
| Native textures | `NativeTextureHandleProbe.cs`, `PenumbraTextureSourceProbe.cs`, `TextureStreamingService.cs`, `TextureMipPrefetchQueue.cs`, `NativeProgressiveTexturePreview.cs`, `NativeTextureLifecycleProbe.cs`, `TextureGpuUploadProbe.cs` | SqPack inspection, mip reads/uploads and lifecycle observation |
| Native VFX | `NativeVfxProbe.cs`, `AvfxBinderInspector.cs`, `VfxAssetCatalog.cs`, `PenumbraAvfxReplacementProbe.cs` | AVFX inspection, asset catalogue, native spawns and temporary replacements |
| RealDebuffs research | `RealDebuffsResearch.cs` | Isolated experiments and reports for RealDebuffs investigations |

Do not remove a probe merely because it is named “Research”, “Lab”, or “Probe”: the UI still exposes these as working tools. Remove a probe only after confirming it is unused, its experiment is superseded, and no other area depends on its services or helper methods.

## Verified implementation patterns

### Housing culling

- Keep culling decisions in `CullingService`; keep camera/frustum math in `ViewFrustum`.
- Preserve safety behavior: restore hidden furniture when culling is disabled, paused, or the plugin unloads. Temporary hide-all tests must remain hold-to-apply.
- Spotlight protection is based on the native light type and facing direction; explicit distance/height limits may still override that protection. Do not reintroduce broad object-type heuristics without testing them against live housing scenes.

### BGCollision and world projection

- Use `CollisionProbe.TrySampleGroundPoint` for world-space ground point/normal data. A character's current Y is not a reliable ground height when jumping, falling, or entering a plot.
- The validated screen-space overlay transform is **active Scene Camera `ViewMatrix × Render Camera `ProjectionMatrix`**. The game uses row-vector transforms (`world * viewProjection`). `CollisionProbe.TryCaptureWorldProjection` is the shared entry point.
- Do not substitute Control's combined ViewProjection or Render Camera's ViewMatrix for overlay screen XY; those alternatives produced alignment/jitter errors in testing.
- Depth comparison is a separate problem. `TryCaptureDepthProjectionCandidates` exists for the depth renderer's matched depth-space candidates; do not simplify it to the overlay matrix without revalidating the depth-buffer convention and reversed-Z behavior.
- The collision probe returns physical contact information; it is not a world renderer and should not grow a second general-purpose mesh renderer.

### Liquid Lab and GPU simulation

- Fluid state and display textures are plugin-owned. The 2D Surface solver is a thin-film/shallow-water approximation, not a full 3D free-surface solver.
- The Liquid Lab UI groups four experiments: a 2D thin-film surface, its BGCollision-grounded projected patch, a separate 3D particle solver, and character-anchored drips/pools. Grounded Patch owns scene-depth capture controls.
- Grounded Patch maps sampled BGCollision hits/normals to projected quads. Scene-depth occlusion is an optional D3D11 composite; if unavailable, the depthless projected overlay is the fallback.
- Keep the simulation state separate from the display target so visualization changes cannot mutate the simulation. Preserve fixed-step accumulation and avoid double-stepping when more than one tab shares the simulation.
- Report CPU command submission and GPU execution separately. No GPU timing/readback should be claimed unless an actual GPU query/readback is implemented.

### Native texture research

- SqPack inspection and selective mip reads are analysis of archive data. The progressive upload demonstration targets a **plugin-owned** D3D11 texture.
- The native lifecycle probe is observational: it captures copied metadata and pointer values while calling original functions. It is not a native progressive uploader and must not be described as modifying FFXIV's texture streaming.
- Keep hooks opt-in and dispose them on stop/unload. Avoid dereferencing or retaining transient native buffer pointers.

### Native AVFX Camera binder

- A native AVFX Camera binder (`BnVr = 3`) is the verified camera-follow mechanism. If an asset already has one, spawn it unchanged.
- For the tested injection path, only modify a zero-binder AVFX with `TmLn` timeline blocks: copy a known-good Camera binder, insert it in canonical root order, repair `BdCn`, and assign its index through each timeline's `BnNo`.
- Supply modified AVFX through a uniquely tagged temporary Penumbra replacement and verify the effective player path before spawning. Keep replacement files/mappings available across preview clears so the same path can be reused in-session.
- Native resource caching matters: do not inject a path that has already been loaded unmodified in the current game session. After explicitly removing a replacement, restart FFXIV before relying on the original cached resource being restored.
- Asset compatibility is not universal. Existing actor/world binders are not rewritten; use their original spawn modes. The camera-binder comparison utility is still useful for validating new asset classes.

### Character attachment anchors

- Native `CharacterBase.HasAttachBone` and `GetAttachBoneWorldTransform` are disabled for Liquid Lab. The latter crashed the client; do not re-enable it.
- The tested YAS/Rue+ mouth pair is `j_f_dlip_02_1` + `j_f_dlip_02_r` (P1/B64 and P1/B65). Select the first available Havok pose in slots 0–3 per partial, as LivePose does.
- Build the partial hierarchy from `ParentIndices`: single-root partials map `ConnectedBoneIndex` to P0 `ConnectedParentBoneIndex`; multi-root partials map root names exactly to P0. Read P0 cached transforms with `AccessBoneModelSpace(DontPropagate)`.
- Reproduce LivePose's root replacement read-only: `targetModel(Propagate) * inverse(rootModel(Propagate)) * parentLastTransform(DontPropagate)`. If a partial root already matches the mapped P0 parent, use the target's cached `DontPropagate` transform directly. Never modify the game's Havok pose.
- Match LivePose's world matrix: DrawObject position + rotation + `DrawObject.Scale * (ScaleFactor1 * ScaleFactor2)`; Brio scale factors are at CharacterBase offsets `0x2A0` and `0x2A4`. Project only the character bone markers through the active SceneCamera `WorldToScreen` and add `ImGui.GetMainViewport().Pos`. Keep the liquid mesh/depth projection path separate.
- Character Drips keeps the verified lower-lip pair as its permanent Mouth anchor. Other fixed chest/hand/hem anchors were removed; users add arbitrary bones through the **Add bone** picker (partial skeleton + bone name/index). Each selected bone uses the same LivePose-compatible world-position resolver as the mouth, with its own enable toggle and drip rate.
- The picker enumerates names from the first available Havok pose (slots 0–3) on each partial. It is refreshed from the Character Drips UI even when the overlay is disabled. Selections are session-local and are remapped by exact bone name if the character skeleton pointer changes.
- Native `CharacterBase` attachment virtuals remain disabled. If the lower-lip pair cannot be resolved, only the mouth uses a body-root height estimate; custom anchors report an unavailable transform rather than silently substituting another bone.

## Retired approaches — do not repeat without new evidence

- Collision overlay XY from Control ViewProjection or Render ViewMatrix: replaced by Scene ViewMatrix × Render ProjectionMatrix.
- Guessing ground height from player Y: unsuitable for jumping/uneven terrain; use BGCollision samples.
- Native `CharacterBase` attach-transform virtuals: rejected for the Liquid Lab update path because they crashed the client. Do not re-enable. The earlier raw P1-to-world read omitted LivePose's partial-root connection step and was not a valid final world position.
- Synthetic `j_kao` head-local mouth offsets and the hand-built local-pose chain: retired; use the LivePose-equivalent cached-parent path above.
- Passing the `AttachBoneMasks` row ordinal to DrawObject attach virtuals: incorrect; pass the corresponding `AttachBones[i].BoneIndex` key instead.
- Camera-parenting/injected VFX binders that do not produce a visible camera-follow effect: use the native AVFX Camera binder route instead.
- Choosing a housing plot by whichever entrance VFX is nearest to the player: can select a neighboring plot and changes with player position.
- Assuming layout array slots `N-1` and `N+1` are the plot's physical neighbors: ClientStructs does not establish that ordering as a geometry contract.

## Current open work: Housing Grass auto-fit

**Status: unresolved. Do not describe automatic fit as reliable.** The housing-fit implementation is unchanged from `0.3.0.101` through `0.3.0.103` UI-only updates. User testing of earlier iterations found incorrect cyan plot boundaries and rotation on multiple plots. In `0.3.0.100`, the exact plot slot resolved but frontage inference failed with: `frontage axis could not be inferred from its neighboring plot records`. The 0.3.0.101 change removes sequential-neighbor assumptions and searches same-division entrance anchors, but it has not yet been validated in game.

Known constraints and facts:

- `HousingManager.GetCurrentPlot()` and `GetCurrentDivision()` are the intended identity inputs. Keep raw values visible while validating the mapping.
- The ward layout contains 60 plot records: Main and Subdivision each occupy a 30-record slice. Treat division-local versus ward-global indexing explicitly; verify the mapping against live values rather than silently coercing out-of-range values.
- `OutdoorPlotLayoutData.EntrancePosition` is an entrance VFX position. It is not a plot polygon, inward normal, frontage vector, or lawn-ground height.
- Do not infer physical adjacency from record order. Any spatial inference must be based on validated positions in the correct division and must be tested on more than one plot and both divisions.
- Do not use player position to determine frontage yaw. Player position may disambiguate which side of the entrance is inside the yard only after the plot/axis are correct.
- Do not use player Y as the lawn height. Use ground samples, but ensure they hit the lawn surface rather than terrain or geometry beneath the plot.

Next validation should capture, for the same plot: raw plot/division values, normalized slot, ActiveLayout and GlobalLayout candidate validity, valid anchor count, nearest anchor distance, selected anchor positions, inferred frontage axis/yaw, both candidate inward vectors, BGCollision hit count and height range, and a top-down screenshot. Test a Main plot, a Subdivision plot, and at least one plot approached from a side/rear path. Fix identity/layout source first, then frontage axis, then inward sign, then footprint size/offset, then ground plane. Do not compensate for an incorrect transform with arbitrary offsets.

## Session handoff rules

- Read this file and the current implementation before using old release artifacts or old chat summaries.
- Treat the current source as authoritative; historical ZIPs are snapshots, not competing design references.
- When a task is complete, update only the relevant verified pattern/current status. Do not append another long release diary or preserve every failed test transcript here.

## 0.3.0.113 — SceneCamera Vector2 API compile fix

- `SceneCamera.WorldToScreen` returns `FFXIV.Common.Math.Vector2`, not `System.Numerics.Vector2`.
- The LivePose marker projection now receives the native struct type and explicitly converts its X/Y values to `System.Numerics.Vector2` for ImGui.
- No projection math, skeleton mapping, pose propagation, or runtime behavior changed.


## 0.3.0.114 — Dynamic character bone anchors

- Character Drips now exposes the lower-lip pair as its permanent Mouth anchor plus an **Add bone** picker for arbitrary partial-skeleton bones. Removed the fixed Chest, Left hand, Right hand and Hem anchor mapping/UI.
- User-selected bones share the existing LivePose-compatible pose-slot, partial-root mapping, DrawObject world matrix and SceneCamera projection path. Each custom bone has its own enable toggle and drip rate.
- Bone enumeration is available from the configuration UI even while the overlay is disabled. Bone selections are session-local and are re-resolved by exact name when the character's skeleton changes.
- No liquid simulation, GPU rendering, collision, or pool behavior was intentionally changed.


## Character Drips liquid motion (0.3.0.116)

- The manual material dropdown offers Blood, Water, Drool and Slime. Auto-status mapping remains Blood/Dropsy→Water; Drool is intentionally manual for tongue-out testing.
- Water remains a free droplet: trajectory uses a small air-drag term and the renderer aligns a tapered tail with instantaneous velocity, then layers a translucent body, rim and specular glint.
- Water uses analytic gravity plus air drag, velocity-aligned translucent beads, five satellite impact droplets and an expanding two-line impact ripple. Water remains a free-drop material; do not route it through the strand solver.
- Drool emits an anchored filament from each enabled bone. `LiquidStrandSolver.cs` is a bounded Verlet/PBD solver (24 strands maximum, 12 nodes each, six constraint passes); it grows a cohesive thread, preserves velocity while enforcing segment lengths, and releases a detached viscous bead at the tip. Constraint corrections are mirrored into previous positions to avoid injecting artificial velocity. The bead uses the same BGCollision/pool path as water.
- Drool and Slime already share the material-agnostic strand solver. Slime uses a longer, thicker and slower profile; keep future slime-strand work on this solver rather than adding another rope implementation. Both materials share the existing pool transport.
- Water, Drool and Slime have distinct free-drop/strand behavior, splashes, viscosity/evaporation and CPU/GPU puddle shading. Keep `LiquidLab.Kind` numeric IDs stable: Blood=0, Water=1, Slime=2, Drool=3; `PuddleShader` and `PuddleGpuData` consume those IDs.
- This is a stylized real-time overlay with improved motion and optical cues, not a full volumetric refractive renderer. Keep strand counts, solver nodes and collision ray budget bounded.
