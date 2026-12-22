"""The castle's regions, the connections between them, and which region each location is in.

Like the location rules (Rules.py), the connections are data: the world builds its regions from them, and
tools/gen_logic_data.py writes them into the mod for its map.
"""
import hashlib
import json
from functools import cache
from typing import TYPE_CHECKING, Iterable, List, NamedTuple, Optional

from BaseClasses import Region
from rule_builder.options import OptionFilter
from rule_builder.rules import HasAll, Rule, True_

from .Locations import SotnLocation, locations, ZONE, LOCATION_TO_ABREV, KILL_DRACULA, DEFEAT_RICHTER
from .Options import has_inverted_castle
from .Locations import ABREV_TO_LOCATION
from .Rules import (BOSSES, CAVERNS_DOOR_OPEN, COLOSSEUM_DOOR_OPEN, DRACULA, FLYING, GRAVITY_BOOTS_TRICK, HIGH_JUMP,
                    INVERTED, JEWEL, JUMP, LEAP_OR_FLYING, alternatives, location_rule, with_options)
from .data.Constants import EXTENSIONS
from .data.Zones import INVERTED_ZONES

if TYPE_CHECKING:
    from . import SotnWorld

START = "Menu"

# Regions, by the zone number (data/Zones.py ZONE) of the locations in them. Olrox's Quarters, the Underground
# Caverns, the Clock Tower and the Castle Keep are each split into parts (32-40).
REGIONS = {
    1: "Colosseum",
    2: "Catacombs",
    3: "Center Cube",
    4: "Abandoned Mine",
    5: "Royal Chapel",
    7: "Long Library",
    8: "Marble Gallery",
    9: "Outer Wall",
    11: "Castle Entrance",
    14: "Alchemy Laboratory",
    18: "Reverse Colosseum",
    19: "Floating Catacombs",
    20: "Reverse Center Cube",
    21: "Cave",
    22: "Anti-Chapel",
    23: "Forbidden Library",
    24: "Black Marble Gallery",
    25: "Reverse Outer Wall",
    26: "Death Wing's Lair",
    27: "Reverse Entrance",
    28: "Reverse Caverns",
    29: "Necromancy Laboratory",
    30: "Reverse Clock Tower",
    31: "Reverse Castle Keep",
    32: "Lower Underground Caverns",
    33: "Upper Underground Caverns",
    34: "Succubus Underground Caverns",
    35: "Lower Olrox's Quarters",
    36: "Upper Olrox's Quarters",
    37: "Lower Clock Tower",
    38: "Upper Clock Tower",
    39: "Lower Castle Keep",
    40: "Upper Castle Keep",
}

# The inverted castle's regions: not in a seed with goal defeat_richter.
INVERTED_REGIONS = range(18, 32)


class Connection(NamedTuple):
    """A way from one region to another: what it takes (`rule`), and the options it's only there with (`when`)."""
    source: str
    target: str
    rule: Rule = True_()
    when: Iterable[OptionFilter] = ()


CONNECTIONS: List[Connection] = [
    Connection(START, "Castle Entrance"),

    Connection("Castle Entrance", "Alchemy Laboratory"),
    Connection("Castle Entrance", "Lower Underground Caverns", when=CAVERNS_DOOR_OPEN),

    Connection("Alchemy Laboratory", "Marble Gallery"),
    Connection("Alchemy Laboratory", "Royal Chapel", JEWEL),

    Connection("Marble Gallery", "Lower Olrox's Quarters", JUMP),
    Connection("Marble Gallery", "Center Cube", HasAll("Gold ring", "Silver ring")),
    Connection("Marble Gallery", "Upper Underground Caverns", JEWEL),
    Connection("Marble Gallery", "Outer Wall"),

    Connection("Outer Wall", "Long Library"),
    Connection("Outer Wall", "Lower Clock Tower"),

    # Over the bridge that falls away underfoot: a second jump clears each part.
    Connection("Lower Clock Tower", "Upper Clock Tower", LEAP_OR_FLYING | GRAVITY_BOOTS_TRICK),
    Connection("Upper Clock Tower", "Lower Castle Keep"),
    Connection("Lower Castle Keep", "Upper Castle Keep", FLYING),
    # The Clock Tower's door is a floor up from where the Royal Chapel comes in: a high jump up the narrow shaft
    # over the moving platforms. It opens on the far side of the bridge.
    Connection("Lower Castle Keep", "Upper Clock Tower", HIGH_JUMP),
    Connection("Upper Castle Keep", "Reverse Castle Keep", INVERTED),
    Connection("Lower Castle Keep", "Royal Chapel"),

    Connection("Royal Chapel", "Colosseum", when=COLOSSEUM_DOOR_OPEN),
    Connection("Royal Chapel", "Lower Castle Keep"),

    Connection("Lower Underground Caverns", "Upper Underground Caverns", FLYING),

    Connection("Lower Olrox's Quarters", "Colosseum"),
    Connection("Lower Olrox's Quarters", "Royal Chapel"),
    Connection("Lower Olrox's Quarters", "Upper Olrox's Quarters", FLYING),

    Connection("Colosseum", "Royal Chapel"),
    Connection("Colosseum", "Lower Olrox's Quarters"),

    Connection("Upper Olrox's Quarters", "Lower Olrox's Quarters"),

    Connection("Upper Underground Caverns", "Lower Underground Caverns"),
    Connection("Upper Underground Caverns", "Succubus Underground Caverns", FLYING),
    Connection("Upper Underground Caverns", "Abandoned Mine", LEAP_OR_FLYING),

    Connection("Abandoned Mine", "Catacombs"),

    # The whole inverted castle is open from its Keep; Dracula waits in its centre.
    *[Connection("Reverse Castle Keep", name, DRACULA if name == "Reverse Center Cube" else True_())
      for number, name in REGIONS.items() if number in INVERTED_REGIONS and name != "Reverse Castle Keep"],
]

_BOSS_ROOMS = {
    "DRE": "Upper Underground Caverns",   # Nightmare (the Succubus)
    "BO0": "Upper Olrox's Quarters",      # Olrox
    "BO1": "Catacombs",                   # Legion
    "BO2": "Colosseum",                   # Werewolf & Minotaur
    "BO3": "Upper Underground Caverns",   # Scylla
    "BO4": "Outer Wall",                  # Doppleganger 10
    "BO5": "Royal Chapel",                # Hippogryph
    "BO7": "Abandoned Mine",              # Cerberus
    "RBO0": "Reverse Colosseum",          # Trio
    "RBO1": "Necromancy Laboratory",      # Beezlebub
    "RBO2": "Cave",                       # Death
    "RBO3": "Anti-Chapel",                # Medusa
    "RBO4": "Reverse Outer Wall",         # Creature
    "RBO5": "Reverse Caverns",            # Doppleganger 40
    "RBO7": "Death Wing's Lair",          # Akmodan II
    "RBO8": "Floating Catacombs",         # Galamoth
}
_ZONE_REGIONS = {ZONE[key]: region for key, region in _BOSS_ROOMS.items()}
_ZONE_REGIONS[ZONE["NP3"]] = "Castle Entrance"  # the Castle Entrance after visiting the Alchemy Laboratory

_LOWER_OLROX = {"NO2_Broadsword_4", "NO2_Onyx_5", "NO2_Cheese_6", "NO2_Spectral sword_enemy", "NO2_Blade_enemy",
                "NO2_Hammer_enemy"}
_LOWER_CAVERNS = {"NO4_Shiitake_35", "NO4_Life Vessel_6", "Merman statue", "NO4_Frozen shade_enemy"}
_LOWER_CLOCK_TOWER = {"NZ1_Pentagram_1", "NZ1_Magic missile_0"}
_LOWER_KEEP = {"TOP_Tyrfing_3", "TOP_Turquoise_0", "TOP_Turkey_1", "TOP_Falchion_12", "Leap stone"}


def region_of(name: str, inverted_castle: bool = True) -> Optional[str]:
    """The region a location is in; None if it's only in the inverted castle and the seed doesn't have one."""
    spot = LOCATION_TO_ABREV[name]
    for zone in locations[name]["zones"]:
        if zone in INVERTED_ZONES and not inverted_castle:
            continue
        if zone == ZONE["NO2"]:
            return "Lower Olrox's Quarters" if spot in _LOWER_OLROX else "Upper Olrox's Quarters"
        if zone == ZONE["NO4"]:
            if spot in _LOWER_CAVERNS:
                return "Lower Underground Caverns"
            return "Succubus Underground Caverns" if "Succubus" in name else "Upper Underground Caverns"
        if zone == ZONE["NZ1"]:
            return "Lower Clock Tower" if spot in _LOWER_CLOCK_TOWER else "Upper Clock Tower"
        if zone == ZONE["TOP"]:
            return "Lower Castle Keep" if spot in _LOWER_KEEP else "Upper Castle Keep"
        return _ZONE_REGIONS.get(zone) or REGIONS[zone]
    return None


def goal_location(inverted_castle: bool) -> tuple:
    """(event location, its region): Dracula, or Richter in the room past the Upper Castle Keep's stairs."""
    return (KILL_DRACULA, "Reverse Center Cube") if inverted_castle else (DEFEAT_RICHTER, "Upper Castle Keep")


@cache
def logic_fingerprint() -> str:
    """A short hash of all the logic. It goes in slot data, and the mod has the one its copy of the rules was
    made from (mod/LogicData.g.cs): if they differ, the mod's map doesn't claim to know what's in reach."""
    def plain(rule: Rule) -> list:
        return sorted(sorted(map(list, way)) for way in alternatives(rule))

    logic = [[c.source, c.target, plain(with_options(c.rule, c.when))] for c in CONNECTIONS]
    logic += [[data["ap_id"], region_of(name), plain(location_rule(name))] for name, data in locations.items()]
    return hashlib.sha1(json.dumps(logic).encode()).hexdigest()[:12]


def create_regions(world: "SotnWorld") -> None:
    multiworld, player, options = world.multiworld, world.player, world.options
    inverted_castle = has_inverted_castle(options)

    regions = {START: Region(START, player, multiworld)}
    for number, name in REGIONS.items():
        if inverted_castle or number not in INVERTED_REGIONS:
            regions[name] = Region(name, player, multiworld)

    for connection in CONNECTIONS:
        if connection.source in regions and connection.target in regions:
            # Not created when its rule can never hold with this seed's options.
            world.create_entrance(regions[connection.source], regions[connection.target],
                                  with_options(connection.rule, connection.when))

    pool = EXTENSIONS[options.item_pool.value]
    for name, data in locations.items():
        region_name = region_of(name, inverted_castle)
        if region_name is None:
            continue
        if (LOCATION_TO_ABREV[name] in pool or (options.boss_drops.value and data.get("boss"))
                or (options.enemysanity.value and data.get("enemy"))):
            region = regions[region_name]
            region.locations.append(SotnLocation(player, name, data["ap_id"], region))

    goal, goal_region = goal_location(inverted_castle)
    regions[goal_region].locations.append(SotnLocation(player, goal, None, regions[goal_region]))

    # all_bosses: an event for each boss, where its reward is.
    if options.all_bosses.value:
        for boss in BOSSES:
            region_name = region_of(ABREV_TO_LOCATION[boss.spot], inverted_castle)
            if region_name is not None:
                regions[region_name].locations.append(SotnLocation(player, boss.event, None, regions[region_name]))

    multiworld.regions += regions.values()
