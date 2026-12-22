#nullable enable
using System.Collections.Generic;

namespace SotnArchipelago;

// The seed's locations by what the mod does with them while playing. Worked out again only when something in the
// seed changes (a check, a new connection), so the scans in play only read the game's flags.
sealed class Spots
{
    // Not checked yet. Relic: for a floor spot holding one of our own relics, that relic's address, else 0. It spawns
    // as a relic, which sets no pickup flag, so it counts once the relic is owned.
    public readonly List<(LocationInfo Loc, uint Relic)> Open = [];

    // Checked floor spots with another player's item or our own trap.
    public readonly List<LocationInfo> Sent = [];

    // Checked, with an own item this save may not have (LostItems).
    public readonly List<(LocationInfo Loc, long Item)> Own = [];

    // With an own item the game doesn't hand out itself, checked or not (OwedItems).
    public readonly List<OwedItems.Owed> Owed = [];

    static Spots _now = new();
    static (int Revision, bool Placed) _for = (-1, false);

    // Game thread.
    public static Spots Now
    {
        get
        {
            var key = (ApClient.Revision, SeedPlan.Ready);
            if (key == _for) return _now;
            _for = key;
            return _now = new Spots(ApClient.Slot);
        }
    }

    Spots() { }

    Spots(int slot)
    {
        foreach (var loc in LocationData.All)
        {
            bool missing = ApClient.IsMissing(loc.Id);
            if (!missing && !ApClient.IsChecked(loc.Id)) continue; // not in this seed
            bool floor = loc.Kind == Detect.Loot && !SeedPlan.IsUnsupported(loc.Id); // unsupported: still the vanilla item
            bool scouted = ApClient.TryGetScout(loc.Id, out var scout);
            if (missing)
                Open.Add((loc, floor && scouted && scout.Player == slot && ItemData.IsRelic(scout.Item)
                    ? CheckTracker.RelicAddr(scout.Item) : 0));
            else if (scouted && scout.PlacedAsOwn(slot)) Own.Add((loc, scout.Item));
            else if (scouted && floor) Sent.Add(loc);
            if (scouted && scout.PlacedAsOwn(slot) && OwedItems.GivenBit(loc) is { } given) Owed.Add(new(loc, scout.Item, given));
        }
    }
}
