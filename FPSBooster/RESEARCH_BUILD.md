# FPSBooster — development handoff

This file is the current engineering handoff: source map, implementation patterns, retired approaches, open research, and session rules. `MANIFEST.md` is the canonical release history and validation record; do not append release diaries here.

**Baseline:** source archive `0.3.0.147`. Shared draw-time camera/depth access lives in `Gpu/GameScene.cs` and `Gpu/SceneDepth.cs`. `MANIFEST.md` is authoritative for release validation and caveats; the real plugin build and new in-game Tentacle Grab behavior remain unverified.

## Build and working rules

- Plugin SDK, framework, environment prerequisites, and root build commands are maintained in `README.md`; use that sequence from the project root.
- The isolated headless project targets plain `net10.0`, has no third-party package or Dalamud dependency, and compiles selected pure tentacle code with stubs. Run it with the `all` group or a named group such as `posefeedback`. It does not compile or exercise the unsafe Havok render hook or game-facing D3D/Dalamud integration.
- Keep native hooks opt-in, bounded, and observational unless a task explicitly requires otherwise. Detours must call the original function. Do not retain temporary native pointers or dereference opaque object pointers just for diagnostics.
- Keep test D3D11 resources plugin-owned. Dispose resources on reset/unload and restore immediate-context state after custom work.
- Distinguish CPU command-submission time from GPU execution time. Do not label one as the other or claim GPU timing without an actual query/readback.
- Prefer one small change per workpack and preserve unrelated tabs. Keep configuration UI concise: purpose text and primary controls first; verbose diagnostics belong in collapsed sections.

## Source map

| Area | Main files | Responsibility |
|---|---|---|
| Plugin and UI | `Plugin.cs`, `Configuration.cs`, `ConfigWindow.cs` | Service setup, culling configuration, tabs, and top-level UI |
| Housing culling | `CullingService.cs`, `ViewFrustum.cs` | Furniture visibility, camera/frustum tests, and culling policy |
| Housing Grass | `HousingGrassResearch.cs`, `CollisionProbe.cs` | Outdoor-ward gate, incremental BGCollision surface scan, material-seeded flood fill, square fit, height texture, and GPU grass preview |
| Collision / grounding | `CollisionProbe.cs` | BGCollision queries, world-space contacts, and point projection helpers |
| Game scene access | `Gpu/GameScene.cs`, `Gpu/SceneDepth.cs` | Draw-time `Control.ViewProjection`, game depth/backbuffer targets, and cached shader view over the rendered depth region; no capture hook or manual capture step |
| Liquid Lab | `FluidSimulationProbe.cs`, `GroundedFluidProbe.cs`, `GroundedFluidDepthRenderer.cs`, `Fluid3DProbe.cs`, `Fluid3DSolver.cs`, `Fluid3DRenderer.cs`, `LiquidLab.cs`, `LiquidStrandSolver.cs`, `LiquidLabDepthRenderer.cs` | One tab with 2D Surface, Grounded Patch, 3D Particles, and Character Drips; shared GPU resources are created on first use |
| GPU liquid rendering | `LiquidLabPuddleShader.cs` plus the Liquid Lab files above | Puddle compositor and shared rendering helpers |
| Native textures | `NativeTextureHandleProbe.cs`, `PenumbraTextureSourceProbe.cs`, `TextureStreamingService.cs`, `TextureMipPrefetchQueue.cs`, `NativeProgressiveTexturePreview.cs`, `NativeTextureLifecycleProbe.cs`, `TextureGpuUploadProbe.cs` | SqPack inspection, mip reads/uploads, and lifecycle observation |
| Native VFX | `NativeVfxProbe.cs`, `AvfxBinderInspector.cs`, `VfxAssetCatalog.cs`, `PenumbraAvfxReplacementProbe.cs` | AVFX inspection, asset catalogue, native spawns, and temporary replacements |
| Native skeletal model | `NativeSkeletalModelProbe.cs`, `NativeSkeletalModelAssets/` | One local `BattleCharacter` clone, temporary Penumbra model replacement, 16-bone Havok pose deformation, and diagnostics; research-only, see `DLL_REFERENCE_NOTES.md` |
| RealDebuffs research | `RealDebuffsResearch.cs` | Isolated experiments and reports for RealDebuffs investigations |
| Tentacle Lab | `Tentacle/TentacleLab.cs`, `TentacleOverlay.cs`, `TentacleRig3D.cs`, `TentacleBoneSolver.cs`, `RealDebuffsTentacle/`, `Tools/` | World-space Disease-strand rig, 2D overlay, optional lit GPU mesh, vendored renderer, and native-model driver |
| Tentacle Grab | `Tentacle/TentacleGrabLab.cs`, `TentacleCrew.cs`, `TentacleGrabDriver.cs`, `TentacleHoldController.cs`, `TentacleRagdoll.cs`, `TentacleBodyRig.cs`, `TentacleModelPose.cs`, `TentacleSkinWrap.cs`, `TentacleVisualLimbPose.cs`, `TentacleMovementInputLock.cs` | Four primary world-anchored strands plus up to four handoff strands, forearm/shin target discovery, skin wrap, post-animation whole-body pose, and movement restraint; pose solver/math and crew logic are headless-testable, native Havok integration is not |
| Tentacle GPU renderer | `Tentacle/Gpu/TentacleGpuRenderer.cs`, `Tentacle/Gpu/Tentacle.hlsl`, `Tentacle/Gpu/TentacleSceneLight.cs`, `Tentacle/TentacleStrandFrames.cs` | Sole Tentacle Grab renderer: up to eight strands, 49 frames per strand, GPU-expanded tube/suckers, game-depth testing, game lighting, and plugin-computed ground/contact shadows; `TryDraw` captures camera/targets/light, renders, and presents; failure stops until Retry |
| Headless tests | `Tests/NativeTentacle/` | .NET 10 `net10.0` harness for pure math, rig, wrap, overlay, and pose behavior; does not compile the game-facing Havok hook |

Do not remove a probe merely because it is named “Research”, “Lab”, or “Probe”: the UI still exposes these as tools. Remove one only after confirming it is unused, its experiment is superseded, and no other area depends on its services or helpers.

## Verified implementation patterns

### Housing culling

- Keep culling decisions in `CullingService`; keep camera/frustum math in `ViewFrustum`.
- Restore hidden furniture when culling is disabled, paused, or the plugin unloads. Temporary hide-all tests must remain hold-to-apply.
- Spotlight protection uses the native light type and facing direction; explicit distance/height limits may still override it. Do not reintroduce broad object-type heuristics without live-scene evidence.

### BGCollision and game-scene projection

- Use `CollisionProbe.TrySampleGroundPoint` for world-space ground point/normal data. A character's current Y is not a reliable ground height when jumping, falling, or entering a plot.
- Every main overlay reads `Control.ViewProjection` at draw time through `GameScene.TryCaptureCamera` / `TryCaptureProjection`. The game uses row-vector transforms (`world * viewProjection`); the same matrix places vertices and encodes reversed-Z device depth. There is no second depth matrix.
- Read the camera inside the draw callback, never from a framework tick or cached snapshot. The render-camera matrices tracked worse for Tentacle Grab; some edge cases still do not track perfectly.
- `GameScene.TryCaptureTargets` reads the depth/backbuffer from `RenderTargetManager` / `Device`. `SceneDepth.TryAcquire` provides a cached shader view, returns a caller-owned reference, and reports the rendered image size rather than its allocation size. Do not reintroduce the old `OMSetRenderTargets` capture hook.
- BGCollision returns physical contact information; it is not a world renderer and should not grow a second general-purpose mesh renderer.

### Liquid Lab and GPU simulation

- Fluid state and display textures are plugin-owned. The 2D Surface solver is a thin-film/shallow-water approximation, not a full 3D free-surface solver.
- The tab groups 2D Surface, its BGCollision-grounded projected patch, a separate 3D particle solver, and Character Drips. GPU resources and game depth are set up on first use; there are no initialize or capture controls.
- Grounded Patch maps sampled BGCollision hits/normals to projected quads. Scene-depth occlusion is an optional D3D11 composite over the game's depth; if depth cannot be read, the depthless projected overlay is the fallback.
- Keep simulation state separate from the display target. Preserve fixed-step accumulation and avoid double-stepping when more than one tab shares the simulation.
- Report CPU command submission and GPU execution separately. No GPU timing/readback should be claimed without an implemented GPU query/readback.

### Character Drips and attachment anchors

- Water is a free-drop material with analytic gravity/air drag and velocity-aligned beads; do not route it through the strand solver. Drool and Slime share the bounded `LiquidStrandSolver` (24 strands maximum, 12 nodes each, six constraint passes); Slime uses a longer, thicker, slower profile. Corrections must be mirrored into previous positions to avoid injecting artificial velocity.
- All materials share the existing pool transport. Keep `LiquidLab.Kind` numeric IDs stable: Blood=0, Water=1, Slime=2, Drool=3. This is a stylized real-time overlay, not a full volumetric refractive renderer; keep strand/node counts and collision-ray budgets bounded.
- Native `CharacterBase.HasAttachBone` and `GetAttachBoneWorldTransform` are disabled for Liquid Lab. The latter crashed the client; do not re-enable either as the anchor path.
- The tested YAS/Rue+ mouth pair is `j_f_dlip_02_1` + `j_f_dlip_02_r` (P1/B64 and P1/B65). Select the first available Havok pose in slots 0–3 per partial, as LivePose does.
- Build partial hierarchy from `ParentIndices`: single-root partials map `ConnectedBoneIndex` to P0 `ConnectedParentBoneIndex`; multi-root partials map root names exactly to P0. Read P0 cached transforms with `AccessBoneModelSpace(DontPropagate)`.
- Reproduce LivePose's root replacement read-only: `targetModel(Propagate) * inverse(rootModel(Propagate)) * parentLastTransform(DontPropagate)`. If the partial root already matches the mapped P0 parent, use the target's cached `DontPropagate` transform directly. Never modify the game's Havok pose for anchor sampling.
- Match LivePose's world matrix: DrawObject position + rotation + `DrawObject.Scale * (ScaleFactor1 * ScaleFactor2)`; Brio scale factors are at CharacterBase offsets `0x2A0` and `0x2A4`. Keep character-marker `SceneCamera.WorldToScreen` projection separate from liquid mesh/depth projection.
- Character Drips keeps the lower-lip pair as its permanent Mouth anchor. Other fixed chest/hand/hem anchors were removed; custom anchors use the **Add bone** picker (partial skeleton + bone name/index), with their own enable toggle and drip rate. Selections are session-local and remapped by exact bone name if the skeleton pointer changes. If the mouth pair cannot resolve, only Mouth uses a body-root height estimate; custom anchors report unavailable rather than silently substituting another bone.

### Native texture research

- SqPack inspection and selective mip reads are analysis of archive data. The progressive-upload demonstration targets a plugin-owned D3D11 texture.
- The native lifecycle probe is observational: it captures copied metadata/pointer values while calling the original functions. It is not a native progressive uploader and must not be described as modifying FFXIV texture streaming.
- Keep hooks opt-in and dispose them on stop/unload. Avoid dereferencing or retaining transient native buffer pointers.

### Native AVFX Camera binder

- A native AVFX Camera binder (`BnVr = 3`) is the verified camera-follow mechanism. If an asset already has one, spawn it unchanged.
- For the tested injection path, only modify a zero-binder AVFX with `TmLn` timeline blocks: copy a known-good Camera binder, insert it in canonical root order, repair `BdCn`, and assign its index through each timeline's `BnNo`.
- Supply modified AVFX through a uniquely tagged temporary Penumbra replacement and verify the effective player path before spawning. Keep replacement files/mappings available across preview clears so the path can be reused in-session.
- Treat `AssignTemporaryCollection` and `DeleteTemporaryCollection` results as `PenumbraApiEc`, not `bool`: assignment accepts `Success` / `NothingChanged`; deletion accepts `Success` / `NothingChanged` / `CollectionMissing`. Preserve cleanup identifiers after unexpected errors so deletion can be retried.
- Native resource caching matters: do not inject a path already loaded unmodified in the current game session. After explicitly removing a replacement, restart FFXIV before relying on the original cached resource being restored. Existing actor/world binders are not rewritten; use their original spawn modes.

### Native skeletal model renderer (research-only)

- The **Native Models** tab prototypes the native model-render path reconstructed from Grabby & Slappy 0.1.375. It creates one local `BattleCharacter`, applies ModelChara Type=3 / Model=8146 / Base=1 / Variant=1, assigns a per-test Penumbra temporary collection, and drives `j_leash_00` through `j_leash_15` through the clone's Havok model-space pose.
- It clears copied customization/equipment/weapon IDs, requests removal of Penumbra's cutscene-parent link, waits to draw until the collection is assigned, then reapplies the model look and enables drawing. It intentionally does not call Penumbra `RedrawObject`; see the render-race warning in `DLL_REFERENCE_NOTES.md`.
- The current deformation is a deterministic 16-point wave/sag curve, not a full Verlet/constraint/collision rope solver. Do not port it into RealDebuffs until model load, skeleton transforms, visual orientation, and cleanup have been verified in-game.
- Remove the native actor before changing collections or testing other model replacements. Plugin unload queues actor deletion followed by temporary mod/collection cleanup on the framework thread. Extracted fixture files remain under the FPSBooster config directory.
- Embedded base-skin assets came from the user-supplied DLL; redistribution rights are not established. Do not publish them without permission. See `DLL_REFERENCE_NOTES.md` for the DLL investigation, asset map, reconstructed lifecycle, MDL skinning/picking path, and test procedure.

### Tentacle Lab

- `RealDebuffsTentacle/` is the compile closure of `StrokeParasite` + `DiseaseEffect` from RealDebuffs. Keep the vendored bodies byte-identical to their source under the project-usings header; use `Tools/vendor_realdebuffs_tentacle.py` to refresh or `--check` them. `EnvironmentLighting` uses the real in-game path here, not `REALDEBUFFS_PROFILE`.
- `TentacleRig3D` is a world-space (Y up, yalms) port of the Disease strand: 18-node Verlet strand with floor, bezier/bulge target, tip curl, travelling bend pulses, and wander/reach/grip/release. Grip points come from `CollisionProbe.TrySampleGroundPoint`.
- `TentacleBoneSolver` maps the centerline to 16 bone transforms relative to the captured rest pose. It uses per-bone rest tangents, twist-free parallel-transport frames, and taper on the two local axes transverse to each bone. The Native Models test curve still assumes a straight chain and X/Y cross-section axes.
- The 2D overlay resamples to 64 points and submits a `StrokePrimitive`; it is flat screen-space geometry with a depth fudge, not true world-depth geometry. The optional lit GPU mesh has real depth, lighting, and perspective.
- Vendored-renderer pitfall: a rounded root cap (`FlushStart = false`) shorter than about one stroke width can make `Coat` generate negative row spacing and throw in `StrokeShed.Update`. Hold such a stroke until it is 3 widths long and disable/log once on renderer faults.
- Headless linear-blend measurements (16 bones): ring centres stay within 0.44% of curve length on gentle poses and 1.6% at sharpest turns (up to ~53° per node); cross-sections stay within 0.91x–1.01x. In-game actor-yaw/model-space sign, leash mesh deformation/radius, and frustum behavior outside rest bounds remain unverified. The leash mesh itself is not the tentacle; suckers, film, and drips are in the overlay.
- `TentacleLab` is constructed before `NativeSkeletalModelProbe` so its framework tick runs first. The lab's driver supplies placement and 16 transforms; the probe owns the actor, Penumbra mod, and Havok write, and drops non-finite driver output.

### Tentacle Grab and whole-body pose

- Current pipeline: read model-space bones into `TentacleModelPose` → `TentacleRagdollRig.Sample` (bind-pose anatomical frames carried by each bone's rotation) → `TentacleHoldController` anchors → `TentacleRagdoll.Step` (18 oriented XPBD segments) → `TentacleRagdollRig.Apply` (segment rotations, clavicle swing, subtree FK) → journaled pose write → hung partial skeletons follow the body bones they attach to.
- Keep the solver in a frame relative to the player. At distant world coordinates, float quantization becomes velocity noise when divided by a millisecond-scale substep; player-relative solving removed the observed persistent ±10 cm swing and settled to the same result at map origin and far away.
- Measure muscle error in joint coordinates (flex/twist/side, with wrapped twist), not the quaternion shortest arc near 180°. The shortest-arc approach produced a second stable pose and large frame-rate-dependent flips. Derive joint damping from stiffness and reduced inertia; fixed-rate damping rang on light distal segments. Soft stops with friction settle near-infeasible pin configurations better than rigid stops.
- Provide a floor-reachable contact point on every segment that can touch the floor. Shoulder swing should be tangential; limit radial clavicle motion to 3 cm in both solver and output to avoid stretching the skin. The shoulder twist coordinate can reach ±90° overhead; the tested range is ±120° with a 140° cone.
- Partial influence must preserve the animation on free segments. Relative muscles alone made walking limbs lag; use kinematic segments or carry the animation's per-frame motion into the simulated deviation. Kinematic segments have zero inverse mass/inertia, so any correction share `a / (a + b)` must handle both-zero weights explicitly to avoid 0/0 and NaN resets. Count solver resets and keep the headless assertion at zero.
- Blend grip anchors in the body's own frame when the body rotates; a world-space straight-line blend dragged a limb through the torso. During release, the anchor must ride with the animated endpoint or it falls behind a swinging limb. Switch control back to animation in one step once the limb has returned; partial blending lagged between the two modes.
- Random-pose anchors must be derived from one consistent body geometry (limb lengths, shoulder/hip widths, rotated-body ground clearance, and sag allowance) so every held subset is reachable by construction.
- The four first-pass coil targets are left/right forearms and shins only. Forearms use `n_hhiji` → `n_hte`, falling back to `j_ude_b` → `n_hte` when the elbow helper is absent; shins use the LivePose-confirmed foot `j_asi_d` → calf `j_asi_c` pair. Duplicate bone names prefer partial P0, then the lowest partial/bone index. Upper arms and thighs are intentionally excluded; custom skeleton aliases may be needed if these names are absent.
- Live Rue+ measurements: the shin pair `j_asi_d_l/r` → `j_asi_c_l/r` is about 0.410 yalms; `n_hhiji` → `n_hte` forearm is about 0.220. The body-rig resolver separately handles full-body anatomy: spine (`j_sebo_a`) and pelvis (`j_kosi`) are siblings under `n_hara`, so resolve the rig root as their lowest common ancestor, not by assuming spine is below pelvis. It tests leg layouts `a,b,c,d`, `a,c,d,e`, then `a,b,d,e`, accepting the first plausible topology/length set; current evidence favors `a→c→d` with c at the knee and d at the ankle.
- While synchronized, read model-space bones directly from `hkaPose.ModelPose`; use `AccessBoneModelSpace` for writes and only the necessary unsynchronized read fallback. The write journal is tied to the local player, DrawObject, skeleton, and exact Havok pose slot. Discard it when any identity changes; restore still-owned prior writes before skipping an unsynchronized frame, and never replay one slot's bone indices into another.
- After its pose write, the render hook publishes a posed-limb snapshot for the coils to wrap. `TryGetPosedLimb` checks the same player, DrawObject, and skeleton and rejects snapshots older than 0.50 s. When the pose hook is active, stale/missing posed data makes the target unavailable; use read-only LivePose only when the pose hook is not modifying the skeleton.
- The RMI ground/flight movement hooks install only when movement is first restrained and are disposed on unload. Pass E8/E9 signatures directly to `ISigScanner.ScanText`; it resolves relative call/jump targets, so do not decode rel32 again. Both RMI detours call the original first. Ground filtering preserves additive input and suppresses normal directional/turn axes only when both ordinary-input gates pass; if a gate faults, fail open. Flight filtering suppresses directional/vertical/turn axes. Forced/server movement is not blocked. Release 0.3.0.147 adds separate `UseAction` and `GetInputStatus` hooks for optional Jump and right-mouse-turn blocking; see the 0.3.0.147 notes below because their actual game input paths are unverified. The pose layer itself does not write `GameObject.Position`, hitbox, collision, velocity, or physics. `Force walk` remains when a tentacle holds and movement is not actually stopped.
- Current limb wrapping is a skin-aware tapered elliptical approximation, not vertex-level skin deformation. A mesh-measured profile from worn `.mdl` files would better capture clothing/body shape, but race deformation is applied at runtime; authoring-space vertices need the `human.pbd` deformer or a self-normalizing profile. A measured per-limb girth override is the next useful step.
- The post-animation pose layer changes the local rendered skeleton only. It does not write `GameObject.Position`, hitbox, collision, velocity, or physics. Movement stop is controlled by the configured held-limb threshold whether or not body posing is enabled; `Force walk` remains when a tentacle holds and movement is not actually stopped.
- **0.3.0.147 arm styles:** `HoldConfig.Arms` supports Auto, Spread, Overhead, and BehindBack. The style is used only when both wrists are held in Suspend mode; otherwise the arms remain spread. Auto uses the configured overhead chance (0.30 by default) and behind-back chance (0.20 by default), with the behind-back roll eligible only when both ankles are also held. The remaining cases use Spread. Overhead wrists are gathered about 8.5–15 cm apart above the head, scaled to measured character proportions. BehindBack wrists are not world-pinned: each `SuspensionHold` is `TiedToBack` at a body-local offset near the lumbar spine, and the body is forced inverted so both ankles support the suspension. A request for BehindBack without both ankles falls back to Spread. The lab's `ForceKind` remains available for shape tests, but a bound-wrist pose still forces the inverted body orientation because the legs carry the weight.
- **Arm separation and collision:** the 0.3.0.147 ragdoll relaxes elbow, forearm-middle, and upper-arm-middle spacing against the head toward their animated positions. Keep these soft clearances; an overhead three-limb test previously brought an arm close to the head. Gathered-arm coils use staggered wrap windows so the two forearm coils do not cross. `LimpHead` now defaults to 0.25.
- **0.3.0.147 relief handoffs:** `TentacleCrew` owns assignment and lifecycle for four primary drivers (0–3) and four reserve relief drivers (4–7). It considers a primary stretched when its root is more than 1.6 yalms horizontally from the held limb midpoint, and only starts handoffs after lift progress reaches 0.5. The relief root is sampled on the ground about 0.45 yalms outward from the limb; the lab accepts ground only within 1.5 yalms of the player's ground height. The relief and primary must both hold for 0.5 seconds before the old driver releases. Defaults limit handoffs to two at once; a failed attempt is rate-limited by a 1.5-second limb cooldown, and a relief retires if it cannot take hold within 3.5 seconds. Keep the overlap invariant: never release the old holder before the relief has held for the configured overlap. A failed ground sample should defer the attempt, not fall back to a guessed Y coordinate.
- **0.3.0.147 extra input hooks:** the existing RMI ground/flight movement filters remain separate from two additional hooks installed on the first movement-lock activation. `ActionManager.UseAction` vetoes `ActionType.GeneralAction` action ID 2 while `BlockJump` is enabled; `InputManager.GetInputStatus` masks `InputCode.CAMERA_MOUSE_CANCEL` while `BlockMouseTurn` is enabled. Both detours call the original first except for the intentional Jump veto; each has an independent availability flag and counter. These hooks are not proven to intercept the actual jump or character-turn paths in game. Treat them as experimental until a live test confirms both the visible behavior and a rising `VetoedJumps` / `MaskedMouseTurnQueries` counter. Left-drag camera orbit is intended to remain available.
- **0.3.0.147 validation boundary:** the headless suite reports 347 pass / 0 fail, including randomized arm-pose and crew handoff tests. The source type-check used real Dalamud/ClientStructs but stubbed Vortice/Penumbra; it does not replace `dotnet build -c Release`. Arm poses on real skeletons, relief placement in interiors/near ledges, eight-strand GPU cost, and both new input hooks still need in-game validation.

## Retired approaches — do not repeat without new evidence

- **Depth-bind hook and bind-time camera snapshots (retired in 0.3.0.146).** `SceneDepthCaptureProbe` hooked `OMSetRenderTargets`, searched depth candidates, cached camera matrices at bind time, and required a capture step. All current consumers use `Gpu/GameScene.cs` and `Gpu/SceneDepth.cs`; read camera and depth through those helpers at draw time.
- **Tentacle Grab CPU renderer (retired in 0.3.0.145).** `TentacleGrabMeshRenderer` rasterized into a plugin texture through the Liquid Lab compositor and depended on shared D3D/depth-capture infrastructure. The GPU renderer is now the only Tentacle Grab renderer; on failure, show the error and wait for Retry, not a CPU fallback.
- **Legacy limb-only IK, circular-helix wrap, `DrawOffset` lift, all-four-only restraint, and per-limb slowdown/input scaling (removed in 0.3.0.144).** The whole-body pose path and skin-aware wrap are the remaining approaches. Do not restore the deleted controls or fallback behavior; check `MANIFEST.md` 0.3.0.144 for the exact removal list.
- **Coil-directed pull feedback.** Do not derive limb anchors from the coil or posed limb. Keep anchors independent (player frame, body proportions, tentacle roots, and time) to prevent a coil → pull → limb → coil feedback loop.
- **Scene.View × Render.Projection or cached render-camera projection.** The current overlay path uses draw-time `Control.ViewProjection` for both screen placement and reversed-Z depth; do not add a second matrix or cache it from a framework tick.
- **Guessing ground height from player Y.** It fails while jumping, falling, or on uneven terrain; use BGCollision samples.
- **Native `CharacterBase` attach-transform virtuals.** They crashed the Liquid Lab client; use the LivePose-compatible partial-root mapping above.
- **Synthetic `j_kao` head-local mouth offsets / hand-built local-pose chains.** Use the LivePose-equivalent cached-parent path above.
- **Passing an `AttachBoneMasks` row ordinal to DrawObject attach virtuals.** It is not the attach-bone key; the corresponding `AttachBones[i].BoneIndex` is.
- **Camera-parenting/injected VFX binders that do not visibly follow the camera.** Use the native AVFX Camera binder route above.
- **Housing plot/frontage inference.** Nearest entrance VFX can select a neighboring plot; layout array slots do not establish physical-neighbor geometry. The current grass detector is collision-surface-based, not plot-aware.

## Current open work: Housing Grass collision-surface discovery

**Status: replacement implementation, not yet validated in game.** `HousingGrassResearch.cs` uses `HousingManager.GetCurrentHousingTerritoryType() == Outdoor` only as an outdoor-ward context gate. It does not consult plot number, ward/division index, `HouseId`, entrance positions, or frontage inference.

- On entering an outdoor housing territory, sample a 41×41 world-X/Z grid around the player (15-yalm nominal radius, 0.75-yalm spacing). Cast from 3 yalms above the player over a 14-yalm downward range, with at most 80 BGCollision ground queries per framework update.
- Seed from the hit under the player, or the nearest valid sample within 1.5 yalms. Four-neighbor flood fill retains exact `RaycastHit.Material` matches with upward-facing normals, similar neighboring heights, and reasonably consistent normals.
- Record collider type, mesh resource path, `LayoutObjectId`, and collider address for diagnostics. Resource paths are diagnostic only; they do not constrain the first-pass flood fill.
- A dynamic-programming largest-square search chooses an axis-aligned square fully inside the connected component, containing the seed, within the configured maximum width, and at least 4.5 yalms wide.
- Upload the square's per-sample world Y values to a plugin-owned `R32_FLOAT` texture; the grass vertex shader bilinearly samples it for blade-root height.
- **Scan ground around player** re-seeds from the surface under the player. Stand on the intended surface before scanning.

Live validation must establish whether BGCollision material IDs distinguish lawn from paving, roads, and porches. If those surfaces share one material and uninterrupted collision geometry, the algorithm cannot infer the visual lawn edge. Compare material histograms, seed/component mesh paths, and fit bounds on lawn, paving, roads, and porches in both main and subdivision environments. Validate that the outline stays on the intended ground and that the height texture aligns with scene-depth occlusion. Do not enable resource-path grouping until observations show paths are stable across a continuous lawn.

## Session handoff rules

- Read this file and the current implementation before using old release artifacts or chat summaries.
- Treat current source as authoritative; historical ZIPs are snapshots, not competing design references. Use `MANIFEST.md` for release history and validation evidence.
- Keep native/game-facing validation distinct from headless math tests. The headless suite does not compile the unsafe Havok render hook or prove in-game behavior.
- When a task is complete, update only the relevant verified pattern or current status. Do not append another release diary or preserve every failed test transcript here.
