using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace SilverDasher;

// The overlay's 岛屿 page: the weather panel, then a row per FATE and CE, chains boxed together.
internal sealed class IslandView(Ui ui, DisplaySettings prefs, Action<string, int> send, Action<string> pick)
{
    private sealed class Motion { public float Y = float.NaN, Fill; public int Seen; }
    private readonly Dictionary<string, Motion> motions = [];
    private int drawn, visit;
    private string picked = "";
    private uint pickedColor;
    // Shares of name, trigger and state; dragging a line in the header moves them.
    private readonly float[] shares = [1.4f, 1.15f, 1.2f];
    private int held = -1;
    private float u, line;

    private static uint Tone(string state) => state switch
    {
        "ready" => 0x86efac, "waiting" or "soon" => 0xfde68a, "blocked" or "cooldown" => 0xfda4af, _ => 0xf4f4f5
    };
    private static float Size(string text) => ImGui.CalcTextSize(text).X;

    public void Draw(Exploration e, ScoutExtras extras, string error, bool copied)
    {
        (picked, pickedColor) = (extras.Picked, extras.PickedColor);
        ImGui.SetWindowFontScale(prefs.RowHeight / 28f);
        u = Ui.Unit; line = ImGui.GetTextLineHeight();
        try
        {
            var draw = ImGui.GetWindowDrawList();
            var at = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            var y = at.Y + Panel(draw, at, width, e) + 8 * u;
            var hint = e.Hint.Length > 0 ? e.Hint : e.Groups.Length == 0 ? "暂无进行中的活动" : "";
            if (error.Length > 0 && error != hint) { Ui.Text(draw, new(at.X + 6 * u, y), error, Ui.Rgb(Ui.Tint(0xffc257))); y += line + 6 * u; }
            if (hint.Length > 0) { Ui.Text(draw, new(at.X + 6 * u, y), hint, Ui.Rgb(Ui.Tint(0xf4f4f5))); y += line; }
            else y = List(draw, new(at.X, y), width, e);
            // Room to scroll the last row out from under the count in the corner.
            ImGui.SetCursorScreenPos(at);
            ImGui.Dummy(new(width, y - at.Y + (e.Clients >= 0 ? 8 * u : 0)));
            Corner(e, copied);
        }
        finally { ImGui.SetWindowFontScale(1); }
    }

    // Place and island, 分享, and the weather before, now, next and after that.
    private float Panel(ImDrawListPtr draw, Vector2 at, float width, Exploration e)
    {
        var head = 26 * u;
        var height = head + (e.Weather.Length > 0 ? 25 * u : 2 * u);
        draw.AddRectFilled(at, at + new Vector2(width, height), Ui.Ground(0x18181b, .85f), Ui.Round(8 * u));
        draw.AddRect(at, at + new Vector2(width, height), Skin.Now == null ? Ui.Rgb(0x3f3f46) : Ui.Ground(0x27272a), Ui.Round(8 * u), ImDrawFlags.None, Math.Max(1, u));
        var y = at.Y + (head - line) / 2 + u;
        var x = at.X + 10 * u;

        // The title opens the choice of island: it takes no room of its own.
        var title = e.Place + (e.Island > 0 ? $" · {e.Island} 号岛" : "");
        var wide = Size(title) + 16 * u;
        ImGui.SetCursorScreenPos(new(x - 5 * u, at.Y + 3 * u));
        if (ImGui.InvisibleButton("island-choice", new(wide + 8 * u, head - 4 * u))) ImGui.OpenPopup("island-menu");
        var hover = ImGui.IsItemHovered();
        if (hover) { draw.AddRectFilled(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), Ui.Rgb(0x3f3f46), 4 * u); Ui.Tip("选择岛屿"); }
        Ui.Text(draw, new(x, y), title, Ui.Rgb(0xffffff));
        var tick = new Vector2(x + wide - 7 * u, at.Y + head / 2 + 1.5f * u);
        draw.AddTriangleFilled(tick + new Vector2(-3.5f, -2) * u, tick + new Vector2(3.5f, -2) * u, tick + new Vector2(0, 2.5f) * u, Ui.Rgb(hover ? 0xffffffu : 0x71717au));
        x += wide + 10 * u;
        var share = e.Island > 0 ? Size("分享") + 12 * u : 0;
        var note = e.Island == 0 ? "当前岛屿未识别 · 区域汇总" : e.Manual > 0 && e.Manual != e.Auto ? "手动选择" + (e.Auto > 0 ? $"，你在 {e.Auto} 号岛" : "") : "";
        Ui.Text(draw, new(x, y), Ui.Fit(note, at.X + width - share - 18 * u - x), Ui.Rgb(0xa1a1aa));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 8) * u);
        if (ImGui.BeginPopup("island-menu"))
        {
            if (ImGui.Selectable(e.Auto > 0 ? $"自动识别（{e.Auto} 号岛）" : "自动识别", e.Manual == 0)) send("island", 0);
            foreach (var n in e.Islands) if (ImGui.Selectable($"{n} 号岛", n == e.Manual)) send("island", n);
            ImGui.Separator();
            if (ImGui.Selectable("立即刷新")) send("refresh", 0);
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();

        if (share > 0)
        {
            var from = new Vector2(at.X + width - 8 * u - share, at.Y + 4 * u);
            var size = new Vector2(share, line + 2 * u);
            ImGui.SetCursorScreenPos(from);
            var clicked = ImGui.InvisibleButton("share", size);
            var over = ImGui.IsItemHovered() && e.CanShare;
            if (clicked && e.CanShare) send("share", 0);
            if (over) draw.AddRectFilled(from, from + size, Ui.Rgb(0x3f3f46), 3 * u);
            draw.AddRect(from, from + size, Ui.Rgb(0x3f3f46), 3 * u);
            Ui.Text(draw, from + new Vector2(6 * u, u), "分享", Ui.Rgb(0x86efac, e.CanShare ? 1 : .4f));
        }

        var each = (width - 20 * u - 4 * u * (e.Weather.Length - 1)) / Math.Max(1, e.Weather.Length);
        for (var i = 0; i < e.Weather.Length; i++)
        {
            var slot = e.Weather[i];
            var min = new Vector2(at.X + 10 * u + i * (each + 4 * u), at.Y + head);
            var max = min + new Vector2(each, 20 * u);
            var now = slot.Kind == "current";
            var fade = slot.Kind == "previous" ? .5f : 1;
            if (now) draw.AddRectFilled(min, max, Ui.Rgb(0x3f3f46, .7f), 4 * u);
            var middle = (min.Y + max.Y) / 2;
            ui.GameIcon(draw, slot.Icon, new(min.X + 12 * u, middle), 17 * u, Ui.Rgb(0xffffff, fade));
            var time = slot.Time.Length > 0 ? Size(slot.Time) + 5 * u : 0;
            var name = Ui.Fit(slot.Name, max.X - time - min.X - 28 * u);
            Ui.Text(draw, new(min.X + 24 * u, middle - line / 2), name, Ui.Rgb(now ? 0xffffffu : 0xe4e4e7u, fade));
            if (time > 0) Ui.Text(draw, new(max.X - time, middle - line / 2), slot.Time, Ui.Rgb(0xa1a1aa));
            if (name != slot.Name && ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, max)) Ui.Tip(slot.Name);
        }
        return height;
    }

    private float List(ImDrawListPtr draw, Vector2 at, float width, Exploration e)
    {
        float row = 28 * u, rail = 20 * u, age = Math.Max(Size("上报"), Size("-000s")) + 14 * u;
        var free = Math.Max(120 * u, width - rail - age);
        var total = shares.Sum();
        var x = new float[5];
        x[0] = at.X + rail;
        for (var i = 0; i < 3; i++) x[i + 1] = x[i] + free * shares[i] / total;
        x[4] = at.X + width;

        draw.AddRectFilled(at, at + new Vector2(width, row), Ui.Ground(0x27272a), Ui.Round(5 * u), ImDrawFlags.RoundCornersTop);
        var names = new[] { "名称", "触发条件", "状态", "上报" };
        for (var i = 0; i < 4; i++)
        {
            var text = Ui.Fit(names[i], x[i + 1] - x[i] - 14 * u);
            Ui.Text(draw, new(i == 3 ? x[4] - 8 * u - Size(text) : x[i] + 7 * u, at.Y + (row - line) / 2), text, Ui.Rgb(0xd4d4d8));
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) held = -1;
        for (var i = 0; i < 2; i++)
        {
            ImGui.SetCursorScreenPos(new(x[i + 1] - 5 * u, at.Y));
            ImGui.InvisibleButton("column" + i, new(10 * u, row));
            if (ImGui.IsItemActivated()) held = i;
            var on = ImGui.IsItemHovered() || held == i;
            if (on) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
            if (held == i)
            {
                // Taken from one neighbour, given to the other; neither gets too narrow to read.
                var least = 60 * u * total / free;
                var move = Math.Clamp((ImGui.GetIO().MousePos.X - x[i + 1]) * total / free, Math.Min(0, least - shares[i]), Math.Max(0, shares[i + 1] - least));
                shares[i] += move; shares[i + 1] -= move;
            }
            draw.AddLine(new(x[i + 1], at.Y + row * .2f), new(x[i + 1], at.Y + row * .8f), Ui.Rgb(on ? 0xd4d4d8u : 0x71717au), Math.Max(1, u));
        }
        draw.AddLine(new(x[3], at.Y + row * .2f), new(x[3], at.Y + row * .8f), Ui.Rgb(0x71717a), Math.Max(1, u));

        drawn++;
        // Another island: its rows are in place at once, they don't glide over from the last one.
        if (visit != e.Island) { visit = e.Island; motions.Clear(); }
        var step = Math.Min(1, ImGui.GetIO().DeltaTime * 8);
        var y = row;
        var last = e.Groups.LastOrDefault(g => g.Lines.Length > 0)?.Lines[^1];
        foreach (var group in e.Groups)
        {
            if (e.Island == 0)
            {
                Vector2 a = at + new Vector2(0, y), b = a + new Vector2(width, row);
                draw.AddRectFilled(a, b, Ui.Ground(0x27272a, .75f));
                Ui.Text(draw, new(a.X + 8 * u, a.Y + (row - line) / 2), $"{group.Number} 号岛", Ui.Rgb(0xffffff));
                if (group.Lines.Length == 0) Ui.Text(draw, new(a.X + 16 * u + Size($"{group.Number} 号岛"), a.Y + (row - line) / 2), "暂无进行中的活动", Ui.Rgb(0xa1a1aa));
                y += row + u;
            }
            foreach (var item in group.Lines)
            {
                var boxed = item.Step.Length > 0;
                if (boxed && item.First) y += 3 * u;
                var key = group.Number + item.Key;
                if (!motions.TryGetValue(key, out var m)) motions[key] = m = new() { Fill = item.Fill };
                m.Seen = drawn;
                m.Y = float.IsNaN(m.Y) || Math.Abs(m.Y - y) < .5f ? y : m.Y + (y - m.Y) * step;
                m.Fill = Math.Abs(m.Fill - item.Fill) < .002f ? item.Fill : m.Fill + (item.Fill - m.Fill) * step;
                Row(draw, item, key, m.Fill, at + new Vector2(0, m.Y), new(width, row), x, boxed, ReferenceEquals(item, last));
                y += row + (boxed && !item.Last ? 0 : u);
                if (boxed && item.Last) y += 3 * u;
            }
        }
        if (drawn % 600 == 0) foreach (var key in motions.Where(p => drawn - p.Value.Seen > 300).Select(p => p.Key).ToArray()) motions.Remove(key);
        return at.Y + y;
    }

    private void Row(ImDrawListPtr draw, IslandLine item, string id, float fill, Vector2 min, Vector2 size, float[] x, bool boxed, bool last)
    {
        var max = min + size;
        float top = ImGui.GetWindowPos().Y, bottom = top + ImGui.GetWindowHeight();
        if (max.Y < top || min.Y > bottom) return;
        if (item.HasMob)
        {
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton("row" + id, size)) pick(item.Key);
            if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }
        var over = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(min, max);
        // A chain is one box: round where it begins and ends.
        var corners = !boxed ? last ? ImDrawFlags.RoundCornersBottom : ImDrawFlags.RoundCornersNone :
            item.First ? ImDrawFlags.RoundCornersTop : item.Last ? ImDrawFlags.RoundCornersBottom : ImDrawFlags.RoundCornersNone;
        var round = Ui.Round(4 * u);
        draw.AddRectFilled(min, max, Ui.Ground(0x18181b), round, corners);
        if (item.State == "active")
        {
            if (item.Ce) draw.AddRectFilled(min, max, Ui.Rgb(item.Color, .25f), round, corners);
            Ui.Bar(draw, min, max, fill, item.Color, round, corners);
        }
        if (over && Skin.Now is { } game) game.Hover(draw, min, max, .7f);
        else if (over) draw.AddRectFilled(min, max, Ui.Rgb(0xffffff, .06f), round, corners);
        var thin = Math.Max(1, u);
        if (boxed)
        {
            var edge = Ui.Rgb(0x71717a);
            // Only the outer sides of the box; a faint line between its rows.
            draw.PushClipRect(new(min.X - 1, item.First ? min.Y - 1 : min.Y), new(max.X + 1, item.Last ? max.Y + 1 : max.Y), true);
            draw.AddRect(min - new Vector2(0, item.First ? 0 : 10 * u), max + new Vector2(0, item.Last ? 0 : 10 * u), edge, round, ImDrawFlags.RoundCornersAll, thin);
            draw.PopClipRect();
            if (!item.Last) draw.AddLine(new(min.X + thin, max.Y), new(max.X - thin, max.Y), Ui.Rgb(0x71717a, .35f), thin);

            var center = new Vector2(min.X + 10 * u, (min.Y + max.Y) / 2);
            draw.AddLine(new(center.X, item.First ? center.Y : min.Y), new(center.X, item.Last ? center.Y : max.Y), Ui.Rgb(0x52525b), 2 * u);
            if (item.Step == "current")
            {
                var tone = item.State switch { "active" => 0x7dd3fcu, "unknown" => 0xa1a1aau, _ => Tone(item.State) };
                draw.AddCircleFilled(center, 7 * u, Ui.Rgb(tone, .35f), 24); draw.AddCircleFilled(center, 5 * u, Ui.Rgb(tone), 24);
            }
            else if (item.Step == "done") draw.AddCircleFilled(center, 4 * u, Ui.Rgb(0xa1a1aa), 24);
            else { draw.AddCircleFilled(center, 4 * u, Ui.Rgb(0x71717a), 24); draw.AddCircleFilled(center, 2.2f * u, Ui.Rgb(0x18181b), 24); }
        }
        else if (!last) draw.AddLine(new(min.X, max.Y), new(max.X, max.Y), Ui.Rgb(0x71717a, .35f), thin);

        var y = (min.Y + max.Y - line) / 2;
        var mouse = ImGui.GetIO().MousePos.X;
        var tip = "";
        float Put(string text, float from, float to, uint color, string more = "")
        {
            var fit = Ui.Fit(text, to - from);
            Ui.Text(draw, new(from, y), fit, Ui.Rgb(color));
            if (over && mouse >= from && mouse < to && (fit != text || more.Length > 0)) tip = more.Length > 0 ? text + "\n" + more : text;
            return from + Size(fit);
        }
        var pad = 7 * u;
        ui.GameIcon(draw, item.Icon, new(x[0] + pad + 9 * u, (min.Y + max.Y) / 2), 19 * u, Ui.Rgb(0xffffff));
        Put(item.Name, x[0] + pad + 23 * u, x[1] - pad, 0xffffff);
        if (item.Kills >= 0)
        {
            // Always shown: the mob's name gives way first.
            var count = item.Kills + "只";
            var end = Put(item.Trigger, x[1] + pad, x[2] - pad - Size(count) - 5 * u, 0xd4d4d8, item.KillsTip);
            Ui.Text(draw, new(end + 5 * u, y), count, Ui.Rgb(0xfde68a));
            if (over && mouse >= end && mouse < x[2]) tip = item.KillsTip;
        }
        else Put(item.Trigger, x[1] + pad, x[2] - pad, 0xd4d4d8);
        var state = x[2] + pad;
        if (item.Spawned)
        {
            var wide = Size("已刷新") + 8 * u;
            draw.AddRectFilled(new(state, y - .5f * u), new(state + wide, y + line + .5f * u), Ui.Rgb(0x164e63), 3 * u);
            Ui.Text(draw, new(state + 4 * u, y), "已刷新", Ui.Rgb(0xcffafe));
            state += wide + 5 * u;
        }
        Put(item.Text, state, x[3] - pad, item.State == "active" ? 0xffffff : Tone(item.State));
        Ui.Text(draw, new(x[4] - 8 * u - Size(item.Age), y), item.Age, Ui.Rgb(0xd4d4d8));
        if (item.HasMob && item.Key == picked)
        {
            // In the color of the mob's areas on the map.
            draw.AddRect(min + new Vector2(u), max - new Vector2(u), Ui.Rgb(0xffffff, .85f), round, corners, 3 * u);
            draw.AddRect(min + new Vector2(u), max - new Vector2(u), Ui.Rgb(pickedColor), round, corners, 1.8f * u);
        }
        if (over && item.HasMob && mouse >= x[1] && mouse < x[2])
        {
            var how = item.Key == picked ? "再点一次取消地图标记" : "点击后在地图上标出触发怪的位置";
            tip = tip.Length > 0 ? tip + "\n" + how : how;
        }
        if (tip.Length > 0) Ui.Tip(tip);
    }

    // Over the page, not part of what scrolls: who reports here, and that the text was copied.
    private void Corner(Exploration e, bool copied)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 min = ImGui.GetWindowPos(), max = min + ImGui.GetWindowSize();
        if (e.Clients >= 0)
        {
            var text = e.Clients.ToString();
            var to = max - new Vector2(12 * u, 3 * u);
            var from = to - new Vector2(Size(text) + 21 * u, line + 2 * u);
            draw.AddRectFilled(from, to, Ui.Ground(0x18181b, .9f), 4 * u);
            draw.AddCircleFilled(new(from.X + 8 * u, (from.Y + to.Y) / 2), 3 * u, Ui.Rgb(0x34d399));
            Ui.Text(draw, from + new Vector2(16 * u, u), text, Ui.Rgb(0x6ee7b7));
            if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(from, to)) Ui.Tip("最近 10 分钟内向这座岛上报过数据的不同客户端");
        }
        if (!copied) return;
        var note = ImGui.CalcTextSize("已复制分享文字");
        var center = new Vector2((min.X + max.X) / 2, min.Y + 14 * u);
        var half = note / 2 + new Vector2(10, 4) * u;
        draw.AddRectFilled(center - half, center + half, Ui.Rgb(0x27272a), 6 * u);
        draw.AddRect(center - half, center + half, Ui.Rgb(0x52525b), 6 * u);
        Ui.Text(draw, center - note / 2, "已复制分享文字", Ui.Rgb(0xfafafa));
    }
}
