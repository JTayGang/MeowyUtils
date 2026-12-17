> **0.3.0.144:** the legacy per-limb IK mentioned in the sections below no longer exists; only the suspension path (the suspension section of `Tentacle/TentacleVisualLimbPose.cs`) remains. Sections on the pre-IK baseline snapshot, `TentacleLimbIkMath` and the adaptive pull are history.

## 0.3.0.138 whole-body suspension

- Hook structure unchanged: `OnRender` → restore last frame's journaled writes → read body pose → `ApplyVisualPose`. The suspension path is the suspension section of `Tentacle/TentacleVisualLimbPose.cs` (`ApplySuspension`), entered right after `GetRenderDeltaTime()`.
- It reads every model-space bone (`ReadBoneModelSpace`), edits a pure copy, and writes only dirty bones with the existing `AccessBone` + `_frameStarts`/`_lastWrites` journal. Validation (finite check) happens before the first write.
- Body translation (lifting) is carried by the pelvis/root subtree in model space, not `SetDrawOffset`. Watch culling/shadow bounds at ~2 yalms of lift.
- Rig bones: `j_kosi, j_sebo_a/b/c, j_kubi, j_kao, j_ude_a/b_*, j_te_*, j_asi_a..e_*` (layout auto-selected); optional `n_hara`, `j_sako_*`. [Measured] `j_sebo_a` is not below `j_kosi`; the whole-body root is the lowest common ancestor (n_hara).

# FPSBooster 0.3.0.134 — Test project target framework

No native DLL/API changes in this version. The headless test project now targets `net10.0`; this is a test harness restore fix only.

---

# Grabby & Slappy 0.1.375 — DLL research notes

## Why this document exists

This records the native-model and model-skinning techniques recovered from the user-provided
`GrabbySlappy.dll` version **0.1.375** and its matching PDB. It is intended to make a future
review of that DLL unnecessary unless Grabby & Slappy changes its implementation.

The inspected archive contained `GrabbySlappy.dll` (4,734,952 bytes), its matching
`GrabbySlappy.pdb` (184,748 bytes), `GrabbySlappy.json`, dependency metadata, and NAudio DLLs.
The manifest reports assembly version `0.1.375`, Dalamud API level 15, and author `CandyApple`.
For exact artifact identification, the SHA-256 hashes are:

- `GrabbySlappy.dll`: `2491ec362ef9f6d8ec9729805c411e68bd4593c9f042b6f6a19fb6e3dc4337b8`
- `GrabbySlappy.pdb`: `3711511481ae8bd8fae6a77e326fc82e6dddb72a2a6c22c7759ac9435080449a`
- Uploaded `latest.zip`: `704277cb43a69a723b9a6c51d37604a859f9843d2ce77a330b2a2d3fa7903479`
The inspection used assembly metadata, PDB symbols, method signatures, embedded-resource names,
and decoded IL. **The original C# source was not recovered.** Method names and the control flow
below are reconstructed from the compiled assembly; comments describing intent are our
interpretation unless specifically described as an observed operation. The DLL/PDB are the
reference artifacts; this document records the findings so those artifacts need not be repeatedly
reopened for the same investigation.

## Executive summary

The DLL contains two distinct systems that should not be conflated:

1. **Character-surface interaction/picking.** It reads model vertex data, CPU-skins selected
   vertices using the current Havok pose, projects points to screen space with Dalamud's
   `GameGui.WorldToScreen`, then draws ImGui interaction markers. This is not a complete custom
   3D mesh renderer.
2. **Native skeletal leash rendering.** It creates a local native `BattleCharacter`, assigns a
   custom monster model through a Penumbra temporary collection, and writes transforms for
   sixteen named Havok bones. FFXIV's normal model renderer performs mesh skinning and rendering.

FPSBooster's **Native Models** tab prototypes the second system. It deliberately uses a simple
wave-and-sag curve first; it does not yet port Grabby & Slappy's complete rope simulation.

### Recovered symbol map

| DLL symbol | Reconstructed responsibility |
|---|---|
| `Plugin.MakeLeashActor` | Allocate and initialize a non-networked `BattleCharacter` clone |
| `Plugin.SetLeashLook` | Select ModelChara row 8146 and clear copied appearance/equipment data |
| `Plugin.PrepareLeashFiles` | Create the base leash temporary collection/mod and file mappings |
| `Plugin.PrepareLeashSkin` | Prepare skin-specific resource mappings / collections |
| `Plugin.UpdateLeashActors` | Stage creation, collection assignment, look reapplication, retry, actor updates |
| `Plugin.PoseLeash` | Resolve 16 named bones, simulate the rope path, write bone transforms |
| `Plugin.MinionPose` | Obtain the native character base/skeleton pose used for the leash actor |
| `Plugin.LeashBone` / `Plugin.HasLeashBones` | Resolve and validate the named leash bones |
| `Plugin.RemoveLeashActor` | Delete the native character clone |
| `Plugin.LoadSkin` / `Plugin.SkinNow` | Load mesh skinning data and update selected vertices from the live pose |
| `Plugin.SkinBoneNow` / `Plugin.SkinPointNow` | Cache per-frame bone deltas and apply weighted vertex skinning |
| `Plugin.MeshPick` / `Plugin.NearestSkin` / `Plugin.DrawSkin` | Select nearby deformed surface points and display ImGui markers |
| `MdlReader.Read` | Parse the subset of MDL metadata/vertex formats used by surface picking |

The rope state stores a cached skeleton pointer, a 16-entry bone-index array, a leash type, and a
started/initialized state. The exact private field layout is not reproduced as a contract; the
native model/skeleton data and game ABI are version-sensitive.

---

## A. Native skeletal model / leash pipeline

### A1. Native actor creation

Observed method: `Plugin.MakeLeashActor`.

1. Obtain `ClientObjectManager.Instance()`.
2. Call `CreateBattleCharacter(0xFFFFFFFF, 0)` to request an available BattleCharacter slot.
3. Convert the returned index to `ushort` and call `GetObjectByIndex`.
4. Obtain the local player's native `Character*`.
5. Call `clone->CharacterSetup.CopyFromCharacter(player, 65536)`. In current
   FFXIVClientStructs, `65536` is `CharacterSetupContainer.CopyFlags.Position`; it copies position
   (including rotation), not the player's full appearance.
6. Apply the leash `ModelChara` look.
7. Request removal of the Penumbra cutscene-parent relationship by calling its IPC with the
   clone's `ObjectIndex` and parent index `-1`.
   The DLL tries `Penumbra.SetCutsceneParentIndex.V5` first, then the unversioned
   `Penumbra.SetCutsceneParentIndex` key. The IPC is obtained through Dalamud's generic
   `GetIpcSubscriber<int, int, int>(name)` and invoked as a function.
8. Set the clone's position to the source player's position and retain the clone/index for later
   updates.

The copied actor is a native local render object, not a remote/network-spawned character.

### A2. ModelChara selection and clean look

Observed methods: `PrepareLeashFiles`, `SetLeashLook`.

The model row is found by enumerating `ModelChara` and matching all four fields:

- `Type == 3`
- `Model == 8146`
- `Base == 1`
- `Variant == 1`

The matching `RowId` is assigned (checked to `int`, matching the current `ModelContainer.ModelCharaId` field type) to `ModelContainer.ModelCharaId`; `ModelContainer.ModelSkeletonId` is set to zero.

Before loading the monster model, the plugin clears copied player appearance data:

- `DrawData.CustomizeData` is initialized to its default value.
- Ten equipment entries are reset to default `EquipmentModelId` values.
- Two weapon entries (main-hand and off-hand) have only their `ModelId` reset to default `WeaponModelId` values. The current `DrawDataContainer.WeaponData` span exposes three slots, so FPSBooster intentionally clears only the same first two slots as the DLL.

FPSBooster follows this clearing behavior and additionally keeps the clone's drawing disabled during
collection setup, to avoid exposing a partially constructed model.

### A3. Penumbra file/collection setup

Observed methods: `PrepareLeashFiles`, `PrepareLeashSkin`, `UpdateLeashActors`.

The relevant call chain is `UpdateLeashActors` → (when needed) `PrepareLeashFiles` →
`MakeLeashActor` / `SetLeashLook`; subsequent update passes assign the temporary collection,
reapply the look, and maintain the actor. `PrepareLeashSkin` is a separate skin-variant path; it
should not be assumed to share every file mapping with the base fixture below.

The reference uses Penumbra's temporary APIs, not a permanent installed mod:

- `CreateTemporaryCollection.V6`
- `AddTemporaryMod.V5`
- `AssignTemporaryCollection.V5`
- `RemoveTemporaryMod.V5`
- `DeleteTemporaryCollection.V5` (the API wrapper exposed by the dependency)
- `RedrawObject.V5` for a later, explicit retry

The embedded loose files are extracted beneath the plugin config directory. A temporary mod maps
the original game paths to those files. The temporary collection is then assigned to the newly
created actor using its object index and `forceAssignment: true`.

The reference separates collection assignment and model setup across framework updates. The
update sequence is effectively:

1. Assign the temporary collection to the clone.
2. Reapply the desired `ModelChara` row and clean appearance data.
3. Enable drawing.
4. Verify that the game retained the requested `ModelCharaId` and that the expected leash bones
   appear. The model look is retried a bounded number of times if game setup overwrites it.
5. If the model still does not expose its expected skeleton, request a Penumbra redraw once.

The reference also supports skin-specific temporary collections/mods. The six resources listed
below are the base test skin embedded in this DLL; they do not establish that every optional skin
or effect variant uses the same files.

### A4. Embedded model assets and game paths

The DLL contains these six relevant resources for the base leash model:

| Local filename | Original game resource path | Size | SHA-256 (uppercase hex) |
|---|---|---:|---|
| `m8146b0001.mdl` | `chara/monster/m8146/obj/body/b0001/model/m8146b0001.mdl` | 414,340 | `B03FC859DF944181F129F0E2C70C66EF69FFB0529CC0FFE3F146EBF741414364` |
| `mt_m8146b0001_a.mtrl` | `chara/monster/m8146/obj/body/b0001/material/v0001/mt_m8146b0001_a.mtrl` | 2,528 | `2BCE49E3AC95F30B044D7FB66293AB01F124D73912546EF03EFEDE4D11E1D079` |
| `skl_m8146b0001.sklb` | `chara/monster/m8146/skeleton/s0001/skl_m8146b0001.sklb` | 4,753 | `CE181238D0EB9C1E4F76CA0FA4FA807CB037C7474BFF0F22260BBAAEC89C4C80` |
| `v01_m8146b0001_id.tex` | `chara/monster/m8146/obj/body/b0001/texture/v01_m8146b0001_id.tex` | 4,176 | `FD5068470152225CCF93D42B0FE7EE934F12F2B801B97C552D7EF550ED00BD4D` |
| `v01_m8146b0001_m.tex` | `chara/monster/m8146/obj/body/b0001/texture/v01_m8146b0001_m.tex` | 5,540 | `85BE509BE1DF454FE4E3541C0831B51C312013C06E396DAF913061D12FE97773` |
| `v01_m8146b0001_n.tex` | `chara/monster/m8146/obj/body/b0001/texture/v01_m8146b0001_n.tex` | 5,540 | `DD61AE0FE26E3238E05D1EF7F1768E64EEE08EE0843E65D84C7D984F9E55C6A9` |

The DLL's model contains a 16-bone leash chain named `j_leash_00` through `j_leash_15`.

### A5. Skeleton discovery and writing

Observed methods: `MinionPose`, `LeashBone`, `HasLeashBones`, `PoseLeash`.

The reference obtains the clone's `CharacterBase` from its `DrawObject`, accesses its `Skeleton`,
then finds the named leash bones in a Havok skeleton pose. The recovered `MinionPose` helper reads
`PartialSkeletons[0]` and requests pose slot `0`, with a sanity check that the pose skeleton has at
most 512 bones. `PoseLeash` calls `MinionPose` for each leash update, caches the outer Skeleton
pointer and bone indices, and re-resolves when the Skeleton pointer changes. Bone transforms are
retrieved and written through `hkaPose.AccessBoneModelSpace(index, PropagateOrNot.DontPropagate)`.
FPSBooster searches a wider set of up to 32 partial skeletons and slots 0–3, but reacquires the
selected Havok pose every framework tick and verifies its skeleton pointer before writing; it does
not rely on a cached pose pointer remaining valid for the lifetime of the outer Skeleton.

For each leash bone, the code updates model-space translation, rotation, and scale. This changes
only the test clone's pose. The source player character's Havok data is not modified.

FPSBooster's first pass is intentionally defensive and a little broader than the reference:

- It searches up to 32 partial skeletons.
- It checks pose slots 0–3 on each partial.
- It accepts a pose only when all sixteen `j_leash_XX` bones are present in that same pose.
- It captures the initial model-space transforms as a rest pose.
- It writes the curve back using `DontPropagate`, and re-scans when the native skeleton pointer
  changes.

The test deformation is a deterministic 16-point curve: linear interpolation between the first
and last rest-pose points, sinusoidal lateral displacement, parabolic sag, tangent-derived segment
rotation, and adjustable thickness. It exists to validate the asset/model/skeleton lifecycle and
transform convention before porting the source plugin's physics.

### A6. Rope simulation behavior in the reference

Observed method: `PoseLeash` and its helpers.

The reference allocates sixteen `Vector3` points and corresponding orientation/basis information
for the leash. Its rope state is updated over framework frames and uses a Verlet-style simulation
with a bounded timestep, pinned/controlled end points, constraint passes, gravity/sag, and
collision-related point correction. It applies smoothing/bending behavior and then converts the
resulting rope path into each of the sixteen model-space bone transforms.

The method is not a single generic chain routine: the code contains topology/type branches such as
`plug`, `cockring`, `nipple`, `cuffs`, `retract`, `chain_taut`, and `chain_soft`. Endpoint placement
and rope topology vary with the leash configuration. Therefore, FPSBooster does not claim to
reproduce the complete physical behavior yet; the initial test isolates native rendering and bone
writing.

### A7. Native object and temporary-resource cleanup

The reference removes the native clone through `ClientObjectManager.DeleteObjectByIndex` and keeps
track of cloned indices. Its file/collection setup includes error handling and fallback behavior if
Penumbra is unavailable. FPSBooster instead requires the temporary Penumbra collection to be
successfully created, populated, and assigned before it enables drawing. When the test is removed
or FPSBooster unloads, FPSBooster:

1. Deletes the native test object.
2. Removes the temporary mod from the exact collection it was added to.
3. Deletes the temporary collection.
4. Leaves extracted fixture files under the FPSBooster plugin config directory for reuse; they are
   not game-directory files and are not installed as a permanent Penumbra mod.

The recovered reference can request a Penumbra redraw after its model/skeleton retry path. FPSBooster
intentionally does **not** expose that operation. A Penumbra issue documents crashes when redraw is
requested while a character is in the render path; `IsReadyToDraw()` is not a proof that an object is
outside an active draw. See [xivdev/Penumbra issue #610](https://github.com/xivdev/Penumbra/issues/610).
If the model does not produce its expected skeleton, collect diagnostics and remove/recreate the
native test actor instead of forcing a redraw.

---

## B. MDL reader and character-surface interaction system

Relevant recovered methods/types include `MdlReader.Read`, `VertexAt`, `ReadPosition`,
`ReadNormal`, `ReadBytes`, `ReadString`, `LoadSkin`, `SkinNow`, `SkinBoneNow`, `SkinPointNow`,
`MeshPick`, `NearestSkin`, `SkinCovers`, `DrawSkin`, and the data types `MeshData`, `SkinCloud`,
and `SkinVertex`.

This is separate from the leash model renderer. It is a CPU-side geometry/interaction pipeline,
not a second native mesh renderer.

### B1. MDL parsing shape

The reader operates over a byte array with `BinaryReader`-style primitives and tracks the MDL
version. `MdlReader.Read` reads the model header, stream/mesh metadata, bone-name string tables,
mesh material names, per-mesh bone maps, and vertex data into a list of `MeshData` objects.
The per-vertex element accessor computes a byte offset as:

`streamBase[stream] + vertexIndex * streamStride[stream] + element.Offset`

It rejects unsupported stream indices rather than attempting to read arbitrary data. The inspected
`ReadPosition` implementation supports float3 position elements (format values 2/3) and half3
position elements (format values 13/14). `ReadNormal` supports float3 and half3 values plus a
three-byte signed-normalized representation (each byte is mapped from [0,255] to approximately
[-1,1]) and normalizes the result. Bounds checks return a zero/default vector rather than reading
past the supplied vertex buffer. This was a purpose-built reader for the formats the plugin needed;
it should not be treated as a complete validator/serializer for every MDL generation or vertex
format.

Each `MeshData` contains at least its material string, a mesh-local bone map, and a vertex list.
Each `SkinVertex` stores its rest position, rest normal, influence-bone indices, corresponding
weights, and a `Kind` discriminator used by interaction filters. The reader also stores a model-wide
bone-name list (`AllBones`) so mesh-local bone indices can be associated with named skeleton bones.

### B2. CPU skinning and per-frame cache

`SkinNow` resolves the body/character to operate on, obtains the current transforms for the bone
names required by a `SkinCloud`, and skins the selected vertices. `SkinBoneNow` caches each bone's
result for the current render-frame stamp in `SkinCloud.FrameStamp`, `FrameMats`, and `FrameOk`;
this avoids rebuilding the same transform for every vertex influenced by that bone. It retains
rest-pose information in `RestUndo` and uses current/rest transforms to derive the bone delta.

For each `SkinVertex`, `SkinPointNow` iterates its influence list, obtains the transform for each
bone, transforms the rest position and rest normal, multiplies each contribution by its vertex
weight, accumulates the total weight, and normalizes the final position/normal when the weight sum
is greater than 0.01. It returns failure if the weight sum is too small. This is conventional
linear-blend skinning behavior with the per-bone current/rest transform work cached per frame.

The implementation also tracks which bone transforms could be resolved and filters vertices by
optional `Kind` values / a caller-supplied predicate. `MeshPick` and `NearestSkin` consume the
skinned points to identify nearby surface locations for interaction. The interaction result is
therefore based on the current deformed surface, not only on a fixed bone sphere.

### B3. Screen-space drawing

`DrawSkin` projects selected skinned surface points through Dalamud's `GameGui.WorldToScreen`
and draws interaction circles/highlights into a transparent ImGui draw list. It applies screen
visibility/retention rules and updates the drawing set from the picked/nearby vertices. It does not
submit the full source mesh, create a GPU vertex buffer for the character, or render a shaded 3D
surface. The separate leash model path is the only recovered implementation here that asks FFXIV's
native model renderer to render a custom skinned mesh.

This surface reader/CPU-skinning path is a useful reference for RealDebuffs character-surface
anchors, nearest-surface picking, and avoiding coarse bone-only hit zones. It is **not** a
replacement for FPSBooster's depth-aware D3D11 renderers, procedural GPU geometry, or a general
model renderer. Before reusing it, implement a versioned MDL parser with strict bounds checks and
cache the per-frame bone transforms so CPU work is shared across all queried vertices.

---

## C. What FPSBooster implements in this research build

`NativeSkeletalModelProbe.cs` adds a new **Native Models** tab. It provides a single-object,
user-triggered proof of concept:

- Extracts the six embedded base-skin fixture files into the plugin config directory. It validates both expected length and SHA-256, replacing any stale or altered cached file before use.
- Creates one non-targetable native BattleCharacter clone from the local player position.
- Uses the `ModelChara` row match and the appearance cleanup described above.
- Uses a per-test Penumbra temporary collection/mod and staged collection assignment/model setup.
- Requests removal of the clone's Penumbra cutscene-parent link using the versioned IPC and legacy fallback; the result is logged so the clone position can be checked in-game.
- Resolves the sixteen leash bones and captures their rest transforms.
- Animates the model with wave/sag/thickness controls.
- Provides a copyable diagnostic report with object index, collection, stage, model row, skeleton
  pointer, partial/pose slot, bone indices, and asset paths.
- Supports explicit removal and cleanup. Plugin unload queues one framework-thread cleanup that
  deletes the native object before removing the temporary mod and collection.
- Deliberately does not call Penumbra `RedrawObject`; a current Penumbra issue documents a possible
  crash if redraw races the active render path.

This is a research prototype, not a production abstraction yet. It does not include the source
plugin's full rope physics, multiple simultaneous ropes, alternate skin variants, automatic actor
re-creation, or a production-grade compatibility layer for native API changes.

## D. Test sequence

1. Ensure Penumbra is enabled and loaded.
2. Build FPSBooster and load the local development plugin.
3. Open **Native Models**.
4. Click **Prepare assets + spawn native model**.
5. Wait for the status to report that all sixteen leash bones have resolved.
6. Verify the custom model appears in front of the local character and that its curve animates.
7. Change wave amplitude, sag, speed, and thickness. Disable **Animate curve** to inspect the rest
   and static deformation.
8. Copy diagnostics if model loading, skeleton discovery, or deformation fails.
9. Use **Remove native model** before leaving the test tab or experimenting with other character
   model mods. Plugin unload queues the same cleanup on the framework thread. If the model has not
   produced a skeleton, copy diagnostics and recreate the test actor; do not force a Penumbra redraw.

### Initial test surfaces to inspect

- Model never appears: inspect temporary collection creation/add/assignment statuses.
- Player appearance leaks onto clone: inspect the `CustomizeData`, equipment, and weapon clearing.
- Clone follows another object: inspect cutscene-parent IPC result.
- Wrong model appears: inspect `ModelChara` row and stage retries.
- Model appears but no leash bones: inspect skeleton pointer, partial count, pose slot, and asset mapping;
  collect diagnostics, remove/recreate the actor, and do not force a Penumbra redraw from this probe.
- Model appears but deformation is distorted: inspect the model-space rest positions, bone indices,
  rotation direction, and whether scale is being applied on the correct local axes.

## E. Safety, compatibility, and asset rights

- FFXIVClientStructs mirrors reverse-engineered native structures. Native pointers, object indices,
  Havok pose memory, and function signatures can change between game patches. This code is unsafe
  and must be revalidated after client/Dalamud updates.
- The test object is created locally and is not sent to the server, but it is still a native game
  render object. Do not create a large number of clones or run the test in performance-sensitive
  content.
- Penumbra is required for this prototype. If its IPC setup fails, FPSBooster does not enable the
  actor or permanently modify any installed mod.
- FPSBooster does not request redraws. A recent Penumbra crash report describes a render-path race
  around `RedrawObject`; `IsReadyToDraw()` is not a documented safe-to-redraw test. Always remove
  the test object cleanly. Reference: https://github.com/xivdev/Penumbra/issues/610.
- The six embedded binary assets were extracted from the user-provided DLL for this user's local
  research build. The DLL did not provide a separate license grant for them, and permission to
  redistribute those assets has not been established. Do not publish/repackage the assets without
  the relevant rights holder's permission. The FPSBooster C# implementation is an independent
  research implementation; it does not copy Grabby & Slappy's C# source.


## F. SlappyGrabby visual limb-pose reference used by Tentacle Grab

The separate SlappyGrabby repository's `source/Plugin.cs` documents a render-call hook that runs after animation has posed characters. `source/Hands.cs` reads the live shoulder/elbow/hand chain, resets its affected subtree from the pre-edit pose for the current frame, solves the desired elbow location while preserving the existing bend plane, and rotates the upper-arm and forearm subtrees in model space. The current Tentacle Grab visual-pull experiment adapts that general technique independently; it does not port SlappyGrabby's full hand/grip/skin-contact implementation.

For forearms, the research implementation uses `j_ude_a_<l/r>` → `j_ude_b_<l/r>` → `j_te_<l/r>`, matching the chain visible in SlappyGrabby's arm solver. For shins it prefers `j_asi_a_<l/r>` → `j_asi_c_<l/r>` → `j_asi_d_<l/r>` because the current user's live skeleton report identifies `j_asi_c` as the calf and `j_asi_d` as the foot; `j_asi_b` is only a fallback if it forms a valid parent chain. The `TentacleVisualPullTargetSolver` chooses the nearest point on the active coil section of the strand, excluding the long approach section, so `TentacleVisualLimbPose` nudges the hand/foot toward the wrap rather than toward the fixed root. If no valid nearby coil point exists, the pose layer skips that limb rather than using a root fallback. It writes only the local P0 Havok model-space pose and does not change the GameObject root or collision/physics state.

This is still a joint-driven visual pull, not a skin solver. It does not compute skin surface points, solve tentacle/body contact, deform vertices directly, or constrain the player's authoritative movement. The render signature and Havok layouts are version-sensitive; test with different animations, skeleton mods, and bone-editing plugins. Sources: https://github.com/CandyAppleUwU/SlappyGrabby/blob/main/source/Plugin.cs and https://github.com/CandyAppleUwU/SlappyGrabby/blob/main/source/Hands.cs.

## 0.3.0.132 — Havok pose access discipline

- `hkaPose` exposes `ModelPose` as `hkArray<hkQsTransformf>` and `ModelInSync` as a separate flag. When synchronized, `TentacleVisualLimbPose` reads `ModelPose.Data[index]` directly so diagnostics, snapshots, and IK input sampling do not call the mutation accessor.
- Actual edits and restoration writes use `AccessBoneModelSpace(index, DontPropagate)`. When the pose is not synchronized, the read helper uses the accessor only as a fallback, matching the strategy in SlappyGrabby's `Hands.cs` (`Read` checks `ModelInSync`/`PeekModel` first, then accesses the bone).
- The journal is tied to the specific selected pose slot and discarded if that slot changes. This prevents restoring a previous buffer's indices into a different Havok pose.
- References: FFXIVClientStructs `hkaPose.cs` declares `ModelPose`, `BoneFlags`, `ModelInSync`, `AccessBoneModelSpace`; its `hkArray<T>` exposes `Data` and `Length`. SlappyGrabby's `Hands.cs` notes that its access call is for changing a bone and marks it changed, so read-only inspection uses its peek path while synchronized.



## G. Tentacle Grab pre-IK pose snapshot (0.3.0.133)

The visual limb-pull feedback loop came from sampling a limb after the previous render callback had applied IK. The framework then rebuilt the tentacle wrap around that modified limb and sent the new coil contact point back as the next IK goal. This made the arm/leg and coil chase each other.

The fix uses the same post-animation render hook as the IK writer, but establishes a one-way data flow: restore last frame's still-owned transforms -> verify synchronized P0 `ModelPose` -> read forearm/shin endpoints -> transform them to world space -> publish an immutable snapshot -> read current requests -> apply current-frame IK. The framework uses only this snapshot while the hook is available. A missing/stale snapshot or a player/DrawObject/skeleton mismatch returns an unavailable target instead of sampling a possibly modified LivePose.

The snapshot pairs mirror automatic target discovery: `n_hhiji_<l/r>` to `n_hte_<l/r>` for forearms, with `j_ude_b_<l/r>` to wrist as the existing fallback; `j_asi_d_<l/r>` to `j_asi_c_<l/r>` for shins. Target points are smoothed with a 0.09-second exponential filter and a 5-yalm/second cap. The pure helper tests validate slot mapping, age checks, speed limiting, and convergence, but they do not validate native pose memory or hook timing.


## 0.3.0.135 — Adaptive visual pull tuning

- `TentaclePoseFeedbackMath.TryComputePullGoal` is a pure helper: it accepts the current hand/foot world position, coil world point, configured maximum pull, and pose-easing weight. It advances by `min(maximumPull, gap * 0.82) * weight`; it rejects non-finite values, near-zero gaps, and zero weight.
- The pose hook consumes that goal and converts it through the same DrawObject root transform before invoking the existing two-bone IK. The maximum per-joint swing is 72°; segment lengths and reachable-range clamping are retained.
- Target status now reports requested versus achieved endpoint displacement in yalms. If achieved remains low while requested is high, inspect chain indices, hierarchy, and transform write visibility before increasing limits further.
- This version does not alter the render signature, Havok layout assumptions, read/write accessor split, pre-IK snapshot sequencing, or pose-journal ownership rules.


## 0.3.0.137 limb IK corrections

The prior 0.3.0.136 joint limits were not conservative enough for a restrained pose: the elbow minimum of 44° permitted up to 136° of flexion, and the knee minimum of 52° permitted up to 128°. The new interior-angle limits are 78° for elbows and 100° for knees (maximums 168° and 172° respectively; 180° is straight). This does not model anatomical soft tissue, but reduces the extreme folding seen in the screenshot.

The previous independent upper/lower turn caps could also prevent the actual segment axes from reaching the positions produced by the law-of-cosines IK solve. The solver now applies the full `FromTo` rotations after clamping the endpoint to a safe, reachable interior joint angle. For the antiparallel case, the preferred axis is derived from the IK pole or upper-limb axis instead of a world-axis fallback.

The `j_sako` assist is raised from 10° to 22° for more obvious shoulder-girdle motion. This is a deliberate departure from SlappyGrabby's default `MaxShoulderTurn=10°`; the downward component remains attenuated with `ShoulderDrop=0.2`. Its `AlignElbow` approach is followed more closely: the rest-pose front of the upper bone is transformed into the current pose, then aligned around the upper segment axis with the solved forearm/calf direction. We removed the earlier arbitrary 55° cap because it could leave the joint plane partly misaligned. See SlappyGrabby `Hands.cs` lines 1317–1343 and 1967–1981: https://github.com/CandyAppleUwU/SlappyGrabby/blob/main/source/Hands.cs.

The bend pole now eases toward the current unmodified animation pole rather than selecting it immediately (24% per frame, after hemisphere correction). The target smoothing and pre-IK snapshot / transform-journal feedback isolation remain unchanged.

The achieved endpoint displacement diagnostic is now measured after `ModelToWorld`, so both the requested and achieved distances use world-space yalms. Pure helper tests are updated in `Tests/NativeTentacle/LimbIkMathTests.cs`, group `ik`.

## 0.3.0.136 limb IK notes

`TentacleVisualLimbPose` now mirrors the structural parts of SlappyGrabby's two-bone reach more closely: an optional `j_sako_<l/r>` clavicle assist (max 10°, downward reach scaled by 0.20), a two-bone reach solve, reference-pose-based hinge-front alignment, then the lower-bone direction correction. The source reference is `Hands.cs` lines around `AlignElbow` (1317–1344), `MaxShoulderTurn`/`ShoulderDrop` (1217–1222), and the arm solve (2036–2074): https://github.com/CandyAppleUwU/SlappyGrabby/blob/main/source/Hands.cs.

`hkaSkeleton.ReferencePose` is an `hkArray<hkQsTransformf>` and provides the local reference transforms. The helper composes ancestry transforms into model space to compute the upper segment's rest-front vector; it then transforms that vector into the current upper-bone frame and aligns it to the solved lower segment. FFXIVClientStructs API reference: https://ffxiv.wildwolf.dev/api/FFXIVClientStructs.Havok.Animation.Rig.hkaSkeleton.html.

Pure geometry and bend stability are extracted to `TentacleLimbIkMath.cs` and tested in `Tests/NativeTentacle/LimbIkMathTests.cs` (group `ik`). The render integration remains unsafe and requires the local Dalamud/.NET build and in-game validation.
