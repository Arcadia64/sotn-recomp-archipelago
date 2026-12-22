#nullable enable
using RecompOne.Runtime.Memory;

namespace SotnArchipelago;

// Own items this save lacks although their location is checked: found after the save was made (a death, an older
// save), or taken with !collect. The server doesn't send own items back, so they're given back here:
// - relics, wherever they were;
// - floor items, with the spot set as picked up;
// - enemysanity kills and spots the mod can't place, by their "given" bit (OwedItems).
// Other boss, wall and shop items aren't: in that save the boss, wall or shop still has them.
static class LostItems
{
    // Whether this save lacks the item; if so, it's set as had, for the caller to give.
    public static bool Take(IMemory m, LocationInfo loc, long item)
    {
        if (!OwedItems.IsSkippedBoss(loc) && OwedItems.GivenBit(loc) is { } given)
        {
            if (CheckTracker.IsCollectedAsVanilla(m, loc) || given.IsSet(m)) return false;
            given.Set(m);
            return true;
        }
        if (ItemData.IsRelic(item))
        {
            if (CheckTracker.OwnsRelic(m, CheckTracker.RelicAddr(item))) return false;
            // A boss or wall counts before its relic is picked up.
            return loc.Kind is not (Detect.KillTime or Detect.Break) || !CheckTracker.IsCollectedAsVanilla(m, loc);
        }
        if (loc.Kind != Detect.Loot || CheckTracker.IsCollectedAsVanilla(m, loc)) return false;
        CheckTracker.SetPickedUp(m, loc);
        return true;
    }
}
