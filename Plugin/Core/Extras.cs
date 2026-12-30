using System.Text.Json;

namespace SilverDasher;

// What the overlay's 排点 page asks for besides the board, at the same intervals. All of it only
// while the scout page or the map is open.
internal sealed partial class ClientSession
{
    internal const int BoardMs = 60000, IslandMs = 10000, KillsMs = 15000, LiveMs = 20000, WorkingMs = 30000,
        CycleMs = 30000, QueueMs = 10000, RunsMs = 60000;
    private const long KillWindow = 6 * 3600_000;
    private const int QueueStale = 35000, PerMinute = 26;
    private readonly Dictionary<string, long> due = [];
    private JsonElement working, cycle, queues, famous, fateRules, fateRuns, ranges;
    private long queueAt, queueOffset;
    private (string Key, int[] Counts)? kills;
    private HashSet<int>? running;
    private int shares;
    private (int Id, string Text) shared;
    private (string Key, int Count)? mine;
    private bool Scouting => frame is { Island: false } && (map || page == "scout");

    private bool Due(string name, int every, Frame f)
    {
        if (!api.Ready || pending.Contains(name) || f.At < due.GetValueOrDefault(name)) return false;
        due[name] = f.At + every;
        return true;
    }
    private void ResetExtras()
    {
        due.Clear(); working = cycle = ranges = fateRuns = default;
        kills = null; running = null; mine = null;
    }
    // Another line: these answers belong to the one before.
    private void ResetLine()
    {
        kills = null; cycle = default; running = null;
        due.Remove("counts"); due.Remove("cycle");
    }

    private bool Placed => board is { Instance: >= 0, Mob: > 0 } b && b.Lines.Contains(b.Instance);
    private string LineKey(Frame f) => $"{f.World}:{f.Territory}:{board?.Instance ?? -1}";
    private long ResetAt(Frame f)
    {
        var at = preferences.Resets.GetValueOrDefault(LineKey(f));
        return at == 0 || f.At - at >= KillWindow || board?.Anchor > at ? 0 : at;
    }
    private long KillsSince(Frame f) => Math.Max(board?.Since ?? 0, ResetAt(f));
    private string KillsKey(Frame f) => $"{LineKey(f)}:{KillsSince(f)}:{minutes}";

    private void LoadExtras(Frame f)
    {
        if (!Scouting) return;
        if (scout.WorldLabel.Length > 0 && Due("live", LiveMs, f))
            Request("live", $"api/hunts/snapshot?world={Uri.EscapeDataString(scout.WorldLabel)}&type=hunt", data => scout.LoadLive(data, f), fail: _ => { });
        if (scout.Loaded && Due("working", WorkingMs, f))
            Request("working", "api/hunts/working", data => working = data.Field("results"), fail: _ => { });
        if (scout.Targets.Any(t => t.Id > 0) && ranges.ValueKind == JsonValueKind.Undefined && Due("ranges", 60000, f))
            Request("ranges", $"api/hunts/mob-ranges?territory={f.Territory}", data => ranges = data, fail: _ => { });
        if (board?.Status?.State == "spawned") LoadQueues(f);
        if (fateRules.ValueKind == JsonValueKind.Undefined && Due("fates", 60000, f))
            Request("fates", "api/hunts/trigger-fates", data => fateRules = data.Field("results"), fail: _ => { });
        if (FatesHere(f).Length > 0)
        {
            WatchFates(f);
            if (Due("runs", RunsMs, f))
                Request("runs", "api/hunts/trigger-fate-runs", data => fateRuns = data.Field("results"), fail: _ => { });
        }
        if (Placed && preferences.Token.Length > 0) { if (Due("cycle", CycleMs, f)) LoadCycle(f); }
        else cycle = default;
        LoadCounts(f);
    }
    // World visit queues, and who wants it known that they made an S appear.
    private void LoadQueues(Frame f)
    {
        if (!Due("queue", QueueMs, f)) return;
        Request("queue", "api/hunts/world-queue", data =>
        {
            queues = data.Field("results"); famous = data.Field("triggers"); queueAt = Json.Now; queueOffset = data.Long("now") * 1000 - queueAt;
        }, fail: _ => { });
    }
    private Entry[] Live(Frame f, long now)
    {
        var list = live.Live(now);
        if (page == "live" && api.Ready && list.Any(e => !e.Finished && e.Rank is "S" or "SS")) LoadQueues(f);
        for (var i = 0; i < list.Length; i++)
        {
            var e = list[i];
            if (e.Rank is not ("S" or "SS")) continue;
            var (queue, text) = e.Finished ? (-1, "") : QueueOf(e.World, now);
            var people = e.Rank != "S" ? [] : famous.Rows().FirstOrDefault(t => t.Num("worldId") == e.World && t.Num("mobId") == e.Target && t.Num("instance") == e.Instance)
                .Rows("people").Select(p => p.Text("name") + "@" + p.Text("server")).ToArray();
            list[i] = e with { Queue = queue, QueueText = text, Thanks = people };
        }
        return list;
    }
    private void LoadCycle(Frame f)
    {
        var b = board!;
        Request("cycle", $"api/hunts/overlay/cycle/{f.World}/{b.Mob}/{b.Instance}", data =>
        {
            if (board?.Instance == b.Instance && board.Mob == b.Mob) cycle = data;
        }, new { token = preferences.Token, action = "state" }, _ => cycle = default);
    }

    private string KillsRoute(Frame f, int window)
    {
        var since = Math.Max(KillsSince(f), window == 0 ? 0 : f.At - window * 60000L);
        return $"api/hunts/trigger-kills?world_id={f.World}&territory={f.Territory}&instance={board!.Instance}" +
            $"&targets={string.Join(',', scout.Targets.Where(t => t.Id > 0).Select(t => t.Id))}" + (since > 0 ? $"&since={since}" : "");
    }
    private int[] Counted(JsonElement data) => scout.Targets.Select(t => t.Id > 0 ? data.Field("counts").Num(t.Id.ToString()) : -1).ToArray();
    private void LoadCounts(Frame f)
    {
        if (!Placed || scout.Targets.All(t => t.Id == 0)) return;
        var key = KillsKey(f);
        if (kills?.Key != key && kills != null) { kills = null; due.Remove("counts"); }
        if (!Due("counts", KillsMs, f)) return;
        // An answer for another line, window or cycle is dropped, and asked for again at once.
        Request("counts", KillsRoute(f, minutes), data =>
        {
            if (frame != null && KillsKey(frame) == key) kills = (key, Counted(data));
            else due.Remove("counts");
        }, fail: _ => { });
    }

    private JsonElement[] FatesHere(Frame f) => fateRules.Rows().Where(r => r.Num("territoryId") == f.Territory).ToArray();
    // One that ends while the player is here: its runs are asked for again soon.
    private void WatchFates(Frame f)
    {
        var ids = FatesHere(f).Select(r => r.Num("fateId")).ToHashSet();
        var now = f.Fates.Where(x => !x.Ended && ids.Contains(x.Id)).Select(x => x.Id).ToHashSet();
        if (running != null && running.Except(now).Any()) due["runs"] = Math.Min(due.GetValueOrDefault("runs", f.At + 10000), f.At + 10000);
        running = now;
    }
    private HudBar[] FateBars(Frame f)
    {
        if (!Placed) return [];
        return FatesHere(f).Select(rule =>
        {
            var run = fateRuns.Rows().FirstOrDefault(r => r.Num("fateId") == rule.Num("fateId") && r.Num("worldId") == f.World && r.Num("instance") == board!.Instance);
            long since = Math.Max(board!.LastKill, board.Since);
            if (rule.Flag("consecutive")) since = Math.Max(since, (long)run.Field("lastFailedAt").Number());
            int Count(string key) => board.Since > f.At ? 0 : run.Rows(key).Count(at => at.Number() > since);
            int goal = rule.Num("completions", 1), inferred = Count("inferred");
            var live = f.Fates.FirstOrDefault(x => !x.Ended && x.Id == rule.Num("fateId"));
            var name = rule.Field("fateName").Text("chs");
            var note = (rule.Flag("consecutive") ? "连续" : goal > 1 ? "累计" : "完成") + (live != null ? $"|正在进行 {live.Progress}%" : "|") +
                (inferred > 0 ? $"|含推定 {inferred}" : "|");
            return new HudBar(name.Length > 0 ? name : rule.Text("fateId"), 0xfbbf24, Count("completions"), goal, note);
        }).ToArray();
    }

    private Area[] Areas()
    {
        var colors = scout.Targets.Select((t, i) => (t.Id, t.Name, Color: Rules.Color(i))).Where(t => t.Id > 0).ToArray();
        return colors.SelectMany(t => AreasOf(t.Id, t.Color, t.Name)).ToArray();
    }
    // Where the share plan has seen a mob on this map.
    private IEnumerable<Area> AreasOf(int id, uint color, string name) => ranges.Rows("mobs").FirstOrDefault(m => m.Num("id") == id).Rows("centers").Select(c =>
        new Area((float)c.Field("x").Number(), (float)c.Field("y").Number(), Math.Max(8, (float)c.Field("r").Number()), color, name));
    private ScoutExtras Extras(Frame f, long now)
    {
        if (f.Island) return PickedAreas(f);
        var workers = working.Rows().Where(w => Placed && w.Num("worldId") == f.World && w.Num("mobId") == board!.Mob && w.Num("instance") == board.Instance)
            .Select(w => w.Text("name") + "@" + w.Text("server")).ToArray();
        Reporting? reporting = null;
        if (cycle.ValueKind == JsonValueKind.Object)
        {
            var failures = cycle.Field("failures");
            var names = failures.Rows("players").Select(p => p.Text("name") + "@" + p.Text("server") + (p.Num("count") > 1 ? "×" + p.Num("count") : "")).ToList();
            if (failures.Num("guests") > 0) names.Add("游客×" + failures.Num("guests"));
            reporting = new(cycle.Flag("can_report"), cycle.Flag("attempts_enabled"), cycle.Flag("privacy_chosen"),
                cycle.Rows("working").Any(w => w.Flag("mine")), cycle.Rows("working").Select(w => w.Text("name") + "@" + w.Text("server")).ToArray(),
                string.Join("、", names));
        }
        var visited = Rules.Points(trigger?.State.Field("visited") ?? default)
            .Zip(trigger?.State.Rows("visited") ?? [], (p, row) => (p, At: row.GetArrayLength() > 2 ? row[2].Number() * 1000 : 0))
            .Where(v => now + (trigger?.Offset ?? 0) - v.At < 300000).Select(v => ((float)v.p.X, (float)v.p.Y)).ToArray();
        var (queue, text) = Queue(f, now);
        var bars = BuildHud(f, now)?.Kind == "fate" ? [] : FateBars(f);
        return new(workers, Areas(), visited, reporting, queue, text,
            string.Join("  ", bars.Select(b => $"FATE {b.Note.Split('|')[0]} {b.Count}/{b.Goal}")));
    }
    // -1: nothing to show; 0: everybody is through.
    private (int, string) Queue(Frame f, long now) => board?.Status?.State == "spawned" ? QueueOf(f.World, now) : (-1, "");
    private (int, string) QueueOf(int world, long now)
    {
        var row = queues.Rows().FirstOrDefault(q => q.Num("worldId") == world);
        if (row.ValueKind != JsonValueKind.Object || now - queueAt > QueueStale) return (-1, "");
        var at = row.Long("at") * 1000;
        if (row.Text("state") == "arrived")
        {
            var ago = Math.Max(0, now + queueOffset - at) / 60000;
            return (0, $"跨服已通（{(ago > 0 ? ago + " 分钟前" : "刚刚")}）");
        }
        var max = Math.Max(1, row.Num("max"));
        var left = Math.Max(0, (at + max * 60000L / PerMinute - now - queueOffset) / 1000);
        var et = (at + max * 60000L / PerMinute) * 60 / 175000 % 1440;
        return (max, $"目前最大跨服排队数 {max} 人，预计 ET {et / 60:00}:{et % 60:00} 通畅 ({left / 60:00}:{left % 60:00} 后)");
    }

    private void Share(Frame f)
    {
        if (!Placed) return;
        var b = board!;
        var text = b.Name + "-" + b.Status!.Text + (b.Total > 0 ? $"-{(b.Left < 0 ? "?" : b.Left)}/{b.Total}" : "");
        var id = ++shares;
        if (scout.Targets.All(t => t.Id == 0)) { shared = (id, text); return; }
        var windows = new[] { 0, 90, 60 };
        var rows = new string[3];
        var left = 3;
        void Done(int i, string value)
        {
            rows[i] = (windows[i] == 0 ? "6h:" : windows[i] + "m:") + value;
            if (--left == 0 && id == shares) shared = (id, $"{text}-{string.Join('/', scout.Targets.Select(t => t.Name))}: {string.Join("; ", rows)}");
        }
        for (var i = 0; i < 3; i++)
        {
            var n = i;
            Request("share" + n, KillsRoute(f, windows[n]), data => Done(n, string.Join('/', Counted(data).Select(c => c < 0 ? "?" : c.ToString()))), fail: _ => Done(n, "?"));
        }
    }
}
