#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace SotnArchipelago;

// Which locations the player can reach in logic with what they have, for the map. The rules are the AP
// world's own, built into the mod (LogicData) and resolved with the seed's options. Seeds from worlds before
// 0.6 carry their rules in slot data instead (slot_data["recomp"]["logic"]), and those are used as they are.
static class MapLogic
{
    static LogicData.SeedRules? _rules;
    static bool _otherVersion;
    static int _rulesFor = -1;
    static (int Connection, int Received, int Checked) _computedFor = (-1, -1, -1);
    static HashSet<long> _reachable = [];

    // Whether the logic of this seed is known (not for a seed whose world this mod can't read).
    public static bool Available
    {
        get { Refresh(); return _rules != null; }
    }

    // The seed was made with other rules than this mod's copy (another version of the world), so the map
    // doesn't show what's in reach.
    public static bool OtherVersion
    {
        get { Refresh(); return _otherVersion; }
    }

    // Locations reachable in logic now, checked or not.
    public static IReadOnlySet<long> Reachable
    {
        get { Refresh(); return _reachable; }
    }

    static void Refresh()
    {
        int connection = ApClient.ConnectionId;
        if (_rulesFor != connection) // slot data arrives with each new connection
        {
            var logic = (ApClient.SlotData?["recomp"] as JsonObject)?["logic"];
            string? fingerprint = logic is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
            _otherVersion = fingerprint != null && fingerprint != LogicData.Fingerprint;
            _rules = logic is JsonObject sent ? Parse(sent)
                   : fingerprint == LogicData.Fingerprint ? LogicData.For(name => ApClient.OptionInt(name))
                   : null;
            if (_otherVersion)
                Log.Error($"map: this seed's logic ({fingerprint}) isn't this mod's ({LogicData.Fingerprint}): the world and the mod are different versions, so the map doesn't show what's in reach");
            _rulesFor = connection;
            _computedFor = (-1, -1, -1);
        }
        var received = ApClient.Received;
        var key = (connection, received.Length, ApClient.CheckedCount);
        if (key == _computedFor) return;
        _computedFor = key;
        _reachable = _rules == null ? [] : LogicData.Reachable(_rules, Items(received));
    }

    // What the player has: everything the server sent (other worlds' finds, starting items) and our own
    // items at the locations we've checked (the server doesn't send those back).
    static HashSet<string> Items(NetworkItem[] received)
    {
        int slot = ApClient.Slot;
        var names = new HashSet<string>();
        foreach (var item in received) names.Add(ApClient.ItemName(item.Item, slot));
        foreach (var loc in LocationData.All)
            if (ApClient.IsChecked(loc.Id) && ApClient.TryGetScout(loc.Id, out var scout) && scout.Player == slot)
                names.Add(ApClient.ItemName(scout.Item, slot));
        return names;
    }

    // Rules sent by a world before 0.6: {"start", "regions": {region: [[target, sets]]}, "locations": {id: [region, sets]}}
    static LogicData.SeedRules? Parse(JsonObject json)
    {
        try
        {
            var exits = new Dictionary<string, List<(string, string[][])>>();
            foreach (var (region, list) in json["regions"]!.AsObject())
                exits[region] = list!.AsArray().Select(e => (e![0]!.GetValue<string>(), Sets(e[1]))).ToList();
            var locations = new Dictionary<long, (string, string[][])>();
            foreach (var (id, entry) in json["locations"]!.AsObject())
                locations[long.Parse(id)] = (entry![0]!.GetValue<string>(), Sets(entry[1]));
            return new LogicData.SeedRules(json["start"]!.GetValue<string>(), exits, locations);
        }
        catch (Exception ex)
        {
            Log.Error($"map: couldn't read the seed's logic: {ex.Message}");
            return null;
        }
    }

    static string[][] Sets(JsonNode? node) =>
        node!.AsArray().Select(set => set!.AsArray().Select(item => item!.GetValue<string>()).ToArray()).ToArray();
}
