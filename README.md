# Ship movement fixes

A Unity Mod Manager mod for Warhammer 40,000 Rogue Trader. Tested in single-player on Windows with game build **1.7.2.2442**. The combat patches check the game assembly ID at startup. Other builds may fail to load.

[Download v1.12.2 for ModFinder RT](https://github.com/cnieuweboer/RT-Ship-movement-fixes/raw/main/dist/Ship-Movement-Fixes-1.12.2-UMM.zip)

## Install

Close the game, back up your save and drag the linked ZIP into [ModFinder RT](https://github.com/TheCodingPine/ModFinderRT). Use the packaged ZIP in `dist`. GitHub's **Download ZIP** contains the entire source tree.

Enable **Ship movement fixes** and open its settings with **Ctrl+F10** outside space combat. See the [player guide](README.txt) for manual installation, updates and troubleshooting.

## Features

- **Large ship grid fix** adjusts turns, previews, firing arcs, torpedo placement and manoeuvres for 2×4 and 3×6 flagships. Selected preview fixes also apply to 2×2 hulls.
- **Require full hull clearance at destinations** optionally checks the whole footprint for other ships. This is off by default.
- **Exploration overshoot fix** helps prevent abrupt turns when the ship stops on a star system map. It works independently of hull size.

The mod reads the flagship's grid footprint. It does not resize ships. Tested with Atelier. Other size mods that use standard game movement and the same footprints may work but are unverified.

## Build from source

Use PowerShell 7 and the .NET 9 SDK (tested with 9.0.321). Supply the game installation directory containing `WH40KRT_Data`. The script reads the game's managed assemblies and the local Unity Mod Manager installation.

```powershell
./build.ps1 -GameDir 'D:\SteamLibrary\steamapps\common\Warhammer 40,000 Rogue Trader'
```

Pass `-UmmDir` for a custom Unity Mod Manager directory. The script creates an installable ZIP under `build` and leaves the installed mod untouched.
