#nullable enable
using System.Linq;
using System.Numerics;
using Sotn;

namespace SotnArchipelago;

// The Archipelago window: connection, buttons for the other windows, the seed and save at a glance, and (folded)
// details for bug reports and the log.
public sealed class ArchipelagoPanel : IPanel
{
    // ImGuiChildFlags.Border on the recomp before v1.1, Borders from v1.1 on. By number, so the mod compiles on both.
    const ImGuiChildFlags ChildBorder = (ImGuiChildFlags)1;

    const string ServerKey = "Archipelago.Server";
    const string SlotKey = "Archipelago.Slot";
    const string AutoConnectKey = "Archipelago.AutoConnect";

    // ImGui colours (0xAABBGGRR) for the status line.
    const uint Green = 0xFF5AD25A, Yellow = 0xFF40C8F0, Orange = 0xFF3CA0F0, Grey = 0xFF909090, Red = 0xFF5A5AE6;

    string _server;
    string _slot;
    string _password = "";
    bool _autoConnect;
    bool _autoScroll = true;

    public ArchipelagoPanel()
    {
        var view = ModSettings.View;
        _server = view.GetString(ServerKey, "archipelago.gg:38281");
        _slot = view.GetString(SlotKey, "");
        _autoConnect = view.GetBool(AutoConnectKey, true);
    }

    // When the game starts: connect to the last server and slot, if that's on (the password isn't kept, so a
    // room with one needs Connect by hand).
    public void ConnectOnStart()
    {
        if (!_autoConnect || ApClient.State != ConnectionState.Disconnected) return;
        if (_server.Trim().Length == 0 || _slot.Trim().Length == 0) return;
        Log.Info($"connecting to {_server} as {_slot} (automatic; turn it off in the Archipelago window)");
        ApClient.Connect(_server, _slot, _password);
    }

    // The other windows (ArchipelagoMod registers them), opened and closed from here.
    public (string Label, IPanel Panel)[] OtherWindows { get; set; } = [];

    const float LogLines = 9;

    public string Name => "Archipelago";
    public string TitleKey => "panel.archipelago";
    public bool IsOpen { get; set; }

    public void Draw()
    {
        if (LayoutKeeper.Holding) return; // the frame our docked layout is restored in
        ImGui.SetNextWindowSize(new Vector2(480, 420), ImGuiCond.FirstUseEver);
        bool open = IsOpen;
        if (!ImGui.Begin(Name, ref open))
        {
            IsOpen = open;
            ImGui.End();
            return;
        }
        LayoutKeeper.Report(Name);

        DrawStatusLine();
        DrawConnection();
        ImGui.Spacing();
        DrawWindowButtons();
        DrawAfterDeath();
        if (ApClient.HasSeed)
        {
            ImGui.Spacing();
            ImGui.SeparatorText("Seed");
            DrawSeed();
        }
        ImGui.Spacing();
        if (UiOptions.Section("Details", "connection.details", false)) DrawDetails();
        if (UiOptions.Section("Log", "connection.log", false)) DrawLog();

        IsOpen = open;
        ImGui.End();
    }

    // ---- connection ----

    static void DrawStatusLine()
    {
        var state = ApClient.State;
        uint colour = state switch
        {
            ConnectionState.Connected => Green,
            ConnectionState.Connecting => Orange,
            _ => ApClient.Offline ? Yellow : Grey,
        };
        var at = ImGui.GetCursorScreenPos();
        float size = ImGui.GetTextLineHeight();
        ImGui.GetWindowDrawList().AddCircleFilled(at + new Vector2(size / 2, size / 2), size / 3, colour);
        ImGui.Dummy(new Vector2(size, size));
        ImGui.SameLine();
        ImGui.TextWrapped(ApClient.Status);
    }

    void DrawConnection()
    {
        var state = ApClient.State;
        bool editable = state == ConnectionState.Disconnected;

        if (!editable) ImGui.BeginDisabled();
        ImGui.InputText("Server", ref _server, 128);
        ImGui.InputText("Slot name", ref _slot, 64);
        ImGui.InputText("Password", ref _password, 64, ImGuiInputTextFlags.Password);
        if (!editable) ImGui.EndDisabled();

        if (state == ConnectionState.Disconnected)
        {
            bool ready = _server.Trim().Length > 0 && _slot.Trim().Length > 0;
            if (!ready) ImGui.BeginDisabled();
            if (ImGui.Button("Connect"))
            {
                SaveFields();
                ApClient.Connect(_server, _slot, _password);
            }
            if (!ready) ImGui.EndDisabled();
        }
        else if (ImGui.Button("Disconnect"))
        {
            ApClient.Disconnect();
        }
        ImGui.SameLine();
        if (ImGui.Checkbox("Auto-connect", ref _autoConnect))
        {
            ModSettings.View.SetBool(AutoConnectKey, _autoConnect);
            ModSettings.Save();
        }
    }

    void SaveFields()
    {
        var view = ModSettings.View;
        view.SetString(ServerKey, _server.Trim());
        view.SetString(SlotKey, _slot.Trim());
        ModSettings.Save();
    }

    // ---- the other windows ----

    // A button per window, lit while it's open.
    void DrawWindowButtons()
    {
        for (int i = 0; i < OtherWindows.Length; i++)
        {
            var (label, panel) = OtherWindows[i];
            if (i > 0) ImGui.SameLine();
            bool open = panel.IsOpen;
            if (open) ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.ButtonActive));
            if (ImGui.Button(label)) panel.IsOpen = !open;
            if (open) ImGui.PopStyleColor();
        }

        // The same switch as in the Archipelago menu. On the next line if the window is too narrow for it.
        const string options = "Window options";
        ImGui.SameLine();
        if (ImGui.GetContentRegionAvail().X < ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(options).X)
            ImGui.NewLine();
        bool show = UiOptions.Show;
        if (ImGui.Checkbox(options, ref show)) UiOptions.Show = show;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Filters and sliders in the other windows");
    }

    // What happens after the death animation (Respawn).
    static void DrawAfterDeath()
    {
        int choice = (int)Respawn.Mode;
        ImGui.AlignTextToFramePadding();
        ImGui.Text("On death");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);   // the rest of the line, so the label is never cut off in a narrow window
        if (ImGui.Combo("##ondeath", ref choice, Respawn.Choices, Respawn.Choices.Length)) Respawn.Mode = (Respawn.After)choice;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Reload save: skips Game Over");
    }

    // ---- the seed ----

    void DrawSeed()
    {
        ImGui.Text($"{ApClient.SlotName}, seed {ApClient.SeedName}");
        ImGui.Text($"Checks: {ApClient.CheckedCount} / {ApClient.LocationCount}");
        if (!SeedPlan.Ready) ImGui.TextDisabled("Loading seed...");

        var m = RecompOne.Runtime.Runtime.Mem;
        if (m == null || !Game.Available) return;
        switch (SaveLink.Check(m))
        {
            case SaveLink.Status.ThisSeed:
                int received = ApClient.Received.Length, given = SaveLink.ReceivedCount(m), waiting = System.Math.Max(0, received - given) + ItemGiver.PendingDirect;
                ImGui.Text(waiting > 0 ? $"Items: {received} ({waiting} pending)" : $"Items: {received}");
                break;
            case SaveLink.Status.OtherSeed:
                ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(Red), "Save is from another seed");
                break;
            default:
                ImGui.TextDisabled("Save not linked yet");
                break;
        }
    }

    // ---- details, for bug reports ----

    public void DrawDetails()
    {
        if (ApClient.HasSeed)
        {
            ImGui.Text($"Slot {ApClient.Slot}, {ApClient.ScoutCount} locations");
            if (SeedPlan.Ready)
            {
                string source = SeedPlan.Source switch
                {
                    SeedBuild.Source.Rolls => "Seed loaded",
                    SeedBuild.Source.WholePatch => "Seed loaded (pre-0.6 world)",
                    _ => "Items only (unsupported world version)",
                };
                int unplaced = SeedPlan.UnsupportedCount;
                ImGui.Text(unplaced > 0 ? $"{source}, {unplaced} unplaced" : source);
            }
        }
        if (!Game.Available)
        {
            ImGui.TextDisabled("Game not running");
            return;
        }
        int stage = GameWatch.StageId;
        ImGui.Text($"Game state: {GameWatch.State}");
        ImGui.Text(stage < 0 ? "Stage: none" : $"Stage: {(Stage)stage} (0x{stage:X2}), area {Game.Area}, room {Game.Room}");
        ImGui.Checkbox("Log flag changes", ref GameWatch.Enabled);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("For bug reports. Noisy.");
    }

    // ---- log ----

    void DrawLog()
    {
        if (ImGui.SmallButton("Clear")) Log.Clear();
        ImGui.SameLine();
        if (ImGui.SmallButton("Copy")) ImGui.SetClipboardText(string.Join("\n", Log.Snapshot().Select(line => line.Text)));
        ImGui.SameLine();
        ImGui.Checkbox("Auto-scroll", ref _autoScroll);

        float height = ImGui.GetTextLineHeightWithSpacing() * LogLines + ImGui.GetStyle().WindowPadding.Y * 2;
        if (ImGui.BeginChild("##aplog", new Vector2(0, height), ChildBorder))
        {
            foreach (var line in Log.Snapshot())
            {
                if (line.Colour is { } colour) ImGui.PushStyleColor(ImGuiCol.Text, colour);
                ImGui.TextWrapped(line.Text);
                if (line.Colour != null) ImGui.PopStyleColor();
            }
            if (_autoScroll && ImGui.GetScrollY() >= ImGui.GetScrollMaxY())
                ImGui.SetScrollHereY(1.0f);
        }
        ImGui.EndChild();
    }
}
