using System.Text.Json;

namespace SilverDasher;

internal sealed partial class ClientSession
{
    private Hud? BuildHud(Frame f, long now)
    {
        if (f.Island) return null;
        var run = trigger is { Mob: > 0 } ? trigger : null;
        if (run != null && run.Action != "kill") return TriggerHud(run, f, now);
        if (scout.Targets.Length > 0) return KillHud(run, f, now);
        var bars = FateBars(f);
        if (bars.Length == 0) return null;
        HudLine[] tail = board!.Status?.State switch
        {
            "cooldown" => [new($"尚在冷却中，{Scout.When(board.Since, now)} 后开始计数", "red")],
            "spawned" => [new("S 已出现", "orange")],
            _ => bars.Any(b => b.Note.StartsWith("连续")) ? [new("失败一次就重新计数", "muted")] : []
        };
        return new("fate", "触发 FATE", board.Instance, [], bars, tail);
    }

    private static string Phase(TriggerRun? run, long now)
    {
        var phase = run?.State.Text("phase") ?? "";
        // The window opened since the last answer: that one no longer says whether it counts.
        return phase == "" || phase == "cooldown" && run!.State.Time("windowStart") is > 0 and var at && at <= now + run.Offset ? "preparing" : phase;
    }

    private Hud TriggerHud(TriggerRun run, Frame f, long now)
    {
        var rule = run.Rule;
        var state = run.State;
        var phase = Phase(run, now);
        var clock = now + run.Offset;
        var required = rule.Num("required", 1);
        List<HudLine> head = [new(Rules.Text(rule, run.Action), "text")], tail = [];
        HudBar[] bars = [];
        var wait = (Rules.UntilHours(rule, clock) + 59999) / 60000;
        var weather = state.Field("weather");
        var noWeather = weather.ValueKind == JsonValueKind.Object && !weather.Flag("ok");
        switch (phase)
        {
            case "preparing": head.Add(new("准备中，先别" + Rules.Verb(run.Action), "amber")); break;
            case "need_instance": head.Add(new("不知道你在几线，请选择分线", "amber")); break;
            case "cooldown":
                head.Add(new("尚在冷却中" + (state.Time("windowStart") is > 0 and var opens ? $"，{Scout.When(opens, now)} 后可尝试" : ""), "red")); break;
            case "spawned": head.Add(new("S 已出现", "orange")); break;
            case "ready" when required > 1:
                var counts = state.Rows("counts");
                bars = rule.Flag("each") && counts.Length > 0
                    ? rule.Rows("others").Select(o => o.ToString()).Prepend(rule.Text("itemName"))
                        .Select((n, i) => new HudBar(n, 0xfbbf24, i < counts.Length ? (int)counts[i].Number() : 0, required)).ToArray()
                    : [new("所有人合计", 0xfbbf24, Rules.Shown(state.Num("count"), required), required)];
                break;
            case "ready" when wait == 0 && !noWeather: head.Add(new("可以尝试", "good")); break;
        }
        if (phase == "ready")
        {
            if (Rules.Hours(rule) is { Length: > 0 } hours) tail.Add(wait > 0 ? new($"要等 {hours}，约 {wait} 分钟后", "amber") : new(hours, "muted"));
            if (noWeather)
            {
                var left = weather.Field("until").Number() is > 0 and var until ? Math.Max(1, (long)Math.Ceiling((until * 1000 - clock) / 60000)) : 0;
                tail.Add(new("天气不对" + (left == 0 ? "" : left >= 120 ? $"，约 {Math.Round(left / 60.0)} 小时后" : $"，约 {left} 分钟后"), "amber"));
            }
        }
        if (run.Action == "minion") Minions(rule, f, tail);
        if (phase != "spawned" && Place(rule, state, f, now, run.Offset) is { } place) tail.Add(place);
        var everyone = state.Rows("contributors").Sum(p => p.Num("discards"));
        return People(new("trigger", Rules.Name(run.Action), Math.Max(0, state.Num("instance")), head.ToArray(), bars, tail.ToArray())
        {
            Mine = state.ValueKind != JsonValueKind.Object || phase == "need_instance" ? "" :
                $"自己 {(mine is { } own && own.Key == MineKey(f, run) ? own.Count.ToString() : "—")} 次|全服 {everyone} 次"
        }, run, f, now, [], phase);
    }

    private static HudLine? Place(JsonElement rule, JsonElement state, Frame f, long now, long offset)
    {
        var radius = rule.Field("radius").Number();
        if (radius <= 0) return null;
        var points = Rules.Points(rule.Field("points"));
        var closed = Rules.Points(state.Field("ruledOut"));
        var open = points.Except(closed).ToArray();
        var far = Rules.Distance(open, f.X, f.Y);
        var visited = state.Rows("visited").Where(v => v.GetArrayLength() > 2 && now + offset - v[2].Number() * 1000 < 300000)
            .Select(v => (v[0].Number(), v[1].Number())).ToArray();
        if (visited.Length > 0 && Rules.Distance(open.Except(visited), f.X, f.Y) is var next && next > radius && double.IsFinite(next))
            return new($"{(far <= radius ? "这个点位刚有人来过" : "不在候选点位")}，下一个最近 {next:0} 米", far <= radius ? "good" : "amber");
        if (far <= radius) return new($"已在候选点位（距中心 {far:0} 米）", "good");
        var here = Rules.Distance(points, f.X, f.Y) <= radius ? "这个点位已排除" : "不在候选点位";
        return new(double.IsFinite(far) ? $"{here}，最近的 {far:0} 米" : here, "amber");
    }

    private static void Minions(JsonElement rule, Frame f, List<HudLine> lines)
    {
        int wanted = rule.Num("itemId"), need = rule.Num("crowd", 1);
        bool Right(Player p) => p.Pet != 0 && (wanted == 0 || p.Pet == wanted);
        var me = f.Players.FirstOrDefault(p => p.Id == f.Id);
        lines.Add(me != null && Right(me) ? new("你已带出", "good") : new(me is { Pet: > 0 } ? "你带的不是这一只" : "你没有带出", "amber"));
        var others = f.Players.Where(p => p.Id != f.Id && Right(p)).ToArray();
        if (need > 1)
        {
            var radius = rule.Field("radius").Number();
            var spot = Rules.Points(rule.Field("points")).Where(p => Rules.Distance([p], f.X, f.Y) <= radius).Select(p => ((double, double)?)p).FirstOrDefault();
            var crowd = spot is { } at ? f.Players.Count(p => Right(p) && Rules.Distance([at], p.X, p.Y) <= radius) : 0;
            lines.Add(new($"这个点位的宠物 {crowd}/{need}", crowd >= need ? "good" : "muted"));
        }
        if (others.Length > 0) lines.Add(new($"附近 {others.Length} 只：" + string.Join("、", others.Take(6).Select(p => p.Name)), "muted"));
    }

    private Hud KillHud(TriggerRun? run, Frame f, long now)
    {
        var counts = Placed && kills is { } k && k.Key == KillsKey(f) ? k.Counts : null;
        var bars = scout.Targets.Select((t, i) => new HudBar(t.Name, Rules.Color(i), counts?[i] is >= 0 and var n ? n : null, t.Goal, Dot: true)).ToArray();
        var from = Placed ? KillsSince(f) : 0;
        if (from > 0) from = from > now ? 0 : Math.Max(from, now - (minutes == 0 ? KillWindow : minutes * 60000L));
        var hud = new Hud("kill", "击杀", Math.Max(0, board?.Instance ?? 0), [], bars, [])
        {
            From = from > 0 ? Scout.When(from, now) + "开始" : "",
            Reset = Placed && ResetAt(f) > 0
        };
        if (run == null) return hud;
        var phase = Phase(run, now);
        return People(hud, run, f, now, run.Rule.Rows("targets").Select(t => t.Text("name")).ToArray(), phase);
    }

    private Hud People(Hud hud, TriggerRun run, Frame f, long now, string[] targets, string phase)
    {
        var state = run.State;
        if (phase is "need_instance" or "preparing")
            return hud with { HasPeople = true, Empty = phase == "need_instance" ? "不知道你在几线，请选择分线" : "正在读取…" };
        var shorts = Rules.Short(targets);
        HudPart[] Split(JsonElement rows) => rows.Rows().Take(targets.Length).Select((n, i) =>
        {
            var at = Array.FindIndex(scout.Targets, t => t.Name == targets[i]);
            return new HudPart(shorts[i], Rules.Color(at < 0 ? i : at), (int)n.Number());
        }).Where(p => p.Count > 0).ToArray();
        var people = state.Rows("contributors");
        var triggers = state.Rows("triggers");
        if (triggers.Length == 0 && state.Field("trigger").ValueKind == JsonValueKind.Object) triggers = [state.Field("trigger")];
        var dead = state.Field("kills");
        var killing = dead.ValueKind == JsonValueKind.Object;
        HudTotal[] totals = killing ? new HudTotal[] { new("合计", dead.Num("total"), Split(dead.Field("totalBy"))), new("未知", dead.Num("unknown"), Split(dead.Field("unknownBy"))) }
            .Where(t => t.All > 0).ToArray() : [];
        return hud with
        {
            HasPeople = true,
            Triggers = triggers.Select(t => new HudTrigger(t.Text("name"), t.Text("server"), Scout.When(t.Time("spawnedAt"), now))).ToArray(),
            People = people.Select(p => new HudPerson(p.Text("name"), p.Text("server"), killing ? p.Num("kills") : p.Num("discards"), p.Num("short"),
                Split(p.Field("byTarget")), Tracker.Ago(p.Time("at"), now + run.Offset))).ToArray(),
            Totals = totals,
            Empty = people.Length > 0 ? "" : killing ? "本轮还没有记到击杀者" : $"本轮还没有人{Rules.Verb(run.Action)}过",
            Copy = people.Length == 0 ? "" : CopyText(run, f, now, targets, people, triggers, dead)
        };
    }

    // The overlay's contributionText.ts, for pasting into a chat.
    private string CopyText(TriggerRun run, Frame f, long now, string[] targets, JsonElement[] people, JsonElement[] triggers, JsonElement dead)
    {
        var rule = run.Rule;
        var killing = dead.ValueKind == JsonValueKind.Object;
        var line = run.State.Num("instance");
        string Counted(JsonElement rows, int all) => string.Join("、", rows.Rows().Take(targets.Length).Select((n, i) => (Name: targets[i], N: (int)n.Number()))
            .Where(p => p.N > 0).Select(p => $"{p.Name} {p.N} 只")) is { Length: > 0 } text ? text : all + " 只";
        var what = run.Action is "eat" or "die" or "chest" or "leve" or "fall" or "porter" or "minion" or "kill" ? "尝试" :
            Rules.Name(run.Action) + (rule.Text("itemName") is { Length: > 0 } item ? " " + (rule.Flag("hq") ? "HQ " : "") + item : "");
        string Did(JsonElement p)
        {
            if (killing) return $"{Counted(p.Field("byTarget"), p.Num("kills"))}（最近 {Scout.When(p.Time("at"), now)}）";
            var times = p.Rows("times") is { Length: > 0 } rows ? rows.Select(Stamp).ToArray() : [p.Time("at")];
            var parts = new List<string>();
            if (p.Num("discards") > 0) parts.Add($"{what} {p.Num("discards")} 次（{string.Join("、", times.Select(t => Scout.When(t, now)))}{(p.Num("discards") > times.Length ? " 等" : "")}）");
            if (p.Num("short") > 0) parts.Add($"数量不够 {p.Num("short")} 次");
            return string.Join("，", parts);
        }
        static long Stamp(JsonElement e) => DateTimeOffset.TryParse(e.ToString(), out var t) ? t.ToUnixTimeMilliseconds() : 0;
        var text = new List<string> { $"{catalog.WorldName(f.World)} {rule.Text("mobName")}{(line > 0 ? $" {line}线" : "")} 本轮贡献" };
        if (triggers.Length > 0)
            text.Add($"触发者：{string.Join("、", triggers.Select(t => t.Text("name") + "@" + t.Text("server")))}（{Scout.When(triggers[0].Time("spawnedAt"), now)} 出现）");
        text.AddRange(people.Select(p => $"{p.Text("name")}@{p.Text("server")}：{Did(p)}"));
        if (killing && dead.Num("unknown") > 0) text.Add("不知道是谁打的：" + Counted(dead.Field("unknownBy"), dead.Num("unknown")));
        text.Add("合计：" + (killing ? Counted(dead.Field("totalBy"), dead.Num("total")) : $"{what} {people.Sum(p => p.Num("discards"))} 次"));
        return string.Join("\n", text);
    }

    private static string MineKey(Frame f, TriggerRun run) => $"{f.World}|{run.Mob}|{run.State.Num("instance")}|{run.State.Text("cycleStart")}";
    // The shared state doesn't know who asks: the player's own attempts are asked for once a cycle.
    private void LoadMine(Frame f, TriggerRun run)
    {
        if (run.Action == "kill" || run.Instance < 0 || run.State.Text("phase") is "" or "need_instance") return;
        var key = MineKey(f, run);
        if (mine?.Key == key || !Due("mine", 30000, f)) return;
        var body = new Dictionary<string, object> { ["world"] = f.World, ["mob"] = run.Mob, ["instance"] = run.Instance, ["guest"] = preferences.Guest, ["mine"] = true };
        if (preferences.Token.Length > 0) body["token"] = preferences.Token;
        Request("mine", "api/hunts/overlay/contribute", data =>
        {
            if (trigger == run && MineKey(f, run) == key && mine?.Key != key) mine = (key, data.Num("mine"));
        }, body, _ => { });
    }
}
