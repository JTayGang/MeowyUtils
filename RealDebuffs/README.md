# RealDebuffs

A Dalamud plugin that renders configurable visual effects from FFXIV statuses. Effects are composed from shared scene primitives, materials, particles, liquid/coating simulation and GPU renderers.

What is done and what comes next: [`docs/ROADMAP.md`](docs/ROADMAP.md). Tests and tools: `../RealDebuffs-dev/`.

## Architecture

A frame flows one way, and each step has one owner:

| Step | Owner | Does |
| --- | --- | --- |
| Which effects are on | `EffectManager` | Statuses, settings and fades; each active effect emits into one `EffectScene` |
| Painter's order | `SceneRenderer`, `DrawSchedule` | Vignette, regions, strokes with their coats and particles, free particles |
| What gets drawn | Materials | Pack `GpuBatch` / `FxBatch`. They never see an ImGui draw list |
| Reaching the screen | `Gpu/FramePresenter` | The only `IFrameSurface`: GPU capabilities, image placement, both renderers |

- **`GpuBatch` / `GpuRenderer`** (`Gpu/Gpu3D.hlsl`): 3D geometry, ribbons, and *paint* strips. `GpuBatch.Under` is a second picture for what lies below everything.
- **`FxBatch` / `FxRenderer`** (`Gpu/Fx.hlsl` + `Gpu/Afflict.hlsl` + `Gpu/Tentacle.hlsl` + `Gpu/Flood.hlsl` and the rest that `FxRenderer` joins, `Slime.hlsl`, `Tar.hlsl`, `Shatter.hlsl`, `Stone.hlsl`, `Volt.hlsl`, `Gale.hlsl`, `Worn.hlsl`, `Lily.hlsl`, `Cloth.hlsl`, `Hotbar.hlsl` and `Spirit.hlsl` among them, compiled as one source): sprites, strands and fullscreen styles; lens/eye passes; *world* passes that rebuild pixel positions from the game's depth; depth-tested 3D sparks; tentacle meshes with their own depth buffer (`FxBatch.Tentacle`, the same model in the world and on the glass) and, in the same pass, water meshes (`FxBatch.BeginWater`); a four-slot history of earlier game pictures.
- **`WorldView` / `BodyPose`** (`Effects/Framework/Core/Stage.cs`): camera and character joints as plain values. `Gpu/BodySampler` fills them from the game (read-only) while an `IUsesWorld` effect is visible; the harness fills them synthetically.
- **Halves and hardcore**: the host calls `scene.Begin(kind, shown, hardcore)` before an effect emits and `scene.End()` after. For *Screen only* the effect finds no `scene.World` and lays out its picture for that; for *World only* whatever lies flat on the glass is taken out (`EffectScene.End`, `FxBatch.NoGlass`), so a new full-screen pass must honour `NoGlass`. Anything that holds, lifts or soaks the player, or blocks them, may only happen while `scene.Hardcore`; say what in `HardcoreNote`. `viewer halves` checks both.
- **Hotbars**: a hardcore effect marked `IUsesHotbar` finds the icons' places in `scene.Hotbar` (`HotbarReader`, which only reads) and covers them with `FxBatch.Slot`. Nothing about the buttons themselves may be changed.
- **Hauling the character about**: an effect says which limbs are held and how hard in `scene.Hold` (`BodyHold`). With two or more held it may also ask for a lift or a pin (`Take`, `Choice`); `Postures.cs` has the poses, chosen for the limbs that are held, never put together at random. If another plugin's hook is in the way, `BodyPoser` hooks one call further out. `Posing/MovementGrip` makes a hold felt in the controls (`Slows`: walk only; `Stops`: no moving, jumping or turning; in combat too, and let go as soon as nothing asks for it). It stands aside while one of the character's statuses holds or moves them in the game itself, and does not put them to a walk while one slows them (`Statuses/GameHold`: the Status sheet's locks, else the tooltip. `Posing/PoseShare` can show the held pose to others through SimpleHeels (off by default, at most every 5 s). `Effects/Framework/Anatomy/` works out how a body gives way to that, as plain data; `Posing/BodyPoser` applies it to the drawn skeleton through a render hook and undoes it every frame. It is the only code that writes to the game's character: on this PC only, never position or movement, behind the setting `PoseCharacter`, off for the session after any fault.
- **No healing**: hardcore Infirmity stops every action and item that is there to restore HP, but no attack and nothing that only heals as an additional effect (`HealBlocker`, before the game asks the server). What counts is read from the game's own English descriptions for the player's job and level (`HealingWords`); `HotbarSlot.Heals` marks what is being stopped, and `IReactsToBlockedHealing` tells the effect of a try.
- **The game's interface** lies over every effect (`PSClear`, `FxRenderer.KeepClear`; the setting is *Keep the interface clear*): the alpha of the game's finished frame says how much interface covers a pixel. An effect that takes the player's sight itself (Blind, Sleep, Amnesia) says `CoversInterface`. Hotbar covers (`FxPipe.Slot`) are drawn after that and lie on the icons.
- **Getting free**: an effect that has the player fast calls `scene.Captive()` every frame and lets go when `scene.Escaped` is set or `scene.Keeps` is false (hardcore off, or the status `Cleansed`: gone more than 1 s before its time; custom statuses always count as that). What lingers may still slow (`scene.Hardcore`). `EscapeTrial` times the tries, each easier than the last, down to a tap a second from the seventh on, and never gives out by itself; `EscapePopup` draws them and plays their sounds (the game's own, heard by this player only), `BodyHold.Effort` has the body fight harder meanwhile. While someone is held the host stops the fading at `Captivity.Stays`.
- **Nothing invalid goes to the server**: nothing that a player could not do, or that could look like cheating. So the popup is drawn by us from the game's pictures and after its layouts (`QteStreak.uld`, `QteButton.uld`), the game's own `_QTEMash` is never opened, and taps on it do not reach the game.
- **`ClothSheet`** moves a net of points as cloth; `FxBatch.Cloth` draws it, in the world or over the screen. A sheet over the screen has a picture of its own, laid down by `FxBatch.Veil`, so that what stands in the world can still be drawn over it.
- **`MeshBuilder`**: flat translucent shapes authored on the CPU (grids, strips, tents, radial pools), flushed as paint.
- **`CoatSet`** tracks surface films, transfers and mass accounting; **`LiquidField`** handles flowing liquid on the glass and the reservoir of Dropsy's screen version. Dropsy in the world is `Flood`, and on the glass `Drench` (`Effects/Dropsy`). An effect that sets `EffectScene.Soaked` has the character shown wet (`Posing/BodyWetness`).
- **`MaterialRegistry`** resolves effect defaults, user overrides and role fallbacks. `DrawGuard` isolates material draw failures.

All drawing goes through the GPU. Without its renderer a material skips; there is no CPU fallback. Simulation, shape layout and per-vertex colour for paint still run on the CPU.

## Code map

| Area | Location |
| --- | --- |
| One folder per effect | `Effects/<Kind>/` |
| Which effect draws over which | `Effects/PaintOrder.cs` |
| Scene, cast timing, camera and body, helpers | `Effects/Framework/Core/` |
| Base classes for the screen and world afflictions | `Effects/Framework/Afflictions/` |
| Status text to looks, and the registries behind it | `Effects/Framework/Language/`, `Registry/` |
| Shared materials and particles | `Effects/Framework/Materials/`, `Particles/`, `Strokes/` |
| GPU batches (plain data, no D3D) | `Effects/Framework/Gpu/` |
| Coats, liquid, sigils, tunnels, whispers, things that float around the character (`WorldAura`) | `Effects/Framework/Systems/` |
| The body model that effects pull at, tentacle strands and grips | `Effects/Framework/Anatomy/` |
| D3D renderers, shaders, game depth and skeleton | `Gpu/` |
| Real shadows: the world's meshes, and stand-ins for what is worked out per pixel, drawn into the game's own sun shadow maps | `Gpu/ShadowCaster.cs` (hooks), `SunShadows.cs`, `LampShadows.cs`, `Cast.hlsl`, `Effects/Framework/Gpu/FxShapes.cs` |
| The camera the game's picture was really drawn with, a step or more behind the live one | `Gpu/ImageCamera.cs`, `CameraWatch.cs` |
| Posing the drawn character | `Posing/` |
| Which statuses are active, chat lock | `Statuses/` |
| Settings window, saved settings, previews | `Settings/` |

### Inside an effect's folder

- `<Kind>Effect.cs`: the effect, `<Kind>Effect`. Status names, slots, timing and layout.
- `<Kind>Materials.cs`: its palette (`<Kind>Color`), region state and materials, when it has its own.
- A material big enough to read alone gets its own file, named after the class (`Disease/StrokeParasite.cs`).
- The twelve afflictions are one file: the effect, then its look.

`Effects/**` must not reference Dalamud services, game structs or D3D: the harness compiles it as is. Anything that touches the game goes in `Gpu/`, `Posing/`, `Statuses/`, `Settings/` or `EffectManager`.

## Adding an effect

1. Append the `DebuffKind` at the end of the enum, add its line to `PaintOrder`, and create `Effects/<Kind>/<Kind>Effect.cs`. Discovery finds the class; there is no list to update.
2. Pick a base:
   - **`AfflictionEffect`** for a look with no simulation: status name, vignette and an `AfflictionLook` with two tiers, `InWorld` (camera and body known) and `OnGlass` (they are not). Motion is a function of cast age. Memory (where one has been, what was on screen) goes in an `AfflictionState` subclass filled in `Step`. Start from `Slow`.
   - **`SceneEffect`** for simulation or swappable strokes and particles: override `Emit(EffectScene scene, in CastFrame frame)` and `Slots`. Use `frame.Px` for sizes; handle `Fresh` and `Resized` for screen-anchored layouts. Start from `Burns`.
3. Opt in to extras by interface: `IReceivesStacks`, `IReceivesTimer`, `IReactsToBlockedChat`, `IUsesWorld`. To leave slowly, override `FadeOutSeconds` and pass `envelope: true` to the base constructor: `frame.Leave` then runs 0 to 1 (Frost melts over 30 s).
4. Materials need a public parameterless constructor and, where users can name them, unique `NaturalLanguageWords`. Append new names to `CodeIds`.
5. Go easy on large, fast changes in brightness. Draw a full-screen flash with `scene.Flash(in f, tint, alpha)` (an affliction: override `FlashAt`), never `Wash`: `FlashLimiter` holds its peak and its rise, and stacked effects share one budget. Intensity goes up to 1.75 and that is the default, so an alpha may arrive above 1: `FxBatch` caps pass opacity, your own shader maths must too. `rd.sh flash` measures the finished picture, so it also catches flashes a shader makes.
6. Run `rd.sh check`, then `rd.sh accept` to record the new fingerprints.

## Important invariants

- Keep test projects and other source trees out of this folder: the SDK compiles every `.cs` under it.
- `DebuffKind` and `CodeIds` are serialized identifiers: append values; never reorder existing entries.
- Keep coat mass conserved. Every loss must pass through a named sink.
- Host geometry is the source of truth for coat charts; do not duplicate host geometry calculations.
- Resolve override-aware colours during drawing, not in constructors or static initialization.
- `ChatBlocker` holds a silence for one second at a time, renewed every frame, so chat can never stay locked after drawing stops. Sleep's snoring (`Effects/Sleep/SleepTalk.cs`) works the same way.
- GPU batch order is part of the visual output. Preserve placement of under/main layers and painter-order submissions.
- Paint under the main picture's solids (a region, a background) goes in `GpuBatch.Under`: main-picture ribbons draw after solids and are depth-tested against them.
- A pass that rewrites pixels works from the captured game picture and undoes what was drawn there before it. Whole-picture passes (`Drain`, rain, dust, full grades) draw first (below 0 in `PaintOrder`, or `first:`); rim grades set `d4.w = 1`; passes on the character use `top:`; Petrification follows everything else that colours the body.
- FXC (the game's compiler) keeps a `for` variable alive after its loop, which `glslang` and DXC accept: a later same-named declaration breaks **the whole Fx layer**. Use `[loop]` and separate entry points for heavy styles; unrolled, one shader took 17 s to compile. `rd.sh shaders` runs the real FXC.

## Build and test

Dalamud loads the dev plugin from `bin/`, so build here to try it in game:

```powershell
dotnet build -c Release
```

Run the checks from Git Bash (about 30 s, compiles this source directly):

```sh
bash ../RealDebuffs-dev/rd.sh check
```

They cover simulation, GPU packing, override resolution and shader compilation. To see an effect without the game, `rd.sh view` draws it on this PC's GPU with the plugin's own renderers and shaders, over a test scene or a captured one. The live camera, how effects sit with other plugins' windows, and cost under the game's load still need checking in game. `../RealDebuffs-dev/README.md` lists the other tools.

In game: `/realdebuffs` opens settings, `toggle` switches everything, `statuses` logs active statuses, `gpu` reports the renderers, `gpu sweep` times each render scale, `probe` starts and stops a CPU cost recording, `capture` saves the current scene (picture, depth, camera, joints) to `../RealDebuffs-dev/captures` for the viewer.
