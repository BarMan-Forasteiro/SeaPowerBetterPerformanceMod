# Performance Mod for Sea Power

An unofficial mod for *Sea Power: Naval Combat in the Missile Age*. It fixes a slowdown that builds up during a mission. It does not change gameplay.

**This mod was made entirely with AI (Claude).** The owner of this repository is not a programmer. He tested it in the game and reported the results.

## Just want to play?

**You don't need anything from this page.** Subscribe to the mod and to Keel on the Steam Workshop, switch both on in the Mod Manager and restart the game. If you have never used Keel, run its setup once (see its Workshop page). The Workshop version is ready to use.

## The problem

Every time a ship is selected or right-clicked, or the camera is swapped to another ship, the game builds new weapon menus. The old ones are never fully released:

- The salvo options of every old torpedo menu are recalculated four times per second of game time, so more often with time compression.
- The tick marks of every old menu (search depth, launch speed, seeker mode, layer) are checked in every frame.

## The fix

Only the newest menus and those of the selected ship keep being recalculated. The tick-mark checks of all older menus are ended. `PerformanceMod.cs` holds all the code.

## Keys

| Keys | What they do |
| --- | --- |
| Ctrl+Alt+F | Turn the fix on or off |
| Ctrl+Alt+L | Show or hide the FPS line |

## Game versions

Tested with Sea Power 0.9.3-261116. On other versions the mod runs if everything it needs is still in the game. Otherwise it switches itself off and writes the reason to `BepInEx\PerformanceMod-log.txt`.

## For developers: build from source

Players can skip this. You need Windows, the .NET SDK (x64) and Sea Power with BepInEx 5 (Keel's setup installs it).

1. If the game is not in `G:\SteamLibrary\steamapps\common\Sea Power`, set the environment variable `SEAPOWER` to your game folder.
2. Close the game and run `build.bat`.

The DLL is written to `bin` and copied to `StreamingAssets\SeaPowerPerformanceMod`. The compiler runs in deterministic mode: the same source, compiler version and game files give the same DLL. No files of the game, BepInEx or Keel are in this repository.
