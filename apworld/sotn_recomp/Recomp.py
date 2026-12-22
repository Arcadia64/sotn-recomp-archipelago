"""What this world sends the SymphonyRecomp mod in slot data, besides the options.

The recomp runs the game from a vanilla disc and loads each file from it into RAM as usual. Its code was
built to work with discs patched by sotn.io and the BizHawk world: wherever it replaced game code, it reads
the patched bytes back from RAM. So the mod writes the bytes this world's patch (Rom.py) would have put on
the disc into RAM, as each file loads.

Most of those bytes the mod works out itself (see SotnPatchData): which item is at each spot from what the
server says is there, and the option tweaks from the option values. Only the seed's random rolls and enemy
stats can't be worked out, so those are all that is sent:

    slot_data["recomp"] = {"version": 2, "rolls": "<base64>", "logic": "<hash>"}

("rolls" is left out when there are none; "logic" is added by the world, see Regions.logic_fingerprint.)

"rolls" is the bytes to write, as runs per game file, packed to stay small (pack() below).
File keys: zone keys (NO3, RBO2, ...) and MAR (the Clock Room cutscene, stage 0x17) are stage and boss files,
loaded at 0x80180000. DRA is DRA.BIN (0x800A0000). SEL is the title and file-select overlay (also
0x80180000). F_GAME/F_GAME2 are graphics streamed to VRAM (Alucard/Richter). RIC is Richter's overlay. The
CD-loaded code block in WARNING.TIM is left out: the recomp never runs it.
"""
import base64
import math
import struct
import zlib
from bisect import bisect_right
from typing import Dict, Iterable, List, Optional, Tuple

from worlds.Files import APTokenTypes

from .data.Zones import ZONE, zones

PAYLOAD_VERSION = 2

SECTOR = 2352
SECTOR_HEADER = 24
SECTOR_DATA = 0x800

DRA_LBA = 299
DRA_SIZE = 1153136
DRA_RAM = 0x800A0000

# DRA's Time Attack labels, which Rom.py (from the BizHawk world) fills with lists for its client:
# relic copies, the Doppleganger 10 and Librarian items, enemysanity items. The mod works all of that
# out from the seed's scouts. Rom.py writes the same data again at DRA + SEED_COPY_OFFSET, which lands
# in SEL.BIN; that copy is skipped too.
SEED_BLOCK = (0x800DFAEC - DRA_RAM, 0x800DFD44 - DRA_RAM)
SEED_COPY_OFFSET = 0x4298798

# Other files Rom.py writes to: key -> (LBA, size in bytes), from the disc's ISO9660 directory.
OTHER_FILES = {
    "SEL": (30031, 355112),        # /ST/SEL/SEL.BIN
    "MAR": (45043, 110448),        # /BOSS/MAR/MAR.BIN
    "F_GAME": (25038, 270336),     # /BIN/F_GAME.BIN
    "F_GAME2": (25170, 270336),    # /BIN/F_GAME2.BIN
    "RIC": (25814, 236120),        # /BIN/RIC.BIN
    "WARNING": (24545, 327700),    # /WARNING.TIM (not sent)
}
SKIPPED_FILES = {"WARNING"}

_ZONE_KEYS = {v: k for k, v in ZONE.items()}
# (first disc byte, end, key) for each file, in disc order. They start at the first sector's data.
_SPANS = sorted([
    (zone["pos"], zone["pos"] + math.ceil(zone["len"] / SECTOR_DATA) * SECTOR, _ZONE_KEYS[num])
    for num, zone in zones.items() if "pos" in zone and "len" in zone
] + [
    (lba * SECTOR + SECTOR_HEADER, (lba + math.ceil(size / SECTOR_DATA)) * SECTOR + SECTOR_HEADER, key)
    for key, (lba, size) in {"DRA": (DRA_LBA, DRA_SIZE), **OTHER_FILES}.items()
])
_STARTS = [start for start, _, _ in _SPANS]

FileBytes = Dict[str, Dict[int, int]]  # file key -> offset in the file -> byte


def disc_to_file(offset: int) -> Optional[Tuple[str, int]]:
    """(file key, offset in file) for a raw disc-image offset; None for a sector's EDC/ECC or header
    bytes, which are not file data (recalculated when patching, so a write there has no effect)."""
    start, end, key = _SPANS[max(bisect_right(_STARTS, offset) - 1, 0)]
    if not start <= offset < end:
        return "BIN", offset
    sector, within = divmod(offset - start, SECTOR)
    return (key, sector * SECTOR_DATA + within) if within < SECTOR_DATA else None


def _in_seed_block(key: str, disc_offset: int, file_offset: int) -> bool:
    if key == "DRA":
        return SEED_BLOCK[0] <= file_offset < SEED_BLOCK[1]
    if key == "SEL":
        original = disc_to_file(disc_offset - SEED_COPY_OFFSET)
        return original is not None and original[0] == "DRA" and SEED_BLOCK[0] <= original[1] < SEED_BLOCK[1]
    return False


def file_bytes(tokens: Iterable[tuple]) -> FileBytes:
    """The patch's writes as bytes per game file, leaving out what the recomp has no use for."""
    by_file: FileBytes = {}
    for token_type, offset, data in tokens:
        if token_type != APTokenTypes.WRITE:
            raise ValueError(f"token type {token_type} at 0x{offset:X} not supported by the recomp payload")
        where = disc_to_file(offset)
        if where is not None:
            key, file_offset = where
            in_one_sector = file_offset % SECTOR_DATA + len(data) <= SECTOR_DATA
            used_whole = key not in ("BIN", "SEL", *SKIPPED_FILES) and not (
                key == "DRA" and file_offset < SEED_BLOCK[1] and file_offset + len(data) > SEED_BLOCK[0])
            if in_one_sector and used_whole:  # nearly every write
                by_file.setdefault(key, {}).update(enumerate(data, file_offset))  # later tokens win, as when patching
                continue
        for i, byte in enumerate(data):
            where = disc_to_file(offset + i)
            if where is None:
                continue
            key, file_offset = where
            if key in SKIPPED_FILES or _in_seed_block(key, offset + i, file_offset):
                continue
            if key == "BIN":
                raise ValueError(f"write at disc offset 0x{offset + i:X} is in no file the recomp payload knows")
            by_file.setdefault(key, {})[file_offset] = byte
    return by_file


def runs(bytes_at: Dict[int, int]) -> List[Tuple[int, bytes]]:
    """Bytes by offset as (offset, bytes) runs of neighbouring offsets."""
    out: List[Tuple[int, bytearray]] = []
    for offset in sorted(bytes_at):
        if out and offset == out[-1][0] + len(out[-1][1]):
            out[-1][1].append(bytes_at[offset])
        else:
            out.append((offset, bytearray([bytes_at[offset]])))
    return [(offset, bytes(data)) for offset, data in out]


def _varint(value: int) -> bytes:
    """An unsigned number, 7 bits per byte, low bits first; the top bit says another byte follows."""
    out = bytearray()
    while True:
        low, value = value & 0x7F, value >> 7
        out.append(low | 0x80 if value else low)
        if not value:
            return bytes(out)


def pack(by_file: FileBytes) -> str:
    """Runs of bytes per file as base64 of zlib of three parts, kept apart because each compresses better
    with its own kind:
      where   for each file: its key (a length byte, then ASCII), its number of runs, and for each run the gap
              from the end of the run before it (from the file's start for the first);
      lengths the length of each run, in the same order;
      data    the bytes of every run, one after the other.
    Numbers are varints (_varint). `where` and `lengths` each come after their own size in bytes (u32,
    little-endian); `data` is the rest."""
    where, lengths, data = bytearray(), bytearray(), bytearray()
    for key in sorted(by_file):
        file_runs = runs(by_file[key])
        name = key.encode("ascii")
        where += struct.pack("<B", len(name)) + name + _varint(len(file_runs))
        end = 0
        for offset, run in file_runs:
            where += _varint(offset - end)
            lengths += _varint(len(run))
            data += run
            end = offset + len(run)
    raw = struct.pack("<I", len(where)) + where + struct.pack("<I", len(lengths)) + lengths + data
    return base64.b64encode(zlib.compress(bytes(raw), 9)).decode("ascii")


def unpack(packed: str) -> FileBytes:
    """The reverse of pack (for the tools; the mod has its own reader in SeedBuild.cs)."""
    raw = zlib.decompress(base64.b64decode(packed))

    def varint(pos: int) -> Tuple[int, int]:
        value = shift = 0
        while True:
            byte = raw[pos]
            pos += 1
            value |= (byte & 0x7F) << shift
            shift += 7
            if not byte & 0x80:
                return value, pos

    where_size, = struct.unpack_from("<I", raw, 0)
    where, where_end = 4, 4 + where_size
    lengths_size, = struct.unpack_from("<I", raw, where_end)
    lengths = where_end + 4
    data = lengths + lengths_size
    by_file: FileBytes = {}
    while where < where_end:
        name_len = raw[where]
        key = raw[where + 1:where + 1 + name_len].decode("ascii")
        count, where = varint(where + 1 + name_len)
        offset = 0
        for _ in range(count):
            gap, where = varint(where)
            length, lengths = varint(lengths)
            offset += gap
            for i in range(length):
                by_file.setdefault(key, {})[offset + i] = raw[data + i]
            offset += length
            data += length
    return by_file


def recomp_payload(patch) -> Dict:
    """The seed's rolls: the final value of every byte a ROLLED write touches. The mod writes these after
    its own placement and option tweaks, so the game ends up with exactly the bytes of the whole patch."""
    final = file_bytes(patch._tokens)
    rolled = file_bytes(token for token, kind in zip(patch._tokens, patch.kinds) if kind == patch.ROLLED)
    rolls = {key: {offset: final[key][offset] for offset in offsets} for key, offsets in rolled.items()}
    payload: Dict = {"version": PAYLOAD_VERSION}
    if rolls:
        payload["rolls"] = pack(rolls)
    return payload
