using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace SilverDasher;

// The overlay's home and history lists: one colored row per hunt, FATE or CE.
internal sealed class LiveView(Ui ui, DisplaySettings prefs)
{
    public static readonly (string Id, string Name)[] Columns =
    [
        ("icon", "图标"), ("world", "区服 / 岛号"), ("rank", "类型 / 等阶"), ("name", "名称"), ("map", "地图"),
        ("coords", "坐标"), ("crystal", "最近的水晶"), ("status", "状态"), ("age", "距上次更新")
    ];
    private sealed class Motion { public float Y = float.NaN, Fill, Alpha; public int Seen; }
    private readonly Dictionary<string, Motion> motions = [];
    private int drawn;

    // Returns what was clicked: a row to open, or one to take away.
    public (Entry? Open, string Dismiss) Draw(Entry[] rows, bool past, string selected, long now)
    {
        var u = Ui.Unit * prefs.RowHeight / 28f;
        ImGui.SetWindowFontScale(prefs.RowHeight / 28f);
        try { return Rows(rows, past, selected, now, u); }
        finally { ImGui.SetWindowFontScale(1); }
    }

    private (Entry?, string) Rows(Entry[] rows, bool past, string selected, long now, float u)
    {
        (Entry? Open, string Dismiss) result = (null, "");
        float gap = 8 * u, height = 28 * u, line = ImGui.GetTextLineHeight(), close = past ? 0 : 28 * u;
        float Max(Func<Entry, float> width) => rows.Length == 0 ? 0 : rows.Max(width);
        float Size(string text) => ImGui.CalcTextSize(text).X;
        string Status(Entry e) => past ? $"{e.Reason}时间 {DateTimeOffset.FromUnixTimeMilliseconds(e.Ended).LocalDateTime:HH:mm:ss}" : e.Status(now);
        var shown = Columns.Select(c => c.Id).Where(c => !prefs.HiddenColumns.Contains(c) && !(past && c == "age")).ToArray();
        // Fixed columns take what their widest text needs; name, map and aetheryte share the rest.
        (float Fixed, float Least, float Share) Track(string c) => c switch
        {
            "icon" => (20 * u, 0, 0), "world" => (Max(e => Size(e.Where)), 0, 0), "rank" => (Size("FATE") + 11 * u, 0, 0),
            "name" => (0, 56 * u, 1.2f), "map" => (0, 40 * u, 1), "coords" => (Max(e => Size(e.Coords == "" ? "-" : e.Coords)), 0, 0), "crystal" => (0, 40 * u, 1),
            "status" => (Max(e => Size(Status(e)) + (e.Queue >= 0 && !past ? ui.Queue(default, default, e, true) + 5 * u : 0) + 1), 0, 0), _ => (Math.Max(Size("-00s"), Max(e => Size(Age(e, now)))), 0, 0)
        };
        var tracks = shown.Select(Track).ToArray();
        var need = tracks.Sum(t => t.Fixed + t.Least) + gap * shown.Length + close + 4 * u;
        var width = Math.Max(need, ImGui.GetContentRegionAvail().X);
        var spare = width - need;
        var shares = tracks.Sum(t => t.Share);
        // Equal shares, as a grid does it: the minimum counts towards the share.
        var free = spare + tracks.Sum(t => t.Least);
        var cells = tracks.Select(t => t.Share == 0 ? t.Fixed : Math.Max(t.Least, free * t.Share / shares)).ToArray();
        if (cells.Sum() > tracks.Sum(t => t.Fixed) + free + .5f && shares > 0) cells = tracks.Select(t => t.Share == 0 ? t.Fixed : t.Least + spare * t.Share / shares).ToArray();

        var origin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var step = ImGui.GetIO().DeltaTime * 8;
        drawn++;
        for (var i = 0; i < rows.Length; i++)
        {
            var e = rows[i];
            var key = (past ? "past" : "") + e.Id + (past ? e.Ended : 0);
            if (!motions.TryGetValue(key, out var m)) motions[key] = m = new() { Fill = e.Fill(now), Alpha = drawn == 1 || past ? 1 : 0 };
            m.Seen = drawn;
            // Rows glide to a new place, bars to a new value, as on the overlay.
            var goal = i * (height + u);
            m.Y = float.IsNaN(m.Y) ? goal : Glide(m.Y, goal, step);
            m.Fill = Glide(m.Fill, e.Fill(now), step); m.Alpha = Glide(m.Alpha, 1, step);
            var min = origin + new Vector2((1 - m.Alpha) * -30 * u, m.Y);
            var max = min + new Vector2(width, height);
            ImGui.SetCursorScreenPos(min);
            ImGui.PushID(key);
            var clicked = ImGui.InvisibleButton("row", new(width, height));
            ImGui.SetItemAllowOverlap();
            var hover = !past && ImGui.IsItemHovered();
            var over = ImGui.IsItemHovered();
            if (max.Y < ImGui.GetWindowPos().Y || min.Y > ImGui.GetWindowPos().Y + ImGui.GetWindowHeight()) { ImGui.PopID(); continue; }
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * Math.Max(.05f, m.Alpha));
            var corners = (i == 0 ? ImDrawFlags.RoundCornersTop : 0) | (i == rows.Length - 1 ? ImDrawFlags.RoundCornersBottom : 0);
            if (corners == 0) corners = ImDrawFlags.RoundCornersNone;
            var round = Ui.Round(8 * u);
            draw.AddRectFilled(min, max, Ui.Ground(0x18181b), round, corners);
            if (!past)
            {
                if (e.Kind == "ce") draw.AddRectFilled(min, max, Ui.Rgb(e.Color, .25f), round, corners);
                if (e.Kind == "h" && e.Finished) draw.AddRectFilled(min, max, Ui.Rgb(0xdc2626, .25f), round, corners);
                Ui.Bar(draw, min, max, m.Fill, e.Color, round, corners);
                if (hover && Skin.Now is { } game) game.Hover(draw, min, max);
                else if (hover) { draw.AddRectFilled(min, max, Ui.Rgb(0xffffff, .10f), round, corners); draw.AddRect(min, max, Ui.Rgb(0xffffff, .45f), round, corners); }
                if (e.Id == selected) draw.AddRect(min + new Vector2(2 * u), max - new Vector2(2 * u), Ui.Rgb(0xd9b36a), 5 * u, ImDrawFlags.RoundCornersAll, Math.Max(1, 1.2f * u));
            }
            if (i < rows.Length - 1) draw.AddLine(new(min.X, max.Y), new(max.X, max.Y), Skin.Now == null ? Ui.Rgb(0x3f3f46) : Ui.Ground(0x27272a), u);

            float x = min.X + gap, y = min.Y + (height - line) / 2;
            float thanksFrom = 0, thanksTo = 0;
            var thanks = past || e.Finished || e.Thanks.Length == 0 || now / 1000 % 12 < 8 ? "" : $"感谢 {e.Thanks[now / 12000 % e.Thanks.Length]} 触发";
            var tip = "";
            for (var c = 0; c < shown.Length; c++)
            {
                var cell = cells[c];
                var id = shown[c];
                var mouse = ImGui.GetIO().MousePos.X;
                void Put(string text, uint color)
                {
                    var fit = Ui.Fit(text, cell + 1);
                    Ui.Text(draw, new(x, y), fit, Ui.Rgb(color));
                    if (fit != text && over && mouse >= x && mouse < x + cell) tip = text;
                }
                var covered = thanks != "" && id is "coords" or "crystal" or "status" && thanks != "";
                if (covered) { if (thanksFrom == 0) thanksFrom = x; thanksTo = x + cell; x += cell + gap; continue; }
                switch (id)
                {
                    case "icon": ui.Icon(draw, IconOf(e), new(x + cell / 2, min.Y + height / 2), 20 * u); break;
                    case "world": Put(e.Where, 0xf4f4f5); break;
                    case "rank": Ui.Badge(draw, new(x, y - .5f * u), e.Badge, e.Class); break;
                    case "name": Put(e.Name, 0xffffff); break;
                    case "map": Put(e.Place, 0xf4f4f5); break;
                    case "coords": Put(e.Coords == "" ? "-" : e.Coords, 0xf4f4f5); break;
                    case "crystal": Put(e.Crystal == "" ? "-" : e.Crystal, 0xf4f4f5); break;
                    case "status":
                        var status = Status(e);
                        Put(status, 0xffffff);
                        if (e.Queue >= 0 && !past)
                        {
                            var at = new Vector2(x + Size(status) + 6 * u, y - .5f * u);
                            var size = ui.Queue(draw, at, e);
                            if (over && mouse >= at.X && mouse < at.X + size) tip = e.QueueText;
                        }
                        break;
                    case "age": var age = Age(e, now); Ui.Text(draw, new(x + cell - Size(age), y), age, Ui.Rgb(0xd4d4d8)); break;
                }
                x += cell + gap;
            }
            if (thanksTo > 0)
            {
                // Too long for the space: it moves back and forth.
                var excess = Size(thanks) - (thanksTo - thanksFrom);
                var shift = excess <= 0 ? 0 : excess * Math.Clamp((float)(now % 12000 - 8800) / 2400, 0, 1);
                draw.PushClipRect(new(thanksFrom, min.Y), new(thanksTo, max.Y), true);
                Ui.Text(draw, new(thanksFrom - shift, y), thanks, Ui.Rgb(0xfde68a));
                draw.PopClipRect();
            }
            if (!past)
            {
                var center = new Vector2(max.X - 16 * u, min.Y + height / 2);
                ImGui.SetCursorScreenPos(center - new Vector2(12 * u));
                if (ImGui.InvisibleButton("close", new(24 * u))) { result.Dismiss = e.Id; clicked = false; }
                var on = ImGui.IsItemHovered();
                if (on) { draw.AddRectFilled(center - new Vector2(11 * u), center + new Vector2(11 * u), Ui.Rgb(0x3f3f46), 4 * u); tip = "移除"; }
                ui.Icon(draw, "bi-x", center, 26 * u, Ui.Rgb(on ? 0xffffffu : 0xd4d4d8u));
                if (clicked) result.Open = e;
            }
            if (tip.Length > 0) Ui.Tip(tip);
            ImGui.PopStyleVar();
            ImGui.PopID();
        }
        if (drawn % 600 == 0) foreach (var key in motions.Where(p => drawn - p.Value.Seen > 300).Select(p => p.Key).ToArray()) motions.Remove(key);
        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(new(width, Math.Max(0, rows.Length * (height + u) - u)));
        return result;
    }
    private static float Glide(float from, float to, float step) => Math.Abs(to - from) < .002f ? to : from + (to - from) * Math.Min(1, step);
    private static string Age(Entry e, long now) => $"-{Math.Max(0, now - e.At) / 1000}s";
    public static string IconOf(Entry e) => e.Kind != "h" ? "fate" : e.Rank switch { "B" => "h1", "A" => "h2", "S" => "h4", "SSMinion" => "h5", "SS" => "h6", _ => "mobhunt" };

    // One line at the bottom of the pages that have no list, for ten seconds.
    public static bool Fresh(Entry? e, long now) => e != null && now - e.At is >= 0 and < 10000;
    public static void Notice(Entry e, float width)
    {
        var u = Ui.Unit;
        var draw = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, 28 * u);
        draw.AddRectFilled(min, min + size, Ui.Rgb(0x27272a), 5 * u);
        draw.AddRect(min, min + size, Ui.Rgb(0xf59e0b, .7f), 5 * u);
        float x = min.X + 8 * u, y = min.Y + (size.Y - ImGui.GetTextLineHeight()) / 2;
        x += Ui.Badge(draw, new(x, y - .5f * u), "狩猎", "") + 6 * u;
        x += Ui.Badge(draw, new(x, y - .5f * u), e.Rank == "SSMinion" ? "SS随从" : e.Badge, e.Class) + 6 * u;
        var status = e.Finished ? "已击杀" : e.Progress + "%";
        var end = min.X + size.X - 8 * u - ImGui.CalcTextSize(status).X;
        Ui.Text(draw, new(end, y), status, Ui.Rgb(0xfef3c7));
        foreach (var (text, color) in new[] { (e.Name, 0xfef3c7u), (e.Place, 0xfef3c7u), (e.WorldName, 0xd4d4d8u) })
        {
            var fit = Ui.Fit(text, end - x - 8 * u);
            if (fit.Length == 0) break;
            Ui.Text(draw, new(x, y), fit, Ui.Rgb(color));
            x += ImGui.CalcTextSize(fit).X + 8 * u;
        }
        ImGui.Dummy(size);
    }
}
