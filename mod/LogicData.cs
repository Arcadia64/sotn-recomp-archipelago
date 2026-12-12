#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace SotnArchipelago;

// The AP world's logic: which items it takes to get from region to region and to reach each location.
// LogicData.g.cs holds the world's own rules (generated from apworld/sotn_recomp/Rules.py and Regions.py by
// tools/gen_logic_data.py), this version's and the earlier ones' that seeds may still be played with; this
// resolves them for a seed's options and works out what's in reach. Pure: no
// game or connection access, so tools/verify_logic.py can check it against Archipelago's own reachability.
static partial class LogicData
{
    public enum Test { Eq, Ne, Gt, Lt, Ge, Le }

    // One way to satisfy a rule: all of Items, with a seed whose options pass all of Options.
    public readonly record struct Alternative(string[] Items, (string Option, Test Test, int Value)[] Options);

    // The rules of one seed. A rule is a list of item sets and holds if the player has every item of any one
    // set ([[]] = always, [] = never).
    public sealed record SeedRules(
        string Start,
        Dictionary<string, List<(string Target, string[][] Sets)>> Exits,
        Dictionary<long, (string Region, string[][] Sets)> Locations);

    // The rules of an earlier version of the world, as what differs from this version's: all its exits (null
    // if they're the same) and the locations whose region or rule was different.
    public sealed record EarlierRules(
        string Fingerprint,
        string Version,
        (string From, string To, int Rule)[]? Exits,
        (long Id, string Region, int Rule)[] Locations);

    // The world's rules with a seed's option values filled in.
    public static SeedRules For(Func<string, int> option) => Resolve(Exits, [], option);

    // The rules a seed was made with, by the fingerprint in its slot data: this version's or an earlier
    // one's. Null if the mod doesn't have them (a version of the world it doesn't know, like a newer one).
    public static SeedRules? For(string fingerprint, Func<string, int> option)
    {
        if (fingerprint == Fingerprint) return For(option);
        foreach (var earlier in Earlier)
            if (earlier.Fingerprint == fingerprint) return Resolve(earlier.Exits ?? Exits, earlier.Locations, option);
        return null;
    }

    static SeedRules Resolve((string From, string To, int Rule)[] exitsThen, (long Id, string Region, int Rule)[] locationsThen,
                             Func<string, int> option)
    {
        var resolved = new string[Rules.Length][][];
        for (int i = 0; i < Rules.Length; i++)
            resolved[i] = Rules[i].Where(a => a.Options.All(t => Passes(option(t.Option), t.Test, t.Value)))
                                  .Select(a => a.Items).ToArray();

        var exits = new Dictionary<string, List<(string, string[][])>>();
        foreach (var (from, to, rule) in exitsThen)
        {
            if (!exits.TryGetValue(from, out var list)) exits[from] = list = [];
            list.Add((to, resolved[rule]));
        }
        var locations = new Dictionary<long, (string, string[][])>();
        foreach (var (id, region, rule) in Locations) locations[id] = (region, resolved[rule]);
        foreach (var (id, region, rule) in locationsThen) locations[id] = (region, resolved[rule]);
        return new SeedRules(Start, exits, locations);
    }

    static bool Passes(int actual, Test test, int value) => test switch
    {
        Test.Eq => actual == value,
        Test.Ne => actual != value,
        Test.Gt => actual > value,
        Test.Lt => actual < value,
        Test.Ge => actual >= value,
        _ => actual <= value,
    };

    // The locations in reach with these items. Rules only ever need items, never other regions, so one pass
    // over the region graph is enough.
    public static HashSet<long> Reachable(SeedRules rules, IReadOnlySet<string> items)
    {
        bool Holds(string[][] sets) => sets.Any(set => set.All(items.Contains));

        var regions = new HashSet<string> { rules.Start };
        var queue = new Queue<string>(regions);
        while (queue.Count > 0)
        {
            if (!rules.Exits.TryGetValue(queue.Dequeue(), out var exits)) continue;
            foreach (var (target, sets) in exits)
                if (!regions.Contains(target) && Holds(sets))
                {
                    regions.Add(target);
                    queue.Enqueue(target);
                }
        }

        var reachable = new HashSet<long>();
        foreach (var (id, (region, sets)) in rules.Locations)
            if (regions.Contains(region) && Holds(sets)) reachable.Add(id);
        return reachable;
    }
}
