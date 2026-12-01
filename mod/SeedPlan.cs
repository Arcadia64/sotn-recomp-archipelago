#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using RecompOne.Runtime.Context;
using RecompOne.Runtime.Memory;
using RecompOne.Runtime.Modding;
using Sotn;

namespace SotnArchipelago;

// What this seed writes into RAM, per stage, and the stage-load hook that writes it. SeedBuild works the
// writes out (item placement, option tweaks, and the seed's rolls from slot data); this keeps them by stage
// and puts them in as each file loads.
static class SeedPlan
{
    const int DraStage = SeedBuild.DraStage;
    const uint OverlayBase = SeedBuild.OverlayBase;

    static int _builtFor = -1;
    static SeedBuild.Source _source;
    static Dictionary<string, Dictionary<int, List<(int Offset, byte Value)>>> _graphics = [];
    static IReadOnlyDictionary<uint, byte> _richter = new Dictionary<uint, byte>();
    static List<RamWrite> _sel = [];
    static readonly Dictionary<int, List<RamWrite>> _byStage = [];
    static readonly HashSet<long> _unsupported = [];
    static readonly Dictionary<int, long> _byPickupFlag = [];
    static readonly Dictionary<int, List<long>> _directDrops = [];

    public static bool Ready => _builtFor >= 0 && _builtFor == ApClient.ConnectionId;

    // Whether the seed applies to the game in RAM: it's in, and the save isn't another seed's. A save from
    // another seed plays as the vanilla game until the mod has that save's seed (connected or cached).
    public static bool ActiveFor(IMemory m) => Ready && SaveLink.Check(m) != SaveLink.Status.OtherSeed;

    // F_GAME / F_GAME2 patch bytes by 0x2000-byte chunk, or null.
    public static Dictionary<int, List<(int Offset, byte Value)>>? GraphicsBytes(string file) =>
        Ready && _graphics.TryGetValue(file, out var chunks) ? chunks : null;

    // RIC.BIN patch bytes by file offset.
    public static IReadOnlyDictionary<uint, byte> RichterOverlayBytes => _richter;
    public static SeedBuild.Source Source => _source;
    public static int UnsupportedCount => _unsupported.Count;

    // The Librarian's Jewel of Open slot sells an item (own or another player's) as a normal shop
    // entry (Special.ShopEntryWithItem), rather than a relic.
    public static bool LibrarianSellsItem { get; private set; }

    // Spots whose item the mod can't place yet; the vanilla item stays and own items are given directly.
    public static bool IsUnsupported(long location) => Ready && _unsupported.Contains(location);

    // Item-table pickup flag index (g_CastleFlags+0x100 bit number) -> location.
    public static long? LocationForPickupFlag(int flag) => _byPickupFlag.TryGetValue(flag, out var id) ? id : null;

    // Other players' items in this stage that drop straight from a wall, boss or cutscene.
    public static IReadOnlyList<long> DirectDropsIn(int stage) =>
        _directDrops.TryGetValue(stage, out var list) ? list : Array.Empty<long>();

    // Game thread, every frame: build once all scouts are in.
    public static void Update()
    {
        if (!ApClient.HasSeed) return;
        if (Ready || !ApClient.ScoutsComplete) return;

        // A different seed (or the same one again): DRA back to its own bytes before this seed's go in.
        if (RecompOne.Runtime.Runtime.Mem is { } before) RestoreDra(before);

        _byStage.Clear();
        SpillSlots.Clear();
        _unsupported.Clear();
        _byPickupFlag.Clear();
        _directDrops.Clear();
        ApLook.Reset();
        int slot = ApClient.Slot;

        var plan = SeedBuild.Build(ApClient.SlotData?["recomp"] as JsonObject, ApClient.TryGetScout, slot,
                                   name => ApClient.OptionInt(name), Look.ApItem);
        _source = plan.Source;
        _graphics = plan.Graphics;
        _richter = plan.Richter;
        _sel = plan.Sel;
        foreach (var w in plan.Writes) Add(w);
        foreach (var (id, why) in plan.Unsupported)
        {
            _unsupported.Add(id);
            Log.Info($"not placed yet: {LocationData.Get(id)?.Name} ({why}); checked on arrival, own items are given directly");
        }
        foreach (var loc in LocationData.All)
            if (ApClient.TryGetScout(loc.Id, out var scout)) IndexPickups(loc, scout, slot);
        LibrarianSellsItem = plan.LibrarianSellsItem;
        _builtFor = ApClient.ConnectionId;

        if (plan.Problem != null) Log.Error(plan.Problem);
        string from = plan.Source switch
        {
            SeedBuild.Source.Rolls => "items and option tweaks worked out here, rolls from the seed",
            SeedBuild.Source.WholePatch => "the whole patch from the seed (a world before 0.6)",
            _ => "items only, worked out from scouts",
        };
        Log.Info($"placement ready ({from}): {_byStage.Count} stage(s), {plan.SeedBytes} byte(s) of tweaks and rolls, "
               + $"{plan.SkippedBytes} not applicable to the recomp, {_unsupported.Count} spot(s) not placed yet");
        // Easy to miss in the log: without the seed's own data (a world version this mod can't read),
        // only item placement and the options the mod reads itself apply.
        if (plan.Source == SeedBuild.Source.ScoutsOnly)
            ApClient.ShowToast("Archipelago", "Unsupported world version: items only. Update the mod.");

        // Mid-game connect: place items in the stage already loaded. Only during normal play, when
        // the loaded overlay is the current stage's; otherwise the next stage load does it.
        var m = RecompOne.Runtime.Runtime.Mem;
        if (m == null) return;
        ApplyDra(m);
        if (m.ReadU8(Game.GameStateAddr) == (byte)GameState.Play && m.ReadU8(ItemGiver.EngineStepAddr) == ItemGiver.EngineNormal)
            ApplyCurrentStage("connected", m);
    }

    static void IndexPickups(LocationInfo loc, NetworkItem scout, int slot)
    {
        var p = loc.Place;
        foreach (var flag in p.PickupFlags)
            _byPickupFlag[ApLook.PickupFlagIndex(flag, p.PickupBit)] = loc.Id;

        if (scout.PlacedAsOwn(slot)) return;
        // Other players' items that drop straight from a wall, boss or cutscene carry no pickup flag.
        void Direct(int stage)
        {
            if (!_directDrops.TryGetValue(stage, out var list)) _directDrops[stage] = list = [];
            if (!list.Contains(loc.Id)) list.Add(loc.Id);
        }
        if (p.NoOffset || loc.VanillaItem == "Holy glasses" || loc.Id == 40)
            foreach (var a in p.Addresses) Direct(a.Stage);
        foreach (var a in p.BossDrop) Direct(a.Stage);
        foreach (var a in p.Reward) Direct(a.Stage);
    }

    static void Add(RamWrite w)
    {
        if (SpillSlots.Take(w.Stage, w.Addr, w.Value, w.Size)) return; // put in only while read (SpillSlots)
        if (!_byStage.TryGetValue(w.Stage, out var list)) _byStage[w.Stage] = list = [];
        list.Add(w);
    }

    // func_800F16D0 works out the stage to load. RunMainEngine calls it when setting up a stage whose
    // overlay is already loaded, which is where the built-in randomizer applies its stage writes
    // too (Randomizer.ApplyInternalRandomizer). HandlePlay also calls it before the overlay is
    // loaded; writes then would land in the previous overlay (e.g. the file select) and be lost.
    const uint HandlePlayCallReturn = 0x800E4CE0;

    [PreHook("dra", "func_800F16D0")]
    static void OnStageLoad(CpuContext c, IMemory m)
    {
        if (c.RA == HandlePlayCallReturn || !Ready) return;
        RecompRando.Guard(m); // before the recomp's own randomizer, which runs after this in the same function
        ApplyDra(m);
        ApplyCurrentStage("stage load", m);
    }

    static void ApplyDra(IMemory m)
    {
        if (!ActiveFor(m)) return;
        ApLook.WriteArt(m);
        if (_byStage.TryGetValue(DraStage, out var list))
        {
            foreach (var w in list) KeepDraOriginal(m, w.Addr, w.Size);
            Write(m, list);
        }

        // drop_rate guaranteed (and easy): Rom.py patches the drop choice in DRA, which the recomp reads
        // (RandoPatch.func_800FF494), and the luck roll in every stage's HitDetection, which it doesn't.
        // The recomp's own "always drop" switch (RandoPatch.func_800FF460) covers the roll.
        if (m.ReadU32(GuaranteedDropSite) == GuaranteedDropWord1 && m.ReadU32(GuaranteedDropSite + 4) == GuaranteedDropWord2)
        {
            KeepDraOriginal(m, AlwaysDropSwitch, 4);
            m.WriteU32(AlwaysDropSwitch, AlwaysDropValue);
        }
        _draApplied = true;
    }

    // DRA stays in RAM all session and gets the seed's writes from boot, before a save is chosen. Its own
    // bytes are kept (the first time each is written), so a save from another seed gets them back, and a
    // new seed doesn't inherit writes from the previous one.
    static readonly Dictionary<uint, byte> _draOriginal = [];
    static bool _draApplied;

    static void KeepDraOriginal(IMemory m, uint addr, int size)
    {
        for (uint i = 0; i < size; i++) _draOriginal.TryAdd(addr + i, m.ReadU8(addr + i));
    }

    static void RestoreDra(IMemory m)
    {
        foreach (var (addr, value) in _draOriginal) m.WriteU8(addr, value);
        _draApplied = false;
    }

    // Every frame: DRA holds the seed's bytes exactly when the seed applies to the game in RAM.
    public static void SyncDra(IMemory m)
    {
        bool want = ActiveFor(m);
        if (want && !_draApplied) ApplyDra(m);
        else if (!want && _draApplied) RestoreDra(m);
    }

    const uint GuaranteedDropSite = 0x800FF4C0, GuaranteedDropWord1 = 0x3C068009, GuaranteedDropWord2 = 0x34C67BF4;

    // With that patch, the recomp's func_800FF494 alternates the rare (0x40) and uncommon (0x20) drop on the
    // kill count's parity the other way round from the patch (odd: rare). Match the patch.
    [PostHook("dra", "func_800FF494")]
    static void GuaranteedDropOrder(CpuContext c, IMemory m)
    {
        if (!ActiveFor(m) || m.ReadU32(GuaranteedDropSite) != GuaranteedDropWord1 || m.ReadU32(GuaranteedDropSite + 4) != GuaranteedDropWord2) return;
        if (c.V0 == 0x20) c.V0 = 0x40;
        else if (c.V0 == 0x40) c.V0 = 0x20;
    }
    const uint AlwaysDropSwitch = 0x800FF460, AlwaysDropValue = 0x34020100;

    // Files loaded outside stage loads (SEL: title, file select, ending) are written each frame while
    // loaded and the CD is idle, i.e. once the whole file is in. The writes are the same every time.
    // The recomp can keep "sel" in its loaded overlays after a stage has replaced it, so the overlay's
    // header (its first word, as the recomp's own ScreenBounds checks) says whether SEL is really there.
    const uint IsUsingCdAddr = 0x8006C3B0, CdStepAddr = 0x8006C398;
    const uint SelHeaderWord = 0x801AEED8;

    public static void ApplyResidentFiles(IMemory m)
    {
        if (!Ready || _sel.Count == 0) return;
        if (m.ReadU8(Game.GameStateAddr) == (byte)GameState.Play) return;
        if (m.ReadU32(IsUsingCdAddr) != 0 || m.ReadU32(CdStepAddr) != 0) return;
        if (m.ReadU32(OverlayBase) != SelHeaderWord) return;
        if (System.Array.IndexOf(RecompOne.Runtime.Dispatch.Dispatcher.ActiveNames, "sel") < 0) return;
        Write(m, _sel);
    }

    static void ApplyCurrentStage(string why, IMemory m)
    {
        if (!ActiveFor(m)) return;
        int stage = m.ReadU8(Game.StageIdAddr);
        if (!_byStage.TryGetValue(stage, out var list)) return;
        Write(m, list);
        Log.Info($"{why}: placed {list.Count} write(s) in {(Stage)stage} (0x{stage:X2})");
    }

    static void Write(IMemory m, List<RamWrite> list)
    {
        foreach (var w in list)
        {
            if (w.Size == 1) m.WriteU8(w.Addr, (byte)w.Value);
            else m.WriteU16(w.Addr, w.Value);
        }
    }
}
