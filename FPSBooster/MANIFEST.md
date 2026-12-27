# FPSBooster 0.3.0.161 — Tentacle Grab: steady hands, fewer controls

## Fixes

- Hands could snap flat or briefly flip palm up: the palm side changed at a single threshold, the wrist twist changed sides near half a turn, and nothing paced the turn. The side now changes only past a clear margin, the twist and heading are remembered, and a hand turns at a limited rate.

## Changed

- Sliders left: pose variety, struggle, ground struggle, knee bone share, tentacle root depth, tail stiffness/damping/weight, partner update interval. Everything else is fixed at the values in use; tentacle base radius at 0.030.
- Removed: timed auto re-pose, the leg bone layout override (detection stays), the ragdoll floor toggle.

## Validation

- Headless: 355 passed, 0 failed. Type-checked against the Dalamud assemblies with no new errors (Vortice and Penumbra.Api files excluded, including the renderer's one removed slider); not built or run in game.

# FPSBooster 0.3.0.160 — Tentacle Grab: periodic pose sharing

## Fixes

- Lifted poses were not shared after a ground pin had been used: the pin's struggle heave stayed set and every later frame read as not calm.

## Changed

- Sharing is periodic: a first copy once the body is in place (or after 8 s regardless), then at most every 15 s (slider, 5-60 s) and only if the pose visibly changed. It comes down 1 s after the hold ends. Uploads are never closer than 5 s.

## Validation

- Headless: 355 passed, 0 failed. Type-checked against the Dalamud assemblies with no new errors (Vortice and Penumbra.Api files excluded); not built, and the SimpleHeels exchange has not been run here.

# FPSBooster 0.3.0.159 — Tentacle Grab: skin contact exceptions

## Fixes

- Hair, face, tail and jewellery models are no longer measured (only the head, body, hands, legs and feet slots), and a vertex implausibly far from its bone is ignored. These could raise a pose far off the ground.
- A chest under the floor now bends the spine (up to 28°) instead of raising the whole body; lying poses also bend a hovering chest and face down onto the floor.
- Skin points follow bone scale, so chest size set by scaling the breast bones is counted.
- The elbow swivel no longer flips between directions.

## Changed

- Closing gaps under the body waits until the lift is nearly complete.
- The report lists the measured model files, the back bend and the bone that was deepest under the floor.

## Validation

- Headless: 350 passed, 0 failed. Type-checked against the Dalamud assemblies with no new errors (Vortice and Penumbra.Api files excluded); not built or run in game.

# FPSBooster 0.3.0.158 — Tentacle Grab: no floating

## Fixes

- The floor was taken from the drawn model's origin, which SimpleHeels raises (GameObject.DrawOffset) for heeled shoes, so the whole pinned body floated by the heel offset. Anchors, solver floor, skin contact, hands and tail now use the character's own height. A difference over 0.75 m (mounts) still uses the model.
- Ground pins now also close small gaps: a hovering body, hand or foot is brought down to touch.

## Changed

- The "Height above the floor" setting is removed.
- The lab and report show how far the model is drawn from the ground and how far skin contact moved the body.

## Validation

- Headless: 345 passed, 0 failed, including poses drawn 12 cm high, level and 5 cm low.
- Type-checked against the Dalamud assemblies with no new errors (Vortice and Penumbra.Api files excluded); not built or run in game. That SimpleHeels caused the reported float is inferred from its source and the screenshot.

# FPSBooster 0.3.0.157 — Tentacle Grab: skin contact, hands, tail, pose sharing

## Added

- Skin floor contact: outline points per bone, measured from the worn models' files (game or redirected, reshaped with the race deformer) with rounded limbs as the fallback. The neck bends for the face, the body rises for trunk and knees, hands and feet are reached again so they stay planted.
- Hands near the ground lie flat with fingers straight and spread.
- Tail physics while held, and optionally while walking.
- "Show the held pose to sync partners": writes SimpleHeels' LivePose_v2 tag once per settled pose and restores the previous value afterwards. Off by default.
- Tentacle roots carry on 0.2 m below ground.

## Changed

- Face-down hips raised rides higher.
- Hands and knees: no wrist is held in the air; those poses bind one or both behind the back.
- Extra ground-pin height defaults to 1.5 cm (skin contact does the clearing).

## Validation

- Headless: 339 passed, 0 failed.
- The sources were type-checked against the Dalamud distribution's assemblies with no new errors compared with 0.3.0.156. Files that depend on Vortice or Penumbra.Api could not be checked (the renderer itself is unchanged), and the plugin was not built.
- The model reader was checked on files written to the same layout; Lumina's parser read the version 5 test file the same way. Neither it nor the deformer has met a real game file.
- Nothing has been run in game: the SimpleHeels exchange, hand orientation on real skeletons and the tail are untested there.

# FPSBooster 0.3.0.156 — Tentacle Grab: ground-pin adjustments

## Changed

- Knee bone share of the knee bend defaults to 0.45.
- Ankles and knees have a minimum spacing on the ground, whatever the splay.
- Ground pins sit 4.5 cm above the bare floor ("Height above the floor").
- Legs raised is a low hang: hips and legs up, shoulders and head down.
- Torso raised: a laid-back sit on the back (knees sometimes drawn up); a higher push-up face down.
- Hips raised rolls face down as well, and holds the chest as well as the hips.
- Hands and knees has five ways: tabletop, stride, sat back, reared up, one arm hauled.

## Added

- Ground struggle: bursts that heave and wrench the hip and chest supports ("Hip and chest struggle on the ground"; none when Struggle is 0).

## Validation

- Headless: 307 passed, 0 failed.
- The plugin was not built (no Dalamud SDK). A per-file compile without the game libraries showed no new kind of error; ImGui calls are not type-checked by that.
- Not seen in game. Poses were judged from stick figures on a synthetic skeleton.
- Known: rare resting elbow jitter in legs raised (1 of 60 seeds).

# FPSBooster 0.3.0.155 — Tentacle Grab: knee bend shared between two bones

## Changed

- Where the calf bone (j_asi_c) is the knee hinge and j_asi_b sits beside it, j_asi_b now takes 33% of the bend ("Knee bone share of the knee bend" slider). The leg is trimmed and swung slightly at the hip so the ankle stays on its grip. The rig report names the bone as kneeBone=.

## Validation

- Headless: 297 passed, 0 failed, including the share at each bone and ankle position against a single hinge.
- The plugin was not built (no Dalamud SDK), and the knees have not been seen in game.

# FPSBooster 0.3.0.154 — Tentacle Grab: ground poses

## Added

- Ground-pin shapes: flat (as before), legs raised, torso raised on the arms, hips raised, kneeling, hands and knees. Rolled by pose variety (variety 0 stays flat) or forced with "Ground pose". The shape is chosen before the arms; arm style is then fitted to it.
- Soft supports for those shapes at the hips, back or chest, and knees (`Holds` grew from 5 to 8 slots). An `IHeldBody` tether on a supported joint replaces the support.
- Changing shape or facing while pinned (re-pose, or a tentacle arriving late) hauls the body back to standing and pins it again, about 5 s. A lost grip does not: the body keeps its shape if it can, else sags flat facing the same way.
- Switching between lift and pin mid-hold rolls a new pose.

## Fixes

- Bones could flip in one frame while the body faded back to its animation, when near half a turn from it. Applies to lifts as well as pins.

## Removed

- The "Shove" button (`IHeldBody.Nudge` remains) and the "Shake" motion. A given pose seed may now roll a different motion.

## Validation

- Headless: 289 passed, 0 failed, including new ground-shape tests on a synthetic skeleton.
- The full plugin was not built (no Dalamud SDK). A per-file compile of its sources without the game libraries, before and after, showed no new kind of error; ImGui calls are not type-checked by that.
- Not checked in game: how any of the poses look on a real character, the tentacles on them, or the new dropdown.
- Known: a rare elbow or knee flicker at rest, and in stress runs 1 of 90 mid-hold switches from pin to lift did not reach its anchors.

# FPSBooster 0.3.0.153 — Tentacle Grab: arms, orientations, jitter, input blocking, variety

## Fixes

- Arms behind the back no longer cross. With both wrists gripped the elbows and wrists are kept on their own sides of the chest (never tighter than the animation has them), tied elbows have a resting place out and back, and the forearms collide as capsules.
- Behind the back now works in every pose shape, and while pinned to the ground. Hung head down it is unchanged; otherwise a soft support on the middle of the back (where the forearm coils are) carries or holds down the torso.
- Tentacle snapping: state changes (reach, hold, release) ease from where the strand physically is; release no longer jumps straight to idle (the retract had never played); a tip being pinned starts from where it is.
- Tentacle jitter near the body: the detour is now continuous in time and input, and no capsule pairs are dropped.
- Jump key: the Jump keybind is polled through `InputData`, not `ActionManager`; those queries are now answered "no" while locked.
- Right-mouse turning: the button is hidden from walk/flight input reads, `SetRotation` on the local player is ignored while it is held, facing is restored each tick, and the drawn body keeps its facing regardless. The camera still orbits.
- Re-rolling a pose in the air turns the anchors together and changes arm styles by way of the sides, instead of wringing the body until it snapped through.
- After Stop, the render hook goes idle once the body settles (it used to keep sampling the skeleton every frame).

## Added

- Leg styles (apart, together, tucked), motion while suspended (still, sway, twirl, bounce, shake), optional timed re-pose, overhead arms when pinned.
- `IHeldBody` (`Tentacle/TentacleHeldBody.cs`): `Nudge` a joint or `SetPin`/`ClearPin` a trunk joint from other systems.

## Validation

- **[Passed]** Headless suite: 278 checks.
- **[Passed]** Type-check of the plugin sources against the Dalamud 15.0.4.3 distribution assemblies. The D3D/Penumbra files were replaced by signature stubs (no NuGet access), so this is not a full Release build.
- **[Not run]** In game. The new input hooks and the turn blocking in particular need confirmation there.

---

# FPSBooster 0.3.0.152 — consolidate Tentacle Grab source units

## Source organization

- `TentacleGrabDriver.cs` and `TentacleCrew.cs` are now `Tentacle/TentacleGrabRuntime.cs`. The per-tentacle driver, hand-off settings, and crew coordinator remain separate types with unchanged behavior.
- `TentacleStrandFrames.cs` is now part of `Tentacle/TentacleStrand.cs`, alongside the Verlet simulation and taper profile.
- `TentacleShoulderGirdle.cs` is now part of `Tentacle/TentacleModelPose.cs`, alongside the game-independent model-pose container and pose math.
- Updated the explicit headless test source list to match the consolidated files.

No runtime algorithms, defaults, shader code, or UI behavior were intentionally changed. The smaller source-file count is intended to make the Tentacle Grab subsystem easier to review and port as a coherent unit.

## Validation

- **[Pending]** Run the headless test project and plugin Release build with the .NET 10 / Dalamud SDK environment.
- **[Passed]** Static source/reference audit, project XML parsing, manifest JSON parsing, and ZIP integrity check.

---

# FPSBooster 0.3.0.151 — remove stale RealDebuffs helper dependency

## Build fix

The v0.3.0.150 cleanup removed the vendored `RealDebuffsTentacle/` source tree but left a project-wide static using that still pointed at `RealDebuffs.Effects.Framework.DrawHelpers`. MSBuild therefore generated a `global using` for a namespace that no longer exists, producing CS0246 in `FPSBooster.GlobalUsings.g.cs`.

- Replaced that deleted namespace import with `FPSBooster.TentacleMath`, a small local helper containing the same `Saturate`, scalar `Lerp`, and `Smooth` implementations used by the active Tentacle Grab sources.
- Updated the headless test project to compile and import the same helper, keeping its source configuration aligned with the plugin.
- Removed the now-orphaned `Tools/vendor_realdebuffs_tentacle.py` generator, whose output directory was deleted in v0.3.0.150.
- Bumped the project and Dalamud assembly metadata to `0.3.0.151`.

## Validation

- **[Passed]** Both project files parse as XML; plugin manifest parses as JSON; project and manifest versions agree.
- **[Passed]** No remaining project-level using, source, or tool reference to `RealDebuffs.Effects.Framework.DrawHelpers` or `RealDebuffsTentacle/`.
- **[Passed]** All Tentacle Grab scalar helper call sites resolve to the new `TentacleMath` static import by source audit.
- **[Not run]** .NET build and headless test suite: this editing environment has no .NET SDK installed. Please run the build command locally to confirm against your Dalamud SDK installation.

---

# FPSBooster 0.3.0.150 — remove retired native-model and Tentacle Lab experiments

## What was removed

1. **Native Models:** removed the `Native Models` UI tab, `NativeSkeletalModelProbe.cs`, the native fixture assets under `NativeSkeletalModelAssets/`, and their embedded-resource project entry. The separate **VFX** tab and its AVFX inspection/spawning code are unchanged.
2. **Tentacle Lab:** removed the tab, its world-space legacy rig driver, RealDebuffs CPU stroke overlay and vendored renderer snapshot, and the lab-only GPU adapter.
3. **Obsolete native-model support:** removed `TentacleBoneSolver.cs` and its `INativeBoneDriver` interface, which only served the retired native skeletal-model/old lab path.
4. **Lab-only tests:** removed the overlay and Tentacle Lab integration tests/stubs. Retained the shared `VerletStrand3` simulation as `Tentacle/TentacleStrand.cs`, plus all Tentacle Grab pose, restraint, skin-wrap, body-avoidance, and GPU-render tests. The pure strand test remains.

## What remains

- **Tentacle Grab** remains the active tentacle implementation: GPU-rendered, environment-lit strands with scene-depth occlusion/shadows, automatic forearm/shin targeting, skin-aware wraps, shoulder/body posing, movement restraint, and render-only suspension.
- **VFX** remains a separate AVFX research tab; it is not the removed native skeletal-model spawner.
- Shared strand simulation, body collision, GPU rendering, and the Tentacle Grab headless test groups remain.

## Validation

- [Static audit] No remaining code or project-file references to the removed native-model probe, old Tentacle Lab, legacy overlay, native bone driver, or vendored RealDebuffs renderer.
- [Not run] Plugin build and headless test suite: this editing environment has no .NET SDK (`dotnet` is not installed).
- [Unverified in game] Tentacle Grab and the VFX tab initialization/rendering after cleanup.

---

# FPSBooster 0.3.0.149 — overhead arms no longer wrung at the shoulder

## The fault

0.3.0.148 steered raised arms to the roll of a forward-and-up raise. Overhead that is 180° from the roll of a sideways raise, which is what the mesh wants: in game the shoulder went thin and twisted. Its test measured roll against the same reference, so could not see this, and every test body was modelled with its arms hanging.

## What changed

1. The roll reference now comes from the skeleton's **bind pose**, taken out to the side and then to wherever the arm points. The shoulder's twist range is centred on it. Applies only where an arm is raised well away from what its animation does.
2. The shoulder helper and clavicle share the same way round (by the side), so a near half turn cannot flip it.
3. Lab report: `upper-arm roll L/R` and the angle the arms are modelled at.

## Validation

- **[Measured]** headless suite **357 pass, 0 fail**, including a new arms-out skeleton check.
- **[Measured]** arms-out skeleton, 64 lifts: mean upper-arm roll 74° (0.3.0.147) -> 4°; arms past 90° 64 of 128 -> 0. 0.3.0.148 reached 150-170° overhead.
- **[Known]** with the girdle at 1, an elbow can snap 20-28° in one frame as an upright lift pulls it straight (from 0.3.0.148). Girdle 0.6 mostly removes it.
- **[Assumed]** the game skeleton is modelled arms-out; the new report line will show it.
- **[Unverified]** real plugin build; anything in game.

---

# FPSBooster 0.3.0.148 — grab and suspend: shoulder girdle motion, tentacles go round the body

## What changed

1. **Shoulder girdle** (`Tentacle/TentacleShoulderGirdle.cs`, new; `TentacleRagdoll`): the clavicles lift, roll back, protract and retract with the upper arm. Only the difference from the animated arm is applied. Before, a clavicle moved only by the 3 cm shrug slack. The loose shrug is now 2–5 cm, shrinking as the clavicle rises. Hold anchors assume half the rise.
2. **Raised-arm twist:** arms raised in front or overhead are steered to an anatomical roll.
3. **Shoulder helper** (`n_hkata_l/r`, when present): takes half of the arm's change relative to the clavicle. The rig report now lists the bones under the left clavicle.
4. **Body avoidance** (`Tentacle/TentacleBodyShape.cs`, new; `VerletStrand3.Collider`): 18 capsules from the posed joints. Strand guides route round them, a contact pass runs after each sub-step, and relief roots are chosen for a clear way up. Needs body posing on. Coils are not collided.
5. **Lab:** girdle amount, helper share, avoidance toggle and body clearance.

## Validation

- **[Measured]** headless suite **356 pass, 0 fail** (347 before). One threshold in a new check was set to 10° after measuring 14°.
- **[Measured]** 60 simulated four-limb lifts: strand samples more than 1.5 cm inside the body 22.5% -> 0%. Largest one-frame node step while held rose from 6 mm to 54 mm; mean 0.83 -> 1.04 mm.
- **[Measured]** overhead: upper arm against clavicle 156° -> 142°; a real glenohumeral joint is nearer 120°.
- **[Measured]** compiler diagnostics over all plugin sources against real Dalamud and ClientStructs assemblies are identical before and after. Vortice and Penumbra were absent, so files using them were only partly checked.
- **[Unverified]** real plugin build; anything in game; how Rue+ weights `n_hkata`.

---

# FPSBooster 0.3.0.147 — grab and suspend: gathered arms, bound wrists, closer tentacles, less control

Evidence labels used throughout this history: **[Measured]** run in the build sandbox; **[Reported]** read from a cited source; **[Inference]** reasoned; **[Unverified]** not run here (in game, or against the real plugin build); **[Unverified in game]** needs the live client.

## What changed

1. **Arm styles** (`TentacleHoldController`): `ArmPose` Auto / Spread / Overhead / BehindBack, rolled per lift when both wrists are gripped. Auto: overhead 30%, behind the back 20% (only with all four limbs), spread otherwise. Overhead: hands 9-15 cm apart above the head. The spread pose's lower bound on splay is wider (`exp(U(-1.3, 0.9))`, was `exp(U(-0.8, 0.9))`). A forced pose shape (`HoldConfig.ForceKind`) is in the lab for testing.
2. **Bound wrists** are tied to the lumbar segment instead of pinned in the world (`SuspensionHold.TiedToBack`, `TentacleRagdoll`), with the body inverted by both ankles. Details and the reasons in RESEARCH_BUILD.
3. **Ragdoll spacing:** elbow, forearm middle and upper-arm middle are now kept off the head (relaxed to what the animation already has, like the other pairs). Without it one three-limb overhead lift put an arm 6 cm from the head's centre.
4. **Head limpness** default 0.65 -> 0.25.
5. **Hand-off** (`Tentacle/TentacleCrew.cs`, new): the lab's claim-and-step loop moved here, plus relief tentacles that grow out of the ground, share the limb for 0.5 s (coiling slightly wider) and take over. Defaults: a tentacle rooted more than 1.6 yalms (horizontally) from its limb, after the lift passes 0.5, two swaps at once. `GrabTentacleDriver` gained `Release`, `Retire` and a presence fade. Strand cap 4 -> 8 (C# and `Tentacle.hlsl`).
6. **Wrap windows** are staggered when wrists are gathered, so two coils do not pass through each other.
7. **Input lock:** two more hooks, separate from the movement ones: `ActionManager.UseAction` vetoes General Action 2 (Jump), and `InputManager.GetInputStatus` reports `CAMERA_MOUSE_CANCEL` (right mouse) as up. Each has its own toggle and a counter in the lab and report.

## Behaviour changes to check in game, most uncertain first

- **Right-mouse turning.** I chose `CAMERA_MOUSE_CANCEL` from the game's input names; nothing here proves the turn goes through `GetInputStatus`. While held, hold the right button and move the mouse. If the character still turns, look at "masked N queries" in the lab: 0 means the game does not ask that way, a rising number with turning means another input drives it. Either way tell me and I will move the hook.
- **Jump.** Same check with the jump key: "vetoed N" should rise and the character should not jump.
- **Hand-offs** with the player near a ledge or in a housing interior: a relief is only raised where ground is found within 1.5 yalms of the player's height.
- **Bound wrists and overhead** as rendered on the real skeleton, and how the tentacle coils sit on gathered forearms. The headless body is synthetic; poses were judged by its joint positions and stick-figure plots, not by a character model.
- **Eight strands** cost more GPU in the shadow and probe passes only while swaps are up.

## Validation

- **[Measured]** headless suite **347 pass, 0 fail** (325 before). New: arm poses over random seeds (overhead with two, three and four limbs, 30 each; bound, 30; the three-limb fallback, 20), the crew with real driver strands (16 checks: no limb without a holder on any frame, the far tentacle lets go only after the overlap, reliefs end 0.41 yalms from their limbs versus about 2, ground failure is rate limited, reliefs retire).
- **[Measured]** worst bone step over 48 random lifts 17.2 degrees per frame (16.0 before, limit 20); joint gap 0.54 cm.
- **Tests adjusted, and why:** the two "every held limb reaches its anchor" checks skip tied wrists (they have no world anchor; the arm-pose tests judge them on the body). "Released: settles on the ground" now falls for 5 s, not 4: with the firmer head the knee finishes folding about half a second later (residual motion afterwards 0.65-0.69 cm, as before).
- **[Measured]** whole plugin type-checks with 0 errors against real `Dalamud.dll` 15.0.4.3 and ClientStructs (Vortice/Penumbra stubbed), so the two new hook signatures match the game structures; warnings unchanged (22, vendored). `Tentacle.hlsl` passes all seven entry points through glslang's HLSL front end.
- **[Unverified]** real plugin build; anything in game; the shader under `d3dcompiler_47`.

---

# FPSBooster 0.3.0.146 — every tab on the same GPU, depth and camera path

## What changed

1. **Two shared files, `Gpu/GameScene.cs` and `Gpu/SceneDepth.cs`**, are the only way the plugin reads the game now. `GameScene` holds the camera (`Control.ViewProjection` at draw time), the game's depth/backbuffer targets and `Borrow`; they were moved out of `CollisionProbe` and `TentacleGpuRenderer`, not rewritten. `SceneDepth` is a cached shader view over `RenderTargetManager`'s depth texture that hands each caller its own reference (so the callers' existing `Dispose()` patterns still hold) and the *rendered* size of the depth image. `TentacleGpuRenderer` now builds its depth view through the same `SceneDepth.CreateView`, so the format logic exists once.
2. **Removed:** `SceneDepthCaptureProbe.cs` (933 lines: the `OMSetRenderTargets` hook, candidate search, bind-time camera snapshots, its UI) and `SceneDepthPreviewRenderer.cs` (203 lines). In `CollisionProbe`: `TryCaptureWorldProjection`, `TryCaptureDepthProjectionCandidates`, `TryCaptureCameraMatrices`, `CameraMatrixSnapshot` and the duplicated camera-source code (1,210 -> 1,020 lines). `TryCaptureOverlayProjection` stays as a one-line wrapper so Tentacle Lab and its test stub are untouched.
3. **Buttons and controls gone:** *Initialize shared GPU resources*, *Destroy shared resources*, the *Scene depth tools* section (start/stop capture, candidate pickers, previews) and the "start capture first" warnings. `FluidSimulationProbe.EnsureCreated()` builds the GPU resources on first use (`Create()` is now private); after a failure it waits 5 s, or a press of **Retry**, before rebuilding, because creation compiles shaders. `DrawGpuStatus()` shows the error and Retry at the top of the Liquid Lab tab and draws nothing otherwise.
4. **Consumers moved onto it:** Grounded Patch (the six-way projection comparison collapsed to one matrix; 699 -> 535 lines), 3D Particles, Character Drips (`LiquidLab.Render` no longer mixes a bind-time snapshot for depth with the live matrix for the fallback), Housing Grass, the Collision Lab overlay, and RD Research (E1/E2 keeps its camera-equality counters and depth-target read-out but no longer compares against the hook). A few status strings and comments in the three depth renderers that told users to initialise things were reworded; no renderer logic changed.
5. Plugin total 34,652 -> 33,186 lines, 36 -> 34 root files, plus 2 in `Gpu/`.

## Behaviour changes to check in game

- **Camera tracking** on Liquid Lab, Housing Grass and the Collision Lab now uses the matrix the tentacles use. Those tabs previously used bind-time snapshots (liquid, grass) or Scene.View x Render.Projection (Collision Lab). The record only shows draw-time Control winning for tentacles (0.3.0.143, which also notes some edge cases still do not track perfectly), so move the camera fast and watch each overlay.
- **Depth size.** Shaders now receive the rendered size of the depth image instead of the texture's allocation. Identical at native resolution; under dynamic resolution or an upscaler this should fix depth occlusion that was sampling the wrong region, and is the first thing to try there.
- **First use.** Opening a Liquid Lab sub-tab (or enabling an overlay) now creates the GPU resources, so expect one short shader-compile hitch. Closing the window still frees them when no overlay is active, so the hitch can recur after reopening. Character Drips is now counted as an active overlay there; before, closing the window freed the resources it was drawing with and its depth path stopped until *Initialize* was pressed again.
- **RD Research** report lines `[E1]`/`[E2]` changed shape; any tooling that parsed the old bind-time counters will not find them.

## Not changed

- **Tentacle Lab**, as agreed.
- The texture-upload probes' own test buttons (Native Textures: *Create empty GPU test texture* and similar). They are texture experiments, not renderers, and do not touch depth or camera.
- The renderers' draw logic (`LiquidLabDepthRenderer`, `GroundedFluidDepthRenderer`, `Fluid3DRenderer`, `HousingGrassGpuRenderer`) and all shaders. The depthless ImGui fallbacks stay, for when the game's depth cannot be read.

## Validation

- **[Measured]** whole-plugin type-check: every root `.cs`, `Gpu/`, `Tentacle/` and the vendored folder (82 files, including `ConfigWindow` and `Plugin`) compile with **0 errors** against the real `Dalamud.dll` 15.0.4.3, `FFXIVClientStructs.dll` 7.58.1.9564 and `Dalamud.Bindings.ImGui.dll`, .NET SDK 10.0.116. Vortice and Penumbra are compile-only stubs written to the plugin's own call shapes, so this proves the plugin is internally consistent but not that those two packages' real signatures match. This is wider than last release's check, which covered only the tentacle files; it also passes on last release's tree.
- **[Measured]** warnings with unused-field/variable/unreachable-code diagnostics switched on: the new tree has exactly the same 22 as the 0.3.0.145 tree (all in the vendored folder), so the migration left no dead code behind.
- **[Measured]** the camera and target functions moved into `GameScene` were compared against the originals after normalising comments and names: `TryGetOverlaySources` and the target capture are identical; `TryCaptureOverlayCamera` and `TryCaptureOverlayProjection` differ only by the renamed helper call and a target-typed `new(...)`.
- **[Measured]** headless suite: 325 pass, 0 fail, identical to 0.3.0.144/145 except the same two clock-dependent lines.
- **[Unverified]** the real plugin build (Dalamud.NET.Sdk, Vortice 3.8.3, Penumbra.Api; not restorable here). **[Unverified in game]** every tab listed above, the Retry path, and the first-use creation.

---

# FPSBooster 0.3.0.145 — Tentacle Grab on the GPU renderer only; tentacle code consolidated

## What changed

1. **CPU renderer removed.** `TentacleGrabMeshRenderer.cs` (303 lines) is deleted. `TentacleGrabLab` loses the CPU path, the GPU/CPU checkbox, the automatic fallback, *Initialize shared GPU resources*, the scene-depth capture controls and its constructor parameters for `SceneDepthCaptureProbe` and `FluidSimulationProbe` (946 -> 755 lines). Spawning is disabled only while the renderer is stopped.
2. **Failure handling replaces the fallback.** `TentacleGpuRenderer` now owns `Error`, `Retry` (in `DrawSettings`) and a single `TryDraw(time, out status)` that does what both labs used to repeat: capture camera, game targets and light, render, show the image behind the HUD. A failure logs once, disposes the device and stops drawing until Retry. The sequence and `AddImage` arguments are the same as before.
3. **Tentacle Lab** uses the same `TryDraw`. Its lit-mesh mode still falls back to the 2D strokes when the GPU renderer is stopped (those strokes are RealDebuffs' vendored renderer, kept on purpose as the reference look; see below).
4. **Files.** All tentacle code moved into `Tentacle/` (`Tentacle/Gpu/` for the renderer): 26 `.cs` files became 16, 7,989 -> 6,947 lines.

| Was | Now |
|---|---|
| `TentacleGrabMeshRenderer.cs` | deleted |
| `TentacleGpuShaders.cs` (HLSL in a C# string) | `Tentacle/Gpu/Tentacle.hlsl`, embedded resource `Tentacle.hlsl` |
| `OverlayCamera.cs`, `TentacleGameAccess.cs`, `TentacleLabMeshDrawer.cs` | merged into `Tentacle/Gpu/TentacleGpuRenderer.cs` |
| `TentacleVisualLimbPose.cs` + `.Suspension.cs` (partial class) | `Tentacle/TentacleVisualLimbPose.cs` |
| `TentacleRagdollRig.cs` | into `Tentacle/TentacleRagdoll.cs` |
| `TentacleLimbTargetResolver.cs` | into `Tentacle/TentacleBodyRig.cs` |
| `INativeBoneDriver.cs` | into `Tentacle/TentacleBoneSolver.cs` |
| `TentaclePoseFeedbackMath.cs` (one method) | `TentaclePoseMath.IsSnapshotFresh` in `Tentacle/TentacleModelPose.cs` |
| the other `Tentacle*.cs` files and `TentacleSceneLight.cs` | moved unchanged in name |

5. **RealDebuffs conventions** applied to everything under `Tentacle/`: usings supplied project-wide, `MathF` and `DrawHelpers` members unprefixed, `Saturate`/`Lerp`/`Smooth`/`Dir` instead of local copies, no `private`, one-line untagged doc comments, target-typed `new()` and `[]`. `FPSBooster.csproj` gains `ImplicitUsings` and the `<Using>` list (`System.Numerics`, `Dalamud.Bindings.ImGui`, static `MathF`, static vendored `DrawHelpers`); `Tests/NativeTentacle` mirrors it.
6. **One edit outside `Tentacle/`** forced by that: `NativeTextureLifecycleProbe.cs` gets an alias `using FileMode = FFXIVClientStructs...FileMode;`. With `System.IO` now implicit the name was ambiguous and the plugin would not have built. `Plugin.cs` changes one constructor call.

## Deliberately not changed

- **Liquid Lab** (Surface, Grounded Patch, 3D Particles) still needs *Initialize shared GPU resources* and scene-depth capture; those buttons stay on that tab. Removing them there means moving those renderers onto the game's device, which is a separate piece of work.
- **`RealDebuffsTentacle/`** is byte-identical to the previous drop (`diff -r` clean). It is still the 2026-12-02 RealDebuffs snapshot, which predates RealDebuffs' own GPU-only `StrokeParasite`, so Tentacle Lab's 2D-stroke path still shows the old CPU look. Re-vendoring from the current RealDebuffs is a separate step.
- **Shader text.** `Tentacle.hlsl` differs from the old string by comments only (two header lines added, one comment that named the CPU renderer reworded).
- Files outside `Tentacle/` keep their existing style. Older MANIFEST/README/RESEARCH_BUILD entries are history and still name the old files.

## Validation

- **[Measured]** headless suite: **325 pass, 0 fail**, the same 325 checks as 0.3.0.144 with every result line identical except two wall-clock figures (solver ms, and the classic-Disease vertex count, which varies between separate processes of 0.3.0.144 too: 95,144 / 95,196 / 95,189 over three runs).
- **[Measured]** type-check of the tentacle host files (`TentacleGrabLab`, `TentacleGpuRenderer`, `TentacleSceneLight`, `TentacleVisualLimbPose`, `TentacleMovementInputLock`, `TentacleLab`, `TentacleOverlay`, `CollisionProbe`, the pure files and the vendored folder): **0 errors, 0 warnings** against the real `Dalamud.dll` 15.0.4.3, `FFXIVClientStructs.dll` 7.58.1.9564 and `Dalamud.Bindings.ImGui.dll`, .NET SDK 10.0.116. The files that existed before compiled clean in the same harness beforehand (except the old `TentacleGrabLab`, which needs the whole liquid/depth stack that this change removes from it). Vortice is a compile-only stub of the calls the renderer makes, and `LiquidLab` / `NativeSkeletalModelProbe` are stubs of the members the tentacle code calls, so this proves the renderer's own code, not Vortice's API.
- **[Measured]** project-wide usings: all 36 untouched root files plus the vendored folder compiled with and without them against the same assemblies. One new ambiguity (`FileMode`, fixed above); every remaining error is identical in both runs (179 missing-type errors from the absent Vortice/Penumbra packages). A name-intersection scan of the files that import Vortice or Penumbra found no other name that could clash, but Vortice's own type names could not be compiled against.
- **[Measured]** `Tentacle.hlsl` loaded through the renderer's own `LoadHlsl()` from an assembly built with the same `EmbeddedResource`/`LogicalName` syntax equals the file byte for byte; all seven entry points are present.
- **[Unverified]** the real plugin build (Dalamud.NET.Sdk 15.0.0 with Vortice 3.8.3 and Penumbra.Api 5.19.2 could not be restored here): please run `dotnet build -c Release` first. The `ImplicitUsings`/`<Using>` change and the `EmbeddedResource` line in `FPSBooster.csproj` are the parts most likely to need a touch.
- **[Unverified in game]** the renderer is unchanged apart from where its inputs are captured, but the Retry path, spawning with a stopped renderer, and Tentacle Lab's lit-mesh fallback have not been exercised. Nothing was rendered here (no D3D11 device), and the shader still compiles at run time as before.
- **Not yet checked by anyone:** the HLSL against a real `d3dcompiler_47`.

---

# FPSBooster 0.3.0.144 — cleanup: legacy removed, fixed brightness, no slowdown

## What was removed

1. **Match surrounding brightness** slider: the renderer always samples the surroundings at full strength (identical to the slider at 1.0). **[Measured]** software-GPU renders are pixel-identical to 0.3.0.143 with the slider at 1.0.
2. **Slowdown per gripped limb** and **scale movement input by that slowdown**: `HoldConfig.SlowPerLimb`, the controller's speed scale, `TentacleMovementInputLock`'s input scaling and its detour branch.
3. **Legacy behaviour**:
   - the limb-only IK (`TryApplyLimbPull` and its helpers, the pre-IK baseline snapshot, `TentacleLimbIkMath`, `TentacleVisualPullTargetSolver`, `GetVisualPullTarget`) and the *Visual limb pull* section with its distance slider;
   - the `DrawOffset` visual lift and its settings;
   - *Solve the whole body*: the whole-body path is the only path;
   - the circular-helix wrap (`TentacleGrabWrapSolver`), the *Wrap the limb's real, posed surface* checkbox and the *Estimated limb surface radius* slider (the *Limb girth* slider covers size);
   - the all-four restraint rule, and the 12 test groups that only exercised the code above.

## Behaviour that follows from that

- With *Pose the character* off, or if the rig cannot be resolved, the character is left in its animation pose (the status line says why); previously the limb-only IK took over.
- Coils always use the skin wrap. When the body is not being posed the limb's front direction is the character's facing; when posed it is the posed limb's own roll, as before.
- Movement stops at *Limbs needed to stop movement* whether or not the body is posed. Without a posed body that threshold is counted from held tentacles; the old fallback was a fixed four.
- *Force walk* stays on while a tentacle is holding and movement is not actually being stopped (it is no longer dropped just because the stop threshold was reached while suppression is switched off).
- The *Limbs needed to stop movement* slider moved to the *Movement restraint* section so it applies without body posing.

## Kept

The CPU renderer remains the automatic fallback behind the GPU renderer (it is not part of this removal).

## Validation

- **[Measured]** compiles with 0 errors against real `Dalamud.dll` 15.0.4.3, `FFXIVClientStructs.dll`, Vortice 3.8.3; 22 warnings, all in vendored RealDebuffs files (as before).
- **[Measured]** headless suite: **325 pass, 0 fail** (356 before; the difference is tests of the deleted code).
- **[Measured]** GPU renderer edge checks (render scale, resize, reference counts, camera inside the coil) pass.
- **[Unverified in game]** the pose hook after the deletion (about 700 lines removed), movement stop with posing off, and the facing-based coil front.

---

# FPSBooster 0.3.0.143 — tentacle camera: draw-time Control matrix

- **In-game report (brief test of 0.3.0.142):** with *Use the previous camera matrix* ticked, tracking was much more responsive than with the render camera; a few edge cases remain (not yet characterised).
- The 0.3.0.142 diagnosis (that `Control.ViewProjection` was the lagging source) was wrong for this setup. What helps, per that test, is reading it **at draw time**; 0.3.0.141 read it at the depth bind.
- `TryCaptureOverlayCamera` / `TryCaptureOverlayProjection` now return that matrix; the render camera only supplies eye position and field of view. The second depth matrix is gone from both renderers. Tentacle Lab's overlay uses the same matrix (it had no comparison box, so it is **[Unverified in game]**).
- **[Measured]** compiles with 0 errors; headless suite **356 pass, 0 fail** (the 7 checks of the removed matrix-selection logic went with it); software-GPU renders match 0.3.0.142 with the box ticked apart from about a dozen edge pixels.

---

# FPSBooster 0.3.0.142 — GPU tentacle renderer, render-camera overlays, lighting and shadows

## What changed, and why

**1. Overlays dragged while the camera turned.** **[Reported]** `Wrepsk/crystal-renderer` `docs/RENDERING_VALIDATION.md` (live test, 2026-10-15): `Control.ViewProjectionMatrix` held the previous sample's offset, and using the render camera's view with its own projections removed vibration and cutouts. **[Inference]** the same is the drag seen here: Tentacle Grab projected with that Control matrix; Tentacle Lab used the *Scene* camera view, which can run ahead. **Fix:** `CollisionProbe.TryCaptureOverlayCamera` (render view with `M44 = 1`; `ProjectionMatrix` for screen, `ProjectionMatrix2` for depth), read at draw time. This supersedes, for tentacle code only, the RESEARCH_BUILD.md note against the render view matrix.

**2. Not lit, no shadows.** Engine shadow maps would need geometry injected into the game's shadow pass; not attempted. Instead the plugin's own renderer lights from `EnvManager` (shadow-camera direction; sun, moon, ambient colours at `EnvState+0x20`, **[Reported]** by Brio and Ktisis), takes brightness from the backbuffer around the strands, and casts capsule-chain shadows onto the depth buffer at half resolution.

**3. Cost.** The CPU rasterizer was by far the most expensive part. **[Measured]** same scene, 1080p, one sandbox core: old 16–33 ms per frame (10–14 ms of it rasterizing); new 0.12–0.2 ms CPU and about 100 B of garbage per frame. GPU time could not be measured (software GPU).

## New and changed files

| File | Change |
|---|---|
| `TentacleGpuRenderer.cs`, `TentacleGpuShaders.cs` | New renderer: instanced tube/suckers, light probe, MSAA, half-res shadows, HUD mask. |
| `TentacleGameAccess.cs` | Game depth target and backbuffer, no hook. |
| `OverlayCamera.cs`, `TentacleSceneLight.cs`, `TentacleStrandFrames.cs` | Camera selection, environment light, frame math shared with the CPU fallback. |
| `TentacleGrabLab.cs` | GPU path default, CPU fallback, settings, camera comparison, report lines. |
| `TentacleLab.cs`, `TentacleLabMeshDrawer.cs`, `Plugin.cs` | Render-camera overlay; optional lit 3D mesh. |
| `CollisionProbe.cs` | Render-camera capture. Other features keep their previous matrices. |
| `TentacleGrabMeshRenderer.cs` | Shared frame math; separate depth matrix. Sucker quirk deliberately kept (fallback only). |
| `SceneDepthCaptureProbe.cs` | Lazy preview and report strings; reused scratch arrays. Candidate selection unchanged. |

## Validation

- **[Measured]** headless suite: **363 checks pass, 0 fail** (354 before).
- **[Measured]** whole plugin compiles with 0 errors against real `Dalamud.dll` 15.0.4.3, `FFXIVClientStructs.dll`, Vortice 3.8.3 and a current `Penumbra.Api.dll` (not the pinned 5.19.2). 22 warnings, same count as before.
- **[Measured]** the GPU renderer executed on D3D11 via DXVK on a software Vulkan device, shaders compiled by Microsoft's `d3dcompiler_47`, against a synthetic depth buffer and frame: studio mode matches the CPU renderer (silhouette IoU 0.976, median colour difference 0); render-scale, resize, camera-inside and reference-count checks pass.
- **[Unverified in game]** All of it. Most likely to need adjustment: exposure and shadow strength, the `EnvState` colour offsets (check the *Light:* line changes with time of day), and HUD masking.

## Known limits

- Shadows fall on what is on screen; they are not occluded by walls between light and floor, and the game's objects do not shadow the tentacles.
- The overlay is still composited after post-processing: no game depth of field, bloom or fog on it.
- The coils follow the posed limb one frame late while the character moves (framework tick vs render); unchanged.
- Liquid Lab, Housing Grass, the grounded patch and 3D particles still use `Control.ViewProjection`.

---

# FPSBooster 0.3.0.141 — single grabs stay animated, every lift is a different pose

## What changed, and why

**1. A single grab put the whole body into the ragdoll.** **[Inference from the code, reproduced by the tests]** `TentacleHoldController.Update` switched the solver on at full weight as soon as any limb was held, and the solver (muscles, damping, a balance spring) replaces the animation rather than adding to it. A walking or idling player therefore turned into a stiff, lagging body. **Fix:** `TentacleRagdoll.Influence` (one value per segment, 0 to 1) set by the controller. Segments with influence below 1 are made heavier, have the animation's own frame-to-frame motion carried into them (so nothing lags a walk cycle), are pulled back to the animated pose by a world-space spring, and take part in struggling only to the extent they are simulated; influence 0 is kinematic and equals the animation exactly. The controller gives a tugged limb influence 1 and the spine/pelvis a lean (tables `TugArm`/`TugLeg`), scaled by the grip, and blends everything to 1 as the lift progresses. The old balance spring and `FootPlant` setting are gone (the latter was not in the UI); supporting feet are kinematic.

**2. Every lift looked the same.** The anchors came from one upright template per set of held limbs. **Fix:** `LiftPose` is rolled when a lift starts (and again when the number of held limbs crosses three, or on request): archetype (upright, on back, on tummy, inverted, on a side) with pitch/roll/yaw, spread multipliers, forward/back swing, asymmetry and height. For three or more limbs the body is built in its own frame, rotated about the pelvis, and set down so its lowest point clears the ground (plus a sag allowance); each limb blends from where it was grabbed to its place in that body in the body's own frame, which stops a limb cutting through the torso while the body turns (seeds that did exactly that showed 2.7 cm joint gaps and 31°/frame snaps before this was changed).

**3. A release snapped.** Two causes, both fixed. The pin and the influence were withdrawn together, leaving partly simulated segments to lag a moving animation until the last of the control vanished; now the grip stays firm while the anchor rides along with the animated end and closes the gap at the grip speed, and only then opens. And a division by zero (two neighbouring kinematic segments both have zero inverse inertia in the joint-friction step) silently made the solver's safety net discard its state at every grab and release; found with the new `Resets` counter and fixed.

## New and changed files

| File | Change |
|---|---|
| `TentacleRagdoll.cs` | `Influence`, kinematic segments, animation carry, world-space tracking, `Resets`, zero-weight guards; balance/foot-plant removed; `Settings.Tracking`. |
| `TentacleHoldController.cs` | Segment influence, gentle release (`ReleaseSeconds`), `LiftPose`/`LiftArchetype`, `RollPose`, rotated templates, `PoseVariety`, `PoseSeed`, `RerollRequest`; `Update` takes the animated limb ends. |
| `TentacleVisualLimbPose.Suspension.cs` | Passes influence and animated ends; the detail line shows the pose and the number of simulated segments. |
| `TentacleGrabLab.cs` | Pose variety, seed, re-roll button; report line. |
| `Tests/NativeTentacle/PoseTests.cs` | New: single grabs on a walking body, handover, release, pose variety. `HoldControllerTests.cs` can play a moving animation. |

## Validation

- **[Measured]** .NET 10 SDK, headless suite: **354 checks pass, 0 fail** (314 before this change). New: with one forearm held on a walking body, every part not held stays within 2.2 cm of its animation (shin: 2.9 cm), the walk keeps 94–100% of its range, and the held limb reaches its anchor within 0.12 cm; a second grip hands control to the solver with no bone turning more than 16° in a frame; a released tug is back on the animation within two seconds without a snap; the solver never resets. 120 rolled poses contain all five archetypes (each at least 8 times) with arm spread ×0.5–2.1, a 66° yaw span and heights ×0.9–1.5. 48 random four-limb lifts over three body sizes: every limb within 0.52 cm of its anchor, joint gaps 0.39 cm at worst, nothing through the floor, no bone turning more than 16° per frame, every body at rest within 0.25 mm, feet within 5.7° of aligned, and the bodies end up on their back (11), inverted (10), on a side (6), on their tummy (9) and upright (12). Two wrists, two ankles, wrist + opposite ankle and three limbs each pass 12 random layouts. 40 ground-pin lifts: 24 on the back, 16 on the tummy, all flat on the floor with limbs on their anchors. Re-rolling mid-lift changes pose smoothly and a second grab rolls a fresh one. Solver cost 0.119 ms per 60 fps frame, no allocation.
- **[Measured]** the hook and lab sources type-check with 0 errors against the real `Dalamud.dll` 15.0.4.2 and `FFXIVClientStructs.dll` (Vortice/Penumbra types stubbed for that check only).
- **[Unverified in game]** All of it. In particular: the tug influence tables and the 0.3 m default tug were tuned against a synthetic walk animation, not your Rue animations; if the lean on a tugged limb looks too small or large, edit `TugArm`/`TugLeg` (one value per segment). If you want fewer dramatic poses, lower *Pose variety*; at 0 you get the previous fixed layout exactly.

## Known limits

- Tilted and inverted poses need three or more limbs held; with two, gravity decides the orientation.
- Hair, tails, cloth and attached weapons are as in 0.3.0.140 (carried rigidly, not re-simulated).

---

# FPSBooster 0.3.0.140 — Ragdoll body solver, hung (face/hair/hat) skeletons follow the body

## Why the head was in the wrong place

**[Reported]** `FFXIVClientStructs` `PartialSkeleton.ConnectedParentBoneIndex` / `ConnectedBoneIndex`: the face, hair, ear and hat skeletons are separate `PartialSkeleton`s hung on body bones. SlappyGrabby's `Leash.cs` says the same thing in a comment (the other skeletons are placed off the body before posing, so they do not follow a bone moved afterwards; "the head and the bunny ears stayed up while the body bent"). **[Inference]** matches the screenshot exactly: the choker (a body mesh) is at the neck, the face and hair are down by the pelvis. The old code wrote only partial skeleton 0.

**Fix.** After the body is written, every partial skeleton whose connected body bone moved is carried by that bone's change (rotation about its old position, then translation). Writes are journaled and undone next frame exactly like the body's. **[Measured]** unit tests check the connected bone lands on the posed bone and face bones keep their place on it.

## Feet

**[Inference, confirmed by the new tests]** The particle model fixed the ankle-to-toe distance and the knee-to-toe distance, which leaves the toe free to orbit the shin; the retargeter then rebuilt roll from last frame's rotation, which accumulates drift on a near-straight leg. The ragdoll gives every segment an orientation and a swing/twist range relative to its parent, measured from anatomical axes taken from the bind pose, so nothing is re-derived from positions. **[Measured]** across every hold scenario the solver's ankle twist peaks at 14° and its side roll at 11° (limits are widened only to what the animation itself does), and in the output skeleton a foot never points more than 10° out of its shin's plane (the test allows 26°).

## New and changed files

| File | Change |
|---|---|
| `TentacleRagdoll.cs` | New. The solver: 18 oriented segments, point joints, swing/twist limits with soft stops, muscles (torque-limited, measured in joint coordinates), struggle, balance while standing, floor contact with friction, collision of limbs against torso and each other, pin load in body weights. Replaces `TentacleSuspensionSolver.cs`. |
| `TentacleRagdollRig.cs` | New. Bind-pose anatomical frames, skeleton → solver sampling, solver → bone rotations (clavicle swing plus at most 3 cm of shoulder shift), `Follow` for hung skeletons. Replaces `TentacleBodyRetarget.cs`. |
| `TentacleHoldController.cs` | `HoldStyle` (Suspend / PinToGround) and the ground anchor templates. |
| `TentacleVisualLimbPose.Suspension.cs` | Uses the ragdoll; reads the bind pose; follows and journals hung skeletons; diagnostics text refreshed ~2 Hz instead of formatting every frame. |
| `TentacleVisualLimbPose.cs` | Hung-skeleton restore alongside the body journal. |
| `TentacleGrabLab.cs` | Style radio, *Muscle strength*, *Struggle*, *Foot limpness*; `body:` report line. |
| `Tests/NativeTentacle/*` | `SuspensionTests` and `RetargetTests` rewritten for the ragdoll; `HoldControllerTests` drives the ragdoll and adds ground-pin and smoothness checks; `SyntheticHumanoid` gains the measured Rue leg layout. |
| `FPSBooster.csproj`, `FPSBooster.json` | Version 0.3.0.140. |

## Validation

- **[Measured]** .NET 10 SDK, the headless suite: **314 checks pass, 0 fail.** New groups cover: idle pose untouched; a very different animation followed; two wrists / two ankles / four-point / one wrist / one ankle / wrist+opposite ankle (held joints within 0.13 cm of their anchors in the solver and 0.05 cm in the output skeleton, joints never apart by more than 0.6 cm, resting motion of the posed skeleton under 0.75 mm per frame, knees and elbows never bend backward, feet never twist, comes to rest); release and settle on the floor; struggle on and off; muscle strength resists gravity; chest pushed to the ground; 20–144 fps all settle to the same pose (this found and fixed a second, rolled-over rest state at 24–30 fps); 0.55× and 1.35× body size; cost and allocation; ground pin with all four, both wrists, both ankles; no bone turns more than 16° in a frame with the controller's own pacing; 60 skeleton hierarchy × leg layout × size × hold combinations including the measured Rue layout (a→b 0.356, b→c 0.062, c→d 0.394).
- **[Measured]** `TentacleVisualLimbPose*.cs` and `TentacleGrabLab.cs` type-check with 0 errors against the real `Dalamud.dll` 15.0.4.2 and `FFXIVClientStructs.dll` from the Dalamud distribution (not stubs), so `PartialSkeleton.ConnectedParentBoneIndex`, `PartialSkeletonCount`, `GetHavokPose` and the `hkaPose` accessors are the real signatures. Types that need Vortice/Penumbra packages (not reachable from the sandbox) were stubbed for that check only.
- **[Unverified in game]** Everything that touches the live client. Check in this order: (1) the report's `detail:` line shows `hung skeletons followed N [...]` with your face and hair partials, normally `on j_kao`; (2) in a two-ankle and a four-point hold the head sits on the neck and the hair hangs from it; (3) feet stay aligned with the shins while *Struggle* is up; (4) *Pull down and pin to the ground* lays the player on their back with wrists and ankles on the ground points; (5) nothing flickers at 60 and at 144 fps.

## Known limits

- Hair and tails that are physics-simulated by the game are carried rigidly with the head/pelvis; they are not re-simulated under the new gravity direction. Weapons and other attached objects were not examined. **[Unverified in game]**
- Skirt and other cloth bones under the pelvis ride rigidly with it; legs can clip through them.
- The legacy limb-only IK is still present behind *Solve the whole body*; it can be deleted once the ragdoll path is accepted.

---

# FPSBooster 0.3.0.139 — Rig resolver fix (forked spine/pelvis), self-explaining failures

**Root cause [Measured, from a live 4x report].** `rig: ok=False — Spine1 is not below Pelvis in this skeleton`. In the real skeleton `j_sebo_a` (spine) and `j_kosi` (pelvis) are siblings, not parent and child. 0.3.0.138 demanded a single pelvis ancestry, so the rig never resolved, the hook fell back to the legacy limb-only IK, and you saw legacy behavior: stop at four holds, no lift. My synthetic test skeleton had the same wrong assumption, which is why 287 tests could pass while the live skeleton failed.

**Fix.**
- The whole-body root is the lowest common ancestor of the rig bones (n_hara on a normal skeleton). Ancestry is required only inside the spine, the arms and the legs; the pelvis is no longer required to carry the spine.
- Legs are chosen by a search over three layouts (`a,b,c,d`, `a,c,d,e`, `a,b,d,e`) using parent chains and thigh/shin/foot lengths; the deepest bone at the knee wins. The toe and the clavicles are optional, and a missing toe turns the foot into a point instead of failing.
- Arms get a plausibility check on upper/lower lengths.
- Every failure now prints the real parent of each rig bone (`j_sebo_a<-n_hara, j_kosi<-n_hara, ...`) plus the leg decision log, and the lab shows `Rig: OK` or `Rig: NOT RESOLVED` in plain words, so one pasted report is enough to diagnose a skeleton.
- Tests: the synthetic skeleton now forks like the real one (default) and has your observed knee/calf pair; all 48 combinations of spine parent × leg layout × size (0.6×, 1×, 1.3×) × wrists/ankles lift and hang correctly through the full pipeline. **287 checks pass.** [Unverified in game] still applies to everything that touches the live skeleton.

**What to look for after updating.** The report's `rig:` line should read `ok=True legs=KneeIsC ... root=n_hara (spine and pelvis fork at n_hara) ... knee=j_asi_c ankle=j_asi_d`. If it still says `NOT RESOLVED`, the `detail:` line now holds the hierarchy; paste it.

---

# FPSBooster 0.3.0.138 — Whole-body suspension, posed-limb skin wrap

## What changed

- **Whole-body suspension pipeline** (new, default on): controller → position-based body solver → retargeter, running in the post-animation hook. Held wrists/ankles are pinned to the points their tentacles hold; the rest of the body hangs under gravity, with joint limits, elbow/knee fold sides, floor and torso collisions. One limb tugs; once `Limbs needed to lift` are gripped (default 2) the player is lifted: wrists → upright, ankles → upside down, mixed/four-point → splayed. Works with any subset of limbs.
- **Stable twist.** The old hinge roll was derived from the lower segment projected off the upper axis, which is noise on a near-straight limb. The retargeter uses incremental, rotation-minimizing aims from last frame's rotation, applies elbow/knee twist only in proportion to how bent the joint is (and rate-limited), and aims short bones (neck, feet) by solver direction. Bone lengths cannot change: only rigid subtree rotations/translations are used.
- **Skin-aware wrap** (new, default on): tapered elliptical cross-section sized from the live segment length (forearm tapers, calf bulges), oriented by the bone's actual roll, with a start angle and winding direction that persist in the limb's own frame. The tube sits slightly inside the skin (`Press into the skin`), and the existing scene-depth composite hides the buried part. The wrap follows the *posed* limb (snapshot published by the hook after its own writes), not the animation baseline.
- **No coil → pull feedback.** Anchors come from the controller (player frame, body proportions, tentacle roots, time), never from the coil or the posed limb.
- **Leg chain** [Measured, from a live 4x report; corrects an earlier draft of these notes]: `Left shin (j_asi_d_l -> j_asi_c_l); segmentLength=0.410` means `c` sits at the knee and `d` is the ankle, so the original `a → c → d` chain was right and the old shin wrap covered the whole shin, not the foot. SlappyGrabby puts the knee at `j_asi_b` (a→b = 0.356), so `b` and `c` are probably both at the knee (b the thigh's end, c the calf's start). The rig searches three layouts by topology and measured lengths, prefers the deeper knee bone, logs thigh/shin/foot, and lets you force one.
- Optional, off by default, **[Unverified in game]**: scale movement input by the per-limb slowdown (`TentacleMovementInputLock.SetInputScale`).
- Fixed a real bug in `TentacleVisualPullTargetSolver` (an out-of-range coil index was clamped onto the strand's last segment instead of being rejected) and a bad test beside it.
- Legacy limb-only IK and DrawOffset lift are kept behind the `Solve the whole body` checkbox.

## New and changed files

| File | Change |
|---|---|
| `TentacleModelPose.cs` | New. Dalamud-free model-space pose with rigid subtree rotate/translate and dirty tracking. |
| `TentacleBodyRig.cs` | New. 20-joint rig, bone-name map, hierarchy checks, leg-convention auto-detect, elbow/knee fold math. |
| `TentacleSuspensionSolver.cs` | New. Position-based body solver (gravity scaled by limpness, pins, limits, inelastic contacts, twist limits). |
| `TentacleBodyRetarget.cs` | New. Solved joints → bone rotations. |
| `TentacleSkinWrap.cs` | New. Limb profile, wrap solver with persistent phase/winding. |
| `TentacleHoldController.cs` | New. Grip/tug/lift/release choreography, template anchors, movement slowdown. |
| `TentacleGrabDriver.cs` | `GrabTentacleDriver` moved out of the lab (so it can be tested); skin-wrap hooks added. |
| `TentacleVisualLimbPose.Suspension.cs` | New partial. Havok read → pure pipeline → journaled write-back; posed-limb snapshot; hold status. |
| `TentacleVisualLimbPose.cs` | `partial`; `PoseRequest.RootWorld`; branch into the suspension path; reset on identity change. |
| `TentacleGrabLab.cs` | Posed-limb sampling, skin inputs per driver, hold-status-driven restraint, new UI, report lines. |
| `TentacleMovementInputLock.cs` | Optional input scale (fail-open). |
| `TentacleVisualPullTargetSolver.cs` | Out-of-range coil index is rejected. |
| `Tests/NativeTentacle/*` | New: `SyntheticHumanoid`, `SuspensionTests`, `RetargetTests`, `SkinWrapTests`, `HoldControllerTests`, `DriverTests`. Fixed `CoilPullTargetTests`. |
| `FPSBooster.csproj`, `FPSBooster.json` | Version 0.3.0.138. |
| `README.md`, `RESEARCH_BUILD.md`, `DLL_REFERENCE_NOTES.md` | Notes. |

## Validation

- **[Measured]** .NET 8 SDK installed in the sandbox; the headless suite builds and **271 checks pass, 0 fail** (groups A–S). The test project was retargeted net10.0 → net8.0 for the run only; your csproj is unchanged. The two pre-existing failures in group K are fixed (one code bug, one bad test).
- **[Measured]** On the real strand driver, a limb whose axis swings through the direction to the tentacle's root made the old coil jump 11.7 cm and spin 30.9°/frame; the new wrap: 0.7 cm and 2.6°/frame. On the pure wrap the same sweep: 11.9 cm → 0.5 cm.
- **[Measured]** Synthetic humanoid (random bone orientations, 0.6×–1.3× scale, player rotated and offset): held wrists/ankles land within 2.5 cm of their anchors end to end (≈1 cm in the retargeter alone); solver bone lengths stay within 1%; every bone's distance to its parent is preserved to floating-point precision (≤1e-6 yalms), so skinning cannot stretch; per-frame bone rotation steps peak at 13–19° for wrist hoist and ankle inversion and 29° in the harshest wrist + opposite-ankle transition; release falls, then returns to the exact animation pose.
- **[Measured]** The Havok/Dalamud glue (`TentacleVisualLimbPose*.cs`, `TentacleMovementInputLock.cs`, `TentacleGrabLab.cs`) type-checks against stubs that mirror the real `FFXIVClientStructs` signatures (read from the cloned repo). Every line I edited in the lab compiles clean (the stubs' own mismatches in untouched code are ignored).
- **[Unverified in game]** Everything that touches the live skeleton. Please check, in this order: (1) the `rig:` line in the report shows the chosen `legs=` convention and plausible `thigh ≈ shin > foot` lengths (thigh ≈ 0.36–0.40, shin ≈ 0.40–0.45 on a Midlander-sized body); (2) hold one wrist, then two; (3) two ankles; (4) release; (5) culling at screen edges while lifted ~2 yalms (the body is moved in model space, not via DrawOffset); (6) nameplate/target ring stay at the ground position (expected); (7) cloth/hair physics reaction on lift and release.

## Port to RealDebuffs

Dalamud-free, no namespace dependencies beyond `FPSBooster` (rename the namespace): `TentacleModelPose`, `TentacleBodyRig`, `TentacleSuspensionSolver`, `TentacleBodyRetarget`, `TentacleSkinWrap`, `TentacleHoldController`, `TentacleGrabDriver` (+ `TentacleRig3D`, `TentacleGrabWrapSolver`, `TentacleVisualPullTargetSolver`). Host-only: `TentacleVisualLimbPose*.cs`, `TentacleMovementInputLock.cs`, the lab. The suspension/skin sections of `TentacleGrabLab.cs` are the template for settings UI.

---

# FPSBooster 0.3.0.137 — Stronger, anatomically constrained limb IK

- Raises the optional `j_sako_<side>` clavicle assist cap to 22° so the shoulder contributes more visibly to arm pulls. Downward clavicle response remains attenuated to 20%.
- Tightens interior joint-angle limits to elbows 78–168° and knees 100–172°, preventing the extreme flexion allowed by the previous 44°/52° minimums. Angles are interior angles: 180° is straight.
- Removes the independent 96° upper and 82° lower segment turn caps. The bounded two-bone solution now determines a reachable elbow/knee/endpoint, and both segment rotations align fully to that solution instead of leaving a residual gap for the joint to compensate.
- Applies full reference-pose hinge-front alignment, following SlappyGrabby's `AlignElbow` structure, rather than capping the roll at 55°. The anti-parallel direction case uses the IK pole/limb axis as its preferred rotation axis.
- Eases the bend pole 24% toward the current baseline animation pole after hemisphere correction, reducing sudden elbow/knee plane changes while retaining the previous side.
- Reports achieved end-effector displacement in world-space yalms. New/updated headless tests cover joint-angle bounds, preserved segment lengths, pole-side continuity, and pole easing.
- Keeps the pre-IK baseline pose snapshot and transform journal unchanged. Only local model-space skeleton transforms are edited; no player world-position, collision, hitbox, movement, velocity, or physics writes are introduced.

## Changed files

| File | Change |
|---|---|
| `TentacleVisualLimbPose.cs` | Stronger clavicle assist, unconstrained-to-solution segment turns, reference-pose hinge alignment, preferred anti-parallel axes, world-space diagnostics. |
| `TentacleLimbIkMath.cs` | Smoothed bend-pole tracking and clearer interior-angle contract. |
| `TentacleGrabLab.cs` | Updated user-facing explanation and angle ranges. |
| `Tests/NativeTentacle/LimbIkMathTests.cs` | Revised elbow/knee limit, segment-length, and pole-easing tests. |
| `FPSBooster.csproj`, `FPSBooster.json` | Version 0.3.0.137. |
| `README.md`, `RESEARCH_BUILD.md`, `DLL_REFERENCE_NOTES.md` | Updated implementation and validation notes. |

Validation: static XML/JSON/source/project/package checks only. This environment has no .NET SDK/compiler, so the plugin and headless tests have not been built or executed here; the Havok render hook and resulting pose must be tested in game.

---

# FPSBooster 0.3.0.135 — Stronger, adaptive visual limb pull

- Increased default hand/foot pull cap to 0.48 yalms; UI range is 0.08–0.75 yalms.
- The endpoint now advances toward the actual tentacle coil by up to 82% of the current endpoint-to-coil gap, limited by the user-selected cap and current easing weight. This produces a stronger visible pull without overshooting a nearby coil point.
- Increased maximum rotation per IK joint from 58° to 72° while retaining two-bone length constraints and reachable-range clamping.
- Each target's status reports requested and achieved end-effector movement.
- Added headless tests for adaptive target movement, cap behavior, near-coil non-overshoot, weight scaling, and invalid target rejection.
- Preserved pre-IK animation-pose snapshots, coil-only target selection, easing, transform journaling, and visual-only safety boundary. No GameObject.Position, collision, movement, velocity, or physics writes were added.

## Files changed

| File | Change |
|---|---|
| `TentaclePoseFeedbackMath.cs` | Added pure adaptive pull-goal calculation. |
| `TentacleVisualLimbPose.cs` | Uses the adaptive goal; stronger default cap and joint-angle limit; reports requested/achieved movement. |
| `TentacleGrabLab.cs` | Raises default pull setting and slider range; describes adaptive gap behavior. |
| `Tests/NativeTentacle/PoseFeedbackTests.cs` | Adds adaptive pull tests. |
| `FPSBooster.csproj`, `FPSBooster.json` | Version bumped to 0.3.0.135. |
| `README.md`, `MANIFEST.md`, `RESEARCH_BUILD.md`, `DLL_REFERENCE_NOTES.md` | Documents changes and validation. |

## Validation status

**Static source/package validation only; not compiled or run in-game in this environment.** The new pure helper and test cases are included in the .NET 10 headless test project. Run the plugin build and `posefeedback` test group locally. Confirm the report shows requested and achieved endpoint movement for the held arm/leg; if requested is high but achieved remains near zero, investigate the Havok chain/write path rather than increasing the pull cap again.

---

# FPSBooster 0.3.0.134 — Headless test framework alignment

- `Tests/NativeTentacle/NativeTentacle.Tests.csproj` now targets `net10.0`, matching the installed SDK used for the main plugin build. This avoids requiring missing .NET 8.0.28 reference packs.
- The test harness remains standalone and Dalamud-free; no runtime plugin behavior changed.
- Build the plugin as usual with `dotnet build -c Release`; run focused tests with `dotnet run --project Tests\NativeTentacle\NativeTentacle.Tests.csproj -c Release -- posefeedback`.
- Test execution was not available in the packaging environment; the source/project/archive checks are static only.

---

# FPSBooster 0.3.0.133 — Pre-IK animation-pose feedback isolation

## 0.3.0.133 — Stop tentacles following their own visual IK output

- Root cause: framework updates sampled LivePose positions after the post-animation hook had pulled the local Havok arm/leg pose. `BuildWrapGuide` then followed those already-modified bone positions and `GetVisualPullTarget` generated a new goal from the moving coil, creating a positive feedback loop.
- The render hook now publishes an immutable snapshot of the unmodified animation pose after restoring the previous frame's still-owned transforms and before applying current-frame IK. It captures all four wrap pairs from the synchronized P0 model pose: `n_hhiji -> n_hte` (or `j_ude_b -> n_hte` fallback) for forearms, and `j_asi_d -> j_asi_c` for shins.
- TentacleGrabLab consumes that pre-IK snapshot for target acquisition, wrap geometry, and coil target selection whenever the visual-pose hook is available. It never falls back to a post-IK LivePose read while the hook is active. If the snapshot is missing/stale or its player/DrawObject/skeleton identity differs, that limb is temporarily marked unavailable rather than reintroducing the feedback path.
- Coil goals are smoothed over a 0.09-second time constant and limited to 5 yalms/second to reduce rapid changes caused by natural animation. Snapshot freshness limit is 0.50 seconds.
- Added `TentaclePoseFeedbackMath` and headless `PoseFeedbackTests` for target-slot ordering, freshness, speed limiting, and convergence.

## Files changed

| File | Change |
|---|---|
| `TentacleVisualLimbPose.cs` | Publishes the immutable pre-IK P0 animation-pose snapshot before current-frame IK; validates player/DrawObject/skeleton identity and snapshot age; smooths coil targets. |
| `TentacleGrabLab.cs` | Samples tentacle targets from the pre-IK snapshot while the visual-pose hook is active; reports snapshot status. |
| `TentaclePoseFeedbackMath.cs` | New pure target-index, freshness, and smoothing helpers. |
| `Tests/NativeTentacle/PoseFeedbackTests.cs` | Headless checks for snapshot target order, freshness, per-frame speed cap, and convergence. |
| `Tests/NativeTentacle/NativeTentacle.Tests.csproj`, `Program.cs` | Include and register the feedback helper tests. |
| `FPSBooster.csproj`, `FPSBooster.json` | Version bumped to 0.3.0.133. |
| `README.md`, `RESEARCH_BUILD.md`, `DLL_REFERENCE_NOTES.md` | Document root cause, new data flow, and validation boundaries. |

## Validation status

**Source/package checks only; not compiled or run in-game.** The pure feedback helper has headless test cases, but they could not be executed here. The .NET SDK/compiler is unavailable in this environment, and the unsafe render/Havok integration is not compiled by the headless test project. Run the plugin build and the `posefeedback` test group on the development PC before loading. Watch the baseline-pose status and copied report for `4/4` snapshot coverage and fresh sequence updates.

---

# FPSBooster 0.3.0.132 — Havok visual-pose audit hardening

## 0.3.0.132 — Read-only pose inspection and stable pose-slot journal

- Synchronized pose reads now use the `hkaPose.ModelPose` backing array without calling the mutation accessor. `AccessBoneModelSpace` is used for writes, and only falls back to read access when `ModelInSync` is false. This mirrors the pattern documented in SlappyGrabby's `Hands.cs`.
- The current local-player Havok pose pointer is tracked while a transform journal is active. A slot change discards the old journal rather than applying its saved bone transforms to another pose buffer.
- The prior owned-pose journal is offered a restoration pass before an unsynchronized frame is skipped, but only when the same player, skeleton, and pose slot are still present.
- Added validation of `ModelPose.Data` and `ModelPose.Length` against the skeleton bone count before pose reads/writes.
- No change to coil targeting, limb chains, pull limits, easing, tentacle geometry, scene-depth rendering, all-four movement input filtering, visual draw-offset lift, or collision/physics behavior.

## Files changed

| File | Change |
|---|---|
| `TentacleVisualLimbPose.cs` | Separates synchronized read-only ModelPose inspection from AccessBoneModelSpace writes; pins the active pose slot and validates backing storage before pose access. |
| `FPSBooster.csproj`, `FPSBooster.json` | Version bumped to 0.3.0.132. |
| `README.md`, `MANIFEST.md`, `RESEARCH_BUILD.md`, `DLL_REFERENCE_NOTES.md` | Documents the audit correction and validation boundaries. |

## Validation status

**Source/package checks only; not compiled or run in-game.** Project XML, JSON, version consistency, source structure, pose-access assertions, and ZIP integrity are checked. The headless test project covers pure tentacle/coil helpers; it does not compile or execute the unsafe `TentacleVisualLimbPose` Havok hook. The .NET SDK/compiler is unavailable in this environment; run the Windows/Dalamud build and existing headless tests locally.

---

# FPSBooster 0.3.0.131 — Tentacle coil-directed visual limb pull

## 0.3.0.131 — Pull toward the actual wrap contact

- Changed the visual IK goal from each tentacle's distant fixed world root to the closest point on its current wrap coil relative to the held limb midpoint.
- Added `TentacleVisualPullTargetSolver`, which uses the exact `wrapStartIndex` returned by `TentacleGrabWrapSolver`, projects onto centerline segments, and rejects non-finite or more-than-1.5-yalm contact candidates. It never falls back to the distant root.
- `GrabTentacleDriver` exposes a coil target only when a valid wrap guide is active. If the wrap solver falls back to a reaching guide or the strand is stale, that limb's visual IK fades out/skips rather than pulling in an unrelated direction.
- Added `CoilPullTargetTests.cs` and included the helper in the headless test project. The new cases cover coil-only selection, ignoring the approach strand, rejecting distant targets, and skipping non-finite segments.
- No change to the movement hooks, draw-offset lift, game-object position, collision, hitbox, velocity, or physics.

Baseline: `FPSBooster_0_3_0_130_VisualLimbPullLab`.

## Files changed

| File | Change |
|---|---|
| `TentacleVisualPullTargetSolver.cs` | New pure helper for selecting a stable nearest point on the current coil polyline. |
| `TentacleGrabLab.cs` | Carries the wrap start index and publishes coil-contact targets instead of fixed roots. |
| `TentacleVisualLimbPose.cs` | Renames pose goal to coil target and reports unavailable coil points without applying a root-directed fallback. |
| `Tests/NativeTentacle/CoilPullTargetTests.cs` | Adds headless tests for valid, stale, and invalid coil-point selection. |
| `Tests/NativeTentacle/NativeTentacle.Tests.csproj`, `Program.cs` | Includes the helper and new test group. |
| `FPSBooster.csproj`, `FPSBooster.json` | Version bumped to 0.3.0.131. |
| `README.md`, `RESEARCH_BUILD.md`, `DLL_REFERENCE_NOTES.md` | Updated implementation notes and source map. |

## In-game test sequence

1. Build/load 0.3.0.131 and open `/fpsbooster` → **Tentacle Grab**.
2. Leave **Pull held forearms and shins toward their tentacle coils** enabled. Start the depth renderer and spawn the four tentacles.
3. Let one tentacle hold a forearm. Confirm the hand moves slightly toward the visible coil wrapped around the forearm, not down toward the distant floor root.
4. Repeat with each shin and compare the foot movement toward the calf coil.
5. Watch for IK becoming safely inactive if the strand loses its wrap guide, and confirm the limb eases back when the tentacle releases.
6. Test the lowest pull setting first (0.04–0.10 yalms), then increase gradually. Inspect idle, walk, run, and emote transitions for jitter or accumulated pose changes.
7. Copy diagnostics if a chain or coil target fails. The pose report identifies each active chain and whether its coil-contact point was available.

## Validation status

**Source/package checks only; not compiled or run in-game.** Project XML, JSON, version consistency, source structure, test inclusion, target-solver assertions, hook lifecycle assertions, and ZIP integrity are checked. The .NET SDK/compiler is unavailable in this environment; run the Windows/Dalamud build and headless tests locally.

---

# FPSBooster 0.3.0.130 — Tentacle Grab Visual Limb Pull

## 0.3.0.130 — Render-only two-bone limb IK

- Added `TentacleVisualLimbPose`, which uses the SlappyGrabby-style post-animation character render hook to apply a bounded two-bone IK pull to held local-player limbs.
- Forearms use `j_ude_a` → `j_ude_b` → `j_te` (shoulder/upper arm → elbow → hand). Shins prefer `j_asi_a` → `j_asi_c` → `j_asi_d` (upper leg → confirmed calf → foot), with `j_asi_b` as a compatibility fallback only when the calf chain is unavailable or not a valid hierarchy.
- The initial goal moved each distal endpoint toward its assigned tentacle's fixed world-space root, subject to an adjustable 0.04–0.35 yalm cap (default 0.18); version 0.3.0.131 now targets the actual coil contact point. Each joint turn is capped at 58 degrees.
- The solver preserves the current elbow/knee bend side using the animated joint's current bend plane. It eases in over 0.22 seconds and releases over 0.32 seconds.
- A per-frame transform journal restores only transforms that still match the values FPSBooster wrote. This avoids stacking the previous frame's pose onto the next one when the game animation has not refreshed a frozen pose. Invalid chains are rejected before any bone is changed; an exception rolls back the frame's partial write set and disables this hook.
- This layer edits only the local P0 Havok model-space skeleton pose. It does not write `GameObject.Position`, `SetPosition`, movement input/state, hitbox, collision, velocity, or physics. It is independent of the all-four movement input filter and visual draw-offset lift.
- The post-animation render signature and Havok pose layout are game-version-sensitive. Other plugins that modify the same character skeleton may compete with or overwrite this pose. Disable the visual pull checkbox or stop Tentacle Grab to release it.

Baseline: `FPSBooster_0_3_0_129_IPlayerCharacterCompileFix`. This update adds only local visual limb posing to the existing world-anchored/depth-aware Tentacle Grab prototype. No native actor fixtures are used by the new pose layer.

## Files changed

| File | Change |
|---|---|
| `TentacleVisualLimbPose.cs` | Adds the optional post-animation pose hook, named-bone chains, bounded two-bone IK, easing, transform journal, rollback and diagnostics. |
| `TentacleGrabLab.cs` | Publishes per-tentacle forearm/shin requests and exposes the visual pull toggle/distance and diagnostics. |
| `FPSBooster.csproj`, `FPSBooster.json` | Version bumped to 0.3.0.130. |
| `README.md`, `RESEARCH_BUILD.md`, `DLL_REFERENCE_NOTES.md` | Documents behavior, source map, research basis, and safety boundaries. |

## In-game test sequence

1. Build/load and open `/fpsbooster` → **Tentacle Grab**. The visual limb-pull checkbox is enabled by default but can be disabled independently of the tentacle/depth renderer.
2. Confirm the four forearm/shin targets resolve. Start the scene-depth renderer and spawn four tentacles.
3. Let a forearm tentacle acquire a limb. Verify that the hand and arm move a small amount toward that tentacle while the shoulder remains at its character root; release and confirm the arm returns smoothly.
4. Repeat for each shin. Verify the leg chain resolves as `j_asi_a` → `j_asi_c` → `j_asi_d` (or reports the `j_asi_b` fallback). Check that the knee bends in the same direction as the current animation rather than flipping.
5. Test idle, walk, run, and a few emotes. Check that the pose does not accumulate or jitter when animation is static, and that the tentacle mesh continues to wrap at the forearm/shin segment.
6. Change `Maximum visual limb pull` gradually. Start around 0.10–0.18 yalms; keep the cap low until the arm/leg chain and skin deformation are reviewed on several races/skeleton mods.
7. Toggle visual limb pull off while a tentacle holds and confirm the limb eases back. Also test release-distance, Stop / release all, player appearance redraw, zone transition, and plugin unload.
8. Copy the Tentacle Grab report. It includes per-limb chain status, applied/skipped pose frames, failed targets, hook status, and the current safety notes.

## Safety and compatibility

- This is a render-pose edit, not a skin solver. It rotates the model-space bone subtrees but does not perform mesh-surface collision, skin contact, or per-vertex constraint solving. Clothing/body deformation is whatever FFXIV's normal skinning produces from the changed joints.
- No authoritative player movement or world position is changed by this layer. The existing visual lift remains a separate `SetDrawOffset` effect; the existing movement hook remains a separate input filter.
- The hook uses the post-animation render call signature researched in SlappyGrabby. A game update may invalidate the signature or the delegate shape. Hook installation fails closed if the signature cannot be resolved; a pose-update exception disables this hook and clears requests.
- Only the main P0 skeleton is edited. Characters with altered/missing bone hierarchy may report a missing/non-parented chain and receive no pull for that limb. The calf chain is preferred because the user's live skeleton diagnostics identified `j_asi_c` as calf and `j_asi_d` as foot.
- Other plugins such as Customize+ or SimpleHeels may modify the same pose or draw transform. The journal restores a transform only if it still matches FPSBooster's last written result, deliberately avoiding overwriting another plugin's later change. This can leave a residual pose until the game animates again if another plugin intervenes; test conflicts in-game.

## Validation status

**Source/package checks only; not compiled or run in-game.** Project XML, JSON, version consistency, source structure, target-chain assertions, hook lifecycle assertions, and ZIP integrity were checked. This environment has no .NET SDK/compiler, so the Windows/Dalamud build, hook signature, bone hierarchy and visual IK behavior still require testing on the development PC.

---

# FPSBooster 0.3.0.129 — All-Four Restraint and Visual Suspension

## 0.3.0.129 build fix

- Added `using Dalamud.Game.ClientState.Objects.SubKinds;` to `TentacleGrabLab.cs`, resolving the missing `IPlayerCharacter` type at both visual-lift method declarations. No runtime behavior was changed.

Baseline: `FPSBooster_0_3_0_126_ForearmShinWrapLab`. This update adds an optional-by-UI (enabled by default) local locomotion input filter when all four distinct forearm/shin segments are held, plus a render-only lift using the character's dedicated draw-offset API. It intentionally does not move the player GameObject or alter physics.

## What changed

- All-four restraint is reached only when all four tentacle drivers are in `Holding` state and each still owns a distinct, valid forearm/shin target. The movement filter is inactive before that condition and is released as soon as any hold becomes invalid or ends.
- Added `TentacleMovementInputLock`. It hooks the game's regular ground and flight movement input pipelines and calls the original functions first. The ground path zeros normal directional/turn axes only when both ordinary-input gates pass and preserves additive/scripted displacement. The flight path zeros its directional/vertical/turn axes while the restraint is active.
- The movement filter is local-client input suppression, not a server-side lock. Knockbacks, server position corrections, teleports, forced/scripted movement, and separate action inputs (for example, any jump path outside these movement axes) are intentionally not intercepted. This is the safe boundary for this research pass; do not add `SetPosition`/`SetRotation` hooks for the local player.
- Movement signatures are resolved through `ISigScanner.ScanText`, which already resolves signatures beginning with relative `CALL`/`JMP` instructions. The hook class does not manually reapply the relative displacement. If any signature is unavailable or hook initialization fails, the class fails open and does not leave a partial hook enabled.
- Visual suspension eases to an adjustable height (default 0.80 yalms) while all four targets are held and eases down when a hold releases. When movement restraint is enabled, lift waits until both input hooks are confirmed active. It uses `GameObject.SetDrawOffset`, not `GameObject.Position`, `SetPosition`, or a direct world-transform write. The pre-existing `DrawOffset` is captured and restored.
- The walk override remains enabled during partial restraint only; when all four segments are held, the prior walking flag is restored instead of forcing the walking state during suspension.
- The existing four tentacle roots, forearm/shin-only LivePose targets, procedural mesh, depth occlusion, wrap solver, and optional walk-state behavior remain intact.

## Files changed

| File | Change |
|---|---|
| `TentacleMovementInputLock.cs` | Adds the gated ground/flight movement input hooks, fail-open initialization, diagnostics, and disposal. |
| `TentacleGrabLab.cs` | Adds all-four-held gating, input-lock controls/status, smooth render-only lift, and exact draw-offset restoration. |
| `Plugin.cs` | Supplies the interop provider and signature scanner to Tentacle Grab. |
| `FPSBooster.csproj`, `FPSBooster.json` | Version bumped to 0.3.0.129. |
| `README.md`, `RESEARCH_BUILD.md` | Documents the new behavior and the safety boundary. |

## Setup and test

1. Build/load the plugin and open `/fpsbooster` → **Tentacle Grab**.
2. Initialize shared GPU resources and start read-only scene-depth capture. Confirm the four expected forearm/shin targets resolve.
3. Spawn the four tentacles. Movement filtering is enabled by default but can be switched off in the All-four restraint section.
4. Before all four are holding, verify normal movement remains available and the walk override is active only during partial restraint. Once all four are holding, verify ground directional/turn input is filtered when ordinary-input gates pass and flight directional/vertical/turn axes are suppressed.
5. Confirm the rendered character rises smoothly while `GameObject.Position` and the collision/hitbox remain grounded. Check that the four tentacle targets continue following the visible limbs.
6. Release any one tentacle or move beyond its release distance. Verify the model eases down, input resumes, and the previous draw offset and walk state are restored.
7. Stop the test while restrained and verify the same cleanup. Also test a zone transition/player-object replacement before relying on this outside the research area.
8. Copy the report. It includes whether the hook initialized, suppressed ground/flight frame counts, all-four state, draw-offset baseline, and visual lift progress. Check that visual lift waits rather than starting if the movement hook fails to initialize.

## Safety boundary

This version does **not** write `GameObject.Position`, call `GameObject.SetPosition`, change the player's movement velocity/state, alter hitbox/collision, or attempt to move the character's authoritative world position upward. The lift is a local rendered-model offset. It is still native client interop and must be verified in game; the draw offset may interact with other visual-offset plugins, so restoration of a pre-existing offset is explicitly tracked.

The input filter blocks the normal movement axes only. It does not guarantee a complete freeze against server authority, knockbacks, scripted movement, teleports, or separate action inputs. If any unexpected movement/control behavior occurs, stop Tentacle Grab immediately; the plugin restores the captured offset and disables the input filter.

## Validation status

**Source/package checks only; not compiled or run in game.** ZIP integrity, project XML, JSON metadata, source structure, release version consistency, and targeted safety assertions were checked. This environment has no .NET SDK/compiler, so the Dalamud build and in-game hook/visual-offset behavior remain unverified.


# FPSBooster 0.3.0.136 — Shoulder-assisted, hinge-stabilized limb pull

- Adds a 10° maximum `j_sako` clavicle assist for forearm pulls, with downward-reach attenuation matching SlappyGrabby's `ShoulderDrop=0.2`.
- Uses the skeleton's `ReferencePose` to find the anatomical front of each upper limb and aligns that front toward the solved lower segment, stabilizing elbow/knee twist.
- Adds stable bend-pole continuity and explicit interior joint-angle ranges (elbows 44–166°, knees 52–170°) to prevent severe fold or hyperextension.
- Keeps the prior pre-IK baseline snapshot and transform-journal ownership model, plus adaptive coil-gap pull. All changes remain local model-space pose only.
- Adds `TentacleLimbIkMath.cs` and the `ik` headless test group.

## Changed files

| File | Change |
|---|---|
| `TentacleVisualLimbPose.cs` | Clavicle assist, reference-pose hinge alignment, stable poles, safe joint-angle ranges, extra diagnostics. |
| `TentacleLimbIkMath.cs` | New pure two-bone IK geometry and angle/pole helpers. |
| `TentacleGrabLab.cs` | Updated experimental IK description. |
| `Tests/NativeTentacle/LimbIkMathTests.cs` | New safe-angle, stable-pole, hinge-angle, and degenerate-chain tests. |
| `Tests/NativeTentacle/Program.cs`, `NativeTentacle.Tests.csproj` | Register and compile the `ik` helper tests. |
| `FPSBooster.csproj`, `FPSBooster.json` | Version 0.3.0.136. |
| `README.md`, `RESEARCH_BUILD.md`, `DLL_REFERENCE_NOTES.md` | Document changes and validation. |

Validation: static project/source/package checks only; not compiled or executed in game in this environment.
