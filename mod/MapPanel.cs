#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using RecompOne.Runtime.Memory;
using Sotn;

namespace SotnArchipelago;

// The seed's locations on the castle map, drawn like the pause-screen map: rooms you've explored filled in
// the seed's map colour (map_color), the rest dark, walls from the recomp's own map images (its Map overlay,
// loaded with its own loader). Each location is a dot: reachable in logic now, not yet, or checked; where you
// are blinks; hovering a dot names its locations. Positions come from the game's stage data (MapData.g.cs),
// reachability from the seed's own logic (MapLogic), explored rooms from the game's map data.
public sealed class MapPanel : IPanel
{
    public string Name => "Archipelago map";
    public string TitleKey => "panel.archipelago.map";
    public bool IsOpen { get; set; }

    // The recomp's map images are 320x255; a map cell is 5 pixels and the top 3 rows are cut off
    // (MapOverlayPanel). The reverse castle's cells sit 7 rows lower than its image.
    const float ImageWidth = 320, ImageHeight = 255, CellPixels = 5, TopCut = 15;
    const int ReverseRowShift = 7;

    // ImGui colours are 0xAABBGGRR.
    const uint InLogic = 0xFF46E05A, OutOfLogic = 0xFF4A4AE8, NoLogic = 0xFF40C8F0, Checked = 0xFF9A9A9A;
    const uint DotOutline = 0xFF101010, Background = 0xFF140A08, UnexploredWalls = 0x55FFFFFF;

    enum View { WhereIAm, Castle, Inverted }
    static readonly string[] ViewNames = ["Current castle", "Castle", "Inverted castle"];

    const string ViewKey = "Archipelago.Map.View", CheckedKey = "Archipelago.Map.ShowChecked", ItemsKey = "Archipelago.Map.ShowItems";
    const string UnexploredKey = "Archipelago.Map.WholeCastle", CountsKey = "Archipelago.Map.ShowCounts";
    View _view;
    bool _showChecked;
    bool _showItems;
    bool _showUnexplored;
    bool _showCounts;

    uint _castleTexture, _invertedTexture;
    bool _texturesTried;

    // A map cell with locations of this seed.
    sealed class Spot(bool inverted, int x, int y)
    {
        public readonly bool Inverted = inverted;
        public readonly int X = x, Y = y;
        public readonly List<long> Ids = [];
        public int Open;          // not checked yet
        public uint Colour;
        public string Count = ""; // of the open ones, when more than one
    }

    // Worked out again when something in the seed changes (ApClient.Revision).
    List<Spot> _spots = [];
    string _checkedText = "", _reachText = "";
    int _spotsFor = -1;

    public MapPanel()
    {
        var settings = ModSettings.View;
        _view = (View)Math.Clamp(settings.GetInt(ViewKey, 0), 0, 2);
        _showChecked = settings.GetBool(CheckedKey, true);
        _showItems = settings.GetBool(ItemsKey, false);
        _showUnexplored = settings.GetBool(UnexploredKey, true);
        _showCounts = settings.GetBool(CountsKey, false);
    }

    public void Draw()
    {
        if (LayoutKeeper.Holding) return; // the frame our docked layout is restored in
        ImGui.SetNextWindowSize(new Vector2(720, 660), ImGuiCond.FirstUseEver);
        bool open = IsOpen;
        if (!ImGui.Begin(Name, ref open))
        {
            IsOpen = open;
            ImGui.End();
            return;
        }
        LayoutKeeper.Report(Name);

        if (!ApClient.HasSeed)
            ImGui.TextDisabled("Not connected");
        else
        {
            RefreshSpots();
            var you = WhereYouAre();
            bool inverted = _view switch
            {
                View.Castle => false,
                View.Inverted => !CheckTracker.RichterIsGoal,
                _ => you?.Inverted ?? false,
            };
            if (UiOptions.Show) DrawControls();
            if (_showCounts) DrawSummary();
            DrawMap(inverted, you);
        }

        IsOpen = open;
        ImGui.End();
    }

    // ---- controls ----

    void DrawControls()
    {
        int view = (int)_view;
        ImGui.SetNextItemWidth(150);
        // With goal defeat_richter, the seed has nothing in the inverted castle to show.
        int views = CheckTracker.RichterIsGoal ? (int)View.Inverted : ViewNames.Length;
        if (view >= views) view = (int)View.Castle;
        bool changed = ImGui.Combo("##view", ref view, ViewNames, views);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Unexplored", ref _showUnexplored);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Rooms you haven't visited");
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Checked", ref _showChecked);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Locations already checked");
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Spoilers", ref _showItems);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Item names on hover");
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Progress", ref _showCounts);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Counts above the map");
        if (!changed) return;
        _view = (View)view;
        var settings = ModSettings.View;
        settings.SetInt(ViewKey, view);
        settings.SetBool(CheckedKey, _showChecked);
        settings.SetBool(ItemsKey, _showItems);
        settings.SetBool(UnexploredKey, _showUnexplored);
        settings.SetBool(CountsKey, _showCounts);
        ModSettings.Save();
    }

    void DrawSummary()
    {
        bool logic = MapLogic.Available;
        ImGui.Text(_checkedText);
        if (logic)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("|");
            ImGui.SameLine();
            ImGui.Text(_reachText);
        }

        // The colours explained, with the other window options.
        if (UiOptions.Show)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("(?)");
        }
        if (UiOptions.Show && ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            Legend(logic ? InLogic : NoLogic, logic ? "In reach" : "Not checked");
            if (logic) Legend(OutOfLogic, "Out of reach");
            Legend(Checked, "Checked");
            Legend(0xFFFFFFFF, "You", square: true);
            ImGui.EndTooltip();
        }
        if (MapLogic.OtherVersion) ImGui.TextDisabled("No logic: mod and apworld versions differ");
        else if (!logic) ImGui.TextDisabled("No logic for this seed");
    }

    static void Legend(uint colour, string label, bool square = false)
    {
        var draw = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos();
        float size = ImGui.GetTextLineHeight();
        var centre = at + new Vector2(size / 2, size / 2);
        if (square) draw.AddRectFilled(centre - new Vector2(size / 3, size / 3), centre + new Vector2(size / 3, size / 3), colour);
        else
        {
            draw.AddCircleFilled(centre, size / 3 + 1, DotOutline);
            draw.AddCircleFilled(centre, size / 3, colour);
        }
        ImGui.Dummy(new Vector2(size, size));
        ImGui.SameLine();
        ImGui.Text(label);
    }

    // ---- the map ----

    void DrawMap(bool inverted, (bool Inverted, int X, int Y)? you)
    {
        LoadTextures();
        var avail = ImGui.GetContentRegionAvail();
        float scale = MathF.Max(0.5f, MathF.Min(avail.X / ImageWidth, avail.Y / ImageHeight));
        var origin = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImageWidth * scale, ImageHeight * scale);
        var draw = ImGui.GetWindowDrawList();
        var (fill, walls) = MapColours();

        float cell = CellPixels * scale;
        int shift = inverted ? ReverseRowShift : 0;
        Vector2 Corner(int x, int y) => origin + new Vector2(x * cell, (y - shift) * cell - TopCut * scale);

        draw.AddRectFilled(origin, origin + size, Background);
        draw.PushClipRect(origin, origin + size, true);

        // Explored rooms filled, their walls bright; the rest of the castle's walls faint (Show unexplored rooms)
        // or not drawn, as on the pause map.
        RefreshExplored(inverted);
        foreach (var (x, y, cells) in _exploredRuns) draw.AddRectFilled(Corner(x, y), Corner(x, y) + new Vector2(cell * cells, cell), fill);
        uint texture = inverted ? _invertedTexture : _castleTexture;
        if (texture != 0)
        {
            if (_showUnexplored) draw.AddImage(Gui.Tex(texture), origin, origin + size, Vector2.Zero, Vector2.One, UnexploredWalls);
            foreach (var (x, y, cells) in _exploredRuns)
            {
                var uv0 = new Vector2(x * CellPixels / ImageWidth, ((y - shift) * CellPixels - TopCut) / ImageHeight);
                var uv1 = uv0 + new Vector2(cells * CellPixels / ImageWidth, CellPixels / ImageHeight);
                draw.AddImage(Gui.Tex(texture), Corner(x, y), Corner(x, y) + new Vector2(cell * cells, cell), uv0, uv1, walls);
            }
        }
        else draw.AddText(origin + new Vector2(8, 8), 0xFFFFFFFF, "(the recomp's castle map image couldn't be loaded)");

        // Where you are: a blinking square, as on the pause map.
        if (you is { } me && me.Inverted == inverted)
        {
            float pulse = 0.55f + 0.45f * MathF.Abs(MathF.Sin((float)ImGui.GetTime() * 4f));
            var corner = Corner(me.X, me.Y);
            var grow = new Vector2(MathF.Max(1f, cell * 0.15f), MathF.Max(1f, cell * 0.15f));
            draw.AddRectFilled(corner - grow - Vector2.One, corner + new Vector2(cell, cell) + grow + Vector2.One, 0xFF000000);
            draw.AddRectFilled(corner - grow, corner + new Vector2(cell, cell) + grow, ((uint)(pulse * 255) << 24) | 0x00FFFFFF);
        }

        // Locations.
        var mouse = ImGui.GetMousePos();
        bool mouseOnMap = ImGui.IsWindowHovered() && mouse.X >= origin.X && mouse.Y >= origin.Y
                          && mouse.X < origin.X + size.X && mouse.Y < origin.Y + size.Y;
        List<long>? hovered = null;
        float radius = MathF.Max(3f, cell * 0.42f);
        foreach (var spot in _spots)
        {
            if (spot.Inverted != inverted) continue;
            if (!_showUnexplored && !_explored[spot.Y * MapSize + spot.X]) continue; // revealed with its room
            if (spot.Open == 0 && !_showChecked) continue;
            var centre = Corner(spot.X, spot.Y) + new Vector2(cell / 2, cell / 2);
            draw.AddCircleFilled(centre, radius + 1.5f, DotOutline);
            draw.AddCircleFilled(centre, radius, spot.Colour);
            if (spot.Count.Length > 0 && radius >= 6)
                draw.AddText(centre - ImGui.CalcTextSize(spot.Count) / 2, DotOutline, spot.Count);
            if (mouseOnMap && Vector2.Distance(mouse, centre) <= radius + 2) hovered = spot.Ids;
        }

        draw.PopClipRect();
        ImGui.Dummy(size);
        if (hovered != null) DrawTooltip(hovered, MapLogic.Reachable, MapLogic.Available);
        DrawHintMenu(hovered);
    }

    // Right-click a location: ask the server what's there (!hint_location, costs hint points).
    List<long> _menuIds = [];

    void DrawHintMenu(List<long>? hovered)
    {
        if (hovered != null && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            _menuIds = hovered.Where(ApClient.IsMissing).ToList();
            if (_menuIds.Count > 0) ImGui.OpenPopup("##maphint");
        }
        if (!ImGui.BeginPopup("##maphint")) return;
        bool connected = ApClient.State == ConnectionState.Connected;
        foreach (long id in _menuIds)
        {
            string name = LocationData.Get(id)?.Name ?? $"Location {id}";
            if (ImGui.MenuItem($"Hint: {name}", "", false, connected)) ApClient.Say($"!hint_location {name}");
        }
        ImGui.EndPopup();
    }

    void DrawTooltip(List<long> ids, IReadOnlySet<long> reachable, bool logic)
    {
        ImGui.BeginTooltip();
        foreach (long id in ids)
        {
            bool open = ApClient.IsMissing(id);
            uint colour = !open ? Checked : !logic ? NoLogic : reachable.Contains(id) ? InLogic : OutOfLogic;
            string text = LocationData.Get(id)?.Name ?? $"Location {id}";
            if (_showItems && ApClient.TryGetScout(id, out var item))
                text += item.Player == ApClient.Slot
                    ? $": {ApClient.ItemName(item.Item, item.Player)}"
                    : $": {ApClient.PlayerName(item.Player)}'s {ApClient.ItemName(item.Item, item.Player)}";
            if (!open) text += " (checked)";
            ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(colour), text);
        }
        if (ids.Any(ApClient.IsMissing)) ImGui.TextDisabled("Right-click for a hint");
        ImGui.EndTooltip();
    }

    void RefreshSpots()
    {
        int revision = ApClient.Revision;
        if (_spotsFor == revision) return;
        _spotsFor = revision;
        var reachable = MapLogic.Reachable;
        bool logic = MapLogic.Available;

        var spots = new Dictionary<(bool Inverted, int X, int Y), Spot>();
        foreach (var (id, (x, y, stage)) in MapData.Cells)
        {
            bool open = ApClient.IsMissing(id);
            if (!open && !ApClient.IsChecked(id)) continue; // not in this seed
            var key = (Inverted: (stage & InvertedStageBit) != 0, X: (int)x, Y: (int)y);
            if (!spots.TryGetValue(key, out var spot)) spots[key] = spot = new(key.Inverted, key.X, key.Y) { Colour = Checked };
            spot.Ids.Add(id);
            if (!open) continue;
            spot.Open++;
            if (spot.Open > 1) spot.Count = spot.Open.ToString();
            if (!logic) spot.Colour = NoLogic;
            else if (reachable.Contains(id)) spot.Colour = InLogic;
            else if (spot.Colour != InLogic) spot.Colour = OutOfLogic;
        }
        _spots = [.. spots.Values];

        int left = 0, inLogic = 0, enemies = 0, enemiesInLogic = 0;
        foreach (var loc in LocationData.All)
        {
            if (!ApClient.IsMissing(loc.Id)) continue;
            bool reach = reachable.Contains(loc.Id);
            if (loc.Kind == Detect.Enemy) { enemies++; if (reach) enemiesInLogic++; }
            else { left++; if (reach) inLogic++; }
        }
        _checkedText = $"{ApClient.CheckedCount} / {ApClient.LocationCount} checked";
        _reachText = $"{inLogic} / {left} in reach" + (enemies > 0 ? $", enemies {enemiesInLogic} / {enemies}" : "");
    }

    // ---- the game's map data ----

    // Explored rooms: the pause map's own record, 2 bits per cell, 4 cells per byte, 16 bytes per row; the
    // inverted castle's from 0x400 (DRA func_800F2014 marks a cell). Its y is the room table's (no shift).
    const uint ExploredAddr = 0x8006BB74;
    const uint InvertedOffset = 0x400;
    const int MapSize = 64, ExploredEvery = 10; // frames between looks

    readonly bool[] _explored = new bool[MapSize * MapSize];
    readonly List<(int X, int Y, int Cells)> _exploredRuns = []; // neighbouring cells of a row in one
    int _exploredAge;
    bool _exploredInverted;

    void RefreshExplored(bool inverted)
    {
        if (_exploredAge > 0 && _exploredInverted == inverted)
        {
            _exploredAge = (_exploredAge + 1) % ExploredEvery;
            return;
        }
        _exploredAge = 1;
        _exploredInverted = inverted;
        Array.Clear(_explored);
        _exploredRuns.Clear();
        var m = RecompOne.Runtime.Runtime.Mem;
        if (m == null || !Game.Available) return;
        uint start = ExploredAddr + (inverted ? InvertedOffset : 0);
        for (int i = 0; i < MapSize * MapSize / 4; i++)
        {
            int bits = m.ReadU8(start + (uint)i);
            if (bits == 0) continue;
            for (int k = 0; k < 4; k++)
                if ((bits >> ((3 - k) * 2) & 3) != 0) _explored[i * 4 + k] = true;
        }
        for (int y = 0; y < MapSize; y++)
            for (int x = 0; x < MapSize; x++)
            {
                int from = x;
                while (x < MapSize && _explored[y * MapSize + x]) x++;
                if (x > from) _exploredRuns.Add((from, y, x - from));
            }
    }

    // The seed's map colours (map_color; Rom.py map_color writes these PlayStation colours): room fill and
    // walls. Walls tint the recomp's grey outlines, so vanilla's grey is white here.
    static readonly ushort[] FillColours = [0xFDCA, 0xB000, 0x0050, 0x80CA, 0x0900, 0xE318, 0xB008, 0xFF1F, 0x1000, 0x0000];
    const ushort VanillaWalls = 0xE318;

    static (uint Fill, uint Walls) MapColours()
    {
        int option = ApClient.OptionInt("map_color");
        ushort fill = option >= 0 && option < FillColours.Length ? FillColours[option] : FillColours[0];
        if (fill == 0) fill = 0x1084; // "invisible": still tell explored rooms apart here, just barely
        ushort walls = option switch { 5 => 0xFFFF, 7 => 0xFD0F, _ => VanillaWalls };
        return (Abgr(fill, 1f), walls == VanillaWalls ? 0xFFFFFFFF : Abgr(walls, 255f / 197f));
    }

    static uint Abgr(ushort psx, float boost)
    {
        uint Channel(int shift) => (uint)Math.Min(255f, ((psx >> shift) & 31) * 255f / 31f * boost);
        return 0xFF000000 | Channel(10) << 16 | Channel(5) << 8 | Channel(0);
    }

    // ---- where you are (as the recomp's MapOverlayPanel works it out) ----

    (bool Inverted, int X, int Y)? _lastPosition;

    // Where you are, or where you were last while the game is paused, in a menu or the pause map, or between
    // rooms (Position has no answer then); nothing once you leave the game.
    (bool Inverted, int X, int Y)? WhereYouAre()
    {
        var now = Position();
        if (now != null) _lastPosition = now;
        else
        {
            var m = RecompOne.Runtime.Runtime.Mem;
            if (m == null || !Game.Available || m.ReadU8(Game.GameStateAddr) != (byte)GameState.Play) _lastPosition = null;
        }
        return _lastPosition;
    }

    const int InvertedStageBit = 0x20;
    const uint StageAddr = 0x800974A0, RoomLeftAddr = 0x800730B0, RoomTopAddr = 0x800730B4;
    const uint CameraXAddr = 0x800973F0, CameraYAddr = 0x800973F4;
    const uint PlayerStepAddr = 0x80073404, PlayStateAddr = 0x80073060, MapModeAddr = 0x8003C9A4;
    const int PrologueStage = 0x1F, EntranceFirstVisit = 0x41, CutsceneStage = 0x38;

    // Unlike the recomp's map, not skipped while D_80097C98 is set: a warp room sets it (2) and the game only
    // clears it at the next room change, so after a warp the position would stay on the old room until you
    // left the new one. The room's position is right by then; the load itself is excluded by the engine step.
    static (bool Inverted, int X, int Y)? Position()
    {
        var m = RecompOne.Runtime.Runtime.Mem;
        if (m == null || !Game.Available) return null;
        int stage = m.ReadU8(StageAddr);
        int x = m.ReadU8(RoomLeftAddr) + m.ReadU16(CameraXAddr) / 256;
        int y = m.ReadU8(RoomTopAddr) + m.ReadU16(CameraYAddr) / 256;
        if (stage == PrologueStage || stage == CutsceneStage) return null;
        if (stage == EntranceFirstVisit && (y > 41 || x < 2)) return null; // the prologue's part of the entrance
        if (m.ReadU8(PlayerStepAddr) == 0x12 || m.ReadU8(PlayStateAddr) != 3 || m.ReadU8(MapModeAddr) != 1) return null;
        if (x < 0 || x >= 64 || y < 0 || y >= 64) return null;
        return ((stage & InvertedStageBit) != 0, x, y);
    }

    // ---- the recomp's castle map images ----

    void LoadTextures()
    {
        if (_texturesTried) return;
        _texturesTried = true;
        _castleTexture = LoadRecompMap("Castle1");
        _invertedTexture = LoadRecompMap("Castle2");
    }

    // Recompiled.MapOverlayPanel.LoadTexture(name): reads the image embedded in the game and uploads it.
    static uint LoadRecompMap(string name)
    {
        try
        {
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("Recompiled.MapOverlayPanel")).FirstOrDefault(t => t != null);
            var load = type?.GetMethod("LoadTexture", BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)]);
            if (load == null)
            {
                Log.Error("map: the recomp's map image loader wasn't found; drawing without the castle image");
                return 0;
            }
            return load.Invoke(null, [name]) is uint texture ? texture : 0;
        }
        catch (Exception ex)
        {
            Log.Error($"map: couldn't load the castle image {name}: {ex.Message}");
            return 0;
        }
    }
}
