> **0.3.0.144:** the limb-only IK (`TentacleLimbIkMath`, the per-limb pull in `TentacleVisualLimbPose`), `TentacleVisualPullTargetSolver`, the circular-helix `TentacleGrabWrapSolver`, the `DrawOffset` lift and the all-four restraint rule were deleted, as was the slowdown/input scaling. Sections below that describe them are history. Current behaviour: MANIFEST.md 0.3.0.144 and the source map.

## 0.3.0.141 — Partial influence, random lifts

**Pitfalls found (each has a test).**
1. A solver that replaces the animation cannot follow it. Free segments in a ragdoll are driven by *relative* muscles, so a walking body's legs lag by tens of centimetres; for part of a body to keep playing its animation it must be kinematic, or simulated as a deviation from the animation (the animation's per-frame motion carried into the segment, plus a world-space spring), not simulated outright. Partial influence in between lags more than either extreme, which is why the release has to switch control over in one step once the limb is home, not fade it out.
2. Kinematic segments have zero inverse mass and inertia. Any `a / (a + b)` that distributes a correction between two bodies (joint friction here) is 0/0 when both are kinematic, and the NaN spreads to every velocity; the solver's non-finite check then resets to the animation, so the result *looks* plausible and hides the bug. The solver now counts those resets and the tests require zero.
3. Blending a limb's anchor in a straight line from its grip position to its final place in a rotated body drags it through the torso (a roll of ~80° did this). Blend in the body's own frame and rotate the frame.
4. A limb being walked back to its animation must have an anchor that rides along with the animated end; a speed-limited anchor falls behind a swinging leg and the "arrived" condition is never met.
5. Random poses are only safe if the anchors are consistent with one body (limb lengths, shoulder and hip widths, ground clearance computed from the whole rotated body, plus a sag allowance); then any held subset is reachable by construction.

## 0.3.0.140 — Ragdoll body solver

**Architecture [Measured: unit-tested].** Render hook → read model-space bones into `TentacleModelPose` → `TentacleRagdollRig.Sample` (in `TentacleRagdoll.cs`; anatomical segment frames from the bind pose, carried by each bone's rotation) → `TentacleHoldController` (anchors) → `TentacleRagdoll.Step` (18 oriented segments, XPBD) → `TentacleRagdollRig.Apply` (a bone rotation per segment, clavicle swing, subtree FK) → journaled write → hung partial skeletons follow the bodies bones they hang from.

**Pitfalls found while building it (each has a test).**
1. Solve in a frame relative to the player. At world (100, 12, -40) float positions quantise to ~8 µm; `v = dx/h` with h = 1/960 s turns that into ~1 cm/s of noise per substep, a random push that drag cannot remove. A hung body kept swinging ±10 cm; relative to the player it settles to 0.06 cm, identically at the map origin and at (-910, 45, 733). More substeps made it worse, which is how it was recognised.
2. A muscle that pulls along the quaternion shortest arc to the animated pose is discontinuous near 180°. With arms overhead and the animated pose at the sides, a violent flip at 24–30 fps left the upper arms rolled 150–180° in a second, stable rest state (head and spine curled 56° away from the 60 fps result). Measuring the muscle error in joint coordinates (flex, twist, side; twist wrapped) removes the second state: 12–144 fps all land on the same pose.
3. Fixed-rate joint damping rings on light distal segments (a 2.5 kg upper arm on a ~13 N·m/rad muscle is ~4 Hz at damping ratio ~0.07). Damping is derived from stiffness and the joint's reduced inertia (0.7 of critical) with a small floor.
4. A rigid joint limit against a rigid pin keeps twisting a limb when the grips are nearly infeasible (a wrist held 46 cm from the opposite ankle). Soft stops with friction settle it.
5. Every contact needs a point on every segment that can reach the floor (the shoulder had none: it ended 8 cm underground after a release). Contact heights never exceed what the animation itself has.
6. The swing/twist twist coordinate of a shoulder reaches ±90° for an arm raised overhead (Codman's paradox); its range is ±120° with the cone limited to 140°.
7. A clavicle swings the shoulder tangentially only; the radial part is limited to 3 cm in both solver and output so the skin is not stretched further.

## 0.3.0.138 — Whole-body suspension pipeline

**Architecture [Measured: unit-tested].** Render hook → read all model-space bones into `TentacleModelPose` → `TentacleHoldController` (anchors) → `TentacleSuspensionSolver` (world-space PBD, 20 joints) → `Blend` (grip/release ease) → `TentacleBodyRetargeter` (rigid subtree rotations) → write only dirty bones through the existing journaled `AccessBone`. A posed-limb snapshot is published after the write; the lab wraps tentacles around it. Anchors depend only on player frame, body proportions, tentacle roots and time, so the old coil → pull → limb → coil loop cannot form.

**Pitfalls found while building it (each has a test).**
1. Re-reading a *positional spring* as velocity (`v = dx/h`) makes it ~1/h too strong. Muscle tone, fold-side correction, hip cone and foot plant are drifts: they shift position and previous position together.
2. Joint limits and contacts must be inelastic. Elastic PBD limits made a foot flick 48° in a frame at its ankle limit. Bone links stay elastic so pendulums keep their energy.
3. A particle model has no axial DOF: legs wound around each other and unwound violently. Added hip-line↔ankle-line (65°), shoulder↔wrist (110°) and hip↔shoulder (50°) twist limits, applied gradually.
4. A shortest-arc swing measured from the *baseline* direction is discontinuous near 180°, so the limb's roll flips. Upper limbs aim incrementally from last frame's rotation; lower segments and feet follow their parent with last frame's relative rotation and swing only the change.
5. Aim short bones (neck ≈9 cm, foot ≈18 cm) by the solver's direction, never at an absolute point: a 2 cm FK offset becomes a 10–20° error.
6. Twist about a near-straight limb is noise. Elbow/knee twist is weighted by the solved bend, rate-limited, and defaults to an anatomical fold direction (forearm +Z, shin −Z in model space).
7. Chest→shoulder distance must be near-rigid: a clavicle swings the shoulder tangentially; radial "shrug" is not reproducible by a bone.

**Leg bones.** [Measured] A live 4x report lists `Left shin (j_asi_d_l -> j_asi_c_l); segmentLength=0.410`; `n_hhiji -> n_hte` (forearm) is 0.220. A full-shin c→d puts c at the knee and d at the ankle (a c-ankle would give ~0.18, a mid-calf helper ~0.22). [Reported] SlappyGrabby `Interaction.cs` uses `j_asi_a`→`j_asi_b` as "hip to knee" (0.356), `TouchPresets.cs` has `KneePreset` on b, `FightPose.cs` groups {b,c} and {d,e}. [Inference] b and c are both at the knee, so the true hinge is the deeper one (c) and the original FPSBooster chain `a→c→d` was correct. Earlier notes in 0.3.0.138 claiming the old chain skipped the knee were wrong. The resolver tests `a,b,c,d`, `a,c,d,e`, `a,b,d,e` in that order (first plausible wins) and the report prints the lengths.

**Hierarchy.** [Measured] `j_sebo_a` is not below `j_kosi` on a live Rue+ skeleton (the resolver reported it). [Inference] Both hang from `n_hara`. The rig makes no assumption about it: the root is the lowest common ancestor.

**Retired.** Coil-directed pull (feedback), baseline-direction shortest-arc roll, per-limb endpoint-only IK, DrawOffset lift. (Kept behind a legacy toggle until 0.3.0.144, which deleted them.)

**Not done.** Mesh-measured limb profiles (parse the worn `.mdl`s the way SlappyGrabby's `SkinPoints.cs` does) would capture clothing and body shape exactly; the catch is that race deformation is applied at runtime, so authoring-space vertices need the `human.pbd` deformer or a self-normalising profile. The parametric profile plus scene-depth embedding is the current approximation. Next-best step: expose per-limb girth overrides from a real mdl measurement.

---

## 0.3.0.135 — Stronger adaptive visual limb pull

- The 0.3.0.134 screenshot showed stable coil contact but minimal visible limb displacement. The direct cause in code was a fixed 0.18-yalm endpoint nudge toward the coil, independent of the actual endpoint-to-coil gap.
- Added `TentaclePoseFeedbackMath.TryComputePullGoal`: desired endpoint advances by up to 82% of the current gap, capped by the configured pull distance and scaled by the existing capture/release blend. This makes a far coil produce a stronger pull while avoiding overshooting when the end-effector is already near the coil.
- Default maximum pull changed from 0.18 to 0.48 yalms; UI range is now 0.08–0.75 yalms. The per-joint rotation cap rises from 58° to 72°; IK still maintains the two segment lengths and clamps the target to the limb's reachable range.
- Per-target report status now includes requested and achieved end-effector displacement. This is important: a large requested value with a small achieved value identifies an IK chain/pose-write limitation rather than a target-strength limitation.
- Added headless tests for adaptive pull, cap, near-target overshoot prevention, easing-weight scaling, and non-finite input rejection.
- The pre-IK P0 snapshot, target smoothing, transform journal, and visual-only behavior are preserved. No world position, collision, movement, velocity, or physics writes were added.

**Validation:** source assertions, metadata consistency, and archive checks only. The test group is authored but not executed here; compile and run it locally with the .NET 10 SDK.

# FPSBooster 0.3.0.134 — Headless test framework alignment

## 0.3.0.134 — Fix .NET 8 targeting-pack restore failure

- The main plugin targets `net10.0-windows` and builds successfully with the installed .NET 10 SDK, but `Tests/NativeTentacle/NativeTentacle.Tests.csproj` still targeted `net8.0`. The test restore consequently requested .NET 8.0.28 reference packs that were not installed and could not be downloaded because the test project's `nuget.config` intentionally clears package sources.
- Changed the headless test target to plain `net10.0`, which matches the installed SDK/runtime generation while avoiding an unnecessary Windows-specific target framework. The harness compiles selected pure tentacle math, wrap, overlay stubs, and pose-feedback helpers; it does not reference Dalamud or third-party NuGet packages.
- Removed `RollForward LatestMajor`: runtime roll-forward does not resolve missing compile-time targeting packs.
- No plugin runtime source or behavior changed.

## Validation status

**Static project/package checks only; not compiled here.** The test project XML parses, targets `net10.0`, and contains no `PackageReference` items; the main plugin project and metadata version are both `0.3.0.134`. This environment has no .NET SDK/compiler, so run the test command on the development PC.

From the FPSBooster directory:

```powershell
dotnet run --project Tests\NativeTentacle\NativeTentacle.Tests.csproj -c Release -- posefeedback
```

Run all headless groups with the same command and `-- all`.

---

# FPSBooster — development handoff

This file is the compact source of truth for future coding sessions. It records working implementation patterns and current unknowns. It intentionally does not repeat release-by-release changelogs, temporary test transcripts, or abandoned experiments.

**Baseline:** source archive `0.3.0.133` (December 7, 2026). Tentacle Grab now includes all-four-held locomotion input filtering and a render-only character lift through `GameObject.SetDrawOffset`; both are source-complete but still need a Windows/Dalamud build and in-game verification on the development PC. Housing Grass now uses collision-surface discovery instead of plot identity/frontage inference; material grouping and fit quality require live validation.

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
| Housing Grass | `HousingGrassResearch.cs`, `CollisionProbe.cs` | Outdoor-ward gate, incremental BGCollision surface scan, material-seeded flood fill, largest-square fit, ground-height texture and GPU grass preview |
| Collision / grounding | `CollisionProbe.cs` | BGCollision queries, world-space contacts and point projection helpers; its overlay uses `GameScene`'s camera |
| Liquid Lab | `FluidSimulationProbe.cs`, `GroundedFluidProbe.cs`, `GroundedFluidDepthRenderer.cs`, `Fluid3DProbe.cs`, `Fluid3DSolver.cs`, `Fluid3DRenderer.cs`, `LiquidLab.cs`, `LiquidStrandSolver.cs`, `LiquidLabDepthRenderer.cs` | One UI tab with 2D Surface, Grounded Patch, 3D Particles, and Character Drips subtabs. The GPU resources are built on first use (`FluidSimulationProbe.EnsureCreated`); depth and camera come from `Gpu/`. |
| Game scene access | `Gpu/GameScene.cs`, `Gpu/SceneDepth.cs` | The one way every overlay reads the game: `GameScene.TryCaptureCamera/TryCaptureProjection` (`Control.ViewProjection` at draw time), `TryCaptureTargets` (depth texture and backbuffer from `RenderTargetManager`/`Device`), and `SceneDepth.TryAcquire` (a cached shader view over the game's depth texture, returning a caller-owned reference and the rendered size). No hook, no capture step. |
| GPU liquid rendering | `LiquidLabPuddleShader.cs` plus the Liquid Lab files above | GPU puddle compositor and shared rendering helpers |
| Native textures | `NativeTextureHandleProbe.cs`, `PenumbraTextureSourceProbe.cs`, `TextureStreamingService.cs`, `TextureMipPrefetchQueue.cs`, `NativeProgressiveTexturePreview.cs`, `NativeTextureLifecycleProbe.cs`, `TextureGpuUploadProbe.cs` | SqPack inspection, mip reads/uploads and lifecycle observation |
| Native VFX | `NativeVfxProbe.cs`, `AvfxBinderInspector.cs`, `VfxAssetCatalog.cs`, `PenumbraAvfxReplacementProbe.cs` | AVFX inspection, asset catalogue, native spawns and temporary replacements |
| Native skeletal model | `NativeSkeletalModelProbe.cs`, `NativeSkeletalModelAssets/` | One local BattleCharacter clone, temporary Penumbra model replacement, 16-bone Havok pose deformation and diagnostics. Research-only; see `DLL_REFERENCE_NOTES.md`. |
| RealDebuffs research | `RealDebuffsResearch.cs` | Isolated experiments and reports for RealDebuffs investigations |
| Tentacle Lab | `Tentacle/TentacleLab.cs`, `TentacleOverlay.cs`, `TentacleRig3D.cs`, `TentacleBoneSolver.cs` (with `INativeBoneDriver`), `RealDebuffsTentacle/`, `Tools/`, `Tests/NativeTentacle/` | One world-space tentacle rig shown through RealDebuffs' vendored renderer (overlay), optionally as a lit 3D mesh through the GPU renderer, and as the Native Models actor's bone pose. Maths files are Dalamud-free and covered by the headless tests. |
| Tentacle Grab | `Tentacle/TentacleGrabLab.cs`, `TentacleGrabDriver.cs`, `TentacleHoldController.cs`, `TentacleRagdoll.cs` (with `TentacleRagdollRig`), `TentacleBodyRig.cs` (with `TentacleLimbTargetResolver`), `TentacleModelPose.cs` (with `TentaclePoseMath`), `TentacleSkinWrap.cs`, `TentacleVisualLimbPose.cs`, `TentacleMovementInputLock.cs` | Four world-anchored Verlet strands that find and wrap the forearms and shins, hold them, and (optionally) pose the character through a post-animation render hook: controller, 18-segment XPBD ragdoll and retargeter are Dalamud-free and unit-tested, the Havok read/write and the movement filter are the only game-facing parts. Local render pose only; never the player's position, hitbox, collision, velocity or physics. See the 0.3.0.138-0.3.0.141 sections. |
| Tentacle GPU renderer | `Tentacle/Gpu/TentacleGpuRenderer.cs` (renderer, `OverlayCamera`, `TentacleGameAccess`, `TentacleLabMeshDrawer`), `Tentacle/Gpu/Tentacle.hlsl`, `Tentacle/Gpu/TentacleSceneLight.cs`, `Tentacle/TentacleStrandFrames.cs` | The only tentacle renderer. 49 frames per strand are uploaded and the tube and suckers are expanded in the vertex shader, depth-tested against the game's own depth target, lit from the game's sun/moon and surroundings, with plugin-computed ground and contact shadows. It draws on the game's device in a deferred context, reads the game's depth, camera and finished frame, and shows one ImGui image; it needs no shared-resources initialisation and no depth hook. `TryDraw` is the single entry point (camera, targets, light, render, image); failure sets `Error` and stops drawing until `Retry`. |

Do not remove a probe merely because it is named “Research”, “Lab”, or “Probe”: the UI still exposes these as working tools. Remove a probe only after confirming it is unused, its experiment is superseded, and no other area depends on its services or helper methods.

## Verified implementation patterns

### Housing culling

- Keep culling decisions in `CullingService`; keep camera/frustum math in `ViewFrustum`.
- Preserve safety behavior: restore hidden furniture when culling is disabled, paused, or the plugin unloads. Temporary hide-all tests must remain hold-to-apply.
- Spotlight protection is based on the native light type and facing direction; explicit distance/height limits may still override that protection. Do not reintroduce broad object-type heuristics without testing them against live housing scenes.

### BGCollision and world projection

- Use `CollisionProbe.TrySampleGroundPoint` for world-space ground point/normal data. A character's current Y is not a reliable ground height when jumping, falling, or entering a plot.
- The camera for every overlay is **`Control.ViewProjection` read at draw time** (`GameScene.TryCaptureCamera`, or `TryCaptureProjection` where only the matrix is needed). The game uses row-vector transforms (`world * viewProjection`). The same matrix places a vertex on screen and encodes its reversed-Z device depth (`CollisionProbe.TryProjectDeviceDepth`), so there is no second "depth matrix". Evidence: in game it tracked tentacle overlays best and the render camera's matrices tracked worse (0.3.0.143), and the Grounded Patch A/B test had already chosen the Control matrix for both screen XY and depth. Before 0.3.0.146 only the tentacles read it at draw time; Liquid Lab, Housing Grass and the Collision Lab used bind-time snapshots or Scene.View x Render.Projection, so their tracking in game is the thing to watch. Some edge cases still do not track perfectly.
- Read the camera inside the draw callback, never from a framework tick or a cached snapshot.
- The collision probe returns physical contact information; it is not a world renderer and should not grow a second general-purpose mesh renderer.

### Liquid Lab and GPU simulation

- Fluid state and display textures are plugin-owned. The 2D Surface solver is a thin-film/shallow-water approximation, not a full 3D free-surface solver.
- The Liquid Lab UI groups four experiments: a 2D thin-film surface, its BGCollision-grounded projected patch, a separate 3D particle solver, and character-anchored drips/pools. The GPU resources and the game's depth are set up on first use; there are no initialise or capture controls.
- Grounded Patch maps sampled BGCollision hits/normals to projected quads. Scene-depth occlusion is an optional D3D11 composite over the game's own depth (`SceneDepth`); if the depth cannot be read, the depthless projected overlay is the fallback.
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

### Native skeletal model renderer (research-only)

- The **Native Models** tab prototypes the native model-render path reconstructed from Grabby & Slappy 0.1.375. It creates one local `BattleCharacter`, applies the ModelChara Type=3 / Model=8146 / Base=1 / Variant=1 row, assigns a per-test Penumbra temporary collection, and drives `j_leash_00` through `j_leash_15` through the clone's Havok model-space pose.
- The test clears copied customization/equipment/weapon model IDs, requests removal of Penumbra's cutscene-parent link, keeps drawing disabled until the collection is assigned, then reapplies the model look and enables drawing. It retries a model-row overwrite up to five times. It intentionally does not call Penumbra `RedrawObject`: see the render-race warning in `DLL_REFERENCE_NOTES.md`.
- Current deformation is a deterministic 16-point wave/sag curve, not the reference plugin's full Verlet/constraint/collision rope solver. Do not port this into RealDebuffs until the model load, skeleton transforms, visual orientation, and cleanup have been verified in-game.
- Remove the native actor before changing collections or testing other model replacements. Plugin unload queues actor deletion followed by temporary mod/collection cleanup on the framework thread. The extracted fixture files remain under the FPSBooster config directory.
- The embedded base-skin assets are from the user-supplied DLL; redistribution rights are not established. Do not publish them without permission.
- See `DLL_REFERENCE_NOTES.md` for the DLL investigation, asset map, reconstructed lifecycle, MDL skinning/picking path, and test procedure.

### Character attachment anchors

- Native `CharacterBase.HasAttachBone` and `GetAttachBoneWorldTransform` are disabled for Liquid Lab. The latter crashed the client; do not re-enable it.
- The tested YAS/Rue+ mouth pair is `j_f_dlip_02_1` + `j_f_dlip_02_r` (P1/B64 and P1/B65). Select the first available Havok pose in slots 0–3 per partial, as LivePose does.
- Build the partial hierarchy from `ParentIndices`: single-root partials map `ConnectedBoneIndex` to P0 `ConnectedParentBoneIndex`; multi-root partials map root names exactly to P0. Read P0 cached transforms with `AccessBoneModelSpace(DontPropagate)`.
- Reproduce LivePose's root replacement read-only: `targetModel(Propagate) * inverse(rootModel(Propagate)) * parentLastTransform(DontPropagate)`. If a partial root already matches the mapped P0 parent, use the target's cached `DontPropagate` transform directly. Never modify the game's Havok pose.
- Match LivePose's world matrix: DrawObject position + rotation + `DrawObject.Scale * (ScaleFactor1 * ScaleFactor2)`; Brio scale factors are at CharacterBase offsets `0x2A0` and `0x2A4`. Project only the character bone markers through the active SceneCamera `WorldToScreen` and add `ImGui.GetMainViewport().Pos`. Keep the liquid mesh/depth projection path separate.
- Character Drips keeps the verified lower-lip pair as its permanent Mouth anchor. Other fixed chest/hand/hem anchors were removed; users add arbitrary bones through the **Add bone** picker (partial skeleton + bone name/index). Each selected bone uses the same LivePose-compatible world-position resolver as the mouth, with its own enable toggle and drip rate.
- The picker enumerates names from the first available Havok pose (slots 0–3) on each partial. It is refreshed from the Character Drips UI even when the overlay is disabled. Selections are session-local and are remapped by exact bone name if the character skeleton pointer changes.
- Native `CharacterBase` attachment virtuals remain disabled. If the lower-lip pair cannot be resolved, only the mouth uses a body-root height estimate; custom anchors report an unavailable transform rather than silently substituting another bone.

### Tentacle Grab visual limb IK audit hardening (0.3.0.132)

- Synchronized model-space bone reads use the `hkaPose.ModelPose` array directly. `AccessBoneModelSpace` is reserved for writes, except for the same unsynchronized read fallback used by SlappyGrabby's hand-pose implementation.
- A journal is tied to the precise Havok pose slot, DrawObject, local player, and skeleton it was created against. When any of those identities changes, the journal is discarded instead of being replayed against a different buffer. The previous journal receives a restoration attempt before an unsynchronized frame is skipped, provided the original identities remain valid.
- Before pose work, the implementation validates the model-pose array pointer and length against the skeleton's bone count. The old journal receives a restoration attempt before an unsynchronized frame is skipped, provided the same player/skeleton/pose slot is still available.
- This improves bookkeeping and avoids marking bones changed during ordinary synchronized reads. The current headless test project does not compile or execute this unsafe Havok hook, so this code remains uncompiled in this environment. It does not establish a supported public pose API; the render hook, Havok pose layout, and game-version compatibility still require a Windows/Dalamud build and live testing.

### Tentacle Grab visual limb IK (0.3.0.131)

- `TentacleVisualLimbPose.cs` uses the same post-animation character render call researched in SlappyGrabby (`E8 ?? ?? ?? ?? 48 81 C3 ?? ?? ?? ?? BF ?? ?? ?? ?? 33 ED`). It applies pose writes before the render function's original call, after the game's animation pose has been prepared. `TentacleVisualPullTargetSolver.cs` selects the closest point on the actual coil segments.
- Forearm IK uses the SlappyGrabby chain `j_ude_a_<l/r>` → `j_ude_b_<l/r>` → `j_te_<l/r>`. The goal is a small configurable endpoint displacement toward the nearest current coil-contact point, not the distant tentacle root.
- Shin IK prefers `j_asi_a_<l/r>` → `j_asi_c_<l/r>` → `j_asi_d_<l/r>` because the live character diagnostics identify `j_asi_c` as calf and `j_asi_d` as foot. `j_asi_b` is only a hierarchy-validated compatibility fallback.
- The two-bone solver preserves the current animated elbow/knee bend plane, caps individual joint turns at 58 degrees, and caps the endpoint pull at 0.35 yalms. It eases in/out rather than snapping.
- Each render callback first restores prior writes only when current transforms still equal FPSBooster's last results, then reads the fresh animation pose, applies IK, and journals base/result transforms. This avoids repeatedly rotating a frozen pose. A failed chain is rejected before any write; an exception rolls back the frame's own write set and disables the render hook.
- It writes P0 Havok model-space transforms only. It does not write `GameObject.Position`, `SetPosition`, `DrawOffset`, movement, hitbox, collision, velocity or physics. Visual suspension and movement input restraint remain separate systems.
- Native signature/layout compatibility and the real leg chain need in-game verification. Conflicts with other bone-editing plugins are possible. Do not call this a skin solver: actual skin contact, collision and per-vertex wrapping remain future research.

## Retired approaches — do not repeat without new evidence

- **Depth-bind hook and per-bind camera snapshots (retired in 0.3.0.146).** `SceneDepthCaptureProbe` hooked `OMSetRenderTargets`, searched the bound depth views heuristically, copied three candidate camera matrices at bind time and needed a button press. The tentacle renderer reads `RenderTargetManager.DepthStencil` directly and works in game, and RD Research E1 was built to confirm it is the depth that heuristic finds. Read both depth and camera at draw time instead (`Gpu/`), and do not add a capture step back.
- **Tentacle Grab CPU renderer (retired in 0.3.0.145).** A C# rasterizer drew the tubes into a plugin-owned texture composited by the Liquid Lab depth renderer, which needed the shared D3D device and the scene-depth capture hook. The GPU renderer replaced it after in-game testing; do not revive it as a fallback (a failed GPU renderer should say why, not draw something different).

- Collision overlay XY from Control ViewProjection or Render ViewMatrix: replaced by Scene ViewMatrix × Render ProjectionMatrix.
- Guessing ground height from player Y: unsuitable for jumping/uneven terrain; use BGCollision samples.
- Native `CharacterBase` attach-transform virtuals: rejected for the Liquid Lab update path because they crashed the client. Do not re-enable. The earlier raw P1-to-world read omitted LivePose's partial-root connection step and was not a valid final world position.
- Synthetic `j_kao` head-local mouth offsets and the hand-built local-pose chain: retired; use the LivePose-equivalent cached-parent path above.
- Passing the `AttachBoneMasks` row ordinal to DrawObject attach virtuals: incorrect; pass the corresponding `AttachBones[i].BoneIndex` key instead.
- Camera-parenting/injected VFX binders that do not produce a visible camera-follow effect: use the native AVFX Camera binder route instead.
- Choosing a housing plot by whichever entrance VFX is nearest to the player: can select a neighboring plot and changes with player position.
- Assuming layout array slots `N-1` and `N+1` are the plot's physical neighbors: ClientStructs does not establish that ordering as a geometry contract.

## Current open work: Housing Grass collision-surface discovery

**Status: new replacement implementation; not yet validated in game.** The old plot-index, layout-array, entrance-position, frontage-axis, and yard-side inference has been removed from `HousingGrassResearch.cs`. The only housing API use is `HousingManager.GetCurrentHousingTerritoryType() == Outdoor` as an outdoor-ward context gate; plot number, ward index, division index, `HouseId`, and entrance positions are not consulted.

Current scan behavior:

- When entering an outdoor housing territory, FPSBooster samples a 41×41 world-X/Z grid around the player (15-yalm nominal radius at 0.75-yalm spacing). It casts from 3 yalms above the player over a 14-yalm downward range and issues at most 80 BGCollision ground queries per framework update rather than doing the full scan in one frame.
- The hit under the player (or the nearest valid sample within 1.5 yalms) seeds an exact `RaycastHit.Material` match. A four-neighbor flood fill keeps samples with the same material, upward-facing normals, similar adjacent heights, and reasonably consistent normals.
- Each hit also captures diagnostic collider type, mesh resource path, `LayoutObjectId`, and collider address from `RaycastHit.Object`. The scan reports a material histogram and the distinct mesh resources/layout objects/colliders in the connected component. Resource paths are diagnostic only in this first pass; they do not yet constrain flood fill.
- A dynamic-programming largest-square search selects the largest axis-aligned square that fits entirely inside that connected component, contains the seed sample, and does not exceed the configured maximum width. A minimum 4.5-yalm width is required.
- The fitted square's per-sample world Y values are uploaded to a plugin-owned R32_FLOAT texture. The grass vertex shader bilinearly samples that height field so blade roots follow sampled ground elevation rather than using one flat Y value.
- The manual **Scan ground around player** button re-seeds the detector from the surface currently beneath the player. Stand on the surface intended for grass before scanning. The detector is deliberately surface-based, not plot-aware.

Live validation is needed to establish whether BGCollision material IDs distinguish lawn from paving, roads, and porches on the tested wards. If those surfaces share one material ID and uninterrupted collision geometry, the current algorithm will treat them as one surface; it cannot infer a visual lawn boundary that the collision data does not encode. Capture scan diagnostics and compare the material histogram, seed mesh resource path, component resource paths, and fit bounds on lawn, paving, roads, and porch surfaces in both main and subdivision environments. Resource-path-aware grouping is deliberately not enabled until these observations show whether paths are stable across a continuous lawn. Also validate that the fitted outline stays inside the intended ground and that the height texture aligns with the scene-depth occlusion. The detector is a test implementation, not yet a verified production behavior.

## Tentacle Grab visual-pose feedback isolation (0.3.0.133)

- Do not sample `LiquidLab.TryGetPlayerBoneWorldPosition` while `TentacleVisualLimbPose.IsAvailable` is true. That read can observe the local model pose after the previous render callback's IK write, causing the tentacle wrap and IK goal to chase the displaced limb and form a feedback loop.
- `TentacleVisualLimbPose.ApplyVisualPose` first restores the previous frame's transforms that are still owned by the journal, verifies `ModelInSync`, captures the current P0 `ModelPose` limb endpoints in world space, and atomically publishes an immutable snapshot **before** it applies current-frame IK. `TentacleGrabLab.SampleLimbTargets` consumes this snapshot for both reach/wrap tracking and coil goal generation.
- Snapshot data is valid only for the same local player, DrawObject, and skeleton and for up to 0.50 seconds. When the hook is available but its snapshot is missing/stale, do not fall back to post-IK LivePose; mark the target unavailable until a fresh pre-IK sample is published. LivePose remains a valid fallback only when the visual-pose hook is not installed/available and is therefore not modifying the skeleton.
- `TentaclePoseFeedbackMath` maps targets in the resolver's canonical order (left forearm, left shin, right forearm, right shin), validates snapshot age, and smooths the world coil goal with a 0.09-second time constant plus 5-yalm/second cap. Extend tests if changing target ordering, freshness, or smoothing.
- The helper tests do not exercise native pointers, the post-animation signature, Havok slot selection, or the actual hook order. Build/test on Windows and verify `baselinePoseValidTargets=4/4` while observing that the tentacle coil no longer tracks the IK-displaced endpoint.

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


## 0.3.0.120 — Penumbra IPC result handling

- Treat `AssignTemporaryCollection` and `DeleteTemporaryCollection` results as `PenumbraApiEc`, not `bool`.
- Accept `Success`/`NothingChanged` for assignment and `Success`/`NothingChanged`/`CollectionMissing` for deletion.
- Preserve cleanup identifiers when deletion returns an unexpected error so cleanup can be retried.

## 0.3.0.121 — Tentacle Lab

- `RealDebuffsTentacle/` is the compile closure of `StrokeParasite` + `DiseaseEffect` from RealDebuffs (30 files). Bodies are byte-identical to the source under a header that stands in for RealDebuffs' project-wide usings; keep them that way and use `Tools/vendor_realdebuffs_tentacle.py` to refresh or `--check` them. Its `EnvironmentLighting` uses the real in-game path here (no `REALDEBUFFS_PROFILE`).
- `TentacleRig3D` is a world-space (Y up, yalms) port of the Disease strand and behaviour with the same constants: 18-node Verlet strand with a floor, bezier + bulge target, tip curl, travelling bend pulses, wander / reach / grip / release. Grip points come from `CollisionProbe.TrySampleGroundPoint`.
- `TentacleBoneSolver` turns a centerline into the 16 bone transforms relative to the captured rest pose. It assumes nothing about the rest chain: per-bone rest tangents, twist-free (parallel-transport) frames, and taper on whichever two local axes are not along the chain. The Native Models test curve still assumes a straight chain and X/Y cross-section axes.
- Overlay: the strand is resampled to 64 points, projected with `TryCaptureWorldProjection` + `TryProjectWorldScreenAllowOffscreen`, and submitted as a `StrokePrimitive` (width = root radius x `projection.M22 * height / 2` / view depth). Reveal is mapped from world arc length to screen arc length. The overlay is a flat screen-space mesh with a 2D depth fudge: no depth test against the world, and a thin stub when seen end-on. A native model has real depth, lighting and perspective.
- Pose-driver contract: `NativeSkeletalModelProbe.Driver` supplies placement and the 16 transforms; the probe still owns the actor, Penumbra mod and Havok write, and drops any non-finite answer. `TentacleLab` is constructed before the probe so its framework tick runs first.
- Vendored-renderer limit found: a stroke with a rounded root cap (`FlushStart = false`) shorter than about one width makes `Coat` build negative row spacing and throw in `StrokeShed.Update`. RealDebuffs never draws a capped root. `TentacleOverlay` holds such a stroke back until it is 3 widths long (measured failure: up to 0.96 widths) and switches itself off, logging once, on any renderer fault.
- Skinning limits measured headless (16 bones, linear-blend): ring centres stay within 0.44% of length of the rig's curve on gentle poses and 1.6% at the strand's sharpest turns (up to ~53 degrees per node); cross-sections stay within 0.91x to 1.01x.
- Unverified in game: that `TentacleLab.cs`, the probe edits and the wiring compile against Dalamud; the sign convention between actor yaw and model space (the lab has a debug flip switch and an on-screen bone trace for this); how the leash mesh deforms and what its radius is; frustum culling when the tentacle leaves the model's rest bounds. The leash mesh is not a tentacle: suckers, slime film and drips exist only in the overlay.



## 0.3.0.123 — Procedural depth-aware Tentacle Grab

- `TentacleGrabLab` no longer spawns any `NativeSkeletalModelProbe` actors. Four `GrabTentacleDriver` instances retain fixed world roots, a 16-node `VerletStrand3`, and the Idle → Reaching → Holding → Releasing state machine.
- The same LivePose-compatible read-only `LiquidLab.GetAvailablePlayerBoneChoices` / `TryGetPlayerBoneWorldPosition` APIs target a selected local-player limb segment. Holding generates a 1.35-turn coil around that segment and follows its current world-space bone positions. Release occurs after the player moves beyond the configured distance from that tentacle's fixed root.
- `TentacleGrabMeshRenderer` turns each centerline into a tapered 3D tube. Raised toroidal suction cups form two rows; the dorsal side adds fine repeated ribs and larger spine-like humps. The front side stays smoother. Simple directional/specular vertex shading supplies a glossy green disease palette.
- Every generated vertex remains in world coordinates until it is projected with the exact `Control.ViewProjection` snapshot captured when the selected DSV was bound. `LiquidLabDepthRenderer` rasterizes projected triangles into plugin-owned color/depth textures, resolves tentacle self-occlusion in reversed-Z, then composites against the captured FFXIV scene depth. This provides true scene-depth occlusion without writing to the game depth buffer.
- The Tentacle Grab tab can initialize the shared GPU resources and start the existing opt-in read-only depth hook. The overlay does not draw a depthless fallback: it waits for a compatible single-sample depth SRV and matched camera snapshot.
- Optional movement response still snapshots `Control.IsWalking`, writes `true` while any strand is holding, and restores the captured value when no strand holds, the test stops, or the plugin disposes. It is local-client behavior and needs in-game validation.
- Player bones remain read-only. The test visually wraps/follows a limb but does not physically constrain or rotate it. `Control.IsWalking` may be overwritten by normal input/update processing; the local walk effect needs live validation.
- **Not compiled against Dalamud/ClientStructs or run in game.** This work environment has no .NET SDK. The first real plugin build and in-game checks must validate DSV selection/matrix alignment, reversed-Z occlusion, sucker/rib surface quality, render cost, fixed-root behavior, LivePose tracking and walk restoration. The existing Tentacle Lab and Native Models tabs are not altered by this renderer update.


## 0.3.0.124 — Automatic body-part detection

Tentacle Grab now discovers common FFXIV arm and leg targets by live bone name instead of requiring manual proximal/distal selection. The resolver prefers P0 when duplicate names exist, samples the target pairs through the existing read-only LivePose path, and assigns each of the four strands to the nearest unclaimed segment within activation radius. Standard arm candidates use the elbow/wrist helpers where available; leg candidates use the a/b/c chain and deliberately skip d/e foot bones. A custom or heavily modified skeleton that renames these standard bones may still require a future alias/profile fallback.


## 0.3.0.125 — Forearm and shin-only Tentacle Grab targets

- `TentacleLimbTargetResolver` now emits at most four targets: left/right forearms (`n_hhiji` → `n_hte`, or `j_ude_b` → `n_hte` when the elbow helper is absent) and left/right shins (`j_asi_b` → `j_asi_c`). Upper arms, thighs, and foot bones are excluded from assignment.
- The four fixed-root strands still choose the nearest distinct valid eligible segment; LivePose reads, procedural mesh, DSV scene-depth compositor, wrap/release behavior, and optional walk override are unchanged.
- Resolver tests now assert exactly four eligible targets, P0 duplicate-name preference, reduced forearm fallback, and rejection of broad upper-arm fallback plus thigh/foot targets. Tests are authored but not executed in this environment because no .NET SDK/compiler is installed.


## 0.3.0.129 — Tentacle Grab compile fix

- Added the missing `Dalamud.Game.ClientState.Objects.SubKinds` namespace import required for `IPlayerCharacter` in the render-only visual-lift methods. This is a compile-only correction; no restraint or rendering behavior changed.

## 0.3.0.128 — All-four restraint and render-only suspension

- Added `TentacleMovementInputLock`, based on the current RMIWalk/RMIFly input-hook pattern used by vnavmesh. The hooks call originals first. The ground path zeros normal directional/turn axes only when both ordinary-input gates pass and preserves additive/scripted displacement. The flight path zeros directional/vertical/turn axes in the RMI flight input struct; it does not use the ground-input gates.
- Movement input filtering is active only when all four tentacles are holding four distinct, still-valid forearm/shin targets. It is enabled by default in the test UI but can be disabled; it is released immediately when any target becomes invalid, any tentacle releases, the test stops, the player changes, or the plugin unloads.
- Hook signatures that begin with `E8` are passed to `ISigScanner.ScanText` as-is. Dalamud resolves the relative call target itself; do not manually decode the rel32 displacement after `ScanText`.
- The visual lift is a separate, eased effect using `GameObject.SetDrawOffset`. When movement restraint is enabled, the lift waits until the movement hooks are confirmed active. It captures the existing `DrawOffset` and restores it on lowering/stop/dispose. It does not write `GameObject.Position`, call `SetPosition`, or modify hitbox/collision/velocity/physics. This is a rendering offset, not an authoritative airborne state.
- Explicit limitation: the input filter does not stop server corrections, knockbacks, teleports, scripted/forced movement, or separate action inputs such as a jump path not represented by these locomotion axes. Do not use SetPosition/SetRotation hooks to immobilize the local player.
- Walking is forced only during partial restraint; when all four targets are held, the prior walking flag is restored rather than keeping the character in a walking state during suspension. In-game validation must confirm RMI hook signature stability, that the movement controller passes through these paths as expected, that the DrawOffset setter shifts the local model and LivePose anchors together, and that the previous draw offset is restored without conflict with other visual-offset plugins.
- Not compiled or run in game here: no .NET SDK/compiler is installed.


## 0.3.0.126 — Root-facing wrap solver and corrected shin endpoints

- `TentacleLimbTargetResolver` now uses the character-confirmed foot-to-calf shin pair (`j_asi_d_l/r` → `j_asi_c_l/r`). The previous `j_asi_b` → `j_asi_c` pair was discoverable by name but returned invalid LivePose world samples on the reported character. The new order is intentionally foot → calf, matching the user's observed bone map; it remains a two-endpoint shin segment, not a standalone foot target.
- Added pure `TentacleGrabWrapSolver`. It projects the fixed tentacle root direction onto the limb's cross-section to choose the approach-facing side, then builds a 1.18-turn helix over the central 74% of the segment. The wrap orbit uses estimated limb surface radius plus approximately one tube radius, so the tentacle's inner surface sits at the limb envelope rather than crossing the bone centerline.
- The grab strand now has 24 centerline nodes. `VerletStrand3` accepts optional per-link rest lengths; Tentacle Grab derives them from the current guide every frame so its long approach does not apply the same link spacing to the shorter coil section. Other rigs retain uniform constraints unless they opt in.
- Holding bend resistance drops from 0.68 to 0.06. The previous high bend resistance pushed the centerline away from tight coils and made the wrap flatten into an open hook. The held mesh also uses a more uniform tube profile around the limb, with a small final-tip taper, instead of the ordinary strand's aggressive taper.
- Default tentacle base radius is reduced from 0.105 to 0.065 yalms. The editable limb-surface estimate defaults to 0.040 yalms; shins receive an 18% larger estimate. The displayed wrap orbit automatically adds the expected tube radius.
- The copy report now includes sampled segment length and the specific LivePose status for any endpoint that fails to resolve, making a future custom-skeleton issue diagnosable rather than only reporting `valid=false`.
- Added headless tests for the `j_asi_d` → `j_asi_c` resolver pair and the pure root-facing wrap solver. Tests are authored but not executed here because no .NET SDK/compiler is installed.
- Player bones remain read-only; wrapping is still a visual surface approximation, not a skin deformation or physical limb constraint. The new orbit values need in-game tuning across character models and clothing.


## 0.3.0.137 — Stronger, constrained shoulder/elbow/knee pull

- Increased the optional `j_sako_<side>` clavicle assist to a 22° maximum. This is intentionally stronger than SlappyGrabby's default 10° cap because the previous screenshot showed too little visible shoulder-girdle contribution; the downward component remains attenuated to 20%.
- Tightened the two-bone solver's interior joint-angle range to elbows 78–168° and knees 100–172° (180° means straight). The previous 44°/52° minimums permitted extreme flexion and caused sharp-looking elbow/knee collapse when the endpoint target was close to the shoulder/hip.
- Removed the extra upper/lower turn caps. Those caps were independent of the solved joint geometry, so the upper bone could stop short of the computed elbow/knee and force the lower bone to compensate. The angle-constrained IK solution now determines the reachable endpoint; the upper and lower model-space segment rotations are applied fully to match it.
- The anti-parallel `FromTo` case now uses the IK pole or limb axis as its preferred rotation axis rather than an arbitrary world axis. This avoids a discontinuous flip at a 180° direction change.
- The reference-pose hinge front is now aligned fully to the solved lower-segment direction, following the structure of SlappyGrabby's `AlignElbow` (rest-pose front transformed into the current upper-bone frame, then rolled around the upper segment axis). The arbitrary 55° roll cap was removed because it could leave the elbow/knee twisted away from its bend plane.
- Bend-pole continuity is now eased 24% toward the current baseline-animation pole each frame after hemisphere correction. Previously it chose the current pole immediately; target smoothing alone did not prevent a fast idle/walk animation from snapping the hinge plane.
- Target diagnostics now compare endpoint displacement in world space, so `requested` and `achieved` values are both reported in yalms even when the character DrawObject has a non-unit scale.
- Added/updated pure headless tests for the revised safe elbow/knee angles, preservation of both segment lengths, pole-side continuity, and pole easing. Run `dotnet run --project Tests\NativeTentacle\NativeTentacle.Tests.csproj -c Release -- ik`.

Reference: SlappyGrabby's `Hands.cs` uses a `j_sako` collarbone assist and `AlignElbow` to orient the elbow's rest-pose front toward the solved forearm plane. This implementation raises the clavicle cap for a more visible local visual pull and retains its own tighter geometric flexion limits: https://github.com/CandyAppleUwU/SlappyGrabby/blob/main/source/Hands.cs.

## 0.3.0.136 — Shoulder-assisted, hinge-stabilized limb IK

- The previous solver swung only the upper and lower segments, capped each direction turn, and allowed the interior joint angle to approach a near-folded configuration (`abs(L1-L2) + epsilon`). This could leave the shoulder visually quiet while forcing the elbow/knee into a sharp, twisted-looking pose.
- Forearm pulls now add a bounded `j_sako_<side>` clavicle assist (maximum 10°, with downward reach attenuated to 20% of the requested drop), following SlappyGrabby's shoulder contribution. The upper-arm swing remains the primary reach motion.
- The elbow/knee hinge front is derived from the skeleton `ReferencePose`, transformed into the current model-space upper-bone frame, and rolled toward the solved lower-segment direction. This follows SlappyGrabby's `AlignElbow` approach instead of deriving the hinge front from whatever twist the current animation happened to produce. The reference hinge roll is capped at 55° for this experiment.
- `TentacleLimbIkMath.TrySolve` constrains the interior joint angle: elbows 44–166°, knees 52–170°. That avoids both severe folding and hyperextension. Its bend pole uses the current animation pose and preserves the previous frame's side if the projected pole would flip.
- Upper-segment turn is capped at 96°, lower-segment turn at 82°. The existing adaptive coil-gap goal, target smoothing, pre-IK animation-pose snapshot, and frame transform journal remain in place. Pole snapshots are reset when player/DrawObject/skeleton/pose identity changes and cleared after a target fully releases.
- Target diagnostics now report requested/achieved endpoint displacement, solved interior joint angle, actual clavicle assist angle, and whether reference-pose hinge alignment succeeded or fell back to the stable pole. No world-position, collision, velocity, hitbox, or physics writes were added.
- New pure headless tests cover safe joint-angle clamps, hyperextension prevention, stable bend-pole side, signed hinge roll, and degenerate chain rejection. Run `dotnet run --project Tests\NativeTentacle\NativeTentacle.Tests.csproj -c Release -- ik`.

Reference used: SlappyGrabby's `source/Hands.cs` documents its `j_sako` shoulder assist, 10° maximum, `ShoulderDrop=0.2`, reference-pose-derived elbow front, and alignment roll. See https://github.com/CandyAppleUwU/SlappyGrabby/blob/main/source/Hands.cs.

Validation in this environment is static only: XML/JSON/source/package assertions can be run here, but the .NET SDK/compiler is unavailable, and the unsafe Havok render hook must be tested in game.
