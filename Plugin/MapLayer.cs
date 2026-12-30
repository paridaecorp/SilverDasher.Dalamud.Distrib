using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Bounds = FFXIVClientStructs.FFXIV.Common.Math.Bounds;

namespace SilverDasher;

internal sealed class MapLayer(IGameGui gui, IObjectTable objects, ITextureProvider textures, HudView hud)
{
    private const uint Halo = 0x99000000;
    public string Info { get; private set; } = "";
    public bool Open { get; private set; }
    // The hunt map on display, also when the player is somewhere else; 0 = none.
    public uint Shown { get; private set; }
    private Vector2 offset;
    private float factor;
    // The overlay's marker colors: fill and border.
    private static (uint Fill, uint Border) Colors(string kind) => kind switch
    {
        "excluded" => (0x7f1d1d, 0xf87171),
        "marked" => (0x92400e, 0xfde68a),
        "uncertain" => (0xb91c1c, 0xfca5a5),
        "ab" => (0xeab308, 0xfef9c3),
        "ss" => (0xa855f7, 0xf3e8ff),
        "visited" => (0x0ea5e9, 0xffffff),
        _ => (0x22c55e, 0xffffff)
    };
    internal static Vector4 Color(string kind) => HudView.Rgb(kind switch
    {
        "excluded" => 0xf87171, "marked" => 0xfde68a, "uncertain" => 0xfca5a5, "ab" => 0xeab308, "ss" => 0xc084fc, "local" => 0x86efac, _ => 0x22c55e
    });

    // Read the currently displayed map only during Draw. Don't retain pointers across frames.
    private unsafe MapProjection? Read(uint current, out uint displayed, out Box view, out Box bar)
    {
        displayed = 0;
        view = bar = default;
        Open = false;
        Shown = 0;
        Info = "打开游戏地图查看点位";
        if (gui.GameUiHidden || current == 0) return null;
        var addon = gui.GetAddonByName<AddonAreaMap>("AreaMap", 1);
        if (addon == null || !addon->IsVisible || addon->RootNode == null || !addon->RootNode->IsVisible()) return null;
        var agent = AgentMap.Instance();
        Info = "正在识别地图";
        if (agent == null) return null;
        displayed = MapProjection.Displayed(current, agent->CurrentTerritoryId, agent->SelectedTerritoryId,
            agent->CurrentMapId, agent->SelectedMapId);
        var id = agent->SelectedMapId != 0 ? agent->SelectedMapId : agent->CurrentMapId;
        if (displayed == 0)
        {
            Info = $"等待切图 · 地图 {agent->CurrentMapId}/{agent->SelectedMapId} · 区域 {current}/{agent->SelectedTerritoryId}";
            return null;
        }
        if (Catalog.HuntMaps.Contains((int)displayed)) Shown = displayed;
        Open = Shown != 0 && displayed == current;
        Info = $"地图 {id} · 等待视口";
        var map = addon->ComponentMap;
        if (map == null) map = addon->AreaMap.ComponentMap;
        if (map == null || map->OwnerNode == null || !map->OwnerNode->IsVisible()) return null;

        var origin = ImGui.GetMainViewport().Pos;
        Box Screen(Bounds bounds) => new(origin + new Vector2(bounds.Pos1.X, bounds.Pos1.Y),
            origin + new Vector2(bounds.Pos2.X, bounds.Pos2.Y));
        Bounds bounds = default;
        var owner = map->OwnerNode;
        owner->GetBounds(&bounds);
        view = Screen(bounds);
        if (!view.Valid)
        {
            var min = origin + new Vector2(owner->ScreenX, owner->ScreenY);
            view = new(min, min + new Vector2(owner->Width, owner->Height) * addon->Scale);
        }
        if (!view.Valid) return null;
        bar = Strip(addon, view, Screen);

        Box image = default;
        if (map->BaseMapImage != null && map->BaseMapImage->IsVisible())
        {
            map->BaseMapImage->GetBounds(&bounds);
            image = Screen(bounds);
        }
        var factor = agent->SelectedMapSizeFactor;
        if (factor <= 0 && current == displayed) factor = agent->CurrentMapSizeFactor;
        if (factor <= 0) factor = (short)Navigation.Factor((int)displayed);
        Place(new(agent->CurrentOffsetX, agent->CurrentOffsetY), factor / 100f);
        var scale = owner->Width > 0 ? view.Size.X / owner->Width : addon->Scale;
        var zoom = addon->AreaMap.MapScale;
        if (zoom is not (> 0 and <= 16)) zoom = map->MapScale;
        var offset = new Vector2(addon->AreaMap.MapOffsetX, addon->AreaMap.MapOffsetY);
        Vector2? anchor = null;
        Vector2 player = default;
        var pin = addon->AreaMap.PlayerPin;
        if (displayed == current && pin != null && pin->IsVisible() && objects.LocalPlayer is { } me)
        {
            pin->GetBounds(&bounds);
            var marker = Screen(bounds);
            if (marker.Valid && marker.Size.X < 200 && marker.Size.Y < 200)
            {
                anchor = marker.Center;
                var pos = me.Position;
                player = new Vector2(pos.X + agent->CurrentOffsetX, pos.Z + agent->CurrentOffsetY) * (factor / 100f);
            }
        }
        var projection = MapProjection.Resolve(view, image, factor, scale * zoom, offset, anchor, player, out var source);
        Info = $"地图 {id} · {source} · {view.Size.X:0}×{view.Size.Y:0} · {zoom:0.00}×";
        return projection.Valid ? projection : null;
    }

    // The empty part of the map's title bar: from the round button at its left to the coordinates at its right.
    // The numbers are the game's own layout (ui/uld/AreaMap.uld): the map starts 27 below the window's top,
    // the button's center is 7 above the map, the coordinates take the last 92 before the close button.
    private static unsafe Box Strip(AddonAreaMap* addon, Box view, Func<Bounds, Box> screen)
    {
        var scale = addon->Scale > 0 ? addon->Scale : 1;
        Box Of(AtkResNode* node)
        {
            if (node == null || !node->IsVisible()) return default;
            Bounds b = default;
            node->GetBounds(&b);
            return screen(b);
        }
        Box Button(AtkComponentButton* button) => button == null ? default : Of((AtkResNode*)button->OwnerNode);
        var middle = view.Min.Y - 7.5f * scale;
        var from = view.Min.X + 31 * scale;
        foreach (var box in new[] { Button(addon->WorldMapButton), Button(addon->MapUpButton) })
            if (box.Valid && box.Center.X < view.Center.X && Math.Abs(box.Center.Y - middle) < 6 * scale)
                (middle, from) = (box.Center.Y, Math.Max(from, box.Max.X + 4 * scale));
        var close = Button(addon->CloseButton);
        var to = (close.Valid && close.Min.X > view.Center.X ? close.Min.X : view.Max.X - 28 * scale) - 98 * scale;
        foreach (var box in new[] { Of((AtkResNode*)addon->CursorPositionTextNode), Of((AtkResNode*)addon->CurrentPositionTextNode) })
            if (box.Valid && box.Min.X > view.Center.X && Math.Abs(box.Center.Y - middle) < 12 * scale) to = Math.Min(to, box.Min.X - 6 * scale);
        return new(new(from, middle - 9.5f * scale), new(to, middle + 9.5f * scale));
    }

    // World coordinates (yalms) of the player's own map.
    private Vector2 World(MapProjection m, float x, float y) =>
        m.Texture.Center + (new Vector2(x, y) + offset) * factor * (m.Texture.Size.X / 2048);

    private bool Icon(ImDrawListPtr draw, string rank, Vector2 at, float size)
    {
        var file = rank switch { "B" => "h1", "A" => "h2", "S" => "h4", "SSMinion" => "h5", "SS" => "h6", _ => "" };
        if (file == "" || !textures.GetFromManifestResource(typeof(MapLayer).Assembly, "SilverDasher." + file).TryGetWrap(out var image, out _)) return false;
        draw.AddImage(image.Handle, at - new Vector2(size / 2), at + new Vector2(size / 2));
        return true;
    }

    // The same shapes as the overlay's 排点 page: dot, crossed-out dot, square, diamond.
    private static void Pin(ImDrawListPtr draw, Vector2 p, string kind, float unit)
    {
        var (fill, border) = Colors(kind);
        uint inside = HudView.U32(fill), edge = HudView.U32(border);
        var r = (kind is "ab" or "ss" ? 5.5f : 7) * unit;
        if (kind == "marked")
        {
            var half = new Vector2(r);
            draw.AddRectFilled(p - half - new Vector2(1.5f * unit), p + half + new Vector2(1.5f * unit), Halo, 4 * unit);
            draw.AddRectFilled(p - half, p + half, edge, 3 * unit);
            draw.AddRectFilled(p - half + new Vector2(2 * unit), p + half - new Vector2(2 * unit), inside, unit);
        }
        else if (kind == "uncertain")
        {
            void Diamond(float size, uint color) => draw.AddQuadFilled(p - new Vector2(0, size), p + new Vector2(size, 0), p + new Vector2(0, size), p - new Vector2(size, 0), color);
            Diamond(r + 3.5f * unit, Halo); Diamond(r + 1.5f * unit, edge); Diamond(r - 1.2f * unit, inside);
        }
        else
        {
            draw.AddCircleFilled(p + new Vector2(0, unit), r + 1.5f * unit, Halo, 24);
            draw.AddCircleFilled(p, r, edge, 24);
            // Not updated yet: a hollow ring, so it never looks like a confirmed candidate.
            draw.AddCircleFilled(p, r - 2 * unit, kind == "local" ? 0xb0202020 : inside, 24);
            if (kind != "excluded") return;
            var c = HudView.U32(0xfee2e2);
            var d = new Vector2(r * .6f);
            draw.AddLine(p - d, p + d, c, 2 * unit);
            draw.AddLine(p + new Vector2(-d.X, d.Y), p + new Vector2(d.X, -d.Y), c, 2 * unit);
        }
    }

    // One line in the title bar. What does not fit is left out from the end; the name and the mark never are.
    private static void Title(ImDrawListPtr draw, Box bar, float unit, Snapshot? s, Board? online, long now)
    {
        const string mark = "（叠层）";
        var font = ImGui.GetFont();
        var size = Math.Min(Math.Min(ImGui.GetFontSize(), 15 * unit), bar.Size.Y - 4);
        var scale = size / ImGui.GetFontSize();
        float Wide(string text) => ImGui.CalcTextSize(text).X * scale;
        var pad = 8 * unit;
        var gap = 10 * unit;
        var pieces = HudView.Title(s, online, now).ToList();
        float Total() => pieces.Sum(p => Wide(p.Text)) + gap * (pieces.Count - 1) + Wide(mark) + 2 * pad;
        while (pieces.Count > 1 && Total() > bar.Size.X) pieces.RemoveAt(pieces.Count - 1);
        var half = Math.Min(bar.Size.Y / 2, size / 2 + 4 * unit);
        var top = MathF.Round(bar.Center.Y - size / 2);
        Vector2 a0 = new(bar.Min.X, bar.Center.Y - half), b0 = new(bar.Min.X + Total(), bar.Center.Y + half);
        if (Skin.Now is { } skin) { draw.AddRectFilled(a0, b0, HudView.U32(0, .35f), 3 * unit); skin.Patch(draw, a0, b0); }
        else draw.AddRectFilled(a0, b0, HudView.U32(0x18181c, .88f), 5 * unit);
        var x = bar.Min.X + pad;
        foreach (var (text, color, badge) in pieces)
        {
            var p = new Vector2(MathF.Round(x), top);
            var w = Wide(text);
            if (badge is { } fill)
            {
                Vector2 a = p - new Vector2(4, 1) * unit, b = p + new Vector2(w + 4 * unit, size + unit);
                draw.AddRectFilled(a, b, HudView.U32(fill), 3 * unit);
                draw.AddRect(a, b, HudView.U32(0xffffff, .6f), 3 * unit);
            }
            draw.AddText(font, size, p, HudView.U32(color), text);
            x += w + gap;
        }
        draw.AddText(font, size, new(MathF.Round(x - gap), top), HudView.U32(0xa1a1aa), mark);
    }

    public void Draw(uint territory, Snapshot? state, DisplaySettings prefs, bool scoutVisible)
    {
        // A mob picked on the island page is shown even so: that was asked for on its own.
        if (!prefs.ShowPoints && state?.Extras.Picked is not { Length: > 0 }) { Open = false; Info = "已关闭地图标记"; return; }
        var projection = Read(territory, out var displayed, out var view, out var bar);
        if (view.Valid) Paint(projection, displayed, view, bar, territory, state, prefs, scoutVisible);
    }

    // Everything below knows nothing of the game: tools/preview draws it into a picture.
    internal void Place(Vector2 offset, float factor) => (this.offset, this.factor) = (offset, factor);
    internal void Paint(MapProjection? projection, uint displayed, Box view, Box bar, uint territory, Snapshot? state, DisplaySettings prefs, bool scoutVisible)
    {
        var now = Json.Now;
        var live = SpawnAtlas.Online(displayed, territory, state, now);
        var here = displayed == territory ? state : null;
        var points = live?.Points ?? state?.Zones.GetValueOrDefault(displayed);
        var hunting = Catalog.HuntMaps.Contains((int)displayed);
        var picked = here?.Extras.Picked.Length > 0;
        if (!hunting && !scoutVisible && !picked) return;
        var unit = ImGuiHelpers.GlobalScale;
        // Behind every plugin window, over the game. Nothing in it takes the mouse.
        var draw = ImGui.GetBackgroundDrawList(ImGui.GetMainViewport());
        var box = here != null && prefs.ShowHud && HudView.Any(here) && view.Size.X > 420 * unit && view.Size.Y > 200 * unit;
        draw.PushClipRect(view.Min, view.Max, true);
        try
        {
            if (points is not { Length: > 0 } && !picked) { Info += hunting && points == null ? " · 正在获取点位" : " · 暂无 S 级点位"; return; }
            if (projection is { } m)
            {
                var visible = Points(draw, m, points ?? [], live, here, prefs, unit, now);
                Info += $" · {(live == null ? "点位 · 排除状态未知" : "实时排点")} · 可见 {visible} 点";
            }
        }
        finally { draw.PopClipRect(); }
        if (displayed == territory && bar.Valid) Title(draw, bar, unit, here, live, now);
        if (box) Corner(view, here!, prefs, unit);
    }

    private int Points(ImDrawListPtr draw, MapProjection m, Marker[] points, Board? live, Snapshot? here, DisplaySettings prefs, float unit, long now)
    {
        var visible = 0;
        var mouse = ImGui.GetMousePos();
        var hover = !ImGui.GetIO().WantCaptureMouse && m.View.Contains(mouse);
        var tip = "";
        // Where the mobs to kill live, under everything else.
        if (here != null)
            foreach (var area in here.Extras.Areas)
            {
                var c = World(m, area.X, area.Y);
                var r = area.Radius * factor * (m.Texture.Size.X / 2048);
                draw.AddCircleFilled(c, r, HudView.U32(area.Color, .42f), 40);
                draw.AddCircle(c, r, HudView.U32(area.Color), 40, 2.5f * unit);
                if (hover && Vector2.Distance(mouse, c) <= r) tip = area.Title;
            }
        // 0.1 on the map, about 5 yalms.
        var close = m.Texture.Size.X * m.SizeFactor / 41000f;
        var visited = live == null || here == null ? [] : here.Extras.Visited.Select(v => World(m, v.X, v.Y)).ToArray();
        foreach (var layer in new[] { 0, 1, 2 })
            foreach (var spot in points)
            {
                var rank = live == null ? "" : spot.Occupant;
                if ((rank != "" ? 2 : spot.Kind is "ab" or "ss" ? 0 : 1) != layer) continue;
                if (spot.Kind is "ab" or "ss" && !prefs.ShowAB && rank == "" || spot.Kind is "marked" or "excluded" && !prefs.ShowExcluded ||
                    !m.TryProject(spot.X, spot.Y, out var p)) continue;
                visible++;
                var been = spot.Kind == "possible" && visited.Any(v => Vector2.Distance(v, p) < close);
                if (rank == "" || !Icon(draw, rank, p, 26 * unit)) Pin(draw, p, been ? "visited" : spot.Kind, unit);
                if (hover && Vector2.Distance(mouse, p) <= 11 * unit)
                    tip = (been ? "S 点位 · 五分钟内有人带宠物来过" : spot.Tip) + $"\n（{spot.Ranks}）  X {spot.X:0.0}  Y {spot.Y:0.0}";
            }
        foreach (var mark in live?.Marks ?? [])
        {
            if (!m.TryProject(mark.X, mark.Y, out var p)) continue;
            var red = 0xef4444u;
            draw.AddCircleFilled(p, 17 * unit, HudView.U32(0x7f1d1d, .35f), 32);
            draw.AddCircle(p, 17 * unit, Halo, 32, 5 * unit);
            draw.AddCircle(p, 16 * unit, HudView.U32(red), 32, 3 * unit);
            if (mark.Rank == "S")
            {
                var t = now % 1400 / 1400f;
                draw.AddCircle(p, (17 + 10 * t) * unit, HudView.U32(red, 1 - t), 32, 2 * unit);
            }
            Icon(draw, mark.Rank, p, 24 * unit);
            if (hover && Vector2.Distance(mouse, p) <= 17 * unit)
                tip = $"{(mark.Rank == "SSMinion" ? "SS 小" : mark.Rank)} · {mark.Name}  X {mark.X:0.0}  Y {mark.Y:0.0}";
        }
        if (tip.Length > 0 && Skin.Now is { } skin) skin.Tip(tip);
        else if (tip.Length > 0) ImGui.SetTooltip(tip);
        return visible;
    }

    // The overlay's corner box as a small window of its own, so its tabs and buttons work.
    private void Corner(Box view, Snapshot s, DisplaySettings prefs, float unit)
    {
        var width = 260 * unit;
        // Before Begin: the window remembers its scale, so inside it this would be last frame's size.
        var scale = Math.Min(1, 16 * unit / ImGui.GetFontSize());
        ImGui.SetNextWindowPos(new Vector2(view.Max.X - 8 * unit, view.Min.Y + 8 * unit), ImGuiCond.Always, new Vector2(1, 0));
        ImGui.SetNextWindowSizeConstraints(new Vector2(width, 0), new Vector2(width, view.Size.Y - 16 * unit));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 5) * unit);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 5 * unit);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new Vector2(1));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(0, 0, 0, Skin.Now == null ? .78f : .5f));
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.AlwaysAutoResize |
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoBringToFrontOnFocus;
        if (prefs.Pass) flags |= ImGuiWindowFlags.NoInputs;
        var open = ImGui.Begin("###SilverDasherCorner", flags);
        ImGui.PopStyleColor(); ImGui.PopStyleVar(4);
        try
        {
            if (!open) return;
            Skin.Now?.Patch(ImGui.GetWindowDrawList(), ImGui.GetWindowPos() + new Vector2(5, 4) * unit, ImGui.GetWindowPos() + ImGui.GetWindowSize() - new Vector2(5, 4) * unit);
            ImGui.SetWindowFontScale(scale);
            hud.Lines(s);
            hud.Draw(s);
        }
        finally { ImGui.End(); }
    }
}
