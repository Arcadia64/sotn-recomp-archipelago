#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace SotnArchipelago;

// Works out everything a seed writes into the game, from what the server gives the mod. Pure: no game or
// connection access, so tools/verify_payload.py can run it against the AP world's whole patch.
//
// The game has to end up with the bytes the AP world's patch (Rom.py) would have put on the disc. They come
// from three places, written in this order:
//   1. item placement, worked out from what the server says is at each location (Placement.cs);
//   2. option tweaks, from the seed's option values (OptionPatches.cs);
//   3. the seed's random rolls and enemy stats, the only part sent in slot data
//      (slot_data["recomp"] = {"version": 2, "rolls": "..."}, apworld/sotn_recomp/Recomp.py).
// Other players' items are then given the AP look (Placement's Look.ApItem).
//
// Seeds from worlds before 0.6 carry the whole patch instead (version 1: {"files": {key: [[offset, hex]]}}),
// their own items included; only other players' items are placed over it. Seeds with neither (another
// version of the world) get item placement alone.
static class SeedBuild
{
    public const int DraStage = -1;   // DRA is always loaded: written at connect and on every stage load
    public const uint OverlayBase = 0x80180000;
    public const uint DraBase = 0x800A0000;
    public const long LibrarianLocation = 70;
    public const int LibraryStage = 0x02;
    public const int GraphicsChunk = 0x2000;
    const int WholePatchVersion = 1;
    const int RollsVersion = 2;

    // Where the AP patch makes the Librarian sell an item instead of a relic: shop entry data and
    // 14 code edits plus injected routines in LIB (Rom.py replace_shop_relic_with_item). The recomp
    // reads 0x801B2B08 as the relic-owned offset, which that patch overwrites with a jump, so these
    // are held back; the item is sold as a normal shop entry instead (Special.ShopEntryWithItem).
    public static readonly (uint From, uint To)[] LibrarianItemPatch =
    [
        (0x8018134C, 0x8018134F), (0x801814D4, 0x801814D5), (0x801B2B08, 0x801B2B0F), (0x801B2B80, 0x801B2B83),
        (0x801B3050, 0x801B3053), (0x801B317C, 0x801B3183), (0x801B3638, 0x801B363B), (0x801B369C, 0x801B369F),
        (0x801B3730, 0x801B3733), (0x801B3750, 0x801B375F), (0x801B431C, 0x801B4323), (0x801B43C0, 0x801B43C3),
        (0x801B4F10, 0x801B4F13), (0x801B4FB4, 0x801B4FB7), (0x801B59F4, 0x801B59F7), (0x801D4600, 0x801D4727),
    ];

    // Stage files that aren't AP zones (Recomp.py OTHER_FILES).
    static readonly Dictionary<string, int> ExtraStageKeys = new() { ["MAR"] = 0x17 }; // Clock Room cutscene

    public enum Source
    {
        Rolls,       // this world, 0.6 or newer: placement and option tweaks worked out here, rolls from the seed
        WholePatch,  // this world before 0.6: the whole patch from the seed
        ScoutsOnly,  // another version of the world: item placement only
    }

    public sealed class Plan
    {
        public Source Source;
        // Writes into stage files and DRA (stage DraStage), in the order to make them: later ones win.
        public readonly List<RamWrite> Writes = [];
        // F_GAME / F_GAME2 bytes by 0x2000-byte chunk (streamed to VRAM; OptionHooks patches each chunk).
        public readonly Dictionary<string, Dictionary<int, List<(int Offset, byte Value)>>> Graphics = [];
        // RIC.BIN bytes by file offset (Hydro Storm colour immediates, applied by OptionHooks).
        public readonly Dictionary<uint, byte> Richter = [];
        // SEL (title, file select, ending) writes, made once that overlay has loaded.
        public readonly List<RamWrite> Sel = [];
        // Spots whose item the mod can't place; the vanilla item stays and own items are given directly.
        public readonly Dictionary<long, string> Unsupported = [];
        // The Librarian's Jewel of Open slot sells an item (own or another player's) as a normal shop entry.
        public bool LibrarianSellsItem;
        public int SeedBytes, SkippedBytes;
        public string? Problem;
    }

    public delegate bool ScoutLookup(long location, out NetworkItem item);

    public static Plan Build(JsonObject? payload, ScoutLookup scouts, int slot, Func<string, int> option, Look look)
    {
        var plan = new Plan();
        bool librarianHoldsRelic = scouts(LibrarianLocation, out var lib)
            && lib.Player == slot && lib.Item >= ItemData.FirstRelic && lib.Item <= ItemData.LastRelic;
        bool holdBack = !librarianHoldsRelic;

        int version = payload?["version"]?.GetValue<int>() ?? 0;
        plan.Source = version switch
        {
            RollsVersion => Source.Rolls,
            WholePatchVersion when payload!["files"] is JsonObject => Source.WholePatch,
            _ => Source.ScoutsOnly,
        };
        if (payload != null && plan.Source == Source.ScoutsOnly)
            plan.Problem = $"seed's recomp data is version {version}, which this mod can't read";

        if (plan.Source == Source.WholePatch)
        {
            foreach (var (key, runs) in payload!["files"]!.AsObject())
                AddFile(plan, key, JsonRuns(runs), holdBack);
        }
        else
        {
            foreach (var w in Placement.Always) plan.Writes.Add(w);
        }

        // The player's own items. A whole patch has them already; the Librarian's relic too, but not an item
        // there (held back).
        foreach (var loc in LocationData.All)
        {
            if (!scouts(loc.Id, out var scout) || !scout.PlacedAsOwn(slot)) continue;
            if (plan.Source == Source.WholePatch && (loc.Id != LibrarianLocation || librarianHoldsRelic)) continue;
            Place(plan, loc, scout, slot, look);
        }

        if (plan.Source == Source.Rolls)
        {
            foreach (var patch in OptionPatches.For(option))
                foreach (var (file, offset, hex) in patch.Writes)
                    AddFile(plan, file, [(offset, Convert.FromHexString(hex))], holdBack);
            if (payload!["rolls"] is JsonValue rolls)
                foreach (var (file, runs) in Unpack(rolls.GetValue<string>()))
                    AddFile(plan, file, runs, holdBack);
        }

        // Other players' items (over the whole patch's money bags and Secret boots), and the player's own traps.
        foreach (var loc in LocationData.All)
        {
            if (!scouts(loc.Id, out var scout) || scout.PlacedAsOwn(slot)) continue;
            Place(plan, loc, scout, slot, look);
        }

        plan.LibrarianSellsItem = scouts(LibrarianLocation, out _) && !librarianHoldsRelic
            && !plan.Unsupported.ContainsKey(LibrarianLocation);
        return plan;
    }

    static void Place(Plan plan, LocationInfo loc, NetworkItem scout, int slot, Look look)
    {
        var result = Placement.Compute(loc, scout, slot, look);
        if (result.Unsupported != null)
        {
            plan.Unsupported[loc.Id] = result.Unsupported;
            return;
        }
        plan.Writes.AddRange(result.Writes);
    }

    // One game file's bytes, to where the mod writes that file.
    static void AddFile(Plan plan, string key, IEnumerable<(int Offset, byte[] Data)> runs, bool holdBackLibrarianItemPatch)
    {
        if (key is "F_GAME" or "F_GAME2")
        {
            if (!plan.Graphics.TryGetValue(key, out var chunks)) plan.Graphics[key] = chunks = [];
            foreach (var (offset, value) in Bytes(runs))
            {
                int chunk = offset / GraphicsChunk;
                if (!chunks.TryGetValue(chunk, out var list)) chunks[chunk] = list = [];
                list.Add((offset, value));
                plan.SeedBytes++;
            }
            return;
        }
        if (key == "RIC")
        {
            foreach (var (offset, value) in Bytes(runs)) { plan.Richter[(uint)offset] = value; plan.SeedBytes++; }
            return;
        }
        if (key == "SEL")
        {
            foreach (var (offset, value) in Bytes(runs)) { plan.Sel.Add(new RamWrite(-1, OverlayBase + (uint)offset, value, 1)); plan.SeedBytes++; }
            return;
        }

        int stage;
        uint baseAddr;
        if (key == "DRA") { stage = DraStage; baseAddr = DraBase; }
        else if (SpecialData.Zones.TryGetValue(key, out var zone)) { stage = zone.Stage; baseAddr = OverlayBase; }
        else if (ExtraStageKeys.TryGetValue(key, out var extraStage)) { stage = extraStage; baseAddr = OverlayBase; }
        else
        {
            // Unknown file (older payloads' "BIN"): not placed.
            foreach (var (_, data) in runs) plan.SkippedBytes += data.Length;
            return;
        }

        foreach (var (offset, value) in Bytes(runs))
        {
            uint addr = baseAddr + (uint)offset;
            if (holdBackLibrarianItemPatch && stage == LibraryStage && InLibrarianItemPatch(addr)) { plan.SkippedBytes++; continue; }
            plan.Writes.Add(new RamWrite(stage, addr, value, 1));
            plan.SeedBytes++;
        }
    }

    static IEnumerable<(int Offset, byte Value)> Bytes(IEnumerable<(int Offset, byte[] Data)> runs)
    {
        foreach (var (offset, data) in runs)
            for (int i = 0; i < data.Length; i++) yield return (offset + i, data[i]);
    }

    // Version 1: [[offset, "hex bytes"], ...]
    static IEnumerable<(int Offset, byte[] Data)> JsonRuns(JsonNode? runs)
    {
        if (runs is not JsonArray list) yield break;
        foreach (var run in list)
            yield return (run![0]!.GetValue<int>(), Convert.FromHexString(run[1]!.GetValue<string>()));
    }

    // Version 2's "rolls" (Recomp.py pack): base64 of zlib of three parts. `where`: for each file, its key (a
    // length byte, then ASCII), its number of runs, and each run's gap from the end of the run before it.
    // `lengths`: each run's length. `data`: every run's bytes. Numbers are varints (7 bits per byte, low bits
    // first, top bit = more); `where` and `lengths` each follow their size in bytes (u32), `data` is the rest.
    public static List<(string File, List<(int Offset, byte[] Data)> Runs)> Unpack(string packed)
    {
        using var unpacked = new MemoryStream();
        using (var zlib = new ZLibStream(new MemoryStream(Convert.FromBase64String(packed)), CompressionMode.Decompress))
            zlib.CopyTo(unpacked);
        byte[] raw = unpacked.ToArray();

        int Varint(ref int pos)
        {
            int value = 0, shift = 0;
            while (true)
            {
                byte b = raw[pos++];
                value |= (b & 0x7F) << shift;
                shift += 7;
                if ((b & 0x80) == 0) return value;
            }
        }

        int where = 4, whereEnd = 4 + BitConverter.ToInt32(raw, 0);
        int lengths = whereEnd + 4;
        int data = lengths + BitConverter.ToInt32(raw, whereEnd);
        var files = new List<(string, List<(int, byte[])>)>();
        while (where < whereEnd)
        {
            int nameLength = raw[where++];
            string key = Encoding.ASCII.GetString(raw, where, nameLength);
            where += nameLength;
            int count = Varint(ref where);
            var runs = new List<(int, byte[])>(count);
            int offset = 0;
            for (int i = 0; i < count; i++)
            {
                offset += Varint(ref where);
                int length = Varint(ref lengths);
                runs.Add((offset, raw[data..(data + length)]));
                offset += length;
                data += length;
            }
            files.Add((key, runs));
        }
        return files;
    }

    static bool InLibrarianItemPatch(uint addr)
    {
        foreach (var (from, to) in LibrarianItemPatch)
            if (addr >= from && addr <= to) return true;
        return false;
    }
}
