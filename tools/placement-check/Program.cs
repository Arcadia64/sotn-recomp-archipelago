using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using SotnArchipelago;

// Usage: placement-check <scouts.json> <out.json>
// scouts.json: {"slot": 1, "scouts": [[location, item, player, flags], ...]}
// out.json: {"writes": [[location, stage, addr, value, size], ...], "unsupported": [[location, reason], ...],
//            "universe": [[location, stage, addr], ...]}   (every address a location's placement can touch)
//
// Usage: placement-check plan <seed.json> <out.json>     (tools/verify_payload.py)
// seed.json: the same, plus "slot_data": the slot's slot data. Runs the mod's whole seed build (SeedBuild.cs).
// out.json: {"source": ..., "writes": [[stage, addr, value, size], ...] in the order they're made,
//            "sel": [[addr, value], ...], "graphics": {file: [[offset, value], ...]}, "richter": [[offset, value], ...],
//            "unsupported": [[location, reason], ...], "librarian_item": bool, "skipped": bytes not placed}
//
// Usage: placement-check logic <cases.json> <out.json>     (tools/verify_logic.py)
// cases.json: [{"options": {name: value, ...}, "states": [[item name, ...], ...]}, ...]; a case can also have
//             "fingerprint", for the rules of an earlier version of the world in place of this one's
// out.json: {"fingerprint": the mod's logic fingerprint, "reachable": [[[location id, ...] per state] per case]}
if (args.Length == 3 && args[0] == "logic")
{
    var all = new JsonArray();
    foreach (var testCase in JsonNode.Parse(File.ReadAllText(args[1]))!.AsArray())
    {
        var options = testCase!["options"]!.AsObject();
        int Option(string name) => options[name] is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;
        var rules = testCase["fingerprint"] is JsonValue mark
            ? LogicData.For(mark.GetValue<string>(), Option) ?? throw new Exception($"the mod has no rules with fingerprint {mark}")
            : LogicData.For(Option);
        var perState = new JsonArray();
        foreach (var state in testCase["states"]!.AsArray())
        {
            var items = new HashSet<string>();
            foreach (var item in state!.AsArray()) items.Add(item!.GetValue<string>());
            var ids = new JsonArray();
            foreach (long id in LogicData.Reachable(rules, items)) ids.Add(id);
            perState.Add(ids);
        }
        all.Add(perState);
    }
    File.WriteAllText(args[2], new JsonObject { ["fingerprint"] = LogicData.Fingerprint, ["reachable"] = all }.ToJsonString());
    Console.WriteLine($"{all.Count} case(s)");
    return;
}

if (args.Length == 3 && args[0] == "plan")
{
    var seed = JsonNode.Parse(File.ReadAllText(args[1]))!;
    var byLocation = new Dictionary<long, NetworkItem>();
    foreach (var node in seed["scouts"]!.AsArray())
    {
        var s = node!.AsArray();
        byLocation[s[0]!.GetValue<long>()] = new NetworkItem(s[1]!.GetValue<long>(), s[0]!.GetValue<long>(), s[2]!.GetValue<int>(), s[3]!.GetValue<int>());
    }
    var slotData = seed["slot_data"]!.AsObject();
    int Option(string name) => slotData[name] is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;
    // Compared byte for byte with the AP world's patch, so place other players' items the way it does.
    var plan = SeedBuild.Build(slotData["recomp"] as JsonObject, byLocation.TryGetValue, seed["slot"]!.GetValue<int>(), Option, Look.Bags);

    var planWrites = new JsonArray();
    foreach (var w in plan.Writes) planWrites.Add(new JsonArray(w.Stage, w.Addr, w.Value, w.Size));
    var sel = new JsonArray();
    foreach (var w in plan.Sel) sel.Add(new JsonArray(w.Addr, w.Value));
    var graphics = new JsonObject();
    foreach (var (file, chunks) in plan.Graphics)
    {
        var list = new JsonArray();
        foreach (var chunk in chunks.Values)
            foreach (var (offset, value) in chunk) list.Add(new JsonArray(offset, value));
        graphics[file] = list;
    }
    var richter = new JsonArray();
    foreach (var (offset, value) in plan.Richter) richter.Add(new JsonArray(offset, value));
    var notPlaced = new JsonArray();
    foreach (var (id, why) in plan.Unsupported) notPlaced.Add(new JsonArray(id, why));
    File.WriteAllText(args[2], new JsonObject
    {
        ["source"] = plan.Source.ToString(), ["problem"] = plan.Problem, ["writes"] = planWrites, ["sel"] = sel,
        ["graphics"] = graphics, ["richter"] = richter, ["unsupported"] = notPlaced,
        ["librarian_item"] = plan.LibrarianSellsItem, ["skipped"] = plan.SkippedBytes,
    }.ToJsonString());
    Console.WriteLine($"{plan.Source}: {plan.Writes.Count} writes, {plan.Unsupported.Count} unsupported");
    return;
}

var input = JsonNode.Parse(File.ReadAllText(args[0]))!;
int slot = input["slot"]!.GetValue<int>();

var writes = new JsonArray();
var unsupported = new JsonArray();
var universe = new JsonArray();

foreach (var node in input["scouts"]!.AsArray())
{
    var s = node!.AsArray();
    var scout = new NetworkItem(s[1]!.GetValue<long>(), s[0]!.GetValue<long>(), s[2]!.GetValue<int>(), s[3]!.GetValue<int>());
    var loc = LocationData.Get(scout.Location);
    if (loc == null) { unsupported.Add(new JsonArray(scout.Location, "not in LocationData")); continue; }

    // Compared byte for byte with the AP world's patch, so place other players' items the way it does.
    var result = Placement.Compute(loc, scout, slot, Look.Bags);
    // Placed differently from the AP patch on purpose: reported, not compared.
    if (result.DiffersFromPatch != null) unsupported.Add(new JsonArray(loc.Id, "by design: " + result.DiffersFromPatch));
    else foreach (var w in result.Writes) writes.Add(new JsonArray(loc.Id, w.Stage, w.Addr, w.Value, w.Size));
    if (result.Unsupported != null) unsupported.Add(new JsonArray(loc.Id, result.Unsupported));

    var p = loc.Place;
    void Add(StageAddr a) => universe.Add(new JsonArray(loc.Id, a.Stage, a.Addr));
    foreach (var a in p.ItemTable) Add(a);
    foreach (var a in p.Addresses) Add(a);
    foreach (var a in p.BossDrop) Add(a);
    foreach (var a in p.Reward) Add(a);
    foreach (var a in p.RingIds) Add(a);
    foreach (var e in p.Entities)
        foreach (uint off in new uint[] { 0, 2, 4, 8 }) Add(new StageAddr(e.Stage, e.Addr + off));
}
foreach (var w in Placement.Always) writes.Add(new JsonArray(-1, w.Stage, w.Addr, w.Value, w.Size));

var output = new JsonObject { ["writes"] = writes, ["unsupported"] = unsupported, ["universe"] = universe };
File.WriteAllText(args[1], output.ToJsonString());
Console.WriteLine($"{writes.Count} writes, {unsupported.Count} unsupported");
