# Roadmap

Open work, decisions and the technology on hand. Finished work lives in the code; rules live in the [README](../README.md). Replaces the 27 December plan, kept with its measurements and research in `../../RealDebuffs-dev/history/PLAN_2026-12-27.md` ("old §n" below).

Say how a claim is known: measured, read in source, reported by someone else, or a guess.

## Where things stand (2026-12-29)

- **27 effects**, all drawn on the GPU: 15 larger ones with simulation and swappable parts, 12 afflictions with a world tier and a screen-only fallback.
- Every effect follows one layout; host code is split by job.
- The plugin builds on Windows with no warnings, and all 44 shader entry points compile under FXC.
- The offline viewer draws every effect with the real renderers on the GPU, over a test scene or a captured game scene. Looks are judged there first, then in game.
- **Confirmed in game (29 December):** the renderers run without errors, Petrification sits on the body and floor, Silence locks chat.

## Next, in order

### 1. Look pass, effect by effect

Work from viewer sheets and captures; the owner says what to change.

1. Captures to collect: indoors, a bright outdoor zone, night, a dungeon or boss, a short race, a mount, upscaling on. `/realdebuffs capture`, one each.
2. Seen so far:
   - **Petrification** leaves long hair and tails unpetrified (they lie outside the capsule rig), and the stone's speckle is blocky up close.
   - **Done 29 December, from the owner's notes:** Charm (no opening pulse; marbled swirls inside the volume), Amnesia (picture barely turns; a slow spiral in the volume instead), whispered script (one distance-field quad a letter), Charm's and Amnesia's words and sparkles (in the world around the character, `WorldAura`), Sleep (solid black eyelids over a blur), Blind (a blindfold), Frost's mist (now a volume), Stun (no ripple), Burns (softer fire and smoke), Doom (one ring of fire, `FxBatch.FireRing`; candles as single sprites in front of it, `FxBatch.Candle`; horns that curve evenly; brushed blood). Words, sparkles and specks stay where they appear; new ones come ahead of a running character. All fog reads the game's depth; the smoke of Burns and Doom, and the haze inside Hysteria's tunnel, do not.
   - To judge in game: all of those in motion, above all Amnesia for motion sickness and the blindfold for how much can be seen through it.
3. In game: GPU time under load for Misery, Windburn and Amnesia; stacks; Charm from the real status ("Seduced"), which the startup log must not list under "Never triggers".

GPU time offline on the RTX 3080 at 3440 x 1440, 3D + Fx, median ms (measured in the viewer, no game load): Amnesia 0.78 + 0.50, Charm 0.69 + 0.53, Doom 0.26 + 2.16 (night capture), Stun 0.41, Frost 0.31 + 2.20 (day capture), Disease 0.08 + 1.6 to 1.8 (day, night; before the seeds 3.2 to 3.5), Blind 0.51, Sleep 0.32, Misery 1.31, Windburn 1.19, Sludge 1.12, Hysteria 0.79 + 0.78, Burns 0.59, Disease 0.08 + 3.2 to 3.5 (the dearest; mostly lighting the skin of some sixteen arms), Petrification 0.60.

### 2. Game-driven behaviour (small, large payoff)

| Item | What | Note |
| --- | --- | --- |
| Status lifetime | `RemainingTime` drives ageing: blood crusts, frost thaws, poison peaks | The time left reaches any effect that implements `IReceivesTimer` (Doom does); Moodles and Loci do not give one |
| Tick impacts | A DoT tick makes Poison, Bleeding and Burns pulse | FPSBooster's `RealDebuffsResearch` has a log-only `ProcessHotDot` hook; polling HP drops is the fallback |
| Motion | Camera turn and player speed push smoke, drips and embers | Camera and joints are already sampled for `IUsesWorld` effects |
| Weather | Rain wets coats; wind direction for Windburn | `Gpu/` side read, plain value into the scene |

### 3. World tier for the older effects

The twelve afflictions act on the character and ground; the fifteen older effects are still mostly on the glass. Best candidates, using passes that exist: **Bleeding** (drips from the body, pools: tar-style floor pass), **Burns** (scorch, light on the body), **Bind** and **Heavy** (wrap the real wrists: `Bands`). **Disease is in the world** (finalized 29 December): nests of one to four arms (`Infestation`, `Feeler`) that grab and haul on the character. **Frost is in the world** (29 December): snow over everything that faces up (`PSSnow`), clusters of faceted ice breaking out of the ground (`PSIce`, `Icescape`), flakes in the air, a rim of frost on the glass. **Doom is done** (29 December): burning star, candles, horns and ox skulls in the world, a blood countdown on the glass.

FPSBooster 0.3 has working references: persistent ground pools and character drips (`LiquidLab`), and the body rig that is now in `Effects/Framework/Anatomy`; Disease lifts and pins with it, in designed postures (`Postures.cs`); nine tests of the older randomly rolled poses, which nothing uses, still fail. Port ideas into `Effects/` as plain-data simulation so the harness can test them, with game reads kept in `Gpu/`.

### 4. Look rewrites

- **Burns:** its light cast on the scene and the character, as Doom's circle does (`HexCircle`).
- **Doom while running:** the circle stays where the character was doomed; horns come up on the way and the skulls fly along. Fire in their footsteps is an option.
- **Pinning to the ground** (`HoldTake.Pin`, four postures, hands laid flat) works and is tested, but no effect uses it since Disease only lifts; the owner has another effect in mind for it.
- **Left in FPSBooster's grab lab:** the whole body's skin measured from the models worn (here only the forearms' and shins' thickness is, once per debuff; the rest matters for pins), and three ground pins: legs raised, hips raised, hands and knees.
- **Frost:** footprints in the snow; long hair and tails stay bare of rime (they lie outside the body capsules).
- **Heavy:** film thickness variation and strings; today it is a near-even sheath.

### 5. Liquid depth

Explicit liquid profiles instead of one viscosity axis, ageing films, `double` drop mass, one drop pool for coats and Dropsy (old §11, phases E and F).

## Technology on hand

| Have | Where | Used by | Could also serve |
| --- | --- | --- | --- |
| Camera and character joints as plain values | `WorldView`, `BodyPose`, `BodySampler` | Afflictions | Every effect in item 3 |
| Passes that rebuild world position from depth (stone, tar, rain, dust, light, scorch, bands, pallor and more) | `Afflict.hlsl`, `FxWorld` | Afflictions | Bleeding, Burns, Frost, Doom |
| Depth-tested 3D sparks (arcs, motes, chips, vapour, strands, ash) | `FxSpark` | Afflictions | Burns embers, Paralysis |
| Four earlier game pictures | `FxLens`, history slots | Slow, Stun | Amnesia, Charm |
| Picture as a lens or eye (drowse, concussion, liquid, grade) | `FxLens` | Afflictions | Blind, Dropsy |
| Crisp or blurred script, one quad a letter | `FxBatch.Letter`, `ScriptFont.BakeField` | Charm, Amnesia | Hysteria, Silence |
| 3D tubes, ribbons, solids, eye meshes, volumetric fog | `GpuBatch`, `Gpu3D.hlsl` | Larger effects | - |
| Tentacle mesh with cups, spine and warts, 4x MSAA, own depth | `Tentacle.hlsl`, `FxBatch.Tentacle`, `ArmShape` | Disease | Bind, Slow, vines or roots |
| How thick the forearms and shins are as dressed, measured once from the worn models | `Gpu/LimbReader`, `LimbGauge` | Disease | Bind, Heavy |
| Long things kept from running through each other | `Elbowroom`, `Rope` | Disease | Bind, vines or roots |
| The character's limbs held and pulled, with balance and give | `BodyHold`, `HauledBody`, `BodyPoser` | Disease | Bind, Heavy, Stun, Paralysis |
| Flat shapes authored on the CPU, drawn as GPU paint | `MeshBuilder` | Amnesia, Disease, Doom, Hysteria | - |
| Films with a conserved mass ledger, transfers, drips, strings | `CoatSet` | Bind, Heavy, Disease, Bleeding | Ground pools |
| Flowing liquid and reservoir | `LiquidField` | Dropsy, Bleeding | - |
| Game light direction and colour | `EnvironmentLighting` | Shared shading | Afflictions |
| Render-scale governor, GPU timing, crash guards | `GpuRenderer`, `DrawGuard` | Everything | - |
| Free text to looks, colours and overrides | `Language/` | Moodles, Loci | - |

## Known limits

- Dropsy and Frost share one under picture, so stacked they sit at the first one's place in the order.
- `MaxRibbonRows` is 32,768 and Frost uses about 20,800; overflow drops the last chains silently.
- Identical casts in one process can differ by about 1% (old §3.2); separate processes match exactly.
- World passes cannot tell the character from what touches it except by the capsule rig, so long robes stay unaffected.
- Every full-screen pass also covers native UI (hotbar, chat): the owner's choice, the old safe zones left visible patches.

## Closed or superseded

- Texture atlas (S1), retained meshes and ImGui vertex budgets: the ImGui mesh path they served is gone.
- Recipe layer for new effects: `AfflictionEffect` and `AfflictionLook` are it (43 to 196 lines per effect).
- "Reserved" effect kinds: all twelve exist.
- Depth source (L0), skeleton (L2) and character surface overlay (L5): in, pending the in-game pass.
- Invisible-primitive culling: measured, not worth it.

## Decisions still in force

- Floor hardware about 30% slower than an i7-11700K, 60 fps at 3440 x 1440.
- Read the game, never write to it. Hooks only where nothing else works.
- No setting for flashing: effects are gentle by default. Limits, on the finished picture: the screen's average luminance rises at most 0.10 and falls at most 0.20 within 0.1 s, and at most two large flashes in a second. Movement is not reduced.
- No indiscriminate quality drops: lower the render scale first; a coarser rung needs a close-up review.
- Pictomancy and KamiToolKit are AGPL-3.0: read them for technique, but do not copy or link before a licence for this plugin is chosen.
