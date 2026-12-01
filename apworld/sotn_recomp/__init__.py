from typing import ClassVar, Dict, Tuple, Any, List

import typing, os
from worlds.AutoWorld import WebWorld, World
from BaseClasses import Tutorial, MultiWorld, ItemClassification, Item
from Options import AssembleOptions

from .Items import SotnItem, items, relic_table, item_id_to_name, JUNK_ITEMS, swap_in_powerful
from .Locations import locations, SotnLocation, KILL_DRACULA, DEFEAT_RICHTER, INVERTED_RELICS
from .Regions import create_regions, logic_fingerprint
from .Rules import BOSSES, set_rules
from .Options import SOTNOptions, StartingArea, has_inverted_castle, sotn_option_groups
from .Rom import SotnPatchData, write_tokens
from .Recomp import recomp_payload
from .Groups import ITEM_GROUPS, LOCATION_GROUPS
from .data.Constants import GAME_NAME


# Thanks for Fuzzy for Archipelago Manual it all started there
# Thanks for Wild Mouse for it´s randomizer and a lot of stuff over here
# Thanks for TalicZealot with a lot of rom addresses
# Thanks for all decomp folks
# I wish I have discovered most of those earlier, would save me a lot of RAM searches
# Thanks for all the help from the folks at Long Library and AP Discords.

class SotnWeb(WebWorld):
    setup = Tutorial(
        "Multiworld Setup Guide",
        "A guide to setting up Symphony of the Night on SymphonyRecomp for MultiWorld.",
        "English",
        "setup_en.md",
        "setup/en",
        ["Arcadia64"]
    )

    tutorials = [setup]
    option_groups = sotn_option_groups
    # Ready-made option sets: "Generate Template Options" writes a file for each. The two starts are after
    # sotn.io's Nimble and Lycanthrope presets, as far as starting relics go.
    options_presets = {
        "Nimble start": {"start_inventory_from_pool": {"Soul of bat": 1, "Leap stone": 1, "Gravity boots": 1}},
        "Wolf start": {"start_inventory_from_pool": {"Soul of wolf": 1, "Power of wolf": 1, "Skill of wolf": 1}},
        "Open castle": {"open_shortcuts": True, "starting_area": "random_castle"},
        "First castle": {"goal": "defeat_richter", "open_shortcuts": True},
        "All bosses": {"all_bosses": True},
    }


EXTRA_ADD = ["Duplicator", "Crissaegrim", "Ring of varda", "Mablung sword", "Masamune", "Marsil", "Yasutsuna"]


# Set to write each slot's disc writes (token_data format) next to the seed, for tools/verify_payload.py.
DEBUG_TOKENS_ENV = "SOTN_RECOMP_DEBUG_TOKENS"


class SotnWorld(World):
    """
    Castlevania: Symphony of the Night (Konami, 1997), played on SymphonyRecomp, the native PC version
    of the PlayStation game, with the Archipelago mod. Explore Dracula's castle as Alucard; relics and
    items are shuffled across the multiworld.
    """
    game: ClassVar[str] = GAME_NAME
    web: ClassVar[WebWorld] = SotnWeb()
    options_dataclass = SOTNOptions
    options: SOTNOptions
    data_version: ClassVar[int] = 1
    required_client_version: Tuple[int, int, int] = (0, 4, 5)
    extra_add: List[str]
    sotn_patch: SotnPatchData

    item_name_groups = ITEM_GROUPS
    location_name_groups = LOCATION_GROUPS

    item_name_to_id: ClassVar[Dict[str, int]] = {name: data["id"] for name, data in items.items()}
    location_name_to_id: ClassVar[Dict[str, int]] = {name: data["ap_id"] for name, data in locations.items()}

    def __init__(self, world: MultiWorld, player: int):
        super().__init__(world, player)

    @classmethod
    def stage_assert_generate(cls, _multiworld: MultiWorld) -> None:
        pass

    def generate_early(self) -> None:
        # Per world: upstream kept this as a class list and popped from it, so a second SotN slot
        # (or the next generation in the same process) got fewer powerful items.
        self.extra_add = list(EXTRA_ADD)
        # An inverted-castle start turns off the Keep's scene with Richter (Rom.py start_room_rando).
        if not has_inverted_castle(self.options) and self.options.starting_area.value in (
                StartingArea.option_random_inverted_castle, StartingArea.option_random_anywhere):
            self.options.starting_area.value = StartingArea.option_random_castle

    def create_item(self, name: str) -> Item:
        data = items[name]
        classification = data["classification"]
        # Holy glasses only lead to the inverted castle (with goal defeat_richter, they just show Shaft's orb).
        if name == "Holy glasses" and not has_inverted_castle(self.options):
            classification = ItemClassification.useful
        # Upstream changed the shared item table, making Faerie scroll progression for every SotN slot.
        if name == "Faerie scroll" and self.options.enemysanity.value and self.options.enemysanity_needs_faerie_scroll.value:
            classification = ItemClassification.progression
        return SotnItem(name, classification, data["id"], self.player)

    def create_items(self) -> None:
        # all_bosses: each boss's event holds its own item, before the spots left to fill are counted.
        boss_events = {boss.event: boss.defeated for boss in BOSSES}
        for loc in self.multiworld.get_locations(self.player):
            if loc.name in boss_events:
                loc.place_locked_item(self.create_event(boss_events[loc.name]))

        added_items = 1  # the goal's event
        itempool: typing.List[SotnItem] = []
        active_locations = self.multiworld.get_unfilled_locations(self.player)
        total_location = len(active_locations)

        goal = KILL_DRACULA if has_inverted_castle(self.options) else DEFEAT_RICHTER
        loc = self.multiworld.get_location(goal, self.player)
        loc.place_locked_item(self.create_event("Victory"))

        self.multiworld.completion_condition[self.player] = lambda state: state.has("Victory", self.player)

        # Add progression items
        itempool += [self.create_item("Spike breaker")]
        itempool += [self.create_item("Holy glasses")]
        itempool += [self.create_item("Gold ring")]
        itempool += [self.create_item("Silver ring")]
        added_items += 4
        added_list = ["Spike breaker", "Holy glasses", "Gold ring", "Silver ring"]
        vanilla_list = []

        # Add relics (with goal defeat_richter, not the inverted castle's)
        relics = [r for r in relic_table.keys() if has_inverted_castle(self.options) or r not in INVERTED_RELICS]
        for r in relics:
            itempool += [self.create_item(r)]
            added_items += 1
            added_list.append(r)

        for loc in active_locations:
            if loc.name == goal:
                continue
            if "Enemysanity" in loc.name:
                continue

            vanilla_item = locations[loc.name]["vanilla_item"]
            vanilla_list.append(vanilla_item)

        for added in added_list:
            vanilla_list.remove(added)

        if self.options.powerful_items.value:
            swap_in_powerful(self.random, vanilla_list, self.extra_add)

        for item in vanilla_list:
            itempool += [self.create_item(item)]
            added_items += 1

        if self.options.enemysanity.value:
            # Enemysanity adds 141 locations.
            # TODO: Add an option to customize extra locations
            extra_vessels = 0
            extra_equips = 0
            if self.options.difficulty.value == 0:
                extra_vessels = 50
                extra_equips = 50
                itempool += [self.create_item("Spike breaker")]
                itempool += [self.create_item("Holy glasses")]
                itempool += [self.create_item("Gold ring")]
                itempool += [self.create_item("Silver ring")]
                added_items += 4

                for r in relics:
                    itempool += [self.create_item(r)]
                    added_items += 1
            elif self.options.difficulty.value == 1:
                extra_equips = 35
                extra_vessels = 35
                itempool += [self.create_item("Spike breaker")]
                itempool += [self.create_item("Holy glasses")]
                itempool += [self.create_item("Gold ring")]
                itempool += [self.create_item("Silver ring")]
                added_items += 4
            elif self.options.difficulty.value == 2:
                extra_equips = 15
                extra_vessels = 15

            added_equip = 0
            while added_items < total_location and added_equip < extra_equips:
                rng_item = self.random.choice([i for i in range(1, 259) if i not in [126, 169, 195, 217, 226]])
                itempool += [self.create_item(item_id_to_name[rng_item])]
                added_items += 1
                added_equip += 1

            added_vessel = 0
            while added_items < total_location and added_vessel < extra_vessels:
                rng_vessel = self.random.choice([412, 423])
                itempool += [self.create_item(item_id_to_name[rng_vessel])]
                added_items += 1
                added_vessel += 1

        # Still have space? Add junk items
        itempool += [self.create_random_junk() for _ in range(total_location - added_items)]

        self.replace_filler_with_traps(itempool)
        self.multiworld.itempool += itempool

    def replace_filler_with_traps(self, itempool: List[SotnItem]) -> None:
        kinds = sorted(f"{kind} trap" for kind in self.options.trap_types.value)
        filler = [i for i, item in enumerate(itempool) if item.classification == ItemClassification.filler]
        if kinds:
            for i in self.random.sample(filler, len(filler) * self.options.trap_percentage.value // 100):
                itempool[i] = self.create_item(self.random.choice(kinds))

    def fill_hook(self, progitempool, usefulitempool, filleritempool, fill_locations) -> None:
        # Boss drops and a few other spots can't hold our relics (Rules.py). In a small solo pool, a Life Vessel
        # could take the last spot a relic can use, and the seed would fail. AP places useful items from the end
        # of this list, so the relics go first.
        usefulitempool.sort(key=lambda item: item.player == self.player and item.name in relic_table)

    def create_random_junk(self) -> SotnItem:
        return self.create_item(self.get_filler_item_name())

    def get_filler_item_name(self) -> str:
        # Also what AP fills with (start_inventory_from_pool, item links): never a token or an event.
        return self.random.choice(JUNK_ITEMS)

    def create_regions(self) -> None:
        create_regions(self)

    def create_event(self, name: str) -> Item:
        return SotnItem(name, ItemClassification.progression, None, self.player)

    def set_rules(self):
        set_rules(self)

    def pre_output(self) -> None:
        # The game changes, worked out once (with this world's random rolls) for fill_slot_data. Not in
        # post_fill: progression balancing runs after that and can still move items, and tools/verify_payload.py
        # compares the placement in these writes with what the mod works out from the final one.
        self.sotn_patch = SotnPatchData()
        write_tokens(self, self.sotn_patch)

    def fill_slot_data(self) -> Dict[str, Any]:
        option_names: List[str] = [option_name for option_name in self.options_dataclass.type_hints
                                   if option_name != "plando_items"]
        slot_data = self.options.as_dict(*option_names)
        # The names PopTracker's SotN pack reads (the upstream world's).
        slot_data["open_no4"] = self.options.caverns_back_door.value
        slot_data["open_are"] = self.options.colosseum_back_door.value
        slot_data["boss_locations"] = self.options.boss_drops.value
        # This seed's random rolls, the one part of the game changes the mod can't work out itself (Recomp.py).
        slot_data["recomp"] = recomp_payload(self.sotn_patch)
        # Which rules this seed was made with: the mod's map has its own copy of them (Regions.py).
        slot_data["recomp"]["logic"] = logic_fingerprint()
        return slot_data

    def generate_output(self, output_directory: str) -> None:
        # Nothing to hand out: the mod gets what it needs from the server when it connects.
        if os.environ.get(DEBUG_TOKENS_ENV):
            out_file_name = self.multiworld.get_out_file_name_base(self.player)
            with open(os.path.join(output_directory, f"{out_file_name}.sotn_tokens"), "wb") as f:
                f.write(self.sotn_patch.get_token_binary())
