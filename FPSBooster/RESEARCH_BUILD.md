# FPSBooster 0.3.0.79: RD Research and W0 Liquid Lab, tester notes

Purpose: turn the open questions in the RealDebuffs plan (Part III, section III.5 and the gate table III.8) into data. Nothing here changes RealDebuffs.

**Build.** Target is net10 with your Dalamud dev setup. This 0.3.0.79 skeleton-anchor change has not been build-verified in this environment; run `dotnet build -c Release` first and send the first errors if any. It uses the current FFXIVClientStructs `CharacterBase.Skeleton`, `PartialSkeleton.GetHavokPose(0)`, and `hkaPose.AccessBoneModelSpace` APIs. A missing-member error may mean your ClientStructs/Dalamud SDK is older.

## 0.3.0.78 stability fix

The 0.3.0.77 depth-renderer crash was traced to two resource-lifetime issues:

- `TryRender` originally allocated the frame textures before `EnsurePipeline`. On the first frame (or after a D3D device change), `EnsurePipeline` detected the new device and released those just-created textures, leaving the subsequent `UpdateSubresource` calls with disposed/null targets. The order is now pipeline first, then frame targets.
- The current raster dimensions were also reused as the texture-allocation dimensions. Because those fields were overwritten before the allocation check, the renderer could reuse a texture whose actual size no longer matched its upload buffer. Allocated dimensions now have separate tracking, and upload buffers are checked against the requested dimensions before calling D3D11.


**Safety.** Read-only. Native reads are range-checked. Off by default: both hooks, the capture, the blur. The `E5b` button calls one native function once. Disable hooks before leaving the tab.

**How to report.** Open the **RD Research** tab, do the scenario, press **Copy report**, paste the text back. Screenshots help for E7, E14, E16. Sections that you collapse are left out of the report. For cost tests turn vsync off and keep the scene still.

| Do this | Section | Tell me |
| --- | --- | --- |
| Stand still outdoors 10 s; then set the game FPS cap to 30 and 60 | E3 | The "looks like" unit, and whether `FrametimeAverage` tracks the measured ms |
| Midday, dusk, night; indoors; across a weather change | E4 | Which sign of the shadow-camera axis gives y < 0 at midday; do rain and transition values move smoothly |
| Normal play; then a zone, duty or cutscene with a visible colour grade; GPose filters; press `E5b` once | E5/E5b | Is the matrix identity in normal play; does it change with the grade; the BuildMatrix output |
| In the **Grounded Fluid** tab enable scene-depth capture, come back, pan and zoom the camera continuously for 10+ s. Repeat in GPose, a cutscene, with DLSS/FSR on, with dynamic resolution | E1/E2 | The verdict lines (live matrix vs bind-time vs previous frame; heuristic depth vs `RenderTargetManager.DepthStencil`), thread ids |
| Page through the texture list (or tick "show all") | E7 | Which entries show the clean scene without HUD, normals, light, a character mask, the HUD; any that look wrong or crash. Screenshots |
| Run a DoT, a buff or any timed status for 10+ s | E13 | The smooth/held/step percentages |
| Log rows while standing, mounted, emoting/sitting, swimming; other races if you can | E10 | The logged rows |
| Enable blur, move the sliders and the camera; run "Measure blur cost" | E16 | Does it look right, any error text, the ms cost. Screenshot |
| Capture on with KeepTransparency checked; look at the magenta panel; try the cost test; try without KeepTransparency | E6/E14 | Are HUD pixels opaque and scene pixels magenta (alpha encodes the HUD); the cost; the capture size. Screenshot |
| Enable the `Draw2D` hook for ~10 s, then disable | E11 | The thread ids vs the UI draw thread, calls per frame |
| Enable the `ProcessHotDot` hook; take a DoT yourself, then put one on a target | E15 | The logged lines (status id, value, damage type, LOCAL PLAYER flag) |

**Not in this build:** E8 (draw-list texture), E9 (mixed textures, 100k vertices), E12 (decals). **Hooks note:** the hook objects are created once and only enabled/disabled, and disposed on plugin unload.

**What each answer decides** (plan §III.8): E1/E2 whether the depth hook can be removed (L0); E4/E5 the scene-matched lighting and grade (J3); E13 and E15 the lifecycle and tick-reactive effects (J1, J5); E16 and E6/E14 the blur, refraction and behind-the-HUD routes (K1, U1); E7 the character mask and light buffers (L5, K5); E10 the collider rule (W, L2).


## W0 Liquid Lab (0.3.0.76–0.3.0.79)

Purpose: see the plan's flagship slice before anything touches RealDebuffs: liquid from your character falls, lands on the real ground and forms pools that persist. Open the **W0 Liquid Lab** tab, tick **Overlay on**, leave Mode on Manual with Blood and the Chest anchor on.

In 0.3.0.79, anchors are resolved from the local player's live Havok skeleton pose rather than guessed from the player root. The Anchors section displays the actual matched bone names and `partial skeleton / bone` indices. The preferred matches are `j_kao` (head), `j_sebo_c` (upper spine/chest), `j_te_l` / `j_te_r` (hands), and `j_kosi` (waist/hem), with nearby standard alternatives used when the preferred bone is absent. The primary body partial is searched first; secondary partials are considered only when a candidate is absent from it. Press **Rescan character skeleton** after changing body/skeleton mods or if the map reports missing bones. Missing bones individually fall back to the old offset estimate. Marker drawing reuses the same pose snapshot used by the simulation update, so it does not re-propagate Havok pose data a second time in the render pass.

| Do this | Tell me |
| --- | --- |
| Stand still 20 s, then press **Burst of 20** | Check the live bone map (Head/Chest/Left hand/Right hand/Hem); do the markers sit on those body parts, including during an emote? Do drops appear to originate from the markers? Do drops land on the visible floor? Does a pool form, spread, thin out and slowly dry/darken? |
| Walk, then run in a straight line | Do drops trail behind you? Does a line of pools persist on the ground? |
| Pan the camera around a pool; cycle **Matrix** (Live / Previous / Bind snapshot) while panning (Bind needs scene-depth capture on in the Grounded Fluid tab) | Which mode keeps the pool planted on the ground; does any mode slide or jitter? (This is E2 judged by eye.) |
| Toggle **game's light axis**; look at the highlights; try the manual sun sliders | Does the highlight sit on the sun side with the game light on? If wrong, which direction was right? |
| Switch Kind to Water and Slime; try **Auto from statuses** while a Bleeding or Dropsy-type status is on you | Does auto mode react, and do stacks raise the rate? |
| Enable the **ProcessHotDot hook** (checkbox in the tab) with a DoT on you | Does blood burst about every 3 s? (`Burst on your DoT ticks`) |
| Stairs, slopes, ramps, bridges, indoors, housing, over water, mounted | Where do drops or pools float, sink, or vanish? |
| Leave the area and come back; change zones | Pools should persist nearby (until the fade distance) and clear on a zone change |
| Look at the Stats section | The ledger line should say "exact"; note update/draw ms and raycasts/s. Press **Copy W0 report** and paste it back |

Scene-depth test added in 0.3.0.77: open **Grounded Fluid**, start **Scene Depth Capture** and leave it running; initialize the shared **Fluid Lab GPU simulation** once to provide the plugin-owned D3D11 device. In **W0 Liquid Lab**, keep **Use scene-depth occlusion** enabled, then move behind walls/columns and stand in front of the puddle. Puddles, drops, splashes and trails should disappear behind foreground geometry. Exact-pixel sampling is the default; enable **Conservative 2x2 depth sample** only if you see edge leaks (it can over-occlude thin drips). If any required resource is unavailable, the tab reports why and uses its original depthless ImGui fallback.

Remaining limits: pools are flat 2.4-yalm tiles (a pool that outgrows its tile saturates and clips square rather than spilling), no refraction or thickness shading, and splash droplets are cosmetic. Any unmapped bones still use the legacy approximate offset. Build and in-game visual/performance validation are required.
