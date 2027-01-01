# Skyrim Compass

Whoa look, the first (somewhat) working compatibility layer for Loci and Moodles! Oh yeah, theres also a neat Skyrim-type compass if you care about that.

<p align="center">
  <img src="images/Hero.jpg" alt="Skyrim Compass in action" width="720">
</p>

## BEFORE YOU INSTALL (For moodles users)
In order to apply moodles, you MUST tick these boxes in Moodles settings

<p align="center">
  <img src="images/settings.png" alt="Change this setting" width="720">
</p>


## KNOWN ISSUES
- MY NEGATIVE STATUSES DONT SHOW UP DURING COMBAT!!!

  THIS IS A KNOWN MOODLES AND LOCI BUG. It only happens when using the single element status display for the player. TO FIX: Either use the split player status element OR Enable "Disable Moodles whilst in combat" AND "Disable in: Combat" checkboxes in Moodles and Loci respectively. 

- Moodles and Loci show the vfx twice when applying a status, like its applying them twice.

   Thats because it IS. It copies your moodles and locis so that they show for both, and hides the extra copy. TO FIX: unchecking "Enable Moodle VFX" and "Enable Fly/Popup Text" in Moodles options.
- After using /xlkill some statuses may randomly reappear on next login.

   TO FIX: Close the game normally once to save your character's "state".
- When a timer countdown is enabled for a moodles/loci, reapplying it to reset the time breaks the countdown bit on the target status bar.

  TO FIX: remove the moodle/loci entirely before re-applying

- BUT WHAT ABOUT STATUS BRIDGE????

  Uninstall it. This replaces it. (you can disable everything except the status bar if you dont want the compass)

## Install

Add this URL as a custom plugin repository in Dalamud (Settings > Experimental > Custom Plugin Repositories), then install **Skyrim Compass** from the plugin list.

```
https://raw.githubusercontent.com/JTayGang/MeowyUtils/main/repo.json
```

---

## Features

- Scrolling N / NE / E / SE / S / SW / W / NW compass with degree tick marks
- Markers for players, enemies, NPCs, gathering nodes, treasure, aetherytes, and FATEs, using real game icons where available
- Party role icons and per player named overrides
- Carved Nordic frame with woven knot endcaps
- Skyrim style target health bar: a shaded, slowly moving HP pool with name, level, shield overlay, and a damage flash on just the HP you lost
- Strings of magic flowing from the target name, which take on the warning color as the target casts
- Target of target tier with its own warning color when it's targeting you
- Limit break strands that flow along the frame as your gauge charges, with one more braid per full bar
- 6 built in color themes (including a grey and white **Skyrim** one), or customize every color yourself
- English and 日本語, following your Dalamud language (changeable at the bottom of the settings window)

<p align="center">
  <img src="images/markers.png" alt="Compass marker icons" width="47%">
  <img src="images/target-bar.png" alt="Target and target-of-target bars" width="47%">
</p>

---

## Latest UI update (2.1.0.8)

- Combined quest, shop/repair, and travel NPC icons into one **Show NPC icons** checkbox. Existing configurations are migrated by preserving NPC icons if any of the former options were enabled; after migration, the combined checkbox controls all three groups together.
- Moved **Show chest icon** above the treasure-chest size sliders for consistency with the other marker settings.

## Status mirror compatibility update (2.1.0.9)

- When a mirrored source status is unchanged, an existing destination status that was edited by another plugin is now left alone instead of being overwritten during reconciliation.
- Genuine changes to the source status still propagate to the destination. Missing mirrored copies can still be restored, and the newer ledger recovery, retry, duplicate-detection, and safe-removal improvements from the merged build are retained.
- This protection applies in both directions: Moodles → Loci and Loci → Moodles.

## Configuration

Open with `/compass config`. Settings are split across three tabs: **Compass** (markers and navigation), **Target & Status** (health bars, status icons, and Moodles/Loci), and **Appearance** (size, position, visibility, and colors). The main feature switches stay at the top. On the Compass tab, marker categories use compact rows: when enabled, each row shows its checkbox, clickable name, color swatch, and expand arrow together; when disabled, only the checkbox and name remain. Click the name or arrow to expand/collapse a category; the checkbox only changes whether it is enabled. NPC quest, shop/repair, and travel icons share one checkbox, and the chest-icon switch appears before its size controls. Marker colors and conditional target/status colors are edited from compact swatches beside their related switches. The **Camera based compass** switch controls both compass direction and marker-distance origin; when off, both use your character. Choose **Auto**, **English**, or **日本語** from the language selector at the bottom; Auto follows Dalamud. **Reset all settings** restores defaults while keeping your language choice, custom player icon overrides, and Moodles/Loci mirror switch.


---

## Commands

| Command | Effect |
|---|---|
| `/compass` | Toggle the compass on/off |
| `/compass on - /compass off` | For macro use if a big black box was covering your screen or something |
| `/compass config` | Open settings |
| `/compass setup` | Open the first-time setup and Moodles/Loci checklist |

The settings window is also reachable from the Dalamud plugin list's gear icon.

---

## Building from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (10.0.101+) and XIVLauncher with Dalamud v15+ run at least once.

1. Point `DALAMUD_HOME` at your Dalamud dev folder:
   ```cmd
   setx DALAMUD_HOME "%APPDATA%\XIVLauncher\addon\Hooks\dev"
   ```
2. Build:
   ```sh
   dotnet build -c Release
   ```
   Output lands in `bin\Release\net10.0-windows\`. The `Dalamud.NET.Sdk` package is fetched automatically, no manual DLL references needed.
3. In XIVLauncher, open Dalamud Settings > Experimental, add that output folder as a dev plugin folder, then enable **Skyrim Compass** from the plugin installer.

---

## Troubleshooting

- **Compass not showing**: run `/compass on`, then check the tick boxes at the top of the settings window.
- **Build error, can't find Dalamud.dll**: confirm `DALAMUD_HOME` is set and XIVLauncher has been run at least once.
- **`System.Runtime` version mismatch**: install .NET SDK 10.0.101 or later.
- **API level mismatch after a Dalamud update**: bump `Dalamud.NET.Sdk` to the latest version and update `DalamudApiLevel` in `SkyrimCompass.json` to match.

---

## License

MIT. Do whatever you like with it.
