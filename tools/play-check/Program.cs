#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using RecompOne.Runtime.Context;
using RecompOne.Runtime.Dispatch;
using RecompOne.Runtime.Events;
using RecompOne.Runtime.Memory;
using Sotn;

namespace SotnArchipelago;

// Usage: play-check                        play a seed on the recomp's memory: pick up, die, load an older save
//        play-check server <address> <slot>   connect to a server: names kept on this PC, checks made offline
static class PlayCheck
{
    const uint RelicBase = 0x80097964, Flags = Progress.CastleFlagsAddr, Hp = 0x80097BA0;
    const int Me = 1, Other = 2;
    static readonly PSMemory M = new();
    static readonly CpuContext Cpu = new();
    static readonly Dictionary<long, int> Given = [];   // inventory items the mod handed to the game
    static int _problems;
    static long _frame;

    static int Main(string[] args)
    {
        RecompOne.Runtime.Runtime.SetContext(Cpu, M);
        Dispatcher.Register("play-check", new Inventory());
        Dispatcher.Load("play-check");
        if (args is ["server", var address, var slot]) Server(address, slot);
        else
        {
            for (int seed = 0; seed < 20; seed++) Play(seed);
        }
        Console.WriteLine(_problems == 0 ? "ok" : $"{_problems} problem(s)");
        return _problems == 0 ? 0 : 1;
    }

    static void Check(bool ok, string what)
    {
        if (ok) return;
        if (++_problems <= 20) Console.WriteLine("  PROBLEM: " + what);
    }

    // Stands in for the game's AddToInventory.
    sealed class Inventory : IOverlay
    {
        const uint Addr = 0x80010000;
        public string Name => "play-check";
        public IReadOnlyDictionary<uint, Action<CpuContext, IMemory>> Functions { get; } = new Dictionary<uint, Action<CpuContext, IMemory>>
        {
            [Addr] = (c, _) =>
            {
                long id = c.A1 == 0 ? c.A0 : c.A0 + 169;
                Given[id] = Given.GetValueOrDefault(id) + 1;
            },
        };
        public static void Install() => M.WriteU32(GameApi.AddToInventoryAddr, Addr);
    }

    static readonly (string Name, Action<VSyncEvent> Run)[] Parts =
        ((string, Action<VSyncEvent>)[])typeof(ArchipelagoMod).GetField("FrameParts", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

    static readonly VSyncEvent Event = new() { Context = Cpu, Memory = M };

    static void Frames(int n)
    {
        for (int i = 0; i < n; i++)
        {
            Event.Frame = ++_frame;
            foreach (var (name, run) in Parts)
                if (name is not ("Toasts" or "SeedCache" or "UseForSave")) run(Event);
        }
    }

    // ---- a seed on the game's memory ----

    static readonly long[] Relics = [.. ItemData.All.Where(i => i.Type == ItemType.Relic).Select(i => i.Id)];
    static readonly long[] Items = [.. ItemData.All.Where(i => i.Id is >= 1 and <= 258).Select(i => i.Id)];

    static void Play(int number)
    {
        // Every location, half of them with own items; each of our relics once.
        var rng = new Random(number);
        var spots = LocationData.All.ToArray();
        rng.Shuffle(spots);
        // The first Doppleganger before the second, whose fight otherwise gives the first one's item too.
        int first = Array.FindIndex(spots, l => l.Id == 388), second = Array.FindIndex(spots, l => l.Id == 397);
        if (second < first) (spots[first], spots[second]) = (spots[second], spots[first]);
        var relics = new Queue<long>(Relics);
        var held = new Dictionary<long, NetworkItem>();
        foreach (var loc in spots)
        {
            bool mine = relics.Count > 0 || rng.Next(2) == 0;
            long item = !mine ? 1 : relics.Count > 0 ? relics.Dequeue() : Items[rng.Next(Items.Length)];
            held[loc.Id] = new NetworkItem(item, loc.Id, mine ? Me : Other, 0);
        }
        Array.Clear(Save);
        Restore(Save);
        Inventory.Install();
        M.WriteU8(Game.GameStateAddr, (byte)GameState.Play);
        M.WriteU8(ItemGiver.EngineStepAddr, ItemGiver.EngineNormal);
        M.WriteU8(Flags + 0x34, 1);
        M.WriteU32(Hp, 100);
        M.WriteU32(Hp + 4, 100);
        Check(ApClient.ImportSeed(Seed($"PLAY{number}", held.Values, [], spots.Select(l => l.Id))), "seed not loaded");
        Given.Clear();
        Frames(200);
        Check(ApClient.CheckedCount == 0, $"{ApClient.CheckedCount} location(s) checked in a new game");
        Check(Given.Count == 0, "items given in a new game");

        // Play the first half, save, play the rest.
        int half = spots.Length / 2;
        PickUp(spots[..half], held);
        var saved = Snapshot();
        Expect(spots[..half], held, "played");
        PickUp(spots[half..], held);
        Expect(spots, held, "played on");
        Check(ApClient.CheckedCount == spots.Length, $"{ApClient.CheckedCount} of {spots.Length} locations checked");

        // Die: the save has the first half only. The rest comes back once, except what a boss, wall or shop still has.
        Given.Clear();
        Restore(saved);
        M.WriteU32(Hp, 100);
        Frames(2000);
        var lost = new Dictionary<long, int>();
        foreach (var loc in spots[half..])
        {
            var item = held[loc.Id];
            bool again = loc.Kind is Detect.KillTime or Detect.Break or Detect.Librarian && !SeedPlan.IsUnsupported(loc.Id);
            if (item.Player == Me && ItemData.IsRelic(item.Item))
                Check(M.ReadU8(RelicBase + (uint)(item.Item - ItemData.FirstRelic)) != 0, $"relic from {loc.Name} not given back");
            else if (item.Player == Me && !again) lost[item.Item] = lost.GetValueOrDefault(item.Item) + 1;
            if (loc.Kind == Detect.Loot)
                Check(CheckTracker.IsCollectedAsVanilla(M, loc) || ItemData.IsRelic(item.Item), $"{loc.Name} can be picked up again");
        }
        foreach (long id in lost.Keys.Union(Given.Keys))
            Check(lost.GetValueOrDefault(id) == Given.GetValueOrDefault(id),
                $"{ItemData.Get(id)?.Name}: {lost.GetValueOrDefault(id)} lost, {Given.GetValueOrDefault(id)} given back");

        // Playing the lost half again gives nothing twice.
        Given.Clear();
        PickUp(spots[half..], held, again: true);
        Check(Given.Count == 0, $"{Given.Count} item(s) given twice after a reload");
    }

    // What the game does when each location is collected.
    static void PickUp(IEnumerable<LocationInfo> spots, Dictionary<long, NetworkItem> held, bool again = false)
    {
        int n = 0;
        foreach (var loc in spots)
        {
            var item = held[loc.Id];
            bool relic = item.Player == Me && ItemData.IsRelic(item.Item) && !SeedPlan.IsUnsupported(loc.Id);
            uint relicAt = RelicBase + (uint)(item.Item - ItemData.FirstRelic);
            switch (loc.Kind)
            {
                case Detect.Loot when relic: M.WriteU8(relicAt, 3); break;
                case Detect.Loot or Detect.Enemy: Set(loc.Addresses[0], (byte)(1 << loc.Bit)); break;
                case Detect.Librarian when relic: M.WriteU8(relicAt, 3); break;
                case Detect.Librarian: Set(Flags + 0xFB, 0x80); break;
                default: // the boss falls, the wall breaks: its item is picked up a little later
                    if (loc.Kind == Detect.KillTime) M.WriteU32(loc.Addresses[0], 1); else Set(loc.Addresses[0], loc.Mask);
                    Frames(30);
                    Check(!relic || again || M.ReadU8(relicAt) == 0, $"relic from {loc.Name} given before it was picked up");
                    if (relic) M.WriteU8(relicAt, 3);
                    break;
            }
            if (++n % 7 == 0) Frames(n % 25);
        }
        Frames(4000); // the mod hands out one item every 20 frames
    }

    static void Set(uint addr, byte bits) => M.WriteU8(addr, (byte)(M.ReadU8(addr) | bits));

    // After playing these: what the mod had to hand out itself, once each (enemysanity, spots it can't place).
    static void Expect(IEnumerable<LocationInfo> spots, Dictionary<long, NetworkItem> held, string when)
    {
        var want = new Dictionary<long, int>();
        foreach (var loc in spots)
        {
            var item = held[loc.Id];
            if (item.Player != Me || loc.Kind != Detect.Enemy && !SeedPlan.IsUnsupported(loc.Id)) continue;
            if (ItemData.IsRelic(item.Item)) Check(M.ReadU8(RelicBase + (uint)(item.Item - ItemData.FirstRelic)) != 0, $"{when}: relic from {loc.Name} not given");
            else want[item.Item] = want.GetValueOrDefault(item.Item) + 1;
        }
        foreach (long id in want.Keys.Union(Given.Keys))
            Check(want.GetValueOrDefault(id) == Given.GetValueOrDefault(id),
                $"{when}: {ItemData.Get(id)?.Name} given {Given.GetValueOrDefault(id)} time(s), expected {want.GetValueOrDefault(id)}");
    }

    // What the game saves, as far as the mod reads it: castle flags, time attack records, relics.
    static readonly byte[] Save = new byte[0x1000 + 0x20];

    static byte[] Snapshot()
    {
        var data = new byte[Save.Length];
        for (uint i = 0; i < 0x1000; i++) data[i] = M.ReadU8(Flags + i);
        for (uint i = 0; i < 0x20; i++) data[0x1000 + i] = M.ReadU8(RelicBase + i);
        return data;
    }

    static void Restore(byte[] data)
    {
        for (uint i = 0; i < 0x1000; i++) M.WriteU8(Flags + i, data[i]);
        for (uint i = 0; i < 0x20; i++) M.WriteU8(RelicBase + i, data[0x1000 + i]);
    }

    static JsonObject Seed(string name, IEnumerable<NetworkItem> scouts, IEnumerable<long> done, IEnumerable<long> missing)
    {
        JsonArray Ids(IEnumerable<long> ids) => new([.. ids.Select(id => (JsonNode)id)]);
        return new JsonObject
        {
            ["version"] = 1, ["seed"] = name, ["slot"] = Me, ["team"] = 0, ["slot_name"] = "Alucard",
            ["slot_data"] = new JsonObject { ["enemysanity"] = 1 },
            ["players"] = new JsonArray(new JsonArray(Me, "Alucard", "Alucard", ApClient.GameName), new JsonArray(Other, "Maria", "Maria", "Other")),
            ["item_names"] = new JsonObject(), ["checked"] = Ids(done), ["missing"] = Ids(missing), ["received"] = new JsonArray(),
            ["scouts"] = new JsonArray([.. scouts.Select(i => (JsonNode)new JsonArray(i.Item, i.Location, i.Player, i.Flags))]),
        };
    }

    // ---- a real server ----

    static void Server(string address, string slot)
    {
        DataPackages.Folder = Path.Combine(Environment.CurrentDirectory, "datapackage");
        int games = 0;
        int NamesReceived() => Log.Snapshot().Count(l => l.Text.Contains("names received for"));
        void Connect()
        {
            ApClient.Connect(address, slot, "");
            for (int i = 0; i < 200 && !(ApClient.State == ConnectionState.Connected && ApClient.ScoutsComplete); i++) Thread.Sleep(50);
            Check(ApClient.State == ConnectionState.Connected && ApClient.ScoutsComplete, $"not connected: {ApClient.Status}");
        }
        void NamesKnown(string when)
        {
            foreach (var loc in LocationData.All)
            {
                if (!ApClient.TryGetScout(loc.Id, out var item)) continue;
                Check(ApClient.LocationName(loc.Id, ApClient.Slot) == loc.Name, $"{when}: no name for location {loc.Id}");
                Check(!ApClient.ItemName(item.Item, item.Player).StartsWith("Item "), $"{when}: no name for item {item.Item}");
            }
        }
        void ForgetNames()
        {
            foreach (var field in new[] { "_itemNames", "_locationNames", "_namesVersion" })
                ((System.Collections.IDictionary)typeof(ApClient).GetField(field, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!).Clear();
        }

        Connect();
        NamesKnown("from the server");
        games = NamesReceived();
        int files = Directory.GetFiles(DataPackages.Folder, "*.json", SearchOption.AllDirectories).Length;
        Check(games >= 2 && files == games, $"names of {games} game(s) received, {files} kept");
        ApClient.Disconnect();
        Connect();
        Check(NamesReceived() == games, "names asked for again though they're in memory");
        ApClient.Disconnect();
        ForgetNames();
        Connect();
        NamesKnown("from this PC");
        Check(NamesReceived() == games, "names asked for again though they're on this PC");

        // A file that isn't what its name says is asked for again.
        foreach (var file in Directory.GetFiles(DataPackages.Folder, "*.json", SearchOption.AllDirectories)) File.WriteAllText(file, "{");
        ApClient.Disconnect();
        ForgetNames();
        Connect();
        NamesKnown("after a broken file");
        Check(NamesReceived() == 2 * games, "broken files not replaced");

        // Checked while offline: sent on the next connection. Not what's only in the seed's file: the same seed may
        // have been hosted again from the start.
        var open = LocationData.All.Where(l => ApClient.IsMissing(l.Id)).Select(l => l.Id).ToArray();
        SeedCache.Tick(300);
        uint id = SaveLink.ExpectedHash();
        void PlayOffline(long location)
        {
            ApClient.Disconnect();
            Check(SeedCache.Load(id), "seed not kept");
            ApClient.SendChecks([location]);
        }
        void ConnectAgain()
        {
            Connect();
            SeedCache.Tick(300);
            Thread.Sleep(500);
            ApClient.Disconnect();
            Connect(); // now it's what the server says
        }
        PlayOffline(open[0]);
        ConnectAgain();
        Check(ApClient.IsChecked(open[0]), "offline check not sent");
        PlayOffline(open[1]);
        SeedCache.Tick(300);
        ApClient.Disconnect();
        ConnectAgain();
        Check(!ApClient.IsChecked(open[1]), "a check that's only in the seed's file was sent");
        Check(ApClient.CheckedCount == LocationsBefore(open) + 1, "other locations checked too");
        ApClient.Disconnect();

        int LocationsBefore(long[] missing) => ApClient.LocationCount - missing.Length;
    }
}
