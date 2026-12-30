using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace SilverDasher;

// The overlay's corner box (计数 / 贡献), drawn in ImGui. Used over the game map and on the scout page.
internal sealed class HudView(Action<string, string, int, bool> send)
{
    private bool people;
    private string copied = "";
    private long copiedUntil;
    public static uint U32(uint rgb, float alpha = 1) =>
        (uint)Math.Clamp((int)(alpha * 255), 0, 255) << 24 | (rgb & 0xff) << 16 | (rgb & 0xff00) | rgb >> 16 & 0xff;
    public static Vector4 Rgb(uint rgb, float alpha = 1) => new((rgb >> 16 & 0xff) / 255f, (rgb >> 8 & 0xff) / 255f, (rgb & 0xff) / 255f, alpha);
    public static uint Tone(string tone) => tone switch
    {
        "good" or "ready" => 0x6ee7b7,
        "amber" => 0xfcd34d,
        "red" or "cooldown" => 0xf87171,
        "orange" or "spawned" => 0xfdba74,
        "forced" => 0x38bdf8,
        "muted" => 0xa1a1aa,
        _ => 0xe4e4e7
    };
    private static void Text(string text, uint rgb) => Ui.Say(Rgb(Ui.Tint(rgb)), text);
    private static void Wrapped(string text, uint rgb)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Rgb(Ui.Tint(rgb)));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos(); ImGui.PopStyleColor();
    }
    private static void Tip(string text) { if (text.Length > 0 && ImGui.IsItemHovered()) Ui.Tip(text); }
    public static bool Tab(string label, bool on)
    {
        if (Skin.Now is { } skin) return skin.Press(label, true, on);
        ImGui.PushStyleColor(ImGuiCol.Button, on ? Rgb(0x3f3f46) : Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Rgb(on ? 0x52525bu : 0x27272au));
        ImGui.PushStyleColor(ImGuiCol.Text, Rgb(on ? 0xffffffu : 0xa1a1aau));
        var clicked = ImGui.SmallButton(label);
        ImGui.PopStyleColor(3);
        if (!on && Ui.Shadow > .01f)
        {
            // No ground of its own, and the window's is gone.
            var shown = label.IndexOf("##", StringComparison.Ordinal) is >= 0 and var cut ? label[..cut] : label;
            Ui.Text(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin() + new Vector2(ImGui.GetStyle().FramePadding.X, 0), shown, Ui.Rgb(0xe4e4e7));
        }
        return clicked;
    }
    // Text at the right edge of the current line; `reserve` keeps the left text clear of it.
    private static float Right(string text, uint rgb, float used = 0)
    {
        var width = ImGui.CalcTextSize(text).X;
        ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - width - used);
        Text(text, rgb);
        return width + used + 6;
    }
    private static string Fit(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width) return text;
        while (text.Length > 1 && ImGui.CalcTextSize(text + "…").X > width) text = text[..^1];
        return text + "…";
    }
    private static void Rule()
    {
        var p = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddLine(p + new Vector2(0, 1), p + new Vector2(ImGui.GetContentRegionAvail().X, 1), U32(0x3f3f46));
        ImGui.Dummy(new(1, 3));
    }
    private static void Dot(uint color, bool ring = true)
    {
        float h = ImGui.GetTextLineHeight(), r = h * .27f;
        var c = ImGui.GetCursorScreenPos() + new Vector2(r + 1, h / 2);
        var draw = ImGui.GetWindowDrawList();
        draw.AddCircleFilled(c, r, U32(color));
        if (ring) draw.AddCircle(c, r + .5f, U32(0xffffff, .7f));
        ImGui.Dummy(new(2 * r + 3, h)); ImGui.SameLine(0, 2);
    }
    private static void Bar(float part, uint color)
    {
        var p = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, Math.Max(4, ImGui.GetFontSize() * .28f));
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(p, p + size, U32(0x3f3f46), 3);
        if (part > 0) draw.AddRectFilled(p, p + new Vector2(size.X * Math.Min(1, part), size.Y), U32(color), 3);
        ImGui.Dummy(size);
    }

    // Lines the player has to choose from, then the counters. Returns false when there is nothing to show.
    public static bool Any(Snapshot s) => s.Hud != null || Choose(s);
    private static bool Choose(Snapshot s) => s.Board is { Lines.Length: > 1, Detected: false };

    public void Lines(Snapshot s)
    {
        if (!Choose(s)) return;
        Text(s.Board!.Instance < 0 ? "你在几线？" : "分线", s.Board.Instance < 0 ? 0xfcd34du : 0xa1a1aau);
        foreach (var n in s.Board.Lines)
        {
            ImGui.SameLine(0, 4);
            if (Tab(n + "线", s.Board.Instance == n)) send("line", "", n, false);
        }
    }

    public void Draw(Snapshot s)
    {
        if (s.Hud is not { } h) return;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6, 2));
        try
        {
            if (h.HasPeople)
            {
                if (Tab(h.Tab, !people)) people = false;
                ImGui.SameLine(0, 4);
                if (Tab($"贡献{(h.People.Length > 0 ? " " + h.People.Length : "")}###people", people)) people = true;
            }
            else Text(h.Tab, 0xe4e4e7);
            if (h.Line > 0) Right(h.Line + "线", 0xa1a1aa);
            Rule();
            if (people && h.HasPeople) People(h, s);
            else Progress(h, s);
        }
        finally { ImGui.PopStyleVar(); }
    }

    private void Progress(Hud h, Snapshot s)
    {
        foreach (var line in h.Head) Wrapped(line.Text, Tone(line.Tone));
        foreach (var bar in h.Bars)
        {
            var notes = bar.Note.Split('|');
            var done = bar.Count is { } n && bar.Goal > 0 && n >= bar.Goal;
            if (bar.Dot) Dot(bar.Color);
            var start = ImGui.GetCursorPosX();
            var right = (notes[0].Length > 0 ? notes[0] + " " : "") + $"{bar.Count?.ToString() ?? "—"}/{bar.Goal}";
            var room = ImGui.GetWindowContentRegionMax().X - start - ImGui.CalcTextSize(right).X - 8;
            Text(Fit(bar.Name, room), 0xf4f4f5); Tip(bar.Name);
            Right(right, done ? 0x6ee7b7u : 0xf4f4f5u);
            Bar(bar.Goal > 0 ? (bar.Count ?? 0) / (float)bar.Goal : 0, bar.Color);
            if (notes.Length > 1 && notes[1].Length > 0) Text(notes[1], 0xfde68a);
            if (notes.Length > 2 && notes[2].Length > 0) { Text(notes[2], 0xa1a1aa); Tip("没有收到完成的上报，按进度推定"); }
        }
        foreach (var line in h.Tail) Wrapped(line.Text, Tone(line.Tone));
        if (h.Mine.Length > 0)
        {
            Rule();
            var parts = h.Mine.Split('|');
            for (var i = 0; i < parts.Length; i++)
            {
                if (i > 0) ImGui.SameLine(0, 14);
                var words = parts[i].Split(' ');
                Text(words[0], 0xa1a1aa); ImGui.SameLine(0, 4); Text(words[1], 0xfde68a); ImGui.SameLine(0, 4); Text(words[2], 0xa1a1aa);
            }
        }
        if (h.Kind != "kill") return;
        if (h.From.Length > 0) { Text(h.From, 0xa1a1aa); Tip("从这个时间开始计数"); ImGui.SameLine(); }
        foreach (var n in new[] { 90, 60 })
        {
            if (Tab(n + "m", s.Minutes == n)) send("minutes", "", s.Minutes == n ? 0 : n, false);
            Tip($"只算最近 {n} 分钟的击杀");
            ImGui.SameLine(0, 2);
        }
        if (h.Reset) { if (Tab("撤销", false)) send("count-restore", "", 0, false); Tip("显示可触发后的合计"); }
        else { if (Tab("清零", false)) send("count-reset", "", 0, false); Tip("只在本机重新计数"); }
    }

    private static void Parts(HudPart[] parts, bool names)
    {
        var start = ImGui.GetCursorPosX();
        foreach (var part in parts)
        {
            // Named totals can be longer than the box: go on below, under the first one.
            var need = ImGui.GetTextLineHeight() * .54f + 8 + ImGui.CalcTextSize(part.Name + part.Count).X;
            if (names && part != parts[0] && ImGui.GetCursorPosX() + need > ImGui.GetWindowContentRegionMax().X) { ImGui.NewLine(); ImGui.SetCursorPosX(start); }
            Dot(part.Color, false);
            if (names) { Text(part.Name, 0xa1a1aa); ImGui.SameLine(0, 3); }
            Text(part.Count.ToString(), 0xfde68a); ImGui.SameLine(0, 6);
        }
    }
    private void People(Hud h, Snapshot s)
    {
        foreach (var t in h.Triggers.Take(4))
        {
            Text("触发者", 0x6ee7b7); ImGui.SameLine();
            var room = ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(t.Time).X - 8;
            Text(Fit(t.Name + "@" + t.Server, room), 0x6ee7b7); Tip(t.Name + "@" + t.Server);
            Right(t.Time, 0xa1a1aa);
        }
        if (h.Triggers.Length > 0) Rule();
        if (h.Empty.Length > 0) Wrapped(h.Empty, 0xa1a1aa);
        var row = ImGui.GetTextLineHeightWithSpacing();
        if (h.People.Length > 0 && ImGui.BeginChild("people", new Vector2(0, Math.Min(8, h.People.Length) * row + 2), false, ImGuiWindowFlags.NoBackground))
            foreach (var p in h.People)
            {
                // Right to left: how long ago, then the counts; the name takes what is left.
                float end = ImGui.GetWindowContentRegionMax().X, ago = ImGui.CalcTextSize(p.Ago).X;
                var count = p.Parts.Length > 0 ? "" : $"{p.Count} {(h.Kind == "kill" ? "只" : "次")}{(p.Short > 0 ? " +" + p.Short : "")}";
                var dot = 2 * ImGui.GetTextLineHeight() * .27f + 5;
                var middle = p.Parts.Length > 0 ? p.Parts.Sum(x => dot + ImGui.CalcTextSize(x.Count.ToString()).X + 6) : ImGui.CalcTextSize(count).X + 6;
                var full = p.Name + "@" + p.Server;
                var room = end - ago - middle - 14;
                Text(ImGui.CalcTextSize(full).X <= room ? full : Fit(p.Name, room), 0xf4f4f5);
                Tip(full + (p.Parts.Length > 0 ? "：" + string.Join("，", p.Parts.Select(x => $"{x.Name} {x.Count} 只")) : "") + (p.Short > 0 ? $"（另有 {p.Short} 次数量不够）" : ""));
                ImGui.SameLine(end - ago - middle - 4);
                if (p.Parts.Length > 0) Parts(p.Parts, false); else Text(count, 0xfde68a);
                ImGui.SameLine(end - ago);
                Text(p.Ago, 0xa1a1aa); Tip("距最近一次（时:分）");
            }
        if (h.People.Length > 0) ImGui.EndChild();
        if (h.Totals.Length > 0) Rule();
        foreach (var t in h.Totals)
        {
            Text(t.Label, 0xa1a1aa); Tip(t.Label == "未知" ? "不知道是谁打的" : "");
            ImGui.SameLine();
            if (t.Parts.Length > 0) { Parts(t.Parts, true); ImGui.NewLine(); } else Text(t.All + " 只", 0xa1a1aa);
        }
        if (h.Copy.Length > 0)
        {
            Rule();
            if (Tab(Environment.TickCount64 < copiedUntil ? copied + "###copy" : "复制贡献###copy", Skin.Now == null))
            {
                ImGui.SetClipboardText(h.Copy);
                copied = "已复制"; copiedUntil = Environment.TickCount64 + 2500;
            }
        }
        if (s.Extras.Reporting is { Allowed: true, PrivacyChosen: false } && s.Board is { } b)
        {
            Rule();
            Text("你现在显示为匿名", 0xd4d4d8);
            if (Tab("改实名", Skin.Now == null)) send("privacy", b.Mob.ToString(), b.Instance, false);
            Tip("显示你的角色名和服务器");
            ImGui.SameLine();
            if (Tab("保持匿名", Skin.Now == null)) send("privacy", b.Mob.ToString(), b.Instance, true);
        }
    }

    // The name and state of the S: the overlay's title bar. Text and color, left to right.
    public static IEnumerable<(string Text, uint Color, uint? Badge)> Title(Snapshot? s, Board? online, long now)
    {
        if (s?.Extras is { Picked.Length: > 0 } x)
        {
            yield return (x.PickedMob, 0xffffff, null);
            if (x.Areas.Length == 0) yield return ("没有位置数据", 0xfcd34d, null);
            yield return (x.PickedName, 0xa1a1aa, null);
            yield break;
        }
        if (s?.Board is not { Mob: > 0 } b)
        {
            yield return ("银山雀儿", 0xffffff, null);
            yield return (s == null || s.Fetched == 0 && s.Error.Length == 0 ? "读取中…" : s.Error.Length > 0 ? "读取失败" : "当前地图没有 S 怪", 0xa1a1aa, null);
            yield break;
        }
        yield return (b.Name, 0xffffff, null);
        if (online == null)
        {
            yield return (b.Instance < 0 && b.Lines.Length > 1 ? "不知道你在几线，请选择" : "排除状态未更新", 0xfcd34d, null);
            yield break;
        }
        if (b.Instance > 0) yield return (b.Instance + "线", 0xa1a1aa, null);
        if (b.Status is { } status) yield return (status.Text, Tone(status.Tone), null);
        if (s.Extras.Queue >= 0) yield return (s.Extras.Queue == 0 ? "跨服已通" : "排队 " + s.Extras.Queue, 0xffffff, QueueColor(s.Extras.Queue));
        if (b.LostAt > 0 && b.Status?.State != "spawned") yield return ("发现丢失 " + Scout.When(b.LostAt, now), 0xf87171, null);
        if (b.Total > 0) yield return ($"排点 {(b.Left < 0 ? "—" : b.Left)}/{b.Total}", 0xd4d4d8, null);
        if (s.Extras.Fates.Length > 0) yield return (s.Extras.Fates, 0xfde68a, null);
        if (s.Extras.Workers.Length > 0) yield return (s.Extras.Workers.Length + "人施工中", 0xfcd34d, null);
        else if (b.Lost && b.Tries.Lost > 0)
            yield return ($"上报丢失{b.Tries.Lost}次" + (b.Tries.LostAt > 0 ? $"，{Tracker.Ago(b.Tries.LostAt, now)}前" : ""), 0xf87171, null);
        else if (b.Tries.Count > 0)
            yield return ($"失败{b.Tries.Count}次" + (b.Tries.Last > 0 ? $"，{Tracker.Ago(b.Tries.Last, now)}前" : ""), 0xa1a1aa, null);
    }
    // Green when everybody is through, yellow around 40, red from 100 up.
    private static uint QueueColor(int n) => n == 0 ? 0x0c8e2cu : n < 25 ? 0x7a9a10u : n < 60 ? 0xb8860bu : n < 100 ? 0xc2410cu : 0xc51010u;
}
