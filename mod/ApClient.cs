#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace SotnArchipelago;

public enum ConnectionState { Disconnected, Connecting, Connected }

// Archipelago network protocol: https://github.com/ArchipelagoMW/Archipelago/blob/main/docs/network%20protocol.md
// The socket runs on a background task. Anything the game has to act on is queued
// and drained on the game thread (see Drain*), so game RAM is never touched from here.
public static class ApClient
{
    // This project's AP world (apworld/sotn_recomp). fdelduque's world for BizHawk is "Symphony of the Night".
    public const string GameName = "Symphony of the Night (Recomp)";

    // Remote items and starting inventory come from the server; our own items are placed in the game.
    const int ItemsHandling = 0b101;

    static readonly object _gate = new();
    static WebSocketTransport? _socket;
    static CancellationTokenSource? _cts;

    static string _slotName = "";
    static string _password = "";
    static string _uuid = "";
    static volatile bool _refused;
    static readonly int[] RetrySeconds = [2, 5, 10, 20, 30];

    // Everything below is guarded by _gate.
    static ConnectionState _state = ConnectionState.Disconnected;
    static string _status = "Not connected";
    static string _seedName = "";
    static int _slot = -1;
    static int _team = -1;
    static JsonObject? _slotData;
    static volatile Dictionary<string, int> _options = [];   // the options in slot data; replaced, never changed
    static readonly Dictionary<int, (string Name, string Alias, string Game)> _players = [];
    static readonly Dictionary<string, Dictionary<long, string>> _itemNames = [];
    static readonly Dictionary<string, Dictionary<long, string>> _locationNames = [];
    static readonly Dictionary<string, string> _namesVersion = [];   // the data package checksum they came from
    static readonly HashSet<long> _checked = [];
    static readonly HashSet<long> _missing = [];
    static readonly Dictionary<long, NetworkItem> _scouts = [];
    static NetworkItem[] _received = [];   // replaced, never changed
    static readonly HashSet<string> _tags = [];

    static int _connectionId;
    static volatile int _revision;

    // The seed and slot the scouts (and the goal) belong to: a reconnect to the same one keeps them, so the
    // seed's placement stays in use while the server answers the scouts again.
    static string _scoutsFor = "";

    // The goal reached in this seed (CheckTracker.TickGoal); sent on each connection until the server has it.
    static bool _goalReached;
    // How many of the received items have been past the point of setting off a trap (Traps.OnReceived).
    static int _trapsHandled;
    static int _goalSentOn = -1;

    // The seed came from this PC's cache (SeedCache), not a live connection: the game can be played with
    // it; checks are sent and items received the next time we connect.
    static bool _offline;

    static readonly ConcurrentQueue<(string Title, string Message, float Seconds)> _toasts = new();
    static readonly ConcurrentQueue<string> _deaths = new();

    public static ConnectionState State { get { lock (_gate) return _state; } }

    // Whether the seed is known: connected, or loaded from the cache for a save played before.
    public static bool HasSeed { get { lock (_gate) return _state == ConnectionState.Connected || _offline; } }
    public static bool Offline { get { lock (_gate) return _offline; } }
    public static string Status { get { lock (_gate) return _status; } }
    public static string SeedName { get { lock (_gate) return _seedName; } }
    public static int Slot { get { lock (_gate) return _slot; } }
    public static int Team { get { lock (_gate) return _team; } }
    public static string SlotName => _slotName;
    public static JsonObject? SlotData { get { lock (_gate) return _slotData; } }
    public static int CheckedCount { get { lock (_gate) return _checked.Count; } }
    public static int LocationCount { get { lock (_gate) return _checked.Count + _missing.Count; } }
    public static int ScoutCount { get { lock (_gate) return _scouts.Count; } }

    // Changes on every successful connect, so per-seed state can tell it's stale.
    public static int ConnectionId { get { lock (_gate) return _connectionId; } }

    // Changes whenever anything here that isn't the connection's state does (locations, items, scouts, names), so
    // what's worked out from it is only worked out again then.
    public static int Revision => _revision;

    public static bool ScoutsComplete
    {
        get { lock (_gate) return _slot >= 0 && _scouts.Count > 0 && _scouts.Count >= _checked.Count + _missing.Count; }
    }

    // Not to be written to.
    public static NetworkItem[] Received { get { lock (_gate) return _received; } }

    // ---- the seed cache (SeedCache) ----

    // Everything the mod needs to play this seed without a connection.
    public static JsonObject? ExportSeed()
    {
        lock (_gate)
        {
            if (_slot < 0 || _slotData == null || _seedName.Length == 0) return null;
            var names = new JsonObject();
            foreach (var scout in _scouts.Values)
            {
                string game = _players.TryGetValue(scout.Player, out var pl) ? pl.Game : GameName;
                if (!_itemNames.TryGetValue(game, out var map) || !map.TryGetValue(scout.Item, out var name)) continue;
                if (names[game] is not JsonObject gameNames) names[game] = gameNames = new JsonObject();
                gameNames[scout.Item.ToString()] = name;
            }
            if (_itemNames.TryGetValue(GameName, out var own))
            {
                if (names[GameName] is not JsonObject ownNames) names[GameName] = ownNames = new JsonObject();
                foreach (var (id, name) in own) ownNames[id.ToString()] = name;
            }
            return new JsonObject
            {
                ["version"] = 1,
                ["seed"] = _seedName,
                ["slot"] = _slot,
                ["team"] = _team,
                ["slot_name"] = _slotName,
                ["slot_data"] = _slotData.DeepClone(),
                ["players"] = new JsonArray(_players.Select(kv => (JsonNode)new JsonArray(kv.Key, kv.Value.Name, kv.Value.Alias, kv.Value.Game)).ToArray()),
                ["item_names"] = names,
                ["checked"] = new JsonArray(_checked.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray()),
                ["missing"] = new JsonArray(_missing.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray()),
                ["scouts"] = new JsonArray(_scouts.Values.Select(Row).ToArray()),
                ["received"] = new JsonArray(_received.Select(Row).ToArray()),
                ["goal"] = _goalReached,
                ["traps"] = _trapsHandled,
                ["hints"] = Messages.HintsJson(),
            };
        }

        static JsonNode Row(NetworkItem i) => new JsonArray(i.Item, i.Location, i.Player, i.Flags);
    }

    // Play a cached seed while not connected.
    public static bool ImportSeed(JsonObject seed)
    {
        try
        {
            lock (_gate)
            {
                if (_state == ConnectionState.Connected) return false; // while connecting: used until connected
                _seedName = seed["seed"]!.GetValue<string>();
                _slot = seed["slot"]!.GetValue<int>();
                _team = seed["team"]!.GetValue<int>();
                _slotName = seed["slot_name"]!.GetValue<string>();
                SetSlotData(seed["slot_data"]!.AsObject().DeepClone().AsObject());
                _players.Clear();
                foreach (var row in seed["players"]!.AsArray())
                    _players[row![0]!.GetValue<int>()] = (row[1]!.GetValue<string>(), row[2]!.GetValue<string>(), row[3]!.GetValue<string>());
                foreach (var (game, ids) in seed["item_names"]!.AsObject())
                {
                    if (!_itemNames.TryGetValue(game, out var map)) _itemNames[game] = map = [];
                    foreach (var (id, name) in ids!.AsObject()) map[long.Parse(id)] = name!.GetValue<string>();
                }
                _checked.Clear();
                _missing.Clear();
                foreach (var id in Ids(seed["checked"])) _checked.Add(id);
                foreach (var id in Ids(seed["missing"])) _missing.Add(id);
                _scouts.Clear();
                foreach (var row in seed["scouts"]!.AsArray()) { var i = Item(row!); _scouts[i.Location] = i; }
                _received = seed["received"]!.AsArray().Select(row => Item(row!)).ToArray();
                _goalReached = seed["goal"]?.GetValue<bool>() ?? false;
                _trapsHandled = seed["traps"]?.GetValue<int>() ?? 0;
                Messages.SetHints(seed["hints"]);
                _scoutsFor = Identity(_seedName, _slot);
                _connectionId++;
                _revision++;
                _offline = true;
                _status = $"Offline as {_slotName}. Connect to sync.";
            }
            CheckTracker.Reset();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"couldn't use the cached seed: {ex.Message}");
            return false;
        }

        static NetworkItem Item(JsonNode row) => new(row[0]!.GetValue<long>(), row[1]!.GetValue<long>(), row[2]!.GetValue<int>(), row[3]!.GetValue<int>());
    }

    public static bool TryGetScout(long location, out NetworkItem item)
    {
        lock (_gate) return _scouts.TryGetValue(location, out item);
    }

    public static bool IsChecked(long location)
    {
        lock (_gate) return _checked.Contains(location);
    }

    public static bool IsMissing(long location)
    {
        lock (_gate) return _missing.Contains(location);
    }

    // ---- connecting ----

    public static void Connect(string server, string slotName, string password)
    {
        Disconnect(keepOfflineSeed: true);
        var addresses = ServerAddress.Parse(server);
        if (addresses == null)
        {
            string problem = $"Bad server address \"{server.Trim()}\". Example: archipelago.gg:38281";
            Log.Error(problem);
            SetState(ConnectionState.Disconnected, problem);
            return;
        }
        _slotName = slotName.Trim();
        _password = password;
        _uuid = ClientUuid();
        _refused = false;
        var cts = new CancellationTokenSource();
        _cts = cts;
        SetState(ConnectionState.Connecting, $"Connecting to {addresses[0].Authority}...");
        _ = Task.Run(() => KeepConnectedAsync(addresses, cts.Token));
    }

    // Reconnects after a dropped connection, backing off, until Disconnect or the server refuses us.
    static async Task KeepConnectedAsync(Uri[] addresses, CancellationToken ct)
    {
        try
        {
            int failures = 0;
            while (!ct.IsCancellationRequested)
            {
                bool wasConnected = await RunAsync(addresses, ct);
                if (ct.IsCancellationRequested || _refused) return;
                failures = wasConnected ? 0 : failures + 1;
                int wait = RetrySeconds[System.Math.Min(failures, RetrySeconds.Length - 1)];
                string why;
                lock (_gate) why = _status;
                SetState(ConnectionState.Connecting, $"{why}. Retrying in {wait}s...");
                try { await Task.Delay(TimeSpan.FromSeconds(wait), ct); }
                catch (OperationCanceledException) { return; }
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Not expected. Say so, rather than staying on "Connecting..." with nothing running.
            Log.Error($"stopped connecting: {ex}");
            SetState(ConnectionState.Disconnected, $"Stopped connecting: {ex.Message}");
        }
    }

    public static void Disconnect() => Disconnect(keepOfflineSeed: false);

    static void Disconnect(bool keepOfflineSeed)
    {
        var cts = _cts;
        var socket = _socket;
        _cts = null;
        _socket = null;
        cts?.Cancel();
        if (socket != null) _ = socket.CloseAsync().ContinueWith(_ => socket.Dispose());
        lock (_gate)
        {
            if (keepOfflineSeed && _offline) return;
            _offline = false;
            _slot = -1;
            SetSlotData(null);
            _checked.Clear();
            _missing.Clear();
            _scouts.Clear();
            _scoutsFor = "";
            _goalReached = false;
            _trapsHandled = 0;
            _received = [];
            _tags.Clear();
            _revision++;
        }
        SetState(ConnectionState.Disconnected, "Not connected");
    }

    // One connection attempt and session. True if the server accepted us before it ended.
    static async Task<bool> RunAsync(Uri[] addresses, CancellationToken ct)
    {
        int connectedBefore = ConnectionId;
        WebSocketTransport? socket = null;
        Exception? lastError = null;
        foreach (var uri in addresses)
        {
            try
            {
                socket = await WebSocketTransport.ConnectAsync(uri, ct);
                Log.Info($"socket open: {uri}");
                break;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                lastError = ex;
                Log.Info($"could not open {uri}: {ex.Message}");
            }
        }

        if (socket == null)
        {
            if (!ct.IsCancellationRequested)
                SetState(ConnectionState.Disconnected, $"Can't connect: {lastError?.Message}");
            return false;
        }

        _socket = socket;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var text = await socket.ReceiveTextAsync(ct);
                if (text == null) break;
                HandleMessage(text);
            }
            if (!ct.IsCancellationRequested) SetState(ConnectionState.Disconnected, "Server closed");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error($"connection lost: {ex.Message}");
            if (!ct.IsCancellationRequested) SetState(ConnectionState.Disconnected, $"Connection lost: {ex.Message}");
        }
        finally
        {
            if (_socket == socket) _socket = null;
            socket.Dispose();
        }
        return ConnectionId != connectedBefore;
    }

    // ---- receiving ----

    static void HandleMessage(string text)
    {
        JsonArray packets;
        try
        {
            packets = JsonNode.Parse(text)!.AsArray();
        }
        catch (Exception ex)
        {
            Log.Error($"bad message from server: {ex.Message}");
            return;
        }

        foreach (var node in packets)
        {
            if (node is not JsonObject packet) continue;
            string cmd = packet["cmd"]?.GetValue<string>() ?? "";
            try
            {
                switch (cmd)
                {
                    case "RoomInfo": OnRoomInfo(packet); break;
                    case "DataPackage": OnDataPackage(packet); break;
                    case "Connected": OnConnected(packet); break;
                    case "ConnectionRefused": OnConnectionRefused(packet); break;
                    case "ReceivedItems": OnReceivedItems(packet); break;
                    case "LocationInfo": OnLocationInfo(packet); break;
                    case "RoomUpdate": OnRoomUpdate(packet); break;
                    case "PrintJSON": OnPrintJson(packet); break;
                    case "Bounced": OnBounced(packet); break;
                    case "Retrieved": OnRetrieved(packet); break;
                    case "SetReply": OnSetReply(packet); break;
                    case "InvalidPacket": Log.Error($"server rejected a packet: {packet["text"]}"); break;
                }
            }
            catch (Exception ex)
            {
                Log.Error($"handling {cmd}: {ex.Message}");
            }
        }
    }

    static void OnRoomInfo(JsonObject p)
    {
        var games = p["games"]?.AsArray().Select(g => g!.GetValue<string>()).Distinct().ToList() ?? [];
        lock (_gate) _seedName = p["seed_name"]?.GetValue<string>() ?? "";
        Log.Info($"room info: seed {SeedName}, games: {string.Join(", ", games)}");

        // Names for every game in the room, so messages can say what was sent and to whom: from this PC when it
        // has the room's version of them, or else from the server, a game at a time (as Archipelago's clients do).
        var packets = new List<JsonObject>();
        foreach (var game in games)
        {
            string version = p["datapackage_checksums"]?[game]?.GetValue<string>() ?? "";
            if (version.Length > 0)
            {
                lock (_gate) if (_namesVersion.GetValueOrDefault(game) == version) continue;
                if (DataPackages.Read(game, version) is { } data)
                {
                    UseNames(game, data);
                    continue;
                }
            }
            packets.Add(new JsonObject { ["cmd"] = "GetDataPackage", ["games"] = new JsonArray(JsonValue.Create(game)!) });
        }

        packets.Add(new JsonObject
        {
            ["cmd"] = "Connect",
            ["password"] = _password,
            ["game"] = GameName,
            ["name"] = _slotName,
            ["uuid"] = _uuid,
            ["version"] = new JsonObject { ["major"] = 0, ["minor"] = 6, ["build"] = 2, ["class"] = "Version" },
            ["items_handling"] = ItemsHandling,
            ["tags"] = new JsonArray(),
            ["slot_data"] = true,
        });
        Send(packets.ToArray());
    }

    static void OnDataPackage(JsonObject p)
    {
        var games = p["data"]?["games"]?.AsObject();
        if (games == null) return;
        foreach (var (game, node) in games)
        {
            if (node is not JsonObject data) continue;
            UseNames(game, data);
            DataPackages.Write(game, data);
            Log.Info($"names received for {game}");
        }
    }

    static void UseNames(string game, JsonObject data)
    {
        var items = Invert(data["item_name_to_id"]?.AsObject());
        var locations = Invert(data["location_name_to_id"]?.AsObject());
        lock (_gate)
        {
            _itemNames[game] = items;
            _locationNames[game] = locations;
            _namesVersion[game] = data["checksum"]?.GetValue<string>() ?? "";
            _revision++;
        }
    }

    static Dictionary<long, string> Invert(JsonObject? nameToId)
    {
        var map = new Dictionary<long, string>();
        if (nameToId == null) return map;
        foreach (var (name, id) in nameToId)
            if (id != null) map[id.GetValue<long>()] = name;
        return map;
    }

    static void OnConnected(JsonObject p)
    {
        List<long> all;
        long[] unsent;
        bool sendGoal;
        lock (_gate)
        {
            _connectionId++;
            _offline = false;
            int slot = p["slot"]!.GetValue<int>();
            if (Identity(_seedName, slot) != _scoutsFor)
            {
                _scouts.Clear();
                _scoutsFor = "";
                _goalReached = false;
                _trapsHandled = 0;
                _checked.Clear();
            }
            unsent = _checked.ToArray();
            sendGoal = _goalReached;
            if (sendGoal) _goalSentOn = _connectionId;
            _slot = slot;
            _team = p["team"]!.GetValue<int>();
            SetSlotData(p["slot_data"]?.AsObject());
            ReadPlayers(p);
            _checked.Clear();
            _missing.Clear();
            foreach (var id in Ids(p["checked_locations"])) _checked.Add(id);
            foreach (var id in Ids(p["missing_locations"])) _missing.Add(id);
            all = _checked.Concat(_missing).ToList();
            _revision++;
        }

        CheckTracker.Reset();
        SetState(ConnectionState.Connected, $"Connected as {_slotName}");
        Log.Info($"connected: slot {Slot}, {CheckedCount}/{LocationCount} locations checked");
        _toasts.Enqueue(("Archipelago", $"Connected as {_slotName}", ToastSeconds));

        // What is at each of our locations: which item, whose it is, and how important.
        Send(new JsonObject
        {
            ["cmd"] = "LocationScouts",
            ["locations"] = new JsonArray(all.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray()),
            ["create_as_hint"] = 0,
        });

        // Checked while the connection was down.
        SendChecks(unsent);

        if (OptionInt("death_link") > 0) SetTag("DeathLink", true);

        // This slot's hints, now and whenever they change (Messages window, item tracker).
        var hints = new JsonArray(JsonValue.Create(Messages.HintsKey(Team, Slot))!);
        Send(new JsonObject { ["cmd"] = "Get", ["keys"] = hints.DeepClone() },
             new JsonObject { ["cmd"] = "SetNotify", ["keys"] = hints });
        if (sendGoal)
        {
            Log.Info("goal: telling the server it was reached");
            SendGoal();
        }
    }

    static void ReadPlayers(JsonObject p)
    {
        var games = new Dictionary<int, string>();
        if (p["slot_info"] is JsonObject info)
            foreach (var (slot, data) in info)
                games[int.Parse(slot)] = data?["game"]?.GetValue<string>() ?? "";

        if (p["players"] is JsonArray players)
        {
            foreach (var player in players)
            {
                if (player is not JsonObject pl) continue;
                if (pl["team"]?.GetValue<int>() != _team) continue;
                int slot = pl["slot"]!.GetValue<int>();
                _players[slot] = (
                    pl["name"]?.GetValue<string>() ?? $"Player {slot}",
                    pl["alias"]?.GetValue<string>() ?? $"Player {slot}",
                    games.TryGetValue(slot, out var g) ? g : _players.GetValueOrDefault(slot).Game ?? "");
            }
        }
    }

    static void OnConnectionRefused(JsonObject p)
    {
        var errors = p["errors"]?.AsArray().Select(e => e?.GetValue<string>()).ToList() ?? [];
        var reason = errors.Count > 0 ? string.Join(", ", errors) : "unknown reason";
        Log.Error($"connection refused: {reason}");
        if (errors.Contains("InvalidGame"))
        {
            Log.Error($"that slot isn't a \"{GameName}\" slot: if it's Symphony of the Night, it was generated with fdelduque's world (for BizHawk); generate with sotn_recomp.apworld");
            ShowToast("Archipelago", "Wrong game for this slot. Generate with sotn_recomp.apworld.");
        }
        _refused = true;
        _cts?.Cancel();
        SetState(ConnectionState.Disconnected, $"Refused: {reason}");
    }

    static void OnReceivedItems(JsonObject p)
    {
        int index = p["index"]!.GetValue<int>();
        var items = Items(p["items"]).ToList();
        bool resync = false;
        lock (_gate)
        {
            if (index == 0) _received = [.. items];
            else if (index == _received.Length) _received = [.. _received, .. items];
            else resync = true;
            _revision++;
        }

        if (resync)
        {
            Log.Info($"received-item index {index} out of order, asking server to resend");
            Send(new JsonObject { ["cmd"] = "Sync" });
            return;
        }

        foreach (var item in items)
            Log.Info($"received {ItemName(item.Item, Slot)} from {PlayerName(item.Player)} ({LocationName(item.Location, item.Player)})");
    }

    static void OnLocationInfo(JsonObject p)
    {
        int count = 0;
        lock (_gate)
        {
            foreach (var item in Items(p["locations"]))
            {
                _scouts[item.Location] = item;
                count++;
            }
            _scoutsFor = Identity(_seedName, _slot);
            _revision++;
        }
        Log.Info($"scouted {count} location(s)");
    }

    static void OnRoomUpdate(JsonObject p)
    {
        lock (_gate)
        {
            bool changed = false;
            foreach (var id in Ids(p["checked_locations"]))
            {
                changed |= _checked.Add(id);
                _missing.Remove(id);
            }
            if (p.ContainsKey("players"))
            {
                ReadPlayers(p);
                changed = true;
            }
            if (changed) _revision++;
        }
    }

    static void OnRetrieved(JsonObject p)
    {
        string key = Messages.HintsKey(Team, Slot);
        if (p["keys"] is JsonObject keys && keys.ContainsKey(key)) Messages.SetHints(keys[key]);
    }

    static void OnSetReply(JsonObject p)
    {
        if (p["key"]?.GetValue<string>() == Messages.HintsKey(Team, Slot)) Messages.SetHints(p["value"]);
    }

    static void OnPrintJson(JsonObject p)
    {
        Messages.AddPrint(p);
        var text = RenderText(p["data"] as JsonArray);
        if (text.Length == 0) return;

        // Pop up what we found for other players; the game shows our own finds, and received
        // items get their own message when they're given (ItemGiver). The log has everything.
        string type = p["type"]?.GetValue<string>() ?? "";
        int receiving = p["receiving"]?.GetValue<int>() ?? -1;
        var itemNode = p["item"] as JsonObject;
        if (type == "ItemSend" && itemNode != null)
        {
            var item = Items(new JsonArray(itemNode.DeepClone())).First();
            Log.Item(text, item);
            if (item.Player == Slot && receiving != Slot)
                _toasts.Enqueue(($"Sent ({ItemClass.Name(item)})", $"{ItemName(item.Item, receiving)} to {PlayerName(receiving)}", ToastSeconds));
            return;
        }
        Log.Info(text);
    }

    static void OnBounced(JsonObject p)
    {
        var tags = p["tags"]?.AsArray().Select(t => t?.GetValue<string>()).ToList() ?? [];
        if (!tags.Contains("DeathLink")) return;
        var data = p["data"];
        string source = data?["source"]?.GetValue<string>() ?? "someone";
        if (source == _slotName) return;
        string cause = data?["cause"]?.GetValue<string>() ?? $"{source} died";
        Log.Info($"DeathLink: {cause}");
        _deaths.Enqueue(cause);
        Messages.AddLocal($"DeathLink: {cause}", Messages.Red);
    }

    // ---- sending ----

    public static void SendChecks(IEnumerable<long> locations)
    {
        var list = new List<long>();
        lock (_gate)
        {
            foreach (var id in locations)
                if (_missing.Remove(id))
                {
                    _checked.Add(id);
                    list.Add(id);
                }
            if (list.Count > 0) _revision++;
        }
        if (list.Count == 0) return;
        Send(new JsonObject
        {
            ["cmd"] = "LocationChecks",
            ["locations"] = new JsonArray(list.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray()),
        });
    }

    // The goal is reached: recorded for this seed (kept in the seed cache) and sent once per connection.
    public static void ReachGoal()
    {
        lock (_gate)
        {
            _goalReached = true;
            if (_state != ConnectionState.Connected || _goalSentOn == _connectionId) return;
            _goalSentOn = _connectionId;
        }
        SendGoal();
    }

    public static bool GoalReached { get { lock (_gate) return _goalReached; } }

    public static int TrapsHandled
    {
        get { lock (_gate) return _trapsHandled; }
        set { lock (_gate) _trapsHandled = value; }
    }

    static void SendGoal() => Send(new JsonObject { ["cmd"] = "StatusUpdate", ["status"] = 30 });

    static string Identity(string seed, int slot) => seed.Length == 0 || slot < 0 ? "" : $"{seed}:{slot}";

    // Which seed and slot is in use ("" if none): per-seed state kept elsewhere checks it's still current.
    public static string SeedIdentity { get { lock (_gate) return Identity(_seedName, _slot); } }

    public static void SendDeath(string cause)
    {
        Send(new JsonObject
        {
            ["cmd"] = "Bounce",
            ["tags"] = new JsonArray("DeathLink"),
            ["data"] = new JsonObject
            {
                ["time"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
                ["source"] = _slotName,
                ["cause"] = cause,
            },
        });
    }

    public static void SetDataStorage(string key, JsonNode value)
    {
        Send(new JsonObject
        {
            ["cmd"] = "Set",
            ["key"] = key,
            ["default"] = value.DeepClone(),
            ["want_reply"] = false,
            ["operations"] = new JsonArray(new JsonObject { ["operation"] = "replace", ["value"] = value }),
        });
    }

    public static void Say(string text) => Send(new JsonObject { ["cmd"] = "Say", ["text"] = text });

    static void SetTag(string tag, bool on)
    {
        string[] tags;
        lock (_gate)
        {
            if (on) _tags.Add(tag); else _tags.Remove(tag);
            tags = _tags.ToArray();
        }
        Send(new JsonObject
        {
            ["cmd"] = "ConnectUpdate",
            ["tags"] = new JsonArray(tags.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray()),
        });
    }

    static void Send(params JsonObject[] packets)
    {
        var socket = _socket;
        var ct = _cts?.Token ?? CancellationToken.None;
        if (socket == null) return;
        var text = new JsonArray(packets.Select(p => (JsonNode)p).ToArray()).ToJsonString();
        _ = Task.Run(async () =>
        {
            try { await socket.SendTextAsync(text, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Log.Error($"send failed: {ex.Message}"); }
        });
    }

    // ---- game thread ----

    public static bool TryDequeueToast(out (string Title, string Message, float Seconds) toast) => _toasts.TryDequeue(out toast);

    const float ToastSeconds = 5f;

    public static void ShowToast(string title, string message, float seconds = ToastSeconds) => _toasts.Enqueue((title, message, seconds));

    public static bool TryDequeueDeath(out string cause) => _deaths.TryDequeue(out cause!);

    // ---- names ----

    public static string PlayerName(int slot)
    {
        lock (_gate)
        {
            if (slot == 0) return "Server";
            return _players.TryGetValue(slot, out var p) ? p.Alias : $"Player {slot}";
        }
    }

    public static string ItemName(long item, int ownerSlot)
    {
        lock (_gate) return LookUp(_itemNames, item, ownerSlot, "Item");
    }

    public static string LocationName(long location, int ownerSlot)
    {
        lock (_gate) return LookUp(_locationNames, location, ownerSlot, "Location");
    }

    static string LookUp(Dictionary<string, Dictionary<long, string>> names, long id, int slot, string fallback)
    {
        var game = _players.TryGetValue(slot, out var p) ? p.Game : GameName;
        if (names.TryGetValue(game, out var map) && map.TryGetValue(id, out var name)) return name;
        return $"{fallback} {id}";
    }

    static string RenderText(JsonArray? parts)
    {
        if (parts == null) return "";
        var sb = new StringBuilder();
        foreach (var part in parts)
        {
            string text = part?["text"]?.GetValue<string>() ?? "";
            string type = part?["type"]?.GetValue<string>() ?? "text";
            int player = part?["player"]?.GetValue<int>() ?? Slot;
            switch (type)
            {
                case "player_id": sb.Append(PlayerName(int.Parse(text))); break;
                case "item_id": sb.Append(ItemName(long.Parse(text), player)); break;
                case "location_id": sb.Append(LocationName(long.Parse(text), player)); break;
                default: sb.Append(text); break;
            }
        }
        return sb.ToString();
    }

    // ---- helpers ----

    // Option names of seeds generated before they were renamed (AP world 0.2.x).
    static readonly Dictionary<string, string> OldOptionNames = new()
    {
        ["caverns_back_door"] = "open_no4",
        ["colosseum_back_door"] = "open_are",
        ["enemysanity_needs_faerie_scroll"] = "enemy_scroll",
        ["open_shortcuts"] = "unlocked_mode",
        ["heal_at_save_rooms"] = "auto_heal",
        ["skip_prologue"] = "remove_prologue",
    };

    public static int OptionInt(string name, int fallback = 0)
    {
        var options = _options;
        return options.TryGetValue(name, out int value)
               || OldOptionNames.TryGetValue(name, out var old) && options.TryGetValue(old, out value) ? value : fallback;
    }

    // Under _gate. Option values in slot data are numbers; read them without throwing on odd types.
    static void SetSlotData(JsonObject? data)
    {
        var options = new Dictionary<string, int>();
        foreach (var (name, node) in data ?? [])
        {
            if (node is not JsonValue v) continue;
            if (v.TryGetValue<int>(out var i)) options[name] = i;
            else if (v.TryGetValue<bool>(out var b)) options[name] = b ? 1 : 0;
            else if (v.TryGetValue<double>(out var d)) options[name] = (int)d;
        }
        _slotData = data;
        _options = options;
    }

    static IEnumerable<long> Ids(JsonNode? node) =>
        node is JsonArray a ? a.Where(n => n != null).Select(n => n!.GetValue<long>()) : [];

    static IEnumerable<NetworkItem> Items(JsonNode? node)
    {
        if (node is not JsonArray a) yield break;
        foreach (var n in a)
        {
            if (n is not JsonObject o) continue;
            yield return new NetworkItem(
                o["item"]!.GetValue<long>(),
                o["location"]!.GetValue<long>(),
                o["player"]!.GetValue<int>(),
                o["flags"]?.GetValue<int>() ?? 0);
        }
    }

    static void SetState(ConnectionState state, string status)
    {
        lock (_gate)
        {
            _state = state;
            _status = status;
        }
    }

    static string ClientUuid()
    {
        var view = ModSettings.View;
        var id = view.GetString("Archipelago.Uuid");
        if (id.Length == 0)
        {
            id = Guid.NewGuid().ToString("N");
            view.SetString("Archipelago.Uuid", id);
            ModSettings.Save();
        }
        return id;
    }
}
