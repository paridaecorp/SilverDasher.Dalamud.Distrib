using System.Numerics;
using System.Text.Json;

namespace SilverDasher;

internal sealed class Scout(Forecast? forecast = null)
{
    private sealed class Spot
    {
        public readonly List<Vector2> Members = [];
        public readonly HashSet<string> Ranks = [];
        public Vector2? S;
        public Vector2 At => S ?? Members[0];
        public float Distance(Vector2 p) => Members.Min(m => Vector2.Distance(m, p));
    }
    internal record Sighting(string Rank, Vector2 Position, long At, int Instance);
    // A live hunt on this map. Positions are hundredths of a map unit, like the wire.
    private record Hunt(int Id, string Rank, string Name, Vector2 Position, int Hp, long At, int Instance);
    private readonly Forecast windows = forecast ?? new(WeatherTable.Empty);
    private readonly List<Spot> spots = [];
    private readonly Dictionary<uint, Sighting> local = [];
    private readonly Dictionary<uint, Hunt> near = [];
    private readonly Dictionary<(int Id, int Instance), long> dead = [];
    private readonly List<Hunt> online = [];
    private readonly List<Sighting> reports = [];
    private readonly Dictionary<int, JsonElement> timers = [];
    private readonly Dictionary<int, Vector2> deaths = [];
    private readonly HashSet<(int, Vector2)> manual = [];
    private readonly Dictionary<int, (int Count, long Last, int Lost, long LostAt)> attempts = [];
    private JsonElement mob;
    private int territory;
    // Id 0: the catalog does not know which mob it is, so it cannot be counted.
    public (int Id, string Name, int Goal)[] Targets { get; private set; } = [];
    public string WorldLabel { get; private set; } = "";
    public bool Loaded { get; private set; }
    // Catalog uses display units. All other positions on the wire use hundredths.
    private void AddSpots(IEnumerable<JsonElement> rows, Func<string, bool> wanted)
    {
        foreach (var row in rows)
        {
            if (row.Field("x").ValueKind != JsonValueKind.Number || row.Field("y").ValueKind != JsonValueKind.Number) continue;
            var p = new Vector2(MathF.Round(row.Field("x").GetSingle() * 100), MathF.Round(row.Field("y").GetSingle() * 100));
            AddSpot(p, row.Rows("eligible_ranks").Where(r => wanted(r.ToString())));
        }
    }
    private void AddSpot(Vector2 p, IEnumerable<JsonElement> ranks)
    {
        var spot = spots.FirstOrDefault(s => s.Distance(p) <= 40);
        if (spot == null) spots.Add(spot = new());
        spot.Members.Add(p);
        foreach (var rank in ranks)
        {
            spot.Ranks.Add(rank.ToString());
            if (rank.ToString() == "S") spot.S ??= p;
        }
    }
    private static string Other(Spot s) => s.Ranks.Contains("A") || s.Ranks.Contains("B") ? "ab" : "ss";
    private static readonly string[] Order = ["B", "A", "S", "SSMinion", "SS"];
    private static string Ranks(Spot s) => string.Join(", ", s.Ranks.OrderBy(r => Array.IndexOf(Order, r)).Select(r => r == "SSMinion" ? "SS 小" : r));

    // A map of the site's catalog: every point where an S, A or B can appear.
    internal static Marker[] LocalMarkers(JsonElement zone)
    {
        var scout = new Scout();
        scout.AddSpots(zone.Rows("spawn_points").Where(p => p.Rows("eligible_ranks").Any(r => r.ToString() is "S" or "A" or "B")),
            rank => rank is "S" or "A" or "B");
        return scout.spots.Select(s => new Marker(s.At.X / 100, s.At.Y / 100, s.S.HasValue ? "local" : Other(s), Ranks(s),
            s.S.HasValue ? "S 点位 · 排除状态未知" : "A/B 点位")).ToArray();
    }

    public void Load(JsonElement data, Frame f)
    {
        spots.Clear(); timers.Clear(); reports.Clear(); deaths.Clear(); manual.Clear(); attempts.Clear();
        territory = f.Territory;
        WorldLabel = data.Rows("worlds").FirstOrDefault(w => w.Num("id") == f.World).Text("label");
        mob = data.Rows("results").FirstOrDefault(m => m.Field("territory").Num("id") == f.Territory);
        var world = mob.Rows("worlds").FirstOrDefault(w => w.Field("world").Num("id") == f.World);
        foreach (var t in world.Rows("timers")) timers[t.Num("instance")] = t;
        Targets = mob.Rows("conditions").Where(c => c.Text("type") == "kill_count").Select(c => c.Field("params"))
            .Select(p => (p.Num("target_mob_id"), p.Text("target_name_chs") is { Length: > 0 } name ? name : "?", p.Num("count"))).ToArray();
        var scan = data.Field("spawn_scan");
        AddSpots(scan.Field("points").Rows(f.Territory.ToString()), _ => true);
        foreach (var r in scan.Rows("reports"))
        {
            if (r.GetArrayLength() < 7 || r[0].GetInt32() != f.World || r[1].GetInt32() != f.Territory ||
                r[6].ValueKind != JsonValueKind.Number || r[3].ToString() is not ("A" or "B")) continue;
            reports.Add(new(r[3].ToString(), new(r[4].GetInt32(), r[5].GetInt32()), r[6].GetInt64(), r[2].GetInt32()));
        }
        bool Match(JsonElement r) => r.GetArrayLength() >= 5 && r[0].GetInt32() == f.World &&
            r[1].GetInt32() == mob.Num("id") && r[2].GetInt32() == f.Territory;
        static long At(JsonElement r, int i) => r.GetArrayLength() > i && r[i].ValueKind == JsonValueKind.Number ? (long)r[i].GetDouble() : 0;
        foreach (var r in scan.Rows("deaths").Where(r => Match(r) && r.GetArrayLength() >= 6)) deaths[r[3].GetInt32()] = new(r[4].GetInt32(), r[5].GetInt32());
        foreach (var r in scan.Rows("manual").Where(r => Match(r) && r.GetArrayLength() >= 6)) manual.Add((r[3].GetInt32(), new(r[4].GetInt32(), r[5].GetInt32())));
        foreach (var r in scan.Rows("attempts").Where(Match)) attempts[r[3].GetInt32()] = ((int)At(r, 4), At(r, 5), (int)At(r, 6), At(r, 7));
        Loaded = true;
    }

    // Everything alive on this world, from the website: also what other players see.
    public void LoadLive(JsonElement data, Frame f)
    {
        online.Clear();
        foreach (var e in data.Rows("results"))
        {
            static float Coordinate(JsonElement v) => float.TryParse(v.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : float.NaN;
            var p = new Vector2(Coordinate(e.Field("x")), Coordinate(e.Field("y"))) * 100;
            if (e.Text("type") != "hunt" || e.Flag("isFinished") || !float.IsFinite(p.X + p.Y) || e.Text("worldId") != f.World.ToString() ||
                e.Text("territoryId") != f.Territory.ToString() || !int.TryParse(e.Text("rawId"), out var id)) continue;
            var hp = e.Field("progress") is { ValueKind: JsonValueKind.Number } n ? (int)Math.Round(n.GetDouble()) : 100;
            if (hp <= 0) continue;
            online.Add(new(id, e.Text("rank"), e.Text("name"), new(MathF.Round(p.X), MathF.Round(p.Y)), hp, (long)e.Field("lastUpdated").Number(),
                int.TryParse(e.Text("instance"), out var line) ? line : 0));
        }
    }

    public void Observe(Frame f, Catalog catalog, int instance)
    {
        if (f.Nearby == null || instance < 0) return;
        foreach (var m in f.Nearby)
        {
            if (!catalog.Hunts.TryGetValue(m.Id, out var h) || h.Map != 0 && h.Map != f.Territory) continue;
            var p = new Vector2(Reports.Coord(m.X), Reports.Coord(m.Y));
            if (m.Hp == 0)
            {
                near.Remove(m.Actor);
                if (h.Rank != "SSMinion") dead[(m.Id, instance)] = f.At;
                continue;
            }
            near[m.Actor] = new(m.Id, h.Rank, h.Name, p, (int)Math.Ceiling(m.Hp * 100.0 / m.Max), f.At, instance);
            if (m.Hp == m.Max && h.Rank is "A" or "B") local[m.Actor] = new(h.Rank, p, f.At, instance);
        }
        // Out of sight for a minute: the website's own list takes over.
        foreach (var (actor, h) in near.ToArray()) if (f.At - h.At > 60000) near.Remove(actor);
    }

    private Hunt[] Live(int line) => near.Values.Concat(online.Where(h => h.At > dead.GetValueOrDefault((h.Id, h.Instance)) &&
            near.Values.All(n => n.Id != h.Id || n.Instance != h.Instance || h.Rank == "SSMinion" && Vector2.Distance(n.Position, h.Position) > 200)))
        .Where(h => h.Instance == line || h.Rank is "SS" or "SSMinion").ToArray();

    private Spot? Nearest(Vector2 pos, string rank)
    {
        Spot? best = null;
        float first = float.PositiveInfinity, second = first;
        foreach (var s in spots)
        {
            if (rank == "S" ? !s.S.HasValue : rank == "A" ? !s.Ranks.Contains("A") :
                !s.S.HasValue && !s.Ranks.Contains("A") && !s.Ranks.Contains("B")) continue;
            var d = s.Distance(pos);
            if (d < first) { second = first; first = d; best = s; }
            else second = Math.Min(second, d);
        }
        return first <= 150 && second - first >= 30 ? best : null;
    }
    // Time only when it was today, else with the date.
    internal static string When(long ms, long now)
    {
        if (ms is <= 0 or >= 253402300800000) return "—";
        var at = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        return at.Date == DateTimeOffset.FromUnixTimeMilliseconds(now).LocalDateTime.Date ? at.ToString("HH:mm") : at.ToString("M/d HH:mm");
    }

    public Board Build(int detected, int picked, long now = 0)
    {
        if (now == 0) now = Json.Now;
        int[] lines = timers.Keys.Order().ToArray();
        var line = detected > 0 ? detected : picked > 0 ? picked : lines.Length == 1 ? lines[0] : -1;
        var id = mob.Num("id");
        var name = mob.Text("name");
        if (!timers.TryGetValue(line, out var timer))
            return new(lines, line, detected > 0, id, name, lines.Length == 0 ? "本地图暂无排点数据" :
                detected > 0 ? "分线与服务器数据不符" : "请选择当前分线", [], 0, 0, 0);
        var anchor = timer.Time("anchor_at");
        var since = timer.Time("window_start");
        var until = timer.Time("window_end");
        var candidateCount = spots.Count(s => s.S != null);
        var excluded = new Dictionary<Spot, (string Rank, long At)>();
        var marked = new HashSet<Spot>();
        Spot? uncertain = null;
        var live = Live(line);
        var ordered = reports.Concat(local.Values)
            .Concat(online.Where(h => h.Rank is "A" or "B").Select(h => new Sighting(h.Rank, h.Position, h.At, h.Instance)))
            .Where(r => r.Instance == line).OrderBy(r => r.At).ToArray();
        if (anchor > 0 && candidateCount > 0)
        {
            if (deaths.TryGetValue(line, out var death) && Nearest(death, "S") is { } last) excluded[last] = ("S", anchor);
            for (int cycle = 0; cycle <= 5; cycle++)
            {
                long latest = anchor;
                Spot? lost = null;
                foreach (var r in ordered)
                {
                    if (r.At < anchor || Nearest(r.Position, r.Rank) is not { S: not null } spot || !excluded.TryAdd(spot, (r.Rank, r.At))) continue;
                    latest = r.At; lost = spot;
                }
                if (cycle == 0)
                    foreach (var s in spots)
                        if (s.S is { } p && manual.Contains((line, p)) && !excluded.ContainsKey(s)) marked.Add(s);
                if (cycle == 5 || lost == null || latest <= anchor || excluded.Count + marked.Count < candidateCount) break;
                uncertain = lost; anchor = latest;
                since = Window("min"); until = Window("max");
                var by = excluded[lost];
                excluded.Clear(); marked.Clear(); excluded[lost] = by;
            }
        }
        long Window(string key) => mob.Field("repop").Field(key) is { ValueKind: JsonValueKind.Number } n ?
            anchor + (long)(n.GetDouble() * 1000) : 0;
        var left = candidateCount - excluded.Count - marked.Count;
        var info = (uncertain != null ? "疑似丢失 · " : "") + (anchor == 0 ? "周期未知" : $"剩余 {left} / {candidateCount}");
        var killed = timer.Time("last_killed_at");
        var up = live.Where(h => h.Rank == "S" && h.Id == id && h.At > killed).OrderByDescending(h => h.At).FirstOrDefault();
        var status = Tracker.Read(id, territory, mob.Rows("conditions"),
            new(since, until, killed, uncertain != null || timer.Text("anchor") == "lost"), up?.Hp, now, windows);
        var occupants = new Dictionary<Spot, Hunt>();
        foreach (var h in live)
            if (h.Rank is "S" or "A" or "B" && Nearest(h.Position, h.Rank) is { } spot) occupants.TryAdd(spot, h);
        var markers = spots.Select(s =>
        {
            var kind = s.S == null ? Other(s) : s == uncertain ? "uncertain" : excluded.ContainsKey(s) ? "excluded" :
                marked.Contains(s) ? "marked" : "possible";
            var by = excluded.GetValueOrDefault(s);
            var guest = occupants.GetValueOrDefault(s);
            var tip = guest != null ? guest.Rank + " · " + guest.Name : kind switch
            {
                "uncertain" => $"疑似上次击杀点（不确定）· {by.Rank} 怪最后占用 {When(by.At, now)}",
                "excluded" when by.Rank == "S" => "已排除 · 上次死亡点 " + When(by.At, now),
                "excluded" => $"已排除 · {by.Rank} 怪上报于 {When(by.At, now)}",
                "marked" => "已手动排除",
                "possible" => "S 点位 · 可能刷新",
                "ss" => "SS 点位",
                _ => "A/B 点位"
            };
            return new Marker(s.At.X / 100, s.At.Y / 100, kind, Ranks(s), tip, guest?.Rank ?? "");
        }).ToArray();
        // The S itself, or every SS minion with the SS (its spawn point while it is not up yet).
        var marks = new List<Mark>();
        void Highlight(Hunt h) => marks.Add(new(h.Position.X / 100, h.Position.Y / 100, h.Rank, h.Name));
        if (up != null) Highlight(up);
        if (live.Any(h => h.Rank == "SSMinion"))
        {
            foreach (var h in live) if (h.Rank is "SS" or "SSMinion") Highlight(h);
            if (live.All(h => h.Rank != "SS"))
                foreach (var s in spots) if (s.Ranks.Contains("SS")) marks.Add(new(s.At.X / 100, s.At.Y / 100, "SS", "SS 刷新点"));
        }
        var tries = attempts.GetValueOrDefault(line);
        return new(lines, line, detected > 0, id, name, info, markers, since, until, tries.Count, anchor > 0 && candidateCount > 0)
        {
            Status = status,
            Anchor = anchor,
            LastKill = killed,
            Left = anchor > 0 ? left : -1,
            Total = candidateCount,
            LostAt = uncertain != null ? anchor : 0,
            Lost = uncertain != null || timer.Text("anchor") == "lost",
            Tries = tries,
            Marks = marks.ToArray()
        };
    }
}
