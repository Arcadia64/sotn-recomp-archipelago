# How it works

There are two parts: the apworld, used when generating, and the mod, which runs in the game. Neither one touches
your disc.

## Generation

The apworld is fdelduque's SotN world with some fixes. After Archipelago places the items, the apworld works out
every change the original BizHawk patch would have made to the disc (item tables, relic spots, drops, option
tweaks). There's no patch file, and most of those changes aren't sent anywhere, because the mod can work them
out itself:

- which item is at each spot: the server tells the mod what's at each of your locations;
- option tweaks like skipping the prologue or the map colour: the mod has the bytes for each option value, taken
  from the apworld's own patch code when the mod is built.

What the mod can't work out is the seed's random rolls: enemy stats, drops, shop stock and prices, colours, music,
starting equipment and so on. Those go into the slot data, packed into one string. A seed without any of those
options sends only the options the mod or PopTracker reads.

The logic is written with Archipelago's Rule Builder. The mod has a copy of the rules for its map, also made when
the mod is built: this version's and the earlier ones'. The slot data has a short fingerprint of the rules, which
tells the mod which of them the seed was made with.

## In game

When you connect, the mod gets the slot data, what's at each of your locations, and any items sent to you. It
saves a copy in `archipelago-seeds` so you can play offline later.

SymphonyRecomp lets mods hook the game's functions. Every time a stage loads, the mod writes that stage's changes
into memory: the item placement, then the option tweaks, then the seed's rolls. The game ends up with the same
bytes the BizHawk patch would have put on the disc, and finds the seed's items where the vanilla ones would be.
Items for other players are swapped for a placeholder that's drawn as an AP badge. Picking one up sends the
check instead of giving you anything.

Seeds made with a version before 0.6 carry the whole patch and the logic in their slot data. The mod still reads
those.

Checks come from the game's own flags: items picked up, walls broken, boss kill times, the enemy list for
enemysanity, and Dracula or Richter for the goal. The mod reads them a few times a second and sends anything new, so nothing
gets lost if you played offline.

Items from other players are given one at a time, and only during normal gameplay (not in menus, cutscenes or
room transitions). The number already given is stored in your save, so loading an older save gets you everything
back.

The server doesn't send your own items back, so the mod compares the save with the locations you've checked: a relic
you don't have, a floor item that isn't picked up or an enemy whose item wasn't given is given again. Bosses, walls and
the shop still have their items in that save, so those aren't.

## Saves

The mod uses a few unused bytes in your save to store:
- which seed and slot the save belongs to;
- how many items you've received;
- whether you've reached the goal.

That's how a save always plays with its own seed, either from the server or from the offline copy. Traps that have
already gone off are counted in the offline copy, not the save, so loading an older save doesn't set them off again.

## The windows

- **Map:** location positions come from the game's stage data, reachability from the mod's copy of the logic and
  the seed's options, and explored rooms from the pause map.
- **Item tracker:** reads your save, or what the server says you've collected when you're not in game.
- **Text client:** shows the server's messages and your hints.

## What it touches

- Network: only the AP server you connect to. No downloads, updates or telemetry.
- Files:
  - `archipelago-seeds`: the last 10 seeds;
  - `%LOCALAPPDATA%\Archipelago\Cache\datapackage`: item and location names, shared with Archipelago's own clients;
  - the recomp's settings file (`interface.ini`, or `settings.json` from 1.0): its settings;
  - `mods\.cache`: the compiled mod.
- Your save: just the bytes listed above.
- It turns off the recomp's built-in randomizer while you play an AP seed, since that would overwrite your seed's
  items.
- It stores your current zone and room on the server for trackers, same as the BizHawk client.

## Testing

`tools/` has offline tests that check:
- the mod places items exactly like the original patch;
- what the mod builds from a seed (placement, option tweaks and rolls) is byte for byte the apworld's whole patch;
- the map's logic matches Archipelago's;
- every option generates;
- playing, dying and loading an older save loses no item and gives none twice;
- progression balancing doesn't break anything.

See [TESTING.md](../TESTING.md).
