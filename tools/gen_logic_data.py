"""Generate mod/LogicData.g.cs: the AP world's logic (Rules.py, Regions.py) for the mod's map.

The world's rules are Rule Builder objects. Each is written out as its alternatives (Rules.alternatives): a
rule holds if, for any one of them, the player has all its items and the seed's options pass all its option
tests. So the mod needs no rule engine, only the seed's option values (slot data) and what the player has.

The mod also gets the rules of earlier versions of the world, so that a seed made with one still has its map
logic: tools/logic-versions/<version>.json holds each one's rules, and the mod gets what differs from this
version's.

Usage: ref/archipelago/.venv/Scripts/python.exe tools/gen_logic_data.py [--check | --keep <version> [<apworld file>]]
--check: don't write, fail if the file isn't what would be written (it's out of date).
--keep: save this world's rules, or that .apworld file's, as tools/logic-versions/<version>.json. For a version
        that's released.
"""
import glob
import hashlib
import json
import os
import shutil
import sys

import sotn_world

OUT = os.path.join(sotn_world.ROOT, "mod", "LogicData.g.cs")
VERSIONS = os.path.join(sotn_world.ROOT, "tools", "logic-versions")

TESTS = {"eq": "Eq", "ne": "Ne", "gt": "Gt", "lt": "Lt", "ge": "Ge", "le": "Le"}


def cs(text):
    return '"' + text.replace("\\", "\\\\").replace('"', '\\"') + '"'


def fingerprint(exits, spots):
    """Regions.logic_fingerprint, of rules in the form world_logic gives."""
    return hashlib.sha1(json.dumps(exits + spots).encode()).hexdigest()[:12]


def world_logic(module):
    """The world's logic as its fingerprint hashes it: [from, to, rule] for each connection and [location id,
    region, rule] for each location. A rule is its alternatives, each a list of ["item", name] and
    ["option", name, test, value], all sorted."""
    regions, rules = module("Regions"), module("Rules")

    def plain(rule):
        return sorted(sorted(map(list, way)) for way in rules.alternatives(rule))

    exits = [[c.source, c.target, plain(rules.with_options(c.rule, c.when))] for c in regions.CONNECTIONS]
    spots = [[data["ap_id"], regions.region_of(name), plain(rules.location_rule(name))]
             for name, data in module("Locations").locations.items()]
    if fingerprint(exits, spots) != regions.logic_fingerprint():
        sys.exit("the world's logic_fingerprint isn't made the way tools/gen_logic_data.py expects")
    return exits, spots


def kept_versions():
    """The rules in tools/logic-versions, newest version first: (version, fingerprint, exits, spots), in the
    form world_logic gives."""
    kept = []
    for path in glob.glob(os.path.join(VERSIONS, "*.json")):
        with open(path, encoding="utf-8") as f:
            data = json.load(f)
        exits = [[source, target, data["rules"][rule]] for source, target, rule in data["exits"]]
        spots = [[ap_id, region, data["rules"][rule]] for ap_id, region, rule in data["locations"]]
        if fingerprint(exits, spots) != data["fingerprint"]:
            sys.exit(f"{os.path.relpath(path, sotn_world.ROOT)} isn't as it was saved: its rules don't give its fingerprint")
        kept.append((data["version"], data["fingerprint"], exits, spots))
    return sorted(kept, key=lambda entry: [int(part) for part in entry[0].split(".")], reverse=True)


def keep(version, module):
    exits, spots = world_logic(module)
    mark = fingerprint(exits, spots)
    for other, other_mark, _, _ in kept_versions():
        if other_mark == mark:
            print(f"nothing to save: these are {other}'s rules ({mark}), already in tools/logic-versions")
            return
    rules, numbers = [], {}

    def number(rule):
        key = json.dumps(rule)
        if key not in numbers:
            numbers[key] = len(rules)
            rules.append(rule)
        return numbers[key]

    def lines(entries):
        return "[\n" + ",\n".join("    " + json.dumps(entry) for entry in entries) + "\n  ]"

    exits = [[source, target, number(rule)] for source, target, rule in exits]
    spots = [[ap_id, region, number(rule)] for ap_id, region, rule in spots]
    os.makedirs(VERSIONS, exist_ok=True)
    out = os.path.join(VERSIONS, f"{version}.json")
    with open(out, "w", encoding="utf-8", newline="\n") as f:
        f.write(f'{{\n  "version": {json.dumps(version)},\n  "fingerprint": {json.dumps(mark)},\n'
                f'  "rules": {lines(rules)},\n  "exits": {lines(exits)},\n  "locations": {lines(spots)}\n}}\n')
    print(f"wrote {os.path.relpath(out, sotn_world.ROOT)}: {version}'s rules ({mark})")


def render(world_type, module):
    regions, rules, locations_mod = module("Regions"), module("Rules"), module("Locations")
    items_mod = module("Items")
    interned = {}

    def index(rule):
        alternatives = rules.alternatives(rule)
        for alternative in alternatives:
            for atom in alternative:
                if atom[0] == "item" and atom[1] not in items_mod.progression_items and atom[1] != "Faerie scroll":
                    sys.exit(f"{atom[1]} is in a rule but isn't a progression item: Archipelago would never count it")
        return interned.setdefault(alternatives, len(interned))

    exits = [(c.source, c.target, index(rules.with_options(c.rule, c.when))) for c in regions.CONNECTIONS]
    spots = [(data["ap_id"], regions.region_of(name), index(rules.location_rule(name)), name)
             for name, data in locations_mod.locations.items()]

    # Earlier versions' rules get numbers after this version's, which so stay the same with or without them.
    def kept_index(rule):
        return interned.setdefault(frozenset(frozenset(map(tuple, way)) for way in rule), len(interned))

    now = {ap_id: (region, rule) for ap_id, region, rule, _ in spots}
    earlier = []
    for version, mark, kept_exits, kept_spots in kept_versions():
        if mark == regions.logic_fingerprint() or any(mark == other for _, other, _, _ in earlier):
            continue
        then_exits = [(source, target, kept_index(rule)) for source, target, rule in kept_exits]
        then = {ap_id: (region, kept_index(rule)) for ap_id, region, rule in kept_spots}
        if then.keys() != now.keys():
            sys.exit(f"{version} doesn't have the same locations as this world, so the mod can't keep its rules: "
                     f"remove tools/logic-versions/{version}.json")
        earlier.append((version, mark, None if then_exits == exits else then_exits,
                        [(ap_id, *then[ap_id], name) for ap_id, _, _, name in spots if then[ap_id] != now[ap_id]]))

    def render_rule(alternatives):
        def key(alternative):
            return (len(alternative), sorted(map(str, alternative)))
        parts = []
        for alternative in sorted(alternatives, key=key):
            items = ", ".join(cs(atom[1]) for atom in sorted(a for a in alternative if a[0] == "item"))
            tests = ", ".join(f"({cs(name)}, Test.{TESTS[test]}, {int(value)})"
                              for _, name, test, value in sorted(a for a in alternative if a[0] == "option"))
            parts.append(f"new([{items}], [{tests}])")
        return "[" + ", ".join(parts) + "]"

    lines = [
        "// Generated by tools/gen_logic_data.py from the AP world's logic (apworld/sotn_recomp/Rules.py and Regions.py).",
        "// Do not edit by hand.",
        "namespace SotnArchipelago;",
        "",
        "static partial class LogicData",
        "{",
        "    // Which rules these are (the world's Regions.logic_fingerprint, which a seed has in its slot data).",
        f"    public const string Fingerprint = {cs(regions.logic_fingerprint())};",
        f"    public const string Start = {cs(regions.START)};",
        "",
        "    // A rule holds if any of its alternatives does: the player has all its items, and the seed's options",
        "    // pass all its tests. No alternatives = never; one with nothing in it = always.",
        "    public static readonly Alternative[][] Rules =",
        "    [",
    ]
    for alternatives, number in sorted(interned.items(), key=lambda kv: kv[1]):
        lines.append(f"        /* {number} */ {render_rule(alternatives)},")
    lines += [
        "    ];",
        "",
        "    // From region, to region, rule.",
        "    public static readonly (string From, string To, int Rule)[] Exits =",
        "    [",
    ]
    lines += [f"        ({cs(source)}, {cs(target)}, {rule})," for source, target, rule in exits]
    lines += [
        "    ];",
        "",
        "    // Location id, its region, rule.",
        "    public static readonly (long Id, string Region, int Rule)[] Locations =",
        "    [",
    ]
    lines += [f"        ({ap_id}, {cs(region)}, {rule}), // {name}" for ap_id, region, rule, name in spots]
    lines += [
        "    ];",
        "",
        "    // The rules of the world's earlier versions (tools/logic-versions), for seeds made with them: all the",
        "    // exits if they aren't the ones above, and the locations whose region or rule isn't.",
        "    public static readonly EarlierRules[] Earlier =",
        "    [",
    ]
    for version, mark, then_exits, then_spots in earlier:
        lines.append(f"        new({cs(mark)}, {cs(version)},")
        if then_exits is None:
            lines.append("            null,")
        else:
            lines.append("            [")
            lines += [f"                ({cs(source)}, {cs(target)}, {rule})," for source, target, rule in then_exits]
            lines.append("            ],")
        lines.append("            [")
        lines += [f"                ({ap_id}, {cs(region)}, {rule}), // {name}" for ap_id, region, rule, name in then_spots]
        lines.append("            ]),")
    lines += [
        "    ];",
        "",
        "    // The bosses all_bosses asks for: name, time attack record (written when the boss dies), and whether",
        "    // it's in the inverted castle.",
        "    public static readonly (string Name, int Record, bool Inverted)[] Bosses =",
        "    [",
    ]
    lines += [f"        ({cs(boss.name)}, {boss.record}, {'true' if boss.inverted else 'false'})," for boss in rules.BOSSES]
    lines += ["    ];", "}", ""]
    return "\n".join(lines), len(interned), len(exits), len(spots), [version for version, _, _, _ in earlier]


def main():
    if "--keep" in sys.argv:
        arguments = sys.argv[sys.argv.index("--keep") + 1:]
        if not arguments:
            sys.exit("--keep <version> [<apworld file>]")
        if len(arguments) > 1:  # that file's world in place of this repo's, until the next tool builds it again
            custom_worlds = os.path.join(sotn_world.AP, "custom_worlds")
            os.makedirs(custom_worlds, exist_ok=True)
            shutil.copy(os.path.abspath(arguments[1]), os.path.join(custom_worlds, "sotn_recomp.apworld"))
        _, module = sotn_world.load(build=len(arguments) == 1)
        keep(arguments[0], module)
        return

    world_type, module = sotn_world.load()
    text, rules, exits, spots, earlier = render(world_type, module)
    summary = f"{rules} rules, {exits} connections, {spots} locations" + (f", and {', '.join(earlier)}'s" if earlier else "")
    if "--check" in sys.argv:
        current = open(OUT, encoding="utf-8").read().replace("\r\n", "\n") if os.path.exists(OUT) else ""
        if current != text:
            sys.exit("mod/LogicData.g.cs is out of date: run tools/gen_logic_data.py")
        print(f"mod/LogicData.g.cs is up to date ({summary})")
        return
    with open(OUT, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)
    print(f"wrote {os.path.relpath(OUT, sotn_world.ROOT)}: {summary}")


if __name__ == "__main__":
    main()
