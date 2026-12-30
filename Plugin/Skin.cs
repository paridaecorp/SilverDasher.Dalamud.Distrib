using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;

namespace SilverDasher;

// The second look: the game's own window parts, loaded from the player's client and drawn by ImGui.
// Where each part lies in its picture, and which edges keep their size, is what the game's layout files
// say (ui/uld/Teleport.uld, ConfigSystem.uld), in pixels of the 100% interface.
internal sealed class Skin(ITextureProvider textures)
{
    internal readonly record struct Part(string File, float U, float V, float W, float H, float Top = 0, float Bottom = 0, float Left = 0, float Right = 0);
    private static readonly Part
        Button = new("ButtonA", 0, 0, 100, 28, Left: 16, Right: 16),
        Chosen = new("ButtonB", 0, 0, 80, 36, Left: 18, Right: 18),
        Input = new("TextInputA", 24, 0, 24, 24, 10, 10, 10, 10),
        Note = new("ToolTipS", 0, 0, 32, 24, 11, 11, 15, 15),
        Track = new("SliderGaugeHorizontalA", 16, 0, 40, 8, Left: 8, Right: 8),
        Filled = new("SliderGaugeHorizontalA", 16, 8, 40, 7, Left: 8, Right: 8),
        Row = new("ListItemA", 0, 0, 64, 22, Left: 16, Right: 1),
        Line = new("WindowA_Line", 0, 0, 32, 4, Left: 12, Right: 12),
        Tile = new("BgParts", 33, 65, 32, 32), Ring = new("BgParts", 69, 1, 36, 36),
        Knob = new("SliderGaugeHorizontalA", 1, 1, 14, 15),
        Box = new("CheckBoxA", 0, 0, 16, 16), Tick = new("CheckBoxA", 16, 0, 16, 16),
        Shine = new("WindowA_Gradation", 6, 2, 24, 24),
        Circle = new("RadioButtonA", 0, 0, 16, 16), Dot = new("RadioButtonA", 16, 0, 16, 16),
        Cross = new("WindowA_Button", 0, 0, 28, 28);

    // The look in use; null is the overlay's own.
    public static Skin? Now;
    public const uint Ink = 0xeee1c5, Gold = 0xffd98a;
    // The player's color theme: 0 is the game's default, then light, classic, and clear blue, white, green, black, pink.
    // Each has its pictures in a folder of its own; what is missing there is the same in all of them.
    // Main and second text color (UIColor rows 1 and 2), the window's ground, and the dark boards lists stand on.
    private readonly record struct Paper(uint Main, uint Second, uint Ground, uint Board);
    private static readonly Dictionary<int, Paper> Papers = new()
    {
        [1] = new(0x4c342f, 0x674f45, 0xf7dfbd, 0x5a3f30), [4] = new(0x1c1c1c, 0x474747, 0xcfd2d4, 0x4f5358), [7] = new(0x4c284c, 0x664466, 0xf6bfe3, 0x8a4275)
    };
    private readonly Dictionary<string, ISharedImmediateTexture> files = [];
    private int theme;
    public bool Light => Papers.ContainsKey(theme);
    public uint Ground => Papers[theme].Ground;
    public uint Board => Papers[theme].Board;
    // A color made for dark ground, for this theme's light one: greys become its text colors, others keep their hue.
    public uint Darken(uint hex)
    {
        float r = (hex >> 16 & 255) / 255f, g = (hex >> 8 & 255) / 255f, b = (hex & 255) / 255f;
        float high = Math.Max(r, Math.Max(g, b)), low = Math.Min(r, Math.Min(g, b));
        if (high - low < .18f) return high > .78f ? Papers[theme].Main : Papers[theme].Second;
        // Same hue, full enough to tell the colors apart, dark enough to read.
        float Channel(float c) => .02f + (c - low) / (high - low) * .52f;
        var weight = .3f * Channel(r) + .59f * Channel(g) + .11f * Channel(b);
        var down = Math.Min(1, .27f / weight);
        uint Byte(float c) => (uint)Math.Clamp(Channel(c) * down * 255, 0, 255);
        return Byte(r) << 16 | Byte(g) << 8 | Byte(b);
    }
    private IDalamudTextureWrap? Load(string path, out bool missing)
    {
        if (!files.TryGetValue(path, out var shared)) files[path] = shared = textures.GetFromGame(path);
        var loaded = shared.TryGetWrap(out var image, out var problem);
        missing = !loaded && problem != null;
        return loaded ? image : null;
    }
    // Twice the size of the layout's numbers.
    private IDalamudTextureWrap? Get(string file, int of)
    {
        if (of > 0 && Load($"ui/uld/img{of:00}/{file}_hr1.tex", out var missing) is var own && !missing) return own;
        return Load($"ui/uld/{file}_hr1.tex", out _);
    }
    private bool Loaded(int of) => Get("WindowA_BgNormal_Corner", of) != null & Get("WindowA_BgNormal_H", of) != null & Get("WindowA_BgNormal_V", of) != null & Get("WindowA_BgNormal_HV", of) != null &
        Get("ButtonA", of) != null & Get("BgParts", of) != null & Get("CheckBoxA", of) != null;
    // The old theme stays until the new one is loaded. False: nothing to show yet.
    public bool Use(int wanted)
    {
        if (wanted is < 0 or > 7) wanted = 0;
        if (wanted != theme && Loaded(wanted)) theme = wanted;
        return Loaded(theme);
    }

    private void Draw(ImDrawListPtr draw, in Part p, Vector2 min, Vector2 max, float alpha = 1)
    {
        if (alpha <= .004f || max.X <= min.X || max.Y <= min.Y || Get(p.File, theme) is not { } image) return;
        var u = Ui.Unit;
        var tint = Ui.Rgb(0xffffff, alpha);
        var whole = new Vector2(image.Width, image.Height) / 2;
        // Edges give way together where there is no room for them.
        float across = Math.Min(u, (max.X - min.X) / Math.Max(1, p.Left + p.Right)), down = Math.Min(u, (max.Y - min.Y) / Math.Max(1, p.Top + p.Bottom));
        Span<float> x = [min.X, min.X + p.Left * across, max.X - p.Right * across, max.X], s = [p.U, p.U + p.Left, p.U + p.W - p.Right, p.U + p.W];
        Span<float> y = [min.Y, min.Y + p.Top * down, max.Y - p.Bottom * down, max.Y], t = [p.V, p.V + p.Top, p.V + p.H - p.Bottom, p.V + p.H];
        for (var i = 0; i < 3; i++)
            for (var j = 0; j < 3; j++)
                if (x[i + 1] - x[i] > .01f && y[j + 1] - y[j] > .01f)
                    draw.AddImage(image.Handle, new(x[i], y[j]), new(x[i + 1], y[j + 1]), new Vector2(s[i], t[j]) / whole, new Vector2(s[i + 1], t[j + 1]) / whole, tint);
    }

    // The window frame. In use it has the golden border, as any window of the game.
    public void Window(ImDrawListPtr draw, Vector2 min, Vector2 max, bool active, float alpha)
    {
        var u = Ui.Unit;
        min = new(MathF.Round(min.X), MathF.Round(min.Y)); max = new(MathF.Round(max.X), MathF.Round(max.Y));
        // The clear themes lay their border and a shine over the plain window; the others have a second whole one.
        if (theme < 3) { Frame(draw, min, max, active ? "WindowA_BgSelected_" : "WindowA_BgNormal_", alpha); return; }
        Frame(draw, min, max, "WindowA_BgNormal_", alpha);
        if (active) Frame(draw, min, max, "WindowA_BgSelected_", alpha);
        Draw(draw, Shine, min + new Vector2(4 * u), max - new Vector2(4 * u, 12 * u), alpha);
    }
    private void Frame(ImDrawListPtr draw, Vector2 min, Vector2 max, string kind, float alpha)
    {
        var u = Ui.Unit;
        float left = MathF.Round(min.X + 16 * u), right = MathF.Round(max.X - 16 * u), top = MathF.Round(min.Y + 64 * u), bottom = MathF.Round(max.Y - 32 * u);
        void Put(string file, float s, float t, float w, float h, float x0, float y0, float x1, float y1) => Draw(draw, new(kind + file, s, t, w, h), new(x0, y0), new(x1, y1), alpha);
        Put("Corner", 0, 0, 16, 64, min.X, min.Y, left, top); Put("H", 0, 0, 32, 64, left, min.Y, right, top); Put("Corner", 16, 0, 16, 64, right, min.Y, max.X, top);
        Put("V", 0, 0, 16, 32, min.X, top, left, bottom); Put("HV", 0, 0, 32, 32, left, top, right, bottom); Put("V", 16, 0, 16, 32, right, top, max.X, bottom);
        Put("Corner", 0, 64, 16, 32, min.X, bottom, left, max.Y); Put("H", 0, 64, 32, 32, left, bottom, right, max.Y); Put("Corner", 16, 64, 16, 32, right, bottom, max.X, max.Y);
    }
    // Title, line and close button. Returns true when it was clicked.
    public bool Header(ImDrawListPtr draw, Vector2 min, float width, string title, string more, float alpha, string tip)
    {
        var u = Ui.Unit;
        if (alpha < .02f) return false;
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * alpha);
        var y = min.Y + 12 * u;
        Ui.Text(draw, new(min.X + 17 * u, y), title, Ui.Rgb(Ui.Tint(0xffffff)));
        var from = min.X + 17 * u + ImGui.CalcTextSize(title).X + 10 * u;
        Ui.Text(draw, new(from, y), Ui.Fit(more, min.X + width - 44 * u - from), Ui.Rgb(Ui.Tint(Ink), Light ? .95f : .75f));
        Draw(draw, Line, new(min.X + 9 * u, min.Y + 34 * u), new(min.X + width - 9 * u, min.Y + 38 * u));
        var at = new Vector2(min.X + width - 34 * u, min.Y + 6 * u);
        ImGui.SetCursorScreenPos(at);
        var clicked = ImGui.InvisibleButton("close", new(28 * u));
        var over = ImGui.IsItemHovered();
        Draw(draw, Cross, at, at + new Vector2(28 * u), over ? 1 : .85f);
        if (over && tip.Length > 0) Ui.Tip(tip);
        ImGui.PopStyleVar();
        return clicked;
    }
    // One of the square buttons at a window's side.
    public void Square(ImDrawListPtr draw, Vector2 center, float size, bool chosen, bool over)
    {
        var half = new Vector2(size / 2);
        Draw(draw, Tile, center - half, center + half);
        if (over && !chosen) draw.AddRectFilled(center - half * .86f, center + half * .86f, Ui.Rgb(0xffffff, .10f), 4 * Ui.Unit);
        if (chosen) Draw(draw, Ring, center - half * 36 / 32, center + half * 36 / 32);
    }
    public void Hover(ImDrawListPtr draw, Vector2 min, Vector2 max, float alpha = 1) => Draw(draw, Row, min, max, alpha);
    // A dark patch with soft edges, that text on the game stands on.
    public void Patch(ImDrawListPtr draw, Vector2 min, Vector2 max, float alpha = 1)
    {
        var u = Ui.Unit;
        for (var i = 0; i < 2; i++) Draw(draw, Note, min - new Vector2(5, 4) * u, max + new Vector2(5, 4) * u, alpha);
    }
    public void Field(ImDrawListPtr draw, Vector2 min, Vector2 max) => Draw(draw, Input, min, max);

    // Controls: ImGui does the work with its own drawing made invisible, the picture goes under or over it.
    private static void Clear(params ReadOnlySpan<ImGuiCol> colors) { foreach (var c in colors) ImGui.PushStyleColor(c, Vector4.Zero); }
    public bool Check(string label, ref bool value, bool some)
    {
        Clear(ImGuiCol.FrameBg, ImGuiCol.FrameBgHovered, ImGuiCol.FrameBgActive, ImGuiCol.CheckMark);
        var clicked = ImGui.Checkbox(label, ref value);
        ImGui.PopStyleColor(4);
        var draw = ImGui.GetWindowDrawList();
        float side = ImGui.GetFrameHeight(), half = 8.5f * Ui.Unit;
        var c = ImGui.GetItemRectMin() + new Vector2(side / 2);
        c = new(MathF.Round(c.X), MathF.Round(c.Y));
        Draw(draw, Box, c - new Vector2(half), c + new Vector2(half));
        if (ImGui.IsItemHovered()) draw.AddRectFilled(c - new Vector2(half * .7f), c + new Vector2(half * .7f), Ui.Rgb(0xffffff, .15f));
        if (value && !some) Draw(draw, Tick, c - new Vector2(half), c + new Vector2(half));
        else if (some) Draw(draw, Tick, c - new Vector2(half * .62f), c + new Vector2(half * .62f));
        return clicked;
    }
    public bool Radio(string label, bool chosen)
    {
        Clear(ImGuiCol.FrameBg, ImGuiCol.FrameBgHovered, ImGuiCol.FrameBgActive, ImGuiCol.CheckMark);
        var clicked = ImGui.RadioButton(label, chosen);
        ImGui.PopStyleColor(4);
        var draw = ImGui.GetWindowDrawList();
        var half = 8.5f * Ui.Unit;
        var c = ImGui.GetItemRectMin() + new Vector2(ImGui.GetFrameHeight() / 2);
        c = new(MathF.Round(c.X), MathF.Round(c.Y));
        Draw(draw, Circle, c - new Vector2(half), c + new Vector2(half));
        if (ImGui.IsItemHovered()) draw.AddCircleFilled(c, half * .75f, Ui.Rgb(0xffffff, .15f));
        if (chosen) Draw(draw, Dot, c - new Vector2(half), c + new Vector2(half));
        return clicked;
    }
    public bool Press(string label, bool small, bool chosen)
    {
        var u = Ui.Unit;
        var shown = label.IndexOf("##", StringComparison.Ordinal) is >= 0 and var cut ? label[..cut] : label;
        var pad = new Vector2(11 * u, ImGui.GetStyle().FramePadding.Y);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, pad);
        Clear(ImGuiCol.Button, ImGuiCol.ButtonHovered, ImGuiCol.ButtonActive, ImGuiCol.Text);
        var clicked = small ? ImGui.SmallButton(label) : ImGui.Button(label);
        ImGui.PopStyleColor(4);
        ImGui.PopStyleVar();
        Vector2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax();
        var draw = ImGui.GetWindowDrawList();
        // The picture has a shadow around it: it is a little larger than what can be clicked.
        var more = new Vector2(2, small ? 3.5f : 1) * u;
        if (chosen) Draw(draw, Chosen, min - more - new Vector2(0, 1.5f * u), max + more + new Vector2(0, 1.5f * u));
        else Draw(draw, Button, min - more, max + more + new Vector2(0, u));
        var over = ImGui.IsItemHovered();
        if (over) draw.AddRectFilled(min + new Vector2(2, small ? -1 : 2) * u, max + new Vector2(-2, small ? 1 : -2) * u, Ui.Rgb(0xffffff, ImGui.IsItemActive() ? .06f : .13f), 11 * u);
        var size = ImGui.CalcTextSize(shown);
        var at = (min + max - size) / 2;
        at = new(MathF.Round(at.X), MathF.Round(at.Y));
        // On the golden one the text has the dark edge the game gives its own.
        if (chosen || Light) foreach (var side in (ReadOnlySpan<Vector2>)[new(1, 0), new(-1, 0), new(0, 1), new(0, -1)]) draw.AddText(at + side, Ui.Rgb(chosen ? 0x4a3208u : 0u, chosen ? .75f : .4f), shown);
        draw.AddText(at, Ui.Rgb(0xffffff), shown);
        return clicked;
    }
    public bool Slide(string label, ref int value, int from, int to, string unit, ImGuiSliderFlags flags)
    {
        var u = Ui.Unit;
        ImGui.BeginGroup();
        var width = Math.Clamp(ImGui.GetContentRegionAvail().X - 58 * u - ImGui.CalcTextSize(label).X, 60 * u, 260 * u);
        ImGui.SetNextItemWidth(width);
        Clear(ImGuiCol.FrameBg, ImGuiCol.FrameBgHovered, ImGuiCol.FrameBgActive, ImGuiCol.SliderGrab, ImGuiCol.SliderGrabActive);
        var changed = ImGui.SliderInt("##" + label, ref value, from, to, " ", flags);
        ImGui.PopStyleColor(5);
        Vector2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax();
        var draw = ImGui.GetWindowDrawList();
        // Where ImGui has the grab, so that the knob is under the mouse.
        var room = max.X - min.X - 4;
        var grab = Math.Min(Math.Max(room / (to - from + 1), ImGui.GetStyle().GrabMinSize), room);
        var x = min.X + 2 + grab / 2 + (room - grab) * Math.Clamp((value - from) / (float)(to - from), 0, 1);
        var y = MathF.Round((min.Y + max.Y) / 2);
        Draw(draw, Track, new(min.X, y - 4 * u), new(max.X, y + 4 * u));
        Draw(draw, Filled, new(min.X, y - 3.5f * u), new(Math.Max(min.X + 4 * u, x), y + 3.5f * u));
        Draw(draw, Knob, new(x - 8 * u, y - 8.5f * u), new(x + 8 * u, y + 8.5f * u));
        ImGui.SameLine(0, 10 * u);
        var start = ImGui.GetCursorPosX();
        ImGui.TextUnformatted(value + unit);
        ImGui.SameLine(start + 46 * u);
        ImGui.TextUnformatted(label);
        ImGui.EndGroup();
        return changed;
    }
    public void Tip(string text)
    {
        var u = Ui.Unit;
        var pad = new Vector2(10, 7) * u;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, pad); ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, Vector4.Zero); ImGui.PushStyleColor(ImGuiCol.Text, HudView.Rgb(0xf2efe6));
        ImGui.BeginTooltip();
        var min = ImGui.GetWindowPos();
        var draw = ImGui.GetWindowDrawList();
        var size = ImGui.CalcTextSize(text) + 2 * pad;
        draw.PushClipRectFullScreen();
        draw.AddRectFilled(min + new Vector2(3 * u), min + size - new Vector2(3 * u), Ui.Rgb(0x14171c, .9f), 5 * u);
        Patch(draw, min + new Vector2(3 * u), min + size - new Vector2(3 * u));
        draw.PopClipRect();
        ImGui.TextUnformatted(text);
        ImGui.EndTooltip();
        ImGui.PopStyleColor(2); ImGui.PopStyleVar(2);
    }
}
