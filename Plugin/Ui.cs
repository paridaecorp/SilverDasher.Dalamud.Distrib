using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;

namespace SilverDasher;

// The overlay's look for ImGui: its colors, rounded controls, icons and badges.
internal sealed class Ui(ITextureProvider textures)
{
    // One of the overlay's pixels: its 12 px text is as tall as Dalamud's own font at 17.
    public static float Unit => ImGui.GetFontSize() / 17;
    public static uint Rgb(uint hex, float alpha = 1) => HudView.U32(hex, alpha * ImGui.GetStyle().Alpha);

    public static void PushTheme()
    {
        var u = Unit;
        void Color(ImGuiCol target, uint hex, float alpha = 1) => ImGui.PushStyleColor(target, HudView.Rgb(hex, alpha));
        Color(ImGuiCol.Text, 0xf4f4f5); Color(ImGuiCol.TextDisabled, 0xa1a1aa);
        Color(ImGuiCol.Button, 0x27272a); Color(ImGuiCol.ButtonHovered, 0x3f3f46); Color(ImGuiCol.ButtonActive, 0x52525b);
        Color(ImGuiCol.FrameBg, 0x27272a); Color(ImGuiCol.FrameBgHovered, 0x3f3f46); Color(ImGuiCol.FrameBgActive, 0x3f3f46);
        Color(ImGuiCol.CheckMark, 0x22c55e); Color(ImGuiCol.SliderGrab, 0x16a34a); Color(ImGuiCol.SliderGrabActive, 0x22c55e);
        Color(ImGuiCol.Header, 0x27272a); Color(ImGuiCol.HeaderHovered, 0x3f3f46); Color(ImGuiCol.HeaderActive, 0x3f3f46);
        Color(ImGuiCol.Separator, 0x3f3f46); Color(ImGuiCol.Border, 0x52525b); Color(ImGuiCol.PopupBg, 0x18181b, .97f);
        Color(ImGuiCol.TableHeaderBg, 0x27272a); Color(ImGuiCol.TableBorderLight, 0x3f3f46); Color(ImGuiCol.TableBorderStrong, 0x3f3f46);
        Color(ImGuiCol.ScrollbarBg, 0, 0); Color(ImGuiCol.ScrollbarGrab, 0xffffff, .12f); Color(ImGuiCol.ScrollbarGrabHovered, 0xffffff, .22f); Color(ImGuiCol.ScrollbarGrabActive, 0xffffff, .3f);
        Color(ImGuiCol.ResizeGrip, 0, 0); Color(ImGuiCol.ResizeGripHovered, 0xffffff, .25f); Color(ImGuiCol.ResizeGripActive, 0xffffff, .4f);
        if (Skin.Now != null)
        {
            // The same colors again, as the game has them: nothing more to pop than before.
            void Again(ImGuiCol target, uint hex, float alpha = 1) { ref var c = ref ImGui.GetStyle().Colors[(int)target]; c = HudView.Rgb(hex, alpha); }
            Again(ImGuiCol.Text, 0xf2efe6); Again(ImGuiCol.TextDisabled, 0xb0aca0);
            Again(ImGuiCol.Button, 0x4a4a4a); Again(ImGuiCol.ButtonHovered, 0x5e5e5e); Again(ImGuiCol.ButtonActive, 0x6a6a6a);
            Again(ImGuiCol.FrameBg, 0, .35f); Again(ImGuiCol.FrameBgHovered, 0, .45f); Again(ImGuiCol.FrameBgActive, 0, .5f);
            Again(ImGuiCol.CheckMark, 0xffc83c); Again(ImGuiCol.SliderGrab, 0xb8b8b8); Again(ImGuiCol.SliderGrabActive, 0xe0e0e0);
            Again(ImGuiCol.Header, 0xc8a96a, .35f); Again(ImGuiCol.HeaderHovered, 0xc8a96a, .28f); Again(ImGuiCol.HeaderActive, 0xc8a96a, .45f);
            Again(ImGuiCol.Separator, 0x8a8578, .45f); Again(ImGuiCol.Border, 0x8a744c); Again(ImGuiCol.PopupBg, 0x2a2a2b, .97f);
            Again(ImGuiCol.TableBorderLight, 0x8a8578, .35f); Again(ImGuiCol.TableBorderStrong, 0x8a8578, .45f);
            if (Skin.Now.Light)
            {
                Again(ImGuiCol.PopupBg, Skin.Now.Ground, .98f); Again(ImGuiCol.Separator, 0, .28f); Again(ImGuiCol.TableBorderLight, 0, .2f); Again(ImGuiCol.TableBorderStrong, 0, .28f);
                Again(ImGuiCol.Button, 0, .14f); Again(ImGuiCol.ButtonHovered, 0, .22f); Again(ImGuiCol.ButtonActive, 0, .3f);
                Again(ImGuiCol.FrameBg, 0, .10f); Again(ImGuiCol.FrameBgHovered, 0, .15f); Again(ImGuiCol.FrameBgActive, 0, .15f);
            }
            Again(ImGuiCol.ScrollbarGrab, 0x9a9a9a, .6f); Again(ImGuiCol.ScrollbarGrabHovered, 0xb8b8b8, .8f); Again(ImGuiCol.ScrollbarGrabActive, 0xd0d0d0, .9f);
        }
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4 * u); ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 4 * u); ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8 * u);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 8 * u); ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 4 * u); ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 4 * u);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(7, 3) * u); ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 6) * u);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f); ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
    }
    public static void PopTheme() { ImGui.PopStyleVar(10); ImGui.PopStyleColor(27); }

    // An icon bundled with the plugin (Assets).
    public IDalamudTextureWrap? Art(string name) =>
        textures.GetFromManifestResource(typeof(Ui).Assembly, "SilverDasher." + name).TryGetWrap(out var image, out _) ? image : null;
    public void Icon(ImDrawListPtr draw, string name, Vector2 center, float size, uint tint = 0xffffffff)
    {
        if (Art(name) is { } image) draw.AddImage(image.Handle, center - new Vector2(size / 2), center + new Vector2(size / 2), Vector2.Zero, Vector2.One, tint);
    }

    // One of the game's own icons.
    public void GameIcon(ImDrawListPtr draw, int id, Vector2 center, float size, uint tint)
    {
        if (id > 0 && textures.TryGetFromGameIcon(new GameIconLookup((uint)id), out var shared) && shared.TryGetWrap(out var image, out _))
            draw.AddImage(image.Handle, center - new Vector2(size / 2), center + new Vector2(size / 2), Vector2.Zero, Vector2.One, tint);
    }
    // The part of a row that is filled, a little darker towards its end. Clipped instead of
    // shortened, so the rounded corners stay in place.
    public static void Bar(ImDrawListPtr draw, Vector2 min, Vector2 max, float fill, uint color, float round, ImDrawFlags corners)
    {
        if (fill <= .002f) return;
        var end = min.X + (max.X - min.X) * fill;
        var dark = (uint)((color >> 16 & 255) * .8f) << 16 | (uint)((color >> 8 & 255) * .8f) << 8 | (uint)((color & 255) * .8f);
        draw.PushClipRect(min, new(end, max.Y), true);
        if (Skin.Now != null)
        {
            // Like the game's gauges: the color a little deeper, light along the upper half, a bright end.
            draw.AddRectFilled(min, max, Rgb(dark, .55f), round, corners);
            uint light = Rgb(0xffffff, .16f), none = Rgb(0xffffff, 0);
            draw.AddRectFilledMultiColor(min, new(max.X, (min.Y + max.Y) / 2), light, light, none, none);
            if (fill < .998f) draw.AddRectFilled(new(end - Math.Max(1, 1.5f * Unit), min.Y), new(end, max.Y), Rgb(0xffffff, .45f));
            draw.PopClipRect();
            return;
        }
        var first = draw.VtxBuffer.Size;
        draw.AddRectFilled(min, max, Rgb(color, .6f), round, corners);
        ImGuiP.ShadeVertsLinearColorGradientKeepAlpha(draw, first, draw.VtxBuffer.Size, min, new(end, min.Y), Rgb(color), Rgb(dark));
        draw.PopClipRect();
    }

    public static string Fit(string text, float width)
    {
        if (width <= 0) return "";
        if (ImGui.CalcTextSize(text).X <= width) return text;
        while (text.Length > 1 && ImGui.CalcTextSize(text + "…").X > width) text = text[..^1];
        return text + "…";
    }
    // While the window's ground is faded: how much is left of the dark surfaces on it,
    // and how strong the shadow is that keeps the text readable on the game instead.
    public static float Surface = 1, Shadow;
    // In the game's look the window itself is the ground: the surfaces on it only darken it.
    // On a light theme it is a dark board, so that white text and the colored bars are readable on it.
    public static uint Ground(uint hex, float alpha = 1)
    {
        if (Skin.Now is not { } skin) return Rgb(hex, alpha * Surface);
        return skin.Light ? Rgb(skin.Board, alpha * Surface * (hex == 0x27272a ? 1 : .92f)) : Rgb(0, alpha * Surface * (hex == 0x27272a ? .38f : .22f));
    }
    // How much text stands on a light window: 0 on dark ones, on the boards, and on the game map.
    public static float Paper;
    public static uint Tint(uint hex)
    {
        if (Paper <= 0 || Skin.Now is not { Light: true } skin) return hex;
        var dark = skin.Darken(hex);
        uint Mix(int shift) => (uint)MathF.Round(float.Lerp(hex >> shift & 255, dark >> shift & 255, Paper)) << shift;
        return Mix(16) | Mix(8) | Mix(0);
    }
    // The game's corners are less round.
    public static float Round(float size) => Skin.Now == null ? size : Math.Min(size, 3 * Unit);
    public static Vector4 Accent => Skin.Now == null ? new(.30f, .90f, .69f, 1) : HudView.Rgb(Tint(Skin.Gold));

    public static bool Check(string label, ref bool value, bool some = false)
    {
        bool clicked;
        if (Skin.Now is { } skin) clicked = skin.Check(label, ref value, some);
        else
        {
            ImGuiP.PushItemFlag(ImGuiItemFlags.MixedValue, some);
            clicked = ImGui.Checkbox(label, ref value);
            ImGuiP.PopItemFlag();
        }
        if (Shadow > .01f) Label(label);
        return clicked;
    }
    // ImGui's own text, with the shadow while the window is faded.
    public static void Say(string text) => Say(text, ImGui.GetColorU32(ImGuiCol.Text));
    public static void Dim(string text) => Say(text, ImGui.GetColorU32(ImGuiCol.TextDisabled));
    public static void Say(Vector4 color, string text) => Say(text, ImGui.GetColorU32(color));
    private static void Say(string text, uint color)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
        if (Shadow > .01f) Text(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin(), text, color);
    }
    public static bool Radio(string label, bool chosen)
    {
        var clicked = Skin.Now is { } skin ? skin.Radio(label, chosen) : ImGui.RadioButton(label, chosen);
        if (Shadow > .01f) Label(label);
        return clicked;
    }
    // The text beside a box or circle again, with its shadow.
    private static void Label(string label)
    {
        var shown = label.IndexOf("##", StringComparison.Ordinal) is >= 0 and var cut ? label[..cut] : label;
        var from = new Vector2(ImGui.GetItemRectMin().X + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X, ImGui.GetItemRectMin().Y + ImGui.GetStyle().FramePadding.Y);
        Text(ImGui.GetWindowDrawList(), from, shown, ImGui.GetColorU32(ImGuiCol.Text));
    }
    public static bool Press(string label, bool small = false, bool chosen = false)
    {
        if (Skin.Now is { } skin) return skin.Press(label, small, chosen);
        if (chosen) ImGui.PushStyleColor(ImGuiCol.Button, HudView.Rgb(0x16a34a));
        var clicked = small ? ImGui.SmallButton(label) : ImGui.Button(label);
        if (chosen) ImGui.PopStyleColor();
        return clicked;
    }
    public static bool Slide(string label, ref int value, int from, int to, string unit = "", ImGuiSliderFlags flags = ImGuiSliderFlags.None) => Skin.Now is { } skin
        ? skin.Slide(label, ref value, from, to, unit, flags) : ImGui.SliderInt(label, ref value, from, to, "%d" + unit.Replace("%", "%%"), flags);
    // On whole pixels: between them the letters blur.
    public static void Text(ImDrawListPtr draw, Vector2 at, string text, uint color)
    {
        at = new(MathF.Round(at.X), MathF.Round(at.Y));
        // Dark text stands on a light badge and needs none.
        if (Shadow > .01f && (color >> 8 & 255) > 90)
        {
            var dark = Rgb(0, .85f * Shadow * (color >> 24) / 255);
            draw.AddText(at + new Vector2(1, 1), dark, text); draw.AddText(at + new Vector2(-1, 0), dark, text); draw.AddText(at + new Vector2(0, -1), dark, text);
        }
        draw.AddText(at, color, text);
    }
    private static (uint Border, uint Back, uint Text) BadgeColors(string rank) => rank switch
    {
        "B" => (0x3b82f6, 0x1e3a8a, 0xdbeafe), "A" => (0x22c55e, 0x14532d, 0xdcfce7), "S" => (0xeab308, 0x713f12, 0xfef9c3),
        "SS" => (0xef4444, 0x7f1d1d, 0xfee2e2), _ => (0x52525b, 0x27272a, 0xd4d4d8)
    };
    public static float Badge(ImDrawListPtr draw, Vector2 at, string text, string rank)
    {
        var u = Unit;
        var size = ImGui.CalcTextSize(text) + new Vector2(10 * u, 1 * u);
        var (border, back, color) = BadgeColors(rank);
        draw.AddRectFilled(at, at + size, Rgb(back), 4 * u);
        draw.AddRect(at, at + size, Rgb(border), 4 * u, ImDrawFlags.None, Math.Max(1, u));
        Text(draw, at + new Vector2(5 * u, .5f * u), text, Rgb(color));
        return size.X;
    }

    // Red from 100 people up, over orange to yellow at 40, then to the green of the check mark.
    public float Queue(ImDrawListPtr draw, Vector2 at, Entry e, bool measure = false)
    {
        if (e.Queue < 0) return 0;
        var u = Unit;
        var text = e.Queue == 0 ? "" : e.Queue.ToString();
        var size = new Vector2(e.Queue == 0 ? 20 * u : ImGui.CalcTextSize(text).X + 10 * u, ImGui.GetTextLineHeight() + 1 * u);
        if (measure) return size.X;
        float n = Math.Min(100, e.Queue), part = n <= 40 ? n / 40 : (n - 40) / 60;
        var (hue, light) = n <= 40 ? (135 - 85 * part, .30f + .18f * part) : (50 - 50 * part, .48f - .06f * part);
        draw.AddRectFilled(at, at + size, ImGui.GetColorU32(Hsl(hue, .85f, light)), 4 * u);
        draw.AddRect(at, at + size, Rgb(0xffffff, .6f), 4 * u);
        if (e.Queue == 0) Icon(draw, "bi-check-lg", at + size / 2, 15 * u);
        else Text(draw, at + new Vector2(5 * u, .5f * u), text, hue is > 22 and < 95 ? Rgb(0x18181b) : Rgb(0xffffff));
        return size.X;
    }
    private static Vector4 Hsl(float hue, float s, float l)
    {
        float Channel(float n) { var k = (n + hue / 30) % 12; return l - s * Math.Min(l, 1 - l) * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1)); }
        return new(Channel(0), Channel(8), Channel(4), 1);
    }
    // The overlay's direction arrow; angle 0 points up.
    public static void Arrow(ImDrawListPtr draw, Vector2 center, float size, float angle, uint color)
    {
        var (sin, cos) = MathF.SinCos(angle);
        Vector2 At(float x, float y) { var p = new Vector2(x - 12, y - 12) * size / 24; return center + new Vector2(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos); }
        draw.AddTriangleFilled(At(12, 2), At(19, 21), At(12, 16), color);
        draw.AddTriangleFilled(At(12, 2), At(12, 16), At(5, 21), color);
    }
    public static void Tip(string text)
    {
        if (Skin.Now is { } skin) { skin.Tip(text); return; }
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 5) * Unit);
        ImGui.SetTooltip(text);
        ImGui.PopStyleVar();
    }
}
