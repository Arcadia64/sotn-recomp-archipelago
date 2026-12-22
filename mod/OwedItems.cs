#nullable enable
using System;
using RecompOne.Runtime.Memory;
using Sotn;

namespace SotnArchipelago;

// Own items the game can't hand out itself, worked out from the save every time rather than
// queued, so a crash or loading an older save can't lose one:
// - spots the mod can't place yet (the vanilla item is still there), once collected;
// - enemysanity kills (there is no pickup at all);
// - the Doppleganger 10 fight when Doppleganger 40 was beaten first.
// Each has a "given" bit in castle flags that the BizHawk client doesn't use for anything else.
static class OwedItems
{
    // Enemysanity "given" bits, same bytes as the BizHawk client: CF[0xE3] for bestiary ids 0-7,
    // CF[0xE4 + id / 8] for the rest (CF[0xE4] itself is the second clock room door).
    const int EnemyGivenLow = 0xE3;
    const int EnemyGivenBase = 0xE4;

    // One bit per special spot, in CF[0xFA..0xFB] (the BizHawk client's seed area; we only use 0xF6-0xF9).
    const int SpecialGivenBase = 0xFA;
    static readonly long[] SpecialSpots =
    [
        70,   // Long Library - Librarian Shop Item
        85,   // Marble Gallery - Item Given by Maria (Holy glasses)
        130,  // Underground Caverns Succubus Side - Succubus item (Gold ring)
        240,  // Cave - Death Item (Eye of Vlad)
        257,  // Medusa (Heart of Vlad)
        288,  // Creature (Tooth of Vlad)
        301,  // Akmodan II (Rib of Vlad)
        366,  // Darkwing Bat (Ring of Vlad)
        386,  // Trio
        95,   // Outer Wall breakable wall (NO1)
        287,  // Reverse Outer Wall breakable wall (RNO1)
        312,  // Reverse Entrance big rock (RNO3)
        388,  // Doppleganger 10, when skipped
    ];

    const long Dopp40Location = 397;
    const long Dopp10Location = 388;

    // A bit in the save: this item has been given.
    public readonly record struct Bit(uint Addr, byte Mask)
    {
        public bool IsSet(IMemory m) => (m.ReadU8(Addr) & Mask) != 0;
        public void Set(IMemory m) => m.WriteU8(Addr, (byte)(m.ReadU8(Addr) | Mask));
    }

    public readonly record struct Owed(LocationInfo Loc, long Item, Bit Given);

    // The next own item the save is owed, or null.
    public static Owed? Next(IMemory m)
    {
        foreach (var owed in Spots.Now.Owed)
        {
            if (owed.Given.IsSet(m)) continue;
            if (owed.Loc.Id == Dopp10Location
                ? IsKilled(m, LocationData.Get(Dopp40Location)) && !IsKilled(m, owed.Loc)
                : CheckTracker.IsCollectedAsVanilla(m, owed.Loc)) return owed;
        }
        return null;
    }

    // The bit for a location whose own item the game doesn't hand out itself, or null if it does.
    public static Bit? GivenBit(LocationInfo loc)
    {
        if (loc.Kind == Detect.Enemy)
        {
            // Bestiary bit for this enemy: Addresses[0] is CF[0x190 + id / 8], Bit is id % 8.
            int bestiaryByte = (int)(loc.Addresses[0] - (Progress.CastleFlagsAddr + 0x190));
            int flag = bestiaryByte == 0 ? EnemyGivenLow : EnemyGivenBase + bestiaryByte;
            return new Bit(Progress.CastleFlagsAddr + (uint)flag, (byte)(1 << loc.Bit));
        }
        int i = Array.IndexOf(SpecialSpots, loc.Id);
        if (i < 0 || loc.Id != Dopp10Location && !SeedPlan.IsUnsupported(loc.Id)) return null;
        return new Bit(Progress.CastleFlagsAddr + (uint)(SpecialGivenBase + i / 8), (byte)(1 << (i % 8)));
    }

    // Given only when its boss was skipped: otherwise the boss drops it.
    public static bool IsSkippedBoss(LocationInfo loc) => loc.Id == Dopp10Location;

    static bool IsKilled(IMemory m, LocationInfo? loc) =>
        loc != null && loc.Kind == Detect.KillTime && m.ReadU32(loc.Addresses[0]) != 0;
}
