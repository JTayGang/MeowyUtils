# Real Weathers

A Dalamud plugin that gives FFXIV's weathers natural variations. Each time the game brings a weather there is a chance that it turns into something more: half of all Rain becomes a thunderous downpour, Fog may roll past in banks, Snow may come in squalls. 79 variations of 16 weathers, no two visits of one quite alike, seen and heard.

What comes next and what is unproven: [`docs/ROADMAP.md`](docs/ROADMAP.md). Tests and the offline viewer: `../RealWeathers-dev/`.

## Use

Add `bin\Release\RealWeathers.dll` to Dalamud's dev plugin locations (`/xlsettings`, Experimental), then enable it in `/xlplugins`.

| Command | Does |
| --- | --- |
| `/realweathers` | Settings: the chance of every variation, a **Show** button to try one for 90 seconds, strength, lens drops, sound |
| `/realweathers toggle` | On or off |
| `/realweathers reroll` | Another outcome for the present weather and all that follow |
| `/realweathers status` | Logs what is shown, why not, and its GPU cost |
| `/realweathers capture` | Saves the current scene for the offline viewer. Shows chat and names: do not share |

It shows outdoors only: cities, open world, residential districts, field operations, the island. Duties are off unless asked for. Never in group pose, under water or on loading screens. It halves itself in combat (a setting).

## Architecture

**It reads the game, and changes little of it**, and only the picture and sound on this PC: its weather's numbers (`Game/GameWeather`, `Game/GameSky`, `Game/GameStars`) and its weather's sounds (`Game/GameHush`). There is no setting for that and nothing to fall back on: what breaks shows nothing, and the settings window says why in red. The weather is painted over the finished picture, using the scene's depth to put it in the world.

| Step | Owner | Does |
| --- | --- | --- |
| What the game says | `Game/WorldReader`, `WeatherCatalog` | Weather, camera, sun, collision; which zones are outdoors and what climate they have |
| What it turns into | `Weathers/Forecast` | One roll per eight Eorzean hours, from the period, the weather and a salt. No state: reloading or changing zone gives the same answer |
| When | `WeatherDirector` | Turns the sky toward the outcome, keeps quiet where it should |
| How it moves | `Weathers/Conductor` | Blends two `Atmosphere`s, wind and gusts, wetting and drying, lightning; packs the shader's constants |
| What is under a roof | `Weathers/ShelterMap` | Height of the topmost thing over each square yalm, from a few collision rays a frame: down for roofs and ground, then up, since many ceilings are solid from below only |
| What the game still shows | `Game/GameWeather`, `Atmosphere.Fit` | Turns down the game's own rain, splashes, snow and dust where they contradict the variation |
| Real skies | `Game/GameSky`, `Weathers/RealSky` | Most variations of bad weather (`Borrowed`) take sky, light and fog from a weather of another zone. Any fault: they show nothing, and the settings window says why |
| Real effects | `Game/GameSky`, `Weathers/RealEffect` | Northern lights, blowing sand and wind from the game's own effect files, named in the same numbers; the zone's own that contradict the weather go. Any fault: those weathers show nothing, and the settings window says why |
| The game's rain unheard | `Game/GameHush` | In dry weather the game is handed the number of a dry weather of the same zone when it looks up its sounds. A fault is told in the settings window |
| What is heard | `Sound/Synth`, `Sound/Thunder`, `Sound/Speaker` | Rain, wind, hail, leaves, insects and thunder from arithmetic, no recordings; played through winmm on a thread of its own |
| Drawing | `Gpu/WeatherRenderer`, `Gpu/Weather.hlsl` | World pass (cloud, wet ground, snow, haze), particles, final pass (shimmer, lens, interface mask) |

`Weathers/**` and `Sound/**` must not reference Dalamud, game structs or D3D: the tests compile it as is.

## Adding a variation

Add a `new(...)` to an array in `Weathers/Variants/`; it is found by reflection. An `Atmosphere` is a set of amounts, all zero in calm air. `Hours` and `Only` limit it to a time of day or a climate. Ids are saved in settings: never rename one. Then `bash rw.sh check` and `bash rw.sh view sheet your.id 6 work/out.png`.

`Atmosphere.Once` makes each visit differ a little, and `Conductor` gives the weather moods of some minutes.

Sound comes from the same numbers as the picture (`Conductor.Sound`), so a gust is heard as it is seen. It falls silent by itself when frames stop coming, and obeys the game's master and ambient volume, mute and background settings (`Game/GameVolume`).

Keep wind and fall uneven (`Gust`, `Spells`, `Sheets`): even motion looks false. Lightning goes through `FlashLimiter` and nothing else may flash.
