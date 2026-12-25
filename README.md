# Ship movement fixes

A Unity Mod Manager mod for Warhammer 40,000 Rogue Trader. Designed for single-player on Windows. Strafe smoothing and the optional second manoeuvre upgrades were tested on **1.7.2.2549** with a 3×6 flagship. The mod logs a version warning on builds other than 1.7.2.2442 and 1.7.2.2533, including 1.7.2.2549. If a required patch fails, the mod reports a load failure in Unity Mod Manager.

[Download v1.18.6 for ModFinder RT](https://github.com/cnieuweboer/RT-Ship-movement-fixes/raw/main/dist/Ship-Movement-Fixes-1.18.6-UMM.zip)

## Install

Close the game, back up your save and drag the linked ZIP into [ModFinder RT](https://github.com/TheCodingPine/ModFinderRT). Use the packaged ZIP in `dist`. GitHub's **Download ZIP** contains the entire source tree.

Enable **Ship movement fixes** and open its settings with **Ctrl+F10** outside space combat. See the [player guide](README.txt) for manual installation, updates and troubleshooting.

## Features

- **Prevent overlapping escort spawns** moves the second colony escort sideways away from the flagship when the two would overlap. It prefers one empty tile between their hulls. This works independently of flagship size and leaves the Heartless in place.
- **Large ship grid fix** adjusts turns, previews, firing arcs, torpedo placement and manoeuvres for 2×4 and 3×6 flagships. Selected preview fixes also apply to 2×2 hulls.
- **Smooth ship turns** eases the 2×4 and 3×6 flagship models into their final heading during movement, including half-turns when available. On by default.
- **Gradual ship acceleration and deceleration** gives the 2×4 and 3×6 flagship up to 25% more distance to accelerate and brake during normal moves. The ship slows further over the last half-cell for a softer stop. Normal moves can take slightly longer. On all flagship sizes, Strafe reaches 30% of cruise speed after half a cell and brakes symmetrically. One-cell slides peak at 30%, two-cell slides reach full speed at the midpoint, and three-cell slides cruise for the middle cell. Collision runs and rebounds keep their original timing. Off by default.
- **Second Strafe and Shallow Jump upgrades** lets an officer attune these abilities again at the normal scrap cost after using the first upgrade in combat. Strafe gains a third selectable cell on each side. Shallow Jump gains two cells of forward range. The ship posts screen and combat hotbar both show the upgraded range of seven cells. Works on all flagship sizes. Off by default, with a game restart required when toggled.
- **Prevent lance beams from snapping after target destruction** holds the beam at its last impact point while it fades. Applies to space combat lances on all hull sizes. On by default.
- **Turn, Strafe and lance animation diagnostics** under **Troubleshooting** records movement in the size-limited `TurnDiagnostics.log` in the mod folder and lance endpoints in `GameLogFull.txt`. Off by default.
- **Require full hull clearance at destinations** optionally checks the whole footprint for other ships. This is off by default.
- **Require hull overlap for enemy explosion damage** protects only your two- or three-cell-wide flagship from enemy plasma-drive explosions unless the ships share a tile. Off by default.
- **Exploration overshoot fix** helps prevent abrupt turns when the ship stops on a star system map. It works independently of hull size.

The mod reads the flagship's grid footprint. It does not resize ships. The grid fixes have been tested with Atelier. Other size mods that use standard game movement and the same footprints may work but are unverified.

## Build from source

Use PowerShell 7 and the .NET 9 SDK (tested with 9.0.321). Supply the game installation directory containing `WH40KRT_Data`. The script reads the game's managed assemblies and the local Unity Mod Manager installation.

```powershell
./build.ps1 -GameDir 'D:\SteamLibrary\steamapps\common\Warhammer 40,000 Rogue Trader'
```

Pass `-UmmDir` for a custom Unity Mod Manager directory. The script creates an installable ZIP under `build` and leaves the installed mod untouched.
