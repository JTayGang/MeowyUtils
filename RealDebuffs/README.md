# Real Debuffs

A Dalamud plugin for Final Fantasy XIV that turns your debuffs into screen effects: Blind darkens the view, Burns licks fire up from the bottom edge, Bind throws ropes that pull taut. Effects layer and fade in and out smoothly.

Effects (15): Amnesia, Bind, Bleeding, Blind, Burns, Charm, Disease, Doom, Dropsy, Frost, Heavy, Hysteria, Paralysis, Silence, Vulnerability.

Commands: `/realdebuffs` opens settings · `toggle` turns every effect on or off · `statuses` logs your current statuses (including Moodles/Loci) · `probe` starts recording per-effect frame costs (`FrameProbe`); run it again to stop and log the report.

## Features

- Per-effect toggles and a master intensity slider; hidden during cutscenes, with the game UI hidden, and in GPose.
- Optional chat blocking while Silenced (off by default).
- Moodles/Loci support: match a custom status by title to show an effect. Tooltip keywords: a status description containing "burning" triggers Burns, and so on.
- Natural wording: *"red chains made of flames"*, *"red flaming chains"* and *"red, burning chains"* all give red chains shedding red flames; *"black chains with white flames"* colors the two separately; *"rope made of red, flaming tentacles"* also swaps Bind's rope for tentacles.
- Effect generator panel: test a description, build a look (body, modifier, two colors), copy it as a phrase or exact code.
- Tentacles, chains, ropes, horns, the blood ring, candle pillars, eyes and drops are drawn on the GPU, and so are Dropsy's pool and streams, Bleeding's cuts, every coat's bands and filaments, and Frost's crystals (`/realdebuffs gpu` shows status, GPU time and render scale); if the renderer cannot start they are not drawn.

## How it works

Effects derive from `SceneEffect` and don't draw: they push primitives into an `EffectScene`, `StrokeShed` adds what strokes shed, and `SceneRenderer` draws the frame once (vignette, regions, strokes, particles; `over: true` vignettes go after the regions, `BelowVeil` particles between the plain regions and the `Veil` ones). `EffectDiscovery` finds every public, non-abstract effect with a parameterless constructor, so a new effect is one class. Each frame `EffectManager` maps statuses to `DebuffKind`s (`StatusCatalog`), adds kinds requested by Moodles/Loci rules or tooltip keywords, steps each fade, calls `Emit` and renders; it skips drawing below 64 px.

**Layout.** `Effects/` needs only the harness-safe code (no Dalamud) so the headless harness compiles it alone; host files (`Plugin.cs`, `EffectManager.cs`, `SettingsPanels.cs`, `Statuses.cs`, `Configuration.cs`, `ChatBlocker.cs`, `Gpu/`) need the Dalamud SDK. A single-file effect is `Effects/<Name>.cs` (effect + theme + its own materials); a larger one gets a folder (`Effects/Doom/`: effect and materials). Anything two effects share lives in `Effects/Framework`. Folders don't dictate namespaces and materials are found by reflection, so file location is organisational.

| `Effects/Framework/` | Provides |
|---|---|
| `Core/Scene.cs` | `EffectScene` + primitives, material contracts (`IStrokeMaterial`, `IParticleMaterial`, `IRegionMaterial`, `RegionMaterial<T>`, `IMaterialPack`), `CastTracker`/`CastFrame` |
| `Core/Helpers.cs` | `DrawHelpers` (`Lerp`, `Smooth`, `Saturate`, `Hash01`, `Dir`, `Pack`, colour overrides), `Noise`, `Palette`, `Timing` (`Flicker`, `FlashSchedule`, `Heartbeat`), `Screen` (edge anchors) |
| `Registry/Registry.cs` | `EffectRegistry` (slots, defaults), `EffectDiscovery`, `MaterialRegistry`, `MaterialResolver`, `MaterialOverrideKey`, `RegistryAudit` |
| `Language/` | `Look.cs` (`Look`, `LookApply`, `LookCode`, `LookText`, `CodeIds`), `Lexicon.cs` (+ `ColorLexicon`), `PhraseParser.cs` |
| `Rendering/SceneRenderer.cs` | `SceneRenderer`, `DrawGuard`, `FrameProbe` |
| `Particles/ParticleSystem.cs` | `ParticleSystem`, `StrokeShed`, `Flames`/`FireDrift`, `MoteField` |
| `Strokes/` | `Mesh.cs` (`MeshDraw`, `PathRows`), `Shading.cs` (`Matcap`, `StudioLighting`, `SurfacePresets`), `Strand.cs` (`StrandPath`, `VerletStrand`, `StrandRig`, `SceneStrokes`) |
| `Materials/` | `Particles.cs` and `Regions.cs`: materials any effect can use |
| `Systems/` | Simulations shared by a family of effects: `Liquid/` (`Liquid.cs` physics + look + `PoolSurface`, `LiquidField`, `LiquidDraw`: packs the pool, streams, trails and sprites for the GPU's liquid layer, `Goop`: packs drops, plus the pendant keyframes), `Coat/` (`Coat`, `CoatMatter`, `CoatSurface` + `CoatDraw` + `CoatAdhesion`), `Tunnel.cs`, `Sigil.cs`, `Whispers.cs` |
| `EnvironmentLighting.cs`, `Gpu/GpuBatch.cs` | Shared game-light snapshot; the packed GPU frame and its material table |

### Primitives

`StrokePrimitive` (a strand along a `StrandPath`: ropes, chains, rings, tendrils) · `ParticlePrimitive` (one free particle; its `PrimitiveRole` picks the material) · `RegionPrimitive` (a screen rectangle with an optional edge mask) · `ImpactPrimitive` (a one-frame event; the owner's stroke material decides what it throws).

### Materials

Looked up by name (config stores strings) in three families. `MaterialRegistry` finds by reflection every material with a public parameterless constructor plus every `IMaterialPack` (an effect's palette variants live in its file's theme section). Strokes may declare `Emissions` (shed along the strand) and `ImpactEmissions`; particles may declare `Emissions` for use as a stroke emitter. `EffectScene.Materials` resolves each primitive: user override (settings or a "made of X" phrase), then the effect's declared default (`SwappableSlot`), then a fallback (a role's `[Fallback]` particle), so an unknown name never crashes; the result is cached until the override dictionary instance changes. A swapped-in material sheds along the whole strand, not just inside the effect's emit windows. `RegistryAudit` cross-checks slots, defaults, fallbacks, shed targets and vocabulary (Plugin logs its findings at startup; `harness audit`).

### Tooltip language

Status text becomes one `Look` per effect: an optional `Body` (what "made of X" swaps), one `Modifier` (what "with X" or an adjective like "flaming" adds) and two colors. `PhraseParser` tags each word as effect trigger, material, color, link ("made of", "with", "covered in"), or filler. A color sticks to the next noun; an adjective or linked noun modifies the effect noun it belongs to; a word that is both effect and material is consumed as the material when attached to another effect; leftovers trigger their own effect; a modifier with no color inherits the body's. `Lexicon` generates plural, `-ed` and `-ing` forms from each effect's `keywords` and each material's `NaturalLanguageWords`. `LookApply` applies a `Look` as ordinary override keys. `LookCode` writes the exact form (`RD` + packed base62, checksummed so an edited code is ignored, never half-applied); materials, colors and slot addresses pack by their number in `CodeIds`, which is **append-only: never reorder**. `TooltipLanguage` (in `Statuses.cs`) builds the lexicon from the effects plus the user's extra, switched-off and muted words; the settings tester and generator share the parser.

### Chat blocking

`ChatBlocker` hooks the chat-input processor and swallows messages while Silenced; if a game patch breaks the signature it logs once and does nothing. An effect's `TriggerStatuses` sets which statuses count; Silence implements `IReactsToBlockedChat` to show the rejection.

### Lighting

`SceneRenderer.Render` refreshes one `EnvironmentLighting` snapshot at 2 Hz (read-only game reader: key direction from `EnvManager.ShadowCamera`, sign from the game clock, into view space through the main camera). `StudioLighting` blends it over the authored studio rig with a 0.20 s transition and rebakes every registered lookup (`Matcap`, Doom blood paint) with a cross-fade; fill and rim stay authored, cast-shadow direction comes from the raw environment light and fades as it aligns with the camera. Emissive effects keep their local glow. Without native state the studio rig is used. Direction sign and camera-space mapping are research-derived and need in-game confirmation.

## Coats

A `Coat` is matter lying on one chart of a host: an amount per cell (U rows along it, V sectors across; a plain strand is one sector), fed by supply, run by gravity (thin film clings, thick runs, mass conserved), then handed to the matter's own rules. It makes any stroke slimy, wet, bloody, burning or snowy, and is what a swapped-in emit material becomes. Design rules and open work: PLAN.md §11.

- **Matter:** `LiquidMatter` (`ParticleGoop`: film, beads, drops that neck and let go), `FlameMatter` (`ParticleEmber`: fuel, heat, flames, char, cinders, smoke), `GranularMatter` (`ParticleSnow`: banks on upward faces, sheds lumps). A new matter is a `CoatMatter` subclass (coefficients plus `Tick`, `Emit`, `Draw`; copy `GranularMatter`) on a particle material implementing `ICoatMatter`.
- **Opting in:** a stroke material lists `StrokeEmission.Coated(role)`; a coatable particle material works on any stroke by the emit axis (`...Emit=particle.snow`).
- **Charts:** a host implementing `ICoatSurfaceProvider` fills `CoatChart`s each frame from the same geometry it draws (never a second copy), with a stable `ChartId` per part: `StrokeChain` one per link half; `StrokeRope` one per rope in its lay frame; `StrokeParasite` the body plus a small chart per cup. Any other stroke is cut into a `TubeChart`. A frame spends at most `CoatSet.CellBudget` (4096) cells; a crowded frame gets a coarser chart before a link goes bare. A hidden chart keeps its film frozen for `ChartGrace` (8 s).
- **Contacts:** a host proposes which chart sides may touch (`CoatChart.AddContact`); `CoatSet.Transfer` accepts a cell pair only if the host's axes lie within their radii in 3D, shares the weight among a cell's partners, and moves film by the same law as inside a chart, exact in both books.
- **Draw:** a strand's bands (`CoatDraw.Band`: skin, film, soot, glow, bank; `DrawFilament` for a bridge) are GPU ribbons packed right after its host stroke, so the host must be GPU too or a later CPU stroke covers them (every default coat host is); a chart host (`ICoatLayeredHost`) packs its film into the `GpuBatch` with its geometry (`StrokeParasite`, `StrokeChain`, `StrokeRope` `.Draw`), as do the horn, blood ring and candle, for `Gpu/Gpu3D.hlsl`, which draws it in depth order. Drops by size (`GoopDraw`): under 1 px a speck, 2.5 px a nine-vertex disc, 4 px a reduced tube, above that the full mesh; the glint stays at every rung. Runs of mesh-only particle materials (`IBatchedParticleMaterial`) are staged by `MeshDraw.BeginBatch/EndBatch` into one reservation.
- **Render isolation:** a material whose `Draw` throws loses that primitive; after 3 in a row it is quarantined per owner and logged once (`DrawGuard`). Keep the order push-colour-override, look up, draw at every site.
- **Books:** `CoatSet.Audit()` returns entered = held + flying + sunk; cells are exact to ~1e-15 (writes carry their rounding remainder), pendant/drop masses are float32. Matter leaves only through named sinks; a full drop pool refuses a release.
- **Dropsy's pool** (drawn from a height table and a traced-light table, see *Liquid layer*) is a reservoir (`LiquidField.Reservoir`) holding the water that actually lands; one hydrostatic waterline follows its volume (0.34 s rising, 0.50 s falling) while the ledger stays immediate; impact hollows and gravity waves come from `PoolSurface`. `harness pool` prints its books.
- **Liquid layer** (`Gpu/GpuBatch.cs` strips region, `Gpu3D.hlsl` after `PSResolve`): one table texture (t6) read by three vertex shaders and `PSLiquid`. A *ribbon* is a half-cylinder swept along a polyline and lit per pixel, with a style: stream, liquid band (`LiquidShade`), powder (surface slot `GpuMaterials.Powder`), flat, trail, glow, wound, fibre (per-row colour: Frost). Rows are shared by every chain of a ribbon (`Gap` ends one). A *quad* is a radial gradient, the air under a landing stream or a splash sheet. The pool is two column strips (under and over the streams) read from the height and light tables. A region that must stay below everything else (`LiquidDraw`, `Dendrite`) packs into `gpu.Under`, a second picture placed with `gpu.PlaceUnderOnce(dl)` where that region draws, so it keeps its place in the draw order; it has no depth and is drawn in packing order. Anything else packs into the main picture, whose depth order is `gpu.NextZ`. To add a ribbon style: a constant and a branch in `RibbonPixel`, plus `AddRibbonRow` if it needs per-row colour. `MaxRibbonRows` is a hard cap: a full table drops the last chains (Frost uses ~20k of 32k).

## Building

`RealDebuffs.csproj` uses `Dalamud.NET.Sdk`, which resolves Dalamud, ImGui and Lumina from your local Dalamud dev install (`DALAMUD_HOME`, normally `%APPDATA%\XIVLauncher\addon\Hooks\dev`): `dotnet build -c Release`. No `<TargetFramework>` is set on purpose. Project-wide usings are `<Using>` items (keep `Harness.csproj` in step).

## Adding things

- **Effect:** derive from `SceneEffect`, pass `kind, name, description, drawOrder, status` (optional `keywords`, `envelope: true`) to the constructor, override `Emit(EffectScene scene, in CastFrame f)`. `f` carries screen size, `Px`, `Age`, `Seed`, `Fresh`, `Resized`, alpha, color. `envelope: true` adds a faster fade-in plus `Gate`/`Leave`/`Leaving` (see `DoomEffect`); override `MaxStep` to cap the frame step (see `DiseaseEffect`). Scale sizes by `f.Px` and re-lay anything anchored to the screen when `f.Fresh || f.Resized`. Implement `IHasSwappableSlots` to expose materials (`Slot.Stroke/Particle/Region`; at most one `hero: true`, what "made of X" replaces, and one particle `modifier: true`, what "with X" replaces; the audit enforces it). Implement `IReceivesStacks` for the stack count (arrives before each `Emit`, reads 1 once the status is gone: hold the last count while `f.Leave > 0`, see `VulnerabilityEffect`).
- **`DebuffKind`:** add at the END of the enum (values are serialized); 12 kinds are reserved. It stays in namespace `RealDebuffs`: saved configs embed the type name.
- **Material:** implement a material interface with a public parameterless constructor and it is registered. `NaturalLanguageWords` makes it selectable by wording (unique; the audit flags clashes); append its name to `CodeIds` so short codes can carry it (a new slot role or region kind takes the next number in `CodeIds.Slot`). **Role:** a `PrimitiveRole` with an unused number; `[Fallback("particle.x")]` names the particle drawn when a slot has none.
- **Particles:** an effect owns a `ParticleSystem(capacity, seedSalt, physics)`; `Stream` spawns on a random interval, `Burst` all at once, `Emit` hands them to the scene as one `ParticleStyle`; anything else is hand-built `scene.AddParticle` calls.
- **Colour of light:** the effect's file holds its palette class and an `IMaterialPack` listing `StrokeGlow`/`ParticleMote` (plus `StrokeSigil`, `ParticleRune`, `ParticleEmber`, `ParticlePuff`, `RegionFirelight` for a full theme; see `DoomTheme` in `Doom/DoomEffect.cs`). A `Palette` used by shared code stays in `Helpers.cs`. Add new rune glyph sets after the existing ones; don't change `LegacyCount`.
- **Eyes:** `ParticleEye` packs one eye (any `EyeStyle`, incl. a lidless `Orb` with its nerve) for the GPU, where `EyePixel` ray-casts it; `ParticleEye.Held(open, style)` lets an effect drive the lids. `StrokeWisp` is a soft tapered streamer (path runs tail to head).
- **Fog:** a `ParticlePuff` `Look` with a `Ramp` draws as a lit, noise-shaped billow (`Variant` = squash %, `Rotation` = stretch).
- **Script:** `ScriptFont` is a single-stroke cursive alphabet (lowercase, `' , . ! ? -`, heart); `ParticleWhisper` draws a phrase in it and `WhisperField` spawns and drifts them (two on screen as a rule, three at most); phrases live in `CharmWhispers`/`AmnesiaWhispers`.
- **Vortex:** `RegionVortex` draws a flat two-colour spiral behind a fog tunnel from a `VortexField`; see `Amnesia.cs`.
- **Liquid:** add a `LiquidSpec` (look, plus `Viscosity` 0 water to 1 slime) to `LiquidPresets` and subclass `ParticleGoop` (see `ParticleWater`); drips, stream breakup, pool waves, splash and cling follow from `Viscosity`; any stroke can wear it as a coat. **Pouring liquid:** an effect owns a `LiquidField`: `Begin(..., jets, seeps)` on `f.Fresh || f.Resized`, `Launch` a jet when `Idle`, `Place` a seep, set `Flow`/`Speed`/`Angle`/`Level` each frame, then `Step` and `Emit` (see `DropsyEffect` in `SimpleEffects.cs`); resolve the liquid with `Liquid.Resolve(scene, Kind, role)` so a hero slot swap changes everything.
