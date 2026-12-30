using System.Text.Json;

namespace SilverDasher;

// One FATE / CE of an exploration map, from islands.json (tools/islands/build.mjs).
internal sealed record IslandRule(int Territory, string Type, int Id, string Trigger, string Name, string Mob = "", string Alias = "",
    int Icon = 0, int PrepMobId = 0, int Level = 0, int PrepMobLevel = 0, int MaxParticipants = 0, int WeatherId = 0, int PrepWeatherId = 0,
    bool PrepAtNight = false, int CooldownMinutes = 0, string CooldownAnchor = "", string Group = "", string Chain = "", string Requires = "", float[]? Coords = null)
{
    public string Key { get; } = Type + ":" + Id;
    public int Weather => WeatherId != 0 ? WeatherId : PrepWeatherId;
    public bool ByKill => Trigger == "kill" && PrepMobId > 0;
}
internal sealed record IslandEvent(string Type, int Id, string Name, long? Started, long First, long? Last = null, double? Progress = null,
    int? Stage = null, long? StageEnds = null, long? StageFrom = null, int? Players = null)
{
    public string Key { get; } = Type + ":" + Id;
}
internal sealed record IslandFinish(string Type, int Id, long? Started, long First, long Ended, bool Completed)
{
    public string Key { get; } = Type + ":" + Id;
}
internal readonly record struct WeatherWindow(int Weather, long Start, long End);

// The website's environment feed: weather windows and the Eorzean clock.
internal sealed record Sky(long Now, double Minute, double HourMs, WeatherWindow[] Windows, Dictionary<int, long> Next, Dictionary<int, (string Name, int Icon)> Weathers)
{
    public static Sky Read(JsonElement data)
    {
        var w = data.Field("weather");
        long first = w.Long("firstStart"), size = w.Long("windowMs");
        var next = w.Field("next");
        return new(data.Long("now"), data.Field("clock").Field("minuteOfDay").Number(), data.Field("clock").Field("hourMs").Number(),
            w.Rows("ids").Select((id, i) => new WeatherWindow(id.GetInt32(), first + i * size, first + (i + 1) * size)).ToArray(),
            next.ValueKind == JsonValueKind.Object ? next.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number)
                .ToDictionary(p => int.Parse(p.Name), p => p.Value.GetInt64()) : [],
            w.Rows("options").ToDictionary(o => o.Num("id"), o => (o.Field("names").Text("chs"), o.Num("icon"))));
    }
    public string Name(int id) => Weathers.GetValueOrDefault(id).Name is { Length: > 0 } name ? name : $"天气 #{id}";
    // Night, when the mobs that only count then can be killed, is 18:00 to 06:00.
    public static long Night(long at, Sky? sky)
    {
        if (sky == null) return Never;
        var minute = ((sky.Minute + (at - sky.Now) * 60 / sky.HourMs) % 1440 + 1440) % 1440;
        return minute is < 360 or >= 1080 ? at : (long)Math.Ceiling(at + (1080 - minute) * sky.HourMs / 60);
    }
    internal const long Never = long.MaxValue;
}

internal sealed class RuleStatus(string state, string label, long? at = null, IslandFinish? last = null)
{
    public string State => state;
    public string Label => label;
    public long? At => at;
    public IslandFinish? Last => last;
    // When something can be done about it; Sky.Never when that is not in sight.
    public long? Action { get; set; }
    public long? Until { get; init; }
    public long? From { get; init; }
    public string Prerequisite { get; init; } = "";
}
internal sealed record IslandRow(string Key, string Type, int Id, int Island, RuleStatus Status, IslandRule? Rule, IslandEvent? Event);

// Port of the website's exploration/rules.ts: what each FATE / CE of an island is waiting for, and
// the order of the list. tools/parity compares the two.
internal static class Islands
{
    internal const string Active = "进行中", SpecialEnded = "已结束", Cooling = "冷却中", PrerequisiteCooling = "前置冷却中", NoHistory = "暂无历史";
    private const string WeatherUnknown = "天气资料不足", NoWindow = "预报内无满足条件的时段", NightRequired = "等待夜间击杀";
    private const long ChainLink = 600_000;
    private const int BigEvent = 63912;
    private static readonly string[] Order = ["active", "ready", "waiting", "soon", "blocked", "unknown", "cooldown"];
    private sealed record Set(Dictionary<int, IslandRule[]> ByMap, Dictionary<int, Dictionary<string, (string Root, int Depth)>> Places);
    // Replaced as a whole when the site has newer rules (OnlineData).
    private static volatile Set set = Build(Bundled());
    private static Set Build(IslandRule[] all)
    {
        var maps = all.GroupBy(r => r.Territory).ToDictionary(g => g.Key, g => g.ToArray());
        return new(maps, maps.ToDictionary(p => p.Key, p => Chains(p.Value)));
    }
    internal static IslandRule[] Bundled()
    {
        using var file = typeof(Islands).Assembly.GetManifestResourceStream("SilverDasher.Islands")!;
        return JsonSerializer.Deserialize<IslandRule[]>(file, Json.Web)!;
    }
    // Every map known so far has to be in it, and no rule twice.
    internal static bool Valid(IslandRule[]? rules) => rules is { Length: > 0 } && rules.All(r => r is { Territory: > 0, Id: > 0, Type: "fate" or "ce", Trigger.Length: > 0, Name.Length: > 0 }) &&
        rules.Select(r => (r.Territory, r.Key)).Distinct().Count() == rules.Length && set.ByMap.Keys.All(m => rules.Any(r => r.Territory == m));
    internal static bool Use(IslandRule[]? rules)
    {
        if (!Valid(rules)) return false;
        set = Build(rules!);
        return true;
    }
    internal static void Restore() => set = Build(Bundled());
    public static bool Has(int map) => set.ByMap.ContainsKey(map);
    public static IslandRule[] Rules(int map) => set.ByMap.GetValueOrDefault(map) ?? [];
    public static bool Eureka(int map) => map is 732 or 763 or 795 or 827;

    private static long? Eligible(IslandRule rule, WeatherWindow[] windows, long earliest, Sky? sky)
    {
        // A spawn-weather gate can release kills made in an earlier window.
        long Prepared(long at) => rule.PrepAtNight && rule.WeatherId == 0 ? Sky.Night(at, sky) : at;
        if (rule.Weather == 0) return Prepared(earliest) is var t && t < Sky.Never ? t : null;
        foreach (var window in windows)
        {
            if (window.Weather != rule.Weather) continue;
            var at = Prepared(Math.Max(earliest, window.Start));
            if (at < window.End) return at;
        }
        return null;
    }

    public static Dictionary<string, RuleStatus> Evaluate(IslandRule[] rules, IReadOnlyCollection<IslandEvent> events, IReadOnlyCollection<IslandFinish> history, long now, Sky? sky)
    {
        var forecast = sky?.Windows ?? [];
        var active = events.Select(e => e.Key).ToHashSet();
        var latest = new Dictionary<string, IslandFinish>();
        foreach (var item in history)
            if ((latest.GetValueOrDefault(item.Key)?.Ended ?? 0) < item.Ended) latest[item.Key] = item;
        var byKey = rules.ToDictionary(r => r.Key);
        // A step that has run while its prerequisite has no record: that one ended when the step was
        // first seen, so its cooldown can be counted. Repeated so it climbs a whole chain.
        var starts = new Dictionary<string, long>();
        void Note(string key, long at) { if (at < starts.GetValueOrDefault(key, Sky.Never)) starts[key] = at; }
        foreach (var item in history) Note(item.Key, item.Started ?? item.First);
        foreach (var e in events) Note(e.Key, e.Started ?? e.First);
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var rule in rules)
            {
                if (!starts.TryGetValue(rule.Key, out var start) || !byKey.TryGetValue(rule.Requires, out var required) ||
                    latest.ContainsKey(rule.Requires) || active.Contains(rule.Requires)) continue;
                latest[rule.Requires] = new(required.Type, required.Id, null, start, start, true);
                Note(rule.Requires, start);
                changed = true;
            }
        }
        var occupied = rules.Where(r => active.Contains(r.Key)).ToArray();
        var weatherNow = forecast.FirstOrDefault(w => w.Start <= now && now < w.End).Weather;
        var result = new Dictionary<string, RuleStatus>();

        long Gate(IslandRule rule)
        {
            var id = rule.Weather;
            var weatherAt = now;
            if (id != 0 && id != weatherNow)
            {
                weatherAt = forecast.Where(w => w.Start > now && w.Weather == id).Select(w => (long?)w.Start).FirstOrDefault()
                    ?? (sky != null && sky.Next.TryGetValue(id, out var predicted) && predicted > now ? predicted : Sky.Never);
            }
            return Math.Max(Math.Max(now, weatherAt), rule.PrepAtNight ? Sky.Night(now, sky) : now);
        }

        RuleStatus Judge(IslandRule rule)
        {
            var key = rule.Key;
            var last = latest.GetValueOrDefault(key);
            RuleStatus Set(string state, string label, long? at = null) => new(state, label, at, last);
            if (active.Contains(key)) return Set("active", Active);
            if (rule.Trigger is "special" or "unknown")
                return Set("unknown", rule.Type == "ce" && rule.Trigger == "special" && last != null ? SpecialEnded : "需手动确认触发条件");
            var prior = latest.GetValueOrDefault(rule.Requires);
            var chainStart = latest.GetValueOrDefault(rule.Chain);
            // The link holds only right after the prerequisite completed: otherwise this step waits on
            // (or cools down with) the step before it, all the way up the chain.
            if (rule.Requires != "" && (prior is not { Completed: true } || prior.Ended <= (last?.Ended ?? 0) ||
                now - prior.Ended > ChainLink || chainStart != null && prior.Ended < chainStart.Ended))
            {
                if (byKey.TryGetValue(rule.Requires, out var dependency))
                {
                    if (active.Contains(rule.Requires)) return new("waiting", "前置已刷新", null, last) { Prerequisite = rule.Requires };
                    var before = Of(dependency);
                    if (before.State == "cooldown")
                        return new("cooldown", PrerequisiteCooling, before.At, last) { Until = before.Until ?? before.At, From = before.From };
                    if (rule.Type == "ce" && dependency is { Type: "fate", Trigger: "kill" } && Gate(dependency) <= now)
                    {
                        if (before.State == "ready") return new("waiting", "前置可触发", null, last) { Action = now };
                        if (before is { State: "unknown", Label: NoHistory }) return new("waiting", "前置可尝试触发", null, last) { Action = now };
                    }
                }
                return Set("waiting", "等待前置");
            }
            if (rule.Trigger == "rotation")
            {
                var previous = events.Select(e => (e.Key, e.Started)).Concat(history.Select(h => (h.Key, h.Started)))
                    .Where(e => e.Started != null && byKey.GetValueOrDefault(e.Key)?.Group == "pots").OrderByDescending(e => e.Started).FirstOrDefault();
                if (previous.Started == null) return Set("unknown", "尚未观测到轮换 FATE");
                if (previous.Key == key) return Set("blocked", "下次由另一项轮换");
                var turn = previous.Started.Value + 30 * 60000;
                return turn <= now ? Set("ready", "轮换时间已到 · 预计", turn) : Set("soon", "等待下次轮换", turn);
            }
            // Start-based rules need a known start. For CE the source gives the duration only: the
            // observed end is a careful estimate.
            var anchorRun = rule.Chain == "" ? last : rules.Where(o => o.Chain == rule.Chain && latest.ContainsKey(o.Key))
                .Select(o => latest[o.Key]).OrderByDescending(f => f.Ended).FirstOrDefault();
            var anchor = rule.CooldownAnchor == "start" ? anchorRun?.Started : anchorRun?.Ended;
            var duration = rule.Trigger == "chain" ? 0 : rule.CooldownMinutes;
            var cooldown = duration != 0 && anchor != null ? anchor + duration * 60000L : null;
            var cooling = cooldown > now;
            RuleStatus Cool(long? at = null) => new("cooldown", Cooling, at, last) { Until = cooldown, From = anchor };
            if (!cooling && rule.Group != "" && rule.Group != "pots" &&
                occupied.Any(o => o.Group == rule.Group && (rule.Chain == "" || rule.Chain != o.Chain)))
                return Set("blocked", rule.Group == "boss-fate" ? "另一首领 FATE 进行中" : "本区 CE 进行中");
            if (rule.Weather != 0 && forecast.Length == 0 || rule.PrepAtNight && sky == null)
                return cooling ? Cool() : Set("unknown", WeatherUnknown);
            if (duration != 0 && cooldown == null) return Set("unknown", NoHistory);
            var opens = Eligible(rule, forecast, Math.Max(now, cooldown ?? 0), sky);
            if (cooling) return Cool(opens);
            if (opens == null) return Set("blocked", NoWindow);
            if (opens > now) return Set("soon", "等待满足刷新条件", opens);
            if (rule.Trigger == "kill")
                return !rule.PrepAtNight || Sky.Night(now, sky) == now ? Set("ready", "可触发")
                    : rule.WeatherId != 0 ? Set("ready", "可触发") : Set("blocked", NightRequired);
            if (rule.Trigger == "chain") return Set("ready", "前置活动已完成");
            return cooldown != null ? Set("ready", "冷却时间已到 · 预计") : Set("unknown", "未发现");
        }
        RuleStatus Of(IslandRule rule) => result.TryGetValue(rule.Key, out var known) ? known : result[rule.Key] = Judge(rule);

        foreach (var rule in rules)
        {
            var status = Of(rule);
            var gate = Gate(rule);
            if (status.State is "ready" or "soon" ||
                rule.Trigger == "kill" && status is { State: "unknown", Label: NoHistory or WeatherUnknown } ||
                status is { State: "blocked", Label: NightRequired or NoWindow })
                status.Action = Math.Max(gate, status.At ?? now);
            else if (status.State == "cooldown") status.Action = Math.Max(gate, status.At ?? status.Until ?? Sky.Never);
            else if (status.State == "waiting" && (status.Action != null || active.Contains(rule.Requires))) status.Action = gate;
        }
        return result;
    }

    private static Dictionary<string, (string, int)> Chains(IslandRule[] rules)
    {
        var byKey = rules.ToDictionary(r => r.Key);
        return rules.ToDictionary(r => r.Key, rule =>
        {
            var (root, depth) = (rule.Key, 0);
            var seen = new HashSet<string> { root };
            for (var next = rule.Requires; byKey.TryGetValue(next, out var step) && seen.Add(next); next = step.Requires) { root = next; depth++; }
            return (root, depth);
        });
    }

    // Steps of a chain stay together in their order; the chain sits where its most urgent step would.
    public static IslandRow[][] Sort(IEnumerable<IslandRow> rows, int map, long now)
    {
        static int First(ReadOnlySpan<int> marks) { foreach (var m in marks) if (m != 0) return m; return 0; }
        // In progress, then sure to work now, then unknown, then those waiting on a time.
        int Tier(IslandRow r)
        {
            var (state, action) = (r.Status.State, r.Status.Action);
            if (state == "active") return 0;
            // The rotation FATE that just ran never leads its group.
            if (state == "blocked" && r.Rule?.Trigger == "rotation") return 4;
            if (state == "ready" || state == "waiting" && action <= now) return 1;
            return state is "cooldown" or "soon" ? 3 : 2;
        }
        static long Wait(IslandRow r) => (r.Status.State == "cooldown" ? r.Status.Until ?? r.Status.At : r.Status.At ?? r.Status.Action) ?? Sky.Never;
        static int Level(IslandRow r) => r.Rule is not { } rule ? int.MaxValue : rule.Level != 0 ? rule.Level : rule.PrepMobLevel != 0 ? rule.PrepMobLevel : int.MaxValue;
        static int Other(IslandRow r) => r.Rule is not { Type: "ce", Icon: BigEvent } ? 1 : 0;
        static int Priority(IslandRow r) => r.Rule?.Trigger switch { "kill" or "chain" => 0, "automatic" or "rotation" => 2, _ => 1 };
        static int Timed(IslandRow r) => r.Rule is { } rule && (rule.PrepAtNight || rule.Weather != 0) ? 1 : 0;
        static long Seen(IslandRow r) => r.Event?.Started ?? r.Event?.First ?? 0;
        int Rank(IslandRow a, IslandRow b)
        {
            int ta = Tier(a), tb = Tier(b);
            bool on = a.Status.State == "active";
            return First([Other(a).CompareTo(Other(b)), ta.CompareTo(tb),
                ta == 0 ? (b.Event?.Progress ?? 0).CompareTo(a.Event?.Progress ?? 0) : ta == 3 ? Wait(a).CompareTo(Wait(b)) : 0,
                Level(a).CompareTo(Level(b)), (b.Status.State == "active").CompareTo(on),
                (a.Status.Action ?? Sky.Never).CompareTo(b.Status.Action ?? Sky.Never), on ? 0 : Timed(a).CompareTo(Timed(b)),
                Array.IndexOf(Order, a.Status.State).CompareTo(Array.IndexOf(Order, b.Status.State)), Priority(a).CompareTo(Priority(b)),
                Seen(b).CompareTo(Seen(a)), (a.Status.At ?? Sky.Never).CompareTo(b.Status.At ?? Sky.Never), a.Island.CompareTo(b.Island), a.Id.CompareTo(b.Id)]);
        }
        var places = set.Places.GetValueOrDefault(map) ?? [];
        return rows.GroupBy(r => r.Rule is { Trigger: "rotation", Group.Length: > 0 } pot ? $"{r.Island}:rotation:{pot.Group}"
                : r.Rule != null && places.TryGetValue(r.Key, out var at) ? $"{r.Island}:{at.Root}" : $"{r.Island}:{r.Key}:solo")
            .Select(g => (Rows: g.OrderBy(r => places.GetValueOrDefault(r.Key).Depth).ThenBy(r => r.Id).ToArray(),
                Lead: g.OrderBy(r => places.GetValueOrDefault(r.Key).Depth).ThenBy(r => r.Id).Aggregate((best, r) => Rank(r, best) < 0 ? r : best)))
            .OrderBy(g => g.Lead, Comparer<IslandRow>.Create(Rank)).Select(g => g.Rows).ToArray();
    }

    // done, current or next for each step of a chain or rotation.
    public static string[] Rail(IslandRow[] group)
    {
        if (group.Length < 2) return [""];
        if (group.All(r => r.Rule?.Trigger == "rotation"))
            return group.Select(r => r.Status.State switch { "active" or "ready" or "soon" => "current", "blocked" => "done", _ => "next" }).ToArray();
        var current = Math.Max(0, Array.FindLastIndex(group, r => !(r.Rule is { Requires.Length: > 0 } &&
            (r.Status.State == "waiting" || r.Status is { State: "cooldown", Label: PrerequisiteCooling }))));
        return group.Select((_, i) => i < current ? "done" : i == current ? "current" : "next").ToArray();
    }
}
