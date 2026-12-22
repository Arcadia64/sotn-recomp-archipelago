"""The logic: which items it takes to reach each location (here) and to get from region to region (Regions.py).

The rules are written with Archipelago's Rule Builder, so they are data. The world resolves them for a slot's
options when generating, and tools/gen_logic_data.py writes the same rules into the mod
(mod/LogicData.g.cs), where the in-game map uses them to show what's in reach.

Only progression items can be in a rule: Archipelago doesn't count anything else as collected.
"""
from functools import cache
from typing import TYPE_CHECKING, Dict, FrozenSet, Iterable, List, NamedTuple, Optional, Tuple

from rule_builder.options import OptionFilter
from rule_builder.rules import And, False_, Filtered, Has, HasAll, HasAny, Or, Rule, True_
from worlds.generic.Rules import add_item_rule, forbid_item

from .Locations import (ABREV_TO_LOCATION, DEFEAT_RICHTER, ENEMY_LOCATIONS, INVERTED_LOCATIONS, KILL_DRACULA,
                        LOCATION_TO_ABREV, locations as LOCATIONS)
from .Options import (AllBosses, CavernsBackDoor, ColosseumBackDoor, EnemysanityNeedsFaerieScroll, NoLogic,
                      SOTNOptions, TricksInLogic, has_inverted_castle)
from .data.Constants import EXTENSIONS, RELIC_NAMES

if TYPE_CHECKING:
    from . import SotnWorld

# ---- Options the logic depends on ----

CAVERNS_DOOR_OPEN = [OptionFilter(CavernsBackDoor, CavernsBackDoor.option_closed, operator="ne")]
COLOSSEUM_DOOR_OPEN = [OptionFilter(ColosseumBackDoor, 1)]
NO_LOGIC = [OptionFilter(NoLogic, 1)]
TRICKS = [OptionFilter(TricksInLogic, 1)]

# ---- Ways of getting around ----

JEWEL = Has("Jewel of open")
MIST = Has("Form of mist")
LEAP_STONE = Has("Leap stone")
GRAVITY_BOOTS = Has("Gravity boots")
DEMON = Has("Demon card")            # the Demon familiar presses the switch in the Abandoned Mine
HOLY_SYMBOL = Has("Holy symbol")     # under water in the Caverns
MERMAN_STATUE = Has("Merman statue")  # calls the Caverns' ferryman
WOLF_AND_BAT = HasAll("Soul of wolf", "Soul of bat")  # opens the Castle Entrance's secret wall

TRANSFORMATION = HasAny("Soul of bat", "Soul of wolf", "Form of mist")
# Up and across anything: as a bat, or as mist that lasts.
FLIGHT = Has("Soul of bat") | HasAll("Form of mist", "Power of mist")
# Up a ledge: a second jump or a high jump is enough.
JUMP = HasAny("Leap stone", "Gravity boots") | FLIGHT
# Straight up from the floor, higher than a second jump reaches.
HIGH_JUMP = GRAVITY_BOOTS | FLIGHT
LEAP_OR_FLYING = LEAP_STONE | FLIGHT

# ---- Tricks (only with tricks_in_logic) ----
# After the Leap stone's second jump the Gravity boots work in mid-air, again and again, straight up or
# sideways: with the two, anything a bat reaches can be reached.
MID_AIR_HIGH_JUMPS = HasAll("Gravity boots", "Leap stone", options=TRICKS)
# The second jump ends in a dive kick, and a kick that lands on an enemy starts a new jump; or the gap is at
# the very edge of what a second jump covers.
LEAP_STONE_TRICK = Has("Leap stone", options=TRICKS)
# A high jump off each part of the Clock Tower's bridge before it falls; down the Caverns' waterfall and into
# its alcove with nothing but a high jump to steer.
GRAVITY_BOOTS_TRICK = Has("Gravity boots", options=TRICKS)

FLYING = FLIGHT | MID_AIR_HIGH_JUMPS
INVERTED = Has("Holy glasses") & FLYING
DRACULA = INVERTED & HasAll("Heart of vlad", "Rib of vlad", "Tooth of vlad", "Eye of vlad", "Ring of vlad")
# The Catacombs' dark spike corridor: as a bat finding the way by echo, or walking through in the Spike breaker.
SPIKES = HasAll("Soul of bat", "Echo of bat") | (Has("Spike breaker") & JUMP)
INVERTED_SPIKES = (Has("Soul of bat") | HasAll("Form of mist", "Power of mist")
                   | (Has("Spike breaker") & HasAny("Gravity boots", "Leap stone")))


def _each(rule: Rule, *spots: str) -> Dict[str, Rule]:
    return {spot: rule for spot in spots}


# Locations by their short name (Locations.py ABREV_TO_LOCATION); the ones not listed need nothing beyond
# reaching their region.
LOCATION_RULES: Dict[str, Rule] = {
    # Bosses
    "LIB_Life Vessel_boss": JUMP,            # Lesser Demon
    "NO2_Life Vessel_boss": TRANSFORMATION,  # Olrox

    # Enemies
    "CHI_Venus weed_enemy": DEMON,
    "LIB_Corpseweed_enemy": JUMP,            # out of reach from the floor in the Library
    "LIB_Flea armor_enemy": JUMP,
    "LIB_Lesser demon_enemy": JUMP,
    "NO2_Olrox_enemy": FLYING & TRANSFORMATION,
    "NO3_Gurkha_enemy": HIGH_JUMP,
    "NO4_Fishhead_enemy": HOLY_SYMBOL,
    "NO4_Killer fish_enemy": HOLY_SYMBOL,

    # Relics
    "Soul of bat": MIST & JUMP,
    "Fire of bat": FLYING,
    "Echo of bat": FLYING & TRANSFORMATION,
    "Power of wolf": FLYING,
    "Skill of wolf": HIGH_JUMP,
    "Gravity boots": FLYING,
    "Holy symbol": MERMAN_STATUE,
    "Bat card": HIGH_JUMP,
    # The ledge is too far for a second jump: a high jump from the stairs under it, or a kick off an enemy.
    "Faerie card": HIGH_JUMP | LEAP_STONE_TRICK,

    # ARE - Colosseum
    "ARE_Holy sword_7": HIGH_JUMP,

    # CAT - Catacombs
    **_each(SPIKES, "CAT_Library card_4", "CAT_Cross shuriken_11", "CAT_Cross shuriken_12", "CAT_Karma coin_13",
            "CAT_Karma coin_14", "CAT_Pork bun_15", "CAT_Spike breaker_16"),
    **_each(HIGH_JUMP, "CAT_Icebrand_1", "CAT_Heart Vessel_6", "CAT_Ballroom mask_7"),

    # CHI - Abandoned Mine
    **_each(DEMON, "CHI_Power of sire_0", "CHI_Ring of ares_4", "CHI_Barley tea_8", "CHI_Peanuts_9",
            "CHI_Peanuts_10", "CHI_Peanuts_11", "CHI_Peanuts_12", "CHI_Turkey_73307650"),

    # DAI - Royal Chapel
    # The vases on the ledges beside the stairs: a high jump from under each, or a second jump timed just right.
    **_each(HIGH_JUMP | LEAP_STONE_TRICK, "DAI_Ankh of life_0", "DAI_Morningstar_1", "DAI_Mystic pendant_4",
            "DAI_Magic missile_5", "DAI_Shuriken_6", "DAI_TNT_7", "DAI_Boomerang_8"),
    "DAI_Silver ring_2": HasAll("Form of mist", "Jewel of open", "Spike breaker"),

    # LIB - Long Library
    **_each(JUMP, "LIB_Stone mask_1", "LIB_Holy rod_2", "LIB_Takemitsu_5", "LIB_Onyx_6", "LIB_Frankfurter_7",
            "LIB_Topaz circlet_10"),
    **_each(HIGH_JUMP | LEAP_STONE_TRICK, "LIB_Potion_8", "LIB_Antivenom_9"),  # the Faerie card's room

    # NO0 - Marble Gallery
    **_each(HIGH_JUMP, "NO0_Hammer_12", "NO0_Str. potion_13"),
    # Upstream asked for the Jewel of open instead of a jump when the Colosseum's back door is open: either does.
    "NO0_Life Vessel_0": JUMP | Filtered(JEWEL, options=COLOSSEUM_DOOR_OPEN),
    **_each(FLYING, "NO0_Life apple_3", "NO0_Hammer_4", "NO0_Potion_5"),
    **_each(JEWEL, "NO0_Library card_10", "NO0_Attack potion_11"),
    # Under the clock room, whose statue the Stopwatch opens: the Cube of zoe makes candles drop one. (Upstream
    # also let the way to the inverted castle stand in for the Cube.)
    **_each(Has("Cube of zoe") & JUMP,
            "NO0_Alucart shield_1", "NO0_Heart Vessel_2", "NO0_Alucart mail_6", "NO0_Alucart sword_7"),
    **_each(HasAll("Silver ring", "Gold ring"), "NO0_Life Vessel_8", "NO0_Heart Vessel_9"),

    # NO1 - Outer Wall
    "NO1_Garnet_3": JUMP,

    # NO3 - Castle Entrance
    "NO3_Life Vessel_8": FLYING,
    # The ledge right under the ceiling, with exactly Alucard's height above it: flown onto. A Gravity boots jump
    # from the floor hits the ceiling one pixel short of it. (Upstream had the Gravity boots here; sotn.io and the
    # PopTracker pack have flying.)
    "NO3_Holy mail_5": FLYING,
    "NO3_Life Vessel_6": JEWEL | True_(options=CAVERNS_DOOR_OPEN),
    **_each(WOLF_AND_BAT, "NO3_Life apple_2", "NP3_Jewel sword_9"),

    # NO4 - Underground Caverns
    **_each(HOLY_SYMBOL, "NO4_Antivenom_4", "NO4_Life Vessel_5", "NO4_Knuckle duster_23", "NO4_Life Vessel_24",
            "NO4_Nunchaku_36"),
    "NO4_Herald shield_7": LEAP_OR_FLYING,
    "NO4_Zircon_9": JUMP,
    # The alcove over the water the ferryman crosses. (Upstream also took mid-air high jumps; sotn.io and the
    # PopTracker pack don't.)
    "NO4_Onyx_22": MERMAN_STATUE | FLIGHT,
    "NO4_Elixir_25": HOLY_SYMBOL & MERMAN_STATUE,
    **_each(LEAP_OR_FLYING, "NO4_Life Vessel_28", "NO4_Heart Vessel_29"),
    # The alcove behind the waterfall, far above any floor: flown to, or dropped into from the top of the falls.
    "NO4_Secret boots_31": LEAP_OR_FLYING | GRAVITY_BOOTS_TRICK,
    # A notch half-way down the waterfall's left wall, only passed while falling from the top: a second jump
    # gets across to that wall first, and without one the fall has to be steered there. (Upstream had no rule.)
    "NO4_Shiitake_32": LEAP_OR_FLYING | True_(options=TRICKS),
    "NO4_Toadstool_33": JUMP,

    # NZ1 - Clock Tower
    # On top of the columns over the bridge: a high jump, or kicks off the enemies there.
    **_each(HIGH_JUMP | True_(options=TRICKS), "NZ1_Bekatowa_7", "NZ1_Shaman shield_8", "NZ1_Ice mail_9"),

    # TOP - Castle Keep
    **_each(JUMP, "TOP_Turquoise_0", "TOP_Turkey_1"),
    # The attic over the save room: the lift goes up to the save room for anyone, and the shaft above it has
    # ledges a second jump apart. (Upstream had it with the top of the Keep, which takes flying.)
    "TOP_Falchion_12": JUMP,

    # RCAT - Floating Catacombs
    **_each(INVERTED_SPIKES, "RCAT_Resist thunder_2", "RCAT_Resist fire_3", "RCAT_Karma coin_4", "RCAT_Karma coin_5",
            "RCAT_Red bean bun_6", "RCAT_Elixir_7", "RCAT_Library card_8"),

    # RCHI - Cave
    **_each(DEMON, "RCHI_Power of sire_0", "RCHI_Life apple_1"),

    # RDAI - Anti-Chapel
    "RDAI_Twilight cloak_16": MIST & HasAny("Spike breaker", "Power of mist"),

    # RLIB - Forbidden Library
    "RLIB_Staurolite_8": MIST,

    # RNO0 - Black Marble Gallery
    "RNO0_Meal ticket_9": JEWEL,
    "RNO0_Heart refresh_11": DRACULA,
    # Under the inverted clock room, as in the castle (upstream had no rule here).
    **_each(Has("Cube of zoe"), "RNO0_Resist dark_5", "RNO0_Resist holy_6", "RNO0_Resist thunder_7",
            "RNO0_Resist fire_8"),

    # RNO1 - Reverse Outer Wall
    **_each(MIST, "RNO1_Shotel_1", "RNO1_Hammer_2"),

    # RNO2 - Death Wing's Lair
    **_each(TRANSFORMATION, "RNO2_Heart Vessel_11", "Rib of vlad"),

    # RNO3 - Reverse Entrance
    **_each(WOLF_AND_BAT, "RNO3_Zircon_4", "RNO3_Opal_5", "RNO3_Beryl circlet_6"),

    # RNO4 - Reverse Caverns
    **_each(GRAVITY_BOOTS, "RNO4_Life Vessel_6", "RNO4_Potion_8"),
    "RNO4_Bat pentagram_5": HasAny("Leap stone", "Soul of bat"),
    "RNO4_Heart Vessel_7": HasAll("Gravity boots", "Holy symbol"),
    # Behind the inverted waterfall: mist doesn't get there (upstream had no rule here).
    "RNO4_Osafune katana_26": Has("Soul of bat") | MID_AIR_HIGH_JUMPS,
}

# ---- Bosses (all_bosses) ----

TIME_ATTACK_RECORDS = 0x03CA28  # the game's time attack records, four bytes each: a boss's is written when it dies


class Boss(NamedTuple):
    name: str
    spot: str    # where its reward is: the boss is in that location's region, and takes what the location takes
    record: int  # its time attack record, which is how the mod knows it's beaten

    @property
    def event(self) -> str:
        """The event location that stands for beating it."""
        return f"Defeat {self.name}"

    @property
    def defeated(self) -> str:
        """The event item at that location."""
        return f"{self.name} defeated"

    @property
    def inverted(self) -> bool:
        return ABREV_TO_LOCATION[self.spot] in INVERTED_LOCATIONS


def _boss(name: str, spot: str, record: Optional[int] = None) -> Boss:
    if record is None:  # a boss drop's location has the address of the record
        record = (LOCATIONS[ABREV_TO_LOCATION[spot]]["kill_time"] - TIME_ATTACK_RECORDS) // 4
    return Boss(name, spot, record)


BOSSES: List[Boss] = [
    _boss("Slogra and Gaibon", "NZ0_Life Vessel_boss"),
    _boss("Doppleganger 10", "NO1_Life Vessel_boss"),
    _boss("Lesser Demon", "LIB_Life Vessel_boss"),
    _boss("Karasuman", "NZ1_Life Vessel_boss"),
    _boss("Hippogryph", "DAI_Life Vessel_boss"),
    _boss("Minotaur and Werewolf", "ARE_Life Vessel_boss"),
    _boss("Olrox", "NO2_Life Vessel_boss"),
    _boss("Scylla", "NO4_Life Vessel_boss"),
    _boss("Succubus", "NO4_Gold ring_10", record=9),
    _boss("Cerberus", "CHI_Life Vessel_boss"),
    _boss("Granfaloon", "CAT_Life Vessel_boss"),
    _boss("Darkwing Bat", "Ring of vlad"),
    _boss("Akmodan II", "Rib of vlad"),
    _boss("Medusa", "Heart of vlad"),
    _boss("The Creature", "Tooth of vlad"),
    _boss("Death", "Eye of vlad"),
    _boss("Trio", "RARE_Life Vessel_8"),
    _boss("Beelzebub", "RNZ0_Life Vessel_boss"),
    _boss("Doppleganger 40", "RNO4_Life Vessel_boss"),
    _boss("Galamoth", "RCAT_Life Vessel_boss"),
]


def _all_bosses(inverted_castle: bool) -> Rule:
    """Every boss of the seed's castles beaten, with all_bosses; nothing without it."""
    return HasAll(*[boss.defeated for boss in BOSSES if inverted_castle or not boss.inverted],
                  options=[OptionFilter(AllBosses, 1)], filtered_resolution=True)


# The goal's event location, and with all_bosses an event for each boss.
GOAL_RULES: Dict[str, Rule] = {
    KILL_DRACULA: DRACULA & _all_bosses(True),
    DEFEAT_RICHTER: _all_bosses(False),
    **{boss.event: LOCATION_RULES.get(boss.spot, True_()) for boss in BOSSES},
}

# With enemysanity_needs_faerie_scroll, every enemy location also needs the Faerie scroll.
ENEMY_SCROLL = Has("Faerie scroll", options=[OptionFilter(EnemysanityNeedsFaerieScroll, 1)], filtered_resolution=True)

_unknown = [spot for spot in LOCATION_RULES if spot not in ABREV_TO_LOCATION]
assert not _unknown, f"rules for locations that don't exist: {_unknown}"


def with_options(rule: Rule, when: Iterable[OptionFilter] = ()) -> Rule:
    """A rule as the seed uses it: nothing is needed with no_logic, and a connection that's only there with
    some options (`when`) can't be used without them."""
    rule = rule | NO_LOGIC
    return Filtered(rule, options=when) if when else rule


@cache
def location_rule(name: str) -> Rule:
    """What it takes to reach a location from inside its region."""
    rule = LOCATION_RULES.get(LOCATION_TO_ABREV.get(name, name), GOAL_RULES.get(name))
    if rule is None:
        rule = True_()
    if name in ENEMY_LOCATIONS:
        rule = rule & ENEMY_SCROLL
    return with_options(rule)


# One way to satisfy a rule: ("item", name) for each item needed, and ("option", option name, operator, value)
# for each option test the seed has to pass.
Alternative = FrozenSet[Tuple]
_OPPOSITE = {"eq": "ne", "ne": "eq", "gt": "le", "le": "gt", "lt": "ge", "ge": "lt"}
_OPTION_NAMES = {option: name for name, option in SOTNOptions.type_hints.items()}


def alternatives(rule: Rule) -> FrozenSet[Alternative]:
    """A rule as every way to satisfy it: it holds if the player has all the items of any one alternative, in
    a seed that passes that alternative's option tests. None = never; an empty one = always. This is the form
    the mod's map gets the rules in (tools/gen_logic_data.py), and what logic_fingerprint hashes."""
    if isinstance(rule, True_):
        ways = frozenset({frozenset()})
    elif isinstance(rule, False_):
        ways = frozenset()
    elif isinstance(rule, Has) and rule.count == 1:
        ways = frozenset({frozenset({("item", rule.item_name)})})
    elif isinstance(rule, HasAll):
        ways = frozenset({frozenset(("item", name) for name in rule.item_names)})
    elif isinstance(rule, HasAny):
        ways = frozenset(frozenset({("item", name)}) for name in rule.item_names)
    elif isinstance(rule, And):
        ways = frozenset({frozenset()})
        for child in rule.children:
            ways = frozenset(a | b for a in ways for b in alternatives(child))
    elif isinstance(rule, Or):
        ways = frozenset(way for child in rule.children for way in alternatives(child))
    elif isinstance(rule, Filtered):
        ways = alternatives(rule.child)
    else:
        raise ValueError(f"rule {rule} can't be written as alternatives")

    tests = frozenset(("option", _OPTION_NAMES[o.option], o.operator, int(o.value)) for o in rule.options)
    if tests:
        ways = frozenset(way | tests for way in ways)
        if rule.filtered_resolution:  # also holds in a seed that fails any of the tests
            ways |= frozenset(frozenset({(kind, name, _OPPOSITE[operator], value)})
                              for kind, name, operator, value in tests)
    # An alternative that needs everything another does, and more, adds nothing.
    return frozenset(way for way in ways if not any(other < way for other in ways))


def spots_in_seed(options: SOTNOptions) -> set:
    """The item_pool's spots this seed has, by short name: with goal defeat_richter, none of the inverted castle's."""
    spots = set(EXTENSIONS[options.item_pool.value])
    if not has_inverted_castle(options):
        spots = {spot for spot in spots if ABREV_TO_LOCATION[spot] not in INVERTED_LOCATIONS}
    return spots


# Spots whose item can be left behind for good: a boss's drop is gone once you leave the room (the boss
# doesn't come back), and an item that falls out of a breakable wall or vase ("despawn") can be missed.
# Where the check is sent when the boss dies or the wall breaks, another player's item there is safe, but one
# of this player's own has to be picked up; where it's sent on pickup, nobody's is safe. Progression there
# could make a seed unbeatable.
MISSABLE_LOCATIONS = {name: bool(data.get("boss") or "break_flag" in data)
                      for name, data in LOCATIONS.items() if data.get("boss") or data.get("despawn")}

BOSS_DROPS = ["NZ0_Life Vessel_boss", "NO1_Life Vessel_boss", "LIB_Life Vessel_boss", "NZ1_Life Vessel_boss",
              "DAI_Life Vessel_boss", "ARE_Life Vessel_boss", "NO2_Life Vessel_boss", "NO4_Life Vessel_boss",
              "CHI_Life Vessel_boss", "CAT_Life Vessel_boss", "RNO4_Life Vessel_boss", "RCAT_Life Vessel_boss",
              "RNZ0_Life Vessel_boss"]

# Spots the game can't show a relic at: items placed without an offset, and the Abandoned Mine's turkey.
NO_RELICS = ["NO1_Pot roast_77699032", "NO3_Pot roast_79337332", "NO3_Turkey_79340208", "NZ1_Bwaka knife_89601956",
             "NZ1_Pot roast_89601948", "NZ1_Shuriken_89601952", "NZ1_TNT_89601960", "RNO1_Dim sum set_84398220",
             "RNO3_Pot roast_85880396", "RNZ1_Bwaka knife_94094164", "RNZ1_Pot roast_94094156",
             "RNZ1_Shuriken_94094160", "RNZ1_TNT_94094168", "CHI_Turkey_73307650"]

# Spots that can't hold a vessel: those, and the relics of Vlad, the Jewel of open, the Trio's drop and the
# Holy glasses.
NO_VESSELS = NO_RELICS + ["Heart of vlad", "Tooth of vlad", "Rib of vlad", "Ring of vlad", "Eye of vlad",
                          "Jewel of open", "RARE_Life Vessel_8", "CEN_Holy glasses_72803176"]


def set_rules(world: "SotnWorld") -> None:
    """Every location's access rule, and which items can't go where."""
    for location in world.multiworld.get_locations(world.player):
        world.set_rule(location, location_rule(location.name))
    set_item_rules(world)


def set_item_rules(world: "SotnWorld") -> None:
    multiworld, player, options = world.multiworld, world.player, world.options
    spots = spots_in_seed(options)
    left_out = frozenset() if has_inverted_castle(options) else INVERTED_LOCATIONS

    # No relics on boss drops
    if options.boss_drops.value:
        for spot in BOSS_DROPS:
            if ABREV_TO_LOCATION[spot] in left_out:
                continue
            location = multiworld.get_location(ABREV_TO_LOCATION[spot], player)
            for relic in RELIC_NAMES:
                forbid_item(location, relic, player)

    # No progression where it can be left behind for good
    for name, checked_before_pickup in MISSABLE_LOCATIONS.items():
        try:
            location = multiworld.get_location(name, player)
        except KeyError:
            continue  # not in this slot's pool
        if checked_before_pickup:
            add_item_rule(location, lambda item: not (item.player == player and item.advancement))
        else:
            add_item_rule(location, lambda item: not item.advancement)

    # Vessels can be on gold ring, but cause some weird visual glitches
    for spot in ["NO4_Gold ring_10"] + [spot for spot in NO_VESSELS if spot in spots]:
        location = multiworld.get_location(ABREV_TO_LOCATION[spot], player)
        forbid_item(location, "Heart Vessel", player)
        forbid_item(location, "Life Vessel", player)

    for spot in NO_RELICS:
        if spot in spots:
            location = multiworld.get_location(ABREV_TO_LOCATION[spot], player)
            for relic in RELIC_NAMES:
                forbid_item(location, relic, player)
    # TODO Jewel might need some restrictions Green tea RCHI too
