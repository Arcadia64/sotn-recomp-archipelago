"""Check that the mod ends up with exactly the bytes of the AP world's whole patch.

Usage (Archipelago venv): ref/archipelago/.venv/Scripts/python.exe tools/verify_payload.py <seed zip> [slot ...]

The world sends the mod only its random rolls (slot_data["recomp"]); the mod works out item placement from
what's at each location and the option tweaks from the option values (mod/SeedBuild.cs). This runs that
code (tools/placement-check, with other players' items placed the way the patch does) on the seed's slot
data and placements, and compares the result with the world's own disc writes, byte for byte, both ways:
every byte of the patch must be written, with the same value, and nothing else may be.

The seed must be generated with SOTN_RECOMP_DEBUG_TOKENS=1 (tools/make_test_seeds.sh does): the world then
saves each slot's disc writes (<seed>_P<n>_<name>.sotn_tokens) next to it. The disc's files are found
through its own directory, independently of Recomp.py. Not compared: DRA's time-attack block (lists the
BizHawk client read), and the Librarian's shop code when he sells an item (the mod sells it as a normal shop
entry on purpose, Special.ShopEntryWithItem).
"""
import json
import os
import subprocess
import sys
import tempfile
import zipfile
import zlib

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(ROOT, "ref", "archipelago"))
sys.path.insert(0, os.path.join(ROOT, "tools"))

import gen_location_data as gen  # noqa: E402
from verify_placement import decode_tokens  # noqa: E402

SECTOR, HEADER, DATA = 2352, 24, 0x800
DRA_RAM, OVERLAY = 0x800A0000, 0x80180000
SEED_BLOCK = (0x800DFAEC - DRA_RAM, 0x800DFD44 - DRA_RAM)
SEED_COPY_OFFSET = 0x4298798
DISC = os.path.join(ROOT, "ref", "SymphonyRecomp", "disc", "Castlevania - Symphony of the Night (USA) (Track 1).bin")
# Keys for files that aren't AP zones, by disc file name (found through the disc's directory, independently
# of Recomp.py's table). WARNING.TIM is not used by the recomp.
FILE_KEYS = {"DRA.BIN": "DRA", "SEL.BIN": "SEL", "MAR.BIN": "MAR", "F_GAME.BIN": "F_GAME",
             "F_GAME2.BIN": "F_GAME2", "RIC.BIN": "RIC", "WARNING.TIM": None}
MAR_STAGE, LIBRARY_STAGE = 0x17, 0x02
# mod/SeedBuild.cs LibrarianItemPatch
LIBRARIAN_ITEM_PATCH = [
    (0x8018134C, 0x8018134F), (0x801814D4, 0x801814D5), (0x801B2B08, 0x801B2B0F), (0x801B2B80, 0x801B2B83),
    (0x801B3050, 0x801B3053), (0x801B317C, 0x801B3183), (0x801B3638, 0x801B363B), (0x801B369C, 0x801B369F),
    (0x801B3730, 0x801B3733), (0x801B3750, 0x801B375F), (0x801B431C, 0x801B4323), (0x801B43C0, 0x801B43C3),
    (0x801B4F10, 0x801B4F13), (0x801B4FB4, 0x801B4FB7), (0x801B59F4, 0x801B59F7), (0x801D4600, 0x801D4727),
]


def disc_files():
    """(name, lba, size) for every file on the disc, from its ISO9660 directory."""
    f = open(DISC, "rb")

    def sector(n):
        f.seek(n * SECTOR)
        return f.read(SECTOR)[HEADER:HEADER + DATA]

    out = []

    def walk(lba, size):
        data = b"".join(sector(lba + i) for i in range(-(-size // DATA)))
        i = 0
        while i < len(data):
            length = data[i]
            if length == 0:
                i = (i // DATA + 1) * DATA
                continue
            name_len = data[i + 32]
            name = data[i + 33:i + 33 + name_len].decode(errors="replace").split(";")[0]
            elba = int.from_bytes(data[i + 2:i + 6], "little")
            esize = int.from_bytes(data[i + 10:i + 14], "little")
            if name not in (chr(0), chr(1)):
                if data[i + 25] & 2:
                    walk(elba, esize)
                else:
                    out.append((name, elba, esize))
            i += length

    root = sector(16)[156:190]
    walk(int.from_bytes(root[2:6], "little"), int.from_bytes(root[10:14], "little"))
    return out


def file_mapper():
    """A function from a disc offset to (file key, offset in the file), or None for bytes that aren't used."""
    zones_mod, _, _, _ = gen.load_world(os.path.join(ROOT, "apworld", "sotn_recomp"))
    by_key = {v: k for k, v in zones_mod.ZONE.items()}
    spans = [(zn["pos"], zn["pos"] + -(-zn["len"] // DATA) * SECTOR, by_key[num])
             for num, zn in zones_mod.zones.items() if "pos" in zn and "len" in zn]
    named = [(lba * SECTOR, (lba + -(-size // DATA)) * SECTOR, FILE_KEYS[name])
             for name, lba, size in disc_files() if name in FILE_KEYS]

    def to_file(off):
        for s, e, key in spans:
            if s <= off < e:
                sec, w = divmod(off - s, SECTOR)
                return (key, sec * DATA + w) if w < DATA else None
        for s, e, key in named:
            if s <= off < e:
                sec, w = divmod(off - s, SECTOR)
                w -= HEADER
                if key is None or not 0 <= w < DATA:
                    return None
                return (key, sec * DATA + w)
        return ("BIN", off)

    def used(off):
        where = to_file(off)
        if where is None:
            return None
        if where[0] == "DRA" and SEED_BLOCK[0] <= where[1] < SEED_BLOCK[1]:
            return None
        if where[0] == "SEL":
            orig = to_file(off - SEED_COPY_OFFSET)
            if orig is not None and orig[0] == "DRA" and SEED_BLOCK[0] <= orig[1] < SEED_BLOCK[1]:
                return None
        return where

    return used


def where_the_mod_writes(key, offset):
    """A file byte as the mod's seed build reports it: (kind, stage or file, address or offset)."""
    if key == "DRA":
        return ("ram", -1, DRA_RAM + offset)
    if key == "SEL":
        return ("sel", "SEL", OVERLAY + offset)
    if key in ("F_GAME", "F_GAME2"):
        return ("graphics", key, offset)
    if key == "RIC":
        return ("richter", "RIC", offset)
    stage = MAR_STAGE if key == "MAR" else gen.STAGE_IDS.get(key)
    return ("ram", stage, OVERLAY + offset) if stage is not None else ("unknown", key, offset)


def mod_plan(slot, scouts, slot_data):
    with tempfile.TemporaryDirectory() as tmp:
        seed_path, out_path = os.path.join(tmp, "seed.json"), os.path.join(tmp, "out.json")
        with open(seed_path, "w") as f:
            json.dump({"slot": slot, "scouts": scouts, "slot_data": slot_data}, f)
        built = ["--no-build"] if "PLACEMENT_CHECK_BUILT" in os.environ else []  # fuzz_options.py builds it once
        subprocess.run(["dotnet", "run", *built, "--project", os.path.join(ROOT, "tools", "placement-check"), "--",
                        "plan", seed_path, out_path], check=True, capture_output=True)
        with open(out_path) as f:
            return json.load(f)


def main():
    zip_path = sys.argv[1]
    import Utils
    with zipfile.ZipFile(zip_path) as z:
        md = Utils.restricted_loads(zlib.decompress(z.read(next(n for n in z.namelist() if n.endswith(".archipelago")))[1:]))
        slots = [int(a) for a in sys.argv[2:]] or sorted(s for s, d in md["slot_data"].items() if "recomp" in d)
        patches = {n: z.read(n) for n in z.namelist() if n.endswith(".sotn_tokens")}
    if not patches:
        sys.exit("no .sotn_tokens files in the seed: generate it with SOTN_RECOMP_DEBUG_TOKENS=1")
    used = file_mapper()

    ok = True
    for slot in slots:
        slot_data = md["slot_data"][slot]
        name = next(n for n in patches if f"_P{slot}_" in n)
        expected = {}
        for off, data in decode_tokens(patches[name]):
            for i, b in enumerate(data):
                where = used(off + i)
                if where is not None:
                    expected[where_the_mod_writes(*where)] = b

        scouts = [[loc, item, player, flags] for loc, (item, player, flags) in md["locations"][slot].items()]
        plan = mod_plan(slot, scouts, slot_data)
        got = {}
        for stage, addr, value, size in plan["writes"]:
            for i, b in enumerate(value.to_bytes(size, "little")):
                got[("ram", stage, addr + i)] = b
        for addr, value in plan["sel"]:
            got[("sel", "SEL", addr)] = value
        for file, entries in plan["graphics"].items():
            for offset, value in entries:
                got[("graphics", file, offset)] = value
        for offset, value in plan["richter"]:
            got[("richter", "RIC", offset)] = value

        def compared(key):
            # The Librarian's item: the patch's shop code is left out on purpose, and the mod's own shop entry
            # is in the same place.
            return not (key[0] == "ram" and key[1] == LIBRARY_STAGE
                        and any(a <= key[2] <= b for a, b in LIBRARIAN_ITEM_PATCH))

        keys = {k for k in set(expected) | set(got) if compared(k)}
        wrong = sorted((k for k in keys if k in expected and k in got and expected[k] != got[k]), key=str)
        missing = sorted((k for k in keys if k in expected and k not in got), key=str)
        extra = sorted((k for k in keys if k not in expected), key=str)
        rolls = slot_data["recomp"].get("rolls", "")
        print(f"slot {slot} ({name}): {plan['source']}, slot data {len(json.dumps(slot_data)) / 1024:.1f} KB "
              f"(rolls {len(rolls) / 1024:.1f} KB); patch {len(expected)} bytes, mod {len(got)} bytes; "
              f"wrong {len(wrong)}, missing {len(missing)}, extra {len(extra)}, "
              f"unsupported {len(plan['unsupported'])}, skipped {plan['skipped']}")
        for label, group in (("wrong", wrong), ("missing", missing), ("extra", extra)):
            for key in group[:8]:
                kind, where, addr = key
                where = f"stage 0x{where:02X}" if isinstance(where, int) and where >= 0 else "DRA" if where == -1 else where
                print(f"  {label}: {kind} {where} 0x{addr:X} patch={expected.get(key)} mod={got.get(key)}")
        for loc, why in plan["unsupported"]:
            print(f"  unsupported: location {loc}: {why}")
        if plan["source"] == "WholePatch":
            print("  (a seed from a world before 0.6: the whole patch is in its slot data)")
        elif plan["source"] != "Rolls":
            print(f"  the mod couldn't read the seed's data: {plan.get('problem')}")
        ok &= not (wrong or missing or extra or plan["unsupported"]) and plan["source"] in ("Rolls", "WholePatch")
    sys.exit(0 if ok else 1)


if __name__ == "__main__":
    main()
