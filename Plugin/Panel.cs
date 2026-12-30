using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace SilverDasher;

[Serializable]
public sealed class DisplaySettings : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public bool ShowHud = true;
    public bool Locked;
    public bool Pass;
    public bool ShowPoints = true;
    public bool ShowExcluded = true;
    public bool ShowAB;
    public int Opacity = 80;
    // With the mouse away from the window.
    public int LowOpacity = 10;
    public bool Folded;
    // The overlay's settings of the live list.
    public int RowHeight = 28;
    public List<string> HiddenColumns = [];
    public List<string> HiddenRanks = [];
    public List<string> FirstRanks = [];
    public bool HideIslandFates;
    public bool HideMenu = true;
    // The game's own look; false is the overlay's.
    public bool GameStyle = true;
}

internal sealed class Panel : IDisposable
{
    private readonly IDalamudPluginInterface plugin;
    private readonly DisplaySettings prefs;
    private readonly MapLayer map;
    private readonly HudView hud;
    private readonly IslandView islandView;
    private int share = -1;
    private long shared;
    // The color theme the game shows its own windows in.
    public int Theme;

    private readonly Ui ui;
    private readonly Skin skin;
    private readonly LiveView list;
    private readonly MapWindow mapWindow;
    private readonly IMapArt maps;
    private readonly IObjectTable? objects;

    public Panel(IDalamudPluginInterface plugin, IGameGui gui, IObjectTable? objects, ITextureProvider textures, IMapArt maps)
    {
        this.plugin = plugin;
        prefs = plugin.GetPluginConfig() as DisplaySettings ?? new();
        // From version 2 on the A/B points show, as on the overlay. Turning them off again is kept.
        if (prefs.Version < 2) { prefs.Version = 2; prefs.ShowAB = true; plugin.SavePluginConfig(prefs); }
        hud = new((ui, text, value, on) => session?.Send(ui == "privacy"
            ? new { ui, text, value, anonymous = on, visit } : (object)new { ui, text, value, on, visit }));
        map = new(gui, objects!, textures, hud);
        (this.objects, this.maps) = (objects, maps);
        ui = new(textures);
        skin = new(textures);
        list = new(ui, prefs);
        islandView = new(ui, prefs, (action, value) => Send(action, value: value), key => Send("pick", key));
        mapWindow = new(textures, maps);
    }
    public void Dispose() => maps.Dispose();
    private static Vector4 Warning => HudView.Rgb(Ui.Tint(0xffc257));
    private static readonly (string Id, string Name)[] Pages =
        [("live", "主页"), ("island", "岛屿"), ("scout", "排点"), ("history", "历史"), ("settings", "设置")];
    private string page = "live", code = "";
    private bool show, reset;
    private ClientSession? session;
    private int visit;
    private long nextContext;
    private string lastPage = "";
    private bool lastMap;
    private (int Visit, int Mob, int Line, string Action)? pending;
    private int ago;

    public void Open(string command)
    {
        show = command is not ("hide" or "off");
        if (show && prefs.Folded && command is "" or "show" or "live" or "history" or "scout" or "island" or "settings" or "account") prefs.Folded = false;
        switch (command)
        {
            case "hide": case "off": pending = null; return;
            case "lock": prefs.Locked = true; break;
            case "pass": prefs.Pass = prefs.Locked = true; break;
            case "reset": reset = true; (prefs.Opacity, prefs.LowOpacity) = (80, 10); goto case "unlock";
            case "unlock": prefs.Locked = prefs.Pass = false; break;
            case "account": page = "settings"; prefs.Pass = false; break;
            case "settings": page = command; prefs.Pass = false; break;
            case "live": case "history": case "scout": case "island": page = command; return;
            default:
                if (!command.StartsWith("opacity ")) return;
                prefs.Opacity = int.Parse(command[8..], CultureInfo.InvariantCulture);
                break;
        }
        plugin.SavePluginConfig(prefs);
    }

    // As on the overlay: the island page comes up on entering such a map, and goes again on leaving.
    private void Follow(uint territory)
    {
        if (territory == 0 || territory == lastTerritory) return;
        var (now, before) = (Catalog.IsIsland((int)territory), Catalog.IsIsland((int)lastTerritory));
        lastTerritory = territory;
        if (now && page != "island") { returnTo = page; page = "island"; pending = null; }
        else if (!now && before && page == "island") page = returnTo;
    }
    private uint lastTerritory;
    private string returnTo = "live";
    private uint lastShown;

    public void SendContext(ClientSession target)
    {
        var tab = !show ? "" : prefs.Folded ? "live" : page;
        if (lastPage == tab && lastMap == map.Open && lastShown == map.Shown && Environment.TickCount64 < nextContext) return;
        lastPage = tab;
        lastMap = map.Open;
        lastShown = map.Shown;
        nextContext = Environment.TickCount64 + 3000;
        target.Send(new { ui = "context", page = tab, map = map.Open, shown = map.Shown });
    }

    private void Send(string ui, string text = "", int value = 0, bool on = false, string[]? keys = null)
        => session?.Send(new { ui, text, value, on, keys, visit });

    public void Draw(ClientSession? target, int activeVisit, uint territory)
    {
        session = target;
        Skin.Now = prefs.GameStyle && skin.Use(Theme) ? skin : null;
        Follow(territory);
        var s = target?.View;
        var age = s == null ? 0 : Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - s.At);
        var current = s != null && activeVisit != 0 && s.Visit == activeVisit && age <= 6000;
        // Between two maps the window keeps showing the last state. Its buttons then belong to no visit and do nothing.
        visit = current ? activeVisit : 0;
        if (age > 30000) s = null;
        map.Draw(territory, current ? s : null, prefs, show && page == "scout");
        if (s != null && s.Share.Id != share)
        {
            if (share >= 0 && s.Share.Id > 0) { ImGui.SetClipboardText(s.Share.Text); shared = Environment.TickCount64 + 2500; }
            share = s.Share.Id;
        }
        if (!show) return;
        Ui.PushTheme();
        try
        {
            var rows = s == null ? [] : Order(s);
            if (prefs.Folded) Fold(s, rows.Length);
            else Shell(target, s, rows);
            mapWindow.Draw(s?.Live ?? [], corner + new Vector2(80, 40) * Ui.Unit);
        }
        finally { Ui.PopTheme(); }
    }
    private Vector2 corner;
    private Vector2? place;
    private Snapshot? ordered;
    private Entry[] rows = [];
    private string choices = "";
    private Entry[] Order(Snapshot s)
    {
        var now = string.Join(',', prefs.HiddenRanks) + "|" + string.Join(',', prefs.FirstRanks) + prefs.HideIslandFates;
        if (ReferenceEquals(ordered, s) && choices == now) return rows;
        (ordered, choices) = (s, now);
        return rows = LiveFeed.Order(s.Live, (int)s.Territory, prefs.HiddenRanks, prefs.FirstRanks, prefs.HideIslandFates);
    }

    // The site's bird: a click folds the window down to it and back, a drag moves the window.
    private bool Bird(Vector2 at, float size, Snapshot? s, int count)
    {
        var u = Ui.Unit;
        var draw = ImGui.GetWindowDrawList();
        ImGui.SetCursorScreenPos(at);
        ImGui.InvisibleButton("bird", new(size));
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left) && !prefs.Locked) ImGui.SetWindowPos(ImGui.GetWindowPos() + ImGui.GetIO().MouseDelta);
        var clicked = ImGui.IsItemDeactivated() && ImGui.GetIO().MouseDragMaxDistanceSqr[0] < 36;
        var center = at + new Vector2(size / 2);
        if (ImGui.IsItemHovered())
        {
            draw.AddCircleFilled(center, size / 2, Ui.Rgb(0x27272a, .8f));
            Ui.Tip(s == null ? "正在连接银山雀儿…" : $"{s.Status} · {s.World} · {s.Map}\n点击{(prefs.Folded ? "展开" : "收起")}，按住拖动");
        }
        ui.Icon(draw, "site", center, size * .82f, Ui.Rgb(0xffffff));
        var light = center + new Vector2(size * .36f);
        draw.AddCircleFilled(light, 4.5f * u, Ui.Rgb(0x09090b)); draw.AddCircleFilled(light, 3.2f * u, Ui.Rgb(s?.Status == "上报中" ? 0x22c55eu : 0xf59e0bu));
        if (count > 0)
        {
            var text = count > 99 ? "99+" : count.ToString();
            var width = Math.Max(16 * u, ImGui.CalcTextSize(text).X + 7 * u);
            var to = at + new Vector2(size + 6 * u, 13 * u);
            var from = to - new Vector2(width, 17 * u);
            draw.AddRectFilled(from, to, Ui.Rgb(0xdc2626), 9 * u);
            Ui.Text(draw, (from + to) / 2 - ImGui.CalcTextSize(text) / 2, text, Ui.Rgb(0xffffff));
        }
        return clicked;
    }
    private void Fold(Snapshot? s, int count)
    {
        var u = Ui.Unit;
        if (place is { } at) { ImGui.SetNextWindowPos(at); place = null; }
        ImGui.SetNextWindowSize(new Vector2(56) * u);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new Vector2(1));
        ImGui.Begin("###SilverDasherFold", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoFocusOnAppearing | (prefs.Pass ? ImGuiWindowFlags.NoInputs : 0));
        ImGui.PopStyleVar();
        var from = ImGui.GetWindowPos() + new Vector2(6) * u;
        var middle = from + new Vector2(20) * u;
        ImGui.GetWindowDrawList().AddCircleFilled(middle, 20 * u, Ui.Rgb(0, .75f)); ImGui.GetWindowDrawList().AddCircle(middle, 20 * u, Ui.Rgb(Skin.Now == null ? 0x71717au : 0xb8985au, .8f));
        corner = ImGui.GetWindowPos();
        if (Bird(from, 40 * u, s, count)) { prefs.Folded = false; place = ImGui.GetWindowPos() - new Vector2(6, 2) * u; plugin.SavePluginConfig(prefs); }
        ImGui.End();
    }

    private void Shell(ClientSession? target, Snapshot? s, Entry[] rows)
    {
        var u = Ui.Unit;
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        if (prefs.Locked || prefs.Pass) flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize;
        if (prefs.Pass) flags |= ImGuiWindowFlags.NoInputs;
        if (reset) place = ImGui.GetMainViewport().Pos + new Vector2(90, 100);
        if (place is { } spot) { ImGui.SetNextWindowPos(spot); place = null; }
        ImGui.SetNextWindowSize(new Vector2(760, 380) * u, reset ? ImGuiCond.Always : ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(320, 230) * u, new Vector2(float.MaxValue));
        reset = false;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 28 * u); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        var visible = ImGui.Begin("银山雀儿###SilverDasherShell", flags | ImGuiWindowFlags.NoBackground);
        ImGui.PopStyleVar(2);
        try
        {
            if (!visible) return;
            Vector2 min = ImGui.GetWindowPos(), size = ImGui.GetWindowSize();
            corner = min;
            Fade(min, size);
            // With the menu gone the dark ground ends where the page begins. The page itself never moves.
            if (Skin.Now is { } game)
            {
                // The menu stands beside the window, as the buttons do at some of the game's own.
                var from = min + new Vector2(58 * u, 0);
                game.Window(ImGui.GetWindowDrawList(), from, min + size, ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows), ground);
                if (game.Header(ImGui.GetWindowDrawList(), from, size.X - 58 * u, "银山雀儿", Pages.First(p => p.Id == page).Name + (s == null ? "" : $" · {s.World} · {s.Map}"), Ui.Surface, "隐藏窗口，输入 /sdash 重新打开")) Open("hide");
            }
            else ImGui.GetWindowDrawList().AddRectFilled(min + new Vector2(64 * u * (1 - menu), 0), min + size, HudView.U32(0, ground), 28 * u);
            if (menu > .01f)
            {
                ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * menu);
                Menu(min - new Vector2(10 * u * (1 - menu), 0), size, s, rows.Length);
                ImGui.PopStyleVar();
            }
            var (inset, ends) = Skin.Now == null ? (new Vector2(72, 8), new Vector2(8, 8)) : (new Vector2(74, 43), new Vector2(16, 17));
            ImGui.SetCursorScreenPos(min + inset * u);
            var bar = page is "scout" or "island" && LiveView.Fresh(s?.Notice, Json.Now) ? 34 * u : 0;
            var inner = size - (inset + ends) * u;
            // Grey text would vanish on the game: it turns white with the ground gone.
            ImGui.PushStyleColor(ImGuiCol.TextDisabled, Vector4.Lerp(HudView.Rgb(Skin.Now == null ? 0xa1a1aau : Ui.Tint(0xb0aca0)), HudView.Rgb(0xf4f4f5), Ui.Shadow));
            ImGui.PushStyleColor(ImGuiCol.Text, HudView.Rgb(Skin.Now == null ? 0xf4f4f5u : Ui.Tint(0xf2efe6)));
            if (ImGui.BeginChild("page", inner - new Vector2(0, bar), false, page == "live" ? ImGuiWindowFlags.HorizontalScrollbar : 0)) Page(target, s, rows);
            ImGui.EndChild();
            ImGui.PopStyleColor(2);
            if (bar > 0) { ImGui.SetCursorScreenPos(min + new Vector2(inset.X * u, size.Y - (28 + ends.Y) * u)); LiveView.Notice(s!.Notice!, inner.X); }
            Toast(s, min, size);
        }
        finally { (Ui.Surface, Ui.Shadow, Ui.Paper) = (1, 0, 0); ImGui.End(); }
    }
    private float menu = 1, idle, away, near = 1, far, ground;
    private bool trying;
    // The menu stays while the window is in use, that is clicked into and with the mouse not long gone,
    // or while the mouse is over its place. Then it waits a moment and fades.
    private void Fade(Vector2 min, Vector2 size)
    {
        var time = ImGui.GetIO().DeltaTime;
        var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem | ImGuiHoveredFlags.AllowWhenBlockedByPopup);
        away = hovered ? 0 : away + time;
        var used = !prefs.HideMenu || hovered && ImGui.IsMouseHoveringRect(min, min + new Vector2(68 * Ui.Unit, size.Y), false) ||
            ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && away < 2;
        idle = used ? 0 : idle + time;
        menu = Math.Clamp(menu + (used ? time / .15f : idle > 1 ? -time / .8f : 0), 0, 1);

        // The game's windows don't fade: one that is not in use only loses its border (Skin.Window).
        if (Skin.Now is { } game)
        {
            ground = Math.Clamp(prefs.Opacity / 100f, .1f, 1);
            (near, far, trying) = (1, 0, false);
            (Ui.Surface, Ui.Shadow, Ui.Paper) = (1, 0, game.Light ? 1 : 0);
            return;
        }
        // The ground is full with the mouse at the window, a little outside counts, and nearly gone without.
        // While the lowest opacity is being chosen it shows that one.
        var margin = new Vector2(24 * Ui.Unit);
        var close = hovered || ImGui.IsMouseHoveringRect(min - margin, min + size + margin, false) ||
            ImGui.IsAnyItemActive() && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        far = close ? 0 : far + time;
        near = trying ? 0 : Math.Clamp(near + (close ? time / .15f : far > 1 ? -time / .8f : 0), 0, 1);
        trying = false;
        float full = Math.Clamp(prefs.Opacity / 100f, .1f, 1), low = Math.Clamp(prefs.LowOpacity / 100f, 0, full);
        ground = low + (full - low) * near;
        Ui.Surface = ground / full;
        Ui.Shadow = Math.Clamp((.6f - ground) / .5f, 0, 1);
    }
    private string shownNote = "";
    private long noteUntil;
    // What the plugin has to say, for a few seconds.
    private void Toast(Snapshot? s, Vector2 min, Vector2 size)
    {
        var note = s?.Note ?? "";
        if (note != shownNote) { shownNote = note; noteUntil = Environment.TickCount64 + 5000; }
        if (note.Length == 0 || Environment.TickCount64 > noteUntil) return;
        var u = Ui.Unit;
        var text = ImGui.CalcTextSize(note);
        var half = text / 2 + new Vector2(12, 5) * u;
        var center = new Vector2(min.X + size.X / 2 + 32 * u, min.Y + size.Y - 34 * u);
        var draw = ImGui.GetForegroundDrawList();
        draw.AddRectFilled(center - half, center + half, Ui.Rgb(0x18181b), 4 * u); draw.AddRect(center - half, center + half, Ui.Rgb(0x71717a), 4 * u);
        Ui.Text(draw, center - text / 2, note, Ui.Rgb(0xf4f4f5));
    }

    private void Menu(Vector2 min, Vector2 size, Snapshot? s, int count)
    {
        var u = Ui.Unit;
        var draw = ImGui.GetWindowDrawList();
        if (Bird(min + new Vector2(16, 10) * u, 32 * u, s, count)) { prefs.Folded = true; place = min + new Vector2(6, 2) * u; plugin.SavePluginConfig(prefs); }
        var island = s?.Exploration != null;
        var pages = Pages.Where(p => p.Id != "island" || island || page == "island").ToArray();
        var space = size.Y - 62 * u;
        var height = Math.Min(space - 10 * u, 256 * u);
        var from = min + new Vector2(5 * u, 52 * u + Math.Clamp((size.Y - height) / 2 - 52 * u, 0, space - height));
        var wide = 54 * u;
        var hover = ImGui.IsMouseHoveringRect(from, from + new Vector2(wide, height));
        if (Skin.Now is { } game)
        {
            var side = Math.Min(42 * u, space / pages.Length - 4 * u);
            for (var i = 0; i < pages.Length; i++)
            {
                var middle = min + new Vector2(30 * u, 52 * u + side / 2 + i * (side + 4 * u));
                ImGui.SetCursorScreenPos(middle - new Vector2(side / 2));
                if (ImGui.InvisibleButton(pages[i].Id, new(side))) { page = pages[i].Id; pending = null; }
                var on = ImGui.IsItemHovered();
                game.Square(draw, middle, side, page == pages[i].Id, on);
                ui.Icon(draw, IconOf(pages[i].Id), middle + new Vector2(1, 1.5f) * u, side * .5f, Ui.Rgb(0, .55f));
                ui.Icon(draw, IconOf(pages[i].Id), middle, side * .5f, Ui.Rgb(page == pages[i].Id ? Skin.Gold : on ? 0xffffffu : Skin.Ink));
                if (on) Ui.Tip(pages[i].Name);
            }
            return;
        }
        draw.AddRectFilled(from, from + new Vector2(wide, height), Ui.Ground(0x18181b, .8f), wide / 2);
        draw.AddRect(from - new Vector2(3 * u), from + new Vector2(wide + 3 * u, height + 3 * u), Ui.Rgb(hover ? 0xffffffu : 0x3f3f46u), wide / 2 + 3 * u, ImDrawFlags.None, u);
        var each = height / pages.Length;
        for (var i = 0; i < pages.Length; i++)
        {
            var (id, name) = pages[i];
            Vector2 a = from + new Vector2(0, i * each), b = a + new Vector2(wide, each);
            ImGui.SetCursorScreenPos(a);
            if (ImGui.InvisibleButton(id, b - a)) { page = id; pending = null; }
            var over = ImGui.IsItemHovered();
            var ends = (i == 0 ? ImDrawFlags.RoundCornersTop : 0) | (i == pages.Length - 1 ? ImDrawFlags.RoundCornersBottom : 0);
            if (ends == 0) ends = ImDrawFlags.RoundCornersNone;
            var round = Math.Min(wide / 2, each);
            if (page == id)
            {
                for (var glow = 5; glow > 0; glow--) draw.AddRectFilled(a + new Vector2(-glow, 2 - glow * .4f) * u, b + new Vector2(glow, 2 + glow) * u, Ui.Rgb(0x16a34a, .07f), round, ends);
                draw.AddRectFilled(a, b, Ui.Rgb(0x16a34a), round, ends);
            }
            else if (over) draw.AddRectFilled(a, b, Ui.Rgb(0x27272a), round, ends);
            ui.Icon(draw, IconOf(id),
                (a + b) / 2, 23 * u, Ui.Rgb(page == id || over ? 0xffffffu : 0xa1a1aau));
            if (over) Ui.Tip(name);
        }
    }

    private static string IconOf(string page) => "bi-" + page switch { "live" => "house-fill", "island" => "compass-fill", "scout" => "crosshair", "history" => "clock-history", _ => "gear-fill" };

    private void Page(ClientSession? target, Snapshot? s, Entry[] rows)
    {
        if (page == "settings") Settings(s, target?.Menu);
        else if (page == "scout") Scout(s);
        else if (s == null) Middle(target?.Ready == true ? "等待当前角色和地图数据…" : "正在连接银山雀儿…");
        else if (page == "island") Island(s);
        else if (page == "history") History(s);
        else Home(s, rows);
    }
    private static void Middle(string text)
    {
        var room = ImGui.GetContentRegionAvail();
        ImGui.SetCursorPos(ImGui.GetCursorPos() + (room - ImGui.CalcTextSize(text)) / 2);
        Ui.Text(ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos(), text, Ui.Rgb(Skin.Now == null ? 0x71717au : Ui.Tint(0xa8a59a)));
        ImGui.Dummy(ImGui.CalcTextSize(text));
    }

    private void Home(Snapshot s, Entry[] rows)
    {
        if (rows.Length == 0)
        {
            if (s.Options is { Enabled: true, Overlay: true }) { Middle("暂无相关情报..."); return; }
            Middle(s.Options.Enabled ? "悬浮窗播报已关闭，可以在设置里打开" : "订阅没有启用，可以在设置里打开");
            var label = "打开";
            ImGui.SetCursorPosX((ImGui.GetWindowWidth() - ImGui.CalcTextSize(label).X) / 2 - 7 * Ui.Unit);
            if (Ui.Press(label)) { Send("option", "enabled", on: true); Send("option", "overlay", on: true); }
            return;
        }
        var (open, dismiss) = list.Draw(rows, false, target, Json.Now);
        if (dismiss != "") Send("dismiss", dismiss);
        if (open != null) { preferred = open.Id; mapWindow.Open(open); }
        Direction(rows, s, ImGui.GetWindowPos() + ImGui.GetWindowSize() - new Vector2(56) * Ui.Unit);
    }
    private void History(Snapshot s)
    {
        Ui.Say(HudView.Rgb(Ui.Tint(0xd4d4d8)), "历史");
        if (s.History.Length == 0) { ImGui.Separator(); Middle("暂无历史记录。"); return; }
        ImGui.SameLine(ImGui.GetWindowWidth() - 56 * Ui.Unit);
        if (Ui.Press("清空", true)) Send("clear");
        ImGui.Separator();
        if (ImGui.BeginChild("past", Vector2.Zero, false, ImGuiWindowFlags.HorizontalScrollbar)) list.Draw(s.History, true, "", Json.Now);
        ImGui.EndChild();
    }

    // Toward the clicked event, else the nearest one, on the player's own map.
    private string preferred = "", target = "";
    private void Direction(Entry[] rows, Snapshot s, Vector2 center)
    {
        target = "";
        var me = objects?.LocalPlayer;
        if (me == null || Navigation.Position((int)s.Territory, me.Position.X, me.Position.Z) is not { } at) return;
        var here = rows.Where(e => !e.Finished && e.Map == s.Territory && e.World == s.WorldId && e.X != null && e.Y != null)
            .OrderBy(e => e.Id == preferred ? 0 : 1).ThenBy(e => Vector2.DistanceSquared(new(e.X!.Value, e.Y!.Value), new(at.X, at.Y))).FirstOrDefault();
        if (here == null) return;
        target = here.Id;
        Ui.Arrow(ImGui.GetWindowDrawList(), center, 96 * Ui.Unit, Navigation.Arrow(at.X, at.Y, here.X!.Value, here.Y!.Value, me.Rotation), Ui.Rgb(0xef4444, .5f));
    }

    private static bool Tab(string label, bool selected) => Ui.Press(label, true, selected);

    private void Toggle(string label, ref bool value)
    {
        if (Ui.Check(label, ref value)) plugin.SavePluginConfig(prefs);
    }

    private void Scout(Snapshot? s)
    {
        Toggle("地图标记", ref prefs.ShowPoints);
        ImGui.SameLine(); Toggle("右上角计数", ref prefs.ShowHud);
        ImGui.SameLine(); Toggle("已排除", ref prefs.ShowExcluded);
        ImGui.SameLine(); Toggle("A/B、SS 点", ref prefs.ShowAB);
        ImGui.SameLine();
        var wait = session?.TimerWait ?? 0;
        if (wait > 0 && s?.Exploration == null) Ui.Dim($"{wait} 秒后可刷新");
        else if (Ui.Press("刷新", true)) Send("refresh");
        Ui.Dim(map.Info);
        if (s == null) { Ui.Say(Warning, "排点未更新"); return; }
        if (s.Error.Length != 0) Ui.Say(Warning, s.Error);
        if (s.Exploration != null) { if (Ui.Press("查看岛屿")) page = "island"; return; }
        var now = Json.Now;
        var online = SpawnAtlas.Online(s.Territory, s.Territory, s, now);
        var first = true;
        foreach (var (text, color, _) in HudView.Title(s, online, now))
        {
            if (!first)
            {
                ImGui.SameLine(0, 12);
                if (ImGui.GetContentRegionAvail().X < ImGui.CalcTextSize(text).X) ImGui.NewLine();
            }
            first = false;
            Ui.Say(HudView.Rgb(Ui.Tint(color)), text);
            if (ImGui.IsItemHovered() && text.EndsWith("施工中")) Ui.Tip(string.Join("\n", s.Extras.Workers));
            if (ImGui.IsItemHovered() && s.Extras.Queue >= 0 && (text.StartsWith("排队") || text.StartsWith("跨服"))) Ui.Tip(s.Extras.QueueText);
        }
        if (s.Board is not { } b) return;
        hud.Lines(s);
        if (b.Since > 0 && b.Until > 0) Ui.Dim($"刷新窗口  {SilverDasher.Scout.When(b.Since, now)} – {SilverDasher.Scout.When(b.Until, now)}");
        if (online != null)
        {
            Report(s, b);
            ImGui.SameLine();
            if (Ui.Press(Environment.TickCount64 < shared ? "已复制###share" : "分享###share", true)) Send("share");
            if (ImGui.IsItemHovered()) Ui.Tip("复制：名字-冷却状态-排点进度-触发怪击杀数");
        }
        if (s.Hud != null)
        {
            ImGui.Separator();
            if (ImGui.BeginChild("hud", new Vector2(Math.Min(ImGui.GetContentRegionAvail().X, 22 * ImGui.GetFontSize()), 0))) hud.Draw(s);
            ImGui.EndChild();
        }
    }

    // 击杀 / 施工 / 失败, for a bound account that may report.
    private void Report(Snapshot s, Board b)
    {
        if (s.Account.Length == 0) { Ui.Dim("绑定网站账号后可上报"); return; }
        if (s.Extras.Reporting is not { Allowed: true } r) { Ui.Dim("当前账号不能上报"); return; }
        void Ask(string action) { pending = (visit, b.Mob, b.Instance, action); ago = 0; }
        if (Ui.Press("击杀", true)) Ask("kill");
        ImGui.SameLine();
        if (Ui.Press((r.Mine ? "停止施工" : "施工") + "###working", true))
        {
            if (r.Mine || r.PrivacyChosen) Commit("working", b, null); else Ask("working");
        }
        if (ImGui.IsItemHovered()) Ui.Tip(r.Working.Length > 0 ? "正在施工：" + string.Join("、", r.Working) : "标记自己正在施工（30 分钟没有上报会自动取消）");
        if (r.Attempts)
        {
            ImGui.SameLine();
            if (Ui.Press("失败", true)) Ask("failure");
            if (ImGui.IsItemHovered()) Ui.Tip(r.Failures.Length > 0 ? "本轮失败上报：" + r.Failures : "记录一次尝试触发失败");
        }
        if (pending is not { } p || p.Visit != visit || p.Mob != b.Mob || p.Line != b.Instance) return;
        ImGui.Separator();
        Ui.Say(p.Action switch { "kill" => b.Name + " 什么时候击杀的？", "working" => "标记自己正在施工", _ => "记录一次触发失败" });
        if (p.Action == "kill")
        {
            foreach (var n in new[] { 0, 5, 15, 30 }) { ImGui.SameLine(); if (Tab(n == 0 ? "刚刚" : n + " 分钟前", ago == n)) ago = n; }
            ImGui.SetNextItemWidth(8 * ImGui.GetFontSize());
            if (ImGui.InputInt("分钟前（最多 360）", ref ago)) ago = Math.Clamp(ago, 0, 360);
        }
        if (r.PrivacyChosen) { if (Ui.Press("确认提交")) Commit(p.Action, b, null); }
        else
        {
            Ui.Dim("其他人看到："); ImGui.SameLine();
            if (Ui.Press("实名提交")) Commit(p.Action, b, false);
            ImGui.SameLine(); if (Ui.Press("匿名提交")) Commit(p.Action, b, true);
        }
        ImGui.SameLine(); if (Ui.Press("取消")) pending = null;
        ImGui.Separator();
        ImGui.NewLine();
    }
    private void Commit(string action, Board b, bool? anonymous)
    {
        session?.Send(new { ui = action, text = b.Mob.ToString(), value = b.Instance, minutes = ago, anonymous, visit });
        pending = null;
    }

    private void Island(Snapshot s)
    {
        if (s.Exploration is { } e) islandView.Draw(e, s.Extras, s.Error, Environment.TickCount64 < shared);
        else Middle("进入优雷卡、博兹雅或新月岛后自动识别");
    }

    // As in the game's own settings: a title, and under it the boxes in two columns, read downwards.
    private static bool Columns(string id) =>
        ImGui.BeginTable(id, 2, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoPadOuterX, new Vector2(Math.Min(ImGui.GetContentRegionAvail().X, 420 * Ui.Unit), 0));
    private void Choices(string title, (string Id, string Name)[] all, List<string> ids, bool has)
    {
        Ui.Dim(title);
        if (!Columns(title)) return;
        ImGui.TableNextColumn(); Boxes(title, all[..((all.Length + 1) / 2)], ids, has);
        ImGui.TableNextColumn(); Boxes(title, all[((all.Length + 1) / 2)..], ids, has);
        ImGui.EndTable();
    }
    // Check boxes over a list of ids; `has` = ticked when the list has it.
    private void Boxes(string title, (string Id, string Name)[] all, List<string> ids, bool has)
    {
        ImGui.Indent(14 * Ui.Unit);
        foreach (var (id, name) in all)
        {
            var on = ids.Contains(id) == has;
            if (!Ui.Check(name + "##" + title, ref on)) continue;
            if (on == has) ids.Add(id); else ids.Remove(id);
            plugin.SavePluginConfig(prefs);
        }
        ImGui.Unindent(14 * Ui.Unit);
    }

    private void Option(string label, string key, bool value)
    {
        if (Ui.Check(label, ref value)) Send("option", key, on: value);
    }
    private static void Heading(string text, bool first = false)
    {
        if (!first) ImGui.Dummy(new Vector2(1, 6 * Ui.Unit));
        Ui.Say(Ui.Accent, text);
        ImGui.Separator();
    }
    private void Settings(Snapshot? s, Menu? menu)
    {
        Heading("账号绑定", true);
        if (s == null) Ui.Dim("读到角色后可以绑定账号和选择订阅");
        else
        {
            Account(s);
            Heading("订阅");
            var o = s.Options;
            Option("启用订阅", "enabled", o.Enabled);
            Ui.Dim("播报方式");
            ImGui.Indent(14 * Ui.Unit);
            Option("悬浮窗", "overlay", o.Overlay);
            ImGui.Unindent(14 * Ui.Unit);
            Option("银山雀儿数据共享计划", "catalog", o.Catalog);
            ImGui.SameLine(); Ui.Dim("(?)");
            if (ImGui.IsItemHovered()) Ui.Tip("贡献附近怪物的位置、等级和血量，用于补全怪物图鉴。");
            Heading("订阅内容");
            Subscriptions(o, menu);
        }
        Heading("窗口");
        Ui.Dim("界面风格");
        ImGui.Indent(14 * Ui.Unit);
        foreach (var (name, game, about) in new[] { ("游戏界面", true, "用游戏自带的窗口和按钮贴图"), ("悬浮窗", false, "和 ACT 悬浮窗一样的外观") })
        {
            // An id of its own: "悬浮窗" is also a check box on this page.
            if (Ui.Radio(name + "###style" + game, prefs.GameStyle == game) && prefs.GameStyle != game) { prefs.GameStyle = game; plugin.SavePluginConfig(prefs); }
            if (ImGui.IsItemHovered()) Ui.Tip(about);
        }
        ImGui.Unindent(14 * Ui.Unit);
        Toggle("锁定位置", ref prefs.Locked);
        Toggle("不用时隐藏左侧菜单栏", ref prefs.HideMenu);
        if (ImGui.IsItemHovered()) Ui.Tip("鼠标离开窗口或点了别处之后淡出，移到窗口左侧就会出现");
        Ui.Slide("背景不透明度", ref prefs.Opacity, 10, 100, "%");
        if (ImGui.IsItemDeactivatedAfterEdit()) plugin.SavePluginConfig(prefs);
        if (!prefs.GameStyle)
        {
            Ui.Slide("最低不透明度", ref prefs.LowOpacity, 0, 100, "%", ImGuiSliderFlags.AlwaysClamp);
            trying = ImGui.IsItemActive();
            if (ImGui.IsItemHovered() && !trying) Ui.Tip("鼠标离开窗口后背景淡到这个程度。和背景不透明度一样就是不淡出");
            if (ImGui.IsItemDeactivatedAfterEdit()) plugin.SavePluginConfig(prefs);
        }
        if (Ui.Press("鼠标穿透", true)) Open("pass");
        if (ImGui.IsItemHovered()) Ui.Tip("输入 /sdash unlock 恢复操作");
        ImGui.SameLine(); if (Ui.Press("复位", true)) Open("reset");
        ImGui.SameLine(); if (Ui.Press("隐藏窗口", true)) Open("hide");
        if (ImGui.IsItemHovered()) Ui.Tip("输入 /sdash 重新打开");
        Heading("主页");
        Ui.Slide("行高", ref prefs.RowHeight, 24, 44);
        if (ImGui.IsItemDeactivatedAfterEdit()) plugin.SavePluginConfig(prefs);
        Choices("显示的列", LiveView.Columns, prefs.HiddenColumns, false);
        (string, string)[] ranks = [("SS", "SS"), ("S", "S"), ("A", "A"), ("B", "B"), ("FATE", "FATE"), ("CE", "CE")];
        // Side by side: a rank is on the same line in both.
        if (Columns("ranks"))
        {
            // Aligned as the boxes are: else the second title stands lower than the first.
            ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); Ui.Dim("主页显示"); Boxes("主页显示", ranks, prefs.HiddenRanks, false);
            ImGui.TableNextColumn(); ImGui.AlignTextToFramePadding(); Ui.Dim("优先排前"); Boxes("优先排前", ranks, prefs.FirstRanks, true);
            ImGui.EndTable();
        }
        Toggle("主页隐藏优雷卡、博兹雅和新月岛的 FATE", ref prefs.HideIslandFates);
    }
    private void Account(Snapshot s)
    {
        if (s.Account.Length == 0)
        {
            ImGui.SetNextItemWidth(11 * ImGui.GetFontSize());
            if (Skin.Now is { } game)
            {
                var at = ImGui.GetCursorScreenPos();
                game.Field(ImGui.GetWindowDrawList(), at, at + new Vector2(11 * ImGui.GetFontSize(), ImGui.GetFrameHeight()));
            }
            ImGui.InputTextWithHint("##code", "网站绑定码", ref code, 48, ImGuiInputTextFlags.Password);
            ImGui.SameLine();
            if (Ui.Press("绑定账号", true) && visit != 0 && !s.Busy && code.Trim().Length > 0) { Send("bind", code); code = ""; }
            if (Ui.Press("打开个人页面", true)) Dalamud.Utility.Util.OpenLink(AccountPage);
            if (ImGui.IsItemHovered()) Ui.Tip("用浏览器打开 " + AccountPage);
            ImGui.PushTextWrapPos();
            Ui.Dim("没有账号的话先注册并完成石之家认证，然后点“生成绑定码”，填到上面。");
            ImGui.PopTextWrapPos();
            return;
        }
        Ui.Say("已绑定  " + s.Account);
        ImGui.SameLine();
        if (Ui.Press("解除绑定", true)) ImGui.OpenPopup("解除绑定确认");
        if (!ImGui.BeginPopup("解除绑定确认")) return;
        if (Ui.Press("确认解除绑定")) { Send("unbind"); ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
    }
    private const string AccountPage = "https://nest.garlandtools.cn/account";
    private void Subscriptions(ReceiveOptions o, Menu? menu)
    {
        Ui.Dim("订阅范围");
        ImGui.Indent(14 * Ui.Unit);
        foreach (var (id, name) in new[] { ("all", "全部服务器"), ("dc", "本大区"), ("here", "本服"), ("custom", "自选") })
            if (Ui.Radio(name + "###scope" + id, o.Scope == id)) Send("scope", id);
        ImGui.Unindent(14 * Ui.Unit);
        if (o.Scope == "custom" && menu != null)
        {
            foreach (var group in menu.Servers.GroupBy(x => x.Dc))
            {
                var all = group.Select(x => x.Id).ToArray();
                var some = all.Count(o.Servers.Contains);
                ImGui.PushID(group.Key);
                if (Part("##all", some, all.Length) is { } whole)
                    Send("servers", keys: (whole ? o.Servers.Union(all) : o.Servers.Except(all)).Select(id => id.ToString()).ToArray());
                ImGui.PopID();
                ImGui.SameLine();
                if (!ImGui.TreeNode($"{DcName(group.Key)}  {some}/{all.Length}###dc{group.Key}")) continue;
                foreach (var server in group)
                {
                    var ids = o.Servers.ToHashSet();
                    bool chosen = ids.Contains(server.Id);
                    if (!Ui.Check(server.Name, ref chosen)) continue;
                    if (chosen) ids.Add(server.Id); else ids.Remove(server.Id);
                    Send("servers", keys: ids.Select(id => id.ToString()).ToArray());
                }
                ImGui.TreePop();
            }
        }
        Option("显示本图其他 FATE", "local", o.Local);
        Option("进入特殊场景探索区域时订阅危命任务与紧急遭遇战", "zone", o.Zone);
        Ui.Dim($"已选 {o.Selected.Count} 项");
        ImGui.SameLine(); if (Ui.Press("恢复默认", true)) Send("default");
        if (ImGui.IsItemHovered()) Ui.Tip("全部服务器的 S 和 SS，另外两个选项关闭");
        if (menu == null || !ImGui.BeginTable("subscriptions", 2, ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV)) return;
        try
        {
            foreach (var group in menu.Groups)
            {
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding(); Ui.Say(Ui.Accent, group.Name);
                ImGui.PushID(group.Name);
                DrawTree(group.Nodes, o.Selected);
                ImGui.PopID();
            }
        }
        finally { ImGui.EndTable(); }
    }

    private static string DcName(int id) => id switch { 101 => "陆行鸟", 102 => "莫古力", 103 => "猫小胖", 104 => "豆豆柴", _ => "大区 " + id };
    // A box for several things: ticked with all of them, a small square with only some.
    // Clicking it takes all, or none when all were taken. Null = not clicked.
    private static bool? Part(string label, int some, int all)
    {
        var on = some == all;
        var clicked = Ui.Check(label, ref on, some > 0 && !on);
        if (some > 0 && some < all && ImGui.IsItemHovered()) Ui.Tip($"已选 {some}/{all}，点击全选");
        return clicked ? on : null;
    }
    private void DrawTree(TreeItem[] nodes, HashSet<string> selected)
    {
        for (int i = 0; i < nodes.Length; i++)
        {
            ImGui.PushID(i);
            var node = nodes[i];
            int n = node.Keys.Count(selected.Contains);
            if (Part("##select", n, node.Keys.Length) is { } on) Send("choose", on: on, keys: node.Keys);
            ImGui.SameLine();
            if (node.Children.Length == 0) Ui.Say(node.Name);
            else if (ImGui.TreeNode(node.Name + "  " + n + "/" + node.Keys.Length + "###node"))
            {
                DrawTree(node.Children, selected);
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
    }
}
