"""Check the mod's map logic against Archipelago's own reachability.

The mod has a copy of the world's rules (mod/LogicData.g.cs, from tools/gen_logic_data.py) and works out what's
in reach from the seed's option values and the player's items (mod/LogicData.cs). For several option sets this
builds the world as generation does, then for random item sets compares, for every location of the seed,
Archipelago's location.can_reach(state) with what the mod's code says (run through tools/placement-check).
Also checks that the mod's copy is the current one: its fingerprint must be the world's.

Usage: ref/archipelago/.venv/Scripts/python.exe tools/verify_logic.py [states per option set]
"""
import json
import os
import random
import subprocess
import sys
import tempfile

import sotn_world

OPTION_SETS = [
    {},
    {"caverns_back_door": 2, "colosseum_back_door": 1},
    {"caverns_back_door": 1, "item_pool": 3, "boss_drops": 1},
    {"enemysanity": 1, "enemysanity_needs_faerie_scroll": 1, "boss_drops": 1, "item_pool": 3},
    {"enemysanity": 1, "boss_drops": 1, "item_pool": 3},
    {"difficulty": 0, "open_shortcuts": 1},
    {"no_logic": 1},
    {"boss_drops": 0},
    {"goal": 1},
    {"goal": 1, "boss_drops": 0},
    {"goal": 1, "item_pool": 0},
    {"goal": 1, "caverns_back_door": 2, "colosseum_back_door": 1},
    {"goal": 1, "enemysanity": 1, "enemysanity_needs_faerie_scroll": 1, "boss_drops": 1, "item_pool": 3},
    {"goal": 1, "no_logic": 1},
]
# Each of those is tried with each of these on top: the options that change nothing but the logic.
LOGIC_VARIANTS = [{"tricks_in_logic": 0}, {"tricks_in_logic": 1}]


def main():
    states = int(sys.argv[1]) if len(sys.argv) > 1 else 300
    world_type, module = sotn_world.load()
    from BaseClasses import CollectionState
    from test.general import setup_multiworld

    option_sets = [dict(base, **variant) for base in OPTION_SETS for variant in LOGIC_VARIANTS]
    option_names = [name for name in world_type.options_dataclass.type_hints if name != "plando_items"]
    # Everything a rule can ask for, and a few things none does (they must make no difference).
    items = sorted({atom[1] for name in module("Locations").locations
                    for way in module("Rules").alternatives(module("Rules").location_rule(name))
                    for atom in way if atom[0] == "item"}
                   | {atom[1] for c in module("Regions").CONNECTIONS
                      for way in module("Rules").alternatives(c.rule) for atom in way if atom[0] == "item"}
                   | {"Power of wolf", "Skill of wolf", "Fire of bat", "Faerie scroll", "Holy glasses"})

    rng = random.Random(1)
    cases, expected, labels = [], [], []
    for options in option_sets:
        multiworld = setup_multiworld(world_type, seed=rng.randrange(1 << 30), options=options)
        world = multiworld.worlds[1]
        locations = [loc for loc in multiworld.get_locations(1) if loc.address is not None]
        # Option values as the mod gets them: the numbers in slot data.
        slot_options = {name: value for name, value in world.options.as_dict(*option_names).items()
                        if isinstance(value, int)}
        case_states, case_expected = [], []
        for _ in range(states):
            p = rng.choice([0.2, 0.5, 0.8])
            have = sorted(i for i in items if rng.random() < p)
            state = CollectionState(multiworld)
            # What the mod counts: only what Archipelago does, the items the seed has as progression.
            counted = []
            for name in have:
                item = world.create_item(name)
                state.collect(item, prevent_sweep=True)
                if item.advancement:
                    counted.append(name)
            case_states.append(counted)
            case_expected.append({loc.address for loc in locations if loc.can_reach(state)})
        cases.append({"options": slot_options, "states": case_states})
        expected.append((case_expected, {loc.address for loc in locations}))
        labels.append(f"{options or 'defaults'}: {len(locations)} locations")

    with tempfile.TemporaryDirectory() as tmp:
        cases_path, out_path = os.path.join(tmp, "cases.json"), os.path.join(tmp, "out.json")
        with open(cases_path, "w") as f:
            json.dump(cases, f)
        subprocess.run(["dotnet", "run", "--project", os.path.join(sotn_world.ROOT, "tools", "placement-check"), "--",
                        "logic", cases_path, out_path], check=True, capture_output=True)
        with open(out_path) as f:
            result = json.load(f)

    failures = 0
    fingerprint = module("Regions").logic_fingerprint()
    if result["fingerprint"] != fingerprint:
        failures += 1
        print(f"mod/LogicData.g.cs is out of date (its fingerprint is {result['fingerprint']}, the world's is "
              f"{fingerprint}): run tools/gen_logic_data.py")
    for label, case, (case_expected, in_seed), got in zip(labels, cases, expected, result["reachable"]):
        bad = 0
        for have, want, reached in zip(case["states"], case_expected, got):
            reached = set(reached) & in_seed
            if reached != want:
                bad += 1
                if bad <= 3:
                    print(f"  mismatch with {have}: AP only {sorted(want - reached)[:8]}, mod only {sorted(reached - want)[:8]}")
        print(f"{label}; {states} random states, {bad} mismatches")
        failures += bad
    sys.exit(1 if failures else 0)


if __name__ == "__main__":
    main()
