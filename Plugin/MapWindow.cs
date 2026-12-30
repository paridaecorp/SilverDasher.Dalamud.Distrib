using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;

namespace SilverDasher;

internal interface IMapArt : IDisposable
{
    // Null until it is loaded, or when the map has none.
    IDalamudTextureWrap? Get(int territory);
}

// The overlay's floating map: where the clicked event is. Wheel zooms, dragging moves the map.
internal sealed class MapWindow(ITextureProvider textures, IMapArt art)
{
    private Entry? entry;
    private float zoom;
    private Vector2 center;
    private bool placed;
    public void Open(Entry e)
    {
        entry = e;
        zoom = e.X == null ? 1 : 4;
        center = e.X is { } x && e.Y is { } y ? Part(e.Map, x, y) : new(.5f);
        placed = false;
    }
    public void Close() => entry = null;
    private static Vector2 Part(int map, float x, float y) => (new Vector2(x, y) - Vector2.One) * Navigation.Scale(map) / 41;

    public void Draw(Entry[] live, Vector2 near)
    {
        if (entry is not { } e) return;
        // Follows the event while it moves.
        e = live.FirstOrDefault(n => n.Id == e.Id) ?? e;
        var u = Ui.Unit;
        if (!placed) { ImGui.SetNextWindowPos(near); placed = true; }
        ImGui.SetNextWindowSize(new Vector2(460, 380) * u, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(240, 200) * u, new Vector2(float.MaxValue));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 6 * u);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Skin.Now == null ? HudView.Rgb(0x0b0b0e, .92f) : Vector4.Zero);
        var open = ImGui.Begin("地图###SilverDasherMap", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse);
        ImGui.PopStyleColor(); ImGui.PopStyleVar(2);
        try { if (open) Body(e, u); }
        finally { ImGui.End(); }
    }

    private void Body(Entry e, float u)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 min = ImGui.GetWindowPos(), size = ImGui.GetWindowSize();
        var bar = (Skin.Now == null ? 28 : 38) * u;
        Skin.Now?.Window(draw, min, min + size, ImGui.IsWindowFocused(), .97f);
        var y = min.Y + (bar - ImGui.GetTextLineHeight()) / 2;
        if (Skin.Now == null) draw.AddRectFilled(min, min + new Vector2(size.X, bar), Ui.Rgb(0x18181c, .9f), 6 * u, ImDrawFlags.RoundCornersTop);
        Vector2 from = min + new Vector2((Skin.Now == null ? 6 : 11) * u, bar + 2 * u), to = min + size - new Vector2(Skin.Now == null ? 6 * u : 11 * u, Skin.Now == null ? 6 * u : 13 * u);
        var view = to - from;
        if (view.X < 20 || view.Y < 20) return;

        ImGui.SetCursorScreenPos(from);
        // Leaves the window's corner free for resizing.
        ImGui.InvisibleButton("map", view - new Vector2(0, 10 * u));
        var side = Math.Min(view.X, view.Y) * zoom;
        var mouse = ImGui.GetIO().MousePos;
        if (ImGui.IsItemHovered() && ImGui.GetIO().MouseWheel is var wheel && wheel != 0)
        {
            // The spot under the mouse stays where it is.
            var under = center + (mouse - (from + to) / 2) / side;
            zoom = Math.Clamp(zoom * MathF.Pow(1.25f, wheel), 1, 16);
            side = Math.Min(view.X, view.Y) * zoom;
            center = under - (mouse - (from + to) / 2) / side;
        }
        if (ImGui.IsItemActive()) center -= ImGui.GetIO().MouseDelta / side;
        center = Vector2.Clamp(center, Vector2.Zero, Vector2.One);
        Vector2 At(float x, float yy) => (from + to) / 2 + (Part(e.Map, x, yy) - center) * side;

        draw.PushClipRect(from, to, true);
        var corner = (from + to) / 2 - center * side;
        if (art.Get(e.Map) is { } picture) draw.AddImage(picture.Handle, corner, corner + new Vector2(side));
        else Ui.Text(draw, (from + to) / 2 - ImGui.CalcTextSize("没有这张地图") / 2, "没有这张地图", Ui.Rgb(0x71717a));
        var tip = "";
        void Mark(uint icon, float px, float py, string title, float s)
        {
            var at = At(px, py);
            if (textures.TryGetFromGameIcon(new GameIconLookup(icon), out var shared) && shared.TryGetWrap(out var image, out _))
                draw.AddImage(image.Handle, at - new Vector2(s / 2), at + new Vector2(s / 2));
            else draw.AddCircleFilled(at, s / 3, Ui.Rgb(0xef4444));
            if (Vector2.Distance(at, mouse) < s / 2 && ImGui.IsItemHovered()) tip = title;
        }
        foreach (var (cx, cy, name) in Navigation.On(e.Map)) Mark(60453, cx, cy, name, 26 * u);
        if (e.X is { } ex && e.Y is { } ey) Mark(60561, ex, ey, e.Name, 32 * u);
        draw.PopClipRect();
        draw.AddRect(from, to, Ui.Rgb(0x71717a, .8f), 2 * u, ImDrawFlags.None, 1.5f * u);
        if (tip != "") Ui.Tip(tip);

        var spot = center + (mouse - (from + to) / 2) / side;
        var shown = ImGui.IsItemHovered() ? FormattableString.Invariant($"X: {spot.X * 41 / Navigation.Scale(e.Map) + 1:0.0}  Y: {spot.Y * 41 / Navigation.Scale(e.Map) + 1:0.0}") :
            e.Coords != "" ? FormattableString.Invariant($"X: {e.X:0.0}  Y: {e.Y:0.0}") : "";
        if (Skin.Now is { } game)
        {
            Ui.Paper = game.Light ? 1 : 0;
            if (game.Header(draw, min, size.X, e.Name, e.Place + (shown == "" ? "" : "   " + shown), 1, "")) Close();
            Ui.Paper = 0;
            return;
        }
        var edge = min.X + size.X - 30 * u - ImGui.CalcTextSize(shown).X;
        Ui.Text(draw, new(edge, y), shown, Ui.Rgb(0xe4e4e7));
        Ui.Text(draw, new(min.X + 10 * u, y), Ui.Fit($"{e.Name}  {e.Place}", edge - min.X - 20 * u), Ui.Rgb(0xffffff));
        var cross = new Vector2(min.X + size.X - 15 * u, min.Y + bar / 2);
        ImGui.SetCursorScreenPos(cross - new Vector2(10 * u));
        if (ImGui.InvisibleButton("close", new(20 * u))) Close();
        var on = ImGui.IsItemHovered();
        if (on) draw.AddRectFilled(cross - new Vector2(10 * u), cross + new Vector2(10 * u), Ui.Rgb(0xffffff, .1f), 4 * u);
        var color = Ui.Rgb(on ? 0xffffffu : 0xa1a1aau);
        var d = 4 * u;
        draw.AddLine(cross - new Vector2(d), cross + new Vector2(d), color, 1.6f * u);
        draw.AddLine(cross + new Vector2(-d, d), cross + new Vector2(d, -d), color, 1.6f * u);
    }
}
