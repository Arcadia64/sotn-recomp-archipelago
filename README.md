# SotN Archipelago for SymphonyRecomp

Castlevania: Symphony of the Night for [Archipelago](https://archipelago.gg), running on
[SymphonyRecomp](https://github.com/BlackLabelHQ/SymphonyRecomp) instead of BizHawk. No emulator, and your disc
doesn't get patched. The mod sets up your seed while the game runs.

It's based on fdelduque's SotN apworld, with the same items and locations, plus a shorter goal and optional traps.
Its logic doesn't expect movement tricks unless you turn them on (`tricks_in_logic`).

If you find a bug, please open an [issue](../../issues).

![The game with the map, item tracker and text client docked next to it](docs/images/screenshot.png)

## Requirements

- SymphonyRecomp v1.1.2p or newer, set up with your own US disc image (SLUS-00067)
- Archipelago 0.6.7 or newer
- The mod (`sotn-archipelago-mod.zip`) and the apworld (`sotn_recomp.apworld`) from the
  [latest release](../../releases/latest)

## Setup

**Mod:** drop `sotn-archipelago-mod.zip` into SymphonyRecomp's `mods` folder (don't unzip it). Start the game,
press F1, open Mods and enable Archipelago. To update, just replace the zip.

**APWorld:** double-click `sotn_recomp.apworld` or install it from the Archipelago Launcher. The game is called
"Symphony of the Night (Recomp)", so it won't conflict with the BizHawk version.

**YAML:** use `Symphony-of-the-Night-Recomp.yaml` from the release, or generate a template from the launcher. All
the options are explained in the file. The launcher also writes a few presets: starting with the movement relics
or the wolf relics, an open castle, the first castle only, and all bosses.

## Playing

Press F1, go to Archipelago > Connection, and enter the server, your slot name and the password if there is one.
After that it reconnects on its own when you start the game. Passwords aren't saved, so password rooms need a
manual connect.

Then start a new game or load your save. Each save is tied to its seed and the mod keeps a copy of the seed on
your PC, so you can keep playing offline. Everything syncs when you reconnect.

The goal is beating Dracula, or with `goal: defeat_richter`, beating Richter in the Castle Keep for a shorter game
(no inverted castle). With `all_bosses`, every boss has to be beaten too.

With DeathLink on, a death that comes from another player reloads your last save right after the death animation,
without the Game Over screen. "On death" in the Connection window changes that.

## AP items

Items for other players show up as AP badges, colored by how important they are:

| | |
|:-:|---|
| <img src="docs/images/ap-badge-progression.png" width="40" alt="Gold AP badge"> | **Progression**: someone needs it to progress |
| <img src="docs/images/ap-badge-useful.png" width="40" alt="Blue AP badge"> | **Useful**: helpful, but not required |
| <img src="docs/images/ap-badge-filler.png" width="40" alt="Grey AP badge"> | **Filler**: money, consumables, etc. |
| <img src="docs/images/ap-badge-trap.png" width="40" alt="Red AP badge"> | **Trap**: only with `disguise_traps` off. By default traps look like Progression |

Picking one up sends it to its owner. Your own items look like normal items, except traps.

20% of your filler becomes traps that go off on you when anyone finds them: Poison, Stone or Curse (`trap_types`).
`trap_percentage` changes the share, and 0 turns them off.

## In-game windows

Everything is under the Archipelago menu (F1), and the Connection window has buttons for the rest.

- **Map**: your locations on the castle map. Green is reachable now, red is blocked, grey is checked. Hover for
  names.
- **Items**: an item tracker with a checklist for the goal.
- **Text client**: chat, hints and commands like `!hint`.

The [SotN PopTracker pack](https://github.com/Michpem/SOTN-AP-MapTracker) also works.

## Compared to the BizHawk version

Both versions share their items and locations, and the PopTracker pack works with either. If you play on
BizHawk, fdelduque's version is the one to use. This one is for playing on SymphonyRecomp, and it adds a few
things along the way:

- Everything runs inside the recomp, with no separate client
- AP items are shown as colored badges
- A built-in map, item tracker and text client
- Offline play, with saves tied to their seed
- Reworded option names and some fixes (see the [changelog](CHANGELOG.md))
- A shorter goal (`goal: defeat_richter`), an all-bosses goal (`all_bosses`) and traps (`trap_percentage`)
- Logic without movement tricks by default (`tricks_in_logic` turns them on)

## What the mod changes

The mod only connects to the Archipelago server you enter. It keeps your last 10 seeds in `archipelago-seeds` in
the game folder and the names of items and locations in Archipelago's cache folder, stores its settings with the
recomp's own, and uses a few unused bytes in your save (which seed it belongs to and how many items you've received). It also turns off the recomp's built-in
randomizer while you're playing an AP seed. More detail in [how it works](docs/how-it-works.md).

## Troubleshooting

- If Archipelago isn't in the menu bar, check the Mods window. A red mark means it failed to build, and the console
  will say why.
- "InvalidGame" when connecting means the seed was made with the BizHawk apworld.
- For anything else, copy the log from the Connection window and open an issue. Please don't report bugs with this
  mod to SymphonyRecomp.

## Development

`mod/` is the mod (C#, compiled by the game), `apworld/sotn_recomp/` is the apworld, and `tools/` has the build
scripts and offline tests. See [TESTING.md](TESTING.md) and [how it works](docs/how-it-works.md).

## Credits

- fdelduque for the original SotN apworld, and Darvitz for the item and location groups
- BlackLabelHQ for SymphonyRecomp, and MottZilla and eldri7ch for its randomizer support
- Wild Mouse (sotn.io), MottZilla, eldri7ch, TalicZealot, Forat Negre, CRAZY4BLADES and the sotn-decomp
  contributors for the randomizer research all of this builds on
- Michpem and DorkmasterFlek for the PopTracker pack
- The Archipelago team

Made by Arcadia64 with help from Claude.

## License

MIT (the apworld keeps Archipelago's MIT license). No game data is included; you need your own copy of the game.
Not affiliated with Konami, BlackLabelHQ or Archipelago.
