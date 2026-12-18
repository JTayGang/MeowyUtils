## 0.3.0.146 — every tab on the same GPU, depth and camera path

- **One path for everything.** Liquid Lab (Surface, Grounded Patch, 3D Particles, Character Drips), Housing Grass, the Collision Lab and RD Research now read the game exactly as Tentacle Grab does: the camera from `Control.ViewProjection` and the scene depth from the renderer's own depth target, both at draw time (`Gpu/GameScene.cs`, `Gpu/SceneDepth.cs`). One matrix places geometry on screen and encodes its depth.
- **Buttons removed.** *Initialize shared GPU resources*, *Destroy shared resources*, the whole *Scene depth tools* section (start/stop capture, candidate selection, previews) and the "capture first" warnings are gone. The GPU resources are built on first use; if that fails, the Liquid Lab tab shows why with a **Retry** button.
- **Removed code.** The `OMSetRenderTargets` depth hook (`SceneDepthCaptureProbe`, 933 lines), its preview renderer, and the per-bind camera snapshots with their Scene/Render/Control comparison diagnostics. RD Research's E1/E2 panel keeps its read-outs but no longer compares against the hook.
- **Resolution.** The depth size passed to the shaders is now the rendered part of the depth texture, not its allocation, which is what dynamic resolution and upscalers need.
- Still separate: Tentacle Lab (its 2D-stroke path and lit-mesh mode are untouched), and the texture-upload probes' own test buttons.
- Details and validation in MANIFEST.md.

## 0.3.0.145 — Tentacle Grab on the GPU renderer only; tentacle code consolidated

- **CPU renderer removed.** Tentacle Grab draws through the GPU renderer only; the C# rasterizer (`TentacleGrabMeshRenderer`) and the automatic fallback to it are gone. The tab no longer has *Initialize shared GPU resources*, the scene-depth capture controls or the GPU/CPU checkbox, and no longer touches the Liquid Lab's D3D device or depth hook. If the renderer fails, drawing stops and the tab says why, with a **Retry** button. Tentacle Lab's lit-mesh mode gets the same Retry and still falls back to its 2D strokes.
- **Liquid Lab was unchanged in this release.** (0.3.0.146 moves it onto the same path.)
- **Layout.** All tentacle code now lives in `Tentacle/` (renderer, light and shader in `Tentacle/Gpu/`): 26 files became 16, and the shader is an embedded `Tentacle.hlsl` instead of a C# string, as `Gpu3D.hlsl` is in RealDebuffs.
- **Conventions.** The tentacle files follow RealDebuffs' code conventions (project-wide usings, unprefixed `MathF` and `DrawHelpers`, no `private`, one-line doc comments) so they can move into RealDebuffs without edits. `ImplicitUsings` is now on for the plugin and the test project.
- Details and validation in MANIFEST.md.

## 0.3.0.144 — Cleanup: legacy limb IK removed, fixed brightness, no slowdown

- **Legacy removed.** The limb-only IK, the draw-offset lift, the circular coil wrap, *Solve the whole body* and the all-four restraint rule are gone. Body posing is one switch (*Pose the character*), and coils always use the skin-aware wrap (with the character's facing as the front direction while the body is not posed). If the rig cannot be resolved, the character now stays in its animation pose instead of falling back to the IK.
- **Match surrounding brightness** is fixed at full strength; the slider is gone.
- **Slowdown per gripped limb** and the movement-input scaling are gone. *Force walk* stays.
- **Movement stop** always follows *Limbs needed to stop movement*, with or without body posing.
- Details in MANIFEST.md.

## 0.3.0.143 — Tentacle camera: draw-time Control matrix

- In-game testing showed 0.3.0.142's render-camera matrices followed camera movement worse than its comparison option. Tentacle overlays now always use `Control.ViewProjection` **read at draw time** (0.3.0.141 read it at the depth bind).
- The render-camera path, comparison checkbox and drift readout are removed.
- Some edge cases still do not track perfectly.

## 0.3.0.142 — Tentacles on the GPU: lit, shadowed, no camera drag

- **Camera drag.** Tried the render camera's matrices; superseded by 0.3.0.143.
- **GPU renderer** (Tentacle Grab, default): tube and suckers are expanded on the GPU from 49 frames per strand, replacing the C# rasterizer. It needs neither *Initialize shared GPU resources* nor scene-depth capture, and since 0.3.0.145 it is the only renderer.
- **Lighting and shadows.** The game's sun/moon direction and hues, brightness sampled from the finished frame around the strands, and soft ground/contact shadows computed against the depth buffer. These are the plugin's shadows, not the game's shadow maps.
- **HUD** stays on top at native resolution. **Sucker cups** now actually draw (a squared radius had hidden all of them).
- **Tentacle Lab:** optional *lit 3D mesh* mode for the world tentacle, same renderer.
- **Scene-depth diagnostics:** the preview pass and candidate strings are built only when something reads them.
- Not yet verified in game; see MANIFEST.md.

## 0.3.0.141 — A single grab leaves the body animated; every lift is a different pose

- **Single grab.** Holding one limb no longer turns the whole body into a ragdoll. Each body segment now has an *influence* from 0 (plays its animation exactly) to 1 (fully simulated). A tug gives full influence to the held limb only, a modest lean to the spine and pelvis, and none to the rest, so the player keeps walking, idling and breathing while one arm or leg is pulled; supporting feet follow their animation exactly and cannot slide. Influence rises to 1 as the lift progresses, so a full lift behaves as before.
- **Gentle release.** A tug that ends no longer snaps the limb back: the tentacle walks it back to where the animation has it (the anchor rides along with the animated end), then opens.
- **Random lifts.** Each lift rolls a pose: hanging upright, tilted back onto the back, forward onto the tummy, inverted, or lying on a side, with random arm and leg spread, forward/back swing, left/right asymmetry, facing and height. The body is posed as a whole and turned rigidly, with every limb sweeping around it, so any combination of held limbs is geometrically reachable. Three or more limbs tilt the body; with fewer, gravity decides the orientation and spread, facing and height still vary. *Pull down and pin to the ground* now lands on the back or the tummy, facing varied.
- **Lab window.** *Pose variety* (0 = the old fixed pose), *Pose seed* (0 = random each time, anything else repeats), *Roll a new pose now* (works mid-lift). The report's `detail:` line shows the rolled pose and how many segments are being simulated.
- The solver counts any time it had to fall back to the animation (`Resets`); it must stay 0, and the tests check it.
- Not yet verified in game; see MANIFEST.md.

## 0.3.0.140 — Ragdoll body solver; the head, hair and face now follow the body

- **Head fix.** FFXIV draws the face, hair, ears and hats as separate partial skeletons hung on body bones. The game places them before our post-animation edit, so when the body was lifted they stayed behind at the standing height (the head floating down by the pelvis in the report). They now move rigidly with the body bone they hang from, and are restored the next frame like the body's own writes. The `detail:` line lists them: `hung skeletons followed N [#1 on <bone>, <n> bones; ...]`.
- **New body solver.** The point-particle solver and its heuristic retargeter are replaced by an 18-segment oriented ragdoll (XPBD, ~1000 Hz substeps, about 0.12 ms and no allocation per frame in the headless build). Each segment has a real orientation, so foot, hand and head direction are simulated rather than guessed afterwards. This removes the foot twisting/bending: the ankle can only flex and roll within anatomical ranges, and a toe can no longer orbit the shin.
- **Muscles and struggling.** Every joint has a torque-limited muscle pulling toward the animated pose; *Muscle strength* scales them, the limpness sliders relax them, and *Struggle* adds bursts of effort (legs kicking, arms pulling, head shaking) that work against the grips without moving them.
- **Pull down and pin to the ground.** *Pull down and pin to the ground* drags the held limbs onto the floor and lays the player on their back; floor contact has friction. Lift-and-hang is unchanged. The solver also accepts pins on the pelvis and chest (not yet used by the tentacle targeting).
- Everything is solved relative to the player's feet. Raw world coordinates far from the map origin quantise to microns, which divided by a 1 ms substep is velocity noise that damping cannot remove (a hung body swung ±10 cm forever in a test at 100 m).
- Render-only, as before: no GameObject.Position, hitbox, collision, velocity or physics writes.
- Not yet verified in game; see MANIFEST.md.

## 0.3.0.139 — Whole-body suspension and skin-aware wrap (rig resolver fixed for real skeletons)

- Tentacle Grab can now pull, lift and hang the player by whichever limbs are held: one limb tugs it; two or more lift it (wrists: upright; ankles: upside down; mixed or four-point: spread). The whole body shifts and swings under gravity instead of only the held hand or foot moving. Settings are under *Whole-body suspension*.
- Tentacles wrap the limb as it is actually posed, using a tapered elliptical cross-section sized from the live skeleton, and they stay on the limb through twists and inversions.
- The body rig auto-detects the skeleton's leg layout and hierarchy (the spine and pelvis fork on real skeletons) and says so in the lab and the report; failures list the real bone parents. Manual leg-layout override in the UI.
- Render-only, as before: no GameObject.Position, hitbox, collision, velocity or physics writes. (The limb-only IK and DrawOffset lift this version kept behind *Solve the whole body* were removed in 0.3.0.144.)
- Not yet verified in game; see MANIFEST.md for the check list.

## 0.3.0.137 — Stronger, anatomically constrained visual limb pull

- Increased the optional `j_sako_<side>` clavicle assist to a 22° cap so the shoulder girdle contributes more visibly to a forearm pull. The downward clavicle response remains attenuated; the upper arm supplies most of a downward reach.
- Tightened the interior joint-angle limits to elbows 78–168° and knees 100–172° (180° is straight), preventing the solver from satisfying a close coil point by collapsing the elbow/knee into an extreme bend.
- Removed independent upper/lower segment rotation caps. The old caps could stop the upper bone short of the solved joint and make the lower bone compensate; the angle-limited two-bone geometry now determines the valid pose, and both segment rotations align to that solution.
- Reference-pose hinge alignment now fully aligns the elbow/knee front with the solved lower-segment plane, following SlappyGrabby's `AlignElbow` method. The bend pole also eases 24% toward the current animation pole each frame while preserving its side, reducing hinge snapping.
- Diagnostics report achieved endpoint movement in world-space yalms, matching the requested displacement units. Added headless tests for safer elbow/knee limits, exact segment lengths, and pole easing.
- Retains the pre-IK pose snapshot and write-journal feedback isolation. The local rendered skeleton only is modified; player world position, collision, hitbox, movement, velocity, and physics remain untouched.
- Source/static checks only in this environment; build, headless test execution, and in-game pose quality need verification on the Windows/.NET 10 development machine.

## 0.3.0.135 — Make the visual limb pull more apparent

- Increased the default visual hand/foot pull cap from 0.18 to 0.48 yalms and expanded the adjustment slider to 0.08–0.75 yalms.
- Replaced the fixed tiny endpoint nudge with an adaptive goal: move the endpoint toward the current coil point by up to 82% of the actual gap, capped by the slider and scaled by the existing capture/release weight. This avoids overshooting when the hand/foot is already close to the coil while making a farther-away hold visibly draw the limb toward it.
- Raised the per-joint rotation cap from 58 to 72 degrees so the two-bone solver can realize a more noticeable pull when the target direction requires substantial bending. Segment lengths remain fixed and the solver still clamps the endpoint to the chain's reachable range.
- Per-limb diagnostics now report requested and achieved endpoint displacement, making the distinction between a stronger goal and a successful IK result measurable.
- Added headless tests for adaptive pull distance, maximum-distance capping, no-overshoot behavior, capture-weight scaling, and invalid target rejection.
- The feedback-loop isolation remains unchanged: the coil goal still comes from the unmodified pre-IK P0 pose snapshot. Player world position, collision, movement, velocity, and physics remain untouched by the limb-pose layer.
- Source and archive checks only; the .NET/Dalamud build and in-game IK behavior must be verified on the development PC.

## 0.3.0.134 — Align headless tests with the .NET 10 SDK

- Retargeted `Tests/NativeTentacle/NativeTentacle.Tests.csproj` from `net8.0` to `net10.0`, matching the .NET generation used by the main FPSBooster project. The headless test harness has no Dalamud or third-party package dependencies, so it can use the SDK's locally installed .NET 10 reference pack instead of requiring the missing .NET 8.0.28 targeting packs.
- Removed the test project's `RollForward` setting; runtime roll-forward does not supply compile-time reference packs and was not a solution to the restore error.
- No plugin runtime, tentacle, IK, pose-feedback, movement, or rendering behavior changed.

## 0.3.0.133 — Break the visual IK / tentacle feedback loop

- Confirmed and fixed the self-following feedback path: `TentacleGrabLab.SampleLimbTargets` previously read the local player's LivePose after the previous render hook had modified the Havok skeleton. The tentacle then rebuilt its wrap around that moved limb and fed a moving coil point back into IK.
- `TentacleVisualLimbPose` now restores the transforms it still owns at the start of its post-animation callback, reads the synchronized P0 `ModelPose`, and publishes an immutable world-space snapshot of the four target segments **before applying the current frame's IK**. The framework uses this pre-IK animation snapshot for tentacle acquisition, wrapping, and the IK coil goal whenever the pose hook is available.
- Snapshot consumption checks the local-player, DrawObject, and skeleton identities and rejects samples older than 0.50 seconds. If a valid pre-IK sample is unavailable while the hook is active, the target is held as unavailable instead of falling back to a potentially IK-modified LivePose sample. The ordinary read-only LivePose path remains the fallback only when the visual IK hook is not installed/available and therefore cannot be writing the skeleton.
- Visual IK coil goals now use a 0.09-second exponential smoothing filter with a 5-yalm/second target-velocity cap, to reduce animation jitter without feeding IK output into the next wrap calculation.
- Added headless tests for the canonical four-target snapshot order, snapshot freshness rejection, per-update target-speed limiting, and convergence to a stationary goal. These tests cover the pure helper only; the unsafe render/Havok snapshot integration still needs a Windows build and in-game validation.
- No changes to tentacle geometry, movement restraint, visual lift, world anchoring, scene-depth rendering, collision, player root position, or physics.

## 0.3.0.132 — Havok pose read/write and slot-journal hardening

- Corrected the visual limb IK pose access pattern: synchronized model-space transforms are read directly from `hkaPose.ModelPose`; `AccessBoneModelSpace` is now reserved for actual writes, with the accessor used as a read fallback only while the pose is unsynchronized. This follows the read/write distinction SlappyGrabby documents in its own hand-pose code.
- The pose journal now stays bound to one Havok pose slot while active. If the character exposes a different slot, the old journal is discarded rather than restoring bone indices into another pose buffer.
- Previous owned transforms are restored before skipping an unsynchronized frame when the original pose slot is still available. Character/skeleton changes invalidate the journal.
- Added checks for the model-pose backing array and its length before any bone access. This is an audit hardening change; it does not increase pull strength or alter the IK target, coil selection, restraint, draw offset, tentacle mesh, or scene-depth path.

## 0.3.0.131 — Tentacle coil-directed visual limb pull

- Refined the optional post-animation two-bone IK so each held hand/foot is pulled toward the nearest point on the actual tentacle coil, rather than toward the tentacle's distant fixed world root.
- Added `TentacleVisualPullTargetSolver`, which searches only the wrap portion of the strand, projects onto strand segments for a stable contact point, and rejects stale/non-finite/far-away coils instead of falling back to the root.
- The exact wrap-start index is now carried from `TentacleGrabWrapSolver` into the pose target selector. If the wrap guide cannot be built, visual IK is skipped for that limb.
- Added headless cases for coil-point selection, excluding the approach strand, rejecting distant/stale strands, and ignoring invalid points.
- Movement, draw-offset suspension, world-space tentacle roots, depth composition, bone chains, and all collision/physics safety boundaries are unchanged.

# FPSBooster

## 0.3.0.130 — Visual limb pull for Tentacle Grab

- Added `TentacleVisualLimbPose`, an optional local-player post-animation render hook that pulls held forearms and shins toward their assigned tentacle roots using bounded two-bone IK in the P0 Havok model-space pose.
- Arm chains use `j_ude_a` → `j_ude_b` → `j_te`; leg chains prefer `j_asi_a` → `j_asi_c` → `j_asi_d`, using `j_asi_b` only as a compatibility fallback when the confirmed calf chain is unavailable or not hierarchical.
- The initial solver used the fixed world-space tentacle root as its pull goal; version 0.3.0.131 changes that to the actual coil contact point. It preserves the current elbow/knee bend plane, caps joint rotation and total pull distance, eases in/out, and journals base/result transforms so unchanged/frozen poses are not incrementally rotated every render frame.
- The pose layer changes only the local rendered skeleton. It does not write `GameObject.Position`, movement, hitbox, collision, velocity, or physics. It is optional, and other plugins editing the same Havok pose can conflict.
- Based on the technique visible in SlappyGrabby's `Hands.cs`/`Plugin.cs`, but implemented independently. Native render signatures and Havok layouts are game-version-sensitive and remain unverified in-game.

## 0.3.0.129 — Fix Tentacle Grab player-character namespace

- Added the missing `Dalamud.Game.ClientState.Objects.SubKinds` import used by the all-four visual-lift methods. This resolves `CS0246` for `IPlayerCharacter` without changing restraint, movement-hook, or draw-offset behavior.

Dalamud plugin for FFXIV. The production feature is housing-furniture visibility culling. The remaining tabs are opt-in tools for investigating native rendering, collision, textures, VFX, and GPU effects; treat them as research tools unless noted below.

## 0.3.0.128 — All-four restraint and render-only suspension

- When all four distinct forearm/shin targets are held, the test enables a local movement-input filter by default. The ground path zeros normal directional/turn axes only when both ordinary-input gates pass; the flight path zeros its directional/vertical/turn axes. The checkbox can disable this behavior.
- This is deliberately not a server-side or absolute position freeze: knockbacks, server corrections, scripted/additive movement, teleports, and separate action inputs are not blocked. Stop the test to release the input filter.
- When all four targets are held and the movement hooks are active (when that option is enabled), the visible character eases upward by the adjustable visual-lift amount. It uses `GameObject.SetDrawOffset`, snapshots the existing offset, and restores that exact offset on release, stop, player change where possible, or plugin unload. It never writes `GameObject.Position`, calls `SetPosition`, or changes hitbox/collision/velocity/physics.
- The walk override remains active during partial restraint, then restores the prior walking state once all four limbs are held. This avoids forcing a walking state during the full restraint/lift.
- Movement hook resolution relies on Dalamud `ISigScanner.ScanText` call-target resolution instead of decoding an E8 displacement a second time. Hook creation is deferred until all-four restraint is enabled; failure leaves movement input untouched and prevents the lift while movement restraint is selected.
- The rendered lift, input hook signatures, character attachments, and local movement behavior still require in-game validation.

## 0.3.0.126 — Forearm/shin wrap and LivePose pair correction

- Shin discovery now uses the character-confirmed foot-to-calf pair (`j_asi_d_l/r` → `j_asi_c_l/r`), replacing the previous `j_asi_b` → `j_asi_c` guess that was detected but did not resolve on this character.
- Forearm wrapping now uses a root-facing helical approach with a centerline orbit derived from estimated limb surface radius plus tentacle tube radius. The coil leaves the elbow/wrist joints mostly clear.
- Grab strands use 24 centerline nodes and per-link rest lengths. This prevents the long approach from imposing the same link length on the short wrap section, which previously stretched the coil open.
- Bend resistance is lowered while holding, and the mesh keeps a more consistent tube thickness around the coil rather than tapering it nearly to a hairline.
- The default tube radius is reduced to 0.065 yalms. Forearm surface radius defaults to 0.040 yalms; shins use an 18% larger estimate. Both remain adjustable in Tentacle Grab.
- Target diagnostics now report segment length and the LivePose failure reason when a pair is detected by name but cannot be sampled.
- Headless tests cover the new `j_asi_d` → `j_asi_c` mapping, root-facing wrap geometry, orbit radius, and custom per-link solver constraints.

## Build

Requires the .NET 10 SDK (10.0.101 or newer) and Dalamud development files. Set `DALAMUD_HOME` to the Dalamud development directory, then run:

```powershell
dotnet restore
dotnet build -c Release
```

In game: `/fpsbooster` opens the window; `/fpsbooster on` and `/fpsbooster off` toggle housing culling; `/fpsbooster test` opens the Housing test controls.

## Headless tentacle tests

Requires the .NET 10 SDK (10.0.101 or newer), matching the main plugin target. The test project targets plain `net10.0` (not `net10.0-windows`) because it uses stubs and pure math helpers only. It has no third-party package references and does not require Dalamud. Run from the FPSBooster project folder:

```powershell
dotnet run --project Tests\NativeTentacle\NativeTentacle.Tests.csproj -c Release -- posefeedback
```

Run all headless groups with:

```powershell
dotnet run --project Tests\NativeTentacle\NativeTentacle.Tests.csproj -c Release -- all
```

The project-local `nuget.config` intentionally clears external package sources; all framework reference packs should come from the installed .NET 10 SDK. If restore still requests a different framework version, inspect inherited `Directory.Build.props`/`Directory.Build.targets` outside this project for global framework-reference settings.

## Features

- **Performance** — framework-update interval and FPSBooster culling-cost measurements. It is not a GPU or presentation-latency profiler.
- **Housing** — camera-aware furniture visibility culling with distance/height limits and safety exclusions. Temporary hide-all controls act only while held.
- **Housing Grass** — experimental GPU grass placement in outdoor housing wards. It samples BGCollision around the player, flood-fills the connected surface matching the player-foot material, fits a bounded square containing that seed, and conforms grass roots to the sampled ground-height grid. Scan diagnostics include material counts, collider types, mesh resource paths, and layout-object IDs. Collision-material behavior still needs in-game validation.
- **Native Textures** — SqPack `.tex` inspection, selective mip reads, plugin-owned progressive-upload preview, and opt-in native lifecycle diagnostics. The preview does not replace or progressively upload FFXIV-owned textures.
- **VFX** — native AVFX inspection/spawning, searchable game-asset catalogue, and experimental native Camera-binder support. Camera-binder injection can create temporary Penumbra replacements; see `RESEARCH_BUILD.md` before testing or cleaning them up.
- **Native Models** — experimental native BattleCharacter model clone with a temporary Penumbra model/material/skeleton replacement and a 16-bone Havok deformation test. This is a one-object research harness, not a production renderer; see `DLL_REFERENCE_NOTES.md` before testing.
- **Liquid Lab** — one tab containing the 2D surface solver, BGCollision-grounded patch, 3D particle fluid, and Character Drips. Character Drips supports free Water beads, cohesive Drool/Slime strands, custom bone anchors, and persistent ground pools.
- **Collision Lab** — BGCollision ray/sweep sampling and ground-frame visualization.
- **RD Research** — isolated rendering and attachment-anchor experiments for RealDebuffs.
- **Tentacle Grab** — experimental four-strand procedural 3D mesh test. Fixed world-space roots drive green tubes with two raised sucker rows and dorsal ribbing; the mesh is drawn on the GPU with `Control.ViewProjection` read at draw time, depth-tested against FFXIV scene depth, lit from the game's sun/moon, ambient colour and surroundings, and given soft ground and contact shadows. It automatically discovers left/right forearms and shins, assigns nearby strands to distinct targets, wraps each segment with a skin-aware coil on the limb's tapered cross-section, and forces local walking while a tentacle holds and movement is not yet stopped. An experimental post-animation pose layer runs an 18-segment ragdoll that pins each held wrist or ankle to its tentacle, tugging, lifting, hanging or pinning the character. Once enough limbs are gripped (configurable) it filters normal ground input (subject to ordinary-input gates) and flight controller axes. It does not freeze server/forced movement or change player world position, hitbox, collision, velocity, or physics. The pose layer writes only the local rendered skeleton and can conflict with other bone-editing plugins; see `MANIFEST.md` and `RESEARCH_BUILD.md` for limitations.

## Safety and scope

Native structures, signatures, hooks, and resource layouts are game-version-sensitive. Enable native capture only for a specific test and stop it when finished. Texture lifecycle hooks are observational and call the original functions. GPU texture/fluid previews use plugin-owned D3D11 resources; they are not evidence that FFXIV's own resources can be modified safely.

See **[RESEARCH_BUILD.md](RESEARCH_BUILD.md)** for the concise developer handoff: source map, verified implementation patterns, retired approaches, and current unfinished work. Historical release-by-release test logs were intentionally removed; Git/source history is the place for that detail.
