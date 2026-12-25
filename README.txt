Ship movement fixes 1.18.4
By Codex for Warhammer 40,000 Rogue Trader

Compatibility
Gradual acceleration and braking were tested on Windows build 1.7.2.2549
with a 3x6 flagship. A version warning is expected on builds other than
1.7.2.2442 and 1.7.2.2533. If a required patch fails, check GameLogFull.txt
for LargeShipGridFix.
Check for a compatible release after a game update. Intended for single-player.

What it does
If your flagship occupies more than one tile across, this mod adjusts movement
and targeting to account for the width of the ship. It also helps prevent the
ship from spinning around when it stops during star system exploration.

The mod does not resize your ship. Keep whichever mod provides your larger hull.
Neither Atelier nor ToyBox is required. The exploration fix works with a
standard flagship, too.

Installation with ModFinder RT
1. Close the game. Back up your save before trying the mod.
2. Download the main ZIP and drag it from File Explorer into ModFinder RT.
3. Enable Ship movement fixes and launch the game.
4. Press Ctrl+F10 to check the entry and open its settings.

Manual installation
Extract the LargeShipGridFix folder directly into
%USERPROFILE%\AppData\LocalLow\Owlcat Games\Warhammer 40000 Rogue Trader\UnityModManager\
Info.json and LargeShipGridFix.dll should sit together inside LargeShipGridFix.

Settings
Open the settings outside space combat. Changes save immediately.
Restart the game after changing the second upgrade toggle.

Prevent overlapping escort spawns (on by default)
* If you have both colony reward ships from Filth of the Expanse and Shield
  of the Emperor, the second one to spawn moves only if their hulls overlap.
  It prefers a sideways position away from the flagship with one empty tile
  between the escorts. If blocked, it looks up to four cells from the first
  ship and keeps the original spawn if no safe spot is available.
* Independent of the grid fix and flagship size. It does not grant any ships,
  move the Heartless or rearrange ships already present in a battle save.

Large ship grid fix (on by default)
* On 2x4 and 3x6 flagships, turns use the outside lane on the side you turn
  toward. This can add lateral reach. The change affects actual movement.
* Adjusts movement previews, prow and dorsal firing arcs, torpedo placement,
  Voidship Ram, Swing Run, New Heading, Strafe and Shallow Jump.
* For Strafe, select the first strip to move one cell or the second for two.
* On 2x2, 2x4 and 3x6 ships, click a movement destination once and hover over
  Shallow Jump to see the landing area from the planned position and heading.
  Right-click to cancel the planned move.

Smooth ship turns (on by default)
* Aligns the 2x4 or 3x6 flagship model with its heading and position as it
  approaches a movement destination. Follows the route around a half-turn
  if available. Movement costs, allowed turns and firing arcs stay the same.
  You can use this independently of the large ship grid fix.

Gradual ship acceleration and deceleration (off by default)
* On all flagship sizes, Strafe reaches 30% of cruise speed after half
  a cell and brakes symmetrically. One-cell slides peak at 30%. Two-cell
  slides reach full speed at the midpoint. Three-cell slides cruise for
  the middle cell.
  Collision runs and rebounds retain their original timing.
* During normal 2x4 and 3x6 flagship moves, acceleration and braking each
  cover up to 25% more distance. Short moves keep at least half their
  original cruising distance. The ship eases down to about 10% of top
  speed over the final half-cell and limits its last step to the distance
  left to travel. Movement may take slightly longer, with
  the same top speed, range and movement cost. Set outside space combat.
  Works independently of Smooth ship turns and the large ship grid fix.

Require full hull clearance at destinations (off by default)
* Normal moves on 2x4 and 3x6 ships use a compact occupancy check by default.
  The outer hull can overlap other ships. Turn this on to require space for
  the whole hull at the destination. This may reduce the available moves.

Require hull overlap for enemy explosion damage (off by default)
* Enemy plasma-drive explosions can only damage your 2x2, 2x4 or 3x6
  flagship if the ships share at least one tile. Other ships still take
  normal splash damage. Torpedoes and friendly explosions are unchanged.
  This setting works independently of the large ship grid fix.

Prevent lance beams from snapping after target destruction (on by default)
* Holds a fading lance beam at its last visible hit point when the target
  dies. If the target dies before the first frame, the beam uses the ship's
  position at launch. Applies to all hull sizes independently of the grid
  fix. Does not change targeting, damage or shield mechanics.

Exploration overshoot fix (on by default)
* Shortens the last movement step when the ship would overshoot a destination
  on the star system map. This setting works independently of the combat fixes.

Second Strafe and Shallow Jump upgrades (off by default)
* Optional single-player feature for all flagship sizes. Restart the game
  after enabling or disabling it. When off at startup, it installs no extra
  patches. You keep any purchases in the save, but their effects are inactive.
* Assign an officer with the relevant expertise and attune the ability as
  usual. Use the attuned version once in battle with that officer, repair the
  ship fully, then use Attune again in the ship's posts screen. The second
  purchase costs the usual amount of scrap. Prior uses count.
* Strafe adds a third selectable strip on each side. Shallow Jump adds two
  cells of forward range, subject to normal diagonal rounding. A blocked
  landing can prevent a jump. Bonuses belong to the officer and ability.

Troubleshooting
Show manoeuvre upgrade tests (only with the optional feature active)
* Use a separate test save outside combat. Assign an officer with matching
  expertise. Unlock marks the current ability as used for its next purchase.
  Grant both upgrades gives the normal attunement and range bonus for free.
  These actions change the loaded game. Turning off the module does not undo
  a normal attunement or refund scrap. Reload your earlier save to undo tests.

Turn, Strafe and lance animation diagnostics (development, off by default)
* Enable before moving to record acceleration and braking distances, speed
  samples, the end of movement and the first 16 idle frames. Includes
  straight moves and turns. TurnDiagnostics.log in this mod's
  folder keeps recent traces and starts over at 2 MiB. Disable after testing.
* Search TurnDiagnostics.log for Strafe to compare planned timing with
  actual game time, elapsed real time and ship, view and mesh travel in
  cells. Includes collisions, rebounds and 12 frames after stopping.
* Enable before firing a lance. Search GameLogFull.txt for "Lance #" to
  see the first endpoint and the point held when a target disappears.

Updating and removal
Close the game first. Keep a copy of Settings.xml if you want to retain your
preferences. Update the existing LargeShipGridFix entry and avoid duplicate
copies. To uninstall, remove it in ModFinder RT or delete the LargeShipGridFix
folder if installed manually.

Reporting a problem
Include the game and mod versions, hull size, heading, settings and steps to
reproduce. For movement issues, a screenshot of the preview helps. Relevant
log lines contain LargeShipGridFix in GameLogFull.txt, one folder above
UnityModManager. Review the log for personal information before sharing.
