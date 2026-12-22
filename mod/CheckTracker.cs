#nullable enable
using System.Collections.Generic;
using RecompOne.Runtime.Memory;
using Sotn;

namespace SotnArchipelago;

// Reads the game's flags for every location in the slot and sends newly collected ones.
static class CheckTracker
{
    const int ScanInterval = 10; // frames
    const uint RelicBase = 0x80097964;
    const int FaerieScrollRelic = 15;

    // Librarian (Jewel of Open slot): see IsCollectedAsVanilla.
    const long LibrarianLocation = 70;
    const int LibraryStage = 0x02;
    const ushort LibrarianRoom = 0x9470;
    const uint RoomFingerprintAddr = 0x80073084; // low half of g_Tilemap, as the BizHawk client reads it

    // Killing Doppleganger 40 also counts the Doppleganger 10 fight if it was skipped (BizHawk client);
    // its item is then given by OwedItems.
    const long Dopp40Location = 397;
    const long Dopp10Location = 388;

    // Goal (slot_data "goal"): 0 Dracula dead in his room, Alucard alive, not leaving by Library card.
    public const int GoalDefeatRichter = 1;
    const uint DraculaHpAddr = 0x80076ED6;
    const uint AlucardHpAddr = 0x80097BA0;
    const uint DemoTimerAddr = 0x80072EFC;
    const ushort DraculaRoom = 0x6CE0;
    const int ShaftDraculaStage = 0x38;

    // Or 1: Richter beaten in his room (he stays in this step until the game goes to its ending), Alucard alive.
    // Saving him ends the fight too, and he can't be fought after that, so it counts as well: killing Shaft's orb
    // sets his time attack record. Not in the title screen's demo of the fight.
    const int RichterStage = 0x18;
    const uint RichterStepAddr = 0x80076304;    // g_Entities[64].step
    const ushort RichterDeadStep = 0x11;        // PL_S_DEAD
    const uint SavedRichterRecordAddr = 0x8003CA60;
    const uint DemoModeAddr = 0x80097914;

    // Saved with the game once Dracula is beaten: CF[0xFB] bit 5 (OwedItems uses 0xFA-0xFB bits 0-4,
    // ApLook bit 7).
    const uint GoalFlagAddr = Progress.CastleFlagsAddr + 0xFB;
    const byte GoalBit = 0x20;

    static bool _warnedOtherSeed;
    static long _otherSeedWarnedAt;
    const long OtherSeedWarningEvery = 60 * 60;
    const float OtherSeedWarningSeconds = 15f;

    public static void Reset() => _warnedOtherSeed = false;

    public static void Tick(IMemory m, long frame)
    {
        if (!ApClient.HasSeed || !SeedPlan.Ready) return; // offline: recorded, sent once connected
        if (frame % ScanInterval != 0) return;
        if (m.ReadU8(Game.GameStateAddr) != (byte)GameState.Play) return;

        var link = SaveLink.Claim(m);
        if (link == SaveLink.Status.OtherSeed)
        {
            // Shown again every minute while it lasts.
            if (!_warnedOtherSeed || frame - _otherSeedWarnedAt >= OtherSeedWarningEvery)
            {
                if (!_warnedOtherSeed)
                    Log.Error("this save belongs to a different seed or slot than the one connected: nothing is placed, sent or received.");
                _warnedOtherSeed = true;
                _otherSeedWarnedAt = frame;
                ApClient.ShowToast("Wrong seed",
                    "This save is from another seed. Connect to its server.",
                    OtherSeedWarningSeconds);
            }
            return;
        }
        if (link != SaveLink.Status.ThisSeed) return; // Alucard's game hasn't started yet

        int slot = ApClient.Slot;
        bool playedUnlinked = SaveLink.JustLinked;
        SaveLink.JustLinked = false;
        var spots = Spots.Now;
        bool enemies = EnemiesCount(m);
        List<long>? found = null;
        foreach (var (loc, relic) in spots.Open)
        {
            if (loc.Kind == Detect.Enemy && !enemies) continue;
            if (relic != 0 ? OwnsRelic(m, relic) : IsCollectedAsVanilla(m, loc)) (found ??= []).Add(loc.Id);
        }
        HideSentItems(m, spots);
        if (found == null) return;

        if (found.Contains(Dopp40Location) && ApClient.IsMissing(Dopp10Location) && !found.Contains(Dopp10Location))
            found.Add(Dopp10Location);

        foreach (var id in found)
        {
            var loc = LocationData.Get(id);
            Log.Info($"checked: {loc?.Name ?? id.ToString()}");
            if (ApClient.TryGetScout(id, out var spot) && spot.Player == slot && spot.Trap)
                Traps.Queue(spot.Item, null);
            // Spots collected before this save was linked gave their vanilla item, so give the seed's.
            // (Special spots and enemysanity are covered by OwedItems either way.)
            if (playedUnlinked && loc != null && loc.Kind != Detect.Enemy && !SeedPlan.IsUnsupported(id)
                && ApClient.TryGetScout(id, out var scout) && scout.PlacedAsOwn(slot))
                ItemGiver.QueueDirect(scout.Item, loc.Name);
        }
        ApClient.SendChecks(found);
    }

    // Another player's item (or our own trap) that has already been sent (picked up before a death or reload,
    // or taken with !collect) is set as picked up in this save, so it doesn't appear again. Only floor items,
    // where that is one pickup flag. Our own are given back too (LostItems).
    static void HideSentItems(IMemory m, Spots spots)
    {
        foreach (var loc in spots.Sent) SetPickedUp(m, loc);
    }

    public static void SetPickedUp(IMemory m, LocationInfo loc)
    {
        byte bit = (byte)(1 << loc.Place.PickupBit);
        foreach (var flag in loc.Place.PickupFlags)
        {
            byte now = m.ReadU8(flag);
            if ((now & bit) == 0) m.WriteU8(flag, (byte)(now | bit));
        }
    }

    public static uint RelicAddr(long item) => RelicBase + (uint)(item - ItemData.FirstRelic);

    public static bool OwnsRelic(IMemory m, uint addr) => (m.ReadU8(addr) & 1) != 0;

    // Whether kills count: with enemysanity, and the Faerie scroll if the seed asks for it.
    static bool EnemiesCount(IMemory m) =>
        ApClient.OptionInt("enemysanity") != 0
        && (ApClient.OptionInt("enemysanity_needs_faerie_scroll") == 0 || OwnsRelic(m, RelicBase + FaerieScrollRelic));

    // Whether the spot's own flag says it was collected, whatever item it held.
    public static bool IsCollectedAsVanilla(IMemory m, LocationInfo loc)
    {
        if (loc.Id == LibrarianLocation)
        {
            // One of our relics: sold as that relic, so bought once it's owned. An item: sold as a normal
            // shop entry, and ApLook records the purchase. Neither (not placed): visiting him counts.
            if (ApClient.TryGetScout(loc.Id, out var s) && s.Player == ApClient.Slot && ItemData.IsRelic(s.Item))
                return OwnsRelic(m, RelicAddr(s.Item));
            if (SeedPlan.LibrarianSellsItem) return ApLook.LibrarianBought(m);
            return m.ReadU8(Game.StageIdAddr) == LibraryStage && m.ReadU16(RoomFingerprintAddr) == LibrarianRoom;
        }

        switch (loc.Kind)
        {
            case Detect.Loot:
                foreach (var addr in loc.Addresses)
                    if ((m.ReadU8(addr) & (1 << loc.Bit)) != 0) return true;
                return false;
            case Detect.Break:
                return (m.ReadU8(loc.Addresses[0]) & loc.Mask) != 0;
            case Detect.KillTime:
                return m.ReadU32(loc.Addresses[0]) != 0;
            case Detect.Enemy:
                return (m.ReadU8(loc.Addresses[0]) & (1 << loc.Bit)) != 0 && EnemiesCount(m);
            default:
                return false;
        }
    }

    // Every frame, before DeathLink (a death arriving as Dracula falls would otherwise cost the goal). Once
    // reached, it's in the save and the seed cache (ApClient.ReachGoal): sent now if connected, else on the
    // next connection, so going offline or closing the game during the ending can't lose it.
    public static void TickGoal(IMemory m)
    {
        if (!ApClient.HasSeed || SaveLink.Check(m) != SaveLink.Status.ThisSeed) return;
        if (!GoalReached(m))
        {
            bool richter = RichterIsGoal;
            if (!(richter ? RichterDefeated(m) : DraculaDefeated(m)))
            {
                _toldBossesLeft = false;
                return;
            }
            // all_bosses: the last fight alone isn't the goal.
            int left = BossesLeft(m).Count;
            if (left > 0)
            {
                if (!_toldBossesLeft)
                {
                    Log.Info($"{(richter ? "Richter" : "Dracula")} defeated, but the goal takes every boss: {left} left");
                    ApClient.ShowToast("Goal", left == 1 ? "1 boss left" : $"{left} bosses left", 10f);
                }
                _toldBossesLeft = true;
                return;
            }
            m.WriteU8(GoalFlagAddr, (byte)(m.ReadU8(GoalFlagAddr) | GoalBit));
            Log.Info($"goal reached: {(richter ? "Richter" : "Dracula")} defeated");
        }
        ApClient.ReachGoal();
    }

    static bool _toldBossesLeft;

    // all_bosses: the seed's bosses, and the ones still standing. The game writes a boss's time attack record
    // when it dies, and keeps the records in the save.
    public static IEnumerable<string> Bosses()
    {
        if (ApClient.OptionInt("all_bosses") == 0) yield break;
        bool inverted = !RichterIsGoal;
        foreach (var (name, _, inInverted) in LogicData.Bosses)
            if (inverted || !inInverted) yield return name;
    }

    public static List<string> BossesLeft(IMemory m)
    {
        var left = new List<string>();
        if (ApClient.OptionInt("all_bosses") == 0) return left;
        bool inverted = !RichterIsGoal;
        foreach (var (name, record, inInverted) in LogicData.Bosses)
            if ((inverted || !inInverted) && m.ReadU32(Progress.TimeAttackAddr + (uint)(record * 4)) == 0) left.Add(name);
        return left;
    }

    public static bool GoalReached(IMemory m) => (m.ReadU8(GoalFlagAddr) & GoalBit) != 0;

    public static bool RichterIsGoal => ApClient.OptionInt("goal") == GoalDefeatRichter;

    static bool RichterDefeated(IMemory m)
    {
        if (m.ReadU8(Game.GameStateAddr) != (byte)GameState.Play) return false;
        if (m.ReadU32(DemoModeAddr) != 0 || m.ReadU32(AlucardHpAddr) == 0) return false;
        if (m.ReadU32(SavedRichterRecordAddr) != 0) return true;
        return m.ReadU8(Game.StageIdAddr) == RichterStage && m.ReadU16(RichterStepAddr) == RichterDeadStep;
    }

    static bool DraculaDefeated(IMemory m)
    {
        if (m.ReadU8(Game.GameStateAddr) != (byte)GameState.Play) return false;
        if (m.ReadU8(Game.StageIdAddr) != ShaftDraculaStage) return false;
        if (m.ReadU16(RoomFingerprintAddr) != DraculaRoom) return false;
        ushort draculaHp = m.ReadU16(DraculaHpAddr);
        if (draculaHp != 0 && draculaHp <= 60000) return false;
        if (m.ReadU32(AlucardHpAddr) == 0) return false;
        return m.ReadU8(DemoTimerAddr) != 4;
    }
}
