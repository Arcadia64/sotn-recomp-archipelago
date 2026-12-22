# Changelog

## 0.6.2

Test build. Made for SymphonyRecomp v1.2.0p. v1.1.2p still works. Needs Archipelago 0.6.7 or newer.

- Loading an older save (after dying, for example) gives back your own items you had found since: relics, items from the floor and from enemysanity. A boss, wall or shop still has its item in that save
- Checks made while the connection was down are sent when it's back, even if you died before saving
- The mod uses about an eighth of the time per frame it did with its windows open, and much less with them closed
- Names of items and locations are kept on your PC, in the cache Archipelago's own clients use, instead of downloaded on every connection
- Slot data is half the size for a default seed: only the options the mod and PopTracker read
- Logic fix: Corpseweed in the Long Library takes a jump (Leap stone, Gravity boots or flying)
- `Anti-Chapel Tower 3 - Bottom Item` had two spaces in its name
- The options for enemy drops, candle drops and shop stock say they aren't checks
- Seeds made with 0.5 or later still work with this mod. For seeds made with this apworld, update the mod

## 0.6.1

Test build. Made for SymphonyRecomp v1.2.0p. v1.1.2p still works. Needs Archipelago 0.6.7 or newer.

- Logic fixes: the Entrance's attic above the mermans (Holy mail) needs flying, not the Gravity boots; the upper item in the Caverns' waterfall (Shiitake) needs the Leap stone or flying, or nothing with `tricks_in_logic`; the alcove in the Caverns' ice area (Onyx) doesn't take mid-air Gravity boots jumps; the Clock Tower past the bridge is in reach from the Castle Keep with the Gravity boots
- Seeds made with 0.6.0 keep their map logic with this mod, which now has the rules of earlier versions too. For seeds made with this apworld, update the mod

## 0.6.0

Test build. Made for SymphonyRecomp v1.2.0p. v1.1.2p still works. Needs Archipelago 0.6.7 or newer.

- New `tricks_in_logic` option, off by default: the logic no longer expects mid-air Gravity boots jumps, dive kicks off enemies or the Clock Tower bridge with only the Gravity boots. Flying means Soul of bat, or Form of mist with Power of mist. Turn it on for fdelduque's logic
- Logic fixes: the items under the clock room always need the Cube of zoe, and so do the four under the inverted one; the Osafune katana can't be reached as mist; the Life Vessel left of the clock room is in reach with a jump when the Colosseum's back door is open; the Castle Keep's attic over the save room (Falchion) is in reach with the Leap stone or the Gravity boots
- New `all_bosses` option: the goal also takes every boss of the castles in your seed. The Items window counts them
- Presets: "Generate Template Options" now also writes a start with the movement relics, a start with the wolf relics (both after sotn.io's presets), an open castle, the first castle only, and all bosses
- New "On death" setting in the Connection window: reload your save right after the death animation, without the Game Over screen. On for DeathLink deaths by default
- A DeathLink that arrives while you're dying or loading no longer kills you again once you're back
- Slot data is much smaller: about 1.4 KB for a default seed instead of 34 KB. A seed sends only its random rolls now, and the mod works out item placement and option tweaks itself
- The logic is written with Archipelago's Rule Builder, and the map uses the mod's own copy of it
- Fixed the apworld's manifest. It's now packaged with Archipelago's Build APWorlds
- Shorter text in all the windows
- Seeds made with 0.5 still work with this mod. Seeds made with this apworld need this mod

## 0.5.4

Made for SymphonyRecomp v1.2.0p. v1.1.2p still works.

- The Server box takes `/connect address` as a room's page gives it, and an address it can't read shows an error instead of staying on "Connecting..."
- If part of the mod fails during play, the rest keeps running and the error goes in the log
- The log has a Copy button
- Fixed the `Weapon 1H` and `Weapon 2H` item groups: 17 weapons were in the wrong one
- Fixed the mod not loading on SymphonyRecomp v1.2
- Windows you had docked stay docked after updating SymphonyRecomp to v1.2
- With no layout saved yet, the map, items and text client start docked on the right of the game picture, and the Connection window floats

## 0.5.3

- Stable release of the 0.5 test builds
- The setup docs now ask for SymphonyRecomp v1.1.2p or newer

## 0.5.2

- Fixed the mod not loading on SymphonyRecomp v1.1

## 0.5.1

- Traps are on by default: `trap_percentage` is now 20
- `boss_drops`, `skip_prologue`, `infinite_wing_smash` and `heal_at_save_rooms` are on by default
- Fixed solo `key_items` seeds with boss drops on sometimes failing to generate

## 0.5.0

Test build of the Richter goal and traps.

- New goal `defeat_richter`: a shorter game that ends by beating or saving Richter
- New traps: `trap_percentage` and `trap_types` turn some filler into Poison, Stone and Curse traps (off by default)
- New `disguise_traps` (on by default): traps look like progression items until picked up
- 25+ items arriving at once now share one popup; key items and traps keep their own
- Works with SymphonyRecomp 1.0 (also builds on v0.5.1b, but hasn't been played there yet)
- `starting_area`: sotn.io's fixes for Royal Chapel and Castle Keep starts

## 0.3.3

- Docked windows now actually come back docked after restarting the game (in 0.3.2 they came back floating together)

## 0.3.2

- Docked windows stay where you put them after restarting the game
- Right-click an item you don't have (Items) or a location (Map) to ask for a hint

## 0.3.1

- Map: your position updates right after using a warp room, instead of when you leave the room

## 0.3.0

First public test build.

- Runs on SymphonyRecomp; based on fdelduque's SotN apworld 0.8.16.1
- Places your seed while the game runs, with no patching
- AP items show as colored badges by importance
- Saves are tied to their seed and work offline
- In-game map, item tracker and text client
- DeathLink and all the original options, with clearer names
- Fixed:
  - items lost to progression balancing
  - a crash from certain enemy drops
  - missing powerful items
  - key items placed in spots where they could be missed
  - enemy stat text overlapping
  - Dracula's second form ignoring difficulty
  - some wrong enemy stats
  - starting gear that could include key items
  - start_inventory_from_pool
