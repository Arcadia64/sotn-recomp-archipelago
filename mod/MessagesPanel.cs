#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace SotnArchipelago;

// Archipelago's Text Client in the game: the server's messages (chat, items found and sent, hints, players
// joining...) with filters, the hints for this slot, and a line to chat or send commands (!hint, !release...).
public sealed class MessagesPanel : IPanel
{
    // ImGuiChildFlags.Border on the recomp before v1.1, Borders from v1.1 on. By number, so the mod compiles on both.
    const ImGuiChildFlags ChildBorder = (ImGuiChildFlags)1;

    public string Name => "Archipelago text client";
    public string TitleKey => "panel.archipelago.messages";
    public bool IsOpen { get; set; }

    const string FilterKey = "Archipelago.Messages.";
    static readonly (Messages.Kind Kind, string Label, string Tip, bool Default)[] Filters =
    [
        (Messages.Kind.Chat, "Chat", "Player messages", true),
        (Messages.Kind.MyItem, "My items", "Items you sent or received", true),
        (Messages.Kind.OtherItem, "Others' items", "Items between other players", false),
        (Messages.Kind.Hint, "Hints", "New hints", true),
        (Messages.Kind.Server, "Server", "Joins, goals, releases, DeathLink", true),
    ];

    readonly bool[] _show;
    string _input = "";
    bool _refocus;
    int _seenVersion = -1;
    string _hintsTab = "Hints###hints";
    (int Version, int Connection) _hintsTabFor = (-1, -1);
    bool _hintsOnlyMine = true, _hintsHideFound;

    public MessagesPanel()
    {
        var view = ModSettings.View;
        _show = Filters.Select(f => view.GetBool(FilterKey + f.Kind, f.Default)).ToArray();
        _hintsOnlyMine = view.GetBool(FilterKey + "HintsMine", true);
        _hintsHideFound = view.GetBool(FilterKey + "HintsHideFound", false);
    }

    public void Draw()
    {
        if (LayoutKeeper.Holding) return; // the frame our docked layout is restored in
        ImGui.SetNextWindowSize(new Vector2(640, 420), ImGuiCond.FirstUseEver);
        bool open = IsOpen;
        if (!ImGui.Begin(Name, ref open))
        {
            IsOpen = open;
            ImGui.End();
            return;
        }
        LayoutKeeper.Report(Name);

        if (ImGui.BeginTabBar("##tabs"))
        {
            if (ImGui.BeginTabItem("Messages"))
            {
                DrawMessages();
                ImGui.EndTabItem();
            }
            var hintsFor = (Messages.Version, ApClient.ConnectionId);
            if (hintsFor != _hintsTabFor)
            {
                _hintsTabFor = hintsFor;
                int hints = Messages.Hints.Count(h => !h.Found && Involves(h));
                _hintsTab = hints > 0 ? $"Hints ({hints})###hints" : "Hints###hints";
            }
            if (ImGui.BeginTabItem(_hintsTab))
            {
                DrawHints();
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }

        IsOpen = open;
        ImGui.End();
    }

    // ---- messages ----

    void DrawMessages()
    {
        if (UiOptions.Show)
        {
            bool changed = false;
            for (int i = 0; i < Filters.Length; i++)
            {
                if (i > 0) ImGui.SameLine();
                changed |= ImGui.Checkbox(Filters[i].Label, ref _show[i]);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(Filters[i].Tip);
            }
            if (changed) Save();
            ImGui.SameLine();
            if (ImGui.SmallButton("Clear")) Messages.Clear();
        }

        float inputHeight = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y;
        if (ImGui.BeginChild("##log", new Vector2(0, -inputHeight), ChildBorder))
        {
            bool atBottom = ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 2;
            DrawLines();
            // Stay at the bottom as messages come in, unless scrolled up to read.
            if (Messages.Version != _seenVersion)
            {
                _seenVersion = Messages.Version;
                if (atBottom) ImGui.SetScrollHereY(1f);
            }
        }
        ImGui.EndChild();
        DrawInput();
    }

    bool Shown(Messages.Kind kind)
    {
        if (kind == Messages.Kind.Command) return true; // answers to what you typed
        int i = Array.FindIndex(Filters, f => f.Kind == kind);
        return i < 0 || _show[i];
    }

    void DrawInput()
    {
        bool connected = ApClient.State == ConnectionState.Connected;
        if (!connected) ImGui.BeginDisabled();
        if (_refocus) { ImGui.SetKeyboardFocusHere(); _refocus = false; }
        float button = ImGui.CalcTextSize("Send").X + ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetStyle().ItemSpacing.X;
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - button);
        string hint = connected ? "Message or !command" : "Not connected";
        bool enter = ImGui.InputTextWithHint("##say", hint, ref _input, 512, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        bool send = ImGui.Button("Send");
        if (!connected) ImGui.EndDisabled();
        if ((enter || send) && connected && _input.Trim().Length > 0)
        {
            ApClient.Say(_input.Trim());
            _input = "";
            _refocus = true;
        }
    }

    // The messages as lines of coloured text, wrapped at word boundaries to the window's width. Worked out again
    // when a message comes in, or the width, font or filters change; only the lines in view are drawn.
    readonly record struct Run(float X, string Text, uint Colour);   // colour 0 = the normal text colour
    const uint TimeColour = 1;                                       // the disabled text colour
    readonly List<Run[]> _lines = [];
    (int Version, float Width, float Font, int Filters) _linesFor = (-1, 0, 0, 0);

    void DrawLines()
    {
        float width = ImGui.GetContentRegionAvail().X;
        int filters = 0;
        for (int i = 0; i < _show.Length; i++) if (_show[i]) filters |= 1 << i;
        var key = (Messages.Version, width, ImGui.GetFontSize(), filters);
        if (key != _linesFor)
        {
            _linesFor = key;
            _lines.Clear();
            foreach (var message in Messages.Snapshot())
                if (Shown(message.Kind)) Wrap(message, width);
        }
        if (_lines.Count == 0) return;

        float height = ImGui.GetTextLineHeightWithSpacing();
        var origin = ImGui.GetCursorScreenPos();
        float top = ImGui.GetWindowPos().Y;
        int first = Math.Max(0, (int)((top - origin.Y) / height));
        int last = Math.Min(_lines.Count - 1, (int)((top + ImGui.GetWindowHeight() - origin.Y) / height));
        uint normal = ImGui.GetColorU32(ImGuiCol.Text), time = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        var draw = ImGui.GetWindowDrawList();
        for (int i = first; i <= last; i++)
            foreach (var run in _lines[i])
                draw.AddText(origin + new Vector2(run.X, i * height),
                    run.Colour switch { 0 => normal, TimeColour => time, _ => run.Colour }, run.Text);
        ImGui.Dummy(new Vector2(width, _lines.Count * height - ImGui.GetStyle().ItemSpacing.Y));
    }

    void Wrap(Messages.Message message, float right)
    {
        string clock = message.Time.ToString("HH:mm");
        float start = ImGui.CalcTextSize(clock).X + ImGui.GetStyle().ItemSpacing.X;
        var line = new List<Run> { new(0, clock, TimeColour) };
        float x = start;
        bool started = false;
        foreach (var part in message.Parts)
        {
            var texts = part.Text.Split('\n');
            for (int l = 0; l < texts.Length; l++)
            {
                if (l > 0) NewLine();
                string run = "";
                float runAt = x;
                foreach (var word in Words(texts[l]))
                {
                    string text = word;
                    float w = ImGui.CalcTextSize(word).X;
                    if (started && x + w > right)
                    {
                        Flush();
                        NewLine();
                        runAt = x;
                        text = word.TrimStart();
                        if (text.Length == 0) continue;
                        w = ImGui.CalcTextSize(text).X;
                    }
                    run += text;
                    x += w;
                    started = true;
                }
                Flush();

                void Flush()
                {
                    if (run.Length > 0) line.Add(new(runAt, run, part.Colour));
                    run = "";
                }
            }
        }
        _lines.Add([.. line]);

        void NewLine()
        {
            _lines.Add([.. line]);
            line.Clear();
            x = start;
            started = false;
        }
    }

    // Words with their following spaces, so wrapping keeps the spacing.
    static IEnumerable<string> Words(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            int end = i;
            while (end < text.Length && text[end] != ' ') end++;
            while (end < text.Length && text[end] == ' ') end++;
            yield return text[i..end];
            i = end;
        }
    }

    // ---- hints ----

    static bool Involves(Messages.Hint h) => h.ReceivingPlayer == ApClient.Slot || h.FindingPlayer == ApClient.Slot;

    void DrawHints()
    {
        if (UiOptions.Show)
        {
            bool changed = ImGui.Checkbox("Mine only", ref _hintsOnlyMine);
            ImGui.SameLine();
            changed |= ImGui.Checkbox("Hide found", ref _hintsHideFound);
            if (changed) Save();
        }

        var hints = Messages.Hints.Where(h => (!_hintsOnlyMine || Involves(h)) && (!_hintsHideFound || !h.Found))
            .OrderBy(h => h.Found).ThenByDescending(h => h.Status).ToList();
        if (hints.Count == 0)
        {
            ImGui.TextDisabled(ApClient.HasSeed ? "No hints yet" : "Not connected");
            return;
        }

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.Resizable
                                      | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp;
        if (!ImGui.BeginTable("##hints", 6, flags)) return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Item");
        ImGui.TableSetupColumn("For");
        ImGui.TableSetupColumn("Location");
        ImGui.TableSetupColumn("World");
        ImGui.TableSetupColumn("Entrance");
        ImGui.TableSetupColumn("Status");
        ImGui.TableHeadersRow();
        foreach (var h in hints)
        {
            ImGui.TableNextRow();
            Cell(ApClient.ItemName(h.Item, h.ReceivingPlayer), Messages.ItemColour(h.ItemFlags));
            Cell(Messages.PlayerPart(h.ReceivingPlayer));
            Cell(ApClient.LocationName(h.Location, h.FindingPlayer), Messages.LocationColour);
            Cell(Messages.PlayerPart(h.FindingPlayer));
            Cell(h.Entrance.Length > 0 ? h.Entrance : "Vanilla", h.Entrance.Length > 0 ? Messages.EntranceColour : Messages.Grey);
            int status = h.Found ? Messages.StatusFound : h.Status;
            Cell(Messages.StatusName(status), Messages.StatusColour(status));
        }
        ImGui.EndTable();
    }

    static void Cell(Messages.Part part) => Cell(part.Text, part.Colour);

    static void Cell(string text, uint colour)
    {
        ImGui.TableNextColumn();
        if (colour == 0) ImGui.TextWrapped(text);
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Text, colour);
            ImGui.TextWrapped(text);
            ImGui.PopStyleColor();
        }
    }

    void Save()
    {
        var view = ModSettings.View;
        for (int i = 0; i < Filters.Length; i++) view.SetBool(FilterKey + Filters[i].Kind, _show[i]);
        view.SetBool(FilterKey + "HintsMine", _hintsOnlyMine);
        view.SetBool(FilterKey + "HintsHideFound", _hintsHideFound);
        ModSettings.Save();
    }
}
