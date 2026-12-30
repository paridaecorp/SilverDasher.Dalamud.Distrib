using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SilverDasher;

// The overlay's 岛屿 page: weather, what every FATE / CE of the island waits for, trigger mob kills, share.
internal sealed partial class ClientSession
{
    internal const int SkyMs = 60000, IslandKillsMs = 30000;
    private static readonly Dictionary<int, string> IslandMaps = new()
    {
        [732] = "常风之地", [763] = "恒冰之地", [795] = "涌火之地", [827] = "丰水之地", [920] = "南方博兹雅战线", [975] = "扎渡诺尔高原", [1252] = "南部", [1346] = "北部"
    };
    private Sky? sky;
    private long skyOffset;
    // Seen by the game itself on this visit (local clock): running now, and when each one ended.
    private readonly Dictionary<string, (IslandEvent Event, long Seen)> local = [];
    private readonly Dictionary<string, (long At, bool Completed, long? Started)> ended = [];
    private readonly Dictionary<string, long> observed = [];
    private readonly Dictionary<string, (long From, int Count)> islandKills = [];

    // The row the player clicked: its trigger mob is marked on the map until it is clicked again or the map changes.
    private string pick = "";
    private IslandRule? PickedRule(Frame f) => pick == "" ? null : Islands.Rules(f.Territory).FirstOrDefault(r => r.Key == pick && r.ByKill);
    private void Pick(Frame f, string key)
    {
        pick = pick == key ? "" : key;
        note = "";
        if (PickedRule(f) == null) pick = "";
        else if (ranges.ValueKind != JsonValueKind.Undefined) TellPick(f);
        else LoadRanges(f);
    }
    private void TellPick(Frame f)
    {
        if (PickedRule(f) is { } r) note = AreasOf(r.PrepMobId, 0, "").Any() ? $"已在地图上标出{r.Mob}的位置" : $"暂时没有{r.Mob}的位置数据";
    }
    private void LoadRanges(Frame f)
    {
        if (pick == "" || ranges.ValueKind != JsonValueKind.Undefined || !Due("ranges", 60000, f)) return;
        Request("ranges", $"api/hunts/mob-ranges?territory={f.Territory}", data => { ranges = data; TellPick(f); },
            fail: _ => { if (pick != "") note = "怪物位置读取失败，稍后自动重试"; });
    }
    private ScoutExtras PickedAreas(Frame f)
    {
        if (PickedRule(f) is not { } r) return ScoutExtras.None;
        var color = Rules.Color(r.PrepMobId);
        return ScoutExtras.None with { Areas = AreasOf(r.PrepMobId, color, r.Mob).ToArray(), Picked = r.Key, PickedName = r.Name, PickedMob = r.Mob, PickedColor = color };
    }

    private void ResetIsland()
    {
        pick = "";
        sky = null; skyOffset = 0;
        local.Clear(); ended.Clear(); observed.Clear(); islandKills.Clear();
    }

    private void ObserveIsland(Frame f)
    {
        if (!f.Island) return;
        var here = new HashSet<string>();
        var rules = Islands.Rules(f.Territory);
        foreach (var e in f.Fates)
        {
            if (e.Ended || e.Progress >= 100) continue;
            if (catalog.Fates.TryGetValue(e.Id, out var known) && known.Map != 0 && known.Map != f.Territory) continue;
            var start = e.Start > 0 ? e.Start * 1000 : (long?)null;
            here.Add("fate:" + e.Id);
            local["fate:" + e.Id] = (new("fate", e.Id, e.Name, start, start ?? local.GetValueOrDefault("fate:" + e.Id).Event?.First ?? f.At, f.At, e.Progress), f.At);
        }
        foreach (var c in f.Ce ?? [])
        {
            if (c.Stage is < 1 or > 3 || c.Progress is < 0 or > 100 || !rules.Any(r => r.Type == "ce" && r.Id == c.Id)) continue;
            var ends = Reports.Deadline(c, f.At / 1000) * 1000;
            // The big event's slot stays open all the time without anybody in it.
            if (catalog.Ces.GetValueOrDefault(c.Id)?.Index == 0 && c is { Stage: 1, Players: 0, Progress: 0 } && ends == 0) continue;
            here.Add("ce:" + c.Id);
            local["ce:" + c.Id] = (new("ce", c.Id, "", null, local.GetValueOrDefault("ce:" + c.Id).Event?.First ?? f.At, f.At,
                c.Stage == 3 ? c.Progress : null, c.Stage, ends > 0 ? ends : null, ends > 0 && c.Duration > 0 ? ends - c.Duration * 1000 : null, c.Players), f.At);
        }
        foreach (var (key, (e, seen)) in local.ToArray())
        {
            if (here.Contains(key)) { ended.Remove(key); continue; }
            if (e.Type == "ce" && f.Ce == null) continue;
            var finished = f.Fates.Any(x => "fate:" + x.Id == key && x.Progress >= 100);
            // One missing sample is not an end.
            if (!finished && f.At - seen < 3000) continue;
            local.Remove(key);
            ended[key] = (seen, finished, e.Started);
        }
    }

    private void LoadIsland(Frame f)
    {
        if (!f.Island) return;
        LoadRanges(f);
        if (page != "island") return;
        if (Due("sky", SkyMs, f))
            Request("sky", "api/environment?territory=" + f.Territory, data =>
            {
                if (data.Long("now") == 0 || data.Field("clock").Field("hourMs").Number() <= 0) { due["sky"] = Json.Now + 15000; return; }
                sky = Sky.Read(data); skyOffset = sky.Now - Json.Now;
                // Ask again as soon as the weather turns.
                if (sky.Windows.FirstOrDefault(w => w.Start <= sky.Now && sky.Now < w.End) is { End: > 0 } slot)
                    due["sky"] = Json.Now + Math.Clamp(slot.End - sky.Now + 250, 1000, SkyMs);
            }, fail: _ => { due["sky"] = Json.Now + 15000; });
        var number = IslandNow(f).Current;
        var now = f.At + skyOffset;
        var details = islands.Rows("details");
        if (number == 0 || details.Length == 0) return;
        var windows = Islands.Rules(f.Territory).Where(r => r.ByKill)
            .Select(r => (r.Key, r.PrepMobId, KillsFrom(r, Finishes(details.FirstOrDefault(d => d.Num("number") == number)), now).From)).ToArray();
        if (windows.Length == 0) return;
        // Another island, or an event that ended meanwhile: count anew at once.
        if (windows.Any(w => islandKills.TryGetValue(w.Key, out var old) && w.From - old.From > 120000)) { islandKills.Clear(); due.Remove("island-kills"); }
        if (!Due("island-kills", IslandKillsMs, f)) return;
        Request("island-kills", $"api/hunts/exploration/{f.Territory}/kills?w=" + string.Join(',', windows.Select(w => $"{number}:{w.From}::{w.PrepMobId}")), data =>
        {
            if (frame == null || IslandNow(frame).Current != number) { due.Remove("island-kills"); return; }
            var counts = data.Rows("counts");
            islandKills.Clear();
            for (var i = 0; i < Math.Min(counts.Length, windows.Length); i++) islandKills[windows[i].Key] = (windows[i].From, (int)counts[i].Number());
        }, fail: _ => { });
    }

    // Kills count from the event's last end on this island. The server keeps six hours of them.
    internal static (long From, long? Since) KillsFrom(IslandRule rule, IEnumerable<IslandFinish> history, long now)
    {
        var floor = (now - KillWindow) / 60000 * 60000;
        var since = history.Where(h => h.Key == rule.Key).Select(h => (long?)h.Ended).Max();
        return (Math.Max(since ?? floor, floor), since >= floor ? since : null);
    }
    internal static IslandFinish[] Finishes(JsonElement detail) => detail.Rows("history").Select(h => new IslandFinish(h.Text("type"), h.Num("id"),
        Stamp(h, "startedAt"), h.Long("firstSeenAt"), h.Long("endedAt"), h.Text("outcome") == "completed")).ToArray();
    internal static IslandEvent[] Events(JsonElement detail) => detail.Rows("events").Select(e => new IslandEvent(e.Text("type"), e.Num("id"), e.Text("name"),
        Stamp(e, "startedAt"), e.Long("firstSeenAt"), Stamp(e, "lastSeenAt"), e.Field("progress") is { ValueKind: JsonValueKind.Number } p ? p.GetDouble() : null,
        Stamp(e, "stage") is { } stage ? (int)stage : null, Stamp(e, "stageEndsAt"), Stamp(e, "stageObservedAt"), Stamp(e, "participants") is { } players ? (int)players : null)).ToArray();
    private static long? Stamp(JsonElement e, string key) => e.Field(key).ValueKind == JsonValueKind.Number ? (long)e.Field(key).Number() : null;

    private (int Current, int Auto) IslandNow(Frame f)
    {
        var auto = assigned;
        if (auto == 0 && islands.Text("mode") == "on")
        {
            var matches = islands.Rows("details").Where(d => d.Rows("events").Any(e => e.Text("type") == "fate" &&
                f.Fates.Any(a => !a.Ended && a.Start > 0 && a.Id == e.Num("id") && a.Start * 1000 == e.Long("startedAt")))).ToArray();
            if (matches.Length == 1) auto = matches[0].Num("number");
        }
        return (manual == 0 ? auto : manual, auto);
    }

    // What the site reports, with what the game itself shows on the player's own island.
    private IslandEvent[] Running(JsonElement detail, bool own)
    {
        var events = Events(detail).ToDictionary(e => e.Key);
        if (own)
        {
            foreach (var (key, end) in ended)
                if (events.TryGetValue(key, out var e) && end.At + skyOffset >= (e.Started ?? e.First)) events.Remove(key);
            foreach (var (key, (e, _)) in local)
            {
                long? Site(long? at) => at + skyOffset;
                var known = events.GetValueOrDefault(key);
                events[key] = e with
                {
                    Name = known?.Name ?? e.Name, Started = known?.Started ?? Site(e.Started), First = known?.First ?? e.First + skyOffset, Last = Site(e.Last),
                    Progress = e.Type == "fate" ? Math.Max(e.Progress ?? 0, known?.Progress ?? 0) : e.Progress,
                    StageEnds = Site(e.StageEnds) ?? (known?.Stage == e.Stage ? known?.StageEnds : null),
                    StageFrom = Site(e.StageFrom) ?? (known?.Stage == e.Stage ? known?.StageFrom : null)
                };
            }
        }
        return events.Values.ToArray();
    }

    private static string Countdown(long at, long now)
    {
        var s = Math.Max(0, (at - now + 999) / 1000);
        return $"{s / 60}:{s % 60:00}";
    }
    private static string Elapsed(long at, long now)
    {
        var s = Math.Max(0, now - at) / 1000;
        return $"{s / 60}:{s % 60:00}";
    }
    private static string Later(long at, long now)
    {
        var m = Math.Max(0, (at - now + 59999) / 60000);
        var parts = new[] { (m / 1440, "天"), (m / 60 % 24, "小时"), (m % 60, "分钟") }.Where(p => p.Item1 > 0).Select(p => p.Item1 + " " + p.Item2).ToArray();
        return parts.Length == 0 ? "不到 1 分钟后" : string.Join(' ', parts) + "后";
    }
    private string UntilWeather(IslandRule? rule, long now)
    {
        if (rule is not { Weather: not 0 } || sky == null || sky.Windows.Any(w => w.Weather == rule.Weather && w.Start <= now && now < w.End)) return "";
        return sky.Next.TryGetValue(rule.Weather, out var at) && at > now ? $"距{sky.Name(rule.Weather)} {Countdown(at, now)}" : "";
    }
    private static string Stage(int? stage) => stage switch { 1 => "报名中", 2 => "追加报名", 3 => "战斗中", _ => Islands.Active };
    private string StateText(IslandRow row, long now)
    {
        var (status, e) = (row.Status, row.Event);
        if (row.Rule != null && status.State is not ("active" or "cooldown"))
        {
            var night = row.Rule.PrepAtNight && sky != null && Sky.Night(now, sky) is var at && at > now ? "距入夜 " + Countdown(at, now) : "";
            var timers = string.Join(" · ", new[] { UntilWeather(row.Rule, now), night }.Where(t => t != ""));
            if (timers != "") return timers;
        }
        if (e?.Type == "ce")
            return string.Join(" · ", new[] { Stage(e.Stage), e.Progress is { } done ? done.ToString("0.#", CultureInfo.InvariantCulture) + "%" : "",
                e.Players is { } n ? row.Rule?.MaxParticipants > 0 ? $"{n} / {row.Rule.MaxParticipants}" : n + "人" : "",
                e.StageEnds is { } ends ? Countdown(ends, now) : "" }.Where(t => t != ""));
        if (e?.Progress is { } p) return Math.Floor(p + .5) + "%";
        if (status.State == "cooldown")
            return (status.Until ?? status.At) is not { } until ? status.Label : (status.Label == Islands.PrerequisiteCooling ? "前置冷却 " : "冷却 ") + Countdown(until, now);
        if (status is { State: "soon", At: { } opens }) return Later(opens, now);
        if (status.State == "ready") return "可触发";
        if (status is { Label: Islands.SpecialEnded, Last: { } last }) return $"已结束 · {Elapsed(last.Ended, now)}前";
        return status.Label != "" ? status.Label : Islands.Active;
    }
    private string TriggerText(IslandRule? rule, int territory)
    {
        if (rule == null) return "—";
        var kind = rule.Requires != "" ? "完成前置" : rule.Trigger switch
        {
            "kill" => Islands.Eureka(territory) ? "" : "击杀", "chain" => "完成", "automatic" => "系统刷新", "rotation" => "轮换刷新", "special" => "特殊触发", _ => "触发方式待确认"
        };
        return string.Join(" · ", new[] { kind, rule.Mob, rule.Weather != 0 ? sky?.Name(rule.Weather) ?? $"天气 #{rule.Weather}" : "", rule.PrepAtNight ? "夜间击杀" : "" }.Where(t => t != ""));
    }
    private IslandLine Line(IslandRow row, string step, int index, int count, bool counted, IslandFinish[] history, Frame f, long now)
    {
        var (rule, e) = (row.Rule, row.Event);
        double fill = 0; uint color = 0x16a34a;
        if (e != null)
        {
            if (e.Stage is 1 or 2)
            {
                var key = $"{row.Island}:{e.Key}:{e.Stage}:{e.StageEnds}";
                if (observed.Count > 200) observed.Clear();
                var from = e.StageFrom ?? (observed.TryGetValue(key, out var at) ? at : observed[key] = now);
                if (e.StageEnds is { } ends && ends > from) fill = 100.0 * (ends - now) / (ends - from);
            }
            else fill = e.Progress ?? 0;
            var done = e.Progress ?? 0;
            color = e.Type == "ce" ? e.Stage switch { 1 => 0x16a34a, 2 => 0xeab308, _ => 0xdc2626u } : done == 0 ? 0x16a34a : done < 30 ? 0xeab308 : 0xdc2626u;
        }
        var kills = -1; var tip = "";
        if (counted && e == null && rule is { ByKill: true } && islandKills.TryGetValue(row.Key, out var counts))
        {
            kills = counts.Count;
            tip = KillsFrom(rule, history, now).Since is { } since
                ? $"{DateTimeOffset.FromUnixTimeMilliseconds(since - skyOffset).LocalDateTime:HH:mm} 上次结束后击杀 {kills} 只"
                : $"最近 6 小时击杀 {kills} 只，没有更早的结束记录";
        }
        var icon = rule?.Icon is > 0 and var own ? own : row.Type == "ce" ? 63909 : Islands.Eureka(f.Territory) ? 60958 : 60502;
        return new(row.Key, NameOf(row), icon, row.Type == "ce", TriggerText(rule, f.Territory), kills, tip, row.Status.State, StateText(row, now),
            row.Type == "fate" && row.Status.State == "active", e?.Last is { } seen ? $"-{Math.Max(0, now - seen) / 1000}s" : "—",
            (float)Math.Clamp(fill / 100, 0, 1), color, step, index == 0, index == count - 1) { HasMob = rule is { ByKill: true } };
    }
    private static string NameOf(IslandRow row) => row.Event?.Name is { Length: > 0 } name ? name : row.Rule?.Name ?? $"{row.Type.ToUpperInvariant()} #{row.Id}";

    private Exploration Explore(Frame f)
    {
        var (current, auto) = IslandNow(f);
        var numbers = islands.Rows("islands").Select(n => n.Num("number")).ToArray();
        var place = IslandMaps.GetValueOrDefault(f.Territory, catalog.MapName(f.Territory));
        if (page != "island") return new(current, auto, manual, numbers, place, [], [], "", -1, false);
        var now = Json.Now + skyOffset;
        var info = islands.Rows("islands").FirstOrDefault(n => n.Num("number") == current);
        var clients = info.ValueKind == JsonValueKind.Object && info.Field("activeClients").ValueKind == JsonValueKind.Number ? info.Num("activeClients") : -1;
        var details = islands.Rows("details");
        var groups = new List<IslandGroup>();
        var rows = Array.Empty<IslandRow>();
        if (current > 0)
        {
            var detail = details.FirstOrDefault(d => d.Num("number") == current);
            var history = Finishes(detail);
            var sorted = Rows(f, current, detail, now);
            rows = sorted.SelectMany(g => g).ToArray();
            groups.Add(new(current, sorted.SelectMany(g => Lines(g, true, history)).ToArray()));
        }
        else if (islands.Text("mode") == "on")
            foreach (var detail in details)
            {
                var all = Running(detail, false).Select(e => ActiveRow(f, detail.Num("number"), e));
                groups.Add(new(detail.Num("number"), Islands.Sort(all, f.Territory, now).SelectMany(g => Lines(g, false, [])).ToArray()));
            }
        IEnumerable<IslandLine> Lines(IslandRow[] g, bool counted, IslandFinish[] history)
        {
            var rail = Islands.Rail(g);
            return g.Select((r, i) => Line(r, rail[i], i, g.Length, counted, history, f, now));
        }
        var hint = rows.Any(r => r.Event != null || r.Status.Last != null) ? "" : fetched == 0 ? error != "" ? error : "正在读取岛屿…" :
            islands.Text("mode") == "unavailable" ? "目前什么消息都没有收到。" : islands.Text("mode") == "shadow" ? "雀儿们正在试图辨认该座岛屿，消息可能不准确。" :
            current == 0 ? numbers.Length > 0 ? "" : "此区域暂无已识别的岛屿。" : clients < 0 && info.ValueKind != JsonValueKind.Object ? "这个岛屿最近没有活跃的银山雀儿。" : "";
        return new(current, auto, manual, numbers, place, Slots(now), groups.ToArray(), hint, clients, Shareable(rows, f.Territory, now).Any());
    }
    private IslandRow ActiveRow(Frame f, int island, IslandEvent e) => new(e.Key, e.Type, e.Id, island, new("active", ""),
        Islands.Rules(f.Territory).FirstOrDefault(r => r.Key == e.Key), e);

    private IslandRow[][] Rows(Frame f, int island, JsonElement detail, long now)
    {
        var own = island == IslandNow(f).Auto;
        var rules = Islands.Rules(f.Territory);
        var events = Running(detail, own);
        var history = Finishes(detail).ToList();
        if (own)
            foreach (var (key, (at, completed, started)) in ended)
            {
                // An end seen here counts before the site has it. A FATE only when it was completed.
                var rule = rules.FirstOrDefault(r => r.Key == key);
                var end = at + skyOffset;
                if (rule == null || rule.Type == "fate" && !completed || history.Any(h => h.Key == key && h.Ended >= end - 15000)) continue;
                history.Add(new(rule.Type, rule.Id, started + skyOffset, end, end, completed));
            }
        var known = islands.Text("mode") == "on" && islands.Rows("islands").Any(n => n.Num("number") == island);
        if (!known && events.Length == 0 && history.Count == 0) return [];
        var status = Islands.Evaluate(rules, events, history, now, sky);
        var active = events.ToDictionary(e => e.Key);
        var rows = rules.Where(r => known || active.ContainsKey(r.Key) || status[r.Key].Last != null)
            .Select(r => new IslandRow(r.Key, r.Type, r.Id, island, status[r.Key], r, active.GetValueOrDefault(r.Key)))
            .Concat(events.Where(e => rules.All(r => r.Key != e.Key)).Select(e => ActiveRow(f, island, e)));
        return Islands.Sort(rows, f.Territory, now);
    }

    private IslandSlot[] Slots(long now)
    {
        if (sky == null) return [];
        var index = Array.FindIndex(sky.Windows, w => w.Start <= now && now < w.End);
        if (index < 0) return [];
        return new[] { (-1, "previous"), (0, "current"), (1, "next"), (2, "after") }.Where(s => index + s.Item1 >= 0 && index + s.Item1 < sky.Windows.Length).Select(s =>
        {
            var w = sky.Windows[index + s.Item1];
            return new IslandSlot(s.Item2, sky.Name(w.Weather), sky.Weathers.GetValueOrDefault(w.Weather).Icon,
                s.Item1 < 0 ? "" : Countdown(s.Item1 == 0 ? w.End : w.Start, now));
        }).ToArray();
    }

    private static long? CooldownEnd(IslandRow r) => r.Status.State == "cooldown" ? r.Status.Until ?? r.Status.At : null;
    private static IEnumerable<IslandRow> Shareable(IslandRow[] rows, int territory, long now) => rows.Where(r =>
        r is not { Type: "fate", Rule.Trigger: "automatic" or "rotation" } &&
        (Islands.Eureka(territory) || r.Type == "ce" && r.Status.State == "active" || CooldownEnd(r) > now));
    private void ShareIsland(Frame f)
    {
        var number = IslandNow(f).Current;
        var now = Json.Now + skyOffset;
        if (number == 0 || islands.Text("mode") != "on" || islands.Rows("islands").All(n => n.Num("number") != number)) return;
        var rows = Rows(f, number, islands.Rows("details").FirstOrDefault(d => d.Num("number") == number), now).SelectMany(g => g).ToArray();
        var entries = Shareable(rows, f.Territory, now).Select(r =>
        {
            var name = NameOf(r);
            if (r.Rule?.Alias is { Length: > 0 } alias) name = alias;
            else if (Regex.Split(name, "[—–－]+|-{2,}")[^1].Trim() is { Length: > 0 } suffix) name = suffix;
            var timer = r.Status.State == "active" ? r.Type == "ce" ? Stage(r.Event?.Stage) : "已刷新" :
                CooldownEnd(r) is { } end ? Countdown(end, now) :
                r.Status.Last is { } last ? Elapsed(last.Ended, now) + "前结束" :
                r.Status.State != "cooldown" ? UntilWeather(r.Rule, now) : "";
            return $"{name}[{(timer != "" ? timer : "--")}]";
        }).ToArray();
        if (entries.Length == 0) return;
        shared = (++shares, $"[{IslandMaps.GetValueOrDefault(f.Territory, catalog.MapName(f.Territory))}{number}号岛] {string.Join(';', entries)}");
    }
}
